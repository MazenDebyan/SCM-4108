extern alias BookingSvc;
extern alias CapacitySvc;

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

using BookingProgram = BookingSvc::Program;
using CreateBookingRequest = BookingSvc::Scm4108.BookingService.Models.CreateBookingRequest;
using BookingResponse = BookingSvc::Scm4108.BookingService.Models.BookingResponse;
using CapacityConfig = CapacitySvc::Scm4108.CapacityService.Configuration.AssignmentConfig;

namespace Scm4108.Tests;

public sealed class SoapApiTests
{
    private const string SoapAction = "http://scm-4108.local/events/availability/GetAvailability";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static WebApplicationFactory<BookingProgram> CreateFactory(string grpcUrl) =>
        new WebApplicationFactory<BookingProgram>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("CapacityService:GrpcUrl", grpcUrl);
                TestJwtHelper.ConfigureTestJwt(builder);
            });

    private static HttpRequestMessage BuildSoapRequest(string resourceId)
    {
        var xml = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/"
                              xmlns:avail="http://scm-4108.local/events/availability">
              <soapenv:Header/>
              <soapenv:Body>
                <avail:GetAvailability>
                  <avail:resourceId>{resourceId}</avail:resourceId>
                </avail:GetAvailability>
              </soapenv:Body>
            </soapenv:Envelope>
            """;

        var req = new HttpRequestMessage(HttpMethod.Post, "/soap/availability")
        {
            Content = new StringContent(xml, Encoding.UTF8, "text/xml")
        };
        req.Headers.Add("SOAPAction", $"\"{SoapAction}\"");
        return req;
    }

    [Fact]
    public async Task SoapWsdl_ReturnsValidContractContainingGetAvailability()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateFactory(capacity.Address);
        using var client = factory.CreateClient();

        var res = await client.GetAsync("/soap/availability?wsdl");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var wsdl = await res.Content.ReadAsStringAsync();
        Assert.Contains("definitions", wsdl);
        Assert.Contains("GetAvailability", wsdl);
        Assert.Contains("http://scm-4108.local/events/availability", wsdl);

        var singleRes = await client.GetAsync("/soap/availability?singleWsdl");
        Assert.Equal(HttpStatusCode.OK, singleRes.StatusCode);
        var singleWsdl = await singleRes.Content.ReadAsStringAsync();
        Assert.Contains("AvailabilitySoapResponse", singleWsdl);
        Assert.Contains("RemainingCapacity", singleWsdl);
    }

    [Fact]
    public async Task SoapGetAvailability_ReflectsLiveRestTransactionViaGrpc()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateFactory(capacity.Address);
        using var client = factory.CreateClient();

        // Create a REST booking of 3 seats on 4108-R1 (4128 -> 4125)
        TestJwtHelper.SetBearerToken(client, TestJwtHelper.CreateUserToken());
        var createRes = await client.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R1", "SOAP Verifier", 3));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var created = await createRes.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);
        Assert.Equal(4125, created!.RemainingCapacity);

        // Query SOAP availability -> must reflect 3 reserved and 4125 remaining from Service B via gRPC
        var soapRes = await client.SendAsync(BuildSoapRequest("4108-R1"));
        Assert.Equal(HttpStatusCode.OK, soapRes.StatusCode);

        var body = await soapRes.Content.ReadAsStringAsync();
        Assert.Contains("GetAvailabilityResponse", body);
        Assert.Contains("<ResourceId>4108-R1</ResourceId>", body);
        Assert.Contains("<InitialCapacity>4128</InitialCapacity>", body);
        Assert.Contains("<ReservedSeats>3</ReservedSeats>", body);
        Assert.Contains("<RemainingCapacity>4125</RemainingCapacity>", body);
    }

    [Theory]
    [InlineData("4108-INVALID")]
    [InlineData("")]
    public async Task SoapGetAvailability_InvalidOrBlankResource_ReturnsSoapFault(string resourceId)
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateFactory(capacity.Address);
        using var client = factory.CreateClient();

        var soapRes = await client.SendAsync(BuildSoapRequest(resourceId));
        Assert.Equal(HttpStatusCode.InternalServerError, soapRes.StatusCode);

        var body = await soapRes.Content.ReadAsStringAsync();
        Assert.Contains("Fault", body);
        Assert.Contains("faultcode", body);
        Assert.Contains("faultstring", body);
    }

    [Fact]
    public async Task SoapGetAvailability_WhenGrpcUnavailable_ReturnsServerSoapFault()
    {
        var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateFactory(capacity.Address);
        using var client = factory.CreateClient();

        await capacity.StopAsync();

        var soapRes = await client.SendAsync(BuildSoapRequest("4108-R1"));
        Assert.Equal(HttpStatusCode.InternalServerError, soapRes.StatusCode);

        var body = await soapRes.Content.ReadAsStringAsync();
        Assert.Contains("Fault", body);
        Assert.Contains("unavailable", body, StringComparison.OrdinalIgnoreCase);
    }
}

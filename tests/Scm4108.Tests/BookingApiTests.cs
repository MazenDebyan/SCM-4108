extern alias BookingSvc;
extern alias CapacitySvc;

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

using BookingConfig = BookingSvc::Scm4108.BookingService.Configuration.AssignmentConfig;
using CapacityConfig = CapacitySvc::Scm4108.CapacityService.Configuration.AssignmentConfig;
using BookingProgram = BookingSvc::Program;
using CreateBookingRequest = BookingSvc::Scm4108.BookingService.Models.CreateBookingRequest;
using UpdateBookingRequest = BookingSvc::Scm4108.BookingService.Models.UpdateBookingRequest;
using BookingResponse = BookingSvc::Scm4108.BookingService.Models.BookingResponse;
using BookingStatus = BookingSvc::Scm4108.BookingService.Models.BookingStatus;
using ErrorResponse = BookingSvc::Scm4108.BookingService.Models.ErrorResponse;

namespace Scm4108.Tests;

public sealed class BookingApiTests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private LiveCapacityServer _capacity = null!;

    public async Task InitializeAsync()
    {
        _capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
    }

    public async Task DisposeAsync()
    {
        await _capacity.DisposeAsync();
    }

    private WebApplicationFactory<BookingProgram> CreateFactory() =>
        new WebApplicationFactory<BookingProgram>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("CapacityService:GrpcUrl", _capacity.Address);
                TestJwtHelper.ConfigureTestJwt(builder);
            });

    private HttpClient CreateAuthenticatedClient(WebApplicationFactory<BookingProgram> factory, string role = "Admin")
    {
        var client = factory.CreateClient();
        TestJwtHelper.SetBearerToken(client, TestJwtHelper.CreateToken(role: role));
        return client;
    }

    [Fact]
    public void SharedAssignmentConfig_MatchesBetweenServiceAAndServiceB()
    {
        var a = BookingConfig.Load();
        var b = CapacityConfig.Load();

        Assert.Equal(b.AssignmentNumber, a.AssignmentNumber);
        Assert.Equal(b.Project, a.Project);
        Assert.Equal(b.Namespace, a.Namespace);
        Assert.Equal(b.BusinessRule.MaxSeatsPerBooking, a.BusinessRule.MaxSeatsPerBooking);
        Assert.Equal(b.Resources.Count, a.Resources.Count);

        for (var i = 0; i < a.Resources.Count; i++)
        {
            Assert.Equal(b.Resources[i].ResourceId, a.Resources[i].ResourceId);
            Assert.Equal(b.Resources[i].InitialCapacity, a.Resources[i].InitialCapacity);
        }
    }

    [Fact]
    public async Task HealthEndpoint_ReturnsHealthyWithAssignmentInfo()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("healthy", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal(4108, doc.RootElement.GetProperty("assignmentNumber").GetInt32());
        Assert.Equal("Events", doc.RootElement.GetProperty("project").GetString());
    }

    [Fact]
    public async Task CrudLifecycle_PostGetPutDelete_WorksEndToEnd()
    {
        using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);

        // POST (201 Created + Location header)
        var createRes = await client.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R1", "Alex Rivera", 2));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        Assert.NotNull(createRes.Headers.Location);

        var created = await createRes.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);
        Assert.NotNull(created);
        Assert.StartsWith("BKG-", created!.Id);
        Assert.Equal("4108-R1", created.ResourceId);
        Assert.Equal("Alex Rivera", created.CustomerName);
        Assert.Equal(2, created.Seats);
        Assert.Equal(BookingStatus.Active, created.Status);

        // GET by ID (200 OK)
        var getRes = await client.GetAsync($"/api/bookings/{created.Id}");
        Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);
        var fetched = await getRes.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);
        Assert.Equal(created.Id, fetched!.Id);
        Assert.Equal(2, fetched.Seats);

        // GET all (200 OK)
        var listRes = await client.GetAsync("/api/bookings");
        Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
        var list = await listRes.Content.ReadFromJsonAsync<List<BookingResponse>>(JsonOptions);
        Assert.Single(list!);

        // PUT (200 OK, boundary 3 seats, switch resource to 4108-R2)
        var putRes = await client.PutAsJsonAsync($"/api/bookings/{created.Id}",
            new UpdateBookingRequest("4108-R2", "Alex Rivera Updated", 3));
        Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
        var updated = await putRes.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);
        Assert.Equal("4108-R2", updated!.ResourceId);
        Assert.Equal("Alex Rivera Updated", updated.CustomerName);
        Assert.Equal(3, updated.Seats);
        Assert.Equal(BookingStatus.Active, updated.Status);

        // DELETE (200 OK, marks Cancelled)
        var delRes = await client.DeleteAsync($"/api/bookings/{created.Id}");
        Assert.Equal(HttpStatusCode.OK, delRes.StatusCode);
        var cancelled = await delRes.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);
        Assert.Equal(BookingStatus.Cancelled, cancelled!.Status);

        // Duplicate DELETE -> 409 Conflict, state remains Cancelled
        var dupDel = await client.DeleteAsync($"/api/bookings/{created.Id}");
        Assert.Equal(HttpStatusCode.Conflict, dupDel.StatusCode);

        // PUT after DELETE -> 409 Conflict, state unchanged
        var putAfterDel = await client.PutAsJsonAsync($"/api/bookings/{created.Id}",
            new UpdateBookingRequest("4108-R1", "Should Fail", 1));
        Assert.Equal(HttpStatusCode.Conflict, putAfterDel.StatusCode);

        var finalGet = await client.GetFromJsonAsync<BookingResponse>($"/api/bookings/{created.Id}", JsonOptions);
        Assert.Equal(BookingStatus.Cancelled, finalGet!.Status);
        Assert.Equal("4108-R2", finalGet.ResourceId);
        Assert.Equal(3, finalGet.Seats);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Post_ValidSeatBoundaries_Returns201(int seats)
    {
        using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);

        var res = await client.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R3", "Boundary User", seats));

        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var booking = await res.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);
        Assert.Equal(seats, booking!.Seats);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(100)]
    public async Task Post_InvalidSeatCounts_Returns400_AndCreatesNoBooking(int seats)
    {
        using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);

        var res = await client.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R1", "Invalid User", seats));

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var err = await res.Content.ReadFromJsonAsync<ErrorResponse>(JsonOptions);
        Assert.Equal("BusinessRuleViolation", err!.Error);

        var all = await client.GetFromJsonAsync<List<BookingResponse>>("/api/bookings", JsonOptions);
        Assert.Empty(all!);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    [InlineData(4)]
    public async Task Put_InvalidSeatCounts_Returns400_AndLeavesBookingUnchanged(int invalidSeats)
    {
        using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);

        var createRes = await client.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R1", "Original Name", 2));
        var created = await createRes.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);

        var putRes = await client.PutAsJsonAsync($"/api/bookings/{created!.Id}",
            new UpdateBookingRequest("4108-R2", "Should Not Change", invalidSeats));
        Assert.Equal(HttpStatusCode.BadRequest, putRes.StatusCode);

        var fetched = await client.GetFromJsonAsync<BookingResponse>($"/api/bookings/{created.Id}", JsonOptions);
        Assert.Equal("4108-R1", fetched!.ResourceId);
        Assert.Equal("Original Name", fetched.CustomerName);
        Assert.Equal(2, fetched.Seats);
    }

    [Theory]
    [InlineData("", "Valid Name", 2)]
    [InlineData("4108-R999", "Valid Name", 2)]
    [InlineData("4108-R1", "", 2)]
    [InlineData("4108-R1", "   ", 2)]
    public async Task Post_InvalidResourceOrName_Returns400_AndLeavesStateUnchanged(
        string resourceId,
        string customerName,
        int seats)
    {
        using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);

        var res = await client.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest(resourceId, customerName, seats));
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);

        var all = await client.GetFromJsonAsync<List<BookingResponse>>("/api/bookings", JsonOptions);
        Assert.Empty(all!);
    }

    [Fact]
    public async Task Post_MalformedJson_Returns400WithErrorResponse()
    {
        using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);

        var content = new StringContent("{ invalid json", Encoding.UTF8, "application/json");
        var res = await client.PostAsync("/api/bookings", content);

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var err = await res.Content.ReadFromJsonAsync<ErrorResponse>(JsonOptions);
        Assert.Equal("ValidationError", err!.Error);
    }

    [Fact]
    public async Task UnknownBookingId_Returns404ForGetPutAndDelete()
    {
        using var factory = CreateFactory();
        using var client = CreateAuthenticatedClient(factory);

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/bookings/BKG-MISSING")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PutAsJsonAsync("/api/bookings/BKG-MISSING",
            new UpdateBookingRequest("4108-R1", "Name", 1))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.DeleteAsync("/api/bookings/BKG-MISSING")).StatusCode);
    }

    [Fact]
    public async Task SwaggerOpenApiJson_ContainsEndpointsAndExamples()
    {
        using var factory = CreateFactory();
        using var client = factory.CreateClient();

        var res = await client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var json = await res.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Contains("4108", root.GetProperty("info").GetProperty("title").GetString());
        var paths = root.GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/Bookings", out var bookingsPath) ||
                    paths.TryGetProperty("/api/bookings", out bookingsPath));
        Assert.True(paths.TryGetProperty("/api/Bookings/{id}", out _) ||
                    paths.TryGetProperty("/api/bookings/{id}", out _));

        // Verify Bearer security scheme exists
        Assert.True(root.GetProperty("components").GetProperty("securitySchemes").TryGetProperty("Bearer", out _));

        // Verify POST request example exists
        var postContent = bookingsPath.GetProperty("post")
            .GetProperty("requestBody")
            .GetProperty("content")
            .GetProperty("application/json");
        Assert.True(postContent.TryGetProperty("example", out var example));
        Assert.Equal("4108-R1", example.GetProperty("resourceId").GetString());

        // Verify response example exists
        var resp201 = bookingsPath.GetProperty("post")
            .GetProperty("responses")
            .GetProperty("201")
            .GetProperty("content")
            .GetProperty("application/json");
        Assert.True(resp201.TryGetProperty("example", out _));
    }
}

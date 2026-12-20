extern alias BookingSvc;
extern alias CapacitySvc;

using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

using BookingProgram = BookingSvc::Program;
using CreateBookingRequest = BookingSvc::Scm4108.BookingService.Models.CreateBookingRequest;
using UpdateBookingRequest = BookingSvc::Scm4108.BookingService.Models.UpdateBookingRequest;
using BookingResponse = BookingSvc::Scm4108.BookingService.Models.BookingResponse;
using CapacityConfig = CapacitySvc::Scm4108.CapacityService.Configuration.AssignmentConfig;

namespace Scm4108.Tests;

public sealed class WebSocketApiTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static WebApplicationFactory<BookingProgram> CreateFactory(string grpcUrl) =>
        new WebApplicationFactory<BookingProgram>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("CapacityService:GrpcUrl", grpcUrl);
                TestJwtHelper.ConfigureTestJwt(builder);
            });

    private static Microsoft.AspNetCore.TestHost.WebSocketClient CreateAuthorizedWsClient(
        WebApplicationFactory<BookingProgram> factory,
        string? token = null)
    {
        var wsClient = factory.Server.CreateWebSocketClient();
        wsClient.ConfigureRequest = req =>
            req.Headers.Authorization = $"Bearer {token ?? TestJwtHelper.CreateUserToken()}";
        return wsClient;
    }

    private static async Task SendTextAsync(WebSocket ws, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None);
    }

    private static async Task<JsonDocument> ReceiveJsonAsync(WebSocket ws, int timeoutMs = 5000)
    {
        using var cts = new CancellationTokenSource(timeoutMs);
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        WebSocketReceiveResult res;
        do
        {
            res = await ws.ReceiveAsync(buffer, cts.Token);
            ms.Write(buffer, 0, res.Count);
        }
        while (!res.EndOfMessage);

        return JsonDocument.Parse(Encoding.UTF8.GetString(ms.ToArray()));
    }

    [Fact]
    public async Task WebSocket_SubscriptionValidationAndAck_WorksOnSameConnection()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateFactory(capacity.Address);
        using var _ = factory.CreateClient(); // Ensures test server starts.

        var wsClient = CreateAuthorizedWsClient(factory);
        using var ws = await wsClient.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None);

        // 1. Invalid JSON
        await SendTextAsync(ws, "{not json");
        using (var err1 = await ReceiveJsonAsync(ws))
        {
            Assert.Equal("ERROR", err1.RootElement.GetProperty("type").GetString());
            Assert.Equal("InvalidJson", err1.RootElement.GetProperty("error").GetString());
        }

        // 2. Invalid action
        await SendTextAsync(ws, """{"action":"unsubscribe","resourceId":"4108-R1"}""");
        using (var err2 = await ReceiveJsonAsync(ws))
        {
            Assert.Equal("ERROR", err2.RootElement.GetProperty("type").GetString());
            Assert.Equal("InvalidAction", err2.RootElement.GetProperty("error").GetString());
        }

        // 3. Unknown resource
        await SendTextAsync(ws, """{"action":"subscribe","resourceId":"4108-NOPE"}""");
        using (var err3 = await ReceiveJsonAsync(ws))
        {
            Assert.Equal("ERROR", err3.RootElement.GetProperty("type").GetString());
            Assert.Equal("InvalidResource", err3.RootElement.GetProperty("error").GetString());
        }

        // 4. Valid subscription on the SAME open connection
        await SendTextAsync(ws, """{"action":"subscribe","resourceId":"4108-R1"}""");
        using (var ack = await ReceiveJsonAsync(ws))
        {
            Assert.Equal("SUBSCRIBED", ack.RootElement.GetProperty("type").GetString());
            Assert.Equal("4108-R1", ack.RootElement.GetProperty("resourceId").GetString());
        }

        await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);
    }

    [Fact]
    public async Task WebSocket_ReceivesCreateUpdateCancelEvents_OnSameConnection_OnlyForSubscribedResource()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateFactory(capacity.Address);
        using var http = factory.CreateClient();
        TestJwtHelper.SetBearerToken(http, TestJwtHelper.CreateAdminToken());

        var wsClient = CreateAuthorizedWsClient(factory);
        using var wsR1 = await wsClient.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None);
        using var wsR2 = await wsClient.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None);

        await SendTextAsync(wsR1, """{"action":"subscribe","resourceId":"4108-R1"}""");
        using (await ReceiveJsonAsync(wsR1)) { }

        await SendTextAsync(wsR2, """{"action":"subscribe","resourceId":"4108-R2"}""");
        using (await ReceiveJsonAsync(wsR2)) { }

        // Failed POST (seats=4) must emit NO event
        var badPost = await http.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R1", "Invalid User", 4));
        Assert.Equal(HttpStatusCode.BadRequest, badPost.StatusCode);

        // 1. Create booking on 4108-R1 (2 seats -> 4126 remaining)
        var createRes = await http.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R1", "WS Subscriber", 2));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var created = await createRes.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);

        using (var evt1 = await ReceiveJsonAsync(wsR1))
        {
            Assert.Equal(created!.Id, evt1.RootElement.GetProperty("transactionId").GetString());
            Assert.Equal("4108-R1", evt1.RootElement.GetProperty("resourceId").GetString());
            Assert.Equal("BOOKING_CREATED", evt1.RootElement.GetProperty("eventType").GetString());
            Assert.Equal(4126, evt1.RootElement.GetProperty("remainingCapacity").GetInt32());
        }

        // 2. Update booking on 4108-R1 (2 -> 3 seats -> 4125 remaining)
        var putRes = await http.PutAsJsonAsync($"/api/bookings/{created!.Id}",
            new UpdateBookingRequest("4108-R1", "WS Subscriber", 3));
        Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);

        using (var evt2 = await ReceiveJsonAsync(wsR1))
        {
            Assert.Equal(created.Id, evt2.RootElement.GetProperty("transactionId").GetString());
            Assert.Equal("4108-R1", evt2.RootElement.GetProperty("resourceId").GetString());
            Assert.Equal("BOOKING_UPDATED", evt2.RootElement.GetProperty("eventType").GetString());
            Assert.Equal(4125, evt2.RootElement.GetProperty("remainingCapacity").GetInt32());
        }

        // 3. Cancel booking on 4108-R1 (back to 4128 remaining)
        var delRes = await http.DeleteAsync($"/api/bookings/{created.Id}");
        Assert.Equal(HttpStatusCode.OK, delRes.StatusCode);

        using (var evt3 = await ReceiveJsonAsync(wsR1))
        {
            Assert.Equal(created.Id, evt3.RootElement.GetProperty("transactionId").GetString());
            Assert.Equal("4108-R1", evt3.RootElement.GetProperty("resourceId").GetString());
            Assert.Equal("BOOKING_CANCELLED", evt3.RootElement.GetProperty("eventType").GetString());
            Assert.Equal(4128, evt3.RootElement.GetProperty("remainingCapacity").GetInt32());
        }

        // Verify R2 subscriber received NO R1 events by sending a booking on R2 and checking first event is R2
        var r2Post = await http.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R2", "R2 Guest", 1));
        Assert.Equal(HttpStatusCode.Created, r2Post.StatusCode);
        var r2Booking = await r2Post.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);

        using (var r2Evt = await ReceiveJsonAsync(wsR2))
        {
            Assert.Equal(r2Booking!.Id, r2Evt.RootElement.GetProperty("transactionId").GetString());
            Assert.Equal("4108-R2", r2Evt.RootElement.GetProperty("resourceId").GetString());
            Assert.Equal("BOOKING_CREATED", r2Evt.RootElement.GetProperty("eventType").GetString());
            Assert.Equal(4132, r2Evt.RootElement.GetProperty("remainingCapacity").GetInt32());
        }

        await wsR1.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);
        await wsR2.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);
    }

    [Fact]
    public async Task WebSocket_PlainHttpRequest_Returns400()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateFactory(capacity.Address);
        using var client = factory.CreateClient();
        TestJwtHelper.SetBearerToken(client, TestJwtHelper.CreateUserToken());

        var res = await client.GetAsync("/ws/events");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }
}

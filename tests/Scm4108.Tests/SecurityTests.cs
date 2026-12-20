extern alias BookingSvc;
extern alias CapacitySvc;

using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Scm4108.Contracts.Capacity;
using Xunit;

using BookingProgram = BookingSvc::Program;
using CreateBookingRequest = BookingSvc::Scm4108.BookingService.Models.CreateBookingRequest;
using UpdateBookingRequest = BookingSvc::Scm4108.BookingService.Models.UpdateBookingRequest;
using BookingResponse = BookingSvc::Scm4108.BookingService.Models.BookingResponse;
using BookingStatus = BookingSvc::Scm4108.BookingService.Models.BookingStatus;
using ErrorResponse = BookingSvc::Scm4108.BookingService.Models.ErrorResponse;
using CapacityConfig = CapacitySvc::Scm4108.CapacityService.Configuration.AssignmentConfig;

namespace Scm4108.Tests;

public sealed class SecurityTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static WebApplicationFactory<BookingProgram> CreateFactory(string grpcUrl) =>
        new WebApplicationFactory<BookingProgram>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("CapacityService:GrpcUrl", grpcUrl);
                TestJwtHelper.ConfigureTestJwt(builder);
            });

    [Fact]
    public async Task RestEndpoints_MissingToken_Return401Unauthorized()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateFactory(capacity.Address);
        using var client = factory.CreateClient();

        var responses = new[]
        {
            await client.GetAsync("/api/bookings"),
            await client.GetAsync("/api/bookings/BKG-12345678"),
            await client.PostAsJsonAsync("/api/bookings", new CreateBookingRequest("4108-R1", "No Auth", 1)),
            await client.PutAsJsonAsync("/api/bookings/BKG-12345678", new UpdateBookingRequest("4108-R1", "No Auth", 1)),
            await client.DeleteAsync("/api/bookings/BKG-12345678"),
            await client.PostAsync("/api/admin/reset", null)
        };

        foreach (var res in responses)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
            var err = await res.Content.ReadFromJsonAsync<ErrorResponse>(JsonOptions);
            Assert.Equal("Unauthorized", err!.Error);
        }
    }

    [Fact]
    public async Task RestEndpoints_InvalidTokens_Return401Unauthorized()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateFactory(capacity.Address);

        var badTokens = new[]
        {
            "not-a-jwt-at-all",
            TestJwtHelper.CreateToken(secretKey: TestJwtHelper.WrongSecretKey),
            TestJwtHelper.CreateToken(expiresUtc: DateTime.UtcNow.AddMinutes(-1)),
            TestJwtHelper.CreateToken(issuer: "wrong-issuer"),
            TestJwtHelper.CreateToken(audience: "wrong-audience"),
            TestJwtHelper.CreateToken(includeExpiration: false)
        };

        foreach (var token in badTokens)
        {
            using var client = factory.CreateClient();
            TestJwtHelper.SetBearerToken(client, token);

            var res = await client.GetAsync("/api/bookings");
            Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
        }
    }

    [Fact]
    public async Task RestEndpoints_TamperedSignature_Returns401Unauthorized()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateFactory(capacity.Address);
        using var client = factory.CreateClient();

        var valid = TestJwtHelper.CreateUserToken();
        var parts = valid.Split('.');
        // Escalate role claim in payload without re-signing.
        var tamperedPayload = Convert.ToBase64String(
            Encoding.UTF8.GetBytes("""{"sub":"attacker","iss":"scm-4108-auth","aud":"scm-4108-api","role":"Admin","exp":4102444800}"""))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var tampered = $"{parts[0]}.{tamperedPayload}.{parts[2]}";

        TestJwtHelper.SetBearerToken(client, tampered);
        var res = await client.GetAsync("/api/bookings");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task NonAdminUser_CanCreateAndRead_ButGets403OnPutDeleteReset_AndStateUnchanged()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateFactory(capacity.Address);

        using var userClient = factory.CreateClient();
        TestJwtHelper.SetBearerToken(userClient, TestJwtHelper.CreateUserToken("alice"));

        // Non-admin POST -> 201 Created
        var createRes = await userClient.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R1", "Alice", 2));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var created = await createRes.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);
        Assert.Equal(4126, created!.RemainingCapacity);

        // Non-admin GET -> 200 OK
        var getRes = await userClient.GetAsync($"/api/bookings/{created.Id}");
        Assert.Equal(HttpStatusCode.OK, getRes.StatusCode);

        // Non-admin PUT -> 403 Forbidden
        var putRes = await userClient.PutAsJsonAsync($"/api/bookings/{created.Id}",
            new UpdateBookingRequest("4108-R2", "Escalated", 3));
        Assert.Equal(HttpStatusCode.Forbidden, putRes.StatusCode);
        var putErr = await putRes.Content.ReadFromJsonAsync<ErrorResponse>(JsonOptions);
        Assert.Equal("Forbidden", putErr!.Error);

        // Non-admin DELETE -> 403 Forbidden
        var delRes = await userClient.DeleteAsync($"/api/bookings/{created.Id}");
        Assert.Equal(HttpStatusCode.Forbidden, delRes.StatusCode);
        var delErr = await delRes.Content.ReadFromJsonAsync<ErrorResponse>(JsonOptions);
        Assert.Equal("Forbidden", delErr!.Error);

        // Non-admin reset -> 403 Forbidden
        var resetRes = await userClient.PostAsync("/api/admin/reset", null);
        Assert.Equal(HttpStatusCode.Forbidden, resetRes.StatusCode);

        // Verify both Service A and Service B state remain completely unchanged
        var unchanged = await userClient.GetFromJsonAsync<BookingResponse>($"/api/bookings/{created.Id}", JsonOptions);
        Assert.Equal("4108-R1", unchanged!.ResourceId);
        Assert.Equal("Alice", unchanged.CustomerName);
        Assert.Equal(2, unchanged.Seats);
        Assert.Equal(BookingStatus.Active, unchanged.Status);

        var r1 = await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R1" });
        var r2 = await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R2" });
        Assert.Equal(4126, r1.RemainingCapacity);
        Assert.Equal(4133, r2.RemainingCapacity);

        // Admin PUT/DELETE/reset succeed
        using var adminClient = factory.CreateClient();
        TestJwtHelper.SetBearerToken(adminClient, TestJwtHelper.CreateAdminToken("admin-1"));

        Assert.Equal(HttpStatusCode.OK, (await adminClient.PutAsJsonAsync($"/api/bookings/{created.Id}",
            new UpdateBookingRequest("4108-R1", "Alice Admin", 3))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.DeleteAsync($"/api/bookings/{created.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.PostAsync("/api/admin/reset", null)).StatusCode);
    }

    [Fact]
    public async Task WebSocketHandshake_RejectsMissingAndInvalidTokens_AcceptsHeaderAndQueryToken()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateFactory(capacity.Address);
        using var _ = factory.CreateClient();

        // Missing token -> rejected during handshake (401)
        var unauthWs = factory.Server.CreateWebSocketClient();
        var missingEx = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await unauthWs.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None));
        Assert.Contains("401", missingEx.Message);

        // Invalid signature token -> rejected during handshake (401)
        var badSigWs = factory.Server.CreateWebSocketClient();
        badSigWs.ConfigureRequest = req =>
            req.Headers.Authorization = $"Bearer {TestJwtHelper.CreateToken(secretKey: TestJwtHelper.WrongSecretKey)}";
        var badSigEx = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await badSigWs.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None));
        Assert.Contains("401", badSigEx.Message);

        // Expired token -> rejected during handshake (401)
        var expiredWs = factory.Server.CreateWebSocketClient();
        expiredWs.ConfigureRequest = req =>
            req.Headers.Authorization = $"Bearer {TestJwtHelper.CreateToken(expiresUtc: DateTime.UtcNow.AddMinutes(-2))}";
        var expiredEx = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await expiredWs.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None));
        Assert.Contains("401", expiredEx.Message);

        // Wrong issuer -> rejected (401)
        var wrongIssWs = factory.Server.CreateWebSocketClient();
        wrongIssWs.ConfigureRequest = req =>
            req.Headers.Authorization = $"Bearer {TestJwtHelper.CreateToken(issuer: "other-issuer")}";
        var wrongIssEx = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await wrongIssWs.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None));
        Assert.Contains("401", wrongIssEx.Message);

        // Wrong audience -> rejected (401)
        var wrongAudWs = factory.Server.CreateWebSocketClient();
        wrongAudWs.ConfigureRequest = req =>
            req.Headers.Authorization = $"Bearer {TestJwtHelper.CreateToken(audience: "other-audience")}";
        var wrongAudEx = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await wrongAudWs.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None));
        Assert.Contains("401", wrongAudEx.Message);

        // Valid Authorization header -> accepted
        var headerWs = factory.Server.CreateWebSocketClient();
        headerWs.ConfigureRequest = req =>
            req.Headers.Authorization = $"Bearer {TestJwtHelper.CreateUserToken()}";
        using (var ws = await headerWs.ConnectAsync(new Uri("ws://localhost/ws/events"), CancellationToken.None))
        {
            Assert.Equal(WebSocketState.Open, ws.State);
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);
        }

        // Valid ?access_token= query parameter -> accepted
        var queryWs = factory.Server.CreateWebSocketClient();
        var token = TestJwtHelper.CreateUserToken();
        using (var ws = await queryWs.ConnectAsync(new Uri($"ws://localhost/ws/events?access_token={Uri.EscapeDataString(token)}"), CancellationToken.None))
        {
            Assert.Equal(WebSocketState.Open, ws.State);
            await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);
        }
    }

    [Fact]
    public async Task HealthAndSwagger_RemainPubliclyAccessible()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateFactory(capacity.Address);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/swagger/v1/swagger.json")).StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("too-short-secret")]
    public void JwtSettings_Load_FailsFastWhenSecretMissingOrTooShort(string badSecret)
    {
        var previous = Environment.GetEnvironmentVariable("JWT_SECRET_KEY");
        try
        {
            Environment.SetEnvironmentVariable("JWT_SECRET_KEY", null);
            var cfg = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Jwt:SecretKey"] = badSecret })
                .Build();

            Assert.Throws<InvalidOperationException>(() =>
                BookingSvc::Scm4108.BookingService.Configuration.JwtSettings.Load(cfg));
        }
        finally
        {
            Environment.SetEnvironmentVariable("JWT_SECRET_KEY", previous);
        }
    }
}

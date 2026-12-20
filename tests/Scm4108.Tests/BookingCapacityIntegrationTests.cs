extern alias BookingSvc;
extern alias CapacitySvc;

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Scm4108.Contracts.Capacity;
using Xunit;

using BookingConfig = BookingSvc::Scm4108.BookingService.Configuration.AssignmentConfig;
using BookingProgram = BookingSvc::Program;
using CreateBookingRequest = BookingSvc::Scm4108.BookingService.Models.CreateBookingRequest;
using UpdateBookingRequest = BookingSvc::Scm4108.BookingService.Models.UpdateBookingRequest;
using BookingResponse = BookingSvc::Scm4108.BookingService.Models.BookingResponse;
using BookingStatus = BookingSvc::Scm4108.BookingService.Models.BookingStatus;
using ResetResponse = BookingSvc::Scm4108.BookingService.Models.ResetResponse;
using ErrorResponse = BookingSvc::Scm4108.BookingService.Models.ErrorResponse;
using CapacityClientImpl = BookingSvc::Scm4108.BookingService.Services.CapacityClient;

using CapacityConfig = CapacitySvc::Scm4108.CapacityService.Configuration.AssignmentConfig;
using CapacityBusinessRuleConfig = CapacitySvc::Scm4108.CapacityService.Configuration.BusinessRuleConfig;
using CapacityResourceConfig = CapacitySvc::Scm4108.CapacityService.Configuration.ResourceConfig;

namespace Scm4108.Tests;

public sealed class BookingCapacityIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static WebApplicationFactory<BookingProgram> CreateBookingFactory(
        string grpcUrl,
        BookingConfig? overrideConfig = null) =>
        new WebApplicationFactory<BookingProgram>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("CapacityService:GrpcUrl", grpcUrl);
                TestJwtHelper.ConfigureTestJwt(builder);
                if (overrideConfig is not null)
                {
                    builder.ConfigureServices(services =>
                    {
                        var descriptor = services.FirstOrDefault(d => d.ServiceType == typeof(BookingConfig));
                        if (descriptor is not null) services.Remove(descriptor);
                        services.AddSingleton(overrideConfig);
                    });
                }
            });

    private static (CapacityConfig CapCfg, BookingConfig BkgCfg) CreateSmallPairedConfigs(
        int r1Capacity = 4,
        int r2Capacity = 2,
        int maxSeats = 3)
    {
        var capCfg = new CapacityConfig
        {
            StudentIdLastFour = "4107",
            AssignmentNumber = 4108,
            Project = "Events",
            ServiceA = "Booking Management",
            ServiceB = "Ticket Capacity",
            Namespace = "scm-4108",
            BusinessRule = new CapacityBusinessRuleConfig
            {
                Description = "Reserve no more than 3 seats per booking.",
                MaxSeatsPerBooking = maxSeats
            },
            Resources =
            [
                new CapacityResourceConfig { ResourceId = "4108-R1", Name = "Event Hall A", InitialCapacity = r1Capacity },
                new CapacityResourceConfig { ResourceId = "4108-R2", Name = "Event Hall B", InitialCapacity = r2Capacity }
            ]
        };

        var bkgCfg = new BookingConfig
        {
            StudentIdLastFour = "4107",
            AssignmentNumber = 4108,
            Project = "Events",
            ServiceA = "Booking Management",
            ServiceB = "Ticket Capacity",
            Namespace = "scm-4108",
            BusinessRule = new BookingSvc::Scm4108.BookingService.Configuration.BusinessRuleConfig
            {
                Description = "Reserve no more than 3 seats per booking.",
                MaxSeatsPerBooking = maxSeats
            },
            Resources =
            [
                new BookingSvc::Scm4108.BookingService.Configuration.ResourceConfig { ResourceId = "4108-R1", Name = "Event Hall A", InitialCapacity = r1Capacity },
                new BookingSvc::Scm4108.BookingService.Configuration.ResourceConfig { ResourceId = "4108-R2", Name = "Event Hall B", InitialCapacity = r2Capacity }
            ]
        };

        return (capCfg, bkgCfg);
    }

    private static HttpClient CreateAdminClient(WebApplicationFactory<BookingProgram> factory)
    {
        var client = factory.CreateClient();
        TestJwtHelper.SetBearerToken(client, TestJwtHelper.CreateAdminToken());
        return client;
    }

    [Fact]
    public async Task EndToEnd_ReserveAdjustMoveRelease_UpdatesServiceBCapacityAccurately()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateBookingFactory(capacity.Address);
        using var http = CreateAdminClient(factory);

        // POST 2 seats on 4108-R1 -> remaining 4126
        var postRes = await http.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R1", "Jordan Lee", 2));
        Assert.Equal(HttpStatusCode.Created, postRes.StatusCode);
        var created = await postRes.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);
        Assert.Equal(4126, created!.RemainingCapacity);

        var r1AfterPost = await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R1" });
        Assert.Equal(4126, r1AfterPost.RemainingCapacity);
        Assert.Equal(2, r1AfterPost.ReservedSeats);

        // PUT adjust same resource 2 -> 3 seats -> remaining 4125
        var putSameRes = await http.PutAsJsonAsync($"/api/bookings/{created.Id}",
            new UpdateBookingRequest("4108-R1", "Jordan Lee", 3));
        Assert.Equal(HttpStatusCode.OK, putSameRes.StatusCode);
        var updatedSame = await putSameRes.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);
        Assert.Equal(4125, updatedSame!.RemainingCapacity);

        // PUT move 4108-R1 -> 4108-R2 with 2 seats -> R1 restored to 4128, R2 drops to 4131
        var putMoveRes = await http.PutAsJsonAsync($"/api/bookings/{created.Id}",
            new UpdateBookingRequest("4108-R2", "Jordan Lee", 2));
        Assert.Equal(HttpStatusCode.OK, putMoveRes.StatusCode);
        var moved = await putMoveRes.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);
        Assert.Equal(4131, moved!.RemainingCapacity);

        var r1AfterMove = await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R1" });
        var r2AfterMove = await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R2" });
        Assert.Equal(4128, r1AfterMove.RemainingCapacity);
        Assert.Equal(4131, r2AfterMove.RemainingCapacity);

        // DELETE releases 4108-R2 back to 4133
        var delRes = await http.DeleteAsync($"/api/bookings/{created.Id}");
        Assert.Equal(HttpStatusCode.OK, delRes.StatusCode);
        var cancelled = await delRes.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);
        Assert.Equal(4133, cancelled!.RemainingCapacity);

        // Duplicate DELETE -> 409 Conflict, R2 stays 4133
        var dupDel = await http.DeleteAsync($"/api/bookings/{created.Id}");
        Assert.Equal(HttpStatusCode.Conflict, dupDel.StatusCode);

        var r2AfterDup = await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R2" });
        Assert.Equal(4133, r2AfterDup.RemainingCapacity);
        Assert.Equal(0, r2AfterDup.ReservedSeats);
    }

    [Fact]
    public async Task InsufficientCapacity_OnPostAndPut_Returns409_AndLeavesBothServicesUnchanged()
    {
        var (capCfg, bkgCfg) = CreateSmallPairedConfigs(r1Capacity: 4, r2Capacity: 2, maxSeats: 3);
        await using var capacity = await LiveCapacityServer.StartAsync(capCfg);
        using var factory = CreateBookingFactory(capacity.Address, bkgCfg);
        using var http = CreateAdminClient(factory);

        // Book 3 seats on R1 -> remaining 1
        var b1Res = await http.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R1", "First Guest", 3));
        Assert.Equal(HttpStatusCode.Created, b1Res.StatusCode);
        var b1 = await b1Res.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);

        // Attempt to book 2 more seats on R1 (only 1 left) -> 409 Conflict
        var overPost = await http.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R1", "Second Guest", 2));
        Assert.Equal(HttpStatusCode.Conflict, overPost.StatusCode);
        var postErr = await overPost.Content.ReadFromJsonAsync<ErrorResponse>(JsonOptions);
        Assert.Equal("InsufficientCapacity", postErr!.Error);

        // Confirm Service A still has only 1 booking and Service B R1 still has 1 remaining
        var allAfterPost = await http.GetFromJsonAsync<List<BookingResponse>>("/api/bookings", JsonOptions);
        Assert.Single(allAfterPost!);
        Assert.Equal(1, (await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R1" })).RemainingCapacity);

        // Attempt to move b1 (3 seats) to R2 (capacity 2) -> 409 Conflict, both services unchanged
        var overPut = await http.PutAsJsonAsync($"/api/bookings/{b1!.Id}",
            new UpdateBookingRequest("4108-R2", "Should Stay Unchanged", 3));
        Assert.Equal(HttpStatusCode.Conflict, overPut.StatusCode);
        var putErr = await overPut.Content.ReadFromJsonAsync<ErrorResponse>(JsonOptions);
        Assert.Equal("InsufficientCapacity", putErr!.Error);

        var b1Check = await http.GetFromJsonAsync<BookingResponse>($"/api/bookings/{b1.Id}", JsonOptions);
        Assert.Equal("4108-R1", b1Check!.ResourceId);
        Assert.Equal("First Guest", b1Check.CustomerName);
        Assert.Equal(3, b1Check.Seats);
        Assert.Equal(1, (await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R1" })).RemainingCapacity);
        Assert.Equal(2, (await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R2" })).RemainingCapacity);
    }

    [Fact]
    public async Task DuplicateRelease_DetectedByServiceB_Returns409_AndLeavesBookingActive()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateBookingFactory(capacity.Address);
        using var http = CreateAdminClient(factory);

        var postRes = await http.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R1", "Edge Case User", 2));
        var created = await postRes.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);

        // Simulate prior release directly on Service B so Service B rejects the next release as DuplicateRelease
        var directRelease = await capacity.Client.ReleaseCapacityAsync(new ReleaseCapacityRequest { BookingId = created!.Id });
        Assert.True(directRelease.Success);

        var delRes = await http.DeleteAsync($"/api/bookings/{created.Id}");
        Assert.Equal(HttpStatusCode.Conflict, delRes.StatusCode);
        var err = await delRes.Content.ReadFromJsonAsync<ErrorResponse>(JsonOptions);
        Assert.Equal("DuplicateRelease", err!.Error);

        // Service A did not report success and left its booking state untouched
        var check = await http.GetFromJsonAsync<BookingResponse>($"/api/bookings/{created.Id}", JsonOptions);
        Assert.Equal(BookingStatus.Active, check!.Status);
        Assert.Equal(4128, (await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R1" })).RemainingCapacity);
    }

    [Fact]
    public async Task UnknownResource_OnCapacityClient_MapsGrpcNotFoundTo404()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var channel = Grpc.Net.Client.GrpcChannel.ForAddress(capacity.Address);
        var typedClient = new BookingSvc::Scm4108.Contracts.Capacity.TicketCapacity.TicketCapacityClient(channel);
        var client = new CapacityClientImpl(typedClient, NullLogger<CapacityClientImpl>.Instance);

        var result = await client.GetAvailabilityAsync("4108-UNKNOWN");

        Assert.False(result.Success);
        Assert.Equal(404, result.HttpStatusCode);
        Assert.Equal("NotFound", result.ErrorCode);
    }

    [Fact]
    public async Task GrpcUnavailable_Returns503_AndLeavesBookingStateUnchanged()
    {
        var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateBookingFactory(capacity.Address);
        using var http = CreateAdminClient(factory);

        // Create one booking while Service B is online
        var initialRes = await http.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R1", "Original Guest", 2));
        Assert.Equal(HttpStatusCode.Created, initialRes.StatusCode);
        var existing = await initialRes.Content.ReadFromJsonAsync<BookingResponse>(JsonOptions);

        // Shut down Service B to simulate real gRPC failure
        await capacity.StopAsync();

        // POST fails with 503 and creates no booking
        var failedPost = await http.PostAsJsonAsync("/api/bookings",
            new CreateBookingRequest("4108-R2", "New Guest", 1));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedPost.StatusCode);

        // PUT fails with 503 and leaves existing booking untouched
        var failedPut = await http.PutAsJsonAsync($"/api/bookings/{existing!.Id}",
            new UpdateBookingRequest("4108-R3", "Updated Guest", 3));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedPut.StatusCode);

        // DELETE fails with 503 and leaves existing booking Active
        var failedDel = await http.DeleteAsync($"/api/bookings/{existing.Id}");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedDel.StatusCode);

        // Reset fails with 503 and does NOT clear Service A bookings
        var failedReset = await http.PostAsync("/api/admin/reset", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failedReset.StatusCode);

        // Verify Service A state is completely unchanged
        var all = await http.GetFromJsonAsync<List<BookingResponse>>("/api/bookings", JsonOptions);
        Assert.Single(all!);
        Assert.Equal(existing.Id, all![0].Id);
        Assert.Equal("4108-R1", all[0].ResourceId);
        Assert.Equal("Original Guest", all[0].CustomerName);
        Assert.Equal(2, all[0].Seats);
        Assert.Equal(BookingStatus.Active, all[0].Status);
    }

    [Fact]
    public async Task AdminReset_ResetsBothServiceABookingsAndServiceBCapacities()
    {
        await using var capacity = await LiveCapacityServer.StartAsync(CapacityConfig.Load());
        using var factory = CreateBookingFactory(capacity.Address);
        using var http = CreateAdminClient(factory);

        await http.PostAsJsonAsync("/api/bookings", new CreateBookingRequest("4108-R1", "Guest 1", 3));
        await http.PostAsJsonAsync("/api/bookings", new CreateBookingRequest("4108-R2", "Guest 2", 2));
        await http.PostAsJsonAsync("/api/bookings", new CreateBookingRequest("4108-R3", "Guest 3", 1));

        Assert.Equal(4125, (await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R1" })).RemainingCapacity);
        Assert.Equal(4131, (await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R2" })).RemainingCapacity);
        Assert.Equal(4137, (await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R3" })).RemainingCapacity);

        var resetRes = await http.PostAsync("/api/admin/reset", null);
        Assert.Equal(HttpStatusCode.OK, resetRes.StatusCode);

        var reset = await resetRes.Content.ReadFromJsonAsync<ResetResponse>(JsonOptions);
        Assert.NotNull(reset);
        Assert.True(reset!.BookingsCleared);
        Assert.Equal(3, reset.Resources.Count);

        // Service A bookings cleared
        var bookings = await http.GetFromJsonAsync<List<BookingResponse>>("/api/bookings", JsonOptions);
        Assert.Empty(bookings!);

        // Service B capacities restored to assignment-config.json defaults
        Assert.Equal(4128, (await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R1" })).RemainingCapacity);
        Assert.Equal(4133, (await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R2" })).RemainingCapacity);
        Assert.Equal(4138, (await capacity.Client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R3" })).RemainingCapacity);
    }
}

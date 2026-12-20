extern alias CapacitySvc;

using System.Net;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Scm4108.Contracts.Capacity;
using Xunit;

using CapacityConfig = CapacitySvc::Scm4108.CapacityService.Configuration.AssignmentConfig;
using CapacityStoreImpl = CapacitySvc::Scm4108.CapacityService.Services.CapacityStore;
using CapacityGrpcImpl = CapacitySvc::Scm4108.CapacityService.Services.CapacityGrpcService;

namespace Scm4108.Tests;

public sealed class CapacityGrpcIntegrationTests : IAsyncLifetime
{
    private WebApplication? _app;
    private GrpcChannel? _channel;
    private TicketCapacity.TicketCapacityClient? _client;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0, listenOptions =>
            {
                listenOptions.Protocols = HttpProtocols.Http2;
            });
        });

        var config = CapacityConfig.Load();
        builder.Services.AddSingleton(config);
        builder.Services.AddSingleton<CapacityStoreImpl>();
        builder.Services.AddGrpc();

        _app = builder.Build();
        _app.MapGrpcService<CapacityGrpcImpl>();
        await _app.StartAsync();

        var address = _app.Urls.Single();
        _channel = GrpcChannel.ForAddress(address);
        _client = new TicketCapacity.TicketCapacityClient(_channel);
    }

    public async Task DisposeAsync()
    {
        _channel?.Dispose();
        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }

    [Fact]
    public async Task GrpcLifecycle_GetReserveAdjustReleaseDuplicateAndReset_WorksOverHttp2()
    {
        // Initial availability matches assignment-config.json
        var initial = await _client!.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R1" });
        Assert.Equal("4108-R1", initial.ResourceId);
        Assert.Equal(4128, initial.InitialCapacity);
        Assert.Equal(0, initial.ReservedSeats);
        Assert.Equal(4128, initial.RemainingCapacity);

        // Reserve 2 seats
        var reserved = await _client.ReserveCapacityAsync(new ReserveCapacityRequest
        {
            BookingId = "grpc-b1",
            ResourceId = "4108-R1",
            Seats = 2
        });
        Assert.True(reserved.Success);
        Assert.Equal(4126, reserved.RemainingCapacity);

        // Adjust 2 -> 3 seats
        var adjusted = await _client.AdjustCapacityAsync(new AdjustCapacityRequest
        {
            BookingId = "grpc-b1",
            ResourceId = "4108-R1",
            NewSeats = 3
        });
        Assert.True(adjusted.Success);
        Assert.Equal(4125, adjusted.RemainingCapacity);

        // Adjust to 4 seats -> InvalidArgument, state unchanged
        var invalidAdjust = await Assert.ThrowsAsync<RpcException>(() =>
            _client.AdjustCapacityAsync(new AdjustCapacityRequest
            {
                BookingId = "grpc-b1",
                ResourceId = "4108-R1",
                NewSeats = 4
            }).ResponseAsync);
        Assert.Equal(StatusCode.InvalidArgument, invalidAdjust.StatusCode);

        var afterInvalid = await _client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R1" });
        Assert.Equal(4125, afterInvalid.RemainingCapacity);

        // Release
        var released = await _client.ReleaseCapacityAsync(new ReleaseCapacityRequest { BookingId = "grpc-b1" });
        Assert.True(released.Success);
        Assert.Equal(4128, released.RemainingCapacity);

        // Duplicate release -> FailedPrecondition, state unchanged
        var dupRelease = await Assert.ThrowsAsync<RpcException>(() =>
            _client.ReleaseCapacityAsync(new ReleaseCapacityRequest { BookingId = "grpc-b1" }).ResponseAsync);
        Assert.Equal(StatusCode.FailedPrecondition, dupRelease.StatusCode);

        var afterDup = await _client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R1" });
        Assert.Equal(4128, afterDup.RemainingCapacity);

        // Reserve again and reset
        await _client.ReserveCapacityAsync(new ReserveCapacityRequest
        {
            BookingId = "grpc-b2",
            ResourceId = "4108-R2",
            Seats = 3
        });
        var reset = await _client.ResetCapacityAsync(new ResetCapacityRequest());
        Assert.True(reset.Success);
        Assert.Equal(3, reset.Resources.Count);

        var r2AfterReset = await _client.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R2" });
        Assert.Equal(4133, r2AfterReset.RemainingCapacity);
        Assert.Equal(0, r2AfterReset.ReservedSeats);
    }

    [Fact]
    public async Task Grpc_InvalidResourceAndMissingBooking_ReturnNotFound()
    {
        var unknownResource = await Assert.ThrowsAsync<RpcException>(() =>
            _client!.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R999" }).ResponseAsync);
        Assert.Equal(StatusCode.NotFound, unknownResource.StatusCode);

        var unknownBooking = await Assert.ThrowsAsync<RpcException>(() =>
            _client!.ReleaseCapacityAsync(new ReleaseCapacityRequest { BookingId = "does-not-exist" }).ResponseAsync);
        Assert.Equal(StatusCode.NotFound, unknownBooking.StatusCode);
    }

    [Fact]
    public async Task Grpc_ReserveOverMaxSeats_ReturnsInvalidArgument()
    {
        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            _client!.ReserveCapacityAsync(new ReserveCapacityRequest
            {
                BookingId = "grpc-over-limit",
                ResourceId = "4108-R3",
                Seats = 4
            }).ResponseAsync);
        Assert.Equal(StatusCode.InvalidArgument, ex.StatusCode);

        var r3 = await _client!.GetAvailabilityAsync(new GetAvailabilityRequest { ResourceId = "4108-R3" });
        Assert.Equal(4138, r3.RemainingCapacity);
    }
}

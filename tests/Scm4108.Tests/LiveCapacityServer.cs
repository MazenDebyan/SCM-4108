extern alias CapacitySvc;

using System.Net;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Scm4108.Contracts.Capacity;

using CapacityConfig = CapacitySvc::Scm4108.CapacityService.Configuration.AssignmentConfig;
using CapacityStoreImpl = CapacitySvc::Scm4108.CapacityService.Services.CapacityStore;
using CapacityGrpcImpl = CapacitySvc::Scm4108.CapacityService.Services.CapacityGrpcService;

namespace Scm4108.Tests;

/// <summary>
/// Starts a real loopback HTTP/2 gRPC instance of Service B on an ephemeral port for integration tests.
/// </summary>
public sealed class LiveCapacityServer : IAsyncDisposable
{
    private WebApplication? _app;
    private GrpcChannel? _channel;
    private bool _stopped;

    public string Address { get; private set; } = string.Empty;
    public TicketCapacity.TicketCapacityClient Client { get; private set; } = null!;

    public static async Task<LiveCapacityServer> StartAsync(CapacityConfig config)
    {
        var server = new LiveCapacityServer();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0, listenOptions =>
            {
                listenOptions.Protocols = HttpProtocols.Http2;
            });
        });

        builder.Services.AddSingleton(config);
        builder.Services.AddSingleton<CapacityStoreImpl>();
        builder.Services.AddGrpc();

        server._app = builder.Build();
        server._app.MapGrpcService<CapacityGrpcImpl>();
        await server._app.StartAsync();

        server.Address = server._app.Urls.Single();
        server._channel = GrpcChannel.ForAddress(server.Address);
        server.Client = new TicketCapacity.TicketCapacityClient(server._channel);
        return server;
    }

    public async Task StopAsync()
    {
        if (_stopped) return;
        _stopped = true;

        _channel?.Dispose();
        _channel = null;

        if (_app is not null)
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            _app = null;
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());
}

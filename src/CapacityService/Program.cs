using Microsoft.AspNetCore.Server.Kestrel.Core;
using Scm4108.CapacityService.Configuration;
using Scm4108.CapacityService.Services;

var builder = WebApplication.CreateBuilder(args);

var grpcPortRaw = Environment.GetEnvironmentVariable("CAPACITY_GRPC_PORT");
var grpcPort = int.TryParse(grpcPortRaw, out var parsedPort) ? parsedPort : 50051;

// Expose internal gRPC over HTTP/2 (h2c) only when no explicit ASPNETCORE_URLS override is supplied.
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(grpcPort, listenOptions =>
        {
            listenOptions.Protocols = HttpProtocols.Http2;
        });
    });
}

var assignmentConfig = AssignmentConfig.Load();
builder.Services.AddSingleton(assignmentConfig);
builder.Services.AddSingleton<CapacityStore>();
builder.Services.AddGrpc();

var app = builder.Build();

app.Logger.LogInformation(
    "Starting {ServiceB} (Assignment N={AssignmentNumber}, Project={Project}, MaxSeats={MaxSeats}, Resources={Resources}) on gRPC port {Port}",
    assignmentConfig.ServiceB,
    assignmentConfig.AssignmentNumber,
    assignmentConfig.Project,
    assignmentConfig.BusinessRule.MaxSeatsPerBooking,
    string.Join(", ", assignmentConfig.Resources.Select(r => $"{r.ResourceId}:{r.InitialCapacity}")),
    grpcPort);

app.MapGrpcService<CapacityGrpcService>();
app.MapGet("/", () => "SCM-4108 Ticket Capacity Service (gRPC HTTP/2). Use a gRPC client.");

app.Run();

// Exposed for WebApplicationFactory/integration testing.
public partial class Program;

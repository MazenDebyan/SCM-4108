using System.Reflection;
using System.Text.Json.Serialization;
using CoreWCF;
using CoreWCF.Configuration;
using CoreWCF.Description;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.OpenApi.Models;
using Scm4108.BookingService.Configuration;
using Scm4108.BookingService.Models;
using Scm4108.BookingService.Services;
using Scm4108.BookingService.Soap;
using Scm4108.BookingService.Swagger;
using Scm4108.Contracts.Capacity;

var builder = WebApplication.CreateBuilder(args);

var httpPortRaw = Environment.GetEnvironmentVariable("BOOKING_HTTP_PORT");
var httpPort = int.TryParse(httpPortRaw, out var parsedHttpPort) ? parsedHttpPort : 8080;

var soapPortRaw = Environment.GetEnvironmentVariable("BOOKING_SOAP_PORT");
var soapPort = int.TryParse(soapPortRaw, out var parsedSoapPort) ? parsedSoapPort : 8081;

var capacityGrpcUrl = Environment.GetEnvironmentVariable("CAPACITY_GRPC_URL");
if (string.IsNullOrWhiteSpace(capacityGrpcUrl))
{
    capacityGrpcUrl = builder.Configuration["CapacityService:GrpcUrl"] ?? "http://localhost:50051";
}

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.AllowSynchronousIO = true;
        options.ListenAnyIP(httpPort, listenOptions =>
        {
            listenOptions.Protocols = HttpProtocols.Http1;
        });
        if (soapPort != httpPort)
        {
            options.ListenAnyIP(soapPort, listenOptions =>
            {
                listenOptions.Protocols = HttpProtocols.Http1;
            });
        }
    });
}

var assignmentConfig = AssignmentConfig.Load();
builder.Services.AddSingleton(assignmentConfig);
builder.Services.AddSingleton<BookingStore>();
builder.Services.AddSingleton<BookingWebSocketHub>();

builder.Services.AddGrpcClient<TicketCapacity.TicketCapacityClient>(options =>
{
    options.Address = new Uri(capacityGrpcUrl);
});
builder.Services.AddScoped<CapacityClient>();

builder.Services.AddServiceModelServices();
builder.Services.AddServiceModelMetadata();
builder.Services.AddSingleton<IServiceBehavior, UseRequestHeadersForMetadataAddressBehavior>();
builder.Services.AddTransient<AvailabilitySoapService>();

builder.Services.AddRouting(options => options.LowercaseUrls = true);

builder.Services
    .AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
    })
    .ConfigureApiBehaviorOptions(options =>
    {
        options.InvalidModelStateResponseFactory = context =>
        {
            var errors = context.ModelState.Values
                .SelectMany(v => v.Errors)
                .Select(e => string.IsNullOrWhiteSpace(e.ErrorMessage) ? "Invalid input." : e.ErrorMessage);
            var message = string.Join(" ", errors);
            return new BadRequestObjectResult(new ErrorResponse("ValidationError", message, StatusCodes.Status400BadRequest));
        };
    });

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = $"SCM-{assignmentConfig.AssignmentNumber} {assignmentConfig.ServiceA} API",
        Version = "v1",
        Description = $"REST API for the {assignmentConfig.Project} project (Assignment N={assignmentConfig.AssignmentNumber}). " +
                      $"Business rule: {assignmentConfig.BusinessRule.Description}"
    });

    options.SchemaFilter<BookingSchemaExamplesFilter>();
    options.OperationFilter<BookingOperationExamplesFilter>();

    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);
    if (File.Exists(xmlPath))
    {
        options.IncludeXmlComments(xmlPath);
    }
});

var app = builder.Build();

app.Logger.LogInformation(
    "Starting {ServiceA} (Assignment N={AssignmentNumber}, Project={Project}, MaxSeats={MaxSeats}, Resources={Resources}) on HTTP/1.1 :{HttpPort}, internal SOAP :{SoapPort} -> gRPC {GrpcUrl}",
    assignmentConfig.ServiceA,
    assignmentConfig.AssignmentNumber,
    assignmentConfig.Project,
    assignmentConfig.BusinessRule.MaxSeatsPerBooking,
    string.Join(", ", assignmentConfig.Resources.Select(r => $"{r.ResourceId}:{r.InitialCapacity}")),
    httpPort,
    soapPort,
    capacityGrpcUrl);

// Enforce that SOAP stays on its internal port (allow TestServer LocalPort == 0 for integration tests).
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/soap", StringComparison.OrdinalIgnoreCase))
    {
        var localPort = context.Connection.LocalPort;
        if (localPort != 0 && soapPort != httpPort && localPort != soapPort)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsync("SOAP endpoint is internal-only.");
            return;
        }
    }

    await next();
});

app.UseServiceModel(serviceBuilder =>
{
    serviceBuilder.AddService<AvailabilitySoapService>(options =>
    {
        options.BaseAddresses.Add(new Uri($"http://localhost:{soapPort}"));
        options.DebugBehavior.IncludeExceptionDetailInFaults = false;
    });
    serviceBuilder.AddServiceEndpoint<AvailabilitySoapService, IAvailabilitySoapService>(
        new BasicHttpBinding(),
        "/soap/availability");

    var metadataBehavior = app.Services.GetRequiredService<ServiceMetadataBehavior>();
    metadataBehavior.HttpGetEnabled = true;
});

app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", $"SCM-{assignmentConfig.AssignmentNumber} Booking API v1");
    options.RoutePrefix = "swagger";
});

app.UseWebSockets();

app.Map("/ws/events", async (HttpContext context, BookingWebSocketHub hub) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        await context.Response.WriteAsync("WebSocket connection expected.");
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    await hub.HandleConnectionAsync(socket, context.RequestAborted);
});

app.MapGet("/health", (AssignmentConfig cfg) => Results.Ok(new
{
    status = "healthy",
    service = cfg.ServiceA,
    assignmentNumber = cfg.AssignmentNumber,
    project = cfg.Project
}));

app.MapControllers();

app.Run();

// Exposed for WebApplicationFactory/integration testing.
public partial class Program;

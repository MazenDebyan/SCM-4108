using System.Reflection;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.OpenApi.Models;
using Scm4108.BookingService.Configuration;
using Scm4108.BookingService.Models;
using Scm4108.BookingService.Services;
using Scm4108.BookingService.Swagger;
using Scm4108.Contracts.Capacity;

var builder = WebApplication.CreateBuilder(args);

var httpPortRaw = Environment.GetEnvironmentVariable("BOOKING_HTTP_PORT");
var httpPort = int.TryParse(httpPortRaw, out var parsedHttpPort) ? parsedHttpPort : 8080;

var capacityGrpcUrl = Environment.GetEnvironmentVariable("CAPACITY_GRPC_URL");
if (string.IsNullOrWhiteSpace(capacityGrpcUrl))
{
    capacityGrpcUrl = builder.Configuration["CapacityService:GrpcUrl"] ?? "http://localhost:50051";
}

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    builder.WebHost.ConfigureKestrel(options =>
    {
        options.ListenAnyIP(httpPort, listenOptions =>
        {
            listenOptions.Protocols = HttpProtocols.Http1;
        });
    });
}

var assignmentConfig = AssignmentConfig.Load();
builder.Services.AddSingleton(assignmentConfig);
builder.Services.AddSingleton<BookingStore>();

builder.Services.AddGrpcClient<TicketCapacity.TicketCapacityClient>(options =>
{
    options.Address = new Uri(capacityGrpcUrl);
});
builder.Services.AddScoped<CapacityClient>();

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
    "Starting {ServiceA} (Assignment N={AssignmentNumber}, Project={Project}, MaxSeats={MaxSeats}, Resources={Resources}) on HTTP/1.1 port {Port} -> gRPC {GrpcUrl}",
    assignmentConfig.ServiceA,
    assignmentConfig.AssignmentNumber,
    assignmentConfig.Project,
    assignmentConfig.BusinessRule.MaxSeatsPerBooking,
    string.Join(", ", assignmentConfig.Resources.Select(r => $"{r.ResourceId}:{r.InitialCapacity}")),
    httpPort,
    capacityGrpcUrl);

app.UseSwagger();
app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint("/swagger/v1/swagger.json", $"SCM-{assignmentConfig.AssignmentNumber} Booking API v1");
    options.RoutePrefix = "swagger";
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

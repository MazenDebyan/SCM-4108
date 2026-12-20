using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using CoreWCF;
using CoreWCF.Configuration;
using CoreWCF.Description;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.IdentityModel.Tokens;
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
var jwtSettings = JwtSettings.Load(builder.Configuration);
builder.Services.AddSingleton(assignmentConfig);
builder.Services.AddSingleton(jwtSettings);
builder.Services.AddSingleton<BookingStore>();
builder.Services.AddSingleton<BookingWebSocketHub>();

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.MapInboundClaims = true;
        options.RequireHttpsMetadata = false; // Local/internal HTTP only per assignment guidance.
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(jwtSettings.GetSigningKeyBytes()),
            ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
            ValidateIssuer = true,
            ValidIssuer = jwtSettings.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtSettings.Audience,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            RequireSignedTokens = true,
            ClockSkew = TimeSpan.Zero
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                // Allow ?access_token= query parameter only for WebSocket handshake requests
                // when clients cannot send an Authorization header.
                if (context.Request.Path.StartsWithSegments("/ws/events", StringComparison.OrdinalIgnoreCase) &&
                    !context.Request.Headers.ContainsKey("Authorization"))
                {
                    var accessToken = context.Request.Query["access_token"];
                    if (!string.IsNullOrWhiteSpace(accessToken))
                    {
                        context.Token = accessToken;
                    }
                }

                return Task.CompletedTask;
            },
            OnChallenge = async context =>
            {
                context.HandleResponse();
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    context.Response.ContentType = "application/json";
                    var detail = string.IsNullOrWhiteSpace(context.ErrorDescription)
                        ? "A valid Bearer JWT access token is required."
                        : context.ErrorDescription;
                    var payload = JsonSerializer.Serialize(
                        new ErrorResponse("Unauthorized", detail, StatusCodes.Status401Unauthorized),
                        new JsonSerializerOptions(JsonSerializerDefaults.Web));
                    await context.Response.WriteAsync(payload);
                }
            },
            OnForbidden = async context =>
            {
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    context.Response.ContentType = "application/json";
                    var payload = JsonSerializer.Serialize(
                        new ErrorResponse("Forbidden", "Administrator role ('Admin') is required for this operation.", StatusCodes.Status403Forbidden),
                        new JsonSerializerOptions(JsonSerializerDefaults.Web));
                    await context.Response.WriteAsync(payload);
                }
            }
        };
    });

builder.Services.AddAuthorization();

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

    var bearerScheme = new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Description = "Enter a valid HS256 JWT access token (e.g., generated via scripts/generate-token.sh). Format: Bearer {token}",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Reference = new OpenApiReference
        {
            Type = ReferenceType.SecurityScheme,
            Id = "Bearer"
        }
    };
    options.AddSecurityDefinition("Bearer", bearerScheme);
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        { bearerScheme, Array.Empty<string>() }
    });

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

app.UseAuthentication();
app.UseAuthorization();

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
}).RequireAuthorization();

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

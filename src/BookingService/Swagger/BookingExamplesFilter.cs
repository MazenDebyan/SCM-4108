using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using Scm4108.BookingService.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Scm4108.BookingService.Swagger;

/// <summary>
/// Populates request and response examples in the generated OpenAPI/Swagger specification.
/// </summary>
public sealed class BookingSchemaExamplesFilter : ISchemaFilter
{
    public void Apply(OpenApiSchema schema, SchemaFilterContext context)
    {
        if (context.Type == typeof(CreateBookingRequest))
        {
            schema.Example = new OpenApiObject
            {
                ["resourceId"] = new OpenApiString("4108-R1"),
                ["customerName"] = new OpenApiString("Alex Rivera"),
                ["seats"] = new OpenApiInteger(2)
            };
        }
        else if (context.Type == typeof(UpdateBookingRequest))
        {
            schema.Example = new OpenApiObject
            {
                ["resourceId"] = new OpenApiString("4108-R1"),
                ["customerName"] = new OpenApiString("Alex Rivera"),
                ["seats"] = new OpenApiInteger(3)
            };
        }
        else if (context.Type == typeof(BookingResponse))
        {
            schema.Example = new OpenApiObject
            {
                ["id"] = new OpenApiString("BKG-A1B2C3D4"),
                ["resourceId"] = new OpenApiString("4108-R1"),
                ["customerName"] = new OpenApiString("Alex Rivera"),
                ["seats"] = new OpenApiInteger(2),
                ["status"] = new OpenApiString("Active"),
                ["createdAtUtc"] = new OpenApiString("2026-12-20T20:00:00Z"),
                ["updatedAtUtc"] = new OpenApiString("2026-12-20T20:00:00Z"),
                ["remainingCapacity"] = new OpenApiInteger(4126),
                ["message"] = new OpenApiString("Booking created.")
            };
        }
        else if (context.Type == typeof(ResetResponse))
        {
            schema.Example = new OpenApiObject
            {
                ["message"] = new OpenApiString("Both Booking Management and Ticket Capacity services were reset to initial configuration."),
                ["bookingsCleared"] = new OpenApiBoolean(true),
                ["resources"] = new OpenApiArray
                {
                    new OpenApiObject
                    {
                        ["resourceId"] = new OpenApiString("4108-R1"),
                        ["initialCapacity"] = new OpenApiInteger(4128),
                        ["reservedSeats"] = new OpenApiInteger(0),
                        ["remainingCapacity"] = new OpenApiInteger(4128)
                    }
                }
            };
        }
        else if (context.Type == typeof(ErrorResponse))
        {
            schema.Example = new OpenApiObject
            {
                ["error"] = new OpenApiString("BusinessRuleViolation"),
                ["message"] = new OpenApiString("seats must be between 1 and 3 per booking."),
                ["statusCode"] = new OpenApiInteger(400)
            };
        }
    }
}

/// <summary>
/// Adds explicit JSON media-type examples to POST/PUT/DELETE/GET operations in OpenAPI output.
/// </summary>
public sealed class BookingOperationExamplesFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var method = context.ApiDescription.HttpMethod?.ToUpperInvariant();
        var path = context.ApiDescription.RelativePath?.ToLowerInvariant() ?? string.Empty;

        if (!path.StartsWith("api/bookings", StringComparison.Ordinal))
        {
            return;
        }

        if (method == "POST" && operation.RequestBody?.Content.TryGetValue("application/json", out var postBody) == true)
        {
            postBody.Example = new OpenApiObject
            {
                ["resourceId"] = new OpenApiString("4108-R1"),
                ["customerName"] = new OpenApiString("Alex Rivera"),
                ["seats"] = new OpenApiInteger(2)
            };
            SetResponseExample(operation, "201", new OpenApiObject
            {
                ["id"] = new OpenApiString("BKG-A1B2C3D4"),
                ["resourceId"] = new OpenApiString("4108-R1"),
                ["customerName"] = new OpenApiString("Alex Rivera"),
                ["seats"] = new OpenApiInteger(2),
                ["status"] = new OpenApiString("Active"),
                ["createdAtUtc"] = new OpenApiString("2026-12-20T20:00:00Z"),
                ["updatedAtUtc"] = new OpenApiString("2026-12-20T20:00:00Z"),
                ["remainingCapacity"] = new OpenApiInteger(4126),
                ["message"] = new OpenApiString("Booking created.")
            });
            SetResponseExample(operation, "400", new OpenApiObject
            {
                ["error"] = new OpenApiString("BusinessRuleViolation"),
                ["message"] = new OpenApiString("seats must be between 1 and 3 per booking."),
                ["statusCode"] = new OpenApiInteger(400)
            });
        }
        else if (method == "PUT" && operation.RequestBody?.Content.TryGetValue("application/json", out var putBody) == true)
        {
            putBody.Example = new OpenApiObject
            {
                ["resourceId"] = new OpenApiString("4108-R1"),
                ["customerName"] = new OpenApiString("Alex Rivera"),
                ["seats"] = new OpenApiInteger(3)
            };
            SetResponseExample(operation, "200", new OpenApiObject
            {
                ["id"] = new OpenApiString("BKG-A1B2C3D4"),
                ["resourceId"] = new OpenApiString("4108-R1"),
                ["customerName"] = new OpenApiString("Alex Rivera"),
                ["seats"] = new OpenApiInteger(3),
                ["status"] = new OpenApiString("Active"),
                ["createdAtUtc"] = new OpenApiString("2026-12-20T20:00:00Z"),
                ["updatedAtUtc"] = new OpenApiString("2026-12-20T20:05:00Z"),
                ["remainingCapacity"] = new OpenApiInteger(4125),
                ["message"] = new OpenApiString("Booking updated.")
            });
        }
        else if (method == "DELETE")
        {
            SetResponseExample(operation, "200", new OpenApiObject
            {
                ["id"] = new OpenApiString("BKG-A1B2C3D4"),
                ["resourceId"] = new OpenApiString("4108-R1"),
                ["customerName"] = new OpenApiString("Alex Rivera"),
                ["seats"] = new OpenApiInteger(3),
                ["status"] = new OpenApiString("Cancelled"),
                ["createdAtUtc"] = new OpenApiString("2026-12-20T20:00:00Z"),
                ["updatedAtUtc"] = new OpenApiString("2026-12-20T20:10:00Z"),
                ["remainingCapacity"] = new OpenApiInteger(4128),
                ["message"] = new OpenApiString("Booking cancelled.")
            });
        }
    }

    private static void SetResponseExample(OpenApiOperation operation, string statusCode, IOpenApiAny example)
    {
        if (operation.Responses.TryGetValue(statusCode, out var response) &&
            response.Content.TryGetValue("application/json", out var mediaType))
        {
            mediaType.Example = example;
        }
    }
}

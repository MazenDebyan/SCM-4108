using Grpc.Core;
using Scm4108.Contracts.Capacity;

namespace Scm4108.BookingService.Services;

public sealed record CapacityCallResult(
    bool Success,
    int HttpStatusCode,
    string ErrorCode,
    string Message,
    int RemainingCapacity = 0);

public sealed record AvailabilityCallResult(
    bool Success,
    int HttpStatusCode,
    string ErrorCode,
    string Message,
    string ResourceId = "",
    int InitialCapacity = 0,
    int ReservedSeats = 0,
    int RemainingCapacity = 0);

public sealed record ResetCallResult(
    bool Success,
    int HttpStatusCode,
    string ErrorCode,
    string Message,
    IReadOnlyList<ResourceAvailabilityDto> Resources);

public sealed record ResourceAvailabilityDto(
    string ResourceId,
    int InitialCapacity,
    int ReservedSeats,
    int RemainingCapacity);

/// <summary>
/// Typed gRPC client wrapper communicating with Service B (Ticket Capacity).
/// </summary>
public sealed class CapacityClient
{
    private static readonly TimeSpan CallTimeout = TimeSpan.FromSeconds(5);
    private readonly TicketCapacity.TicketCapacityClient _client;
    private readonly ILogger<CapacityClient> _logger;

    public CapacityClient(TicketCapacity.TicketCapacityClient client, ILogger<CapacityClient> logger)
    {
        _client = client;
        _logger = logger;
    }

    public async Task<AvailabilityCallResult> GetAvailabilityAsync(
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _client.GetAvailabilityAsync(
                new GetAvailabilityRequest { ResourceId = resourceId },
                deadline: DateTime.UtcNow.Add(CallTimeout),
                cancellationToken: cancellationToken);

            return new AvailabilityCallResult(
                true,
                StatusCodes.Status200OK,
                string.Empty,
                string.Empty,
                response.ResourceId,
                response.InitialCapacity,
                response.ReservedSeats,
                response.RemainingCapacity);
        }
        catch (RpcException ex)
        {
            var (status, code, msg) = MapRpcException(ex, "GetAvailability");
            return new AvailabilityCallResult(false, status, code, msg);
        }
    }

    public async Task<CapacityCallResult> ReserveAsync(
        string bookingId,
        string resourceId,
        int seats,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _client.ReserveCapacityAsync(
                new ReserveCapacityRequest
                {
                    BookingId = bookingId,
                    ResourceId = resourceId,
                    Seats = seats
                },
                deadline: DateTime.UtcNow.Add(CallTimeout),
                cancellationToken: cancellationToken);

            return new CapacityCallResult(
                true,
                StatusCodes.Status200OK,
                string.Empty,
                response.Message,
                response.RemainingCapacity);
        }
        catch (RpcException ex)
        {
            var (status, code, msg) = MapRpcException(ex, "ReserveCapacity");
            return new CapacityCallResult(false, status, code, msg);
        }
    }

    public async Task<CapacityCallResult> AdjustAsync(
        string bookingId,
        string targetResourceId,
        int newSeats,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _client.AdjustCapacityAsync(
                new AdjustCapacityRequest
                {
                    BookingId = bookingId,
                    ResourceId = targetResourceId,
                    NewSeats = newSeats
                },
                deadline: DateTime.UtcNow.Add(CallTimeout),
                cancellationToken: cancellationToken);

            return new CapacityCallResult(
                true,
                StatusCodes.Status200OK,
                string.Empty,
                response.Message,
                response.RemainingCapacity);
        }
        catch (RpcException ex)
        {
            var (status, code, msg) = MapRpcException(ex, "AdjustCapacity");
            return new CapacityCallResult(false, status, code, msg);
        }
    }

    public async Task<CapacityCallResult> ReleaseAsync(
        string bookingId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _client.ReleaseCapacityAsync(
                new ReleaseCapacityRequest { BookingId = bookingId },
                deadline: DateTime.UtcNow.Add(CallTimeout),
                cancellationToken: cancellationToken);

            return new CapacityCallResult(
                true,
                StatusCodes.Status200OK,
                string.Empty,
                response.Message,
                response.RemainingCapacity);
        }
        catch (RpcException ex)
        {
            var (status, code, msg) = MapRpcException(ex, "ReleaseCapacity");
            return new CapacityCallResult(false, status, code, msg);
        }
    }

    public async Task<ResetCallResult> ResetAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _client.ResetCapacityAsync(
                new ResetCapacityRequest(),
                deadline: DateTime.UtcNow.Add(CallTimeout),
                cancellationToken: cancellationToken);

            var resources = response.Resources
                .Select(r => new ResourceAvailabilityDto(
                    r.ResourceId,
                    r.InitialCapacity,
                    r.ReservedSeats,
                    r.RemainingCapacity))
                .ToList();

            return new ResetCallResult(true, StatusCodes.Status200OK, string.Empty, "Capacity reset.", resources);
        }
        catch (RpcException ex)
        {
            var (status, code, msg) = MapRpcException(ex, "ResetCapacity");
            return new ResetCallResult(false, status, code, msg, []);
        }
    }

    private (int HttpStatusCode, string ErrorCode, string Message) MapRpcException(RpcException ex, string operation)
    {
        var trailerErrorKind = ex.Trailers.FirstOrDefault(t =>
            string.Equals(t.Key, "error-kind", StringComparison.OrdinalIgnoreCase))?.Value;

        var (status, fallbackCode) = ex.StatusCode switch
        {
            StatusCode.InvalidArgument => (StatusCodes.Status400BadRequest, "InvalidCapacityRequest"),
            StatusCode.NotFound => (StatusCodes.Status404NotFound, "NotFound"),
            StatusCode.AlreadyExists => (StatusCodes.Status409Conflict, "AlreadyExists"),
            StatusCode.FailedPrecondition => (StatusCodes.Status409Conflict, "CapacityConflict"),
            StatusCode.Unavailable => (StatusCodes.Status503ServiceUnavailable, "CapacityServiceUnavailable"),
            StatusCode.DeadlineExceeded => (StatusCodes.Status503ServiceUnavailable, "CapacityServiceTimeout"),
            _ => (StatusCodes.Status503ServiceUnavailable, "CapacityServiceError")
        };

        var errorCode = !string.IsNullOrWhiteSpace(trailerErrorKind) ? trailerErrorKind : fallbackCode;
        var detail = string.IsNullOrWhiteSpace(ex.Status.Detail)
            ? $"Ticket Capacity gRPC service failed during {operation}."
            : ex.Status.Detail;

        if (status == StatusCodes.Status503ServiceUnavailable)
        {
            _logger.LogError(ex, "gRPC failure during {Operation}: {StatusCode} - {Detail}",
                operation, ex.StatusCode, detail);
            detail = $"Ticket Capacity service is unavailable ({ex.StatusCode}). No changes were applied.";
        }
        else
        {
            _logger.LogWarning("gRPC rejected {Operation}: {StatusCode} ({ErrorCode}) - {Detail}",
                operation, ex.StatusCode, errorCode, detail);
        }

        return (status, errorCode, detail);
    }
}

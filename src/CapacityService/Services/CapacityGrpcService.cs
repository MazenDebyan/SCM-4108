using Grpc.Core;
using Scm4108.CapacityService.Models;
using Scm4108.Contracts.Capacity;

namespace Scm4108.CapacityService.Services;

public sealed class CapacityGrpcService : TicketCapacity.TicketCapacityBase
{
    private readonly CapacityStore _store;
    private readonly ILogger<CapacityGrpcService> _logger;

    public CapacityGrpcService(CapacityStore store, ILogger<CapacityGrpcService> logger)
    {
        _store = store;
        _logger = logger;
    }

    public override Task<AvailabilityResponse> GetAvailability(
        GetAvailabilityRequest request,
        ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.ResourceId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "resource_id is required."));
        }

        var (found, snapshot, error) = _store.GetAvailability(request.ResourceId);
        if (!found || snapshot is null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, error));
        }

        return Task.FromResult(MapAvailability(snapshot));
    }

    public override Task<CapacityOperationResponse> ReserveCapacity(
        ReserveCapacityRequest request,
        ServerCallContext context)
    {
        var result = _store.Reserve(request.BookingId, request.ResourceId, request.Seats);
        if (!result.Success)
        {
            _logger.LogWarning("ReserveCapacity rejected for {BookingId}/{ResourceId}: {ErrorKind} - {Message}",
                request.BookingId, request.ResourceId, result.ErrorKind, result.Message);
            throw ToRpcException(result);
        }

        _logger.LogInformation("Reserved {Seats} seat(s) for {BookingId} on {ResourceId}. Remaining: {Remaining}",
            result.ReservedSeats, result.BookingId, result.ResourceId, result.RemainingCapacity);

        return Task.FromResult(MapOperation(result));
    }

    public override Task<CapacityOperationResponse> AdjustCapacity(
        AdjustCapacityRequest request,
        ServerCallContext context)
    {
        var result = _store.Adjust(request.BookingId, request.ResourceId, request.NewSeats);
        if (!result.Success)
        {
            _logger.LogWarning("AdjustCapacity rejected for {BookingId}/{ResourceId}: {ErrorKind} - {Message}",
                request.BookingId, request.ResourceId, result.ErrorKind, result.Message);
            throw ToRpcException(result);
        }

        _logger.LogInformation("Adjusted {BookingId} to {Seats} seat(s) on {ResourceId}. Remaining: {Remaining}",
            result.BookingId, result.ReservedSeats, result.ResourceId, result.RemainingCapacity);

        return Task.FromResult(MapOperation(result));
    }

    public override Task<CapacityOperationResponse> ReleaseCapacity(
        ReleaseCapacityRequest request,
        ServerCallContext context)
    {
        var result = _store.Release(request.BookingId);
        if (!result.Success)
        {
            _logger.LogWarning("ReleaseCapacity rejected for {BookingId}: {ErrorKind} - {Message}",
                request.BookingId, result.ErrorKind, result.Message);
            throw ToRpcException(result);
        }

        _logger.LogInformation("Released {BookingId} on {ResourceId}. Remaining: {Remaining}",
            result.BookingId, result.ResourceId, result.RemainingCapacity);

        return Task.FromResult(MapOperation(result));
    }

    public override Task<ResetCapacityResponse> ResetCapacity(
        ResetCapacityRequest request,
        ServerCallContext context)
    {
        var resources = _store.Reset();
        _logger.LogInformation("Capacity store reset to assignment-config.json initial values ({Count} resources).",
            resources.Count);

        var response = new ResetCapacityResponse { Success = true };
        foreach (var snapshot in resources)
        {
            response.Resources.Add(MapAvailability(snapshot));
        }

        return Task.FromResult(response);
    }

    private static AvailabilityResponse MapAvailability(ResourceSnapshot snapshot) =>
        new()
        {
            ResourceId = snapshot.ResourceId,
            InitialCapacity = snapshot.InitialCapacity,
            ReservedSeats = snapshot.ReservedSeats,
            RemainingCapacity = snapshot.RemainingCapacity
        };

    private static CapacityOperationResponse MapOperation(CapacityOperationResult result) =>
        new()
        {
            Success = true,
            Message = result.Message,
            BookingId = result.BookingId,
            ResourceId = result.ResourceId,
            ReservedSeats = result.ReservedSeats,
            RemainingCapacity = result.RemainingCapacity
        };

    private static RpcException ToRpcException(CapacityOperationResult result)
    {
        var statusCode = result.ErrorKind switch
        {
            CapacityErrorKind.InvalidArgument => StatusCode.InvalidArgument,
            CapacityErrorKind.NotFound => StatusCode.NotFound,
            CapacityErrorKind.AlreadyExists => StatusCode.AlreadyExists,
            CapacityErrorKind.InsufficientCapacity => StatusCode.FailedPrecondition,
            CapacityErrorKind.DuplicateRelease => StatusCode.FailedPrecondition,
            CapacityErrorKind.BookingReleased => StatusCode.FailedPrecondition,
            _ => StatusCode.Internal
        };

        var metadata = new Metadata
        {
            { "error-kind", result.ErrorKind.ToString() }
        };

        return new RpcException(new Status(statusCode, result.Message), metadata);
    }
}

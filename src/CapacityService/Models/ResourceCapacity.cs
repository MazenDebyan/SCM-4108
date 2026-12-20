namespace Scm4108.CapacityService.Models;

public sealed class ResourceCapacity
{
    public ResourceCapacity(string resourceId, int initialCapacity)
    {
        ResourceId = resourceId;
        InitialCapacity = initialCapacity;
        ReservedSeats = 0;
    }

    public string ResourceId { get; }
    public int InitialCapacity { get; }
    public int ReservedSeats { get; set; }
    public int RemainingCapacity => InitialCapacity - ReservedSeats;

    public ResourceSnapshot ToSnapshot() =>
        new(ResourceId, InitialCapacity, ReservedSeats, RemainingCapacity);
}

public sealed class ReservationRecord
{
    public required string BookingId { get; init; }
    public required string ResourceId { get; set; }
    public required int Seats { get; set; }
    public bool IsReleased { get; set; }
}

public sealed record ResourceSnapshot(
    string ResourceId,
    int InitialCapacity,
    int ReservedSeats,
    int RemainingCapacity);

public enum CapacityErrorKind
{
    None = 0,
    InvalidArgument,
    NotFound,
    AlreadyExists,
    InsufficientCapacity,
    DuplicateRelease,
    BookingReleased
}

public sealed record CapacityOperationResult(
    bool Success,
    CapacityErrorKind ErrorKind,
    string Message,
    string BookingId,
    string ResourceId,
    int ReservedSeats,
    int RemainingCapacity);

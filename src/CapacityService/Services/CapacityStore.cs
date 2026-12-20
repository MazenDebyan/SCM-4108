using Scm4108.CapacityService.Configuration;
using Scm4108.CapacityService.Models;

namespace Scm4108.CapacityService.Services;

/// <summary>
/// Thread-safe in-memory capacity store with reservation ledger and duplicate-release protection.
/// Seeded from the shared assignment-config.json file.
/// </summary>
public sealed class CapacityStore
{
    private readonly AssignmentConfig _config;
    private readonly object _lock = new();
    private readonly Dictionary<string, ResourceCapacity> _resources = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ReservationRecord> _reservations = new(StringComparer.Ordinal);

    public CapacityStore(AssignmentConfig config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _config.Validate();
        SeedUnsafe();
    }

    public int MaxSeatsPerBooking => _config.BusinessRule.MaxSeatsPerBooking;

    public (bool Found, ResourceSnapshot? Snapshot, string Error) GetAvailability(string resourceId)
    {
        var id = resourceId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(id))
        {
            return (false, null, "resource_id is required.");
        }

        lock (_lock)
        {
            if (!_resources.TryGetValue(id, out var resource))
            {
                return (false, null, $"Resource '{id}' was not found.");
            }

            return (true, resource.ToSnapshot(), string.Empty);
        }
    }

    public IReadOnlyList<ResourceSnapshot> GetAll()
    {
        lock (_lock)
        {
            return _resources.Values
                .OrderBy(r => r.ResourceId, StringComparer.Ordinal)
                .Select(r => r.ToSnapshot())
                .ToList();
        }
    }

    public CapacityOperationResult Reserve(string bookingId, string resourceId, int seats)
    {
        var bId = bookingId?.Trim() ?? string.Empty;
        var rId = resourceId?.Trim() ?? string.Empty;

        if (string.IsNullOrEmpty(bId))
        {
            return Fail(CapacityErrorKind.InvalidArgument, "booking_id is required.", bId, rId);
        }

        if (string.IsNullOrEmpty(rId))
        {
            return Fail(CapacityErrorKind.InvalidArgument, "resource_id is required.", bId, rId);
        }

        if (seats <= 0 || seats > _config.BusinessRule.MaxSeatsPerBooking)
        {
            return Fail(
                CapacityErrorKind.InvalidArgument,
                $"Seats must be between 1 and {_config.BusinessRule.MaxSeatsPerBooking}.",
                bId,
                rId);
        }

        lock (_lock)
        {
            if (_reservations.ContainsKey(bId))
            {
                return Fail(
                    CapacityErrorKind.AlreadyExists,
                    $"Reservation for booking '{bId}' already exists.",
                    bId,
                    rId);
            }

            if (!_resources.TryGetValue(rId, out var resource))
            {
                return Fail(CapacityErrorKind.NotFound, $"Resource '{rId}' was not found.", bId, rId);
            }

            if (resource.RemainingCapacity < seats)
            {
                return Fail(
                    CapacityErrorKind.InsufficientCapacity,
                    $"Insufficient capacity for resource '{rId}'. Requested {seats}, remaining {resource.RemainingCapacity}.",
                    bId,
                    rId,
                    resource.RemainingCapacity);
            }

            resource.ReservedSeats += seats;
            _reservations[bId] = new ReservationRecord
            {
                BookingId = bId,
                ResourceId = rId,
                Seats = seats,
                IsReleased = false
            };

            return new CapacityOperationResult(
                true,
                CapacityErrorKind.None,
                $"Reserved {seats} seat(s) for booking '{bId}' on '{rId}'.",
                bId,
                rId,
                seats,
                resource.RemainingCapacity);
        }
    }

    public CapacityOperationResult Adjust(string bookingId, string targetResourceId, int newSeats)
    {
        var bId = bookingId?.Trim() ?? string.Empty;
        var rId = targetResourceId?.Trim() ?? string.Empty;

        if (string.IsNullOrEmpty(bId))
        {
            return Fail(CapacityErrorKind.InvalidArgument, "booking_id is required.", bId, rId);
        }

        if (string.IsNullOrEmpty(rId))
        {
            return Fail(CapacityErrorKind.InvalidArgument, "resource_id is required.", bId, rId);
        }

        if (newSeats <= 0 || newSeats > _config.BusinessRule.MaxSeatsPerBooking)
        {
            return Fail(
                CapacityErrorKind.InvalidArgument,
                $"Seats must be between 1 and {_config.BusinessRule.MaxSeatsPerBooking}.",
                bId,
                rId);
        }

        lock (_lock)
        {
            if (!_reservations.TryGetValue(bId, out var reservation))
            {
                return Fail(CapacityErrorKind.NotFound, $"Reservation for booking '{bId}' was not found.", bId, rId);
            }

            if (reservation.IsReleased)
            {
                return Fail(
                    CapacityErrorKind.BookingReleased,
                    $"Reservation for booking '{bId}' has already been released and cannot be adjusted.",
                    bId,
                    reservation.ResourceId);
            }

            if (!_resources.TryGetValue(rId, out var targetResource))
            {
                return Fail(CapacityErrorKind.NotFound, $"Resource '{rId}' was not found.", bId, rId);
            }

            var currentResource = _resources[reservation.ResourceId];

            if (string.Equals(reservation.ResourceId, rId, StringComparison.Ordinal))
            {
                var delta = newSeats - reservation.Seats;
                if (delta > 0 && currentResource.RemainingCapacity < delta)
                {
                    return Fail(
                        CapacityErrorKind.InsufficientCapacity,
                        $"Insufficient capacity for resource '{rId}'. Additional {delta} seat(s) required, remaining {currentResource.RemainingCapacity}.",
                        bId,
                        rId,
                        currentResource.RemainingCapacity);
                }

                currentResource.ReservedSeats += delta;
                reservation.Seats = newSeats;
            }
            else
            {
                if (targetResource.RemainingCapacity < newSeats)
                {
                    return Fail(
                        CapacityErrorKind.InsufficientCapacity,
                        $"Insufficient capacity for target resource '{rId}'. Requested {newSeats}, remaining {targetResource.RemainingCapacity}.",
                        bId,
                        rId,
                        targetResource.RemainingCapacity);
                }

                currentResource.ReservedSeats -= reservation.Seats;
                targetResource.ReservedSeats += newSeats;
                reservation.ResourceId = rId;
                reservation.Seats = newSeats;
            }

            return new CapacityOperationResult(
                true,
                CapacityErrorKind.None,
                $"Adjusted booking '{bId}' to {newSeats} seat(s) on '{rId}'.",
                bId,
                rId,
                newSeats,
                targetResource.RemainingCapacity);
        }
    }

    public CapacityOperationResult Release(string bookingId)
    {
        var bId = bookingId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(bId))
        {
            return Fail(CapacityErrorKind.InvalidArgument, "booking_id is required.", bId, string.Empty);
        }

        lock (_lock)
        {
            if (!_reservations.TryGetValue(bId, out var reservation))
            {
                return Fail(CapacityErrorKind.NotFound, $"Reservation for booking '{bId}' was not found.", bId, string.Empty);
            }

            if (reservation.IsReleased)
            {
                var unchanged = _resources[reservation.ResourceId];
                return Fail(
                    CapacityErrorKind.DuplicateRelease,
                    $"Reservation for booking '{bId}' was already released.",
                    bId,
                    reservation.ResourceId,
                    unchanged.RemainingCapacity);
            }

            var resource = _resources[reservation.ResourceId];
            var releasedSeats = reservation.Seats;
            resource.ReservedSeats -= releasedSeats;
            reservation.IsReleased = true;

            return new CapacityOperationResult(
                true,
                CapacityErrorKind.None,
                $"Released {releasedSeats} seat(s) for booking '{bId}' from '{reservation.ResourceId}'.",
                bId,
                reservation.ResourceId,
                0,
                resource.RemainingCapacity);
        }
    }

    public IReadOnlyList<ResourceSnapshot> Reset()
    {
        lock (_lock)
        {
            SeedUnsafe();
            return _resources.Values
                .OrderBy(r => r.ResourceId, StringComparer.Ordinal)
                .Select(r => r.ToSnapshot())
                .ToList();
        }
    }

    private void SeedUnsafe()
    {
        _resources.Clear();
        _reservations.Clear();
        foreach (var item in _config.Resources)
        {
            _resources[item.ResourceId] = new ResourceCapacity(item.ResourceId, item.InitialCapacity);
        }
    }

    private static CapacityOperationResult Fail(
        CapacityErrorKind kind,
        string message,
        string bookingId,
        string resourceId,
        int remainingCapacity = 0) =>
        new(false, kind, message, bookingId, resourceId, 0, remainingCapacity);
}

using Scm4108.BookingService.Models;

namespace Scm4108.BookingService.Services;

public enum BookingStoreErrorKind
{
    None = 0,
    NotFound,
    AlreadyCancelled,
    AlreadyExists
}

public sealed record BookingStoreResult(
    bool Success,
    BookingStoreErrorKind ErrorKind,
    BookingSnapshot? Booking,
    string Message);

/// <summary>
/// Thread-safe in-memory booking store for Service A.
/// </summary>
public sealed class BookingStore
{
    private readonly object _lock = new();
    private readonly Dictionary<string, Booking> _bookings = new(StringComparer.Ordinal);

    public BookingStoreResult Create(string id, string resourceId, string customerName, int seats)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_lock)
        {
            if (_bookings.ContainsKey(id))
            {
                return new BookingStoreResult(false, BookingStoreErrorKind.AlreadyExists, null,
                    $"Booking '{id}' already exists.");
            }

            var booking = new Booking
            {
                Id = id,
                ResourceId = resourceId,
                CustomerName = customerName,
                Seats = seats,
                Status = BookingStatus.Active,
                CreatedAtUtc = now,
                UpdatedAtUtc = now
            };

            _bookings[id] = booking;
            return new BookingStoreResult(true, BookingStoreErrorKind.None, booking.ToSnapshot(), "Booking created.");
        }
    }

    public BookingSnapshot? GetById(string id)
    {
        var key = id?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        lock (_lock)
        {
            return _bookings.TryGetValue(key, out var booking) ? booking.ToSnapshot() : null;
        }
    }

    public IReadOnlyList<BookingSnapshot> GetAll()
    {
        lock (_lock)
        {
            return _bookings.Values
                .OrderBy(b => b.CreatedAtUtc)
                .Select(b => b.ToSnapshot())
                .ToList();
        }
    }

    public BookingStoreResult Update(string id, string resourceId, string customerName, int seats)
    {
        var key = id?.Trim() ?? string.Empty;
        lock (_lock)
        {
            if (!_bookings.TryGetValue(key, out var booking))
            {
                return new BookingStoreResult(false, BookingStoreErrorKind.NotFound, null,
                    $"Booking '{key}' was not found.");
            }

            if (booking.Status == BookingStatus.Cancelled)
            {
                return new BookingStoreResult(false, BookingStoreErrorKind.AlreadyCancelled, booking.ToSnapshot(),
                    $"Booking '{key}' is cancelled and cannot be updated.");
            }

            booking.ResourceId = resourceId;
            booking.CustomerName = customerName;
            booking.Seats = seats;
            booking.UpdatedAtUtc = DateTimeOffset.UtcNow;

            return new BookingStoreResult(true, BookingStoreErrorKind.None, booking.ToSnapshot(), "Booking updated.");
        }
    }

    public BookingStoreResult Cancel(string id)
    {
        var key = id?.Trim() ?? string.Empty;
        lock (_lock)
        {
            if (!_bookings.TryGetValue(key, out var booking))
            {
                return new BookingStoreResult(false, BookingStoreErrorKind.NotFound, null,
                    $"Booking '{key}' was not found.");
            }

            if (booking.Status == BookingStatus.Cancelled)
            {
                return new BookingStoreResult(false, BookingStoreErrorKind.AlreadyCancelled, booking.ToSnapshot(),
                    $"Booking '{key}' has already been cancelled.");
            }

            booking.Status = BookingStatus.Cancelled;
            booking.UpdatedAtUtc = DateTimeOffset.UtcNow;

            return new BookingStoreResult(true, BookingStoreErrorKind.None, booking.ToSnapshot(), "Booking cancelled.");
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _bookings.Clear();
        }
    }
}

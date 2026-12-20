namespace Scm4108.BookingService.Models;

public sealed record CreateBookingRequest(
    string ResourceId,
    string CustomerName,
    int Seats);

public sealed record UpdateBookingRequest(
    string ResourceId,
    string CustomerName,
    int Seats);

public sealed record BookingResponse(
    string Id,
    string ResourceId,
    string CustomerName,
    int Seats,
    BookingStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    int? RemainingCapacity = null,
    string? Message = null)
{
    public static BookingResponse FromSnapshot(
        BookingSnapshot s,
        int? remainingCapacity = null,
        string? message = null) =>
        new(s.Id, s.ResourceId, s.CustomerName, s.Seats, s.Status, s.CreatedAtUtc, s.UpdatedAtUtc, remainingCapacity, message);
}

public sealed record ResetResponse(
    string Message,
    bool BookingsCleared,
    IReadOnlyList<Scm4108.BookingService.Services.ResourceAvailabilityDto> Resources);

public sealed record ErrorResponse(
    string Error,
    string Message,
    int StatusCode);

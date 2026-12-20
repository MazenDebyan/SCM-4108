using System.Text.Json.Serialization;

namespace Scm4108.BookingService.Models;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum BookingStatus
{
    Active,
    Cancelled
}

public sealed class Booking
{
    public required string Id { get; init; }
    public required string ResourceId { get; set; }
    public required string CustomerName { get; set; }
    public required int Seats { get; set; }
    public required BookingStatus Status { get; set; }
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required DateTimeOffset UpdatedAtUtc { get; set; }

    public BookingSnapshot ToSnapshot() => new(
        Id,
        ResourceId,
        CustomerName,
        Seats,
        Status,
        CreatedAtUtc,
        UpdatedAtUtc);
}

public sealed record BookingSnapshot(
    string Id,
    string ResourceId,
    string CustomerName,
    int Seats,
    BookingStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

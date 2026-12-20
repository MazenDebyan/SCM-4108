namespace Scm4108.BookingService.Models;

public sealed record BookingEvent(
    string TransactionId,
    string ResourceId,
    string EventType,
    int RemainingCapacity,
    DateTimeOffset TimestampUtc);

public sealed record WebSocketSubscribeRequest(
    string? Action,
    string? ResourceId);

public sealed record WebSocketAckResponse(
    string Type,
    string ResourceId,
    string Message);

public sealed record WebSocketErrorResponse(
    string Type,
    string Error,
    string Message);

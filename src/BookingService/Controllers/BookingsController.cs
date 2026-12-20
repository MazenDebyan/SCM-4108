using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Scm4108.BookingService.Configuration;
using Scm4108.BookingService.Models;
using Scm4108.BookingService.Services;

namespace Scm4108.BookingService.Controllers;

[ApiController]
[Authorize]
[Route("api/[controller]")]
[Produces("application/json")]
[ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
public sealed class BookingsController : ControllerBase
{
    private readonly BookingStore _store;
    private readonly CapacityClient _capacityClient;
    private readonly BookingWebSocketHub _wsHub;
    private readonly AssignmentConfig _config;
    private readonly ILogger<BookingsController> _logger;

    public BookingsController(
        BookingStore store,
        CapacityClient capacityClient,
        BookingWebSocketHub wsHub,
        AssignmentConfig config,
        ILogger<BookingsController> logger)
    {
        _store = store;
        _capacityClient = capacityClient;
        _wsHub = wsHub;
        _config = config;
        _logger = logger;
    }

    /// <summary>
    /// Creates a new event seat booking after reserving capacity in Service B via gRPC.
    /// Maximum seats per booking is enforced from assignment-config.json (3).
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(BookingResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<BookingResponse>> Create(
        [FromBody] CreateBookingRequest request,
        CancellationToken cancellationToken)
    {
        var validationError = ValidateBookingInput(request.ResourceId, request.CustomerName, request.Seats);
        if (validationError is not null)
        {
            return BadRequest(validationError);
        }

        var id = $"BKG-{Guid.NewGuid():N}"[..12].ToUpperInvariant();
        var resourceId = request.ResourceId.Trim();
        var customerName = request.CustomerName.Trim();

        // Reserve capacity in Service B first so failed gRPC calls never create orphan bookings.
        var reserve = await _capacityClient.ReserveAsync(id, resourceId, request.Seats, cancellationToken);
        if (!reserve.Success)
        {
            return StatusCode(reserve.HttpStatusCode,
                new ErrorResponse(reserve.ErrorCode, reserve.Message, reserve.HttpStatusCode));
        }

        var result = _store.Create(id, resourceId, customerName, request.Seats);
        if (!result.Success || result.Booking is null)
        {
            // Compensating release to keep Service B consistent if local commit unexpectedly fails.
            await _capacityClient.ReleaseAsync(id, cancellationToken);
            return Conflict(new ErrorResponse("Conflict", result.Message, StatusCodes.Status409Conflict));
        }

        _logger.LogInformation(
            "Created booking {BookingId} for {ResourceId} ({Seats} seat(s)). Remaining capacity: {Remaining}.",
            result.Booking.Id, result.Booking.ResourceId, result.Booking.Seats, reserve.RemainingCapacity);

        await _wsHub.PublishAsync(
            new BookingEvent(
                result.Booking.Id,
                result.Booking.ResourceId,
                "BOOKING_CREATED",
                reserve.RemainingCapacity,
                DateTimeOffset.UtcNow),
            cancellationToken);

        var response = BookingResponse.FromSnapshot(result.Booking, reserve.RemainingCapacity, result.Message);
        return CreatedAtAction(nameof(GetById), new { id = response.Id }, response);
    }

    /// <summary>
    /// Retrieves all bookings.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<BookingResponse>), StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<BookingResponse>> GetAll()
    {
        var items = _store.GetAll()
            .Select(s => BookingResponse.FromSnapshot(s))
            .ToList();
        return Ok(items);
    }

    /// <summary>
    /// Retrieves a single booking by its identifier.
    /// </summary>
    [HttpGet("{id}")]
    [ProducesResponseType(typeof(BookingResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    public ActionResult<BookingResponse> GetById(string id)
    {
        var snapshot = _store.GetById(id);
        if (snapshot is null)
        {
            return NotFound(new ErrorResponse("NotFound", $"Booking '{id}' was not found.", StatusCodes.Status404NotFound));
        }

        return Ok(BookingResponse.FromSnapshot(snapshot));
    }

    /// <summary>
    /// Updates an active booking after adjusting its reservation in Service B via gRPC.
    /// Maximum seats per booking is enforced from assignment-config.json (3).
    /// </summary>
    [HttpPut("{id}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(BookingResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<BookingResponse>> Update(
        string id,
        [FromBody] UpdateBookingRequest request,
        CancellationToken cancellationToken)
    {
        var validationError = ValidateBookingInput(request.ResourceId, request.CustomerName, request.Seats);
        if (validationError is not null)
        {
            return BadRequest(validationError);
        }

        var existing = _store.GetById(id);
        if (existing is null)
        {
            return NotFound(new ErrorResponse("NotFound", $"Booking '{id}' was not found.", StatusCodes.Status404NotFound));
        }

        if (existing.Status == BookingStatus.Cancelled)
        {
            return Conflict(new ErrorResponse("Conflict", $"Booking '{id}' is cancelled and cannot be updated.", StatusCodes.Status409Conflict));
        }

        var targetResourceId = request.ResourceId.Trim();
        var customerName = request.CustomerName.Trim();

        // Adjust capacity in Service B first so failed adjustments leave local booking state untouched.
        var adjust = await _capacityClient.AdjustAsync(existing.Id, targetResourceId, request.Seats, cancellationToken);
        if (!adjust.Success)
        {
            return StatusCode(adjust.HttpStatusCode,
                new ErrorResponse(adjust.ErrorCode, adjust.Message, adjust.HttpStatusCode));
        }

        var result = _store.Update(existing.Id, targetResourceId, customerName, request.Seats);
        if (!result.Success || result.Booking is null)
        {
            // Compensating adjust to revert Service B if local commit failed concurrently.
            await _capacityClient.AdjustAsync(existing.Id, existing.ResourceId, existing.Seats, cancellationToken);
            return result.ErrorKind switch
            {
                BookingStoreErrorKind.NotFound => NotFound(new ErrorResponse("NotFound", result.Message, StatusCodes.Status404NotFound)),
                BookingStoreErrorKind.AlreadyCancelled => Conflict(new ErrorResponse("Conflict", result.Message, StatusCodes.Status409Conflict)),
                _ => BadRequest(new ErrorResponse("BadRequest", result.Message, StatusCodes.Status400BadRequest))
            };
        }

        _logger.LogInformation(
            "Updated booking {BookingId} to {ResourceId} ({Seats} seat(s)). Remaining capacity: {Remaining}.",
            result.Booking.Id, result.Booking.ResourceId, result.Booking.Seats, adjust.RemainingCapacity);

        await _wsHub.PublishAsync(
            new BookingEvent(
                result.Booking.Id,
                result.Booking.ResourceId,
                "BOOKING_UPDATED",
                adjust.RemainingCapacity,
                DateTimeOffset.UtcNow),
            cancellationToken);

        if (!string.Equals(existing.ResourceId, result.Booking.ResourceId, StringComparison.Ordinal))
        {
            var oldAvail = await _capacityClient.GetAvailabilityAsync(existing.ResourceId, cancellationToken);
            if (oldAvail.Success)
            {
                await _wsHub.PublishAsync(
                    new BookingEvent(
                        result.Booking.Id,
                        existing.ResourceId,
                        "BOOKING_UPDATED",
                        oldAvail.RemainingCapacity,
                        DateTimeOffset.UtcNow),
                    cancellationToken);
            }
        }

        return Ok(BookingResponse.FromSnapshot(result.Booking, adjust.RemainingCapacity, result.Message));
    }

    /// <summary>
    /// Cancels an active booking and releases its reserved capacity in Service B via gRPC.
    /// Repeating cancellation returns 409 Conflict without releasing capacity twice.
    /// </summary>
    [HttpDelete("{id}")]
    [Authorize(Roles = "Admin")]
    [ProducesResponseType(typeof(BookingResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<BookingResponse>> Cancel(string id, CancellationToken cancellationToken)
    {
        var existing = _store.GetById(id);
        if (existing is null)
        {
            return NotFound(new ErrorResponse("NotFound", $"Booking '{id}' was not found.", StatusCodes.Status404NotFound));
        }

        if (existing.Status == BookingStatus.Cancelled)
        {
            return Conflict(new ErrorResponse("Conflict", $"Booking '{id}' has already been cancelled.", StatusCodes.Status409Conflict));
        }

        // Release capacity in Service B first; prevents cancelling locally if gRPC fails or rejects duplicate release.
        var release = await _capacityClient.ReleaseAsync(existing.Id, cancellationToken);
        if (!release.Success)
        {
            return StatusCode(release.HttpStatusCode,
                new ErrorResponse(release.ErrorCode, release.Message, release.HttpStatusCode));
        }

        var result = _store.Cancel(existing.Id);
        if (!result.Success || result.Booking is null)
        {
            return result.ErrorKind switch
            {
                BookingStoreErrorKind.NotFound => NotFound(new ErrorResponse("NotFound", result.Message, StatusCodes.Status404NotFound)),
                BookingStoreErrorKind.AlreadyCancelled => Conflict(new ErrorResponse("Conflict", result.Message, StatusCodes.Status409Conflict)),
                _ => BadRequest(new ErrorResponse("BadRequest", result.Message, StatusCodes.Status400BadRequest))
            };
        }

        _logger.LogInformation(
            "Cancelled booking {BookingId} for {ResourceId}. Remaining capacity: {Remaining}.",
            result.Booking.Id, result.Booking.ResourceId, release.RemainingCapacity);

        await _wsHub.PublishAsync(
            new BookingEvent(
                result.Booking.Id,
                result.Booking.ResourceId,
                "BOOKING_CANCELLED",
                release.RemainingCapacity,
                DateTimeOffset.UtcNow),
            cancellationToken);

        return Ok(BookingResponse.FromSnapshot(result.Booking, release.RemainingCapacity, result.Message));
    }

    private ErrorResponse? ValidateBookingInput(string? resourceId, string? customerName, int seats)
    {
        var rId = resourceId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(rId))
        {
            return new ErrorResponse("ValidationError", "resourceId is required.", StatusCodes.Status400BadRequest);
        }

        if (!_config.HasResource(rId))
        {
            var validIds = string.Join(", ", _config.Resources.Select(r => r.ResourceId));
            return new ErrorResponse(
                "InvalidResource",
                $"Unknown resourceId '{rId}'. Valid resource IDs are: {validIds}.",
                StatusCodes.Status400BadRequest);
        }

        var name = customerName?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(name) || name.Length > 100)
        {
            return new ErrorResponse(
                "ValidationError",
                "customerName is required and must be at most 100 characters.",
                StatusCodes.Status400BadRequest);
        }

        var maxSeats = _config.BusinessRule.MaxSeatsPerBooking;
        if (seats < 1 || seats > maxSeats)
        {
            return new ErrorResponse(
                "BusinessRuleViolation",
                $"seats must be between 1 and {maxSeats} per booking.",
                StatusCodes.Status400BadRequest);
        }

        return null;
    }
}

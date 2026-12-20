using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Scm4108.BookingService.Models;
using Scm4108.BookingService.Services;

namespace Scm4108.BookingService.Controllers;

[ApiController]
[Authorize(Roles = "Admin")]
[Route("api/[controller]")]
[Produces("application/json")]
[ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status403Forbidden)]
public sealed class AdminController : ControllerBase
{
    private readonly BookingStore _store;
    private readonly CapacityClient _capacityClient;
    private readonly ILogger<AdminController> _logger;

    public AdminController(
        BookingStore store,
        CapacityClient capacityClient,
        ILogger<AdminController> logger)
    {
        _store = store;
        _capacityClient = capacityClient;
        _logger = logger;
    }

    /// <summary>
    /// Resets both Service B ticket capacities (via gRPC) and Service A bookings back to assignment-config.json defaults.
    /// Restricted to authenticated users with the Admin role.
    /// </summary>
    [HttpPost("reset")]
    [ProducesResponseType(typeof(ResetResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ErrorResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<ResetResponse>> Reset(CancellationToken cancellationToken)
    {
        // Reset Service B first so a gRPC failure never wipes Service A bookings out of sync.
        var reset = await _capacityClient.ResetAsync(cancellationToken);
        if (!reset.Success)
        {
            return StatusCode(reset.HttpStatusCode,
                new ErrorResponse(reset.ErrorCode, reset.Message, reset.HttpStatusCode));
        }

        _store.Clear();
        _logger.LogInformation("Reset completed for both Booking Management and Ticket Capacity services.");

        return Ok(new ResetResponse(
            "Both Booking Management and Ticket Capacity services were reset to initial configuration.",
            BookingsCleared: true,
            Resources: reset.Resources));
    }
}

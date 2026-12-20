using CoreWCF;
using Scm4108.BookingService.Services;

namespace Scm4108.BookingService.Soap;

[ServiceBehavior(IncludeExceptionDetailInFaults = false)]
public sealed class AvailabilitySoapService : IAvailabilitySoapService
{
    private readonly CapacityClient _capacityClient;
    private readonly ILogger<AvailabilitySoapService> _logger;

    public AvailabilitySoapService(
        CapacityClient capacityClient,
        ILogger<AvailabilitySoapService> logger)
    {
        _capacityClient = capacityClient;
        _logger = logger;
    }

    public async Task<AvailabilitySoapResponse> GetAvailabilityAsync(string resourceId)
    {
        var id = resourceId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(id))
        {
            throw new FaultException(
                new FaultReason("resourceId is required."),
                new FaultCode("Client"));
        }

        var result = await _capacityClient.GetAvailabilityAsync(id);
        if (!result.Success)
        {
            var faultCode = result.HttpStatusCode >= 500 ? "Server" : "Client";
            _logger.LogWarning("SOAP GetAvailability failed for {ResourceId}: {StatusCode} - {Message}",
                id, result.HttpStatusCode, result.Message);

            throw new FaultException(
                new FaultReason(result.Message),
                new FaultCode(faultCode));
        }

        return new AvailabilitySoapResponse
        {
            ResourceId = result.ResourceId,
            InitialCapacity = result.InitialCapacity,
            ReservedSeats = result.ReservedSeats,
            RemainingCapacity = result.RemainingCapacity
        };
    }
}

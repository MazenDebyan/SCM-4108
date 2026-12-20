using System.Runtime.Serialization;
using CoreWCF;

namespace Scm4108.BookingService.Soap;

[ServiceContract(Namespace = "http://scm-4108.local/events/availability")]
public interface IAvailabilitySoapService
{
    [OperationContract(
        Name = "GetAvailability",
        Action = "http://scm-4108.local/events/availability/GetAvailability",
        ReplyAction = "http://scm-4108.local/events/availability/GetAvailabilityResponse")]
    Task<AvailabilitySoapResponse> GetAvailabilityAsync(string resourceId);
}

[DataContract(Namespace = "http://scm-4108.local/events/availability")]
public sealed class AvailabilitySoapResponse
{
    [DataMember(Order = 1)]
    public string ResourceId { get; set; } = string.Empty;

    [DataMember(Order = 2)]
    public int InitialCapacity { get; set; }

    [DataMember(Order = 3)]
    public int ReservedSeats { get; set; }

    [DataMember(Order = 4)]
    public int RemainingCapacity { get; set; }
}

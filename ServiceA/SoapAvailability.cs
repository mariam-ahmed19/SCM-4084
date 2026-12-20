using CoreWCF;
using Grpc.Core;
using Microsoft.Extensions.Options;
using ServiceB;
using System.Runtime.Serialization;

namespace ServiceA;

public static class SoapNs
{
    public const string Value = "http://scm4084/enrolment";
}

[DataContract(Namespace = SoapNs.Value)]
public class AvailabilityResult
{
    [DataMember(Order = 1)] public string ResourceId { get; set; } = "";
    [DataMember(Order = 2)] public int Total { get; set; }
    [DataMember(Order = 3)] public int Available { get; set; }
}

[DataContract(Namespace = SoapNs.Value)]
public class InvalidResourceFault
{
    [DataMember(Order = 1)] public string ResourceId { get; set; } = "";
    [DataMember(Order = 2)] public string Message { get; set; } = "";
}

[ServiceContract(Namespace = SoapNs.Value)]
public interface IAvailabilityService
{
    [OperationContract(Name = "GetAvailability",
        Action = SoapNs.Value + "/GetAvailability",
        ReplyAction = SoapNs.Value + "/GetAvailabilityResponse")]
    [FaultContract(typeof(InvalidResourceFault))]
    Task<AvailabilityResult> GetAvailabilityAsync(string resourceId);
}

public class AvailabilityService : IAvailabilityService
{
    private readonly CapacityService.CapacityServiceClient _capacity;
    private readonly AssignmentOptions _opt;

    public AvailabilityService(CapacityService.CapacityServiceClient capacity, IOptions<AssignmentOptions> opt)
    {
        _capacity = capacity;
        _opt = opt.Value;
    }

    public async Task<AvailabilityResult> GetAvailabilityAsync(string resourceId)
    {
        var id = resourceId?.Trim() ?? "";
        if (id.Length == 0 || !_opt.ResourceIds.Contains(id))
        {
            var msg = $"Unknown resource ID '{id}'";
            throw new FaultException<InvalidResourceFault>(
                new InvalidResourceFault { ResourceId = id, Message = msg },
                new FaultReason(msg),
                FaultCode.CreateSenderFaultCode("InvalidResourceId", SoapNs.Value));
        }

        try
        {
            var reply = await _capacity.GetAvailabilityAsync(
                new GetRequest { ResourceId = id }, deadline: DateTime.UtcNow.AddSeconds(5));
            return new AvailabilityResult { ResourceId = reply.ResourceId, Total = reply.Total, Available = reply.Available };
        }
        catch (RpcException ex)
        {
            throw new FaultException(
                new FaultReason($"Capacity service unavailable ({ex.StatusCode})"),
                FaultCode.CreateReceiverFaultCode("CapacityServiceUnavailable", SoapNs.Value));
        }
    }
}

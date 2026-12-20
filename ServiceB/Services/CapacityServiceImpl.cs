using Grpc.Core;

namespace ServiceB.Services;

public class CapacityServiceImpl : CapacityService.CapacityServiceBase
{
    private readonly CapacityStore _store;
    public CapacityServiceImpl(CapacityStore store) => _store = store;

    public override Task<AvailabilityReply> GetAvailability(GetRequest request, ServerCallContext context)
    {
        var r = _store.Get(request.ResourceId);
        return Task.FromResult(new AvailabilityReply
        {
            ResourceId = request.ResourceId,
            Total = r.Total,
            Available = r.Available
        });
    }

    public override Task<ChangeReply> Reserve(ChangeRequest request, ServerCallContext context)
    {
        var a = _store.Reserve(request.ResourceId, request.TransactionId, request.Seats);
        return Task.FromResult(new ChangeReply { Success = true, Message = "Reserved", Available = a });
    }

    public override Task<ChangeReply> Adjust(AdjustRequest request, ServerCallContext context)
    {
        var a = _store.Adjust(request.ResourceId, request.TransactionId, request.NewSeats);
        return Task.FromResult(new ChangeReply { Success = true, Message = "Adjusted", Available = a });
    }

    public override Task<ChangeReply> Release(ReleaseRequest request, ServerCallContext context)
    {
        var a = _store.Release(request.ResourceId, request.TransactionId);
        return Task.FromResult(new ChangeReply { Success = true, Message = "Released", Available = a });
    }

    public override Task<ChangeReply> Reset(ResetRequest request, ServerCallContext context)
    {
        _store.Reset();
        return Task.FromResult(new ChangeReply { Success = true, Message = "Reset done" });
    }
}
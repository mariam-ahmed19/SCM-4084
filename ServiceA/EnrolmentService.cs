using Grpc.Core;
using Microsoft.Extensions.Options;
using ServiceB;

namespace ServiceA;

public record Outcome(int Status, string? Error = null, Enrolment? Value = null)
{
    public bool Ok => Error is null;
    public static Outcome Success(int status, Enrolment? value = null) => new(status, null, value);
    public static Outcome Fail(int status, string error) => new(status, error);
}

public class EnrolmentService
{
    private readonly CapacityService.CapacityServiceClient _capacity;
    private readonly AssignmentOptions _opt;
    private readonly SubscriptionHub _hub;
    private readonly Dictionary<string, Enrolment> _items = new();
    private readonly SemaphoreSlim _lock = new(1, 1);
    private int _seq;

    public EnrolmentService(CapacityService.CapacityServiceClient capacity, IOptions<AssignmentOptions> opt,
        SubscriptionHub hub)
    {
        _capacity = capacity;
        _opt = opt.Value;
        _hub = hub;
    }

    private static DateTime Deadline() => DateTime.UtcNow.AddSeconds(5);

    private static Outcome Unavailable(RpcException ex) =>
        Outcome.Fail(503, $"Capacity service unavailable ({ex.StatusCode}). No change was made.");

    private string? ValidateSeats(int? seats)
    {
        if (seats is null) return "seats is required";
        if (seats < 1 || seats > _opt.MaxSeatsPerEnrolment)
            return $"seats must be between 1 and {_opt.MaxSeatsPerEnrolment}";
        return null;
    }

    public async Task<Outcome> CreateAsync(CreateEnrolmentRequest req, CancellationToken ct)
    {
        var teamId = req.TeamId?.Trim();
        var resourceId = req.ResourceId?.Trim();
        if (string.IsNullOrEmpty(teamId)) return Outcome.Fail(400, "teamId is required");
        if (string.IsNullOrEmpty(resourceId)) return Outcome.Fail(400, "resourceId is required");
        if (!_opt.ResourceIds.Contains(resourceId)) return Outcome.Fail(400, $"Unknown resourceId '{resourceId}'");
        var seatsError = ValidateSeats(req.Seats);
        if (seatsError is not null) return Outcome.Fail(400, seatsError);
        var seats = req.Seats!.Value;

        await _lock.WaitAsync(ct);
        try
        {
            if (_items.Values.Any(e => e.Status == EnrolmentStatus.Active
                                       && e.ResourceId == resourceId
                                       && string.Equals(e.TeamId, teamId, StringComparison.OrdinalIgnoreCase)))
                return Outcome.Fail(409, $"Team '{teamId}' already has an active enrolment for course '{resourceId}'");

            var id = $"ENR-{_seq + 1}";
            ChangeReply reply;
            try
            {
                reply = await _capacity.ReserveAsync(
                    new ChangeRequest { ResourceId = resourceId, TransactionId = id, Seats = seats },
                    deadline: Deadline(), cancellationToken: ct);
            }
            catch (RpcException ex) { return Unavailable(ex); }

            if (!reply.Success) return Outcome.Fail(409, reply.Message);

            _seq++;
            var created = new Enrolment
            {
                Id = id, TeamId = teamId, ResourceId = resourceId, Seats = seats,
                Status = EnrolmentStatus.Active, CreatedAt = DateTime.UtcNow
            };
            _items[id] = created;
            _hub.Publish("created", id, resourceId, reply.Available);
            return Outcome.Success(201, created);
        }
        finally { _lock.Release(); }
    }

    public async Task<Outcome> GetAsync(string id, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            return _items.TryGetValue(id, out var e)
                ? Outcome.Success(200, e)
                : Outcome.Fail(404, $"Enrolment '{id}' not found");
        }
        finally { _lock.Release(); }
    }

    public async Task<List<Enrolment>> ListAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try { return _items.Values.OrderBy(e => e.CreatedAt).ToList(); }
        finally { _lock.Release(); }
    }

    public async Task<Outcome> UpdateAsync(string id, UpdateEnrolmentRequest req, CancellationToken ct)
    {
        var seatsError = ValidateSeats(req.Seats);
        if (seatsError is not null) return Outcome.Fail(400, seatsError);
        var seats = req.Seats!.Value;

        await _lock.WaitAsync(ct);
        try
        {
            if (!_items.TryGetValue(id, out var current)) return Outcome.Fail(404, $"Enrolment '{id}' not found");
            if (current.Status != EnrolmentStatus.Active)
                return Outcome.Fail(409, "A cancelled enrolment cannot be modified");
            if (current.Seats == seats) return Outcome.Success(200, current);

            ChangeReply reply;
            try
            {
                reply = await _capacity.AdjustAsync(
                    new AdjustRequest { ResourceId = current.ResourceId, TransactionId = id, NewSeats = seats },
                    deadline: Deadline(), cancellationToken: ct);
            }
            catch (RpcException ex) { return Unavailable(ex); }

            if (!reply.Success) return Outcome.Fail(409, reply.Message);

            var updated = current with { Seats = seats, UpdatedAt = DateTime.UtcNow };
            _items[id] = updated;
            _hub.Publish("updated", id, current.ResourceId, reply.Available);
            return Outcome.Success(200, updated);
        }
        finally { _lock.Release(); }
    }

    public async Task<Outcome> CancelAsync(string id, CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            if (!_items.TryGetValue(id, out var current)) return Outcome.Fail(404, $"Enrolment '{id}' not found");
            if (current.Status == EnrolmentStatus.Cancelled)
                return Outcome.Fail(409, "Enrolment is already cancelled");

            ChangeReply reply;
            try
            {
                reply = await _capacity.ReleaseAsync(
                    new ReleaseRequest { ResourceId = current.ResourceId, TransactionId = id },
                    deadline: Deadline(), cancellationToken: ct);
            }
            catch (RpcException ex) { return Unavailable(ex); }

            if (!reply.Success) return Outcome.Fail(409, reply.Message);

            _items[id] = current with { Status = EnrolmentStatus.Cancelled, UpdatedAt = DateTime.UtcNow };
            _hub.Publish("cancelled", id, current.ResourceId, reply.Available);
            return Outcome.Success(204);
        }
        finally { _lock.Release(); }
    }

    public async Task<Outcome> ResetAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            try { await _capacity.ResetAsync(new ResetRequest(), deadline: Deadline(), cancellationToken: ct); }
            catch (RpcException ex) { return Unavailable(ex); }

            _items.Clear();
            _seq = 0;
            return Outcome.Success(200);
        }
        finally { _lock.Release(); }
    }
}

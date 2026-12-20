using Grpc.Core;

namespace ServiceB;

public class CapacityStore
{
    private readonly object _lock = new();
    private readonly int _n;
    private readonly Dictionary<string, (int Total, int Available)> _resources = new();
    private readonly Dictionary<string, (string ResourceId, int Seats)> _reservations = new();

    public CapacityStore(IConfiguration config)
    {
        _n = config.GetValue<int>("N");
        Reset();
    }

    public void Reset()
    {
        lock (_lock)
        {
            _resources.Clear();
            _reservations.Clear();
            int[] totals = { 20 + _n, 25 + _n, 30 + _n };
            for (int i = 0; i < 3; i++)
                _resources[$"{_n}-R{i + 1}"] = (totals[i], totals[i]);
        }
    }

    private static RpcException Err(StatusCode code, string msg) =>
        new RpcException(new Status(code, msg));

    public (int Total, int Available) Get(string id)
    {
        lock (_lock)
        {
            if (!_resources.TryGetValue(id, out var r))
                throw Err(StatusCode.NotFound, "Resource not found");
            return r;
        }
    }

    public int Reserve(string id, string tx, int seats)
    {
        lock (_lock)
        {
            if (string.IsNullOrWhiteSpace(tx) || seats <= 0)
                throw Err(StatusCode.InvalidArgument, "Invalid transaction id or seats");
            if (!_resources.TryGetValue(id, out var r))
                throw Err(StatusCode.NotFound, "Resource not found");
            if (_reservations.ContainsKey(tx))
                throw Err(StatusCode.AlreadyExists, "Transaction already reserved");
            if (r.Available < seats)
                throw Err(StatusCode.FailedPrecondition, "Insufficient capacity");

            _resources[id] = (r.Total, r.Available - seats);
            _reservations[tx] = (id, seats);
            return r.Available - seats;
        }
    }

    public int Adjust(string id, string tx, int newSeats)
    {
        lock (_lock)
        {
            if (newSeats <= 0)
                throw Err(StatusCode.InvalidArgument, "Invalid seats");
            if (!_reservations.TryGetValue(tx, out var res) || res.ResourceId != id)
                throw Err(StatusCode.NotFound, "Reservation not found");

            var r = _resources[id];
            int diff = newSeats - res.Seats;
            if (diff > r.Available)
                throw Err(StatusCode.FailedPrecondition, "Insufficient capacity");

            _resources[id] = (r.Total, r.Available - diff);
            _reservations[tx] = (id, newSeats);
            return r.Available - diff;
        }
    }

    public int Release(string id, string tx)
    {
        lock (_lock)
        {
            if (!_reservations.TryGetValue(tx, out var res) || res.ResourceId != id)
                throw Err(StatusCode.NotFound, "Reservation not found or already released");

            var r = _resources[id];
            _resources[id] = (r.Total, r.Available + res.Seats);
            _reservations.Remove(tx);
            return r.Available + res.Seats;
        }
    }
}
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace ServiceA;

/// <summary>JSON pushed to subscribers after a successful REST create / update / cancel.</summary>
public record EnrolmentEvent(string Type, string EventType, string TransactionId, string ResourceId, int RemainingCapacity);

/// <summary>
/// Keeps the open WebSocket connections and their resource subscriptions.
///
/// Client -> server (JSON text):  {"action":"subscribe","resourceId":"4084-R1"}   (or "unsubscribe")
/// Server -> client:              {"type":"subscribed","resourceId":"4084-R1"}
///                                {"type":"error","message":"..."}
///                                {"type":"event","eventType":"created|updated|cancelled",
///                                 "transactionId":"ENR-1","resourceId":"4084-R1","remainingCapacity":4101}
///
/// Each connection has its own outbox (Channel) drained by a single writer task, because a WebSocket
/// allows only one send at a time and events can be published while an ack is being sent.
/// </summary>
public class SubscriptionHub
{
    private const int MaxMessageBytes = 4096;
    private const string Oversize = "\u0000oversize";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HashSet<string> _resourceIds;
    private readonly ILogger<SubscriptionHub> _log;
    private readonly ConcurrentDictionary<Guid, Connection> _connections = new();

    public SubscriptionHub(IOptions<AssignmentOptions> opt, ILogger<SubscriptionHub> log)
    {
        _resourceIds = new HashSet<string>(opt.Value.ResourceIds);
        _log = log;
    }

    private sealed class Connection
    {
        public Channel<string> Outbox { get; } =
            Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        public ConcurrentDictionary<string, byte> Resources { get; } = new();
    }

    /// <summary>Called by EnrolmentService after a change succeeded. Never blocks.</summary>
    public void Publish(string eventType, string transactionId, string resourceId, int remainingCapacity)
    {
        var message = JsonSerializer.Serialize(
            new EnrolmentEvent("event", eventType, transactionId, resourceId, remainingCapacity), Json);

        foreach (var conn in _connections.Values)
            if (conn.Resources.ContainsKey(resourceId))
                conn.Outbox.Writer.TryWrite(message);
    }

    public async Task HandleAsync(WebSocket socket, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var conn = new Connection();
        _connections[id] = conn;
        _log.LogInformation("WebSocket {Id} connected", id);

        var writer = WriteLoopAsync(socket, conn, ct);
        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                var text = await ReceiveTextAsync(socket, ct);
                if (text is null) break;                       // client sent a Close frame
                conn.Outbox.Writer.TryWrite(HandleMessage(conn, text));
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }
        finally
        {
            _connections.TryRemove(id, out _);
            conn.Outbox.Writer.TryComplete();
            try { await writer; } catch { }

            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "closing", CancellationToken.None); }
                catch { }
            }
            _log.LogInformation("WebSocket {Id} disconnected", id);
        }
    }

    private static async Task WriteLoopAsync(WebSocket socket, Connection conn, CancellationToken ct)
    {
        await foreach (var message in conn.Outbox.Reader.ReadAllAsync(ct))
        {
            if (socket.State is not (WebSocketState.Open or WebSocketState.CloseReceived)) break;
            var bytes = Encoding.UTF8.GetBytes(message);
            await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, ct);
        }
    }

    private static async Task<string?> ReceiveTextAsync(WebSocket socket, CancellationToken ct)
    {
        var buffer = new byte[1024];
        using var ms = new MemoryStream();
        var tooBig = false;

        while (true)
        {
            var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
            if (result.MessageType == WebSocketMessageType.Close) return null;

            if (!tooBig)
            {
                ms.Write(buffer, 0, result.Count);
                if (ms.Length > MaxMessageBytes) tooBig = true;
            }

            if (result.EndOfMessage)
                return tooBig ? Oversize : Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
        }
    }

    private string HandleMessage(Connection conn, string text)
    {
        if (text == Oversize) return Error($"Message too large (max {MaxMessageBytes} bytes)");

        JsonDocument doc;
        try { doc = JsonDocument.Parse(text); }
        catch (JsonException) { return Error("Invalid JSON"); }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Error("Message must be a JSON object");

            var action = GetString(root, "action")?.Trim();
            if (string.IsNullOrEmpty(action)) return Error("'action' is required (subscribe or unsubscribe)");

            var resourceId = GetString(root, "resourceId")?.Trim();
            if (string.IsNullOrEmpty(resourceId)) return Error("'resourceId' is required");
            if (!_resourceIds.Contains(resourceId)) return Error($"Unknown resourceId '{resourceId}'");

            switch (action.ToLowerInvariant())
            {
                case "subscribe":
                    conn.Resources[resourceId] = 0;
                    return Serialize(new { type = "subscribed", resourceId });
                case "unsubscribe":
                    conn.Resources.TryRemove(resourceId, out _);
                    return Serialize(new { type = "unsubscribed", resourceId });
                default:
                    return Error($"Unknown action '{action}'. Use subscribe or unsubscribe");
            }
        }
    }

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static string Error(string message) => Serialize(new { type = "error", message });

    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);
}

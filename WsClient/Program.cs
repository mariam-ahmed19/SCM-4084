using System.Net.WebSockets;
using System.Text;

// Console WebSocket client for Service A.
//
//   dotnet run --project WsClient -- --token <jwt> --resource 4084-R1
//
// Options:  --url ws://localhost:5001/ws   (default)
//           --token <jwt>                  (or environment variable SCM_TOKEN)
//           --resource 4084-R1             (optional: subscribes right after connecting)
//
// After connecting, everything the server sends is printed on the SAME open connection.
// Type a JSON line + Enter to send it, e.g. {"action":"subscribe","resourceId":"4084-R2"}
// Press Ctrl+C to close the connection.

string? Arg(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

var url = Arg("--url") ?? "ws://localhost:5001/ws";
var token = Arg("--token") ?? Environment.GetEnvironmentVariable("SCM_TOKEN");
var resource = Arg("--resource");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

void Log(string direction, string text) =>
    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {direction} {text}");

async Task SendAsync(ClientWebSocket ws, string text)
{
    Log("->", text);
    var bytes = Encoding.UTF8.GetBytes(text);
    await ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cts.Token);
}

using var socket = new ClientWebSocket();
if (!string.IsNullOrEmpty(token))
    socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");

try
{
    await socket.ConnectAsync(new Uri(url), cts.Token);
}
catch (Exception ex) when (ex is WebSocketException or HttpRequestException)
{
    Console.WriteLine($"Handshake failed: {ex.Message}");
    return 1;
}
Console.WriteLine($"Connected to {url}. Ctrl+C to quit.");

if (!string.IsNullOrEmpty(resource))
    await SendAsync(socket, $"{{\"action\":\"subscribe\",\"resourceId\":\"{resource}\"}}");

// Read what the user types and send it as-is (handy for showing validation errors).
_ = Task.Run(async () =>
{
    try
    {
        while (!cts.IsCancellationRequested)
        {
            var line = await Console.In.ReadLineAsync();
            if (line is null) break;                // stdin closed: keep receiving
            if (line.Length > 0) await SendAsync(socket, line);
        }
    }
    catch { }
});

var buffer = new byte[4096];
try
{
    while (socket.State == WebSocketState.Open)
    {
        using var ms = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
            ms.Write(buffer, 0, result.Count);
        } while (!result.EndOfMessage);

        if (result.MessageType == WebSocketMessageType.Close)
        {
            Console.WriteLine("Server closed the connection.");
            break;
        }
        Log("<-", Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length));
    }
}
catch (OperationCanceledException) { }
catch (WebSocketException ex) { Console.WriteLine($"Connection error: {ex.Message}"); }

if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
{
    try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); }
    catch { }
}
Console.WriteLine("Closed.");
return 0;

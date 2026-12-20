using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

var url = GetArg(args, "--url") ?? Environment.GetEnvironmentVariable("WS_URL") ?? "ws://127.0.0.1:8080/ws/events";
var resourceId = GetArg(args, "--resource") ?? "4108-R1";
var token = GetArg(args, "--token") ?? Environment.GetEnvironmentVariable("JWT_TOKEN");
var maxEventsRaw = GetArg(args, "--count");
var maxEvents = int.TryParse(maxEventsRaw, out var parsedCount) && parsedCount > 0 ? parsedCount : 0;
var timeoutSecondsRaw = GetArg(args, "--timeout");
var timeoutSeconds = int.TryParse(timeoutSecondsRaw, out var parsedTimeout) && parsedTimeout > 0 ? parsedTimeout : 0;

using var cts = timeoutSeconds > 0
    ? new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds))
    : new CancellationTokenSource();

Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

using var socket = new ClientWebSocket();
if (!string.IsNullOrWhiteSpace(token))
{
    socket.Options.SetRequestHeader("Authorization", $"Bearer {token}");
}

Console.WriteLine($"Connecting to {url} ...");
try
{
    await socket.ConnectAsync(new Uri(url), cts.Token);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"WebSocket connection failed: {ex.Message}");
    return 1;
}

Console.WriteLine("Connected.");

var subscribeJson = JsonSerializer.Serialize(new
{
    action = "subscribe",
    resourceId
});
var sendBytes = Encoding.UTF8.GetBytes(subscribeJson);
await socket.SendAsync(sendBytes, WebSocketMessageType.Text, endOfMessage: true, cts.Token);
Console.WriteLine($"Sent subscribe: {subscribeJson}");

var buffer = new byte[4096];
var eventsReceived = 0;

try
{
    while (socket.State == WebSocketState.Open && !cts.IsCancellationRequested)
    {
        using var ms = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, cts.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                Console.WriteLine($"Connection closed by server: {result.CloseStatus} {result.CloseStatusDescription}");
                return 0;
            }
            ms.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        var message = Encoding.UTF8.GetString(ms.ToArray());
        Console.WriteLine($"[{DateTimeOffset.UtcNow:O}] {message}");

        using var doc = JsonDocument.Parse(message);
        if (doc.RootElement.TryGetProperty("eventType", out _))
        {
            eventsReceived++;
            if (maxEvents > 0 && eventsReceived >= maxEvents)
            {
                Console.WriteLine($"Received {eventsReceived} event(s) on the same open connection. Closing cleanly.");
                break;
            }
        }
        else if (doc.RootElement.TryGetProperty("type", out var t) && t.GetString() == "ERROR" && maxEvents > 0)
        {
            Console.Error.WriteLine("Subscription rejected by server.");
            return 2;
        }
    }
}
catch (OperationCanceledException)
{
    Console.WriteLine(maxEvents > 0
        ? $"Timed out after receiving {eventsReceived}/{maxEvents} event(s)."
        : "Interrupted. Closing connection.");
    return maxEvents > 0 && eventsReceived < maxEvents ? 3 : 0;
}
finally
{
    if (socket.State == WebSocketState.Open)
    {
        try
        {
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", CancellationToken.None);
        }
        catch
        {
            // Ignore close errors.
        }
    }
}

return 0;

static string? GetArg(string[] args, string flag)
{
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
        {
            return args[i + 1];
        }
    }
    return null;
}

using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Scm4108.BookingService.Configuration;
using Scm4108.BookingService.Models;

namespace Scm4108.BookingService.Services;

/// <summary>
/// Manages persistent WebSocket connections, JSON resource subscriptions, and event broadcasts.
/// </summary>
public sealed class BookingWebSocketHub
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly AssignmentConfig _config;
    private readonly ILogger<BookingWebSocketHub> _logger;
    private readonly ConcurrentDictionary<Guid, ClientConnection> _clients = new();

    public BookingWebSocketHub(AssignmentConfig config, ILogger<BookingWebSocketHub> logger)
    {
        _config = config;
        _logger = logger;
    }

    public async Task HandleConnectionAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var clientId = Guid.NewGuid();
        var connection = new ClientConnection(socket);
        _clients[clientId] = connection;
        _logger.LogInformation("WebSocket client {ClientId} connected.", clientId);

        var buffer = new byte[4096];
        try
        {
            while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                using var ms = new MemoryStream();
                WebSocketReceiveResult receiveResult;
                do
                {
                    receiveResult = await socket.ReceiveAsync(buffer, cancellationToken);
                    if (receiveResult.MessageType == WebSocketMessageType.Close)
                    {
                        await CloseQuietlyAsync(socket, WebSocketCloseStatus.NormalClosure, "Closed by client");
                        return;
                    }

                    ms.Write(buffer, 0, receiveResult.Count);
                    if (ms.Length > 16384)
                    {
                        await SendJsonAsync(connection,
                            new WebSocketErrorResponse("ERROR", "PayloadTooLarge", "Subscription message exceeds 16 KB."),
                            cancellationToken);
                        await CloseQuietlyAsync(socket, WebSocketCloseStatus.MessageTooBig, "Message too big");
                        return;
                    }
                }
                while (!receiveResult.EndOfMessage);

                if (receiveResult.MessageType != WebSocketMessageType.Text)
                {
                    await SendJsonAsync(connection,
                        new WebSocketErrorResponse("ERROR", "InvalidMessageType", "Only UTF-8 JSON text messages are supported."),
                        cancellationToken);
                    continue;
                }

                var text = Encoding.UTF8.GetString(ms.ToArray());
                await ProcessMessageAsync(connection, text, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Server shutting down cleanly.
        }
        catch (WebSocketException ex)
        {
            _logger.LogWarning("WebSocket client {ClientId} disconnected abruptly: {Message}", clientId, ex.Message);
        }
        finally
        {
            _clients.TryRemove(clientId, out _);
            connection.Dispose();
            _logger.LogInformation("WebSocket client {ClientId} disconnected.", clientId);
        }
    }

    public async Task PublishAsync(BookingEvent bookingEvent, CancellationToken cancellationToken = default)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(bookingEvent, JsonOptions);
        var deadClients = new List<Guid>();

        foreach (var (clientId, connection) in _clients)
        {
            if (!connection.IsSubscribedTo(bookingEvent.ResourceId))
            {
                continue;
            }

            if (connection.Socket.State != WebSocketState.Open)
            {
                deadClients.Add(clientId);
                continue;
            }

            try
            {
                await connection.SendBytesAsync(payload, cancellationToken);
            }
            catch
            {
                deadClients.Add(clientId);
            }
        }

        foreach (var deadId in deadClients)
        {
            if (_clients.TryRemove(deadId, out var dead))
            {
                dead.Dispose();
            }
        }
    }

    private async Task ProcessMessageAsync(ClientConnection connection, string rawJson, CancellationToken cancellationToken)
    {
        WebSocketSubscribeRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<WebSocketSubscribeRequest>(rawJson, JsonOptions);
        }
        catch (JsonException)
        {
            await SendJsonAsync(connection,
                new WebSocketErrorResponse("ERROR", "InvalidJson", "Message must be valid JSON."),
                cancellationToken);
            return;
        }

        if (request is null)
        {
            await SendJsonAsync(connection,
                new WebSocketErrorResponse("ERROR", "InvalidJson", "Message body cannot be null."),
                cancellationToken);
            return;
        }

        var action = request.Action?.Trim() ?? string.Empty;
        if (!string.Equals(action, "subscribe", StringComparison.OrdinalIgnoreCase))
        {
            await SendJsonAsync(connection,
                new WebSocketErrorResponse("ERROR", "InvalidAction", "Supported action is 'subscribe'."),
                cancellationToken);
            return;
        }

        var resourceId = request.ResourceId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(resourceId))
        {
            await SendJsonAsync(connection,
                new WebSocketErrorResponse("ERROR", "ValidationError", "resourceId is required."),
                cancellationToken);
            return;
        }

        if (!_config.HasResource(resourceId))
        {
            var validIds = string.Join(", ", _config.Resources.Select(r => r.ResourceId));
            await SendJsonAsync(connection,
                new WebSocketErrorResponse("ERROR", "InvalidResource",
                    $"Unknown resourceId '{resourceId}'. Valid resource IDs are: {validIds}."),
                cancellationToken);
            return;
        }

        connection.Subscribe(resourceId);
        await SendJsonAsync(connection,
            new WebSocketAckResponse("SUBSCRIBED", resourceId, $"Subscribed to resource '{resourceId}'."),
            cancellationToken);
    }

    private static Task SendJsonAsync<T>(ClientConnection connection, T payload, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        return connection.SendBytesAsync(bytes, cancellationToken);
    }

    private static async Task CloseQuietlyAsync(WebSocket socket, WebSocketCloseStatus status, string description)
    {
        if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
        {
            try
            {
                await socket.CloseAsync(status, description, CancellationToken.None);
            }
            catch
            {
                // Ignore close failures on already dropped sockets.
            }
        }
    }

    private sealed class ClientConnection : IDisposable
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);
        private readonly ConcurrentDictionary<string, byte> _subscriptions = new(StringComparer.Ordinal);

        public ClientConnection(WebSocket socket)
        {
            Socket = socket;
        }

        public WebSocket Socket { get; }

        public void Subscribe(string resourceId) => _subscriptions[resourceId] = 0;

        public bool IsSubscribedTo(string resourceId) => _subscriptions.ContainsKey(resourceId);

        public async Task SendBytesAsync(byte[] bytes, CancellationToken cancellationToken)
        {
            await _sendLock.WaitAsync(cancellationToken);
            try
            {
                if (Socket.State == WebSocketState.Open)
                {
                    await Socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
                }
            }
            finally
            {
                _sendLock.Release();
            }
        }

        public void Dispose() => _sendLock.Dispose();
    }
}

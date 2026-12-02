using System.Buffers;
using System.Net;
using System.Net.WebSockets;
using System.Text;

namespace InterviewAssistant.Transcription.OpenAi;

/// <summary>A connected realtime text-message channel (WebSocket in production, fake in tests).</summary>
public interface IRealtimeConnection : IAsyncDisposable
{
    Task SendAsync(string json, CancellationToken ct);
    /// <summary>Next complete text message, or null when the server closed the connection.</summary>
    Task<string?> ReceiveAsync(CancellationToken ct);
    Task CloseAsync(CancellationToken ct);
}

public interface IRealtimeConnector
{
    /// <exception cref="RealtimeConnectException">Handshake failed (status code when known).</exception>
    Task<IRealtimeConnection> ConnectAsync(Uri endpoint, string apiKey, CancellationToken ct);
}

/// <summary>Connection failure. Never contains the API key.</summary>
public sealed class RealtimeConnectException(string message, HttpStatusCode? status, Exception? inner = null) : Exception(message, inner)
{
    public HttpStatusCode? Status { get; } = status;
    public bool IsAuthFailure => Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
    public bool IsRateLimited => Status == HttpStatusCode.TooManyRequests;
}

public sealed class ClientWebSocketConnector : IRealtimeConnector
{
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);

    public async Task<IRealtimeConnection> ConnectAsync(Uri endpoint, string apiKey, CancellationToken ct)
    {
        var ws = new ClientWebSocket();
        ws.Options.CollectHttpResponseDetails = true;
        ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
        ws.Options.SetRequestHeader("Authorization", "Bearer " + apiKey);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ConnectTimeout);
        try
        {
            await ws.ConnectAsync(endpoint, timeout.Token).ConfigureAwait(false);
            return new WebSocketConnection(ws);
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            var status = ws.HttpStatusCode == 0 ? (HttpStatusCode?)null : ws.HttpStatusCode;
            ws.Dispose();
            var reason = ex is OperationCanceledException ? $"timed out after {ConnectTimeout.TotalSeconds:F0}s" : status is null ? ex.Message : $"HTTP {(int)status} {status}";
            throw new RealtimeConnectException($"Could not connect to {endpoint.Host}: {reason}", status, ex);
        }
    }

    private sealed class WebSocketConnection(ClientWebSocket ws) : IRealtimeConnection
    {
        private readonly ArrayBufferWriter<byte> _message = new(16 * 1024);

        public Task SendAsync(string json, CancellationToken ct) =>
            ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);

        public async Task<string?> ReceiveAsync(CancellationToken ct)
        {
            _message.Clear();
            while (true)
            {
                var memory = _message.GetMemory(8192);
                var result = await ws.ReceiveAsync(memory, ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) return null;
                _message.Advance(result.Count);
                if (result.EndOfMessage) return Encoding.UTF8.GetString(_message.WrittenSpan);
            }
        }

        public async Task CloseAsync(CancellationToken ct)
        {
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                try { await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
            }
        }

        public ValueTask DisposeAsync()
        {
            ws.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

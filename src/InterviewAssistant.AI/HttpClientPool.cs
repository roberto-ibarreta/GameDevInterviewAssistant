using System.Collections.Concurrent;

namespace InterviewAssistant.AI;

/// <summary>
/// Long-lived HttpClients shared by all provider adapters (one per connect-timeout value), so TCP/TLS
/// connections are pooled and reused across requests. Connections are recycled every few minutes so
/// DNS changes are picked up. Overall request timeouts are enforced with cancellation tokens.
/// </summary>
public static class HttpClientPool
{
    private static readonly ConcurrentDictionary<int, HttpClient> Clients = new();

    public static HttpClient Get(int connectTimeoutSeconds) =>
        Clients.GetOrAdd(Math.Clamp(connectTimeoutSeconds, 2, 120), seconds => new HttpClient(new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(seconds),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            AutomaticDecompression = System.Net.DecompressionMethods.All,
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        });
}

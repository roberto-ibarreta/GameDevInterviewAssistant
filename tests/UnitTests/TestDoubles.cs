using System.Collections.Concurrent;
using System.Threading.Channels;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;

namespace UnitTests;

internal sealed class InMemorySettingsService(AppSettings? initial = null) : ISettingsService
{
    private AppSettings _current = (initial ?? new AppSettings()).Normalize();
    public AppSettings Current => _current;
    public event EventHandler<SettingsChangedEventArgs>? Changed;

    public Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> update, CancellationToken ct = default)
    {
        var prev = _current;
        _current = update(prev).Normalize();
        Changed?.Invoke(this, new SettingsChangedEventArgs(prev, _current));
        return Task.FromResult(_current);
    }
}

internal sealed class InMemorySessionRepository : ISessionRepository
{
    public ConcurrentDictionary<string, SessionRecord> Sessions { get; } = new();
    public ConcurrentQueue<StoredTranscriptSegment> Segments { get; } = new();
    public ConcurrentQueue<StoredSuggestion> Suggestions { get; } = new();

    public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
    public Task CreateSessionAsync(SessionRecord session, CancellationToken ct = default) { Sessions[session.Id] = session; return Task.CompletedTask; }
    public Task EndSessionAsync(string id, DateTimeOffset ended, CancellationToken ct = default) { Sessions[id] = Sessions[id] with { EndedUtc = ended }; return Task.CompletedTask; }
    public Task RenameSessionAsync(string id, string name, CancellationToken ct = default) { Sessions[id] = Sessions[id] with { Name = name }; return Task.CompletedTask; }
    /// <summary>Simulates a slow disk; the delay honours cancellation like a real write would.</summary>
    public TimeSpan SegmentDelay { get; set; }
    public async Task AddSegmentAsync(StoredTranscriptSegment s, CancellationToken ct = default)
    {
        if (SegmentDelay > TimeSpan.Zero) await Task.Delay(SegmentDelay, ct);
        Segments.Enqueue(s);
    }
    public Task AddSuggestionAsync(StoredSuggestion s, CancellationToken ct = default) { Suggestions.Enqueue(s); return Task.CompletedTask; }
    public Task<SessionRecord?> GetSessionAsync(string id, CancellationToken ct = default) => Task.FromResult(Sessions.GetValueOrDefault(id));
    public Task<IReadOnlyList<StoredTranscriptSegment>> GetSegmentsAsync(string id, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StoredTranscriptSegment>>(Segments.Where(s => s.SessionId == id).ToList());
    public Task<IReadOnlyList<StoredSuggestion>> GetSuggestionsAsync(string id, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<StoredSuggestion>>(Suggestions.Where(s => s.SessionId == id).ToList());
    public Task<IReadOnlyList<SessionSearchResult>> SearchAsync(string? q, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<SessionSearchResult>>([]);
    public Task DeleteSessionAsync(string id, CancellationToken ct = default) { Sessions.TryRemove(id, out _); return Task.CompletedTask; }
    public Task<int> PurgeOlderThanAsync(DateTimeOffset cutoff, CancellationToken ct = default) => Task.FromResult(0);
    public Task DeleteAllAsync(CancellationToken ct = default) { Sessions.Clear(); return Task.CompletedTask; }
}

internal static class EventCollector
{
    /// <summary>Reads all remaining events until the channel completes (after StopAsync).</summary>
    public static Task<List<SessionEvent>> DrainAsync(ChannelReader<SessionEvent> reader) =>
        CollectUntilAsync(reader, _ => false, TimeSpan.FromSeconds(5));

    /// <summary>Reads events until <paramref name="until"/> matches or the timeout elapses.</summary>
    public static async Task<List<SessionEvent>> CollectUntilAsync(ChannelReader<SessionEvent> reader, Func<List<SessionEvent>, bool> until, TimeSpan? timeout = null)
    {
        var list = new List<SessionEvent>();
        using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        try
        {
            while (!until(list))
            {
                var e = await reader.ReadAsync(cts.Token);
                list.Add(e);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ChannelClosedException)
        {
        }
        return list;
    }
}

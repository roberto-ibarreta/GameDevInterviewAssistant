using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Core.Abstractions;

public enum SessionKind { Live = 0, Practice = 1, MockInterview = 2, LiveCoding = 3 }

public sealed record SessionRecord(
    string Id,
    string Name,
    SessionKind Kind,
    DateTimeOffset StartedUtc,
    DateTimeOffset? EndedUtc,
    string ProviderName,
    string Model,
    string LanguageConfigJson,
    string Notes)
{
    public TimeSpan? Duration => EndedUtc is { } e ? e - StartedUtc : null;
}

public sealed record StoredTranscriptSegment(
    long Id,
    string SessionId,
    AudioChannel Channel,
    string Text,
    TimeSpan Start,
    TimeSpan End,
    DetectedLanguage Language,
    double? Confidence,
    string UtteranceId);

public sealed record StoredSuggestion(
    long Id,
    string SessionId,
    string QuestionId,
    string Question,
    QuestionCategory Category,
    string EnglishText,
    string MandarinText,
    string PinyinText,
    string ProviderName,
    string Model,
    DateTimeOffset CreatedUtc,
    LatencyMetrics Metrics)
{
    public SuggestionStatus Status { get; init; } = SuggestionStatus.Completed;
    public Conversation.DialogueType DialogueType { get; init; } = Conversation.DialogueType.TechnicalQuestion;
    public string? PromptProfileId { get; init; }
    public int? PromptVersion { get; init; }
    public AnswerLanguageMode AnswerLanguage { get; init; } = AnswerLanguageMode.Both;
    /// <summary>"Shorter version", "Alternative explanation"… null for the original answer.</summary>
    public string? Variant { get; init; }
    public DateTimeOffset? RequestedUtc { get; init; }
    public DateTimeOffset? CompletedUtc { get; init; }
    public int? InputTokens { get; init; }
    public int? OutputTokens { get; init; }
    public decimal? EstimatedCostUsd { get; init; }
    /// <summary>Failure reason (never contains secrets).</summary>
    public string? Error { get; init; }
    /// <summary>Live Coding: the suggested code (display only; never executed).</summary>
    public string? Code { get; init; }
    /// <summary>Live Coding: protocol language tag of <see cref="Code"/> (csharp, hlsl, cpp, python, gdscript).</summary>
    public string? CodeLanguage { get; init; }
}

/// <summary>Lifecycle of a stored suggestion. Only <see cref="Completed"/> means the model finished normally.</summary>
public enum SuggestionStatus
{
    Completed = 0,
    InProgress = 1,
    Cancelled = 2,
    Failed = 3,
    /// <summary>The app stopped (crash, power loss) while this suggestion was being generated.</summary>
    Interrupted = 4,
}

public sealed record LatencyMetrics(
    double? FirstTokenMs,
    double? FirstUsefulSentenceMs,
    double? CompleteMs,
    double? PinyinTotalMs);

public sealed record SessionSearchResult(SessionRecord Session, int SegmentCount, int SuggestionCount);

public interface ISessionRepository
{
    Task InitializeAsync(CancellationToken ct = default);
    Task CreateSessionAsync(SessionRecord session, CancellationToken ct = default);
    Task EndSessionAsync(string sessionId, DateTimeOffset endedUtc, CancellationToken ct = default);
    Task RenameSessionAsync(string sessionId, string newName, CancellationToken ct = default);
    Task AddSegmentAsync(StoredTranscriptSegment segment, CancellationToken ct = default);
    Task AddSuggestionAsync(StoredSuggestion suggestion, CancellationToken ct = default);

    /// <summary>
    /// Records that generation started (status <see cref="SuggestionStatus.InProgress"/>) and returns its id.
    /// Rows still in progress at the next start-up are marked <see cref="SuggestionStatus.Interrupted"/>.
    /// </summary>
    Task<long> BeginSuggestionAsync(StoredSuggestion suggestion, CancellationToken ct = default) => Task.FromResult(0L);

    /// <summary>Stores the outcome of a suggestion started with <see cref="BeginSuggestionAsync"/>.</summary>
    Task FinishSuggestionAsync(long id, StoredSuggestion final, CancellationToken ct = default) =>
        final.Status == SuggestionStatus.Completed ? AddSuggestionAsync(final, ct) : Task.CompletedTask;
    /// <summary>Stores which knowledge chunks a suggestion was grounded in (deleted with the session).</summary>
    Task SaveSuggestionSourcesAsync(long suggestionId, IReadOnlyList<Knowledge.KnowledgeSource> sources, CancellationToken ct = default) => Task.CompletedTask;
    /// <summary>Knowledge sources of every suggestion in a session, keyed by suggestion id.</summary>
    Task<IReadOnlyList<StoredSuggestionSource>> GetSuggestionSourcesAsync(string sessionId, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<StoredSuggestionSource>>([]);
    Task<SessionRecord?> GetSessionAsync(string sessionId, CancellationToken ct = default);
    Task<IReadOnlyList<StoredTranscriptSegment>> GetSegmentsAsync(string sessionId, CancellationToken ct = default);
    Task<IReadOnlyList<StoredSuggestion>> GetSuggestionsAsync(string sessionId, CancellationToken ct = default);
    /// <summary>Searches session names and transcript / suggestion text. Empty query lists all.</summary>
    Task<IReadOnlyList<SessionSearchResult>> SearchAsync(string? query, CancellationToken ct = default);
    Task DeleteSessionAsync(string sessionId, CancellationToken ct = default);
    /// <summary>Deletes sessions started before <paramref name="cutoffUtc"/>. Returns the count deleted.</summary>
    Task<int> PurgeOlderThanAsync(DateTimeOffset cutoffUtc, CancellationToken ct = default);
    /// <summary>Deletes every session and compacts the database file.</summary>
    Task DeleteAllAsync(CancellationToken ct = default);
}

/// <summary>A knowledge source recorded for a stored suggestion (title / location survive; text is not copied).</summary>
public sealed record StoredSuggestionSource(long SuggestionId, string Citation, long? ChunkId, string? DocumentId, string Title, string Collection,
    string Location, double Score, Knowledge.TrustLevel Trust);

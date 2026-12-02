using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Core.Sessions;

/// <summary>Lifecycle of a stored session (crash recovery marks unfinished sessions as interrupted).</summary>
public enum SessionStatus { Completed = 0, InProgress = 1, Interrupted = 2 }

/// <summary>User-facing metadata of a session (schema v5).</summary>
public sealed record SessionMetadata
{
    public required string SessionId { get; init; }
    public bool Favorite { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = [];
    public string? CandidateProfileId { get; init; }
    public string? JobProfileId { get; init; }
    public string Company { get; init; } = "";
    public string Role { get; init; } = "";
    public SessionStatus Status { get; init; }
    /// <summary>Technical topics (from the summary or the conversation), searchable.</summary>
    public IReadOnlyList<string> Topics { get; init; } = [];
}

public enum SessionSort { Newest = 0, Oldest = 1, Longest = 2, Shortest = 3 }

/// <summary>Filters for the session list. Only session-level rows are loaded, never whole transcripts.</summary>
public sealed record SessionQuery
{
    /// <summary>Matches title, company, role, topics, transcript text and suggestions.</summary>
    public string? Text { get; init; }
    public string? CandidateProfileId { get; init; }
    public string? JobProfileId { get; init; }
    /// <summary>Sessions containing at least one segment in this language.</summary>
    public DetectedLanguage? Language { get; init; }
    public DateTimeOffset? FromUtc { get; init; }
    public DateTimeOffset? ToUtc { get; init; }
    public SessionKind? Kind { get; init; }
    public bool FavoritesOnly { get; init; }
    public string? Tag { get; init; }
    public SessionSort Sort { get; init; }
    public int Skip { get; init; }
    public int Take { get; init; } = 50;
}

public sealed record SessionListItem(SessionRecord Session, SessionMetadata Metadata, int SegmentCount, int SuggestionCount);

public sealed record SessionPage(IReadOnlyList<SessionListItem> Items, int Total);

/// <summary>
/// A user correction layered over the original transcript. Original segments are never modified:
/// an edit either overrides one source segment or adds a user segment (from a split).
/// </summary>
public sealed record TranscriptEdit
{
    public long Id { get; init; }
    public required string SessionId { get; init; }
    /// <summary>The original segment this edit overrides; null for segments created by a split.</summary>
    public long? SourceSegmentId { get; init; }
    public AudioChannel Channel { get; init; }
    public string Text { get; init; } = "";
    public TimeSpan Start { get; init; }
    public TimeSpan End { get; init; }
    public DetectedLanguage Language { get; init; }
    public bool Removed { get; init; }
    public string Note { get; init; } = "";
    public int Revision { get; init; } = 1;
    public DateTimeOffset EditedUtc { get; init; }
    /// <summary>"edit", "merge", "split", "remove".</summary>
    public string Origin { get; init; } = "edit";
}

/// <summary>One line of the reviewed transcript: the original plus any correction.</summary>
public sealed record TranscriptLine
{
    public long? SourceSegmentId { get; init; }
    public long? EditId { get; init; }
    public AudioChannel Channel { get; init; }
    public AudioChannel OriginalChannel { get; init; }
    /// <summary>Exactly what the transcription provider produced (empty for split-created lines).</summary>
    public string OriginalText { get; init; } = "";
    public string Text { get; init; } = "";
    public TimeSpan Start { get; init; }
    public TimeSpan End { get; init; }
    public DetectedLanguage Language { get; init; }
    public double? Confidence { get; init; }
    public bool Removed { get; init; }
    public string Note { get; init; } = "";
    public int Revision { get; init; }
    public DateTimeOffset? EditedUtc { get; init; }
    public string Origin { get; init; } = "";
    public bool IsEdited => EditId is not null;
}

/// <summary>A bilingual item of a generated summary; Pinyin is computed locally when displayed / exported.</summary>
public sealed record SummaryItem(string English, string Mandarin);

public sealed record SummaryContent
{
    public SummaryItem Overview { get; init; } = new("", "");
    public IReadOnlyList<SummaryItem> Topics { get; init; } = [];
    public IReadOnlyList<SummaryItem> QuestionsAsked { get; init; } = [];
    public IReadOnlyList<SummaryItem> CandidateAnswers { get; init; } = [];
    public IReadOnlyList<SummaryItem> DiscussionPoints { get; init; } = [];
    public IReadOnlyList<SummaryItem> UnansweredQuestions { get; init; } = [];
    public IReadOnlyList<SummaryItem> KnowledgeGaps { get; init; } = [];
    public IReadOnlyList<SummaryItem> Improvements { get; init; } = [];
    public IReadOnlyList<SummaryItem> StudyTopics { get; init; } = [];
    public IReadOnlyList<SummaryItem> FollowUpNotes { get; init; } = [];
}

/// <summary>Stored post-interview summary. The generated content is kept; user edits are stored separately.</summary>
public sealed record SessionSummary
{
    public required string SessionId { get; init; }
    public SummaryContent Generated { get; init; } = new();
    /// <summary>The user's edited summary text (Markdown); null when not edited.</summary>
    public string? EditedText { get; init; }
    public string Language { get; init; } = "English";
    public string Provider { get; init; } = "";
    public string Model { get; init; } = "";
    /// <summary>"single pass" or "hierarchical (N parts)".</summary>
    public string Method { get; init; } = "";
    public DateTimeOffset CreatedUtc { get; init; }
    public DateTimeOffset UpdatedUtc { get; init; }
}

public interface ISessionLibrary
{
    Task<SessionPage> QueryAsync(SessionQuery query, CancellationToken ct = default);
    Task<SessionMetadata> GetMetadataAsync(string sessionId, CancellationToken ct = default);
    Task SaveMetadataAsync(SessionMetadata metadata, CancellationToken ct = default);
    Task<IReadOnlyList<string>> AllTagsAsync(CancellationToken ct = default);

    /// <summary>Original segments merged with their edits, ordered by time.</summary>
    Task<IReadOnlyList<TranscriptLine>> GetTranscriptAsync(string sessionId, CancellationToken ct = default);
    Task<long> SaveEditAsync(TranscriptEdit edit, CancellationToken ct = default);
    Task DeleteEditAsync(long editId, CancellationToken ct = default);
    /// <summary>Removes every correction of the session (the original transcript is untouched).</summary>
    Task ResetEditsAsync(string sessionId, CancellationToken ct = default);

    Task<SessionSummary?> GetSummaryAsync(string sessionId, CancellationToken ct = default);
    Task SaveSummaryAsync(SessionSummary summary, CancellationToken ct = default);
    Task DeleteSummaryAsync(string sessionId, CancellationToken ct = default);
}

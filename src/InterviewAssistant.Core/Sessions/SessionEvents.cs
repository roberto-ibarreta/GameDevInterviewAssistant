using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Core.Sessions;

/// <summary>Base of all session events. <see cref="CreatedTimestamp"/> lets the UI measure its own rendering latency.</summary>
public abstract record SessionEvent
{
    public long CreatedTimestamp { get; init; } = System.Diagnostics.Stopwatch.GetTimestamp();
}

public sealed record SessionStartedEvent(string SessionId, string Name, DateTimeOffset StartedUtc, bool AiAuthorized, bool TranscriptionOnly) : SessionEvent;

public sealed record SessionStoppedEvent(string SessionId, TimeSpan Duration) : SessionEvent;

public sealed record TranscriptEvent(TranscriptUpdate Update) : SessionEvent;

public sealed record QuestionDetectedEvent(DetectedQuestion Question) : SessionEvent;

/// <param name="Variant">Set for regenerated variants, e.g. "Shorter version".</param>
public sealed record AnswerStartedEvent(string AnswerId, DetectedQuestion Question, string ProviderName, string Model, AnswerLanguageMode Language, string? Variant = null) : SessionEvent
{
    /// <summary>A Live Coding suggestion: talk-track lines arrive as <see cref="AnswerLineEvent"/>s, code as <see cref="CodeUpdatedEvent"/>s.</summary>
    public bool IsCoding { get; init; }
}

/// <summary>
/// Live Coding: the code of an answer so far (the whole text each time, so the UI simply replaces it).
/// <paramref name="Language"/> is the protocol tag (csharp, hlsl, cpp, python, gdscript). Display only; never executed.
/// </summary>
public sealed record CodeUpdatedEvent(string AnswerId, string Language, string Code, bool IsComplete) : SessionEvent;

/// <summary>
/// A protocol line of an answer. <see cref="Pinyin"/> is set for completed Mandarin lines;
/// it is format-independent so the UI can re-render on settings change.
/// </summary>
public sealed record AnswerLineEvent(
    string AnswerId,
    AnswerPartKind Kind,
    AnswerLang Lang,
    int Index,
    string Text,
    bool IsComplete,
    PinyinResult? Pinyin) : SessionEvent
{
    /// <summary>The model tagged the line with the wrong language; <see cref="Lang"/> is the corrected one.</summary>
    public bool LanguageCorrected { get; init; }
}

public enum AnswerOutcome { Completed, Cancelled, Failed }

/// <param name="Usage">Token usage reported by the provider (cost only when the user entered prices).</param>
public sealed record AnswerFinishedEvent(string AnswerId, AnswerOutcome Outcome, LatencyMetrics Metrics, string? Error, LlmUsage? Usage = null) : SessionEvent;

/// <summary>Knowledge used to ground an answer (for the source inspection panel). Sent before the first answer line.</summary>
public sealed record AnswerSourcesEvent(string AnswerId, Knowledge.KnowledgeContext Knowledge) : SessionEvent;

public sealed record StatusEvent(string Component, bool Healthy, string Message) : SessionEvent
{
    /// <summary>Transcription channel this status is about (null for other components).</summary>
    public AudioChannel? Channel { get; init; }
    /// <summary>Connection state reported by the transcription provider (null for other components).</summary>
    public TranscriptionConnectionState? ConnectionState { get; init; }
}

public sealed record SessionModeChangedEvent(bool AiAuthorized, bool TranscriptionOnly, bool Paused) : SessionEvent;

/// <summary>Kinds of regenerated answers the candidate can request for an earlier question.</summary>
public enum AnswerVariant { Shorter, MoreDetail, Alternative, Clarification }

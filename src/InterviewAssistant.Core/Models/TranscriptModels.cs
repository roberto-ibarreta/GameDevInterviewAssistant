namespace InterviewAssistant.Core.Models;

/// <summary>
/// A partial or final transcription result for one utterance on one channel.
/// Providers re-emit the same <see cref="UtteranceId"/> while an utterance is in progress
/// (<see cref="IsFinal"/> = false) and exactly once more with <see cref="IsFinal"/> = true.
/// </summary>
public sealed record TranscriptUpdate(
    string UtteranceId,
    AudioChannel Channel,
    string Text,
    bool IsFinal,
    TimeSpan Start,
    TimeSpan End,
    DetectedLanguage Language,
    double? Confidence,
    string ProviderName);

/// <param name="Status">Optional sink for connection state, reconnects and latency measurements.</param>
/// <param name="Clock">Session clock used to timestamp results; providers fall back to their own if null.</param>
public sealed record TranscriptionOptions(
    TranscriptionLanguageMode LanguageMode,
    IReadOnlyList<string> VocabularyHints,
    IProgress<Abstractions.TranscriptionStatus>? Status = null,
    Abstractions.ISessionClock? Clock = null);

/// <summary>A finalized question attributed to the interviewer.</summary>
/// <param name="ParentQuestionId">For follow-ups: the question this one builds on.</param>
/// <param name="RepeatOfQuestionId">Set when the same question was already asked within the repeat window.</param>
public sealed record DetectedQuestion(
    string Id,
    string Text,
    QuestionCategory Category,
    DetectedLanguage Language,
    bool IsFollowUp,
    TimeSpan DetectedAt,
    string? ParentQuestionId = null,
    string? RepeatOfQuestionId = null)
{
    /// <summary>What kind of dialogue situation this is (technical question, introduction, closing, …).</summary>
    public Conversation.DialogueType Dialogue { get; init; } = Conversation.DialogueType.TechnicalQuestion;
}

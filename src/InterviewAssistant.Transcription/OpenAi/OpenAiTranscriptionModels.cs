namespace InterviewAssistant.Transcription.OpenAi;

/// <summary>How a model accepts domain vocabulary (only documented parameters are ever sent).</summary>
public enum VocabularyField
{
    None,
    /// <summary><c>transcription.prompt</c> as free text.</summary>
    PromptText,
    /// <summary><c>transcription.prompt</c> as a comma-separated keyword list (whisper-1).</summary>
    PromptKeywordList,
    /// <summary><c>transcription.keywords</c>: array of single-line strings.</summary>
    KeywordsArray,
}

public enum TurnDetectionPolicy
{
    /// <summary>Server-side VAD (<c>turn_detection.type = server_vad</c>) segments utterances; all audio is streamed.</summary>
    Server,
    /// <summary><c>turn_detection = null</c>; the client commits the buffer when local VAD detects the end of speech.</summary>
    LocalCommit,
}

/// <param name="UsesLanguagesArray">Model takes <c>languages: [...]</c> (several expected languages) instead of <c>language</c>.</param>
/// <param name="Verified">Capabilities confirmed in the official docs (2026-12-02); unverified entries use conservative defaults.</param>
public sealed record OpenAiTranscriptionModelInfo(
    string Id,
    VocabularyField Vocabulary,
    TurnDetectionPolicy TurnDetection,
    bool UsesLanguagesArray,
    bool Verified,
    string Notes);

/// <summary>
/// Capability table for transcription models listed in the OpenAI Realtime reference (read 2026-12-02).
/// The model id stays user-configurable; unknown ids fall back to <see cref="Unknown"/>.
/// </summary>
public static class OpenAiTranscriptionModels
{
    public static readonly IReadOnlyList<OpenAiTranscriptionModelInfo> Known =
    [
        new("gpt-4o-transcribe", VocabularyField.PromptText, TurnDetectionPolicy.Server, false, false,
            "Prompt documented. Server VAD and incremental deltas not explicitly confirmed for this model."),
        new("gpt-4o-mini-transcribe", VocabularyField.PromptText, TurnDetectionPolicy.Server, false, false,
            "As gpt-4o-transcribe; lower cost."),
        new("gpt-4o-mini-transcribe-2025-12-15", VocabularyField.PromptText, TurnDetectionPolicy.Server, false, false,
            "Dated snapshot of gpt-4o-mini-transcribe."),
        new("gpt-4o-transcribe-diarize", VocabularyField.None, TurnDetectionPolicy.Server, false, false,
            "Prompt not supported."),
        new("whisper-1", VocabularyField.PromptKeywordList, TurnDetectionPolicy.Server, false, false,
            "Prompt is a keyword list."),
        new("gpt-transcribe", VocabularyField.KeywordsArray, TurnDetectionPolicy.Server, true, false,
            "keywords + languages documented; deltas before completion documented; server VAD not explicitly confirmed."),
        new("gpt-live-transcribe", VocabularyField.KeywordsArray, TurnDetectionPolicy.LocalCommit, true, true,
            "Documented: languages + keywords, streams deltas, turn_detection must be null."),
        new("gpt-realtime-whisper", VocabularyField.None, TurnDetectionPolicy.LocalCommit, false, true,
            "Documented: no prompt, turn_detection must be null."),
    ];

    public static OpenAiTranscriptionModelInfo Unknown(string id) =>
        new(id, VocabularyField.PromptText, TurnDetectionPolicy.Server, false, false,
            "Model not in the capability table; using prompt text and server VAD.");

    public static OpenAiTranscriptionModelInfo Lookup(string id) =>
        Known.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase)) ?? Unknown(id);
}

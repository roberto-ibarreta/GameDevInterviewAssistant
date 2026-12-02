using System.Buffers;
using System.Text;
using System.Text.Json;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Transcription.OpenAi;

/// <summary>Parsed server event. Only fields used by the client are extracted.</summary>
public sealed record RealtimeServerEvent(
    string Type,
    string? ItemId = null,
    string? PreviousItemId = null,
    string? Delta = null,
    string? Transcript = null,
    int? AudioStartMs = null,
    int? AudioEndMs = null,
    string? ErrorType = null,
    string? ErrorCode = null,
    string? ErrorMessage = null,
    IReadOnlyList<string>? Languages = null);

/// <summary>
/// JSON for the GA Realtime transcription session (developers.openai.com, read 2026-12-02):
/// <c>session.update</c> with <c>session.type = "transcription"</c>, 24 kHz <c>audio/pcm</c> input.
/// </summary>
public static class OpenAiRealtimeProtocol
{
    public const int SampleRate = 24000;

    public static string SessionUpdate(TranscriptionSettings s, TranscriptionLanguageMode language, IReadOnlyList<string> vocabulary)
    {
        var model = OpenAiTranscriptionModels.Lookup(s.OpenAiModel);
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("type", "session.update");
            w.WriteStartObject("session");
            w.WriteString("type", "transcription");
            w.WriteStartObject("audio");
            w.WriteStartObject("input");

            w.WriteStartObject("format");
            w.WriteString("type", "audio/pcm");
            w.WriteNumber("rate", SampleRate);
            w.WriteEndObject();

            w.WriteStartObject("transcription");
            w.WriteString("model", s.OpenAiModel);
            WriteLanguage(w, model, language);
            WriteVocabulary(w, model, vocabulary);
            w.WriteEndObject();

            if (model.TurnDetection == TurnDetectionPolicy.Server)
            {
                w.WriteStartObject("turn_detection");
                w.WriteString("type", "server_vad");
                w.WriteNumber("threshold", Math.Round(s.ServerVadThreshold, 2));
                w.WriteNumber("prefix_padding_ms", s.ServerVadPrefixPaddingMs);
                w.WriteNumber("silence_duration_ms", s.ServerVadSilenceMs);
                w.WriteEndObject();
            }
            else
            {
                w.WriteNull("turn_detection");
            }

            if (s.OpenAiNoiseReduction != RealtimeNoiseReduction.Off)
            {
                w.WriteStartObject("noise_reduction");
                w.WriteString("type", s.OpenAiNoiseReduction == RealtimeNoiseReduction.NearField ? "near_field" : "far_field");
                w.WriteEndObject();
            }

            w.WriteEndObject(); // input
            w.WriteEndObject(); // audio
            w.WriteEndObject(); // session
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteLanguage(Utf8JsonWriter w, OpenAiTranscriptionModelInfo model, TranscriptionLanguageMode mode)
    {
        if (model.UsesLanguagesArray)
        {
            // Documented pattern for audio with more than one expected language.
            w.WriteStartArray("languages");
            if (mode != TranscriptionLanguageMode.MandarinOnly) w.WriteStringValue("en");
            if (mode != TranscriptionLanguageMode.EnglishOnly) w.WriteStringValue("zh");
            w.WriteEndArray();
            return;
        }
        // Single-language models: a language hint only when the user restricted it. Automatic mode
        // omits the field so the model detects the language (omission semantics are not explicitly documented).
        if (mode == TranscriptionLanguageMode.EnglishOnly) w.WriteString("language", "en");
        else if (mode == TranscriptionLanguageMode.MandarinOnly) w.WriteString("language", "zh");
    }

    private static void WriteVocabulary(Utf8JsonWriter w, OpenAiTranscriptionModelInfo model, IReadOnlyList<string> vocabulary)
    {
        var terms = vocabulary.Select(Sanitize).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToList();
        if (terms.Count == 0) return;
        switch (model.Vocabulary)
        {
            case VocabularyField.PromptText:
                w.WriteString("prompt", "Technical job interview about game development (Unity, Godot, C#, multiplayer networking), in English and/or Mandarin Chinese. Terms that may appear: "
                    + string.Join(", ", terms) + ".");
                break;
            case VocabularyField.PromptKeywordList:
                w.WriteString("prompt", string.Join(", ", terms));
                break;
            case VocabularyField.KeywordsArray:
                w.WriteStartArray("keywords");
                foreach (var t in terms) w.WriteStringValue(t);
                w.WriteEndArray();
                break;
        }
    }

    /// <summary>Keywords must be single-line and must not contain angle brackets (documented constraint).</summary>
    internal static string Sanitize(string term) =>
        new string((term ?? "").Where(c => c is not ('<' or '>' or '\r' or '\n')).ToArray()).Trim();

    public static string Append(ReadOnlySpan<byte> pcm16)
    {
        var buffer = new ArrayBufferWriter<byte>(pcm16.Length * 4 / 3 + 64);
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            w.WriteString("type", "input_audio_buffer.append");
            w.WriteBase64String("audio", pcm16);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    public const string Commit = """{"type":"input_audio_buffer.commit"}""";

    /// <summary>Parses a server event; returns null for malformed JSON.</summary>
    public static RealtimeServerEvent? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var typeEl)) return null;
            var type = typeEl.GetString() ?? "";
            string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            int? Int(string name) => root.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : null;

            string? errType = null, errCode = null, errMessage = null;
            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
            {
                errType = Str(err, "type");
                errCode = Str(err, "code");
                errMessage = Str(err, "message");
            }
            List<string>? languages = null;
            if (root.TryGetProperty("languages", out var langs) && langs.ValueKind == JsonValueKind.Array)
            {
                languages = [];
                foreach (var l in langs.EnumerateArray())
                {
                    if (l.ValueKind == JsonValueKind.String) languages.Add(l.GetString()!);
                    else if (l.ValueKind == JsonValueKind.Object && Str(l, "language") is { } code) languages.Add(code);
                }
            }

            return new RealtimeServerEvent(type, Str(root, "item_id"), Str(root, "previous_item_id"), Str(root, "delta"),
                Str(root, "transcript"), Int("audio_start_ms"), Int("audio_end_ms"), errType, errCode, errMessage, languages);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Error codes / types treated as non-retryable credential problems.</summary>
    public static bool IsAuthError(RealtimeServerEvent e) =>
        e.ErrorType is "authentication_error" or "permission_error"
        || e.ErrorCode is "invalid_api_key" or "unauthorized" or "insufficient_permissions" or "model_not_found";

    /// <summary>
    /// The account cannot pay for transcription (no credits / quota exhausted). Every further utterance would fail the
    /// same way, so this is non-retryable. OpenAI reports it per utterance ("…transcription.failed") as well as on "error".
    /// </summary>
    public static bool IsBillingError(RealtimeServerEvent e) =>
        e.ErrorCode is "insufficient_quota" or "billing_hard_limit_reached" or "billing_not_active"
        || (e.ErrorMessage is { } m && (m.Contains("no credits", StringComparison.OrdinalIgnoreCase)
            || m.Contains("exceeded your current quota", StringComparison.OrdinalIgnoreCase)
            || m.Contains("billing", StringComparison.OrdinalIgnoreCase)));

    public const string BillingErrorMessage =
        "Your OpenAI account has no credits left, so transcription stopped. Add credits at platform.openai.com → Settings → Billing, then start a new session.";

    public static DetectedLanguage MapLanguage(IReadOnlyList<string>? languages, string text)
    {
        if (languages is { Count: > 0 })
        {
            var en = languages.Any(l => l.StartsWith("en", StringComparison.OrdinalIgnoreCase));
            var zh = languages.Any(l => l.StartsWith("zh", StringComparison.OrdinalIgnoreCase) || l.Equals("cmn", StringComparison.OrdinalIgnoreCase));
            if (en && zh) return DetectedLanguage.Mixed;
            if (zh) return DetectedLanguage.Mandarin;
            if (en) return DetectedLanguage.English;
        }
        return Core.Conversation.ScriptDetector.Detect(text);
    }
}

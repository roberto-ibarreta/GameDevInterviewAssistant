namespace InterviewAssistant.Core.Models;

/// <summary>Logical audio source. The two channels are captured and transcribed independently.</summary>
public enum AudioChannel
{
    /// <summary>Remote participants, captured via WASAPI loopback.</summary>
    Interviewer = 0,
    /// <summary>The local user, captured via microphone.</summary>
    Candidate = 1,
}

public enum TranscriptionLanguageMode
{
    AutoEnglishMandarin = 0,
    EnglishOnly = 1,
    MandarinOnly = 2,
}

public enum AnswerLanguageMode
{
    EnglishOnly = 0,
    MandarinOnly = 1,
    Both = 2,
}

public enum PinyinFormat
{
    ToneMarks = 0,
    ToneNumbers = 1,
    NoTones = 2,
}

public enum BilingualOrder
{
    MandarinFirst = 0,
    EnglishFirst = 1,
}

public enum ResponseStyle
{
    ShortDirect = 0,
    NaturalSpoken = 1,
    DetailedTechnical = 2,
    /// <summary>Behavioral answer: situation, action, result — only with verified experience.</summary>
    Behavioral = 3,
    /// <summary>Clarify a technical point precisely and briefly.</summary>
    TechnicalClarification = 4,
    /// <summary>Talk through an architecture: components, data flow, trade-offs.</summary>
    ArchitectureDiscussion = 5,
}

/// <summary>Target spoken length of an answer. Mandarin matches the substance and spoken duration, not word counts.</summary>
public enum ResponseLength
{
    /// <summary>About 10–25 English words.</summary>
    VeryShort = 0,
    /// <summary>About 25–50 English words.</summary>
    Short = 1,
    /// <summary>About 35–90 English words (default).</summary>
    Natural = 2,
    /// <summary>About 90–180 English words.</summary>
    Detailed = 3,
}

public enum QuestionCategory
{
    General = 0,
    Technical = 1,
    Behavioral = 2,
    Architecture = 3,
    SystemDesign = 4,
    Debugging = 5,
    MultiplayerNetworking = 6,
}

public enum DetectedLanguage
{
    Unknown = 0,
    English = 1,
    Mandarin = 2,
    Mixed = 3,
}

public enum AppTheme
{
    System = 0,
    Dark = 1,
    Light = 2,
}

public enum LlmProviderKind
{
    Mock = 0,
    Anthropic = 1,
    OpenAI = 2,
    DeepSeek = 3,
    Ollama = 4,
    OpenAICompatible = 5,
}

public enum ProviderAuthMethod
{
    None = 0,
    ApiKey = 1,
}

public enum TranscriptionProviderKind
{
    Mock = 0,
    OpenAIStreaming = 1,
    WhisperLocal = 2,
}

public enum OverlayLayout
{
    Expanded = 0,
    Compact = 1,
}

public static class TranscriptionProviderKindExtensions
{
    /// <summary>True when the provider uploads audio to a third-party service.</summary>
    public static bool SendsAudioExternally(this TranscriptionProviderKind kind) => kind == TranscriptionProviderKind.OpenAIStreaming;

    public static string DisplayName(this TranscriptionProviderKind kind) => kind switch
    {
        TranscriptionProviderKind.OpenAIStreaming => "OpenAI Realtime transcription",
        TranscriptionProviderKind.WhisperLocal => "Local Whisper (Whisper.net)",
        _ => "Mock transcription (scripted demo)",
    };
}

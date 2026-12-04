using System.Text.Json.Serialization;
using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Core.Settings;

/// <summary>
/// Root settings document. Immutable: change it with <c>with</c> expressions through
/// <see cref="ISettingsService.UpdateAsync"/>. Never contains secrets.
/// </summary>
public sealed record AppSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public AppearanceSettings Appearance { get; init; } = new();
    public LanguageSettings Language { get; init; } = new();
    public OverlaySettings Overlay { get; init; } = new();
    public PrivacySettings Privacy { get; init; } = new();
    public AudioSettings Audio { get; init; } = new();
    public TranscriptionSettings Transcription { get; init; } = new();
    public IReadOnlyList<ProviderProfile> Providers { get; init; } = [ProviderProfile.CreateMock()];
    public string? ActiveProviderId { get; init; } = ProviderProfile.MockProfileId;
    public PromptSettings Prompt { get; init; } = new();
    public CandidateProfile Candidate { get; init; } = new();
    /// <summary>Optional task-specific provider profiles. Empty = the active provider handles every task.</summary>
    public TaskRoutingSettings TaskRouting { get; init; } = new();
    public ConversationSettings Conversation { get; init; } = new();
    /// <summary>Knowledge base, retrieval, embeddings and import limits (Milestone 4).</summary>
    public KnowledgeSettings Knowledge { get; init; } = new();
    /// <summary>Candidate profile (database id) whose approved facts are mirrored into <see cref="Candidate"/>.</summary>
    public string? ActiveCandidateProfileId { get; init; }
    /// <summary>Job profile used for live sessions, mock interviews and preparation (null = none).</summary>
    public string? ActiveJobProfileId { get; init; }
    /// <summary>Logging level and retention (Milestone 5).</summary>
    public DiagnosticsSettings Diagnostics { get; init; } = new();
    /// <summary>First-launch setup wizard state.</summary>
    public OnboardingSettings Onboarding { get; init; } = new();
    /// <summary>Live Coding sessions: code language, auto-update and page capture.</summary>
    public LiveCodingSettings LiveCoding { get; init; } = new();

    /// <summary>Returns a copy with every value clamped to a valid range and missing parts restored.</summary>
    public AppSettings Normalize()
    {
        var providers = (Providers ?? []).Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Id))
            .GroupBy(p => p.Id).Select(g => g.First().Normalize()).ToList();
        if (providers.Count == 0) providers.Add(ProviderProfile.CreateMock());
        var active = providers.Any(p => p.Id == ActiveProviderId) ? ActiveProviderId : providers[0].Id;

        return this with
        {
            SchemaVersion = CurrentSchemaVersion,
            Appearance = (Appearance ?? new()).Normalize(),
            Language = (Language ?? new()).Normalize(),
            Overlay = (Overlay ?? new()).Normalize(),
            Privacy = (Privacy ?? new()).Normalize(),
            Audio = (Audio ?? new()).Normalize(),
            Transcription = (Transcription ?? new()).Normalize(),
            Providers = providers,
            ActiveProviderId = active,
            Prompt = Prompt ?? new(),
            Candidate = Candidate ?? new(),
            TaskRouting = (TaskRouting ?? new()).Normalize(providers),
            Conversation = (Conversation ?? new()).Normalize(),
            Knowledge = (Knowledge ?? new()).Normalize(),
            Diagnostics = (Diagnostics ?? new()).Normalize(),
            Onboarding = Onboarding ?? new(),
            LiveCoding = (LiveCoding ?? new()).Normalize(),
        };
    }

    [JsonIgnore]
    public ProviderProfile? ActiveProvider => Providers.FirstOrDefault(p => p.Id == ActiveProviderId);

    internal static double Clamp(double v, double min, double max, double fallback) =>
        double.IsNaN(v) || double.IsInfinity(v) ? fallback : Math.Clamp(v, min, max);
}

public sealed record AppearanceSettings
{
    public AppTheme Theme { get; init; } = AppTheme.System;

    public AppearanceSettings Normalize() =>
        Enum.IsDefined(Theme) ? this : this with { Theme = AppTheme.System };
}

public sealed record LanguageSettings
{
    public TranscriptionLanguageMode TranscriptionLanguage { get; init; } = TranscriptionLanguageMode.AutoEnglishMandarin;
    public AnswerLanguageMode AnswerLanguage { get; init; } = AnswerLanguageMode.Both;
    public bool ShowPinyin { get; init; } = true;
    public PinyinFormat PinyinFormat { get; init; } = PinyinFormat.ToneMarks;
    public BilingualOrder DisplayOrder { get; init; } = BilingualOrder.MandarinFirst;
    public bool SentenceAlignment { get; init; } = true;
    public ResponseStyle ResponseStyle { get; init; } = ResponseStyle.NaturalSpoken;
    /// <summary>Spoken answer length; can be changed during a session (applies to the next answer).</summary>
    public ResponseLength ResponseLength { get; init; } = ResponseLength.Natural;
    public double EnglishFontSize { get; init; } = 16;
    public double MandarinFontSize { get; init; } = 18;
    public double PinyinFontSize { get; init; } = 13;
    /// <summary>Pinyin text color as #RRGGBB or #AARRGGBB.</summary>
    public string PinyinColor { get; init; } = "#FF7FB2FF";

    public const double MinFont = 8, MaxFont = 48;

    public LanguageSettings Normalize() => this with
    {
        TranscriptionLanguage = Enum.IsDefined(TranscriptionLanguage) ? TranscriptionLanguage : TranscriptionLanguageMode.AutoEnglishMandarin,
        AnswerLanguage = Enum.IsDefined(AnswerLanguage) ? AnswerLanguage : AnswerLanguageMode.Both,
        PinyinFormat = Enum.IsDefined(PinyinFormat) ? PinyinFormat : PinyinFormat.ToneMarks,
        DisplayOrder = Enum.IsDefined(DisplayOrder) ? DisplayOrder : BilingualOrder.MandarinFirst,
        ResponseStyle = Enum.IsDefined(ResponseStyle) ? ResponseStyle : ResponseStyle.NaturalSpoken,
        ResponseLength = Enum.IsDefined(ResponseLength) ? ResponseLength : ResponseLength.Natural,
        EnglishFontSize = AppSettings.Clamp(EnglishFontSize, MinFont, MaxFont, 16),
        MandarinFontSize = AppSettings.Clamp(MandarinFontSize, MinFont, MaxFont, 18),
        PinyinFontSize = AppSettings.Clamp(PinyinFontSize, MinFont, MaxFont, 13),
        PinyinColor = IsValidColor(PinyinColor) ? PinyinColor : "#FF7FB2FF",
    };

    public static bool IsValidColor(string? c) =>
        c is not null && c.Length is 7 or 9 && c[0] == '#' && c.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;
}

public sealed record OverlaySettings
{
    public bool Enabled { get; init; } = true;
    public double Opacity { get; init; } = 0.92;
    public OverlayLayout Layout { get; init; } = OverlayLayout.Expanded;
    public bool AlwaysOnTop { get; init; } = true;
    public bool AvoidFocusStealing { get; init; } = true;
    public double Left { get; init; } = double.NaN;
    public double Top { get; init; } = double.NaN;
    public double Width { get; init; } = 520;
    public double Height { get; init; } = 640;
    public double CaptionFontSize { get; init; } = 14;
    public bool ShowCandidateCaptions { get; init; } = true;
    public bool ShowConcepts { get; init; } = true;
    public string ToggleOverlayHotkey { get; init; } = "Ctrl+Alt+O";
    public string PrivacyModeHotkey { get; init; } = "Ctrl+Alt+P";
    /// <summary>Opacity of the panel background only (text keeps <see cref="Opacity"/>).</summary>
    public double BackgroundOpacity { get; init; } = 1.0;
    /// <summary>Line height of the live captions as a multiple of the caption font size.</summary>
    public double CaptionLineSpacing { get; init; } = 1.35;
    /// <summary>Prevents moving or resizing the overlay by accident.</summary>
    public bool LockPosition { get; init; }
    /// <summary>
    /// Keep the newest text in view while an answer streams; scrolling up pauses it until you scroll back down.
    /// Off by default: answers stream faster than they are read, so the overlay stays at the question by default.
    /// </summary>
    public bool AutoScroll { get; init; }
    /// <summary>Live Coding: capture the active window as one more code page.</summary>
    public string CaptureCodeHotkey { get; init; } = "Ctrl+Alt+K";
    /// <summary>Live Coding: send the captured pages now instead of waiting for the auto-send delay.</summary>
    public string SendCodeHotkey { get; init; } = "Ctrl+Alt+L";
    /// <summary>Live Coding: clear the captured pages.</summary>
    public string ClearCodeHotkey { get; init; } = "Ctrl+Alt+Shift+K";

    public OverlaySettings Normalize() => this with
    {
        Opacity = AppSettings.Clamp(Opacity, 0.2, 1.0, 0.92),
        BackgroundOpacity = AppSettings.Clamp(BackgroundOpacity, 0.3, 1.0, 1.0),
        CaptionLineSpacing = AppSettings.Clamp(CaptionLineSpacing, 1.0, 2.0, 1.35),
        Layout = Enum.IsDefined(Layout) ? Layout : OverlayLayout.Expanded,
        Width = AppSettings.Clamp(Width, 240, 4000, 520),
        Height = AppSettings.Clamp(Height, 120, 4000, 640),
        CaptionFontSize = AppSettings.Clamp(CaptionFontSize, 8, 48, 14),
        // NaN = "not yet positioned"; keep it, but reject infinities.
        Left = double.IsInfinity(Left) ? double.NaN : Left,
        Top = double.IsInfinity(Top) ? double.NaN : Top,
        ToggleOverlayHotkey = string.IsNullOrWhiteSpace(ToggleOverlayHotkey) ? "Ctrl+Alt+O" : ToggleOverlayHotkey,
        PrivacyModeHotkey = string.IsNullOrWhiteSpace(PrivacyModeHotkey) ? "Ctrl+Alt+P" : PrivacyModeHotkey,
        CaptureCodeHotkey = string.IsNullOrWhiteSpace(CaptureCodeHotkey) ? "Ctrl+Alt+K" : CaptureCodeHotkey,
        SendCodeHotkey = string.IsNullOrWhiteSpace(SendCodeHotkey) ? "Ctrl+Alt+L" : SendCodeHotkey,
        ClearCodeHotkey = string.IsNullOrWhiteSpace(ClearCodeHotkey) ? "Ctrl+Alt+Shift+K" : ClearCodeHotkey,
    };
}

public sealed record PrivacySettings
{
    /// <summary>Write transcript / answer text into log files. Off by default.</summary>
    public bool LogSensitiveContent { get; init; }
    /// <summary>Days to keep sessions; 0 = keep until deleted manually.</summary>
    public int RetentionDays { get; init; } = 0;
    public bool StoreTranscripts { get; init; } = true;
    public bool StoreSuggestions { get; init; } = true;
    /// <summary>Raw audio retention is not supported; the flag exists so the UI can state it explicitly.</summary>
    [JsonIgnore]
    public bool RetainRawAudio => false;

    public PrivacySettings Normalize() => this with { RetentionDays = Math.Clamp(RetentionDays, 0, 3650) };
}

public enum AudioCaptureMode
{
    /// <summary>No device capture; used with the scripted mock transcription (demo / tests).</summary>
    Mock = 0,
    /// <summary>Real Windows capture via WASAPI (shared mode).</summary>
    WindowsDevices = 1,
}

public enum InterviewerAudioSource
{
    /// <summary>Loopback of a whole output device: includes every sound played on that device.</summary>
    OutputDevice = 0,
    /// <summary>Loopback of one application's process tree (Windows 10 build 20348+ / Windows 11).</summary>
    ApplicationProcess = 1,
}

public sealed record AudioSettings
{
    public AudioCaptureMode CaptureMode { get; init; } = AudioCaptureMode.Mock;
    /// <summary>Endpoint id, or <c>""</c> = follow default, or <c>"default:communications"</c>.</summary>
    public string? MicrophoneDeviceId { get; init; } = "";
    /// <summary>Render endpoint id to loop back, or <c>""</c> = follow default output device.</summary>
    public string? LoopbackDeviceId { get; init; } = "";
    public InterviewerAudioSource InterviewerSource { get; init; } = InterviewerAudioSource.OutputDevice;
    /// <summary>Executable name (without .exe) for process loopback, e.g. "chrome", "ms-teams", "Zoom".</summary>
    public string? ProcessLoopbackExecutable { get; init; }
    /// <summary>Not implemented: channels are always transcribed independently. Kept so the choice is explicit.</summary>
    public bool MixChannelsBeforeTranscription { get; init; }

    public bool VadEnabled { get; init; } = true;
    /// <summary>dB above the adaptive noise floor required for speech (lower = more sensitive).</summary>
    public double VadSensitivityDb { get; init; } = 10;
    /// <summary>Absolute level below which audio is always treated as silence.</summary>
    public double SilenceThresholdDbfs { get; init; } = -50;
    /// <summary>Silence needed to end an utterance (local segmentation).</summary>
    public int SpeechEndSilenceMs { get; init; } = 700;
    /// <summary>Audio kept before speech start so the first syllable is not clipped.</summary>
    public int PreRollMs { get; init; } = 300;

    public AudioSettings Normalize() => this with
    {
        CaptureMode = Enum.IsDefined(CaptureMode) ? CaptureMode : AudioCaptureMode.Mock,
        InterviewerSource = Enum.IsDefined(InterviewerSource) ? InterviewerSource : InterviewerAudioSource.OutputDevice,
        MicrophoneDeviceId = MicrophoneDeviceId ?? "",
        LoopbackDeviceId = LoopbackDeviceId ?? "",
        ProcessLoopbackExecutable = string.IsNullOrWhiteSpace(ProcessLoopbackExecutable) ? null : ProcessLoopbackExecutable.Trim(),
        VadSensitivityDb = AppSettings.Clamp(VadSensitivityDb, 3, 30, 10),
        SilenceThresholdDbfs = AppSettings.Clamp(SilenceThresholdDbfs, -80, -20, -50),
        SpeechEndSilenceMs = Math.Clamp(SpeechEndSilenceMs, 200, 3000),
        PreRollMs = Math.Clamp(PreRollMs, 0, 1000),
    };
}

public enum RealtimeNoiseReduction { Off = 0, NearField = 1, FarField = 2 }

/// <summary>Speech recognition settings. Independent of the AI answer provider.</summary>
public sealed record TranscriptionSettings
{
    public const string OpenAiApiKeySecretName = "transcription.openai.apikey";
    public const string DefaultOpenAiEndpoint = "wss://api.openai.com/v1/realtime?intent=transcription";
    public const string DefaultOpenAiModel = "gpt-4o-transcribe";

    public TranscriptionProviderKind Provider { get; init; } = TranscriptionProviderKind.Mock;
    /// <summary>Enable the candidate (microphone) channel. The interviewer channel is always on.</summary>
    public bool TranscribeCandidate { get; init; } = true;
    public IReadOnlyList<string> VocabularyHints { get; init; } = DefaultVocabulary;

    public string OpenAiEndpoint { get; init; } = DefaultOpenAiEndpoint;
    /// <summary>Configurable model id; capabilities are looked up in OpenAiTranscriptionModels.</summary>
    public string OpenAiModel { get; init; } = DefaultOpenAiModel;
    public RealtimeNoiseReduction OpenAiNoiseReduction { get; init; } = RealtimeNoiseReduction.Off;
    public double ServerVadThreshold { get; init; } = 0.5;
    public int ServerVadSilenceMs { get; init; } = 500;
    public int ServerVadPrefixPaddingMs { get; init; } = 300;

    public string? WhisperModelPath { get; init; }

    public static readonly IReadOnlyList<string> DefaultVocabulary =
    [
        "Unity", "Godot", "C#", "MonoBehaviour", "ScriptableObject", "Addressables", "DOTS", "ECS", "Burst",
        "RPC", "ENet", "Photon", "Mirror", "FishNet", "Netcode for GameObjects", "client-side prediction",
        "interpolation", "server reconciliation", "serialization", "tick rate", "lag compensation",
        "GDScript", "MultiplayerSpawner", "MultiplayerSynchronizer", "async/await", "Span<T>",
    ];

    public TranscriptionSettings Normalize() => this with
    {
        Provider = Enum.IsDefined(Provider) ? Provider : TranscriptionProviderKind.Mock,
        VocabularyHints = VocabularyHints ?? DefaultVocabulary,
        OpenAiEndpoint = string.IsNullOrWhiteSpace(OpenAiEndpoint) ? DefaultOpenAiEndpoint : OpenAiEndpoint.Trim(),
        OpenAiModel = string.IsNullOrWhiteSpace(OpenAiModel) ? DefaultOpenAiModel : OpenAiModel.Trim(),
        OpenAiNoiseReduction = Enum.IsDefined(OpenAiNoiseReduction) ? OpenAiNoiseReduction : RealtimeNoiseReduction.Off,
        ServerVadThreshold = AppSettings.Clamp(ServerVadThreshold, 0, 1, 0.5),
        ServerVadSilenceMs = Math.Clamp(ServerVadSilenceMs, 200, 3000),
        ServerVadPrefixPaddingMs = Math.Clamp(ServerVadPrefixPaddingMs, 0, 1000),
    };
}

public sealed record ProviderProfile
{
    public const string MockProfileId = "mock";

    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "New provider";
    public LlmProviderKind Kind { get; init; } = LlmProviderKind.OpenAICompatible;
    public ProviderAuthMethod AuthMethod { get; init; } = ProviderAuthMethod.ApiKey;
    public string Endpoint { get; init; } = "";
    public string Model { get; init; } = "";
    public double Temperature { get; init; } = 0.4;
    public int MaxOutputTokens { get; init; } = 700;
    /// <summary>Overall request timeout (connect + full generation).</summary>
    public int TimeoutSeconds { get; init; } = 60;
    /// <summary>TCP/TLS connection timeout, separate from the overall request timeout.</summary>
    public int ConnectTimeoutSeconds { get; init; } = 10;
    /// <summary>Disabled profiles are never used as active, fallback or task provider.</summary>
    public bool Enabled { get; init; } = true;
    public bool Streaming { get; init; } = true;
    public string? FallbackProviderId { get; init; }
    /// <summary>Send <c>temperature</c> (OpenAI-compatible only). Some reasoning models reject it; Claude never receives it.</summary>
    public bool SendTemperature { get; init; } = true;
    /// <summary>
    /// The model accepts images (screenshots for Live Coding). OpenAI-compatible only, off by default because many models
    /// do not; Claude always accepts images and the Mock provider ignores them.
    /// </summary>
    public bool AcceptsImages { get; init; }
    /// <summary>Anthropic <c>output_config.effort</c>: low | medium | high. Low keeps live answers fast.</summary>
    public string AnthropicEffort { get; init; } = "low";
    /// <summary>Optional user-entered prices (USD per million tokens) used to estimate cost. No built-in price list.</summary>
    public decimal? InputPricePerMTok { get; init; }
    public decimal? OutputPricePerMTok { get; init; }

    public static ProviderProfile CreateMock() => new()
    {
        Id = MockProfileId,
        Name = "Mock (offline, deterministic)",
        Kind = LlmProviderKind.Mock,
        AuthMethod = ProviderAuthMethod.None,
        Endpoint = "",
        Model = "mock-bilingual-1",
    };

    public ProviderProfile Normalize() => this with
    {
        Name = string.IsNullOrWhiteSpace(Name) ? "Provider" : Name.Trim(),
        Kind = Enum.IsDefined(Kind) ? Kind : LlmProviderKind.OpenAICompatible,
        Temperature = AppSettings.Clamp(Temperature, 0, 2, 0.4),
        MaxOutputTokens = Math.Clamp(MaxOutputTokens, 16, 32000),
        TimeoutSeconds = Math.Clamp(TimeoutSeconds, 5, 600),
        ConnectTimeoutSeconds = Math.Clamp(ConnectTimeoutSeconds <= 0 ? 10 : ConnectTimeoutSeconds, 2, 120),
        Endpoint = Endpoint?.Trim() ?? "",
        Model = Model?.Trim() ?? "",
        FallbackProviderId = FallbackProviderId == Id ? null : FallbackProviderId,
        AnthropicEffort = AnthropicEffort is "low" or "medium" or "high" ? AnthropicEffort : "low",
        InputPricePerMTok = InputPricePerMTok is { } ip && ip >= 0 ? ip : null,
        OutputPricePerMTok = OutputPricePerMTok is { } op && op >= 0 ? op : null,
    };

    public static string ApiKeySecretName(string profileId) => $"provider.{profileId}.apikey";

    /// <summary>True when requests with images (screenshots) can be sent to this profile.</summary>
    public bool CanSendImages => Kind is LlmProviderKind.Anthropic or LlmProviderKind.Mock || AcceptsImages;
}

public sealed record PromptSettings
{
    /// <summary>Editable user prompt template. The non-editable application policy is always prepended.</summary>
    public string UserTemplate { get; init; } = Prompting.DefaultPrompts.UserTemplate;
    public string Role { get; init; } = "Unity Developer";
    public string Seniority { get; init; } = "Mid-level";
    public string JobDescription { get; init; } = "";
    /// <summary>Prompt profile whose current version is mirrored into <see cref="UserTemplate"/>.</summary>
    public string? ActiveProfileId { get; init; }
    /// <summary>Version of the active profile that <see cref="UserTemplate"/> mirrors (stored with each suggestion).</summary>
    public int? ActiveProfileVersion { get; init; }
    /// <summary>Built-in profiles already added once, so ones the user deleted are not recreated.</summary>
    public IReadOnlyList<string> SeededBuiltIns { get; init; } = [];
}

/// <summary>Facts the candidate has verified about themselves. Answers may only draw on these.</summary>
public sealed record CandidateProfile
{
    public string DisplayName { get; init; } = "";
    public string Headline { get; init; } = "";
    public string VerifiedExperience { get; init; } = "";
    public string Skills { get; init; } = "";
    public string Projects { get; init; } = "";
}

/// <summary>Work the app can send to a language model. Only answer generation is used by default.</summary>
public enum LlmTask
{
    AnswerGeneration = 0,
    QuestionClassification = 1,
    ConversationSummarization = 2,
    Translation = 3,
    PracticeFeedback = 4,
    /// <summary>Mock interviewer questions, coaching help and the post-interview report.</summary>
    MockInterview = 5,
    /// <summary>Optional AI extraction of resume facts / job requirements (explicit opt-in).</summary>
    DocumentExtraction = 6,
    /// <summary>Interview preparation report sections.</summary>
    InterviewPreparation = 7,
    /// <summary>Live Coding suggestions (talk track + code from screenshots and the conversation).</summary>
    LiveCoding = 8,
}

/// <summary>
/// Optional per-task provider profiles. A null entry means "use the active provider", which is the
/// default for every task so a session normally talks to exactly one provider.
/// </summary>
public sealed record TaskRoutingSettings
{
    public IReadOnlyDictionary<LlmTask, string> ProfileByTask { get; init; } = new Dictionary<LlmTask, string>();

    public string? For(LlmTask task) => ProfileByTask.TryGetValue(task, out var id) ? id : null;

    public TaskRoutingSettings With(LlmTask task, string? profileId)
    {
        var map = new Dictionary<LlmTask, string>(ProfileByTask);
        if (string.IsNullOrEmpty(profileId)) map.Remove(task); else map[task] = profileId;
        return this with { ProfileByTask = map };
    }

    /// <summary>Drops routes to profiles that no longer exist.</summary>
    public TaskRoutingSettings Normalize(IReadOnlyList<ProviderProfile> providers) => this with
    {
        ProfileByTask = (ProfileByTask ?? new Dictionary<LlmTask, string>())
            .Where(kv => Enum.IsDefined(kv.Key) && providers.Any(p => p.Id == kv.Value))
            .ToDictionary(kv => kv.Key, kv => kv.Value),
    };
}

/// <summary>How the session decides that the interviewer finished a question and how much context is sent.</summary>
public sealed record ConversationSettings
{
    /// <summary>An interviewer fragment without final punctuation is merged into a question that follows within this window.</summary>
    public int QuestionCompletionMs { get; init; } = 4000;
    /// <summary>Wait this long after a question before answering, so a trailing fragment can still be merged in. 0 = answer at once.</summary>
    public int AnswerDelayMs { get; init; } = 0;
    /// <summary>A question that looks like a follow-up is linked to the previous one if it comes within this window.</summary>
    public int FollowUpWindowSeconds { get; init; } = 120;
    /// <summary>Answer introductions ("tell me about yourself") and closings ("any questions for us?").</summary>
    public bool RespondToIntroductionsAndClosings { get; init; } = true;
    /// <summary>Ask the classification provider about ambiguous remarks (one short request each). Off by default.</summary>
    public bool LlmAssistedClassification { get; init; }
    /// <summary>Approximate token budget for the variable context (history, summary, profile, job description).</summary>
    public int ContextBudgetTokens { get; init; } = 3000;

    public ConversationSettings Normalize() => this with
    {
        QuestionCompletionMs = Math.Clamp(QuestionCompletionMs, 500, 15000),
        AnswerDelayMs = Math.Clamp(AnswerDelayMs, 0, 3000),
        FollowUpWindowSeconds = Math.Clamp(FollowUpWindowSeconds, 15, 900),
        ContextBudgetTokens = Math.Clamp(ContextBudgetTokens, 800, 16000),
    };
}

public enum EmbeddingProviderKind
{
    /// <summary>No embeddings: lexical (FTS5) retrieval only.</summary>
    None = 0,
    /// <summary>Deterministic local feature hashing (offline, not a semantic model).</summary>
    LocalHashing = 1,
    /// <summary>OpenAI-compatible /embeddings endpoint (local Ollama / LM Studio, or a cloud provider).</summary>
    OpenAiCompatible = 2,
}

/// <summary>Knowledge base and retrieval settings. Local-first: nothing leaves the PC unless explicitly enabled.</summary>
public sealed record KnowledgeSettings
{
    public bool Enabled { get; init; } = true;
    /// <summary>Ground live answers in retrieved knowledge.</summary>
    public bool UseInLiveAnswers { get; init; } = true;
    public bool UseInMockInterviews { get; init; } = true;
    public Knowledge.RetrievalMode Mode { get; init; } = Knowledge.RetrievalMode.Lexical;
    public int MaxChunks { get; init; } = 5;
    public int CandidateCount { get; init; } = 16;
    public int TokenBudget { get; init; } = 900;
    public double MinRelevance { get; init; } = 0.15;
    /// <summary>Retrieval gives up after this long and the answer continues without knowledge.</summary>
    public int RetrievalTimeoutMs { get; init; } = 400;
    public int ChunkTargetTokens { get; init; } = 500;
    public int ChunkMaxTokens { get; init; } = 800;
    public int ChunkOverlapTokens { get; init; } = 60;
    public int MaxFileMegabytes { get; init; } = 25;
    public int MaxPdfPages { get; init; } = 1000;
    public int MaxFilesPerImport { get; init; } = 2000;
    /// <summary>Extra glob patterns excluded from folder imports (in addition to the built-in exclusions).</summary>
    public IReadOnlyList<string> IgnorePatterns { get; init; } = [];
    public EmbeddingProviderKind EmbeddingProvider { get; init; } = EmbeddingProviderKind.None;
    public string EmbeddingBaseUrl { get; init; } = "http://localhost:11434/v1";
    public string EmbeddingModel { get; init; } = "bge-m3";
    /// <summary>Required before chunk text is sent to a non-local embedding endpoint.</summary>
    public bool AllowExternalEmbeddings { get; init; }
    /// <summary>Required before resume / job text is sent to the AI provider for structured extraction.</summary>
    public bool AllowLlmExtraction { get; init; }
    /// <summary>Store which knowledge chunks each suggestion used (deleted with the session).</summary>
    public bool StoreAnswerSources { get; init; } = true;
    public bool ShowSourcesPanel { get; init; } = true;

    public KnowledgeSettings Normalize() => this with
    {
        MaxChunks = Math.Clamp(MaxChunks, 1, 12),
        CandidateCount = Math.Clamp(CandidateCount, 4, 50),
        TokenBudget = Math.Clamp(TokenBudget, 100, 4000),
        MinRelevance = Math.Clamp(MinRelevance, 0, 1),
        RetrievalTimeoutMs = Math.Clamp(RetrievalTimeoutMs, 50, 5000),
        ChunkTargetTokens = Math.Clamp(ChunkTargetTokens, 100, 2000),
        ChunkMaxTokens = Math.Clamp(Math.Max(ChunkMaxTokens, ChunkTargetTokens), 150, 3000),
        ChunkOverlapTokens = Math.Clamp(ChunkOverlapTokens, 0, 400),
        MaxFileMegabytes = Math.Clamp(MaxFileMegabytes, 1, 200),
        MaxPdfPages = Math.Clamp(MaxPdfPages, 1, 10000),
        MaxFilesPerImport = Math.Clamp(MaxFilesPerImport, 1, 20000),
        IgnorePatterns = (IgnorePatterns ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).Distinct().Take(200).ToList(),
        EmbeddingBaseUrl = string.IsNullOrWhiteSpace(EmbeddingBaseUrl) ? "http://localhost:11434/v1" : EmbeddingBaseUrl.Trim(),
        EmbeddingModel = (EmbeddingModel ?? "").Trim(),
    };

    public Knowledge.ImportLimits ToLimits() => new()
    {
        MaxFileBytes = MaxFileMegabytes * 1024L * 1024L,
        MaxPdfPages = MaxPdfPages,
        MaxDocumentsPerImport = MaxFilesPerImport,
    };

    public Knowledge.ChunkingOptions ToChunking() => new() { TargetTokens = ChunkTargetTokens, MaxTokens = ChunkMaxTokens, OverlapTokens = ChunkOverlapTokens };
}

public enum AppLogLevel { Debug = 0, Information = 1, Warning = 2, Error = 3 }

/// <summary>Log level and retention. Transcripts and prompts are never logged unless Privacy allows it.</summary>
public sealed record DiagnosticsSettings
{
    public AppLogLevel LogLevel { get; init; } = AppLogLevel.Information;
    /// <summary>Daily log files older than this are deleted at start-up.</summary>
    public int LogRetentionDays { get; init; } = 14;

    public DiagnosticsSettings Normalize() => this with
    {
        LogLevel = Enum.IsDefined(LogLevel) ? LogLevel : AppLogLevel.Information,
        LogRetentionDays = Math.Clamp(LogRetentionDays, 1, 365),
    };
}

public sealed record OnboardingSettings
{
    public bool Completed { get; init; }
    public DateTimeOffset? CompletedUtc { get; init; }
    /// <summary>Steps the user skipped (shown as "to do" later).</summary>
    public IReadOnlyList<string> SkippedSteps { get; init; } = [];
}

/// <summary>Language of the suggested code. <see cref="Auto"/> follows the code on screen.</summary>
public enum CodeLanguage { Auto = 0, CSharp = 1, Hlsl = 2, Cpp = 3, Python = 4, GDScript = 5 }

public sealed record LiveCodingSettings
{
    public const int MaxPagesLimit = 10;

    public CodeLanguage Language { get; init; } = CodeLanguage.Auto;
    /// <summary>Regenerate the suggestion when the interviewer asks a follow-up question.</summary>
    public bool AutoUpdateOnQuestions { get; init; } = true;
    /// <summary>Captured pages are sent this long after the last capture (0 = only on the send hotkey).</summary>
    public int AutoSendDelayMs { get; init; } = 3000;
    /// <summary>Pages kept per session; the oldest is dropped beyond this.</summary>
    public int MaxPages { get; init; } = MaxPagesLimit;

    public LiveCodingSettings Normalize() => this with
    {
        Language = Enum.IsDefined(Language) ? Language : CodeLanguage.Auto,
        AutoSendDelayMs = AutoSendDelayMs <= 0 ? 0 : Math.Clamp(AutoSendDelayMs, 1000, 30_000),
        MaxPages = Math.Clamp(MaxPages, 1, MaxPagesLimit),
    };
}

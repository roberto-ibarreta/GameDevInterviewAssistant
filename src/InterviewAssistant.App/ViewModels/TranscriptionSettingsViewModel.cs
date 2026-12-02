using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterviewAssistant.App.State;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Transcription.OpenAi;
using Wpf.Ui.Controls;

namespace InterviewAssistant.App.ViewModels;

/// <summary>Speech-recognition provider settings, separate from the AI answer provider.</summary>
public sealed partial class TranscriptionSettingsViewModel : PageViewModel
{
    private readonly ISettingsService _settings;
    private readonly ISecretStore _secrets;
    private readonly OpenAiConnectionTester _tester;
    private bool _loading;

    [ObservableProperty] private TranscriptionProviderKind _provider;
    [ObservableProperty] private TranscriptionLanguageMode _languageMode;
    [ObservableProperty] private string _model = "";
    [ObservableProperty] private string _endpoint = "";
    [ObservableProperty] private RealtimeNoiseReduction _noiseReduction;
    [ObservableProperty] private double _serverVadThreshold;
    [ObservableProperty] private double _serverVadSilenceMs;
    [ObservableProperty] private double _serverVadPrefixPaddingMs;
    [ObservableProperty] private string _vocabularyHints = "";
    [ObservableProperty] private string _apiKeyInput = "";
    [ObservableProperty] private bool _hasStoredKey;
    [ObservableProperty] private string _healthText = "Not tested";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _testing;

    public TranscriptionSettingsViewModel(ISettingsService settings, ISecretStore secrets, OpenAiConnectionTester tester, AudioMonitor monitor)
    {
        _settings = settings;
        _secrets = secrets;
        _tester = tester;
        Monitor = monitor;
        Load(settings.Current);
    }

    public override string Title => "Transcription";
    public override string Section => "Configure";
    public override string Subtitle => "Speech recognition, configured separately from the AI answer provider.";
    public override SymbolRegular Icon => SymbolRegular.BookOpenMicrophone24;
    public AudioMonitor Monitor { get; }

    public bool IsOpenAi => Provider == TranscriptionProviderKind.OpenAIStreaming;
    public bool IsWhisper => Provider == TranscriptionProviderKind.WhisperLocal;
    public IReadOnlyList<string> KnownModels { get; } = OpenAiTranscriptionModels.Known.Select(m => m.Id).ToList();
    public string ModelNotes
    {
        get
        {
            var m = OpenAiTranscriptionModels.Lookup(Model);
            var vocab = m.Vocabulary switch
            {
                VocabularyField.PromptText => "vocabulary sent as prompt text",
                VocabularyField.PromptKeywordList => "vocabulary sent as a prompt keyword list",
                VocabularyField.KeywordsArray => "vocabulary sent as keywords",
                _ => "this model takes no vocabulary hints",
            };
            var turns = m.TurnDetection == TurnDetectionPolicy.Server ? "server-side VAD segments speech" : "no server VAD: the app commits on local speech end";
            return $"{(m.Verified ? "Documented" : "Not fully verified")}: {vocab}; {turns}. {m.Notes}";
        }
    }

    public IReadOnlyList<Option<TranscriptionProviderKind>> Providers { get; } =
    [
        new(TranscriptionProviderKind.Mock, "Mock transcription (scripted demo, no audio used)"),
        new(TranscriptionProviderKind.OpenAIStreaming, "OpenAI Realtime transcription (cloud, sends audio to OpenAI)"),
        new(TranscriptionProviderKind.WhisperLocal, "Local Whisper (Whisper.net) — not available in this build"),
    ];

    public IReadOnlyList<Option<TranscriptionLanguageMode>> LanguageModes { get; } =
    [
        new(TranscriptionLanguageMode.AutoEnglishMandarin, "Automatic English / Mandarin (mixed speech allowed)"),
        new(TranscriptionLanguageMode.EnglishOnly, "English only"),
        new(TranscriptionLanguageMode.MandarinOnly, "Mandarin only"),
    ];

    public IReadOnlyList<Option<RealtimeNoiseReduction>> NoiseReductions { get; } =
    [
        new(RealtimeNoiseReduction.Off, "Off"),
        new(RealtimeNoiseReduction.NearField, "Near field (headset microphone)"),
        new(RealtimeNoiseReduction.FarField, "Far field (laptop / room microphone)"),
    ];

    public string KeyStatus => HasStoredKey
        ? "Key stored (encrypted with Windows DPAPI). Enter a new key to replace it."
        : "No key stored. This key is separate from the AI answer provider keys.";

    public string LanguageNotice =>
        "Automatic mode omits the language hint for single-language models (the model detects it) and sends languages [en, zh] to models that accept a language list. Accuracy on rapidly mixed English/Mandarin speech is not guaranteed. Applies when the next session starts.";

    private void Load(AppSettings s)
    {
        _loading = true;
        var t = s.Transcription;
        Provider = t.Provider;
        LanguageMode = s.Language.TranscriptionLanguage;
        Model = t.OpenAiModel;
        Endpoint = t.OpenAiEndpoint;
        NoiseReduction = t.OpenAiNoiseReduction;
        ServerVadThreshold = t.ServerVadThreshold;
        ServerVadSilenceMs = t.ServerVadSilenceMs;
        ServerVadPrefixPaddingMs = t.ServerVadPrefixPaddingMs;
        VocabularyHints = string.Join(Environment.NewLine, t.VocabularyHints);
        _loading = false;
    }

    public override async Task OnNavigatedToAsync()
    {
        HasStoredKey = await _secrets.ExistsAsync(TranscriptionSettings.OpenAiApiKeySecretName);
    }

    partial void OnHasStoredKeyChanged(bool value) => OnPropertyChanged(nameof(KeyStatus));

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(Provider)) { OnPropertyChanged(nameof(IsOpenAi)); OnPropertyChanged(nameof(IsWhisper)); }
        if (e.PropertyName == nameof(Model)) OnPropertyChanged(nameof(ModelNotes));
        if (_loading || e.PropertyName is nameof(ApiKeyInput) or nameof(HasStoredKey) or nameof(HealthText) or nameof(Message)
            or nameof(Testing) or nameof(IsOpenAi) or nameof(IsWhisper) or nameof(ModelNotes) or nameof(KeyStatus) or nameof(VocabularyHints)) return;
        _ = SaveAsync();
    }

    private Task SaveAsync() => _settings.UpdateAsync(s => s with
    {
        Language = s.Language with { TranscriptionLanguage = LanguageMode },
        Transcription = s.Transcription with
        {
            Provider = Provider,
            OpenAiModel = Model,
            OpenAiEndpoint = Endpoint,
            OpenAiNoiseReduction = NoiseReduction,
            ServerVadThreshold = ServerVadThreshold,
            ServerVadSilenceMs = (int)ServerVadSilenceMs,
            ServerVadPrefixPaddingMs = (int)ServerVadPrefixPaddingMs,
        },
    });

    [RelayCommand]
    private async Task SaveVocabularyAsync()
    {
        var hints = VocabularyHints.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(100).ToList();
        await _settings.UpdateAsync(s => s with { Transcription = s.Transcription with { VocabularyHints = hints } });
        Message = $"Saved {hints.Count} vocabulary terms.";
    }

    [RelayCommand]
    private void RestoreVocabulary() => VocabularyHints = string.Join(Environment.NewLine, TranscriptionSettings.DefaultVocabulary);

    [RelayCommand]
    private async Task SaveKeyAsync()
    {
        if (string.IsNullOrWhiteSpace(ApiKeyInput)) return;
        await _secrets.SetAsync(TranscriptionSettings.OpenAiApiKeySecretName, ApiKeyInput.Trim());
        ApiKeyInput = "";
        HasStoredKey = true;
        Message = "API key saved (DPAPI-encrypted).";
    }

    [RelayCommand]
    private async Task ClearKeyAsync()
    {
        await _secrets.DeleteAsync(TranscriptionSettings.OpenAiApiKeySecretName);
        HasStoredKey = false;
    }

    /// <summary>Explicit user action: opens a real connection to the provider (no audio is sent).</summary>
    [RelayCommand]
    private async Task TestConnectionAsync()
    {
        Testing = true;
        HealthText = "Testing…";
        try
        {
            var key = await _secrets.GetAsync(TranscriptionSettings.OpenAiApiKeySecretName);
            var health = await _tester.TestAsync(_settings.Current.Transcription, key, LanguageMode, CancellationToken.None);
            HealthText = $"{(health.IsHealthy ? "OK" : "Failed")}: {health.Message}" + (health.Latency is { } l ? $" ({l.TotalMilliseconds:F0} ms, measured)" : "");
        }
        finally
        {
            Testing = false;
        }
    }
}

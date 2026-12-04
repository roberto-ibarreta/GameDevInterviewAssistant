using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InterviewAssistant.App.Services;
using InterviewAssistant.App.State;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Controls;

namespace InterviewAssistant.App.ViewModels;

public sealed partial class DashboardViewModel : PageViewModel
{
    private readonly ISettingsService _settings;
    private readonly ISessionRepository _repository;
    private readonly ILlmProviderFactory _llm;
    private readonly OverlayService _overlay;
    private bool _loading;

    [ObservableProperty] private string _providerSummary = "";
    [ObservableProperty] private string _languageSummary = "";
    [ObservableProperty] private string _providerName = "";
    [ObservableProperty] private string _transcriptionName = "";
    [ObservableProperty] private string _transcriptionDetail = "";
    [ObservableProperty] private string _captureName = "";
    [ObservableProperty] private string _captureDetail = "";
    [ObservableProperty] private int _sessionCount;
    [ObservableProperty] private AppTheme _theme;

    private readonly OnboardingService? _onboarding;

    public DashboardViewModel(ISettingsService settings, ISessionRepository repository, ILlmProviderFactory llm, OverlayService overlay, LiveSessionState session,
        OnboardingService? onboarding = null)
    {
        _onboarding = onboarding;
        _settings = settings;
        _repository = repository;
        _llm = llm;
        _overlay = overlay;
        Session = session;
        Refresh();
        settings.Changed += (_, _) => System.Windows.Application.Current?.Dispatcher.InvokeAsync(Refresh);
    }

    [RelayCommand]
    private void OpenSetup() => _onboarding?.Show();

    public override string Title => "Dashboard";
    public override string Section => "Workspace";
    public override string Subtitle => "Interview preparation and authorized live coaching for Unity, Godot, C# and multiplayer roles.";
    public override SymbolRegular Icon => SymbolRegular.Home24;
    public LiveSessionState Session { get; }
    public ObservableCollection<SessionSearchResult> RecentSessions { get; } = [];

    public IReadOnlyList<Option<AppTheme>> Themes { get; } =
    [
        new(AppTheme.System, "Follow Windows"),
        new(AppTheme.Dark, "Dark"),
        new(AppTheme.Light, "Light"),
    ];

    public override async Task OnNavigatedToAsync()
    {
        Refresh();
        var all = await _repository.SearchAsync(null);
        SessionCount = all.Count;
        RecentSessions.Clear();
        foreach (var s in all.Take(5)) RecentSessions.Add(s);
    }

    private void Refresh()
    {
        _loading = true;
        var s = _settings.Current;
        var p = s.ActiveProvider;
        ProviderSummary = p is null ? "No provider" :
            p.Kind == LlmProviderKind.Mock ? $"{p.Name} — canned demo answers" : $"{p.Name} ({p.Kind}, {p.Model})";
        ProviderName = p is null ? "None" : p.Kind == LlmProviderKind.Mock ? "Mock AI" : p.Kind.ToString();
        TranscriptionName = s.Transcription.Provider switch
        {
            TranscriptionProviderKind.OpenAIStreaming => "OpenAI Realtime",
            TranscriptionProviderKind.WhisperLocal => "Local Whisper",
            _ => "Mock",
        };
        TranscriptionDetail = s.Transcription.Provider == TranscriptionProviderKind.OpenAIStreaming ? s.Transcription.OpenAiModel
            : s.Transcription.Provider == TranscriptionProviderKind.WhisperLocal ? "Not available in this build" : "Scripted demo transcript";
        CaptureName = s.Audio.CaptureMode == AudioCaptureMode.WindowsDevices ? "Windows audio" : "Mock audio";
        CaptureDetail = s.Audio.CaptureMode == AudioCaptureMode.WindowsDevices ? "Microphone + system audio, separate" : "Generated test signal";
        LanguageSummary = $"Answers: {s.Language.AnswerLanguage}, order: {s.Language.DisplayOrder}, Pinyin: {(s.Language.ShowPinyin ? s.Language.PinyinFormat.ToString() : "hidden")}";
        Theme = s.Appearance.Theme;
        _loading = false;
    }

    partial void OnThemeChanged(AppTheme value)
    {
        if (_loading) return;
        _ = _settings.UpdateAsync(s => s with { Appearance = s.Appearance with { Theme = value } });
    }

    [RelayCommand]
    private void StartSession() => WeakReferenceMessenger.Default.Send(new NavigateMessage(typeof(InterviewSessionViewModel)));

    [RelayCommand]
    private void ToggleOverlay() => _overlay.Toggle();

    /// <summary>Quick-start navigation; the parameter is the page key used in the dashboard XAML.</summary>
    [RelayCommand]
    private void Navigate(string? page)
    {
        Type? target = page switch
        {
            "Session" => typeof(InterviewSessionViewModel),
            "History" => typeof(SessionHistoryViewModel),
            "Providers" => typeof(AiProvidersViewModel),
            "Audio" => typeof(AudioSettingsViewModel),
            "Transcription" => typeof(TranscriptionSettingsViewModel),
            "Language" => typeof(LanguageSettingsViewModel),
            "Prompt" => typeof(PromptEditorViewModel),
            "Privacy" => typeof(PrivacySettingsViewModel),
            _ => null,
        };
        if (target is not null) WeakReferenceMessenger.Default.Send(new NavigateMessage(target));
    }
}

public sealed partial class InterviewSessionViewModel : PageViewModel, IRecipient<RegenerateRequest>
{
    private readonly SessionRunner _runner;
    private readonly ISettingsService _settings;
    private readonly ILlmProviderFactory _llm;
    private readonly IDialogService _dialogs;
    private readonly ILogger<InterviewSessionViewModel> _log;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _consentConfirmed;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _externalAudioConfirmed;

    [ObservableProperty] private string _sessionName = "";
    [ObservableProperty] private bool _aiAuthorized;
    [ObservableProperty] private bool _transcriptionOnly;
    [ObservableProperty] private SessionKind _kind = SessionKind.Practice;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AskCommand))]
    private string _manualQuestion = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(PauseResumeCommand), nameof(AskCommand))]
    private bool _busy;

    /// <summary>User-facing reason the session cannot start (e.g. missing transcription key); empty when ready.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private string _startBlocker = "";

    public InterviewSessionViewModel(SessionRunner runner, LiveSessionState state, ISettingsService settings, ILlmProviderFactory llm,
        OverlayService overlay, IDialogService dialogs, AudioMonitor monitor, ILogger<InterviewSessionViewModel> log)
    {
        Monitor = monitor;
        WeakReferenceMessenger.Default.Register(this);
        _runner = runner;
        _settings = settings;
        _llm = llm;
        _dialogs = dialogs;
        _log = log;
        State = state;
        Overlay = overlay;
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LiveSessionState.IsRunning) or nameof(LiveSessionState.IsPaused))
            {
                StartCommand.NotifyCanExecuteChanged();
                StopCommand.NotifyCanExecuteChanged();
                PauseResumeCommand.NotifyCanExecuteChanged();
                AskCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(PauseResumeLabel));
                OnPropertyChanged(nameof(CanEditSetup));
            }
        };
    }

    public override string Title => "Interview Session";
    public override string Section => "Workspace";
    public override string Subtitle => "Live transcript, question detection and bilingual coaching suggestions.";
    public override SymbolRegular Icon => SymbolRegular.Live24;
    public LiveSessionState State { get; }
    public OverlayService Overlay { get; }
    public AudioMonitor Monitor { get; }
    public bool CanEditSetup => !State.IsRunning;
    public string PauseResumeLabel => State.IsPaused ? "Resume" : "Pause";

    public IReadOnlyList<Option<SessionKind>> Kinds { get; } =
    [
        new(SessionKind.Practice, "Practice"),
        new(SessionKind.Live, "Live interview (AI assistance must be permitted)"),
    ];

    public string ProviderWarning
    {
        get
        {
            var p = _settings.Current.ActiveProvider;
            if (p is null) return "No AI provider is configured.";
            if (!_llm.IsSupported(p.Kind)) return $"The active AI provider '{p.Name}' ({p.Kind}) is not available.";
            return p.Kind == LlmProviderKind.Mock
                ? "AI answers come from the offline Mock provider (canned demo text). Configure and activate a real provider on the AI Providers page."
                : "";
        }
    }

    /// <summary>Who receives the text sent for answers (shown before and during a session).</summary>
    public string AnswerRecipient
    {
        get
        {
            var p = _settings.Current.ActiveProvider;
            if (p is null) return "";
            return p.Kind == LlmProviderKind.Mock
                ? "Answers: offline Mock provider (nothing leaves this PC)."
                : $"Answers: {p.Name} ({p.Model}) receives the latest question, recent conversation, your candidate profile and the job description when AI assistance is on.";
        }
    }

    public IReadOnlyList<Option<ResponseLength>> ResponseLengths { get; } =
    [
        new(ResponseLength.VeryShort, "Very short"),
        new(ResponseLength.Short, "Short"),
        new(ResponseLength.Natural, "Natural"),
        new(ResponseLength.Detailed, "Detailed"),
    ];

    public IReadOnlyList<Option<AnswerLanguageMode>> AnswerLanguages { get; } =
    [
        new(AnswerLanguageMode.Both, "English + 中文"),
        new(AnswerLanguageMode.EnglishOnly, "English"),
        new(AnswerLanguageMode.MandarinOnly, "中文"),
    ];

    /// <summary>Changes apply to the next answer, also during a running session.</summary>
    public ResponseLength ResponseLength
    {
        get => _settings.Current.Language.ResponseLength;
        set
        {
            if (value == ResponseLength) return;
            _ = _settings.UpdateAsync(s => s with { Language = s.Language with { ResponseLength = value } });
            OnPropertyChanged();
        }
    }

    public AnswerLanguageMode AnswerLanguage
    {
        get => _settings.Current.Language.AnswerLanguage;
        set
        {
            if (value == AnswerLanguage) return;
            _ = _settings.UpdateAsync(s => s with { Language = s.Language with { AnswerLanguage = value } });
            OnPropertyChanged();
        }
    }

    [RelayCommand]
    private void CancelGeneration() => _runner.CancelGeneration();

    private TranscriptionSettings Tx => _settings.Current.Transcription;
    public bool RequiresExternalConfirmation => Tx.Provider.SendsAudioExternally();
    public bool IsMockTranscription => Tx.Provider == TranscriptionProviderKind.Mock;
    public string ExternalConfirmationText =>
        $"I agree that audio from this session is sent to {Tx.Provider.DisplayName()} (model {Tx.OpenAiModel}) for transcription.";

    public string TranscriptionSummary => IsMockTranscription
        ? "Transcription: SCRIPTED MOCK — the transcript below is a canned demo script, not your audio. Choose a real provider on the Transcription page."
        : $"Transcription: {Tx.Provider.DisplayName()} · capture: {(_settings.Current.Audio.CaptureMode == AudioCaptureMode.WindowsDevices ? "Windows audio devices" : "MOCK (no devices — select Windows audio devices on the Audio page)")}";

    public override Task OnNavigatedToAsync()
    {
        OnPropertyChanged(nameof(ProviderWarning));
        OnPropertyChanged(nameof(AnswerRecipient));
        OnPropertyChanged(nameof(ResponseLength));
        OnPropertyChanged(nameof(AnswerLanguage));
        OnPropertyChanged(nameof(RequiresExternalConfirmation));
        OnPropertyChanged(nameof(IsMockTranscription));
        OnPropertyChanged(nameof(ExternalConfirmationText));
        OnPropertyChanged(nameof(TranscriptionSummary));
        StartCommand.NotifyCanExecuteChanged();
        return RefreshReadinessAsync();
    }

    private async Task RefreshReadinessAsync()
    {
        try
        {
            StartBlockerIsAudio = _runner.CheckCapture() is not null;
            StartBlocker = await _runner.CheckReadinessAsync() ?? "";
        }
        catch (Exception ex)
        {
            _log.LogWarning("Readiness check failed: {Reason}", ex.Message);
            StartBlocker = "";
        }
    }

    /// <summary>The start blocker is fixed on the Audio page (otherwise on the Transcription page).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StartBlockerFixLabel))]
    private bool _startBlockerIsAudio;

    public string StartBlockerFixLabel => StartBlockerIsAudio ? "Open Audio settings" : "Open Transcription settings";

    [RelayCommand]
    private void FixStartBlocker() =>
        WeakReferenceMessenger.Default.Send(new NavigateMessage(StartBlockerIsAudio ? typeof(AudioSettingsViewModel) : typeof(TranscriptionSettingsViewModel)));

    partial void OnAiAuthorizedChanged(bool value)
    {
        if (State.IsRunning) _runner.SetAiAuthorized(value);
    }

    partial void OnTranscriptionOnlyChanged(bool value)
    {
        if (State.IsRunning) _runner.SetTranscriptionOnly(value);
    }

    private bool CanStart() => ConsentConfirmed && (!RequiresExternalConfirmation || ExternalAudioConfirmed) && !State.IsRunning && !Busy
        && string.IsNullOrEmpty(StartBlocker);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (Kind == SessionKind.Live && AiAuthorized && !TranscriptionOnly &&
            !_dialogs.Confirm("Confirm AI assistance is permitted",
                "Only enable live AI suggestions when the interviewer or organisation has explicitly allowed AI assistance for this interview.\n\nIs AI assistance permitted for this session?"))
        {
            AiAuthorized = false;
        }

        Busy = true;
        try
        {
            await _runner.StartAsync(new SessionStartOptions(SessionName, Kind, ConsentConfirmed, AiAuthorized, TranscriptionOnly, ExternalAudioConfirmed));
        }
        catch (SessionNotReadyException ex)
        {
            // Settings changed since the page was shown: show the reason inline, no dialog or stack trace.
            _log.LogWarning("Session not started: {Reason}", ex.Message);
            StartBlockerIsAudio = _runner.CheckCapture() is not null;
            StartBlocker = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Failed to start session");
            _dialogs.Error("Could not start session", ex.Message);
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand]
    private void OpenTranscriptionSettings() =>
        WeakReferenceMessenger.Default.Send(new NavigateMessage(typeof(TranscriptionSettingsViewModel)));

    private bool CanStop() => State.IsRunning && !Busy;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopAsync()
    {
        Busy = true;
        try
        {
            await _runner.StopAsync();
            ConsentConfirmed = false; // consent is per session
            ExternalAudioConfirmed = false;
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void PauseResume() => _runner.SetPaused(!State.IsPaused);

    private bool CanAsk() => State.IsRunning && !State.IsPaused && !Busy && !string.IsNullOrWhiteSpace(ManualQuestion);

    [RelayCommand(CanExecute = nameof(CanAsk))]
    private async Task AskAsync()
    {
        var q = ManualQuestion;
        ManualQuestion = "";
        await _runner.AskAsync(q);
    }

    public async void Receive(RegenerateRequest message)
    {
        try
        {
            if (!await _runner.RegenerateAsync(message.QuestionId, message.Variant))
                _dialogs.Info("Not available", "A new version can only be generated while a session is running with AI assistance authorized (not paused, not transcription-only).");
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Regenerate failed");
        }
    }

    [RelayCommand]
    private void ToggleOverlay() => Overlay.Toggle();

    [RelayCommand]
    private void TogglePrivacy() => State.PrivacyMode = !State.PrivacyMode;
}

/// <summary>A stored suggestion with the knowledge sources recorded for it (Session History).</summary>
public sealed class HistorySuggestionRow(StoredSuggestion suggestion, IReadOnlyList<StoredSuggestionSource> sources)
{
    public StoredSuggestion Suggestion { get; } = suggestion;
    public IReadOnlyList<StoredSuggestionSource> Sources { get; } = sources;
    public string Question => Suggestion.Question;
    public string EnglishText => Suggestion.EnglishText;
    public string MandarinText => Suggestion.MandarinText;
    public string PinyinText => Suggestion.PinyinText;
    public QuestionCategory Category => Suggestion.Category;
    public string ProviderName => Suggestion.ProviderName;
    public SuggestionStatus Status => Suggestion.Status;
    public string? Variant => Suggestion.Variant;
    public bool HasSources => Sources.Count > 0;
    /// <summary>Live Coding: the suggested code (selectable, never executed).</summary>
    public string Code => Suggestion.Code ?? "";
    public string CodeHeader => $"SUGGESTED CODE · {Core.Coding.CodingStreamParser.DisplayName(Suggestion.CodeLanguage ?? "")}";
    public string SourcesHeader => $"SOURCES ({Sources.Count}) · NOT PART OF THE SPOKEN ANSWER";
}

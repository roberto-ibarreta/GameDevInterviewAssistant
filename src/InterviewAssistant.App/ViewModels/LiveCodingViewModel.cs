using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InterviewAssistant.App.Services;
using InterviewAssistant.App.State;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Coding;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Controls;

namespace InterviewAssistant.App.ViewModels;

/// <summary>One captured screenshot in the page strip.</summary>
public sealed class CodingPageItem(int number, CapturedPage page, BitmapSource? thumbnail, IRelayCommand<CodingPageItem> remove)
{
    public int Number { get; } = number;
    public CapturedPage Page { get; } = page;
    public BitmapSource? Thumbnail { get; } = thumbnail;
    public string Label => $"Page {Number}";
    public string Details => $"{Page.WindowTitle} · {Page.Width}×{Page.Height} · {Page.CapturedUtc.ToLocalTime():HH:mm:ss}";
    public IRelayCommand<CodingPageItem> RemoveCommand { get; } = remove;
}

/// <summary>
/// Live Coding session: transcription of both sides like an interview session, plus screenshots of the active window
/// (captured with a hotkey, possibly several pages of a long file) from which the AI suggests a step-by-step talk track
/// and code. Same consent / AI-authorization gates as a live interview. Screenshots stay in memory.
/// </summary>
public sealed partial class LiveCodingViewModel : PageViewModel, IRecipient<LiveCodingHotkeyMessage>, IDisposable
{
    private readonly SessionRunner _runner;
    private readonly ISettingsService _settings;
    private readonly IScreenCapture _capture;
    private readonly GenerationRunner _generation;
    private readonly IDialogService _dialogs;
    private readonly ILogger<LiveCodingViewModel> _log;
    private readonly CodingPageSet _pages;
    private bool _capturing;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _consentConfirmed;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private bool _externalAudioConfirmed;

    [ObservableProperty] private string _sessionName = "";
    [ObservableProperty] private bool _aiAuthorized;
    [ObservableProperty] private string _instruction = "";
    /// <summary>Result of the last capture / send ("Page 2 added · sending in 3 s").</summary>
    [ObservableProperty] private string _captureStatus = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(PauseResumeCommand))]
    private bool _busy;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    private string _startBlocker = "";

    public LiveCodingViewModel(SessionRunner runner, LiveSessionState state, ISettingsService settings, IScreenCapture capture,
        GenerationRunner generation, OverlayService overlay, IDialogService dialogs, TimeProvider time, ILogger<LiveCodingViewModel> log)
    {
        _runner = runner;
        _settings = settings;
        _capture = capture;
        _generation = generation;
        _dialogs = dialogs;
        _log = log;
        State = state;
        Overlay = overlay;
        _pages = new CodingPageSet(time, settings.Current.LiveCoding.MaxPages);
        _pages.SendDue += () => Application.Current?.Dispatcher.InvokeAsync(() => Send(CodingTrigger.Pages, auto: true));
        WeakReferenceMessenger.Default.Register(this);
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(LiveSessionState.IsRunning) or nameof(LiveSessionState.IsPaused) or nameof(LiveSessionState.IsCodingSession))
            {
                StartCommand.NotifyCanExecuteChanged();
                StopCommand.NotifyCanExecuteChanged();
                PauseResumeCommand.NotifyCanExecuteChanged();
                CaptureCommand.NotifyCanExecuteChanged();
                SuggestCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(IsThisSessionRunning));
                OnPropertyChanged(nameof(CanEditSetup));
                OnPropertyChanged(nameof(PauseResumeLabel));
                OnPropertyChanged(nameof(OtherSessionRunning));
            }
        };
    }

    public override string Title => "Live Coding";
    public override string Section => "Workspace";
    public override string Subtitle => "Capture the code on screen and get a step-by-step explanation plus a solution.";
    public override SymbolRegular Icon => SymbolRegular.Code24;

    public LiveSessionState State { get; }
    public OverlayService Overlay { get; }
    public ObservableCollection<CodingPageItem> Pages { get; } = [];

    public bool IsThisSessionRunning => State.IsRunning && State.IsCodingSession;
    /// <summary>An interview session (not Live Coding) is running; only one session can run at a time.</summary>
    public bool OtherSessionRunning => State.IsRunning && !State.IsCodingSession;
    public bool CanEditSetup => !State.IsRunning;
    public string PauseResumeLabel => State.IsPaused ? "Resume" : "Pause";
    public bool HasPages => Pages.Count > 0;
    public string PagesHeader => $"CAPTURED PAGES ({Pages.Count}/{_pages.MaxPages}) · oldest first";

    private OverlaySettings Keys => _settings.Current.Overlay;
    public string HotkeyHelp =>
        $"{Keys.CaptureCodeHotkey}: capture the active window as a page (scroll, capture again for the next page). " +
        $"{Keys.SendCodeHotkey}: send now. {Keys.ClearCodeHotkey}: clear the pages. " +
        (AutoSendDelaySeconds > 0 ? $"Pages are sent {AutoSendDelaySeconds} s after the last capture." : "Pages are sent only when you press send.");

    public IReadOnlyList<Option<CodeLanguage>> Languages { get; } =
    [
        new(CodeLanguage.Auto, "Auto (follow the code on screen)"),
        new(CodeLanguage.CSharp, "C#"),
        new(CodeLanguage.Hlsl, "HLSL"),
        new(CodeLanguage.Cpp, "C++"),
        new(CodeLanguage.Python, "Python"),
        new(CodeLanguage.GDScript, "GDScript"),
    ];

    public IReadOnlyList<Option<int>> AutoSendDelays { get; } =
    [
        new(0, "Off (send with the hotkey)"),
        new(2, "2 seconds"),
        new(3, "3 seconds"),
        new(5, "5 seconds"),
        new(10, "10 seconds"),
    ];

    public CodeLanguage Language
    {
        get => _settings.Current.LiveCoding.Language;
        set
        {
            if (value == Language) return;
            _ = _settings.UpdateAsync(s => s with { LiveCoding = s.LiveCoding with { Language = value } });
            OnPropertyChanged();
        }
    }

    public bool AutoUpdateOnQuestions
    {
        get => _settings.Current.LiveCoding.AutoUpdateOnQuestions;
        set
        {
            if (value == AutoUpdateOnQuestions) return;
            _ = _settings.UpdateAsync(s => s with { LiveCoding = s.LiveCoding with { AutoUpdateOnQuestions = value } });
            OnPropertyChanged();
        }
    }

    public int AutoSendDelaySeconds
    {
        get => _settings.Current.LiveCoding.AutoSendDelayMs / 1000;
        set
        {
            if (value == AutoSendDelaySeconds) return;
            _ = _settings.UpdateAsync(s => s with { LiveCoding = s.LiveCoding with { AutoSendDelayMs = value * 1000 } });
            OnPropertyChanged();
            OnPropertyChanged(nameof(HotkeyHelp));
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

    public IReadOnlyList<Option<AnswerLanguageMode>> AnswerLanguages { get; } =
    [
        new(AnswerLanguageMode.Both, "English + 中文"),
        new(AnswerLanguageMode.EnglishOnly, "English"),
        new(AnswerLanguageMode.MandarinOnly, "中文"),
    ];

    /// <summary>Who receives the screenshots and conversation, or why nobody can.</summary>
    public string Recipient
    {
        get
        {
            var plan = InterviewSessionCoordinator.PlanCoding(_generation.Router, _settings.Current, hasImages: true, out var reason);
            if (plan.Count == 0) return reason ?? "No AI provider can receive screenshots.";
            var p = plan[0];
            return p.Kind == LlmProviderKind.Mock
                ? "Suggestions: offline Mock provider (canned demo; it does not read your screen and nothing leaves this PC)."
                : $"Screenshots you capture, the recent conversation and the latest question are sent to {p.Name} ({p.Model}). Screenshots are kept in memory only.";
        }
    }

    public bool RecipientIsProblem => InterviewSessionCoordinator.PlanCoding(_generation.Router, _settings.Current, hasImages: true, out _).Count == 0;

    private TranscriptionSettings Tx => _settings.Current.Transcription;
    public bool RequiresExternalConfirmation => Tx.Provider.SendsAudioExternally();
    public string ExternalConfirmationText =>
        $"I agree that audio from this session is sent to {Tx.Provider.DisplayName()} (model {Tx.OpenAiModel}) for transcription.";

    public override async Task OnNavigatedToAsync()
    {
        foreach (var name in new[] { nameof(Language), nameof(AutoUpdateOnQuestions), nameof(AutoSendDelaySeconds), nameof(AnswerLanguage),
                     nameof(Recipient), nameof(RecipientIsProblem), nameof(RequiresExternalConfirmation), nameof(ExternalConfirmationText), nameof(HotkeyHelp) })
            OnPropertyChanged(name);
        StartCommand.NotifyCanExecuteChanged();
        try
        {
            StartBlocker = await _runner.CheckReadinessAsync() ?? "";
        }
        catch (Exception ex)
        {
            _log.LogWarning("Readiness check failed: {Reason}", ex.Message);
            StartBlocker = "";
        }
    }

    private bool CanStart() => ConsentConfirmed && (!RequiresExternalConfirmation || ExternalAudioConfirmed) && !State.IsRunning && !Busy
        && string.IsNullOrEmpty(StartBlocker);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (AiAuthorized && !_dialogs.Confirm("Confirm AI assistance is permitted",
                "Only use Live Coding suggestions when the interviewer or organisation has explicitly allowed AI assistance for this exercise.\n\nIs AI assistance permitted for this session?"))
        {
            AiAuthorized = false;
        }

        Busy = true;
        try
        {
            ClearPages(announce: false);
            await _runner.StartAsync(new SessionStartOptions(SessionName, SessionKind.LiveCoding, ConsentConfirmed, AiAuthorized, TranscriptionOnly: false, ExternalAudioConfirmed));
            CaptureStatus = AiAuthorized ? "" : "AI assistance is off: captures are kept, but nothing is sent until you turn it on.";
        }
        catch (SessionNotReadyException ex)
        {
            _log.LogWarning("Live coding session not started: {Reason}", ex.Message);
            StartBlocker = ex.Message;
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Failed to start live coding session");
            _dialogs.Error("Could not start session", ex.Message);
        }
        finally
        {
            Busy = false;
        }
    }

    private bool CanStop() => IsThisSessionRunning && !Busy;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private async Task StopAsync()
    {
        Busy = true;
        try
        {
            await _runner.StopAsync();
            ClearPages(announce: false);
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

    partial void OnAiAuthorizedChanged(bool value)
    {
        if (IsThisSessionRunning) _runner.SetAiAuthorized(value);
    }

    public void Receive(LiveCodingHotkeyMessage message)
    {
        switch (message.Action)
        {
            case LiveCodingHotkey.Capture: _ = CaptureAsync(); break;
            case LiveCodingHotkey.Send: Send(CodingTrigger.Pages, auto: false); break;
            case LiveCodingHotkey.Clear: ClearPages(announce: true); break;
        }
    }

    private bool CanCapture() => IsThisSessionRunning;

    /// <summary>Captures the active window as one more page (or replaces the page showing the same view).</summary>
    [RelayCommand(CanExecute = nameof(CanCapture))]
    private async Task CaptureAsync()
    {
        if (!IsThisSessionRunning)
        {
            CaptureStatus = "Start a Live Coding session first, then capture.";
            return;
        }
        if (_capturing) return;
        _capturing = true;
        try
        {
            var page = await _capture.CaptureActiveWindowAsync(CancellationToken.None);
            var delay = TimeSpan.FromMilliseconds(_settings.Current.LiveCoding.AutoSendDelayMs);
            _pages.MaxPages = _settings.Current.LiveCoding.MaxPages;
            var result = _pages.Add(page, State.AiAuthorized && !State.IsPaused ? delay : TimeSpan.Zero);
            RefreshPages();
            var what = result.Outcome switch
            {
                PageAddOutcome.ReplacedSameView => $"Page {result.Index + 1} updated (same view as before)",
                PageAddOutcome.AddedDroppedOldest => $"Page {result.Index + 1} added; the oldest page was dropped (max {_pages.MaxPages})",
                _ => $"Page {result.Index + 1} added",
            };
            CaptureStatus = what + (!State.AiAuthorized ? " · AI assistance is off, nothing is sent"
                : State.IsPaused ? " · paused, nothing is sent"
                : delay > TimeSpan.Zero ? $" · sending in {delay.TotalSeconds:0} s ({Keys.SendCodeHotkey} sends now)"
                : $" · press {Keys.SendCodeHotkey} to send");
        }
        catch (ScreenCaptureException ex)
        {
            CaptureStatus = "Capture failed: " + ex.Message;
            _log.LogWarning("Screen capture failed: {Reason}", ex.Message);
        }
        catch (Exception ex)
        {
            CaptureStatus = "Capture failed: " + ex.Message;
            _log.LogError(ex, "Screen capture failed");
        }
        finally
        {
            _capturing = false;
            UpdateOverlayText();
        }
    }

    private bool CanSuggest() => IsThisSessionRunning;

    /// <summary>Suggests now from the captured pages (if any), the conversation and the optional instruction.</summary>
    [RelayCommand(CanExecute = nameof(CanSuggest))]
    private void Suggest() => Send(CodingTrigger.Manual, auto: false);

    private void Send(CodingTrigger trigger, bool auto)
    {
        if (!IsThisSessionRunning)
        {
            if (!auto) CaptureStatus = "Start a Live Coding session first.";
            return;
        }
        var pages = _pages.TakeForSend();
        if (trigger == CodingTrigger.Pages && pages.Count == 0)
        {
            CaptureStatus = $"No pages captured yet: press {Keys.CaptureCodeHotkey} in the window with the code.";
            UpdateOverlayText();
            return;
        }
        var instruction = string.IsNullOrWhiteSpace(Instruction) ? null : Instruction.Trim();
        if (_runner.RequestCodingSuggestion(pages, trigger, instruction))
        {
            CaptureStatus = pages.Count > 0 ? $"Sent {pages.Count} page{(pages.Count == 1 ? "" : "s")}." : "Suggesting from the conversation.";
        }
        else
        {
            CaptureStatus = "Not sent: AI assistance must be authorized and the session not paused.";
        }
        UpdateOverlayText();
    }

    [RelayCommand]
    private void ClearAll() => ClearPages(announce: true);

    private void ClearPages(bool announce)
    {
        _pages.Clear();
        _runner.SetCodingPages([]);
        RefreshPages();
        if (announce) CaptureStatus = "Pages cleared.";
        UpdateOverlayText();
    }

    [RelayCommand]
    private void RemovePage(CodingPageItem? item)
    {
        if (item is null) return;
        _pages.RemoveAt(item.Number - 1);
        _runner.SetCodingPages(_pages.Pages);
        RefreshPages();
        CaptureStatus = $"Page {item.Number} removed.";
        UpdateOverlayText();
    }

    private void RefreshPages()
    {
        Pages.Clear();
        var n = 0;
        foreach (var p in _pages.Pages) Pages.Add(new CodingPageItem(++n, p, Thumbnail(p), RemovePageCommand));
        OnPropertyChanged(nameof(HasPages));
        OnPropertyChanged(nameof(PagesHeader));
    }

    private void UpdateOverlayText()
    {
        if (!State.IsCodingSession) return;
        var count = _pages.Count;
        State.CodingPagesText = count == 0 && CaptureStatus.Length == 0 ? ""
            : $"{count} page{(count == 1 ? "" : "s")} captured" + (CaptureStatus.Length > 0 ? " · " + CaptureStatus : "");
    }

    internal static BitmapSource? Thumbnail(CapturedPage page)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = 180;
            image.StreamSource = new MemoryStream(page.Image);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException)
        {
            return null;
        }
    }

    [RelayCommand]
    private void ToggleOverlay() => Overlay.Toggle();

    [RelayCommand]
    private void TogglePrivacy() => State.PrivacyMode = !State.PrivacyMode;

    [RelayCommand]
    private void OpenOverlaySettings() => WeakReferenceMessenger.Default.Send(new NavigateMessage(typeof(OverlaySettingsViewModel)));

    [RelayCommand]
    private void OpenProviders() => WeakReferenceMessenger.Default.Send(new NavigateMessage(typeof(AiProvidersViewModel)));

    public void Dispose() => _pages.Dispose();
}

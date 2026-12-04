using System.Collections.ObjectModel;
using System.IO;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InterviewAssistant.App.Services;
using InterviewAssistant.App.State;
using InterviewAssistant.Core;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Prompting;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Evaluation;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Language;
using InterviewAssistant.Windows;
using Wpf.Ui.Controls;

namespace InterviewAssistant.App.ViewModels;

/// <summary>Language and dialogue settings. Every change is saved and applied immediately, including mid-session.</summary>
public sealed partial class LanguageSettingsViewModel : PageViewModel
{
    private readonly ISettingsService _settings;
    private bool _loading;

    [ObservableProperty] private TranscriptionLanguageMode _transcriptionLanguage;
    [ObservableProperty] private AnswerLanguageMode _answerLanguage;
    [ObservableProperty] private bool _showPinyin;
    [ObservableProperty] private PinyinFormat _pinyinFormat;
    [ObservableProperty] private BilingualOrder _displayOrder;
    [ObservableProperty] private bool _sentenceAlignment;
    [ObservableProperty] private ResponseStyle _responseStyle;
    [ObservableProperty] private ResponseLength _responseLength;
    [ObservableProperty] private double _questionCompletionMs;
    [ObservableProperty] private double _answerDelayMs;
    [ObservableProperty] private double _followUpWindowSeconds;
    [ObservableProperty] private bool _respondToIntroductionsAndClosings;
    [ObservableProperty] private bool _llmAssistedClassification;
    [ObservableProperty] private double _contextBudgetTokens;
    [ObservableProperty] private double _englishFontSize;
    [ObservableProperty] private double _mandarinFontSize;
    [ObservableProperty] private double _pinyinFontSize;
    [ObservableProperty] private string _pinyinColor = "";
    [ObservableProperty] private string _colorError = "";

    public LanguageSettingsViewModel(ISettingsService settings, IPinyinService pinyin, DisplayState display)
    {
        _settings = settings;
        Display = display;
        Load(settings.Current);
        // The session page can change answer language / length during a session: mirror those here.
        settings.Changed += (_, e) => System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (e.Current.Language.AnswerLanguage == AnswerLanguage && e.Current.Language.ResponseLength == ResponseLength) return;
            _loading = true;
            AnswerLanguage = e.Current.Language.AnswerLanguage;
            ResponseLength = e.Current.Language.ResponseLength;
            _loading = false;
            OnPropertyChanged(nameof(IsBilingual));
        });
        Preview = BuildPreview(display, pinyin);
    }

    public override string Title => "Language & Dialogue";
    public override string Section => "Configure";
    public override string Subtitle => "Answer language, Pinyin and display. Changes apply instantly, even mid-session.";
    public override SymbolRegular Icon => SymbolRegular.LocalLanguage24;
    public DisplayState Display { get; }
    public AnswerViewModel Preview { get; }
    public bool IsBilingual => AnswerLanguage == AnswerLanguageMode.Both;

    public IReadOnlyList<Option<TranscriptionLanguageMode>> TranscriptionLanguages { get; } =
    [
        new(TranscriptionLanguageMode.AutoEnglishMandarin, "Automatic English / Mandarin detection"),
        new(TranscriptionLanguageMode.EnglishOnly, "English only"),
        new(TranscriptionLanguageMode.MandarinOnly, "Mandarin only"),
    ];

    public IReadOnlyList<Option<AnswerLanguageMode>> AnswerLanguages { get; } =
    [
        new(AnswerLanguageMode.Both, "Both English and Mandarin"),
        new(AnswerLanguageMode.EnglishOnly, "English only"),
        new(AnswerLanguageMode.MandarinOnly, "Mandarin only"),
    ];

    public IReadOnlyList<Option<PinyinFormat>> PinyinFormats { get; } =
    [
        new(PinyinFormat.ToneMarks, "Hanyu Pinyin with tone marks (nǐ hǎo)"),
        new(PinyinFormat.ToneNumbers, "Hanyu Pinyin with tone numbers (ni3 hao3)"),
        new(PinyinFormat.NoTones, "Hanyu Pinyin without tones (ni hao)"),
    ];

    public IReadOnlyList<Option<BilingualOrder>> Orders { get; } =
    [
        new(BilingualOrder.MandarinFirst, "Mandarin first"),
        new(BilingualOrder.EnglishFirst, "English first"),
    ];

    public IReadOnlyList<Option<ResponseStyle>> Styles { get; } =
    [
        new(ResponseStyle.NaturalSpoken, "Natural spoken conversation"),
        new(ResponseStyle.ShortDirect, "Short and direct"),
        new(ResponseStyle.DetailedTechnical, "Detailed technical explanation"),
        new(ResponseStyle.Behavioral, "Behavioral (situation, action, result)"),
        new(ResponseStyle.TechnicalClarification, "Technical clarification"),
        new(ResponseStyle.ArchitectureDiscussion, "Architecture discussion"),
    ];

    public IReadOnlyList<Option<ResponseLength>> Lengths { get; } =
    [
        new(ResponseLength.VeryShort, "Very short (about 10–25 words)"),
        new(ResponseLength.Short, "Short (about 25–50 words)"),
        new(ResponseLength.Natural, "Natural (about 35–90 words)"),
        new(ResponseLength.Detailed, "Detailed (about 90–180 words)"),
    ];

    public IReadOnlyList<string> ColorPresets { get; } = ["#FF7FB2FF", "#FF9CDCFE", "#FFB5E48C", "#FFFFD166", "#FFF4A6C0", "#FF8A8A8A"];

    private void Load(AppSettings s)
    {
        var l = s.Language;
        var c = s.Conversation;
        _loading = true;
        ResponseLength = l.ResponseLength;
        QuestionCompletionMs = c.QuestionCompletionMs;
        AnswerDelayMs = c.AnswerDelayMs;
        FollowUpWindowSeconds = c.FollowUpWindowSeconds;
        RespondToIntroductionsAndClosings = c.RespondToIntroductionsAndClosings;
        LlmAssistedClassification = c.LlmAssistedClassification;
        ContextBudgetTokens = c.ContextBudgetTokens;
        TranscriptionLanguage = l.TranscriptionLanguage;
        AnswerLanguage = l.AnswerLanguage;
        ShowPinyin = l.ShowPinyin;
        PinyinFormat = l.PinyinFormat;
        DisplayOrder = l.DisplayOrder;
        SentenceAlignment = l.SentenceAlignment;
        ResponseStyle = l.ResponseStyle;
        EnglishFontSize = l.EnglishFontSize;
        MandarinFontSize = l.MandarinFontSize;
        PinyinFontSize = l.PinyinFontSize;
        PinyinColor = l.PinyinColor;
        _loading = false;
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading || e.PropertyName is nameof(ColorError) or nameof(IsBilingual)) return;
        if (e.PropertyName == nameof(AnswerLanguage)) OnPropertyChanged(nameof(IsBilingual));
        if (e.PropertyName == nameof(PinyinColor))
        {
            ColorError = LanguageSettings.IsValidColor(PinyinColor) ? "" : "Use #RRGGBB or #AARRGGBB";
            if (ColorError.Length > 0) return;
        }
        _ = SaveAsync();
    }

    private Task SaveAsync() => _settings.UpdateAsync(s => s with
    {
        Language = s.Language with
        {
            TranscriptionLanguage = TranscriptionLanguage,
            AnswerLanguage = AnswerLanguage,
            ShowPinyin = ShowPinyin,
            PinyinFormat = PinyinFormat,
            DisplayOrder = DisplayOrder,
            SentenceAlignment = SentenceAlignment,
            ResponseStyle = ResponseStyle,
            ResponseLength = ResponseLength,
            EnglishFontSize = EnglishFontSize,
            MandarinFontSize = MandarinFontSize,
            PinyinFontSize = PinyinFontSize,
            PinyinColor = LanguageSettings.IsValidColor(PinyinColor) ? PinyinColor : s.Language.PinyinColor,
        },
        Conversation = s.Conversation with
        {
            QuestionCompletionMs = (int)QuestionCompletionMs,
            AnswerDelayMs = (int)AnswerDelayMs,
            FollowUpWindowSeconds = (int)FollowUpWindowSeconds,
            RespondToIntroductionsAndClosings = RespondToIntroductionsAndClosings,
            LlmAssistedClassification = LlmAssistedClassification,
            ContextBudgetTokens = (int)ContextBudgetTokens,
        },
    });

    [RelayCommand]
    private void UsePreset(string color) => PinyinColor = color;

    [RelayCommand]
    private void RestoreDefaults() => Load(new AppSettings());

    private static AnswerViewModel BuildPreview(DisplayState display, IPinyinService pinyin)
    {
        var q = new DetectedQuestion("preview", "How would you sync player movement?", QuestionCategory.MultiplayerNetworking, DetectedLanguage.English, false, TimeSpan.Zero);
        var vm = new AnswerViewModel("preview", q, display, pinyin);
        (string Zh, string En)[] sample =
        [
            ("我会用服务器权威的架构，客户端先做预测。", "I'd use a server-authoritative setup, and the client predicts locally."),
            ("收到快照以后，再重新同步状态，这行代码很关键。", "When a snapshot arrives, it resyncs state — that line of code is key."),
        ];
        for (var i = 0; i < sample.Length; i++)
        {
            vm.Apply(new AnswerLineEvent("preview", AnswerPartKind.Answer, AnswerLang.Mandarin, i + 1, sample[i].Zh, true, pinyin.Convert(sample[i].Zh)));
            vm.Apply(new AnswerLineEvent("preview", AnswerPartKind.Answer, AnswerLang.English, i + 1, sample[i].En, true, null));
        }
        vm.Finish(new AnswerFinishedEvent("preview", AnswerOutcome.Completed, new LatencyMetrics(null, null, null, null), null));
        return vm;
    }
}

public sealed partial class OverlaySettingsViewModel : PageViewModel
{
    private readonly ISettingsService _settings;
    private bool _loading;

    [ObservableProperty] private bool _enabled;
    [ObservableProperty] private double _opacity;
    [ObservableProperty] private bool _compact;
    [ObservableProperty] private bool _alwaysOnTop;
    [ObservableProperty] private bool _avoidFocusStealing;
    [ObservableProperty] private double _captionFontSize;
    [ObservableProperty] private bool _showCandidateCaptions;
    [ObservableProperty] private bool _showConcepts;
    [ObservableProperty] private string _toggleHotkey = "";
    [ObservableProperty] private string _privacyHotkey = "";
    [ObservableProperty] private string _captureCodeHotkey = "";
    [ObservableProperty] private string _sendCodeHotkey = "";
    [ObservableProperty] private string _clearCodeHotkey = "";
    [ObservableProperty] private string _hotkeyError = "";
    [ObservableProperty] private double _backgroundOpacity;
    [ObservableProperty] private double _captionLineSpacing;
    [ObservableProperty] private bool _lockPosition;
    [ObservableProperty] private bool _autoScroll;

    public OverlaySettingsViewModel(ISettingsService settings, OverlayService overlay, HotkeyService hotkeys)
    {
        _settings = settings;
        Overlay = overlay;
        Hotkeys = hotkeys;
        Load(settings.Current.Overlay);
        settings.Changed += (_, e) =>
        {
            // Changes made on the overlay itself (layout, lock) are reflected here.
            if (e.Previous.Overlay.Layout != e.Current.Overlay.Layout || e.Previous.Overlay.LockPosition != e.Current.Overlay.LockPosition)
                System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => Load(e.Current.Overlay));
        };
    }

    public override string Title => "Overlay";
    public override string Section => "System";
    public override string Subtitle => "Floating window for captions and suggestions. It is visible to screen capture.";
    public override SymbolRegular Icon => SymbolRegular.WindowNew24;
    public OverlayService Overlay { get; }
    public HotkeyService Hotkeys { get; }

    private void Load(OverlaySettings o)
    {
        _loading = true;
        Enabled = o.Enabled;
        Opacity = o.Opacity;
        Compact = o.Layout == OverlayLayout.Compact;
        AlwaysOnTop = o.AlwaysOnTop;
        AvoidFocusStealing = o.AvoidFocusStealing;
        CaptionFontSize = o.CaptionFontSize;
        ShowCandidateCaptions = o.ShowCandidateCaptions;
        ShowConcepts = o.ShowConcepts;
        ToggleHotkey = o.ToggleOverlayHotkey;
        PrivacyHotkey = o.PrivacyModeHotkey;
        CaptureCodeHotkey = o.CaptureCodeHotkey;
        SendCodeHotkey = o.SendCodeHotkey;
        ClearCodeHotkey = o.ClearCodeHotkey;
        BackgroundOpacity = o.BackgroundOpacity;
        CaptionLineSpacing = o.CaptionLineSpacing;
        LockPosition = o.LockPosition;
        AutoScroll = o.AutoScroll;
        _loading = false;
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (_loading || e.PropertyName is nameof(HotkeyError)) return;
        var errors = new List<string>();
        if (!HotkeyGesture.TryParse(ToggleHotkey, out _)) errors.Add($"'{ToggleHotkey}' is not a valid hotkey");
        if (!HotkeyGesture.TryParse(PrivacyHotkey, out _)) errors.Add($"'{PrivacyHotkey}' is not a valid hotkey");
        foreach (var h in new[] { CaptureCodeHotkey, SendCodeHotkey, ClearCodeHotkey })
            if (!HotkeyGesture.TryParse(h, out _)) errors.Add($"'{h}' is not a valid hotkey");
        HotkeyError = errors.Count == 0 ? "" : string.Join("; ", errors) + " (use e.g. Ctrl+Alt+O).";
        _ = _settings.UpdateAsync(s => s with
        {
            Overlay = s.Overlay with
            {
                Enabled = Enabled,
                Opacity = Opacity,
                Layout = Compact ? OverlayLayout.Compact : OverlayLayout.Expanded,
                AlwaysOnTop = AlwaysOnTop,
                AvoidFocusStealing = AvoidFocusStealing,
                CaptionFontSize = CaptionFontSize,
                ShowCandidateCaptions = ShowCandidateCaptions,
                ShowConcepts = ShowConcepts,
                ToggleOverlayHotkey = HotkeyGesture.TryParse(ToggleHotkey, out var t) ? t.ToString() : s.Overlay.ToggleOverlayHotkey,
                PrivacyModeHotkey = HotkeyGesture.TryParse(PrivacyHotkey, out var p) ? p.ToString() : s.Overlay.PrivacyModeHotkey,
                CaptureCodeHotkey = HotkeyGesture.TryParse(CaptureCodeHotkey, out var cc) ? cc.ToString() : s.Overlay.CaptureCodeHotkey,
                SendCodeHotkey = HotkeyGesture.TryParse(SendCodeHotkey, out var sc) ? sc.ToString() : s.Overlay.SendCodeHotkey,
                ClearCodeHotkey = HotkeyGesture.TryParse(ClearCodeHotkey, out var xc) ? xc.ToString() : s.Overlay.ClearCodeHotkey,
                BackgroundOpacity = BackgroundOpacity,
                CaptionLineSpacing = CaptionLineSpacing,
                LockPosition = LockPosition,
                AutoScroll = AutoScroll,
            },
        });
    }

    [RelayCommand] private void ShowOverlay() => Overlay.Show();
    [RelayCommand] private void HideOverlay() => Overlay.Hide();
    [RelayCommand] private void ResetPosition() => Overlay.ResetPosition();

    /// <summary>Restores every overlay setting (appearance, behaviour, hotkeys, size and position) to its default.</summary>
    [RelayCommand]
    private async Task RestoreDefaultsAsync()
    {
        var defaults = new OverlaySettings();
        await _settings.UpdateAsync(s => s with { Overlay = defaults with { Enabled = s.Overlay.Enabled } });
        Load(_settings.Current.Overlay);
        HotkeyError = "";
        Overlay.ResetBounds();
    }
}

public sealed partial class ChecklistItem(string text) : ObservableObject
{
    [ObservableProperty] private bool _done;
    public string Text { get; } = text;
}

public sealed partial class PrivacySettingsViewModel : PageViewModel
{
    private readonly ISettingsService _settings;
    private readonly ISessionRepository _repository;
    private readonly IDialogService _dialogs;
    private readonly AppPaths _paths;

    [ObservableProperty] private bool _logSensitiveContent;
    [ObservableProperty] private bool _storeTranscripts;
    [ObservableProperty] private bool _storeSuggestions;
    [ObservableProperty] private double _retentionDays;
    [ObservableProperty] private string _message = "";

    private readonly KnowledgeService _knowledge;
    private readonly ProfileService _profiles;

    public PrivacySettingsViewModel(ISettingsService settings, ISessionRepository repository, IDialogService dialogs, AppPaths paths, LiveSessionState state,
        KnowledgeService knowledge, ProfileService profiles)
    {
        _knowledge = knowledge;
        _profiles = profiles;
        _settings = settings;
        _repository = repository;
        _dialogs = dialogs;
        _paths = paths;
        State = state;
        var p = settings.Current.Privacy;
        LogSensitiveContent = p.LogSensitiveContent;
        StoreTranscripts = p.StoreTranscripts;
        StoreSuggestions = p.StoreSuggestions;
        RetentionDays = p.RetentionDays;
    }

    public override string Title => "Privacy";
    public override string Section => "System";
    public override string Subtitle => "Local-first storage, retention and screen-sharing safety.";
    public override SymbolRegular Icon => SymbolRegular.ShieldLock24;
    public LiveSessionState State { get; }
    public string DataFolder => _paths.Root;

    public ObservableCollection<ChecklistItem> ScreenShareChecklist { get; } =
    [
        new("Share a single application window (e.g. your IDE or browser), not the entire screen."),
        new("Turn on presentation privacy mode (or hide the overlay) before you start sharing."),
        new("Close the Session History and Prompt Editor pages if they contain private notes."),
        new("Confirm with the interviewer whether AI assistance is permitted; if not, use transcription-only mode or stop the session."),
        new("Remember: this app does not and cannot guarantee it is invisible to full-desktop capture."),
    ];

    public IReadOnlyList<string> Facts { get; } =
    [
        "Raw audio is never stored.",
        "API keys are encrypted with Windows DPAPI and never written to settings or logs.",
        "Transcripts and suggestions are stored locally in SQLite only; nothing is uploaded except to the AI / transcription providers you configure.",
        "Live answer generation requires recording consent and an explicit per-session AI-authorization toggle.",
        "Profiles, resumes, project files, job profiles, knowledge documents, embeddings, mock interviews and preparation reports are stored only in the local database. Deleting a profile deletes its facts, projects, documents and preparation reports.",
        "Imported documents are read, never executed; links in them are never opened; detected secrets are redacted before indexing.",
        "Only the retrieved snippets (within the knowledge token budget) are sent to the AI provider with an answer. Remote embedding endpoints and AI extraction are off until you enable them.",
    ];

    [RelayCommand]
    private async Task SaveAsync()
    {
        await _settings.UpdateAsync(s => s with
        {
            Privacy = s.Privacy with
            {
                LogSensitiveContent = LogSensitiveContent,
                StoreTranscripts = StoreTranscripts,
                StoreSuggestions = StoreSuggestions,
                RetentionDays = (int)RetentionDays,
            },
        });
        Message = $"Saved at {DateTime.Now:HH:mm:ss}.";
    }

    /// <summary>Deletes all profiles, jobs, mock interviews, preparation reports and imported documents (packs stay).</summary>
    [RelayCommand]
    private async Task DeleteAllKnowledgeDataAsync()
    {
        if (!_dialogs.Confirm("Delete profiles and knowledge data",
                "Permanently delete every candidate profile (facts, projects, resumes, project files), job profile, mock interview, preparation report, imported document, embedding and custom term? Built-in knowledge packs are kept. This cannot be undone."))
            return;
        var n = await new InterviewAssistant.Storage.SqliteDataMaintenance(_paths.DatabaseFile).DeletePersonalKnowledgeDataAsync();
        await _settings.UpdateAsync(s => s with { ActiveCandidateProfileId = null, ActiveJobProfileId = null, Candidate = new CandidateProfile() });
        await _profiles.MirrorActiveAsync();
        await _knowledge.ReloadTerminologyAsync();
        Message = $"Deleted {n} record(s) and compacted the database at {DateTime.Now:HH:mm:ss}.";
    }

    [RelayCommand]
    private async Task DeleteAllSessionsAsync()
    {
        if (!_dialogs.Confirm("Delete all sessions", "Permanently delete ALL stored sessions, transcripts and suggestions? This cannot be undone.")) return;
        await _repository.DeleteAllAsync();
        Message = "All sessions deleted and the database compacted.";
    }

    [RelayCommand]
    private void OpenDataFolder() => _dialogs.OpenFolder(_paths.Root);

    // ---- Backup and restore ----

    [ObservableProperty] private string _backupPassword = "";
    [ObservableProperty] private bool _restoreSettings = true;
    [ObservableProperty] private bool _backupBusy;

    private Storage.BackupManager Backups => new(_paths.DatabaseFile, _paths.SettingsFile);

    [RelayCommand]
    private async Task CreateBackupAsync()
    {
        var path = _dialogs.SaveFile("Create backup", $"Backup (*{Storage.BackupManager.Extension})|*{Storage.BackupManager.Extension}",
            $"GameDevInterviewAssistant-{DateTime.Now:yyyy-MM-dd}{Storage.BackupManager.Extension}");
        if (path is null) return;
        BackupBusy = true;
        try
        {
            if (_settings is Storage.JsonSettingsService json) await json.FlushAsync(); // include the latest settings
            var m = await Backups.CreateAsync(path, AppInfo.Version, string.IsNullOrEmpty(BackupPassword) ? null : BackupPassword, null, CancellationToken.None);
            Message = $"Backup created ({m.Entries.Sum(e => e.Bytes) / 1024.0 / 1024.0:0.0} MB of data{(string.IsNullOrEmpty(BackupPassword) ? ", not encrypted" : ", encrypted")}). API keys are not included.";
        }
        catch (Storage.BackupException ex) { _dialogs.Error("Backup", ex.Message); }
        finally { BackupBusy = false; }
    }

    [RelayCommand]
    private async Task ValidateBackupAsync()
    {
        var path = _dialogs.OpenFile("Validate backup", $"Backup (*{Storage.BackupManager.Extension})|*{Storage.BackupManager.Extension}");
        if (path is null) return;
        BackupBusy = true;
        try
        {
            var p = await Backups.ValidateAsync(path, NullIfEmpty(BackupPassword), CancellationToken.None);
            _dialogs.Info("Backup is valid", Describe(p));
        }
        catch (Storage.BackupException ex) { _dialogs.Error("Backup is not valid", ex.Message); }
        finally { BackupBusy = false; }
    }

    [RelayCommand]
    private async Task RestoreBackupAsync()
    {
        if (State.IsRunning) { _dialogs.Info("Restore", "Stop the running session before restoring a backup."); return; }
        var path = _dialogs.OpenFile("Restore backup", $"Backup (*{Storage.BackupManager.Extension})|*{Storage.BackupManager.Extension}");
        if (path is null) return;
        BackupBusy = true;
        try
        {
            var preview = await Backups.ValidateAsync(path, NullIfEmpty(BackupPassword), CancellationToken.None);
            if (!_dialogs.Confirm("Replace your data?",
                    Describe(preview) + "\n\nRestoring REPLACES all current sessions, profiles, jobs, knowledge and mock interviews" + (RestoreSettings ? " and your settings" : "") +
                    ". A safety copy of the current data is saved first. The app restarts afterwards. Continue?"))
                return;
            var safety = Path.Combine(_paths.Root, "backups", $"pre-restore-{DateTime.Now:yyyyMMdd-HHmmss}{Storage.BackupManager.Extension}");
            Directory.CreateDirectory(Path.GetDirectoryName(safety)!);
            await Backups.RestoreAsync(path, NullIfEmpty(BackupPassword), safety, RestoreSettings, CancellationToken.None);
            _dialogs.Info("Restore complete", $"Data restored. A copy of the previous data is in {safety}. The app will now restart.");
            if (Environment.ProcessPath is { } exe) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = true });
            App.ExitApplication();
        }
        catch (Storage.BackupException ex) { _dialogs.Error("Restore", ex.Message); }
        finally { BackupBusy = false; }
    }

    private static string? NullIfEmpty(string s) => string.IsNullOrEmpty(s) ? null : s;

    private static string Describe(Storage.BackupPreview p) =>
        $"Created {p.Manifest.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm} by version {p.Manifest.AppVersion} (database schema {p.Manifest.SchemaVersion})" +
        (p.Encrypted ? ", encrypted" : "") + ".\n" + string.Join("\n", p.Counts.Select(c => $"  {c.Key}: {c.Value}")) +
        (p.HasSettings ? "\n  Settings: included" : "") + "\nAPI keys are never included.";

    // ---- Data management ----

    [RelayCommand]
    private void ClearLogs()
    {
        if (!_dialogs.Confirm("Clear logs", "Delete the diagnostic log files? Today's file stays while the app is running.")) return;
        var n = LogMaintenance.ClearLogs(_paths.LogsDirectory);
        Message = $"{n} log file(s) deleted.";
    }

    [RelayCommand]
    private void ClearTemporaryFiles()
    {
        var n = 0;
        foreach (var dir in Directory.EnumerateDirectories(Path.GetTempPath(), "gdia-*"))
        {
            try { Directory.Delete(dir, true); n++; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Message = $"{n} temporary folder(s) deleted.";
    }

    [RelayCommand]
    private void DeleteCredentials()
    {
        if (!_dialogs.Confirm("Delete stored API keys", "Delete every stored API key (AI providers, transcription, embeddings)? You will need to enter them again.")) return;
        var n = 0;
        foreach (var f in Directory.EnumerateFiles(_paths.SecretsDirectory))
        {
            try { File.Delete(f); n++; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        Message = $"{n} stored key(s) deleted.";
    }

    /// <summary>What leaves this computer with the current settings.</summary>
    public string TransmissionSummary
    {
        get
        {
            var s = _settings.Current;
            var p = s.ActiveProvider;
            var ai = p is null || p.Kind == LlmProviderKind.Mock ? "AI answers: offline mock — nothing is sent."
                : p.Kind == LlmProviderKind.Ollama || (Uri.TryCreate(p.Endpoint, UriKind.Absolute, out var u) && u.IsLoopback)
                    ? $"AI answers: {p.Name} runs on this computer."
                    : $"AI answers: prompts (question, recent conversation, approved profile facts, job description, retrieved snippets) go to {p.Name} ({p.Kind}) when AI assistance is authorized in a session.";
            var tx = s.Transcription.Provider == TranscriptionProviderKind.OpenAIStreaming
                ? "Transcription: session audio goes to OpenAI Realtime while a session records." : "Transcription: offline mock — no audio leaves this computer.";
            var emb = s.Knowledge.EmbeddingProvider switch
            {
                EmbeddingProviderKind.OpenAiCompatible when s.Knowledge.AllowExternalEmbeddings => $"Embeddings: chunk text may go to {s.Knowledge.EmbeddingBaseUrl}.",
                EmbeddingProviderKind.OpenAiCompatible => $"Embeddings: only a local endpoint is allowed ({s.Knowledge.EmbeddingBaseUrl}).",
                _ => "Embeddings: none or local only.",
            };
            var extraction = s.Knowledge.AllowLlmExtraction ? "AI extraction: allowed, confirmed per request." : "AI extraction: off.";
            return string.Join("\n", ai, tx, emb, extraction, "Summaries, mock interviews and preparation reports are sent to the AI provider only when you start them.");
        }
    }

    public override Task OnNavigatedToAsync()
    {
        OnPropertyChanged(nameof(TransmissionSummary));
        return Task.CompletedTask;
    }
}

public sealed partial class DiagnosticsViewModel : PageViewModel
{
    private readonly AppPaths _paths;
    private readonly IDialogService _dialogs;
    private readonly PinyinService _pinyin;
    private readonly InterviewSessionCoordinator _coordinator;
    private TimeSpan _lastCpu;
    private DateTime _lastSample;

    [ObservableProperty] private string _memory = "";
    [ObservableProperty] private string _cpu = "";
    [ObservableProperty] private string _threads = "";
    [ObservableProperty] private string _questionLatency = "";

    private readonly ISettingsService _settings;
    private readonly ISecretStore _secrets;
    private readonly ProviderRouter _router;
    private readonly AnswerEvaluationRunner _evaluation;
    private CancellationTokenSource? _benchmarkCts;

    [ObservableProperty] private string _aiProviderText = "";
    [ObservableProperty] private string _aiStatsText = "";
    [ObservableProperty] private string _contextText = "";
    [ObservableProperty] private string _answerLatencyText = "";
    [ObservableProperty] private string _benchmarkText = "";
    [ObservableProperty] private bool _benchmarkRunning;
    [ObservableProperty] private string _knowledgeText = "";
    [ObservableProperty] private string _retrievalText = "";
    [ObservableProperty] private string _retrievalBenchmarkText = "";
    [ObservableProperty] private string _reportText = "";
    [ObservableProperty] private string _integrityText = "";
    [ObservableProperty] private bool _retrievalBenchmarkRunning;
    private readonly KnowledgeService _knowledge;
    private readonly InterviewAssistant.Core.Audio.IAudioDeviceService? _audioDevices;

    /// <summary>Plain-language explanation for every provider error type.</summary>
    public IReadOnlyList<Option<string>> ErrorGuide { get; } = Enum.GetValues<LlmErrorKind>()
        .Where(k => k != LlmErrorKind.Unknown)
        .Select(k => new Option<string>(LlmProviderException.Describe(k), LlmProviderException.Advice(k)))
        .Prepend(new Option<string>("missing API key", "Enter the key on the AI Providers page (or the Transcription page for speech recognition). Keys are stored with Windows DPAPI."))
        .ToList();

    public DiagnosticsViewModel(AppPaths paths, IDialogService dialogs, PinyinService pinyin, HotkeyService hotkeys, LiveSessionState state,
        AudioMonitor monitor, InterviewSessionCoordinator coordinator, ISettingsService settings, ISecretStore secrets,
        ProviderRouter router, AnswerEvaluationRunner evaluation, KnowledgeService knowledge, InterviewAssistant.Core.Audio.IAudioDeviceService? audioDevices = null)
    {
        _audioDevices = audioDevices;
        _knowledge = knowledge;
        _settings = settings;
        _secrets = secrets;
        _router = router;
        _evaluation = evaluation;
        Monitor = monitor;
        _coordinator = coordinator;
        _paths = paths;
        _dialogs = dialogs;
        _pinyin = pinyin;
        Hotkeys = hotkeys;
        State = state;
        _logLevel = settings.Current.Diagnostics.LogLevel;
        _logRetentionDays = settings.Current.Diagnostics.LogRetentionDays;
        Refresh();
    }

    /// <summary>Log levels offered in the UI (Debug writes more detail; transcript text still needs the Privacy opt-in).</summary>
    public IReadOnlyList<AppLogLevel> LogLevels { get; } = Enum.GetValues<AppLogLevel>();
    [ObservableProperty] private AppLogLevel _logLevel;
    [ObservableProperty] private double _logRetentionDays;

    partial void OnLogLevelChanged(AppLogLevel value) =>
        _ = _settings.UpdateAsync(s => s with { Diagnostics = s.Diagnostics with { LogLevel = value } });

    partial void OnLogRetentionDaysChanged(double value)
    {
        if (double.IsNaN(value)) return;
        var days = (int)Math.Round(value);
        _ = _settings.UpdateAsync(s => s with { Diagnostics = s.Diagnostics with { LogRetentionDays = days } });
    }

    public override string Title => "Diagnostics";
    public override string Section => "System";
    public override string Subtitle => "Environment, component status and measured latency.";
    public override SymbolRegular Icon => SymbolRegular.Pulse24;
    public HotkeyService Hotkeys { get; }
    public LiveSessionState State { get; }

    public string AppVersion => $"{AppInfo.Version}{(AppInfo.IsPrerelease ? " (pre-release, unsigned)" : "")}";
    public string VersionDetails => $"Database schema {AppInfo.DatabaseSchemaVersion} · built-in prompts {AppInfo.PromptResourcesVersion} · knowledge packs {AppInfo.KnowledgePacksVersion} · backup format {AppInfo.BackupFormatVersion} · settings schema {AppInfo.SettingsSchemaVersion}";
    public string StartupText => StartupMetrics.StartupMs is { } ms
        ? $"{ms:F0} ms from application start-up to the main window ({StartupMetrics.SinceProcessStartMs:F0} ms since the process started; measured this launch)"
        : "not measured in this process";
    public string Runtime => $"{System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription} ({System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture})";
    public string OsVersion => $"{System.Runtime.InteropServices.RuntimeInformation.OSDescription} (build {Environment.OSVersion.Version.Build})";
    public string DataFolder => _paths.Root;
    public string PinyinEngine => _pinyin.PhraseSpansAvailable
        ? "ToolGood.Words.Pinyin 3.1.0.4 + app overrides — phrase conflict detection active"
        : "ToolGood.Words.Pinyin — phrase conflict detection unavailable (fallback heuristic)";
    public AudioMonitor Monitor { get; }

    [RelayCommand]
    private void Refresh()
    {
        using var p = Process.GetCurrentProcess();
        Memory = $"{p.WorkingSet64 / 1024 / 1024} MB working set · {GC.GetTotalMemory(false) / 1024 / 1024} MB managed heap";
        Threads = $"{p.Threads.Count} threads";
        var now = DateTime.UtcNow;
        var cpu = p.TotalProcessorTime;
        if (_lastSample != default)
        {
            var pct = (cpu - _lastCpu).TotalMilliseconds / ((now - _lastSample).TotalMilliseconds * Environment.ProcessorCount) * 100;
            Cpu = $"{pct:F1}% (average since last refresh)";
        }
        else
        {
            Cpu = "Press Refresh again to sample CPU usage";
        }
        _lastCpu = cpu;
        _lastSample = now;
        var d = _coordinator.Diagnostics;
        QuestionLatency = d.LastQuestionDetectionLatencyMs is null
            ? "No question detected yet in this session."
            : $"detection processing {d.LastQuestionDetectionLatencyMs:F2} ms (measured)"
              + (d.LastSpeechEndToQuestionMs is { } e ? $" · speech end → question detected {e:F0} ms (measured on session clock; includes transcription)" : "");
        _ = RefreshAiAsync();
    }

    private async Task RefreshAiAsync()
    {
        var s = _settings.Current;
        var p = s.ActiveProvider;
        if (p is null)
        {
            AiProviderText = "No AI provider is configured.";
        }
        else
        {
            var key = p.AuthMethod == ProviderAuthMethod.None ? "no key needed"
                : await _secrets.ExistsAsync(ProviderProfile.ApiKeySecretName(p.Id)) ? "API key stored (DPAPI)" : "API KEY MISSING";
            var state = _router.StateOf(p) switch
            {
                ProviderState.CoolingDown => "paused after rate limiting / repeated errors",
                ProviderState.NeedsAttention => "needs attention (see last error)",
                ProviderState.Disabled => "disabled",
                _ => "ready",
            };
            var stats = _router.Get(p.Id);
            var auth = stats is null ? "not yet used" : stats.AuthenticationOk ? "accepted" : stats.LastErrorKind == LlmErrorKind.Authentication ? "REJECTED" : "not yet confirmed";
            AiProviderText = $"{p.Name} · {p.Kind} · model {p.Model}\nKey: {key} · authentication: {auth} · connection: {state}"
                + (p.FallbackProviderId is { } fb && s.Providers.FirstOrDefault(x => x.Id == fb) is { } f ? $"\nFallback: {f.Name} ({f.Model})" : "");
        }
        var all = _router.Snapshot();
        AiStatsText = all.Count == 0 ? "No AI requests in this app session yet."
            : string.Join("\n", all.Select(x =>
                $"{x.ProfileName}: {x.Requests} requests · {x.Completed} completed · {x.Cancelled} cancelled · {x.Failed} failed · {x.FallbacksUsed} handed to fallback · {x.RateLimitEvents} rate-limit events"
                + $" · {x.InputTokens:N0} in / {x.OutputTokens:N0} out tokens" + (x.EstimatedCostUsd is { } c ? $" · est. ${c:F4} (your prices)" : "")
                + (x.LastError is { } err ? $"\n    last error: {err}" : "")));

        var d = _coordinator.Diagnostics;
        ContextText = d.LastContext is { } ctx
            ? $"Budget {ctx.BudgetTokens:N0} tokens · variable context ≈{ctx.EstimatedVariableTokens:N0} · whole prompt ≈{ctx.EstimatedPromptTokens:N0} (estimates)"
              + (d.LastAnswer?.InputTokens is { } real ? $" · provider reported {real:N0} input tokens" : " · provider token count not reported")
              + $"\nHistory turns {ctx.HistoryTurnsIncluded} of {ctx.HistoryTurnsAvailable}" + (ctx.Truncated.Count > 0 ? $" · trimmed: {string.Join(", ", ctx.Truncated)}" : "")
            : "No answer generated in this session yet.";

        string Fmt(LatencySummary? x) => x?.ToString() ?? "n/a";
        var lr = d.LastRetrieval;
        RetrievalText = lr is null
            ? $"No retrieval in this session yet. Timeouts {d.RetrievalTimeouts} · failures {d.RetrievalFailures}."
            : $"Last retrieval: {lr.Sources.Count} chunk(s), ~{lr.ContextTokens} tokens · total {lr.Timings.TotalMs:F1} ms (query {lr.Timings.QueryMs:F1} · lexical {lr.Timings.LexicalMs:F1} · embedding {lr.Timings.EmbeddingMs:F1} · semantic {lr.Timings.SemanticMs:F1} · ranking {lr.Timings.RankingMs:F1} · assembly {lr.Timings.AssemblyMs:F1})"
              + (lr.Limitation is { } lim ? $"\n{lim}" : "")
              + $"\nThis session: {Fmt(d.RetrievalLatency())} · timeouts {d.RetrievalTimeouts} · failures {d.RetrievalFailures}";
        _ = RefreshKnowledgeAsync();
        AnswerLatencyText = d.LastAnswer is not { } t
            ? "No answer generated in this session yet."
            : $"Last answer ({t.Provider}): detection {t.QuestionDetectionMs:F1} · context {t.ContextAssemblyMs:F1} · prompt {t.PromptCompositionMs:F1} · connect {t.ProviderConnectMs:F0} · first token {t.FirstTokenMs:F0} · first sentence {t.FirstSentenceMs:F0} · first Mandarin {t.FirstMandarinMs:F0} · first pair {t.FirstAlignedPairMs:F0} · complete {t.TotalMs:F0} · pinyin {t.PinyinMs:F1} ms"
              + (State.LastUiLatencyMs is { } ui ? $" · UI render {ui:F1} ms" : "")
              + $"\nThis session ({d.AnswersCompleted} completed, {d.AnswersCancelled} cancelled, {d.AnswersFailed} failed):"
              + $"\n  first token {Fmt(d.Summarize(x => x.FirstTokenMs))}"
              + $"\n  first sentence {Fmt(d.Summarize(x => x.FirstSentenceMs))}"
              + $"\n  complete {Fmt(d.Summarize(x => x.TotalMs))}"
              + $"\n  pinyin {Fmt(d.Summarize(x => x.PinyinMs))}";
    }

    private async Task RefreshKnowledgeAsync()
    {
        try
        {
            var t = await _knowledge.Repository.GetTotalsAsync();
            var collections = await _knowledge.Repository.ListCollectionsAsync();
            KnowledgeText = $"{collections.Count(c => c.Enabled)} of {collections.Count} collections enabled · {t.Documents} documents · {t.Chunks} chunks · {t.Bytes / 1024.0 / 1024.0:0.0} MB source · {t.Failed} failed · {t.Embeddings} embeddings"
                            + $"\nRetrieval mode: {_settings.Current.Knowledge.Mode} · timeout {_settings.Current.Knowledge.RetrievalTimeoutMs} ms · {_knowledge.EmbeddingStatus}";
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            KnowledgeText = "Knowledge base unavailable: " + ex.Message;
        }
    }

    /// <summary>
    /// Runs the 144-query retrieval evaluation against the built-in packs in a temporary, isolated database
    /// (your own documents are not used) and reports the measured quality and latency on this PC.
    /// </summary>
    [RelayCommand]
    private async Task RunRetrievalBenchmarkAsync()
    {
        if (RetrievalBenchmarkRunning) return;
        RetrievalBenchmarkRunning = true;
        RetrievalBenchmarkText = "Running…";
        var dir = Path.Combine(Path.GetTempPath(), "gdia-retrieval-bench-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            var db = Path.Combine(dir, "bench.db");
            await new InterviewAssistant.Storage.SqliteSessionRepository(db).InitializeAsync();
            var repo = new InterviewAssistant.Storage.SqliteKnowledgeRepository(db);
            await InterviewAssistant.Knowledge.Evaluation.RetrievalBenchmark.PrepareAsync(repo, new InterviewAssistant.Knowledge.Ingestion.KnowledgeIndexer(repo), CancellationToken.None);
            var (lexical, _) = await InterviewAssistant.Knowledge.Evaluation.RetrievalBenchmark.RunAsync(repo, InterviewAssistant.Core.Knowledge.RetrievalMode.Lexical, null, "Lexical");
            var (hybrid, _) = await InterviewAssistant.Knowledge.Evaluation.RetrievalBenchmark.RunAsync(repo, InterviewAssistant.Core.Knowledge.RetrievalMode.Hybrid,
                new InterviewAssistant.Knowledge.Embeddings.HashingEmbeddingProvider(), "Hybrid (local hashing)");
            string Line(InterviewAssistant.Knowledge.Evaluation.EvalSummary x) =>
                $"{x.Label}: hit {x.HitRate:0.000} · MRR {x.Mrr:0.000} · P@{x.K} {x.PrecisionAtK:0.000} · R@{x.K} {x.RecallAtK:0.000} · no-result {x.NoResultAccuracy:0.000} · P50 {x.P50LatencyMs:0.00} ms · P95 {x.P95LatencyMs:0.00} ms · ~{x.MeanContextTokens:0} tokens";
            RetrievalBenchmarkText = $"Measured {DateTime.Now:yyyy-MM-dd HH:mm} on this PC ({lexical.Queries} queries, built-in packs only)\n{Line(lexical)}\n{Line(hybrid)}";
        }
        catch (Exception ex) when (ex is IOException or Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            RetrievalBenchmarkText = "Retrieval benchmark failed: " + ex.Message;
        }
        finally
        {
            RetrievalBenchmarkRunning = false;
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [RelayCommand]
    private async Task CheckDatabaseAsync()
    {
        IntegrityText = "Checking…";
        var m = new InterviewAssistant.Storage.SqliteDataMaintenance(_paths.DatabaseFile);
        var sw = Stopwatch.StartNew();
        var result = await m.IntegrityCheckAsync();
        IntegrityText = $"SQLite integrity check: {result} ({sw.ElapsedMilliseconds} ms) · file {new FileInfo(_paths.DatabaseFile).Length / 1024.0 / 1024.0:0.0} MB";
    }

    /// <summary>Builds the sanitized report for review; nothing is sent anywhere.</summary>
    [RelayCommand]
    private async Task PrepareReportAsync()
    {
        var m = new InterviewAssistant.Storage.SqliteDataMaintenance(_paths.DatabaseFile);
        var devices = new List<string>();
        if (_audioDevices is not null)
            foreach (var flow in new[] { InterviewAssistant.Core.Audio.AudioDeviceFlow.Capture, InterviewAssistant.Core.Audio.AudioDeviceFlow.Render })
                foreach (var d in _audioDevices.GetDevices(flow))
                    devices.Add($"{flow}: {d.Name}{(d.IsDefault ? " (default)" : "")} · {d.State}");
        ReportText = await DiagnosticReport.BuildAsync(_paths, _settings.Current, _secrets, _coordinator.Diagnostics, await m.TableSizesAsync(), await m.IntegrityCheckAsync(), devices);
    }

    [RelayCommand]
    private async Task SaveReportAsync()
    {
        if (ReportText.Length == 0) await PrepareReportAsync();
        var path = _dialogs.SaveFile("Save diagnostic report", "Markdown (*.md)|*.md", $"gdia-diagnostics-{DateTime.Now:yyyyMMdd-HHmm}.md");
        if (path is null) return;
        await File.WriteAllTextAsync(path, ReportText);
        _dialogs.OpenFolder(Path.GetDirectoryName(path)!);
    }

    /// <summary>Explicit user action: sends benchmark questions (one per domain) to the active provider and measures latency.</summary>
    [RelayCommand]
    private async Task RunBenchmarkAsync()
    {
        if (BenchmarkRunning)
        {
            _benchmarkCts?.Cancel();
            return;
        }
        var p = _settings.Current.ActiveProvider;
        if (p is not null && p.Kind != LlmProviderKind.Mock &&
            !_dialogs.Confirm("Run latency benchmark", $"This sends 10 sample interview questions (no personal data beyond your candidate profile and job description) to '{p.Name}' ({p.Model}). It uses tokens on your account. Continue?"))
            return;
        BenchmarkRunning = true;
        _benchmarkCts = new CancellationTokenSource();
        try
        {
            var cases = EvaluationCorpus.Cases.GroupBy(c => c.Domain).Select(g => g.First()).ToList();
            var progress = new Progress<string>(m => BenchmarkText = m);
            var (summary, _) = await _evaluation.BenchmarkAsync(cases, progress, _benchmarkCts.Token);
            BenchmarkText = $"Measured {DateTime.Now:yyyy-MM-dd HH:mm}\n{summary}";
        }
        catch (OperationCanceledException)
        {
            BenchmarkText = "Benchmark cancelled.";
        }
        finally
        {
            BenchmarkRunning = false;
            _benchmarkCts.Dispose();
            _benchmarkCts = null;
            _ = RefreshAiAsync();
        }
    }

    [RelayCommand]
    private void OpenLogs() => _dialogs.OpenFolder(_paths.LogsDirectory);
}

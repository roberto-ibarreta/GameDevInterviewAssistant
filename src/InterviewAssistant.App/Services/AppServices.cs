using CommunityToolkit.Mvvm.Messaging;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using InterviewAssistant.App.State;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Appearance;

namespace InterviewAssistant.App.Services;

public interface IDialogService
{
    bool Confirm(string title, string message);
    void Info(string title, string message);
    void Error(string title, string message);
    void OpenFolder(string path);
    /// <summary>Returns the chosen path, or null when cancelled.</summary>
    string? OpenFile(string title, string filter);
    string? SaveFile(string title, string filter, string defaultName);
}

public sealed class DialogService : IDialogService
{
    public bool Confirm(string title, string message) =>
        System.Windows.MessageBox.Show(Application.Current.MainWindow!, message, title, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    public void Info(string title, string message) =>
        System.Windows.MessageBox.Show(Application.Current.MainWindow!, message, title, MessageBoxButton.OK, MessageBoxImage.Information);

    public void Error(string title, string message) =>
        System.Windows.MessageBox.Show(Application.Current.MainWindow!, message, title, MessageBoxButton.OK, MessageBoxImage.Error);

    public string? OpenFile(string title, string filter)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return dlg.ShowDialog(Application.Current.MainWindow) == true ? dlg.FileName : null;
    }

    public string? SaveFile(string title, string filter, string defaultName)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { Title = title, Filter = filter, FileName = defaultName, OverwritePrompt = true };
        return dlg.ShowDialog(Application.Current.MainWindow) == true ? dlg.FileName : null;
    }

    public void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }
}

/// <summary>
/// Applies the dark / light palette (app design tokens + WPF-UI control theme + accent colour) and,
/// in System mode, follows the Windows app theme live.
/// </summary>
public sealed class ThemeService(ISettingsService settings)
{
    private const string PaletteMarker = "/Resources/Themes/Palette.";
    private AppTheme _mode = AppTheme.System;
    private bool _subscribed;

    public bool IsDark { get; private set; } = true;

    public void Initialize(Window window)
    {
        Apply(settings.Current.Appearance.Theme);
        settings.Changed += (_, e) =>
        {
            if (e.Previous.Appearance.Theme != e.Current.Appearance.Theme)
                Application.Current?.Dispatcher.InvokeAsync(() => Apply(e.Current.Appearance.Theme));
        };
        if (!_subscribed)
        {
            _subscribed = true;
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (_mode == AppTheme.System && e.Category == Microsoft.Win32.UserPreferenceCategory.General)
                    Application.Current?.Dispatcher.InvokeAsync(() => Apply(AppTheme.System));
            };
        }
    }

    public void Apply(AppTheme theme)
    {
        _mode = theme;
        var dark = theme switch
        {
            AppTheme.Dark => true,
            AppTheme.Light => false,
            _ => !WindowsUsesLightAppTheme(),
        };
        IsDark = dark;
        var wpfTheme = dark ? ApplicationTheme.Dark : ApplicationTheme.Light;
        ApplicationThemeManager.Apply(wpfTheme, Wpf.Ui.Controls.WindowBackdropType.None, updateAccent: false);
        SwapPalette(dark);
        ApplyAccent();
    }

    /// <summary>
    /// Uses the palette accent as-is for every accent shade (WPF-UI would otherwise lighten it in dark
    /// mode, producing pale lavender buttons) and keeps text on accent white for contrast.
    /// </summary>
    private static void ApplyAccent()
    {
        var resources = Application.Current?.Resources;
        if (resources?["App.AccentColor"] is not System.Windows.Media.Color accent) return;
        ApplicationAccentColorManager.Apply(accent, accent, accent, accent);
        var white = System.Windows.Media.Colors.White;
        resources["TextOnAccentFillColorPrimary"] = white;
        resources["TextOnAccentFillColorPrimaryBrush"] = new System.Windows.Media.SolidColorBrush(white);
        resources["TextOnAccentFillColorSecondaryBrush"] = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF));
        resources["AccentButtonForeground"] = new System.Windows.Media.SolidColorBrush(white);
        resources["AccentButtonForegroundPointerOver"] = new System.Windows.Media.SolidColorBrush(white);
        resources["AccentButtonForegroundPressed"] = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0xD8, 0xFF, 0xFF, 0xFF));
    }

    private static void SwapPalette(bool dark)
    {
        var dictionaries = Application.Current?.Resources.MergedDictionaries;
        if (dictionaries is null) return;
        var index = -1;
        for (var i = 0; i < dictionaries.Count; i++)
        {
            if (dictionaries[i].Source?.OriginalString.Contains(PaletteMarker, StringComparison.Ordinal) == true)
            {
                index = i;
                break;
            }
        }
        var palette = new ResourceDictionary
        {
            Source = new Uri($"/GameDevInterviewAssistant;component/Resources/Themes/Palette.{(dark ? "Dark" : "Light")}.xaml", UriKind.Relative),
        };
        if (index >= 0) dictionaries[index] = palette;
        else dictionaries.Add(palette);
    }

    /// <summary>Windows "Choose your app mode" (HKCU AppsUseLightTheme). Defaults to dark when unknown.</summary>
    internal static bool WindowsUsesLightAppTheme()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 1;
        }
        catch (Exception)
        {
            return false;
        }
    }
}

/// <summary>Deletes sessions older than the configured retention period at startup.</summary>
public sealed class RetentionService(ISettingsService settings, ISessionRepository repository, TimeProvider time, ILogger<RetentionService> log)
{
    public async Task<int> ApplyAsync()
    {
        var days = settings.Current.Privacy.RetentionDays;
        if (days <= 0) return 0;
        var deleted = await repository.PurgeOlderThanAsync(time.GetUtcNow().AddDays(-days));
        if (deleted > 0) log.LogInformation("Retention policy deleted {Count} session(s) older than {Days} days", deleted, days);
        return deleted;
    }
}

/// <summary>
/// Bridges the coordinator to the UI: starts / stops sessions and pumps <see cref="SessionEvent"/>s
/// into <see cref="LiveSessionState"/> on the UI thread.
/// </summary>
public sealed class SessionRunner
{
    private readonly InterviewSessionCoordinator _coordinator;
    private readonly LiveSessionState _state;
    private readonly ILogger<SessionRunner> _log;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _elapsed = new();

    private readonly ISessionLibrary? _library;
    private readonly ISettingsService? _settings;
    private readonly InterviewAssistant.Storage.SqliteJobProfileRepository? _jobs;

    public SessionRunner(InterviewSessionCoordinator coordinator, LiveSessionState state, ILogger<SessionRunner> log,
        ISessionLibrary? library = null, ISettingsService? settings = null, InterviewAssistant.Storage.SqliteJobProfileRepository? jobs = null)
    {
        _library = library;
        _settings = settings;
        _jobs = jobs;
        _coordinator = coordinator;
        _state = state;
        _log = log;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => UpdateElapsed(), Dispatcher.CurrentDispatcher);
        _timer.Stop();
    }

    public bool IsRunning => _coordinator.IsRunning;

    public async Task StartAsync(SessionStartOptions options)
    {
        if (CheckCapture() is { } captureProblem) throw new SessionNotReadyException(captureProblem);
        WeakReferenceMessenger.Default.Send(new ViewModels.SessionStartingMessage());
        _state.Reset();
        _state.IsCodingSession = options.Kind == SessionKind.LiveCoding;
        RunningKind = options.Kind;
        var session = await _coordinator.StartAsync(options);
        await SaveMetadataAsync(session.SessionId);
        _elapsed.Restart();
        _timer.Start();
        _ = PumpAsync(session);
    }

    private async Task PumpAsync(ActiveSession session)
    {
        try
        {
            // Continuations resume on the dispatcher, so state mutations happen on the UI thread.
            // Everything already queued is applied in one pass; superseded streaming partials are skipped.
            var batch = new List<SessionEvent>(64);
            while (await session.Events.WaitToReadAsync())
            {
                batch.Clear();
                while (batch.Count < 512 && session.Events.TryRead(out var e)) batch.Add(e);
                foreach (var e in Coalesce(batch)) _state.Apply(e);
            }
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Session event pump failed");
        }
        finally
        {
            _timer.Stop();
            _elapsed.Stop();
            UpdateElapsed();
            _state.IsRunning = false;
        }
    }

    /// <summary>
    /// Drops partial (still-streaming) answer lines and partial captions that a later event in the same
    /// batch replaces. Completed lines, finals and every other event are kept in order.
    /// </summary>
    internal static IEnumerable<SessionEvent> Coalesce(IReadOnlyList<SessionEvent> batch)
    {
        if (batch.Count < 2) return batch;
        var lastLine = new Dictionary<(string, AnswerPartKind, AnswerLang, int), int>();
        var lastCaption = new Dictionary<(AudioChannel, string), int>();
        var lastCode = new Dictionary<string, int>();
        for (var i = 0; i < batch.Count; i++)
        {
            switch (batch[i])
            {
                case CodeUpdatedEvent c: lastCode[c.AnswerId] = i; break;
                case AnswerLineEvent l: lastLine[(l.AnswerId, l.Kind, l.Lang, l.Index)] = i; break;
                case TranscriptEvent t: lastCaption[(t.Update.Channel, t.Update.UtteranceId)] = i; break;
            }
        }
        return batch.Where((e, i) => e switch
        {
            AnswerLineEvent { IsComplete: false } l => lastLine[(l.AnswerId, l.Kind, l.Lang, l.Index)] == i,
            TranscriptEvent { Update.IsFinal: false } t => lastCaption[(t.Update.Channel, t.Update.UtteranceId)] == i,
            // Each code event carries the whole code so far: only the newest one in a batch matters.
            CodeUpdatedEvent c => lastCode[c.AnswerId] == i,
            _ => true,
        });
    }

    /// <summary>Links the session to the active candidate / job profile (searchable in Session History). Best effort.</summary>
    private async Task SaveMetadataAsync(string sessionId)
    {
        if (_library is null || _settings is null) return;
        try
        {
            var s = _settings.Current;
            var job = s.ActiveJobProfileId is { } jid && _jobs is not null ? await _jobs.GetAsync(jid) : null;
            await _library.SaveMetadataAsync(new SessionMetadata
            {
                SessionId = sessionId, CandidateProfileId = s.ActiveCandidateProfileId, JobProfileId = job?.Id,
                Company = job?.CompanyName ?? "", Role = job?.PositionTitle ?? s.Prompt.Role, Status = SessionStatus.InProgress,
            });
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            _log.LogWarning(ex, "Could not store session metadata");
        }
    }

    public async Task StopAsync()
    {
        var id = _coordinator.CurrentSessionId;
        await _coordinator.StopAsync();
        if (id is not null && _library is not null)
        {
            try
            {
                var m = await _library.GetMetadataAsync(id);
                if (m.Status == SessionStatus.InProgress) await _library.SaveMetadataAsync(m with { Status = SessionStatus.Completed });
            }
            catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                _log.LogWarning(ex, "Could not update session status");
            }
        }
    }

    public void SetPaused(bool paused)
    {
        _coordinator.SetPaused(paused);
        if (paused) _elapsed.Stop(); else _elapsed.Start();
    }

    public void SetAiAuthorized(bool value) => _coordinator.SetAiAuthorized(value);
    public void SetTranscriptionOnly(bool value) => _coordinator.SetTranscriptionOnly(value);
    public Task AskAsync(string question) => _coordinator.AskAsync(question);
    public Task<bool> RegenerateAsync(string questionId, AnswerVariant variant) => _coordinator.RegenerateAsync(questionId, variant);
    public bool CancelGeneration() => _coordinator.CancelGeneration();
    public bool RequestCodingSuggestion(IReadOnlyList<Core.Coding.CapturedPage> pages, Core.Coding.CodingTrigger trigger, string? instruction = null) =>
        _coordinator.RequestCodingSuggestion(pages, trigger, instruction);
    public void SetCodingPages(IReadOnlyList<Core.Coding.CapturedPage> pages) => _coordinator.SetCodingPages(pages);
    public SessionKind? RunningKind { get; private set; }
    /// <summary>Capture problems first (they need the Audio page), then the transcription provider's own check.</summary>
    public async Task<string?> CheckReadinessAsync() =>
        CheckCapture() ?? await _coordinator.CheckReadinessAsync();

    public string? CheckCapture() => _settings is null ? null : SessionReadiness.CheckCapture(_settings.Current);

    private void UpdateElapsed()
    {
        var t = _elapsed.Elapsed;
        _state.Elapsed = t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"mm\:ss");
    }
}

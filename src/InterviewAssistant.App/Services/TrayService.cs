using System.ComponentModel;
using System.Windows;
using InterviewAssistant.App.State;
using Microsoft.Extensions.Logging;

namespace InterviewAssistant.App.Services;

/// <summary>The notification-area icon (abstracted so tests never put a real icon in the tray).</summary>
public interface ITrayIcon : IDisposable
{
    /// <summary>"Open" in the menu, or a left click on the icon.</summary>
    event EventHandler? OpenRequested;
    /// <summary>"Quit" in the menu.</summary>
    event EventHandler? QuitRequested;
    void SetToolTip(string text);
    void ShowBalloon(string title, string text);
}

/// <summary>
/// Closing the main window hides it to the notification area instead of exiting; the app exits only through the
/// tray menu's Quit (or Windows signing out / shutting down). A running session keeps recording while hidden, so
/// the tray tooltip says so and quitting during a session asks first.
/// </summary>
public sealed class TrayService : IDisposable
{
    public const string AppName = "GameDev Interview Assistant";

    private readonly LiveSessionState _state;
    private readonly IDialogService _dialogs;
    private readonly ILogger<TrayService> _log;
    private Window? _window;
    private ITrayIcon? _icon;
    private bool _hintShown;

    public TrayService(LiveSessionState state, IDialogService dialogs, ILogger<TrayService> log)
    {
        _state = state;
        _dialogs = dialogs;
        _log = log;
    }

    /// <summary>Creates the real icon; tests replace it.</summary>
    internal Func<ITrayIcon> IconFactory { get; set; } = () => new WinFormsTrayIcon(AppName);
    /// <summary>Ends the process; tests replace it.</summary>
    internal Action ShutdownApp { get; set; } = () => Application.Current.Shutdown();

    /// <summary>Set once the user (or Windows) really wants to exit; closing the window no longer hides it.</summary>
    public bool IsQuitting { get; private set; }

    public void Attach(Window main)
    {
        _window = main;
        _icon = IconFactory();
        _icon.OpenRequested += (_, _) => ShowMainWindow();
        _icon.QuitRequested += (_, _) => Quit();
        main.Closing += OnMainWindowClosing;
        _state.PropertyChanged += OnStateChanged;
        UpdateToolTip();
    }

    internal void OnMainWindowClosing(object? sender, CancelEventArgs e)
    {
        if (IsQuitting || _window is null) return;
        e.Cancel = true;
        _window.Hide();
        if (_hintShown) return;
        _hintShown = true;   // once per run: a balloon on every close would be noise
        _icon?.ShowBalloon($"{AppName} is still running",
            (_state.IsRunning ? "The session keeps recording. " : "") + "Right-click the tray icon and choose Quit to exit.");
    }

    public void ShowMainWindow()
    {
        if (_window is not null) RevealWindow(_window);
    }

    /// <summary>Shows, restores and activates the window; tests replace it (normal tests must not show windows).</summary>
    internal Action<Window> RevealWindow { get; set; } = static w =>
    {
        w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    };

    /// <summary>Tray menu "Quit". Asks first while a session is recording (the window is shown so the question has context).</summary>
    public void Quit()
    {
        if (IsQuitting) return;
        if (_state.IsRunning)
        {
            ShowMainWindow();
            if (!_dialogs.Confirm("Quit while recording?",
                    "A session is still recording. Quitting stops it; the transcript and suggestions so far are saved.\n\nQuit now?"))
                return;
        }
        _log.LogInformation("Quit requested from the tray");
        MarkQuitting();
        ShutdownApp();
    }

    /// <summary>For exits that do not go through the tray (Windows sign-out, restart after a restore).</summary>
    public void MarkQuitting() => IsQuitting = true;

    private void OnStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LiveSessionState.IsRunning) or nameof(LiveSessionState.IsPaused)) UpdateToolTip();
    }

    internal string ToolTip => _state.IsRunning ? $"{AppName} — {_state.RecordingStatus.ToLowerInvariant()}" : AppName;

    private void UpdateToolTip() => _icon?.SetToolTip(ToolTip);

    public void Dispose()
    {
        _state.PropertyChanged -= OnStateChanged;
        _icon?.Dispose();   // removes the icon at once instead of leaving a ghost until the mouse passes over it
        _icon = null;
    }
}

/// <summary>Windows Forms <see cref="System.Windows.Forms.NotifyIcon"/> with the Open / Quit menu.</summary>
internal sealed class WinFormsTrayIcon : ITrayIcon
{
    private readonly System.Windows.Forms.NotifyIcon _icon;

    public event EventHandler? OpenRequested;
    public event EventHandler? QuitRequested;

    public WinFormsTrayIcon(string text)
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        var open = menu.Items.Add("Open", null, (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty));
        open.Font = new System.Drawing.Font(open.Font, System.Drawing.FontStyle.Bold);   // default action, as in Windows' own tray menus
        menu.Items.Add("Quit", null, (_, _) => QuitRequested?.Invoke(this, EventArgs.Empty));

        _icon = new System.Windows.Forms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = Clip(text),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == System.Windows.Forms.MouseButtons.Left) OpenRequested?.Invoke(this, EventArgs.Empty);
        };
        _icon.BalloonTipClicked += (_, _) => OpenRequested?.Invoke(this, EventArgs.Empty);
    }

    private static System.Drawing.Icon LoadIcon()
    {
        var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Resources/AppIcon.ico"));
        if (resource is not null)
        {
            using var stream = resource.Stream;
            return new System.Drawing.Icon(stream, System.Windows.Forms.SystemInformation.SmallIconSize);
        }
        return Environment.ProcessPath is { } exe && System.Drawing.Icon.ExtractAssociatedIcon(exe) is { } own ? own : System.Drawing.SystemIcons.Application;
    }

    /// <summary>NotifyIcon.Text throws above 127 characters.</summary>
    private static string Clip(string text) => text.Length <= 127 ? text : text[..127];

    public void SetToolTip(string text) => _icon.Text = Clip(text);

    public void ShowBalloon(string title, string text) =>
        _icon.ShowBalloonTip(4000, title, text, System.Windows.Forms.ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.ContextMenuStrip?.Dispose();
        _icon.Icon?.Dispose();
        _icon.Dispose();
    }
}

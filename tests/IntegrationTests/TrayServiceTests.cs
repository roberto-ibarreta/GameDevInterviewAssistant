using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using InterviewAssistant.App.Services;
using InterviewAssistant.App.State;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Language;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntegrationTests;

/// <summary>Hide-to-tray and Quit behaviour, with a fake icon (no real tray icon, no window is shown).</summary>
public class TrayServiceTests
{
    private sealed class FakeIcon : ITrayIcon
    {
        public event EventHandler? OpenRequested;
        public event EventHandler? QuitRequested;
        public string ToolTip = "";
        public List<(string Title, string Text)> Balloons { get; } = [];
        public bool Disposed;
        public void SetToolTip(string text) => ToolTip = text;
        public void ShowBalloon(string title, string text) => Balloons.Add((title, text));
        public void ClickOpen() => OpenRequested?.Invoke(this, EventArgs.Empty);
        public void ClickQuit() => QuitRequested?.Invoke(this, EventArgs.Empty);
        public void Dispose() => Disposed = true;
    }

    private sealed class FakeDialogs(bool answer) : IDialogService
    {
        public int Confirms;
        public bool Confirm(string title, string message) { Confirms++; return answer; }
        public void Info(string title, string message) { }
        public void Error(string title, string message) { }
        public void OpenFolder(string path) { }
        public string? OpenFile(string title, string filter) => null;
        public string? SaveFile(string title, string filter, string defaultName) => null;
    }

    private sealed class Settings : ISettingsService
    {
        public AppSettings Current { get; } = new AppSettings().Normalize();
        public event EventHandler<SettingsChangedEventArgs>? Changed { add { } remove { } }
        public Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> update, CancellationToken ct = default) => Task.FromResult(Current);
    }

    private sealed record Rig(TrayService Tray, FakeIcon Icon, FakeDialogs Dialogs, LiveSessionState State, Window Window)
    {
        public int Shutdowns;
        public int Reveals;
    }

    private static Rig Create(bool confirmAnswer = true)
    {
        var state = new LiveSessionState(new DisplayState(new Settings()), new PinyinService());
        var icon = new FakeIcon();
        var dialogs = new FakeDialogs(confirmAnswer);
        var tray = new TrayService(state, dialogs, NullLogger<TrayService>.Instance) { IconFactory = () => icon };
        var rig = new Rig(tray, icon, dialogs, state, new Window());
        tray.ShutdownApp = () => rig.Shutdowns++;
        tray.RevealWindow = _ => rig.Reveals++;
        tray.Attach(rig.Window);
        return rig;
    }

    private static void RunSta(Action body)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "STA test timed out");
        Assert.True(failure is null, failure?.ToString());
    }

    [Fact]
    public void Closing_the_window_hides_it_to_the_tray_and_hints_once() => RunSta(() =>
    {
        var r = Create();
        var close = new CancelEventArgs();
        r.Tray.OnMainWindowClosing(r.Window, close);
        Assert.True(close.Cancel);                   // the app keeps running
        Assert.Equal(0, r.Shutdowns);
        Assert.Contains("Quit", Assert.Single(r.Icon.Balloons).Text);

        r.Tray.OnMainWindowClosing(r.Window, new CancelEventArgs());
        Assert.Single(r.Icon.Balloons);              // no balloon on every close

        r.Icon.ClickOpen();
        Assert.Equal(1, r.Reveals);
    });

    [Fact]
    public void Quit_from_the_tray_exits_and_then_closing_really_closes() => RunSta(() =>
    {
        var r = Create();
        r.Icon.ClickQuit();
        Assert.Equal(1, r.Shutdowns);
        Assert.Equal(0, r.Dialogs.Confirms);         // nothing recording: no question
        Assert.True(r.Tray.IsQuitting);

        var close = new CancelEventArgs();
        r.Tray.OnMainWindowClosing(r.Window, close);
        Assert.False(close.Cancel);
        Assert.Empty(r.Icon.Balloons);

        r.Tray.Dispose();
        Assert.True(r.Icon.Disposed);                // no ghost icon left in the tray
    });

    [Fact]
    public void Quitting_while_recording_asks_first_and_can_be_declined() => RunSta(() =>
    {
        var r = Create(confirmAnswer: false);
        r.State.Apply(new SessionStartedEvent("s", "n", DateTimeOffset.UtcNow, true, false));
        Assert.Contains("recording", r.Icon.ToolTip);   // the tray says a hidden session is still recording

        r.Tray.OnMainWindowClosing(r.Window, new CancelEventArgs());
        Assert.Contains("keeps recording", r.Icon.Balloons.Single().Text);

        r.Icon.ClickQuit();
        Assert.Equal(1, r.Dialogs.Confirms);
        Assert.Equal(1, r.Reveals);                  // the window is shown so the question has context
        Assert.Equal(0, r.Shutdowns);
        Assert.False(r.Tray.IsQuitting);

        r.State.Apply(new SessionStoppedEvent("s", TimeSpan.FromSeconds(3)));
        Assert.Equal(TrayService.AppName, r.Icon.ToolTip);
    });

    [Fact]
    public void Windows_sign_out_is_not_blocked_by_hide_to_tray() => RunSta(() =>
    {
        var r = Create();
        r.Tray.MarkQuitting();
        var close = new CancelEventArgs();
        r.Tray.OnMainWindowClosing(r.Window, close);
        Assert.False(close.Cancel);
    });
}

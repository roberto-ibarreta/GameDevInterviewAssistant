using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;

namespace InterviewAssistant.App.State;

/// <summary>Observable view of one channel's capture status, refreshed by <see cref="AudioMonitor"/>.</summary>
public sealed partial class ChannelMeterViewModel(AudioChannel channel) : ObservableObject
{
    [ObservableProperty] private double _levelPercent;
    [ObservableProperty] private double _peakPercent;
    [ObservableProperty] private string _levelText = "—";
    [ObservableProperty] private string _stateText = "Stopped";
    [ObservableProperty] private bool _isProblem;
    [ObservableProperty] private bool _voiceActive;
    [ObservableProperty] private bool _clipping;
    [ObservableProperty] private string _source = "";
    [ObservableProperty] private string _formatText = "";
    [ObservableProperty] private string _detailText = "";
    [ObservableProperty] private string _transcriptionText = "";

    public AudioChannel Channel { get; } = channel;
    public string Label => Channel == AudioChannel.Interviewer ? "Interviewer (system audio)" : "Candidate (microphone)";

    private long _lastClipped;

    internal void Update(AudioChannelStatus s, TranscriptionChannelDiagnostics? t)
    {
        LevelPercent = ToPercent(s.RmsDbfs);
        PeakPercent = ToPercent(s.PeakDbfs);
        LevelText = double.IsFinite(s.RmsDbfs) && s.RmsDbfs > AudioLevel.Floor ? $"{s.RmsDbfs:F0} dBFS" : "—";
        IsProblem = s.State is AudioCaptureState.Disconnected or AudioCaptureState.Unavailable or AudioCaptureState.Error;
        StateText = s.State switch
        {
            AudioCaptureState.Stopped => "Not capturing — start a test below or a session",
            AudioCaptureState.Starting => "Starting…",
            AudioCaptureState.Capturing => VoiceActiveText(s),
            AudioCaptureState.Silent => "Capturing — silent (no sound for 3 s)",
            AudioCaptureState.Disconnected => $"Disconnected — retrying ({s.LastError})",
            AudioCaptureState.Unavailable => $"Unavailable — {s.LastError}",
            _ => $"Error — {s.LastError}",
        };
        VoiceActive = s.VoiceActive;
        Clipping = s.ClippedSamples > _lastClipped;
        _lastClipped = s.ClippedSamples;
        Source = s.Source;
        FormatText = s.NativeFormat is null ? "" : $"{s.NativeFormat} → {s.OutputFormat}";
        DetailText = s.State == AudioCaptureState.Stopped && s.CapturedSeconds == 0 ? "" :
            $"captured {s.CapturedSeconds:F1}s (+{s.SynthesizedSilenceSeconds:F1}s silence fill) · queue {s.QueueDepth} / {s.QueuedMilliseconds:F0} ms · " +
            $"dropped {s.DroppedRawBlocks} raw, {s.DroppedChunks} chunks · discontinuities {s.Discontinuities} · restarts {s.Restarts} · " +
            $"queue latency {Fmt(s.MeasuredQueueLatencyMs)} (measured) · device latency {Fmt(s.ReportedDeviceLatencyMs)} (reported by WASAPI)";
        TranscriptionText = t is null ? "" :
            $"{t.State}: {t.Message}" + (t.ReconnectAttempts > 0 ? $" · reconnects {t.ReconnectAttempts}" : "") +
            (t.LastFirstPartialLatencyMs is { } p ? $" · first partial {p:F0} ms" : "") +
            (t.LastFinalLatencyMs is { } f ? $" · final {f:F0} ms" : "");
    }

    private static string VoiceActiveText(AudioChannelStatus s) => s.VoiceActive ? "Capturing — speech" : "Capturing";
    private static string Fmt(double? v) => v is { } x ? $"{x:F0} ms" : "n/a";
    private static double ToPercent(double db) => !double.IsFinite(db) ? 0 : Math.Clamp((db + 60) / 60 * 100, 0, 100);
}

/// <summary>Polls capture and transcription diagnostics ten times per second on the UI thread.</summary>
public sealed class AudioMonitor
{
    private readonly IAudioDiagnostics _audio;
    private readonly InterviewSessionCoordinator _coordinator;
    private readonly DispatcherTimer _timer;

    public AudioMonitor(IAudioDiagnostics audio, InterviewSessionCoordinator coordinator)
    {
        _audio = audio;
        _coordinator = coordinator;
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Background, (_, _) => Refresh(), Dispatcher.CurrentDispatcher);
        _timer.Start();
    }

    public ChannelMeterViewModel Interviewer { get; } = new(AudioChannel.Interviewer);
    public ChannelMeterViewModel Candidate { get; } = new(AudioChannel.Candidate);

    public void Refresh()
    {
        Interviewer.Update(_audio.GetStatus(AudioChannel.Interviewer), _coordinator.Diagnostics.Get(AudioChannel.Interviewer));
        Candidate.Update(_audio.GetStatus(AudioChannel.Candidate), _coordinator.Diagnostics.Get(AudioChannel.Candidate));
    }
}

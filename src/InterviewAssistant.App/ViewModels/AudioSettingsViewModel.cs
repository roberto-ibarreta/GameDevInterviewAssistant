using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using InterviewAssistant.App.State;
using InterviewAssistant.Audio;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;
using Microsoft.Extensions.Logging;
using Wpf.Ui.Controls;

namespace InterviewAssistant.App.ViewModels;

/// <summary>Sent before a session starts so local device tests release their devices.</summary>
public sealed record SessionStartingMessage;

public sealed partial class AudioSettingsViewModel : PageViewModel, IRecipient<SessionStartingMessage>
{
    private readonly ISettingsService _settings;
    private readonly IAudioDeviceService _devices;
    private readonly CaptureAudioStreamSource _capture;
    private readonly ILogger<AudioSettingsViewModel> _log;
    private readonly Dictionary<AudioChannel, CancellationTokenSource> _tests = [];
    private bool _loading;

    [ObservableProperty] private AudioCaptureMode _captureMode;
    [ObservableProperty] private string _microphoneId = "";
    [ObservableProperty] private string _outputId = "";
    [ObservableProperty] private InterviewerAudioSource _interviewerSource;
    [ObservableProperty] private string _processName = "";
    [ObservableProperty] private bool _candidateEnabled;
    [ObservableProperty] private bool _vadEnabled;
    [ObservableProperty] private double _vadSensitivityDb;
    [ObservableProperty] private double _silenceThresholdDbfs;
    [ObservableProperty] private double _speechEndSilenceMs;
    [ObservableProperty] private double _preRollMs;
    [ObservableProperty] private bool _testingMicrophone;
    [ObservableProperty] private bool _testingSystemAudio;
    [ObservableProperty] private string _message = "";

    public AudioSettingsViewModel(ISettingsService settings, IAudioDeviceService devices, CaptureAudioStreamSource capture,
        AudioMonitor monitor, ILogger<AudioSettingsViewModel> log)
    {
        _settings = settings;
        _devices = devices;
        _capture = capture;
        _log = log;
        Monitor = monitor;
        Load(settings.Current);
        RefreshDevices();
        devices.DevicesChanged += (_, _) => System.Windows.Application.Current?.Dispatcher.InvokeAsync(RefreshDevices);
        WeakReferenceMessenger.Default.Register(this);
    }

    public override string Title => "Audio";
    public override string Section => "Configure";
    public override string Subtitle => "Microphone and system audio are captured as two independent streams.";
    public override SymbolRegular Icon => SymbolRegular.Speaker224;
    public AudioMonitor Monitor { get; }
    public ObservableCollection<Option<string>> Microphones { get; } = [];
    public ObservableCollection<Option<string>> Outputs { get; } = [];
    public ObservableCollection<AudioProcessCandidate> RunningApps { get; } = [];

    public string MicTestLabel => TestingMicrophone ? "Stop microphone test" : "Test microphone";
    public string SystemTestLabel => TestingSystemAudio ? "Stop system audio test" : "Test system audio";
    public bool ProcessLoopbackSupported => _devices.IsProcessLoopbackSupported;
    public bool UsesProcessCapture => InterviewerSource == InterviewerAudioSource.ApplicationProcess;
    public bool UsesDeviceCapture => CaptureMode == AudioCaptureMode.WindowsDevices;

    public string ProcessLoopbackNotice => ProcessLoopbackSupported
        ? "Captures only the selected application and its child processes. Browsers capture ALL tabs and windows of that browser, not one meeting tab. If the app is not running when the session starts, capture keeps retrying."
        : $"Application capture needs Windows 10 build 20348+ or Windows 11 (this PC: build {Environment.OSVersion.Version.Build}). Use output-device capture.";

    public string OutputDeviceNotice =>
        "Output-device capture records everything played on that device — meeting audio, notifications, music, videos. Use a dedicated headset output or application capture to narrow it.";

    public IReadOnlyList<Option<AudioCaptureMode>> CaptureModes { get; } =
    [
        new(AudioCaptureMode.Mock, "Mock audio (scripted demo, no recording)"),
        new(AudioCaptureMode.WindowsDevices, "Windows audio devices (WASAPI)"),
    ];

    public IReadOnlyList<Option<InterviewerAudioSource>> InterviewerSources { get; } =
    [
        new(InterviewerAudioSource.OutputDevice, "Selected output device (all sounds on it)"),
        new(InterviewerAudioSource.ApplicationProcess, "A specific application (process loopback)"),
    ];

    private void Load(AppSettings s)
    {
        _loading = true;
        var a = s.Audio;
        CaptureMode = a.CaptureMode;
        MicrophoneId = a.MicrophoneDeviceId ?? "";
        OutputId = a.LoopbackDeviceId ?? "";
        InterviewerSource = a.InterviewerSource;
        ProcessName = a.ProcessLoopbackExecutable ?? "";
        CandidateEnabled = s.Transcription.TranscribeCandidate;
        VadEnabled = a.VadEnabled;
        VadSensitivityDb = a.VadSensitivityDb;
        SilenceThresholdDbfs = a.SilenceThresholdDbfs;
        SpeechEndSilenceMs = a.SpeechEndSilenceMs;
        PreRollMs = a.PreRollMs;
        _loading = false;
    }

    public override Task OnNavigatedToAsync()
    {
        RefreshDevices();
        return Task.CompletedTask;
    }

    [RelayCommand]
    private void RefreshDevices()
    {
        _loading = true;
        var mic = MicrophoneId;
        var output = OutputId;
        Fill(Microphones, _devices.GetDevices(AudioDeviceFlow.Capture),
            [new(AudioDeviceSelection.FollowDefault, "Follow Windows default microphone"),
             new(AudioDeviceSelection.FollowDefaultCommunications, "Follow Windows default communications microphone")], mic);
        Fill(Outputs, _devices.GetDevices(AudioDeviceFlow.Render),
            [new(AudioDeviceSelection.FollowDefault, "Follow Windows default output device")], output);
        MicrophoneId = mic;
        OutputId = output;
        RunningApps.Clear();
        foreach (var app in ProcessLoopbackTargets.RunningCandidates()) RunningApps.Add(app);
        _loading = false;
    }

    private static void Fill(ObservableCollection<Option<string>> target, IReadOnlyList<AudioDeviceInfo> devices, Option<string>[] defaults, string selected)
    {
        target.Clear();
        foreach (var d in defaults) target.Add(d);
        foreach (var d in devices)
        {
            var tags = new List<string>();
            if (d.IsDefault) tags.Add("default");
            if (d.IsDefaultCommunications) tags.Add("communications");
            if (!d.IsAvailable) tags.Add(d.State.ToLowerInvariant());
            if (d.MixFormat is not null) tags.Add(d.MixFormat);
            target.Add(new(d.Id, tags.Count == 0 ? d.Name : $"{d.Name}  ({string.Join(", ", tags)})"));
        }
        // Keep a saved selection visible even if the device is currently missing.
        if (!string.IsNullOrEmpty(selected) && target.All(o => o.Value != selected))
            target.Add(new(selected, "Saved device (currently not connected)"));
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName == nameof(InterviewerSource)) OnPropertyChanged(nameof(UsesProcessCapture));
        if (e.PropertyName == nameof(CaptureMode)) OnPropertyChanged(nameof(UsesDeviceCapture));
        if (e.PropertyName == nameof(TestingMicrophone)) OnPropertyChanged(nameof(MicTestLabel));
        if (e.PropertyName == nameof(TestingSystemAudio)) OnPropertyChanged(nameof(SystemTestLabel));
        if (_loading || e.PropertyName is nameof(Message) or nameof(TestingMicrophone) or nameof(TestingSystemAudio)
            or nameof(UsesProcessCapture) or nameof(UsesDeviceCapture) or nameof(MicTestLabel) or nameof(SystemTestLabel)) return;
        _ = SaveAsync();
    }

    private Task SaveAsync() => _settings.UpdateAsync(s => s with
    {
        Audio = s.Audio with
        {
            CaptureMode = CaptureMode,
            MicrophoneDeviceId = MicrophoneId ?? "",
            LoopbackDeviceId = OutputId ?? "",
            InterviewerSource = InterviewerSource,
            ProcessLoopbackExecutable = ProcessName,
            VadEnabled = VadEnabled,
            VadSensitivityDb = VadSensitivityDb,
            SilenceThresholdDbfs = SilenceThresholdDbfs,
            SpeechEndSilenceMs = (int)SpeechEndSilenceMs,
            PreRollMs = (int)PreRollMs,
        },
        Transcription = s.Transcription with { TranscribeCandidate = CandidateEnabled },
    });

    [RelayCommand]
    private void UseApp(AudioProcessCandidate app)
    {
        ProcessName = app.ExecutableName;
        InterviewerSource = InterviewerAudioSource.ApplicationProcess;
    }

    // The test task runs until stopped, so the command must stay executable to act as the Stop button.
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task TestMicrophoneAsync() => ToggleTestAsync(AudioChannel.Candidate);

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task TestSystemAudioAsync() => ToggleTestAsync(AudioChannel.Interviewer);

    /// <summary>
    /// Local device test: captures only to drive the meters. Nothing is stored, transcribed or sent.
    /// </summary>
    private async Task ToggleTestAsync(AudioChannel channel)
    {
        if (_tests.Remove(channel, out var running))
        {
            await running.CancelAsync();
            SetTesting(channel, false);
            return;
        }
        if (_capture.IsCapturing(channel))
        {
            Message = "That channel is in use by a running session.";
            return;
        }
        var cts = new CancellationTokenSource();
        _tests[channel] = cts;
        SetTesting(channel, true);
        Message = "Testing locally — audio is only measured for the meter, never stored or sent.";
        try
        {
            var request = new AudioStreamRequest(channel, 16000, new SessionClock(TimeProvider.System));
            await Task.Run(async () =>
            {
                await foreach (var chunk in _capture.ReadAsync(request, cts.Token)) chunk.Dispose();
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "Device test failed");
            Message = ex.Message;
        }
        finally
        {
            if (_tests.TryGetValue(channel, out var current) && current == cts) _tests.Remove(channel);
            SetTesting(channel, false);
            cts.Dispose();
        }
    }

    private void SetTesting(AudioChannel channel, bool value)
    {
        if (channel == AudioChannel.Candidate) TestingMicrophone = value;
        else TestingSystemAudio = value;
    }

    public void StopTests()
    {
        foreach (var cts in _tests.Values) cts.Cancel();
        _tests.Clear();
    }

    public void Receive(SessionStartingMessage message) => StopTests();
}

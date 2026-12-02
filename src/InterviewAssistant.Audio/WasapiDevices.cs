using System.Diagnostics;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace InterviewAssistant.Audio;

internal static class WaveFormatMapping
{
    private static readonly Guid PcmSubFormat = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid FloatSubFormat = new("00000003-0000-0010-8000-00aa00389b71");

    public static NativeAudioFormat ToNative(WaveFormat f)
    {
        var encoding = f.Encoding switch
        {
            WaveFormatEncoding.IeeeFloat => SampleEncoding.IeeeFloat,
            WaveFormatEncoding.Pcm => SampleEncoding.Pcm,
            WaveFormatEncoding.Extensible when f is WaveFormatExtensible x && x.SubFormat == FloatSubFormat => SampleEncoding.IeeeFloat,
            WaveFormatEncoding.Extensible when f is WaveFormatExtensible x && x.SubFormat == PcmSubFormat => SampleEncoding.Pcm,
            _ => throw new NotSupportedException($"Unsupported device encoding {f.Encoding}"),
        };
        return new NativeAudioFormat(f.SampleRate, f.Channels, f.BitsPerSample, encoding);
    }

    public static string Describe(WaveFormat f)
    {
        try { return ToNative(f).ToString(); }
        catch (NotSupportedException) { return $"{f.SampleRate} Hz, {f.Channels} ch, {f.Encoding}"; }
    }
}

/// <summary>WASAPI endpoint enumeration and change notifications.</summary>
public sealed class WasapiDeviceService : IAudioDeviceService, IDisposable
{
    private readonly ILogger _log;
    private MMDeviceEnumerator? _notifyEnumerator;
    private MMDeviceNotificationClient? _notifications;

    public WasapiDeviceService(ILogger<WasapiDeviceService>? log = null)
    {
        _log = (ILogger?)log ?? NullLogger.Instance;
        try
        {
            _notifyEnumerator = new MMDeviceEnumerator();
            _notifications = _notifyEnumerator.CreateNotificationClient(false);
            _notifications.DeviceAdded += (_, e) => Raise("added");
            _notifications.DeviceRemoved += (_, e) => Raise("removed");
            _notifications.DeviceStateChanged += (_, e) => Raise($"state:{e.NewState}");
            _notifications.DefaultDeviceChanged += (_, e) => Raise($"default:{e.Flow}:{e.Role}");
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Audio device notifications unavailable");
        }
    }

    public event EventHandler<AudioDevicesChangedEventArgs>? DevicesChanged;

    /// <summary>Application loopback (AUDCLNT_PROCESS_LOOPBACK) requires Windows build 20348 or later.</summary>
    public bool IsProcessLoopbackSupported => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348);

    private void Raise(string reason)
    {
        try { DevicesChanged?.Invoke(this, new AudioDevicesChangedEventArgs(reason)); }
        catch (Exception ex) { _log.LogWarning(ex, "DevicesChanged handler failed"); }
    }

    public IReadOnlyList<AudioDeviceInfo> GetDevices(AudioDeviceFlow flow)
    {
        var list = new List<AudioDeviceInfo>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var dataFlow = flow == AudioDeviceFlow.Capture ? DataFlow.Capture : DataFlow.Render;
            string? defaultId = null, commsId = null;
            if (enumerator.TryGetDefaultAudioEndpoint(dataFlow, Role.Multimedia, out var def)) { defaultId = def.ID; def.Dispose(); }
            if (enumerator.TryGetDefaultAudioEndpoint(dataFlow, Role.Communications, out var com)) { commsId = com.ID; com.Dispose(); }

            foreach (var d in enumerator.EnumerateAudioEndPoints(dataFlow, DeviceState.Active | DeviceState.Unplugged | DeviceState.Disabled))
            {
                using (d)
                {
                    string? mix = null;
                    if (d.State == DeviceState.Active)
                    {
                        try
                        {
                            using var client = d.CreateAudioClient();
                            mix = WaveFormatMapping.Describe(client.MixFormat);
                        }
                        catch (Exception) { }
                    }
                    list.Add(new AudioDeviceInfo(d.ID, SafeName(d), flow, d.State == DeviceState.Active, d.State.ToString(),
                        d.ID == defaultId, d.ID == commsId, mix));
                }
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Audio device enumeration failed");
        }
        return list.OrderByDescending(d => d.IsAvailable).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    internal static string SafeName(MMDevice d)
    {
        try { return d.FriendlyName; } catch (Exception) { return d.ID; }
    }

    public void Dispose()
    {
        _notifications?.Dispose();
        _notifyEnumerator?.Dispose();
        _notifications = null;
        _notifyEnumerator = null;
    }
}

/// <summary>Opens WASAPI shared-mode capture: microphone, endpoint loopback, or application (process) loopback.</summary>
public sealed class WasapiCaptureDeviceFactory : ICaptureDeviceFactory
{
    private readonly WasapiDeviceService _devices;

    public WasapiCaptureDeviceFactory(WasapiDeviceService devices)
    {
        _devices = devices;
        // Only default-device and state changes matter to running captures.
        _devices.DevicesChanged += (_, e) => DevicesChanged?.Invoke(this, e);
    }

    public event EventHandler? DevicesChanged;

    public ICaptureDevice Open(AudioChannel channel, AudioSettings settings)
    {
        if (channel == AudioChannel.Interviewer && settings.InterviewerSource == InterviewerAudioSource.ApplicationProcess)
            return OpenProcessLoopback(settings.ProcessLoopbackExecutable);

        var flow = channel == AudioChannel.Candidate ? DataFlow.Capture : DataFlow.Render;
        var selection = channel == AudioChannel.Candidate ? settings.MicrophoneDeviceId : settings.LoopbackDeviceId;
        using var enumerator = new MMDeviceEnumerator();
        MMDevice device;
        var follows = AudioDeviceSelection.IsFollowDefault(selection);
        try
        {
            if (follows)
            {
                var role = selection == AudioDeviceSelection.FollowDefaultCommunications ? Role.Communications : Role.Multimedia;
                if (!enumerator.TryGetDefaultAudioEndpoint(flow, role, out var defaultDevice) || defaultDevice is null)
                    throw new AudioDeviceUnavailableException($"No default {(flow == DataFlow.Capture ? "microphone" : "output device")} is available.");
                device = defaultDevice;
            }
            else
            {
                device = enumerator.GetDevice(selection!);
            }
        }
        catch (AudioDeviceUnavailableException) { throw; }
        catch (Exception ex)
        {
            throw new AudioDeviceUnavailableException("The selected audio device was not found. It may have been unplugged.", ex);
        }

        if (device.State != DeviceState.Active)
        {
            var name = WasapiDeviceService.SafeName(device);
            device.Dispose();
            throw new AudioDeviceUnavailableException($"'{name}' is {device.State}.");
        }
        return new WasapiEndpointCaptureDevice(device, loopback: flow == DataFlow.Render, follows);
    }

    private ICaptureDevice OpenProcessLoopback(string? executable)
    {
        if (!_devices.IsProcessLoopbackSupported)
            throw new AudioDeviceUnavailableException("Application audio capture needs Windows 10 build 20348+ or Windows 11. Use output-device capture instead.");
        if (string.IsNullOrWhiteSpace(executable))
            throw new AudioDeviceUnavailableException("No application selected for application audio capture.");
        var process = ProcessLoopbackTargets.FindRootProcess(executable)
            ?? throw new AudioDeviceUnavailableException($"'{executable}' is not running.");
        return ProcessLoopbackCaptureDevice.Create(process.Id, $"{executable} (PID {process.Id}, process tree)");
    }
}

/// <summary>Microphone or endpoint-loopback capture via NAudio 3.3's WasapiRecorder (shared mode, event-driven).</summary>
internal sealed class WasapiEndpointCaptureDevice : ICaptureDevice
{
    private readonly MMDevice _device;
    private readonly WasapiRecorder _recorder;

    public WasapiEndpointCaptureDevice(MMDevice device, bool loopback, bool followsDefault)
    {
        _device = device;
        FollowsDefault = followsDefault;
        Name = (loopback ? "Output: " : "") + WasapiDeviceService.SafeName(device);
        var builder = new WasapiRecorderBuilder().WithDevice(device).WithSharedMode().WithEventSync();
        if (loopback) builder = builder.WithLoopbackCapture();
        _recorder = builder.Build();
        // Shared mode captures in the device mix format.
        var format = _recorder.WaveFormat;
        if (format is null)
        {
            using var client = device.CreateAudioClient();
            format = client.MixFormat;
        }
        Format = WaveFormatMapping.ToNative(format);
        _recorder.DataAvailable += (data, flags, _, _) => DataAvailable?.Invoke(data, flags.HasFlag(AudioClientBufferFlags.Silent));
        _recorder.RecordingStopped += (_, e) => Stopped?.Invoke(e.Exception);
    }

    public string Name { get; }
    public NativeAudioFormat Format { get; }
    public bool FollowsDefault { get; }
    public double? ReportedLatencyMs => _recorder.LatencyMilliseconds > 0 ? _recorder.LatencyMilliseconds : null;

    public event CaptureDataHandler? DataAvailable;
    public event Action<Exception?>? Stopped;

    public void Start() => _recorder.StartRecording();
    public void Stop() => _recorder.StopRecording();

    public void Dispose()
    {
        _recorder.Dispose();
        _device.Dispose();
    }
}

/// <summary>Application loopback via NAudio's WasapiRecorder (ActivateAudioInterfaceAsync + AUDCLNT_PROCESS_LOOPBACK).</summary>
internal sealed class ProcessLoopbackCaptureDevice : ICaptureDevice
{
    // Process loopback has no mix format to query; request a common shared-mode format.
    private static readonly WaveFormat RequestedFormat = new(48000, 16, 2);
    private readonly WasapiRecorder _recorder;

    private ProcessLoopbackCaptureDevice(WasapiRecorder recorder, string name)
    {
        _recorder = recorder;
        Name = name;
        Format = WaveFormatMapping.ToNative(recorder.WaveFormat ?? RequestedFormat);
        _recorder.DataAvailable += (data, flags, _, _) => DataAvailable?.Invoke(data, flags.HasFlag(AudioClientBufferFlags.Silent));
        _recorder.RecordingStopped += (_, e) => Stopped?.Invoke(e.Exception);
    }

    public static ProcessLoopbackCaptureDevice Create(int processId, string name)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            throw new AudioDeviceUnavailableException("Application audio capture needs Windows build 20348 or later.");
        try
        {
            var recorder = new WasapiRecorderBuilder()
                .WithProcessLoopback((uint)processId, ProcessLoopbackMode.IncludeTargetProcessTree)
                .WithFormat(RequestedFormat)
                .WithSharedMode()
                .BuildAsync().ConfigureAwait(false).GetAwaiter().GetResult();
            return new ProcessLoopbackCaptureDevice(recorder, name);
        }
        catch (Exception ex)
        {
            throw new AudioDeviceUnavailableException($"Application audio capture could not start: {ex.Message}", ex);
        }
    }

    public string Name { get; }
    public NativeAudioFormat Format { get; }
    public bool FollowsDefault => false;
    public double? ReportedLatencyMs => _recorder.LatencyMilliseconds > 0 ? _recorder.LatencyMilliseconds : null;

    public event CaptureDataHandler? DataAvailable;
    public event Action<Exception?>? Stopped;

    public void Start() => _recorder.StartRecording();
    public void Stop() => _recorder.StopRecording();
    public void Dispose() => _recorder.Dispose();
}

public sealed record AudioProcessCandidate(string ExecutableName, string DisplayName, int ProcessCount);

/// <summary>
/// Chooses the process to capture. Browsers and Electron/WebView2 apps are multi-process; we target
/// the process that owns a main window and include its whole process tree. This captures ALL tabs /
/// windows of that browser, not one meeting tab.
/// </summary>
public static class ProcessLoopbackTargets
{
    public static readonly IReadOnlyList<(string Exe, string Label)> KnownMeetingApps =
    [
        ("chrome", "Google Chrome (all tabs)"),
        ("msedge", "Microsoft Edge (all tabs)"),
        ("ms-teams", "Microsoft Teams (new)"),
        ("Teams", "Microsoft Teams (classic)"),
        ("Zoom", "Zoom Workplace"),
        ("firefox", "Mozilla Firefox (all tabs)"),
    ];

    public static Process? FindRootProcess(string executable)
    {
        var name = executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? executable[..^4] : executable;
        var processes = Process.GetProcessesByName(name);
        try
        {
            var withWindow = processes.Where(HasMainWindow).OrderBy(SafeStart).FirstOrDefault();
            var chosen = withWindow ?? processes.OrderBy(SafeStart).FirstOrDefault();
            return chosen is null ? null : Process.GetProcessById(chosen.Id);
        }
        finally
        {
            foreach (var p in processes) p.Dispose();
        }
    }

    public static IReadOnlyList<AudioProcessCandidate> RunningCandidates()
    {
        var result = new List<AudioProcessCandidate>();
        foreach (var (exe, label) in KnownMeetingApps)
        {
            var ps = Process.GetProcessesByName(exe);
            if (ps.Length > 0) result.Add(new AudioProcessCandidate(exe, label, ps.Length));
            foreach (var p in ps) p.Dispose();
        }
        return result;
    }

    private static bool HasMainWindow(Process p)
    {
        try { return p.MainWindowHandle != 0; } catch (Exception) { return false; }
    }

    private static DateTime SafeStart(Process p)
    {
        try { return p.StartTime; } catch (Exception) { return DateTime.MaxValue; }
    }
}

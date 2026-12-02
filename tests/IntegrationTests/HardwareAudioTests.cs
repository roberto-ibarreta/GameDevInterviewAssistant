using InterviewAssistant.Audio;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Storage;

namespace IntegrationTests;

/// <summary>
/// OPT-IN tests against real Windows audio hardware. Skipped unless GDIA_HARDWARE_TESTS=1.
/// They record a few seconds locally (nothing is stored or sent) and report what the machine provides.
/// </summary>
public class HardwareAudioTests(ITestOutputHelper output)
{
    private static bool Enabled => Environment.GetEnvironmentVariable("GDIA_HARDWARE_TESTS") == "1";

    private static CaptureAudioStreamSource CreateSource(string dir, AudioSettings audio)
    {
        var settings = new JsonSettingsService(Path.Combine(dir, "settings.json"));
        settings.UpdateAsync(s => s with { Audio = audio }).GetAwaiter().GetResult();
        return new CaptureAudioStreamSource(new WasapiCaptureDeviceFactory(new WasapiDeviceService()), settings);
    }

    private async Task<(int Chunks, double Seconds, AudioChannelStatus Status)> CaptureAsync(AudioChannel channel, AudioSettings audio, int rate, TimeSpan duration)
    {
        var dir = Path.Combine(Path.GetTempPath(), "gdia-hw-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var source = CreateSource(dir, audio);
        using var cts = new CancellationTokenSource(duration);
        int chunks = 0;
        double seconds = 0;
        AudioChannelStatus? last = null;
        await foreach (var c in source.ReadAsync(new AudioStreamRequest(channel, rate, new SessionClock(TimeProvider.System)), cts.Token))
        {
            Assert.Equal(channel, c.Channel);
            Assert.Equal(rate, c.SampleRate);
            chunks++;
            seconds += c.Duration.TotalSeconds;
            c.Dispose();
            last = source.GetStatus(channel);
        }
        Directory.Delete(dir, true);
        last ??= source.GetStatus(channel);
        output.WriteLine($"{channel}: {chunks} chunks, {seconds:F2}s at {rate} Hz; state {last.State}; source '{last.Source}'; native {last.NativeFormat}; " +
                         $"captured {last.CapturedSeconds:F2}s, synthesized {last.SynthesizedSilenceSeconds:F2}s, dropped {last.DroppedRawBlocks}/{last.DroppedChunks}, " +
                         $"rms {last.RmsDbfs:F1} dBFS, reported latency {last.ReportedDeviceLatencyMs}, error {last.LastError}");
        return (chunks, seconds, last);
    }

    [Fact]
    public void Enumerates_real_devices()
    {
        Assert.SkipUnless(Enabled, "Set GDIA_HARDWARE_TESTS=1 to run real-hardware audio tests.");
        var service = new WasapiDeviceService();
        var mics = service.GetDevices(AudioDeviceFlow.Capture);
        var outputs = service.GetDevices(AudioDeviceFlow.Render);
        foreach (var d in mics.Concat(outputs))
            output.WriteLine($"{d.Flow}: {d.Name} [{d.State}] default={d.IsDefault} comms={d.IsDefaultCommunications} mix={d.MixFormat}");
        output.WriteLine($"Process loopback supported: {service.IsProcessLoopbackSupported} (build {Environment.OSVersion.Version.Build})");
        Assert.NotEmpty(outputs);
    }

    [Fact]
    public async Task Captures_default_microphone_at_16k()
    {
        Assert.SkipUnless(Enabled, "Set GDIA_HARDWARE_TESTS=1 to run real-hardware audio tests.");
        var r = await CaptureAsync(AudioChannel.Candidate, new AudioSettings { CaptureMode = AudioCaptureMode.WindowsDevices }, 16000, TimeSpan.FromSeconds(3));
        Assert.SkipWhen(r.Status.State == AudioCaptureState.Unavailable, $"No microphone available: {r.Status.LastError}");
        Assert.True(r.Status.CapturedSeconds > 2, $"captured only {r.Status.CapturedSeconds:F2}s");
        Assert.InRange(r.Seconds, 2.0, 3.2);
    }

    [Fact]
    public async Task Captures_default_output_loopback_at_24k_including_silence()
    {
        Assert.SkipUnless(Enabled, "Set GDIA_HARDWARE_TESTS=1 to run real-hardware audio tests.");
        var r = await CaptureAsync(AudioChannel.Interviewer, new AudioSettings { CaptureMode = AudioCaptureMode.WindowsDevices }, 24000, TimeSpan.FromSeconds(3));
        Assert.SkipWhen(r.Status.State == AudioCaptureState.Unavailable, $"No output device available: {r.Status.LastError}");
        // Loopback produces no callbacks while nothing plays; the stream must still be continuous.
        Assert.InRange(r.Seconds, 1.5, 3.2);
        Assert.True(r.Status.CapturedSeconds + r.Status.SynthesizedSilenceSeconds > 1.5);
    }
}

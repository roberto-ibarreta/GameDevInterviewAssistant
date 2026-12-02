using System.Diagnostics;
using InterviewAssistant.Audio;
using InterviewAssistant.Core.Audio;

namespace IntegrationTests;

/// <summary>
/// OPT-IN (GDIA_HARDWARE_TESTS=1): application loopback on real Windows. Plays a quiet 2-second tone
/// from a child process and captures only that process's audio.
/// </summary>
public class HardwareProcessLoopbackTests(ITestOutputHelper output)
{
    private static bool Enabled => Environment.GetEnvironmentVariable("GDIA_HARDWARE_TESTS") == "1";

    private static string WriteToneWav(string path, double seconds, double freq, float amplitude)
    {
        const int rate = 48000;
        var n = (int)(rate * seconds);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(n * 2);
        for (var i = 0; i < n; i++) w.Write((short)(Math.Sin(2 * Math.PI * freq * i / rate) * amplitude * 32767));
        return path;
    }

    private (double CapturedSeconds, double MaxRmsDb, int Callbacks) Capture(ICaptureDevice device, TimeSpan duration)
    {
        var maxDb = AudioLevel.Floor;
        var callbacks = 0;
        double frames = 0;
        var mono = new float[48000];
        device.DataAvailable += (data, silent) =>
        {
            Interlocked.Increment(ref callbacks);
            var n = PcmConverter.ToMonoFloat(data, device.Format, mono);
            frames += n;
            if (!silent) maxDb = Math.Max(maxDb, AudioLevel.Measure(mono.AsSpan(0, n)).RmsDbfs);
        };
        device.Start();
        Thread.Sleep(duration);
        device.Stop();
        return (frames / device.Format.SampleRate, maxDb, callbacks);
    }

    [Fact(Timeout = 60000)]
    public void Captures_only_the_target_process_audio()
    {
        Assert.SkipUnless(Enabled, "Set GDIA_HARDWARE_TESTS=1 to run real-hardware audio tests.");
        Assert.SkipUnless(new WasapiDeviceService().IsProcessLoopbackSupported, "Process loopback needs build 20348+.");

        var wav = WriteToneWav(Path.Combine(Path.GetTempPath(), $"gdia-tone-{Guid.NewGuid():N}.wav"), 5, 440, 0.1f);
        // A dedicated child process plays the tone, so we know exactly which PID produces audio.
        using var player = Process.Start(new ProcessStartInfo("powershell.exe",
            $"-NoProfile -Command \"Start-Sleep -Milliseconds 700; (New-Object Media.SoundPlayer '{wav}').PlaySync()\"")
        { CreateNoWindow = true, UseShellExecute = false })!;
        // A silent sibling (not an ancestor of the player, so the player is outside its process tree).
        using var sibling = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"Start-Sleep -Seconds 8\"")
        { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            using var device = ProcessLoopbackCaptureDevice.Create(player.Id, $"powershell (PID {player.Id})");
            output.WriteLine($"Process loopback format: {device.Format}");
            var r = Capture(device, TimeSpan.FromSeconds(3));
            output.WriteLine($"Target process: {r.Callbacks} callbacks, {r.CapturedSeconds:F2}s, max RMS {r.MaxRmsDb:F1} dBFS");
            Assert.True(r.MaxRmsDb > -40, $"expected the tone to be captured, max RMS {r.MaxRmsDb:F1} dBFS");

            // Exclusion: while the tone is still playing, capturing the silent sibling must hear nothing.
            using var other = ProcessLoopbackCaptureDevice.Create(sibling.Id, "silent sibling");
            var o = Capture(other, TimeSpan.FromSeconds(1));
            output.WriteLine($"Silent sibling process (tone still playing elsewhere): max RMS {o.MaxRmsDb:F1} dBFS");
            Assert.True(o.MaxRmsDb < -60, "another process's audio must not leak into the capture");
        }
        finally
        {
            player.WaitForExit(10000);
            try { sibling.Kill(); } catch (InvalidOperationException) { }
            File.Delete(wav);
        }
    }

    [Fact(Timeout = 60000)]
    public void Can_open_application_capture_for_running_meeting_apps()
    {
        Assert.SkipUnless(Enabled, "Set GDIA_HARDWARE_TESTS=1 to run real-hardware audio tests.");
        var running = ProcessLoopbackTargets.RunningCandidates();
        output.WriteLine("Running known apps: " + (running.Count == 0 ? "none" : string.Join(", ", running.Select(r => $"{r.ExecutableName} x{r.ProcessCount}"))));
        Assert.SkipWhen(running.Count == 0, "No known meeting app / browser is running.");
        foreach (var app in running)
        {
            using var root = ProcessLoopbackTargets.FindRootProcess(app.ExecutableName);
            Assert.NotNull(root);
            using var device = ProcessLoopbackCaptureDevice.Create(root!.Id, app.ExecutableName);
            var r = Capture(device, TimeSpan.FromSeconds(1));
            output.WriteLine($"{app.ExecutableName}: root PID {root.Id} (of {app.ProcessCount}), {r.Callbacks} callbacks, max RMS {r.MaxRmsDb:F1} dBFS (silence is expected if nothing is playing)");
        }
    }
}

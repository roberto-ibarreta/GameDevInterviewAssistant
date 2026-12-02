using System.Diagnostics;
using InterviewAssistant.Core.Audio;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace IntegrationTests;

/// <summary>
/// OPT-IN (GDIA_HARDWARE_TESTS=1) diagnostic: how much system playback leaks into the microphone,
/// with and without Windows acoustic echo cancellation. Plays a quiet 440 Hz tone.
/// </summary>
public class HardwareEchoTests(ITestOutputHelper output)
{
    private static bool Enabled => Environment.GetEnvironmentVariable("GDIA_HARDWARE_TESTS") == "1";

    /// <summary>Amplitude (dBFS of a sine) of one frequency, via the Goertzel algorithm.</summary>
    private static double ToneDb(float[] s, int n, int rate, double freq)
    {
        if (n == 0) return AudioLevel.Floor;
        var k = 2 * Math.Cos(2 * Math.PI * freq / rate);
        double s1 = 0, s2 = 0;
        for (var i = 0; i < n; i++)
        {
            var s0 = s[i] + k * s1 - s2;
            s2 = s1;
            s1 = s0;
        }
        var power = s1 * s1 + s2 * s2 - k * s1 * s2;
        return AudioLevel.ToDb(2 * Math.Sqrt(Math.Max(0, power)) / n);
    }

    private static string WriteTone(double seconds)
    {
        var path = Path.Combine(Path.GetTempPath(), $"gdia-echo-{Guid.NewGuid():N}.wav");
        const int rate = 48000;
        var n = (int)(rate * seconds);
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + n * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(n * 2);
        for (var i = 0; i < n; i++) w.Write((short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 0.1 * 32767));
        return path;
    }

    private (double ToneDb, double RmsDb) RecordMic(WasapiRecorder recorder, TimeSpan duration)
    {
        var fmt = recorder.WaveFormat!;
        var native = new NativeAudioFormat(fmt.SampleRate, fmt.Channels, fmt.BitsPerSample,
            fmt.Encoding == WaveFormatEncoding.IeeeFloat || (fmt is WaveFormatExtensible x && x.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"))
                ? SampleEncoding.IeeeFloat : SampleEncoding.Pcm);
        var samples = new float[(int)(fmt.SampleRate * (duration.TotalSeconds + 1))];
        var count = 0;
        var scratch = new float[fmt.SampleRate];
        recorder.DataAvailable += (data, _, _, _) =>
        {
            var n = PcmConverter.ToMonoFloat(data, native, scratch);
            lock (samples)
            {
                n = Math.Min(n, samples.Length - count);
                Array.Copy(scratch, 0, samples, count, n);
                count += n;
            }
        };
        recorder.StartRecording();
        Thread.Sleep(duration);
        recorder.StopRecording();
        lock (samples)
            return (ToneDb(samples, count, fmt.SampleRate, 440), AudioLevel.Measure(samples.AsSpan(0, count)).RmsDbfs);
    }

    private (double Before, double During) Measure(Func<WasapiRecorder> create, string label)
    {
        using (var quiet = create())
        {
            var before = RecordMic(quiet, TimeSpan.FromSeconds(1.5));
            var wav = WriteTone(4);
            using var player = Process.Start(new ProcessStartInfo("powershell.exe",
                $"-NoProfile -Command \"(New-Object Media.SoundPlayer '{wav}').PlaySync()\"") { CreateNoWindow = true, UseShellExecute = false })!;
            Thread.Sleep(1200); // let playback start
            using var loud = create();
            var during = RecordMic(loud, TimeSpan.FromSeconds(2));
            player.WaitForExit(10000);
            File.Delete(wav);
            output.WriteLine($"{label}: 440 Hz on mic {before.ToneDb:F1} dB before → {during.ToneDb:F1} dB during playback " +
                             $"(leak {during.ToneDb - before.ToneDb:+0.0;-0.0} dB); mic RMS {before.RmsDb:F1} → {during.RmsDb:F1} dBFS");
            return (before.ToneDb, during.ToneDb);
        }
    }

    [Fact(Timeout = 90000)]
    public void Measures_playback_leaking_into_microphone()
    {
        Assert.SkipUnless(Enabled, "Set GDIA_HARDWARE_TESTS=1 to run real-hardware audio tests.");
        using var enumerator = new MMDeviceEnumerator();
        Assert.SkipUnless(enumerator.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications, out var mic) && mic is not null, "No microphone.");
        Assert.SkipUnless(enumerator.TryGetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out var speaker) && speaker is not null, "No output.");
        output.WriteLine($"Mic: {mic!.FriendlyName}; output: {speaker!.FriendlyName}");

        Measure(() => new WasapiRecorderBuilder().WithDevice(mic).WithSharedMode().WithEventSync().Build(), "Normal capture");

        WasapiRecorder CreateAec()
        {
            var r = new WasapiRecorderBuilder().WithDevice(mic).WithSharedMode().WithEventSync()
                .WithCommunicationsMode().WithEchoCancellationReferenceEndpoint(speaker).Build();
            output.WriteLine($"  AEC control available: {r.AcousticEchoCancellationControl is not null}");
            return r;
        }
        try
        {
            Measure(CreateAec, "Communications mode + AEC");
        }
        catch (Exception ex)
        {
            output.WriteLine($"Communications mode + AEC unavailable: {ex.GetType().Name}: {ex.Message}");
        }
    }
}

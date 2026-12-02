using InterviewAssistant.Audio;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;

namespace UnitTests;

public class PcmConverterTests
{
    [Theory]
    [InlineData(48000, 2, 32, SampleEncoding.IeeeFloat)]
    [InlineData(44100, 2, 16, SampleEncoding.Pcm)]
    [InlineData(48000, 1, 16, SampleEncoding.Pcm)]
    [InlineData(48000, 2, 24, SampleEncoding.Pcm)]
    [InlineData(16000, 1, 32, SampleEncoding.Pcm)]
    [InlineData(8000, 1, 8, SampleEncoding.Pcm)]
    public void Native_formats_convert_to_mono_float(int rate, int channels, int bits, SampleEncoding enc)
    {
        var f = new NativeAudioFormat(rate, channels, bits, enc);
        var signal = Signal.Sine(rate, 0.05, 440, 0.5f);
        var bytes = Signal.Encode(signal, f);
        var mono = new float[signal.Length];
        Assert.Equal(signal.Length, PcmConverter.ToMonoFloat(bytes, f, mono));
        var tolerance = bits == 8 ? 0.02 : 0.001;
        for (var i = 0; i < signal.Length; i++) Assert.InRange(mono[i] - signal[i], -tolerance, tolerance);
    }

    [Fact]
    public void Stereo_channels_are_averaged_not_mixed_with_other_streams()
    {
        var f = new NativeAudioFormat(48000, 2, 16, SampleEncoding.Pcm);
        var bytes = new byte[4];
        BitConverter.TryWriteBytes(bytes.AsSpan(0, 2), (short)16384);  // L = 0.5
        BitConverter.TryWriteBytes(bytes.AsSpan(2, 2), (short)-16384); // R = -0.5
        var mono = new float[1];
        PcmConverter.ToMonoFloat(bytes, f, mono);
        Assert.Equal(0f, mono[0], 3);
    }

    [Fact]
    public void Negative_24bit_samples_are_sign_extended()
    {
        var f = new NativeAudioFormat(48000, 1, 24, SampleEncoding.Pcm);
        var mono = new float[1];
        PcmConverter.ToMonoFloat(new byte[] { 0x00, 0x00, 0x80 }, f, mono); // most negative
        Assert.Equal(-1f, mono[0], 3);
    }

    [Fact]
    public void Trailing_partial_frame_is_ignored()
    {
        var f = new NativeAudioFormat(48000, 2, 16, SampleEncoding.Pcm);
        Assert.Equal(1, PcmConverter.FrameCount(6, f));
    }

    [Fact]
    public void Pcm16_output_clamps_rounds_and_is_little_endian()
    {
        var bytes = new byte[8];
        PcmConverter.ToPcm16([1.5f, -2f, 0.5f, float.NaN], bytes);
        Assert.Equal(32767, BitConverter.ToInt16(bytes, 0));
        Assert.Equal(-32767, BitConverter.ToInt16(bytes, 2));
        Assert.Equal(16384, BitConverter.ToInt16(bytes, 4));
        Assert.Equal(0, BitConverter.ToInt16(bytes, 6));
    }

    [Fact]
    public void Unsupported_format_is_rejected()
    {
        Assert.Throws<NotSupportedException>(() => PcmConverter.ToMonoFloat(new byte[12], new NativeAudioFormat(48000, 2, 12, SampleEncoding.Pcm), new float[4]));
    }

    [Fact]
    public void Extensible_float_mix_format_maps_to_float()
    {
        var wf = NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
        Assert.Equal(new NativeAudioFormat(48000, 2, 32, SampleEncoding.IeeeFloat), WaveFormatMapping.ToNative(wf));
        var ext = new NAudio.Wave.WaveFormatExtensible(44100, 16, 2);
        Assert.Equal(new NativeAudioFormat(44100, 2, 16, SampleEncoding.Pcm), WaveFormatMapping.ToNative(ext));
    }
}

public class ResamplerTests
{
    private static float[] RunChunked(StreamResampler r, float[] input, int chunk)
    {
        var output = new List<float>();
        for (var i = 0; i < input.Length; i += chunk)
        {
            var slice = input.AsSpan(i, Math.Min(chunk, input.Length - i));
            var buf = new float[r.MaxOutput(slice.Length)];
            var n = r.Process(slice, buf);
            output.AddRange(buf.AsSpan(0, n).ToArray());
        }
        return [.. output];
    }

    [Theory]
    [InlineData(48000, 24000)] // OpenAI Realtime
    [InlineData(48000, 16000)] // Whisper
    [InlineData(44100, 24000)]
    [InlineData(44100, 16000)]
    [InlineData(16000, 24000)] // upsampling
    public void Rates_lengths_and_frequency_are_preserved(int inRate, int outRate)
    {
        var input = Signal.Sine(inRate, 1.0, 440, 0.5f);
        var output = RunChunked(new StreamResampler(inRate, outRate), input, 480);
        var expected = outRate * 1.0;
        Assert.InRange(output.Length, expected * 0.97, expected * 1.01); // filter latency may hold back a few ms
        Assert.InRange(Signal.ZeroCrossingFrequency(output, outRate), 435, 445);
        Assert.InRange(Signal.Rms(output.AsSpan(outRate / 10, outRate / 2)), 0.33, 0.38); // 0.5 / sqrt(2) ≈ 0.354
    }

    [Fact]
    public void Chunked_resampling_is_identical_to_single_pass()
    {
        var input = Signal.Sine(48000, 0.5, 1000, 0.4f);
        var one = RunChunked(new StreamResampler(48000, 24000), input, input.Length);
        var many = RunChunked(new StreamResampler(48000, 24000), input, 137); // odd size crosses boundaries everywhere
        var n = Math.Min(one.Length, many.Length);
        Assert.True(n > 11000);
        for (var i = 0; i < n; i++) Assert.Equal(one[i], many[i], 4);
    }

    [Fact]
    public void Downsampling_suppresses_frequencies_above_new_nyquist()
    {
        // 10 kHz cannot be represented at 16 kHz; without anti-aliasing it would fold to 6 kHz at full level.
        var output = RunChunked(new StreamResampler(48000, 16000), Signal.Sine(48000, 0.5, 10000, 0.5f), 480);
        Assert.True(Signal.Rms(output.AsSpan(1600, 4000)) < 0.05, "alias energy should be strongly attenuated");
    }

    [Fact]
    public void Equal_rates_pass_through_without_resampling()
    {
        var r = new StreamResampler(24000, 24000);
        Assert.True(r.IsPassThrough);
        var input = Signal.Sine(24000, 0.01, 440, 0.5f);
        var output = new float[r.MaxOutput(input.Length)];
        Assert.Equal(input.Length, r.Process(input, output));
        Assert.Equal(input, output[..input.Length]);
    }
}

public class LevelAndVadTests
{
    [Fact]
    public void Level_reports_rms_peak_and_clipping()
    {
        var level = AudioLevel.Measure(Signal.Sine(48000, 0.1, 1000, 0.5f));
        Assert.InRange(level.RmsDbfs, -9.2, -8.8);   // 0.354 → -9.03 dBFS
        Assert.InRange(level.PeakDbfs, -6.1, -5.9);  // 0.5 → -6.02 dBFS
        Assert.Equal(0, level.ClippedSamples);
        Assert.True(AudioLevel.Measure([1f, -1f, 0.2f]).ClippedSamples == 2);
        Assert.Equal(AudioLevel.Floor, AudioLevel.Measure(new float[100]).RmsDbfs);
    }

    private static List<VadTransition> Feed(IVoiceActivityDetector vad, params float[][] segments)
    {
        var transitions = new List<VadTransition>();
        foreach (var seg in segments)
        {
            for (var i = 0; i < seg.Length; i += 160)
            {
                var r = vad.Process(seg.AsSpan(i, Math.Min(160, seg.Length - i)), 16000);
                if (r.Transition != VadTransition.None) transitions.Add(r.Transition);
            }
        }
        return transitions;
    }

    private static float[] Noise(double seconds, double amp)
    {
        var rnd = new Random(42);
        var s = new float[(int)(16000 * seconds)];
        for (var i = 0; i < s.Length; i++) s[i] = (float)((rnd.NextDouble() * 2 - 1) * amp);
        return s;
    }

    [Fact]
    public void Detects_speech_start_and_end_over_noise_floor()
    {
        var vad = new EnergyVoiceActivityDetector(new VadOptions { SpeechEndSilenceMs = 600 });
        var t = Feed(vad, Noise(1.0, 0.003), Signal.Sine(16000, 0.8, 300, 0.2f), Noise(1.0, 0.003));
        Assert.Equal([VadTransition.SpeechStarted, VadTransition.SpeechEnded], t);
        Assert.False(vad.IsSpeech);
    }

    [Fact]
    public void Short_clicks_do_not_start_speech()
    {
        var vad = new EnergyVoiceActivityDetector(new VadOptions { MinSpeechMs = 120 });
        Assert.Empty(Feed(vad, Noise(0.5, 0.003), Signal.Sine(16000, 0.04, 1000, 0.5f), Noise(0.5, 0.003)));
    }

    [Fact]
    public void Silence_never_triggers_and_absolute_threshold_applies()
    {
        var vad = new EnergyVoiceActivityDetector(new VadOptions { SilenceThresholdDbfs = -50 });
        Assert.Empty(Feed(vad, new float[32000], Signal.Sine(16000, 0.5, 300, 0.001f))); // -63 dBFS < threshold
    }

    [Fact]
    public void Speech_end_waits_for_configured_silence()
    {
        var vad = new EnergyVoiceActivityDetector(new VadOptions { SpeechEndSilenceMs = 1000 });
        var t = Feed(vad, Noise(0.5, 0.003), Signal.Sine(16000, 0.5, 300, 0.2f), Noise(0.6, 0.003));
        Assert.Equal([VadTransition.SpeechStarted], t); // 600 ms of silence < 1000 ms
        Assert.True(vad.IsSpeech);
    }
}

public class AudioChannelProcessorTests
{
    private static readonly NativeAudioFormat Float48Stereo = new(48000, 2, 32, SampleEncoding.IeeeFloat);

    [Fact]
    public void Produces_contiguous_monotonic_pcm16_at_provider_rate()
    {
        var pool = new AudioBufferPool();
        var chunks = new List<AudioChunk>();
        var p = new AudioChannelProcessor(AudioChannel.Interviewer, 24000, pool, null, chunks.Add);
        var block = Signal.Encode(Signal.Sine(48000, 0.01, 440, 0.5f), Float48Stereo);
        var t = TimeSpan.FromSeconds(5);
        for (var i = 0; i < 100; i++)
        {
            t += TimeSpan.FromMilliseconds(10);
            p.Process(block, Float48Stereo, t);
        }

        Assert.All(chunks, c => { Assert.Equal(24000, c.SampleRate); Assert.Equal(AudioChannel.Interviewer, c.Channel); });
        for (var i = 1; i < chunks.Count; i++)
        {
            var expected = chunks[i - 1].Timestamp + chunks[i - 1].Duration;
            Assert.InRange((chunks[i].Timestamp - expected).TotalMilliseconds, -0.1, 0.1);
        }
        Assert.InRange(chunks[0].Timestamp.TotalSeconds, 5.0, 5.0101);
        Assert.InRange(chunks.Sum(c => c.Duration.TotalSeconds), 0.97, 1.0);
        Assert.Equal(1.0, p.CapturedSeconds, 3);
        Assert.True(p.ResamplingActive);
        Assert.Equal(chunks.Count, pool.Outstanding);
        chunks.ForEach(c => c.Dispose());
        Assert.Equal(0, pool.Outstanding);
    }

    [Fact]
    public void Gaps_without_callbacks_are_filled_with_marked_silence()
    {
        var pool = new AudioBufferPool();
        var chunks = new List<AudioChunk>();
        var p = new AudioChannelProcessor(AudioChannel.Interviewer, 16000, pool, null, chunks.Add);
        var block = Signal.Encode(Signal.Sine(48000, 0.01, 440, 0.5f), Float48Stereo);
        p.Process(block, Float48Stereo, TimeSpan.FromMilliseconds(10));
        p.Process(block, Float48Stereo, TimeSpan.FromMilliseconds(1020)); // 1 s with no callbacks (silent loopback)

        Assert.Equal(1, p.GapsFilled);
        Assert.InRange(p.SynthesizedSilenceSeconds, 0.99, 1.01);
        Assert.Contains(chunks, c => c.IsSynthesizedSilence);
        Assert.InRange(chunks.Sum(c => c.Duration.TotalSeconds), 0.99, 1.03);
        chunks.ForEach(c => c.Dispose());
        Assert.Equal(0, pool.Outstanding);
    }

    [Fact]
    public void Idle_fill_extends_stream_to_now()
    {
        var chunks = new List<AudioChunk>();
        var p = new AudioChannelProcessor(AudioChannel.Interviewer, 24000, new AudioBufferPool(), null, chunks.Add);
        p.FillSilenceUntil(TimeSpan.FromSeconds(1)); // nothing before the first block
        Assert.Empty(chunks);
        p.Process(Signal.Encode(Signal.Sine(48000, 0.01, 440, 0.5f), Float48Stereo), Float48Stereo, TimeSpan.FromMilliseconds(10));
        p.FillSilenceUntil(TimeSpan.FromMilliseconds(100)); // within tolerance: no fill
        Assert.Equal(0, p.SynthesizedSilenceSeconds);
        p.FillSilenceUntil(TimeSpan.FromSeconds(2));
        Assert.InRange(p.StreamPosition!.Value.TotalSeconds, 1.9, 2.0);
    }

    [Fact]
    public void Device_silent_flag_zeroes_audio()
    {
        var chunks = new List<AudioChunk>();
        var p = new AudioChannelProcessor(AudioChannel.Candidate, 48000, new AudioBufferPool(), null, chunks.Add);
        p.Process(Signal.Encode(Signal.Sine(48000, 0.02, 440, 0.5f), Float48Stereo), Float48Stereo, TimeSpan.FromMilliseconds(20), deviceReportedSilent: true);
        Assert.All(Signal.Decode(chunks), s => Assert.Equal(0f, s));
    }

    [Fact]
    public void Format_change_mid_stream_keeps_timeline()
    {
        var chunks = new List<AudioChunk>();
        var p = new AudioChannelProcessor(AudioChannel.Candidate, 16000, new AudioBufferPool(), null, chunks.Add);
        var pcm441 = new NativeAudioFormat(44100, 1, 16, SampleEncoding.Pcm);
        p.Process(Signal.Encode(Signal.Sine(48000, 0.5, 440, 0.5f), Float48Stereo), Float48Stereo, TimeSpan.FromMilliseconds(500));
        p.Process(Signal.Encode(Signal.Sine(44100, 0.5, 440, 0.5f), pcm441), pcm441, TimeSpan.FromMilliseconds(1000));
        Assert.Equal(1, p.FormatChanges);
        Assert.Equal(pcm441, p.Format);
        // The old resampler's ~1 ms filter tail is discarded at a format change.
        Assert.InRange(chunks[^1].Timestamp.TotalSeconds, 0.49, 1.0);
        for (var i = 1; i < chunks.Count; i++) Assert.True(chunks[i].Timestamp >= chunks[i - 1].Timestamp);
    }

    [Fact]
    public void Vad_runs_on_the_channel_and_reports_state()
    {
        var p = new AudioChannelProcessor(AudioChannel.Candidate, 16000, new AudioBufferPool(),
            new EnergyVoiceActivityDetector(new VadOptions { SpeechEndSilenceMs = 300 }), c => c.Dispose());
        var speech = Signal.Encode(Signal.Sine(48000, 0.02, 300, 0.3f), Float48Stereo);
        var t = TimeSpan.Zero;
        for (var i = 0; i < 25; i++) { t += TimeSpan.FromMilliseconds(20); p.Process(speech, Float48Stereo, t); }
        Assert.True(p.VoiceActive);
        Assert.InRange(p.LastLevel.RmsDbfs, -14, -13); // 0.3 amplitude sine → 0.212 RMS → -13.5 dBFS
    }
}

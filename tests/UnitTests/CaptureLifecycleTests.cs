using System.Runtime.CompilerServices;
using InterviewAssistant.AI;
using InterviewAssistant.Audio;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Language;
using Microsoft.Extensions.Logging.Abstractions;

namespace UnitTests;

public class CaptureAudioStreamSourceTests
{
    private static readonly NativeAudioFormat Float48 = new(48000, 2, 32, SampleEncoding.IeeeFloat);
    private static readonly byte[] Tone10Ms = Signal.Encode(Signal.Sine(48000, 0.01, 440, 0.5f), Float48);
    private static readonly byte[] Quiet10Ms = Signal.Encode(Signal.Sine(48000, 0.01, 440, 0.01f), Float48);

    private static (CaptureAudioStreamSource Source, FakeCaptureDeviceFactory Factory, AudioBufferPool Pool) Create(FakeCaptureDeviceFactory? factory = null)
    {
        var pool = new AudioBufferPool();
        factory ??= new FakeCaptureDeviceFactory();
        var settings = new InMemorySettingsService(new AppSettings { Audio = new AudioSettings { CaptureMode = AudioCaptureMode.WindowsDevices } });
        return (new CaptureAudioStreamSource(factory, settings, pool, retryDelay: TimeSpan.FromMilliseconds(50)), factory, pool);
    }

    private static AudioStreamRequest Req(AudioChannel ch, int rate = 24000) => new(ch, rate, new SessionClock(TimeProvider.System));

    /// <summary>Consumes chunks in the background, disposing each, until cancelled.</summary>
    private static Task<List<(AudioChannel Channel, double Rms, bool Synth, int Rate)>> ConsumeAsync(IAsyncEnumerable<AudioChunk> stream, CancellationToken ct) =>
        Task.Run(async () =>
        {
            var seen = new List<(AudioChannel, double, bool, int)>();
            await foreach (var c in stream.WithCancellation(CancellationToken.None))
            {
                var f = new float[c.SampleCount];
                PcmConverter.Pcm16ToFloat(c.Pcm.Span, f);
                lock (seen) seen.Add((c.Channel, Signal.Rms(f), c.IsSynthesizedSilence, c.SampleRate));
                c.Dispose();
                if (ct.IsCancellationRequested) break;
            }
            return seen;
        });

    [Fact(Timeout = 30000)]
    public async Task Channels_are_captured_and_labelled_independently()
    {
        var (source, factory, pool) = Create();
        using var cts = new CancellationTokenSource();
        var interviewer = ConsumeAsync(source.ReadAsync(Req(AudioChannel.Interviewer), cts.Token), CancellationToken.None);
        var candidate = ConsumeAsync(source.ReadAsync(Req(AudioChannel.Candidate, 16000), cts.Token), CancellationToken.None);
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => factory.Opened.Count == 2 && factory.Opened.All(d => d.Started)));

        for (var i = 0; i < 30; i++)
        {
            factory.Latest(AudioChannel.Interviewer).Push(Tone10Ms);
            factory.Latest(AudioChannel.Candidate).Push(Quiet10Ms);
        }
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => source.GetStatus(AudioChannel.Interviewer).CapturedSeconds >= 0.29
                                                                && source.GetStatus(AudioChannel.Candidate).CapturedSeconds >= 0.29));
        var status = source.GetStatus(AudioChannel.Interviewer);
        Assert.Equal(AudioCaptureState.Capturing, status.State);
        Assert.Equal("48000 Hz, 2 ch, 32-bit float", status.NativeFormat);
        Assert.StartsWith("24000 Hz", status.OutputFormat);
        await cts.CancelAsync();

        var i1 = await interviewer;
        var c1 = await candidate;
        Assert.All(i1, x => { Assert.Equal(AudioChannel.Interviewer, x.Channel); Assert.Equal(24000, x.Rate); });
        Assert.All(c1, x => { Assert.Equal(AudioChannel.Candidate, x.Channel); Assert.Equal(16000, x.Rate); });
        Assert.True(i1.Where(x => !x.Synth).Max(x => x.Rms) > 0.2);   // loud interviewer
        Assert.True(c1.Where(x => !x.Synth).Max(x => x.Rms) < 0.02);  // quiet candidate: never mixed
        Assert.All(factory.Opened, d => { Assert.True(d.StoppedCalled); Assert.True(d.Disposed); });
        Assert.False(source.IsCapturing(AudioChannel.Interviewer));
        Assert.Equal(AudioCaptureState.Stopped, source.GetStatus(AudioChannel.Interviewer).State);
        Assert.Equal(0, pool.Outstanding);
    }

    [Fact(Timeout = 30000)]
    public async Task Same_channel_cannot_be_captured_twice()
    {
        var (source, factory, _) = Create();
        using var cts = new CancellationTokenSource();
        var first = ConsumeAsync(source.ReadAsync(Req(AudioChannel.Candidate), cts.Token), CancellationToken.None);
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => source.IsCapturing(AudioChannel.Candidate)));
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in source.ReadAsync(Req(AudioChannel.Candidate), cts.Token)) { }
        });
        await cts.CancelAsync();
        await first;
    }

    [Fact(Timeout = 30000)]
    public async Task Disconnected_device_is_reported_and_capture_recovers()
    {
        var (source, factory, pool) = Create();
        using var cts = new CancellationTokenSource();
        var consumer = ConsumeAsync(source.ReadAsync(Req(AudioChannel.Candidate), cts.Token), CancellationToken.None);
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => factory.Opened.Count == 1 && factory.Opened.Single().Started));

        factory.Opened.Single().Disconnect();
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => factory.OpenCount(AudioChannel.Candidate) == 2 && factory.Latest(AudioChannel.Candidate).Started));
        var first = factory.Opened.First();
        Assert.True(first.Disposed);
        factory.Latest(AudioChannel.Candidate).Push(Tone10Ms);
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => source.GetStatus(AudioChannel.Candidate).Restarts == 1
                                                                && source.GetStatus(AudioChannel.Candidate).State == AudioCaptureState.Capturing));
        await cts.CancelAsync();
        await consumer;
        Assert.Equal(0, pool.Outstanding);
    }

    [Fact(Timeout = 30000)]
    public async Task Unavailable_device_retries_and_starts_when_it_appears()
    {
        var factory = new FakeCaptureDeviceFactory((ch, n) => n < 3
            ? throw new AudioDeviceUnavailableException("No default microphone is available.")
            : new FakeCaptureDevice($"Fake {ch}", Float48));
        var (source, _, _) = Create(factory);
        using var cts = new CancellationTokenSource();
        var consumer = ConsumeAsync(source.ReadAsync(Req(AudioChannel.Candidate), cts.Token), CancellationToken.None);
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => source.GetStatus(AudioChannel.Candidate).State == AudioCaptureState.Unavailable));
        Assert.Contains("No default microphone", source.GetStatus(AudioChannel.Candidate).LastError);
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => source.GetStatus(AudioChannel.Candidate).State is AudioCaptureState.Capturing or AudioCaptureState.Silent));
        await cts.CancelAsync();
        await consumer;
    }

    [Fact(Timeout = 30000)]
    public async Task Default_device_change_restarts_followed_device()
    {
        var factory = new FakeCaptureDeviceFactory((ch, n) => new FakeCaptureDevice($"Fake {ch} #{n}", Float48, followsDefault: true));
        var (source, _, _) = Create(factory);
        using var cts = new CancellationTokenSource();
        var consumer = ConsumeAsync(source.ReadAsync(Req(AudioChannel.Interviewer), cts.Token), CancellationToken.None);
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => factory.OpenCount(AudioChannel.Interviewer) == 1));
        await Task.Delay(50);
        factory.RaiseDevicesChanged();
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => factory.OpenCount(AudioChannel.Interviewer) == 2));
        Assert.True(factory.Opened.First().Disposed);
        await cts.CancelAsync();
        await consumer;
    }

    [Fact(Timeout = 30000)]
    public async Task Overflow_drops_oldest_counts_drops_and_returns_all_buffers()
    {
        var (source, factory, pool) = Create();
        using var cts = new CancellationTokenSource();
        var reader = source.ReadAsync(Req(AudioChannel.Interviewer), cts.Token).GetAsyncEnumerator();
        var firstMove = reader.MoveNextAsync(); // starts capture; after this nobody consumes
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => factory.Opened.Count == 1 && factory.Opened.Single().Started));
        factory.Opened.Single().Push(Tone10Ms);
        Assert.True(await firstMove.AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        // Push far more than the queues hold, without consuming.
        for (var i = 0; i < 1000; i++) factory.Opened.Single().Push(Tone10Ms);
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => source.GetStatus(AudioChannel.Interviewer).DroppedChunks > 0, 10000));
        var status = source.GetStatus(AudioChannel.Interviewer);
        Assert.True(status.QueueDepth <= CaptureAudioStreamSource.RawQueueCapacity + CaptureAudioStreamSource.OutputQueueCapacity);
        Assert.True(status.QueuedMilliseconds > 0);

        reader.Current?.Dispose();
        await cts.CancelAsync();
        await reader.DisposeAsync();
        Assert.Equal(0, pool.Outstanding);
    }

    [Fact(Timeout = 30000)]
    public async Task Silent_loopback_without_callbacks_still_produces_continuous_audio()
    {
        var (source, factory, _) = Create();
        using var cts = new CancellationTokenSource();
        var consumer = ConsumeAsync(source.ReadAsync(Req(AudioChannel.Interviewer), cts.Token), CancellationToken.None);
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => factory.Opened.Count == 1 && factory.Opened.Single().Started));
        factory.Opened.Single().Push(Tone10Ms); // one callback, then Windows goes quiet
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => source.GetStatus(AudioChannel.Interviewer).SynthesizedSilenceSeconds > 0.4));
        await cts.CancelAsync();
        var seen = await consumer;
        Assert.Contains(seen, s => s.Synth);
    }
}

public class PauseAndGateTests
{
    private static readonly MockLlmOptions FastLlm = new() { ChunkDelay = TimeSpan.Zero, FirstTokenDelay = TimeSpan.Zero };

    private sealed class FixedProviderFactory(ITranscriptionProvider provider) : ITranscriptionProviderFactory
    {
        public bool IsSupported(TranscriptionProviderKind kind) => true;
        public ITranscriptionProvider Create(TranscriptionSettings settings) => provider;
    }

    /// <summary>Consumes audio like a real provider (counts chunks, disposes them) and emits nothing.</summary>
    private sealed class AudioConsumingProvider(bool external, int rate) : ITranscriptionProvider
    {
        public int ChunksReceived;
        public int LastRate;
        public string Name => "Audio consumer";
        public bool SupportsPartialResults => false;
        public bool SupportsVocabularyHints => false;
        public int InputSampleRate => rate;
        public bool SendsAudioExternally => external;

        public async IAsyncEnumerable<TranscriptUpdate> TranscribeAsync(AudioChannel channel, IAsyncEnumerable<AudioChunk> audio, TranscriptionOptions options, [EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var c in audio.WithCancellation(ct))
            {
                Interlocked.Increment(ref ChunksReceived);
                LastRate = c.SampleRate;
                c.Dispose();
            }
            yield break;
        }
    }

    private static InterviewSessionCoordinator Create(IAudioStreamSource audio, ITranscriptionProvider provider) =>
        new(new InMemorySettingsService(), audio, new FixedProviderFactory(provider), new LlmProviderFactory(FastLlm),
            new PinyinService(), new InMemorySessionRepository(), TimeProvider.System, NullLogger<InterviewSessionCoordinator>.Instance);

    [Fact(Timeout = 30000)]
    public async Task External_transcription_requires_explicit_confirmation()
    {
        var audio = new CountingAudioSource();
        var c = Create(audio, new AudioConsumingProvider(external: true, 24000));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            c.StartAsync(new SessionStartOptions("x", SessionKind.Live, true, false, true, ExternalAudioConfirmed: false)));
        Assert.Contains("external", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, audio.Starts); // nothing was captured
        Assert.False(c.IsRunning);

        await c.StartAsync(new SessionStartOptions("x", SessionKind.Live, true, false, true, ExternalAudioConfirmed: true));
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => audio.Active == 2));
        await c.StopAsync();
    }

    [Fact(Timeout = 30000)]
    public async Task Provider_sample_rate_is_requested_from_capture()
    {
        var audio = new CountingAudioSource();
        var provider = new AudioConsumingProvider(false, 24000);
        var c = Create(audio, provider);
        await c.StartAsync(new SessionStartOptions("x", SessionKind.Practice, true, false, true));
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => provider.ChunksReceived > 3));
        await c.StopAsync();
        Assert.Equal(24000, provider.LastRate);
    }

    [Fact(Timeout = 30000)]
    public async Task Pause_stops_capture_devices_and_resume_restarts_them()
    {
        var audio = new CountingAudioSource();
        var provider = new AudioConsumingProvider(false, 16000);
        var c = Create(audio, provider);
        await c.StartAsync(new SessionStartOptions("x", SessionKind.Practice, true, false, true));
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => audio.Active == 2));

        c.SetPaused(true);
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => audio.Active == 0), "capture must stop while paused");
        var received = provider.ChunksReceived;
        await Task.Delay(150);
        Assert.Equal(received, provider.ChunksReceived);

        c.SetPaused(false);
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => audio.Active == 2 && provider.ChunksReceived > received));
        await c.StopAsync();
        Assert.Equal(0, audio.Active);
        Assert.Equal(0, audio.Pool.Outstanding);
    }

    [Fact(Timeout = 30000)]
    public async Task Stop_ends_all_capture_and_no_audio_flows_afterwards()
    {
        var audio = new CountingAudioSource();
        var provider = new AudioConsumingProvider(false, 16000);
        var c = Create(audio, provider);
        await c.StartAsync(new SessionStartOptions("x", SessionKind.Practice, true, false, true));
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => provider.ChunksReceived > 2));
        await c.StopAsync();
        Assert.Equal(0, audio.Active);
        var after = provider.ChunksReceived;
        await Task.Delay(150);
        Assert.Equal(after, provider.ChunksReceived);
        Assert.Equal(0, audio.Pool.Outstanding);
    }

    [Fact(Timeout = 30000)]
    public async Task PauseGate_cancels_token_and_signals_resume()
    {
        var gate = new PauseGate();
        var token = gate.PausedToken;
        Assert.False(token.IsCancellationRequested);
        gate.SetPaused(true);
        Assert.True(token.IsCancellationRequested);
        var wait = gate.WaitResumedAsync(CancellationToken.None);
        Assert.False(wait.IsCompleted);
        gate.SetPaused(false);
        await wait.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.False(gate.PausedToken.IsCancellationRequested);
    }
}

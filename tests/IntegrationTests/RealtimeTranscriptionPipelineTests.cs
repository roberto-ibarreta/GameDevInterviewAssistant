using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using SpeechFormat = System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Threading.Channels;
using InterviewAssistant.AI;
using InterviewAssistant.Audio;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Language;
using InterviewAssistant.Storage;
using InterviewAssistant.Transcription;
using InterviewAssistant.Transcription.OpenAi;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntegrationTests;

/// <summary>Speech fixtures synthesized on the fly with Windows TTS (no recorded audio is shipped).</summary>
internal static class SpeechFixture
{
    public static bool HasVoice(string culture) =>
        new SpeechSynthesizer().GetInstalledVoices().Any(v => v.Enabled && v.VoiceInfo.Culture.Name.StartsWith(culture, StringComparison.OrdinalIgnoreCase));

    /// <summary>24 kHz mono PCM16 of the given phrases separated by silence.</summary>
    public static byte[] Synthesize(string culture, TimeSpan pause, params string[] phrases)
    {
        using var synth = new SpeechSynthesizer();
        var voice = synth.GetInstalledVoices().First(v => v.Enabled && v.VoiceInfo.Culture.Name.StartsWith(culture, StringComparison.OrdinalIgnoreCase));
        synth.SelectVoice(voice.VoiceInfo.Name);
        using var ms = new MemoryStream();
        synth.SetOutputToAudioStream(ms, new SpeechFormat.SpeechAudioFormatInfo(24000, SpeechFormat.AudioBitsPerSample.Sixteen, SpeechFormat.AudioChannel.Mono));
        var prompt = new PromptBuilder();
        prompt.AppendBreak(TimeSpan.FromMilliseconds(500));
        foreach (var p in phrases)
        {
            prompt.AppendText(p);
            prompt.AppendBreak(pause);
        }
        synth.Speak(prompt);
        return ms.ToArray();
    }
}

public class RealtimeTranscriptionPipelineTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gdia-rt-" + Guid.NewGuid().ToString("N"));

    public ValueTask InitializeAsync() { Directory.CreateDirectory(_dir); return ValueTask.CompletedTask; }

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private sealed class Secrets(string? key) : ISecretStore
    {
        public Task SetAsync(string n, string s, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string?> GetAsync(string n, CancellationToken ct = default) => Task.FromResult(key);
        public Task<bool> ExistsAsync(string n, CancellationToken ct = default) => Task.FromResult(key is not null);
        public Task DeleteAsync(string n, CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>Server stand-in: once audio arrives it answers with one scripted utterance per connection.</summary>
    private sealed class ScriptedServer(string transcript) : IRealtimeConnector
    {
        public ConcurrentBag<int> Rates { get; } = [];
        public int Connections;

        public Task<IRealtimeConnection> ConnectAsync(Uri endpoint, string apiKey, CancellationToken ct)
        {
            Interlocked.Increment(ref Connections);
            return Task.FromResult<IRealtimeConnection>(new Conn(this, transcript));
        }

        private sealed class Conn(ScriptedServer server, string transcript) : IRealtimeConnection
        {
            private readonly Channel<string?> _incoming = Channel.CreateUnbounded<string?>();
            private int _appends;

            public Task SendAsync(string json, CancellationToken ct)
            {
                if (json.Contains("\"session.update\""))
                {
                    if (json.Contains("\"rate\":24000")) server.Rates.Add(24000);
                    _incoming.Writer.TryWrite("""{"type":"session.updated"}""");
                }
                else if (json.Contains("input_audio_buffer.append") && Interlocked.Increment(ref _appends) == 3)
                {
                    var id = "item_" + Guid.NewGuid().ToString("N")[..6];
                    _incoming.Writer.TryWrite($$"""{"type":"input_audio_buffer.speech_started","item_id":"{{id}}","audio_start_ms":100}""");
                    _incoming.Writer.TryWrite($$"""{"type":"conversation.item.input_audio_transcription.delta","item_id":"{{id}}","delta":"How would you"}""");
                    _incoming.Writer.TryWrite($$"""{"type":"input_audio_buffer.speech_stopped","item_id":"{{id}}","audio_end_ms":250}""");
                    _incoming.Writer.TryWrite($$"""{"type":"conversation.item.input_audio_transcription.completed","item_id":"{{id}}","transcript":"{{transcript}}"}""");
                }
                return Task.CompletedTask;
            }

            public async Task<string?> ReceiveAsync(CancellationToken ct) => await _incoming.Reader.ReadAsync(ct);
            public Task CloseAsync(CancellationToken ct) => Task.CompletedTask;
            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    /// <summary>Continuous silent audio at the requested rate; records the requested rates.</summary>
    private sealed class SilentSource : IAudioStreamSource
    {
        public ConcurrentBag<(AudioChannel, int)> Requests { get; } = [];
        public AudioBufferPool Pool { get; } = new();

        public async IAsyncEnumerable<AudioChunk> ReadAsync(AudioStreamRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Requests.Add((request.Channel, request.SampleRate));
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(20, ct); } catch (OperationCanceledException) { yield break; }
                var bytes = request.SampleRate / 50 * 2;
                var owner = Pool.Rent(bytes);
                owner.Memory.Span[..bytes].Clear();
                yield return new AudioChunk(request.Channel, request.Clock.Elapsed, owner, bytes, request.SampleRate);
            }
        }
    }

    [Fact(Timeout = 60000)]
    public async Task OpenAi_transcripts_flow_through_session_with_channel_labels_persistence_and_answers()
    {
        var settings = new JsonSettingsService(Path.Combine(_dir, "settings.json"));
        await settings.UpdateAsync(s => s with { Transcription = s.Transcription with { Provider = TranscriptionProviderKind.OpenAIStreaming } });
        var repo = new SqliteSessionRepository(Path.Combine(_dir, "sessions.db"));
        await repo.InitializeAsync();
        var server = new ScriptedServer("How would you implement client-side prediction in Unity?");
        var audio = new SilentSource();
        var coordinator = new InterviewSessionCoordinator(settings, audio,
            new TranscriptionProviderFactory(null, new Secrets("sk-test"), server),
            new LlmProviderFactory(new MockLlmOptions { ChunkDelay = TimeSpan.Zero, FirstTokenDelay = TimeSpan.Zero }),
            new PinyinService(), repo, TimeProvider.System, NullLogger<InterviewSessionCoordinator>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            coordinator.StartAsync(new SessionStartOptions("x", SessionKind.Practice, true, true, false, ExternalAudioConfirmed: false)));

        var session = await coordinator.StartAsync(new SessionStartOptions("Realtime", SessionKind.Practice, true, true, false, ExternalAudioConfirmed: true));
        var events = new List<SessionEvent>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!events.OfType<AnswerFinishedEvent>().Any() || events.OfType<TranscriptEvent>().Count(t => t.Update.IsFinal) < 2)
            events.Add(await session.Events.ReadAsync(cts.Token));
        await coordinator.StopAsync();

        Assert.Equal(2, server.Connections);                  // one independent session per channel
        Assert.Equal([24000, 24000], server.Rates);
        Assert.All(audio.Requests, r => Assert.Equal(24000, r.Item2));
        var finals = events.OfType<TranscriptEvent>().Where(t => t.Update.IsFinal).Select(t => t.Update).ToList();
        Assert.Contains(finals, f => f.Channel == AudioChannel.Interviewer);
        Assert.Contains(finals, f => f.Channel == AudioChannel.Candidate);
        Assert.Contains(events.OfType<TranscriptEvent>(), t => !t.Update.IsFinal); // partial captions
        var q = Assert.Single(events.OfType<QuestionDetectedEvent>());     // only the interviewer's line is a question to answer
        Assert.Equal(QuestionCategory.MultiplayerNetworking, q.Question.Category);
        Assert.Equal(AnswerOutcome.Completed, events.OfType<AnswerFinishedEvent>().Single().Outcome);
        Assert.Equal(2, (await repo.GetSegmentsAsync(session.SessionId)).Count);
        Assert.NotNull(coordinator.Diagnostics.Get(AudioChannel.Interviewer)?.LastFinalLatencyMs);
        Assert.Equal(0, audio.Pool.Outstanding);
    }

    [Fact(Timeout = 30000)]
    public async Task Missing_transcription_key_blocks_start_before_anything_is_recorded()
    {
        var settings = new JsonSettingsService(Path.Combine(_dir, "settings.json"));
        await settings.UpdateAsync(s => s with { Transcription = s.Transcription with { Provider = TranscriptionProviderKind.OpenAIStreaming } });
        var repo = new SqliteSessionRepository(Path.Combine(_dir, "sessions.db"));
        await repo.InitializeAsync();
        var server = new ScriptedServer("unused");
        InterviewSessionCoordinator Create(string? key) => new(settings, new SilentSource(),
            new TranscriptionProviderFactory(null, new Secrets(key), server), new LlmProviderFactory(),
            new PinyinService(), repo, TimeProvider.System, NullLogger<InterviewSessionCoordinator>.Instance);

        var noKey = Create(null);
        var reason = await noKey.CheckReadinessAsync();
        Assert.Contains("No OpenAI API key", reason);
        Assert.Contains("Transcription page", reason);
        var ex = await Assert.ThrowsAsync<SessionNotReadyException>(() =>
            noKey.StartAsync(new SessionStartOptions("x", SessionKind.Practice, true, true, false, ExternalAudioConfirmed: true)));
        Assert.Equal(reason, ex.Message);
        Assert.False(noKey.IsRunning);
        Assert.Empty(await repo.SearchAsync(null));   // no session row was created
        Assert.Equal(0, server.Connections);           // nothing was sent anywhere

        Assert.Null(await Create("sk-test").CheckReadinessAsync());

        await settings.UpdateAsync(s => s with { Transcription = s.Transcription with { OpenAiEndpoint = "https://api.openai.com/v1/realtime" } });
        Assert.Contains("wss://", await Create("sk-test").CheckReadinessAsync());

        await settings.UpdateAsync(s => s with { Transcription = s.Transcription with { Provider = TranscriptionProviderKind.Mock } });
        Assert.Null(await Create(null).CheckReadinessAsync());   // the mock needs no key
    }

    [Fact(Timeout = 30000)]
    public async Task User_fixable_transcription_failure_is_logged_as_one_warning_line()
    {
        var settings = new JsonSettingsService(Path.Combine(_dir, "settings.json"));
        await settings.UpdateAsync(s => s with { Transcription = s.Transcription with { Provider = TranscriptionProviderKind.OpenAIStreaming } });
        var repo = new SqliteSessionRepository(Path.Combine(_dir, "sessions.db"));
        await repo.InitializeAsync();
        var log = new ListLogger<InterviewSessionCoordinator>();
        // Key "exists" at the pre-flight check but is blank when the provider reads it (e.g. deleted meanwhile).
        var coordinator = new InterviewSessionCoordinator(settings, new SilentSource(),
            new TranscriptionProviderFactory(null, new BlankKeySecrets(), new ScriptedServer("unused")), new LlmProviderFactory(),
            new PinyinService(), repo, TimeProvider.System, log);

        var session = await coordinator.StartAsync(new SessionStartOptions("x", SessionKind.Practice, true, true, false, ExternalAudioConfirmed: true));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var failures = 0;
        while (failures < 2)
            if (await session.Events.ReadAsync(cts.Token) is StatusEvent { Healthy: false } s && s.Component.StartsWith("Transcription", StringComparison.Ordinal))
                failures++;
        await coordinator.StopAsync();

        var stopped = log.Entries.Where(e => e.Message.Contains("Transcription stopped on channel", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, stopped.Count);
        Assert.All(stopped, e => Assert.Equal(LogLevel.Warning, e.Level));
        Assert.All(stopped, e => Assert.Null(e.Exception));                       // no stack trace
        Assert.All(stopped, e => Assert.Contains("No OpenAI API key", e.Message));
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Error);
    }

    private sealed class BlankKeySecrets : ISecretStore
    {
        public Task SetAsync(string n, string s, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string?> GetAsync(string n, CancellationToken ct = default) => Task.FromResult<string?>("  ");
        public Task<bool> ExistsAsync(string n, CancellationToken ct = default) => Task.FromResult(true);
        public Task DeleteAsync(string n, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class ListLogger<T> : ILogger<T>
    {
        public sealed record Entry(LogLevel Level, string Message, Exception? Exception);
        private readonly ConcurrentQueue<Entry> _entries = new();
        public IReadOnlyList<Entry> Entries => [.. _entries];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _entries.Enqueue(new Entry(logLevel, formatter(state, exception), exception));
    }

    [Fact(Timeout = 60000)]
    public void Energy_vad_segments_real_synthesized_speech()
    {
        Assert.SkipUnless(SpeechFixture.HasVoice("en"), "No English TTS voice installed.");
        var pcm = SpeechFixture.Synthesize("en", TimeSpan.FromSeconds(1.5),
            "How would you implement client side prediction?", "What is a ScriptableObject in Unity?");
        var transitions = new List<VadTransition>();
        var processor = new AudioChannelProcessor(AudioChannel.Interviewer, 16000, new AudioBufferPool(),
            new EnergyVoiceActivityDetector(new VadOptions { SpeechEndSilenceMs = 800 }), c => c.Dispose());
        var format = new NativeAudioFormat(24000, 1, 16, SampleEncoding.Pcm);
        var t = TimeSpan.Zero;
        for (var i = 0; i + 960 <= pcm.Length; i += 960) // 20 ms blocks
        {
            t += TimeSpan.FromMilliseconds(20);
            processor.Process(pcm.AsSpan(i, 960), format, t);
            if (processor.LastTransition != VadTransition.None) transitions.Add(processor.LastTransition);
        }
        Assert.Equal([VadTransition.SpeechStarted, VadTransition.SpeechEnded, VadTransition.SpeechStarted, VadTransition.SpeechEnded], transitions);
    }

    /// <summary>OPT-IN real cloud test. Requires GDIA_OPENAI_TESTS=1 and OPENAI_API_KEY. Sends synthesized speech to OpenAI.</summary>
    [Fact(Timeout = 120000)]
    public async Task Real_openai_realtime_transcribes_synthesized_english()
    {
        var key = Environment.GetEnvironmentVariable("OPENAI_API_KEY");
        Assert.SkipUnless(Environment.GetEnvironmentVariable("GDIA_OPENAI_TESTS") == "1" && !string.IsNullOrEmpty(key),
            "Set GDIA_OPENAI_TESTS=1 and OPENAI_API_KEY to run the real OpenAI Realtime test (sends audio to OpenAI).");
        Assert.SkipUnless(SpeechFixture.HasVoice("en"), "No English TTS voice installed.");

        var pcm = SpeechFixture.Synthesize("en", TimeSpan.FromSeconds(2), "How would you implement client side prediction in Unity?");
        var settings = new TranscriptionSettings
        {
            Provider = TranscriptionProviderKind.OpenAIStreaming,
            OpenAiModel = Environment.GetEnvironmentVariable("GDIA_OPENAI_MODEL") ?? TranscriptionSettings.DefaultOpenAiModel,
        };
        var provider = new OpenAiRealtimeTranscriptionProvider(settings, new Secrets(key), new ClientWebSocketConnector());
        var pool = new AudioBufferPool();
        var clock = new SessionClock(TimeProvider.System);

        async IAsyncEnumerable<AudioChunk> Stream([EnumeratorCancellation] CancellationToken ct = default)
        {
            var t = TimeSpan.Zero;
            for (var i = 0; !ct.IsCancellationRequested; i += 960)
            {
                var owner = pool.Rent(960);
                if (i + 960 <= pcm.Length) pcm.AsSpan(i, 960).CopyTo(owner.Memory.Span);
                else owner.Memory.Span[..960].Clear(); // trailing silence lets server VAD end the turn
                yield return new AudioChunk(AudioChannel.Interviewer, t, owner, 960, 24000);
                t += TimeSpan.FromMilliseconds(20);
                try { await Task.Delay(20, ct); } catch (OperationCanceledException) { yield break; }
            }
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var statuses = new ConcurrentQueue<TranscriptionStatus>();
        TranscriptUpdate? final = null;
        var options = new TranscriptionOptions(TranscriptionLanguageMode.EnglishOnly, TranscriptionSettings.DefaultVocabulary,
            new CallbackProgress<TranscriptionStatus>(statuses.Enqueue), clock);
        try
        {
            await foreach (var u in provider.TranscribeAsync(AudioChannel.Interviewer, Stream(cts.Token), options, cts.Token))
            {
                if (u.IsFinal) { final = u; await cts.CancelAsync(); }
            }
        }
        catch (OperationCanceledException) { }

        foreach (var s in statuses) Console.WriteLine($"{s.State}: {s.Message} {s.FirstPartialLatencyMs} {s.FinalLatencyMs}");
        Assert.NotNull(final);
        Assert.Contains("prediction", final!.Text, StringComparison.OrdinalIgnoreCase);
    }
}

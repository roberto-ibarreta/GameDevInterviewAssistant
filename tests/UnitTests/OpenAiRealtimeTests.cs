using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Transcription.OpenAi;

namespace UnitTests;

internal sealed class FakeRealtimeConnection : IRealtimeConnection
{
    private readonly Channel<string?> _incoming = Channel.CreateUnbounded<string?>();
    public ConcurrentQueue<string> Sent { get; } = new();
    public bool Closed { get; private set; }
    public Exception? FailSendWith { get; set; }

    public Task SendAsync(string json, CancellationToken ct)
    {
        if (FailSendWith is { } ex) throw ex;
        Sent.Enqueue(json);
        return Task.CompletedTask;
    }

    public async Task<string?> ReceiveAsync(CancellationToken ct) => await _incoming.Reader.ReadAsync(ct);
    public void Server(string json) => _incoming.Writer.TryWrite(json);
    public void ServerClose() => _incoming.Writer.TryWrite(null);
    public Task CloseAsync(CancellationToken ct) { Closed = true; return Task.CompletedTask; }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    public IEnumerable<JsonElement> SentOfType(string type) =>
        Sent.Select(s => JsonDocument.Parse(s).RootElement).Where(e => e.GetProperty("type").GetString() == type);
}

internal sealed class FakeRealtimeConnector(Func<int, FakeRealtimeConnection>? onConnect = null) : IRealtimeConnector
{
    private int _count;
    public int ConnectCount => Volatile.Read(ref _count);
    public ConcurrentQueue<FakeRealtimeConnection> Connections { get; } = new();
    public Func<int, Exception?> FailConnect { get; set; } = _ => null;
    public string? LastKey { get; private set; }

    public Task<IRealtimeConnection> ConnectAsync(Uri endpoint, string apiKey, CancellationToken ct)
    {
        var n = Interlocked.Increment(ref _count);
        LastKey = apiKey;
        if (FailConnect(n) is { } ex) throw ex;
        var c = onConnect?.Invoke(n) ?? new FakeRealtimeConnection();
        Connections.Enqueue(c);
        c.Server("""{"type":"session.created","session":{"object":"realtime.transcription_session"}}""");
        c.Server("""{"type":"session.updated"}""");
        return Task.FromResult<IRealtimeConnection>(c);
    }
}

internal sealed class FakeSecrets(string? key) : ISecretStore
{
    public Task SetAsync(string name, string secret, CancellationToken ct = default) => Task.CompletedTask;
    public Task<string?> GetAsync(string name, CancellationToken ct = default) => Task.FromResult(name == TranscriptionSettings.OpenAiApiKeySecretName ? key : null);
    public Task<bool> ExistsAsync(string name, CancellationToken ct = default) => Task.FromResult(key is not null);
    public Task DeleteAsync(string name, CancellationToken ct = default) => Task.CompletedTask;
}

public class OpenAiProtocolTests
{
    private static JsonElement Session(TranscriptionSettings s, TranscriptionLanguageMode mode, params string[] vocab) =>
        JsonDocument.Parse(OpenAiRealtimeProtocol.SessionUpdate(s, mode, vocab)).RootElement;

    private static JsonElement Input(JsonElement root) => root.GetProperty("session").GetProperty("audio").GetProperty("input");

    [Fact]
    public void Session_update_uses_ga_transcription_shape_and_24k_pcm()
    {
        var root = Session(new TranscriptionSettings(), TranscriptionLanguageMode.AutoEnglishMandarin, "Unity", "ScriptableObject");
        Assert.Equal("session.update", root.GetProperty("type").GetString());
        Assert.Equal("transcription", root.GetProperty("session").GetProperty("type").GetString());
        var input = Input(root);
        Assert.Equal("audio/pcm", input.GetProperty("format").GetProperty("type").GetString());
        Assert.Equal(24000, input.GetProperty("format").GetProperty("rate").GetInt32());
        var tx = input.GetProperty("transcription");
        Assert.Equal("gpt-4o-transcribe", tx.GetProperty("model").GetString());
        Assert.False(tx.TryGetProperty("language", out _)); // automatic EN/ZH detection
        Assert.Contains("ScriptableObject", tx.GetProperty("prompt").GetString());
        var td = input.GetProperty("turn_detection");
        Assert.Equal("server_vad", td.GetProperty("type").GetString());
        Assert.Equal(500, td.GetProperty("silence_duration_ms").GetInt32());
        Assert.False(input.TryGetProperty("noise_reduction", out _));
    }

    [Theory]
    [InlineData(TranscriptionLanguageMode.EnglishOnly, "en")]
    [InlineData(TranscriptionLanguageMode.MandarinOnly, "zh")]
    public void Single_language_modes_set_language(TranscriptionLanguageMode mode, string expected)
    {
        var tx = Input(Session(new TranscriptionSettings(), mode)).GetProperty("transcription");
        Assert.Equal(expected, tx.GetProperty("language").GetString());
    }

    [Fact]
    public void Live_transcribe_model_uses_languages_keywords_and_no_vad()
    {
        var s = new TranscriptionSettings { OpenAiModel = "gpt-live-transcribe" };
        var input = Input(Session(s, TranscriptionLanguageMode.AutoEnglishMandarin, "Unity", "Span<T>", "C#\nRPC"));
        var tx = input.GetProperty("transcription");
        Assert.Equal(["en", "zh"], tx.GetProperty("languages").EnumerateArray().Select(e => e.GetString()));
        Assert.False(tx.TryGetProperty("language", out _));
        Assert.False(tx.TryGetProperty("prompt", out _));
        var keywords = tx.GetProperty("keywords").EnumerateArray().Select(e => e.GetString()!).ToList();
        Assert.Contains("SpanT", keywords);         // angle brackets removed (documented constraint)
        Assert.Contains("C#RPC", keywords);         // no CR/LF inside a keyword
        Assert.Equal(JsonValueKind.Null, input.GetProperty("turn_detection").ValueKind);
    }

    [Fact]
    public void Models_only_receive_supported_vocabulary_parameters()
    {
        var whisper = Input(Session(new TranscriptionSettings { OpenAiModel = "whisper-1" }, TranscriptionLanguageMode.AutoEnglishMandarin, "Unity", "Godot")).GetProperty("transcription");
        Assert.Equal("Unity, Godot", whisper.GetProperty("prompt").GetString());
        var diarize = Input(Session(new TranscriptionSettings { OpenAiModel = "gpt-4o-transcribe-diarize" }, TranscriptionLanguageMode.AutoEnglishMandarin, "Unity")).GetProperty("transcription");
        Assert.False(diarize.TryGetProperty("prompt", out _));
        Assert.False(diarize.TryGetProperty("keywords", out _));
        var rtWhisper = Input(Session(new TranscriptionSettings { OpenAiModel = "gpt-realtime-whisper" }, TranscriptionLanguageMode.AutoEnglishMandarin, "Unity"));
        Assert.False(rtWhisper.GetProperty("transcription").TryGetProperty("prompt", out _));
        Assert.Equal(JsonValueKind.Null, rtWhisper.GetProperty("turn_detection").ValueKind);
    }

    [Fact]
    public void Noise_reduction_is_sent_only_when_enabled()
    {
        var input = Input(Session(new TranscriptionSettings { OpenAiNoiseReduction = RealtimeNoiseReduction.FarField }, TranscriptionLanguageMode.EnglishOnly));
        Assert.Equal("far_field", input.GetProperty("noise_reduction").GetProperty("type").GetString());
    }

    [Fact]
    public void Append_carries_base64_pcm()
    {
        var pcm = new byte[] { 1, 2, 3, 4, 250, 255 };
        var root = JsonDocument.Parse(OpenAiRealtimeProtocol.Append(pcm)).RootElement;
        Assert.Equal("input_audio_buffer.append", root.GetProperty("type").GetString());
        Assert.Equal(pcm, root.GetProperty("audio").GetBytesFromBase64());
    }

    [Fact]
    public void Parses_server_events_and_ignores_malformed_json()
    {
        var d = OpenAiRealtimeProtocol.Parse("""{"type":"conversation.item.input_audio_transcription.delta","item_id":"i1","content_index":0,"delta":"Hel"}""")!;
        Assert.Equal(("i1", "Hel"), (d.ItemId, d.Delta));
        var c = OpenAiRealtimeProtocol.Parse("""{"type":"conversation.item.input_audio_transcription.completed","item_id":"i1","transcript":"Hello 你好","languages":["en","zh"]}""")!;
        Assert.Equal("Hello 你好", c.Transcript);
        Assert.Equal(DetectedLanguage.Mixed, OpenAiRealtimeProtocol.MapLanguage(c.Languages, c.Transcript!));
        var s = OpenAiRealtimeProtocol.Parse("""{"type":"input_audio_buffer.speech_started","item_id":"i2","audio_start_ms":1530}""")!;
        Assert.Equal(1530, s.AudioStartMs);
        var e = OpenAiRealtimeProtocol.Parse("""{"type":"error","error":{"type":"invalid_request_error","code":"invalid_api_key","message":"bad key"}}""")!;
        Assert.True(OpenAiRealtimeProtocol.IsAuthError(e));
        Assert.Null(OpenAiRealtimeProtocol.Parse("{not json"));
        Assert.Null(OpenAiRealtimeProtocol.Parse("""{"no_type":1}"""));
    }

    [Fact]
    public void Unknown_models_fall_back_to_conservative_defaults()
    {
        var info = OpenAiTranscriptionModels.Lookup("some-future-transcribe");
        Assert.Equal(VocabularyField.PromptText, info.Vocabulary);
        Assert.Equal(TurnDetectionPolicy.Server, info.TurnDetection);
        Assert.False(info.Verified);
    }
}

public class OpenAiRealtimeProviderTests
{
    private const string Key = "sk-test-SECRET-123456";
    private static readonly OpenAiRealtimeOptions Fast = new() { BaseBackoff = TimeSpan.FromMilliseconds(10), MaxBackoff = TimeSpan.FromMilliseconds(50), MaxReconnectAttempts = 3 };

    /// <summary>Continuous 24 kHz PCM16 in 20 ms chunks, paced so the provider sees a live stream.</summary>
    private static async IAsyncEnumerable<AudioChunk> Audio(AudioBufferPool pool, ISessionClock clock, Func<int, float>? amplitude = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var t = TimeSpan.Zero;
        for (var i = 0; !ct.IsCancellationRequested; i++)
        {
            var samples = Signal.Sine(24000, 0.02, 300, amplitude?.Invoke(i) ?? 0.1f);
            var owner = pool.Rent(samples.Length * 2);
            PcmConverter.ToPcm16(samples, owner.Memory.Span);
            yield return new AudioChunk(AudioChannel.Interviewer, t, owner, samples.Length * 2, 24000);
            t += TimeSpan.FromMilliseconds(20);
            try { await Task.Delay(5, ct); } catch (OperationCanceledException) { yield break; }
        }
    }

    private sealed record Run(OpenAiRealtimeTranscriptionProvider Provider, FakeRealtimeConnector Connector, ConcurrentQueue<TranscriptUpdate> Updates,
        ConcurrentQueue<TranscriptionStatus> Statuses, Task Completion, CancellationTokenSource Cts, AudioBufferPool Pool);

    private static Run Start(TranscriptionSettings? settings = null, string? key = Key, FakeRealtimeConnector? connector = null,
        Func<int, float>? amplitude = null, OpenAiRealtimeOptions? options = null)
    {
        settings ??= new TranscriptionSettings { Provider = TranscriptionProviderKind.OpenAIStreaming };
        connector ??= new FakeRealtimeConnector();
        var provider = new OpenAiRealtimeTranscriptionProvider(settings, new FakeSecrets(key), connector, options ?? Fast);
        var updates = new ConcurrentQueue<TranscriptUpdate>();
        var statuses = new ConcurrentQueue<TranscriptionStatus>();
        var pool = new AudioBufferPool();
        var clock = new SessionClock(TimeProvider.System);
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var opts = new TranscriptionOptions(TranscriptionLanguageMode.AutoEnglishMandarin, ["Unity"], new CallbackProgress<TranscriptionStatus>(statuses.Enqueue), clock);
        var completion = Task.Run(async () =>
        {
            await foreach (var u in provider.TranscribeAsync(AudioChannel.Interviewer, Audio(pool, clock, amplitude, cts.Token), opts, cts.Token))
                updates.Enqueue(u);
        });
        return new Run(provider, connector, updates, statuses, completion, cts, pool);
    }

    private static async Task<FakeRealtimeConnection> Connected(Run r, int n = 1)
    {
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => r.Connector.Connections.Count >= n));
        return r.Connector.Connections.ElementAt(n - 1);
    }

    [Fact(Timeout = 30000)]
    public async Task Streams_audio_and_turns_deltas_and_completions_into_partials_and_finals()
    {
        var r = Start();
        var c = await Connected(r);
        Assert.Equal(Key, r.Connector.LastKey);
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => c.SentOfType("input_audio_buffer.append").Count() >= 3));
        var session = c.SentOfType("session.update").Single();
        Assert.Equal(24000, session.GetProperty("session").GetProperty("audio").GetProperty("input").GetProperty("format").GetProperty("rate").GetInt32());
        var firstAppend = c.SentOfType("input_audio_buffer.append").First().GetProperty("audio").GetBytesFromBase64();
        Assert.True(firstAppend.Length >= 4800, "appends are batched to >= 100 ms at 24 kHz");

        c.Server("""{"type":"input_audio_buffer.speech_started","item_id":"item_1","audio_start_ms":200}""");
        c.Server("""{"type":"conversation.item.input_audio_transcription.delta","item_id":"item_1","delta":"How do"}""");
        c.Server("""{"type":"conversation.item.input_audio_transcription.delta","item_id":"item_1","delta":" signals work?"}""");
        c.Server("""{"type":"input_audio_buffer.speech_stopped","item_id":"item_1","audio_end_ms":1800}""");
        c.Server("""{"type":"conversation.item.input_audio_transcription.completed","item_id":"item_1","transcript":"How do Godot signals work?"}""");
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => r.Updates.Any(u => u.IsFinal)));
        await r.Cts.CancelAsync();
        await r.Completion;

        var partials = r.Updates.Where(u => !u.IsFinal).ToList();
        Assert.Equal(["How do", "How do signals work?"], partials.Select(p => p.Text));
        var final = r.Updates.Single(u => u.IsFinal);
        Assert.Equal(("item_1", AudioChannel.Interviewer, "How do Godot signals work?"), (final.UtteranceId, final.Channel, final.Text));
        Assert.Equal(200, final.Start.TotalMilliseconds, 1);   // audio_start_ms mapped onto the session clock
        Assert.Equal(1800, final.End.TotalMilliseconds, 1);
        Assert.Contains(r.Statuses, s => s.State == TranscriptionConnectionState.Connected && s.Message.Contains("Connected"));
        Assert.Contains(r.Statuses, s => s.FirstPartialLatencyMs is not null);
        Assert.Contains(r.Statuses, s => s.FinalLatencyMs is not null);
        Assert.True(c.Closed);
        Assert.Equal(0, r.Pool.Outstanding);
    }

    [Fact(Timeout = 30000)]
    public async Task Out_of_order_duplicate_and_late_events_are_handled()
    {
        var r = Start();
        var c = await Connected(r);
        c.Server("""{"type":"input_audio_buffer.speech_started","item_id":"a","audio_start_ms":100}""");
        c.Server("""{"type":"input_audio_buffer.speech_started","item_id":"b","audio_start_ms":3000}""");
        c.Server("""{"type":"conversation.item.input_audio_transcription.completed","item_id":"b","transcript":"第二句话。"}""");
        c.Server("""{"type":"conversation.item.input_audio_transcription.completed","item_id":"a","transcript":"First sentence."}""");
        c.Server("""{"type":"conversation.item.input_audio_transcription.completed","item_id":"a","transcript":"First sentence."}""");
        c.Server("""{"type":"conversation.item.input_audio_transcription.delta","item_id":"a","delta":" late"}""");
        c.Server("""{"type":"conversation.item.input_audio_transcription.failed","item_id":"c","error":{"code":"x","message":"could not decode"}}""");
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => r.Statuses.Any(s => s.Message.Contains("could not decode"))));
        await r.Cts.CancelAsync();
        await r.Completion;

        var finals = r.Updates.Where(u => u.IsFinal).ToList();
        Assert.Equal(["b", "a"], finals.Select(f => f.UtteranceId)); // arrival order, each with its own timestamp
        Assert.Equal(DetectedLanguage.Mandarin, finals[0].Language);
        Assert.True(finals[1].Start < finals[0].Start);
        Assert.DoesNotContain(r.Updates, u => u.Text.Contains("late"));
    }

    [Fact(Timeout = 30000)]
    public async Task Missing_api_key_fails_without_connecting_and_returns_buffers()
    {
        var r = Start(key: null);
        await Assert.ThrowsAsync<TranscriptionFatalException>(() => r.Completion);
        Assert.Equal(0, r.Connector.ConnectCount);
        Assert.Contains(r.Statuses, s => s.State == TranscriptionConnectionState.Failed && s.IsError);
        Assert.Equal(0, r.Pool.Outstanding);
    }

    [Fact(Timeout = 30000)]
    public async Task Rejected_key_is_fatal_and_not_retried()
    {
        var connector = new FakeRealtimeConnector { FailConnect = _ => new RealtimeConnectException("HTTP 401", HttpStatusCode.Unauthorized) };
        var r = Start(connector: connector);
        await Assert.ThrowsAsync<TranscriptionFatalException>(() => r.Completion);
        Assert.Equal(1, connector.ConnectCount);
        Assert.DoesNotContain(r.Statuses, s => s.Message.Contains(Key));
    }

    [Fact(Timeout = 30000)]
    public async Task Auth_error_event_is_fatal()
    {
        var r = Start();
        var c = await Connected(r);
        c.Server("""{"type":"error","error":{"type":"invalid_request_error","code":"invalid_api_key","message":"Incorrect API key"}}""");
        await Assert.ThrowsAsync<TranscriptionFatalException>(() => r.Completion);
        Assert.Equal(1, r.Connector.ConnectCount);
    }

    [Theory(Timeout = 30000)]
    // The message OpenAI actually sent on 2026-12-02 (from the user's log) and the documented quota error code.
    [InlineData("""{"type":"conversation.item.input_audio_transcription.failed","item_id":"u1","error":{"type":"invalid_request_error","message":"You have no credits remaining. Add credits to continue using the API at https://platform.openai.com/settings/organization/billing/."}}""")]
    [InlineData("""{"type":"error","error":{"type":"insufficient_quota","code":"insufficient_quota","message":"You exceeded your current quota, please check your plan and billing details."}}""")]
    public async Task No_credits_is_fatal_with_an_actionable_message(string serverEvent)
    {
        var r = Start();
        var c = await Connected(r);
        c.Server(serverEvent);
        var ex = await Assert.ThrowsAsync<TranscriptionFatalException>(() => r.Completion);
        Assert.Contains("no credits", ex.Message);
        Assert.Equal(1, r.Connector.ConnectCount);   // not retried: every utterance would fail the same way
        Assert.Contains(r.Statuses, s => s.State == TranscriptionConnectionState.Failed && s.IsError && s.Message.Contains("Billing"));
        Assert.Equal(0, r.Pool.Outstanding);
    }

    [Fact]
    public void Ordinary_utterance_failures_are_not_billing_errors()
    {
        var e = OpenAiRealtimeProtocol.Parse("""{"type":"conversation.item.input_audio_transcription.failed","item_id":"c","error":{"code":"x","message":"could not decode"}}""")!;
        Assert.False(OpenAiRealtimeProtocol.IsBillingError(e));
    }

    [Fact(Timeout = 30000)]
    public async Task Server_close_reconnects_and_transcription_continues()
    {
        var r = Start();
        var c1 = await Connected(r);
        c1.ServerClose();
        var c2 = await Connected(r, 2);
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => c2.SentOfType("input_audio_buffer.append").Any()));
        c2.Server("""{"type":"conversation.item.input_audio_transcription.completed","item_id":"x","transcript":"After reconnect."}""");
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => r.Updates.Any(u => u.Text == "After reconnect.")));
        await r.Cts.CancelAsync();
        await r.Completion;
        Assert.Contains(r.Statuses, s => s.State == TranscriptionConnectionState.Reconnecting && s.ReconnectAttempts == 1);
        Assert.Single(c2.SentOfType("session.update"));
        Assert.Equal(0, r.Pool.Outstanding);
    }

    [Fact(Timeout = 30000)]
    public async Task Network_failures_retry_with_backoff_then_give_up()
    {
        var connector = new FakeRealtimeConnector { FailConnect = _ => new RealtimeConnectException("connection refused", null) };
        var r = Start(connector: connector);
        await Assert.ThrowsAsync<IOException>(() => r.Completion);
        Assert.Equal(Fast.MaxReconnectAttempts + 1, connector.ConnectCount);
        Assert.Contains(r.Statuses, s => s.State == TranscriptionConnectionState.Failed);
        Assert.Equal(0, r.Pool.Outstanding);
    }

    [Fact(Timeout = 30000)]
    public async Task Rate_limit_is_reported_and_retried()
    {
        var connector = new FakeRealtimeConnector { FailConnect = n => n == 1 ? new RealtimeConnectException("HTTP 429", HttpStatusCode.TooManyRequests) : null };
        var r = Start(connector: connector);
        await Connected(r);
        await r.Cts.CancelAsync();
        await r.Completion;
        Assert.Equal(2, connector.ConnectCount);
        Assert.Contains(r.Statuses, s => s.Message.Contains("Rate limited"));
    }

    [Fact(Timeout = 30000)]
    public async Task Send_failure_mid_stream_reconnects_and_never_leaks_key()
    {
        var connector = new FakeRealtimeConnector(n => new FakeRealtimeConnection
        {
            FailSendWith = n == 1 ? new IOException($"socket reset while sending with Bearer {Key}") : null,
        });
        var r = Start(connector: connector);
        await Connected(r, 2);
        await r.Cts.CancelAsync();
        await r.Completion;
        Assert.All(r.Statuses, s => Assert.DoesNotContain(Key, s.Message));
        Assert.Contains(r.Statuses, s => s.Message.Contains("[redacted]"));
    }

    [Fact(Timeout = 30000)]
    public async Task Local_commit_models_commit_when_speech_ends()
    {
        // 0.6 s tone (speech) then silence → local VAD speech end → input_audio_buffer.commit
        var settings = new TranscriptionSettings { Provider = TranscriptionProviderKind.OpenAIStreaming, OpenAiModel = "gpt-live-transcribe" };
        var r = Start(settings, amplitude: i => i is >= 10 and < 40 ? 0.3f : 0f);
        var c = await Connected(r);
        Assert.True(await AsyncTestExtensions.WaitUntilAsync(() => c.SentOfType("input_audio_buffer.commit").Any(), 10000));
        await r.Cts.CancelAsync();
        await r.Completion;
        Assert.Single(c.SentOfType("input_audio_buffer.commit"));
    }

    [Fact(Timeout = 30000)]
    public async Task Server_vad_models_never_send_manual_commits()
    {
        var r = Start(amplitude: i => i is >= 10 and < 40 ? 0.3f : 0f);
        var c = await Connected(r);
        await Task.Delay(1500);
        await r.Cts.CancelAsync();
        await r.Completion;
        Assert.Empty(c.SentOfType("input_audio_buffer.commit"));
    }
}

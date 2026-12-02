using System.Buffers;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace InterviewAssistant.Transcription.OpenAi;

/// <summary>Non-retryable failure: missing / rejected credentials or configuration.</summary>
public sealed record OpenAiRealtimeOptions
{
    public int MaxReconnectAttempts { get; init; } = 5;
    public TimeSpan BaseBackoff { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxBackoff { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>Audio is batched into appends of at least this duration.</summary>
    public TimeSpan AppendInterval { get; init; } = TimeSpan.FromMilliseconds(100);
    /// <summary>Audio held while (re)connecting; older chunks are dropped and counted.</summary>
    public TimeSpan MaxQueuedAudio { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>Local-commit models: force a commit after this much continuous speech.</summary>
    public TimeSpan MaxUtterance { get; init; } = TimeSpan.FromSeconds(15);
}

/// <summary>
/// OpenAI Realtime API, transcription-only session over WebSocket (one connection per channel).
/// Streams 24 kHz mono PCM16, turns delta / completed events into partial / final transcript updates
/// on the session clock, survives disconnects with bounded exponential backoff, and never logs or
/// surfaces the API key.
/// </summary>
public sealed class OpenAiRealtimeTranscriptionProvider : ITranscriptionProvider
{
    private readonly TranscriptionSettings _settings;
    private readonly ISecretStore _secrets;
    private readonly IRealtimeConnector _connector;
    private readonly OpenAiRealtimeOptions _options;
    private readonly ILogger _log;
    private readonly OpenAiTranscriptionModelInfo _model;
    private long _droppedChunks;

    public OpenAiRealtimeTranscriptionProvider(TranscriptionSettings settings, ISecretStore secrets, IRealtimeConnector connector,
        OpenAiRealtimeOptions? options = null, ILogger? log = null)
    {
        _settings = settings;
        _secrets = secrets;
        _connector = connector;
        _options = options ?? new();
        _log = log ?? NullLogger.Instance;
        _model = OpenAiTranscriptionModels.Lookup(settings.OpenAiModel);
    }

    public string Name => $"OpenAI Realtime ({_settings.OpenAiModel})";
    public bool SupportsPartialResults => true;
    public bool SupportsVocabularyHints => _model.Vocabulary != VocabularyField.None;
    public int InputSampleRate => OpenAiRealtimeProtocol.SampleRate;
    public bool SendsAudioExternally => true;

    public async Task<string?> CheckReadyAsync(CancellationToken ct)
    {
        if (!await _secrets.ExistsAsync(TranscriptionSettings.OpenAiApiKeySecretName, ct).ConfigureAwait(false))
            return "No OpenAI API key is saved for transcription. Add one on the Transcription page.";
        if (!IsValidEndpoint(_settings.OpenAiEndpoint, out _))
            return "The transcription endpoint must be a wss:// URL. Fix it on the Transcription page.";
        return null;
    }

    private static bool IsValidEndpoint(string value, out Uri endpoint) =>
        Uri.TryCreate(value, UriKind.Absolute, out endpoint!) &&
        (endpoint.Scheme == "wss" || (endpoint.Scheme == "ws" && endpoint.IsLoopback));
    public long DroppedAudioChunks => Interlocked.Read(ref _droppedChunks);

    public async IAsyncEnumerable<TranscriptUpdate> TranscribeAsync(AudioChannel channel, IAsyncEnumerable<AudioChunk> audio,
        TranscriptionOptions options, [EnumeratorCancellation] CancellationToken ct)
    {
        var output = Channel.CreateBounded<TranscriptUpdate>(new BoundedChannelOptions(256) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
        var run = Task.Run(() => RunAsync(channel, audio, options, output.Writer, ct), CancellationToken.None);
        await foreach (var update in output.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
            yield return update;
        await run.ConfigureAwait(false); // surfaces fatal errors to the coordinator
    }

    private enum ConnectionEnd { AudioEnded, ServerClosed }

    private async Task RunAsync(AudioChannel channel, IAsyncEnumerable<AudioChunk> audio, TranscriptionOptions options,
        ChannelWriter<TranscriptUpdate> output, CancellationToken ct)
    {
        var clock = options.Clock ?? new SessionClock(TimeProvider.System);
        void Report(TranscriptionConnectionState state, string message, int attempts = 0, bool error = false, double? firstPartial = null, double? final = null) =>
            options.Status?.Report(new TranscriptionStatus(channel, state, message, attempts, firstPartial, final, error));

        var queueCapacity = Math.Max(16, (int)(_options.MaxQueuedAudio.TotalMilliseconds / 10));
        var audioQueue = Channel.CreateBounded<AudioChunk>(
            new BoundedChannelOptions(queueCapacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true },
            dropped =>
            {
                dropped.Dispose();
                Interlocked.Increment(ref _droppedChunks);
            });
        using var pumpCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pump = Task.Run(async () =>
        {
            try
            {
                await foreach (var chunk in audio.WithCancellation(pumpCts.Token).ConfigureAwait(false))
                    if (!audioQueue.Writer.TryWrite(chunk)) chunk.Dispose();
            }
            catch (OperationCanceledException) { }
            finally { audioQueue.Writer.TryComplete(); }
        }, CancellationToken.None);

        string? apiKey = null;
        try
        {
            apiKey = await _secrets.GetAsync(TranscriptionSettings.OpenAiApiKeySecretName, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(apiKey))
            {
                Report(TranscriptionConnectionState.Failed, "No OpenAI API key is configured (Transcription page).", error: true);
                throw new TranscriptionFatalException("No OpenAI API key is configured for transcription.");
            }
            if (!IsValidEndpoint(_settings.OpenAiEndpoint, out var endpoint))
            {
                Report(TranscriptionConnectionState.Failed, "Endpoint must be a wss:// URL.", error: true);
                throw new TranscriptionFatalException("The transcription endpoint must be a wss:// URL.");
            }

            var attempt = 0;
            while (!ct.IsCancellationRequested)
            {
                Report(attempt == 0 ? TranscriptionConnectionState.Connecting : TranscriptionConnectionState.Reconnecting,
                    attempt == 0 ? $"Connecting to {endpoint.Host}…" : $"Reconnecting (attempt {attempt}/{_options.MaxReconnectAttempts})…", attempt);
                var rateLimited = false;
                IRealtimeConnection? connection = null;
                try
                {
                    connection = await _connector.ConnectAsync(endpoint, apiKey, ct).ConfigureAwait(false);
                    await connection.SendAsync(OpenAiRealtimeProtocol.SessionUpdate(_settings, options.LanguageMode, options.VocabularyHints), ct).ConfigureAwait(false);
                    var healthy = false;
                    var end = await RunConnectionAsync(connection, channel, clock, audioQueue.Reader, output, Report, () =>
                    {
                        if (healthy) return;
                        healthy = true;
                        attempt = 0;
                        Report(TranscriptionConnectionState.Connected, $"Connected ({_settings.OpenAiModel}, 24 kHz PCM)");
                    }, ct).ConfigureAwait(false);
                    if (end == ConnectionEnd.AudioEnded) break;
                    attempt++;
                    Report(TranscriptionConnectionState.Reconnecting, "Server closed the connection.", attempt, error: true);
                }
                catch (RealtimeConnectException ex) when (ex.IsAuthFailure)
                {
                    Report(TranscriptionConnectionState.Failed, "OpenAI rejected the API key (HTTP 401/403). Check the key on the Transcription page.", error: true);
                    throw new TranscriptionFatalException("OpenAI rejected the transcription API key.", ex);
                }
                catch (TranscriptionFatalException) { throw; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    attempt++;
                    rateLimited = ex is RealtimeConnectException { IsRateLimited: true };
                    var message = Sanitize(ex.Message, apiKey);
                    _log.LogWarning("OpenAI transcription ({Channel}) connection error: {Message}", channel, message);
                    Report(TranscriptionConnectionState.Reconnecting, rateLimited ? "Rate limited by OpenAI (HTTP 429)." : message, attempt, error: true);
                }
                finally
                {
                    if (connection is not null)
                    {
                        using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await connection.CloseAsync(closeCts.Token).ConfigureAwait(false);
                        await connection.DisposeAsync().ConfigureAwait(false);
                    }
                }

                if (attempt > _options.MaxReconnectAttempts)
                {
                    Report(TranscriptionConnectionState.Failed, $"Gave up after {_options.MaxReconnectAttempts} reconnection attempts.", attempt, error: true);
                    throw new IOException($"OpenAI transcription unavailable after {_options.MaxReconnectAttempts} reconnection attempts.");
                }
                var delay = TimeSpan.FromTicks(Math.Min(_options.MaxBackoff.Ticks, _options.BaseBackoff.Ticks * (1L << Math.Min(attempt - 1, 10)) * (rateLimited ? 4 : 1)));
                try { await Task.Delay(delay, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
            Report(TranscriptionConnectionState.Closed, "Closed");
        }
        finally
        {
            output.TryComplete();
            await pumpCts.CancelAsync().ConfigureAwait(false);
            await pump.ConfigureAwait(false);
            while (audioQueue.Reader.TryRead(out var leftover)) leftover.Dispose();
        }
    }

    private sealed class ItemState
    {
        public string Text = "";
        public int? StartMs, EndMs;
        public bool Final;
        public bool FirstDeltaReported;
    }

    private async Task<ConnectionEnd> RunConnectionAsync(IRealtimeConnection connection, AudioChannel channel, ISessionClock clock,
        ChannelReader<AudioChunk> audio, ChannelWriter<TranscriptUpdate> output,
        Action<TranscriptionConnectionState, string, int, bool, double?, double?> report, Action onHealthy, CancellationToken ct)
    {
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        TimeSpan? audioBase = null; // session time of the first sample sent on this connection (= audio_ms 0)
        var items = new Dictionary<string, ItemState>();

        TimeSpan Map(int? ms) => ms is { } v ? (audioBase ?? TimeSpan.Zero) + TimeSpan.FromMilliseconds(v) : clock.Elapsed;

        var send = SendLoopAsync(connection, audio, b => audioBase ??= b, connCts.Token);
        var receive = ReceiveLoopAsync();
        var first = await Task.WhenAny(send, receive).ConfigureAwait(false);
        await connCts.CancelAsync().ConfigureAwait(false);
        try { await Task.WhenAll(send, receive).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && first.IsCompletedSuccessfully) { }

        if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        if (first == send) return send.Result ? ConnectionEnd.AudioEnded : ConnectionEnd.ServerClosed;
        return receive.Result;

        async Task<ConnectionEnd> ReceiveLoopAsync()
        {
            while (true)
            {
                var message = await connection.ReceiveAsync(connCts.Token).ConfigureAwait(false);
                if (message is null) return ConnectionEnd.ServerClosed;
                var e = OpenAiRealtimeProtocol.Parse(message);
                if (e is null) continue;
                ItemState Item(string? id)
                {
                    id ??= "";
                    if (!items.TryGetValue(id, out var s)) items[id] = s = new ItemState();
                    return s;
                }

                switch (e.Type)
                {
                    case "session.updated":
                        onHealthy();
                        break;
                    case "input_audio_buffer.speech_started":
                        Item(e.ItemId).StartMs ??= e.AudioStartMs;
                        break;
                    case "input_audio_buffer.speech_stopped":
                        Item(e.ItemId).EndMs = e.AudioEndMs;
                        break;
                    case "input_audio_buffer.committed":
                        Item(e.ItemId);
                        break;
                    case "conversation.item.input_audio_transcription.delta":
                    {
                        var item = Item(e.ItemId);
                        if (item.Final || string.IsNullOrEmpty(e.Delta)) break; // late delta after completion
                        item.Text += e.Delta;
                        var now = clock.Elapsed;
                        if (!item.FirstDeltaReported)
                        {
                            item.FirstDeltaReported = true;
                            if (item.StartMs is not null)
                                report(TranscriptionConnectionState.Connected, "", 0, false, (now - Map(item.StartMs)).TotalMilliseconds, null);
                        }
                        await output.WriteAsync(new TranscriptUpdate(e.ItemId ?? "", channel, item.Text.Trim(), false,
                            Map(item.StartMs), now, OpenAiRealtimeProtocol.MapLanguage(null, item.Text), null, Name), connCts.Token).ConfigureAwait(false);
                        break;
                    }
                    case "conversation.item.input_audio_transcription.completed":
                    {
                        var item = Item(e.ItemId);
                        if (item.Final) break; // duplicate completion
                        item.Final = true;
                        var text = (e.Transcript ?? item.Text).Trim();
                        var now = clock.Elapsed;
                        if (item.EndMs is not null)
                            report(TranscriptionConnectionState.Connected, "", 0, false, null, (now - Map(item.EndMs)).TotalMilliseconds);
                        if (text.Length == 0) break;
                        // Completion order across turns is not guaranteed; each final carries its own item id and timestamps.
                        await output.WriteAsync(new TranscriptUpdate(e.ItemId ?? "", channel, text, true,
                            Map(item.StartMs), item.EndMs is not null ? Map(item.EndMs) : now,
                            OpenAiRealtimeProtocol.MapLanguage(e.Languages, text), null, Name), connCts.Token).ConfigureAwait(false);
                        break;
                    }
                    case "conversation.item.input_audio_transcription.failed":
                        Item(e.ItemId).Final = true;
                        if (OpenAiRealtimeProtocol.IsBillingError(e)) ThrowBilling(e);
                        report(TranscriptionConnectionState.Connected, $"An utterance could not be transcribed: {e.ErrorMessage ?? e.ErrorCode}", 0, true, null, null);
                        break;
                    case "error":
                        if (OpenAiRealtimeProtocol.IsAuthError(e))
                        {
                            report(TranscriptionConnectionState.Failed, $"OpenAI error: {e.ErrorMessage ?? e.ErrorCode}", 0, true, null, null);
                            throw new TranscriptionFatalException($"OpenAI transcription error: {e.ErrorCode ?? e.ErrorType}");
                        }
                        if (OpenAiRealtimeProtocol.IsBillingError(e)) ThrowBilling(e);
                        if (e.ErrorCode is "session_expired") return ConnectionEnd.ServerClosed;
                        report(TranscriptionConnectionState.Connected, $"OpenAI error: {e.ErrorMessage ?? e.ErrorCode ?? e.ErrorType}", 0, true, null, null);
                        break;
                }
            }
        }

        void ThrowBilling(RealtimeServerEvent e)
        {
            report(TranscriptionConnectionState.Failed, OpenAiRealtimeProtocol.BillingErrorMessage, 0, true, null, null);
            throw new TranscriptionFatalException(OpenAiRealtimeProtocol.BillingErrorMessage + $" (OpenAI: {e.ErrorCode ?? e.ErrorMessage})");
        }
    }

    /// <summary>Returns true when the audio source ended normally.</summary>
    private async Task<bool> SendLoopAsync(IRealtimeConnection connection, ChannelReader<AudioChunk> audio, Action<TimeSpan> setBase, CancellationToken ct)
    {
        var batch = new ArrayBufferWriter<byte>(16 * 1024);
        var minBatchBytes = (int)(OpenAiRealtimeProtocol.SampleRate * _options.AppendInterval.TotalSeconds) * 2;
        var localCommit = _model.TurnDetection == TurnDetectionPolicy.LocalCommit;
        var vad = localCommit ? new EnergyVoiceActivityDetector() : null;
        var samples = new float[4800];
        long sentSinceCommit = 0, speechSamplesSinceCommit = 0;
        var maxUtteranceSamples = (long)(OpenAiRealtimeProtocol.SampleRate * _options.MaxUtterance.TotalSeconds);
        var started = false;

        while (await audio.WaitToReadAsync(ct).ConfigureAwait(false))
        {
            var commit = false;
            while (audio.TryRead(out var chunk))
            {
                using (chunk)
                {
                    if (!started)
                    {
                        setBase(chunk.Timestamp);
                        started = true;
                    }
                    batch.Write(chunk.Pcm.Span);
                    sentSinceCommit += chunk.SampleCount;
                    if (vad is not null)
                    {
                        if (samples.Length < chunk.SampleCount) samples = new float[chunk.SampleCount];
                        var n = PcmConverter.Pcm16ToFloat(chunk.Pcm.Span, samples);
                        var r = vad.Process(samples.AsSpan(0, n), chunk.SampleRate);
                        if (r.IsSpeech || r.Transition == VadTransition.SpeechEnded) speechSamplesSinceCommit += n;
                        if (r.Transition == VadTransition.SpeechEnded || (r.IsSpeech && sentSinceCommit >= maxUtteranceSamples)) commit = true;
                    }
                }
            }

            if (batch.WrittenCount >= minBatchBytes || (commit && batch.WrittenCount > 0))
            {
                await connection.SendAsync(OpenAiRealtimeProtocol.Append(batch.WrittenSpan), ct).ConfigureAwait(false);
                batch.Clear();
            }
            if (commit && speechSamplesSinceCommit > 0)
            {
                await connection.SendAsync(OpenAiRealtimeProtocol.Commit, ct).ConfigureAwait(false);
                sentSinceCommit = speechSamplesSinceCommit = 0;
            }
        }

        if (batch.WrittenCount > 0) await connection.SendAsync(OpenAiRealtimeProtocol.Append(batch.WrittenSpan), ct).ConfigureAwait(false);
        if (localCommit && speechSamplesSinceCommit > 0) await connection.SendAsync(OpenAiRealtimeProtocol.Commit, ct).ConfigureAwait(false);
        return true;
    }

    internal static string Sanitize(string message, string? secret) =>
        string.IsNullOrEmpty(secret) ? message : message.Replace(secret, "[redacted]", StringComparison.Ordinal);
}

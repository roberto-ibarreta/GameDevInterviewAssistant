using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace InterviewAssistant.Audio;

/// <summary>
/// Real-device audio source. Each <see cref="ReadAsync"/> owns one channel's capture for as long as
/// it is enumerated: a supervisor opens the device, recovers from disconnection with backoff,
/// restarts when the followed default device changes, and stops the device when enumeration ends.
/// The WASAPI callback only copies into a pooled buffer and does a non-blocking TryWrite.
/// </summary>
public sealed class CaptureAudioStreamSource : IAudioStreamSource, IAudioDiagnostics
{
    private readonly ICaptureDeviceFactory _factory;
    private readonly ISettingsService _settings;
    private readonly IAudioBufferPool _pool;
    private readonly ILogger _log;
    private readonly TimeSpan _retryDelay;
    private readonly ConcurrentDictionary<AudioChannel, ChannelCapture> _active = new();
    private readonly ConcurrentDictionary<AudioChannel, AudioChannelStatus> _last = new();

    public CaptureAudioStreamSource(ICaptureDeviceFactory factory, ISettingsService settings, IAudioBufferPool? pool = null,
        ILogger<CaptureAudioStreamSource>? log = null, TimeSpan? retryDelay = null)
    {
        _factory = factory;
        _settings = settings;
        _pool = pool ?? AudioBufferPool.Shared;
        _log = (ILogger?)log ?? NullLogger.Instance;
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(2);
    }

    /// <summary>Raw blocks queued between the callback and processing (~2 s at 10 ms callbacks).</summary>
    public const int RawQueueCapacity = 200;
    /// <summary>Converted chunks queued for the consumer.</summary>
    public const int OutputQueueCapacity = 100;

    public bool IsCapturing(AudioChannel channel) => _active.ContainsKey(channel);

    public AudioChannelStatus GetStatus(AudioChannel channel) =>
        _active.TryGetValue(channel, out var c) ? c.Snapshot() : _last.GetValueOrDefault(channel) ?? AudioChannelStatus.Idle(channel);

    public async IAsyncEnumerable<AudioChunk> ReadAsync(AudioStreamRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var settings = _settings.Current.Audio;
        var vad = settings.VadEnabled ? new EnergyVoiceActivityDetector(VadOptionsFactory.FromSettings(settings)) : null;
        var capture = new ChannelCapture(this, request, vad);
        if (!_active.TryAdd(request.Channel, capture))
            throw new InvalidOperationException($"The {request.Channel} channel is already being captured.");

        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var run = capture.RunAsync(runCts.Token);
        try
        {
            while (true)
            {
                AudioChunk? next = null;
                var cancelled = false;
                try
                {
                    if (await capture.Output.Reader.WaitToReadAsync(ct).ConfigureAwait(false))
                        capture.Output.Reader.TryRead(out next);
                    else
                        break;
                }
                catch (OperationCanceledException)
                {
                    cancelled = true;
                }
                if (cancelled) break;
                if (next is null) continue;
                capture.OnDequeued(next);
                yield return next;
            }
        }
        finally
        {
            await runCts.CancelAsync().ConfigureAwait(false);
            try { await run.ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException) { }
            catch (Exception ex) { _log.LogWarning(ex, "Capture loop for {Channel} ended with an error", request.Channel); }
            capture.DrainAndDispose();
            _last[request.Channel] = capture.Snapshot() with { State = AudioCaptureState.Stopped };
            _active.TryRemove(request.Channel, out _);
            _log.LogInformation("{Channel} capture stopped", request.Channel);
        }
    }

    private sealed class ChannelCapture
    {
        private readonly CaptureAudioStreamSource _owner;
        private readonly AudioStreamRequest _request;
        private readonly AudioChannelProcessor _processor;
        private readonly Channel<RawAudioBlock> _raw;
        private readonly object _gate = new();
        private ICaptureDevice? _device;
        private volatile AudioCaptureState _state = AudioCaptureState.Starting;
        private string? _lastError;
        private string _source = "";
        private double? _reportedLatency;
        private double? _queueLatencyMs;
        private long _droppedRaw, _droppedChunks, _queuedOutputSamples;
        private int _restarts;
        private TimeSpan _lastSound;
        private AudioLevel _level = AudioLevel.Silence;

        public ChannelCapture(CaptureAudioStreamSource owner, AudioStreamRequest request, IVoiceActivityDetector? vad)
        {
            _owner = owner;
            _request = request;
            _raw = Channel.CreateBounded<RawAudioBlock>(
                new BoundedChannelOptions(RawQueueCapacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
                dropped =>
                {
                    dropped.Dispose();
                    Interlocked.Increment(ref _droppedRaw);
                });
            Output = Channel.CreateBounded<AudioChunk>(
                new BoundedChannelOptions(OutputQueueCapacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true },
                dropped =>
                {
                    Interlocked.Add(ref _queuedOutputSamples, -dropped.SampleCount);
                    dropped.Dispose();
                    Interlocked.Increment(ref _droppedChunks);
                });
            _processor = new AudioChannelProcessor(request.Channel, request.SampleRate, owner._pool, vad, chunk =>
            {
                Interlocked.Add(ref _queuedOutputSamples, chunk.SampleCount);
                if (!Output.Writer.TryWrite(chunk))
                {
                    Interlocked.Add(ref _queuedOutputSamples, -chunk.SampleCount);
                    chunk.Dispose(); // channel completed
                }
            });
        }

        public Channel<AudioChunk> Output { get; }

        public void OnDequeued(AudioChunk chunk) => Interlocked.Add(ref _queuedOutputSamples, -chunk.SampleCount);

        public Task RunAsync(CancellationToken ct) =>
            Task.WhenAll(Task.Run(() => SuperviseAsync(ct), ct), Task.Run(() => ProcessAsync(ct), ct));

        private async Task SuperviseAsync(CancellationToken ct)
        {
            var first = true;
            while (!ct.IsCancellationRequested)
            {
                _state = AudioCaptureState.Starting;
                ICaptureDevice device;
                try
                {
                    device = _owner._factory.Open(_request.Channel, _owner._settings.Current.Audio);
                }
                catch (Exception ex)
                {
                    _state = ex is AudioDeviceUnavailableException ? AudioCaptureState.Unavailable : AudioCaptureState.Error;
                    _lastError = ex.Message;
                    _owner._log.LogWarning("{Channel} audio device unavailable: {Message}", _request.Channel, ex.Message);
                    await WaitForRetryAsync(ct).ConfigureAwait(false);
                    continue;
                }

                var stopped = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
                var restart = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnStopped(Exception? e) => stopped.TrySetResult(e);
                void OnDevicesChanged(object? s, EventArgs e) { if (device.FollowsDefault) restart.TrySetResult(); }

                device.DataAvailable += OnData;
                device.Stopped += OnStopped;
                _owner._factory.DevicesChanged += OnDevicesChanged;
                lock (_gate) _device = device;
                try
                {
                    device.Start();
                    _source = device.Name;
                    _reportedLatency = device.ReportedLatencyMs;
                    _state = AudioCaptureState.Capturing;
                    _lastError = null;
                    if (!first) _restarts++;
                    first = false;
                    _owner._log.LogInformation("{Channel} capture started on '{Device}' ({Format})", _request.Channel, device.Name, device.Format);

                    var cancelled = Task.Delay(Timeout.Infinite, ct);
                    var done = await Task.WhenAny(stopped.Task, restart.Task, cancelled).ConfigureAwait(false);
                    if (done == stopped.Task && stopped.Task.Result is { } error)
                    {
                        _state = AudioCaptureState.Disconnected;
                        _lastError = error.Message;
                        _owner._log.LogWarning("{Channel} capture device stopped: {Message}", _request.Channel, error.Message);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _state = AudioCaptureState.Error;
                    _lastError = ex.Message;
                    _owner._log.LogWarning(ex, "{Channel} capture failed to start", _request.Channel);
                }
                finally
                {
                    _owner._factory.DevicesChanged -= OnDevicesChanged;
                    device.DataAvailable -= OnData;
                    device.Stopped -= OnStopped;
                    lock (_gate) _device = null;
                    try { device.Stop(); } catch (Exception) { }
                    device.Dispose();
                }

                if (ct.IsCancellationRequested) break;
                if (restart.Task.IsCompleted && !stopped.Task.IsCompleted) continue; // default device changed
                await WaitForRetryAsync(ct).ConfigureAwait(false);
            }
        }

        private async Task WaitForRetryAsync(CancellationToken ct)
        {
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnChanged(object? s, EventArgs e) => changed.TrySetResult();
            _owner._factory.DevicesChanged += OnChanged;
            try
            {
                await Task.WhenAny(Task.Delay(_owner._retryDelay, ct), changed.Task).ConfigureAwait(false);
            }
            finally
            {
                _owner._factory.DevicesChanged -= OnChanged;
            }
        }

        /// <summary>Device callback thread: copy into a pooled block and enqueue without blocking.</summary>
        private void OnData(ReadOnlySpan<byte> data, bool silentFlag)
        {
            ICaptureDevice? device;
            lock (_gate) device = _device;
            if (device is null || data.IsEmpty) return;
            var owner = _owner._pool.Rent(data.Length);
            data.CopyTo(owner.Memory.Span);
            var block = new RawAudioBlock(owner, data.Length, device.Format, _request.Clock.Elapsed) { DeviceReportedSilent = silentFlag };
            if (!_raw.Writer.TryWrite(block)) block.Dispose();
        }

        private async Task ProcessAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                var hasData = false;
                using (var tick = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    tick.CancelAfter(100);
                    try
                    {
                        hasData = await _raw.Reader.WaitToReadAsync(tick.Token).ConfigureAwait(false);
                        if (!hasData) return; // completed
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        hasData = false;
                    }
                }

                if (hasData)
                {
                    while (_raw.Reader.TryRead(out var block))
                    {
                        using (block)
                        {
                            _processor.Process(block.Span, block.Format, block.CapturedAt, block.DeviceReportedSilent);
                            _queueLatencyMs = (_request.Clock.Elapsed - block.CapturedAt).TotalMilliseconds;
                        }
                        UpdateLevel();
                    }
                }
                else
                {
                    // No callbacks (silent loopback, or device gone): keep the stream continuous.
                    _processor.FillSilenceUntil(_request.Clock.Elapsed);
                    _level = AudioLevel.Silence;
                }
            }
        }

        private void UpdateLevel()
        {
            _level = _processor.LastLevel;
            if (_level.RmsDbfs > -60) _lastSound = _request.Clock.Elapsed;
        }

        public AudioChannelStatus Snapshot()
        {
            var state = _state;
            if (state == AudioCaptureState.Capturing && _request.Clock.Elapsed - _lastSound > TimeSpan.FromSeconds(3))
                state = AudioCaptureState.Silent;
            var queuedSamples = Math.Max(0, Interlocked.Read(ref _queuedOutputSamples));
            var fmt = _processor.Format;
            return new AudioChannelStatus(
                _request.Channel, state, _source,
                fmt?.ToString(),
                $"{_request.SampleRate} Hz, mono, PCM16{(_processor.ResamplingActive ? " (resampled)" : "")}",
                _processor.CapturedSeconds,
                _processor.SynthesizedSilenceSeconds,
                queuedSamples * 1000.0 / _request.SampleRate,
                _raw.Reader.Count + Output.Reader.Count,
                Interlocked.Read(ref _droppedRaw),
                Interlocked.Read(ref _droppedChunks),
                _processor.GapsFilled + Interlocked.Read(ref _droppedRaw),
                _level.RmsDbfs, _level.PeakDbfs, _processor.ClippedSamples,
                _processor.VoiceActive,
                _reportedLatency,
                _queueLatencyMs,
                _restarts,
                _lastError);
        }

        public void DrainAndDispose()
        {
            _raw.Writer.TryComplete();
            Output.Writer.TryComplete();
            while (_raw.Reader.TryRead(out var b)) b.Dispose();
            while (Output.Reader.TryRead(out var c))
            {
                Interlocked.Add(ref _queuedOutputSamples, -c.SampleCount);
                c.Dispose();
            }
        }
    }
}

using System.Text.Json;
using System.Text.Json.Serialization;
using InterviewAssistant.Core.Settings;
using Microsoft.Extensions.Logging;

namespace InterviewAssistant.Storage;

/// <summary>
/// Persists <see cref="AppSettings"/> as JSON with atomic replace. Corrupt files are backed up and
/// replaced with defaults instead of crashing the app. Never stores secrets.
/// </summary>
public sealed class JsonSettingsService : ISettingsService, IAsyncDisposable
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    private readonly string _path;
    private readonly ILogger<JsonSettingsService>? _log;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private AppSettings _current;
    private readonly TimeSpan _writeDelay;
    private AppSettings? _pending;
    private Timer? _timer;

    /// <param name="writeDelay">
    /// Coalesces rapid updates (slider drags) into one file write after this delay. Updates still apply in
    /// memory and raise <see cref="Changed"/> immediately. Zero = write on every update.
    /// </param>
    public JsonSettingsService(string path, ILogger<JsonSettingsService>? log = null, TimeSpan? writeDelay = null)
    {
        _path = path;
        _log = log;
        _writeDelay = writeDelay ?? TimeSpan.Zero;
        _current = Load();
    }

    /// <summary>Number of times the file was written (diagnostics / tests).</summary>
    public int Writes { get; private set; }

    public AppSettings Current => Volatile.Read(ref _current);

    public event EventHandler<SettingsChangedEventArgs>? Changed;

    public async Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> update, CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        AppSettings previous, next;
        try
        {
            previous = Current;
            next = update(previous).Normalize();
            if (_writeDelay <= TimeSpan.Zero)
            {
                await SaveAsync(next, ct).ConfigureAwait(false);
            }
            else
            {
                _pending = next;
                _timer ??= new Timer(_ => _ = FlushSafeAsync(), null, Timeout.Infinite, Timeout.Infinite);
                _timer.Change(_writeDelay, Timeout.InfiniteTimeSpan);
            }
            Volatile.Write(ref _current, next);
        }
        finally
        {
            _writeLock.Release();
        }
        Changed?.Invoke(this, new SettingsChangedEventArgs(previous, next));
        return next;
    }

    /// <summary>Writes a pending (debounced) update now. Call before exit.</summary>
    public async Task FlushAsync(CancellationToken ct = default)
    {
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_pending is { } p)
            {
                _pending = null;
                await SaveAsync(p, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task FlushSafeAsync()
    {
        try { await FlushAsync().ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _log?.LogError(ex, "Could not write settings"); }
    }

    public async ValueTask DisposeAsync()
    {
        if (_timer is not null) await _timer.DisposeAsync().ConfigureAwait(false);
        await FlushSafeAsync().ConfigureAwait(false);
    }

    private AppSettings Load()
    {
        try
        {
            if (!File.Exists(_path)) return new AppSettings().Normalize();
            var json = File.ReadAllText(_path);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            return (loaded ?? new AppSettings()).Normalize();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or InvalidOperationException)
        {
            _log?.LogError(ex, "Settings file is unreadable; backing it up and using defaults");
            try { File.Copy(_path, _path + $".corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}", overwrite: true); } catch (IOException) { }
            return new AppSettings().Normalize();
        }
    }

    private async Task SaveAsync(AppSettings settings, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        await using (var stream = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, ct).ConfigureAwait(false);
        }
        File.Move(tmp, _path, overwrite: true);
        Writes++;
    }
}

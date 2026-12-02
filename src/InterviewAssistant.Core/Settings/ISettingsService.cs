namespace InterviewAssistant.Core.Settings;

public interface ISettingsService
{
    /// <summary>Current immutable snapshot. Safe to read from any thread.</summary>
    AppSettings Current { get; }

    /// <summary>Applies <paramref name="update"/> to the current snapshot, normalizes, persists and raises <see cref="Changed"/>.</summary>
    Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> update, CancellationToken ct = default);

    /// <summary>Raised after a successful update, possibly on a background thread.</summary>
    event EventHandler<SettingsChangedEventArgs>? Changed;
}

public sealed class SettingsChangedEventArgs(AppSettings previous, AppSettings current) : EventArgs
{
    public AppSettings Previous { get; } = previous;
    public AppSettings Current { get; } = current;
}

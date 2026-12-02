using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.Core.Providers;

public enum ProviderState { Ready, CoolingDown, Disabled, NeedsAttention }

/// <summary>Live counters for one provider profile (Diagnostics / AI Providers page). Never holds secrets or content.</summary>
public sealed record ProviderStats
{
    public required string ProfileId { get; init; }
    public string ProfileName { get; init; } = "";
    public string Model { get; init; } = "";
    public int Requests { get; init; }
    public int Completed { get; init; }
    public int Cancelled { get; init; }
    public int Failed { get; init; }
    /// <summary>Requests that this profile handed to its fallback.</summary>
    public int FallbacksUsed { get; init; }
    public int RateLimitEvents { get; init; }
    public int ConsecutiveFailures { get; init; }
    public DateTimeOffset? CooldownUntil { get; init; }
    public LlmErrorKind? LastErrorKind { get; init; }
    public string? LastError { get; init; }
    public DateTimeOffset? LastRequestUtc { get; init; }
    public double? LastConnectMs { get; init; }
    public double? LastFirstTokenMs { get; init; }
    public double? LastTotalMs { get; init; }
    public long InputTokens { get; init; }
    public long OutputTokens { get; init; }
    public decimal? EstimatedCostUsd { get; init; }
    public int? LastInputTokens { get; init; }
    public bool AuthenticationOk { get; init; }
}

/// <summary>
/// Chooses which provider profiles to try for a task and tracks their health. Default routing is a
/// single provider (the active one) plus its configured fallback, so sessions do not fan out requests.
/// A provider that is rate-limited or keeps failing is put on a temporary cooldown (circuit breaker)
/// so the app neither hammers it nor retries endlessly.
/// </summary>
public sealed class ProviderRouter(TimeProvider time)
{
    public const int FailuresBeforeCooldown = 3;
    public static readonly TimeSpan DefaultRateLimitCooldown = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan BaseFailureCooldown = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaxCooldown = TimeSpan.FromMinutes(5);
    public const int MaxFallbackDepth = 2;

    private readonly object _gate = new();
    private readonly Dictionary<string, ProviderStats> _stats = [];

    public event EventHandler? Changed;

    /// <summary>
    /// Ordered attempts for a task: the task's profile (or the active one), then its fallback chain.
    /// Disabled and cooling-down profiles are skipped. <paramref name="reason"/> explains an empty plan.
    /// </summary>
    public IReadOnlyList<ProviderProfile> Plan(AppSettings settings, LlmTask task, out string? reason)
    {
        reason = null;
        var primaryId = settings.TaskRouting.For(task) ?? settings.ActiveProviderId;
        var primary = settings.Providers.FirstOrDefault(p => p.Id == primaryId);
        if (primary is null)
        {
            reason = "No AI provider is configured.";
            return [];
        }

        var chain = new List<ProviderProfile>();
        var seen = new HashSet<string>();
        var skipped = new List<string>();
        for (var p = primary; p is not null && seen.Add(p.Id) && chain.Count + skipped.Count <= MaxFallbackDepth;
             p = p.FallbackProviderId is { } fb ? settings.Providers.FirstOrDefault(x => x.Id == fb) : null)
        {
            if (!p.Enabled) { skipped.Add($"'{p.Name}' is disabled"); continue; }
            if (IsCoolingDown(p.Id, out var until)) { skipped.Add($"'{p.Name}' is paused until {until.ToLocalTime():HH:mm:ss} after repeated errors or rate limiting"); continue; }
            chain.Add(p);
        }
        if (chain.Count == 0) reason = string.Join("; ", skipped) is { Length: > 0 } s ? char.ToUpperInvariant(s[0]) + s[1..] + "." : "No usable AI provider.";
        return chain;
    }

    public bool IsCoolingDown(string profileId, out DateTimeOffset until)
    {
        lock (_gate)
        {
            until = _stats.TryGetValue(profileId, out var s) && s.CooldownUntil is { } u ? u : default;
            return until > time.GetUtcNow();
        }
    }

    public ProviderState StateOf(ProviderProfile profile)
    {
        if (!profile.Enabled) return ProviderState.Disabled;
        if (IsCoolingDown(profile.Id, out _)) return ProviderState.CoolingDown;
        lock (_gate)
        {
            return _stats.TryGetValue(profile.Id, out var s) && s.LastErrorKind is LlmErrorKind.Authentication or LlmErrorKind.Configuration
                or LlmErrorKind.InsufficientBalance or LlmErrorKind.ModelNotFound && s.ConsecutiveFailures > 0
                ? ProviderState.NeedsAttention : ProviderState.Ready;
        }
    }

    public ProviderStats? Get(string profileId)
    {
        lock (_gate) return _stats.GetValueOrDefault(profileId);
    }

    public IReadOnlyList<ProviderStats> Snapshot()
    {
        lock (_gate) return _stats.Values.ToList();
    }

    /// <summary>Manual reset (e.g. after the user fixed a key): clears the cooldown and failure streak.</summary>
    public void Reset(string profileId) => Update(profileId, null, s => s with { CooldownUntil = null, ConsecutiveFailures = 0, LastError = null, LastErrorKind = null });

    internal void RecordStart(ProviderProfile p) =>
        Update(p.Id, p, s => s with { Requests = s.Requests + 1, LastRequestUtc = time.GetUtcNow() });

    internal void RecordSuccess(ProviderProfile p, double? connectMs, double? firstTokenMs, double totalMs, LlmUsage? usage) =>
        Update(p.Id, p, s => s with
        {
            Completed = s.Completed + 1,
            ConsecutiveFailures = 0,
            CooldownUntil = null,
            AuthenticationOk = true,
            LastConnectMs = connectMs,
            LastFirstTokenMs = firstTokenMs,
            LastTotalMs = totalMs,
            LastInputTokens = usage?.InputTokens ?? s.LastInputTokens,
            InputTokens = s.InputTokens + (usage?.InputTokens ?? 0),
            OutputTokens = s.OutputTokens + (usage?.OutputTokens ?? 0),
            EstimatedCostUsd = usage?.EstimatedCostUsd is { } c ? (s.EstimatedCostUsd ?? 0) + c : s.EstimatedCostUsd,
        });

    internal void RecordCancelled(ProviderProfile p) => Update(p.Id, p, s => s with { Cancelled = s.Cancelled + 1 });

    internal void RecordFailure(ProviderProfile p, LlmErrorKind kind, string message, TimeSpan? retryAfter, bool handedToFallback)
    {
        Update(p.Id, p, s =>
        {
            var failures = s.ConsecutiveFailures + 1;
            DateTimeOffset? cooldown = s.CooldownUntil;
            if (kind == LlmErrorKind.RateLimited)
            {
                cooldown = time.GetUtcNow() + Min(retryAfter ?? DefaultRateLimitCooldown, MaxCooldown);
            }
            else if (kind is LlmErrorKind.ServerError or LlmErrorKind.Network or LlmErrorKind.Timeout or LlmErrorKind.MalformedResponse
                     && failures >= FailuresBeforeCooldown)
            {
                var factor = Math.Pow(2, Math.Min(failures - FailuresBeforeCooldown, 4));
                cooldown = time.GetUtcNow() + Min(TimeSpan.FromTicks((long)(BaseFailureCooldown.Ticks * factor)), MaxCooldown);
            }
            return s with
            {
                Failed = s.Failed + 1,
                FallbacksUsed = s.FallbacksUsed + (handedToFallback ? 1 : 0),
                RateLimitEvents = s.RateLimitEvents + (kind == LlmErrorKind.RateLimited ? 1 : 0),
                ConsecutiveFailures = failures,
                CooldownUntil = cooldown,
                LastErrorKind = kind,
                LastError = message,
                AuthenticationOk = kind != LlmErrorKind.Authentication && s.AuthenticationOk,
            };
        });
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private void Update(string id, ProviderProfile? p, Func<ProviderStats, ProviderStats> change)
    {
        lock (_gate)
        {
            var current = _stats.GetValueOrDefault(id) ?? new ProviderStats { ProfileId = id };
            if (p is not null) current = current with { ProfileName = p.Name, Model = p.Model };
            _stats[id] = change(current);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

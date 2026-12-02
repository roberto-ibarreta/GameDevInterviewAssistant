using System.Diagnostics;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Settings;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace InterviewAssistant.Core.Providers;

public sealed record GenerationRequest(
    LlmTask Task,
    string SystemPrompt,
    IReadOnlyList<LlmMessage> Messages,
    int? MaxOutputTokens = null)
{
    /// <summary>Explicit attempt list (Playground "use this provider"); null = the router's plan.</summary>
    public IReadOnlyList<ProviderProfile>? Attempts { get; init; }
}

/// <summary>Callbacks raised while a generation runs. All are awaited in order on the generating task.</summary>
public abstract record GenerationProgress;
public sealed record GenerationAttemptStarted(ProviderProfile Profile, int Attempt) : GenerationProgress;
public sealed record GenerationResponseStarted(ProviderProfile Profile, double ConnectMs) : GenerationProgress;
public sealed record GenerationTextDelta(ProviderProfile Profile, string Text, double ElapsedMs) : GenerationProgress;
/// <param name="WillFallback">True when another provider will be tried (only possible before any text arrived).</param>
/// <summary>A transient failure before any output; the same provider is retried after <paramref name="Delay"/>.</summary>
public sealed record GenerationRetryScheduled(ProviderProfile Profile, LlmErrorKind Kind, string Message, TimeSpan Delay) : GenerationProgress;
public sealed record GenerationAttemptFailed(ProviderProfile Profile, LlmErrorKind Kind, string Message, bool WillFallback) : GenerationProgress;

public enum GenerationOutcome { Completed, Cancelled, Failed }

public sealed record GenerationResult(
    GenerationOutcome Outcome,
    ProviderProfile? Profile,
    LlmUsage? Usage,
    string? Error,
    LlmErrorKind? ErrorKind,
    int Attempts,
    double? ConnectMs,
    double? FirstTokenMs,
    double TotalMs,
    int OutputChars);

/// <summary>
/// The one generation pipeline used by live sessions, the prompt playground and connection tests:
/// plans providers through <see cref="ProviderRouter"/>, streams with connect / overall timeouts and an
/// output size limit, falls back only before the first output token (never splices two models' text),
/// and records statistics. Provider output is treated as text only; nothing here executes it.
/// </summary>
public sealed class GenerationRunner(ILlmProviderFactory factory, ProviderRouter router, TimeProvider time, ILogger<GenerationRunner>? log = null)
{
    /// <summary>Hard cap on visible characters per response (protects UI and storage from runaway output).</summary>
    public const int MaxResponseChars = 24_000;

    private readonly ILogger _log = log ?? NullLogger<GenerationRunner>.Instance;

    public ProviderRouter Router => router;

    public async Task<GenerationResult> RunAsync(AppSettings settings, GenerationRequest request,
        Func<GenerationProgress, ValueTask> onProgress, CancellationToken ct)
    {
        var start = time.GetTimestamp();
        string? planReason = null;
        var attempts = request.Attempts ?? router.Plan(settings, request.Task, out planReason);
        if (attempts.Count == 0)
            return new GenerationResult(GenerationOutcome.Failed, null, null, planReason ?? "No AI provider is configured.", LlmErrorKind.Configuration, 0, null, null, Elapsed(start), 0);

        string? lastError = null;
        LlmErrorKind? lastKind = null;
        ProviderProfile? lastProfile = null;
        var attemptNo = 0;
        foreach (var profile in attempts)
        {
            attemptNo++;
            lastProfile = profile;
            var isLast = attemptNo == attempts.Count;
            if (!factory.IsSupported(profile.Kind))
            {
                lastKind = LlmErrorKind.Configuration;
                lastError = $"{profile.Kind} provider is not available in this build.";
                await onProgress(new GenerationAttemptFailed(profile, lastKind.Value, lastError, !isLast)).ConfigureAwait(false);
                continue;
            }

            for (var retry = 0; ; retry++)
            {
            var attemptStart = time.GetTimestamp();
            double? connectMs = null, firstTokenMs = null;
            var chars = 0;
            LlmUsage? usage = null;
            router.RecordStart(profile);
            await onProgress(new GenerationAttemptStarted(profile, attemptNo)).ConfigureAwait(false);

            using var overall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            overall.CancelAfter(TimeSpan.FromSeconds(profile.TimeoutSeconds));
            try
            {
                var provider = factory.Create(profile);
                var llmRequest = new LlmRequest(request.SystemPrompt, request.Messages, profile.Model, profile.Temperature,
                    request.MaxOutputTokens ?? profile.MaxOutputTokens, profile.Streaming);

                // Connection timeout: until the provider accepts the request (headers / first event).
                using var connect = CancellationTokenSource.CreateLinkedTokenSource(overall.Token);
                connect.CancelAfter(TimeSpan.FromSeconds(profile.ConnectTimeoutSeconds + 0.0));
                await using var e = provider.StreamAsync(llmRequest, connect.Token).GetAsyncEnumerator(connect.Token);
                while (true)
                {
                    bool moved;
                    try
                    {
                        moved = await e.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (connect.IsCancellationRequested && !overall.IsCancellationRequested && connectMs is null)
                    {
                        throw new LlmProviderException(LlmErrorKind.Timeout, $"{profile.Name}: no response within the {profile.ConnectTimeoutSeconds}s connection timeout.");
                    }
                    if (!moved) break;
                    switch (e.Current)
                    {
                        case LlmResponseStarted:
                            if (connectMs is null)
                            {
                                connectMs = Elapsed(attemptStart);
                                connect.CancelAfter(Timeout.InfiniteTimeSpan); // connected: only the overall timeout applies now
                                await onProgress(new GenerationResponseStarted(profile, connectMs.Value)).ConfigureAwait(false);
                            }
                            break;
                        case LlmTextDelta d when d.Text.Length > 0:
                            if (connectMs is null)
                            {
                                connectMs = Elapsed(attemptStart);
                                connect.CancelAfter(Timeout.InfiniteTimeSpan);
                                await onProgress(new GenerationResponseStarted(profile, connectMs.Value)).ConfigureAwait(false);
                            }
                            firstTokenMs ??= Elapsed(start);
                            var text = d.Text;
                            if (chars + text.Length > MaxResponseChars)
                            {
                                text = text[..Math.Max(0, MaxResponseChars - chars)];
                                if (text.Length > 0) await onProgress(new GenerationTextDelta(profile, text, Elapsed(start))).ConfigureAwait(false);
                                chars = MaxResponseChars;
                                throw new LlmProviderException(LlmErrorKind.ResponseTooLarge,
                                    $"{profile.Name}: response stopped at {MaxResponseChars:N0} characters.");
                            }
                            chars += text.Length;
                            await onProgress(new GenerationTextDelta(profile, text, Elapsed(start))).ConfigureAwait(false);
                            break;
                        case LlmUsage u:
                            usage = u with { EstimatedCostUsd = u.EstimatedCostUsd is { } c && c > 0 ? c : EstimateCost(u, profile) };
                            break;
                    }
                }
                var total = Elapsed(start);
                router.RecordSuccess(profile, connectMs, firstTokenMs, total, usage);
                return new GenerationResult(GenerationOutcome.Completed, profile, usage, null, null, attemptNo, connectMs, firstTokenMs, total, chars);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                router.RecordCancelled(profile);
                return new GenerationResult(GenerationOutcome.Cancelled, profile, usage, "Cancelled", null, attemptNo, connectMs, firstTokenMs, Elapsed(start), chars);
            }
            catch (Exception ex)
            {
                var (kind, message, retryAfter) = Classify(ex, profile);
                lastKind = kind;
                lastError = message;
                // A transient failure before any output is retried once on the same provider (bounded backoff,
                // honouring a short Retry-After). Never after text arrived, never for auth / model / balance errors.
                if (chars == 0 && retry < MaxTransientRetries && RetryDelay(kind, retryAfter, retry) is { } delay)
                {
                    _log.LogInformation("Retrying {Provider} after {Kind} in {Delay} ms", profile.Name, kind, (int)delay.TotalMilliseconds);
                    await onProgress(new GenerationRetryScheduled(profile, kind, message, delay)).ConfigureAwait(false);
                    try { await Task.Delay(delay, time, ct).ConfigureAwait(false); }
                    catch (OperationCanceledException)
                    {
                        router.RecordCancelled(profile);
                        return new GenerationResult(GenerationOutcome.Cancelled, profile, usage, "Cancelled", null, attemptNo, connectMs, firstTokenMs, Elapsed(start), chars);
                    }
                    continue;
                }
                // Never splice output from two models: once text arrived, this attempt is final.
                var willFallback = chars == 0 && !isLast && kind != LlmErrorKind.ResponseTooLarge;
                router.RecordFailure(profile, kind, message, retryAfter, willFallback);
                _log.LogWarning("Generation with {Provider} failed ({Kind}): {Message}", profile.Name, kind, message);
                await onProgress(new GenerationAttemptFailed(profile, kind, message, willFallback)).ConfigureAwait(false);
                if (!willFallback)
                    return new GenerationResult(GenerationOutcome.Failed, profile, usage, message, kind, attemptNo, connectMs, firstTokenMs, Elapsed(start), chars);
                break;
            }
            }
        }

        return new GenerationResult(GenerationOutcome.Failed, lastProfile, null, lastError, lastKind, attemptNo, null, null, Elapsed(start), 0);
    }

    /// <summary>Same-provider retries for transient failures before the first output token.</summary>
    public const int MaxTransientRetries = 1;
    /// <summary>Longest Retry-After the runner waits for instead of failing / falling back.</summary>
    public static readonly TimeSpan MaxRetryWait = TimeSpan.FromSeconds(5);

    /// <summary>Backoff for a retryable failure, or null when the failure must not be retried.</summary>
    internal static TimeSpan? RetryDelay(LlmErrorKind kind, TimeSpan? retryAfter, int retry)
    {
        switch (kind)
        {
            case LlmErrorKind.RateLimited:
                return retryAfter is { } ra && ra <= MaxRetryWait ? ra : null;
            case LlmErrorKind.Network or LlmErrorKind.Timeout or LlmErrorKind.ServerError or LlmErrorKind.MalformedResponse:
                if (retryAfter is { } r && r <= MaxRetryWait) return r;
                var baseMs = 500 * Math.Pow(2, retry);
                return TimeSpan.FromMilliseconds(Math.Min(4000, baseMs + Random.Shared.Next(0, 250)));
            default:
                return null; // authentication, model, balance, bad request, refusal, configuration…: retrying cannot help
        }
    }

    internal static (LlmErrorKind Kind, string Message, TimeSpan? RetryAfter) Classify(Exception ex, ProviderProfile profile) => ex switch
    {
        LlmProviderException p => (p.Kind, p.Message, p.RetryAfter),
        OperationCanceledException => (LlmErrorKind.Timeout, $"{profile.Name} timed out after {profile.TimeoutSeconds}s.", null),
        HttpRequestException h => (LlmErrorKind.Network, $"{profile.Name}: network error — {h.Message}", null),
        _ => (LlmErrorKind.Unknown, ex.Message.StartsWith(profile.Name, StringComparison.Ordinal) ? ex.Message : $"{profile.Name}: {ex.Message}", null),
    };

    /// <summary>Cost estimate from user-entered prices only; null when the provider reports no usage or no prices are set.</summary>
    public static decimal? EstimateCost(LlmUsage usage, ProviderProfile profile)
    {
        if (profile.InputPricePerMTok is null && profile.OutputPricePerMTok is null) return null;
        if (usage.InputTokens is null && usage.OutputTokens is null) return null;
        return (usage.InputTokens ?? 0) * (profile.InputPricePerMTok ?? 0) / 1_000_000m
             + (usage.OutputTokens ?? 0) * (profile.OutputPricePerMTok ?? 0) / 1_000_000m;
    }

    private double Elapsed(long since) => time.GetElapsedTime(since).TotalMilliseconds;
}

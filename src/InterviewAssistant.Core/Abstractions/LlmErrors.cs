namespace InterviewAssistant.Core.Abstractions;

public enum LlmErrorKind
{
    Authentication,
    ModelNotFound,
    RateLimited,
    BadRequest,
    ServerError,
    Network,
    Refusal,
    Configuration,
    Unknown,
    /// <summary>Account has no credit / quota left (DeepSeek HTTP 402, OpenAI "insufficient_quota", Anthropic credit balance).</summary>
    InsufficientBalance,
    /// <summary>Connection or overall request timeout.</summary>
    Timeout,
    /// <summary>The stream could not be parsed (no valid event / chunk).</summary>
    MalformedResponse,
    /// <summary>The response exceeded the application's size limit and was stopped.</summary>
    ResponseTooLarge,
    /// <summary>The integration is not supported (e.g. consumer subscription login).</summary>
    Unsupported,
}

/// <summary>
/// Provider failure with a user-presentable message. Never contains API keys
/// (messages are passed through <see cref="SecretRedactor"/>).
/// </summary>
public sealed class LlmProviderException(LlmErrorKind kind, string message, int? statusCode = null, Exception? inner = null, TimeSpan? retryAfter = null)
    : Exception(message, inner)
{
    public LlmErrorKind Kind { get; } = kind;
    public int? StatusCode { get; } = statusCode;
    /// <summary>Server-requested wait before retrying (Retry-After / rate-limit reset headers), when provided.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public bool IsRetryable => Kind is LlmErrorKind.RateLimited or LlmErrorKind.ServerError or LlmErrorKind.Network or LlmErrorKind.Timeout;

    public static LlmErrorKind KindForStatus(int status) => status switch
    {
        401 or 403 => LlmErrorKind.Authentication,
        402 => LlmErrorKind.InsufficientBalance,
        404 => LlmErrorKind.ModelNotFound,
        408 => LlmErrorKind.Timeout,
        429 => LlmErrorKind.RateLimited,
        >= 500 => LlmErrorKind.ServerError,
        >= 400 => LlmErrorKind.BadRequest,
        _ => LlmErrorKind.Unknown,
    };

    /// <summary>Refines a status-based kind with well-known error codes / messages in the response body.</summary>
    public static LlmErrorKind Refine(LlmErrorKind kind, string? detail)
    {
        if (string.IsNullOrEmpty(detail)) return kind;
        var d = detail.ToLowerInvariant();
        if (d.Contains("insufficient_quota") || d.Contains("insufficient balance") || d.Contains("credit balance is too low")
            || d.Contains("exceeded your current quota") || d.Contains("billing"))
            return LlmErrorKind.InsufficientBalance;
        if (kind == LlmErrorKind.BadRequest && (d.Contains("model_not_found") || (d.Contains("model") && (d.Contains("does not exist") || d.Contains("not found") || d.Contains("not supported")))))
            return LlmErrorKind.ModelNotFound;
        return kind;
    }

    public static string Describe(LlmErrorKind kind) => kind switch
    {
        LlmErrorKind.Authentication => "API key rejected",
        LlmErrorKind.ModelNotFound => "model not found (check the model identifier)",
        LlmErrorKind.RateLimited => "rate limited",
        LlmErrorKind.ServerError => "provider server error",
        LlmErrorKind.Network => "network error",
        LlmErrorKind.Refusal => "the model declined to answer",
        LlmErrorKind.Configuration => "configuration problem",
        LlmErrorKind.BadRequest => "request rejected",
        LlmErrorKind.InsufficientBalance => "insufficient account balance or quota",
        LlmErrorKind.Timeout => "timed out",
        LlmErrorKind.MalformedResponse => "malformed streaming response",
        LlmErrorKind.ResponseTooLarge => "response too large",
        LlmErrorKind.Unsupported => "integration not supported",
        _ => "error",
    };

    /// <summary>What the user can do about it (Diagnostics / provider page).</summary>
    public static string Advice(LlmErrorKind kind) => kind switch
    {
        LlmErrorKind.Authentication => "Check the API key on the AI Providers page; it may be revoked, mistyped or for another provider.",
        LlmErrorKind.ModelNotFound => "Use Refresh models on the AI Providers page and pick a model your account can access.",
        LlmErrorKind.RateLimited => "The provider is throttling requests. The app pauses this provider briefly and uses the fallback if one is set.",
        LlmErrorKind.ServerError => "The provider is having problems. Try again shortly or configure a fallback provider.",
        LlmErrorKind.Network => "Check the internet connection, proxy or firewall, and the endpoint URL.",
        LlmErrorKind.Refusal => "Rephrase the question; the model declined this request.",
        LlmErrorKind.Configuration => "Complete the provider settings (endpoint, model, API key) on the AI Providers page.",
        LlmErrorKind.BadRequest => "The provider rejected a parameter. Check the model and options such as temperature.",
        LlmErrorKind.InsufficientBalance => "Add credit or raise the quota in the provider's billing console.",
        LlmErrorKind.Timeout => "Increase the timeout on the AI Providers page, choose a faster model, or lower the effort.",
        LlmErrorKind.MalformedResponse => "The endpoint did not return the expected streaming format. Check the provider type and endpoint, or disable streaming.",
        LlmErrorKind.ResponseTooLarge => "Lower Max output tokens; the answer was stopped at the application's size limit.",
        LlmErrorKind.Unsupported => "This integration cannot be used legitimately from this app. Use an API key instead.",
        _ => "See the log for details.",
    };

    /// <summary>Parses Retry-After (seconds or HTTP date) and OpenAI-style reset durations ("1s", "6m0s", "250ms").</summary>
    public static TimeSpan? ParseRetryAfter(string? retryAfter, string? resetDuration = null, DateTimeOffset? now = null)
    {
        if (!string.IsNullOrWhiteSpace(retryAfter))
        {
            var v = retryAfter.Trim();
            if (double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var secs) && secs >= 0)
                return Cap(TimeSpan.FromSeconds(secs));
            if (DateTimeOffset.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var date))
            {
                var wait = date - (now ?? DateTimeOffset.UtcNow);
                return wait > TimeSpan.Zero ? Cap(wait) : TimeSpan.Zero;
            }
        }
        if (!string.IsNullOrWhiteSpace(resetDuration) && TryParseGoDuration(resetDuration.Trim(), out var d)) return Cap(d);
        return null;
    }

    private static TimeSpan Cap(TimeSpan t) => t > TimeSpan.FromMinutes(10) ? TimeSpan.FromMinutes(10) : t;

    private static bool TryParseGoDuration(string s, out TimeSpan result)
    {
        result = TimeSpan.Zero;
        var m = System.Text.RegularExpressions.Regex.Matches(s, @"(\d+(?:\.\d+)?)(ms|h|m|s)");
        if (m.Count == 0 || string.Concat(m.Select(x => x.Value)) != s) return false;
        foreach (System.Text.RegularExpressions.Match x in m)
        {
            var n = double.Parse(x.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            result += x.Groups[2].Value switch
            {
                "ms" => TimeSpan.FromMilliseconds(n),
                "h" => TimeSpan.FromHours(n),
                "m" => TimeSpan.FromMinutes(n),
                _ => TimeSpan.FromSeconds(n),
            };
        }
        return true;
    }
}

public static class SecretRedactor
{
    public static string Redact(string? message, string? secret)
    {
        message ??= "";
        if (!string.IsNullOrEmpty(secret) && secret.Length >= 6)
            message = message.Replace(secret, "[redacted]", StringComparison.Ordinal);
        return message.Length > 400 ? message[..400] + "…" : message;
    }
}

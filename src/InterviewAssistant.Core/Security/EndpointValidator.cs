using System.Net;

namespace InterviewAssistant.Core.Security;

public sealed record EndpointValidationResult(bool IsValid, string? Error, Uri? Uri)
{
    public static EndpointValidationResult Fail(string error) => new(false, error, null);
}

/// <summary>
/// Validates AI provider endpoints: absolute http(s) URIs only, https required unless the host is
/// loopback (Ollama / local servers), no embedded credentials, no query secrets.
/// </summary>
public static class EndpointValidator
{
    public static EndpointValidationResult Validate(string? endpoint, bool allowEmpty = false)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
            return allowEmpty ? new(true, null, null) : EndpointValidationResult.Fail("Endpoint URL is required.");

        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri))
            return EndpointValidationResult.Fail("Endpoint must be an absolute URL.");

        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            return EndpointValidationResult.Fail("Only http and https endpoints are supported.");

        if (!string.IsNullOrEmpty(uri.UserInfo))
            return EndpointValidationResult.Fail("Do not put credentials in the URL; use the API key field.");

        if (!string.IsNullOrEmpty(uri.Query) && uri.Query.Contains("key", StringComparison.OrdinalIgnoreCase))
            return EndpointValidationResult.Fail("Do not put API keys in the URL query; use the API key field.");

        if (uri.Scheme == Uri.UriSchemeHttp && !IsLoopback(uri))
            return EndpointValidationResult.Fail("Remote endpoints must use https. Plain http is allowed only for localhost.");

        return new(true, null, uri);
    }

    public static bool IsLoopback(Uri uri)
    {
        if (uri.IsLoopback) return true;
        return IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip) && IPAddress.IsLoopback(ip);
    }
}

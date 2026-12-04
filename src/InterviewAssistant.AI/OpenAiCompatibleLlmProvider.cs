using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Security;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.AI;

/// <summary>Minimal Server-Sent Events reader: yields the payload of each <c>data:</c> event.</summary>
public static class SseReader
{
    public static async IAsyncEnumerable<string> ReadDataAsync(Stream stream, [EnumeratorCancellation] CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var data = new StringBuilder();
        while (true)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null)
            {
                if (data.Length > 0) yield return data.ToString();
                yield break;
            }
            if (line.Length == 0)
            {
                // Blank line terminates an event.
                if (data.Length > 0)
                {
                    yield return data.ToString();
                    data.Clear();
                }
                continue;
            }
            if (line.StartsWith(':')) continue; // comment / keep-alive
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0) data.Append('\n');
                data.Append(line.AsSpan(5).TrimStart(' '));
            }
            // event:, id:, retry: are not needed for chat completions.
        }
    }
}

/// <summary>
/// Chat Completions over HTTP for OpenAI, DeepSeek, Ollama (/v1) and custom OpenAI-compatible
/// servers. Streams <c>choices[0].delta.content</c>; reasoning fields (e.g. DeepSeek
/// <c>reasoning_content</c>) are deliberately ignored so no chain-of-thought is shown.
/// </summary>
public sealed class OpenAiCompatibleLlmProvider : ILlmProvider
{
    private readonly ProviderProfile _profile;
    private readonly ISecretStore _secrets;
    private readonly HttpClient _http;

    public OpenAiCompatibleLlmProvider(ProviderProfile profile, ISecretStore secrets, HttpClient? http = null)
    {
        _profile = profile;
        _secrets = secrets;
        _http = http ?? HttpClientPool.Get(profile.ConnectTimeoutSeconds);
    }

    public string Name => _profile.Name;
    public LlmProviderKind Kind => _profile.Kind;

    /// <summary>Base URL ending in the API version segment; Ollama's documented OpenAI path is /v1.</summary>
    internal static string BaseUrl(ProviderProfile p)
    {
        var b = (string.IsNullOrWhiteSpace(p.Endpoint) ? DefaultEndpoint(p.Kind) : p.Endpoint).TrimEnd('/');
        if (p.Kind == LlmProviderKind.Ollama && !b.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) b += "/v1";
        return b;
    }

    public static string DefaultEndpoint(LlmProviderKind kind) => kind switch
    {
        LlmProviderKind.OpenAI => "https://api.openai.com/v1",
        LlmProviderKind.DeepSeek => "https://api.deepseek.com",
        LlmProviderKind.Ollama => "http://localhost:11434",
        _ => "",
    };

    private async Task<string?> GetKeyAsync(CancellationToken ct)
    {
        if (_profile.AuthMethod == ProviderAuthMethod.None) return null;
        var key = await _secrets.GetAsync(ProviderProfile.ApiKeySecretName(_profile.Id), ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(key))
            throw new LlmProviderException(LlmErrorKind.Configuration, $"No API key stored for '{_profile.Name}'.");
        return key;
    }

    private HttpRequestMessage NewRequest(HttpMethod method, string path, string? key, bool stream)
    {
        var url = BaseUrl(_profile) + path;
        var validation = EndpointValidator.Validate(url);
        if (!validation.IsValid) throw new LlmProviderException(LlmErrorKind.Configuration, validation.Error!);
        var req = new HttpRequestMessage(method, validation.Uri);
        if (key is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(stream ? "text/event-stream" : "application/json"));
        return req;
    }

    internal static string BuildBody(LlmRequest request, ProviderProfile profile)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("model", request.Model);
            w.WriteStartArray("messages");
            w.WriteStartObject();
            w.WriteString("role", "system");
            w.WriteString("content", request.SystemPrompt);
            w.WriteEndObject();
            foreach (var m in request.Messages)
            {
                w.WriteStartObject();
                w.WriteString("role", m.Role == LlmRole.User ? "user" : "assistant");
                if (m.Images.Count == 0)
                {
                    w.WriteString("content", m.Content);
                }
                else
                {
                    if (!profile.CanSendImages)
                        throw new LlmProviderException(LlmErrorKind.Configuration,
                            $"'{profile.Name}' is not set to accept images. Turn on \"Model accepts images\" on the AI Providers page if {profile.Model} supports vision, or use Claude.");
                    // Documented OpenAI chat format (also accepted by Ollama's OpenAI endpoint): image parts, then the text.
                    w.WriteStartArray("content");
                    foreach (var image in m.Images)
                    {
                        w.WriteStartObject();
                        w.WriteString("type", "image_url");
                        w.WriteStartObject("image_url");
                        w.WriteString("url", $"data:{image.MediaType};base64,{Convert.ToBase64String(image.Data)}");
                        w.WriteEndObject();
                        w.WriteEndObject();
                    }
                    w.WriteStartObject();
                    w.WriteString("type", "text");
                    w.WriteString("text", m.Content);
                    w.WriteEndObject();
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteBoolean("stream", request.Stream);
            // OpenAI and Ollama document stream_options.include_usage; DeepSeek / custom servers may not.
            if (request.Stream && profile.Kind is LlmProviderKind.OpenAI or LlmProviderKind.Ollama)
            {
                w.WriteStartObject("stream_options");
                w.WriteBoolean("include_usage", true);
                w.WriteEndObject();
            }
            // OpenAI deprecated max_tokens in favour of max_completion_tokens (required by reasoning models).
            w.WriteNumber(profile.Kind == LlmProviderKind.OpenAI ? "max_completion_tokens" : "max_tokens", request.MaxOutputTokens);
            if (profile.SendTemperature) w.WriteNumber("temperature", Math.Round(request.Temperature, 2));
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public async IAsyncEnumerable<LlmStreamItem> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var key = await GetKeyAsync(ct).ConfigureAwait(false);
        using var http = NewRequest(HttpMethod.Post, "/chat/completions", key, request.Stream);
        http.Content = new StringContent(BuildBody(request, _profile), Encoding.UTF8, "application/json");

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(http, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new LlmProviderException(LlmErrorKind.Network, $"{_profile.Name}: network error — {SecretRedactor.Redact(ex.Message, key)}", null, ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode) throw await ErrorFromResponseAsync(response, key, ct).ConfigureAwait(false);
            yield return new LlmResponseStarted();

            if (!request.Stream)
            {
                var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                var (text, usage, error) = ParseCompletion(json);
                if (error is not null)
                    throw new LlmProviderException(LlmProviderException.Refine(LlmErrorKind.ServerError, error), $"{_profile.Name}: {SecretRedactor.Redact(error, key)}");
                if (text is null)
                    throw new LlmProviderException(LlmErrorKind.MalformedResponse, $"{_profile.Name}: {LlmProviderException.Describe(LlmErrorKind.MalformedResponse)} (no message content).");
                if (text.Length > 0) yield return new LlmTextDelta(text);
                if (usage is not null) yield return usage;
                yield break;
            }

            await using var body = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            LlmUsage? streamUsage = null;
            int events = 0, malformed = 0;
            var sawText = false;
            await foreach (var data in SseReader.ReadDataAsync(body, ct).ConfigureAwait(false))
            {
                if (data == "[DONE]") break;
                events++;
                var (text, chunkUsage, error, valid) = ParseChunkChecked(data);
                if (!valid)
                {
                    malformed++;
                    continue;
                }
                if (error is not null)
                    throw new LlmProviderException(LlmProviderException.Refine(LlmErrorKind.ServerError, error), $"{_profile.Name}: {SecretRedactor.Redact(error, key)}");
                if (chunkUsage is not null) streamUsage = chunkUsage;
                if (!string.IsNullOrEmpty(text))
                {
                    sawText = true;
                    yield return new LlmTextDelta(text);
                }
            }
            // A stream in which nothing could be parsed is not an empty answer; it is the wrong format.
            if (!sawText && events > 0 && malformed == events)
                throw new LlmProviderException(LlmErrorKind.MalformedResponse,
                    $"{_profile.Name}: {LlmProviderException.Describe(LlmErrorKind.MalformedResponse)} ({malformed} unreadable event(s)).");
            if (streamUsage is not null) yield return streamUsage;
        }
    }

    /// <summary>Extracts visible text, usage and in-stream errors from one chunk. Malformed chunks are ignored.</summary>
    internal static (string? Text, LlmUsage? Usage, string? Error) ParseChunk(string json)
    {
        var (text, usage, error, _) = ParseChunkChecked(json);
        return (text, usage, error);
    }

    internal static (string? Text, LlmUsage? Usage, string? Error, bool Valid) ParseChunkChecked(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, null, null, false);
            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
                return (null, null, err.TryGetProperty("message", out var m) ? m.GetString() : "stream error", true);

            string? text = null;
            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                var c0 = choices[0];
                if (c0.TryGetProperty("delta", out var delta) && delta.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                    text = content.GetString();
            }
            return (text, ParseUsage(root), null, true);
        }
        catch (JsonException)
        {
            return (null, null, null, false);
        }
    }

    /// <summary>Non-streaming response: choices[0].message.content plus usage.</summary>
    internal static (string? Text, LlmUsage? Usage, string? Error) ParseCompletion(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
                return (null, null, err.TryGetProperty("message", out var m) ? m.GetString() : "error");
            string? text = null;
            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0
                && choices[0].TryGetProperty("message", out var msg) && msg.TryGetProperty("content", out var content))
                text = content.ValueKind == JsonValueKind.String ? content.GetString() : content.ValueKind == JsonValueKind.Null ? "" : null;
            return (text, ParseUsage(root), null);
        }
        catch (JsonException)
        {
            return (null, null, null);
        }
    }

    private static LlmUsage? ParseUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var u) || u.ValueKind != JsonValueKind.Object) return null;
        int? Int(string n) => u.TryGetProperty(n, out var v) && v.TryGetInt32(out var i) ? i : null;
        return new LlmUsage(Int("prompt_tokens"), Int("completion_tokens"), null);
    }

    private async Task<LlmProviderException> ErrorFromResponseAsync(HttpResponseMessage response, string? key, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        string detail;
        try
        {
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (body.Length > 4096) body = body[..4096];
            detail = body;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var e))
                {
                    detail = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("message", out var m) ? m.GetString() ?? body
                           : e.ValueKind == JsonValueKind.String ? e.GetString() ?? body : body;
                    if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String)
                        detail = $"{detail} [{code.GetString()}]";
                }
            }
            catch (JsonException) { }
        }
        catch (Exception)
        {
            detail = response.ReasonPhrase ?? "";
        }
        var kind = LlmProviderException.Refine(LlmProviderException.KindForStatus(status), detail);
        TimeSpan? retryAfter = null;
        if (kind == LlmErrorKind.RateLimited || status == 503)
        {
            var header = response.Headers.RetryAfter is { } ra
                ? ra.Delta?.TotalSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? ra.Date?.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
                : null;
            var reset = response.Headers.TryGetValues("x-ratelimit-reset-requests", out var r) ? r.FirstOrDefault()
                      : response.Headers.TryGetValues("x-ratelimit-reset-tokens", out var t) ? t.FirstOrDefault() : null;
            retryAfter = LlmProviderException.ParseRetryAfter(header, reset);
        }
        return new LlmProviderException(kind, $"{_profile.Name}: {LlmProviderException.Describe(kind)} (HTTP {status}) — {SecretRedactor.Redact(detail, key)}", status, null, retryAfter);
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
    {
        var key = await GetKeyAsync(ct).ConfigureAwait(false);
        using var req = NewRequest(HttpMethod.Get, "/models", key, false);
        using var response = await _http.SendAsync(req, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw await ErrorFromResponseAsync(response, key, ct).ConfigureAwait(false);
        return ParseModelIds(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<ProviderHealth> TestConnectionAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        string? key = null;
        try
        {
            key = await GetKeyAsync(ct).ConfigureAwait(false);
            using var req = NewRequest(HttpMethod.Get, "/models", key, false);
            using var response = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return new ProviderHealth(false, (await ErrorFromResponseAsync(response, key, ct).ConfigureAwait(false)).Message, sw.Elapsed);
            var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            var ids = ParseModelIds(json);
            var found = ids.Contains(_profile.Model, StringComparer.OrdinalIgnoreCase);
            return new ProviderHealth(true,
                found ? $"Connected; model '{_profile.Model}' is available."
                      : $"Connected, but '{_profile.Model}' is not in the {ids.Count} models listed" + (ids.Count > 0 ? $" (e.g. {string.Join(", ", ids.Take(5))})." : "."),
                sw.Elapsed);
        }
        catch (LlmProviderException ex)
        {
            return new ProviderHealth(false, ex.Message, sw.Elapsed);
        }
        catch (HttpRequestException ex)
        {
            return new ProviderHealth(false, $"Network error — {SecretRedactor.Redact(ex.Message, key)}", sw.Elapsed);
        }
    }

    internal static IReadOnlyList<string> ParseModelIds(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return [];
            return data.EnumerateArray()
                .Select(m => m.TryGetProperty("id", out var id) ? id.GetString() : null)
                .Where(s => !string.IsNullOrEmpty(s)).Cast<string>().ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }
}

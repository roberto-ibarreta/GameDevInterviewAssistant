using System.Diagnostics;
using System.Runtime.CompilerServices;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;

namespace InterviewAssistant.AI;

/// <summary>
/// Claude via the official Anthropic C# SDK (streaming, beta Messages endpoint so the server-side
/// refusal fallback can be enabled for models that support it).
/// Current Claude models reject <c>temperature</c> and always think; latency is controlled with
/// <c>output_config.effort</c> (default "low" for live coaching) and <c>max_tokens</c> is kept
/// generous so thinking cannot truncate the visible answer.
/// </summary>
public sealed class AnthropicLlmProvider : ILlmProvider
{
    /// <summary>Thinking tokens count against max_tokens; below this the answer can be cut off.</summary>
    public const int MinMaxTokens = 8000;

    /// <summary>Models documented (2026-11) to accept server-side refusal fallbacks.</summary>
    internal static readonly IReadOnlySet<string> FallbackModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "claude-fable-5-2", "claude-fable-5-1", "claude-opus-5-5", "claude-opus-5", "claude-sonnet-5-5",
    };

    public const string DefaultEndpoint = "https://api.anthropic.com";

    private readonly ProviderProfile _profile;
    private readonly ISecretStore _secrets;
    private readonly HttpClient? _http;

    public AnthropicLlmProvider(ProviderProfile profile, ISecretStore secrets, HttpClient? http = null)
    {
        _profile = profile;
        _secrets = secrets;
        _http = http;
    }

    public string Name => _profile.Name;
    public LlmProviderKind Kind => LlmProviderKind.Anthropic;

    private async Task<(AnthropicClient Client, string Key)> CreateClientAsync(CancellationToken ct)
    {
        var key = await _secrets.GetAsync(ProviderProfile.ApiKeySecretName(_profile.Id), ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(key))
            throw new LlmProviderException(LlmErrorKind.Configuration, $"No API key stored for '{_profile.Name}'.");
        var client = new AnthropicClient
        {
            ApiKey = key,
            MaxRetries = 1, // live coaching: fail over quickly instead of retrying for long
            Timeout = TimeSpan.FromSeconds(Math.Max(5, _profile.TimeoutSeconds)),
            BaseUrl = string.IsNullOrWhiteSpace(_profile.Endpoint) ? DefaultEndpoint : _profile.Endpoint.TrimEnd('/'),
            HttpClient = _http ?? HttpClientPool.Get(_profile.ConnectTimeoutSeconds),
        };
        return (client, key);
    }

    public async IAsyncEnumerable<LlmStreamItem> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var (client, key) = await CreateClientAsync(ct).ConfigureAwait(false);
        var parameters = BuildParams(request, _profile);

        if (!request.Stream)
        {
            BetaMessage message;
            try
            {
                message = await client.Beta.Messages.Create(parameters, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw Map(ex, key);
            }
            yield return new LlmResponseStarted();
            if (message.StopReason is { } stop && stop.Raw() == "refusal")
                throw new LlmProviderException(LlmErrorKind.Refusal, "The model declined to answer this question.");
            var text = string.Concat(message.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
            if (text.Length > 0) yield return new LlmTextDelta(text);
            yield return new LlmUsage((int)message.Usage.InputTokens, (int)message.Usage.OutputTokens, null);
            yield break;
        }

        IAsyncEnumerator<BetaRawMessageStreamEvent> stream;
        try
        {
            stream = client.Beta.Messages.CreateStreaming(parameters, ct).GetAsyncEnumerator(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Map(ex, key);
        }

        long inputTokens = 0, outputTokens = 0;
        var producedText = false;
        var started = false;
        try
        {
            while (true)
            {
                BetaRawMessageStreamEvent ev;
                try
                {
                    if (!await stream.MoveNextAsync().ConfigureAwait(false)) break;
                    ev = stream.Current;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw Map(ex, key);
                }
                if (!started)
                {
                    started = true;
                    yield return new LlmResponseStarted();
                }

                if (ev.TryPickContentBlockDelta(out var delta) && delta.Delta.TryPickText(out var text))
                {
                    if (text.Text.Length > 0)
                    {
                        producedText = true;
                        yield return new LlmTextDelta(text.Text);
                    }
                }
                else if (ev.TryPickStart(out var start))
                {
                    inputTokens = start.Message.Usage.InputTokens;
                }
                else if (ev.TryPickDelta(out var messageDelta))
                {
                    outputTokens = messageDelta.Usage.OutputTokens;
                    if (messageDelta.Delta.StopReason is { } reason && reason.Raw() == "refusal" && !producedText)
                        throw new LlmProviderException(LlmErrorKind.Refusal, "The model declined to answer this question.");
                }
            }
        }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }

        yield return new LlmUsage((int)inputTokens, (int)outputTokens, null);
    }

    internal static MessageCreateParams BuildParams(LlmRequest request, ProviderProfile profile)
    {
        var p = new MessageCreateParams
        {
            Model = request.Model,
            MaxTokens = Math.Max(request.MaxOutputTokens, MinMaxTokens),
            System = request.SystemPrompt,
            Messages = request.Messages.Select(ToParam).ToList(),
            OutputConfig = new BetaOutputConfig { Effort = ParseEffort(profile.AnthropicEffort) },
        };
        if (FallbackModels.Contains(request.Model))
        {
            p = p with
            {
                Betas = [Anthropic.Models.Beta.AnthropicBeta.ServerSideFallback2026_07_01],
                Fallbacks = new Default(),
            };
        }
        return p;
    }

    private static BetaMessageParam ToParam(LlmMessage m)
    {
        if (m.Role != LlmRole.User) return new BetaAssistantMessageParam { Content = m.Content };
        if (m.Images.Count == 0) return new BetaUserMessageParam { Content = m.Content };
        // Images first, then the text that refers to them (Anthropic's recommended order).
        var blocks = new List<BetaContentBlockParam>();
        foreach (var image in m.Images)
            blocks.Add(new BetaImageBlockParam
            {
                Source = new BetaBase64ImageSource { Data = Convert.ToBase64String(image.Data), MediaType = ToMediaType(image.MediaType) },
            });
        blocks.Add(new BetaTextBlockParam { Text = m.Content });
        return new BetaUserMessageParam { Content = blocks };
    }

    private static MediaType ToMediaType(string mediaType) => mediaType switch
    {
        LlmImage.Png => MediaType.ImagePng,
        LlmImage.Jpeg => MediaType.ImageJpeg,
        _ => throw new LlmProviderException(LlmErrorKind.Configuration, $"Unsupported image type '{mediaType}'."),
    };

    private static Effort ParseEffort(string? value) => (value ?? "low").ToLowerInvariant() switch
    {
        "medium" => Effort.Medium,
        "high" => Effort.High,
        _ => Effort.Low,
    };

    public async Task<ProviderHealth> TestConnectionAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var (client, _) = await CreateClientAsync(ct).ConfigureAwait(false);
            var model = await client.Models.Retrieve(_profile.Model, cancellationToken: ct).ConfigureAwait(false);
            return new ProviderHealth(true, $"Key accepted; model '{model.ID}' is available.", sw.Elapsed);
        }
        catch (LlmProviderException ex)
        {
            return new ProviderHealth(false, ex.Message, sw.Elapsed);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var key = await _secrets.GetAsync(ProviderProfile.ApiKeySecretName(_profile.Id), ct).ConfigureAwait(false);
            return new ProviderHealth(false, Map(ex, key).Message, sw.Elapsed);
        }
    }

    public async Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct)
    {
        var (client, key) = await CreateClientAsync(ct).ConfigureAwait(false);
        try
        {
            var page = await client.Models.List(cancellationToken: ct).ConfigureAwait(false);
            return page.Items.Select(m => m.ID).Order(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Map(ex, key);
        }
    }

    internal static LlmProviderException Map(Exception ex, string? key)
    {
        var (kind, status) = ex switch
        {
            AnthropicUnauthorizedException => (LlmErrorKind.Authentication, 401),
            AnthropicForbiddenException => (LlmErrorKind.Authentication, 403),
            AnthropicNotFoundException => (LlmErrorKind.ModelNotFound, 404),
            AnthropicRateLimitException => (LlmErrorKind.RateLimited, 429),
            Anthropic5xxException => (LlmErrorKind.ServerError, 500), // includes 529 overloaded
            AnthropicBadRequestException => (LlmErrorKind.BadRequest, 400),
            AnthropicIOException => (LlmErrorKind.Network, 0),
            HttpRequestException => (LlmErrorKind.Network, 0),
            TaskCanceledException => (LlmErrorKind.Timeout, 0), // HttpClient / SDK timeout
            _ => (LlmErrorKind.Unknown, 0),
        };
        var detail = SecretRedactor.Redact(ex.Message, key);
        // Anthropic reports an empty credit balance as a 400 with a billing message.
        kind = LlmProviderException.Refine(kind, detail);
        return new LlmProviderException(kind, $"Anthropic: {LlmProviderException.Describe(kind)} — {detail}", status == 0 ? null : status, ex);
    }
}

using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using InterviewAssistant.AI;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;

namespace UnitTests;

/// <summary>Scripted HTTP server: records requests, answers by path.</summary>
internal sealed class FakeHttpHandler(Func<HttpRequestMessage, string, HttpResponseMessage> respond) : HttpMessageHandler
{
    public ConcurrentQueue<(HttpRequestMessage Request, string Body)> Requests { get; } = new();

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        Requests.Enqueue((request, body));
        ct.ThrowIfCancellationRequested();
        return respond(request, body);
    }

    public static HttpResponseMessage Sse(string payload) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(payload, Encoding.UTF8, "text/event-stream"),
    };

    public static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    };
}

internal sealed class KeyStore(string? key) : ISecretStore
{
    public Task SetAsync(string name, string secret, CancellationToken ct = default) => Task.CompletedTask;
    public Task<string?> GetAsync(string name, CancellationToken ct = default) => Task.FromResult(key);
    public Task<bool> ExistsAsync(string name, CancellationToken ct = default) => Task.FromResult(key is not null);
    public Task DeleteAsync(string name, CancellationToken ct = default) => Task.CompletedTask;
}

public class OpenAiCompatibleProviderTests
{
    private const string Key = "sk-test-0123456789-SECRET";

    private static LlmRequest Req(string model = "gpt-test") =>
        new("SYSTEM", [new LlmMessage(LlmRole.User, "QUESTION")], model, 0.4, 600, true);

    private static async Task<(List<string> Text, LlmUsage? Usage)> Collect(ILlmProvider p, LlmRequest r)
    {
        var text = new List<string>();
        LlmUsage? usage = null;
        await foreach (var item in p.StreamAsync(r, CancellationToken.None))
        {
            if (item is LlmTextDelta d) text.Add(d.Text);
            if (item is LlmUsage u) usage = u;
        }
        return (text, usage);
    }

    private static LlmRequest ImageReq() => new("SYSTEM",
        [new LlmMessage(LlmRole.User, "QUESTION") { Images = [new LlmImage([1, 2, 3], LlmImage.Png)] }], "gpt-vision", 0.4, 600, true);

    [Fact]
    public async Task Images_are_sent_as_data_url_parts_when_the_profile_accepts_them()
    {
        var handler = new FakeHttpHandler((_, _) => FakeHttpHandler.Sse("data: [DONE]\n\n"));
        var profile = new ProviderProfile { Id = "p", Name = "OpenAI", Kind = LlmProviderKind.OpenAI, Endpoint = "https://api.openai.com/v1", Model = "gpt-vision", AcceptsImages = true };
        await Collect(new OpenAiCompatibleLlmProvider(profile, new KeyStore(Key), new HttpClient(handler)), ImageReq());

        var content = JsonDocument.Parse(handler.Requests.Single().Body).RootElement.GetProperty("messages")[1].GetProperty("content");
        Assert.Equal("image_url", content[0].GetProperty("type").GetString());
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String([1, 2, 3]), content[0].GetProperty("image_url").GetProperty("url").GetString());
        Assert.Equal(("text", "QUESTION"), (content[1].GetProperty("type").GetString(), content[1].GetProperty("text").GetString()));
    }

    [Fact]
    public async Task Images_are_refused_not_dropped_when_the_profile_does_not_accept_them()
    {
        var handler = new FakeHttpHandler((_, _) => FakeHttpHandler.Sse("data: [DONE]\n\n"));
        var profile = new ProviderProfile { Id = "p", Name = "DeepSeek", Kind = LlmProviderKind.DeepSeek, Model = "deepseek-chat" };
        var ex = await Assert.ThrowsAsync<LlmProviderException>(() => Collect(new OpenAiCompatibleLlmProvider(profile, new KeyStore(Key), new HttpClient(handler)), ImageReq()));
        Assert.Equal(LlmErrorKind.Configuration, ex.Kind);
        Assert.Contains("Model accepts images", ex.Message);
        Assert.Empty(handler.Requests);   // nothing was sent
    }

    [Fact]
    public async Task Streams_openai_chunks_and_final_usage()
    {
        var sse =
            "data: {\"id\":\"1\",\"object\":\"chat.completion.chunk\",\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":\"\"}}]}\n\n" +
            ": keep-alive\n\n" +
            "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"A|EN|1: Hel\"}}]}\n\n" +
            "data: {\"choices\":[{\"index\":0,\"delta\":{\"content\":\"lo.\\n\"}}]}\n\n" +
            "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":120,\"completion_tokens\":9,\"total_tokens\":129}}\n\n" +
            "data: [DONE]\n\n";
        var handler = new FakeHttpHandler((_, _) => FakeHttpHandler.Sse(sse));
        var profile = new ProviderProfile { Id = "p", Name = "OpenAI", Kind = LlmProviderKind.OpenAI, Endpoint = "https://api.openai.com/v1", Model = "gpt-test", SendTemperature = false };
        var (text, usage) = await Collect(new OpenAiCompatibleLlmProvider(profile, new KeyStore(Key), new HttpClient(handler)), Req());

        Assert.Equal("A|EN|1: Hello.\n", string.Concat(text));
        Assert.Equal((120, 9), (usage!.InputTokens, usage.OutputTokens));

        var (request, body) = handler.Requests.Single();
        Assert.Equal("https://api.openai.com/v1/chat/completions", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        var json = JsonDocument.Parse(body).RootElement;
        Assert.True(json.GetProperty("stream").GetBoolean());
        Assert.True(json.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
        Assert.Equal(600, json.GetProperty("max_completion_tokens").GetInt32()); // not deprecated max_tokens
        Assert.False(json.TryGetProperty("max_tokens", out _));
        Assert.False(json.TryGetProperty("temperature", out _));
        Assert.Equal("system", json.GetProperty("messages")[0].GetProperty("role").GetString());
        Assert.Equal("QUESTION", json.GetProperty("messages")[1].GetProperty("content").GetString());
    }

    [Fact]
    public async Task Deepseek_reasoning_content_is_never_shown_and_max_tokens_is_used()
    {
        var sse =
            "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"secret chain of thought\"}}]}\n\n" +
            "data: {\"choices\":[{\"delta\":{\"content\":\"A|ZH|1: 好。\"}}]}\n\n" +
            "data: [DONE]\n\n";
        var handler = new FakeHttpHandler((_, _) => FakeHttpHandler.Sse(sse));
        var profile = new ProviderProfile { Id = "d", Name = "DeepSeek", Kind = LlmProviderKind.DeepSeek, Endpoint = "https://api.deepseek.com", Model = "deepseek-flash" };
        var (text, _) = await Collect(new OpenAiCompatibleLlmProvider(profile, new KeyStore(Key), new HttpClient(handler)), Req("deepseek-flash"));

        Assert.Equal("A|ZH|1: 好。", string.Concat(text));
        var (request, body) = handler.Requests.Single();
        Assert.Equal("https://api.deepseek.com/chat/completions", request.RequestUri!.ToString());
        var json = JsonDocument.Parse(body).RootElement;
        Assert.Equal(600, json.GetProperty("max_tokens").GetInt32());
        Assert.Equal(0.4, json.GetProperty("temperature").GetDouble());
        Assert.False(json.TryGetProperty("stream_options", out _)); // not documented for DeepSeek
    }

    [Fact]
    public async Task Ollama_uses_v1_path_and_sends_no_key()
    {
        var handler = new FakeHttpHandler((_, _) => FakeHttpHandler.Sse("data: [DONE]\n\n"));
        var profile = new ProviderProfile { Id = "o", Name = "Ollama", Kind = LlmProviderKind.Ollama, AuthMethod = ProviderAuthMethod.None, Endpoint = "http://localhost:11434", Model = "qwen3" };
        await Collect(new OpenAiCompatibleLlmProvider(profile, new KeyStore(null), new HttpClient(handler)), Req("qwen3"));
        var (request, _) = handler.Requests.Single();
        Assert.Equal("http://localhost:11434/v1/chat/completions", request.RequestUri!.ToString());
        Assert.Null(request.Headers.Authorization);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, LlmErrorKind.Authentication)]
    [InlineData(HttpStatusCode.NotFound, LlmErrorKind.ModelNotFound)]
    [InlineData(HttpStatusCode.TooManyRequests, LlmErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.BadRequest, LlmErrorKind.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError, LlmErrorKind.ServerError)]
    public async Task Http_errors_are_classified_and_redacted(HttpStatusCode status, LlmErrorKind kind)
    {
        var handler = new FakeHttpHandler((_, _) => FakeHttpHandler.Json(status, $"{{\"error\":{{\"message\":\"Incorrect API key provided: {Key}\",\"type\":\"x\"}}}}"));
        var profile = new ProviderProfile { Id = "p", Name = "OpenAI", Kind = LlmProviderKind.OpenAI, Endpoint = "https://api.openai.com/v1", Model = "m" };
        var ex = await Assert.ThrowsAsync<LlmProviderException>(() => Collect(new OpenAiCompatibleLlmProvider(profile, new KeyStore(Key), new HttpClient(handler)), Req()));
        Assert.Equal(kind, ex.Kind);
        Assert.Equal((int)status, ex.StatusCode);
        Assert.DoesNotContain(Key, ex.Message);
        Assert.Contains("[redacted]", ex.Message);
    }

    [Fact]
    public async Task In_stream_error_and_missing_key_are_reported()
    {
        var handler = new FakeHttpHandler((_, _) => FakeHttpHandler.Sse("data: {\"error\":{\"message\":\"overloaded\"}}\n\n"));
        var profile = new ProviderProfile { Id = "p", Name = "Custom", Kind = LlmProviderKind.OpenAICompatible, Endpoint = "https://llm.example.com/v1", Model = "m" };
        var ex = await Assert.ThrowsAsync<LlmProviderException>(() => Collect(new OpenAiCompatibleLlmProvider(profile, new KeyStore(Key), new HttpClient(handler)), Req()));
        Assert.Contains("overloaded", ex.Message);

        var noKey = await Assert.ThrowsAsync<LlmProviderException>(() => Collect(new OpenAiCompatibleLlmProvider(profile, new KeyStore(null), new HttpClient(handler)), Req()));
        Assert.Equal(LlmErrorKind.Configuration, noKey.Kind);
    }

    [Fact]
    public async Task Insecure_remote_endpoint_is_refused_before_sending()
    {
        var handler = new FakeHttpHandler((_, _) => FakeHttpHandler.Sse("data: [DONE]\n\n"));
        var profile = new ProviderProfile { Id = "p", Name = "Custom", Kind = LlmProviderKind.OpenAICompatible, Endpoint = "http://llm.example.com/v1", Model = "m" };
        var ex = await Assert.ThrowsAsync<LlmProviderException>(() => Collect(new OpenAiCompatibleLlmProvider(profile, new KeyStore(Key), new HttpClient(handler)), Req()));
        Assert.Equal(LlmErrorKind.Configuration, ex.Kind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Connection_test_lists_models_and_checks_the_configured_one()
    {
        var handler = new FakeHttpHandler((req, _) => FakeHttpHandler.Json(HttpStatusCode.OK, "{\"object\":\"list\",\"data\":[{\"id\":\"gpt-a\"},{\"id\":\"gpt-test\"}]}"));
        var profile = new ProviderProfile { Id = "p", Name = "OpenAI", Kind = LlmProviderKind.OpenAI, Endpoint = "https://api.openai.com/v1", Model = "gpt-test" };
        var ok = await new OpenAiCompatibleLlmProvider(profile, new KeyStore(Key), new HttpClient(handler)).TestConnectionAsync(CancellationToken.None);
        Assert.True(ok.IsHealthy);
        Assert.Contains("'gpt-test' is available", ok.Message);
        Assert.Equal("https://api.openai.com/v1/models", handler.Requests.Single().Request.RequestUri!.ToString());

        var missing = await new OpenAiCompatibleLlmProvider(profile with { Model = "nope" }, new KeyStore(Key), new HttpClient(handler)).TestConnectionAsync(CancellationToken.None);
        Assert.True(missing.IsHealthy);
        Assert.Contains("not in the 2 models", missing.Message);
    }

    [Fact]
    public async Task Sse_reader_handles_multiline_data_and_trailing_event()
    {
        var bytes = Encoding.UTF8.GetBytes("event: x\ndata: a\ndata: b\n\nid: 3\ndata: c");
        var items = new List<string>();
        await foreach (var d in SseReader.ReadDataAsync(new MemoryStream(bytes), CancellationToken.None)) items.Add(d);
        Assert.Equal(["a\nb", "c"], items);
    }
}

public class AnthropicProviderTests
{
    private const string Key = "sk-ant-test-0123456789-SECRET";

    private const string StreamBody =
        "event: message_start\n" +
        "data: {\"type\":\"message_start\",\"message\":{\"id\":\"msg_1\",\"type\":\"message\",\"role\":\"assistant\",\"model\":\"claude-opus-5-5\",\"content\":[],\"stop_reason\":null,\"stop_sequence\":null,\"usage\":{\"input_tokens\":321,\"output_tokens\":1}}}\n\n" +
        "event: content_block_start\n" +
        "data: {\"type\":\"content_block_start\",\"index\":0,\"content_block\":{\"type\":\"text\",\"text\":\"\"}}\n\n" +
        "event: ping\n" +
        "data: {\"type\":\"ping\"}\n\n" +
        "event: content_block_delta\n" +
        "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"A|ZH|1: 我会用服务器\"}}\n\n" +
        "event: content_block_delta\n" +
        "data: {\"type\":\"content_block_delta\",\"index\":0,\"delta\":{\"type\":\"text_delta\",\"text\":\"权威。\\nA|EN|1: Server authority.\\n\"}}\n\n" +
        "event: content_block_stop\n" +
        "data: {\"type\":\"content_block_stop\",\"index\":0}\n\n" +
        "event: message_delta\n" +
        "data: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"end_turn\",\"stop_sequence\":null},\"usage\":{\"output_tokens\":42}}\n\n" +
        "event: message_stop\n" +
        "data: {\"type\":\"message_stop\"}\n\n";

    private static ProviderProfile Profile(string model = "claude-opus-5-5") => new()
    {
        Id = "a", Name = "Claude", Kind = LlmProviderKind.Anthropic, Endpoint = "https://api.anthropic.com", Model = model, MaxOutputTokens = 700,
    };

    [Fact]
    public async Task Official_sdk_streams_text_and_usage_with_expected_request_shape()
    {
        var handler = new FakeHttpHandler((_, _) => FakeHttpHandler.Sse(StreamBody));
        var provider = new AnthropicLlmProvider(Profile(), new KeyStore(Key), new HttpClient(handler));
        var text = new List<string>();
        LlmUsage? usage = null;
        await foreach (var item in provider.StreamAsync(new LlmRequest("SYSTEM", [new LlmMessage(LlmRole.User, "Q")], "claude-opus-5-5", 0.4, 700, true), CancellationToken.None))
        {
            if (item is LlmTextDelta d) text.Add(d.Text);
            if (item is LlmUsage u) usage = u;
        }

        Assert.Equal("A|ZH|1: 我会用服务器权威。\nA|EN|1: Server authority.\n", string.Concat(text));
        Assert.Equal((321, 42), (usage!.InputTokens, usage.OutputTokens));

        var (request, body) = handler.Requests.Single();
        Assert.EndsWith("/v1/messages", request.RequestUri!.AbsolutePath);
        // API version 2026-10-21: the SDK sends API keys as "Authorization: Bearer" (documented; the API accepts either header).
        Assert.Equal("2026-10-21", request.Headers.GetValues("anthropic-version").Single());
        Assert.Equal(("Bearer", Key), (request.Headers.Authorization!.Scheme, request.Headers.Authorization.Parameter));
        Assert.Contains("server-side-fallback-2026-07-01", string.Join(",", request.Headers.GetValues("anthropic-beta")));
        var json = JsonDocument.Parse(body).RootElement;
        Assert.Equal("claude-opus-5-5", json.GetProperty("model").GetString());
        Assert.True(json.GetProperty("max_tokens").GetInt32() >= AnthropicLlmProvider.MinMaxTokens); // thinking headroom
        Assert.False(json.TryGetProperty("temperature", out _));                                     // rejected by current models
        Assert.Equal("low", json.GetProperty("output_config").GetProperty("effort").GetString());
        Assert.Equal("default", json.GetProperty("fallbacks").GetString());
        Assert.Equal("SYSTEM", json.GetProperty("system").GetString());
        Assert.True(json.GetProperty("stream").GetBoolean());
    }

    [Fact]
    public async Task Images_are_sent_as_base64_blocks_before_the_text()
    {
        var handler = new FakeHttpHandler((_, _) => FakeHttpHandler.Sse(StreamBody));
        var provider = new AnthropicLlmProvider(Profile(), new KeyStore(Key), new HttpClient(handler));
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3], jpg = [0xFF, 0xD8, 0xFF, 4];
        var message = new LlmMessage(LlmRole.User, "Explain the code on these pages.")
        {
            Images = [new LlmImage(png, LlmImage.Png), new LlmImage(jpg, LlmImage.Jpeg)],
        };
        await foreach (var _ in provider.StreamAsync(new LlmRequest("S", [message], "claude-opus-5-5", 0.4, 700, true), CancellationToken.None)) { }

        var content = JsonDocument.Parse(handler.Requests.Single().Body).RootElement.GetProperty("messages")[0].GetProperty("content");
        Assert.Equal(3, content.GetArrayLength());
        Assert.Equal(("image", "base64", "image/png", Convert.ToBase64String(png)),
            (content[0].GetProperty("type").GetString(), content[0].GetProperty("source").GetProperty("type").GetString(),
             content[0].GetProperty("source").GetProperty("media_type").GetString(), content[0].GetProperty("source").GetProperty("data").GetString()));
        Assert.Equal("image/jpeg", content[1].GetProperty("source").GetProperty("media_type").GetString());
        Assert.Equal(("text", "Explain the code on these pages."), (content[2].GetProperty("type").GetString(), content[2].GetProperty("text").GetString()));
    }

    [Fact]
    public async Task Fallbacks_are_only_sent_for_models_that_support_them()
    {
        var handler = new FakeHttpHandler((_, _) => FakeHttpHandler.Sse(StreamBody));
        var provider = new AnthropicLlmProvider(Profile("claude-haiku-5-5"), new KeyStore(Key), new HttpClient(handler));
        await foreach (var _ in provider.StreamAsync(new LlmRequest("S", [new LlmMessage(LlmRole.User, "Q")], "claude-haiku-5-5", 0.4, 700, true), CancellationToken.None)) { }
        var (request, body) = handler.Requests.Single();
        Assert.False(JsonDocument.Parse(body).RootElement.TryGetProperty("fallbacks", out _));
        Assert.False(request.Headers.TryGetValues("anthropic-beta", out var betas) && string.Join(",", betas).Contains("server-side-fallback"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authentication_error", LlmErrorKind.Authentication)]
    [InlineData(HttpStatusCode.NotFound, "not_found_error", LlmErrorKind.ModelNotFound)]
    [InlineData(HttpStatusCode.TooManyRequests, "rate_limit_error", LlmErrorKind.RateLimited)]
    [InlineData(HttpStatusCode.BadRequest, "invalid_request_error", LlmErrorKind.BadRequest)]
    public async Task Sdk_errors_are_mapped_and_redacted(HttpStatusCode status, string type, LlmErrorKind kind)
    {
        var handler = new FakeHttpHandler((_, _) => FakeHttpHandler.Json(status, $"{{\"type\":\"error\",\"error\":{{\"type\":\"{type}\",\"message\":\"bad {Key}\"}}}}"));
        var provider = new AnthropicLlmProvider(Profile(), new KeyStore(Key), new HttpClient(handler));
        var ex = await Assert.ThrowsAsync<LlmProviderException>(async () =>
        {
            await foreach (var _ in provider.StreamAsync(new LlmRequest("S", [new LlmMessage(LlmRole.User, "Q")], "claude-opus-5-5", 0.4, 700, true), CancellationToken.None)) { }
        });
        Assert.Equal(kind, ex.Kind);
        Assert.DoesNotContain(Key, ex.Message);
    }

    [Fact]
    public async Task Refusal_without_text_is_reported_as_refusal()
    {
        var body =
            "event: message_start\ndata: {\"type\":\"message_start\",\"message\":{\"id\":\"m\",\"type\":\"message\",\"role\":\"assistant\",\"model\":\"claude-opus-5-5\",\"content\":[],\"stop_reason\":null,\"stop_sequence\":null,\"usage\":{\"input_tokens\":5,\"output_tokens\":0}}}\n\n" +
            "event: message_delta\ndata: {\"type\":\"message_delta\",\"delta\":{\"stop_reason\":\"refusal\",\"stop_sequence\":null},\"usage\":{\"output_tokens\":0}}\n\n" +
            "event: message_stop\ndata: {\"type\":\"message_stop\"}\n\n";
        var handler = new FakeHttpHandler((_, _) => FakeHttpHandler.Sse(body));
        var provider = new AnthropicLlmProvider(Profile(), new KeyStore(Key), new HttpClient(handler));
        var ex = await Assert.ThrowsAsync<LlmProviderException>(async () =>
        {
            await foreach (var _ in provider.StreamAsync(new LlmRequest("S", [new LlmMessage(LlmRole.User, "Q")], "claude-opus-5-5", 0.4, 700, true), CancellationToken.None)) { }
        });
        Assert.Equal(LlmErrorKind.Refusal, ex.Kind);
    }

    [Fact]
    public async Task Missing_key_is_a_configuration_error_without_network()
    {
        var handler = new FakeHttpHandler((_, _) => FakeHttpHandler.Sse(StreamBody));
        var provider = new AnthropicLlmProvider(Profile(), new KeyStore(null), new HttpClient(handler));
        var ex = await Assert.ThrowsAsync<LlmProviderException>(async () =>
        {
            await foreach (var _ in provider.StreamAsync(new LlmRequest("S", [new LlmMessage(LlmRole.User, "Q")], "claude-opus-5-5", 0.4, 700, true), CancellationToken.None)) { }
        });
        Assert.Equal(LlmErrorKind.Configuration, ex.Kind);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Connection_test_retrieves_the_model()
    {
        var handler = new FakeHttpHandler((req, _) => FakeHttpHandler.Json(HttpStatusCode.OK,
            "{\"id\":\"claude-opus-5-5\",\"type\":\"model\",\"display_name\":\"Claude Opus 5.5\",\"created_at\":\"2026-10-01T00:00:00Z\"}"));
        var health = await new AnthropicLlmProvider(Profile(), new KeyStore(Key), new HttpClient(handler)).TestConnectionAsync(CancellationToken.None);
        Assert.True(health.IsHealthy, health.Message);
        Assert.EndsWith("/v1/models/claude-opus-5-5", handler.Requests.Single().Request.RequestUri!.AbsolutePath);
    }
}

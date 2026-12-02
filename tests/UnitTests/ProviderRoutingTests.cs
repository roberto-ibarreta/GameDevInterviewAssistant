using System.Net;
using System.Runtime.CompilerServices;
using InterviewAssistant.AI;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Settings;

namespace UnitTests;

/// <summary>Clock that only moves when told to.</summary>
internal sealed class ManualTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);
    private long _ticks;
    public override DateTimeOffset GetUtcNow() => _now;
    public override long GetTimestamp() => _ticks;
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public void Advance(TimeSpan by) { _now += by; _ticks += by.Ticks; }
}

/// <summary>Provider whose behaviour is scripted per profile id.</summary>
internal sealed class ScriptedLlmFactory : ILlmProviderFactory
{
    public Dictionary<string, Func<LlmRequest, CancellationToken, IAsyncEnumerable<LlmStreamItem>>> Scripts { get; } = [];
    public List<string> Calls { get; } = [];
    public bool IsSupported(LlmProviderKind kind) => true;
    public ILlmProvider Create(ProviderProfile profile) => new P(this, profile);

    private sealed class P(ScriptedLlmFactory f, ProviderProfile profile) : ILlmProvider
    {
        public string Name => profile.Name;
        public LlmProviderKind Kind => profile.Kind;
        public IAsyncEnumerable<LlmStreamItem> StreamAsync(LlmRequest request, CancellationToken ct)
        {
            lock (f.Calls) f.Calls.Add(profile.Id);
            return f.Scripts[profile.Id](request, ct);
        }
        public Task<ProviderHealth> TestConnectionAsync(CancellationToken ct) => Task.FromResult(new ProviderHealth(true, "ok", null));
    }

    public static async IAsyncEnumerable<LlmStreamItem> Text(params string[] parts)
    {
        yield return new LlmResponseStarted();
        foreach (var p in parts) { await Task.Yield(); yield return new LlmTextDelta(p); }
        yield return new LlmUsage(100, 20, null);
    }

    public static async IAsyncEnumerable<LlmStreamItem> Fail(LlmProviderException ex, string? afterText = null)
    {
        await Task.Yield();
        if (afterText is not null) yield return new LlmTextDelta(afterText);
        throw ex;
    }

    public static async IAsyncEnumerable<LlmStreamItem> Hang([EnumeratorCancellation] CancellationToken ct, bool connected = false)
    {
        if (connected) yield return new LlmResponseStarted();
        await Task.Delay(Timeout.Infinite, ct);
        yield break;
    }
}

public class ProviderRoutingTests
{
    private static ProviderProfile P(string id, string? fallback = null, bool enabled = true) => new()
    {
        Id = id, Name = id.ToUpperInvariant(), Kind = LlmProviderKind.OpenAICompatible, Model = "m", Endpoint = "https://x.test/v1",
        FallbackProviderId = fallback, Enabled = enabled, TimeoutSeconds = 30, ConnectTimeoutSeconds = 5,
    };

    private static AppSettings Settings(params ProviderProfile[] profiles) =>
        new AppSettings { Providers = profiles, ActiveProviderId = profiles[0].Id }.Normalize();

    [Fact]
    public void Plan_uses_active_then_fallback_chain_and_skips_disabled_and_cycles()
    {
        var router = new ProviderRouter(new ManualTime());
        var s = Settings(P("a", "b"), P("b", "c", enabled: false), P("c", "a"));
        Assert.Equal(["a", "c"], router.Plan(s, LlmTask.AnswerGeneration, out _).Select(p => p.Id));   // disabled b is skipped, its fallback c is used

        s = Settings(P("a", "b"), P("b", "a"));
        Assert.Equal(["a", "b"], router.Plan(s, LlmTask.AnswerGeneration, out _).Select(p => p.Id)); // cycle a→b→a stops

        s = Settings(P("a", null, enabled: false), P("b"));
        Assert.Empty(router.Plan(s, LlmTask.AnswerGeneration, out var reason));
        Assert.Contains("disabled", reason);
    }

    [Fact]
    public void Task_routing_overrides_the_active_provider_only_for_that_task()
    {
        var router = new ProviderRouter(new ManualTime());
        var s = Settings(P("a"), P("b")) with { };
        s = s with { TaskRouting = s.TaskRouting.With(LlmTask.PracticeFeedback, "b") };
        Assert.Equal("a", router.Plan(s, LlmTask.AnswerGeneration, out _)[0].Id);
        Assert.Equal("b", router.Plan(s, LlmTask.PracticeFeedback, out _)[0].Id);
        // Routes to deleted profiles are dropped on normalize.
        Assert.Null((s with { Providers = [P("a")] }).Normalize().TaskRouting.For(LlmTask.PracticeFeedback));
    }

    [Fact]
    public async Task Rate_limit_puts_provider_on_cooldown_for_retry_after_and_uses_fallback()
    {
        var time = new ManualTime();
        var f = new ScriptedLlmFactory();
        f.Scripts["a"] = (_, _) => ScriptedLlmFactory.Fail(new LlmProviderException(LlmErrorKind.RateLimited, "A: rate limited", 429, null, TimeSpan.FromSeconds(20)));
        f.Scripts["b"] = (_, _) => ScriptedLlmFactory.Text("B|EN|1: ok\n");
        var runner = new GenerationRunner(f, new ProviderRouter(time), time);
        var s = Settings(P("a", "b"), P("b"));

        var r1 = await runner.RunAsync(s, new GenerationRequest(LlmTask.AnswerGeneration, "sys", []), _ => ValueTask.CompletedTask, default);
        Assert.Equal(GenerationOutcome.Completed, r1.Outcome);
        Assert.Equal("b", r1.Profile!.Id);
        Assert.Equal(2, r1.Attempts);
        Assert.True(runner.Router.IsCoolingDown("a", out _));
        Assert.Equal(1, runner.Router.Get("a")!.RateLimitEvents);
        Assert.Equal(1, runner.Router.Get("a")!.FallbacksUsed);

        // While cooling down, "a" is not called at all (no hammering).
        f.Calls.Clear();
        await runner.RunAsync(s, new GenerationRequest(LlmTask.AnswerGeneration, "sys", []), _ => ValueTask.CompletedTask, default);
        Assert.Equal(["b"], f.Calls);

        time.Advance(TimeSpan.FromSeconds(21));
        Assert.False(runner.Router.IsCoolingDown("a", out _));
    }

    [Fact]
    public void Repeated_server_errors_open_the_circuit_with_backoff_and_success_closes_it()
    {
        var time = new ManualTime();
        var router = new ProviderRouter(time);
        var p = P("a");
        for (var i = 0; i < ProviderRouter.FailuresBeforeCooldown - 1; i++)
            router.RecordFailure(p, LlmErrorKind.ServerError, "500", null, false);
        Assert.False(router.IsCoolingDown("a", out _));
        router.RecordFailure(p, LlmErrorKind.ServerError, "500", null, false);
        Assert.True(router.IsCoolingDown("a", out var until));
        Assert.Equal(time.GetUtcNow() + ProviderRouter.BaseFailureCooldown, until);
        // Authentication problems need the user, not a retry timer.
        router.RecordFailure(P("k"), LlmErrorKind.Authentication, "401", null, false);
        Assert.False(router.IsCoolingDown("k", out _));
        Assert.Equal(ProviderState.NeedsAttention, router.StateOf(P("k")));

        time.Advance(TimeSpan.FromMinutes(1));
        router.RecordSuccess(p, 10, 20, 30, null);
        Assert.Equal(0, router.Get("a")!.ConsecutiveFailures);
        Assert.Equal(ProviderState.Ready, router.StateOf(p));
    }

    [Fact]
    public async Task No_fallback_after_text_arrived_so_two_models_are_never_spliced()
    {
        var f = new ScriptedLlmFactory();
        f.Scripts["a"] = (_, _) => ScriptedLlmFactory.Fail(new LlmProviderException(LlmErrorKind.Network, "A: dropped"), afterText: "A|EN|1: half");
        f.Scripts["b"] = (_, _) => ScriptedLlmFactory.Text("B|EN|1: other model\n");
        var runner = new GenerationRunner(f, new ProviderRouter(TimeProvider.System), TimeProvider.System);
        var texts = new List<string>();
        var r = await runner.RunAsync(Settings(P("a", "b"), P("b")), new GenerationRequest(LlmTask.AnswerGeneration, "sys", []),
            p => { if (p is GenerationTextDelta d) texts.Add(d.Text); return ValueTask.CompletedTask; }, default);
        Assert.Equal(GenerationOutcome.Failed, r.Outcome);
        Assert.Equal(["a"], f.Calls);
        Assert.Equal(["A|EN|1: half"], texts);
        Assert.Equal(LlmErrorKind.Network, r.ErrorKind);
    }

    [Fact(Timeout = 20000)]
    public async Task Connect_timeout_and_overall_timeout_are_separate()
    {
        var f = new ScriptedLlmFactory();
        f.Scripts["slowconnect"] = (_, ct) => ScriptedLlmFactory.Hang(ct);
        f.Scripts["slowanswer"] = (_, ct) => ScriptedLlmFactory.Hang(ct, connected: true);
        var runner = new GenerationRunner(f, new ProviderRouter(TimeProvider.System), TimeProvider.System);

        var connect = P("slowconnect") with { ConnectTimeoutSeconds = 2, TimeoutSeconds = 30 };
        var r1 = await runner.RunAsync(Settings(connect), new GenerationRequest(LlmTask.AnswerGeneration, "s", []), _ => ValueTask.CompletedTask, default);
        Assert.Equal(LlmErrorKind.Timeout, r1.ErrorKind);
        Assert.Contains("connection timeout", r1.Error);
        Assert.InRange(r1.TotalMs, 1500, 10_000);

        // Connected quickly, then stalls: only the overall timeout applies.
        var overall = P("slowanswer") with { ConnectTimeoutSeconds = 2, TimeoutSeconds = 5 };
        var r2 = await runner.RunAsync(Settings(overall), new GenerationRequest(LlmTask.AnswerGeneration, "s", []), _ => ValueTask.CompletedTask, default);
        Assert.Equal(LlmErrorKind.Timeout, r2.ErrorKind);
        Assert.InRange(r2.TotalMs, 4500, 15_000);
        Assert.NotNull(r2.ConnectMs);
    }

    [Fact]
    public async Task Oversized_responses_are_stopped_at_the_limit()
    {
        var f = new ScriptedLlmFactory();
        f.Scripts["a"] = (_, _) => ScriptedLlmFactory.Text(new string('x', GenerationRunner.MaxResponseChars - 10), new string('y', 100));
        var runner = new GenerationRunner(f, new ProviderRouter(TimeProvider.System), TimeProvider.System);
        var received = 0;
        var r = await runner.RunAsync(Settings(P("a")), new GenerationRequest(LlmTask.AnswerGeneration, "s", []),
            p => { if (p is GenerationTextDelta d) received += d.Text.Length; return ValueTask.CompletedTask; }, default);
        Assert.Equal(LlmErrorKind.ResponseTooLarge, r.ErrorKind);
        Assert.Equal(GenerationRunner.MaxResponseChars, received);
    }

    [Fact]
    public async Task Cancellation_is_reported_as_cancelled_not_failed()
    {
        var f = new ScriptedLlmFactory();
        f.Scripts["a"] = (_, ct) => ScriptedLlmFactory.Hang(ct, connected: true);
        var runner = new GenerationRunner(f, new ProviderRouter(TimeProvider.System), TimeProvider.System);
        using var cts = new CancellationTokenSource(200);
        var r = await runner.RunAsync(Settings(P("a")), new GenerationRequest(LlmTask.AnswerGeneration, "s", []), _ => ValueTask.CompletedTask, cts.Token);
        Assert.Equal(GenerationOutcome.Cancelled, r.Outcome);
        Assert.Equal(1, runner.Router.Get("a")!.Cancelled);
        Assert.Equal(0, runner.Router.Get("a")!.Failed);
    }

    [Theory]
    [InlineData("20", null, 20)]
    [InlineData(null, "6m0s", 360)]
    [InlineData(null, "250ms", 0.25)]
    [InlineData(null, "1s", 1)]
    [InlineData("99999", null, 600)]   // capped at 10 minutes
    public void Retry_after_values_are_parsed(string? header, string? reset, double seconds)
    {
        Assert.Equal(seconds, LlmProviderException.ParseRetryAfter(header, reset)!.Value.TotalSeconds, 3);
    }

    [Fact]
    public void Retry_after_http_date_is_relative_to_now()
    {
        var now = new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);
        Assert.Equal(TimeSpan.FromSeconds(30), LlmProviderException.ParseRetryAfter(now.AddSeconds(30).ToString("R"), null, now));
    }

    [Theory]
    [InlineData(402, "Insufficient Balance", LlmErrorKind.InsufficientBalance)]
    [InlineData(429, "You exceeded your current quota [insufficient_quota]", LlmErrorKind.InsufficientBalance)]
    [InlineData(400, "Your credit balance is too low to access the Anthropic API.", LlmErrorKind.InsufficientBalance)]
    [InlineData(400, "The model `gpt-x` does not exist", LlmErrorKind.ModelNotFound)]
    [InlineData(429, "Rate limit reached", LlmErrorKind.RateLimited)]
    [InlineData(408, "", LlmErrorKind.Timeout)]
    public void Error_kinds_are_refined_from_status_and_body(int status, string detail, LlmErrorKind expected) =>
        Assert.Equal(expected, LlmProviderException.Refine(LlmProviderException.KindForStatus(status), detail));
}

public class OpenAiCompatibleAdapterTests
{
    private static ProviderProfile Profile(bool stream = true) => new()
    {
        Id = "p", Name = "Test", Kind = LlmProviderKind.OpenAI, Model = "gpt-test", Endpoint = "https://api.example.test/v1", Streaming = stream,
    };

    private static async Task<List<LlmStreamItem>> Collect(ILlmProvider p, bool stream = true)
    {
        var items = new List<LlmStreamItem>();
        await foreach (var i in p.StreamAsync(new LlmRequest("sys", [new LlmMessage(LlmRole.User, "q")], "gpt-test", 0.4, 100, stream), default))
            items.Add(i);
        return items;
    }

    [Fact]
    public async Task Response_started_is_emitted_before_text()
    {
        var http = new FakeHttpHandler((_, _) => FakeHttpHandler.Sse("data: {\"choices\":[{\"delta\":{\"content\":\"A|EN|1: hi\"}}]}\n\ndata: [DONE]\n\n"));
        var items = await Collect(new OpenAiCompatibleLlmProvider(Profile(), new KeyStore("sk-test-key"), new HttpClient(http)));
        Assert.IsType<LlmResponseStarted>(items[0]);
        Assert.Equal("A|EN|1: hi", Assert.IsType<LlmTextDelta>(items[1]).Text);
    }

    [Fact]
    public async Task Non_streaming_mode_sends_stream_false_and_parses_the_message()
    {
        var http = new FakeHttpHandler((_, _) => FakeHttpHandler.Json(HttpStatusCode.OK,
            "{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"A|EN|1: whole answer\"}}],\"usage\":{\"prompt_tokens\":12,\"completion_tokens\":5}}"));
        var items = await Collect(new OpenAiCompatibleLlmProvider(Profile(false), new KeyStore("sk-test-key"), new HttpClient(http)), stream: false);
        Assert.Contains("\"stream\":false", http.Requests.Single().Body);
        Assert.DoesNotContain("stream_options", http.Requests.Single().Body);
        Assert.Equal("A|EN|1: whole answer", items.OfType<LlmTextDelta>().Single().Text);
        Assert.Equal(12, items.OfType<LlmUsage>().Single().InputTokens);
    }

    [Fact]
    public async Task A_stream_of_unreadable_events_is_a_malformed_response_not_an_empty_answer()
    {
        var http = new FakeHttpHandler((_, _) => FakeHttpHandler.Sse("data: <html>oops</html>\n\ndata: not json\n\n"));
        var ex = await Assert.ThrowsAsync<LlmProviderException>(() => Collect(new OpenAiCompatibleLlmProvider(Profile(), new KeyStore("sk-test-key"), new HttpClient(http))));
        Assert.Equal(LlmErrorKind.MalformedResponse, ex.Kind);
    }

    [Fact]
    public async Task Rate_limit_response_carries_retry_after()
    {
        var http = new FakeHttpHandler((_, _) =>
        {
            var r = FakeHttpHandler.Json((HttpStatusCode)429, "{\"error\":{\"message\":\"Rate limit reached\",\"code\":\"rate_limit_exceeded\"}}");
            r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return r;
        });
        var ex = await Assert.ThrowsAsync<LlmProviderException>(() => Collect(new OpenAiCompatibleLlmProvider(Profile(), new KeyStore("sk-test-key"), new HttpClient(http))));
        Assert.Equal(LlmErrorKind.RateLimited, ex.Kind);
        Assert.Equal(TimeSpan.FromSeconds(7), ex.RetryAfter);
    }

    [Fact]
    public async Task Insufficient_balance_is_recognised_and_the_key_never_leaks()
    {
        const string key = "sk-secret-123456";
        var http = new FakeHttpHandler((_, _) => FakeHttpHandler.Json((HttpStatusCode)402, $"{{\"error\":{{\"message\":\"Insufficient Balance for key {key}\"}}}}"));
        var profile = Profile() with { Kind = LlmProviderKind.DeepSeek, Endpoint = "https://api.deepseek.com" };
        var ex = await Assert.ThrowsAsync<LlmProviderException>(() => Collect(new OpenAiCompatibleLlmProvider(profile, new KeyStore(key), new HttpClient(http))));
        Assert.Equal(LlmErrorKind.InsufficientBalance, ex.Kind);
        Assert.DoesNotContain(key, ex.Message);
    }

    [Fact]
    public async Task Models_are_listed_sorted()
    {
        var http = new FakeHttpHandler((_, _) => FakeHttpHandler.Json(HttpStatusCode.OK, "{\"data\":[{\"id\":\"zeta\"},{\"id\":\"Alpha\"},{\"id\":\"beta\"}]}"));
        var models = await new OpenAiCompatibleLlmProvider(Profile(), new KeyStore("sk-test-key"), new HttpClient(http)).ListModelsAsync(default);
        Assert.Equal(["Alpha", "beta", "zeta"], models);
        Assert.EndsWith("/v1/models", http.Requests.Single().Request.RequestUri!.AbsolutePath);
    }
}

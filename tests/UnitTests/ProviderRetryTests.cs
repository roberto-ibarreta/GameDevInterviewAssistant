using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Settings;

namespace UnitTests;

public class ProviderRetryTests
{
    private static ProviderProfile P(string id) => new()
    {
        Id = id, Name = id.ToUpperInvariant(), Kind = LlmProviderKind.OpenAICompatible, Model = "m", Endpoint = "https://x.test/v1", TimeoutSeconds = 30, ConnectTimeoutSeconds = 5,
    };

    private static async Task<(GenerationResult Result, List<string> Calls, List<GenerationProgress> Progress)> Run(Func<int, IAsyncEnumerable<LlmStreamItem>> script)
    {
        var f = new ScriptedLlmFactory();
        var n = 0;
        f.Scripts["a"] = (_, _) => script(n++);
        var settings = new AppSettings { Providers = [P("a")], ActiveProviderId = "a" }.Normalize();
        var progress = new List<GenerationProgress>();
        var result = await new GenerationRunner(f, new ProviderRouter(TimeProvider.System), TimeProvider.System)
            .RunAsync(settings, new GenerationRequest(LlmTask.AnswerGeneration, "s", [new LlmMessage(LlmRole.User, "q")]), p => { progress.Add(p); return ValueTask.CompletedTask; }, default);
        return (result, f.Calls, progress);
    }

    [Fact]
    public async Task A_transient_network_failure_before_output_is_retried_once_on_the_same_provider()
    {
        var (r, calls, progress) = await Run(i => i == 0
            ? ScriptedLlmFactory.Fail(new LlmProviderException(LlmErrorKind.Network, "dropped"))
            : ScriptedLlmFactory.Text("A|EN|1: ok\n"));
        Assert.Equal(GenerationOutcome.Completed, r.Outcome);
        Assert.Equal(["a", "a"], calls);
        Assert.Single(progress.OfType<GenerationRetryScheduled>());
    }

    [Fact]
    public async Task Retries_are_bounded()
    {
        var (r, calls, _) = await Run(_ => ScriptedLlmFactory.Fail(new LlmProviderException(LlmErrorKind.ServerError, "503")));
        Assert.Equal(GenerationOutcome.Failed, r.Outcome);
        Assert.Equal(1 + GenerationRunner.MaxTransientRetries, calls.Count);
    }

    [Theory]
    [InlineData(LlmErrorKind.Authentication)]
    [InlineData(LlmErrorKind.ModelNotFound)]
    [InlineData(LlmErrorKind.InsufficientBalance)]
    [InlineData(LlmErrorKind.BadRequest)]
    public async Task Permanent_errors_are_not_retried(LlmErrorKind kind)
    {
        var (r, calls, progress) = await Run(_ => ScriptedLlmFactory.Fail(new LlmProviderException(kind, "no")));
        Assert.Equal(GenerationOutcome.Failed, r.Outcome);
        Assert.Single(calls);
        Assert.Empty(progress.OfType<GenerationRetryScheduled>());
    }

    [Fact]
    public async Task A_failure_after_text_arrived_is_never_retried()
    {
        var (r, calls, _) = await Run(_ => ScriptedLlmFactory.Fail(new LlmProviderException(LlmErrorKind.Network, "dropped"), afterText: "A|EN|1: half"));
        Assert.Equal(GenerationOutcome.Failed, r.Outcome);
        Assert.Single(calls);
    }

    [Fact]
    public void Rate_limits_wait_only_for_short_retry_after_hints()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), GenerationRunner.RetryDelay(LlmErrorKind.RateLimited, TimeSpan.FromSeconds(2), 0));
        Assert.Null(GenerationRunner.RetryDelay(LlmErrorKind.RateLimited, TimeSpan.FromSeconds(20), 0));
        Assert.Null(GenerationRunner.RetryDelay(LlmErrorKind.RateLimited, null, 0));
        Assert.InRange(GenerationRunner.RetryDelay(LlmErrorKind.Network, null, 0)!.Value.TotalMilliseconds, 500, 750);
        Assert.True(GenerationRunner.RetryDelay(LlmErrorKind.Timeout, null, 5)!.Value <= TimeSpan.FromSeconds(4));
    }
}

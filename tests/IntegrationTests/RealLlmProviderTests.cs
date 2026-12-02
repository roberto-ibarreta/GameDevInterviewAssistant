using InterviewAssistant.AI;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Prompting;
using InterviewAssistant.Core.Settings;

namespace IntegrationTests;

/// <summary>
/// OPT-IN tests against real AI providers (they cost money and send a sample question).
/// Enable with GDIA_LLM_TESTS=1 plus the provider's key / settings:
///   ANTHROPIC_API_KEY [GDIA_ANTHROPIC_MODEL], OPENAI_API_KEY + GDIA_OPENAI_CHAT_MODEL,
///   DEEPSEEK_API_KEY [GDIA_DEEPSEEK_MODEL], GDIA_OLLAMA_MODEL [GDIA_OLLAMA_URL].
/// </summary>
public class RealLlmProviderTests(ITestOutputHelper output)
{
    private static bool Enabled => Environment.GetEnvironmentVariable("GDIA_LLM_TESTS") == "1";
    private static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : null;

    private sealed class EnvKey(string? key) : ISecretStore
    {
        public Task SetAsync(string n, string s, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string?> GetAsync(string n, CancellationToken ct = default) => Task.FromResult(key);
        public Task<bool> ExistsAsync(string n, CancellationToken ct = default) => Task.FromResult(key is not null);
        public Task DeleteAsync(string n, CancellationToken ct = default) => Task.CompletedTask;
    }

    private async Task RunAsync(ProviderProfile profile, string? key)
    {
        var provider = new LlmProviderFactory(null, new EnvKey(key)).Create(profile);
        var health = await provider.TestConnectionAsync(CancellationToken.None);
        output.WriteLine($"Connection test: {health.IsHealthy} — {health.Message} ({health.Latency?.TotalMilliseconds:F0} ms)");
        Assert.True(health.IsHealthy, health.Message);

        var prompt = PromptComposer.Compose(DefaultPrompts.UserTemplate, new PromptContext
        {
            LatestQuestion = "What is a ScriptableObject in Unity and when would you use one?",
            AnswerLanguage = AnswerLanguageMode.Both,
            DisplayOrder = BilingualOrder.MandarinFirst,
        });
        var parser = new AnswerStreamParser();
        var aligned = new AlignedAnswer();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        double? firstToken = null;
        LlmUsage? usage = null;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        await foreach (var item in provider.StreamAsync(new LlmRequest(prompt.SystemPrompt, [new LlmMessage(LlmRole.User, prompt.UserMessage)],
                           profile.Model, profile.Temperature, profile.MaxOutputTokens, true), cts.Token))
        {
            if (item is LlmTextDelta d)
            {
                firstToken ??= sw.Elapsed.TotalMilliseconds;
                foreach (var e in parser.Push(d.Text).OfType<AnswerLineCompleted>()) aligned.Apply(e);
            }
            if (item is LlmUsage u) usage = u;
        }
        foreach (var e in parser.Complete().OfType<AnswerLineCompleted>()) aligned.Apply(e);
        output.WriteLine($"First token {firstToken:F0} ms, total {sw.ElapsedMilliseconds} ms, usage {usage?.InputTokens}/{usage?.OutputTokens}");
        foreach (var p in aligned.Of(AnswerPartKind.Answer)) output.WriteLine($"  {p.Index}: ZH {p.Mandarin} | EN {p.English}");
        foreach (var r in aligned.RawLines) output.WriteLine($"  RAW: {r}");

        Assert.NotEmpty(aligned.Of(AnswerPartKind.Answer));
        Assert.Contains(aligned.Of(AnswerPartKind.Answer), p => !string.IsNullOrEmpty(p.English) && !string.IsNullOrEmpty(p.Mandarin));
    }

    [Fact(Timeout = 180000)]
    public async Task Anthropic_real_bilingual_answer()
    {
        Assert.SkipUnless(Enabled && Env("ANTHROPIC_API_KEY") is not null, "Set GDIA_LLM_TESTS=1 and ANTHROPIC_API_KEY.");
        await RunAsync(new ProviderProfile { Id = "a", Name = "Anthropic", Kind = LlmProviderKind.Anthropic, Model = Env("GDIA_ANTHROPIC_MODEL") ?? "claude-opus-5-5" }, Env("ANTHROPIC_API_KEY"));
    }

    [Fact(Timeout = 180000)]
    public async Task OpenAi_real_bilingual_answer()
    {
        Assert.SkipUnless(Enabled && Env("OPENAI_API_KEY") is not null && Env("GDIA_OPENAI_CHAT_MODEL") is not null, "Set GDIA_LLM_TESTS=1, OPENAI_API_KEY and GDIA_OPENAI_CHAT_MODEL.");
        await RunAsync(new ProviderProfile { Id = "o", Name = "OpenAI", Kind = LlmProviderKind.OpenAI, Endpoint = "https://api.openai.com/v1", Model = Env("GDIA_OPENAI_CHAT_MODEL")!, SendTemperature = false, MaxOutputTokens = 4000 }, Env("OPENAI_API_KEY"));
    }

    [Fact(Timeout = 180000)]
    public async Task DeepSeek_real_bilingual_answer()
    {
        Assert.SkipUnless(Enabled && Env("DEEPSEEK_API_KEY") is not null, "Set GDIA_LLM_TESTS=1 and DEEPSEEK_API_KEY.");
        await RunAsync(new ProviderProfile { Id = "d", Name = "DeepSeek", Kind = LlmProviderKind.DeepSeek, Endpoint = "https://api.deepseek.com", Model = Env("GDIA_DEEPSEEK_MODEL") ?? "deepseek-flash", MaxOutputTokens = 2000 }, Env("DEEPSEEK_API_KEY"));
    }

    [Fact(Timeout = 300000)]
    public async Task Ollama_real_bilingual_answer()
    {
        Assert.SkipUnless(Enabled && Env("GDIA_OLLAMA_MODEL") is not null, "Set GDIA_LLM_TESTS=1 and GDIA_OLLAMA_MODEL (and a running Ollama).");
        await RunAsync(new ProviderProfile { Id = "l", Name = "Ollama", Kind = LlmProviderKind.Ollama, AuthMethod = ProviderAuthMethod.None, Endpoint = Env("GDIA_OLLAMA_URL") ?? "http://localhost:11434", Model = Env("GDIA_OLLAMA_MODEL")!, MaxOutputTokens = 2000, TimeoutSeconds = 280 }, null);
    }
}

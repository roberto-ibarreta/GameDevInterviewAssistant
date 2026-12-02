using System.Text;
using InterviewAssistant.AI;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Evaluation;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Language;

namespace IntegrationTests;

/// <summary>
/// OPT-IN: writes a Markdown answer-quality report for the whole evaluation corpus (docs/ANSWER_QUALITY_EVALUATION.md).
///   GDIA_EVAL_REPORT=&lt;file.md&gt;               required; output path
///   GDIA_EVAL_PROVIDER=anthropic|openai|deepseek|ollama   optional; default = offline mock (pipeline check only)
///   plus the provider's key / model variables as in RealLlmProviderTests (ANTHROPIC_API_KEY, OPENAI_API_KEY + GDIA_OPENAI_CHAT_MODEL, …)
///   GDIA_EVAL_LANGUAGE=Both|EnglishOnly|MandarinOnly (default Both), GDIA_EVAL_LIMIT=&lt;n&gt; (default all)
/// A real provider run costs money. Structural checks are automatic; correctness and naturalness need human review.
/// </summary>
public class AnswerQualityReport(ITestOutputHelper output)
{
    private static string? Env(string n) => Environment.GetEnvironmentVariable(n) is { Length: > 0 } v ? v : null;

    private sealed class EnvKey(string? key) : ISecretStore
    {
        public Task SetAsync(string n, string s, CancellationToken ct = default) => Task.CompletedTask;
        public Task<string?> GetAsync(string n, CancellationToken ct = default) => Task.FromResult(key);
        public Task<bool> ExistsAsync(string n, CancellationToken ct = default) => Task.FromResult(key is not null);
        public Task DeleteAsync(string n, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Settings(AppSettings s) : ISettingsService
    {
        public AppSettings Current { get; } = s;
        public event EventHandler<SettingsChangedEventArgs>? Changed { add { } remove { } }
        public Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> update, CancellationToken ct = default) => Task.FromResult(Current);
    }

    [Fact(Timeout = 3_600_000)]
    public async Task Write_answer_quality_report()
    {
        var path = Env("GDIA_EVAL_REPORT");
        Assert.SkipWhen(path is null, "Set GDIA_EVAL_REPORT to write the answer-quality report.");

        var (profile, key) = (Env("GDIA_EVAL_PROVIDER") ?? "mock").ToLowerInvariant() switch
        {
            "anthropic" => (new ProviderProfile { Id = "eval", Name = "Anthropic", Kind = LlmProviderKind.Anthropic, Model = Env("GDIA_ANTHROPIC_MODEL") ?? "claude-opus-5-5", AnthropicEffort = "low" }, Env("ANTHROPIC_API_KEY")),
            "openai" => (new ProviderProfile { Id = "eval", Name = "OpenAI", Kind = LlmProviderKind.OpenAI, Endpoint = "https://api.openai.com/v1", Model = Env("GDIA_OPENAI_CHAT_MODEL") ?? "", SendTemperature = false }, Env("OPENAI_API_KEY")),
            "deepseek" => (new ProviderProfile { Id = "eval", Name = "DeepSeek", Kind = LlmProviderKind.DeepSeek, Endpoint = "https://api.deepseek.com", Model = Env("GDIA_DEEPSEEK_MODEL") ?? "" }, Env("DEEPSEEK_API_KEY")),
            "ollama" => (new ProviderProfile { Id = "eval", Name = "Ollama", Kind = LlmProviderKind.Ollama, AuthMethod = ProviderAuthMethod.None, Endpoint = Env("GDIA_OLLAMA_URL") ?? "http://localhost:11434", Model = Env("GDIA_OLLAMA_MODEL") ?? "" }, null),
            _ => (ProviderProfile.CreateMock(), null),
        };
        var language = Enum.TryParse<AnswerLanguageMode>(Env("GDIA_EVAL_LANGUAGE"), out var l) ? l : AnswerLanguageMode.Both;
        var settings = new AppSettings { Providers = [profile], ActiveProviderId = profile.Id, Language = new LanguageSettings { AnswerLanguage = language } }.Normalize();
        var pinyin = new PinyinService();
        var runner = new AnswerEvaluationRunner(
            new GenerationRunner(new LlmProviderFactory(new MockLlmOptions(), new EnvKey(key)), new ProviderRouter(TimeProvider.System), TimeProvider.System),
            pinyin, new Settings(settings));

        var cases = EvaluationCorpus.Cases.Take(int.TryParse(Env("GDIA_EVAL_LIMIT"), out var n) ? n : int.MaxValue).ToList();
        var (summary, runs) = await runner.BenchmarkAsync(cases, new Progress<string>(output.WriteLine), CancellationToken.None);

        var sb = new StringBuilder();
        sb.AppendLine($"# Answer quality run — {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine();
        sb.AppendLine($"Provider: **{profile.Name}** (`{profile.Kind}`, model `{profile.Model}`) · language mode `{language}` · {cases.Count} questions");
        if (summary.IsMockProvider) sb.AppendLine().AppendLine("> MOCK provider: canned answers. This run validates the pipeline and the structural checks only; it says nothing about model quality.");
        sb.AppendLine().AppendLine("## Latency (measured, ms)").AppendLine().AppendLine("```").Append(summary).AppendLine("```");
        sb.AppendLine().AppendLine("## Structural results by domain").AppendLine();
        sb.AppendLine("| Domain | Cases | Structure passed | Mentions an expected concept |").AppendLine("|---|---|---|---|");
        foreach (var g in runs.GroupBy(r => r.Case.Domain))
            sb.AppendLine($"| {g.Key} | {g.Count()} | {g.Count(r => r.Structure.Passed)} | {g.Count(r => r.Structure.MentionsExpectedConcept)} |");
        sb.AppendLine().AppendLine("## Per question (for human review)").AppendLine();
        foreach (var r in runs)
        {
            sb.AppendLine($"### {r.Case.Id} · {r.Case.Domain} · {r.Case.Question}");
            sb.AppendLine($"- Outcome: {r.Result.Outcome}" + (r.Result.Error is { } e ? $" — {e}" : "") + $" · first sentence {r.Timings.FirstSentenceMs:F0} ms · complete {r.Timings.TotalMs:F0} ms · {r.Structure.EnglishWords} EN words / {r.Structure.MandarinChars} 汉字");
            foreach (var c in r.Structure.Checks) sb.AppendLine($"- {(c.Passed ? "✔" : "✘")} {c.Name}: {c.Detail}");
            if (r.EnglishText.Length > 0) sb.AppendLine($"- EN: {r.EnglishText}");
            if (r.MandarinText.Length > 0) sb.AppendLine($"- ZH: {r.MandarinText}");
            sb.AppendLine("- Human review: correctness __/5 · relevance __/5 · natural spoken __/5 · concise __/5 · terminology __/5 · EN/ZH consistency __/5 · Pinyin readability __/5");
            sb.AppendLine();
        }
        await File.WriteAllTextAsync(path!, sb.ToString(), Encoding.UTF8);
        output.WriteLine(summary.ToString());
        Assert.Equal(cases.Count, runs.Count);
    }
}

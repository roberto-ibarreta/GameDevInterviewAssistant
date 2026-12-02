using System.Collections.Concurrent;
using InterviewAssistant.AI;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;

namespace UnitTests;

public class SessionSummaryTests
{
    private static readonly SessionRecord Session = new("s", "Unity round", SessionKind.Live, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddHours(1), "Mock", "m", "{}", "");

    private static List<TranscriptLine> Lines(int count) => Enumerable.Range(0, count).Select(i => new TranscriptLine
    {
        SourceSegmentId = i, Channel = i % 2 == 0 ? AudioChannel.Interviewer : AudioChannel.Candidate,
        Text = i % 2 == 0 ? $"Question {i}: how does client-side prediction handle packet loss in scenario {i}?" : $"Answer {i}: I would buffer inputs and reconcile with the server snapshot number {i}.",
        Start = TimeSpan.FromSeconds(i * 10), End = TimeSpan.FromSeconds(i * 10 + 8),
    }).ToList();

    [Fact]
    public async Task Short_session_is_summarized_in_one_pass_with_the_offline_provider()
    {
        var runner = new GenerationRunner(new LlmProviderFactory(new MockLlmOptions { ChunkDelay = TimeSpan.Zero, FirstTokenDelay = TimeSpan.Zero, ChunkSize = 200 }),
            new ProviderRouter(TimeProvider.System), TimeProvider.System);
        var s = await new SessionSummarizer(runner).SummarizeAsync(Session, Lines(6), "Both", new AppSettings(), DateTimeOffset.UtcNow, null, default);
        Assert.Equal("single pass", s.Method);
        Assert.Contains("Mock provider", s.Generated.Overview.English);
        Assert.Contains(s.Generated.Topics, t => t.English == "client-side prediction" && t.Mandarin == "客户端预测");
        Assert.Equal(3, s.Generated.QuestionsAsked.Count);
    }

    [Fact]
    public async Task Long_session_is_summarized_hierarchically_and_no_request_carries_the_whole_transcript()
    {
        var requests = new ConcurrentQueue<LlmRequest>();
        var f = new ScriptedLlmFactory();
        f.Scripts["s"] = (req, _) =>
        {
            requests.Enqueue(req);
            return req.SystemPrompt.Contains("structured-task: summary-part")
                ? ScriptedLlmFactory.Text("""{"notes":"- discussed prediction"}""")
                : ScriptedLlmFactory.Text("""{"overview":{"english":"We discussed prediction.","mandarin":"讨论了预测。"},"topics":[{"english":"Prediction","mandarin":"预测"}]}""");
        };
        var profile = new ProviderProfile { Id = "s", Name = "Scripted", Kind = LlmProviderKind.OpenAICompatible, Model = "m", Endpoint = "https://x.test/v1" };
        var settings = new AppSettings { Providers = [profile], ActiveProviderId = "s" }.Normalize();
        var lines = Lines(600);
        var transcript = SessionSummarizer.Transcript(lines);
        var s = await new SessionSummarizer(new GenerationRunner(f, new ProviderRouter(TimeProvider.System), TimeProvider.System))
            .SummarizeAsync(Session, lines, "English", settings, DateTimeOffset.UtcNow, null, default);

        var parts = SessionSummarizer.Parts(transcript).Count;
        Assert.True(parts > 3);
        Assert.Equal($"hierarchical ({parts} parts)", s.Method);
        Assert.Equal(parts + 1, requests.Count);
        Assert.All(requests, r => Assert.True(r.Messages.Single().Content.Length < transcript.Length / 2));
        Assert.Equal("We discussed prediction.", s.Generated.Overview.English);
        Assert.Equal("", s.Generated.Overview.Mandarin); // English-only summary
        Assert.Contains("Do not infer or speculate about hiring outcomes", requests.Last().SystemPrompt);
    }

    [Fact]
    public void Removed_lines_and_ai_suggestions_are_not_part_of_the_summarized_transcript()
    {
        var lines = Lines(2);
        lines.Add(new TranscriptLine { Channel = AudioChannel.Candidate, Text = "noise", Removed = true, Start = TimeSpan.FromSeconds(99) });
        var t = SessionSummarizer.Transcript(lines);
        Assert.DoesNotContain("noise", t);
        Assert.StartsWith("[00:00] Interviewer:", t);
    }

    [Fact]
    public void Markdown_rendering_is_editable_text() =>
        Assert.Contains("## Major technical topics\n- Netcode / 网络同步", SessionSummarizer.ToMarkdown(new SummaryContent { Overview = new("x", ""), Topics = [new("Netcode", "网络同步")] }).Replace("\r\n", "\n"));
}

using InterviewAssistant.Core.Answers;

namespace UnitTests;

public class AnswerStreamParserTests
{
    private const string Sample =
        "A|ZH|1: 我会用服务器权威的架构。\n" +
        "A|EN|1: I'd use a server-authoritative architecture.\n" +
        "A|ZH|2: 客户端先做预测。\n" +
        "A|EN|2: The client predicts locally.\n" +
        "C|EN|1: Prediction — apply input immediately.\n" +
        "F|EN|1: Want me to cover lag compensation?\n";

    private static List<AnswerLineCompleted> ParseInChunks(string text, int chunkSize)
    {
        var p = new AnswerStreamParser();
        var events = new List<AnswerParseEvent>();
        for (var i = 0; i < text.Length; i += chunkSize)
            events.AddRange(p.Push(text.Substring(i, Math.Min(chunkSize, text.Length - i))));
        events.AddRange(p.Complete());
        return events.OfType<AnswerLineCompleted>().ToList();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(1000)]
    public void Parses_identically_regardless_of_chunk_boundaries(int chunkSize)
    {
        var lines = ParseInChunks(Sample, chunkSize);
        Assert.Equal(6, lines.Count);
        Assert.Equal(new AnswerLineCompleted(AnswerPartKind.Answer, AnswerLang.Mandarin, 1, "我会用服务器权威的架构。"), lines[0]);
        Assert.Equal(new AnswerLineCompleted(AnswerPartKind.Answer, AnswerLang.English, 1, "I'd use a server-authoritative architecture."), lines[1]);
        Assert.Equal(AnswerPartKind.Concept, lines[4].Kind);
        Assert.Equal(AnswerPartKind.FollowUp, lines[5].Kind);
    }

    [Fact]
    public void Emits_partial_events_before_line_completes()
    {
        var p = new AnswerStreamParser();
        Assert.Empty(p.Push("A|EN|1"));
        var partial = p.Push(": I'd use");
        var e = Assert.IsType<AnswerLinePartial>(Assert.Single(partial));
        Assert.Equal("I'd use", e.Text);
        var more = p.Push(" prediction");
        Assert.Equal("I'd use prediction", Assert.IsType<AnswerLinePartial>(Assert.Single(more)).Text);
        var done = p.Push(".\n");
        Assert.Contains(done, x => x is AnswerLineCompleted { Text: "I'd use prediction." });
    }

    [Fact]
    public void Flushes_last_line_without_trailing_newline()
    {
        var p = new AnswerStreamParser();
        p.Push("A|EN|1: Last line");
        var done = p.Complete();
        Assert.Equal("Last line", Assert.IsType<AnswerLineCompleted>(Assert.Single(done)).Text);
    }

    [Fact]
    public void Tolerates_crlf_whitespace_bullets_case_and_fullwidth_colon()
    {
        var lines = ParseInChunks(" - a | zh | 2 ：你好\r\n**A|EN|2:** Hello\r\n", 4);
        Assert.Equal(2, lines.Count);
        Assert.Equal((AnswerPartKind.Answer, AnswerLang.Mandarin, 2, "你好"), (lines[0].Kind, lines[0].Lang, lines[0].Index, lines[0].Text));
        Assert.Equal((AnswerLang.English, 2, "Hello"), (lines[1].Lang, lines[1].Index, lines[1].Text));
    }

    [Fact]
    public void Missing_index_is_auto_assigned_per_kind_and_language()
    {
        var lines = ParseInChunks("A|ZH: 一\nA|EN: one\nA|ZH: 二\nA|EN: two\n", 5);
        Assert.Equal([1, 1, 2, 2], lines.Select(l => l.Index));
    }

    [Fact]
    public void Untagged_text_is_reported_as_raw_not_merged()
    {
        var lines = ParseInChunks("Sure! Here's my answer:\nA|EN|1: Real line\n```\n", 6);
        Assert.Equal(AnswerPartKind.Raw, lines[0].Kind);
        Assert.Equal("Sure! Here's my answer:", lines[0].Text);
        Assert.Equal(AnswerPartKind.Answer, lines[1].Kind);
        Assert.Equal(2, lines.Count); // code fence ignored
    }

    [Fact]
    public void Aligned_answer_pairs_languages_by_index()
    {
        var aligned = new AlignedAnswer();
        foreach (var l in ParseInChunks(Sample, 5)) aligned.Apply(l);
        var answers = aligned.Of(AnswerPartKind.Answer).ToList();
        Assert.Equal(2, answers.Count);
        Assert.Equal("客户端先做预测。", answers[1].Mandarin);
        Assert.Equal("The client predicts locally.", answers[1].English);
        Assert.Equal("I'd use a server-authoritative architecture. The client predicts locally.", aligned.JoinEnglish());
        Assert.Equal("我会用服务器权威的架构。客户端先做预测。", aligned.JoinMandarin());
    }
}

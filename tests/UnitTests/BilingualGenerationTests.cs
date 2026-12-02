using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Conversation;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Prompting;

namespace UnitTests;

public class StreamParserHardeningTests
{
    private static List<AnswerLineCompleted> Parse(string text, int chunk = 3)
    {
        var p = new AnswerStreamParser();
        var events = new List<AnswerParseEvent>();
        for (var i = 0; i < text.Length; i += chunk) events.AddRange(p.Push(text.Substring(i, Math.Min(chunk, text.Length - i))));
        events.AddRange(p.Complete());
        return events.OfType<AnswerLineCompleted>().ToList();
    }

    [Fact]
    public void Duplicate_index_is_renumbered_instead_of_overwriting_the_earlier_sentence()
    {
        var p = new AnswerStreamParser();
        var lines = new List<AnswerLineCompleted>();
        foreach (var e in p.Push("A|EN|1: First.\nA|EN|1: Second.\nA|EN|2: Third.\n")) if (e is AnswerLineCompleted c) lines.Add(c);
        Assert.Equal([1, 2, 3], lines.Select(l => l.Index));
        Assert.Equal(2, p.Stats.DuplicateIndexes); // the second "1" and the then-taken "2" are both renumbered
        var aligned = new AlignedAnswer();
        foreach (var l in lines) aligned.Apply(l);
        Assert.Equal("First. Second. Third.", aligned.JoinEnglish());
    }

    [Fact]
    public void Mislabelled_language_is_corrected_and_flagged_never_shown_under_the_wrong_label()
    {
        var lines = Parse("A|ZH|1: I would use server authority.\nA|EN|1: 我会用服务器权威。\nA|ZH|2: 我会用 RPC 同步。\n");
        Assert.Equal(AnswerLang.English, lines[0].Lang);
        Assert.True(lines[0].LanguageCorrected);
        Assert.Equal(AnswerLang.Mandarin, lines[1].Lang);
        Assert.True(lines[1].LanguageCorrected);
        Assert.False(lines[2].LanguageCorrected); // mixed Chinese + English term stays Mandarin
    }

    [Fact]
    public void Missing_indexes_unexpected_languages_and_raw_text_are_handled()
    {
        var p = new AnswerStreamParser();
        var events = p.Push("Sure! Here is my answer:\nA|EN|3: Third first.\nA|ZH|3: 第三句。\nC|EN: concept without index\n").Concat(p.Complete()).OfType<AnswerLineCompleted>().ToList();
        Assert.Equal(AnswerPartKind.Raw, events[0].Kind);
        Assert.Equal(3, events[1].Index);
        Assert.Equal(1, events.Single(e => e.Kind == AnswerPartKind.Concept).Index);
        Assert.Equal(new AnswerParseStats(3, 1, 0, 0), p.Stats);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(64)]
    public void Arbitrary_chunk_boundaries_give_identical_results(int chunk)
    {
        const string text = "**A|ZH|1:** 我会先确认需求。\nA|EN|1: I'd confirm the requirements first.\nK|EN|1: How many players?\nK|ZH|1: 有多少玩家？";
        var lines = Parse(text, chunk);
        Assert.Equal(4, lines.Count);
        Assert.Equal("我会先确认需求。", lines[0].Text);
        Assert.Equal("有多少玩家？", lines[3].Text);
        Assert.All(lines, l => Assert.False(l.LanguageCorrected));
    }
}

public class ResponseShapingTests
{
    [Theory]
    [InlineData(ResponseLength.VeryShort, "about 10-25 English words")]
    [InlineData(ResponseLength.Short, "about 25-50 English words")]
    [InlineData(ResponseLength.Natural, "about 35-90 English words")]
    [InlineData(ResponseLength.Detailed, "about 90-180 English words")]
    public void Response_length_is_in_the_protocol(ResponseLength length, string expected) =>
        Assert.Contains(expected, AppPolicy.OutputProtocol(AnswerLanguageMode.Both, BilingualOrder.MandarinFirst, ResponseStyle.NaturalSpoken, length, DialogueType.TechnicalQuestion));

    [Fact]
    public void Shorter_and_more_detail_styles_cap_or_raise_the_length()
    {
        Assert.Equal(ResponseLength.Short, AppPolicy.EffectiveLength(ResponseStyle.ShortDirect, ResponseLength.Detailed));
        Assert.Equal(ResponseLength.VeryShort, AppPolicy.EffectiveLength(ResponseStyle.ShortDirect, ResponseLength.VeryShort));
        Assert.Equal(ResponseLength.Detailed, AppPolicy.EffectiveLength(ResponseStyle.DetailedTechnical, ResponseLength.Natural));
        Assert.Equal(ResponseLength.Natural, AppPolicy.EffectiveLength(ResponseStyle.Behavioral, ResponseLength.Natural));
    }

    [Theory]
    [InlineData(DialogueType.Closing, "questions the candidate could ask about the role")]
    [InlineData(DialogueType.Introduction, "only from the verified profile")]
    [InlineData(DialogueType.ClarificationRequest, "Stay consistent with the candidate's own words")]
    [InlineData(DialogueType.ExperienceQuestion, "Never invent experience")]
    public void Dialogue_situation_shapes_the_suggestion(DialogueType type, string expected) =>
        Assert.Contains(expected, AppPolicy.OutputProtocol(AnswerLanguageMode.EnglishOnly, BilingualOrder.EnglishFirst, ResponseStyle.NaturalSpoken, ResponseLength.Natural, type));

    [Fact]
    public void Spoken_lines_and_reference_notes_are_distinguished()
    {
        var protocol = AppPolicy.OutputProtocol(AnswerLanguageMode.Both, BilingualOrder.EnglishFirst, ResponseStyle.NaturalSpoken);
        Assert.Contains("A = sentence the candidate can say aloud", protocol);
        Assert.Contains("C = short technical reference note for the candidate to glance at (not to be read aloud)", protocol);
    }

    [Theory]
    [InlineData(AnswerLanguageMode.EnglishOnly, BilingualOrder.MandarinFirst, "EN")]
    [InlineData(AnswerLanguageMode.MandarinOnly, BilingualOrder.EnglishFirst, "ZH")]
    [InlineData(AnswerLanguageMode.Both, BilingualOrder.EnglishFirst, "EN,ZH")]
    [InlineData(AnswerLanguageMode.Both, BilingualOrder.MandarinFirst, "ZH,EN")]
    public void Language_mode_and_order_select_protocol_languages(AnswerLanguageMode mode, BilingualOrder order, string langs) =>
        Assert.Contains($"{AppPolicy.ProtocolLanguagesMarker} {langs}\n",
            AppPolicy.OutputProtocol(mode, order, ResponseStyle.NaturalSpoken, ResponseLength.Natural, DialogueType.TechnicalQuestion).Replace("\r\n", "\n"));
}

using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Language;

namespace UnitTests;

public class PinyinServiceTests
{
    private static readonly PinyinService Service = new();

    private static string Marks(string text) => Service.Render(Service.Convert(text), PinyinFormat.ToneMarks);

    [Fact]
    public void Library_phrase_lookup_is_available_for_pinned_version()
    {
        // Guards against a ToolGood upgrade silently disabling conflict detection.
        Assert.True(Service.PhraseSpansAvailable);
    }

    [Theory]
    [InlineData("银行", "yín háng")]
    [InlineData("行走", "xíng zǒu")]
    [InlineData("重要", "zhòng yào")]
    [InlineData("重新", "chóng xīn")]
    [InlineData("长大", "zhǎng dà")]
    [InlineData("长度", "cháng dù")]
    [InlineData("调试", "tiáo shì")]
    [InlineData("调用", "diào yòng")]
    [InlineData("还是", "hái shì")]
    [InlineData("还钱", "huán qián")]
    [InlineData("觉得", "jué de")]
    [InlineData("睡觉", "shuì jiào")]
    public void Polyphonic_characters_resolve_from_phrase_context(string text, string expected)
    {
        Assert.Equal(expected, Marks(text));
    }

    [Fact]
    public void Override_corrects_library_overlapping_phrase_error()
    {
        // ToolGood alone reads 重 as zhòng here because 器重 overlaps 重新.
        var r = Service.Convert("我们用服务器重新同步状态");
        Assert.Equal("wǒ men yòng fú wù qì chóng xīn tóng bù zhuàng tài", Service.Render(r, PinyinFormat.ToneMarks));
        Assert.False(r.HasUncertainReadings);
    }

    [Fact]
    public void Override_dictionary_handles_reduplicated_counting_verb()
    {
        Assert.Equal("shǔ yī shǔ", Marks("数一数"));
        Assert.Equal("yī háng dài mǎ", Marks("一行代码"));
    }

    [Theory]
    // Silent library errors found by probing common words; regression-guarded here.
    [InlineData("为什么", "wèi shén me")]
    [InlineData("都是", "dōu shì")]
    [InlineData("我们都会用", "wǒ men dōu huì yòng")]
    [InlineData("首都", "shǒu dū")]
    [InlineData("还有", "hái yǒu")]
    [InlineData("回调", "huí diào")]
    public void Known_library_errors_are_corrected(string text, string expected)
    {
        Assert.Equal(expected, Marks(text));
    }

    [Fact]
    public void Unresolvable_polyphone_is_marked_uncertain_with_alternatives()
    {
        var r = Service.Convert("这行");
        var token = r.Tokens.Single(t => t.Source == "行");
        Assert.True(token.IsUncertain);
        Assert.Contains("háng", token.Alternatives);
        Assert.Contains("xíng", token.Alternatives);
        Assert.EndsWith("(?)", Service.Render(r, PinyinFormat.ToneMarks));
    }

    [Fact]
    public void Common_particles_are_not_flagged()
    {
        var r = Service.Convert("我觉得这个方案好了。");
        Assert.False(r.HasUncertainReadings);
    }

    [Fact]
    public void English_technical_terms_are_preserved_in_mixed_sentences()
    {
        Assert.Equal("wǒ men yòng Unity zuò ECS xì tǒng.", Marks("我们用Unity做ECS系统。"));
        var mixed = Marks("用C#写async/await代码，走UDP而不是TCP");
        Assert.Contains("C#", mixed);
        Assert.Contains("async/await", mixed);
        Assert.Contains("UDP", mixed);
        Assert.Contains("TCP", mixed);
    }

    [Fact]
    public void Chinese_punctuation_is_mapped_and_spaced()
    {
        Assert.Equal("nǐ hǎo, shì jiè!", Marks("你好，世界！"));
        Assert.Equal("wèi shén me?", Marks("为什么？"));
    }

    [Fact]
    public void Tone_numbers_format_handles_umlaut_and_neutral_tone()
    {
        var r = Service.Convert("绿色的");
        Assert.Equal("lü4 se4 de5", Service.Render(r, PinyinFormat.ToneNumbers));
    }

    [Fact]
    public void No_tone_format_strips_marks_but_keeps_umlaut()
    {
        Assert.Equal("lü se de", Service.Render(Service.Convert("绿色的"), PinyinFormat.NoTones));
        Assert.Equal("zhong guo", Service.Render(Service.Convert("中国"), PinyinFormat.NoTones));
    }

    [Fact]
    public void Same_result_can_be_rendered_in_every_format_without_reconversion()
    {
        var r = Service.Convert("服务器");
        Assert.Equal("fú wù qì", Service.Render(r, PinyinFormat.ToneMarks));
        Assert.Equal("fu2 wu4 qi4", Service.Render(r, PinyinFormat.ToneNumbers));
        Assert.Equal("fu wu qi", Service.Render(r, PinyinFormat.NoTones));
    }

    [Fact]
    public void Empty_and_latin_only_text_is_passed_through()
    {
        Assert.Equal("", Marks(""));
        Assert.Equal("Unity and Godot", Marks("Unity and Godot"));
    }

    [Fact]
    public void Conversion_is_thread_safe()
    {
        const string text = "客户端先做预测，然后根据服务器快照进行和解。";
        var expected = Marks(text);
        var results = new string[64];
        Parallel.For(0, results.Length, i => results[i] = Marks(text));
        Assert.All(results, r => Assert.Equal(expected, r));
    }

    [Theory]
    [InlineData("zhōng", PinyinFormat.ToneNumbers, "zhong1")]
    [InlineData("guó", PinyinFormat.ToneNumbers, "guo2")]
    [InlineData("hǎo", PinyinFormat.ToneNumbers, "hao3")]
    [InlineData("shì", PinyinFormat.ToneNumbers, "shi4")]
    [InlineData("le", PinyinFormat.ToneNumbers, "le5")]
    [InlineData("nǚ", PinyinFormat.ToneNumbers, "nü3")]
    [InlineData("lǜ", PinyinFormat.NoTones, "lü")]
    [InlineData("lǜ", PinyinFormat.ToneMarks, "lǜ")]
    public void ToneConverter_formats_syllables(string input, PinyinFormat format, string expected)
    {
        Assert.Equal(expected, ToneConverter.Format(input, format));
    }

    [Fact]
    public void Segmenter_keeps_technical_tokens_intact()
    {
        var runs = MixedScriptSegmenter.Segment("用.NET和C++做client-side prediction");
        Assert.Contains(runs, r => r.Text == ".NET" && r.Kind == PinyinTokenKind.Latin);
        Assert.Contains(runs, r => r.Text == "C++" && r.Kind == PinyinTokenKind.Latin);
        Assert.Contains(runs, r => r.Text == "client-side" && r.Kind == PinyinTokenKind.Latin);
    }
}

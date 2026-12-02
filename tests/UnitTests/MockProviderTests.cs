using InterviewAssistant.AI;
using InterviewAssistant.Audio;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Prompting;
using InterviewAssistant.Transcription;

namespace UnitTests;

public class MockProviderTests
{
    private static LlmRequest Request(AnswerLanguageMode mode, BilingualOrder order, string question)
    {
        var p = PromptComposer.Compose(DefaultPrompts.UserTemplate, new PromptContext { LatestQuestion = question, AnswerLanguage = mode, DisplayOrder = order });
        return new LlmRequest(p.SystemPrompt, [new LlmMessage(LlmRole.User, p.UserMessage)], "mock", 0, 500, true);
    }

    [Fact]
    public void Mock_llm_is_deterministic()
    {
        var r = Request(AnswerLanguageMode.Both, BilingualOrder.MandarinFirst, "Explain ScriptableObject");
        Assert.Equal(MockLlmProvider.BuildResponse(r), MockLlmProvider.BuildResponse(r));
    }

    [Fact]
    public void Mock_llm_interleaves_languages_in_requested_order()
    {
        var text = MockLlmProvider.BuildResponse(Request(AnswerLanguageMode.Both, BilingualOrder.EnglishFirst, "Godot signals?"));
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("A|EN|1:", lines[0]);
        Assert.StartsWith("A|ZH|1:", lines[1]);
        Assert.StartsWith("A|EN|2:", lines[2]);
    }

    [Fact]
    public async Task Mock_llm_stream_parses_into_complete_aligned_answer()
    {
        var provider = new MockLlmProvider(new MockLlmOptions { ChunkDelay = TimeSpan.Zero, FirstTokenDelay = TimeSpan.Zero, ChunkSize = 4 });
        var parser = new AnswerStreamParser();
        var aligned = new AlignedAnswer();
        await foreach (var item in provider.StreamAsync(Request(AnswerLanguageMode.Both, BilingualOrder.MandarinFirst, "garbage collection"), CancellationToken.None))
        {
            if (item is LlmTextDelta d)
                foreach (var e in parser.Push(d.Text).OfType<AnswerLineCompleted>()) aligned.Apply(e);
        }
        foreach (var e in parser.Complete().OfType<AnswerLineCompleted>()) aligned.Apply(e);
        Assert.Empty(aligned.RawLines);
        Assert.All(aligned.Of(AnswerPartKind.Answer), p => { Assert.NotNull(p.English); Assert.NotNull(p.Mandarin); });
    }

    [Fact]
    public async Task Mock_llm_honours_cancellation()
    {
        var provider = new MockLlmProvider(new MockLlmOptions { ChunkDelay = TimeSpan.FromMilliseconds(50), FirstTokenDelay = TimeSpan.Zero });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(120));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in provider.StreamAsync(Request(AnswerLanguageMode.Both, BilingualOrder.MandarinFirst, "x"), cts.Token)) { }
        });
    }

    [Fact]
    public async Task Mock_transcription_emits_growing_partials_then_final()
    {
        var provider = new MockTranscriptionProvider(new MockTranscriptionOptions
        {
            Script = [new ScriptedUtterance(AudioChannel.Interviewer, "How do you use signals?", TimeSpan.Zero)],
            GapScale = 0,
            PartialInterval = TimeSpan.Zero,
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var updates = new List<TranscriptUpdate>();
        try
        {
            await foreach (var u in provider.TranscribeAsync(AudioChannel.Interviewer, new IdleAudioStreamSource().ReadAsync(new AudioStreamRequest(AudioChannel.Interviewer, 16000, new SessionClock(TimeProvider.System)), cts.Token),
                new TranscriptionOptions(TranscriptionLanguageMode.AutoEnglishMandarin, []), cts.Token))
            {
                updates.Add(u);
                if (u.IsFinal) break;
            }
        }
        finally
        {
            await cts.CancelAsync();
        }

        Assert.True(updates.Count >= 3);
        Assert.All(updates[..^1], u => Assert.False(u.IsFinal));
        Assert.True(updates[^1].IsFinal);
        Assert.Equal("How do you use signals?", updates[^1].Text);
        Assert.Single(updates.Select(u => u.UtteranceId).Distinct());
        for (var i = 1; i < updates.Count; i++) Assert.True(updates[i].Text.Length >= updates[i - 1].Text.Length);
    }

    [Theory]
    [InlineData(TranscriptionLanguageMode.EnglishOnly, "Mandarin")]
    [InlineData(TranscriptionLanguageMode.MandarinOnly, "English")]
    public async Task Mock_transcription_respects_language_mode(TranscriptionLanguageMode mode, string excluded)
    {
        var provider = new MockTranscriptionProvider(new MockTranscriptionOptions
        {
            Script =
            [
                new ScriptedUtterance(AudioChannel.Interviewer, "What is ECS?", TimeSpan.Zero),
                new ScriptedUtterance(AudioChannel.Interviewer, "什么是实体组件系统？", TimeSpan.Zero),
            ],
            GapScale = 0, PartialInterval = TimeSpan.Zero,
        });
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var finals = new List<TranscriptUpdate>();
        try
        {
            await foreach (var u in provider.TranscribeAsync(AudioChannel.Interviewer, new IdleAudioStreamSource().ReadAsync(new AudioStreamRequest(AudioChannel.Interviewer, 16000, new SessionClock(TimeProvider.System)), cts.Token),
                new TranscriptionOptions(mode, []), cts.Token))
                if (u.IsFinal) finals.Add(u);
        }
        catch (OperationCanceledException) { }

        Assert.Single(finals);
        Assert.NotEqual(excluded, finals[0].Language.ToString());
    }

    [Fact]
    public void Factory_reports_real_adapters_as_not_yet_supported()
    {
        var f = new LlmProviderFactory();
        Assert.True(f.IsSupported(LlmProviderKind.Mock));
        Assert.False(f.IsSupported(LlmProviderKind.Anthropic));
        Assert.Throws<NotSupportedException>(() => f.Create(new InterviewAssistant.Core.Settings.ProviderProfile { Kind = LlmProviderKind.OpenAI }));
    }
}

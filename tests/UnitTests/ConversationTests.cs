using InterviewAssistant.Core.Conversation;
using InterviewAssistant.Core.Models;

namespace UnitTests;

public class ConversationTests
{
    private static TranscriptUpdate U(string id, string text, bool final, double endSec = 1, AudioChannel ch = AudioChannel.Interviewer) =>
        new(id, ch, text, final, TimeSpan.Zero, TimeSpan.FromSeconds(endSec), ScriptDetector.Detect(text), null, "test");

    [Fact]
    public void Dedup_drops_unchanged_partials_and_late_partials()
    {
        var d = new TranscriptDeduplicator();
        Assert.Equal(DedupDecision.Accept, d.Evaluate(U("1", "How", false)));
        Assert.Equal(DedupDecision.DropUnchangedPartial, d.Evaluate(U("1", "How", false)));
        Assert.Equal(DedupDecision.Accept, d.Evaluate(U("1", "How do", false)));
        Assert.Equal(DedupDecision.Accept, d.Evaluate(U("1", "How do you profile?", true)));
        Assert.Equal(DedupDecision.DropAfterFinal, d.Evaluate(U("1", "How do you", false)));
        Assert.Equal(DedupDecision.DropAfterFinal, d.Evaluate(U("1", "How do you profile?", true)));
    }

    [Fact]
    public void Dedup_drops_replayed_final_with_new_id_and_punctuation_differences()
    {
        var d = new TranscriptDeduplicator();
        Assert.Equal(DedupDecision.Accept, d.Evaluate(U("a", "How do you profile memory?", true, 2)));
        Assert.Equal(DedupDecision.DropDuplicateFinal, d.Evaluate(U("b", "how do you profile memory", true, 3)));
    }

    [Fact]
    public void Dedup_keeps_same_text_on_other_channel_and_outside_window()
    {
        var d = new TranscriptDeduplicator(TimeSpan.FromSeconds(10));
        Assert.Equal(DedupDecision.Accept, d.Evaluate(U("a", "Yes, that makes sense.", true, 1)));
        Assert.Equal(DedupDecision.Accept, d.Evaluate(U("b", "Yes, that makes sense.", true, 2, AudioChannel.Candidate)));
        Assert.Equal(DedupDecision.Accept, d.Evaluate(U("c", "Yes, that makes sense.", true, 30)));
    }

    [Fact]
    public void Dedup_drops_empty_finals()
    {
        var d = new TranscriptDeduplicator();
        Assert.Equal(DedupDecision.DropEmpty, d.Evaluate(U("a", " ... ", true)));
    }

    [Fact]
    public void Dedup_detects_near_duplicate_mandarin()
    {
        var d = new TranscriptDeduplicator();
        Assert.Equal(DedupDecision.Accept, d.Evaluate(U("a", "你会怎么减少Unity里的垃圾回收卡顿？", true)));
        Assert.Equal(DedupDecision.DropDuplicateFinal, d.Evaluate(U("b", "你会怎么减少 Unity 里的垃圾回收卡顿", true, 2)));
    }

    [Theory]
    [InlineData("How would you implement client-side prediction?", true)]
    [InlineData("Walk me through your approach to object pooling", true)]
    [InlineData("Tell me about a time you fixed a desync", true)]
    [InlineData("在 Godot 里面，signal 是怎么用的？", true)]
    [InlineData("你能介绍一下 ECS 吗", true)]
    [InlineData("说说你对帧同步的理解", true)]
    [InlineData("Okay great.", false)]
    [InlineData("Thanks for joining. Let's start with multiplayer.", false)]
    [InlineData("好的", false)]
    [InlineData("", false)]
    public void Detects_questions_in_english_mandarin_and_mixed(string text, bool expected)
    {
        Assert.Equal(expected, QuestionDetector.IsQuestion(text));
    }

    [Theory]
    [InlineData("Tell me about a time you had a conflict with a teammate", QuestionCategory.Behavioral)]
    [InlineData("How would you design a matchmaking service for millions of players?", QuestionCategory.SystemDesign)]
    [InlineData("How do you handle lag compensation for hitscan weapons?", QuestionCategory.MultiplayerNetworking)]
    [InlineData("你会怎么做状态同步？", QuestionCategory.MultiplayerNetworking)]
    [InlineData("How would you debug a crash that only happens on device?", QuestionCategory.Debugging)]
    [InlineData("How do you structure your code to keep systems decoupled?", QuestionCategory.Architecture)]
    [InlineData("What is a ScriptableObject?", QuestionCategory.Technical)]
    [InlineData("What do you like to do outside work?", QuestionCategory.General)]
    public void Classifies_questions(string text, QuestionCategory expected)
    {
        Assert.Equal(expected, QuestionClassifier.Classify(text));
    }

    [Fact]
    public void Short_keywords_match_on_word_boundaries_only()
    {
        Assert.NotEqual(QuestionCategory.MultiplayerNetworking, QuestionClassifier.Classify("What would you do about a plague of bad flags?"));
    }

    [Theory]
    [InlineData("Unity is great", DetectedLanguage.English)]
    [InlineData("我们用服务器同步", DetectedLanguage.Mandarin)]
    [InlineData("在 Godot 里面，signal 是怎么用的？", DetectedLanguage.Mixed)]
    [InlineData("123 ...", DetectedLanguage.Unknown)]
    public void Detects_script_language(string text, DetectedLanguage expected)
    {
        Assert.Equal(expected, ScriptDetector.Detect(text));
    }

    [Fact]
    public void Conversation_state_tracks_follow_ups_and_bounds_history()
    {
        var state = new ConversationState(maxTurns: 3);
        var q1 = state.TryRegisterQuestion(U("1", "How would you implement prediction?", true, 10));
        var q2 = state.TryRegisterQuestion(U("2", "And what about reconciliation?", true, 30));
        var notQuestion = state.TryRegisterQuestion(U("3", "Sure, that sounds good to me.", true, 40, AudioChannel.Candidate));
        Assert.NotNull(q1);
        Assert.False(q1!.IsFollowUp);
        Assert.True(q2!.IsFollowUp);
        Assert.Null(notQuestion);

        for (var i = 0; i < 5; i++) state.AddFinal(U($"t{i}", $"turn {i}", true));
        var history = state.RecentHistory();
        Assert.Equal(3, history.Count);
        Assert.Equal("turn 4", history[^1].Text);
    }

    [Fact]
    public void Candidate_speech_is_never_registered_as_interviewer_question()
    {
        var state = new ConversationState();
        Assert.Null(state.TryRegisterQuestion(U("1", "What do you mean by that?", true, 1, AudioChannel.Candidate)));
    }
}

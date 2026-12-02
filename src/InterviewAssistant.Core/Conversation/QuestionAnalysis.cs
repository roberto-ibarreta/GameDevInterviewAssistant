using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Core.Conversation;

public static class ScriptDetector
{
    public static bool IsHan(char c) =>
        c is >= '一' and <= '鿿' or >= '㐀' and <= '䶿' or >= '豈' and <= '﫿';

    /// <summary>Classifies text as English, Mandarin or mixed by script ratio.</summary>
    public static DetectedLanguage Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return DetectedLanguage.Unknown;
        int han = 0, latin = 0;
        foreach (var c in text)
        {
            if (IsHan(c)) han++;
            else if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z') latin++;
        }
        // Compare in "word" units: one Han char ~ one syllable, ~4 Latin letters per word.
        double hanUnits = han, latinUnits = latin / 4.0;
        if (hanUnits == 0 && latinUnits == 0) return DetectedLanguage.Unknown;
        if (hanUnits == 0) return DetectedLanguage.English;
        if (latinUnits == 0) return DetectedLanguage.Mandarin;
        var ratio = hanUnits / (hanUnits + latinUnits);
        return ratio switch
        {
            >= 0.85 => DetectedLanguage.Mandarin,
            <= 0.15 => DetectedLanguage.English,
            _ => DetectedLanguage.Mixed,
        };
    }
}

/// <summary>
/// Heuristic question detection for English, Mandarin and mixed speech. M1 baseline; an LLM-assisted
/// detector can be layered on top in M3.
/// </summary>
public static class QuestionDetector
{
    private static readonly string[] EnglishStarts =
    [
        "what", "why", "how", "when", "where", "which", "who", "whose", "can you", "could you", "would you",
        "will you", "do you", "did you", "have you", "has ", "are you", "is there", "is it", "does ", "should ",
        "tell me", "describe", "explain", "walk me through", "talk about", "talk me through", "give me",
        "let's say", "suppose", "imagine", "compare", "what's", "how's", "any thoughts", "i'd like to hear",
    ];

    private static readonly string[] EnglishAnywhere =
    [
        "walk me through", "can you explain", "could you explain", "tell me about", "how would you",
        "what would you", "how do you", "what is the difference", "what's the difference",
    ];

    private static readonly string[] MandarinMarkers =
    [
        "什么", "怎么", "为什么", "如何", "哪些", "哪个", "哪里", "是否", "能不能", "可不可以", "有没有", "会不会",
        "讲讲", "讲一下", "说说", "说一下", "介绍一下", "解释一下", "谈谈", "聊聊", "请你", "多少", "区别",
    ];

    public static bool IsQuestion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim();
        var lang = ScriptDetector.Detect(t);
        if (lang == DetectedLanguage.Unknown) return false;
        if (lang == DetectedLanguage.English && t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 3) return false;
        if (lang != DetectedLanguage.English && t.Count(ScriptDetector.IsHan) < 3 && t.Length < 8) return false;

        var end = t.TrimEnd(' ', '.', '。', '!', '！', '…');
        if (end.EndsWith('?') || end.EndsWith('？')) return true;
        if (end.EndsWith('吗') || end.EndsWith('呢') || end.EndsWith('吧')) return true;

        var lower = t.ToLowerInvariant();
        if (EnglishStarts.Any(s => lower.StartsWith(s, StringComparison.Ordinal))) return true;
        if (EnglishAnywhere.Any(s => lower.Contains(s, StringComparison.Ordinal))) return true;
        if (MandarinMarkers.Any(m => t.Contains(m, StringComparison.Ordinal))) return true;
        return false;
    }

    private static readonly string[] FollowUpStarts =
    [
        "and ", "what about", "how about", "so ", "then ", "but ", "follow up", "follow-up", "okay so", "ok so",
        "why not", "what if", "那", "那么", "还有", "如果", "然后", "另外", "那如果",
    ];

    public static bool LooksLikeFollowUp(string text)
    {
        var lower = text.Trim().ToLowerInvariant();
        return FollowUpStarts.Any(s => lower.StartsWith(s, StringComparison.Ordinal));
    }
}

public static class QuestionClassifier
{
    private static readonly (QuestionCategory Category, string[] Keywords)[] Rules =
    [
        (QuestionCategory.Behavioral,
        [
            "tell me about a time", "a time when", "a time you", "conflict", "disagree", "teammate", "deadline", "mistake",
            "proud of", "challenge you faced", "why do you want", "strength", "weakness", "your experience with",
            "团队", "冲突", "经历", "遇到过", "最有成就感", "为什么想", "优点", "缺点",
        ]),
        (QuestionCategory.SystemDesign,
        [
            "design a", "design an", "system design", "how would you design", "scale to", "millions of", "backend for",
            "设计一个", "系统设计", "如何设计",
        ]),
        (QuestionCategory.MultiplayerNetworking,
        [
            "netcode", "multiplayer", "rpc", "latency", "lag", "prediction", "reconcil", "authoritative", "interpolat",
            "extrapolat", "snapshot", "tick rate", "tickrate", "photon", "mirror", "fishnet", "enet", "replicat",
            "bandwidth", "matchmaking", "dedicated server", "desync", "rollback", "udp", "tcp", "packet",
            "同步", "网络", "延迟", "多人", "预测", "回滚", "联机", "帧同步", "状态同步", "服务器",
        ]),
        (QuestionCategory.Debugging,
        [
            "debug", "bug", "crash", "profil", "memory leak", "leak", "freeze", "stutter", "frame drop", "fps drop",
            "troubleshoot", "diagnos", "root cause", "调试", "崩溃", "卡顿", "排查", "内存泄漏", "掉帧", "性能问题",
        ]),
        (QuestionCategory.Architecture,
        [
            "architecture", "architect", "structure your", "design pattern", "pattern", "decouple", "modular", "solid",
            "dependency injection", "event bus", "service locator", "架构", "设计模式", "解耦", "模块化",
        ]),
        (QuestionCategory.Technical,
        [
            "unity", "godot", "c#", "monobehaviour", "monobehavior", "scriptableobject", "garbage", "async", "await",
            "linq", "ecs", "dots", "burst", "job system", "shader", "physics", "render", "node", "signal", "generic",
            "span", "thread", "addressables", "coroutine", "struct", "class", "interface", "delegate", "collection",
            "引擎", "渲染", "物理", "垃圾回收", "协程", "泛型", "线程", "内存",
        ]),
    ];

    public static QuestionCategory Classify(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return QuestionCategory.General;
        var lower = text.ToLowerInvariant();
        foreach (var (category, keywords) in Rules)
        {
            if (keywords.Any(k => ContainsKeyword(lower, k))) return category;
        }
        return QuestionCategory.General;
    }

    // Short Latin keywords ("rpc", "bug", "lag") must match on word boundaries to avoid "plague" → "lag".
    private static bool ContainsKeyword(string lower, string keyword)
    {
        if (keyword.Length > 4 || keyword.Any(ScriptDetector.IsHan)) return lower.Contains(keyword, StringComparison.Ordinal);
        var idx = 0;
        while ((idx = lower.IndexOf(keyword, idx, StringComparison.Ordinal)) >= 0)
        {
            var before = idx == 0 || !char.IsLetterOrDigit(lower[idx - 1]);
            var afterIdx = idx + keyword.Length;
            var after = afterIdx >= lower.Length || !char.IsLetter(lower[afterIdx]) || lower[afterIdx] == 's';
            if (before && after) return true;
            idx++;
        }
        return false;
    }
}

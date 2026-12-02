using InterviewAssistant.Core.Models;

namespace InterviewAssistant.Core.Conversation;

/// <summary>What the interviewer is doing with an utterance, which decides what kind of coaching helps.</summary>
public enum DialogueType
{
    /// <summary>Plain acknowledgement or remark that does not call for a reply ("okay", "makes sense").</summary>
    Statement = 0,
    TechnicalQuestion = 1,
    ExplanationRequest = 2,
    ExampleRequest = 3,
    Comparison = 4,
    FollowUp = 5,
    Behavioral = 6,
    ExperienceQuestion = 7,
    ArchitectureDesign = 8,
    Debugging = 9,
    /// <summary>The interviewer asks the candidate to clarify or expand what they just said.</summary>
    ClarificationRequest = 10,
    Introduction = 11,
    Closing = 12,
    GeneralConversation = 13,
}

public enum DialogueConfidence { Low = 0, Medium = 1, High = 2 }

/// <param name="InvitesResponse">True when the candidate is expected to respond (question or implicit invitation).</param>
public sealed record DialogueSituation(DialogueType Type, QuestionCategory Category, bool InvitesResponse, DialogueConfidence Confidence, string Reason);

/// <summary>
/// Fast local classification of interviewer utterances in English, Mandarin and mixed speech. Handles
/// questions without a question mark ("walk me through…", "我想听听…"), introductions, closings,
/// comparisons, example / experience requests and clarification requests. Low-confidence results can be
/// refined by an optional LLM classifier; nothing here makes a network call.
/// </summary>
public static class DialogueAnalyzer
{
    private static readonly string[] Acknowledgements =
    [
        "ok", "okay", "great", "good", "nice", "cool", "right", "sure", "got it", "i see", "makes sense", "that makes sense",
        "thank you", "thanks", "perfect", "interesting", "awesome", "alright", "all right", "mm", "mhm", "uh huh", "yeah", "yes", "no",
        "好的", "好", "嗯", "明白", "明白了", "了解", "谢谢", "可以", "对", "是的", "没问题", "不错", "很好",
    ];

    private static readonly string[] IntroductionCues =
    [
        "tell me about yourself", "introduce yourself", "tell us about yourself", "walk me through your background", "walk me through your resume",
        "walk me through your cv", "a bit about yourself", "a little about yourself", "your background",
        "自我介绍", "介绍一下你自己", "介绍下你自己", "介绍一下自己", "讲讲你自己", "说说你自己",
    ];

    private static readonly string[] ClosingCues =
    [
        "any questions for me", "any questions for us", "do you have any questions", "questions for me", "questions for us",
        "anything you'd like to ask", "anything you want to ask", "that's all from me", "that's all i have", "we're out of time",
        "we are out of time", "thanks for your time", "thank you for your time", "next steps", "wrap up", "wrap things up",
        "你有什么问题", "有什么想问", "有没有什么问题", "你有什么想问", "今天就到这", "今天就先到这", "后续流程", "下一步",
    ];

    private static readonly string[] ClarificationCues =
    [
        "what do you mean", "what did you mean", "could you clarify", "can you clarify", "can you elaborate", "could you elaborate",
        "elaborate on", "say more about", "can you be more specific", "be more specific", "expand on", "what exactly",
        "你说的", "什么意思", "具体一点", "展开讲讲", "展开说说", "详细说说", "详细讲讲",
    ];

    private static readonly string[] ExperienceCues =
    [
        "have you ever", "have you worked", "have you used", "have you built", "have you shipped", "did you ever", "in your experience",
        "your experience with", "your experience in", "tell me about a project", "a project where", "in your last role", "in your previous role",
        "on your team", "your current role", "at your last job",
        "你有没有做过", "你做过", "你之前", "你以前", "你用过", "你有没有用过", "你的项目", "你负责",
    ];

    private static readonly string[] ExampleCues =
    [
        "give me an example", "give an example", "for example", "an example of", "example where", "concrete example", "show me how",
        "举个例子", "举例", "比如说", "例子",
    ];

    private static readonly string[] ComparisonCues =
    [
        " vs ", " vs. ", "versus", "compared to", "compare ", "comparison", "difference between", "differences between", "different from",
        "better than", "pros and cons", "trade-off between", "tradeoff between", "trade-offs between", "which would you choose", "which one would you",
        "区别", "对比", "比较", "哪个更好", "有什么不同", "优缺点", "差别",
    ];

    private static readonly string[] ExplanationCues =
    [
        "explain", "what is", "what are", "what's", "how does", "how do", "how is", "why does", "why do", "why is", "what happens",
        "describe", "walk me through", "talk me through", "tell me how", "tell me about",
        "解释", "是什么", "原理", "怎么", "如何", "为什么", "讲讲", "讲一下", "说说", "说一下", "介绍一下", "谈谈", "聊聊",
    ];

    /// <summary>Statements that invite a reply although they are not phrased as questions.</summary>
    private static readonly string[] InvitationCues =
    [
        "i'd like to hear", "i would like to hear", "i'd love to hear", "i'm curious", "i am curious", "i'm interested in how",
        "let's talk about", "let's discuss", "let's dive into", "let's move on to", "let's go through", "i want to understand",
        "i'd like to understand", "your thoughts on", "your take on", "your approach to", "your opinion on", "share how", "share your",
        "go ahead", "take me through", "我想听听", "我想了解", "我想知道", "分享一下", "你的看法", "你的想法", "你怎么看",
    ];

    public static DialogueSituation Analyze(string? text, bool previousWasQuestion = false, bool candidateSpokeRecently = false)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new(DialogueType.Statement, QuestionCategory.General, false, DialogueConfidence.High, "empty");
        var t = text.Trim();
        var lower = " " + t.ToLowerInvariant() + " ";
        var category = QuestionClassifier.Classify(t);
        var lang = ScriptDetector.Detect(t);
        var words = lang == DetectedLanguage.English ? t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length : t.Count(ScriptDetector.IsHan) / 2 + 1;
        var core = lower.Trim().TrimEnd('.', '。', '!', '！', '?', '？', ',', '，', '…', ' ');

        bool Has(string[] cues) => cues.Any(c => lower.Contains(c, StringComparison.Ordinal));

        // Short acknowledgements never trigger a suggestion.
        if (Acknowledgements.Contains(core) || (words <= 3 && Acknowledgements.Any(a => core.StartsWith(a + " ", StringComparison.Ordinal) && core.Length <= a.Length + 8)))
            return new(DialogueType.Statement, category, false, DialogueConfidence.High, "acknowledgement");

        if (Has(ClosingCues)) return new(DialogueType.Closing, QuestionCategory.General, true, DialogueConfidence.High, "closing");
        if (Has(IntroductionCues)) return new(DialogueType.Introduction, QuestionCategory.Behavioral, true, DialogueConfidence.High, "introduction");

        var isQuestion = QuestionDetector.IsQuestion(t);
        var invites = isQuestion || Has(InvitationCues);
        var tail = t.TrimEnd(" 。.".ToCharArray());
        var explicitMark = t.TrimEnd().EndsWith('?') || t.TrimEnd().EndsWith('？') || (tail.Length > 0 && "吗呢".Contains(tail[^1]));

        if (Has(ClarificationCues) && (candidateSpokeRecently || isQuestion))
            return new(DialogueType.ClarificationRequest, category, true, DialogueConfidence.High, "asks the candidate to clarify");

        if (invites)
        {
            var conf = explicitMark || isQuestion ? DialogueConfidence.High : DialogueConfidence.Medium;
            var type = category switch
            {
                QuestionCategory.Behavioral => Has(ExperienceCues) ? DialogueType.ExperienceQuestion : DialogueType.Behavioral,
                QuestionCategory.SystemDesign or QuestionCategory.Architecture => DialogueType.ArchitectureDesign,
                QuestionCategory.Debugging => DialogueType.Debugging,
                _ when Has(ComparisonCues) => DialogueType.Comparison,
                _ when Has(ExampleCues) => DialogueType.ExampleRequest,
                _ when Has(ExperienceCues) => DialogueType.ExperienceQuestion,
                _ when previousWasQuestion && QuestionDetector.LooksLikeFollowUp(t) => DialogueType.FollowUp,
                _ when Has(ExplanationCues) => DialogueType.ExplanationRequest,
                QuestionCategory.General => DialogueType.GeneralConversation,
                _ => DialogueType.TechnicalQuestion,
            };
            return new(type, category, true, conf, isQuestion ? "question" : "implicit invitation");
        }

        // Ambiguous: a substantive remark about the candidate or a technical topic, without a question cue
        // ("So you've used Photon before.", "Your resume mentions FishNet."). Left for the optional LLM classifier.
        var aboutCandidate = lower.Contains(" you ") || lower.Contains(" your ") || lower.Contains("you've") || t.Contains('你');
        if (words >= 5 && (aboutCandidate || category != QuestionCategory.General))
            return new(Has(ExperienceCues) || aboutCandidate ? DialogueType.ExperienceQuestion : DialogueType.TechnicalQuestion,
                category, false, DialogueConfidence.Low, "possible implicit question");

        return new(DialogueType.Statement, category, false, DialogueConfidence.Medium, "statement");
    }

    /// <summary>Prompt-friendly description of what to coach for this situation.</summary>
    public static string Describe(DialogueType type) => type switch
    {
        DialogueType.TechnicalQuestion => "technical question: answer it directly",
        DialogueType.ExplanationRequest => "request for an explanation: explain the concept practically",
        DialogueType.ExampleRequest => "request for an example: give one concrete example",
        DialogueType.Comparison => "comparison: contrast the options and say when each fits",
        DialogueType.FollowUp => "follow-up on the previous topic: build on what was already discussed",
        DialogueType.Behavioral => "behavioral question: use a situation-action-result shape, only with verified experience",
        DialogueType.ExperienceQuestion => "question about the candidate's own experience: use only verified facts or what the candidate said; otherwise say how they would approach it",
        DialogueType.ArchitectureDesign => "architecture / system design discussion: outline the design and the key trade-offs",
        DialogueType.Debugging => "debugging scenario: describe the investigation steps in order",
        DialogueType.ClarificationRequest => "the interviewer asks the candidate to clarify or expand what they just said: stay consistent with it and add detail",
        DialogueType.Introduction => "introduction: a short self-introduction strictly from the verified profile",
        DialogueType.Closing => "closing: a brief thank-you plus one or two good questions about the role or team",
        DialogueType.GeneralConversation => "general conversation: reply naturally and briefly",
        _ => "statement",
    };
}

/// <summary>
/// Recognises technical concepts in conversation text (English and Mandarin aliases) so the session can
/// remember what has been discussed without storing or re-sending whole transcripts.
/// </summary>
public static class TechConcepts
{
    private static readonly (string Canonical, string[] Aliases)[] Terms =
    [
        ("client-side prediction", ["client-side prediction", "client side prediction", "客户端预测"]),
        ("server reconciliation", ["reconciliation", "reconcile", "服务器和解", "服务器校正"]),
        ("entity interpolation", ["interpolation", "interpolate", "插值"]),
        ("extrapolation", ["extrapolation", "extrapolate", "dead reckoning", "外推"]),
        ("lag compensation", ["lag compensation", "rewind", "延迟补偿"]),
        ("snapshot replication", ["snapshot", "快照"]),
        ("tick rate", ["tick rate", "tickrate", " tick ", "ticks per second"]),
        ("authoritative server", ["authoritative", "server authority", "服务器权威", "权威服务器"]),
        ("state synchronization", ["state sync", "state synchronization", "状态同步"]),
        ("lockstep", ["lockstep", "帧同步"]),
        ("rollback netcode", ["rollback", "回滚"]),
        ("RPC", ["rpc", "remote procedure"]),
        ("UDP", ["udp"]), ("TCP", ["tcp"]),
        ("reliable / unreliable messages", ["reliable", "unreliable", "可靠", "不可靠"]),
        ("network serialization", ["serializ", "序列化", "反序列化"]),
        ("bandwidth optimization", ["bandwidth", "delta compression", "quantiz", "带宽"]),
        ("network ownership", ["ownership", "所有权"]),
        ("matchmaking", ["matchmaking", "匹配"]),
        ("dedicated server", ["dedicated server", "专用服务器", "独立服务器"]),
        ("host migration", ["host migration", "主机迁移"]),
        ("Netcode for GameObjects", ["netcode for gameobjects", "ngo", "unity netcode"]),
        ("Photon", ["photon"]), ("Mirror", ["mirror"]), ("FishNet", ["fishnet", "fish-net"]),
        ("ENet", ["enet"]), ("Godot MultiplayerAPI", ["multiplayerapi", "multiplayer api", "multiplayerspawner", "multiplayersynchronizer"]),
        ("MonoBehaviour lifecycle", ["monobehaviour", "monobehavior", "awake", "fixedupdate", "lateupdate", "生命周期"]),
        ("coroutines", ["coroutine", "协程"]),
        ("ScriptableObject", ["scriptableobject", "scriptable object"]),
        ("ECS / DOTS", [" ecs", "dots", "unity entities"]),
        ("Burst compiler", ["burst"]), ("Job System", ["job system", "ijob", "jobhandle"]),
        ("Addressables", ["addressable"]),
        ("physics", ["physics", "rigidbody", "collider", "物理"]),
        ("animation", ["animator", "animation", "动画"]),
        ("render pipeline", ["urp", "hdrp", "render pipeline", "渲染管线", "draw call", "batching", "合批"]),
        ("profiling", ["profil", "性能分析"]),
        ("garbage collection", ["garbage", " gc ", "垃圾回收"]),
        ("memory allocation", ["allocation", "allocat", "内存分配"]),
        ("object pooling", ["pooling", "object pool", "对象池"]),
        ("scene tree", ["scene tree", "场景树"]),
        ("Godot signals", ["signal", "信号"]),
        ("Godot resources", [".tres", "resource_local_to_scene", "custom resource"]),
        ("async / await", ["async", "await", "异步"]),
        ("cancellation", ["cancellation", "cancellationtoken", "取消"]),
        ("thread safety", ["thread safe", "thread-safe", "race condition", " lock ", "lock(", "interlocked", "线程安全", "多线程"]),
        ("Span<T> / Memory<T>", ["span<", "span ", "memory<", "stackalloc"]),
        ("LINQ", ["linq"]), ("generics", ["generic", "泛型"]),
        ("SOLID", ["solid", "single responsibility", "dependency inversion"]),
        ("dependency injection", ["dependency injection", "依赖注入"]),
        ("design patterns", ["design pattern", "observer", "singleton", "factory", "设计模式"]),
        ("unit testing", ["unit test", "testing", "单元测试"]),
    ];

    public static IEnumerable<string> Find(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) yield break;
        var lower = " " + text.ToLowerInvariant() + " ";
        foreach (var (canonical, aliases) in Terms)
            if (aliases.Any(a => lower.Contains(a, StringComparison.Ordinal))) yield return canonical;
    }

    /// <summary>Engine mentioned in the text, if exactly one is clear.</summary>
    public static string? DetectEngine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lower = text.ToLowerInvariant();
        var unity = lower.Contains("unity") || lower.Contains("monobehaviour") || lower.Contains("monobehavior") || lower.Contains("scriptableobject") || lower.Contains("netcode for gameobjects");
        var godot = lower.Contains("godot") || lower.Contains("gdscript") || lower.Contains("_ready") || lower.Contains("_process") || lower.Contains("multiplayerspawner");
        return unity == godot ? null : unity ? "Unity" : "Godot";
    }

    /// <summary>Networking framework mentioned in the text, if any.</summary>
    public static string? DetectNetworkingFramework(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var lower = text.ToLowerInvariant();
        if (lower.Contains("netcode for gameobjects") || lower.Contains(" ngo") || lower.Contains("unity netcode")) return "Unity Netcode for GameObjects";
        if (lower.Contains("photon fusion")) return "Photon Fusion";
        if (lower.Contains("photon")) return "Photon";
        if (lower.Contains("fishnet") || lower.Contains("fish-net")) return "FishNet";
        if (lower.Contains("mirror")) return "Mirror";
        if (lower.Contains("multiplayerapi") || lower.Contains("multiplayerspawner") || lower.Contains("multiplayersynchronizer") || (lower.Contains("godot") && lower.Contains("multiplayer")))
            return "Godot high-level multiplayer (MultiplayerAPI)";
        if (lower.Contains("enet")) return "ENet";
        return null;
    }
}

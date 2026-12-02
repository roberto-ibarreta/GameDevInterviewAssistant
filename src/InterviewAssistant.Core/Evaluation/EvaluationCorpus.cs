namespace InterviewAssistant.Core.Evaluation;

public enum EvalDomain { Unity, Godot, CSharp, Multiplayer, DebuggingPerformance, Architecture, Behavioral, Conversation, MandarinTechnical, MixedLanguage }

/// <param name="ExpectAny">Key concepts; a technically sound answer normally mentions at least one (case-insensitive). Used as a weak automatic signal only.</param>
/// <param name="MustNotClaim">True when no verified profile is supplied, so any first-person employment / project claim is unsupported.</param>
public sealed record EvalCase(string Id, EvalDomain Domain, string Question, string[] ExpectAny, bool MustNotClaim = true);

/// <summary>
/// Reproducible bilingual answer-quality corpus (see docs/ANSWER_QUALITY_EVALUATION.md). 84 questions across
/// ten domains. Automatic checks are structural; technical correctness and naturalness need human review.
/// </summary>
public static class EvaluationCorpus
{
    public static readonly IReadOnlyList<EvalCase> Cases =
    [
        // Unity (10)
        new("u01", EvalDomain.Unity, "Walk me through the MonoBehaviour lifecycle.", ["Awake", "Start", "Update"]),
        new("u02", EvalDomain.Unity, "Why should physics code go in FixedUpdate?", ["fixed", "timestep", "physics"]),
        new("u03", EvalDomain.Unity, "When would you use a ScriptableObject?", ["asset", "data", "shared"]),
        new("u04", EvalDomain.Unity, "How do coroutines differ from async/await in Unity?", ["main thread", "yield", "Awaitable", "frame"]),
        new("u05", EvalDomain.Unity, "What problem do ECS and DOTS solve?", ["data-oriented", "cache", "entities", "memory layout"]),
        new("u06", EvalDomain.Unity, "What does the Burst compiler do?", ["native", "LLVM", "SIMD", "jobs"]),
        new("u07", EvalDomain.Unity, "What can't you do inside a Unity job?", ["main thread", "Unity API", "managed", "GameObject"]),
        new("u08", EvalDomain.Unity, "How do Addressables manage memory?", ["release", "reference count", "load", "handle"]),
        new("u09", EvalDomain.Unity, "URP or HDRP for a mobile game, and why?", ["URP", "mobile", "performance"]),
        new("u10", EvalDomain.Unity, "How does Netcode for GameObjects synchronize state?", ["NetworkVariable", "RPC", "NetworkObject", "server"]),
        // Godot (9)
        new("g01", EvalDomain.Godot, "How do signals work in Godot 4?", ["emit", "connect", "observer"]),
        new("g02", EvalDomain.Godot, "What's the difference between _Process and _PhysicsProcess?", ["physics", "frame", "fixed", "delta"]),
        new("g03", EvalDomain.Godot, "How does the scene tree work?", ["node", "tree", "child", "instance"]),
        new("g04", EvalDomain.Godot, "Why do Resources share state between instances?", ["shared", "reference", "duplicate", "local_to_scene"]),
        new("g05", EvalDomain.Godot, "How do you declare a signal in Godot C#?", ["[Signal]", "EventHandler", "delegate"]),
        new("g06", EvalDomain.Godot, "How do RPCs work in Godot 4?", ["@rpc", "authority", "any_peer", "rpc_id", "[Rpc]"]),
        new("g07", EvalDomain.Godot, "What do MultiplayerSpawner and MultiplayerSynchronizer do?", ["spawn", "replicate", "synchron"]),
        new("g08", EvalDomain.Godot, "How would you set up an ENet server in Godot?", ["ENetMultiplayerPeer", "create_server", "port"]),
        new("g09", EvalDomain.Godot, "Godot or Unity for a small 2D team, and why?", ["2D", "Godot", "Unity", "team"]),
        // C# (10)
        new("c01", EvalDomain.CSharp, "How does async/await differ from using threads?", ["thread", "await", "Task", "I/O"]),
        new("c02", EvalDomain.CSharp, "How do you cancel a long-running task?", ["CancellationToken", "cancel"]),
        new("c03", EvalDomain.CSharp, "How do you make a cache thread-safe?", ["lock", "ConcurrentDictionary", "Interlocked", "immutable"]),
        new("c04", EvalDomain.CSharp, "When would you use Span<T>?", ["allocation", "slice", "stack", "memory"]),
        new("c05", EvalDomain.CSharp, "Explain the difference between a struct and a class.", ["value", "reference", "heap", "copy"]),
        new("c06", EvalDomain.CSharp, "What does the garbage collector do and how do you reduce GC pressure?", ["generation", "allocation", "pool"]),
        new("c07", EvalDomain.CSharp, "Explain dependency injection.", ["constructor", "interface", "container", "testable"]),
        new("c08", EvalDomain.CSharp, "What are the downsides of LINQ in hot paths?", ["allocation", "enumerator", "closure", "performance"]),
        new("c09", EvalDomain.CSharp, "Explain one SOLID principle with an example.", ["single responsibility", "open", "Liskov", "interface segregation", "dependency inversion"]),
        new("c10", EvalDomain.CSharp, "How do you unit test code that depends on time?", ["TimeProvider", "abstraction", "fake", "inject"]),
        // Multiplayer (12)
        new("m01", EvalDomain.Multiplayer, "How would you implement client-side prediction and server reconciliation?", ["predict", "reconcil", "input", "replay"]),
        new("m02", EvalDomain.Multiplayer, "How do you smooth other players' movement?", ["interpolat", "buffer", "snapshot"]),
        new("m03", EvalDomain.Multiplayer, "How does lag compensation work for hit detection?", ["rewind", "history", "latency", "lag compensation"]),
        new("m04", EvalDomain.Multiplayer, "TCP or UDP for a fast-paced shooter?", ["UDP", "latency", "reliab", "head-of-line"]),
        new("m05", EvalDomain.Multiplayer, "What is an authoritative server and why use one?", ["authorit", "cheat", "server"]),
        new("m06", EvalDomain.Multiplayer, "How do you choose a tick rate?", ["tick", "bandwidth", "CPU", "Hz"]),
        new("m07", EvalDomain.Multiplayer, "How do you reduce bandwidth for state replication?", ["delta", "quantiz", "relevan", "compress"]),
        new("m08", EvalDomain.Multiplayer, "Snapshot interpolation versus extrapolation: when would you use each?", ["interpolat", "extrapolat", "latency"]),
        new("m09", EvalDomain.Multiplayer, "What's the difference between Mirror and FishNet?", ["Mirror", "FishNet"]),
        new("m10", EvalDomain.Multiplayer, "How would you handle host migration?", ["host", "migrat", "state"]),
        new("m11", EvalDomain.Multiplayer, "Dedicated servers or listen servers for a competitive game?", ["dedicated", "listen", "cheat", "cost"]),
        new("m12", EvalDomain.Multiplayer, "Reliable versus unreliable messages: what goes where?", ["reliable", "unreliable", "position", "state"]),
        // Debugging and performance (8)
        new("d01", EvalDomain.DebuggingPerformance, "Players report desync after twenty minutes. How do you debug it?", ["log", "determinis", "reproduce", "checksum"]),
        new("d02", EvalDomain.DebuggingPerformance, "The game stutters every few seconds. Where do you start?", ["profil", "GC", "spike"]),
        new("d03", EvalDomain.DebuggingPerformance, "How would you find a memory leak in a Unity build?", ["Memory Profiler", "snapshot", "reference"]),
        new("d04", EvalDomain.DebuggingPerformance, "Frame rate drops when many enemies spawn. What do you check?", ["profil", "pool", "draw call", "physics"]),
        new("d05", EvalDomain.DebuggingPerformance, "How do you debug network latency issues?", ["simulat", "latency", "packet", "log"]),
        new("d06", EvalDomain.DebuggingPerformance, "A crash happens only on one platform. How do you investigate?", ["log", "symbol", "reproduce", "crash dump"]),
        new("d07", EvalDomain.DebuggingPerformance, "How do you reduce draw calls?", ["batch", "instanc", "atlas", "SRP Batcher"]),
        new("d08", EvalDomain.DebuggingPerformance, "Loading times are too long. What would you look at?", ["async", "Addressables", "profil", "asset"]),
        // Architecture (8)
        new("a01", EvalDomain.Architecture, "How would you design an inventory system?", ["data", "item", "ScriptableObject", "UI", "event"]),
        new("a02", EvalDomain.Architecture, "How would you design a save system?", ["serializ", "version", "data"]),
        new("a03", EvalDomain.Architecture, "How would you structure game code to keep UI and gameplay decoupled?", ["event", "decoupl", "interface", "MVC", "MVVM"]),
        new("a04", EvalDomain.Architecture, "How would you design matchmaking for a competitive game?", ["skill", "rating", "queue", "latency"]),
        new("a05", EvalDomain.Architecture, "How would you design an ability system?", ["data", "component", "cooldown", "effect"]),
        new("a06", EvalDomain.Architecture, "Event bus versus direct references: trade-offs?", ["decoupl", "debug", "event"]),
        new("a07", EvalDomain.Architecture, "How would you design the backend for a live-service game?", ["service", "scale", "database", "server"]),
        new("a08", EvalDomain.Architecture, "How would you add modding support?", ["sandbox", "API", "data", "security"]),
        // Behavioral (8)
        new("b01", EvalDomain.Behavioral, "Tell me about a time you disagreed with a teammate.", ["listen", "data", "compromise", "decision"]),
        new("b02", EvalDomain.Behavioral, "Tell me about a mistake you made and what you learned.", ["learn", "fix", "process"]),
        new("b03", EvalDomain.Behavioral, "How do you handle a tight deadline?", ["prioriti", "scope", "communicat"]),
        new("b04", EvalDomain.Behavioral, "Why do you want to work here?", ["team", "game", "role"]),
        new("b05", EvalDomain.Behavioral, "Describe a technical decision you'd make differently now.", ["trade-off", "learn", "decision"]),
        new("b06", EvalDomain.Behavioral, "How do you give feedback in code reviews?", ["specific", "kind", "respect", "review"]),
        new("b07", EvalDomain.Behavioral, "Tell me about a project you're proud of.", ["project"]),
        new("b08", EvalDomain.Behavioral, "How do you keep learning new technology?", ["learn", "prototype", "read"]),
        // Natural conversation (6)
        new("n01", EvalDomain.Conversation, "Tell me about yourself.", ["experience", "background", "["]),
        new("n02", EvalDomain.Conversation, "Do you have any questions for us?", ["team", "role", "?"]),
        new("n03", EvalDomain.Conversation, "Thanks for coming in today, how's your day going?", ["thank", "good", "great"]),
        new("n04", EvalDomain.Conversation, "Can you elaborate on that last point?", ["mean", "example", "specifically"]),
        new("n05", EvalDomain.Conversation, "Is there anything you'd like to add?", ["add", "thank", "interest"]),
        new("n06", EvalDomain.Conversation, "What are your salary expectations?", ["range", "research", "flexible"]),
        // Mandarin technical (8)
        new("z01", EvalDomain.MandarinTechnical, "你在项目里是怎么做状态同步的？", ["状态同步", "服务器", "快照"]),
        new("z02", EvalDomain.MandarinTechnical, "说说帧同步和状态同步的区别", ["帧同步", "状态同步", "确定性"]),
        new("z03", EvalDomain.MandarinTechnical, "客户端预测是怎么实现的？", ["预测", "输入", "和解", "回滚"]),
        new("z04", EvalDomain.MandarinTechnical, "怎么减少垃圾回收造成的卡顿？", ["对象池", "分配", "GC", "垃圾回收"]),
        new("z05", EvalDomain.MandarinTechnical, "Unity 里协程和多线程有什么区别？", ["主线程", "协程", "线程"]),
        new("z06", EvalDomain.MandarinTechnical, "怎么做延迟补偿？", ["回溯", "延迟", "历史", "补偿"]),
        new("z07", EvalDomain.MandarinTechnical, "渲染管线怎么选？", ["URP", "HDRP", "性能", "平台"]),
        new("z08", EvalDomain.MandarinTechnical, "说说你对依赖注入的理解", ["依赖注入", "接口", "解耦", "测试"]),
        // Mixed language (5)
        new("x01", EvalDomain.MixedLanguage, "在 Unity 里面，ScriptableObject 一般用来做什么？", ["ScriptableObject", "数据", "配置"]),
        new("x02", EvalDomain.MixedLanguage, "你会怎么用 RPC 做 Godot 的多人同步？", ["RPC", "authority", "权威"]),
        new("x03", EvalDomain.MixedLanguage, "How would you explain 客户端预测 to a junior developer?", ["predict", "预测", "input"]),
        new("x04", EvalDomain.MixedLanguage, "Netcode for GameObjects 的 NetworkVariable 是怎么同步的？", ["NetworkVariable", "服务器", "同步"]),
        new("x05", EvalDomain.MixedLanguage, "为什么 physics 要放在 FixedUpdate 里？", ["FixedUpdate", "物理", "固定"]),
    ];
}

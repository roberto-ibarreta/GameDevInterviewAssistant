namespace InterviewAssistant.Knowledge.Evaluation;

/// <summary>A relevant target: a built-in pack document and, optionally, a heading fragment inside it.</summary>
public sealed record EvalTarget(string Pack, string? Heading = null);

/// <param name="Category">english, mandarin, mixed, ambiguous, none, conflicting, engine.</param>
/// <param name="ExpectNone">No document is relevant: the correct result is an empty context.</param>
/// <param name="Engine">Target engine from a job profile (tests the engine filter).</param>
public sealed record EvalQuery(string Id, string Category, string Query, IReadOnlyList<EvalTarget> Targets, string? Engine = null, bool ExpectNone = false);

/// <summary>
/// Retrieval evaluation dataset over the built-in knowledge packs plus two deliberately conflicting
/// unverified notes. Relevance labels were written by hand from the pack contents.
/// </summary>
public static class RetrievalEvaluationSet
{
    private static EvalQuery Q(string id, string cat, string q, params EvalTarget[] t) => new(id, cat, q, t);
    private static EvalTarget T(string pack, string? heading = null) => new(pack + ".md", heading);

    /// <summary>Conflicting, outdated user notes imported as unverified documents (collection "eval-notes").</summary>
    public static readonly IReadOnlyList<(string Name, string Markdown)> ConflictingNotes =
    [
        ("old-unet-notes.md", """
            ---
            title: Old Unity networking notes
            engine: Unity
            ---
            # Unity networking
            ## Recommended networking library
            UNET (UnityEngine.Networking) is the recommended high-level networking library for new Unity GameObject projects. Use NetworkManager, [Command] and [ClientRpc].
            """),
        ("tick-rate-opinion.md", """
            ---
            title: Tick rate opinion
            ---
            # Server settings
            ## Tick rate
            Servers should always run the simulation at 128 ticks per second; lower tick rates are never acceptable for any game.
            """),
    ];

    public static readonly IReadOnlyList<EvalQuery> Queries =
    [
        // ---- English: Unity ----
        Q("en-u1", "english", "What is the order of Awake, OnEnable, Start, Update and FixedUpdate?", T("unity-lifecycle", "MonoBehaviour event order")),
        Q("en-u2", "english", "When should physics forces be applied, Update or FixedUpdate?", T("unity-lifecycle", "MonoBehaviour event order"), T("unity-lifecycle", "pitfalls"), T("unity-performance", "Physics")),
        Q("en-u3", "english", "Why does calling a method with ?. on a destroyed Unity object still throw?", T("unity-lifecycle", "pitfalls")),
        Q("en-u4", "english", "Are coroutines threads? What does yield return null do?", T("unity-lifecycle", "Coroutines")),
        Q("en-u5", "english", "What is the Awaitable type in Unity 6?", T("unity-lifecycle", "Coroutines")),
        Q("en-u6", "english", "What are ScriptableObjects used for?", T("unity-lifecycle", "ScriptableObjects")),
        Q("en-u7", "english", "Which fields does Unity serialize and what does SerializeReference do?", T("unity-lifecycle", "Serialization")),
        Q("en-u8", "english", "How do Addressables load assets and release them?", T("unity-lifecycle", "Addressables")),
        Q("en-u9", "english", "What is a prefab variant?", T("unity-lifecycle", "ScriptableObjects and prefabs")),
        Q("en-u10", "english", "How do I set script execution order between components?", T("unity-lifecycle", "MonoBehaviour event order")),
        // ---- English: Godot ----
        Q("en-g1", "english", "What is the scene tree in Godot?", T("godot-csharp", "Nodes and the scene tree")),
        Q("en-g2", "english", "When is _Ready called compared to _EnterTree in Godot C#?", T("godot-csharp", "lifecycle callbacks")),
        Q("en-g3", "english", "How do I declare and emit a signal in Godot with C#?", T("godot-csharp", "Signals")),
        Q("en-g4", "english", "What is the difference between _Process and _PhysicsProcess?", T("godot-csharp", "lifecycle callbacks")),
        Q("en-g5", "english", "What are Godot autoloads?", T("godot-csharp", "autoloads")),
        Q("en-g6", "english", "How do Godot custom Resources compare to ScriptableObjects?", T("godot-csharp", "resources"), T("unity-lifecycle", "ScriptableObjects")),
        Q("en-g7", "english", "Why should I cache StringName and avoid GetNode every frame in Godot C#?", T("godot-csharp", "C# specifics")),
        Q("en-g8", "english", "How is a Godot node deleted safely with QueueFree?", T("godot-csharp", "Nodes and the scene tree"), T("godot-csharp", "C# specifics")),
        // ---- English: C# ----
        Q("en-c1", "english", "What is the difference between value types and reference types in C#?", T("csharp-fundamentals", "Value types")),
        Q("en-c2", "english", "When does boxing happen?", T("csharp-fundamentals", "Boxing")),
        Q("en-c3", "english", "What are generic constraints in C#?", T("csharp-fundamentals", "Generics")),
        Q("en-c4", "english", "Why can forgetting to unsubscribe from an event leak memory?", T("csharp-fundamentals", "Delegates")),
        Q("en-c5", "english", "Why should you not call .Result on a Task on the main thread?", T("csharp-fundamentals", "async")),
        Q("en-c6", "english", "What does the using statement do with IDisposable?", T("csharp-fundamentals", "IDisposable")),
        Q("en-c7", "english", "How do you share data safely between threads in C#?", T("csharp-fundamentals", "Thread safety")),
        Q("en-c8", "english", "What is Span<T> good for?", T("csharp-fundamentals", "Span")),
        Q("en-c9", "english", "Should I use LINQ in per-frame game code?", T("csharp-fundamentals", "LINQ")),
        Q("en-c10", "english", "What is a race condition and what is a deadlock?", T("csharp-fundamentals", "Thread safety")),
        Q("en-c11", "english", "What is ValueTask and when does it help?", T("csharp-fundamentals", "async")),
        Q("en-c12", "english", "Do lambdas that capture variables allocate?", T("csharp-fundamentals", "Delegates")),
        // ---- English: multiplayer concepts ----
        Q("en-m1", "english", "What is the difference between server authority and client authority?", T("multiplayer-concepts", "Authority models")),
        Q("en-m2", "english", "How does client-side prediction work?", T("multiplayer-concepts", "Client-side prediction"), T("multiplayer-concepts", "Server reconciliation")),
        Q("en-m3", "english", "Explain server reconciliation and the input history buffer.", T("multiplayer-concepts", "Server reconciliation")),
        Q("en-m4", "english", "Why are remote players rendered in the past with entity interpolation?", T("multiplayer-concepts", "Entity interpolation")),
        Q("en-m5", "english", "What is dead reckoning?", T("multiplayer-concepts", "Entity interpolation")),
        Q("en-m6", "english", "How does lag compensation rewind hitboxes?", T("multiplayer-concepts", "Lag compensation")),
        Q("en-m7", "english", "What is the trade-off of a higher tick rate?", T("multiplayer-concepts", "Tick rate")),
        Q("en-m8", "english", "What is delta compression and quantization?", T("multiplayer-concepts", "Tick rate")),
        Q("en-m9", "english", "When should I use reliable versus unreliable messages?", T("multiplayer-concepts", "Reliable and unreliable")),
        Q("en-m10", "english", "What is head-of-line blocking?", T("multiplayer-concepts", "Reliable and unreliable")),
        Q("en-m11", "english", "What is interest management?", T("multiplayer-concepts", "interest management"), T("mirror", "Interest management"), T("fishnet", "Observers")),
        Q("en-m12", "english", "Compare deterministic lockstep with state synchronization.", T("multiplayer-concepts", "Lockstep")),
        Q("en-m13", "english", "How does rollback netcode work in fighting games?", T("multiplayer-concepts", "Rollback")),
        Q("en-m14", "english", "How do you prevent cheating in a multiplayer game?", T("multiplayer-concepts", "Anti-cheat"), T("photon-pun", "Authority and cheating")),
        Q("en-m15", "english", "What are the downsides of a listen server and host migration?", T("multiplayer-concepts", "Authority models"), T("photon-pun", "Master Client")),
        // ---- English: Unity Netcode ----
        Q("en-n1", "english", "How do NetworkVariables work in Netcode for GameObjects?", T("unity-ngo", "NetworkVariable")),
        Q("en-n2", "english", "How do I send an RPC to the server in Unity NGO?", T("unity-ngo", "RPCs in NGO")),
        Q("en-n3", "english", "Is NetworkTransform server-authoritative in Netcode for GameObjects?", T("unity-ngo", "Ownership")),
        Q("en-n4", "english", "How do I spawn a networked prefab with NGO?", T("unity-ngo", "Spawning")),
        Q("en-n5", "english", "Does Netcode for GameObjects include client-side prediction?", T("unity-ngo", "Prediction in NGO")),
        Q("en-n6", "english", "What is distributed authority in NGO 2.0?", T("unity-ngo", "Ownership")),
        Q("en-e1", "english", "What are ghosts in Netcode for Entities?", T("unity-netcode-entities", "Ghosts")),
        Q("en-e2", "english", "How does prediction work for predicted ghosts in Netcode for Entities?", T("unity-netcode-entities", "Prediction")),
        Q("en-e3", "english", "How is player input sent in Netcode for Entities?", T("unity-netcode-entities", "Inputs")),
        Q("en-e4", "english", "When should I choose Netcode for Entities over NGO?", T("unity-netcode-entities", "When to choose"), T("unity-ngo", "Prediction in NGO")),
        // ---- English: Mirror / FishNet ----
        Q("en-mi1", "english", "What do Command, ClientRpc and TargetRpc do in Mirror?", T("mirror", "Commands and RPCs")),
        Q("en-mi2", "english", "How do SyncVar hooks work in Mirror?", T("mirror", "SyncVars")),
        Q("en-mi3", "english", "What is the default transport in Mirror?", T("mirror", "Overview")),
        Q("en-mi4", "english", "What replaced hasAuthority in Mirror?", T("mirror", "NetworkIdentity")),
        Q("en-mi5", "english", "How does Mirror decide which clients observe an object?", T("mirror", "Interest management")),
        Q("en-mi6", "english", "Does Mirror support predicted rigidbodies?", T("mirror", "Prediction")),
        Q("en-f1", "english", "What are ServerRpc, ObserversRpc and TargetRpc in FishNet?", T("fishnet", "RPCs in FishNet")),
        Q("en-f2", "english", "How are SyncVars declared in FishNet 4?", T("fishnet", "SyncVar")),
        Q("en-f3", "english", "How do Replicate and Reconcile work in FishNet prediction?", T("fishnet", "prediction")),
        Q("en-f4", "english", "What are observer conditions in FishNet?", T("fishnet", "Observers")),
        Q("en-f5", "english", "How do I spawn an object with an owner in FishNet?", T("fishnet", "NetworkObject")),
        // ---- English: Photon ----
        Q("en-p1", "english", "What does a PhotonView do in PUN 2?", T("photon-pun", "PhotonView")),
        Q("en-p2", "english", "How do PunRPC and RpcTarget.AllBuffered work?", T("photon-pun", "RPCs in PUN")),
        Q("en-p3", "english", "What happens when the Master Client leaves in Photon PUN?", T("photon-pun", "Master Client")),
        Q("en-p4", "english", "What is the difference between Shared mode and Host mode in Photon Fusion?", T("photon-fusion", "Topologies")),
        Q("en-p5", "english", "Why does Photon Fusion use FixedUpdateNetwork and Networked properties?", T("photon-fusion", "Tick-based")),
        Q("en-p6", "english", "How does input work in Photon Fusion?", T("photon-fusion", "Input")),
        Q("en-p7", "english", "Why does Photon Quantum use fixed-point math?", T("photon-quantum", "fixed-point")),
        Q("en-p8", "english", "How does Photon Quantum predict and roll back?", T("photon-quantum", "Deterministic")),
        // ---- English: Godot multiplayer ----
        Q("en-gm1", "english", "How do I create an ENet server and client in Godot 4?", T("godot-multiplayer", "MultiplayerAPI and peers")),
        Q("en-gm2", "english", "How do I declare an RPC in Godot 4 C# and call it on one peer?", T("godot-multiplayer", "RPCs in Godot")),
        Q("en-gm3", "english", "What does SetMultiplayerAuthority do in Godot?", T("godot-multiplayer", "Multiplayer authority")),
        Q("en-gm4", "english", "What does MultiplayerSpawner replicate?", T("godot-multiplayer", "MultiplayerSpawner")),
        Q("en-gm5", "english", "How does MultiplayerSynchronizer replicate properties?", T("godot-multiplayer", "MultiplayerSynchronizer")),
        Q("en-gm6", "english", "What peer id does the server have in Godot multiplayer?", T("godot-multiplayer", "MultiplayerAPI and peers")),
        // ---- English: architecture / performance / interview ----
        Q("en-a1", "english", "Why prefer composition over inheritance in game code?", T("software-architecture", "Composition")),
        Q("en-a2", "english", "How do SOLID principles apply to game components?", T("software-architecture", "SOLID")),
        Q("en-a3", "english", "What are the risks of singletons compared to dependency injection?", T("software-architecture", "Singletons")),
        Q("en-a4", "english", "How would you model character behaviour with a state machine?", T("software-architecture", "State machines")),
        Q("en-a5", "english", "How does the command pattern help with replays and input rebinding?", T("software-architecture", "Command pattern")),
        Q("en-a6", "english", "What is data-driven design?", T("software-architecture", "Data-driven")),
        Q("en-a7", "english", "How should UI be separated from game state?", T("software-architecture", "Model-View")),
        Q("en-a8", "english", "What is an entity component system and why is it cache friendly?", T("software-architecture", "Entity Component System"), T("performance-general", "Data locality"), T("unity-performance", "DOTS")),
        Q("en-pf1", "english", "How do I know if my game is CPU-bound or GPU-bound?", T("performance-general", "CPU-bound"), T("unity-performance", "Frame budget")),
        Q("en-pf2", "english", "How do you reduce draw calls in Unity?", T("unity-performance", "draw calls")),
        Q("en-pf3", "english", "How does object pooling reduce GC spikes?", T("unity-performance", "Object pooling"), T("unity-performance", "Garbage collection")),
        Q("en-pf4", "english", "What is the frame budget at 60 FPS?", T("unity-performance", "Frame budget")),
        Q("en-pf5", "english", "What does the Burst compiler do?", T("unity-performance", "Burst")),
        Q("en-pf6", "english", "What is a good process for optimizing performance?", T("performance-general", "Measure")),
        Q("en-pf7", "english", "Why does data locality matter for performance?", T("performance-general", "Data locality")),
        Q("en-pf8", "english", "How can LOD and culling help performance?", T("performance-general", "Level of detail"), T("unity-performance", "draw calls")),
        Q("en-i1", "english", "How should I structure a behavioral answer with STAR?", T("interview-preparation", "STAR")),
        Q("en-i2", "english", "How do I answer a system design question in an interview?", T("interview-preparation", "System design")),
        Q("en-i3", "english", "How should I talk about team projects honestly?", T("interview-preparation", "projects honestly")),
        Q("en-i4", "english", "How do I approach a coding exercise without an IDE?", T("interview-preparation", "Coding exercises")),

        // ---- Mandarin ----
        Q("zh-1", "mandarin", "什么是客户端预测？", T("multiplayer-concepts-zh", "客户端预测"), T("multiplayer-concepts", "Client-side prediction")),
        Q("zh-2", "mandarin", "服务器校正是怎么工作的？", T("multiplayer-concepts-zh", "服务器校正"), T("multiplayer-concepts", "Server reconciliation")),
        Q("zh-3", "mandarin", "为什么远程玩家要用实体插值？", T("multiplayer-concepts-zh", "实体插值"), T("multiplayer-concepts", "Entity interpolation")),
        Q("zh-4", "mandarin", "射击游戏里延迟补偿是怎么做的？", T("multiplayer-concepts-zh", "延迟补偿"), T("multiplayer-concepts", "Lag compensation")),
        Q("zh-5", "mandarin", "帧同步和状态同步有什么区别？", T("multiplayer-concepts-zh", "帧同步"), T("multiplayer-concepts", "Lockstep")),
        Q("zh-6", "mandarin", "可靠传输和不可靠传输应该怎么选？", T("multiplayer-concepts-zh", "可靠传输"), T("multiplayer-concepts", "Reliable and unreliable")),
        Q("zh-7", "mandarin", "怎么减少垃圾回收造成的卡顿？", T("unity-performance", "Garbage collection"), T("performance-general", "Memory and garbage")),
        Q("zh-8", "mandarin", "对象池有什么好处？", T("unity-performance", "Object pooling")),
        Q("zh-9", "mandarin", "协程是线程吗？", T("unity-lifecycle", "Coroutines")),
        Q("zh-10", "mandarin", "Godot 的信号怎么用？", T("godot-csharp", "Signals")),
        Q("zh-11", "mandarin", "什么是装箱？", T("csharp-fundamentals", "Boxing")),
        Q("zh-12", "mandarin", "怎么防止作弊？", T("multiplayer-concepts-zh", "反作弊"), T("multiplayer-concepts", "Anti-cheat")),
        Q("zh-13", "mandarin", "什么是兴趣管理？", T("multiplayer-concepts-zh", "兴趣管理"), T("multiplayer-concepts", "interest management")),
        Q("zh-14", "mandarin", "逻辑帧率越高越好吗？", T("multiplayer-concepts-zh", "逻辑帧率"), T("multiplayer-concepts", "Tick rate")),

        // ---- Mixed English / Mandarin ----
        Q("mx-1", "mixed", "Unity 里 FixedUpdate 和 Update 有什么区别？", T("unity-lifecycle", "MonoBehaviour event order")),
        Q("mx-2", "mixed", "Mirror 的 Command 和 ClientRpc 怎么用？", T("mirror", "Commands and RPCs")),
        Q("mx-3", "mixed", "NGO 里的 NetworkVariable 是什么？", T("unity-ngo", "NetworkVariable")),
        Q("mx-4", "mixed", "Godot MultiplayerSynchronizer 怎么同步属性？", T("godot-multiplayer", "MultiplayerSynchronizer")),
        Q("mx-5", "mixed", "C# 的 async await 会不会卡住主线程？", T("csharp-fundamentals", "async")),
        Q("mx-6", "mixed", "client-side prediction 和 server reconciliation 怎么配合？", T("multiplayer-concepts", "Client-side prediction"), T("multiplayer-concepts", "Server reconciliation"), T("multiplayer-concepts-zh", "客户端预测")),
        Q("mx-7", "mixed", "Photon Fusion 的 Shared mode 安全吗？", T("photon-fusion", "Topologies")),
        Q("mx-8", "mixed", "ScriptableObject 适合放什么数据？", T("unity-lifecycle", "ScriptableObjects")),

        // ---- Engine filter (job profile says Unity / Godot) ----
        new("eng-1", "engine", "How do I call an RPC on the server?", [T("unity-ngo", "RPCs"), T("mirror", "Commands"), T("fishnet", "RPCs"), T("photon-pun", "RPCs"), T("photon-fusion", "RPCs")], Engine: "Unity"),
        new("eng-2", "engine", "How do I call an RPC on the server?", [T("godot-multiplayer", "RPCs in Godot")], Engine: "Godot"),
        new("eng-3", "engine", "How is ownership or authority of a networked object assigned?", [T("unity-ngo", "Ownership"), T("mirror", "NetworkIdentity"), T("fishnet", "NetworkObject")], Engine: "Unity"),
        new("eng-4", "engine", "How is ownership or authority of a networked object assigned?", [T("godot-multiplayer", "Multiplayer authority")], Engine: "Godot"),
        new("eng-5", "engine", "What are the lifecycle callbacks of a script?", [T("godot-csharp", "lifecycle callbacks")], Engine: "Godot"),

        // ---- Ambiguous (several acceptable answers) ----
        Q("amb-1", "ambiguous", "How do RPCs work?", T("unity-ngo", "RPCs"), T("mirror", "Commands"), T("fishnet", "RPCs"), T("photon-pun", "RPCs"), T("photon-fusion", "RPCs"), T("godot-multiplayer", "RPCs"), T("unity-netcode-entities", "Inputs")),
        Q("amb-2", "ambiguous", "How do I sync a variable?", T("unity-ngo", "NetworkVariable"), T("mirror", "SyncVars"), T("fishnet", "SyncVar"), T("photon-fusion", "Tick-based"), T("godot-multiplayer", "MultiplayerSynchronizer"), T("photon-pun", "PhotonView")),
        Q("amb-3", "ambiguous", "How does prediction work?", T("multiplayer-concepts", "Client-side prediction"), T("unity-netcode-entities", "Prediction"), T("fishnet", "prediction"), T("photon-fusion", "Tick-based"), T("photon-quantum", "Deterministic"), T("unity-ngo", "Prediction"), T("mirror", "Prediction")),
        Q("amb-4", "ambiguous", "What should I cache?", T("godot-csharp", "C# specifics"), T("unity-lifecycle", "pitfalls"), T("unity-performance", "Garbage collection"), T("unity-lifecycle", "Coroutines")),
        Q("amb-5", "ambiguous", "Tell me about spawning objects.", T("unity-ngo", "Spawning"), T("godot-multiplayer", "MultiplayerSpawner"), T("fishnet", "NetworkObject"), T("mirror", "NetworkIdentity"), T("photon-pun", "PhotonView"), T("photon-fusion", "RPCs and spawning")),

        // ---- No relevant document ----
        new("none-1", "none", "What is the capital of Australia?", [], ExpectNone: true),
        new("none-2", "none", "How do I bake sourdough bread at home?", [], ExpectNone: true),
        new("none-3", "none", "What wine goes well with grilled salmon?", [], ExpectNone: true),
        new("none-4", "none", "How do I file a tax return in Germany?", [], ExpectNone: true),
        new("none-5", "none", "Who won the football world cup in 1998?", [], ExpectNone: true),
        new("none-6", "none", "怎么做红烧肉？", [], ExpectNone: true),
        new("none-7", "none", "推荐一部好看的电影", [], ExpectNone: true),
        new("none-8", "none", "What is the boiling point of nitrogen?", [], ExpectNone: true),

        // ---- Conflicting documents (authoritative pack vs. unverified outdated note) ----
        Q("conf-1", "conflicting", "Which networking library is recommended for a new Unity GameObject project?", T("unity-ngo", "Core components")),
        Q("conf-2", "conflicting", "What tick rate should a game server run at?", T("multiplayer-concepts", "Tick rate")),
        Q("conf-3", "conflicting", "Should I use UNET NetworkManager with Command and ClientRpc in a new project?", T("unity-ngo", "Core components"), T("mirror", "Overview"), T("mirror", "Commands")),
        Q("conf-4", "conflicting", "Is a higher tick rate always better?", T("multiplayer-concepts", "Tick rate")),
    ];
}

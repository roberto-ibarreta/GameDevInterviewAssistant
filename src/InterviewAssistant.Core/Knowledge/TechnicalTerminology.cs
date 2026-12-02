namespace InterviewAssistant.Core.Knowledge;

/// <param name="English">Canonical English term.</param>
/// <param name="Mandarin">Preferred Simplified Chinese term.</param>
/// <param name="Synonyms">Other spellings / translations in either language (all matched).</param>
/// <param name="Domain">"networking", "unity", "godot", "csharp", "performance"…</param>
public sealed record TermEntry(string English, string Mandarin, IReadOnlyList<string> Synonyms, string Domain = "", bool BuiltIn = true)
{
    /// <summary>Index tag shared by every language variant, e.g. "ztclientsideprediction".</summary>
    public string Tag => "zt" + new string(English.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());

    public IEnumerable<string> AllForms => new[] { English, Mandarin }.Concat(Synonyms).Where(s => !string.IsNullOrWhiteSpace(s));
}

/// <summary>
/// Bilingual technical terminology used for cross-language retrieval (an English question finds a
/// Mandarin document and vice versa) and for Mandarin vocabulary lists. Built-in entries plus user entries.
/// </summary>
public sealed class TechnicalTerminology
{
    public static readonly IReadOnlyList<TermEntry> BuiltIn =
    [
        // Multiplayer networking
        new("client-side prediction", "客户端预测", ["client side prediction", "client prediction", "预测"], "networking"),
        new("server reconciliation", "服务器校正", ["reconciliation", "服务器和解", "服务端校正", "回滚校正"], "networking"),
        new("server authority", "服务器权威", ["authoritative server", "server-authoritative", "权威服务器", "服务端权威"], "networking"),
        new("client authority", "客户端权威", ["client-authoritative"], "networking"),
        new("entity interpolation", "实体插值", ["interpolation", "snapshot interpolation", "插值"], "networking"),
        new("extrapolation", "外推", ["dead reckoning", "航位推算"], "networking"),
        new("lag compensation", "延迟补偿", ["hit rewind", "server rewind", "回溯"], "networking"),
        new("state synchronization", "状态同步", ["state sync", "state replication"], "networking"),
        new("lockstep", "帧同步", ["deterministic lockstep", "lock-step"], "networking"),
        new("rollback netcode", "回滚网络同步", ["rollback"], "networking"),
        new("snapshot", "快照", ["snapshots", "world snapshot"], "networking"),
        new("tick rate", "逻辑帧率", ["tickrate", "simulation rate", "send rate", "网络帧率", "tick 率"], "networking"),
        new("network latency", "网络延迟", ["latency", "ping", "round-trip time", "rtt", "延迟"], "networking"),
        new("packet loss", "丢包", ["dropped packets"], "networking"),
        new("jitter", "抖动", ["网络抖动"], "networking"),
        new("reliable delivery", "可靠传输", ["reliable", "reliable channel", "可靠消息"], "networking"),
        new("unreliable delivery", "不可靠传输", ["unreliable", "unreliable channel", "不可靠消息"], "networking"),
        new("remote procedure call", "远程过程调用", ["rpc", "rpcs", "远程调用"], "networking"),
        new("network serialization", "网络序列化", ["serialization", "serialize", "序列化", "反序列化"], "networking"),
        new("delta compression", "增量压缩", ["delta encoding", "差量压缩"], "networking"),
        new("interest management", "兴趣管理", ["area of interest", "aoi", "relevancy", "视野管理"], "networking"),
        new("bandwidth optimization", "带宽优化", ["bandwidth", "带宽"], "networking"),
        new("network ownership", "网络所有权", ["ownership", "所有权", "multiplayer authority", "setmultiplayerauthority", "ismultiplayerauthority", "isowner", "owning client", "changeownership"], "networking"),
        new("networked variable", "网络变量", ["syncvar", "syncvars", "networkvariable", "networkvariables", "networked property", "networked properties", "synchronized variable", "replicated variable", "同步变量"], "networking"),
        new("matchmaking", "匹配", ["match making", "匹配系统"], "networking"),
        new("lobby", "大厅", ["lobby system", "房间"], "networking"),
        new("dedicated server", "专用服务器", ["dedicated servers", "独立服务器"], "networking"),
        new("listen server", "主机服务器", ["host server", "player host"], "networking"),
        new("host migration", "主机迁移", ["host-migration"], "networking"),
        new("reconnection", "断线重连", ["reconnect", "重连"], "networking"),
        new("peer-to-peer", "点对点", ["p2p", "peer to peer"], "networking"),
        new("anti-cheat", "反作弊", ["cheat prevention", "cheating", "cheater", "cheaters", "cheat", "作弊", "外挂"], "networking"),
        new("transport protocol", "传输协议", ["tcp", "udp"], "networking"),
        // Unity
        new("monobehaviour lifecycle", "生命周期", ["monobehaviour", "monobehavior", "fixedupdate", "lateupdate", "execution order", "lifecycle"], "unity"),
        new("coroutine", "协程", ["coroutines", "startcoroutine", "ienumerator"], "unity"),
        new("scriptableobject", "可编程对象", ["scriptable object", "scriptableobjects"], "unity"),
        new("prefab", "预制体", ["prefabs"], "unity"),
        new("addressables", "可寻址资源", ["addressable", "addressable assets"], "unity"),
        new("entity component system", "实体组件系统", ["ecs", "dots", "entities"], "unity"),
        new("burst compiler", "Burst 编译器", ["burst"], "unity"),
        new("job system", "作业系统", ["ijob", "jobs", "jobhandle"], "unity"),
        new("render pipeline", "渲染管线", ["urp", "hdrp", "srp", "scriptable render pipeline"], "rendering"),
        new("draw call", "绘制调用", ["draw calls", "batching", "合批", "批处理"], "rendering"),
        // Godot
        new("scene tree", "场景树", ["scenetree"], "godot"),
        new("node", "节点", ["nodes"], "godot"),
        new("signal", "信号", ["signals", "emitsignal"], "godot"),
        new("resource", "资源", ["resources", ".tres"], "godot"),
        new("autoload", "自动加载", ["singleton autoload", "autoloads"], "godot"),
        new("multiplayerapi", "多人联机接口", ["multiplayer api", "scenemultiplayer", "high-level multiplayer"], "godot"),
        new("multiplayerspawner", "多人生成器", ["multiplayer spawner"], "godot"),
        new("multiplayersynchronizer", "多人同步器", ["multiplayer synchronizer"], "godot"),
        // C# / runtime
        new("garbage collection", "垃圾回收", ["gc", "garbage collector", "gc spike"], "csharp"),
        new("boxing", "装箱", ["unboxing", "拆箱", "boxed"], "csharp"),
        new("value type", "值类型", ["value types", "struct", "structs", "结构体"], "csharp"),
        new("reference type", "引用类型", ["reference types"], "csharp"),
        new("closure", "闭包", ["closures", "captured variable", "lambda capture"], "csharp"),
        new("deadlock", "死锁", ["deadlocks"], "csharp"),
        new("performance optimization", "性能优化", ["optimize", "optimise", "optimizing", "optimising", "optimization", "optimisation", "performance tuning", "优化"], "performance"),
        new("memory allocation", "内存分配", ["allocation", "allocations", "heap allocation"], "csharp"),
        new("object pooling", "对象池", ["object pool", "pooling"], "performance"),
        new("multithreading", "多线程", ["multi-threading", "worker thread", "worker threads"], "csharp"),
        new("asynchronous programming", "异步编程", ["async", "await", "async/await", "异步"], "csharp"),
        new("thread safety", "线程安全", ["thread-safe", "race condition", "竞态条件"], "csharp"),
        new("dependency injection", "依赖注入", ["di", "inversion of control", "ioc"], "csharp"),
        new("generics", "泛型", ["generic"], "csharp"),
        new("delegate", "委托", ["delegates"], "csharp"),
        new("design pattern", "设计模式", ["design patterns", "observer pattern", "singleton"], "architecture"),
        new("unit testing", "单元测试", ["unit test", "unit tests", "testing"], "csharp"),
        new("profiling", "性能分析", ["profiler", "profile", "性能剖析"], "performance"),
        new("frame rate drop", "掉帧", ["stutter", "hitch", "卡顿"], "performance"),
        new("memory leak", "内存泄漏", ["leak", "leaks"], "performance"),
        new("physics engine", "物理引擎", ["physics", "rigidbody", "collider", "物理"], "physics"),
        new("collision detection", "碰撞检测", ["collision", "collisions"], "physics"),
        new("state machine", "状态机", ["finite state machine", "fsm"], "architecture"),
    ];

    private readonly List<TermEntry> _entries;
    /// <summary>Lower-cased surface form → entries (longest forms matched first).</summary>
    private readonly (string Form, TermEntry Entry)[] _forms;

    public TechnicalTerminology(IEnumerable<TermEntry>? userEntries = null)
    {
        _entries = BuiltIn.Concat(userEntries ?? []).ToList();
        _forms = _entries.SelectMany(e => e.AllForms.Select(f => (Form: f.ToLowerInvariant(), Entry: e)))
            .Where(x => x.Form.Length >= 2)
            .OrderByDescending(x => x.Form.Length)
            .ToArray();
    }

    public static TechnicalTerminology Default { get; } = new();

    public IReadOnlyList<TermEntry> Entries => _entries;

    /// <summary>Terms mentioned in the text (matched in English or Mandarin; Latin forms on word boundaries).</summary>
    public IReadOnlyList<TermEntry> Find(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var lower = text.ToLowerInvariant();
        var found = new List<TermEntry>();
        foreach (var (form, entry) in _forms)
        {
            if (found.Contains(entry)) continue;
            if (Contains(lower, form)) found.Add(entry);
        }
        return found;
    }

    private static bool Contains(string text, string form)
    {
        var isLatin = form.Any(char.IsAsciiLetter);
        var idx = 0;
        while ((idx = text.IndexOf(form, idx, StringComparison.Ordinal)) >= 0)
        {
            if (!isLatin) return true;
            var before = idx == 0 || !char.IsAsciiLetterOrDigit(text[idx - 1]);
            var end = idx + form.Length;
            var after = end >= text.Length || !char.IsAsciiLetterOrDigit(text[end]) || (text[end] == 's' && (end + 1 >= text.Length || !char.IsAsciiLetter(text[end + 1])));
            if (before && after) return true;
            idx++;
        }
        return false;
    }
}

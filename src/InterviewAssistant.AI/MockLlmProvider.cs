using System.Runtime.CompilerServices;
using System.Text;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Mock;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Prompting;

namespace InterviewAssistant.AI;

public sealed record MockLlmOptions
{
    /// <summary>Delay between streamed chunks. Zero for tests.</summary>
    public TimeSpan ChunkDelay { get; init; } = TimeSpan.FromMilliseconds(12);
    /// <summary>Characters per streamed chunk; small values exercise partial-line parsing.</summary>
    public int ChunkSize { get; init; } = 7;
    /// <summary>Delay before the first chunk (simulated time to first token).</summary>
    public TimeSpan FirstTokenDelay { get; init; } = TimeSpan.FromMilliseconds(250);
    /// <summary>When set, the stream throws this message after <see cref="FailAfterChunks"/> chunks.</summary>
    public string? FailWith { get; init; }
    public int FailAfterChunks { get; init; }
}

/// <summary>
/// Deterministic offline LLM. Produces protocol-conformant bilingual answers from a small canned
/// bank, honouring the language list and order declared in the output protocol of the prompt.
/// It never claims personal experience.
/// </summary>
public sealed class MockLlmProvider(MockLlmOptions? options = null) : ILlmProvider
{
    private readonly MockLlmOptions _options = options ?? new();

    public string Name => "Mock";
    public LlmProviderKind Kind => LlmProviderKind.Mock;

    private sealed record Canned(string[] Keys, (string En, string Zh)[] Answer, (string En, string Zh)[] Concepts, (string En, string Zh)? FollowUp);

    private static readonly Canned[] Bank =
    [
        new(["prediction", "reconcil", "预测", "和解", "lag", "延迟"],
        [
            ("I'd use client-side prediction with server reconciliation.", "我会用客户端预测加上服务器和解。"),
            ("The client applies input immediately and keeps a buffer of unacknowledged inputs.", "客户端立刻应用输入，同时保存还没被确认的输入。"),
            ("When a server snapshot arrives, it resets to that state and replays the pending inputs.", "收到服务器快照以后，先回到那个状态，再重放这些输入。"),
            ("The trade-off is extra CPU for re-simulation, but movement feels responsive.", "代价是重新模拟会多花一些 CPU，但操作手感会很跟手。"),
        ],
        [
            ("Server reconciliation: rewind to the authoritative state, replay pending inputs.", "服务器和解：回到权威状态，再重放未确认的输入。"),
            ("Input sequence numbers identify which inputs the server has processed.", "输入序号用来标记服务器已经处理过哪些输入。"),
        ],
        ("I can also explain how I'd smooth small corrections with interpolation.", "我也可以讲讲怎么用插值平滑小的修正。")),

        new(["scriptableobject", "scriptable object"],
        [
            ("A ScriptableObject is a Unity asset that holds shared data outside of scene objects.", "ScriptableObject 是 Unity 里的一种资源，用来在场景对象之外保存共享数据。"),
            ("I'd use it for configuration like weapon stats, so designers can tweak values without touching code.", "我会用它来放配置，比如武器数值，这样策划不用改代码就能调。"),
            ("One caveat is that changes made in Play Mode persist in the editor, so runtime state shouldn't live there.", "要注意的是，在 Play Mode 里的修改会保留在编辑器里，所以运行时状态不要放在里面。"),
        ],
        [
            ("ScriptableObject: data asset, not attached to a GameObject.", "ScriptableObject：数据资源，不挂在 GameObject 上。"),
        ],
        null),

        new(["signal", "信号", "godot"],
        [
            ("In Godot, signals are the built-in observer pattern for nodes.", "在 Godot 里，signal 就是节点自带的观察者模式。"),
            ("A node emits a signal and any connected callable runs, so the emitter doesn't need to know who's listening.", "节点发出 signal，连接的方法就会执行，发送方不用知道谁在监听。"),
            ("I'd use them to keep UI and gameplay decoupled, and connect them in code when the relationship is dynamic.", "我会用它让 UI 和玩法逻辑解耦，关系是动态的时候就在代码里连接。"),
        ],
        [
            ("Godot 4 C#: signals are declared with the [Signal] attribute on a delegate.", "Godot 4 的 C# 里，signal 用带 [Signal] 特性的委托来声明。"),
        ],
        null),

        new(["garbage", "gc", "allocation", "垃圾回收", "内存"],
        [
            ("To reduce garbage collection spikes, I'd avoid allocations in per-frame code.", "为了减少垃圾回收造成的卡顿，我会避免在每帧的代码里分配内存。"),
            ("That means pooling objects, caching collections, and avoiding LINQ and boxing in hot paths.", "也就是用对象池、缓存集合，在热点代码里不用 LINQ，也避免装箱。"),
            ("Then I'd confirm the result with the profiler rather than guessing.", "然后用 Profiler 去确认效果，而不是靠猜。"),
        ],
        [
            ("Span<T> and stackalloc allow temporary buffers without heap allocation.", "Span<T> 和 stackalloc 可以在不分配堆内存的情况下使用临时缓冲区。"),
        ],
        null),
    ];

    private static readonly Canned Generic = new([],
    [
        ("I'd start by clarifying the constraints, like target platform and player count.", "我会先确认一下约束条件，比如目标平台和玩家数量。"),
        ("Then I'd pick the simplest approach that meets them and measure before optimizing.", "然后选一个能满足需求的最简单方案，优化之前先做测量。"),
        ("This is mock-provider output; configure a real AI provider for question-specific answers.", "这是模拟服务的输出；配置真实的 AI 服务后才会针对问题回答。"),
    ],
    [("Measure first: profile before optimizing.", "先测量：优化之前先做性能分析。")],
    null);

    public async IAsyncEnumerable<LlmStreamItem> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var text = BuildResponse(request);
        if (_options.FirstTokenDelay > TimeSpan.Zero) await Task.Delay(_options.FirstTokenDelay, ct).ConfigureAwait(false);

        var chunks = 0;
        for (var i = 0; i < text.Length; i += _options.ChunkSize)
        {
            ct.ThrowIfCancellationRequested();
            if (_options.FailWith is not null && chunks >= _options.FailAfterChunks)
                throw new HttpRequestException(_options.FailWith);
            yield return new LlmTextDelta(text.Substring(i, Math.Min(_options.ChunkSize, text.Length - i)));
            chunks++;
            if (_options.ChunkDelay > TimeSpan.Zero) await Task.Delay(_options.ChunkDelay, ct).ConfigureAwait(false);
        }
        if (_options.FailWith is not null && chunks <= _options.FailAfterChunks)
            throw new HttpRequestException(_options.FailWith);
        yield return new LlmUsage(request.SystemPrompt.Length / 4, text.Length / 4, 0m);
    }

    public Task<ProviderHealth> TestConnectionAsync(CancellationToken ct) =>
        Task.FromResult(new ProviderHealth(true, "Mock provider is always available (offline).", TimeSpan.Zero));

    /// <summary>Builds the full protocol text the mock would stream for a request.</summary>
    public static string BuildResponse(LlmRequest request)
    {
        var markerAt = request.SystemPrompt.IndexOf(StructuredTaskNames.Marker, StringComparison.Ordinal);
        if (markerAt >= 0) return MockStructured.Respond(request, markerAt);

        var langs = ParseLanguages(request.SystemPrompt);
        if (request.SystemPrompt.Contains(Core.Coding.CodingProtocol.ProtocolHeading, StringComparison.Ordinal))
            return MockCoding.Respond(request.SystemPrompt, langs);
        var question = request.Messages.LastOrDefault(m => m.Role == LlmRole.User)?.Content ?? "";
        var lower = question.ToLowerInvariant();
        var canned = Bank.FirstOrDefault(c => c.Keys.Any(k => lower.Contains(k, StringComparison.Ordinal))) ?? Generic;

        var sb = new StringBuilder();
        void Emit(string kind, (string En, string Zh)[] items)
        {
            for (var n = 0; n < items.Length; n++)
            {
                foreach (var lang in langs)
                    sb.Append(kind).Append('|').Append(lang).Append('|').Append(n + 1).Append(": ")
                      .Append(lang == "ZH" ? items[n].Zh : items[n].En).Append('\n');
            }
        }
        Emit("A", canned.Answer);
        Emit("C", canned.Concepts);
        if (canned.FollowUp is { } f) Emit("F", [f]);
        return sb.ToString();
    }

    internal static IReadOnlyList<string> ParseLanguages(string systemPrompt)
    {
        var idx = systemPrompt.IndexOf(AppPolicy.ProtocolLanguagesMarker, StringComparison.Ordinal);
        if (idx < 0) return ["EN"];
        var lineEnd = systemPrompt.IndexOf('\n', idx);
        var value = systemPrompt[(idx + AppPolicy.ProtocolLanguagesMarker.Length)..(lineEnd < 0 ? systemPrompt.Length : lineEnd)];
        var langs = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l is "EN" or "ZH").ToList();
        return langs.Count > 0 ? langs : ["EN"];
    }
}

namespace InterviewAssistant.Core.Mock;

/// <summary>
/// Small built-in bilingual question bank. Used by the offline mock provider and as the fallback when the
/// AI provider is unavailable (such questions are labelled "offline question bank").
/// </summary>
public static class MockQuestionBank
{
    public sealed record BankQuestion(string Category, int Difficulty, string English, string Mandarin, bool Coding = false);

    public static readonly IReadOnlyList<BankQuestion> All =
    [
        new("C# fundamentals", 1, "What is the difference between a struct and a class in C#?", "C# 里 struct 和 class 有什么区别？"),
        new("C# fundamentals", 2, "When does boxing happen in C#, and why does it matter in game code?", "C# 里什么时候会发生装箱？为什么它在游戏代码里很重要？"),
        new("C# fundamentals", 3, "How do async and await work, and what can go wrong when you use them on the main thread?", "async 和 await 是怎么工作的？在主线程上使用时可能出现什么问题？"),
        new("C# fundamentals", 4, "How would you design an allocation-free event system in C#?", "你会怎么在 C# 里设计一个不产生内存分配的事件系统？"),
        new("Unity engine", 1, "Explain the order of Awake, OnEnable, Start, Update and FixedUpdate.", "请解释 Awake、OnEnable、Start、Update 和 FixedUpdate 的执行顺序。"),
        new("Unity engine", 2, "When would you use a ScriptableObject instead of a MonoBehaviour?", "什么时候你会用 ScriptableObject 而不是 MonoBehaviour？"),
        new("Unity engine", 3, "How do coroutines differ from async/await in Unity?", "在 Unity 里，协程和 async/await 有什么区别？"),
        new("Unity engine", 4, "How would you structure asset loading with Addressables for a game with downloadable content?", "如果游戏有可下载内容，你会怎么用 Addressables 组织资源加载？"),
        new("Godot engine", 1, "What is the scene tree in Godot and how do nodes become ready?", "Godot 的场景树是什么？节点是怎么进入 ready 状态的？"),
        new("Godot engine", 2, "How do you declare and connect a signal in Godot C#?", "在 Godot C# 里怎么声明和连接 signal？"),
        new("Godot engine", 3, "When would you use a custom Resource instead of a Node in Godot?", "在 Godot 里，什么时候你会用自定义 Resource 而不是 Node？"),
        new("Gameplay programming", 1, "How would you implement a cooldown for an ability?", "你会怎么实现一个技能的冷却时间？"),
        new("Gameplay programming", 2, "How would you structure a character controller that supports jumping, dashing and wall sliding?", "你会怎么设计一个支持跳跃、冲刺和贴墙滑行的角色控制器？"),
        new("Gameplay programming", 3, "How would you build a data-driven ability system that designers can extend?", "你会怎么做一个策划可以扩展的数据驱动技能系统？"),
        new("Multiplayer networking", 1, "What is the difference between server authority and client authority?", "服务器权威和客户端权威有什么区别？"),
        new("Multiplayer networking", 2, "How do client-side prediction and server reconciliation work together?", "客户端预测和服务器校正是怎么配合工作的？"),
        new("Multiplayer networking", 3, "How does lag compensation work for hitscan weapons, and what are its downsides?", "延迟补偿在即时命中武器上是怎么工作的？它有什么缺点？"),
        new("Multiplayer networking", 4, "How would you reduce bandwidth for a 64-player match?", "在一场 64 人的对局里，你会怎么降低带宽？"),
        new("Multiplayer networking", 5, "Design the netcode for a physics-based multiplayer game. Where does authority live and how do you hide latency?", "请为一个基于物理的多人游戏设计网络同步方案。权威放在哪里？怎么隐藏延迟？"),
        new("Software architecture", 2, "Why might you prefer composition over inheritance in game code?", "为什么在游戏代码里可能更倾向于组合而不是继承？"),
        new("Software architecture", 3, "What are the trade-offs between singletons, a service locator and dependency injection?", "单例、服务定位器和依赖注入之间有什么权衡？"),
        new("Software architecture", 4, "How would you keep a large Unity project maintainable as the team grows?", "团队变大时，你会怎么让一个大型 Unity 项目保持可维护？"),
        new("Performance optimization", 1, "What causes garbage collection spikes in a game, and how do you avoid them?", "游戏里的垃圾回收卡顿是怎么造成的？怎么避免？"),
        new("Performance optimization", 2, "How do you find out whether a game is CPU-bound or GPU-bound?", "你怎么判断一个游戏是 CPU 瓶颈还是 GPU 瓶颈？"),
        new("Performance optimization", 3, "How would you reduce draw calls in a busy scene?", "在一个复杂的场景里，你会怎么减少绘制调用？"),
        new("Debugging", 2, "A bug only happens in release builds on one platform. How do you approach it?", "有一个 bug 只在某个平台的发布版本里出现，你会怎么排查？"),
        new("Debugging", 3, "Players report rubber-banding in multiplayer. How do you investigate?", "玩家反馈多人模式里有拉扯回弹的现象，你会怎么调查？"),
        new("System design", 3, "Design a matchmaking service for a competitive game.", "请为一款竞技游戏设计一个匹配服务。"),
        new("System design", 4, "Design a save system that works across platforms and survives crashes.", "请设计一个跨平台、并且能在崩溃后保证数据安全的存档系统。"),
        new("Data structures & algorithms", 2, "How would you find the nearest enemy among many efficiently?", "在很多敌人里，你会怎么高效地找到最近的一个？"),
        new("Data structures & algorithms", 3, "Explain how A* pathfinding works and how you would optimize it for many agents.", "请解释 A* 寻路的原理，以及在很多单位的情况下怎么优化。"),
        new("Testing", 2, "How do you unit test gameplay code that depends on the engine?", "依赖引擎的玩法代码，你怎么做单元测试？"),
        new("Behavioral", 1, "Tell me about a project you are proud of and your role in it.", "说说一个你引以为傲的项目，以及你在里面的角色。"),
        new("Behavioral", 2, "Tell me about a time you disagreed with a teammate about a technical decision.", "说说有一次你和队友在技术决策上意见不一致的经历。"),
        new("Behavioral", 3, "Describe a time you had to ship under a tight deadline. What did you cut and why?", "说说一次你需要在很紧的期限内交付的经历。你砍掉了什么？为什么？"),
        new("Project deep dive", 2, "Walk me through the architecture of the most complex system you have built.", "请介绍一下你做过的最复杂的系统的架构。"),
        new("Project deep dive", 3, "What was the hardest technical problem in your last project and how did you solve it?", "你上一个项目里最难的技术问题是什么？你是怎么解决的？"),
        new("Coding exercise", 2, "Write a function that returns the k most frequent items in a list. Explain its complexity.", "写一个函数，返回列表里出现频率最高的 k 个元素，并说明它的复杂度。", Coding: true),
        new("Coding exercise", 3, "Implement a generic object pool in C# with Get and Release. How would you make it thread-safe?", "用 C# 实现一个带 Get 和 Release 的泛型对象池。怎么让它线程安全？", Coding: true),
    ];

    /// <summary>Closest unused question for the category and difficulty (deterministic).</summary>
    public static BankQuestion Pick(string category, int difficulty, IReadOnlyCollection<string> alreadyAsked)
    {
        var candidates = All.Where(q => q.Category.Equals(category, StringComparison.OrdinalIgnoreCase) && !alreadyAsked.Contains(q.English)).ToList();
        if (candidates.Count == 0) candidates = All.Where(q => !alreadyAsked.Contains(q.English)).ToList();
        if (candidates.Count == 0) candidates = All.ToList();
        return candidates.OrderBy(q => Math.Abs(q.Difficulty - difficulty)).ThenBy(q => q.Difficulty).First();
    }
}

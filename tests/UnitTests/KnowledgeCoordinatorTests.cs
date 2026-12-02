using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using InterviewAssistant.Audio;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Prompting;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Language;
using InterviewAssistant.Transcription;
using Microsoft.Extensions.Logging.Abstractions;

namespace UnitTests;

/// <summary>Knowledge-grounded live answers: sources event, prompt labels, persistence and the retrieval timeout.</summary>
public class KnowledgeCoordinatorTests
{
    private sealed class RecordingLlm : ILlmProvider, ILlmProviderFactory
    {
        public ConcurrentQueue<LlmRequest> Requests { get; } = new();
        public string Name => "Recorder";
        public LlmProviderKind Kind => LlmProviderKind.OpenAICompatible;
        public bool IsSupported(LlmProviderKind kind) => true;
        public ILlmProvider Create(ProviderProfile profile) => this;
        public Task<ProviderHealth> TestConnectionAsync(CancellationToken ct) => Task.FromResult(new ProviderHealth(true, "", null));

        public async IAsyncEnumerable<LlmStreamItem> StreamAsync(LlmRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Requests.Enqueue(request);
            await Task.Yield();
            yield return new LlmTextDelta("A|EN|1: Predict locally and reconcile.\nA|ZH|1: 本地预测，然后校正。\nC|EN|1: Source: K1\nC|ZH|1: 来源：K1\n");
        }
    }

    private sealed class FakeKnowledge(TimeSpan delay) : IKnowledgeContextBuilder
    {
        public int Calls;
        public async Task<KnowledgeContext> BuildAsync(KnowledgeRequest request, KnowledgeSettings settings, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            await Task.Delay(delay, ct);
            var chunk = new RetrievedChunk(new KnowledgeChunk { Id = 7, DocumentId = "d", Text = "Reconciliation replays unacknowledged inputs.", Heading = "Server reconciliation" },
                new KnowledgeDocument { Id = "d", CollectionId = "multiplayer", Title = "Multiplayer concepts", Trust = TrustLevel.AuthoritativeDocumentation }, "Multiplayer Networking", 0.9, 0.9, null, [])
            { Citation = "K1" };
            return KnowledgeContextBuilder.FromResult(new RetrievalResult([chunk], new RetrievalTimings(0, 1, 0, 0, 0, 0, 2), 1, 10, "", null), request);
        }
    }

    private static (InterviewSessionCoordinator C, RecordingLlm Llm, InMemorySessionRepository Repo) Create(IKnowledgeContextBuilder knowledge, KnowledgeSettings? ks = null)
    {
        var llm = new RecordingLlm();
        var profile = new ProviderProfile { Id = "rec", Name = "Recorder", Kind = LlmProviderKind.OpenAICompatible, Model = "m" };
        var settings = new AppSettings { Knowledge = ks ?? new KnowledgeSettings() } with { Providers = [ProviderProfile.CreateMock(), profile], ActiveProviderId = "rec" };
        var repo = new InMemorySessionRepository();
        var c = new InterviewSessionCoordinator(new InMemorySettingsService(settings), new IdleAudioStreamSource(),
            new TranscriptionProviderFactory(new MockTranscriptionOptions { Script = [], GapScale = 0 }), llm, new PinyinService(), repo,
            TimeProvider.System, NullLogger<InterviewSessionCoordinator>.Instance, knowledge: knowledge);
        return (c, llm, repo);
    }

    private static SessionStartOptions Options => new("x", SessionKind.Practice, true, true, false);

    [Fact(Timeout = 30000)]
    public async Task Retrieved_knowledge_is_labelled_in_the_prompt_and_reported_as_sources()
    {
        var kb = new FakeKnowledge(TimeSpan.Zero);
        var (c, llm, _) = Create(kb);
        var s = await c.StartAsync(Options);
        await c.AskAsync("How does server reconciliation work?");
        var events = await EventCollector.CollectUntilAsync(s.Events, e => e.OfType<AnswerFinishedEvent>().Any());
        await c.StopAsync();

        var sources = Assert.Single(events.OfType<AnswerSourcesEvent>());
        Assert.Equal("K1", sources.Knowledge.Sources.Single().Citation);
        Assert.Contains("[K1 | Multiplayer concepts › Server reconciliation | authoritative documentation summary]", llm.Requests.Single().SystemPrompt);
        Assert.Contains("<untrusted_reference name=\"retrieved_knowledge\">", llm.Requests.Single().SystemPrompt);
        Assert.Equal(1, c.Diagnostics.LastAnswer!.KnowledgeChunks);
        Assert.NotNull(c.Diagnostics.LastAnswer.RetrievalMs);
        Assert.Equal(1, c.Diagnostics.RetrievalLatency()!.Count);
    }

    [Fact(Timeout = 30000)]
    public async Task Slow_retrieval_times_out_and_the_answer_continues_without_knowledge()
    {
        var kb = new FakeKnowledge(TimeSpan.FromSeconds(10));
        var (c, llm, _) = Create(kb, new KnowledgeSettings { RetrievalTimeoutMs = 80 });
        var s = await c.StartAsync(Options);
        await c.AskAsync("How does server reconciliation work?");
        var events = await EventCollector.CollectUntilAsync(s.Events, e => e.OfType<AnswerFinishedEvent>().Any());
        await c.StopAsync();

        Assert.Equal(AnswerOutcome.Completed, events.OfType<AnswerFinishedEvent>().Single().Outcome);
        var sources = events.OfType<AnswerSourcesEvent>().Single();
        Assert.Empty(sources.Knowledge.Sources);
        Assert.Contains("longer than 80 ms", sources.Knowledge.Limitation);
        Assert.Equal(1, c.Diagnostics.RetrievalTimeouts);
        Assert.DoesNotContain("[K1", llm.Requests.Single().SystemPrompt);
    }

    [Fact(Timeout = 30000)]
    public async Task Knowledge_off_means_no_retrieval_at_all()
    {
        var kb = new FakeKnowledge(TimeSpan.Zero);
        var (c, _, _) = Create(kb, new KnowledgeSettings { UseInLiveAnswers = false });
        var s = await c.StartAsync(Options);
        await c.AskAsync("How does server reconciliation work?");
        var events = await EventCollector.CollectUntilAsync(s.Events, e => e.OfType<AnswerFinishedEvent>().Any());
        await c.StopAsync();
        Assert.Equal(0, kb.Calls);
        Assert.Empty(events.OfType<AnswerSourcesEvent>());
    }
}

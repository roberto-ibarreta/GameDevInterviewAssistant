using System.Diagnostics;
using System.Globalization;
using System.Text;
using InterviewAssistant.AI;
using InterviewAssistant.App.State;
using InterviewAssistant.Audio;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Export;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Export;
using InterviewAssistant.Language;
using InterviewAssistant.Storage;
using InterviewAssistant.Transcription;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace IntegrationTests;

/// <summary>Deterministic long-session simulation shared by the stability tests and the performance harness.</summary>
internal static class SessionSimulator
{
    private static readonly string[] Questions =
    [
        "How would you implement client-side prediction?", "What is a ScriptableObject used for?", "How do Godot signals work?",
        "How do you reduce garbage collection spikes?", "What is lag compensation?", "Explain server reconciliation.",
        "这个功能你会怎么做客户端预测？", "How would you structure an inventory system with C# generics?",
    ];

    /// <summary>Utterances are 20 s apart on the session timeline (3 per minute), so N minutes of script carry real
    /// N-minute timestamps; <see cref="Speedup"/> replays them faster in wall-clock time.</summary>
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(20);
    public const double Speedup = 500;

    /// <summary>One question and two candidate lines per simulated minute.</summary>
    public static IReadOnlyList<ScriptedUtterance> Script(int minutes)
    {
        var list = new List<ScriptedUtterance>();
        for (var m = 0; m < minutes; m++)
        {
            var q = Questions[m % Questions.Length];
            // Unique text per minute: identical repeats would (correctly) be dropped by the transcript de-duplicator.
            q = q[..^1] + $" (case {m})" + q[^1];
            list.Add(new(AudioChannel.Interviewer, q, Gap));
            list.Add(new(AudioChannel.Candidate, $"Sure, for case {m} I would keep the server authoritative and predict locally.", Gap));
            list.Add(new(AudioChannel.Candidate, $"Then I would reconcile with snapshot number {m} and smooth corrections.", Gap));
        }
        return list;
    }

    public static AppSettings Settings(AnswerLanguageMode language = AnswerLanguageMode.Both, bool pinyin = true) => new AppSettings
    {
        Language = new LanguageSettings { AnswerLanguage = language, ShowPinyin = pinyin },
        Conversation = new ConversationSettings { AnswerDelayMs = 0 },
    }.Normalize();

    public sealed record RunResult(int ExpectedSegments, int StoredSegments, int DistinctSegments, int CompletedSuggestions, int Answers, double WallMs,
        long ManagedBeforeBytes, long ManagedAfterBytes, long WorkingSetAfterBytes, SessionDiagnostics Diagnostics, IReadOnlyList<string> Missing);

    public static async Task<RunResult> RunAsync(string db, int minutes, AppSettings settings, MockLlmOptions? llm = null, double speedup = Speedup)
    {
        var repo = new SqliteSessionRepository(db);
        await repo.InitializeAsync();
        var script = Script(minutes);
        var coordinator = new InterviewSessionCoordinator(new IntegrationSettings(settings), new IdleAudioStreamSource(),
            new TranscriptionProviderFactory(new MockTranscriptionOptions { Script = script, PartialInterval = TimeSpan.Zero, GapScale = 1 / speedup }),
            new LlmProviderFactory(llm ?? new MockLlmOptions { ChunkDelay = TimeSpan.Zero, FirstTokenDelay = TimeSpan.Zero, ChunkSize = 40 }),
            new PinyinService(), repo, TimeProvider.System, NullLogger<InterviewSessionCoordinator>.Instance);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var before = GC.GetTotalMemory(true);
        var sw = Stopwatch.StartNew();
        var session = await coordinator.StartAsync(new SessionStartOptions($"Simulated {minutes} min", SessionKind.Practice, true, true, false));
        var finals = 0;
        var answers = 0;
        // Drain events until every scripted utterance was finalized and the last answer finished.
        var drain = Task.Run(async () =>
        {
            await foreach (var e in session.Events.ReadAllAsync())
            {
                if (e is TranscriptEvent { Update.IsFinal: true }) finals++;
                if (e is AnswerFinishedEvent) answers++;
            }
        });
        // Wait until every utterance is final; give up when nothing progressed for 15 s (reported by the caller's asserts).
        var lastProgress = Stopwatch.StartNew();
        var seen = -1;
        while (finals < script.Count && lastProgress.Elapsed < TimeSpan.FromSeconds(15))
        {
            await Task.Delay(50);
            var now = Volatile.Read(ref finals) + Volatile.Read(ref answers);
            if (now != seen) { seen = now; lastProgress.Restart(); }
        }
        await Task.Delay(300); // let the last answer finish
        await coordinator.StopAsync();
        await drain;
        sw.Stop();
        var diagnostics = coordinator.Diagnostics;
        await coordinator.DisposeAsync();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        var after = GC.GetTotalMemory(true);
        var segments = await repo.GetSegmentsAsync(session.SessionId);
        var suggestions = await repo.GetSuggestionsAsync(session.SessionId);
        using var p = Process.GetCurrentProcess();
        return new RunResult(script.Count, segments.Count, segments.Select(s => (s.Channel, s.Text)).Distinct().Count(),
            suggestions.Count(s => s.Status == SuggestionStatus.Completed), answers, sw.Elapsed.TotalMilliseconds, before, after, p.WorkingSet64, diagnostics,
            script.Select(u => u.Text).Except(segments.Select(s => s.Text)).ToList());
    }
}

internal sealed class IntegrationSettings(AppSettings settings) : ISettingsService
{
    public AppSettings Current { get; private set; } = settings;
    public event EventHandler<SettingsChangedEventArgs>? Changed;
    public Task<AppSettings> UpdateAsync(Func<AppSettings, AppSettings> update, CancellationToken ct = default)
    {
        var previous = Current;
        Current = update(previous).Normalize();
        Changed?.Invoke(this, new(previous, Current));
        return Task.FromResult(Current);
    }
}

/// <summary>
/// The memory assertions read <see cref="GC.GetTotalMemory(bool)"/>, which counts the whole test process: classes
/// running in parallel inflated it (30 MB "growth" on a GitHub runner for the 0.9.0-beta.2 tag build, 0 MB when run
/// alone). This collection runs after all parallel tests, by itself.
/// </summary>
[CollectionDefinition(nameof(MemorySensitive), DisableParallelization = true)]
public sealed class MemorySensitive;

/// <summary>Always-on stability checks with a compressed 60-minute-equivalent session (runs in seconds).</summary>
[Collection(nameof(MemorySensitive))]
public class LongSessionStabilityTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gdia-long-" + Guid.NewGuid().ToString("N"));
    public ValueTask InitializeAsync() { Directory.CreateDirectory(_dir); return ValueTask.CompletedTask; }
    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    [Fact(Timeout = 300_000)]
    public async Task A_60_minute_equivalent_session_keeps_every_segment_once_and_stays_bounded()
    {
        var r = await SessionSimulator.RunAsync(Path.Combine(_dir, "s.db"), 60, SessionSimulator.Settings());
        Assert.True(r.Missing.Count == 0, "missing: " + string.Join(" | ", r.Missing)); // nothing lost
        Assert.Equal(r.ExpectedSegments, r.StoredSegments);
        Assert.Equal(r.StoredSegments, r.DistinctSegments);           // nothing duplicated
        // Replayed 500x faster, a new question can arrive before the previous answer finishes on a slow machine
        // (the stale answer is then correctly cancelled): 60/60 locally, 44/60 on a GitHub-hosted runner. Require
        // that answers keep flowing, not a timing-dependent count; data integrity is asserted strictly above.
        Assert.True(r.CompletedSuggestions >= 30, $"{r.CompletedSuggestions} completed answers");
        Assert.True(r.ManagedAfterBytes - r.ManagedBeforeBytes < 64L * 1024 * 1024, $"managed memory grew by {(r.ManagedAfterBytes - r.ManagedBeforeBytes) / 1024 / 1024} MB");
    }

    [Fact(Timeout = 300_000)]
    public async Task Repeated_start_and_stop_does_not_leak()
    {
        var db = Path.Combine(_dir, "cycles.db");
        await SessionSimulator.RunAsync(db, 2, SessionSimulator.Settings()); // warm-up
        GC.Collect(); GC.WaitForPendingFinalizers();
        var baseline = GC.GetTotalMemory(true);
        for (var i = 0; i < 15; i++) await SessionSimulator.RunAsync(db, 2, SessionSimulator.Settings());
        GC.Collect(); GC.WaitForPendingFinalizers();
        var growth = GC.GetTotalMemory(true) - baseline;
        Assert.True(growth < 24L * 1024 * 1024, $"managed memory grew by {growth / 1024 / 1024} MB over 15 start/stop cycles");
    }
}

/// <summary>
/// Opt-in performance harness (GDIA_PERF_REPORT=1; output in GDIA_PERF_REPORT_PATH). Everything is measured
/// in this run; mock-provider numbers measure the app's own processing only (no network, no model).
/// </summary>
public class PerformanceHarness
{
    private static string Ms(LatencySummary? s) => s is null ? "n/a" : string.Format(CultureInfo.InvariantCulture, "{0:0.0} / {1:0.0} / {2:0.0} (n={3})", s.P50, s.P95, s.Max, s.Count);

    [Fact(Timeout = 1_800_000)]
    public async Task Write_performance_report()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("GDIA_PERF_REPORT") == "1", "Set GDIA_PERF_REPORT=1 to run the performance harness.");
        var dir = Path.Combine(Path.GetTempPath(), "gdia-perf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder();
        try
        {
            using var proc = Process.GetCurrentProcess();
            sb.AppendLine($"Measured {DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz} · {Environment.ProcessorCount} logical CPUs · {System.Runtime.InteropServices.RuntimeInformation.OSDescription} · .NET {Environment.Version} · Debug build, test host process.");
            sb.AppendLine();

            // 1. Language configurations, mock provider with zero delay (pipeline-only).
            sb.AppendLine("## 1. Answer pipeline per language configuration (mock provider, zero delay — app processing only)").AppendLine();
            sb.AppendLine("Values are P50 / P95 / max in ms from question detection to the event, n = answers.").AppendLine();
            sb.AppendLine("| Configuration | Context assembly | Prompt composition | First token | First sentence | First Mandarin | First aligned pair | Complete | Pinyin (total per answer) |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|");
            foreach (var (label, lang, py) in new[]
            {
                ("English only", AnswerLanguageMode.EnglishOnly, false), ("Mandarin only, no Pinyin", AnswerLanguageMode.MandarinOnly, false),
                ("Mandarin only + Pinyin", AnswerLanguageMode.MandarinOnly, true), ("English + Mandarin, no Pinyin", AnswerLanguageMode.Both, false),
                ("English + Mandarin + Pinyin", AnswerLanguageMode.Both, true),
            })
            {
                var r = await SessionSimulator.RunAsync(Path.Combine(dir, label.GetHashCode().ToString("x", CultureInfo.InvariantCulture) + ".db"), 40, SessionSimulator.Settings(lang, py));
                var d = r.Diagnostics;
                sb.AppendLine($"| {label} | {Ms(d.Summarize(x => x.ContextAssemblyMs))} | {Ms(d.Summarize(x => x.PromptCompositionMs))} | {Ms(d.Summarize(x => x.FirstTokenMs))} | {Ms(d.Summarize(x => x.FirstSentenceMs))} | {Ms(d.Summarize(x => x.FirstMandarinMs))} | {Ms(d.Summarize(x => x.FirstAlignedPairMs))} | {Ms(d.Summarize(x => x.TotalMs))} | {Ms(d.Summarize(x => x.PinyinMs))} |");
            }

            // 2. Simulated provider latency (mock default: 250 ms first token, streamed in small chunks).
            sb.AppendLine().AppendLine("## 2. Same pipeline with the mock provider's simulated latency (250 ms to first token, 7-character chunks every 12 ms; script replayed 20× faster so each answer can finish)").AppendLine();
            var sim = await SessionSimulator.RunAsync(Path.Combine(dir, "sim.db"), 10, SessionSimulator.Settings(), new MockLlmOptions(), speedup: 20);
            sb.AppendLine($"First token {Ms(sim.Diagnostics.Summarize(x => x.FirstTokenMs))} · first sentence {Ms(sim.Diagnostics.Summarize(x => x.FirstSentenceMs))} · first aligned pair {Ms(sim.Diagnostics.Summarize(x => x.FirstAlignedPairMs))} · complete {Ms(sim.Diagnostics.Summarize(x => x.TotalMs))}");
            sb.AppendLine("The difference to section 1 is the simulated provider; real providers must be measured with their own keys (Diagnostics → Run benchmark).");

            // 3. Long sessions.
            sb.AppendLine().AppendLine($"## 3. Long-session stability (session timestamps span N minutes, replayed {SessionSimulator.Speedup:0}× faster; one question + two candidate lines per minute; English + Mandarin + Pinyin; SQLite on disk)").AppendLine();
            sb.AppendLine("| Session minutes | Utterances | Stored segments | Duplicates | Completed answers | Wall time | Managed memory before → after (after full GC) | Working set after |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|");
            foreach (var minutes in new[] { 30, 60, 120, 240 })
            {
                var r = await SessionSimulator.RunAsync(Path.Combine(dir, $"long{minutes}.db"), minutes, SessionSimulator.Settings());
                sb.AppendLine($"| {minutes} | {r.ExpectedSegments} | {r.StoredSegments} | {r.StoredSegments - r.DistinctSegments} | {r.CompletedSuggestions} | {r.WallMs / 1000:0.0} s | {r.ManagedBeforeBytes / 1048576.0:0.0} → {r.ManagedAfterBytes / 1048576.0:0.0} MB | {r.WorkingSetAfterBytes / 1048576.0:0} MB |");
            }

            // 4. Start/stop cycles.
            GC.Collect(); GC.WaitForPendingFinalizers();
            var m0 = GC.GetTotalMemory(true);
            for (var i = 0; i < 30; i++) await SessionSimulator.RunAsync(Path.Combine(dir, "cycle.db"), 1, SessionSimulator.Settings());
            GC.Collect(); GC.WaitForPendingFinalizers();
            var m1 = GC.GetTotalMemory(true);
            proc.Refresh();
            sb.AppendLine().AppendLine($"## 4. 30 session start/stop cycles").AppendLine();
            sb.AppendLine($"Managed memory {m0 / 1048576.0:0.0} → {m1 / 1048576.0:0.0} MB after full GC; {proc.Threads.Count} threads, {proc.HandleCount} handles at the end.");

            // 5. Pinyin throughput.
            var pinyin = new PinyinService();
            var sentence = "我会用客户端预测加上服务器校正，然后用实体插值平滑其他玩家的移动。";
            pinyin.Convert(sentence);
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < 2000; i++) pinyin.Render(pinyin.Convert(sentence), PinyinFormat.ToneMarks);
            sb.AppendLine().AppendLine("## 5. Pinyin").AppendLine();
            sb.AppendLine($"{sw.Elapsed.TotalMilliseconds / 2000:0.000} ms per {sentence.Length}-character sentence (convert + render, 2,000 iterations).");

            // 6. SQLite.
            var db = Path.Combine(dir, "sql.db");
            var repo = new SqliteSessionRepository(db);
            await repo.InitializeAsync();
            sw.Restart();
            for (var i = 0; i < 1000; i++)
                await repo.CreateSessionAsync(new SessionRecord($"s{i}", $"Session {i}", SessionKind.Live, DateTimeOffset.UnixEpoch.AddHours(i), DateTimeOffset.UnixEpoch.AddHours(i).AddMinutes(40), "Mock", "m", "{}", ""));
            var createMs = sw.Elapsed.TotalMilliseconds / 1000;
            sw.Restart();
            for (var i = 0; i < 2400; i++)
                await repo.AddSegmentAsync(new StoredTranscriptSegment(0, "s0", i % 2 == 0 ? AudioChannel.Interviewer : AudioChannel.Candidate, $"Line {i}: server reconciliation and 客户端预测 number {i}", TimeSpan.FromSeconds(i * 3), TimeSpan.FromSeconds(i * 3 + 2), DetectedLanguage.Mixed, 0.9, $"u{i}"));
            var segMs = sw.Elapsed.TotalMilliseconds / 2400;
            var library = new SqliteSessionLibrary(db);
            sw.Restart();
            for (var i = 0; i < 20; i++) await library.QueryAsync(new SessionQuery { Skip = i * 50 % 1000 });
            var pageMs = sw.Elapsed.TotalMilliseconds / 20;
            sw.Restart();
            var page = await library.QueryAsync(new SessionQuery { Text = "客户端预测" });
            var searchMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            var transcript = await library.GetTranscriptAsync("s0");
            var transcriptMs = sw.Elapsed.TotalMilliseconds;
            sb.AppendLine().AppendLine("## 6. SQLite (1,000 sessions, one with 2,400 lines ≈ 2 hours)").AppendLine();
            sb.AppendLine($"Create session {createMs:0.00} ms · insert segment {segMs:0.00} ms (one transaction each, as during a session) · session list page (50) {pageMs:0.0} ms · full-text search over all transcripts {searchMs:0.0} ms ({page.Total} hit) · load 2,400-line transcript with corrections {transcriptMs:0.0} ms.");

            // 7. Export of the 2-hour transcript.
            sb.AppendLine().AppendLine("## 7. Export of the 2,400-line transcript").AppendLine();
            var data = new SessionExportData { Session = (await repo.GetSessionAsync("s0"))!, Metadata = new SessionMetadata { SessionId = "s0" }, Transcript = transcript };
            var service = new ExportService();
            foreach (var f in Enum.GetValues<ExportFormat>())
            {
                sw.Restart();
                var doc = new ExportBuilder(pinyin).Build(data, new ExportOptions { Format = f, Content = ExportContent.OriginalConversation }, DateTimeOffset.UtcNow);
                var result = await service.ExportAsync(doc, Path.Combine(dir, "export"), ExistingFilePolicy.KeepBoth, default);
                sb.AppendLine($"- {f}: {sw.Elapsed.TotalMilliseconds:0} ms, {result.Bytes / 1024.0:0} KB");
            }

            // 8. Live-state update cost (what the UI thread does per streamed line, excluding WPF layout).
            var state = new LiveSessionState(new DisplayState(new IntegrationSettings(new AppSettings())), pinyin);
            var q = new DetectedQuestion("q", "Explain prediction.", QuestionCategory.Technical, DetectedLanguage.English, false, TimeSpan.Zero);
            state.Apply(new SessionStartedEvent("s", "x", DateTimeOffset.UtcNow, true, false));
            sw.Restart();
            for (var i = 0; i < 400; i++)
            {
                var id = "a" + i;
                state.Apply(new AnswerStartedEvent(id, q, "Mock", "m", AnswerLanguageMode.Both));
                for (var n = 1; n <= 4; n++)
                {
                    state.Apply(new AnswerLineEvent(id, AnswerPartKind.Answer, AnswerLang.Mandarin, n, "我会用客户端预测。", true, pinyin.Convert("我会用客户端预测。")));
                    state.Apply(new AnswerLineEvent(id, AnswerPartKind.Answer, AnswerLang.English, n, "I would use client-side prediction.", true, null));
                }
            }
            sb.AppendLine().AppendLine("## 8. Live state update (per applied answer line, without WPF layout)").AppendLine();
            sb.AppendLine($"{sw.Elapsed.TotalMilliseconds / 3600 * 1000:0.0} µs per event over 3,600 events (400 bilingual answers); answers kept in memory: {state.Answers.Count} (bounded).");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
        var path = Environment.GetEnvironmentVariable("GDIA_PERF_REPORT_PATH") ?? Path.Combine(Path.GetTempPath(), "gdia-perf.md");
        await File.WriteAllTextAsync(path, sb.ToString());
    }
}

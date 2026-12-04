using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using InterviewAssistant.App;
using InterviewAssistant.App.Services;
using InterviewAssistant.App.State;
using InterviewAssistant.App.ViewModels;
using InterviewAssistant.App.Views;
using InterviewAssistant.Core;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests;

/// <summary>
/// OPT-IN design tool: renders the main window on every page, plus the overlay, to PNG files with
/// realistic demo data. Set GDIA_SCREENSHOT_DIR to an output folder (optionally GDIA_SCREENSHOT_THEME=Light).
/// Rendering is offscreen (nothing is shown, no hotkeys are registered).
/// </summary>
public class ScreenshotHarness(ITestOutputHelper output)
{
    [Fact(Timeout = 120000)]
    public void Render_all_screens()
    {
        var outDir = Environment.GetEnvironmentVariable("GDIA_SCREENSHOT_DIR");
        Assert.SkipWhen(string.IsNullOrEmpty(outDir), "Set GDIA_SCREENSHOT_DIR to render UI screenshots.");
        Directory.CreateDirectory(outDir!);
        var light = Environment.GetEnvironmentVariable("GDIA_SCREENSHOT_THEME") == "Light";
        var dataDir = Path.Combine(Path.GetTempPath(), "gdia-shots-" + Guid.NewGuid().ToString("N"));
        Exception? failure = null;
        var written = new List<string>();

        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    App.SuppressStartupForTests = true;
                    var app = new App();
                    app.InitializeComponent();
                    var paths = new AppPaths(dataDir);
                    paths.EnsureCreated();
                    var services = new ServiceCollection();
                    services.AddLogging();
                    App.ConfigureServices(services, paths);
                    var sp = services.BuildServiceProvider();
                    await sp.GetRequiredService<ISessionRepository>().InitializeAsync();
                    var settings = sp.GetRequiredService<ISettingsService>();
                    await settings.UpdateAsync(s => s with { Appearance = s.Appearance with { Theme = light ? AppTheme.Light : AppTheme.Dark } });
                    await SeedHistoryAsync(sp.GetRequiredService<ISessionRepository>());
                    await SeedKnowledgeAsync(sp);

                    var main = sp.GetRequiredService<MainWindow>();
                    var vm = sp.GetRequiredService<MainViewModel>();
                    SeedLiveSession(sp);

                    var root = (FrameworkElement)main.Content;
                    main.Content = null;
                    var host = new Border { Child = root, Width = 1360, Height = 860, DataContext = main.DataContext };
                    host.SetResourceReference(Border.BackgroundProperty, "App.Background");

                    for (var i = 0; i < vm.Pages.Count; i++)
                    {
                        vm.CurrentPage = vm.Pages[i];
                        await vm.Pages[i].OnNavigatedToAsync();
                        if (vm.Pages[i] is InterviewPreparationViewModel prep) await prep.GenerateCommand.ExecuteAsync(null);
                        await Task.Delay(50);
                        var file = Path.Combine(outDir!, $"{i:00}-{Sanitize(vm.Pages[i].Title)}.png");
                        Render(host, file);
                        written.Add(file);
                    }

                    // Mock interview with the offline provider: question, feedback, report.
                    var mock = vm.Pages.OfType<MockInterviewViewModel>().Single();
                    vm.CurrentPage = mock;
                    await mock.OnNavigatedToAsync();
                    mock.InterviewLanguage = InterviewAssistant.Core.Mock.InterviewLanguage.Mixed;
                    mock.CoachingLanguage = InterviewAssistant.Core.Mock.CoachingLanguage.Both;
                    await mock.StartCommand.ExecuteAsync(null);
                    await mock.AssistCommand.ExecuteAsync(InterviewAssistant.Core.Mock.AssistanceKind.Hint);
                    mock.AnswerText = "I keep the server authoritative. The client predicts its own movement, keeps unacknowledged inputs, and replays them after each server snapshot.";
                    foreach (var (name, action) in new (string, Func<Task>)[]
                    {
                        ("92-mock-question", () => Task.CompletedTask),
                        ("93-mock-feedback", () => mock.SubmitCommand.ExecuteAsync(null)),
                        ("94-mock-report", () => mock.FinishCommand.ExecuteAsync(null)),
                    })
                    {
                        await action();
                        await Task.Delay(50);
                        var f = Path.Combine(outDir!, name + ".png");
                        Render(host, f);
                        written.Add(f);
                    }

                    // Session page when it cannot start: OpenAI transcription selected, no key in this temp data folder.
                    await sp.GetRequiredService<SessionRunner>().StopAsync();
                    await settings.UpdateAsync(s => s with { Transcription = s.Transcription with { Provider = TranscriptionProviderKind.OpenAIStreaming } });
                    var sessionPage = vm.Pages.OfType<InterviewSessionViewModel>().Single();
                    vm.CurrentPage = sessionPage;
                    await sessionPage.OnNavigatedToAsync();
                    await Task.Delay(50);
                    var blockedFile = Path.Combine(outDir!, "91-session-not-ready.png");
                    Render(host, blockedFile);
                    written.Add(blockedFile);

                    var overlayVm = new OverlayViewModel(settings, sp.GetRequiredService<LiveSessionState>(), sp.GetRequiredService<OverlayService>());
                    var overlay = new OverlayWindow(overlayVm, settings);
                    // Bindings inside the overlay's scroll area only attach once the window has been shown; without
                    // this the capture shows both answer layouts (expanded and compact) at once.
                    overlay.Show();
                    overlay.UpdateLayout();
                    var overlayRoot = (FrameworkElement)overlay.Content;
                    overlay.Content = null;
                    var overlayHost = new Border { Child = overlayRoot, Width = 520, Height = 680, Padding = new Thickness(16), DataContext = overlay.DataContext };
                    overlayHost.Background = new SolidColorBrush(light ? Color.FromRgb(0xC8, 0xCF, 0xDA) : Color.FromRgb(0x25, 0x2B, 0x38));
                    var overlayFile = Path.Combine(outDir!, "90-overlay.png");
                    Render(overlayHost, overlayFile);
                    written.Add(overlayFile);
                    overlay.Close();

                    // Live Coding: page and overlay with a talk track + code suggestion.
                    var state = sp.GetRequiredService<LiveSessionState>();
                    var coding = vm.Pages.OfType<LiveCodingViewModel>().Single();
                    state.IsCodingSession = true;
                    state.CodingPagesText = "2 pages captured · Sent 2 pages.";
                    var cq = new DetectedQuestion("code-1", "Solve the task on screen", QuestionCategory.Technical, DetectedLanguage.English, false, TimeSpan.Zero);
                    state.Apply(new AnswerStartedEvent("code-1", cq, "Claude", "claude-opus-5-5", AnswerLanguageMode.EnglishOnly, "Live coding · 2 pages") { IsCoding = true });
                    var say = new[]
                    {
                        "[Clarify] So the task is to find two entries that add up to the target and return their indices.",
                        "I'll assume exactly one answer exists and an element can't be used twice.",
                        "[Idea] Checking every pair works, but it's O(n squared).",
                        "[Approach] I'll keep a dictionary from value to index and look up the complement as I go.",
                        "[Complexity] One pass, so O(n) time and O(n) extra space.",
                        "[Tests] I'd test duplicates, negative numbers and an input with no answer.",
                    };
                    for (var i = 0; i < say.Length; i++)
                        state.Apply(new AnswerLineEvent("code-1", AnswerPartKind.Answer, AnswerLang.English, i + 1, say[i], true, null));
                    state.Apply(new CodeUpdatedEvent("code-1", "csharp", """
                        // Returns the indices of the two values that add up to target, or null.
                        public static (int, int)? TwoSum(int[] values, int target)
                        {
                            var seen = new Dictionary<int, int>();
                            for (var i = 0; i < values.Length; i++)
                            {
                                if (seen.TryGetValue(target - values[i], out var j)) return (j, i);
                                seen[values[i]] = i;
                            }
                            return null;
                        }
                        """, true));
                    state.Apply(new AnswerLineEvent("code-1", AnswerPartKind.Concept, AnswerLang.English, 1, "Dictionary lookups are O(1) on average.", true, null));
                    state.Apply(new AnswerFinishedEvent("code-1", AnswerOutcome.Completed, new LatencyMetrics(820, 1100, 5400, 0), null));
                    vm.CurrentPage = coding;
                    await coding.OnNavigatedToAsync();
                    var codingFile = Path.Combine(outDir!, "92-live-coding.png");
                    Render(host, codingFile);
                    written.Add(codingFile);

                    var codingOverlay = new OverlayWindow(new OverlayViewModel(settings, state, sp.GetRequiredService<OverlayService>()), settings);
                    codingOverlay.Show();
                    codingOverlay.UpdateLayout();
                    var codingRoot = (FrameworkElement)codingOverlay.Content;
                    codingOverlay.Content = null;
                    var codingHost = new Border { Child = codingRoot, Width = 520, Height = 760, Padding = new Thickness(16), DataContext = codingOverlay.DataContext };
                    codingHost.Background = new SolidColorBrush(light ? Color.FromRgb(0xC8, 0xCF, 0xDA) : Color.FromRgb(0x25, 0x2B, 0x38));
                    var codingOverlayFile = Path.Combine(outDir!, "93-overlay-live-coding.png");
                    Render(codingHost, codingOverlayFile);
                    written.Add(codingOverlayFile);
                    codingOverlay.Close();

                    await sp.DisposeAsync();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    dispatcher.InvokeShutdown();
                }
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(110));
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(dataDir, true); } catch (IOException) { }

        foreach (var f in written) output.WriteLine(f);
        Assert.True(failure is null, failure?.ToString());
    }

    /// <summary>Packs, one demo candidate profile (approved + unverified facts, a verified project) and a demo job.</summary>
    private static async Task SeedKnowledgeAsync(IServiceProvider sp)
    {
        await sp.GetRequiredService<KnowledgeService>().InitializeAsync(default);
        var profiles = sp.GetRequiredService<ProfileService>();
        var now = DateTimeOffset.UtcNow;
        const string pid = "demo-profile";
        await profiles.Profiles.UpsertAsync(new InterviewAssistant.Core.Profiles.CandidateProfileRecord
        {
            Id = pid, Name = "Demo — Unity gameplay", ProfessionalTitle = "Gameplay Programmer", YearsOfExperience = 6,
            Summary = "Gameplay programmer focused on multiplayer games.", CreatedUtc = now, UpdatedUtc = now,
        });
        var resume = InterviewAssistant.Knowledge.Parsing.MarkdownParser.Parse("""
            # Demo Candidate
            ## Experience
            Senior Gameplay Programmer, Example Studio   2021 – Present
            - Built client-side prediction for a co-op shooter using Mirror
            ## Skills
            C#, Unity, Godot, Git, Profiler, gameplay systems
            ## Languages
            English (fluent), Mandarin (native)
            """.Replace("\r\n", "\n"), "cv");
        var facts = InterviewAssistant.Core.Profiles.ResumeExtractor.Extract(resume, pid, "demo-doc", now)
            .Select((f, i) => i % 3 == 2 ? f : f with { Status = InterviewAssistant.Core.Profiles.VerificationStatus.Approved }).ToList();
        await profiles.Profiles.UpsertFactsAsync(facts);
        await profiles.Profiles.UpsertProjectAsync(new InterviewAssistant.Core.Profiles.ProjectRecord
        {
            Id = "demo-project", ProfileId = pid, Name = "Co-op arena shooter", Engine = "Unity", NetworkingFramework = "Mirror", Genre = "Shooter",
            Responsibilities = "Implemented prediction and reconciliation for player movement.", Status = InterviewAssistant.Core.Profiles.VerificationStatus.Approved,
        });
        await profiles.SetActiveAsync(pid);
        var jobs = sp.GetRequiredService<InterviewAssistant.Storage.SqliteJobProfileRepository>();
        const string jd = """
            Requirements:
            - 5+ years of professional Unity development
            - Strong C# and knowledge of memory allocation and garbage collection
            - Experience with client-side prediction and lag compensation
            Nice to have:
            - Photon Fusion or FishNet
            - Mentoring junior engineers
            """;
        await jobs.UpsertAsync(new InterviewAssistant.Core.Profiles.JobProfile
        {
            Id = "demo-job", CompanyName = "Example Games", PositionTitle = "Senior Multiplayer Engineer", Seniority = "Senior", Engine = "Unity",
            NetworkingTechnology = "Mirror", JobDescription = jd.Replace("\r\n", "\n"), CandidateProfileId = pid,
        });
        await jobs.ReplaceRequirementsAsync("demo-job", InterviewAssistant.Core.Profiles.JobRequirementExtractor.Extract(jd.Replace("\r\n", "\n"), "demo-job"));
        await sp.GetRequiredService<ISettingsService>().UpdateAsync(s => s with { ActiveJobProfileId = "demo-job" });
    }

    private static string Sanitize(string s) => string.Concat(s.Where(char.IsLetterOrDigit));

    private static void Render(FrameworkElement element, string file)
    {
        element.Measure(new Size(element.Width, element.Height));
        element.Arrange(new Rect(0, 0, element.Width, element.Height));
        element.UpdateLayout();
        var bmp = new RenderTargetBitmap((int)element.Width, (int)element.Height, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(file);
        encoder.Save(fs);
    }

    private static async Task SeedHistoryAsync(ISessionRepository repo)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var (name, hours) in new[] { ("Unity gameplay — Studio A", 3), ("Godot multiplayer practice", 26), ("C# fundamentals drill", 50) })
        {
            var id = Guid.NewGuid().ToString("N");
            await repo.CreateSessionAsync(new SessionRecord(id, name, SessionKind.Practice, now.AddHours(-hours), now.AddHours(-hours).AddMinutes(42), "Claude", "claude-opus-5-5", "{}", ""));
            await repo.AddSegmentAsync(new StoredTranscriptSegment(0, id, AudioChannel.Interviewer, "How would you implement client-side prediction?", TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(15), DetectedLanguage.English, 0.95, "u1"));
            var row = new StoredSuggestion(0, id, "q1", "How would you implement client-side prediction?", QuestionCategory.MultiplayerNetworking,
                "I'd predict locally and reconcile with the server state.", "我会在本地预测，再和服务器状态校正。", "wǒ huì zài běn dì yù cè, zài hé fú wù qì zhuàng tài jiào zhèng.",
                "Claude", "claude-opus-5-5", now.AddHours(-hours), new LatencyMetrics(null, null, null, null));
            var sid = await repo.BeginSuggestionAsync(row);
            await repo.FinishSuggestionAsync(sid, row with { Status = SuggestionStatus.Completed });
            await repo.SaveSuggestionSourcesAsync(sid,
            [
                new InterviewAssistant.Core.Knowledge.KnowledgeSource("K1", 1, "d", "Multiplayer networking concepts", "Multiplayer Networking", "Client-side prediction", "lines 22–24", 0.92,
                    InterviewAssistant.Core.Knowledge.TrustLevel.AuthoritativeDocumentation, "Engine-neutral", null, "", []),
                new InterviewAssistant.Core.Knowledge.KnowledgeSource("K2", 2, "d", "Multiplayer networking concepts", "Multiplayer Networking", "Server reconciliation", "lines 26–28", 0.85,
                    InterviewAssistant.Core.Knowledge.TrustLevel.AuthoritativeDocumentation, "Engine-neutral", null, "", []),
            ]);
        }
    }

    private static void SeedLiveSession(IServiceProvider sp)
    {
        var state = sp.GetRequiredService<LiveSessionState>();
        var pinyin = sp.GetRequiredService<IPinyinService>();
        TranscriptUpdate T(string id, AudioChannel ch, string text, double s, bool final = true) =>
            new(id, ch, text, final, TimeSpan.FromSeconds(s), TimeSpan.FromSeconds(s + 3), InterviewAssistant.Core.Conversation.ScriptDetector.Detect(text), 0.95, "demo");

        state.Apply(new SessionStartedEvent("demo", "Unity gameplay — Studio A", DateTimeOffset.UtcNow, true, false));
        state.Apply(new TranscriptEvent(T("1", AudioChannel.Interviewer, "Thanks for joining. Let's start with multiplayer.", 3)));
        state.Apply(new TranscriptEvent(T("2", AudioChannel.Interviewer, "How would you implement client-side prediction and server reconciliation for player movement?", 9)));
        state.Apply(new TranscriptEvent(T("3", AudioChannel.Candidate, "Sure, let me think about that for a second.", 17)));
        state.Apply(new TranscriptEvent(T("4", AudioChannel.Interviewer, "在 Godot 里面，signal 是怎么用的？", 41)));
        state.Apply(new TranscriptEvent(T("5", AudioChannel.Candidate, "好的，我来讲一下", 48, final: false)));
        state.Elapsed = "12:47";

        var q = new DetectedQuestion("q2", "How would you implement client-side prediction and server reconciliation for player movement?",
            QuestionCategory.MultiplayerNetworking, DetectedLanguage.English, false, TimeSpan.FromSeconds(12));
        state.Apply(new QuestionDetectedEvent(q));
        state.Apply(new AnswerStartedEvent("a1", q, "Claude", "claude-opus-5-5", AnswerLanguageMode.Both));
        (string Zh, string En)[] lines =
        [
            ("我会用客户端预测加上服务器和解。", "I'd use client-side prediction with server reconciliation."),
            ("客户端立刻应用输入，同时保存还没被确认的输入。", "The client applies input immediately and buffers unacknowledged inputs."),
            ("收到服务器快照以后，先回到那个状态，再重放这些输入。", "On each server snapshot it rewinds to that state and replays pending inputs."),
        ];
        for (var i = 0; i < lines.Length; i++)
        {
            state.Apply(new AnswerLineEvent("a1", AnswerPartKind.Answer, AnswerLang.Mandarin, i + 1, lines[i].Zh, true, pinyin.Convert(lines[i].Zh)));
            state.Apply(new AnswerLineEvent("a1", AnswerPartKind.Answer, AnswerLang.English, i + 1, lines[i].En, true, null));
        }
        state.Apply(new AnswerLineEvent("a1", AnswerPartKind.Concept, AnswerLang.English, 1, "Server reconciliation: rewind to the authoritative state, replay pending inputs.", true, null));
        state.Apply(new AnswerLineEvent("a1", AnswerPartKind.FollowUp, AnswerLang.English, 1, "I can also explain how I'd smooth small corrections with interpolation.", true, null));
        state.Apply(new AnswerFinishedEvent("a1", AnswerOutcome.Completed, new LatencyMetrics(612, 1180, 2940, 3.1), null, new LlmUsage(1840, 312, 0.0136m)));
    }
}



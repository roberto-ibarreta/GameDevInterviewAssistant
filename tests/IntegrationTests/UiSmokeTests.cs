using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using InterviewAssistant.App;
using InterviewAssistant.App.Services;
using InterviewAssistant.App.State;
using InterviewAssistant.App.ViewModels;
using InterviewAssistant.App.Views;
using InterviewAssistant.Core;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Core.Mock;
using InterviewAssistant.Core.Answers;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests;

/// <summary>
/// Boots the real WPF resources and DI container and renders every page, the main window and the
/// overlay. Catches XAML parse errors (e.g. invalid icon names in markup extensions), missing
/// templates and binding-driven exceptions that compile-time checks cannot see.
/// WPF allows one Application per process, so everything runs in one STA test.
/// </summary>
public class UiSmokeTests
{
    [Fact]
    public void All_pages_main_window_and_overlay_render()
    {
        var dir = Path.Combine(Path.GetTempPath(), "gdia-ui-" + Guid.NewGuid().ToString("N"));
        Exception? failure = null;
        var rendered = new List<string>();

        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                app.InitializeComponent();

                var paths = new AppPaths(dir);
                paths.EnsureCreated();
                var services = new ServiceCollection();
                services.AddLogging();
                App.ConfigureServices(services, paths);
                var sp = services.BuildServiceProvider();
                sp.GetRequiredService<ISessionRepository>().InitializeAsync().GetAwaiter().GetResult();

                var main = sp.GetRequiredService<MainWindow>();
                var mainVm = sp.GetRequiredService<MainViewModel>();
                Assert.Equal(18, mainVm.Pages.Count);

                // Render each page through the DataTemplate resolution path used by the shell.
                foreach (var page in mainVm.Pages)
                {
                    var host = new ContentControl { Content = page };
                    host.Measure(new Size(1200, 800));
                    host.Arrange(new Rect(0, 0, 1200, 800));
                    host.UpdateLayout();
                    var view = Assert.IsAssignableFrom<UserControl>(VisualChildOfType<UserControl>(host));
                    rendered.Add($"{page.Title} -> {view.GetType().Name}");
                }

                // Dialog windows: Export (with a bilingual preview) and the first-launch setup wizard.
                var exportData = new InterviewAssistant.Core.Export.SessionExportData
                {
                    Session = new SessionRecord("x", "Smoke export", SessionKind.Live, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(1), "Mock", "m", "{}", ""),
                    Metadata = new SessionMetadata { SessionId = "x" },
                    Transcript = [new TranscriptLine { SourceSegmentId = 1, Channel = AudioChannel.Interviewer, Text = "什么是客户端预测？", OriginalText = "什么是客户端预测？", End = TimeSpan.FromSeconds(2) }],
                };
                var exportVm = new ExportDialogViewModel(new ExportSource("Smoke export", DateTimeOffset.UtcNow, (b, o) => b.Build(exportData, o, DateTimeOffset.UtcNow), false),
                    sp.GetRequiredService<InterviewAssistant.Export.ExportService>(), sp.GetRequiredService<IPinyinService>(), new DialogService(), sp.GetRequiredService<ISettingsService>().Current);
                Assert.Contains("kè hù duān", exportVm.Preview);
                foreach (var window in new Window[]
                {
                    new InterviewAssistant.App.Views.Dialogs.ExportDialog { DataContext = exportVm },
                    new InterviewAssistant.App.Views.Dialogs.OnboardingWindow { DataContext = new OnboardingViewModel(sp.GetRequiredService<ISettingsService>(), sp.GetRequiredService<InterviewAssistant.Core.Providers.GenerationRunner>()) },
                })
                {
                    var content = (FrameworkElement)window.Content!;
                    window.Content = null;
                    var holder = new Border { Child = content, Width = 1000, Height = 680, DataContext = window.DataContext };
                    holder.Measure(new Size(1000, 680));
                    holder.Arrange(new Rect(0, 0, 1000, 680));
                    holder.UpdateLayout();
                    window.Close();
                }

                // Mock interview: the interview, report and history views with a populated turn and report.
                var mockVm = sp.GetRequiredService<MockInterviewViewModel>();
                var turn = new MockTurn
                {
                    SessionId = "s", Sequence = 2, Answer = "Predict locally and reconcile.",
                    Question = new MockQuestion { Category = "Multiplayer networking", English = "How does reconciliation work?", Mandarin = "服务器校正是怎么工作的？", Pinyin = "fú wù qì jiào zhèng" },
                    Evaluation = new TurnEvaluation { Overall = 6.5, Scores = [new("Depth", 6.5, "mentioned replay")], Strengths = ["clear"], MissingConcepts = ["input buffer"], CoachingNote = "很好", CoachingNotePinyin = "hěn hǎo" },
                };
                var mockConfig = new MockInterviewConfig { InterviewLanguage = InterviewLanguage.Mixed, CoachingLanguage = CoachingLanguage.Both };
                mockVm.Turns.Add(new TurnViewModel(turn, mockConfig));
                mockVm.Current = new TurnViewModel(turn, mockConfig);
                mockVm.Report = new MockInterviewReport
                {
                    Summary = "Solid.", OverallScore = 6.5, DimensionAverages = [new("Depth", 6.5, "1 answer(s)")], CategoryScores = [new("Multiplayer networking", 6.5, 1)],
                    Strengths = ["Depth"], Weaknesses = ["Examples"], StudyRecommendations = ["Practice"], Vocabulary = [new("tick rate", "逻辑帧率", "luó jí zhēn lǜ")],
                };
                foreach (var view in new[] { "Interview", "Report", "History", "Setup" })
                {
                    mockVm.View = view;
                    var host = new ContentControl { Content = mockVm };
                    host.Measure(new Size(1200, 800));
                    host.Arrange(new Rect(0, 0, 1200, 800));
                    host.UpdateLayout();
                    rendered.Add($"Mock interview ({view})");
                }

                // Populate live state with a bilingual answer and render the overlay in both layouts.
                var state = sp.GetRequiredService<LiveSessionState>();
                var pinyin = sp.GetRequiredService<IPinyinService>();
                var q = new DetectedQuestion("q1", "How do Godot signals work?", QuestionCategory.Technical, DetectedLanguage.English, false, TimeSpan.Zero);
                state.Apply(new SessionStartedEvent("s", "Smoke", DateTimeOffset.UtcNow, true, false));
                // Knowledge sources arrive before the answer starts and are attached to it (source panel).
                state.Apply(new AnswerSourcesEvent("a1", new KnowledgeContext([],
                    [new KnowledgeSource("K1", 1, "d", "Godot signals", "Godot", "Signals in C#", "lines 1–9", 0.8, TrustLevel.AuthoritativeDocumentation, "4.3", null, "Signals are…", [])],
                    new RetrievalTimings(0, 1, 0, 0, 0, 0, 2), 40, null, [])));
                state.Apply(new AnswerStartedEvent("a1", q, "Mock", "mock", AnswerLanguageMode.Both));
                Assert.Single(state.CurrentAnswer!.Sources);
                state.Apply(new AnswerLineEvent("a1", AnswerPartKind.Answer, AnswerLang.Mandarin, 1, "这行代码会重新同步。", true, pinyin.Convert("这行代码会重新同步。")));
                state.Apply(new AnswerLineEvent("a1", AnswerPartKind.Answer, AnswerLang.English, 1, "This line resyncs.", true, null));

                // Re-render the session page with the answer (including the sources expander).
                var sessionHost = new ContentControl { Content = sp.GetRequiredService<InterviewSessionViewModel>() };
                sessionHost.Measure(new Size(1200, 800));
                sessionHost.Arrange(new Rect(0, 0, 1200, 800));
                sessionHost.UpdateLayout();

                var settings = sp.GetRequiredService<ISettingsService>();
                var overlayVm = new OverlayViewModel(settings, state, sp.GetRequiredService<OverlayService>());
                var overlay = new OverlayWindow(overlayVm, settings);
                overlay.Measure(new Size(520, 640));
                overlay.Arrange(new Rect(0, 0, 520, 640));
                overlay.UpdateLayout();


                // Runtime display switching re-renders Pinyin without regeneration.
                var display = sp.GetRequiredService<DisplayState>();
                var pair = state.CurrentAnswer!.Sentences.Single(s => s.Index == 1);
                // 行代码 is in the override dictionary, so 行 is confidently háng here.
                Assert.Equal("zhè háng dài mǎ huì chóng xīn tóng bù.", pair.PinyinText);
                Assert.Null(pair.PinyinToolTip);
                display.PinyinFormat = PinyinFormat.ToneNumbers;
                Assert.Equal("zhe4 hang2 dai4 ma3 hui4 chong2 xin1 tong2 bu4.", pair.PinyinText);
                display.PinyinFormat = PinyinFormat.NoTones;
                Assert.Equal("zhe hang dai ma hui chong xin tong bu.", pair.PinyinText);

                // A genuinely ambiguous reading is marked and explained in the tooltip.
                state.Apply(new AnswerLineEvent("a1", AnswerPartKind.Answer, AnswerLang.Mandarin, 2, "这行", true, pinyin.Convert("这行")));
                var ambiguous = state.CurrentAnswer!.Sentences.Single(s => s.Index == 2);
                Assert.Contains("(?)", ambiguous.PinyinText);
                Assert.Contains("háng", ambiguous.PinyinToolTip);
                Assert.Contains("xíng", ambiguous.PinyinToolTip);
                Assert.True(pair.ShowEnglishBottom);
                display.MandarinFirst = false;
                Assert.True(pair.ShowEnglishTop);
                Assert.False(pair.ShowEnglishBottom);
                display.ShowMandarin = false;
                Assert.False(pair.ShowMandarinBlock);
                Assert.False(pair.ShowPinyinLine);

                // Live Coding: a talk track + code answer on the Live Coding page and the overlay.
                state.IsCodingSession = true;
                state.CodingPagesText = "2 pages captured · Sent 2 pages.";
                var codingQ = new DetectedQuestion("code-1", "Solve the task on screen", QuestionCategory.Technical, DetectedLanguage.English, false, TimeSpan.Zero);
                state.Apply(new AnswerStartedEvent("code-1", codingQ, "Mock", "mock", AnswerLanguageMode.Both, "Live coding · 2 pages") { IsCoding = true });
                state.Apply(new AnswerLineEvent("code-1", AnswerPartKind.Answer, AnswerLang.English, 1, "[Clarify] We need two numbers that add up to the target.", true, null));
                state.Apply(new CodeUpdatedEvent("code-1", "csharp", "int x = 0;\nreturn x;\n", true));
                Assert.True(state.CurrentAnswer!.IsCoding);
                Assert.Equal(("int x = 0;\nreturn x;", "CODE · C#"), (state.CurrentAnswer.Code, state.CurrentAnswer.CodeHeader));
                Assert.False(state.CurrentAnswer.CanRegenerate);
                Assert.True(sp.GetRequiredService<LiveCodingViewModel>().AutoUpdateOnQuestions);   // default on
                var codingHost = new ContentControl { Content = sp.GetRequiredService<LiveCodingViewModel>() };
                codingHost.Measure(new Size(1200, 800));
                codingHost.Arrange(new Rect(0, 0, 1200, 800));
                codingHost.UpdateLayout();
                overlay.UpdateLayout();
                rendered.Add("Live coding answer");

                // Privacy mode flag drives what the overlay renders.
                state.PrivacyMode = true;
                overlay.UpdateLayout();

                overlay.Close();
                main.Close();
                sp.DisposeAsync().AsTask().GetAwaiter().GetResult();
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(60));

        SqliteConnection.ClearAllPools();
        try { Directory.Delete(dir, true); } catch (IOException) { }

        Assert.True(failure is null, failure?.ToString());
        Assert.Equal(18 + 4 + 1, rendered.Count); // every page + four mock-interview views + the Live Coding answer
    }

    private static T? VisualChildOfType<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (VisualChildOfType<T>(child) is { } nested) return nested;
        }
        return null;
    }
}

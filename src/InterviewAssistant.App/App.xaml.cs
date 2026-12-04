using System.IO;
using System.Windows;
using System.Windows.Threading;
using InterviewAssistant.AI;
using InterviewAssistant.App.Services;
using InterviewAssistant.App.State;
using InterviewAssistant.App.ViewModels;
using InterviewAssistant.App.Views;
using InterviewAssistant.Audio;
using InterviewAssistant.Core;
using InterviewAssistant.Core.Abstractions;
using InterviewAssistant.Core.Audio;
using InterviewAssistant.Core.Knowledge;
using InterviewAssistant.Core.Mock;
using InterviewAssistant.Core.Profiles;
using InterviewAssistant.Core.Prompting;
using InterviewAssistant.Core.Providers;
using InterviewAssistant.Core.Sessions;
using InterviewAssistant.Core.Settings;
using InterviewAssistant.Language;
using InterviewAssistant.Storage;
using InterviewAssistant.Transcription;
using InterviewAssistant.Transcription.OpenAi;
using InterviewAssistant.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;

namespace InterviewAssistant.App;

public partial class App : Application
{
    private IHost? _host;

    public static IServiceProvider Services => ((App)Current)._host!.Services;

    /// <summary>
    /// Set by UI tests that construct <see cref="App"/> only for its resources and then pump the
    /// dispatcher: the Application constructor queues <see cref="OnStartup"/>, which would otherwise
    /// boot the real application against the user's data folder.
    /// </summary>
    internal static bool SuppressStartupForTests { get; set; }

    private static Mutex? _singleInstance;
    /// <summary>Set by a second launch to bring this instance's window back (it may be hidden in the tray).</summary>
    private static EventWaitHandle? _activateRequest;
    private static RegisteredWaitHandle? _activateWait;
    private const string ActivateEventName = @"Local\GameDevInterviewAssistant.Activate";

    /// <summary>Exits the app on purpose (e.g. restart after a restore): closing the main window then really closes it.</summary>
    internal static void ExitApplication()
    {
        if (Current is App { _host: not null }) Services.GetRequiredService<TrayService>().MarkQuitting();
        Current.Shutdown();
    }
    internal static readonly Serilog.Core.LoggingLevelSwitch LogLevel = new(Serilog.Events.LogEventLevel.Information);

    protected override async void OnStartup(StartupEventArgs e)
    {
        if (SuppressStartupForTests) return;
        var startup = System.Diagnostics.Stopwatch.StartNew();
        base.OnStartup(e);
        // "--smoke-test <result file>": start against a throw-away data folder, verify the published app can
        // build its services, open the database and create the main window, then exit (release checks).
        var smokeIndex = Array.IndexOf(e.Args, "--smoke-test");
        var smokeResult = smokeIndex >= 0 && smokeIndex + 1 < e.Args.Length ? e.Args[smokeIndex + 1] : null;
        var paths = smokeIndex >= 0 ? new AppPaths(Path.Combine(Path.GetTempPath(), "gdia-smoke-" + Guid.NewGuid().ToString("N"))) : AppPaths.Resolve(AppContext.BaseDirectory);
        paths.EnsureCreated();

        if (smokeIndex < 0)
        {
            // One instance per Windows user: a second copy would share the database and could mark the running
            // session as interrupted during crash recovery.
            _singleInstance = new Mutex(true, @"Local\GameDevInterviewAssistant.SingleInstance", out var created);
            _activateRequest = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);
            if (!created)
            {
                // The running copy may be hidden in the tray: ask it to show its window instead of saying "already running".
                NativeMethods.AllowAnyProcessToSetForeground();
                _activateRequest.Set();
                Shutdown(0);
                return;
            }
        }

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.ControlledBy(LogLevel)
            .Enrich.FromLogContext()
            .WriteTo.File(Path.Combine(paths.LogsDirectory, "app-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };

        try
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Logging.ClearProviders();
            builder.Services.AddSerilog();
            ConfigureServices(builder.Services, paths);
            _host = builder.Build();
            await _host.StartAsync();
            StartupMetrics.Phase("host", startup.Elapsed);

            var settings = Services.GetRequiredService<ISettingsService>();
            LogMaintenance.Apply(settings.Current.Diagnostics, paths.LogsDirectory);
            settings.Changed += (_, a) => LogMaintenance.Apply(a.Current.Diagnostics, null);
            Log.Information("Starting version {Version} on {Os}, .NET {Runtime}", AppInfo.Version, Environment.OSVersion.VersionString, Environment.Version);

            var repository = (SqliteSessionRepository)Services.GetRequiredService<ISessionRepository>();
            await repository.InitializeAsync();
            if (repository.PreMigrationBackupPath is { } backup)
                Log.Information("Database upgraded to schema {Version}; pre-migration copy at {Path}", SqliteSessionRepository.SchemaVersion, backup);
            StartupMetrics.Phase("database", startup.Elapsed);
            await Services.GetRequiredService<RetentionService>().ApplyAsync();
            await Services.GetRequiredService<ProfileService>().InitializeAsync(CancellationToken.None);
            // Pack installation / embedding setup runs in the background; retrieval works as soon as it finishes.
            _ = Services.GetRequiredService<KnowledgeService>().InitializeAsync(CancellationToken.None);
            StartupMetrics.Phase("retention+profiles", startup.Elapsed);

            Services.GetRequiredService<MainViewModel>();
            StartupMetrics.Phase("view models", startup.Elapsed);
            var main = Services.GetRequiredService<MainWindow>();
            MainWindow = main;
            StartupMetrics.Phase("main window created", startup.Elapsed);
            main.Show();
            StartupMetrics.Phase("main window shown", startup.Elapsed);
            StartupMetrics.Record(startup.Elapsed);
            Log.Information("Application started in {Ms:F0} ms (process start to window shown: {ProcessMs:F0} ms; {Phases})", startup.Elapsed.TotalMilliseconds, StartupMetrics.SinceProcessStartMs, StartupMetrics.PhaseSummary);

            if (smokeResult is not null)
            {
                await File.WriteAllTextAsync(smokeResult, $"OK {AppInfo.Version} startup {startup.Elapsed.TotalMilliseconds:F0} ms process {StartupMetrics.SinceProcessStartMs:F0} ms schema {SqliteSessionRepository.SchemaVersion} memory {StartupMetrics.MemorySummary()} phases {StartupMetrics.PhaseSummary}");
                Shutdown(0);
                return;
            }

            // Closing the main window hides it to the tray; Quit in the tray menu exits.
            var tray = Services.GetRequiredService<TrayService>();
            tray.Attach(main);
            SessionEnding += (_, _) => tray.MarkQuitting();   // Windows sign-out / shutdown must not be blocked by hide-to-tray
            if (_activateRequest is { } activate)
                _activateWait = ThreadPool.RegisterWaitForSingleObject(activate,
                    (_, _) => Dispatcher.BeginInvoke(new Action(tray.ShowMainWindow)), null, Timeout.Infinite, executeOnlyOnce: false);
            if (repository.InterruptedSessions > 0)
                MessageBox.Show(main, $"{repository.InterruptedSessions} session(s) were interrupted because the app closed unexpectedly. Saved transcript lines and completed suggestions were kept; recording was not resumed.\n\nReview or delete them in Session History.",
                    "Interrupted session", MessageBoxButton.OK, MessageBoxImage.Information);
            if (!settings.Current.Onboarding.Completed) Services.GetRequiredService<OnboardingService>().Show();
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Startup failed");
            if (smokeResult is not null)
            {
                try { File.WriteAllText(smokeResult, "FAILED " + ex.GetType().Name + ": " + ex.Message); } catch (IOException) { }
            }
            else
            {
                MessageBox.Show($"GameDev Interview Assistant could not start:\n\n{ex.Message}\n\nYour data was not deleted. If a database upgrade failed, the copy made before the upgrade is in {paths.Root}.\nSee logs in {paths.LogsDirectory}",
                    "Startup error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            Shutdown(1);
        }
    }

    internal static void ConfigureServices(IServiceCollection services, AppPaths paths)
    {
        services.AddSingleton(paths);
        services.AddSingleton(TimeProvider.System);

        // Infrastructure
        // Slider drags are coalesced into one file write per 400 ms; pending writes are flushed at exit.
        services.AddSingleton<ISettingsService>(sp => new JsonSettingsService(paths.SettingsFile, sp.GetRequiredService<ILogger<JsonSettingsService>>(), TimeSpan.FromMilliseconds(400)));
        services.AddSingleton<ISecretStore>(_ => new DpapiSecretStore(paths.SecretsDirectory));
        services.AddSingleton<ISessionRepository>(_ => new SqliteSessionRepository(paths.DatabaseFile));
        services.AddSingleton<PinyinService>();
        services.AddSingleton<IPinyinService>(sp => sp.GetRequiredService<PinyinService>());

        // Audio: real WASAPI capture plus the mock/idle source; the router picks per settings.
        services.AddSingleton<IAudioBufferPool>(AudioBufferPool.Shared);
        services.AddSingleton<WasapiDeviceService>();
        services.AddSingleton<IAudioDeviceService>(sp => sp.GetRequiredService<WasapiDeviceService>());
        services.AddSingleton<ICaptureDeviceFactory, WasapiCaptureDeviceFactory>();
        services.AddSingleton(sp => new CaptureAudioStreamSource(sp.GetRequiredService<ICaptureDeviceFactory>(), sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<IAudioBufferPool>(), sp.GetRequiredService<ILogger<CaptureAudioStreamSource>>()));
        services.AddSingleton<IdleAudioStreamSource>();
        services.AddSingleton<AudioStreamSourceRouter>();
        services.AddSingleton<IAudioStreamSource>(sp => sp.GetRequiredService<AudioStreamSourceRouter>());
        services.AddSingleton<IAudioDiagnostics>(sp => sp.GetRequiredService<AudioStreamSourceRouter>());
        // Transcription: independent of the AI answer provider. Keys come from the DPAPI secret store.
        services.AddSingleton<IRealtimeConnector, ClientWebSocketConnector>();
        services.AddSingleton<OpenAiConnectionTester>();
        services.AddSingleton<ITranscriptionProviderFactory>(sp => new TranscriptionProviderFactory(null, sp.GetRequiredService<ISecretStore>(),
            sp.GetRequiredService<IRealtimeConnector>(), null, sp.GetRequiredService<ILoggerFactory>()));
        // AI answer providers (keys from DPAPI at request time). Mock remains available offline.
        services.AddSingleton<ILlmProviderFactory>(sp => new LlmProviderFactory(null, sp.GetRequiredService<ISecretStore>()));
        services.AddSingleton<ProviderRouter>();
        services.AddSingleton<GenerationRunner>();
        services.AddSingleton<InterviewAssistant.Core.Evaluation.AnswerEvaluationRunner>();
        services.AddSingleton<IPromptProfileRepository>(_ => new SqlitePromptProfileRepository(paths.DatabaseFile));
        services.AddSingleton<PromptTester>();
        // Milestone 4: knowledge base, profiles, jobs, mock interviews, preparation.
        services.AddSingleton(_ => new SqliteKnowledgeRepository(paths.DatabaseFile));
        services.AddSingleton<IKnowledgeRepository>(sp => sp.GetRequiredService<SqliteKnowledgeRepository>());
        services.AddSingleton(sp => new SqliteCandidateProfileRepository(paths.DatabaseFile, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ICandidateProfileRepository>(sp => sp.GetRequiredService<SqliteCandidateProfileRepository>());
        services.AddSingleton(sp => new SqliteJobProfileRepository(paths.DatabaseFile, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IJobProfileRepository>(sp => sp.GetRequiredService<SqliteJobProfileRepository>());
        services.AddSingleton(_ => new SqliteMockInterviewRepository(paths.DatabaseFile));
        services.AddSingleton<IMockInterviewRepository>(sp => sp.GetRequiredService<SqliteMockInterviewRepository>());
        services.AddSingleton(sp => new SqlitePreparationReportRepository(paths.DatabaseFile, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<KnowledgeService>();
        services.AddSingleton<AppKnowledgeContextBuilder>();
        services.AddSingleton<IKnowledgeContextBuilder>(sp => sp.GetRequiredService<AppKnowledgeContextBuilder>());
        services.AddSingleton<ProfileService>();
        services.AddSingleton<IMockInterviewContext, AppMockInterviewContext>();
        services.AddSingleton<MockInterviewEngine>();
        services.AddSingleton<PreparationReportGenerator>();
        services.AddSingleton<VoiceAnswerRecorder>();
        services.AddSingleton<SpeechService>();
        // Milestone 5: session library (metadata, corrections, summaries) and exports.
        services.AddSingleton(_ => new SqliteSessionLibrary(paths.DatabaseFile));
        services.AddSingleton<ISessionLibrary>(sp => sp.GetRequiredService<SqliteSessionLibrary>());
        services.AddSingleton(_ => new InterviewAssistant.Export.ExportService());
        services.AddSingleton<IExportDialogService, ExportDialogService>();
        services.AddSingleton<OnboardingService>();
        services.AddSingleton<InterviewSessionCoordinator>();

        // App services and shared UI state
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<ThemeService>();
        services.AddSingleton<RetentionService>();
        services.AddSingleton<DisplayState>();
        services.AddSingleton<LiveSessionState>();
        services.AddSingleton<AudioMonitor>();
        services.AddSingleton<SessionRunner>();
        services.AddSingleton<OverlayService>();
        services.AddSingleton<HotkeyService>();
        services.AddSingleton<TrayService>();
        services.AddSingleton<InterviewAssistant.Core.Coding.IScreenCapture, ScreenCaptureService>();

        // Pages
        services.AddSingleton<DashboardViewModel>();
        services.AddSingleton<InterviewSessionViewModel>();
        services.AddSingleton<LiveCodingViewModel>();
        services.AddSingleton<MockInterviewViewModel>();
        services.AddSingleton<AiProvidersViewModel>();
        services.AddSingleton<AudioSettingsViewModel>();
        services.AddSingleton<TranscriptionSettingsViewModel>();
        services.AddSingleton<LanguageSettingsViewModel>();
        services.AddSingleton<PromptEditorViewModel>();
        services.AddSingleton<CandidateProfileViewModel>();
        services.AddSingleton<KnowledgeBaseViewModel>();
        services.AddSingleton<KnowledgeSettingsViewModel>();
        services.AddSingleton<JobProfilesViewModel>();
        services.AddSingleton<InterviewPreparationViewModel>();
        services.AddSingleton<SessionHistoryViewModel>();
        services.AddSingleton<OverlaySettingsViewModel>();
        services.AddSingleton<PrivacySettingsViewModel>();
        services.AddSingleton<DiagnosticsViewModel>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unhandled UI exception");
        MessageBox.Show($"An unexpected error occurred:\n\n{e.Exception.Message}\n\nDetails were written to the log.",
            "GameDev Interview Assistant", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Synchronous on purpose: the dispatcher is shutting down, so awaiting here could never resume.
        // The work runs on the thread pool (no captured context) and is bounded by a timeout.
        try
        {
            if (_host is { } host)
            {
                Services.GetRequiredService<HotkeyService>().Dispose();
                Services.GetRequiredService<TrayService>().Dispose();
                var coordinator = Services.GetRequiredService<InterviewSessionCoordinator>();
                var finished = Task.Run(async () =>
                {
                    await coordinator.StopAsync();
                    if (Services.GetRequiredService<ISettingsService>() is JsonSettingsService json) await json.FlushAsync();
                    await host.StopAsync(TimeSpan.FromSeconds(5));
                    // The container holds IAsyncDisposable-only services, so it must be disposed asynchronously.
                    if (host is IAsyncDisposable asyncHost) await asyncHost.DisposeAsync();
                    else host.Dispose();
                }).Wait(TimeSpan.FromSeconds(10));
                if (!finished) Log.Warning("Shutdown did not complete within 10 seconds");
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Error during shutdown");
        }
        finally
        {
            Log.Information("Application exited");
            Log.CloseAndFlush();
            _activateWait?.Unregister(null);
            _activateRequest?.Dispose();
            _singleInstance?.Dispose();
            base.OnExit(e);
        }
    }
}

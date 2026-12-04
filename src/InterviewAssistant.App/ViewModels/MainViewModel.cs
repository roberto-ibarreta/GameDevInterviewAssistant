using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using InterviewAssistant.App.State;
using InterviewAssistant.Core.Models;
using InterviewAssistant.Core.Settings;
using Wpf.Ui.Controls;

namespace InterviewAssistant.App.ViewModels;

public sealed record Option<T>(T Value, string Label);

public sealed record NavigateMessage(Type PageType);

public abstract partial class PageViewModel : ObservableObject
{
    public abstract string Title { get; }
    public abstract SymbolRegular Icon { get; }
    /// <summary>Small badge next to the nav item, e.g. "Planned".</summary>
    public virtual string? Group => null;
    /// <summary>Sidebar section: "Workspace", "Configure" or "System".</summary>
    public virtual string Section => "Configure";
    /// <summary>One-line description shown in the page header.</summary>
    public virtual string Subtitle => "";

    /// <summary>Called each time the page is shown. Runs on the UI thread.</summary>
    public virtual Task OnNavigatedToAsync() => Task.CompletedTask;
}

public sealed partial class MainViewModel : ObservableObject, IRecipient<NavigateMessage>
{
    private readonly ISettingsService _settings;

    [ObservableProperty] private PageViewModel _currentPage;
    [ObservableProperty] private string _aiStatus = "";
    [ObservableProperty] private string _transcriptionStatus = "";
    [ObservableProperty] private string _captureStatus = "";
    [ObservableProperty] private bool _aiIsMock;

    public MainViewModel(
        ISettingsService settings,
        LiveSessionState session,
        DashboardViewModel dashboard,
        InterviewSessionViewModel interview,
        LiveCodingViewModel coding,
        MockInterviewViewModel mock,
        InterviewPreparationViewModel preparation,
        SessionHistoryViewModel history,
        AiProvidersViewModel providers,
        AudioSettingsViewModel audio,
        TranscriptionSettingsViewModel transcription,
        LanguageSettingsViewModel language,
        PromptEditorViewModel prompt,
        CandidateProfileViewModel candidate,
        JobProfilesViewModel jobs,
        KnowledgeBaseViewModel knowledge,
        KnowledgeSettingsViewModel knowledgeSettings,
        OverlaySettingsViewModel overlay,
        PrivacySettingsViewModel privacy,
        DiagnosticsViewModel diagnostics)
    {
        _settings = settings;
        Session = session;
        Pages = [dashboard, interview, coding, mock, preparation, history, candidate, jobs, knowledge, providers, audio, transcription, language, prompt, knowledgeSettings, overlay, privacy, diagnostics];
        var view = new CollectionViewSource { Source = Pages }.View;
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(PageViewModel.Section)));
        NavigationView = view;
        _currentPage = dashboard;
        RefreshStatus(settings.Current);
        settings.Changed += (_, e) => System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => RefreshStatus(e.Current));
        WeakReferenceMessenger.Default.Register(this);
    }

    public LiveSessionState Session { get; }
    public ObservableCollection<PageViewModel> Pages { get; }
    /// <summary>Pages grouped by <see cref="PageViewModel.Section"/> for the sidebar.</summary>
    public ICollectionView NavigationView { get; }
    public string AppVersion => "v" + (typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "0.1.0");

    private void RefreshStatus(AppSettings s)
    {
        var p = s.ActiveProvider;
        AiIsMock = p is null || p.Kind == LlmProviderKind.Mock;
        AiStatus = p is null ? "No AI provider" : AiIsMock ? "Mock AI" : $"{p.Kind} · {p.Model}";
        TranscriptionStatus = s.Transcription.Provider switch
        {
            TranscriptionProviderKind.OpenAIStreaming => "OpenAI Realtime",
            TranscriptionProviderKind.WhisperLocal => "Whisper (pending)",
            _ => "Mock transcript",
        };
        CaptureStatus = s.Audio.CaptureMode == AudioCaptureMode.WindowsDevices ? "Windows audio" : "Mock audio";
    }

    partial void OnCurrentPageChanged(PageViewModel value) => _ = value.OnNavigatedToAsync();

    public void Receive(NavigateMessage message)
    {
        var page = Pages.FirstOrDefault(p => p.GetType() == message.PageType);
        if (page is not null) CurrentPage = page;
    }
}

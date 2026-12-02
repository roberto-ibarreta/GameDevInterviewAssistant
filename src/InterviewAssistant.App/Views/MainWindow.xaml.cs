using InterviewAssistant.App.Services;
using InterviewAssistant.App.ViewModels;
using Wpf.Ui.Controls;

namespace InterviewAssistant.App.Views;

public partial class MainWindow : FluentWindow
{
    public MainWindow(MainViewModel viewModel, ThemeService theme, HotkeyService hotkeys, OverlayService overlay)
    {
        InitializeComponent();
        DataContext = viewModel;
        theme.Initialize(this);
        SourceInitialized += (_, _) => hotkeys.Attach(this);
        Closing += (_, _) => overlay.Close();
        _ = viewModel.CurrentPage.OnNavigatedToAsync();
    }
}

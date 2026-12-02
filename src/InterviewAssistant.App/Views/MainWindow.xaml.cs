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
        // Closed, not Closing: closing the window normally only hides it to the tray (TrayService), and the overlay
        // must stay up while a session runs in the background.
        Closed += (_, _) => overlay.Close();
        _ = viewModel.CurrentPage.OnNavigatedToAsync();
    }
}

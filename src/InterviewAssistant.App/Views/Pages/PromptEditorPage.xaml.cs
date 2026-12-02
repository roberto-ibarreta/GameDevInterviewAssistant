using InterviewAssistant.App.ViewModels;

namespace InterviewAssistant.App.Views.Pages;

public partial class PromptEditorPage : System.Windows.Controls.UserControl
{
    private PromptEditorViewModel? _vm;

    public PromptEditorPage()
    {
        InitializeComponent();
        // View plumbing only: the view model asks for text to be inserted at the editor caret.
        DataContextChanged += (_, e) =>
        {
            if (_vm is not null) _vm.InsertRequested -= Insert;
            _vm = e.NewValue as PromptEditorViewModel;
            if (_vm is not null) _vm.InsertRequested += Insert;
        };
        Unloaded += (_, _) =>
        {
            if (_vm is not null) _vm.InsertRequested -= Insert;
            _vm = null;
        };
        Loaded += (_, _) =>
        {
            if (_vm is null && DataContext is PromptEditorViewModel vm)
            {
                _vm = vm;
                _vm.InsertRequested += Insert;
            }
        };
    }

    private void Insert(string text)
    {
        var offset = Math.Clamp(Editor.CaretOffset, 0, Editor.Document.TextLength);
        Editor.Document.Insert(offset, text);
        Editor.CaretOffset = offset + text.Length;
        Editor.Focus();
    }
}

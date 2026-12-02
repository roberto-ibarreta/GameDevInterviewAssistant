using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Document;
using ICSharpCode.AvalonEdit.Rendering;
using InterviewAssistant.Core.Prompting;

namespace InterviewAssistant.App.Views.Behaviors;

/// <summary>
/// View plumbing for the prompt template editor: a two-way bindable <c>BoundText</c> (AvalonEdit's
/// Text is not a dependency property) and <c>{{variable}}</c> highlighting. No business logic.
/// </summary>
public static partial class TemplateEditorBehavior
{
    public static readonly DependencyProperty BoundTextProperty = DependencyProperty.RegisterAttached(
        "BoundText", typeof(string), typeof(TemplateEditorBehavior),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnBoundTextChanged));

    private static readonly DependencyProperty AttachedProperty = DependencyProperty.RegisterAttached(
        "Attached", typeof(bool), typeof(TemplateEditorBehavior));

    public static string GetBoundText(DependencyObject d) => (string)d.GetValue(BoundTextProperty);
    public static void SetBoundText(DependencyObject d, string value) => d.SetValue(BoundTextProperty, value);

    private static void OnBoundTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextEditor editor) return;
        if (!(bool)editor.GetValue(AttachedProperty))
        {
            editor.SetValue(AttachedProperty, true);
            editor.TextArea.TextView.LineTransformers.Add(new VariableColorizer());
            editor.TextChanged += (_, _) =>
            {
                if (GetBoundText(editor) != editor.Text) SetBoundText(editor, editor.Text);
            };
        }
        var text = e.NewValue as string ?? "";
        if (editor.Text != text) editor.Document.Text = text;
    }

    [GeneratedRegex(@"\{\{\s*([^{}\s]*)\s*\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex VariableRegex();

    /// <summary>Known variables in the accent colour, unknown ones in the danger colour.</summary>
    private sealed class VariableColorizer : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            var text = CurrentContext.Document.GetText(line);
            foreach (Match m in VariableRegex().Matches(text))
            {
                var known = PromptVariables.All.Contains(m.Groups[1].Value);
                var brush = Application.Current?.TryFindResource(known ? "App.Accent" : "App.Danger") as Brush;
                if (brush is null) continue;
                ChangeLinePart(line.Offset + m.Index, line.Offset + m.Index + m.Length, element =>
                {
                    element.TextRunProperties.SetForegroundBrush(brush);
                    element.TextRunProperties.SetTypeface(new Typeface(element.TextRunProperties.Typeface.FontFamily,
                        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal));
                });
            }
        }
    }
}

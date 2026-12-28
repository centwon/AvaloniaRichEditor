using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

/// <summary>The zoom, paper and orientation boxes had a width of their own, whatever the language or font: English lost
/// the end of "Portrait" and "Continuous" (2026-12-28).</summary>
public class ToolbarBoxWidthRenderTests
{
    [AvaloniaTheory]
    [InlineData("en", null)]
    [InlineData("ko", null)]
    [InlineData("es", null)]
    [InlineData("en", "Courier New, Menlo, DejaVu Sans Mono, monospace")] // the host's own font
    public void ThePageBoxes_ShowEachEntryWhole_AndKeepTheirWidth(string language, string? font)
    {
        string before = RichEditorLocalization.Language;
        var theme = new Avalonia.Themes.Fluent.FluentTheme();
        Application.Current!.Styles.Add(theme);
        RichEditorLocalization.Language = language;
        var ed = new RichEditor
        {
            Document = new FlowDocument { Blocks = { new Paragraph { Inlines = { new Run { Text = "a" } } } } },
            ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A4,
        };
        var bar = new RichEditorToolbar { Target = ed, ToolbarLevel = ToolbarLevel.Maximum };
        var window = new Window { Width = 1600, Height = 400, Content = new StackPanel { Children = { bar, ed } } };
        if (font != null) window.FontFamily = new FontFamily(font);
        try
        {
            window.Show();
            window.UpdateLayout();
            foreach (var box in new[] { bar._zoomCombo!, bar._paperCombo!, bar._orientCombo! })
            {
                double width = box.Bounds.Width;
                foreach (var entry in box.Items.Cast<ComboBoxItem>().ToList())
                {
                    box.SelectedItem = entry;
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    string name = (string)entry.Content!;
                    var shown = box.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == name && t.IsEffectivelyVisible);
                    var whole = new TextBlock { Text = name, FontFamily = shown.FontFamily, FontSize = shown.FontSize };
                    whole.Measure(Size.Infinity);
                    Assert.True(shown.Bounds.Width >= whole.DesiredSize.Width - 0.5, $"{name}: {shown.Bounds.Width} of {whole.DesiredSize.Width}");
                    Assert.Equal(width, box.Bounds.Width); // what stands after the box stays where it is
                }
            }
        }
        finally
        {
            window.Content = null;
            bar.Target = null;
            Dispatcher.UIThread.RunJobs();
            RichEditorLocalization.Language = before;
            Application.Current!.Styles.Remove(theme);
        }
    }
}

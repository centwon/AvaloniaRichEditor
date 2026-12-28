using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

/// <summary>The marks of the right-click menu are sized for its small text, as in the WinUI control (2026-12-28): a
/// submenu's arrow, a check and the dot of a choice kept the theme's size, made for a row twice as high.</summary>
public class MenuMarkRenderTests
{
    private static void WithMenu(Action<ContextMenu> test)
    {
        var theme = new Avalonia.Themes.Fluent.FluentTheme(); // a popup opens only with a theme
        Application.Current!.Styles.Add(theme);
        var ed = new RichEditor
        {
            Document = new FlowDocument { Blocks = { new Paragraph { Inlines = { new Run { Text = "bold", FontWeight = FontWeight.Bold } } } } },
            PageSize = RichEditorPageSize.Continuous, ShowFormattingMenu = true,
        };
        var window = new Window { Width = 800, Height = 600, Content = ed };
        try
        {
            window.Show();
            window.UpdateLayout();
            window.MouseDown(new Point(20, 15), MouseButton.Right);
            window.MouseUp(new Point(20, 15), MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            test(ed._openContextMenu!);
        }
        finally
        {
            ed._openContextMenu?.Close();
            window.Content = null;
            Dispatcher.UIThread.RunJobs();
            Application.Current!.Styles.Remove(theme);
        }
    }

    private static MenuItem Item(ContextMenu menu, string key)
        => menu.GetVisualDescendants().OfType<MenuItem>().Single(m => m.Header as string == RichEditorLocalization.GetString(key));

    private static MenuItem Open(ContextMenu menu, string key)
    {
        var item = Item(menu, key);
        item.IsSubMenuOpen = true;
        Dispatcher.UIThread.RunJobs();
        return item;
    }

    private static MenuItem Checked(MenuItem submenu) => submenu.Items.OfType<MenuItem>().First(m => m.IsChecked);

    // `mark` as it is drawn: whole, in its width and height, and paler than the text, as the shortcuts beside it are.
    private static void AssertMark(MenuItem item, Shape mark, double width, double height)
    {
        var drawn = mark.RenderedGeometry!.Bounds;
        Assert.InRange(drawn.Width, width - 1.5, width + 0.6);
        Assert.InRange(drawn.Height, height - 1.5, height + 0.6);
        Assert.True(drawn.Right <= mark.Bounds.Width + 0.5 && drawn.Bottom <= mark.Bounds.Height + 0.5, $"{drawn} is cut to {mark.Bounds.Size}");
        Assert.InRange(((ISolidColorBrush)mark.Fill!).Color.A / 255.0 * mark.Opacity, 0.5, 0.7);

        var at = mark.TranslatePoint(new Point(0, drawn.Center.Y), item)!.Value;
        Assert.InRange(at.Y, item.Bounds.Height / 2 - 1.5, item.Bounds.Height / 2 + 1.5); // on the middle of its row
    }

    [AvaloniaFact]
    public void ASubmenusArrow_IsNoHigherThanTheText() => WithMenu(menu =>
    {
        var item = Item(menu, "CharacterFormat"); // closed: the theme draws an open one's arrow darker
        AssertMark(item, item.GetVisualDescendants().OfType<Path>().Single(p => p.Name == "PART_ChevronPath"), 4.5, 9);
    });

    [AvaloniaFact]
    public void ACheck_IsWholeAndNoLargerThanALetter() => WithMenu(menu =>
    {
        var bold = Checked(Open(menu, "CharacterFormat"));
        AssertMark(bold, bold.GetVisualDescendants().OfType<Path>().Single(p => p.IsEffectivelyVisible), 9, 6.5);
    });

    [AvaloniaFact]
    public void TheDotOfAChoice_IsSmall() => WithMenu(menu =>
    {
        var left = Checked(Open(menu, "ParagraphFormat"));
        AssertMark(left, left.GetVisualDescendants().OfType<Ellipse>().Single(), 4.5, 4.5);
    });

    // The marks shrink inside their column: the rows and the text of the menu stay where they were.
    [AvaloniaFact]
    public void TheTextOfAnItem_StaysInItsPlace() => WithMenu(menu =>
    {
        foreach (var item in Open(menu, "ParagraphFormat").Items.OfType<MenuItem>())
        {
            var text = item.GetVisualDescendants().OfType<Control>().Single(c => c.Name == "PART_HeaderPresenter");
            Assert.Equal(38, text.TranslatePoint(default, item)!.Value.X);
            // In any system's font: the text, or the theme's 16 px box of a mark where that is higher, and the padding.
            double mark = item.IsChecked ? 16 : 0;
            Assert.Equal(Math.Max(text.DesiredSize.Height, mark) + 4, item.Bounds.Height);
        }
    });
}

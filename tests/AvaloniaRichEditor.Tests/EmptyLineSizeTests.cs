using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>An empty paragraph is as tall as its first character will make it, and the caret on it too: its height came from
/// the heading level or the default size alone and its caret was 20 px, so a 28 pt blank line stood at 10 pt and jumped at the
/// first keystroke. The WinUI port has measured it by the typing format since its issue #92.</summary>
public class EmptyLineSizeTests
{
    private static Paragraph Para(string text, double size, double spacing, int heading = 0)
        => new() { LineSpacing = spacing, HeadingLevel = heading, Inlines = { new Run { Text = text, FontSize = size, FontWeight = heading > 0 ? FontWeight.Bold : FontWeight.Normal } } };

    // (y of the caret from the paragraph's top, its height, y of the paragraph below)
    private static (double CaretY, double CaretH, double NextY) Measure(Paragraph p, bool cell)
    {
        var next = Para("next", 10, double.NaN);
        var doc = new FlowDocument();
        if (cell)
        {
            var tb = new TableBlock(1, 1);
            tb.Cells[0][0].Blocks.Clear();
            tb.Cells[0][0].Blocks.Add(p);
            tb.Cells[0][0].Blocks.Add(next);
            doc.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "" } } });
            doc.Blocks.Add(tb);
        }
        else { doc.Blocks.Add(p); doc.Blocks.Add(next); }
        var ed = new RichEditor { Document = doc };
        using var host = InteractionHost.Create(ed);
        double CaretAt(Paragraph q, out double h)
        {
            ed.PlaceCaretAt(q, 0);
            host.Render(); host.Pump();
            h = ed._lastCaretHeight;
            return ed._lastCaretPoint.Y;
        }
        double nextY = CaretAt(next, out _);
        double y = CaretAt(p, out double caretH);
        return (y, caretH, nextY);
    }

    [AvaloniaTheory]
    [InlineData(28, double.NaN, 0, false)]
    [InlineData(28, 1.2, 0, false)]
    [InlineData(10, double.NaN, 0, false)]
    [InlineData(28, double.NaN, 0, true)]
    [InlineData(28, 1.2, 0, true)]
    [InlineData(36, double.NaN, 1, false)]
    [InlineData(20, double.NaN, 1, true)]
    public void AnEmptyLine_StandsAsItWillWithText(double size, double spacing, int heading, bool cell)
    {
        var empty = Measure(Para("", size, spacing, heading), cell);
        var typed = Measure(Para("x", size, spacing, heading), cell);
        Assert.Equal(typed.NextY, empty.NextY, 1);
        Assert.Equal(typed.CaretH, empty.CaretH, 1);
        Assert.Equal(typed.CaretY, empty.CaretY, 1);
    }

    // The composition on an empty line is drawn in the format its text will take.
    [AvaloniaFact]
    public void AComposition_OnAnEmptyLine_TakesItsFormat()
    {
        var p = Para("", 28, double.NaN);
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { p } } };
        using var host = InteractionHost.Create(ed);
        var composed = ed.BuildTextLayout(p, 500, 0, "가");
        var typed = ed.BuildTextLayout(Para("가", 28, double.NaN), 500);
        Assert.Equal(typed.Height, composed.Height, 1);
        Assert.Equal(typed.WidthIncludingTrailingWhitespace, composed.WidthIncludingTrailingWhitespace, 1);
    }
}

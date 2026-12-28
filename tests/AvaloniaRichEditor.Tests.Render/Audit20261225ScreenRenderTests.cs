using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

// Audit of 2026-12-25: what each test states was wrong when it was written. Real glyph widths are needed: the headless font does not show the first two.
public class Audit20261225ScreenRenderTests
{
    private const string Lines = "alpha\nbeta gamma\nend\nalphabet soup\nx";

    private static FlowDocument Doc(TextAlignment align, int paragraphs, string text)
    {
        var d = new FlowDocument();
        d.Blocks.Clear();
        for (int i = 0; i < paragraphs; i++)
        {
            var p = new Paragraph { TextAlignment = align };
            p.Inlines.Add(new Run { Text = text, FontSize = 16 });
            d.Blocks.Add(p);
        }
        return d;
    }

    // Shift+Enter lines in a centred or right-aligned paragraph: a click on the right half of a line's last letter put the
    // caret at the start of the line below.
    [AvaloniaTheory]
    [InlineData(TextAlignment.Left)]
    [InlineData(TextAlignment.Center)]
    [InlineData(TextAlignment.Right)]
    public void AClickOnTheLastLetterOfASoftBrokenLine_StaysOnThatLine(TextAlignment align)
    {
        var ed = new RichEditor { Document = Doc(align, 1, Lines) };
        ed.Measure(new Size(600, 600));
        ed.Arrange(new Rect(0, 0, 600, 600));
        using var bmp = new RenderTargetBitmap(new PixelSize(8, 8));
        ed.PlaceCaretAt((Paragraph)ed.Document!.Blocks[0], 5); // the end of "alpha"
        bmp.Render(ed);
        var hit = ed.GetPositionFromPoint(new Point(ed._lastCaretPoint.X - 3, ed._lastCaretPoint.Y + ed._lastCaretHeight / 2));
        Assert.Equal(5, hit.Offset);
    }

    // The same with an input method composing further on in the paragraph, which has a hit-test of its own.
    [AvaloniaTheory]
    [InlineData(TextAlignment.Left)]
    [InlineData(TextAlignment.Center)]
    [InlineData(TextAlignment.Right)]
    public void AClickOnTheLastLetterOfASoftBrokenLine_StaysOnThatLine_WhileComposing(TextAlignment align)
    {
        var ed = new RichEditor { Document = Doc(align, 1, Lines) };
        ed.Measure(new Size(600, 600));
        ed.Arrange(new Rect(0, 0, 600, 600));
        using var bmp = new RenderTargetBitmap(new PixelSize(8, 8));
        var p = (Paragraph)ed.Document!.Blocks[0];
        ed.PlaceCaretAt(p, 5);
        bmp.Render(ed);
        var at = new Point(ed._lastCaretPoint.X - 3, ed._lastCaretPoint.Y + ed._lastCaretHeight / 2);
        ed.PlaceCaretAt(p, 12); // in the second line; the first is drawn where it was
        ed.SetPreedit("xy");
        Assert.Equal(5, ed.GetPositionFromPoint(at).Offset);
    }

    // The same hit-test moves the caret up and down: in a centred paragraph Up stayed where it was and Down skipped a line.
    [AvaloniaTheory]
    [InlineData(TextAlignment.Left)]
    [InlineData(TextAlignment.Center)]
    [InlineData(TextAlignment.Right)]
    public void UpAndDown_MoveOneSoftBrokenLineAtATime(TextAlignment align)
    {
        var ed = new RichEditor { Document = Doc(align, 1, Lines), Width = 600, Height = 600 };
        var window = new Window { Width = 600, Height = 600, Content = ed };
        window.Show();
        window.UpdateLayout();
        ed.Focus();
        using var bmp = new RenderTargetBitmap(new PixelSize(8, 8));
        var p = (Paragraph)ed.Document!.Blocks[0];
        int LineNow() => Lines[..ed._caretPosition.Offset].Count(c => c == '\n');
        var wrong = new List<string>();
        foreach (var key in new[] { Key.Up, Key.Down })
            for (int at = 0; at <= Lines.Length; at++)
            {
                ed.PlaceCaretAt(p, at);
                bmp.Render(ed);
                int line = LineNow();
                if (line == (key == Key.Up ? 0 : 4)) continue;
                window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, "");
                window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, "");
                if (LineNow() != line + (key == Key.Up ? -1 : 1)) wrong.Add($"{key} from {at}: line {line} -> {LineNow()}");
                window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.None, ""); // forgets the remembered column
            }
        window.Content = null;
        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
    }
}

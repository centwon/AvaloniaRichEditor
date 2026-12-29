using System;
using System.Linq;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Audit of 2026-12-25: what each test states was wrong when it was written.
public class Audit20261225ScreenTests
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static FlowDocument Doc(params Block[] blocks)
    {
        var d = new FlowDocument();
        d.Blocks.Clear();
        foreach (var b in blocks) d.Blocks.Add(b);
        return d;
    }

    private static string Shape(Paragraph p)
        => string.Join("|", p.Inlines.Select(i => i is Run r ? r.Text : "[obj]"));

    // A host that builds an editor and fills it: InsertHtml, InsertTable and InsertImageBlock put their content in, these
    // three did nothing and said nothing, because no caret had been placed yet.
    [AvaloniaTheory]
    [InlineData("text")]
    [InlineData("inline picture")]
    [InlineData("inline table")]
    public void AFreshEditor_TakesWhatTheHostInserts(string what)
    {
        var ed = new RichEditor();
        switch (what)
        {
            case "text": ed.InsertText("abc"); break;
            case "inline picture": ed.InsertInlineImage(Png); break;
            default: ed.InsertInlineTable(1, 1); break;
        }
        Assert.Contains(what switch { "text" => "abc", "inline picture" => "<img", _ => "<table" }, ed.ToHtml());
    }

    // The toolbar follows StatusChanged. A selection dragged out with the mouse raised none, so the buttons kept the format
    // of the place the button went down at.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void DragSelecting_LeavesTheToolbarOnTheSelectionsFormat(bool boldFirst)
    {
        var p = new Paragraph();
        p.Inlines.Add(new Run { Text = "AAAA ", FontSize = 20, FontWeight = boldFirst ? FontWeight.Bold : FontWeight.Normal });
        p.Inlines.Add(new Run { Text = "BBBB", FontSize = 20, FontWeight = boldFirst ? FontWeight.Normal : FontWeight.Bold });
        var ed = new RichEditor { Document = Doc(p) };
        using var host = InteractionHost.Create(ed);
        host.Render();
        bool? toolbarSaw = null;
        ed.StatusChanged += (_, _) => toolbarSaw = ed.GetCaretFormat().Bold;

        host.Press(new Point(300, 14));
        for (int x = 290; x > 5; x -= 10) host.Move(new Point(x, 14), RawInputModifiers.LeftMouseButton);
        host.Release(new Point(6, 14));

        Assert.Equal("AAAA BBBB", host.SelectedText);
        Assert.Equal(ed.GetCaretFormat().Bold, toolbarSaw);
    }

    // Text that arrives with no key press before it (the emoji panel, some input methods) typed beside a picture in the line
    // that stayed selected, and the next Backspace took the picture instead of the letter.
    [AvaloniaFact]
    public void TextInputWithAnInlinePictureSelected_LetsGoOfThePicture()
    {
        var img = new InlineImage { Width = 30, Height = 30 };
        img.SetImageData(Png, "image/png");
        var p = new Paragraph();
        p.Inlines.Add(new Run { Text = "ab" });
        p.Inlines.Add(img);
        p.Inlines.Add(new Run { Text = "cd" });
        var ed = new RichEditor { Document = Doc(p) };
        using var host = InteractionHost.Create(ed);
        host.Render();
        var at = ed.BuildTextLayout(p, 700).HitTestTextPosition(2);
        host.Click(new Point(at.X + 15, at.Y + at.Height / 2 + 2));
        Assert.True(ed.HasBlockSelection);

        host.Type("한");
        Assert.False(ed.HasBlockSelection);
        host.Key(Key.Back);
        Assert.Contains("[obj]", Shape(p));
    }
}

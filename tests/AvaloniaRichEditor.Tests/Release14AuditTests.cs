using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Audit before 1.4.0 (2026-12-05): an outside review of v1.3.0..HEAD, its claims checked by reproduction here.
public class Release14AuditTests
{
    private const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;

    private static string Text(Paragraph p) => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text));

    private static void Select(RichEditor ed, Paragraph sPara, int sOff, Paragraph ePara, int eOff)
    {
        typeof(RichEditor).GetField("_selectionStart", NP)!.SetValue(ed, new TextPointer(sPara, sOff));
        typeof(RichEditor).GetField("_selectionEnd", NP)!.SetValue(ed, new TextPointer(ePara, eOff));
        typeof(RichEditor).GetField("_caretPosition", NP)!.SetValue(ed, new TextPointer(ePara, eOff));
    }

    // A viewer's caret, when shown, does not blink (ShowCaretWhenReadOnly) — and with none shown, nothing repaints.
    // Focus started the blink timer whatever the mode, so a focused viewer blinked and repainted twice a second.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void FocusingAReadOnlyEditor_DoesNotStartTheBlink(bool showCaret)
    {
        using var host = InteractionHost.Create(new RichEditor
        {
            Document = new FlowDocument(), IsReadOnly = true, ShowCaretWhenReadOnly = showCaret,
        });
        host.Render();
        host.Editor.Focus();
        Assert.True(host.EditorHasFocus); // precondition

        var timer = (DispatcherTimer)typeof(RichEditor).GetField("_caretTimer", NP)!.GetValue(host.Editor)!;
        Assert.False(timer.IsEnabled);
    }

    // A selection from inside a cell to past the table is replaced, as one from before the table is. Deleting it left
    // the caret in the cell, and the paste then filled that cell whole — the cell's unselected text went with it.
    [AvaloniaFact]
    public void TsvOverASelectionFromACellToPastTheTable_KeepsTheCellsUnselectedText()
    {
        var tb = new TableBlock(1, 2);
        ((Run)tb.Cells[0][0].Para.Inlines[0]).Text = "x00";
        ((Run)tb.Cells[0][1].Para.Inlines[0]).Text = "x01";
        var before = new Paragraph { Inlines = { new Run { Text = "" } } };
        var after = new Paragraph { Inlines = { new Run { Text = "after" } } };
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { before, tb, after } } };
        Select(ed, tb.Cells[0][1].Para, 1, after, 5);

        typeof(RichEditor).GetMethod("InsertTableFromTsv", NP)!.Invoke(ed, new object[] { "a\tb\n" });

        Assert.StartsWith("x", Text(tb.Cells[0][1].Para));
        Assert.Equal("x00", Text(tb.Cells[0][0].Para));
        Assert.DoesNotContain("after", ed.GetPlainText());
        // The grid went in as a new table at the selection's start — inside the cell, where the selection began.
        var nested = Assert.Single(tb.Cells[0][1].Blocks.OfType<TableBlock>());
        Assert.Equal("a", Text(nested.Cells[0][0].Para));
    }

    // A cell of a paragraph and a picture joins the first line and its picture comes along; the next cell's text was
    // pulled up onto that line too — ahead of the picture.
    [AvaloniaFact]
    public void MergingACellWithAPicture_KeepsTheReadingOrder()
    {
        var tb = new TableBlock(1, 3);
        ((Run)tb.Cells[0][0].Para.Inlines[0]).Text = "A";
        ((Run)tb.Cells[0][1].Para.Inlines[0]).Text = "B";
        var pic = new ImageBlock { Width = 10, Height = 10 };
        tb.Cells[0][1].Blocks.Add(pic);
        ((Run)tb.Cells[0][2].Para.Inlines[0]).Text = "C";

        tb.MergeCells(0, 0, 0, 2);

        // A and B on one line (a cell of text and a picture still joins), the picture, then C after it.
        var blocks = tb.Cells[0][0].Blocks;
        Assert.Equal(3, blocks.Count);
        Assert.Equal("A B", Text(Assert.IsType<Paragraph>(blocks[0])));
        Assert.Same(pic, blocks[1]);
        Assert.Equal("C", Text(Assert.IsType<Paragraph>(blocks[2])));
    }

    // With AllowRichPaste off, paste is plain text — as the property says. A picture and spreadsheet cells still went
    // in as a picture and a table (the WinUI control has always checked the flag for both).
    [AvaloniaFact]
    public async Task WithoutRichPaste_SpreadsheetCellsPasteAsText()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "" } } };
        using var host = InteractionHost.Create(new RichEditor { Document = new FlowDocument { Blocks = { p } }, AllowRichPaste = false });
        host.Render();
        Select(host.Editor, p, 0, p, 0);
        await TopLevel.GetTopLevel(host.Editor)!.Clipboard!.SetTextAsync("a\tb\nc\td");

        await host.Editor.PasteFromClipboardAsync();

        Assert.Empty(host.Editor.Document!.Blocks.OfType<TableBlock>());
        Assert.Contains("a\tb", host.Editor.GetPlainText());
    }

    // A mixed selection is quoted whole, and cleared only when every paragraph is quoted — the list toggle's rule and
    // the WinUI control's. The caret paragraph decided: with it quoted, a mixed selection was cleared.
    [AvaloniaFact]
    public void ToggleQuote_OnAMixedSelection_QuotesAll_EvenWithTheCaretInAQuote()
    {
        var a = new Paragraph { Inlines = { new Run { Text = "aaa" } } };
        var b = new Paragraph { IsQuote = true, Inlines = { new Run { Text = "bbb" } } };
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { a, b } } };
        Select(ed, a, 0, b, 3); // the caret ends in b, which is quoted

        ed.ToggleQuote();

        Assert.True(a.IsQuote);
        Assert.True(b.IsQuote);

        ed.ToggleQuote(); // all quoted now: cleared
        Assert.False(a.IsQuote);
        Assert.False(b.IsQuote);
    }

    // A viewer applies no formatting, so it does not arm the format painter (nor show its cursor).
    [AvaloniaFact]
    public void AReadOnlyEditor_DoesNotArmTheFormatPainter()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "text" } } };
        var ed = new RichEditor { Document = new FlowDocument { Blocks = { p } }, IsReadOnly = true };
        Select(ed, p, 0, p, 2);

        ed.StartFormatPainter();

        Assert.False(ed.IsFormatPainterActive);
    }

    // A run of weight 600 (SemiBold, set by a host) counts as bold everywhere, as it already did for HTML and RTF
    // export (>= 600) and as it does in the WinUI port: it was saved to .json as not bold (and came back Normal),
    // reported not bold at the caret, and Ctrl+B on it set Bold instead of clearing it.
    [AvaloniaFact]
    public void ASemiBoldRun_CountsAsBold_InTheSavedFile_AtTheCaret_AndForCtrlB()
    {
        var p = new Paragraph { Inlines = { new Run { Text = "semi", FontWeight = Avalonia.Media.FontWeight.SemiBold } } };
        var back = DocumentSerializer.Deserialize(DocumentSerializer.Serialize(new FlowDocument { Blocks = { p } }));
        Assert.Equal(Avalonia.Media.FontWeight.Bold, ((Run)((Paragraph)back.Blocks[0]).Inlines[0]).FontWeight);

        var ed = new RichEditor { Document = new FlowDocument { Blocks = { p } } };
        Select(ed, p, 0, p, 4);
        Assert.True(ed.GetCaretFormat().Bold);

        ed.ToggleBold();
        Assert.Equal(Avalonia.Media.FontWeight.Normal, ((Run)p.Inlines[0]).FontWeight);
    }
}

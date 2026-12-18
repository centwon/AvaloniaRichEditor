using System.Linq;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// The other way a line-break control character reached a run: a loaded document. LineBreakCharacterTests covers what
// is typed, pasted and inserted; a file or a pasted fragment that carried U+2028 (or U+2029, U+0085, a raw CR) went
// straight into the model, where it looks like a line break and is not one.
public class LoaderLineBreakTests
{
    private static string Text(FlowDocument d)
        => string.Join("¶", d.Blocks.OfType<Paragraph>().Select(p => string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text))));

    [AvaloniaTheory]
    [InlineData("&#8232;")]
    [InlineData("&#8233;")]
    [InlineData("&#133;")]
    public void Html_TakesTheModelsLineBreak(string entity)
        => Assert.Equal("a\nb", Text(HtmlDocumentFormatter.ParseHtml($"<p>a{entity}b</p>")));

    [AvaloniaTheory]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    [InlineData("\u0085")]
    [InlineData("\v")]
    [InlineData("\f")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public void Json_TakesTheModelsLineBreak(string br)
    {
        var doc = TestHelpers.Doc(TestHelpers.Para(new Run { Text = "a" + br + "b" }));
        Assert.Equal("a\nb", Text(DocumentSerializer.Deserialize(DocumentSerializer.Serialize(doc))));
    }

    [AvaloniaTheory]
    [InlineData(@"\u8232?")]
    [InlineData(@"\u8233?")]
    [InlineData(@"\u133?")]
    public void Rtf_TakesTheModelsLineBreak(string escape)
        => Assert.Equal("a\nb", Text(RtfDocumentFormatter.Parse(@"{\rtf1\ansi a" + escape + "b}")));

    // In a pasted grid the rows are the lines; a break character inside a field is a line break in that cell.
    [AvaloniaTheory]
    [InlineData("\v")]
    [InlineData("\u2028")]
    public void Tsv_ABreakInsideAField_IsALineBreakInThatCell(string br)
    {
        var ed = new RichEditor { Document = TestHelpers.Doc(new Paragraph { Inlines = { new Run { Text = "" } } }), PageSize = RichEditorPageSize.Continuous };
        ed.FocusDocumentEnd();
        string tsv = "a" + br + "b\tc\nd\te";
        Assert.True(RichEditor.LooksTabular(tsv));
        ed.InsertTableFromTsv(tsv);
        var tb = ed.Document!.Blocks.OfType<TableBlock>().Single();
        Assert.Equal((2, 2), (tb.Rows, tb.Columns));
        Assert.Equal("a\nb", string.Concat(tb.Cells[0][0].Para.Inlines.OfType<Run>().Select(r => r.Text)));
    }
}

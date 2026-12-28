using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary>What is read from the HTML on the clipboard, and from a page that says "&lt;tr" without a table: the same as the WinUI control.</summary>
public class Release15PasteHtmlTests
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAAFElEQVR4nGP8//8/AzJgYkAD5AsAAP//A+8DTgn2rL0AAAAASUVORK5CYII=";

    private static string Words(Paragraph p) => string.Concat(p.Inlines.Select(i => i is Run r ? r.Text : "#"));
    private static string Shape(FlowDocument doc) => string.Join('|', doc.Blocks.Select(b => b is TableBlock t
        ? string.Join(';', t.Cells.Select(row => string.Join(',', row.Select(c => string.Concat(c.Blocks.OfType<Paragraph>().Select(Words))))))
        : b is Paragraph p ? Words(p) : b.GetType().Name).Where(s => s.Length > 0));

    // CF_HTML around `html`, whose copied part is between [ and ]. Places are counted in bytes, or in letters as some
    // programs do; the two comments are there or not.
    private static string Clip(string html, bool comments = true, bool letters = false)
    {
        int a = html.IndexOf('['), b = html.LastIndexOf(']');
        string before = html[..a] + (comments ? "<!--StartFragment-->" : ""), part = html[(a + 1)..b], after = (comments ? "<!--EndFragment-->" : "") + html[(b + 1)..];
        int Size(string s) => letters ? s.Length : Encoding.UTF8.GetByteCount(s);
        const string header = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\nSourceURL:https://example.com/\r\n";
        int top = string.Format(header, 0, 0, 0, 0).Length, from = top + Size(before), to = from + Size(part);
        return string.Format(header, top, to + Size(after), from, to) + before + part + after;
    }

    [Theory]
    [InlineData("<html><body>[<p>one</p>]</body></html>", true, false)]
    [InlineData("<html><body>[<p>one</p>]</body></html>", false, false)]
    [InlineData("<html><body>\uAC00\uB098 \U0001F600 \u00E9[<p>\uD55C\uAE00 \U0001F600 \u00E9</p>]\uB2E4</body></html>", true, false)]
    [InlineData("<html><body>\uAC00\uB098 \U0001F600 \u00E9[<p>\uD55C\uAE00 \U0001F600 \u00E9</p>]\uB2E4</body></html>", false, false)]
    [InlineData("<html><body>\uAC00\uB098\uB2E4\uB77C\uB9C8\uBC14\uC0AC[<p>\uD55C\uAE00</p>]\uB2E4</body></html>", true, true)] // letters counted for bytes: the comments say it
    [InlineData("<body>[<p>a</p><!--StartFragment--><p>b</p><!--EndFragment--><p>c</p>]</body>", true, false)] // the page's own
    [InlineData("<body>[<p>a</p><!--StartFragment--><p>b</p><!--EndFragment--><p>c</p>]</body>", false, false)]
    [InlineData("<table><col width=72>[ <tr><td>a</td></tr>]</table>", true, false)]
    [InlineData("<body>[]</body>", true, false)]
    public void TheCopiedPart_IsFound(string html, bool comments, bool letters)
        => Assert.Equal(html[(html.IndexOf('[') + 1)..html.LastIndexOf(']')], RichEditor.ExtractHtmlFragment(Clip(html, comments, letters)));

    [Theory]
    [InlineData("<p>no header</p>", "<p>no header</p>")]
    [InlineData("a<!--StartFragment--><p>x</p><!--EndFragment-->b", "<p>x</p>")]
    [InlineData("Version:0.9\r\nStartFragment:-1\r\nEndFragment:-1\r\n<p>x</p>", "<p>x</p>")]
    [InlineData("Version:0.9\r\nStartFragment:0000000005\r\nEndFragment:0000099999\r\n<p>x</p>", "<p>x</p>")]
    [InlineData("Version:0.9\r\nStartFragment:99999999999999999999\r\nEndFragment:x\r\n<p>x</p>", "<p>x</p>")]
    [InlineData("Version:0.9\r\n<p>x</p><!--EndFragment-->", "<p>x</p><!--EndFragment-->")]
    [InlineData("Version:0.9\r\n<!--StartFragment--><p>a</p><!--StartFragment--><p>b</p><!--EndFragment--><p>c</p><!--EndFragment-->", "<p>a</p><!--StartFragment--><p>b</p><!--EndFragment--><p>c</p>")]
    [InlineData("Version:0.9\r\nStartHTML:-1\r\n", "")]
    [InlineData("Version:0.9\r\n<p>x</p>\0\0", "<p>x</p>")]
    [InlineData("", "")]
    public void ADamagedHeader_LosesNothing(string raw, string part) => Assert.Equal(part, RichEditor.ExtractHtmlFragment(raw));

    // The whole way in: the page keeps the comments of an earlier paste.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Pasted_NothingIsCutOff_AndNothingComesAlong(bool comments)
    {
        var p = new Paragraph { Inlines = { new Run { Text = "" } } };
        var doc = new FlowDocument(); doc.Blocks.Clear(); doc.Blocks.Add(p);
        using var h = InteractionHost.Create(new RichEditor { Document = doc });
        var item = new DataTransferItem();
        item.Set(DataFormat.Text, "plain");
        item.Set(DataFormat.CreateBytesPlatformFormat("HTML Format"), Encoding.UTF8.GetBytes(
            Clip("<body><p>not copied</p>[<p>a</p><!--StartFragment--><p>\uAC00</p><!--EndFragment--><p>c</p>]<p>nor this</p></body>", comments) + "\0"));
        var data = new DataTransfer(); data.Add(item);
        h.Window.Clipboard!.SetDataAsync(data).GetAwaiter().GetResult();
        h.Editor.PlaceCaretAt(p, 0);
        h.Editor.PasteFromClipboardAsync().GetAwaiter().GetResult();
        Assert.Equal("a|\uAC00|c", Shape(h.Editor.Document!));
    }

    // A "<tr" that is no row, in a page with no table: the whole page was put in a table for it, and read as nothing.
    [AvaloniaTheory]
    [InlineData("<p>one</p><!-- <tr><td> --><p>two</p>")]
    [InlineData("<!-- <tr> --><div>one</div>two")]
    [InlineData("<p>one</p><script>var row = '<tr>';</script><p>two</p>")]
    [InlineData("<p>one</p><style>/* <tr> */</style><p>two</p>")]
    [InlineData("<p title=\"<tr>\">one</p><p>two</p>")]
    [InlineData("<html><head><title>x</title></head><body><!--<tr>--><p>one</p><p>two</p></body></html>")]
    public void APageThatOnlyMentionsARow_IsRead(string html) => Assert.Equal("one|two", Shape(HtmlDocumentFormatter.ParseHtml(html)));

    // Excel's rows come without their table, and get one; what is written beside them stays.
    [AvaloniaTheory]
    [InlineData("<col width=72><tr><td>a</td><td>b</td></tr>\r\n <tr><td>c</td><td>d</td></tr>", "a,b;c,d")]
    [InlineData("<!--[if gte mso 9]><xml><table></xml><![endif]--><tr><td>a</td><td>b</td></tr><![if supportMisalignedColumns]><tr><td>c</td><td>d</td></tr><![endif]>", "a,b;c,d")]
    [InlineData("<thead><tr><th>a</th></tr></thead><tbody><tr><td>b</td></tr><tr><td>c</td></tr></tbody>", "a;b;c")]
    [InlineData("<p>one</p><tr><td>a</td></tr><p>two</p>", "one|a|two")]
    [InlineData("<tr><td>a</td></tr><tr></tr><tr><td>b</td></tr><tr>one</tr>", "a;;b|one")]
    [InlineData("<tr><td>a</td></tr><tr><script>x</script></tr><tr><td>b</td></tr>", "a;;b")]
    [InlineData("<tr><title>x</title><tr><script>x</script></tr><tr><td>a</td></tr>", ";a")] // a title is text, though none that is shown: no row
    [InlineData("<div>one<tr><td>a</td></tr>two</div><tr><td>b</td></tr>", "one|a|two|b")]
    [InlineData("<p>one</p><table><tr><td>a</td></tr></table>", "one|a")] // Control
    public void RowsWithoutTheirTable_GetOne(string html, string expected) => Assert.Equal(expected, Shape(HtmlDocumentFormatter.ParseHtml(html)));

    // The widths beside Excel's rows are theirs too.
    [AvaloniaFact]
    public void RowsWithoutTheirTable_KeepTheirColumns()
        => Assert.Equal([120.0, 60], ((TableBlock)HtmlDocumentFormatter.ParseHtml("<col width=120><col width=60>\r\n<tr><td>a</td><td>b</td></tr>").Blocks.Single(b => b is TableBlock)).ColumnWidths);

    // Each row is looked at once, and put back in one pass.
    [AvaloniaTheory]
    [InlineData("<tr><td>a</td></tr>", 20_000)]
    [InlineData("<tr>a</tr>", 50_000)]
    [InlineData("<p>a</p><tr></tr>", 20_000)]
    [InlineData("<tr><div><tr><td>a</td></tr>", 480, 12_000_000)] // rows in rows: the text in the last one was read again for each
    public void ManyRows_AreReadInTheTimeOfTheirNumber(string piece, int count, int letters = 0)
    {
        string html = string.Concat(Enumerable.Repeat(piece, count)) + new string('x', letters);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        HtmlDocumentFormatter.ParseHtml(html);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), clock.Elapsed.ToString());
    }

    // A picture nothing here draws is left out without a word to the host: pages are full of these.
    [AvaloniaTheory]
    [InlineData("data:image/svg+xml;utf8,<svg xmlns='http://www.w3.org/2000/svg'/>", 0)]
    [InlineData("data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg'/%3E", 0)]
    [InlineData("data:image/svg+xml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciLz4=", 0)]
    [InlineData("data:image/png;base64,not base64", 1)] // Control: damaged
    [InlineData("data:image/png;BASE64 ," + Png, 0, "one#two")] // Control
    public void ADrawingInThePage_IsLeftOut_AndIsNoFault(string source, int expected, string shape = "onetwo")
    {
        int faults = 0;
        void Count(object? sender, RichEditorFaultEventArgs e) => faults++;
        RichEditorDiagnostics.Reset(); // one place reports once
        RichEditorDiagnostics.Fault += Count;
        try { Assert.Equal(shape, Shape(HtmlDocumentFormatter.ParseHtml($"<p>one<img src=\"{source}\" width=\"16\" height=\"16\">two</p>"))); }
        finally { RichEditorDiagnostics.Fault -= Count; }
        Assert.Equal(expected, faults);
    }

    // As Hangul writes it: three lines, and the box that edits it holds one.
    [AvaloniaTheory]
    [InlineData("a picture\r\nits name: x.bmp\r\n", "a picture its name: x.bmp")]
    [InlineData("a&#10;b", "a b")]
    [InlineData("a  b ", "a  b ")] // Control: one line is left as it is
    [InlineData(" \r\n ", null)] // Control: nothing said
    public void AnAltTextOfSeveralLines_BecomesOne(string alt, string? expected)
        => Assert.Equal(expected, HtmlDocumentFormatter.ParseHtml($"<p>one<img src=\"data:image/png;base64,{Png}\" width=16 height=16 alt=\"{alt}\">two</p>")
            .Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines).OfType<InlineImage>().Single().AltText);
}

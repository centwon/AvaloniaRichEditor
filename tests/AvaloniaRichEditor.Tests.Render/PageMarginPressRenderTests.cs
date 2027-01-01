using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests.Render;

// A press on a page is on a line of that page, whatever the page begins and ends with: under the last line of one that ended in
// a wide gap or beside a divider the first line of the next page was nearer, and over one that began with a picture the last of
// the page before. Every line has a color of its own, and which lines a page has is read off its drawing.
public class PageMarginPressRenderTests
{
    private const double Second = 150; // where the second column of these tables begins, from the first

    private static readonly FontFamily Inter = new("avares://Avalonia.Fonts.Inter/Assets#Inter");

    private readonly Dictionary<uint, string> _lines = new();

    // Blanks: nothing but the color is drawn.
    private Paragraph Line(string what, double size = 14, int blanks = 12)
    {
        int i = _lines.Count + 1;
        uint rgb = 0xFF000000u | (uint)(i / 100 * 20 + 60) << 16 | (uint)(i / 10 % 10 * 20 + 60) << 8 | (uint)(i % 10 * 20 + 65);
        _lines.Add(rgb, what);
        return new Paragraph { Inlines = { new Run { Text = new string('\u00A0', blanks), FontSize = size, Background = new ImmutableSolidColorBrush(Color.FromUInt32(rgb)) } } };
    }

    private static TableBlock Table(int rows, int columns, double width)
    {
        var t = new TableBlock(rows, columns);
        for (int c = 0; c < columns; c++) t.ColumnWidths[c] = width;
        return t;
    }

    private static void Fill(TableCell cell, params Block[] blocks)
    {
        cell.Blocks.Clear();
        foreach (var b in blocks) cell.Blocks.Add(b);
    }

    private Block[] Make(string what)
    {
        // As wide as the table: over both of its columns.
        Paragraph Wide(double over = 0, double under = 0)
        {
            var p = Line("line " + _lines.Count, blanks: 60);
            (p.MarginTop, p.MarginBottom) = (over, under);
            return p;
        }
        ImageBlock Picture(int i) => new() { Width = 30, Height = 30 + i * 53 % 230 };
        static Block[] Each(int count, Func<int, Block[]> of) => Enumerable.Range(0, count).SelectMany(of).ToArray();
        TableBlock Rows(int rows, string name)
        {
            var t = Table(rows, 2, Second);
            for (int r = 0; r < rows; r++) for (int c = 0; c < 2; c++) Fill(t.Cells[r][c], Line($"{name} {r},{c}"));
            return t;
        }
        // The two cells of a row with other things between their lines.
        Block[] Cells(int lines, Func<int, int, Block> between)
        {
            var t = Table(1, 2, Second);
            for (int c = 0; c < 2; c++) Fill(t.Cells[0][c], Each(lines, i => new[] { Line($"{"ab"[c]} {i}", c == 0 ? 14 : 19), between(c, i) }).Append(Line($"{"ab"[c]} last")).ToArray());
            return new Block[] { Wide(), t, Wide() };
        }
        switch (what)
        {
            case "gaps under": return Each(70, i => new Block[] { Wide(under: 10 + i * 37 % 90) });
            case "gaps over": return Each(70, i => new Block[] { Wide(over: 10 + i * 37 % 90) });
            case "no gaps": return Each(130, _ => new Block[] { Wide() });
            case "pictures": return Each(40, i => new Block[] { Wide(i % 5 * 8, i % 3 * 9), Picture(i) }).Append(Wide()).ToArray();
            case "dividers": return Each(70, i => new Block[] { Wide(i % 3 * 8, i % 5 * 9), new DividerBlock() }).Append(Wide()).ToArray();
            case "tables":
                return Each(30, i =>
                {
                    var t = Rows(1 + i % 3, "table " + i);
                    (t.MarginTop, t.MarginBottom) = (i % 4 * 12, i % 5 * 15);
                    return new Block[] { Wide(under: i % 3 * 9), t };
                }).Append(Wide()).ToArray();
            case "rows": return new Block[] { Wide(), Rows(110, "row"), Wide() };
            case "cells of pictures": return Cells(30, (c, i) => Picture(i + 7 * c));
            case "cells of dividers": return Cells(60, (c, i) => (i + c) % 3 == 0 ? new DividerBlock() : Line($"{"ab"[c]} {i}+", 23));
            case "cells of tables":
                return Cells(30, (c, i) =>
                {
                    var t = Table(1 + i % 3, 1, 100);
                    for (int r = 0; r < t.Rows; r++) Fill(t.Cells[r][0], Line($"{"ab"[c]} {i} row {r}", c == 0 ? 17 : 14));
                    return t;
                });
            default: throw new ArgumentException(what);
        }
    }

    private static uint ColorOf(Paragraph? p) => p?.Inlines.OfType<Run>().Select(r => r.Background).OfType<ISolidColorBrush>().FirstOrDefault()?.Color.ToUInt32() ?? 0;

    // The margin under a page is its last line, in the column there, and the one over it its first; and all that is between them
    // is a line of that page.
    [AvaloniaTheory]
    [InlineData("gaps under", true)]
    [InlineData("gaps under", false)]
    [InlineData("gaps over", true)]
    [InlineData("gaps over", false)]
    [InlineData("no gaps", true)]
    [InlineData("no gaps", false)]
    [InlineData("pictures", true)]
    [InlineData("pictures", false)]
    [InlineData("dividers", true)]
    [InlineData("dividers", false)]
    [InlineData("tables", true)]
    [InlineData("tables", false)]
    [InlineData("rows", true)]
    [InlineData("rows", false)]
    [InlineData("cells of pictures", true)]
    [InlineData("cells of pictures", false)]
    [InlineData("cells of dividers", true)]
    [InlineData("cells of dividers", false)]
    [InlineData("cells of tables", true)]
    [InlineData("cells of tables", false)]
    public void APressOnAPage_IsOnALineOfThatPage(string what, bool paper)
    {
        var doc = new FlowDocument();
        doc.Blocks.Clear();
        foreach (var b in Make(what)) doc.Blocks.Add(b);
        var ed = new RichEditor { ViewMode = RichEditorViewMode.Page, PageSize = RichEditorPageSize.A5, ShowPageBoundaries = paper, DefaultFontFamily = Inter, Document = doc };
        ed.Measure(new Size(700, double.PositiveInfinity));
        ed.Arrange(new Rect(0, 0, 700, ed.DesiredSize.Height));
        var breaks = ed.EnsurePageBreaks();
        Assert.True(breaks.Count > 4, $"{breaks.Count} pages: vacuous");

        int w = 700, h = (int)Math.Ceiling(ed.Bounds.Height);
        using var bmp = new RenderTargetBitmap(new PixelSize(w, h));
        bmp.Render(ed);
        var px = new byte[w * 4 * h];
        var handle = GCHandle.Alloc(px, GCHandleType.Pinned);
        try { bmp.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), px.Length, w * 4); }
        finally { handle.Free(); }
        bool rgba = bmp.Format == PixelFormats.Rgba8888;
        uint At(double x, int y)
        {
            int i = (y * w + (int)x) * 4;
            return 0xFF000000u | (uint)px[rgba ? i : i + 2] << 16 | (uint)px[i + 1] << 8 | px[rgba ? i + 2 : i];
        }

        string What(uint c) => _lines.GetValueOrDefault(c, "no line");
        bool cells = what.StartsWith("cells");
        var wrong = new List<string>();
        int room = 0;
        for (int page = 0; page < breaks.Count; page++)
        {
            var corner = ed.MapDocToView(new Point(0, breaks[page] + 0.01));
            bool last = page + 1 == breaks.Count;
            double foot = last ? h - corner.Y - 1 : paper ? ed.PaperContentHeight : breaks.EndOf(page) - breaks[page];
            foreach (double x in cells || what is "tables" or "rows" ? new[] { 45, Second + 45 } : new[] { 45.0 })
            {
                // The lines of the page there, from the first on, and where each is.
                var lines = new List<(uint Color, int Top, int Bottom)>();
                for (int y = Math.Max(0, (int)corner.Y - 1); y < (int)(corner.Y + foot) + 1 && y + 1 < h; y++)
                {
                    uint c = At(corner.X + x, y);
                    if (c != At(corner.X + x, y + 1) || !_lines.ContainsKey(c)) continue;
                    if (lines.Count > 0 && lines[^1].Color == c) lines[^1] = (c, lines[^1].Top, y + 1);
                    else lines.Add((c, y, y + 1));
                }
                // A cell that has none there: its nearest line, on whatever page that is.
                if (!lines.Any(l => !cells || _lines[l.Color][0] == (x < Second ? 'a' : 'b'))) continue;
                if (lines[0].Top > corner.Y + 14 || !last && lines[^1].Bottom < corner.Y + foot - 14) room++;
                void Press(double y, string where, Func<uint, bool> right, string not)
                {
                    uint hit = ColorOf(ed.GetPositionFromPoint(ed.MapViewToDoc(new Point(corner.X + x, corner.Y + y))).Paragraph);
                    if (!right(hit)) wrong.Add($"page {page}, {x} across, {where} {y:0.0}: {What(hit)}, not {not}");
                }
                if (paper || page == 0)
                    foreach (double y in paper ? new[] { 3 - ed.PagePadTop, -20, -1 } : new[] { -1.0 })
                        Press(y, "over it", c => c == lines[0].Color, What(lines[0].Color));
                if (!last)
                    foreach (double y in paper ? new[] { foot + 1, foot + 20, foot + ed.PagePadBottom - 2 } : new[] { foot + 1, foot + 20 })
                        Press(y, "under it", c => c == lines[^1].Color, What(lines[^1].Color));
                for (double y = 0; y < foot; y += 5) Press(y, "on it", c => lines.Any(l => l.Color == c), "one of its lines");
            }
        }
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong, {breaks.Count} pages:\n" + string.Join("\n", wrong.Take(25)));
        Assert.True(room > 1 || what is "no gaps" or "rows", $"the pages are full of lines: vacuous ({room})");
    }
}

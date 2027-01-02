using System;
using System.Linq;
using Avalonia;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

// The place being read, for RichEditorView to keep on screen across a zoom, a change of width, and another paper or kind of
// view: they reflow the document, and the scroll offset, a number of pixels, then points somewhere else.
public partial class RichEditor
{
    // `Part` of the way down the line of a position in the text (`Offset`), or down a block without one. No block when pages
    // are zoomed, or the window around them made wider, which moves nothing on them: there `Y` is the place itself. It is in
    // this control's coordinates, as the view is scrolled over them.
    internal readonly record struct ReadingPlace(Block? Block, int Offset, double Part, double Y);

    // Asked before another paper, or the other kind of view, is laid out: what is on the screen is still to be found.
    internal Action? PageSetupChanging;

    // The page setup that is on the screen, while that is asked: the property has changed already.
    private (RichEditorViewMode View, RichEditorPageSize Size, RichEditorPageOrientation Orientation, bool Boundaries, PageMargins Margin)? _shownSetup;

    private bool _changingPaper; // the margins that do not fit another paper change in the middle of the change of paper

    private void AskForTheReadingPlace(AvaloniaPropertyChangedEventArgs change)
    {
        if (PageSetupChanging == null || _changingPaper || _syncingPageSetup) return; // the last: a document being opened
        var was = (View: ViewMode, Size: PageSize, Orientation: PageOrientation, Boundaries: ShowPageBoundaries, Margin: PageMargin);
        if (change.Property == ViewModeProperty) was.View = change.GetOldValue<RichEditorViewMode>();
        else if (change.Property == PageSizeProperty) was.Size = change.GetOldValue<RichEditorPageSize>();
        else if (change.Property == PageOrientationProperty) was.Orientation = change.GetOldValue<RichEditorPageOrientation>();
        else if (change.Property == PageMarginProperty) was.Margin = change.GetOldValue<PageMargins>();
        else if (change.Property == ShowPageBoundariesProperty) was.Boundaries = change.GetOldValue<bool>();
        else return;
        if (!IsPaged && was is not { View: RichEditorViewMode.Page, Size: not RichEditorPageSize.Continuous }) return;
        _shownSetup = was;
        try { PageSetupChanging(); }
        finally { _shownSetup = null; }
    }

    // The caret's line when it is shown between `top` and `bottom` (this control's coordinates), else what is at `top`.
    // `inText`: as a place in the text, on pages too.
    internal ReadingPlace ReadingPlaceIn(double top, double bottom, bool inText)
    {
        bool caret = IsFocused && (!IsReadOnly || ShowCaretWhenReadOnly)
                     && _caretBar is { } bar && bar.Top >= top && bar.Bottom <= bottom;
        double y = caret ? _caretBar!.Value.Top : top;
        if (!inText || Document is not { Blocks.Count: > 0 } doc) return new(null, 0, 0, y);
        if (caret && _caretBlock == null && _caretPosition.Paragraph is { } p && LineOf(p, _caretPosition.Offset) is var (lineAt, high))
        {
            // Beside a table of several pages it stands at the foot of them.
            var at = new ReadingPlace(p, _caretPosition.Offset, high > PaperContentHeight + SliceEdge ? (MapViewToDoc(new Point(0, y)).Y - lineAt) / high : 0, 0);
            return at with { Y = YOf(at)!.Value };
        }

        double width = ContentLayoutWidth;
        (y, double shown) = FirstBelow(y);
        var (from, _, blockTop, _) = BlocksNear(y, width);
        for (int i = from; ; i++)
        {
            var block = doc.Blocks[i];
            blockTop += TopGapOf(block);
            double h = BlockExtent(block, width, blockTop, out _), end = blockTop + h + block.MarginBottom;
            if (y >= end && i < doc.Blocks.Count - 1) { blockTop = end; continue; }
            if (y >= blockTop && y < blockTop + h && block is Paragraph host && host.Inlines.Any(inline => inline is InlineTable)
                && LineNear(y, width, host) is { } near) return near with { Y = shown };
            if (block is Paragraph text && GetParagraphLength(text) > 0)
            {
                double lineTop = blockTop;
                foreach (var l in ParaLayout(text, width).TextLines)
                {
                    if (y < lineTop + l.Height) return new(text, l.FirstTextSourceIndex, l.Height > 0 ? (y - lineTop) / l.Height : 0, shown);
                    lineTop += l.Height;
                }
            }
            return new(block, -1, h > 0 ? (y - blockTop) / h : 0, shown);
        }
    }

    // What of the document is at `y` of this control, and where that is: `y` itself, or below it the start of the page, when
    // `y` is on a page's margin or between two pages.
    private (double Doc, double View) FirstBelow(double y)
    {
        if (!IsPaged) return (y, y);
        var (page, at) = OnPage(new Point(0, y));
        var pages = EnsurePageBreaks();
        double doc = pages[page] + Math.Max(0, at.Y);
        if (page + 1 < pages.Count && doc >= pages.EndOf(page) - SliceEdge) doc = pages[++page];
        return (doc, MapDocToView(new Point(0, doc), page).Y);
    }

    // The line of text nearest to `y` in the tables that stand in the lines of `host`, in any of their columns. It may be as far
    // off as the room or the picture in the cell is high. Not a line of `host`: on another paper the table is in another one.
    private ReadingPlace? LineNear(double y, double width, Paragraph host)
    {
        ReadingPlace? best = null;
        double least = double.PositiveInfinity;
        foreach (double x in new[] { DocContentLeft + 12, width * 0.25, width * 0.5, width * 0.75 })
        {
            if (GetPositionFromPoint(new Point(x, y)) is not { Paragraph: { } p } at || p == host || LineOf(p, at.Offset) is not { Height: > 0 } line) continue;
            double off = y < line.Top ? line.Top - y : Math.Max(0, y - line.Top - line.Height);
            if (off < least) (best, least) = (new(p, at.Offset, (y - line.Top) / line.Height, 0), off);
        }
        return best;
    }

    // The line a place in the text is on, wherever its paragraph is: its top in the document, and its height.
    private (double Top, double Height)? LineOf(Paragraph p, int offset)
    {
        if (Document == null) return null;
        return TextRange.TopLevelBlockOf(Document, p) switch
        {
            Paragraph host when TopOfBlock(host) is { } top => LineIn(host, ParagraphWrapWidth(host, ContentLayoutWidth), ParaLeft(host), top, p, offset),
            TableBlock tb when GetTableRect(tb) is { } at => LineIn(tb, at.tl, p, offset),
            _ => null,
        };
    }

    // `p` is the paragraph at (x, top) itself, or in a table that stands in it.
    private (double Top, double Height)? LineIn(Paragraph at, double width, double x, double top, Paragraph p, int offset)
    {
        if (ReferenceEquals(at, p) && GetParagraphLength(p) == 0) return (top, ParagraphHeight(p, width));
        var layout = BuildTextLayout(at, width);
        if (ReferenceEquals(at, p))
        {
            var line = layout.HitTestTextPosition(Math.Min(offset, GetParagraphLength(p)));
            return (top + line.Y, line.Height);
        }
        int off = 0;
        foreach (var inline in at.Inlines)
        {
            if (inline is InlineTable it && IsWithin(p, it.Table))
                foreach (var r in layout.HitTestTextRange(off, 1))
                    return LineIn(it.Table, LayoutTable(it.Table, x + r.X + InlineTablePad, top + r.Bottom - LayoutTable(it.Table, 0, 0).TotalHeight - InlineTablePad), p, offset);
            off += InlineLen(inline);
        }
        return null;
    }

    private (double Top, double Height)? LineIn(TableBlock tb, TableLayout tl, Paragraph p, int offset)
    {
        foreach (var (r, c, rect) in tl.AnchorRects)
        {
            var cell = tb.Cells[r][c];
            if (!IsWithin(p, cell)) continue;
            double x = rect.X + CellInset, y = rect.Y + CellInset + CellContentOffsetY(cell, rect), width = Math.Max(10, rect.Width - 2 * CellInset);
            foreach (var b in cell.Blocks)
                switch (b)
                {
                    case Paragraph q:
                        double left = CellParaLeft(q), room = Math.Max(10, width - left);
                        if (IsWithin(p, q)) return LineIn(q, room, x + left, y, p, offset);
                        y += ParagraphHeight(q, room);
                        break;
                    case TableBlock nt:
                        var inner = LayoutTable(nt, x, y);
                        if (IsWithin(p, nt)) return LineIn(nt, inner, p, offset);
                        y += inner.TotalHeight;
                        break;
                    case ImageBlock im: y += CellImageSize(im, width).h; break;
                    case DividerBlock: y += DividerHeight; break;
                }
        }
        return null;
    }

    private double ViewYOf(double doc, double of) => IsPaged ? MapDocToView(new Point(0, doc), PageOfDocY(of)).Y : doc;

    // Where a place is now, in this control's coordinates; null when its block has left the document.
    internal double? YOf(ReadingPlace place)
    {
        if (place.Block is not { } block) return place.Y;
        if (Document is not { } doc) return null;
        if (place.Offset >= 0 && block is Paragraph text)
            return LineOf(text, place.Offset) is var (lineTop, height)
                ? ViewYOf(lineTop, height > PaperContentHeight + SliceEdge ? lineTop + place.Part * height : lineTop + SliceEdge) + place.Part * height
                : null;
        double width = ContentLayoutWidth, y;
        if (BlockStartFromMap(block, width, out _) is { } start) y = start + TopGapOf(block);
        else
        {
            y = 0;
            int at = doc.Blocks.IndexOf(block);
            if (at < 0) return null;
            for (int i = 0; i < at; i++) y += TopGapOf(doc.Blocks[i]) + BlockExtent(doc.Blocks[i], width, y, out _) + doc.Blocks[i].MarginBottom;
            y += TopGapOf(block);
        }
        y += place.Part * BlockExtent(block, width, y, out _);
        return ViewYOf(y, y);
    }
}

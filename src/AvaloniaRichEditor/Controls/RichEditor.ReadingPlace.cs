using System;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

// The place being read, for RichEditorView to keep on screen across a zoom or a change of width: both reflow a continuous
// document, and the scroll offset, a number of pixels, then points somewhere else.
public partial class RichEditor
{
    // A position in the text (`Offset`), or `Part` of the way down a block without one. No block in page view: there a zoom
    // or a width moves nothing on the page, and `Y` is the place itself.
    internal readonly record struct ReadingPlace(Block? Block, int Offset, double Part, double Y);

    // The caret's line when it is shown between `top` and `bottom` (this control's coordinates), else what is at `top`.
    internal ReadingPlace ReadingPlaceIn(double top, double bottom)
    {
        bool caret = IsFocused && (!IsReadOnly || ShowCaretWhenReadOnly)
                     && _caretBar is { } bar && bar.Top >= top && bar.Bottom <= bottom;
        double y = caret ? _caretBar!.Value.Top : top;
        if (IsPaged || Document is not { Blocks.Count: > 0 } doc) return new(null, 0, 0, y);
        if (caret && _caretBlock == null && _caretPosition.Paragraph is { Parent: FlowDocument } p
            && new ReadingPlace(p, _caretPosition.Offset, 0, 0) is var at && YOf(at) is { } line) return at with { Y = line };

        double width = ContentLayoutWidth;
        var (from, _, blockTop, _) = BlocksNear(y, width);
        for (int i = from; ; i++)
        {
            var block = doc.Blocks[i];
            blockTop += TopGapOf(block);
            double h = BlockExtent(block, width, blockTop, out _), end = blockTop + h + block.MarginBottom;
            if (y >= end && i < doc.Blocks.Count - 1) { blockTop = end; continue; }
            if (block is Paragraph text && GetParagraphLength(text) > 0)
            {
                double lineTop = blockTop;
                foreach (var l in ParaLayout(text, width).TextLines)
                {
                    if (y < lineTop + l.Height) return new(text, l.FirstTextSourceIndex, l.Height > 0 ? (y - lineTop) / l.Height : 0, y);
                    lineTop += l.Height;
                }
            }
            return new(block, -1, h > 0 ? (y - blockTop) / h : 0, y);
        }
    }

    // Where a place is now; null when its block has left the document.
    internal double? YOf(ReadingPlace place)
    {
        if (place.Block is not { } block) return place.Y;
        if (Document is not { } doc) return null;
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
        if (place.Offset < 0 || block is not Paragraph p || GetParagraphLength(p) == 0)
            return y + place.Part * BlockExtent(block, width, y, out _);
        var line = ParaLayout(p, width).HitTestTextPosition(Math.Min(place.Offset, GetParagraphLength(p)));
        return y + line.Y + place.Part * line.Height;
    }
}

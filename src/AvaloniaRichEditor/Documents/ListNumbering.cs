using System;

namespace AvaloniaRichEditor.Documents;

// The number each ordered list item shows, one count per nesting level (issue #104: one shared counter drew the
// first child of "1." as "b)" and the next parent as "3."). An ordered item steps its own level and clears the
// deeper ones; a bullet clears its level and the deeper ones; anything that is not a list item starts over.
// One instance walks one block list — the document's, or a table cell's (a cell counts on its own). The render
// and the RTF writer share it so the screen and the file agree.
internal sealed class ListNumbering
{
    // The WinUI control counts levels 0..16 (deeper ones count with the deepest); the same bound keeps RTF alike.
    private const int MaxLevel = 16;
    private readonly int[] _counts = new int[MaxLevel + 1];

    public void Reset() => Array.Clear(_counts);

    // The number for the next item of `p` (0 for a bullet, or a paragraph that is no list item), advancing the
    // counts. A paragraph that is no list item resets them.
    public int Next(Paragraph p)
    {
        if (p.ListType == ListKind.None) { Reset(); return 0; }
        int level = Math.Clamp(p.ListLevel, 0, MaxLevel);
        Array.Clear(_counts, level + 1, MaxLevel - level);
        if (p.ListType != ListKind.Ordered) { _counts[level] = 0; return 0; }
        return ++_counts[level];
    }
}

using System;
using System.Collections.Generic;

namespace AvaloniaRichEditor.Documents;

/// <summary>An immutable-by-convention position inside a <see cref="Paragraph"/>: the paragraph reference
/// plus a character offset. Inline images count as one logical character (the U+FFFC placeholder).</summary>
public class TextPointer : IComparable<TextPointer>
{
    /// <summary>The paragraph that contains this position.</summary>
    public Paragraph? Paragraph { get; set; }
    /// <summary>The character offset within <see cref="Paragraph"/>. Inline images count as 1.</summary>
    public int Offset { get; set; }

    /// <summary>Caret affinity at a soft-wrap boundary. At a wrap, "end of line k" and "start of line
    /// k+1" are the SAME logical offset; when this is true the caret renders after the last glyph of the
    /// earlier line instead of before the first glyph of the next one. Set by End (and, in the peer, by
    /// clicking the trailing half of a line's last glyph). Display-only: equality and ordering ignore
    /// it, and a pointer built anywhere else defaults to false.</summary>
    public bool AtLineEnd { get; set; }

    /// <summary>Creates a new pointer at <paramref name="offset"/> inside <paramref name="paragraph"/>.</summary>
    public TextPointer(Paragraph? paragraph, int offset)
    {
        Paragraph = paragraph;
        Offset = offset;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is TextPointer t && t.Paragraph == Paragraph && t.Offset == Offset;
    /// <inheritdoc/>
    public override int GetHashCode() => (Paragraph?.GetHashCode() ?? 0) ^ Offset.GetHashCode();
    /// <summary>Equality comparison.</summary>
    public static bool operator ==(TextPointer? a, TextPointer? b) => ReferenceEquals(a, null) ? ReferenceEquals(b, null) : a.Equals(b);
    /// <summary>Inequality comparison.</summary>
    public static bool operator !=(TextPointer? a, TextPointer? b) => !(a == b);

    /// <inheritdoc/>
    public int CompareTo(TextPointer? other)
    {
        if (other == null) return 1;
        if (ReferenceEquals(this.Paragraph, other.Paragraph))
        {
            return Offset.CompareTo(other.Offset);
        }

        // Different paragraphs: PositionOrder decides — a position inside an inline table sits between the table's
        // offset and the next in its host paragraph. Where that is not enough it asks for the paragraphs' place in the
        // document order, and only about the few paragraphs that can matter, so one walk locating those ends it. A
        // paragraph not found keeps index -1, so it sorts before any present one (unchanged from the prior behaviour).
        var docA = GetFlowDocument(this.Paragraph);
        var docB = GetFlowDocument(other.Paragraph);
        if (docA == null || docB == null || !ReferenceEquals(docA, docB))
        {
            // Keep CompareTo strictly antisymmetric even for detached or cross-document pointers:
            // detached sorts before attached; distinct documents order deterministically by identity.
            if (docA == null && docB != null) return -1;
            if (docA != null && docB == null) return 1;
            if (docA != null && docB != null)
            {
                int docCmp = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(docA)
                    .CompareTo(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(docB));
                if (docCmp != 0) return docCmp;
            }
            int pCmp = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this.Paragraph)
                .CompareTo(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(other.Paragraph));
            return pCmp != 0 ? pCmp : Offset.CompareTo(other.Offset);
        }
        var doc = docA;
        if (this.Paragraph == null || other.Paragraph == null) return 0;

        var wanted = new HashSet<Paragraph>();
        PositionOrder.IndexedParagraphs(this.Paragraph, other.Paragraph, wanted);
        var found = new Dictionary<Paragraph, int>();
        int index = 0;

        // The walk must reach EVERY paragraph the editor's own document order does — anchor cells of
        // block tables, recursively through nested tables, and through inline tables hanging off a
        // paragraph's inlines (milestones A/B). A flat one-level walk left those pointers at index -1,
        // which sorts before everything, so a selection anchored inside a nested/inline table compared
        // backwards. Mirrors RichEditor.ParagraphsInBlocks / TextRange.CollectParagraphs.
        void Walk(IEnumerable<Block> blocks)
        {
            foreach (var block in blocks)
            {
                if (found.Count == wanted.Count) return; // all located: their order is now fixed
                if (block is Paragraph p)
                {
                    if (wanted.Contains(p) && !found.ContainsKey(p)) found[p] = index;
                    index++;
                    foreach (var inl in p.Inlines)
                        if (inl is InlineTable it)
                            foreach (var (_, _, cell) in it.Table.LogicalCells())
                                Walk(cell.Blocks);
                }
                else if (block is TableBlock tb)
                {
                    index++; // the table itself occupies one index, matching the historical numbering
                    foreach (var (_, _, cell) in tb.LogicalCells())
                        Walk(cell.Blocks);
                }
                else index++;
            }
        }
        Walk(doc.Blocks);

        return PositionOrder.Compare(this.Paragraph, Offset, other.Paragraph, other.Offset,
            p => found.TryGetValue(p, out int i) ? i : -1);
    }

    private FlowDocument? GetFlowDocument(TextElement? element)
    {
        object? current = element;
        while (current != null)
        {
            if (current is FlowDocument doc) return doc;
            if (current is TextElement te) current = te.Parent;
            else break;
        }
        return null;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Avalonia.Media;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Formatters
{
    public static partial class HtmlDocumentFormatter
    {
        /// <summary>Serializes <paramref name="doc"/> to an HTML string.</summary>
        public static string ToHtml(FlowDocument doc)
        {
            var sb = new StringBuilder(EstimateCapacity(doc));
            AppendHtml(sb, doc);
            return sb.ToString();
        }

        // Pictures are written as base64 data URIs, so a document's HTML is about 4/3 of its image bytes in chars.
        // Sized up front, the builder is ONE allocation of that payload; and each picture's tag used to be built as
        // its own strings first (the base64, the <img>, the <p> around it). From the WinUI peer's probe
        // (2026-09-16, CopyAllocationProbeTests): copying one 10 MB picture allocated 165 MB building its HTML.
        internal static int EstimateCapacity(FlowDocument doc)
        {
            long chars = 4096;
            foreach (var bytes in DocumentPictures.Bytes(doc.Blocks)) chars += (bytes.Length + 2) / 3 * 4 + 256;
            return (int)Math.Min(chars, int.MaxValue / 2);
        }

        /// <summary>Appends the HTML for <paramref name="doc"/> to <paramref name="sb"/> — for a caller wrapping it
        /// (the clipboard's selection &lt;div&gt;), which would otherwise copy the whole payload once more.</summary>
        internal static void AppendHtml(StringBuilder sb, FlowDocument doc)
        {
            // The same nesting as a table cell's (ListNesting), with the pretty-printing newlines. This was a copy
            // of it, kept in step by hand (dedup, 2026-11-02; the WinUI port already shared it).
            var lists = new ListNesting(sb);

            foreach (var block in doc.Blocks)
            {
                if (block is Paragraph p)
                {
                    if (p.IsListItem) lists.Sync(p.ListType, p.ListMarker, p.ListLevel);
                    else lists.CloseAll();
                    EmitParagraphElement(sb, p, newlineAfter: true);
                }
                else if (block is DividerBlock)
                {
                    lists.CloseAll();
                    sb.Append("<hr/>\n");
                }
                else if (block is TableBlock tb)
                {
                    lists.CloseAll();
                    EmitTable(sb, tb);
                }
                else if (block is ImageBlock ib && (ib.RawBytes != null || ib.Image != null))
                {
                    // RawBytes checked first so export doesn't force a lazy bitmap decode.
                    lists.CloseAll();
                    sb.Append("<p>");
                    AppendImgTag(sb, ib.RawBytes, ib.MimeType, ib.RawBytes == null ? ib.Image : null, ib.Width, ib.Height, ib.AltText);
                    sb.Append("</p>\n");
                }
            }
            lists.CloseAll();
        }

        // A Paragraph's MarginBottom default (0, as in HWP). Only a paragraph that DIFFERS from it carries
        // spacing worth writing — emitting the default on every paragraph would change nothing and bloat every export.
        private const double DefaultMarginBottom = 0;

        // Opens and closes the <ul>/<ol> nesting around a run of list-item paragraphs. One instance per
        // block list — the document's top level has its own, and so does each <td>, because a list inside
        // a cell has to open and close inside that cell.
        private sealed class ListNesting
        {
            private readonly StringBuilder _sb;
            // Each open list with the list-style-type it was written with. The style is part of the list, not
            // of the item: two adjacent items of the same kind and level but different number shapes ("a)" then
            // "1.") shared one <ol style="list-style-type:lower-alpha"> when only the kind was tracked, and the
            // second came back with the first one's shape (the WinUI port's fuzz, seed 13779 at 20000 seeds,
            // 2026-12-17). The CSS value, not the marker, is compared, so markers HTML writes alike
            // (Default/Disc, Default/Decimal…) stay one list.
            private readonly List<(ListKind Kind, string Style)> _open = new();
            // Inside a <td> the pretty-printing newlines are not decoration: the cell's content is parsed
            // as inline, so each one becomes a whitespace text node and comes back as content.
            private readonly string _nl;

            public ListNesting(StringBuilder sb, bool tight = false) { _sb = sb; _nl = tight ? "" : "\n"; }

            private void CloseOne()
            {
                _sb.Append(_open[^1].Kind == ListKind.Ordered ? "</ol>" : "</ul>").Append(_nl);
                _open.RemoveAt(_open.Count - 1);
            }

            public void CloseAll() { while (_open.Count > 0) CloseOne(); }

            public void Sync(ListKind kind, ListMarkerStyle marker, int level)
            {
                // The readers clamp the level to 0..8; a host's own model need not be. Below 0 this closed every
                // list and then read the top of the empty stack — an exception out of the export, and so out of
                // every copy — and a huge level opened that many lists (round 35).
                level = Math.Clamp(level, 0, 8);
                string lst = CssListStyle(kind, marker);
                while (_open.Count > level + 1) CloseOne();
                if (_open.Count == level + 1 && _open[^1] != (kind, lst)) CloseOne();
                // Explicit list-style-type: Word's clipboard import otherwise renders <ol> as bullets
                // instead of numbers. The bullet glyph / number format maps to the closest CSS value
                // (the ")" suffix and the dash bullet have no CSS equivalent — lossy, by design for HTML).
                while (_open.Count < level + 1)
                {
                    _sb.Append(kind == ListKind.Ordered ? $"<ol style=\"list-style-type:{lst}\">" : $"<ul style=\"list-style-type:{lst}\">").Append(_nl);
                    _open.Add((kind, lst));
                }
            }
        }

        // One paragraph as its own HTML element, carrying the paragraph-level formatting the reader knows
        // how to read back. Shared by the document's top level and by table cells, which is the point: a
        // cell paragraph used to go out as bare inlines, and bare inlines can express NOTHING
        // paragraph-level, so a bulleted / centred / indented / shaded / heading cell paragraph lost all of
        // it on export — including into the clipboard's HTML flavour. The reader has always handled the
        // element form inside a <td> (foreign Word tables with bulleted cells parse correctly); only the
        // writer could not produce it.
        //
        // newlineAfter is false inside a <td>, where a pretty-printing newline is not decoration: the
        // cell's content is parsed as inline, so it becomes a whitespace text node and comes back as content.
        private static void EmitParagraphElement(StringBuilder sb, Paragraph p, bool newlineAfter)
        {
            string tag = p.IsListItem ? "li"
                : p.IsQuote ? "blockquote"
                : (p.HeadingLevel >= 1 && p.HeadingLevel <= 6 ? $"h{p.HeadingLevel}" : "p");
            string align = p.TextAlignment switch { TextAlignment.Center => "center", TextAlignment.Right => "right", TextAlignment.Justify => "justify", _ => "left" };
            string pStyle = $"text-align:{align};";
            if (p.Background is ISolidColorBrush pbg) pStyle += $"background-color:{CssColor(pbg.Color)};";
            if (p.Indent > 0) pStyle += $"margin-left:{p.Indent.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}px;";
            // Line spacing as CSS line-height: % is a multiple of the font size, the same as LineSpacing's
            // HWP ratio, so it maps 1:1; an absolute LineHeight goes out in px. Unset writes nothing.
            if (!double.IsNaN(p.LineSpacing) && p.LineSpacing > 0)
                pStyle += $"line-height:{(p.LineSpacing * 100).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}%;";
            else if (!double.IsNaN(p.LineHeight) && p.LineHeight > 0)
                pStyle += $"line-height:{p.LineHeight.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}px;";
            // A paragraph can be a list item AND a heading, but the tag can only be one of
            // <li>/<h1..6>, and <li> wins because the list structure is what HTML cannot
            // otherwise express. The heading level would then be dropped outright, so it rides
            // along as a marker. An empty paragraph is likewise a blank LINE the author typed,
            // and the importer drops elements with no inline content (foreign HTML is full of
            // empty <p>/<div> used for spacing) — so it is marked too.
            // The tag is ONE of <li>/<blockquote>/<h1..6>, in that order, so whatever loses rides along as a marker: the
            // heading level under <li> or <blockquote>, the quote under <li>. A quote that was a heading lost its level, and a
            // quoted list item its quote (the port's fuzz dump, seed 1488; code review 2026-11-01).
            string extraAttr = (p.IsListItem || p.IsQuote) && p.HeadingLevel >= 1 && p.HeadingLevel <= 6
                ? $" data-are-h=\"{p.HeadingLevel}\"" : "";
            if (p.IsListItem && p.IsQuote) extraAttr += " data-are-q=\"1\"";
            // Paragraph spacing went out as nothing at all and came back as the defaults. It goes out
            // TWICE on purpose: as real CSS so a browser or Word shows the spacing, and as a marker
            // because only the marker is read back. Reading foreign margin-top/bottom would give every
            // web paste that page's vertical rhythm — the same reason data-are-empty exists. margin-left
            // is not here: it is Indent, and reading that from foreign HTML is long-standing behaviour.
            string Px(double v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            double mt = double.IsFinite(p.MarginTop) ? p.MarginTop : 0;
            double mb = double.IsFinite(p.MarginBottom) ? p.MarginBottom : DefaultMarginBottom;
            double mr = double.IsFinite(p.MarginRight) ? p.MarginRight : 0;
            if (mt != 0) pStyle += $"margin-top:{Px(mt)}px;";
            if (mb != DefaultMarginBottom) pStyle += $"margin-bottom:{Px(mb)}px;";
            if (mr != 0) pStyle += $"margin-right:{Px(mr)}px;";
            if (mt != 0 || mb != DefaultMarginBottom || mr != 0)
                extraAttr += $" data-are-m=\"{Px(mt)},{Px(mb)},{Px(mr)}\"";
            // Blank is what writes nothing, not only what holds nothing: a blank line made in the editor holds an empty
            // run, and asked by the count alone every one of them went out unmarked and was dropped on the way back.
            bool blank = IsBlank(p);
            if (blank) extraAttr += " data-are-empty=\"1\"";
            sb.Append($"<{tag}{extraAttr} style=\"{pStyle}\">");
            // "First" means the first inline that writes anything: an empty run before the table writes nothing, and
            // counting it left the table unmarked, so the reader merged it into the paragraph above.
            bool opens = true, space = false;
            for (int i = 0; i < p.Inlines.Count; i++)
            {
                space = EmitInline(sb, p.Inlines[i], opens, i == p.Inlines.Count - 1, tag[0] == 'h' ? p.HeadingLevel : 0, space);
                if (!EmitsNothing(p.Inlines[i])) opens = false;
            }
            EmitClosingBreak(sb, p);
            // The marker alone told only THIS reader about the blank line. An element with no content has
            // zero height, so in a browser the author's blank line was invisible — measured: the gap
            // across it was the same 16px as between any two adjacent paragraphs. The <br> is what gives
            // it a line everywhere else (it is what contenteditable editors emit for the same reason);
            // the marker still carries it back here, and the reader drops this <br> so one blank line
            // does not become two. Same both-ways rule as the paragraph spacing above.
            if (blank) sb.Append("<br>");
            sb.Append($"</{tag}>");
            if (newlineAfter) sb.Append('\n');
        }

        // A soft break at the very end of a paragraph is a line the author made (the caret sits on it), but a <br/> that ends its
        // block shows none, here or in a browser (DropClosingBreak): a second one makes the first count.
        private static void EmitClosingBreak(StringBuilder sb, Paragraph p)
        {
            for (int i = p.Inlines.Count - 1; i >= 0; i--)
            {
                if (EmitsNothing(p.Inlines[i])) continue;
                if (p.Inlines[i] is Run { Text: { } t } && t.EndsWith('\n')) sb.Append("<br/>");
                return;
            }
        }

        // Whether a cell paragraph has to go out as its own element. The bare-inline form is kept for plain
        // cell text — it is what makes a one-line cell come back as one line — so only a paragraph carrying
        // something the bare form cannot express is promoted.
        private static bool NeedsOwnElement(Paragraph p)
            => p.IsListItem || p.IsQuote
               || (p.HeadingLevel >= 1 && p.HeadingLevel <= 6)
               || p.TextAlignment != TextAlignment.Left
               || p.Background != null
               || p.Indent > 0
               || (!double.IsNaN(p.LineSpacing) && p.LineSpacing > 0)
               || (!double.IsNaN(p.LineHeight) && p.LineHeight > 0)
               || p.MarginTop != 0 || p.MarginBottom != DefaultMarginBottom || p.MarginRight != 0;

        // An inline the reader gets nothing back from: an empty run (at most an empty <b></b>), or a picture with no image.
        private static bool EmitsNothing(Inline inline)
            => inline is Run { Text: null or "" } || (inline is InlineImage im && im.RawBytes == null && im.Image == null);

        private static bool IsBlank(Paragraph p) => p.Inlines.All(EmitsNothing);

        // Emits a table as an HTML <table>. Shared by block tables and inline tables (milestone B). Cell
        // content emits every paragraph (separated by <br>), block images, and nested tables (recursing),
        // so the structure survives a copy to Word/HWP.
        private static double SumColumnWidths(TableBlock tb)
        {
            double w = 0;
            for (int c = 0; c < tb.Columns; c++) w += c < tb.ColumnWidths.Count ? tb.ColumnWidths[c] : 100;
            return w;
        }

        // `opensParagraph` says this inline table was the FIRST thing in its paragraph, so on import there
        // is no earlier paragraph of its own to rejoin — see the reader's data-are-opens handling.
        private static void EmitTable(StringBuilder sb, TableBlock tb, bool asInline = false, bool opensParagraph = false, bool inCell = false)
        {
            // `data-are-inline` is ours: HTML has no inline table, so an InlineTable came back from our own
            // export as a block table, splitting the paragraph it lived in. External HTML never carries the
            // attribute and keeps landing as a block table, as before.
            string mark = asInline ? " data-are-inline=\"1\"" : "";
            if (asInline && opensParagraph) mark += " data-are-opens=\"1\"";
            // A block table fills the text column; an inline table is a character-sized object, so
            // stretching it to 100% turned it into a full-width band on its own line in every consumer
            // but our own importer. Size it to its own columns and let it sit in the line instead.
            string sizing = asInline
                ? $"width:{(int)Math.Max(1, SumColumnWidths(tb))}px; display:inline-table; vertical-align:middle;"
                : "width:100%;";
            sb.Append($"<table{mark} border=\"{(tb.HasBorders ? 1 : 0)}\" style=\"border-collapse:collapse; {sizing}\">\n");
            // Per-column widths as a <colgroup> so the import restores the exact column proportions
            // (without it every column came back at the default width — the table looked squished).
            if (tb.ColumnWidths.Count > 0)
            {
                sb.Append("<colgroup>");
                for (int c = 0; c < tb.Columns; c++)
                {
                    double cw = c < tb.ColumnWidths.Count ? tb.ColumnWidths[c] : 100;
                    sb.Append($"<col style=\"width:{(int)Math.Max(1, cw)}px\"/>");
                }
                sb.Append("</colgroup>\n");
            }
            for (int r = 0; r < tb.Rows; r++)
            {
                sb.Append("<tr>\n");
                for (int c = 0; c < tb.Columns; c++)
                {
                    if (tb.IsCovered(r, c)) continue; // covered cells are emitted via their anchor's span
                    var cell = tb.Cells[r][c];
                    var (cs, rs) = tb.SpanOf(r, c);
                    var span = (cs > 1 ? $" colspan=\"{cs}\"" : "") + (rs > 1 ? $" rowspan=\"{rs}\"" : "");
                    // The attribute form rather than CSS: it is what the peer writes (so the two produce
                    // the same bytes) and what Word and HWP actually honour on import.
                    if (cell.VerticalAlignment != CellVerticalAlignment.Top)
                        span += $" valign=\"{(cell.VerticalAlignment == CellVerticalAlignment.Center ? "middle" : "bottom")}\"";
                    if (cell.Background is ISolidColorBrush cbg)
                        sb.Append($"<td{span} style=\"background-color:{CssColor(cbg.Color)}\">");
                    else
                        sb.Append($"<td{span}>");
                    // <br> separates two CONSECUTIVE paragraphs emitted in the bare form. After a block
                    // element (an element-form paragraph, a nested table, an image, a rule) the paragraph
                    // boundary already exists, and an extra <br> there is not a separator at all — it
                    // parses back as a newline INSIDE the next paragraph and grows by one on every cycle.
                    // So the flag has to mean "the previous block was a BARE paragraph", not "some
                    // paragraph has been emitted".
                    bool prevWasBareParagraph = false;
                    // A cell can hold list items, so it needs its own nesting — opened and closed inside
                    // this <td>, never spanning cells, and tight because a newline here becomes content.
                    var cellLists = new ListNesting(sb, tight: true);
                    // <br> is not a paragraph boundary to the reader, so two plain paragraphs in one cell
                    // came back as ONE on every cycle — and the collapse is idempotent, which is exactly
                    // why a round-trip test never saw it. So a paragraph goes out as an ELEMENT whenever
                    // the bare form cannot represent it: more than one paragraph in the cell, or
                    // formatting on this one. A lone plain paragraph keeps the bare form, so the common
                    // cell's bytes do not change and the whitespace rules earned there still stand.
                    // An <img> is INLINE, so a bare paragraph followed by a block image in the same cell
                    // shared the image's line — the picture sat beside the text instead of under it.
                    // Counting paragraphs alone missed this: the cell has only ONE. <hr> and <table> are
                    // block-level and break the line by themselves, so only an image forces the issue.
                    bool needsElementForm = cell.Blocks.Count(b => b is Paragraph) > 1
                                            || cell.Blocks.Any(b => b is ImageBlock);
                    foreach (var cblk in cell.Blocks)
                    {
                        // A blank paragraph beside another block (a nested table, a divider) has no bare form either.
                        if (cblk is Paragraph styled && (needsElementForm || NeedsOwnElement(styled) || (cell.Blocks.Count > 1 && IsBlank(styled))))
                        {
                            // Element form: the paragraph's own formatting survives. It is block-level, so
                            // it is its own boundary and takes no <br> on either side.
                            if (styled.IsListItem) cellLists.Sync(styled.ListType, styled.ListMarker, styled.ListLevel);
                            else cellLists.CloseAll();
                            EmitParagraphElement(sb, styled, newlineAfter: false);
                            prevWasBareParagraph = false;
                        }
                        else if (cblk is Paragraph cpara)
                        {
                            cellLists.CloseAll();
                            if (prevWasBareParagraph) sb.Append("<br>");
                            prevWasBareParagraph = true;
                            // Same boundary rule as a top-level paragraph: a <td>'s content is parsed as
                            // inline, so a space at its end is dropped unless it goes out non-breaking.
                            bool opens = true, space = false; // as for a top-level paragraph
                            for (int i = 0; i < cpara.Inlines.Count; i++)
                            {
                                space = EmitInline(sb, cpara.Inlines[i], opens, i == cpara.Inlines.Count - 1, afterSpace: space);
                                if (!EmitsNothing(cpara.Inlines[i])) opens = false;
                            }
                            EmitClosingBreak(sb, cpara);
                        }
                        else if (cblk is ImageBlock cib && (cib.RawBytes != null || cib.Image != null))
                        { cellLists.CloseAll(); AppendImgTag(sb, cib.RawBytes, cib.MimeType, cib.RawBytes == null ? cib.Image : null, cib.Width, cib.Height, cib.AltText); prevWasBareParagraph = false; }
                        else if (cblk is TableBlock nt)
                        { cellLists.CloseAll(); EmitTable(sb, nt, inCell: true); prevWasBareParagraph = false; } // nested table
                        else if (cblk is DividerBlock)
                        { cellLists.CloseAll(); sb.Append("<hr/>"); prevWasBareParagraph = false; }
                    }
                    cellLists.CloseAll();
                    sb.Append("</td>\n");
                }
                sb.Append("</tr>\n");
            }
            // An inline table sits INSIDE a text line, so the pretty-printing newline after </table>
            // becomes a whitespace text node between the table and the text that follows it — which the
            // parser normalizes to a space, inserting one after every inline table on each save/load.
            // After a table in a cell it would run into the text below, and take the space that text begins with.
            sb.Append(asInline || inCell ? "</table>" : "</table>\n");
        }

        // Emits a single inline (Run with all its styling, an inline image, or an inline table) as HTML.
        // `opensParagraph`/`closesParagraph` mark the first and last inline of their paragraph. The first
        // drives the "this opened its own paragraph" marker on images and tables; the last gates the
        // trailing-space encoding, because HTML drops whitespace at the end of a block.
        // Returns whether what is written ends in a plain space, for the next one's `afterSpace`: a space that begins it is the
        // second of two, which HTML folds into the first though they are in two runs.
        private static bool EmitInline(StringBuilder sb, Inline inline, bool opensParagraph = false, bool closesParagraph = false, int heading = 0, bool afterSpace = false)
        {
            if (inline is InlineImage im && (im.RawBytes != null || im.Image != null))
            {
                AppendImgTag(sb, im.RawBytes, im.MimeType, im.RawBytes == null ? im.Image : null, im.Width, im.Height, im.AltText, opensParagraph, inline: true);
                return false;
            }
            // An inline table has no HTML inline equivalent; emit it as a <table> so its content survives
            // (it pastes as a block-level table into Word/HWP rather than truly in-line — best effort).
            if (inline is InlineTable itbl)
            {
                EmitTable(sb, itbl.Table, asInline: true, opensParagraph);
                return false;
            }
            if (inline is not Run r || r.Text == null) return afterSpace;

            // Escaped, so text that looked like markup ("<img onerror=…>") goes out as text, not a live tag.
            string t = TextEscape(r.Text);
            t = PreserveRunsOfSpaces(t);
            t = PreserveDroppableSpaces(t, closesParagraph);
            if (afterSpace && t.StartsWith(' ')) t = "&nbsp;" + t[1..];
            bool endsInSpace = t.Length == 0 ? afterSpace : t[^1] == ' ';
            // A soft break (Shift+Enter) lives INSIDE a run as `\n`. HTML collapses that to a single
            // space, so without this the line break was lost on every export — while the reader turns
            // `<br>` back into `\n` (see the "br" branch in the parser), leaving the round trip lopsided.
            // Must run after PreserveDroppableSpaces, which finds the space in front of a `\n` while the
            // newline is still a character rather than a tag.
            t = t.Replace("\n", "<br/>", StringComparison.Ordinal);
            // A tab is collapsible whitespace in HTML: `a\tb` came back as `a b`. In a white-space:pre span it is
            // content — a browser renders it as a tab, and the reader keeps such a span's text (IsPreservedText).
            t = t.Replace("\t", "<span style=\"white-space:pre\">&#9;</span>", StringComparison.Ordinal);

            var styles = new List<string>();
            // Quote the family name: a multi-word value (e.g. Times New Roman) unquoted is invalid CSS,
            // and Word/HWP then drop the ENTIRE style declaration — taking size/colour with it.
            // Strip characters that would break the CSS string or declaration BEFORE AttrEscape so HTML entities
            // (&amp;, &quot;, …) emitted by AttrEscape keep their trailing ';'.
            if (!string.IsNullOrEmpty(r.FontFamily))
            {
                string cleanFam = SanitizeCssFontFamily(r.FontFamily);
                if (!string.IsNullOrEmpty(cleanFam)) styles.Add($"font-family:'{AttrEscape(cleanFam)}'");
            }
            // Size in pt, not px: Word/HWP clipboard import ignores px font-size (a well-known quirk) but
            // honours pt. The model already stores pt, so emit it directly — when it differs from what the
            // reader assumes for this element: the body default, or inside <h1>..<h6> the heading's size, which
            // the reader gives everything in it. 10pt in a heading would be dropped as "the default" and come
            // back at the heading's size.
            bool inHeading = HeadingStyle.IsHeading(heading);
            double assumed = inHeading ? HeadingStyle.Size(heading) : 10;
            if (r.FontSize > 0 && Math.Abs(r.FontSize - assumed) > 0.01)
                styles.Add($"font-size:{r.FontSize.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}pt");
            // <h1>..<h6> is bold to every reader (browsers, Word, this one), so un-bolded heading text says so.
            // Bold is one bit: SemiBold and up (600+), as on the WinUI control (2026-11-09).
            if (inHeading && (int)r.FontWeight < 600) styles.Add("font-weight:normal");
            if (r.Foreground is ISolidColorBrush fg) styles.Add($"color:{CssColor(fg.Color)}");
            if (r.Background is ISolidColorBrush bg) styles.Add($"background-color:{CssColor(bg.Color)}");

            // `data-are-fg` says the colour on this span is the DOCUMENT'S, not a site's styling. The
            // reader paints links blue on top of whatever colour the source declared (a deliberate rule:
            // foreign pages give anchors dark or white button text that would vanish here), and that rule
            // used to eat the user's own choice of link colour on every save/load. The marker is what
            // tells the two apart — same idiom as data-are-inline. Emitted only where it can matter.
            bool markOwnColor = r.Foreground is ISolidColorBrush && !string.IsNullOrEmpty(r.NavigateUri);
            if (styles.Count > 0)
                t = $"<span{(markOwnColor ? " data-are-fg=\"1\"" : "")} style=\"{string.Join(";", styles)}\">{t}</span>";
            // Underline/strikethrough as <u>/<s> TAGS, not CSS text-decoration: clipboard importers
            // (Word/HWP) reliably honour the tags but routinely drop CSS text-decoration — and an
            // unrecognized decoration declaration can make Word discard the whole style (losing colour).
            if (RunDecorations.Has(r.TextDecorations, TextDecorationLocation.Underline)) t = $"<u>{t}</u>";
            if (RunDecorations.Has(r.TextDecorations, TextDecorationLocation.Strikethrough)) t = $"<s>{t}</s>";
            if ((int)r.FontWeight >= 600) t = $"<b>{t}</b>";
            if (r.FontStyle != FontStyle.Normal) t = $"<i>{t}</i>"; // oblique too, which is read as italic
            // The readers drop script links, but a host's SetHyperlink reaches here without passing one — the
            // same check, so no script link leaves in exported or clipboard HTML whatever put it in the document.
            if (!string.IsNullOrEmpty(r.NavigateUri) && SafeHref(r.NavigateUri) is { } href)
                t = $"<a href=\"{AttrEscape(href)}\">{t}</a>";
            sb.Append(t);
            return endsInSpace;
        }

        private static string SanitizeCssFontFamily(string family)
        {
            var sb = new StringBuilder(family.Length);
            foreach (char ch in family)
                if (ch >= ' ' && ch != '\'' && ch != ';' && ch != '\\') sb.Append(ch);
            return sb.ToString();
        }

        // Text content: & < > " as entities, everything past ASCII as a numeric reference by CODE POINT. HtmlEntity.Entitize
        // numbers UTF-16 units, so an emoji went out as two surrogate references (&#55357;&#56832;), which every HTML
        // reader but ours turns into two U+FFFD.
        private static string TextEscape(string s)
        {
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '&') sb.Append("&amp;");
                else if (ch == '<') sb.Append("&lt;");
                else if (ch == '>') sb.Append("&gt;");
                else if (ch == '"') sb.Append("&quot;");
                else if (ch > 127)
                {
                    int cp = char.IsSurrogatePair(s, i) ? char.ConvertToUtf32(ch, s[++i]) : ch;
                    sb.Append("&#").Append(cp).Append(';');
                }
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        // Escapes a value placed inside a DOUBLE-quoted HTML attribute (style/href/src). Double quotes
        // are used throughout the export because clipboard-HTML consumers (Word/HWP) parse single-quoted
        // attributes unreliably — single-quoted style attributes were silently dropped on paste.
        private static string AttrEscape(string s) =>
            s.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");

        // CSS-safe color: #RRGGBB when opaque, else rgba(). (Avalonia's Color.ToString() is #AARRGGBB, invalid in CSS.)
        private static string CssColor(Color c) =>
            c.A == 255
                ? $"#{c.R:X2}{c.G:X2}{c.B:X2}"
                : $"rgba({c.R},{c.G},{c.B},{(c.A / 255.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)})";

        // HTML collapses a run of whitespace to ONE space, so `a  b` came back as `a b` — the editor's own
        // double space, gone on the first save/load. Encode every space that FOLLOWS a space as &nbsp;,
        // which is what Word emits and what every browser renders identically.
        //
        // Why alternate instead of making them all non-breaking: a solid run of &nbsp; is unbreakable, so
        // a line padded with spaces would refuse to wrap and push the layout wide. Keeping the first space
        // of each run collapsible leaves a legal wrap point exactly where one belongs.
        //
        // Only runs of two or more are touched, so ordinary prose exports byte-for-byte as before.
        private static string PreserveRunsOfSpaces(string s)
        {
            if (s.Length < 2 || !s.Contains("  ", StringComparison.Ordinal)) return s;
            var sb = new StringBuilder(s.Length + 16);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == ' ' && i > 0 && s[i - 1] == ' ') sb.Append("&nbsp;");
                else sb.Append(s[i]);
            }
            return sb.ToString();
        }

        // Spaces that land where HTML throws whitespace away, made non-breaking so they come back. Four
        // positions, all found by a fuzz rather than by reading:
        //
        // · Before a soft break. `t.Replace("\n", "<br/>")` splits the run's text, so `" \nx"` leaves a
        //   whitespace-ONLY text node in front of the <br/>; when that node opens the paragraph there is
        //   no previous inline to hang a separator on and the space is simply gone.
        // · After a soft break. `"\n "` leaves the space at the start of a line, which HTML collapses, and
        //   when nothing else follows in the run it is a whitespace-only node right behind the <br/>, which
        //   the reader drops as a separator. A separate " " run survived as &nbsp;, the reader coalesced it
        //   into `"\n "`, and the NEXT trip lost it (fuzz seeds 14192 and 19657 at 20000, 2026-12-17).
        // · At the very end of a block, which HTML drops outright. A paragraph ending in a plain `" "` run
        //   — what MergeCells leaves when it joins a covered cell — lost it on every other round trip.
        // · A run of NOTHING BUT SPACES, wherever it sits. It goes out as a whitespace-only text node and
        //   the reader cannot tell that from a pretty-printer's indentation, so its separator logic
        //   decides the fate of authored content. A run made only of spaces is authored by construction —
        //   it exists as its own run — so it is written as content and the question never arises.
        //   Cost, accepted: that one space is non-breaking, so a line cannot wrap at it.
        //
        // Deliberately NOT every boundary space: making every run-boundary space non-breaking would weld
        // words together and stop the line wrapping between them, which is the one thing &nbsp; must not
        // be used for. Encoding the leading spaces of any opening run was tried in the port and reverted —
        // it turned one leading space into two on the next cycle in 71 of 3000 fuzz seeds.
        private static string PreserveDroppableSpaces(string s, bool atEnd)
        {
            if (s.Length == 0) return s;
            if (s.AsSpan().TrimStart(' ').Length == 0)
                return string.Concat(Enumerable.Repeat("&nbsp;", s.Length));
            // A tab splits the text the same way a soft break does (it goes out as a span of its own), so a space
            // on either side of one is in the same two positions.
            if (s.Contains(" \n", StringComparison.Ordinal) || s.Contains("\n ", StringComparison.Ordinal)
                || s.Contains(" \t", StringComparison.Ordinal) || s.Contains("\t ", StringComparison.Ordinal))
            {
                var sb = new StringBuilder(s.Length + 16);
                for (int i = 0; i < s.Length; i++)
                {
                    if (s[i] == ' ' && ((i + 1 < s.Length && s[i + 1] is '\n' or '\t') || (i > 0 && s[i - 1] is '\n' or '\t'))) sb.Append("&nbsp;");
                    else sb.Append(s[i]);
                }
                s = sb.ToString();
            }
            if (!atEnd || s.Length == 0 || s[^1] != ' ') return s;
            int j = s.Length;
            while (j > 0 && s[j - 1] == ' ') j--;
            return s[..j] + string.Concat(Enumerable.Repeat("&nbsp;", s.Length - j));
        }

        // Emits a data: URI <img>. RawBytes (with their MIME type) are used verbatim when present;
        // a bitmap set without bytes is PNG-encoded as before.
        // `opensParagraph` carries the same meaning as it does for an inline table: this image was the
        // FIRST thing in its paragraph, so on import there is no earlier paragraph of its own to rejoin.
        private static void AppendImgTag(StringBuilder sb, byte[]? raw, string? mime, Avalonia.Media.Imaging.Bitmap? bmp, double w, double h, string? alt = null, bool opensParagraph = false, bool inline = false)
        {
            byte[] data;
            string m;
            if (raw != null)
            {
                data = raw;
                m = ImageMime.Safe(mime ?? "image/png", raw); // it goes into the attribute as it is
            }
            else if (bmp != null)
            {
                try
                {
                    using var ms = new System.IO.MemoryStream();
                    bmp.Save(ms, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    data = ms.ToArray();
                }
                catch (Exception ex) { RichEditorDiagnostics.Report(ex); return; }
                m = "image/png";
            }
            else return;
            sb.Append("<img src=\"data:").Append(m).Append(";base64,");
            AppendBase64(sb, data);
            sb.Append('"');
            if (double.IsFinite(w) && w > 0) sb.Append(" width=\"").Append((int)Math.Min(w, int.MaxValue)).Append('"');
            if (double.IsFinite(h) && h > 0) sb.Append(" height=\"").Append((int)Math.Min(h, int.MaxValue)).Append('"');
            // The accessibility description. Standard HTML, so it also survives a paste into anything
            // else that understands <img alt>.
            if (!string.IsNullOrEmpty(alt)) sb.Append(" alt=\"").Append(AttrEscape(alt)).Append('"');
            if (opensParagraph) sb.Append(" data-are-opens=\"1\"");
            // Ours: which the picture was. The reader otherwise decides by size (under 64 px = inline), so an inline
            // picture made bigger came back a block that split its line, and a small block came back inline.
            sb.Append(inline ? " data-are-inline=\"1\"" : " data-are-block=\"1\"");
            sb.Append("/>");
        }

        // Base64 straight into the builder, a slice at a time: no string of the whole payload is ever made.
        // Slices are whole multiples of 3 bytes, so no padding appears between them.
        internal static void AppendBase64(StringBuilder sb, ReadOnlySpan<byte> data)
        {
            const int SliceBytes = 3 * 16 * 1024;
            char[] chars = System.Buffers.ArrayPool<char>.Shared.Rent(SliceBytes / 3 * 4);
            try
            {
                while (!data.IsEmpty)
                {
                    var slice = data[..Math.Min(SliceBytes, data.Length)];
                    Convert.TryToBase64Chars(slice, chars, out int written);
                    sb.Append(chars, 0, written);
                    data = data[slice.Length..];
                }
            }
            finally { System.Buffers.ArrayPool<char>.Shared.Return(chars); }
        }
    }
}

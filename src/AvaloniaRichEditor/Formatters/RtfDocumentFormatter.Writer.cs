using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Avalonia.Media;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Formatters;

// Serializes a FlowDocument to RTF — the inverse of RtfParser, covering the same subset. The body is
// built first (collecting the fonts and colours it references), then the \fonttbl/\colortbl headers are
// prepended, since RTF requires them before the content.
internal sealed class RtfWriter
{
    private readonly StringBuilder _body = new();
    private readonly List<string> _fonts = new() { "" };  // \f0 = default
    private readonly List<Color> _colors = new();          // \colortbl entry 0 is "auto"; these are 1-based
    private readonly Dictionary<string, int> _fontIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, int> _colorIndex = new();

    public string Build(FlowDocument doc)
    {
        // Pictures are written as hex — 2 chars per byte — and dominate the output. Sized up front, the body is
        // one allocation of that payload instead of a chain of re-allocations as it grows (from the WinUI
        // peer's probe, 2026-09-16: one 10 MB picture allocated 120 MB writing RTF here).
        long hexChars = 4096;
        foreach (var bytes in DocumentPictures.Bytes(doc.Blocks)) hexChars += bytes.Length * 2L + 128;
        _body.EnsureCapacity((int)Math.Min(hexChars, int.MaxValue / 2));

        // One count per list level, the rule the render numbers by (#104).
        var numbering = new ListNumbering();
        Block? above = null;
        foreach (var block in doc.Blocks)
        {
            // Rows after rows are one table to every reader: a line keeps two tables apart.
            if (block is TableBlock && above is TableBlock) _body.Append(@"\pard\par").Append('\n');
            above = block;
            int ordered = 0;
            if (block is Paragraph p) ordered = numbering.Next(p);
            else numbering.Reset();
            WriteBlock(block, ordered);
        }

        var sb = new StringBuilder();
        sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0");
        sb.Append(@"{\fonttbl");
        // A ';' ends a font table entry and RTF has no escape for one inside a name: "A;B" came out as the font "A"
        // followed by stray text (round 35). It goes, as the HTML writer drops quotes from a family.
        for (int i = 0; i < _fonts.Count; i++)
            sb.Append($@"{{\f{i}\fnil").Append(FontName(_fonts[i].Length == 0 ? "Default" : _fonts[i].Replace(";", ""))).Append(";}");
        sb.Append('}');
        sb.Append(@"{\colortbl;");
        foreach (var c in _colors) sb.Append($@"\red{c.R}\green{c.G}\blue{c.B};");
        sb.Append('}').Append('\n');
        if (doc.DefaultTabStop > 0 && double.IsFinite(doc.DefaultTabStop)) sb.Append($@"\deftab{Twips(doc.DefaultTabStop)}").Append('\n');
        // The header/footer destinations belong to the document area, BEFORE the body — that is where Word
        // puts them and where readers look. Nothing wrote them, so a document with a header exported to
        // Word or HWP simply lost it while the model and .flow carried it correctly.
        WritePageChrome(sb, doc.PageSetup);
        // The header is small and the body holds the pictures: build the result straight from both, rather
        // than appending the body into the header's builder (a whole copy) and then calling ToString (another).
        return string.Create(sb.Length + _body.Length + 1, (sb, _body), static (dest, parts) =>
        {
            parts.sb.CopyTo(0, dest, parts.sb.Length);
            int at = parts.sb.Length;
            foreach (var chunk in parts._body.GetChunks())
            {
                chunk.Span.CopyTo(dest[at..]);
                at += chunk.Length;
            }
            dest[at] = '}';
        });
    }

    // A font's name in its table entry. Word and the Rich Edit control know no \uN there ("맑은 고딕" was "맑? 고?", and its
    // text in some other font), but read a name in the bytes of the entry's character set, which for these is the Korean one.
    // A name that has no bytes in it stays in \uN.
    private static string FontName(string name)
    {
        if (System.Text.Ascii.IsValid(name)) return " " + EscapeText(name);
        try
        {
            var sb = new StringBuilder(@"\fcharset129 ");
            foreach (char ch in name)
                if (ch < 128) sb.Append(EscapeText(ch.ToString()));
                else foreach (byte b in Korean.GetBytes(ch.ToString())) sb.Append(@"\'").Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }
        catch (EncoderFallbackException) { return " " + EscapeText(name); }
    }

    private static readonly Encoding Korean = CodePagesEncodingProvider.Instance.GetEncoding(949, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!;

    private void WriteBlock(Block block, int ordered)
    {
        switch (block)
        {
            case Paragraph p: WriteParagraph(p, ordered); break;
            case TableBlock tb: WriteTable(tb); break;
            case ImageBlock ib when ib.RawBytes != null || ib.CachedBitmap != null:
                _body.Append(@"\pard ");
                WritePict(ib.RawBytes, ib.MimeType, ib.RawBytes == null ? ib.CachedBitmap : null, ib.Width, ib.Height, inline: false);
                _body.Append(@"\par").Append('\n');
                break;
            case DividerBlock:
                // A thin bottom border on an empty paragraph reads as a horizontal rule.
                _body.Append(@"\pard\brdrb\brdrs\brdrw10\brsp20 \par").Append('\n');
                break;
        }
    }

    // {\header …} / {\footer …} — the page chrome the editor draws in the margin bands.
    //
    // The footer carries the page number when the document asks for it, at a RIGHT TAB STOP on the content
    // edge, because that is how the editor draws it (footer text left, "3 / 12" right). Without the
    // explicit stop the number lands on whatever default tab the reader happens to have.
    private void WritePageChrome(StringBuilder sb, PageSetup? ps)
    {
        if (ps == null) return;
        bool hasHeader = !string.IsNullOrEmpty(ps.Header);
        bool hasFooter = !string.IsNullOrEmpty(ps.Footer) || ps.ShowPageNumbers;

        // Paper size and margins. Round 6 wrote the header/footer half of the page setup and left this
        // one out, so a document set to A4 arrived on whatever paper the reader defaults to (Letter in a
        // US install) and came back from our own reader as Continuous. Continuous has no paper to state,
        // so it says nothing and the reader keeps its default.
        if (ps.PageSize != Controls.RichEditorPageSize.Continuous)
        {
            var (w, h) = PageSetup.PaperDips(ps.PageSize, ps.Orientation);
            sb.Append($@"\paperw{(int)Math.Round(w * 15)}\paperh{(int)Math.Round(h * 15)}");
            // Margins are millimetres; RTF wants twips (1440 per inch).
            sb.Append($@"\margl{PageSetup.MmToTwips(ps.Margin.Left)}\margr{PageSetup.MmToTwips(ps.Margin.Right)}");
            sb.Append($@"\margt{PageSetup.MmToTwips(ps.Margin.Top)}\margb{PageSetup.MmToTwips(ps.Margin.Bottom)}");
            // \landscape is the document-level flag; PaperDips has already swapped the dimensions, so
            // this only tells the reader how to present the page setup it was given.
            if (ps.Orientation == Controls.RichEditorPageOrientation.Landscape) sb.Append(@"\landscape");
            // The same numbers again at SECTION level. Word reads the document-level ones above
            // (measured: PaperSize comes back wdPaperA4), but HWP reads only these — an A4 document
            // opened in HWP as Letter until they were here. Both are the same values by construction,
            // so there is nothing to keep in sync beyond this line.
            sb.Append($@"\sectd\pgwsxn{(int)Math.Round(w * 15)}\pghsxn{(int)Math.Round(h * 15)}");
            sb.Append($@"\marglsxn{PageSetup.MmToTwips(ps.Margin.Left)}\margrsxn{PageSetup.MmToTwips(ps.Margin.Right)}");
            sb.Append($@"\margtsxn{PageSetup.MmToTwips(ps.Margin.Top)}\margbsxn{PageSetup.MmToTwips(ps.Margin.Bottom)}");
            if (ps.Orientation == Controls.RichEditorPageOrientation.Landscape) sb.Append(@"\lndscpsxn");
            sb.Append('\n');
        }

        if (!hasHeader && !hasFooter) return;

        // The writer emits into _body; borrow it so WriteEscaped can be reused, then move the result.
        int mark = _body.Length;

        if (hasHeader)
        {
            _body.Append(@"{\header\pard\plain\ql ");
            WriteEscaped(ps.Header!);
            _body.Append(@"\par}").Append('\n');
        }
        if (hasFooter)
        {
            var (w, _) = PageSetup.PaperDips(ps.PageSize, ps.Orientation);
            int contentTwips = (int)Math.Round(w * 15) - PageSetup.MmToTwips(ps.Margin.Left) - PageSetup.MmToTwips(ps.Margin.Right);
            _body.Append(@"{\footer\pard\plain\ql");
            if (ps.ShowPageNumbers) _body.Append(@"\tqr\tx").Append(contentTwips);
            _body.Append(' ');
            if (!string.IsNullOrEmpty(ps.Footer)) WriteEscaped(ps.Footer!);
            // \chpgn is the current page; the total needs a field, which is what Word writes. This parser
            // reads both as "the document wanted page numbers" rather than as text.
            if (ps.ShowPageNumbers) _body.Append(@"\tab \chpgn / {\field{\*\fldinst NUMPAGES}{\fldrslt }}");
            _body.Append(@"\par}").Append('\n');
        }

        sb.Append(_body, mark, _body.Length - mark);
        _body.Length = mark;
    }

    // "\pard" + this paragraph's own properties.
    private void WriteParagraphProps(Paragraph p, int from = 0)
    {
        _body.Append(@"\pard");
        WriteParagraphPropsBody(p, from: from); // ends with the delimiter space for the last control word
    }

    // The properties themselves, without the \pard. Split out because a CELL paragraph opens with
    // `\pard\intbl` and never followed it with any of these — so a centred or indented paragraph inside a
    // table exported as neither, while the identical paragraph at the top level exported correctly. Not a
    // limitation of RTF: the top-level path has always written them, and the cell path simply never did.
    private void WriteParagraphPropsBody(Paragraph p, bool inCell = false, int from = 0)
    {
        // ALWAYS emit the alignment, including \ql for left. In the spec \pard resets alignment to left,
        // but HWP treats \pard as "back to the current defaults" and keeps a previously seen \qr — so a
        // single right-aligned paragraph turned every following one right-aligned on paste. Being explicit
        // costs 3 bytes per paragraph and removes the reader-dependent behaviour entirely.
        switch (p.TextAlignment)
        {
            case TextAlignment.Center: _body.Append(@"\qc"); break;
            case TextAlignment.Right: _body.Append(@"\qr"); break;
            case TextAlignment.Justify: _body.Append(@"\qj"); break;
            default: _body.Append(@"\ql"); break;
        }
        // A list item needs a real hanging indent, not just a marker followed by \tab. Without one the tab
        // lands on the reader's next DEFAULT tab stop — in HWP that is far to the right, so the text was
        // thrown across the line while the marker sat alone at the margin. \fi-360 hangs the marker, \li
        // puts the text at the gutter, \tx pins the tab there. This is what Word writes for its own lists.
        int indentTwips = Twips(p.Indent), textStart = indentTwips;
        if (p.IsListItem)
        {
            int gutter = RtfDocumentFormatter.ListGutterTwips(p.ListLevel);
            textStart += gutter;
            _body.Append($@"\fi-360\li{textStart}\tx{gutter}");
        }
        else _body.Append($@"\li{indentTwips}");
        // From the margin, where the model's are from the text start.
        foreach (var t in p.TabStops)
        {
            _body.Append(t.Alignment switch
            {
                TabAlignment.Center => @"\tqc", TabAlignment.Right => @"\tqr", TabAlignment.Decimal => @"\tqdec", _ => ""
            });
            _body.Append(t.Leader switch
            {
                TabLeader.Dot => @"\tldot", TabLeader.Hyphen => @"\tlhyph", TabLeader.Underline => @"\tlul", _ => ""
            });
            _body.Append($@"\tx{textStart + Twips(t.Position)}");
        }
        // Right margin and the spacing before and after (1.5.0). Stated when they are 0 as well, as Word does and for the
        // reason the alignment is: the paragraph before had them, and a reader may keep them over the \pard.
        _body.Append($@"\ri{Twips(p.MarginRight)}\sb{Twips(p.MarginTop)}\sa{Twips(p.MarginBottom)}");
        // Word lists it as a heading. The look is on the runs, as in the editor.
        if (HeadingStyle.IsHeading(p.HeadingLevel)) _body.Append($@"\outlinelevel{p.HeadingLevel - 1}");
        // A quote's bar (3 px wide, 10 px left of the text) is a left border: Word draws one there too, outside the
        // indent. In a cell it has the cell's own margin to stand in (\trgaph), as in the editor: farther out Word shows
        // none. That it is a quote, and not a border, only {\*\arquote} says; see the end of this method.
        if (p.IsQuote) _body.Append($@"\brdrl\brdrs\brdrw45\brsp{(inCell ? 40 : 105)}\brdrcf{ColorIndex(QuoteBar)}");
        // Line spacing: proportional = \slmult1, absolute = negative twips ("exactly") with \slmult0.
        // LineSpacing is HWP's ratio of the font size while \slmult is Word's multiple of the natural line
        // (≈1.2 × the size), so N = ratio × 240 / 1.2 = ratio × 200. An unset paragraph is drawn at the HWP
        // default 160%, so that is stated (\sl320) — saying nothing means the reader's default, Word's being
        // single — and tagged so this reader restores "unset" (ported from the WinUI peer).
        bool defaulted = false;
        if (!double.IsNaN(p.LineSpacing) && p.LineSpacing > 0)
            _body.Append($@"\sl{(int)Math.Round(p.LineSpacing * 200)}\slmult1");
        else if (!double.IsNaN(p.LineHeight) && p.LineHeight > 0)
            _body.Append($@"\sl-{(int)Math.Round(p.LineHeight * 15)}\slmult0");
        else { _body.Append(@"\sl320\slmult1"); defaulted = true; }
        PlanSpacing(p, from, defaulted);
        // Paragraph background shading (\cbpat, read back by the parser). blackIsDefault: false so a black fill is kept.
        int pbg = ColorIndex(p.Background, blackIsDefault: false);
        if (pbg > 0) _body.Append($@"\cbpat{pbg}");
        // The delimiter for the last control word goes BEFORE the tag: a space after a group's `}` would be
        // content (the WinUI peer's first version showed it as a leading space in the paragraph).
        _body.Append(' ');
        if (defaulted && _spaced == null) _body.Append(@"{\*\arsl}");
        if (p.IsQuote) _body.Append(@"{\*\arquote}");
    }

    // Hangul puts its own percent of the font size in \slmult1, where Word means a multiple of the font's line, and reads it so:
    // our 160 % (320) was 133 % there. Both can be told. What is given in a group ends with it, by the specification and in
    // Word; Hangul keeps it for the paragraph, if it is on text that follows text outside any group. So the first run goes
    // out without its group and Hangul's number goes into the last one's; a paragraph of one run is cut before its last
    // character. (Measured, Hangul 2024 and Word 16, 2026-12-25.) An empty paragraph has nothing to put it on.
    private Run? _bare, _spaced; // the run that goes out without a group, and the one with Hangul's spacing; may be the same
    private int _hangulSl, _wordSl;
    private bool _unset;         // the paragraph's spacing is the default: {\*\arsl} follows, after the last \sl there is

    // `from`: the first inline of what is being written, a table on the line having ended the paragraph for RTF.
    private void PlanSpacing(Paragraph p, int from, bool defaulted)
    {
        (_bare, _spaced, _unset) = (null, null, defaulted);
        if (!defaulted && !(p.LineSpacing > 0)) return;
        _hangulSl = (int)Math.Round((defaulted ? 1.6 : p.LineSpacing) * 240);
        _wordSl = (int)Math.Round(p.LineSpacing * 200);
        for (int i = from; i < p.Inlines.Count && p.Inlines[i] is not InlineTable; i++)
            if (p.Inlines[i] is Run { Text.Length: > 0 } r)
            {
                if (LinkOf(r) == null && BareLength(r.Text!, all: true) > 0) _bare ??= r;
                _spaced = r;
            }
        if (from == 0 && p.ListType != ListKind.None) _bare = null; // the marker is text outside a group
        else if (_bare == null || (_bare == _spaced && BareLength(_bare.Text!, all: false) == 0)) _bare = _spaced = null;
    }

    // How much of a run goes out without a group: all of it, or all but its last character. No line break at the end of
    // that: after one Hangul starts over, and there is no text before the group.
    private static int BareLength(string text, bool all)
    {
        int i = text.Length;
        if (!all)
        {
            i--;
            while (i > 0 && text[i] <= ' ') i--;
            if (i > 0 && char.IsLowSurrogate(text[i])) i--;
        }
        while (i > 0 && text[i - 1] is ('\n' or '\r')) i--;
        return i;
    }

    private static string? LinkOf(Run r) => string.IsNullOrEmpty(r.NavigateUri) ? null : HtmlDocumentFormatter.SafeHref(r.NavigateUri);

    private static readonly IBrush QuoteBar = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromRgb(192, 192, 192)); // the editor's

    // A length in twips, rounded: cut off, some sizes lost a twip at every save. RTF has none below 0, and a host's model
    // need not hold a number. The bound leaves room for what is added to it.
    private static int Twips(double px) => double.IsNaN(px) ? 0 : (int)Math.Round(Math.Clamp(px * 15, 0, int.MaxValue / 4));

    // A list item's marker. It used to go out as BARE TEXT followed by \tab — the comment here called that
    // a deliberate trade-off ("our parser treats it as text"), but the cost was not only cosmetic: the
    // glyph became part of the document's CONTENT on the way back in. A bulleted item reopened as the
    // plain text "•\t항목", list gone, bullet now part of what the user typed, and saving again kept it.
    //
    // No round-trip test could see it, because the result is PERFECTLY IDEMPOTENT: cycle 2 reads back
    // exactly what cycle 1 produced, since the marker is only written for a paragraph that still has a
    // ListType and this one no longer has one.
    //
    // The fix keeps the literal text — that is what every other reader renders, and the standard
    // {\pntext}{\*\pn} pair is NOT a substitute: HWP skips both and then shows no marker at all (measured
    // on the WinUI peer against a real HWP paste). Instead an ignorable tag in front of it says "the text
    // up to the next \tab is the marker, not content", which only this reader acts on. The tag's parameter
    // carries the exact marker style, and {\*\arlvl} carries the nesting level — so ListLevel, which RTF
    // has no standard place for, survives too.
    private void WriteListMarker(Paragraph p, int ordered)
    {
        // \plain: the marker stands outside any group, and Hangul drew the shading of an earlier paragraph behind it.
        _body.Append(@"\plain{\*\arlvl").Append(Math.Clamp(p.ListLevel, 0, 8)).Append('}');
        _body.Append(p.ListType == ListKind.Bullet ? @"{\*\armkb" : @"{\*\armkn")
             .Append(RtfDocumentFormatter.MarkerCode(p.ListMarker)).Append('}');
        WriteEscaped(Controls.RichEditor.ListMarkerText(p.ListType, p.ListMarker, ordered));
        _body.Append(@"\tab ");
    }

    private void WriteParagraph(Paragraph p, int ordered)
    {
        WriteParagraphProps(p);

        if (p.ListType != ListKind.None) WriteListMarker(p, ordered);

        for (int i = 0; i < p.Inlines.Count; i++)
        {
            var inline = p.Inlines[i];
            // RTF has no inline table, so one splits its host paragraph: the text before it, then the
            // table as a block-level one, then the rest as a fresh paragraph. Word/HWP show the same
            // content in the same order; only the "inside the line" placement is lost (our own .flow and
            // HTML keep it).
            if (inline is InlineTable it)
            {
                _body.Append(@"\par").Append('\n');
                // Ours, and deliberately an ignorable destination: RTF has no inline table, so the
                // grid still goes out as a block-level table that every other reader shows exactly as
                // before ({\*\...} groups are skipped by definition). Our own reader sees the marker
                // and puts the table back on the text line, so RTF joins .flow/JSON/HTML in
                // round-tripping an inline table through our own save/load.
                _body.Append(@"{\*\arinline}");
                WriteTable(it.Table);
                WriteParagraphProps(p, i + 1); // what follows the table is still this paragraph, to other readers too
                continue;
            }
            WriteInline(inline);
        }
        _body.Append(@"\par").Append('\n');
    }

    private void WriteInline(Inline inline)
    {
        if (inline is Run r && !string.IsNullOrEmpty(r.Text)) WriteRun(r);
        else if (inline is InlineImage img && (img.RawBytes != null || img.CachedBitmap != null))
            WritePict(img.RawBytes, img.MimeType, img.RawBytes == null ? img.CachedBitmap : null, img.Width, img.Height, inline: true);
    }

    // A heading's bold and size are on its runs (HeadingStyle), so a run is written as it is. This used to add
    // \b to every heading run and the heading size to unsized ones, mirroring the renderer that forced them —
    // which would now re-bold heading text the user un-bolded.
    private void WriteRun(Run r)
    {
        // Hyperlink as a real field: {\field{\*\fldinst{HYPERLINK "url"}}{\fldrslt {...}}} — Word/HWP then keep the
        // target address (the bare \ul form only looked like a link). From the WinUI port.
        // A script link does not leave, whatever put it in the document — the HTML writer's rule — and a quote would end the
        // field's address early (Word reads what follows as switches; this reader cut the address there). 2026-11-08.
        // A backslash is an escape there, before RTF's own: Word read C:\docs\a.docx as "docsa.docx" beside the document.
        // One that is the address's only one and its first stays one (RtfParser.FieldWord).
        string? href = LinkOf(r);
        if (href?.LastIndexOf('\\') > 0) href = href.Replace(@"\", @"\\");
        bool link = href != null;
        string text = r.Text!;
        if (r == _bare) // see PlanSpacing
        {
            int cut = BareLength(text, all: r != _spaced);
            WriteFormat(r, link);
            WriteEscaped(text[..cut]);
            _body.Append(@"\plain"); // what comes next is a group or a control word
            if (cut == text.Length) return;
            text = text[cut..];
        }
        if (link)
            _body.Append(@"{\field{\*\fldinst{HYPERLINK """).Append(EscapeText(href!.Replace("\"", "%22"))).Append("\"}}{\\fldrslt ");
        // The underline below is the link's look, not the run's own (another reader sees no difference).
        if (link && !RunDecorations.Has(r.TextDecorations, TextDecorationLocation.Underline)) _body.Append(@"{\*\arnoul}");
        _body.Append('{');
        if (r == _spaced) _body.Append(@"\sl").Append(_hangulSl).Append(@"\slmult1");
        WriteFormat(r, link);
        WriteEscaped(text);
        _body.Append('}');
        if (link) _body.Append("}}");
        if (r != _spaced) return;
        // This editor up to 1.4.1 takes the last there is for the paragraph's, whatever group it is in, one to skip as well: the
        // paragraph's own once more, in a group that everything else skips. (A plain one Hangul reads before a \cell.)
        if (_unset) _body.Append(@"{\*\arsl}");
        else _body.Append(@"{\*\arpsl\sl").Append(_wordSl).Append(@"\slmult1}");
    }

    private void WriteFormat(Run r, bool link)
    {
        // Bold is one bit here: SemiBold and up (600+), as on the WinUI control — ExtraBold/Black went out not bold (2026-11-09).
        if ((int)r.FontWeight >= 600) _body.Append(@"\b");
        if (r.FontStyle != FontStyle.Normal) _body.Append(@"\i");
        if (RunDecorations.Has(r.TextDecorations, TextDecorationLocation.Underline) || link) _body.Append(@"\ul");
        if (RunDecorations.Has(r.TextDecorations, TextDecorationLocation.Strikethrough)) _body.Append(@"\strike");
        int f = FontIndex(r.FontFamily);
        if (f > 0) _body.Append($@"\f{f}");
        double size = r.FontSize <= 0 ? 10 : r.FontSize; // pt; body default
        _body.Append($@"\fs{(int)Math.Round(size * 2)}"); // \fs is half-points; model size is already pt
        int c = ColorIndex(r.Foreground);
        if (c > 0) _body.Append($@"\cf{c}");
        int hb = ColorIndex(r.Background, blackIsDefault: false);
        if (hb > 0) _body.Append(IsWordHighlight(_colors[hb - 1]) ? $@"\highlight{hb}" : $@"\chshdng0\chcbpat{hb}");
        _body.Append(' ');
    }

    // Word has sixteen highlight colours and draws \highlight in the nearest: orange was yellow there, a light grey white. Any
    // other colour is shading, which Word and Hangul draw as it is and Hangul writes itself (measured 2026-12-25). The sixteen
    // stay a highlight: Word's pen takes it off again, and it is all that RichEdit (WordPad) and this editor up to 1.4.1 read.
    private static bool IsWordHighlight(Color c)
    {
        static bool Of(Color c, byte on) => (c.R == 0 || c.R == on) && (c.G == 0 || c.G == on) && (c.B == 0 || c.B == on);
        return Of(c, 255) || Of(c, 128) || (c.R == 192 && c.G == 192 && c.B == 192);
    }

    // `depth` is the RTF table nesting level (\itap): 1 for a top-level table, 2+ for a table inside a
    // cell, which RTF writes with \nestcell/\nestrow instead of \cell/\row.
    private void WriteTable(TableBlock tb, int depth = 1)
    {
        var anchors = Anchors(tb);
        // Cumulative right cell boundaries in twips, rounded from the running sum: a column dragged to 100.7px is not cut to
        // 100. No column is nothing wide (two \cellx at one place are one edge to a reader, and the cell between them is gone).
        var edge = new int[tb.Columns];
        double sum = 0;
        for (int col = 0; col < tb.Columns; col++)
        {
            sum += col < tb.ColumnWidths.Count ? tb.ColumnWidths[col] : 100;
            edge[col] = Math.Max((int)Math.Round(Math.Min(sum * 15, int.MaxValue / 2)), (col == 0 ? 0 : edge[col - 1]) + 1);
        }
        string exact = ExactWidths(tb, edge);
        for (int row = 0; row < tb.Rows; row++)
        {
            var rowDef = new StringBuilder();
            rowDef.Append(@"\trowd");
            if (depth > 1) rowDef.Append($@"\itap{depth}");
            // \trgaph: the margin inside a cell, which Word otherwise makes none (a quote's bar stands in it). \trrh: at
            // least so high, as the model means it. \trleft: the table's indent; the \cellx below count from the margin.
            int left = Twips(tb.Indent), height = row < tb.RowHeights.Count ? Twips(tb.RowHeights[row]) : 0;
            rowDef.Append(@"\trgaph108");
            if (height > 0) rowDef.Append(@"\trrh").Append(height);
            rowDef.Append(@"\trleft").Append(left);
            // The width as it stands: Word otherwise fits a pasted table to its text column. (The WinUI control's.)
            rowDef.Append(@"\trautofit0\trftsWidth3\trwWidth").Append(tb.Columns > 0 ? edge[^1] : 0);

            // A horizontal merge is spelled by GEOMETRY: the merged cell gets one \cellx at the right
            // edge of the whole span and the columns it covers get no boundary and no \cell of their
            // own. \clmgf/\clmrg was the other spelling and Word does not honour it — measured against
            // Word 16, it collapses the \clmgf cell to zero width and leaves the visible cell EMPTY, so
            // a merged heading disappeared. Vertical merges keep their flags: those Word does honour.
            var written = new List<int>();
            for (int col = 0; col < tb.Columns; col++)
            {
                bool covered = tb.IsCovered(row, col);
                var (ar, ac) = anchors[row, col];
                // Every column the merge covers except the one it starts at in THIS row: no boundary.
                // A vertical continuation still writes its cell (its anchor is in a row above), which is
                // why the test is the anchor's COLUMN, not its row.
                if (covered && ac != col) continue;
                written.Add(col);

                var (cs, rs) = tb.SpanOf(ar, ac);   // the anchor's spans govern this cell
                if (rs > 1 && !covered) rowDef.Append(@"\clvmgf");
                else if (covered && ar != row) rowDef.Append(@"\clvmrg");
                // Vertical alignment. Top is the RTF default, so it is left unwritten.
                switch (tb.Cells[ar][ac].VerticalAlignment)
                {
                    case CellVerticalAlignment.Center: rowDef.Append(@"\clvertalc"); break;
                    case CellVerticalAlignment.Bottom: rowDef.Append(@"\clvertalb"); break;
                }
                // Cell shading uses the colour table, like text colour. blackIsDefault: false so #000000 shading is emitted.
                int bg = ColorIndex(tb.Cells[ar][ac].Background, blackIsDefault: false);
                if (bg > 0) rowDef.Append($@"\clcbpat{bg}");
                // Cell borders. Without these Word and HWP draw the grid with NO lines at all — the
                // table is there and selectable, but invisible, so an exported document does not look
                // like the one on screen. The editor draws a plain single border, so emit that.
                if (tb.HasBorders)
                    rowDef.Append(@"\clbrdrt\brdrs\brdrw10\clbrdrl\brdrs\brdrw10")
                          .Append(@"\clbrdrb\brdrs\brdrw10\clbrdrr\brdrs\brdrw10");

                rowDef.Append($@"\cellx{left + edge[Math.Min(col + Math.Max(cs, 1) - 1, tb.Columns - 1)]}");
            }

            // A nested row's definition follows its cells, wrapped in an ignorable group; a top-level
            // row's precedes them. \pard first, as the WinUI control: a table that came first of all was lines of text in Hangul.
            if (depth == 1) _body.Append(@"\pard").Append(rowDef);
            foreach (int col in written)
            {
                _body.Append(@"\pard\intbl");
                if (depth > 1) _body.Append($@"\itap{depth}");
                _body.Append(' ');
                if (row == 0 && col == 0) _body.Append(exact); // in the cell: Hangul minds what stands around a \trowd
                WriteCellContent(tb.Cells[row][col], depth);
                _body.Append(depth == 1 ? @"\cell" : @"\nestcell");
            }
            // The definition again right before \row, as Word writes it: strict readers — HWP among them — need it in
            // scope at \row, and without it HWP dropped the table and pasted the cells as plain lines (2026-11-09, as the
            // WinUI control). This reader reads the repeat as a no-op (StartRow keeps the row being built).
            if (depth == 1)
                _body.Append(rowDef).Append(@"\row").Append('\n');
            else
                // \nesttableprops is ignorable: a reader that doesn't do nested tables still sees the
                // cell text (ours flattens it into the parent cell), which is why this can't corrupt a
                // document. \nonesttables carries the same fallback for very old readers.
                _body.Append(@"{\*\nesttableprops").Append(rowDef).Append(@"\nestrow}{\nonesttables\par}").Append('\n');
        }
        // \plain too: what the last cell left does not reach the text after the table, and to Hangul \pard alone does not start
        // over there (the next paragraph had the line spacing of the one above the table).
        if (depth == 1) _body.Append(@"\pard\plain").Append('\n');
    }

    // The widths themselves, when twips do not say them, for this reader alone: {\*\arcw 100.7 33.35}.
    private static string ExactWidths(TableBlock tb, int[] edge)
    {
        bool same = true;
        for (int c = 0; c < tb.Columns && c < tb.ColumnWidths.Count; c++) same &= (edge[c] - (c == 0 ? 0 : edge[c - 1])) / 15.0 == tb.ColumnWidths[c];
        if (same) return "";
        var s = new StringBuilder(@"{\*\arcw");
        for (int c = 0; c < tb.Columns; c++) s.Append(' ').Append((c < tb.ColumnWidths.Count ? tb.ColumnWidths[c] : 100).ToString("R", CultureInfo.InvariantCulture));
        return s.Append('}').ToString();
    }

    // TableBlock.AnchorOf for every position at once. It looks for the anchor through the merged area, and asked for each
    // position of one merge of 90 x 500 it took three seconds.
    private static (int r, int c)[,] Anchors(TableBlock tb)
    {
        var at = new (int r, int c)[tb.Rows, tb.Columns];
        for (int r = 0; r < tb.Rows; r++)
            for (int c = 0; c < tb.Columns; c++) at[r, c] = (r, c);
        foreach (var (r, c, _) in tb.LogicalCells())
        {
            var (cs, rs) = tb.SpanOf(r, c);
            for (int y = r; y < Math.Min(tb.Rows, r + rs); y++)
                for (int x = c; x < Math.Min(tb.Columns, c + cs); x++)
                    if (tb.IsCovered(y, x)) at[y, x] = (r, c);
        }
        return at;
    }

    // Everything a cell can hold: several paragraphs (separated by \par), block images, dividers, and
    // tables — nested ones and the inline tables living in a cell paragraph, both written one \itap
    // deeper. It ends at this cell's own depth, in its last paragraph: a \pard before \cell took that one's properties.
    private void WriteCellContent(TableCell cell, int depth)
    {
        bool first = true;

        // A nested table leaves \itap at ITS depth and consumes the paragraph properties. Anything this
        // cell writes afterwards has to re-open the cell's own level first, or Word books that text into
        // the deeper table and drops it (a paragraph after a nested table vanished entirely).
        // `resume`: the paragraph whose text goes on after the table — \pard threw its properties away.
        void ReopenCell(Paragraph? resume = null, int from = 0)
        {
            _body.Append(@"\pard\intbl");
            if (depth > 1) _body.Append($@"\itap{depth}");
            if (resume != null) WriteParagraphPropsBody(resume, inCell: true, from); // ends with its own delimiter space
            else _body.Append(' ');
            // A fresh paragraph is now open at this cell's level, so the next block writes straight
            // into it rather than prefixing another \par (which would leave a blank line).
            first = true;
        }
        // Terminate whatever this cell has written so far before descending into a nested table.
        // Without it the preceding paragraph's text is not closed and Word glues it onto the first
        // nested cell ("...형제 문단)중첩1").
        // Right after another table too (nothing in the paragraph, and it is not the cell's first): rows after rows are one
        // table to every reader, and two on one line of the cell came back as one (1.5.0).
        bool hadTable = false;
        void WriteNested(TableBlock table)
        {
            if (!first || hadTable) _body.Append(@"\par ");
            WriteTable(table, depth + 1);
            hadTable = true;
        }
        // A block after the cell's first: the paragraph before it ends and its properties with it, so a list item's hanging
        // indent or shading does not leak into the next paragraph. The one a table left open (ReopenCell) has the
        // properties of the line the table was on, and nothing in it to end.
        void NextBlock()
        {
            if (!first) _body.Append(@"\par ");
            if (!first || hadTable)
            {
                _body.Append(@"\pard\intbl");
                if (depth > 1) _body.Append($@"\itap{depth}");
            }
            first = false;
        }
        // A picture or divider: its line does not take that paragraph's alignment or list along.
        void NextLine()
        {
            bool opens = !first || hadTable;
            NextBlock();
            if (opens) _body.Append(' ');
        }

        var numbering = new ListNumbering(); // a cell counts on its own, as the render does
        foreach (var blk in cell.Blocks)
        {
            if (blk is not Paragraph) numbering.Reset();
            if (blk is Paragraph cpara)
            {
                NextBlock();
                // This paragraph's OWN alignment and indent. The cell prelude opens with `\pard\intbl` and
                // wrote none of them, so every cell paragraph exported as left-aligned and un-indented no
                // matter what it was — while the identical paragraph at the top level exported correctly.
                WriteParagraphPropsBody(cpara, inCell: true);
                int ordered = numbering.Next(cpara);
                if (cpara.ListType != ListKind.None) WriteListMarker(cpara, ordered);
                for (int i = 0; i < cpara.Inlines.Count; i++)
                {
                    var inline = cpara.Inlines[i];
                    if (inline is InlineTable it)
                    {
                        WriteNested(it.Table);
                        ReopenCell(cpara, i + 1); // the rest of this paragraph belongs to THIS cell, not the inner table
                        continue;
                    }
                    int length = _body.Length;
                    WriteInline(inline);
                    // Written after a table on the line as well: the next paragraph of the cell was joined to it (1.5.0).
                    if (_body.Length > length) first = false;
                }
            }
            else if (blk is TableBlock nested)
            {
                WriteNested(nested);
                ReopenCell();
            }
            else if (blk is ImageBlock cib && (cib.RawBytes != null || cib.CachedBitmap != null))
            {
                NextLine();
                WritePict(cib.RawBytes, cib.MimeType, cib.RawBytes == null ? cib.CachedBitmap : null, cib.Width, cib.Height, inline: false);
            }
            else if (blk is DividerBlock)
            {
                // No per-cell rule, as on the WinUI control (2026-11-09): written as a bottom border with no \pard after it,
                // the border could run on into the cell's next paragraphs in Word, and this reader ignores borders in a
                // cell anyway. The break keeps the blocks apart.
                NextLine();
            }
        }
    }

    // {\*\shppict{\pict ...}} — the modern wrapper our parser un-skips; bytes go out as hex, size in twips.
    // `bmp` is the fallback for an image built from a Bitmap rather than from encoded bytes (the public
    // ImageBlock.Image / InlineImage.Image setter clears RawBytes): such a picture used to be dropped
    // from the RTF without a word. PNG-encoded here, the same way HTML and JSON export handle it.
    private void WritePict(byte[]? bytes, string? mime, Avalonia.Media.Imaging.Bitmap? bmp, double w, double h, bool inline)
    {
        if (bytes == null)
        {
            if (bmp == null) return;
            try
            {
                using var ms = new System.IO.MemoryStream();
                bmp.Save(ms, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                bytes = ms.ToArray();
            }
            catch (Exception ex) { RichEditorDiagnostics.Report(ex); return; }
            mime = "image/png";
        }
        // Ours: which the picture was, ahead of the \pict other readers see. The reader otherwise goes by size (under 64
        // px = inline), so an enlarged inline picture came back a block and a small block came back inline.
        _body.Append(inline ? @"{\*\arpicinl}" : @"{\*\arpicblk}");
        _body.Append(@"{\*\shppict{\pict");
        _body.Append(mime != null && mime.Contains("jpeg", StringComparison.OrdinalIgnoreCase) ? @"\jpegblip" : @"\pngblip");
        // Rounded: cut off, a picture could lose a twip at every save (499 / 15 * 15 is 498.99… for some sizes).
        if (w > 0) _body.Append($@"\picwgoal{Math.Max(1, (int)Math.Round(w * 15))}");
        if (h > 0) _body.Append($@"\pichgoal{Math.Max(1, (int)Math.Round(h * 15))}");
        _body.Append(' ');
        // Byte-at-a-time `b.ToString("x2")` allocated one string PER BYTE — a 5 MB picture put five
        // million of them through Gen0 for an export that is otherwise allocation-light. Converted a
        // chunk at a time into a stack buffer instead: no per-byte string, and no single 10 MB char
        // array either (which is what converting the whole thing at once would cost). Same lowercase
        // hex, so the bytes written are identical.
        Span<char> hex = stackalloc char[2 * HexChunk];
        for (int off = 0; off < bytes.Length; off += HexChunk)
        {
            int n = Math.Min(HexChunk, bytes.Length - off);
            Convert.TryToHexStringLower(bytes.AsSpan(off, n), hex, out int written);
            _body.Append(hex[..written]);
        }
        _body.Append("}}");
    }

    private const int HexChunk = 512; // bytes per conversion pass (1 KB of stack for the chars)

    private int FontIndex(string? family)
    {
        if (string.IsNullOrEmpty(family)) return 0;
        if (_fontIndex.TryGetValue(family, out var i)) return i;
        i = _fonts.Count;
        _fonts.Add(family);
        _fontIndex[family] = i;
        return i;
    }

    private int ColorIndex(IBrush? brush, bool blackIsDefault = true)
    {
        if (brush is not ISolidColorBrush s) return 0;
        var col = s.Color;
        // RTF colours have no alpha: a translucent one goes as it looks on white. (Dropped, a faint grey was a black fill.)
        if (col.A == 0 && !blackIsDefault) return 0; // a clear fill is none
        if (col.A is > 0 and < 255)
        {
            byte OnWhite(byte v) => (byte)Math.Round(255 + (v - 255) * (col.A / 255.0));
            col = Color.FromArgb(255, OnWhite(col.R), OnWhite(col.G), OnWhite(col.B));
        }
        // Black is the default text colour — no \cf needed (keeps the output clean and matches the model
        // default where a null foreground also renders black). Highlights pass blackIsDefault: false — index 0
        // means "no highlight" there, so a black highlight must get a real colour-table entry.
        if (blackIsDefault && col.R == 0 && col.G == 0 && col.B == 0) return 0;
        uint key = ((uint)col.R << 16) | ((uint)col.G << 8) | col.B;
        if (_colorIndex.TryGetValue(key, out var i)) return i;
        _colors.Add(col);
        i = _colors.Count; // 1-based: \colortbl entry 0 is the auto colour
        _colorIndex[key] = i;
        return i;
    }

    private void WriteEscaped(string text) => _body.Append(EscapeText(text));

    // Escapes RTF specials and emits non-ASCII as \uN? (signed 16-bit, per UTF-16 code unit — surrogate
    // pairs come out as two \u, which readers recombine). Soft '\n' becomes \line.
    private static string EscapeText(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char ch in text)
        {
            if (ch == '\\' || ch == '{' || ch == '}') sb.Append('\\').Append(ch);
            else if (ch == '\n') sb.Append(@"\line ");
            else if (ch == '\r') { /* skip */ }
            else if (ch < 128) sb.Append(ch);
            else { int code = ch > 0x7FFF ? ch - 0x10000 : ch; sb.Append(@"\u").Append(code.ToString(CultureInfo.InvariantCulture)).Append('?'); }
        }
        return sb.ToString();
    }
}

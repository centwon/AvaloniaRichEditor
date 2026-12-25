using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Formatters;

/// <summary>
/// Parses a practical subset of RTF — the "Rich Text Format" both Word and the Korean HWP put on
/// the clipboard — into a <see cref="FlowDocument"/>: paragraphs, bold/italic/underline/strike,
/// font size, foreground colour, embedded images (<c>\pict</c> PNG/JPEG, bytes carried inline), and
/// simple tables (<c>\trowd…\cell…\row</c>). Unlike Word's CF_HTML (which references temp files for
/// images), RTF embeds the image bytes, so nothing is lost. Zero external dependencies beyond a
/// code-page provider for CJK text (<c>\'hh</c> bytes are decoded with the document's <c>\ansicpg</c>).
/// <para>Writing covers more than reading, because that is what other applications consume: merged cells
/// (<c>\clmgf</c>/<c>\clmrg</c>, <c>\clvmgf</c>/<c>\clvmrg</c>), per-cell shading (<c>\clcbpat</c>),
/// everything a cell holds (several paragraphs, images, dividers, list markers), and tables nested in a
/// cell (<c>\nestcell</c>/<c>\nestrow</c>, read back as a real nested table). An
/// <see cref="InlineTable"/> has no RTF equivalent, so it is written as a
/// block-level table that splits its host paragraph — the content and its order survive, the in-line
/// placement does not (use <c>.flow</c>/JSON or HTML to keep that).</para>
/// <para>A heading is its outline level (<c>\outlinelevel</c>), as in Word's files. A quote has no RTF of its own: it goes
/// out as a left border, with an ignorable <c>{\*\arquote}</c> that this reader knows it by.</para>
/// </summary>
public static class RtfDocumentFormatter
{
    // The left gutter a list item at this nesting level gets, in twips. One place, because the writer adds
    // it to \li and the reader subtracts the same amount back out — if these two ever disagree, a list
    // item's indent grows or shrinks on every save.
    internal static int ListGutterTwips(int level) => 720 * (Math.Clamp(level, 0, 8) + 1);

    // Marker style <-> wire code for {\*\armkb|armkn}, spelled out in BOTH directions on purpose: a cast
    // would tie the RTF we write to the enum's declaration order, so inserting a style would silently
    // change the format.
    internal static int MarkerCode(ListMarkerStyle s) => s switch
    {
        ListMarkerStyle.Disc => 1,
        ListMarkerStyle.Circle => 2,
        ListMarkerStyle.Square => 3,
        ListMarkerStyle.Dash => 4,
        ListMarkerStyle.Decimal => 5,
        ListMarkerStyle.DecimalParen => 6,
        ListMarkerStyle.LowerAlpha => 7,
        ListMarkerStyle.UpperAlpha => 8,
        ListMarkerStyle.LowerRoman => 9,
        _ => 0,
    };

    internal static ListMarkerStyle MarkerFromCode(int c) => c switch
    {
        1 => ListMarkerStyle.Disc,
        2 => ListMarkerStyle.Circle,
        3 => ListMarkerStyle.Square,
        4 => ListMarkerStyle.Dash,
        5 => ListMarkerStyle.Decimal,
        6 => ListMarkerStyle.DecimalParen,
        7 => ListMarkerStyle.LowerAlpha,
        8 => ListMarkerStyle.UpperAlpha,
        9 => ListMarkerStyle.LowerRoman,
        _ => ListMarkerStyle.Default,
    };

    static RtfDocumentFormatter()
    {
        // CP949 (Korean), Shift-JIS, GB2312 etc. aren't in .NET's default set — register them so
        // \'hh runs from HWP/Word decode correctly.
        try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
    }

    /// <summary>True if <paramref name="text"/> starts with the RTF signature.</summary>
    public static bool LooksLikeRtf(string? text)
        => text != null && text.TrimStart().StartsWith(@"{\rtf", StringComparison.Ordinal);

    /// <summary>Parses an RTF string into a <see cref="FlowDocument"/> (empty document on failure).
    /// <para>Failure is indistinguishable from a genuinely empty document here. Callers that would
    /// REPLACE open content with the result — loading a file, not pasting a fragment — must use
    /// <see cref="TryParse"/> instead, or a damaged file silently blanks the document and the next
    /// save writes that blank over the original.</para></summary>
    public static FlowDocument Parse(string rtf)
    {
        // Deliberately NOT TryParse: this path is for pasting a fragment, where whatever was readable is
        // better than nothing, and a truncated clipboard flavour should still contribute its text. The
        // strictness that protects an open document belongs only to TryParse.
        try { return Controls.RichEditor.NormalizeLineBreaks(new RtfParser(rtf).Run()); }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); return new FlowDocument(); }
    }

    /// <summary>Parses an RTF string, reporting whether it succeeded. Returns <see langword="false"/>
    /// only when the RTF is damaged badly enough to abort the parse; a well-formed but empty document
    /// is a success. On failure <paramref name="document"/> is an empty document (matching
    /// <see cref="Parse"/>) and <paramref name="error"/> describes the fault.
    /// <para>This is the safe entry point for anything that replaces open content — it is the RTF
    /// counterpart of the exception <see cref="DocumentSerializer.Deserialize"/> throws for damaged
    /// JSON. A parse that aborts part-way reports failure rather than returning what it had read so
    /// far: truncated content that LOOKS like a document is the outcome most likely to be saved over
    /// the original by a host that cannot tell it is incomplete.</para></summary>
    public static bool TryParse(string rtf, out FlowDocument document, out string? error)
    {
        try
        {
            var parser = new RtfParser(rtf);
            var parsed = Controls.RichEditor.NormalizeLineBreaks(parser.Run());
            // Truncation is the common damage — a half-copied file, a cut-short download — and it does
            // not throw: the reader just runs out of input and finalizes what it has. That looked like a
            // clean parse of a SHORTER document, so LoadRtf replaced the open one with it and the next
            // save wrote the shorter version over the original. Unclosed groups are the giveaway, and
            // until this check the only damage actually detected was input that ABORTS the parse (a
            // numeric overflow, say) — which is what the fixture in DamagedRtfTests happens to be.
            if (parser.UnclosedGroups > 0)
            {
                document = new FlowDocument();
                error = $"The RTF ends inside {parser.UnclosedGroups} unclosed group(s); the file is truncated.";
                return false;
            }
            document = parsed;
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            // Also reported to RichEditorDiagnostics: Parse() discards `error`, so without this a paste
            // that fell back to plain text would be invisible to a host watching only the fault channel.
            RichEditorDiagnostics.Report(ex);
            document = new FlowDocument();
            error = $"{ex.GetType().Name}: {ex.Message}";
            return false;
        }
    }

    /// <summary>Serializes a <see cref="FlowDocument"/> to an RTF string (the inverse of <see cref="Parse"/>):
    /// paragraphs, runs (bold/italic/underline/strike, size, colour, font family), alignment, indent and margins,
    /// headings, quotes, lists (as literal markers), tables with their row heights, and embedded PNG/JPEG images. Non-ASCII
    /// text is emitted as <c>\u</c> escapes, so the output is code-page independent and reads in Word/HWP/WordPad.</summary>
    public static string Write(FlowDocument document) => new RtfWriter().Build(document);
}

// One pass over the RTF char stream. Group state (character formatting + the active "destination")
// is pushed on '{' and popped on '}', so nested formatting restores correctly. Normal text is
// buffered as bytes and decoded with the document code page so multi-byte CJK characters (which
// span several \'hh) come out whole.
internal sealed class RtfParser
{
    private readonly string _s;
    private int _i;

    private enum Dest { Normal, Skip, ColorTable, Pict, PageChrome, FieldInst, FontTable, ListText, NestProps, ListTable, LevelText, ListOverrides, ShapeName, ShapeValue }

    private struct State
    {
        public bool Bold, Italic, Underline, Strike;
        public bool Hidden, Deleted; // \v, and \deleted (Track Changes): text Word does not show, so none of the document's
        public double FontSize;   // points; 0 = use the run default
        public int Color;         // index into _colors; -1 = default (black)
        public int Highlight;     // index into _colors (\highlightN); -1 = none
        public int Shade;         // the same for \chcbpatN, Word's shading of text; the highlight goes over it
        public string? LinkUrl;   // hyperlink applied to runs inside a \fldrslt group; null = none
        public int Font;          // index into _fontNames (\fN); -1 = default font
        public Dest Dest;
        public int UnicodeSkip;   // chars to swallow after a \uN (set by \ucN)
        public ParaFormat? Para;  // the paragraph's formatting where the group opened (see CloseGroupFormat) …
        public int Taken;         // … and how many paragraphs had ended by then
    }

    // What \pard resets, as it was at one place in the file.
    private sealed record ParaFormat(TextAlignment Align, double Indent, IBrush? Fill, double Spacing, double Height,
        double Top, double Bottom, double Right, bool Quote, int Heading, ListKind List, ListMarkerStyle Marker, int Level,
        int SlTwips, bool SlMult, int Ilvl, int Ls, int Style, bool Tight);

    private ParaFormat? _lastFormat;
    private int _taken; // paragraphs ended so far
    private int _style; // \sN
    private bool _tight; // \contextualspace

    private void OpenGroup()
    {
        _st.Para = null;
        if (_st.Dest == Dest.Normal)
        {
            var now = new ParaFormat(_para.TextAlignment, _para.Indent, _para.Background, _para.LineSpacing, _para.LineHeight,
                _para.MarginTop, _para.MarginBottom, _para.MarginRight, _para.IsQuote, _para.HeadingLevel,
                _para.ListType, _para.ListMarker, _para.ListLevel, _slTwips, _slMult, _ilvl, _ls, _style, _tight);
            // One object for all the groups of a paragraph: a file may be nothing but opening braces.
            _st.Para = now == _lastFormat ? _lastFormat : _lastFormat = now;
            _st.Taken = _taken;
        }
        _stack.Push(_st);
    }

    // A paragraph's formatting ends with the group it was given in, as Word reads it: "{\pard\qc Title\par}Body\par" has a
    // centred title and a plain body. Only where a paragraph ended in the group: one that goes on past it keeps what it was
    // given there. (_st is the state the group opened with.)
    private void CloseGroupFormat()
    {
        if (_st.Para is not { } f || _st.Taken == _taken) return;
        (_para.TextAlignment, _para.Indent, _para.Background) = (f.Align, f.Indent, f.Fill);
        (_para.LineSpacing, _para.LineHeight) = (f.Spacing, f.Height);
        (_para.MarginTop, _para.MarginBottom, _para.MarginRight) = (f.Top, f.Bottom, f.Right);
        (_para.IsQuote, _para.HeadingLevel) = (f.Quote, f.Heading);
        (_para.ListType, _para.ListMarker, _para.ListLevel) = (f.List, f.Marker, f.Level);
        (_slTwips, _slMult, _ilvl, _ls, _style, _tight) = (f.SlTwips, f.SlMult, f.Ilvl, f.Ls, f.Style, f.Tight);
        _listCarried = f.List != ListKind.None;
    }

    // \contextualspace: no space between paragraphs of one style, which is how Word's lists stand close together while
    // every item has the space after it that the last one shows.
    private readonly Dictionary<Paragraph, (int Style, bool Tight)> _styleOf = new();
    private bool _anyTight;

    private void CloseUp(IList<Block> blocks)
    {
        Paragraph? above = null;
        foreach (var b in blocks)
        {
            if (b is TableBlock tb)
                foreach (var (_, _, cell) in tb.LogicalCells()) CloseUp(cell.Blocks);
            var p = b as Paragraph;
            if (above != null && p != null)
            {
                _styleOf.TryGetValue(above, out var a);
                _styleOf.TryGetValue(p, out var c);
                if (a.Style == c.Style)
                {
                    if (a.Tight) above.MarginBottom = 0;
                    if (c.Tight) p.MarginTop = 0;
                }
            }
            above = p;
        }
    }

    private State _st = new() { Color = -1, Highlight = -1, Shade = -1, Font = -1, UnicodeSkip = 1 };

    // \fonttbl: font index -> family name, so \fN runs keep their font (Word/HWP paste lost every family), plus per-font
    // \fcharset code pages so CJK bytes — font NAMES like "맑은 고딕" and run text — decode with the right encoding even
    // when \ansicpg says otherwise. From the WinUI port (code review 2026-11-01: this reader skipped the table).
    private readonly Dictionary<int, string> _fontNames = new();
    private readonly Dictionary<int, int> _fontCodePages = new();
    private readonly Dictionary<int, Encoding> _encCache = new();
    private int _ftblIndex = -1;
    private readonly List<byte> _ftblBytes = new();
    private readonly StringBuilder _ftblName = new();

    // \field: the \fldinst instruction is collected here; a HYPERLINK target parsed from it becomes the
    // LinkUrl of the following \fldrslt group's runs (so Word/HWP/own-writer links round-trip). From the WinUI port.
    private readonly StringBuilder _fldInst = new();
    private string? _pendingFieldUrl;
    private readonly Stack<State> _stack = new();

    // Its headings carry their look on their runs, as the file says it (as the HTML reader's do): made over by the editor,
    // one the author had un-bolded was bold again.
    private readonly FlowDocument _doc = new() { HeadingFormatsApplied = true };
    private Paragraph _para = new();
    private readonly StringBuilder _run = new();

    // Code-page text accumulator: plain chars and \'hh escapes are bytes in the document code page
    // (\ansicpg, e.g. 949 = CP949 for Korean). Multi-byte characters span several bytes, so they are
    // buffered and decoded together; \uN unicode flushes the buffer first to keep order.
    private readonly List<byte> _bytes = new();
    private int _codepage = 1252;
    private Encoding? _enc;
    private Encoding Enc => _enc ??= GetEncoding(_codepage);

    // Color table (\colortbl): index 0 is the "auto" entry. Built while Dest == ColorTable.
    private readonly List<Color> _colors = new();
    private int _ctR, _ctG, _ctB;
    private bool _ctHasColor; // false for the leading auto entry (";" with no \red/\green/\blue)

    // \pict accumulator (active while Dest == Pict). Only PNG/JPEG blips are decodable.
    private readonly StringBuilder _pictHex = new();
    private string? _pictMime;
    private int _pictWTwips, _pictHTwips;

    // Table builder: rows accumulate until a normal paragraph (or the document end) flushes them
    // into a TableBlock. A cell is a TableCell so it can hold blocks, not just its text paragraph:
    // Word writes a table inside a cell as nested rows, and those become real nested tables.
    // Intra-cell \par becomes a newline.
    private List<List<TableCell>>? _tableRows;
    private List<TableCell>? _curRow;
    // Nested tables, keyed by RTF nesting depth (\itap): 2 = a table inside a cell, 3 = one deeper, and
    // so on. `_nestRows[d]` holds the finished rows at that depth and `_nestRow[d]` the row being filled;
    // both are consumed when the cell one level up closes. Depth comes from \itap, which is how Word
    // tells the levels apart — every \nestcell looks the same otherwise.
    private readonly Dictionary<int, List<List<TableCell>>> _nestRows = new();
    private readonly Dictionary<int, List<TableCell>> _nestRow = new();
    // Those rows' definitions, from {\*\nesttableprops}: the \cellx boundaries and cell properties of each finished row.
    private readonly Dictionary<int, (List<List<int>> Cellx, List<List<CellProps>> Props, List<RowProps> Rows)> _nestDefs = new();
    private List<int> _nestCellx = new();
    private List<CellProps> _nestCellProps = new();
    // \trleft: where the row begins, which its \cellx do not count from. \trrh: at least so high, or (negative) exactly.
    private record struct RowProps(int Left, int Height);
    private RowProps _curRowProps, _nestRowProps;
    private List<RowProps>? _tableRowProps;
    private int _itap = 1;
    // Paragraphs already closed in the cell being filled, keyed by the depth that cell belongs to: text
    // that preceded a nested table stays with ITS cell instead of being taken by the deeper one.
    private readonly Dictionary<int, List<Block>> _cellPending = new();
    // \cellx<N> = cumulative right boundary (twips) per column. Captured from the first row so the
    // pasted table keeps the source column widths instead of a uniform default.
    private List<int> _curCellx = new();
    // Every row's boundaries, not just the first row's. A horizontally merged cell is spelled in RTF by
    // that row simply having FEWER boundaries — the merged cell's \cellx is the right edge of the whole
    // span — so the grid is the union of all rows' boundaries and a row's span is read off it. Word
    // writes merges this way and does not honour \clmgf/\clmrg (measured: it collapses the \clmgf cell
    // to zero width), so a reader that only understood the flags saw a ragged table.
    private List<List<int>>? _tableCellxRows;

    // Per-cell properties from the row definition. In RTF these precede each \cellx, one group per
    // column, so they accumulate here and commit when that column's boundary arrives. Merged cells
    // still occupy a column each (with their own \cellx and \cell), so the imported grid has the same
    // shape and only the spans have to be reconstructed.
    private struct CellProps
    {
        public bool HMergeFirst;  // \clmgf — this cell starts a horizontal merge
        public bool HMergeCont;   // \clmrg — it continues the one to its left
        public bool VMergeFirst;  // \clvmgf — starts a vertical merge
        public bool VMergeCont;   // \clvmrg — continues the one above
        public int Shading;       // \clcbpat<N> — colour-table index, 0 = none
        public CellVerticalAlignment VAlign; // \clvertalt/c/b — Top is the default and is not written
    }
    private CellProps _pendingCell;             // accumulating until the next \cellx
    private List<CellProps> _curCellProps = new();
    private List<List<CellProps>>? _tableCellProps;

    // Set by our own {\*\arinline} marker: the next top-level table was an InlineTable and belongs back
    // on the preceding paragraph's text line. A parser field, not part of the pushed/popped group state,
    // because the marker group closes before the table it describes begins.
    private bool _nextTableInline;
    private bool _inlineTableOpensLine; // {\*\arinline1}, as the WinUI control writes a table that is first on its line

    public RtfParser(string s) => _s = s;

    // Footnotes and endnotes (1.5.0). The model has none, and the note's text ran into the sentence it hangs from, whose
    // paragraph took the note's alignment and indent too. A note is read by a parser of its own, on the same input from
    // the same place, so nothing it says reaches the paragraph, cell or table around it; its blocks go to the end of the
    // document. \chftn, the number Word works out, is "[1]" in the text and at the note.
    private readonly RtfParser? _noteOf;
    private readonly List<Block> _notes = new();
    private int _noteNumber;       // body: the last number given; note: its own, 0 until it asks for one
    private bool _noteMarkPending; // body: a number was written and its note has not come yet

    private RtfParser(RtfParser body)
    {
        _noteOf = body;
        (_s, _i, _st) = (body._s, body._i, body._st);
        _st.Dest = Dest.Normal;
        _st.LinkUrl = null;
        _st.Para = null; // the body's: the note's last paragraph took it when the group closed
        (_fontNames, _fontCodePages, _encCache) = (body._fontNames, body._fontCodePages, body._encCache);
        (_colors, _codepage, _defaultFont) = (body._colors, body._codepage, body._defaultFont);
        (_lists, _listOfLs, _cellBudget) = (body._lists, body._listOfLs, body._cellBudget);
        _stack.Push(_st); // the note's own group: its closing brace ends this parser
    }

    private void ReadNote()
    {
        FlushRun();
        var note = new RtfParser(this);
        var blocks = note.Run().Blocks;
        if (blocks.Any(b => b is not Paragraph p || p.Inlines.Any(i => i is not Run { Text: "" or null }))) _notes.AddRange(blocks);
        _noteMarkPending = false;
        _i = note.UnclosedGroups > 0 ? note._i : note._i - 1; // the group's '}' closes it here as well
        _st.Dest = Dest.Skip;
    }

    private void NoteMark()
    {
        if (_st.Dest != Dest.Normal || _st.Hidden || _st.Deleted) return;
        if (_noteOf is not { } body) { _noteNumber++; _noteMarkPending = true; }
        else if (_noteNumber == 0) _noteNumber = body._noteMarkPending ? body._noteNumber : ++body._noteNumber;
        foreach (char ch in "[" + _noteNumber.ToString(CultureInfo.InvariantCulture) + "]") AppendChar(ch);
    }

    public FlowDocument Run()
    {
        while (_i < _s.Length)
        {
            char c = _s[_i];
            // Commit the text collected so far BEFORE descending into a group. A group can switch to a
            // destination we skip ({\*\nesttableprops …}, bookmarks, fields — all normal in Word output),
            // and the closing brace's FlushRun then runs with that destination still active and throws the
            // pending run away. Word documents lost the text preceding any such group.
            // A header's text too (round 37: "Report {\*\bkmkstart m}2026" came in as "2026").
            if (c == '{') { if (_st.Dest is Dest.Normal or Dest.PageChrome) FlushRun(); OpenGroup(); _i++; }
            else if (c == '}')
            {
                if (_st.Dest == Dest.Pict) FinalizePict();
                else if (_st.Dest == Dest.FieldInst) FinalizeFieldInst();
                else if (_st.Dest == Dest.PageChrome && _stack.Count == _chromeDepth) FinalizePageChrome();
                else if (_st.Dest == Dest.ListText && _stack.Count == _listTextDepth) _listText = _listTextChars.ToString();
                else if (_st.Dest == Dest.LevelText && _stack.Count == _levelTextDepth) FinalizeLevelText();
                else FlushRun();
                bool closedRoot = _stack.Count == 1;
                // The root's end is not the end of a paragraph's format: the last one may have no mark of its own.
                if (_stack.Count > 0) { _st = _stack.Pop(); if (!closedRoot) CloseGroupFormat(); }
                _i++;
                // The document ends with its root group: RTF ignores whatever follows. .NET's clipboard puts a NUL
                // there, which was read as text, and a paste gained a paragraph holding one invisible U+0000.
                if (closedRoot) break;
            }
            else if (c == '\\') ReadControl();
            else if (c == '\r' || c == '\n') _i++;            // RTF line breaks are not content
            else if (_st.Dest == Dest.ColorTable && c == ';') { CloseColorEntry(); _i++; }
            else if (_st.Dest == Dest.Pict)
            {
                if (Uri.IsHexDigit(c) && _pictHex.Length <= DocumentPackage.MaxPictureBytes * 2 + 2) _pictHex.Append(c);
                _i++;
            }
            else if (_st.Dest == Dest.FieldInst) { FieldInstChar(c); _i++; }
            else if (_st.Dest == Dest.ShapeName) { _shapeProperty.Append(c); _i++; }
            else if (_st.Dest == Dest.FontTable) { FontTableChar(c); _i++; }
            // Page chrome collects plain characters too — its text is ordinary text, just bound for the
            // header/footer band instead of the body.
            else { if (_st.Dest is Dest.Normal or Dest.PageChrome or Dest.ListText or Dest.LevelText) AppendByte(c); _i++; }
        }
        EndRow();        // a table that ran to the document end (no trailing normal paragraph)
        FlushRun();
        FinalizeTable();
        if (_para.Inlines.Count > 0) _doc.Blocks.Add(TakeParagraph());
        if (_anyTight) CloseUp(_doc.Blocks);
        foreach (var b in _notes) _doc.Blocks.Add(b);
        if (_doc.Blocks.Count == 0) _doc.Blocks.Add(new Paragraph());
        // RTF is brace-balanced, so groups still open here mean the input ENDED early. Nothing above
        // notices: the loop simply runs out of characters and every partial structure is finalized as
        // though it had been closed properly, which is why a truncated file looks like a clean parse.
        // See TryParse — a truncated file must not be allowed to replace an open document.
        UnclosedGroups = _stack.Count;
        // The reader closes a run at every group and every control word, so unstyled text arrives split
        // wherever the writer happened to put a brace — a cell's two paragraphs come back as
        // "r1c1" + "\n" + "second para in cell" rather than one run. Same text either way, but a run
        // holding nothing but the break is a shape the layout engine handles badly (see the round-15
        // note in Project_Roadmap.md), and re-saving welds the pieces back together, so the run list a
        // file produced depended on how many times it had been through here.
        TextRange.CoalesceAll(_doc);
        return _doc;
    }

    /// How many groups were still open when the input ran out. Non-zero means truncated.
    public int UnclosedGroups { get; private set; }

    // ---- control word / symbol ----

    private void ReadControl()
    {
        _i++; // past '\'
        if (_i >= _s.Length) return;
        char c = _s[_i];

        if (c == '\'') { ReadHexChar(); return; }
        if (!char.IsLetter(c))
        {
            // Control symbol: \\ \{ \} are literals; \~ nbsp, \_ non-breaking hyphen, \* marks an optional dest.
            // AppendByte keeps them to body and header/footer text: gated on the body alone, a header written as
            // "Report \{draft\}" read back as "Report draft", and Word's "e\_mail" came in as "email".
            _i++;
            // A backslash before a line break is \par (what TextEdit and Cocoa write for every paragraph).
            if (c is '\r' or '\n')
            {
                if (c == '\r' && _i < _s.Length && _s[_i] == '\n') _i++;
                Apply("par", null);
                return;
            }
            // A link address is written through the same escaping, so its `\` and braces belong to the instruction.
            if ((c == '\\' || c == '{' || c == '}') && _st.Dest == Dest.FieldInst) FieldInstChar(c);
            else if (c == '\\' || c == '{' || c == '}') AppendByte(c);
            else if (c == '~') AppendChar('\u00A0'); // was a plain space: the line could break there
            else if (c == '_') AppendByte('\u2011');
            if (c == '*') _st.Dest = Dest.Skip; // unknown optional destination -> ignore its body
            return;
        }

        // Control word: letters then an optional signed integer, then an optional single space.
        int start = _i;
        while (_i < _s.Length && char.IsLetter(_s[_i])) _i++;
        string word = _s.Substring(start, _i - start);
        int? param = null;
        // A parameter is an optional '-' followed by DIGITS. A '-' with NO digit after it is not a
        // parameter at all: the control word ends there and the '-' is literal text. Consuming it anyway
        // ate the character — `{\rtf1\ansi\fs-x hello}` came out as "x hello", losing the sign, where
        // Word reads `\fs` followed by the text "-x hello". (Ported from the WinUI peer.)
        bool hasParam = _i < _s.Length &&
            (char.IsDigit(_s[_i]) || (_s[_i] == '-' && _i + 1 < _s.Length && char.IsDigit(_s[_i + 1])));
        if (hasParam)
        {
            int ns = _i;
            if (_s[_i] == '-') _i++;
            while (_i < _s.Length && char.IsDigit(_s[_i])) _i++;
            // TryParse, not Parse: a damaged file can carry a parameter wider than int (\cellx99999999999
            // is a real thing in truncated clipboard RTF) and an OverflowException there aborted the whole
            // document. An unrepresentable parameter is treated as absent, which every keyword already
            // handles — the spec itself caps parameters at 32 bits, so nothing valid is lost.
            if (int.TryParse(_s.AsSpan(ns, _i - ns), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                param = parsed;
        }
        if (_i < _s.Length && _s[_i] == ' ') _i++; // a single trailing space is part of the keyword

        Apply(word, param);
    }

    private void ReadHexChar()
    {
        _i++; // past '\''
        if (_i + 1 >= _s.Length) return;
        string hex = _s.Substring(_i, 2);
        _i += 2;
        // Header/footer text too: a Word/HWP header in code-page bytes (\'b0\'a1…) came in empty.
        if (!byte.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b)) return;
        if (_st.Dest is Dest.Normal or Dest.PageChrome) _bytes.Add(b); // decoded with the code page when the byte run is flushed
        else if (_st.Dest == Dest.FieldInst) _fldBytes.Add(b); // a link address with Korean in it (round 37: it lost those)
        else if (_st.Dest == Dest.ListText) _listTextChars.Append((char)b);
        else if (_st.Dest == Dest.LevelText) _levelText.Append((char)b);
        else if (_st.Dest == Dest.FontTable) _ftblBytes.Add(b); // CJK font names arrive as \'hh bytes
    }

    private void Apply(string w, int? p)
    {
        switch (w)
        {
            case "chftn": NoteMark(); break;
            // LibreOffice writes {\*\footnote …}. One inside a note is not RTF: its text stays the note's.
            case "footnote":
                if (_noteOf != null) { if (_stack.Peek().Dest == Dest.Normal) _st.Dest = Dest.Normal; }
                else if (_st.Hidden || _st.Deleted) _st.Dest = Dest.Skip;
                else if (_st.Dest == Dest.Normal || (_st.Dest == Dest.Skip && _stack.Count > 0 && _stack.Peek().Dest == Dest.Normal)) ReadNote();
                break;

            // document code page for \'hh runs
            case "ansicpg": _codepage = p ?? 1252; _enc = null; break;
            case "mac": _codepage = 10000; _enc = null; break;
            case "deff": _defaultFont = p ?? -1; break;

            // character formatting — flush the run under the OLD state before the change
            case "b": SetBold(p != 0); break;
            case "i": SetItalic(p != 0); break;
            // The model has one underline, so every kind of it is that; the others came in as none (round 37).
            case "ul": case "ulw": case "uldb": case "uld": case "uldash": case "uldashd": case "uldashdd": case "ulldash":
            case "ulth": case "ulthd": case "ulthdash": case "ulthdashd": case "ulthdashdd": case "ulthldash":
            case "ulwave": case "ulhwave": case "ululdbwave":
                SetUnderline(p != 0); break;
            case "ulnone": SetUnderline(false); break;
            case "strike": case "striked": SetStrike(p != 0); break;
            case "fs": FlushRun(); _st.FontSize = (p ?? 24) / 2.0; break;
            case "cf": FlushRun(); _st.Color = p ?? -1; break;
            case "highlight": FlushRun(); _st.Highlight = p ?? -1; break;
            case "chcbpat": FlushRun(); _st.Shade = p ?? -1; break;
            case "v": FlushRun(); _st.Hidden = p != 0; break;
            case "deleted": FlushRun(); _st.Deleted = p != 0; break;
            case "plain": FlushRun(); _st.Hidden = _st.Deleted = false; _st.Bold = _st.Italic = _st.Underline = _st.Strike = false; _st.FontSize = 0; _st.Color = -1; _st.Highlight = _st.Shade = -1; _st.Font = -1; break;

            // \fN: inside \fonttbl it BEGINS a font definition; in body text it selects that font for the following run.
            case "f":
                if (_st.Dest == Dest.FontTable) { CommitFontEntry(); _ftblIndex = p ?? 0; }
                else if (_st.Dest == Dest.Normal) { FlushRun(); _st.Font = p ?? -1; }
                break;
            case "fcharset":
                if (_st.Dest == Dest.FontTable && _ftblIndex >= 0 && CharsetCodePage(p ?? -1) is { } fcp)
                    _fontCodePages[_ftblIndex] = fcp;
                break;
            case "cpg":
                if (_st.Dest == Dest.FontTable && _ftblIndex >= 0 && p is > 0) _fontCodePages[_ftblIndex] = p.Value;
                break;

            // Paragraph alignment and left indent (body text only: a header's \qc is the header's) — written by this writer and by Word/HWP, and not read here, so an
            // RTF round trip (our own included) lost both. From the WinUI port.
            case "ql": if (_st.Dest == Dest.Normal) _para.TextAlignment = TextAlignment.Left; break;
            case "qc": if (_st.Dest == Dest.Normal) _para.TextAlignment = TextAlignment.Center; break;
            case "qr": if (_st.Dest == Dest.Normal) _para.TextAlignment = TextAlignment.Right; break;
            case "qj": if (_st.Dest == Dest.Normal) _para.TextAlignment = TextAlignment.Justify; break;
            case "li": if (_st.Dest == Dest.Normal) _para.Indent = Math.Max(0, (p ?? 0) / 15.0); break; // twips -> px
            case "ri": if (_st.Dest == Dest.Normal) _para.MarginRight = Math.Max(0, (p ?? 0) / 15.0); break;
            case "sb": if (_st.Dest == Dest.Normal) _para.MarginTop = Math.Max(0, (p ?? 0) / 15.0); break;
            case "sa": if (_st.Dest == Dest.Normal) _para.MarginBottom = Math.Max(0, (p ?? 0) / 15.0); break;
            case "s": if (_st.Dest == Dest.Normal) _style = p ?? 0; break; // only to tell one from another (CloseUp)
            case "contextualspace": if (_st.Dest == Dest.Normal) _tight = p != 0; break;
            // What makes a paragraph a heading, in Word's file too (its style is in the stylesheet, which is not read).
            // Counted from 0; 9 is body text, and a level past h6 is none this model has.
            case "outlinelevel": if (_st.Dest == Dest.Normal) _para.HeadingLevel = p is >= 0 and <= 5 ? p.Value + 1 : 0; break;
            // Ours: a quote. The bar beside it goes out as a left border, which in another file is no quote.
            case "arquote": if (_stack.Count > 0 && _stack.Peek().Dest == Dest.Normal) _para.IsQuote = true; break;
            // Paragraph shading (Word writes it): indexed like \clcbpat; A == 0 is the colour table's "auto" entry.
            case "cbpat":
                if (_st.Dest == Dest.Normal && p is { } shade && shade > 0 && shade < _colors.Count && _colors[shade].A != 0)
                    _para.Background = new ImmutableSolidColorBrush(_colors[shade]);
                break;

            // Typographic control words Word emits pervasively (smart quotes, dashes, bullets). Dropped, they lost
            // characters ("don't" -> "dont"). From the WinUI port.
            case "rquote": AppendChar('\u2019'); break;
            case "lquote": AppendChar('\u2018'); break;
            case "rdblquote": AppendChar('\u201D'); break;
            case "ldblquote": AppendChar('\u201C'); break;
            case "emdash": AppendChar('\u2014'); break;
            case "endash": AppendChar('\u2013'); break;
            case "bullet": AppendChar('\u2022'); break;
            case "emspace": AppendChar('\u2003'); break;
            case "enspace": AppendChar('\u2002'); break;
            case "qmspace": AppendChar('\u2005'); break;

            // {\*\pn …} — Word's legacy list definition. \* has set the group to Skip (keeping {\pntxtb •} out of the
            // text), but its control words still reach here. From the WinUI port.
            // The marker words also sit in Word's section-level {\*\pnseclvlN …} groups, which make no list: taken only
            // after a \pn (or level word) has made this paragraph one, they no longer leave a stray marker on body text.
            case "pn":
                if (_st.Dest == Dest.Normal || (_stack.Count > 0 && _stack.Peek().Dest == Dest.Normal))
                { _para.ListType = ListKind.Bullet; _para.ListMarker = ListMarkerStyle.Default; _listCarried = false; }
                break;
            case "pnlvlblt":
                if (_st.Dest == Dest.Normal || (_stack.Count > 0 && _stack.Peek().Dest == Dest.Normal))
                { _para.ListType = ListKind.Bullet; _listCarried = false; }
                break;
            case "pnlvlbody":
                if (_st.Dest == Dest.Normal || (_stack.Count > 0 && _stack.Peek().Dest == Dest.Normal))
                { _para.ListType = ListKind.Ordered; _listCarried = false; }
                break;

            // Word's own lists (97 on) are \lsN\ilvlN plus the marker as literal text in {\listtext …}: that text is the
            // marker, not content ("·<tab>item" was the paragraph's text). What it looks like says which list it is.
            case "ilvl": if (_st.Dest == Dest.Normal) _ilvl = Math.Clamp(p ?? 0, 0, 8); break;
            // \lsN names the paragraph's list. Hangul writes only that and the list tables, no marker text at all, so its
            // bullets and numbers came in as plain paragraphs. The tables are read for it (ApplyListTable).
            case "ls":
                if (_st.Dest == Dest.Normal) _ls = p ?? 0;
                else if (_st.Dest == Dest.ListOverrides) { _overrideLs = p ?? 0; CommitOverride(); }
                break;
            case "listtable": _st.Dest = _stack.Count > 0 && _stack.Peek().Dest == Dest.Normal ? Dest.ListTable : Dest.Skip; break;
            case "listoverridetable": _st.Dest = _stack.Count > 0 && _stack.Peek().Dest == Dest.Normal ? Dest.ListOverrides : Dest.Skip; break;
            case "list": if (_st.Dest == Dest.ListTable) _levels = new(); break;
            case "listlevel": if (_st.Dest == Dest.ListTable && _levels.Count < 9) _levels.Add((0, "")); break;
            case "levelnfc": if (_st.Dest == Dest.ListTable && _levels.Count > 0) _levels[^1] = (p ?? 0, _levels[^1].Text); break;
            case "leveltext":
                if (_st.Dest != Dest.ListTable) break;
                _st.Dest = Dest.LevelText;
                _levelTextDepth = _stack.Count;
                _levelText.Clear();
                break;
            case "listid":
                if (_st.Dest == Dest.ListTable) _lists[p ?? 0] = _levels;
                else if (_st.Dest == Dest.ListOverrides) { _overrideId = p; CommitOverride(); }
                break;
            case "listoverride": _overrideId = null; _overrideLs = 0; break;

            // \pntext is the same for the older \pn lists (WordPad, and Word's compatible ones): the marker as text, with the
            // gutter in \li. Only skipped, such a list came in one gutter too deep.
            case "listtext": case "pntext":
                if (_st.Dest != Dest.Normal) { _st.Dest = Dest.Skip; break; }
                _st.Dest = Dest.ListText;
                _listTextDepth = _stack.Count;
                _listTextChars.Clear();
                break;
            case "pndec": if (_para.ListType != ListKind.None) _para.ListMarker = ListMarkerStyle.Default; break;
            case "pnlcltr": if (_para.ListType != ListKind.None) _para.ListMarker = ListMarkerStyle.LowerAlpha; break;
            case "pnucltr": if (_para.ListType != ListKind.None) _para.ListMarker = ListMarkerStyle.UpperAlpha; break;
            case "pnlcrm": if (_para.ListType != ListKind.None) _para.ListMarker = ListMarkerStyle.LowerRoman; break;

            // \field {\*\fldinst HYPERLINK "url"}{\fldrslt text}: read the instruction (overriding the \* skip, like
            // \shppict) and hand the parsed URL to the result group's runs.
            case "field": _pendingFieldUrl = null; _pageField = false; break;
            case "fldinst": _st.Dest = Dest.FieldInst; _fldInst.Clear(); _fldBytes.Clear(); break;
            case "fldrslt":
                if (_pageField && _st.Dest == Dest.PageChrome) { _st.Dest = Dest.Skip; break; } // one page's number
                // The result group already reads as its field does — only the link is added. Switching to Normal put
                // the text of a field in a skipped destination (or a footer's NUMPAGES) into the document body.
                if (_st.Dest == Dest.Normal) _st.LinkUrl = _pendingFieldUrl;
                break;

            // text/paragraph structure
            case "par": case "sect":
                _skipMarkerText = false;
                // Inside a header/footer a \par separates lines of a band this model stores as ONE line —
                // it must not reach EndParagraph, which would append a paragraph to the DOCUMENT.
                if (_st.Dest == Dest.PageChrome) { FlushRun(); _chromeText.Append(' '); break; }
                // A paragraph mark deleted under Track Changes (or hidden) ends nothing: what follows is the same paragraph.
                if (_st.Dest == Dest.Normal && (_st.Hidden || _st.Deleted)) { FlushRun(); break; }
                if (_st.Dest == Dest.Normal) EndParagraph();
                break;
            // The model has no page break. The text before one and after it are two lines at the least: they ran together.
            case "page": case "column":
                if (_st.Dest != Dest.Normal || _st.Hidden || _st.Deleted) break;
                FlushRun();
                if (_para.Inlines.Count > 0) EndParagraph();
                break;
            case "line":
                if (_st.Dest == Dest.Normal) _bytes.Add(10);
                else if (_st.Dest == Dest.PageChrome) AppendChar(' '); // one line, as at a \par above
                break;
            // A \tab also TERMINATES a list marker's text (see armkb/armkn): that one is structure, so
            // it is consumed rather than emitted. Every other \tab is a real tab.
            case "tab":
                if (_skipMarkerText) { _skipMarkerText = false; break; }
                if (_st.Dest == Dest.Normal) _bytes.Add(9);
                else if (_st.Dest == Dest.PageChrome) AppendChar(' '); // Word's left, centre and right parts ran together
                break;
            case "pard":
                if (_st.Dest != Dest.Normal) break;
                _skipMarkerText = false;   // a marker's text never spans a paragraph reset
                // The paragraph formatting this reader now takes (\q*, \li, \cbpat) is reset with the rest.
                _para.TextAlignment = TextAlignment.Left; _para.Indent = 0; _para.Background = null;
                _para.MarginTop = _para.MarginBottom = _para.MarginRight = 0; _para.IsQuote = false; _para.HeadingLevel = 0;
                _para.LineSpacing = double.NaN; _para.LineHeight = double.NaN; _ilvl = 0; _ls = 0; _style = 0; _tight = false;
                if (_listCarried) ClearListFormat(); // the paragraph before's; a \pn already read for this one stays
                _paraBottomBorder = false; // a border is paragraph formatting, so the reset clears it
                _slTwips = 0; _slMult = false; // so is line spacing
                SetItap(1); break;         // paragraph-property reset; \itap is one of those properties
            // A horizontal rule has no control word of its own in RTF; Word — and this writer — spell it
            // as an empty paragraph carrying a bottom border. Only the writing half existed, so every
            // divider came back as a blank line and was gone for good after one save/load.
            case "brdrb": if (_st.Dest == Dest.Normal && _curRow == null) _paraBottomBorder = true; break;
            // Line spacing: \slN (+\slmult1 = proportional; \slmult0 = absolute twips, negative meaning
            // "exactly"). The two words arrive in either order, so both re-apply.
            case "sl": if (_st.Dest == Dest.Normal) { _slTwips = p ?? 0; ApplyLineSpacingWords(); } break;
            case "slmult": if (_st.Dest == Dest.Normal) { _slMult = (p ?? 0) != 0; ApplyLineSpacingWords(); } break;

            // Ours (see WriteListMarker): the list nesting level, announced before the marker tag. It
            // restores ListLevel — RTF has no standard place for it — and says how much gutter the \li
            // above carried, so it can be taken back out of the author's own indent.
            case "arlvl":
                _para.ListLevel = Math.Clamp(p ?? 0, 0, 8);
                _pendingListGutter = RtfDocumentFormatter.ListGutterTwips(_para.ListLevel);
                break;
            // The list kind + exact marker style, and a signal that the text up to the next \tab is the
            // MARKER rather than content. Every other reader skips the ignorable group and renders that
            // text, which is the point — it is the only spelling both Word and HWP show.
            case "armkb": _para.ListType = ListKind.Bullet; _listCarried = false; StartMarkerText(p); break;
            case "armkn": _para.ListType = ListKind.Ordered; _listCarried = false; StartMarkerText(p); break;
            // Ours (see WriteParagraphPropsBody): the \sl before it only states the default 160% for other
            // readers — the paragraph had no spacing of its own, so it goes back to unset.
            case "arsl": _para.LineSpacing = double.NaN; _para.LineHeight = double.NaN; _slTwips = 0; _slMult = false; break;

            // tables. Every one of these is guarded by the destination: Word writes a nested table's row
            // definition (its widths, merges and shading: Dest.NestProps) inside the ignorable group {\*\nesttableprops \trowd …\nestrow}, and acting on
            // control words we are supposed to be skipping started a fresh row mid-cell — which threw
            // away the text the parent cell had accumulated so far.
            case "trowd":
                if (_st.Dest == Dest.Normal) StartRow();
                else if (_st.Dest == Dest.NestProps) { _nestCellx = new(); _nestCellProps = new(); _pendingCell = default; _nestRowProps = default; }
                break;
            case "trleft":
                if (_st.Dest == Dest.Normal) _curRowProps.Left = p ?? 0;
                else if (_st.Dest == Dest.NestProps) _nestRowProps.Left = p ?? 0;
                break;
            case "trrh":
                if (_st.Dest == Dest.Normal) _curRowProps.Height = p ?? 0;
                else if (_st.Dest == Dest.NestProps) _nestRowProps.Height = p ?? 0;
                break;
            case "nesttableprops": if (_stack.Count > 0 && _stack.Peek().Dest == Dest.Normal) _st.Dest = Dest.NestProps; break;
            case "cell": if (_st.Dest == Dest.Normal) EndCell(); break;
            case "row": if (_st.Dest == Dest.Normal) EndRow(); break;
            case "intbl": break;                  // structure is driven by \cell/\row
            // Column boundary: commits this column's width AND the cell properties collected for it.
            case "cellx":
                if (_st.Dest == Dest.Normal)
                {
                    _curCellx.Add(p ?? 0);
                    _curCellProps.Add(_pendingCell);
                    _pendingCell = default;
                }
                else if (_st.Dest == Dest.NestProps)
                {
                    _nestCellx.Add(p ?? 0);
                    _nestCellProps.Add(_pendingCell);
                    _pendingCell = default;
                }
                break;

            // Cell merge + shading. The writer has always emitted these (Word and HWP honour them), but
            // reading them back was skipped, so our own export came home with the grid un-merged and the
            // cell colours gone — a round trip through our own format lost more than Word's did.
            case "clmgf": if (_st.Dest is Dest.Normal or Dest.NestProps) _pendingCell.HMergeFirst = true; break;
            case "clmrg": if (_st.Dest is Dest.Normal or Dest.NestProps) _pendingCell.HMergeCont = true; break;
            case "clvmgf": if (_st.Dest is Dest.Normal or Dest.NestProps) _pendingCell.VMergeFirst = true; break;
            case "clvmrg": if (_st.Dest is Dest.Normal or Dest.NestProps) _pendingCell.VMergeCont = true; break;
            case "clcbpat": if (_st.Dest is Dest.Normal or Dest.NestProps) _pendingCell.Shading = p ?? 0; break;
            case "clvertalt": if (_st.Dest is Dest.Normal or Dest.NestProps) _pendingCell.VAlign = CellVerticalAlignment.Top; break;
            case "clvertalc": if (_st.Dest is Dest.Normal or Dest.NestProps) _pendingCell.VAlign = CellVerticalAlignment.Center; break;
            case "clvertalb": if (_st.Dest is Dest.Normal or Dest.NestProps) _pendingCell.VAlign = CellVerticalAlignment.Bottom; break;

            // A table inside a cell: the model nests (milestone A) and the writer emits these, so they
            // come back as a real nested TableBlock in the parent cell rather than flattened text.
            case "itap": if (_st.Dest == Dest.Normal) SetItap(p ?? 1); break;
            case "nestcell": if (_st.Dest == Dest.Normal) EndNestedCell(); break;
            case "nestrow": EndNestedRow(); break; // see EndNestedRow: intentionally not destination-gated
            // The fallback copy of a nested table, for readers that can't nest. We can, so skip it —
            // otherwise its \par landed as a stray line break in the parent cell.
            case "nonesttables": _st.Dest = Dest.Skip; break;
            // Our own inline-table marker (see WriteParagraph). It arrives as {\*\arinline}, so \* has
            // already switched this group to Skip — the group is empty and only the flag matters.
            // With 1 (the WinUI control's; this writer closes an empty paragraph before the table instead) the table opens its
            // line: put on the paragraph before, as every one was, it took the rest of its own line along. A table still
            // pending ends here, and the line it left open is this one's too, whatever the marker says.
            case "arinline":
                bool opens = (p ?? 0) != 0;
                if (_curRow == null && _tableRows != null)
                {
                    FinalizeTable();
                    if (_para.Inlines.Count > 0) { _doc.Blocks.Add(TakeParagraph()); opens = false; }
                }
                _nextTableInline = true; _inlineTableOpensLine = opens;
                break;

            // Text boxes / shapes (HWP 글상자): the editor has no floating frame, so pull out the
            // \shptxt content as normal text (when not inside a header/footer) and skip \sp/\sn/\sv.
            case "shptxt":
                if (!InPageChrome()) _st.Dest = Dest.Normal;
                break;
            // A shape's properties: {\sp{\sn name}{\sv value}}. A picture the text flows around is a shape whose "pib" is the
            // picture, drawn over the shape's rectangle; every other property is skipped (round 37: so was that one).
            case "shp": _shapeRect = new int[4]; _shapeHasPicture = false; break;
            case "shpleft": _shapeRect[0] = p ?? 0; break;
            case "shptop": _shapeRect[1] = p ?? 0; break;
            case "shpright": _shapeRect[2] = p ?? 0; break;
            case "shpbottom": _shapeRect[3] = p ?? 0; break;
            case "shpgrp": _shapeRect = new int[4]; break; // the group's, not each picture's
            case "sp": _st.Dest = Dest.Skip; break;
            case "sn": _st.Dest = Dest.ShapeName; _shapeProperty.Clear(); break;
            case "sv": _st.Dest = Dest.ShapeValue; break;
            // The same shape again for a reader that knows no shapes.
            case "shprslt": if (_shapeHasPicture) _st.Dest = Dest.Skip; break;

            // unicode
            case "u": EmitUnicode(p ?? 0); break;
            case "uc": _st.UnicodeSkip = p ?? 1; break;

            // destinations
            case "colortbl": _st.Dest = Dest.ColorTable; _colors.Clear(); _ctR = _ctG = _ctB = 0; _ctHasColor = false; break;
            // {\header …}/{\footer …} and their left/right/first-page variants. Until this existed they were
            // UNKNOWN destinations, so their text flowed straight into the body: opening a Word document
            // with a header put that header in as the document's first paragraph.
            case "header": case "headerl": case "headerr": case "headerf":
                StartPageChrome(header: true); break;
            case "footer": case "footerl": case "footerr": case "footerf":
                StartPageChrome(header: false); break;
            // The page-number placeholders. Inside the chrome they mean "this document wants page numbers"
            // and contribute no text; everything after one is that band's DECORATION, not content — our own
            // writer follows \chpgn with " / " and a NUMPAGES field, and collecting that made the separator
            // ACCUMULATE ("footer/" then "footer//" on the next save).
            case "chpgn": case "pgnstart":
                if (_st.Dest == Dest.PageChrome) { FlushRun(); _chromeNumbers = true; _chromeTextClosed = true; }
                break;

            // Paper size. Only the dimensions are in the file, so the page size is recovered by matching
            // them against the table the control lays out with — an unrecognised paper (a reader's own
            // default, or a size this control has no name for) leaves PageSize alone rather than guessing.
            // Document level and section level carry the same paper. Word writes and reads the first
            // pair, HWP the second, so both are read too — a file from either one arrives complete.
            case "paperw": case "pgwsxn":
                if (_st.Dest == Dest.Normal && p is int pw) { _paperW = pw; MatchPaper(); } break;
            case "paperh": case "pghsxn":
                if (_st.Dest == Dest.Normal && p is int ph) { _paperH = ph; MatchPaper(); } break;
            case "landscape": case "lndscpsxn":
                if (_st.Dest == Dest.Normal) { _landscape = true; MatchPaper(); } break;

            // Page margins, in twips. Document level (Word) and section level (HWP) again, as the paper
            // above. A file from another word processor carries its own margins; before this they were
            // dropped and the document opened with ours, so its pagination was not what its author saw.
            case "margl": case "marglsxn":
                if (_st.Dest == Dest.Normal && p is int ml) { _marginTwips[0] = ml; ApplyMargins(); } break;
            case "margt": case "margtsxn":
                if (_st.Dest == Dest.Normal && p is int mt) { _marginTwips[1] = mt; ApplyMargins(); } break;
            case "margr": case "margrsxn":
                if (_st.Dest == Dest.Normal && p is int mr) { _marginTwips[2] = mr; ApplyMargins(); } break;
            case "margb": case "margbsxn":
                if (_st.Dest == Dest.Normal && p is int mb) { _marginTwips[3] = mb; ApplyMargins(); } break;

            case "fonttbl": _st.Dest = Dest.FontTable; _ftblIndex = -1; _ftblName.Clear(); _ftblBytes.Clear(); break;
            case "xe": case "tc": // an index or contents entry: a mark in the text, not text (round 37)
            case "stylesheet": case "info": case "themedata":
            case "datastore": case "xmlnstbl": case "rsidtbl": case "generator": case "revtbl":
                _st.Dest = Dest.Skip; break;

            // color-table component words
            case "red": _ctR = p ?? 0; _ctHasColor = true; break;
            case "green": _ctG = p ?? 0; _ctHasColor = true; break;
            case "blue": _ctB = p ?? 0; _ctHasColor = true; break;

            // images. \*\shppict wraps the modern (PNG/JPEG) pict — un-skip it only when its enclosing group
            // is body content (not inside \nonshppict or \header/\footer); \pict itself also stays inside Normal.
            case "shppict":
                if (_stack.Count == 0 || _stack.Peek().Dest == Dest.Normal) _st.Dest = Dest.Normal;
                break;
            case "nonshppict": _st.Dest = Dest.Skip; break;
            case "pict":
                bool shapePicture = _st.Dest == Dest.ShapeValue && _shapeProperty.ToString().Trim() == "pib" && !InPageChrome();
                if (_st.Dest == Dest.Normal || shapePicture)
                {
                    FlushRun();
                    _st.Dest = Dest.Pict;
                    _pictHex.Clear();
                    _pictMime = null;
                    _pictWTwips = _pictHTwips = 0;
                    _pictScaleX = _pictScaleY = 100;
                    _pictInShape = shapePicture;
                }
                break;
            case "pngblip": _pictMime = "image/png"; break;
            case "jpegblip": _pictMime = "image/jpeg"; break;
            case "arpicinl": _nextPictKind = 1; break; // ours: the next picture is inline (see WritePict)
            case "arpicblk": _nextPictKind = 2; break; // ours: the next picture is a block
            case "dibitmap": _pictMime = "dib"; break; // raw DIB (no BMP file header); wrapped in FinalizePict
            case "picwgoal": _pictWTwips = p ?? 0; break;
            case "pichgoal": _pictHTwips = p ?? 0; break;
            // The goal is the picture's own size; these are how much of it the text shows (round 37: a photo shrunk in Word
            // came in full size).
            case "picscalex": _pictScaleX = p is > 0 ? p.Value : 100; break;
            case "picscaley": _pictScaleY = p is > 0 ? p.Value : 100; break;

            default: break; // unknown control word: ignore (its text, if any, still flows)
        }
    }

    // A ';' closed one \colortbl entry. An entry with no \red/\green/\blue is the "auto" colour —
    // store it with zero alpha so MakeRun leaves the run's foreground at the default.
    private void CloseColorEntry()
    {
        _colors.Add(_ctHasColor
            ? Color.FromRgb((byte)_ctR, (byte)_ctG, (byte)_ctB)
            : Color.FromArgb(0, 0, 0, 0));
        _ctR = _ctG = _ctB = 0;
        _ctHasColor = false;
    }

    private void SetBold(bool v) { if (v != _st.Bold) FlushRun(); _st.Bold = v; }
    private void SetItalic(bool v) { if (v != _st.Italic) FlushRun(); _st.Italic = v; }
    private void SetUnderline(bool v) { if (v != _st.Underline) FlushRun(); _st.Underline = v; }
    private void SetStrike(bool v) { if (v != _st.Strike) FlushRun(); _st.Strike = v; }

    private void EmitUnicode(int code)
    {
        FlushBytes(); // keep order: any buffered code-page text comes before the unicode char
        // _skipMarkerText matters HERE too, and this is the path that carries it: a non-ASCII bullet goes
        // out as \uN, so gating only the byte path swallowed "1." and let "•" through.
        if ((_st.Dest == Dest.Normal || _st.Dest == Dest.PageChrome) && !_skipMarkerText)
        {
            if (code < 0) code += 65536; // RTF \u is signed 16-bit
            // \u carries one UTF-16 code UNIT (not a scalar): astral chars arrive as two \u (a surrogate
            // pair), so append the raw unit — consecutive halves recombine in the buffer. ConvertFromUtf32
            // would throw on a lone surrogate and drop emoji etc.
            if (code >= 0 && code <= 0xFFFF) _run.Append((char)code);
        }
        // A link address with non-ASCII (…/wiki/한글) is written as \uN too.
        else if (_st.Dest == Dest.FieldInst)
        {
            if (code < 0) code += 65536;
            FlushFieldInstBytes();
            if (code >= 0 && code <= 0xFFFF) _fldInst.Append((char)code);
        }
        else if (_st.Dest is Dest.ListText or Dest.LevelText)
        {
            if (code < 0) code += 65536;
            if (code >= 0 && code <= 0xFFFF) (_st.Dest == Dest.ListText ? _listTextChars : _levelText).Append((char)code);
        }
        else if (_st.Dest == Dest.FontTable)
        {
            if (code < 0) code += 65536;
            FlushFtblBytes();
            if (code >= 0 && code <= 0xFFFF) _ftblName.Append((char)code); // font names may arrive as \uN too
        }
        // Skip the spell-out fallback that follows a \uN (a plain char or a \'hh each count as one).
        for (int k = 0; k < _st.UnicodeSkip && _i < _s.Length; k++)
        {
            // A line break is not content (the main loop ignores it), so it is not the fallback character either:
            // counted, it was skipped in place of the "?" that then went into the text.
            while (_i < _s.Length && (_s[_i] == '\r' || _s[_i] == '\n')) _i++;
            if (_i >= _s.Length) break;
            if (_s[_i] == '\\')
                _i += (_i + 1 < _s.Length && _s[_i + 1] == '\'') ? 4 : 2; // skip \'hh or \symbol
            else if (_s[_i] == '{' || _s[_i] == '}') break;
            else _i++;
        }
    }

    // ---- building ----

    // True from a {\*\armkb|armkn} tag until the \tab that closes the list marker's literal text, which
    // this reader must NOT take as content (other readers render it — that is why it is written at all).
    private bool _skipMarkerText;

    // The gutter the writer folded into \li for the level last announced by {\*rlvl}.
    private int _pendingListGutter;

    // Also carries the exact marker style, and takes the list gutter back out of the indent: the writer
    // adds it to \li so other readers lay the item out.
    private void StartMarkerText(int? code)
    {
        if (code is { } c) _para.ListMarker = RtfDocumentFormatter.MarkerFromCode(c);
        if (_pendingListGutter > 0)
        {
            _para.Indent = Math.Max(0, _para.Indent - _pendingListGutter / 15.0);
            _pendingListGutter = 0;
        }
        _skipMarkerText = true;
    }

    private void AppendByte(char c)
    {
        if (_st.Dest == Dest.ListText) { _listTextChars.Append(c); return; }
        if (_st.Dest == Dest.LevelText) { _levelText.Append(c); return; }
        if ((_st.Dest != Dest.Normal && _st.Dest != Dest.PageChrome) || _skipMarkerText) return;
        if (c < 256) _bytes.Add((byte)c);
        else { FlushBytes(); _run.Append(c); }
    }

    private void FlushBytes()
    {
        if (_bytes.Count == 0) return;
        _run.Append(RunEnc.GetString(_bytes.ToArray()));
        _bytes.Clear();
    }

    // A literal character produced by a control word (\rquote, \emdash, …), after any pending code-page bytes.
    private void AppendChar(char ch)
    {
        if ((_st.Dest != Dest.Normal && _st.Dest != Dest.PageChrome) || _skipMarkerText) return;
        FlushBytes();
        _run.Append(ch);
    }

    // ---- font table (from the WinUI port) ----

    private void FontTableChar(char c)
    {
        if (c == ';') { CommitFontEntry(); return; }
        if (c < 256) _ftblBytes.Add((byte)c);
        else { FlushFtblBytes(); _ftblName.Append(c); }
    }

    private void FlushFtblBytes()
    {
        if (_ftblBytes.Count == 0) return;
        var enc = _ftblIndex >= 0 && _fontCodePages.TryGetValue(_ftblIndex, out var cp) ? CachedEnc(cp) : Enc;
        _ftblName.Append(enc.GetString(_ftblBytes.ToArray()));
        _ftblBytes.Clear();
    }

    private void CommitFontEntry()
    {
        FlushFtblBytes();
        if (_ftblIndex >= 0)
        {
            string name = _ftblName.ToString().Trim();
            if (name.Length > 0) _fontNames[_ftblIndex] = name;
        }
        _ftblName.Clear();
        _ftblIndex = -1;
    }

    // Windows \fcharsetN -> code page, for the CJK/legacy sets that matter here. Null = no override.
    private static int? CharsetCodePage(int charset) => charset switch
    {
        0 => 1252, 77 => 10000, 128 => 932, 129 => 949, 130 => 1361, 134 => 936, 136 => 950,
        161 => 1253, 162 => 1254, 163 => 1258, 177 => 1255, 178 => 1256,
        186 => 1257, 204 => 1251, 222 => 874, 238 => 1250,
        _ => null,
    };

    private Encoding CachedEnc(int codepage)
    {
        if (!_encCache.TryGetValue(codepage, out var e)) _encCache[codepage] = e = GetEncoding(codepage);
        return e;
    }

    // Pending BODY bytes decode with the current font's \fcharset code page when known, else the document's.
    // Text that names no font is in the document's default one (\deff). Its Western code page is not taken over the
    // document's own: writers leave \fcharset0 on a default font whatever the text is.
    private Encoding RunEnc => _fontCodePages.TryGetValue(_st.Font >= 0 ? _st.Font : _defaultFont, out var cp)
        && (_st.Font >= 0 || cp != 1252) ? CachedEnc(cp) : Enc;
    private int _defaultFont = -1;

    // ---- page chrome ({\header …} / {\footer …}) ----

    private bool _chromeIsHeader;      // which of the two the current group is
    private int _chromeDepth = -1;     // group depth that opened it, so the matching '}' is identifiable
    private bool _chromeNumbers;       // a \chpgn / page field was seen inside a footer
    private bool _chromeTextClosed;    // past the page-number placeholder: the rest is decoration
    private readonly StringBuilder _chromeText = new();

    private int _chromeNumberAt = -1;  // where in _chromeText a PAGE field stood

    private bool InPageChrome()
    {
        if (_st.Dest == Dest.PageChrome) return true;
        foreach (var s in _stack) if (s.Dest == Dest.PageChrome) return true;
        return false;
    }

    // Word's page number: a PAGE field, where \chpgn is what this writer uses. What stands between it and the number of
    // pages ("3 of 9") goes with the numbers; other text is the band's. The result of either is a number for one page, and
    // became the footer of them all (round 37).
    private void PageNumberField(bool total)
    {
        if (total && _chromeNumberAt < 0) return;
        _pageField = true;
        if (total) _chromeText.Length = Math.Min(_chromeText.Length, _chromeNumberAt);
        else
        {
            _chromeNumbers = true;
            if (_chromeNumberAt < 0) _chromeNumberAt = _chromeText.Length;
        }
    }

    private void StartPageChrome(bool header)
    {
        _chromeNumberAt = -1;
        _st.Dest = Dest.PageChrome;
        _chromeIsHeader = header;
        _chromeDepth = _stack.Count;
        _chromeText.Clear();
        _chromeTextClosed = false;
    }

    // \paperw/\paperh in twips, and whether \landscape was seen. Held until both dimensions are known,
    // since they arrive as separate control words and either order is legal.
    private int _paperW, _paperH;
    private bool _landscape;

    // Margins in twips, left/top/right/bottom, -1 until the file states one. They arrive as four separate
    // control words in any order, and a file may state only some — the rest keep our default.
    private readonly int[] _marginTwips = { -1, -1, -1, -1 };


    // Each stated margin, once the paper is known well enough to check it against. The paper may still be
    // Continuous here (a file that gives margins but no size, or a size we have no name for): its print
    // fallback is A4, which is what such a document would be printed on anyway.
    private void ApplyMargins()
    {
        double Side(int i, double fallback) => _marginTwips[i] >= 0 ? PageSetup.TwipsToMm(_marginTwips[i]) : fallback;
        var d = PageSetup.DefaultMargin;
        var m = new PageMargins(Side(0, d.Left), Side(1, d.Top), Side(2, d.Right), Side(3, d.Bottom));
        var ps = _doc.PageSetup;
        var (w, h) = PageSetup.PaperMillimetres(ps?.PageSize ?? Controls.RichEditorPageSize.Continuous,
                                                ps?.Orientation ?? Controls.RichEditorPageOrientation.Portrait);
        if (!PageSetup.IsUsableMargin(m, w, h))
        {
            // Not "keep what we had": an earlier call may have accepted these margins against the A4
            // fallback, and the paper the file went on to declare is smaller.
            if (_doc.PageSetup is { } stale) stale.Margin = PageSetup.DefaultMargin;
            return;
        }
        _doc.PageSetup ??= new PageSetup();
        _doc.PageSetup.Margin = m;
    }

    // Turns the paper dimensions back into a named page size by asking PaperDips for each candidate —
    // the same table the control lays out with, so a document written by this project comes back exactly.
    // Tolerance is 2 twips: the dimensions are rounded DIPs on the way out.
    private void MatchPaper()
    {
        if (_paperW <= 0 || _paperH <= 0) return;
        foreach (Controls.RichEditorPageSize size in Enum.GetValues<Controls.RichEditorPageSize>())
        {
            if (size == Controls.RichEditorPageSize.Continuous) continue;
            var orientation = _landscape
                ? Controls.RichEditorPageOrientation.Landscape
                : Controls.RichEditorPageOrientation.Portrait;
            var (w, h) = PageSetup.PaperDips(size, orientation);
            if (Math.Abs((int)Math.Round(w * 15) - _paperW) <= 2 && Math.Abs((int)Math.Round(h * 15) - _paperH) <= 2)
            {
                _doc.PageSetup ??= new PageSetup();
                _doc.PageSetup.PageSize = size;
                _doc.PageSetup.Orientation = orientation;
                // The margins may have arrived first and been checked against the A4 fallback; now that the
                // real paper is known, check them against it (an A5 file's margins can fit A4 and not A5).
                if (System.Array.Exists(_marginTwips, t => t >= 0)) ApplyMargins();
                return;
            }
        }
    }

    // Takes the text the chrome group accumulated and puts it on the document's PageSetup instead of into
    // the body. The model holds ONE line per band, so a multi-paragraph header collapses to its text with
    // single spaces — lossy, and honestly so: this reader has nowhere richer to put it.
    private void FinalizePageChrome()
    {
        FlushRun(); // banks whatever the last line collected

        string text = System.Text.RegularExpressions.Regex.Replace(_chromeText.ToString(), @"\s+", " ").Trim();
        _chromeText.Clear();
        _chromeDepth = -1;
        _chromeTextClosed = false;

        if (text.Length == 0 && !_chromeNumbers) return;
        _doc.PageSetup ??= new PageSetup();
        if (_chromeIsHeader)
        {
            if (text.Length > 0 && string.IsNullOrEmpty(_doc.PageSetup.Header)) _doc.PageSetup.Header = text;
        }
        else
        {
            if (text.Length > 0 && string.IsNullOrEmpty(_doc.PageSetup.Footer)) _doc.PageSetup.Footer = text;
            if (_chromeNumbers) _doc.PageSetup.ShowPageNumbers = true;
        }
        _chromeNumbers = false;
    }

    private void FlushRun()
    {
        FlushBytes();
        if (_run.Length == 0) return;
        if (_st.Hidden || _st.Deleted) { _run.Clear(); return; }
        // Page chrome banks its text instead of discarding it. This is the ONE place that has to know,
        // because FlushRun is called from everywhere — every group close, every font/bold change — and a
        // footer with a page-number field hit exactly that: the field's closing brace ran FlushRun with the
        // chrome destination still active and the footer text vanished.
        if (_st.Dest == Dest.PageChrome)
        {
            if (!_chromeTextClosed) _chromeText.Append(_run);
            _run.Clear();
            return;
        }
        if (_st.Dest != Dest.Normal) { _run.Clear(); return; }
        _para.Inlines.Add(MakeRun(_run.ToString()));
        _run.Clear();
    }

    // The instruction's text, its code-page bytes decoded as body text's are.
    private readonly List<byte> _fldBytes = new();
    private bool _pageField; // the field being read is a header or footer's page number

    private void FieldInstChar(char c)
    {
        if (c < 256) { _fldBytes.Add((byte)c); return; }
        FlushFieldInstBytes();
        _fldInst.Append(c);
    }

    private void FlushFieldInstBytes()
    {
        if (_fldBytes.Count == 0) return;
        _fldInst.Append(RunEnc.GetString(_fldBytes.ToArray()));
        _fldBytes.Clear();
    }

    // Called when a group holding \fldinst text closes. An empty buffer means a NESTED group inside the instruction
    // closed first — keep the already-captured URL instead of clobbering it.
    private void FinalizeFieldInst()
    {
        FlushFieldInstBytes();
        string inst = _fldInst.ToString().Trim();
        _fldInst.Clear();
        if (inst.Length == 0) return;
        if (InPageChrome())
        {
            string field = inst.Split(' ', 2)[0].ToUpperInvariant();
            if (field is "PAGE" or "NUMPAGES") { PageNumberField(total: field == "NUMPAGES"); return; }
        }
        int at = inst.IndexOf("HYPERLINK", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return;
        // The address is the first word that is neither a switch nor a switch's argument; \l names a place inside it. With
        // the first word taken as it stood, a link to a bookmark (HYPERLINK \l "bm") went to the address "\l".
        string? url = null, place = null;
        char sw = '\0';
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(inst[(at + 9)..], "\"([^\"]*)\"|(\\S+)"))
        {
            bool quoted = m.Groups[1].Success;
            string word = quoted ? m.Groups[1].Value : m.Groups[2].Value;
            if (!quoted && word.Length == 2 && word[0] == '\\') { sw = char.ToLowerInvariant(word[1]); continue; }
            if (sw == 'l') place = word;
            else if (sw is not ('o' or 't')) url ??= word;
            sw = '\0';
        }
        if (string.IsNullOrEmpty(url)) return; // a place in the source document, which has no address here
        if (!string.IsNullOrEmpty(place)) url += "#" + place;
        // A script link (javascript:, vbscript:, data:) is dropped as the HTML reader drops it.
        _pendingFieldUrl = HtmlDocumentFormatter.SafeHref(url);
    }

    private Run MakeRun(string text)
    {
        var r = new Run
        {
            Text = text,
            FontWeight = _st.Bold ? FontWeight.Bold : FontWeight.Normal,
            FontStyle = _st.Italic ? FontStyle.Italic : FontStyle.Normal,
            FontSize = _st.FontSize > 0 ? _st.FontSize : 10, // pt; body default
        };
        r.TextDecorations = RunDecorations.Make(_st.Underline, _st.Strike);
        if (_st.Color >= 0 && _st.Color < _colors.Count)
        {
            var col = _colors[_st.Color];
            if (col.A != 0) r.Foreground = new ImmutableSolidColorBrush(col);
        }
        foreach (int back in new[] { _st.Shade, _st.Highlight })
            if (back >= 0 && back < _colors.Count && _colors[back].A != 0)
                r.Background = new ImmutableSolidColorBrush(_colors[back]);
        r.NavigateUri = _st.LinkUrl; // non-null only inside a \fldrslt with a parsed HYPERLINK
        if (_fontNames.TryGetValue(_st.Font >= 0 ? _st.Font : _defaultFont, out var fam) && fam != "Default") r.FontFamily = fam; // "Default": this writer's \f0
        return r;
    }

    // The paragraph read so far, finished; the next one starts with its formatting. Paragraph properties hold until \pard
    // changes them, so "\pard\qc one\par two\par" is two centred lines — each paragraph used to start from nothing, and
    // only the first was (writers that repeat \pard every time, Word and this one, never showed it).
    private Paragraph TakeParagraph()
    {
        var done = _para;
        _para = new Paragraph
        {
            TextAlignment = done.TextAlignment, Indent = done.Indent, Background = done.Background,
            LineSpacing = done.LineSpacing, LineHeight = done.LineHeight,
            MarginTop = done.MarginTop, MarginBottom = done.MarginBottom, MarginRight = done.MarginRight,
            IsQuote = done.IsQuote, HeadingLevel = done.HeadingLevel,
            ListType = done.ListType, ListMarker = done.ListMarker, ListLevel = done.ListLevel,
        };
        _taken++;
        if (_style != 0 || _tight) _styleOf[done] = (_style, _tight);
        _anyTight |= _tight;
        _listCarried = done.ListType != ListKind.None;
        if (_listText is { } marker) { _listText = null; ApplyListText(done, marker); } // this paragraph's own, not carried
        else if (_ls > 0 && done.ListType == ListKind.None) ApplyListTable(done);
        return done;
    }

    private bool _listCarried; // _para's list format came from the paragraph before it
    private void ClearListFormat()
    {
        _para.ListType = ListKind.None; _para.ListMarker = ListMarkerStyle.Default; _para.ListLevel = 0;
        _listCarried = false;
    }

    // {\listtext …}: the marker Word worked out for this paragraph, and the level (\ilvlN) it is at. The group comes before
    // the \pard that sets the paragraph up, so it is applied when the paragraph ends.
    private string? _listText;
    private readonly StringBuilder _listTextChars = new();
    private int _listTextDepth = -1, _ilvl;

    // {\*\listtable}: each list's levels, as number format (\levelnfcN) and marker text; {\*\listoverridetable}: the list
    // each \lsN stands for.
    private readonly Dictionary<int, List<(int Format, string Text)>> _lists = new();
    private readonly Dictionary<int, int> _listOfLs = new();
    private List<(int Format, string Text)> _levels = new();
    private readonly StringBuilder _levelText = new();
    private int _levelTextDepth = -1, _ls, _overrideLs;
    private int? _overrideId;

    private void CommitOverride() { if (_overrideId is { } id && _overrideLs > 0) _listOfLs[_overrideLs] = id; }

    // The first character is the length; what follows (a stand-in for \uN, the closing semicolon) is not marker.
    private void FinalizeLevelText()
    {
        if (_levels.Count == 0 || _levelText.Length == 0) return;
        string text = _levelText.ToString(1, Math.Min(_levelText[0], _levelText.Length - 1));
        _levels[^1] = (_levels[^1].Format, text);
    }

    private void ApplyListTable(Paragraph p)
    {
        if (!_listOfLs.TryGetValue(_ls, out int id) || !_lists.TryGetValue(id, out var levels) || levels.Count == 0) return;
        var (format, text) = levels[Math.Min(_ilvl, levels.Count - 1)];
        if (format == 255 || text.Length == 0) return; // a level that shows no marker
        if (format == 23) { SetList(p, ListKind.Bullet, BulletStyle(text)); return; }
        SetList(p, ListKind.Ordered, format switch
        {
            2 => ListMarkerStyle.LowerRoman,
            3 => ListMarkerStyle.UpperAlpha,
            4 => ListMarkerStyle.LowerAlpha,
            0 when text.EndsWith(')') => ListMarkerStyle.DecimalParen,
            _ => ListMarkerStyle.Default, // 가나다, circled digits and the like: numbered, in a style this model has
        });
    }

    // By the character, or the letter that draws it in Wingdings (Word's and Hangul's bullets) or Courier New ("o").
    private static ListMarkerStyle BulletStyle(string text) => text switch
    {
        "o" or "○" or "◦" or "\u00A1" or "\uF0A1" => ListMarkerStyle.Circle,
        "\u00A7" or "\uF0A7" or "▪" or "■" or "n" or "\uF06E" => ListMarkerStyle.Square,
        "-" or "–" or "—" => ListMarkerStyle.Dash,
        _ => ListMarkerStyle.Default,
    };

    private void SetList(Paragraph p, ListKind kind, ListMarkerStyle style)
    {
        p.ListType = kind;
        p.ListMarker = style;
        p.ListLevel = _ilvl;
        // \li holds the gutter the marker hangs in, which is the list's here and not the author's indent (StartMarkerText).
        p.Indent = Math.Max(0, p.Indent - RtfDocumentFormatter.ListGutterTwips(p.ListLevel) / 15.0);
    }

    private void ApplyListText(Paragraph p, string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        // "1." "2)" "1.1." "a)" "(iv)" "가." are numbers; anything else — a symbol, Wingdings' letters, Courier's "o" — a bullet.
        string body = text.Trim('(', ')', '[', ']', '.', ':', '-', ' ');
        bool ordered = body.Length > 0 && body.All(c => char.IsLetterOrDigit(c) || c is '.' or '-')
            && (char.IsAsciiDigit(body[0]) || (text.Length > body.Length && body.Length <= 8));
        SetList(p, ordered ? ListKind.Ordered : ListKind.Bullet, !ordered ? BulletStyle(text)
            : char.IsAsciiDigit(body[0]) ? (text.EndsWith(')') ? ListMarkerStyle.DecimalParen : ListMarkerStyle.Default)
            : body.All(c => c is 'i' or 'v' or 'x') ? ListMarkerStyle.LowerRoman
            : char.IsAsciiLetterLower(body[0]) ? ListMarkerStyle.LowerAlpha
            : char.IsAsciiLetterUpper(body[0]) ? ListMarkerStyle.UpperAlpha
            : ListMarkerStyle.Default);
    }

    private void EndParagraph()
    {
        // Inside a cell, \par is a real paragraph break, as on the WinUI control (2026-11-09): the model holds several
        // paragraphs per cell, and folding them into one paragraph with newlines lost each one's format on every
        // Word/HWP paste and on this library's own RTF round trip.
        if (_curRow != null)
        {
            FlushRun();
            // A blank line in the cell too: only a paragraph with something in it was kept.
            if (_para.Inlines.Count == 0) _para.Inlines.Add(HeadingStyle.EmptyRun(_para.HeadingLevel));
            AddToCell(TakeParagraph());
            return;
        }
        FlushRun();
        FinalizeTable(); // a normal paragraph ends any table that was being built

        // RTF has no block picture: the writer emits one as `\pard <pict>\par`, so that \par TERMINATES
        // the image's own paragraph rather than starting a new one. Reading it as content added a blank
        // paragraph after every image — and another on the next cycle, and the next, so a document saved
        // and reopened a few times grew a gap under each picture.
        //
        // A blank line the author really did put under an image still survives: the writer emits it as
        // its OWN `\pard\par`, so the first \par is consumed here and the second one lands as usual.
        bool structural = _imageOwnsNextPar && _para.Inlines.Count == 0;
        _imageOwnsNextPar = false;
        if (structural) return;

        // An empty paragraph carrying a bottom border is a horizontal rule (see the \brdrb case).
        if (_paraBottomBorder && _para.Inlines.Count == 0)
        {
            _paraBottomBorder = false;
            _doc.Blocks.Add(new DividerBlock());
            TakeParagraph();
            return;
        }
        _paraBottomBorder = false;
        // A blank line holds one empty run, as the editor's own empty paragraphs do: with none, a blank line the editor
        // added and saved came back different, and the same document saved as different JSON (2026-11-08). In a heading it
        // carries the heading's look.
        if (_para.Inlines.Count == 0) _para.Inlines.Add(HeadingStyle.EmptyRun(_para.HeadingLevel));
        _doc.Blocks.Add(TakeParagraph());
    }

    // True immediately after a block picture was added, while its terminating \par is still pending.
    private bool _imageOwnsNextPar;
    private int _nextPictKind; // {\*\arpicinl} = 1, {\*\arpicblk} = 2, none = 0 (decide by size)
    // True while the paragraph being read carries a bottom border (\brdrb) — see EndParagraph.
    private bool _paraBottomBorder;

    // \sl / \slmult state (line spacing; see the "sl"/"slmult" cases).
    private int _slTwips;
    private bool _slMult;

    private void ApplyLineSpacingWords()
    {
        if (_slTwips == 0) { _para.LineSpacing = double.NaN; _para.LineHeight = double.NaN; return; }
        // \slmult is Word's multiple of the natural line (≈1.2 × the size); LineSpacing is HWP's ratio of
        // the size, so ratio = N/240 × 1.2 = N/200 (the writer's inverse).
        if (_slMult) { _para.LineSpacing = _slTwips / 200.0; _para.LineHeight = double.NaN; }
        // In double: Math.Abs(int.MinValue) throws, and one \sl-2147483648 emptied the whole document (2026-11-08).
        else { _para.LineHeight = Math.Abs((double)_slTwips) / 15.0; _para.LineSpacing = double.NaN; } // "at least" ≈ exact
    }

    // ---- tables ----

    private void StartRow()
    {
        _tableRows ??= new List<List<TableCell>>();
        _curRow ??= new List<TableCell>();
        _curCellx = new List<int>(); // \cellx for this row follows \trowd
        _curCellProps = new List<CellProps>();
        _curRowProps = default;
        _pendingCell = default;
        TakeParagraph();     // first cell's content
    }

    private void EndCell()
    {
        if (_curRow == null) StartRow();
        int col = _curRow!.Count;
        var cell = TakeCell(childDepth: 2);
        // The row definition precedes the cells' content, so this column's shading is already known.
        if (col < _curCellProps.Count) ApplyCellProps(cell, _curCellProps[col]);
        _curRow.Add(cell);
    }

    private void ApplyCellProps(TableCell cell, CellProps props)
    {
        if (props.Shading > 0 && props.Shading < _colors.Count && _colors[props.Shading] is { A: not 0 } bg)
            cell.Background = new ImmutableSolidColorBrush(bg);
        cell.VerticalAlignment = props.VAlign;
    }

    // \nestcell ends one cell of the nested row at the current depth. That cell may itself contain the
    // table one level deeper, which is why it goes through the same builder as a top-level cell.
    private void EndNestedCell()
    {
        int depth = Math.Max(2, _itap);
        if (!_nestRow.TryGetValue(depth, out var row)) _nestRow[depth] = row = new List<TableCell>();
        row.Add(TakeCell(depth + 1));
    }

    // \nestrow ends the nested row at the current depth. It arrives inside {\*\nesttableprops …}, which
    // is an ignorable destination, so this one is deliberately NOT gated on the destination — a reader
    // that supports nesting has to act on it there. The row's definition is in that same group.
    private void EndNestedRow()
    {
        int depth = Math.Max(2, _itap);
        if (!_nestRow.TryGetValue(depth, out var row) || row.Count == 0) return;
        if (!_nestRows.TryGetValue(depth, out var rows)) _nestRows[depth] = rows = new List<List<TableCell>>();
        rows.Add(row);
        _nestRow.Remove(depth);
        for (int i = 0; i < row.Count && i < _nestCellProps.Count; i++) ApplyCellProps(row[i], _nestCellProps[i]);
        if (!_nestDefs.TryGetValue(depth, out var defs)) _nestDefs[depth] = defs = (new(), new(), new());
        defs.Cellx.Add(_nestCellx);
        defs.Props.Add(_nestCellProps);
        defs.Rows.Add(_nestRowProps);
        _nestCellx = new();
        _nestCellProps = new();
        _nestRowProps = default;
    }

    // The table whose rows are finished at `depth`, taken out; null when there is none, or a row of it is still open.
    private TableBlock? TakeNested(int depth)
    {
        if (_nestRow.ContainsKey(depth) || !_nestRows.Remove(depth, out var rows)) return null;
        _nestDefs.Remove(depth, out var defs);
        return MakeTable(rows, defs.Cellx, defs.Props, defs.Rows);
    }

    // A table from its rows: the grid, the merges, the indent and the row heights.
    private TableBlock? MakeTable(List<List<TableCell>>? rows, List<List<int>>? cellxRows, List<List<CellProps>>? props, List<RowProps>? rowProps)
    {
        // Where the table begins; its \cellx count from the margin, not from there. Counted from 0, the first column of a
        // table set in by an inch was an inch wider. Not where it says, when that is not left of every column edge.
        int origin = rowProps is { Count: > 0 } ? Math.Max(-1440, rowProps.Min(r => r.Left)) : 0;
        if (origin != 0 && cellxRows != null)
        {
            if (cellxRows.Any(row => row.Any(x => x <= origin))) origin = 0;
            else cellxRows = cellxRows.ConvertAll(row => row.ConvertAll(x => (int)Math.Min(int.MaxValue, (long)x - origin)));
        }
        if (BuildTable(rows, cellxRows) is not { } tb) return null;
        ApplyMerges(tb, props, cellxRows);
        tb.Indent = Math.Max(0, origin / 15.0); // a row begins a little left of the text in many a Word table
        // A row's height is a least height in the model; "exactly" (negative) is one too, which cuts no text off.
        if (rowProps != null && rowProps.Exists(r => r.Height != 0))
            for (int r = 0; r < tb.Rows; r++) tb.RowHeights.Add(r < rowProps.Count ? Math.Abs(rowProps[r].Height / 15.0) : 0);
        return tb;
    }

    // A paragraph of the cell being filled at the current depth. A nested table before it is finished with, and goes in
    // ahead of it: held until the cell closed, two nested tables came out as one, after the text between them.
    private void AddToCell(Paragraph para)
    {
        if (!_cellPending.TryGetValue(_itap, out var pending)) _cellPending[_itap] = pending = new List<Block>();
        if (TakeNested(_itap + 1) is { } nested) pending.Add(nested);
        pending.Add(para);
    }

    private readonly ImportCellBudget _cellBudget = new(); // shared by the document's tables

    // The cell that just ended: the paragraphs it collected, the table nested one level deeper (if any),
    // and the paragraph currently being filled — in the order they appeared.
    private TableCell TakeCell(int childDepth)
    {
        FlushRun();
        var cell = new TableCell(TakeParagraph());

        // A nested row left open (no \nestrow seen, e.g. truncated input) still counts.
        int saved = _itap;
        _itap = childDepth;
        EndNestedRow();
        _itap = saved;

        int at = 0;
        if (_cellPending.TryGetValue(childDepth - 1, out var pending))
        {
            _cellPending.Remove(childDepth - 1);
            foreach (var b in pending) cell.Blocks.Insert(at++, b);
        }
        if (TakeNested(childDepth) is { } inner) cell.Blocks.Insert(at, inner);
        return cell;
    }

    // \itap<N> switches nesting depth. Going deeper closes the text collected so far as a paragraph of
    // the cell being filled, so "text, then a nested table" keeps that order instead of the text being
    // swallowed into the nested table's first cell.
    // Tables nested deeper than this are read as this deep. \itap had no bound, and every level is one more round
    // of the renderer's recursion: a few hundred levels — tens of KB of RTF — overflowed the stack, which no
    // handler can catch (round 35). The HTML reader bounds the same thing through its DOM depth.
    internal const int MaxNesting = 32;

    private void SetItap(int depth)
    {
        depth = Math.Clamp(depth, 1, MaxNesting);
        if (depth == _itap) return;
        if (depth > _itap)
        {
            // The writer terminates the cell's own paragraph with \par before descending into a nested table
            // (WriteCellContent.CloseBeforeNested); a cell's \par ends a paragraph (EndParagraph), so that break is
            // already the paragraph boundary and leaves nothing behind.
            FlushRun();
            // The paragraph belongs to the cell being filled at the CURRENT depth, not the deeper one.
            if (_para.Inlines.Count > 0) AddToCell(TakeParagraph());
        }
        _itap = depth;
    }

    private void EndRow()
    {
        if (_curRow == null) return;
        _tableRows ??= new List<List<TableCell>>();
        _tableRows.Add(_curRow);
        _curRow = null;
        (_tableCellProps ??= new List<List<CellProps>>()).Add(_curCellProps);
        (_tableCellxRows ??= new List<List<int>>()).Add(_curCellx);
        (_tableRowProps ??= new List<RowProps>()).Add(_curRowProps);
    }

    private void FinalizeTable()
    {
        var rows = _tableRows;
        var cellxRows = _tableCellxRows;
        var props = _tableCellProps;
        var rowProps = _tableRowProps;
        _tableRows = null;
        _curRow = null;
        _tableCellxRows = null;
        _tableCellProps = null;
        _tableRowProps = null;
        bool inline = _nextTableInline;
        _nextTableInline = false;
        // What is nested in a table is taken out when the cell around it closes. Anything left was orphaned by cut-off
        // input, and the NEXT table's first cell picked it up.
        _nestRow.Clear();
        _nestRows.Clear();
        _nestDefs.Clear();
        _cellPending.Clear();
        _itap = 1;
        if (MakeTable(rows, cellxRows, props, rowProps) is not { } table) return;

        if (inline && _inlineTableOpensLine) { _para.Inlines.Insert(0, new InlineTable { Table = table, Parent = _para }); return; }
        // Marked as an inline table by our own writer: put it back on the preceding paragraph's line
        // and continue that paragraph, so "text, table, more text" is one line again instead of three
        // blocks. The host paragraph was closed by the \par the writer emits before the table.
        if (inline && _doc.Blocks.Count > 0 && _doc.Blocks[_doc.Blocks.Count - 1] is Paragraph host)
        {
            _doc.Blocks.RemoveAt(_doc.Blocks.Count - 1);
            var it = new InlineTable { Table = table };
            it.Parent = host;
            host.Inlines.Add(it);
            // Whatever the current paragraph has collected is the text that followed the table.
            foreach (var inl in new List<Inline>(_para.Inlines))
            {
                _para.Inlines.Remove(inl);
                inl.Parent = host;
                host.Inlines.Add(inl);
            }
            _para = host; // the caller adds it back
            return;
        }
        _doc.Blocks.Add(table);
    }

    // Rebuilds the merge spans from the row definitions' \clmgf/\clmrg and \clvmgf/\clvmrg flags.
    // A merged region is an anchor cell followed by continuation cells to its right and/or below;
    // MergeCells folds the (empty) covered cells into it and stamps the spans.
    private static void ApplyMerges(TableBlock tb, List<List<CellProps>>? props, List<List<int>>? cellxRows)
    {
        var grid = UnionGrid(cellxRows);
        var gridIndex = GridIndex(grid);

        // Collect geometry-based horizontal spans first without mutating tb yet, so 2D merges (horizontal +
        // vertical) can be applied in one O(spanArea) MergeCells call rather than triggering TableBlock's
        // full-grid rescan on every already-merged anchor cell.
        var geomEnd = new int[tb.Rows, tb.Columns]; // 0 = none, else endCol + 1
        if (grid != null && cellxRows != null)
        {
            for (int r = 0; r < tb.Rows && r < cellxRows.Count; r++)
            {
                var bounds = cellxRows[r];
                int prev = 0;
                foreach (int right in bounds)
                {
                    int start = prev == 0 ? 0 : (gridIndex.TryGetValue(prev, out int pi) ? pi + 1 : -1);
                    int end = gridIndex.GetValueOrDefault(right, -1);
                    prev = right;
                    if (start < 0 || end < 0 || end <= start || start >= tb.Columns) continue;
                    if (end >= tb.Columns) end = tb.Columns - 1;
                    geomEnd[r, start] = end + 1;
                }
            }
        }

        // Pass 1: flag-based merges (\clmgf/\clmrg, \clvmgf/\clvmrg), folding in any geometry horizontal span
        // on the same anchor so each 2D region is merged once while all its cells are still 1×1.
        if (props != null)
        {
            var propGrid = new CellProps[tb.Rows, tb.Columns];
            for (int r = 0; r < tb.Rows && r < props.Count; r++)
            {
                var row = props[r];
                var bounds = cellxRows != null && r < cellxRows.Count ? cellxRows[r] : null;
                if (grid != null && bounds != null && bounds.Count > 0)
                {
                    int prev = 0;
                    for (int i = 0; i < row.Count && i < bounds.Count; i++)
                    {
                        int at = prev == 0 ? 0 : (gridIndex.TryGetValue(prev, out int pi) ? pi + 1 : -1);
                        if (at >= 0 && at < tb.Columns) propGrid[r, at] = row[i];
                        prev = bounds[i];
                    }
                }
                else
                {
                    for (int c = 0; c < tb.Columns && c < row.Count; c++) propGrid[r, c] = row[c];
                }
            }

            for (int r = 0; r < tb.Rows; r++)
            {
                for (int c = 0; c < tb.Columns; c++)
                {
                    var cellProp = propGrid[r, c];
                    if (!cellProp.HMergeFirst && !cellProp.VMergeFirst) continue;
                    if (tb.IsCovered(r, c)) continue;

                    int c1 = c;
                    if (cellProp.HMergeFirst)
                        while (c1 + 1 < tb.Columns && propGrid[r, c1 + 1].HMergeCont) c1++;
                    if (geomEnd[r, c] > 0)
                        c1 = Math.Max(c1, Math.Min(tb.Columns - 1, geomEnd[r, c] - 1));

                    int r1 = r;
                    if (cellProp.VMergeFirst)
                        while (r1 + 1 < tb.Rows && propGrid[r1 + 1, c].VMergeCont) r1++;

                    if (r1 > r || c1 > c)
                    {
                        tb.MergeCells(r, c, r1, c1);
                        for (int rr = r; rr <= r1; rr++)
                            for (int cc = c; cc <= c1; cc++)
                                geomEnd[rr, cc] = 0;
                    }
                }
            }
        }

        // Pass 2: remaining pure horizontal merges from \cellx geometry.
        for (int r = 0; r < tb.Rows; r++)
        {
            for (int c = 0; c < tb.Columns; c++)
            {
                int endPlusOne = geomEnd[r, c];
                if (endPlusOne <= 0 || tb.IsCovered(r, c)) continue;
                int end = Math.Min(tb.Columns - 1, endPlusOne - 1);
                if (end > c) tb.MergeCells(r, c, r, end);
            }
        }
    }

    // The union of every row's \cellx boundaries: the column grid the rows are laid onto. A row with
    // fewer boundaries than the union has horizontally merged cells, and which boundaries it SKIPS says
    // where. Null when no row declared any (damaged input).
    private static List<int>? UnionGrid(List<List<int>>? cellxRows)
    {
        if (cellxRows == null) return null;
        var all = new SortedSet<int>();
        foreach (var row in cellxRows)
            foreach (int x in row)
                if (x > 0) all.Add(x);
        return all.Count > 0 ? new List<int>(all) : null;
    }

    // Boundary -> its column in the grid. The readers used List.IndexOf once per cell, quadratic in a row's
    // boundaries, and a file can declare as many as it likes.
    private static Dictionary<int, int> GridIndex(List<int>? grid)
    {
        var index = new Dictionary<int, int>();
        if (grid != null) for (int i = 0; i < grid.Count; i++) index[grid[i]] = i;
        return index;
    }

    // Rows of cells -> a TableBlock. Shared by the top-level table and the nested ones, so both get the
    // same shape (spans reset to 1 here — ApplyMerges stamps them — and widths from the union grid).
    private TableBlock? BuildTable(List<List<TableCell>>? rows, List<List<int>>? cellxRows)
    {
        if (rows == null || rows.Count == 0) return null;
        int rowCount = TableBlock.ImportRows(rows.Count);
        if (rowCount == 0) return null;

        var grid = UnionGrid(cellxRows);
        int cols = grid?.Count ?? 0;
        // Without boundaries (damaged input) fall back to the widest row, which is what
        // this did before merges could be read off the geometry at all.
        for (int r = 0; r < rowCount; r++) if (rows[r].Count > cols) cols = rows[r].Count;
        if (cols == 0) return null;
        long own = 0;
        foreach (var row in rows) own += row.Count;
        cols = _cellBudget.Columns(rowCount, cols, own); // cells past it are not placed (the `at < cols` below)
        var gridIndex = GridIndex(grid);

        var tb = new TableBlock(rowCount, cols);
        tb.Cells.Clear();
        for (int r = 0; r < rowCount; r++)
        {
            var src = rows[r];
            var cells = new List<TableCell>(cols);
            for (int c = 0; c < cols; c++) cells.Add(new TableCell());

            // Place each cell at the grid column its LEFT edge falls on. Cells that span several grid
            // columns leave the covered ones as the empty placeholders above; ApplyMerges folds them in.
            var bounds = cellxRows != null && r < cellxRows.Count ? cellxRows[r] : null;
            if (grid != null && bounds != null && bounds.Count > 0)
            {
                int prev = 0;
                for (int i = 0; i < src.Count && i < bounds.Count; i++)
                {
                    int at = gridIndex.GetValueOrDefault(prev, -1); // prev is the boundary to this cell's left
                    at = prev == 0 ? 0 : (at < 0 ? -1 : at + 1);
                    if (at >= 0 && at < cols) cells[at] = src[i];
                    prev = bounds[i];
                }
            }
            else
            {
                for (int c = 0; c < cols && c < src.Count; c++) cells[c] = src[c];
            }
            tb.Cells.Add(cells);
        }
        tb.Rows = rowCount;
        tb.Columns = cols;
        // Column widths from the union grid (cumulative right boundaries in twips → px /15).
        if (grid != null)
        {
            tb.ColumnWidths.Clear();
            int prev = 0;
            for (int c = 0; c < cols; c++)
            {
                int boundary = c < grid.Count ? grid[c] : prev + 1500;
                double wpx = (boundary - prev) / 15.0;
                tb.ColumnWidths.Add(wpx); // positive: the grid is sorted, distinct and above 0. A few px where two rows' edges nearly meet (it was made 100, round 37)
                prev = boundary;
            }
        }
        tb.ColSpans.Clear();
        tb.RowSpans.Clear();
        for (int r = 0; r < rowCount; r++)
        {
            var cs = new List<int>(cols);
            var rs = new List<int>(cols);
            for (int c = 0; c < cols; c++) { cs.Add(1); rs.Add(1); }
            tb.ColSpans.Add(cs);
            tb.RowSpans.Add(rs);
        }
        return tb;
    }

    // ---- images ----

    private int _pictScaleX = 100, _pictScaleY = 100;
    // The shape being read: its rectangle (left, top, right, bottom, twips), the property whose value is next, and whether
    // it gave a picture.
    private int[] _shapeRect = new int[4];
    private readonly StringBuilder _shapeProperty = new();
    private bool _shapeHasPicture, _pictInShape;

    // Decodes the accumulated \pict bytes and places the image: small (<64px) inline, larger as its
    // own block. Twips → px is /15 (1440 twips = 96 px/in). Unsupported blips or undecodable bytes drop.
    private void FinalizePict()
    {
        var hex = _pictHex.ToString();
        _pictHex.Clear();
        int kind = _nextPictKind; _nextPictKind = 0; // taken before any early return, so a dropped picture's marker is not the next one's
        if (_st.Hidden || _st.Deleted) return;
        if (hex.Length < 8 || hex.Length > DocumentPackage.MaxPictureBytes * 2) return;
        var bytes = HexToBytes(hex);
        if (bytes == null || bytes.Length == 0 || ImageInfo.TooLargeToDecode(bytes)) return;
        // \dibitmap carries a header-less DIB: a BITMAPFILEHEADER makes it a BMP. No blip keyword at all: sniff the
        // bytes — some writers omit it but embed a decodable picture (WMF/EMF still fail and are dropped). From the port.
        if (_pictMime == "dib") { bytes = WrapDibAsBmp(bytes); if (bytes == null) return; _pictMime = "image/bmp"; }
        else if (_pictMime == null)
        {
            var (sw, sh) = ImageInfo.GetPixelSize(bytes);
            if (sw <= 0 || sh <= 0) return;
            _pictMime = ImageMime.Detect(bytes);
        }

        double w = _pictWTwips > 0 ? _pictWTwips / 15.0 : 0;
        double h = _pictHTwips > 0 ? _pictHTwips / 15.0 : 0;
        Avalonia.Media.Imaging.Bitmap? bmp = null;
        if (w <= 0 || h <= 0)
        {
            try { bmp = ImageInfo.Decode(bytes); } // bounded: see ImageInfo.MaxDecodePixels
            // not a decodable PNG/JPEG after all
            catch (Exception ex) { RichEditorDiagnostics.Report(ex); return; }
            w = bmp.Size.Width; h = bmp.Size.Height;
        }
        w *= _pictScaleX / 100.0; h *= _pictScaleY / 100.0;
        if (_pictInShape)
        {
            double rw = ((double)_shapeRect[2] - _shapeRect[0]) / 15, rh = ((double)_shapeRect[3] - _shapeRect[1]) / 15;
            if (rw > 0 && rh > 0) (w, h) = (rw, rh);
            _shapeHasPicture = true;
        }
        string mime = ImageMime.Detect(bytes);

        // A picture inside a table row belongs to the cell being built. Splicing it out as a block
        // would push the cell's half-built paragraph into the document body — a photo in a Word/HWP
        // table came out beside the table, with the surrounding text reordered. Keep it inline.
        bool inlinePic = kind == 1 || (kind != 2 && w < 64 && h < 64);
        if (inlinePic || _curRow != null)
        {
            var img = new InlineImage { Width = w, Height = h };
            img.SetImageData(bytes, mime, bmp);
            _para.Inlines.Add(img);
        }
        else
        {
            // A table is not appended to the document until FinalizeTable runs, and until then it is
            // only pending rows — so a picture that follows `\row` would be added FIRST and end up
            // ahead of the table it came after. Every other block append goes through EndParagraph,
            // which finalizes; this one has to do the same.
            FinalizeTable();
            if (_para.Inlines.Count > 0) _doc.Blocks.Add(TakeParagraph());
            var ib = new ImageBlock { Width = w, Height = h };
            ib.SetImageData(bytes, mime, bmp);
            _doc.Blocks.Add(ib);
            _imageOwnsNextPar = true;
        }
    }

    private static byte[]? WrapDibAsBmp(byte[] dib)
    {
        if (dib.Length < 40) return null;
        int hdr = BitConverter.ToInt32(dib, 0);
        if (hdr != 40 && hdr != 108 && hdr != 124) return null; // BITMAPINFO/V4/V5 header sizes
        int bitCount = BitConverter.ToUInt16(dib, 14);
        if (bitCount is not (1 or 4 or 8 or 16 or 24 or 32)) return null;
        int compression = BitConverter.ToInt32(dib, 16);
        uint clrUsed = BitConverter.ToUInt32(dib, 32);
        long palette = 0;
        if (bitCount <= 8)
        {
            long maxColors = 1L << bitCount;
            if (clrUsed > maxColors) return null;
            palette = (clrUsed > 0 ? clrUsed : maxColors) * 4L;
        }
        long masks = hdr == 40 && compression == 3 ? 12L : 0L; // BI_BITFIELDS masks follow a plain header
        long offset = 14L + hdr + masks + palette;
        if (offset < 14 || offset > 14L + dib.Length) return null;
        var bmp = new byte[14 + dib.Length];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BitConverter.GetBytes(bmp.Length).CopyTo(bmp, 2);
        BitConverter.GetBytes((int)offset).CopyTo(bmp, 10);
        dib.CopyTo(bmp, 14);
        return bmp;
    }

    private static byte[]? HexToBytes(string hex)
    {
        if ((hex.Length & 1) != 0) hex = hex.Substring(0, hex.Length - 1); // ignore a trailing nibble
        var bytes = new byte[hex.Length / 2];
        for (int k = 0; k < bytes.Length; k++)
            if (!byte.TryParse(hex.AsSpan(k * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bytes[k]))
                return null;
        return bytes;
    }

    private static Encoding GetEncoding(int codepage)
    {
        try { return Encoding.GetEncoding(codepage); }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); return Encoding.Latin1; }
    }
}

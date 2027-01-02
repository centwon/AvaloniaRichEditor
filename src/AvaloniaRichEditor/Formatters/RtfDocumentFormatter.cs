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

    private enum Dest { Normal, Skip, ColorTable, Pict, PageChrome, FieldInst, FontTable, ListText, NestProps, ListTable, LevelText, ListOverrides, ShapeName, ShapeValue, ColumnWidths }

    private struct State
    {
        public bool Bold, Italic, Underline, Strike;
        public bool Hidden, Deleted; // \v, and \deleted (Track Changes): text Word does not show, so none of the document's
        public double FontSize;   // points; 0 = use the run default
        public int Color;         // index into _colors; -1 = default (black)
        public int Highlight;     // index into _colors (\highlightN); -1 = none
        public int Shade;         // the same for \chcbpatN, Word's shading of text; the highlight goes over it
        public int Pattern, PatternColor; // \chshdngN: N/100 percent of \chcfpatN over the shade
        public string? LinkUrl;   // hyperlink applied to runs inside a \fldrslt group; null = none
        public bool LinkUnmarked; // that link has no underline of its own
        public int Font;          // index into _fontNames (\fN); -1 = default font
        public Dest Dest;
        public int UnicodeSkip;   // chars to swallow after a \uN (set by \ucN)
        public bool InChrome;     // inside a \header or \footer group, whatever the destination here
        public bool BodyShape;    // inside a shape of the body: not a header's, nor a comment's
        public bool InBox;        // inside a text box, which has been asked for a table (see "shptxt")
        public int ShapeFrom;     // _shapeContents where the shape (or group of shapes) around this began
        public bool InTable;      // \intbl: the paragraph is a cell's, whether or not a \trowd came first
        public ParaFormat? Para;  // the paragraph's formatting where the group opened (see CloseGroupFormat) …
        public int Taken;         // … and how many paragraphs had ended by then
    }

    // What \pard resets, as it was at one place in the file …
    private readonly record struct ParaValues(TextAlignment Align, double Indent, IBrush? Fill, double Spacing, double Height,
        double Top, double Bottom, double Right, bool Quote, int Heading, ListKind List, ListMarkerStyle Marker, int Level,
        int SlTwips, bool SlMult, int Ilvl, int Ls, int Style, bool Tight, int Li, TabWord[]? Tabs);
    // … and the one object every group that opened there holds.
    private sealed class ParaFormat(ParaValues values) { public readonly ParaValues Values = values; }

    private ParaFormat? _lastFormat;
    private int _taken; // paragraphs ended so far
    private int _style; // \sN
    private bool _tight; // \contextualspace

    private void OpenGroup()
    {
        _st.Para = null;
        if (_st.Dest == Dest.Normal)
        {
            var now = new ParaValues(_para.TextAlignment, _para.Indent, _para.Background, _para.LineSpacing, _para.LineHeight,
                _para.MarginTop, _para.MarginBottom, _para.MarginRight, _para.IsQuote, _para.HeadingLevel,
                _para.ListType, _para.ListMarker, _para.ListLevel, _slTwips, _slMult, _ilvl, _ls, _style, _tight, _liTwips, _tabs);
            // One object for all the groups of a paragraph: a file may be nothing but opening braces. (And none made only
            // to be looked at: Word puts every run in a group, and each made one to find it was the last one again.)
            if (_lastFormat is not { } last || !last.Values.Equals(now)) _lastFormat = new ParaFormat(now);
            _st.Para = _lastFormat;
            _st.Taken = _taken;
        }
        _stack.Push(_st);
    }

    // A paragraph's formatting ends with the group it was given in, as Word reads it: "{\pard\qc Title\par}Body\par" has a
    // centred title and a plain body. One that goes on past the group keeps what it was given there, which Word drops too,
    // but not the line spacing: that is Hangul's (see the writer's PlanSpacing). (_st is the state the group opened with.)
    private void CloseGroupFormat()
    {
        if (_st.Para is not { } format) return;
        ref readonly ParaValues f = ref format.Values; // not a copy: it is twenty-one values, and most groups end without needing one
        if (_st.Taken == _taken)
        {
            if (_slTwips == 0) return; // none was given, or {\*\arsl} took it away
            (_para.LineSpacing, _para.LineHeight, _slTwips, _slMult) = (f.Spacing, f.Height, f.SlTwips, f.SlMult);
            return;
        }
        if (_para.Inlines.Count > 0 && OnlyClosingBracesFollow()) return;
        (_para.TextAlignment, _para.Indent, _para.Background) = (f.Align, f.Indent, f.Fill);
        (_para.LineSpacing, _para.LineHeight) = (f.Spacing, f.Height);
        (_para.MarginTop, _para.MarginBottom, _para.MarginRight) = (f.Top, f.Bottom, f.Right);
        (_para.IsQuote, _para.HeadingLevel) = (f.Quote, f.Heading);
        (_para.ListType, _para.ListMarker, _para.ListLevel) = (f.List, f.Marker, f.Level);
        (_slTwips, _slMult, _ilvl, _ls, _style, _tight) = (f.SlTwips, f.SlMult, f.Ilvl, f.Ls, f.Style, f.Tight);
        (_liTwips, _tabs) = (f.Li, f.Tabs);
        _listCarried = f.List != ListKind.None;
    }

    // A file may end inside its last paragraph, and that one in the group it began in ("{\pard\tx1440 a\par b}}", in files
    // WPTools wrote: issue #132): the braces that close the file are not the end of its format, which Word takes them for.
    // Asked at the '}' of a group; one answer holds for all the braces that were looked at, however many there are.
    private int _closersTo; // from the brace asked about last up to here there are only closing braces and line ends …
    private bool _closersEndFile; // … which close the file (a note: its group), or the input ends with them

    private bool OnlyClosingBracesFollow()
    {
        if (_i < _closersTo) return _closersEndFile;
        int open = _stack.Count;
        for (_closersTo = _i + 1; open > 0 && _closersTo < _s.Length && _s[_closersTo] is '}' or '\r' or '\n'; _closersTo++)
            if (_s[_closersTo] == '}') open--;
        return _closersEndFile = open == 0 || _closersTo >= _s.Length;
    }

    // Tab stops (\tx), as the file has them: from the margin, while the model measures from the text start, which is known
    // when the paragraph ends (its \li, and whether it is a list item). The array is replaced, never written to: a group
    // keeps the one it opened with. \tq* and \tl* say how the next \tx is.
    private readonly record struct TabWord(int Twips, TabAlignment Align, TabLeader Leader);
    private TabWord[]? _tabs;
    private int _liTwips;
    private TabAlignment _tabAlign;
    private TabLeader _tabLeader;
    private (TabWord[]? Tabs, int Li, bool List) _stopsOf; // what _stops was worked out from: the paragraphs that follow share it
    private TabStop[] _stops = [];

    private void AddTabStop(int twips)
    {
        if (_tabs is not { Length: >= TabStop.MaxPerParagraph })
            _tabs = [.. _tabs ?? [], new TabWord(twips, _tabAlign, _tabLeader)];
        (_tabAlign, _tabLeader) = (default, default);
    }

    // A stop left of the text start can never be reached and is not the model's. One AT it is the hanging indent's, and in a
    // list item (this writer's, Word's) it is what holds the text beside the marker: not the author's.
    private void ApplyTabStops(Paragraph p)
    {
        if (_tabs == null) return;
        var key = (_tabs, _liTwips, p.IsListItem);
        if (key != _stopsOf)
        {
            _stopsOf = key;
            _stops = TabStop.Normalize(_tabs.Where(t => !p.IsListItem || t.Twips > _liTwips)
                .Select(t => new TabStop(((long)t.Twips - _liTwips) / 15.0, t.Align, t.Leader)));
        }
        p.SharedTabStops = _stops;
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
    private System.IO.MemoryStream _pict = new();  // the picture's bytes, read from its hex as it goes by
    private int _pictNibble = -1;                  // the first digit of a byte still waiting for its second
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
    private bool _rowDefined; // _curCellx, _curCellProps and _curRowProps are a finished row's; see EndRow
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
        public bool HMergeCont;   // \clmrg — it continues the one to its left (which \clmgf need not say)
        public bool VMergeCont;   // \clvmrg — continues the one above (nor \clvmgf)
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

    private RtfParser(RtfParser body, bool box = false)
    {
        _noteOf = box ? body._noteOf : body;
        if (box) (_isBox, _noteNumber, _noteMarkPending) = (true, body._noteNumber, body._noteMarkPending);
        (_s, _i, _st) = (body._s, body._i, body._st);
        _st.Dest = Dest.Normal;
        _st.LinkUrl = null;
        _st.InTable = false;
        _st.Para = null; // the body's: the note's last paragraph took it when the group closed
        (_fontNames, _fontCodePages, _encCache) = (body._fontNames, body._fontCodePages, body._encCache);
        (_colors, _codepage, _defaultFont) = (body._colors, body._codepage, body._defaultFont);
        (_lists, _listOfLs, _cellBudget) = (body._lists, body._listOfLs, body._cellBudget);
        _hangul = body._hangul; // how its line spacing reads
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

    // A text box with a table of its own is read apart as well: its rows were taken for those of the table around its anchor, or
    // for a table that began with the text in front of it. What it holds stands where its anchor does.
    private readonly bool _isBox;

    private void ReadBox()
    {
        FlushRun();
        var box = new RtfParser(this, box: true);
        var blocks = box.Run().Blocks;
        if (blocks.Count > 0) _shapeContents++;
        (_noteNumber, _noteMarkPending) = (box._noteNumber, box._noteMarkPending);
        _notes.AddRange(box._notes);
        if (InCell)
        {
            TableNesting.Flatten(blocks, MaxNesting - _itap);
            if (_para.Inlines.Count > 0) AddToCell(TakeParagraph());
            foreach (var b in blocks) AddToCell(b);
        }
        else
        {
            FinalizeTable();
            if (_para.Inlines.Count > 0) _doc.Blocks.Add(TakeParagraph());
            foreach (var b in blocks) _doc.Blocks.Add(b);
        }
        _i = box.UnclosedGroups > 0 ? box._i : box._i - 1; // see ReadNote
        _st.Dest = Dest.Skip;
    }

    // Whether a cell ends in the group being read.
    private bool GroupHasTable()
    {
        int depth = 1;
        for (int i = _i; i < _s.Length && depth > 0; i++)
            if (_s[i] == '{') depth++;
            else if (_s[i] == '}') depth--;
            else if (_s[i] == '\\' && string.CompareOrdinal(_s, ++i, "cell", 0, 4) == 0 && (i + 4 >= _s.Length || !char.IsAsciiLetter(_s[i + 4]))) return true;
        return false;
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
                else if (_st.Dest == Dest.FieldInst)
                {
                    // Word splits the instruction over groups of its own ({HYPERLINK }{"http://…"}): it is whole when the
                    // group that began it closes. Read at each, the address stood without its keyword and the link was lost.
                    FlushFieldInstBytes();
                    if (_stack.Count <= _fldInstDepth) FinalizeFieldInst();
                }
                else if (_st.Dest == Dest.PageChrome && _stack.Count == _chromeDepth) FinalizePageChrome();
                else if (_st.Dest == Dest.ColumnWidths) _exactWidths[_itap] = _widthText.ToString();
                else if (_st.Dest == Dest.ListText)
                {
                    FlushListTextBytes();
                    if (_stack.Count == _listTextDepth) { _listText = _listTextChars.ToString(); _listTextOld = false; }
                }
                else if (_st.Dest == Dest.LevelText && _stack.Count == _levelTextDepth) FinalizeLevelText();
                else { FlushRun(); if (_symbol != null) TakeSymbol(); }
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
            else if (_st.Dest == Dest.Pict) ReadPictHex();
            else if (_st.Dest == Dest.FieldInst) { FieldInstChar(c); _i++; }
            else if (_st.Dest == Dest.ShapeName) { _shapeProperty.Append(c); _i++; }
            else if (_st.Dest == Dest.ColumnWidths) { _widthText.Append(c); _i++; }
            else if (_st.Dest == Dest.FontTable) { FontTableChar(c); _i++; }
            // Page chrome collects plain characters too — its text is ordinary text, just bound for the
            // header/footer band instead of the body.
            else { if (_st.Dest is Dest.Normal or Dest.PageChrome or Dest.ListText or Dest.LevelText) AppendByte(c); _i++; }
        }
        // A table that ran to the document end (no trailing normal paragraph). A row that had no cell yet is not one.
        if (_curRow is { Count: 0 }) _curRow = null; else EndRow();
        FlushRun();
        FinalizeTable();
        if (_para.Inlines.Count > 0) _doc.Blocks.Add(TakeParagraph());
        if (_anyTight) CloseUp(_doc.Blocks);
        if (!_isBox) foreach (var b in _notes) _doc.Blocks.Add(b);
        if (_doc.Blocks.Count == 0) _doc.Blocks.Add(new Paragraph());
        // RTF is brace-balanced, so groups still open here mean the input ENDED early. Nothing above
        // notices: the loop simply runs out of characters and every partial structure is finalized as
        // though it had been closed properly, which is why a truncated file looks like a clean parse.
        // See TryParse — a truncated file must not be allowed to replace an open document.
        UnclosedGroups = _stack.Count;
        // The reader closes a run at every group and every control word, so unstyled text arrives split
        // wherever the writer happened to put a brace — a cell's two paragraphs come back as
        // "r1c1" + "\n" + "second para in cell" rather than one run. Same text either way, but a run
        // holding nothing but the break is a shape the layout engine handles badly,
        // and re-saving welds the pieces back together, so the run list a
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
        // ASCII letters and digits only, here and below: "\par한글" is \par and two letters of text. Taken for one word, it
        // was an unknown one, and the text and the paragraph's end were both gone.
        if (!char.IsAsciiLetter(c))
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
            else if ((c == '\\' || c == '{' || c == '}') && _st.Dest == Dest.FontTable) FontTableChar(c); // and to a font's name
            else if (c == '\\' || c == '{' || c == '}') AppendByte(c);
            else if (c == '~') AppendChar('\u00A0'); // was a plain space: the line could break there
            else if (c == '_') AppendByte('\u2011');
            if (c == '*') _st.Dest = Dest.Skip; // unknown optional destination -> ignore its body
            return;
        }

        // Control word: letters then an optional signed integer, then an optional single space.
        int start = _i;
        while (_i < _s.Length && char.IsAsciiLetter(_s[_i])) _i++;
        string word = _s.Substring(start, _i - start);
        int? param = null;
        // A parameter is an optional '-' followed by DIGITS. A '-' with NO digit after it is not a
        // parameter at all: the control word ends there and the '-' is literal text. Consuming it anyway
        // ate the character — `{\rtf1\ansi\fs-x hello}` came out as "x hello", losing the sign, where
        // Word reads `\fs` followed by the text "-x hello". (Ported from the WinUI peer.)
        bool hasParam = _i < _s.Length &&
            (char.IsAsciiDigit(_s[_i]) || (_s[_i] == '-' && _i + 1 < _s.Length && char.IsAsciiDigit(_s[_i + 1])));
        if (hasParam)
        {
            int ns = _i;
            if (_s[_i] == '-') _i++;
            while (_i < _s.Length && char.IsAsciiDigit(_s[_i])) _i++;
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
        else if (_st.Dest == Dest.ListText) _listTextBytes.Add(b);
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
            case "kis": _hangul = p == 94; break;
            case "deff": _defaultFont = p ?? -1; break;
            // N bytes as they are, not RTF: read as RTF, a picture's could close groups and cut the document short.
            case "bin": if (p is > 0) SkipBinary(p.Value); break;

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
            case "chshdng": FlushRun(); _st.Pattern = p ?? 0; break;
            case "chcfpat": FlushRun(); _st.PatternColor = p ?? 0; break;
            case "v": FlushRun(); _st.Hidden = p != 0; break;
            case "deleted": FlushRun(); _st.Deleted = p != 0; break;
            case "plain": FlushRun(); _st.Hidden = _st.Deleted = false; _st.Bold = _st.Italic = _st.Underline = _st.Strike = false; _st.FontSize = 0; _st.Color = -1; _st.Highlight = _st.Shade = -1; _st.Pattern = _st.PatternColor = 0; _st.Font = -1; break;

            // \fN: inside \fonttbl it BEGINS a font definition; in body text it selects that font for the following run.
            case "f":
                if (_st.Dest == Dest.FontTable) { CommitFontEntry(); _ftblIndex = p ?? 0; }
                // A header's and a list marker's too: it says how their bytes read.
                else if (_st.Dest is Dest.Normal or Dest.PageChrome) { FlushRun(); _st.Font = p ?? -1; }
                else if (_st.Dest == Dest.ListText) { FlushListTextBytes(); _st.Font = p ?? -1; }
                else if (_st.Dest == Dest.FieldInst) { FlushFieldInstBytes(); _st.Font = p ?? -1; } // and a link address's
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
            case "li": if (_st.Dest == Dest.Normal) { _liTwips = Math.Max(0, p ?? 0); _para.Indent = _liTwips / 15.0; } break; // twips -> px
            case "tx": if (_st.Dest == Dest.Normal) AddTabStop(p ?? 0); break;
            case "tqc": if (_st.Dest == Dest.Normal) _tabAlign = TabAlignment.Center; break;
            case "tqr": if (_st.Dest == Dest.Normal) _tabAlign = TabAlignment.Right; break;
            case "tqdec": if (_st.Dest == Dest.Normal) _tabAlign = TabAlignment.Decimal; break;
            case "tldot": case "tlmdot": if (_st.Dest == Dest.Normal) _tabLeader = TabLeader.Dot; break;
            case "tlhyph": if (_st.Dest == Dest.Normal) _tabLeader = TabLeader.Hyphen; break;
            case "tlul": case "tlth": if (_st.Dest == Dest.Normal) _tabLeader = TabLeader.Underline; break;
            case "deftab": if (_st.Dest == Dest.Normal && p > 0) _doc.DefaultTabStop = p.Value / 15.0; break;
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
                _listTextBytes.Clear();
                break;
            case "pndec": if (_para.ListType != ListKind.None) _para.ListMarker = ListMarkerStyle.Default; break;
            case "pnlcltr": if (_para.ListType != ListKind.None) _para.ListMarker = ListMarkerStyle.LowerAlpha; break;
            case "pnucltr": if (_para.ListType != ListKind.None) _para.ListMarker = ListMarkerStyle.UpperAlpha; break;
            case "pnlcrm": if (_para.ListType != ListKind.None) _para.ListMarker = ListMarkerStyle.LowerRoman; break;

            // \field {\*\fldinst HYPERLINK "url"}{\fldrslt text}: read the instruction (overriding the \* skip, like
            // \shppict) and hand the parsed URL to the result group's runs.
            case "field": _pendingFieldUrl = null; _pageField = false; _symbol = null; break;
            case "arnoul": MarkLink(); break; // ours: the \ul that follows is the link's look
            case "fldinst": _st.Dest = Dest.FieldInst; _fldInst.Clear(); _fldBytes.Clear(); _fldInstDepth = _stack.Count; break;
            case "fldrslt":
                if (_pageField && _st.Dest == Dest.PageChrome) { _st.Dest = Dest.Skip; break; } // one page's number
                // The result group already reads as its field does — only the link is added. Switching to Normal put
                // the text of a field in a skipped destination (or a footer's NUMPAGES) into the document body.
                // A field of another kind inside a link's result (a date, a cross reference) is part of the link's text.
                if (_st.Dest == Dest.Normal && _pendingFieldUrl != null) { _st.LinkUrl = _pendingFieldUrl; _st.LinkUnmarked = false; }
                break;

            // text/paragraph structure
            case "par": case "sect":
                _skipMarkerText = false;
                if (w == "sect" && _st.Dest == Dest.Normal) _sectionEnded = true;
                // Inside a header/footer a \par separates lines of a band this model stores as ONE line —
                // it must not reach EndParagraph, which would append a paragraph to the DOCUMENT.
                if (_st.Dest == Dest.PageChrome) { FlushRun(); _chromeText.Append(' '); break; }
                // A paragraph mark deleted under Track Changes (or hidden) ends nothing: what follows is the same paragraph,
                // with the format and the marker of the next mark, if a \pard says it has any of its own.
                if (_st.Dest == Dest.Normal && (_st.Hidden || _st.Deleted))
                {
                    FlushRun();
                    _markSkipped = true;
                    _listTextOld = _listText != null;
                    _listCarried = _para.ListType != ListKind.None;
                    break;
                }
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
                _liTwips = 0; _tabs = null; (_tabAlign, _tabLeader) = (default, default);
                if (_listCarried) ClearListFormat(); // the paragraph before's; a \pn already read for this one stays
                if (_listTextOld) { _listText = null; _listTextOld = false; } // likewise
                _paraBottomBorder = false; // a border is paragraph formatting, so the reset clears it
                _slTwips = 0; _slMult = false; // so is line spacing
                _st.InTable = false;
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
            case "intbl": if (_st.Dest == Dest.Normal) _st.InTable = true; break; // see InCell
            // Column boundary: commits this column's width AND the cell properties collected for it.
            case "cellx":
                if (_st.Dest == Dest.Normal)
                {
                    if (_rowDefined) NewRowDefinition(); // a definition of its own, for all that no \trowd says so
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
            case "clmrg": if (_st.Dest is Dest.Normal or Dest.NestProps) _pendingCell.HMergeCont = true; break;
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
            // Ours as well: the widths of the table this cell is in, exactly (see MakeTable).
            case "arcw":
                if (_st.Dest == Dest.Skip && _stack.Count > 0 && _stack.Peek().Dest == Dest.Normal) { _st.Dest = Dest.ColumnWidths; _widthText.Clear(); }
                break;

            // Text boxes / shapes (HWP 글상자): the editor has no floating frame, so pull out the
            // \shptxt content as normal text (when not inside a header/footer, or a comment) and skip \sp/\sn/\sv.
            case "shptxt":
                if (!_st.BodyShape) break;
                _st.Dest = Dest.Normal;
                if (_isBox || _st.InBox) break; // one level: a box in a box, which Word has none of, is read with the one around it
                _st.InBox = true;
                if (GroupHasTable()) ReadBox();
                break;
            // A shape's properties: {\sp{\sn name}{\sv value}}. A picture the text flows around is a shape whose "pib" is the
            // picture, drawn over the shape's rectangle; every other property is skipped (round 37: so was that one).
            case "shp":
                _shapeRect = new int[4];
                _st.ShapeFrom = _shapeContents;
                if (_st.Dest == Dest.Normal) _st.BodyShape = true;
                break;
            case "shpleft": _shapeRect[0] = p ?? 0; break;
            case "shptop": _shapeRect[1] = p ?? 0; break;
            case "shpright": _shapeRect[2] = p ?? 0; break;
            case "shpbottom": _shapeRect[3] = p ?? 0; break;
            case "shpgrp": // the rectangle is the group's, not each picture's
                _shapeRect = new int[4];
                _st.ShapeFrom = _shapeContents;
                if (_st.Dest == Dest.Normal) _st.BodyShape = true;
                break;
            case "sp": _st.Dest = Dest.Skip; break;
            case "sn": _st.Dest = Dest.ShapeName; _shapeProperty.Clear(); break;
            case "sv": _st.Dest = Dest.ShapeValue; break;
            // The same shape again for a reader that knows no shapes: read only when nothing came of the shape itself. A shape
            // it holds in turn is not one of the body then: a text box inside a text box was read here once more.
            case "shprslt":
                if (_shapeContents > _st.ShapeFrom) { _st.Dest = Dest.Skip; _st.BodyShape = false; }
                break;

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
            // and contribute no text; a separator after one goes with it — our own writer follows \chpgn with " / " and a
            // NUMPAGES field, and collecting that made the separator ACCUMULATE ("footer/" then "footer//" on the next save).
            case "chpgn": case "pgnstart":
                if (_st.Dest != Dest.PageChrome) break;
                FlushRun();
                _chromeNumbers = true;
                _chromeWordAt = _chromeText.Length;
                if (_chromeNumberAt < 0) _chromeNumberAt = _chromeWordAt;
                break;

            // Paper size. Only the dimensions are in the file, so the page size is recovered by matching
            // them against the table the control lays out with — an unrecognised paper (a reader's own
            // default, or a size this control has no name for) leaves PageSize alone rather than guessing.
            // Document level and section level carry the same paper. Word writes and reads the first
            // pair, HWP the second, so both are read too — a file from either one arrives complete.
            // One paper for the document: a later section's own (a landscape page for one wide table) is not it.
            case "paperw": case "pgwsxn":
                if (PageWord(w) && p is int pw) { _paperW = pw; MatchPaper(); } break;
            case "paperh": case "pghsxn":
                if (PageWord(w) && p is int ph) { _paperH = ph; MatchPaper(); } break;
            case "landscape": case "lndscpsxn":
                if (PageWord(w)) { _landscape = true; MatchPaper(); } break;

            // Page margins, in twips. Document level (Word) and section level (HWP) again, as the paper
            // above. A file from another word processor carries its own margins; before this they were
            // dropped and the document opened with ours, so its pagination was not what its author saw.
            case "margl": case "marglsxn":
                if (PageWord(w) && p is int ml) { _marginTwips[0] = ml; ApplyMargins(); } break;
            case "margt": case "margtsxn":
                if (PageWord(w) && p is int mt) { _marginTwips[1] = mt; ApplyMargins(); } break;
            case "margr": case "margrsxn":
                if (PageWord(w) && p is int mr) { _marginTwips[2] = mr; ApplyMargins(); } break;
            case "margb": case "margbsxn":
                if (PageWord(w) && p is int mb) { _marginTwips[3] = mb; ApplyMargins(); } break;

            case "fonttbl": _st.Dest = Dest.FontTable; _ftblIndex = -1; _ftblName.Clear(); _ftblBytes.Clear(); break;
            case "xe": case "tc": case "tcn": // an index or contents entry: a mark in the text, not text (round 37)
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
                bool shapePicture = _st.Dest == Dest.ShapeValue && _st.BodyShape && _shapeProperty.ToString().Trim() == "pib";
                if (_st.Dest == Dest.Normal || shapePicture)
                {
                    FlushRun();
                    _st.Dest = Dest.Pict;
                    _pict.SetLength(0);
                    _pictNibble = -1;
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
            FlushListTextBytes();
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
            if (_s[_i] == '\\' && _i + 1 < _s.Length && char.IsAsciiLetter(_s[_i + 1]))
            {
                // A control word is the fallback only when it stands for a character. Any other means the writer left the
                // fallback out: two characters of it were skipped, and "\u44032\par" lost the paragraph and gained "ar".
                int end = _i + 1;
                while (end < _s.Length && char.IsAsciiLetter(_s[end])) end++;
                if (_s.AsSpan(_i + 1, end - _i - 1) is not ("rquote" or "lquote" or "rdblquote" or "ldblquote" or "emdash"
                        or "endash" or "bullet" or "emspace" or "enspace" or "qmspace")) break;
                _i = end < _s.Length && _s[end] == ' ' ? end + 1 : end;
            }
            else if (_s[_i] == '\\')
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
        if (_st.Dest == Dest.ListText) { FlushListTextBytes(); _listTextChars.Append(c); return; }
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
    private readonly StringBuilder _chromeText = new();

    private int _chromeNumberAt = -1;  // where in _chromeText a page number stood
    private int _chromeWordAt = -1;    // the same, of the last \chpgn
    private bool _chromeTextBetween;   // text of the band's own follows it

    // Word's page number: a PAGE field, where \chpgn is what this writer uses. What joins it to the number of pages ("3 of
    // 9", "3 / 9") goes with the numbers; other text is the band's, a company's name between the two included. The result
    // of either is a number for one page, and became the footer of them all (round 37).
    private void PageNumberField(bool total)
    {
        if (total && _chromeNumberAt < 0) return;
        _pageField = true;
        if (total)
        {
            if (_chromeTextBetween) return; // more of it can only have come since
            int at = Math.Min(_chromeText.Length, _chromeNumberAt), letters = 0;
            for (int i = at; i < _chromeText.Length; i++) if (char.IsLetterOrDigit(_chromeText[i])) letters++;
            if (letters <= 3) _chromeText.Length = at;
            else _chromeTextBetween = true;
        }
        else
        {
            _chromeNumbers = true;
            if (_chromeNumberAt < 0) _chromeNumberAt = _chromeText.Length;
        }
    }

    private void StartPageChrome(bool header)
    {
        _chromeNumberAt = _chromeWordAt = -1;
        _chromeTextBetween = false;
        _st.InChrome = true;
        _st.Dest = Dest.PageChrome;
        _chromeIsHeader = header;
        _chromeDepth = _stack.Count;
        _chromeText.Clear();
    }

    // \paperw/\paperh in twips, and whether \landscape was seen. Held until both dimensions are known,
    // since they arrive as separate control words and either order is legal.
    private int _paperW, _paperH;
    private bool _landscape;
    private bool _sectionEnded; // past the first \sect

    private bool PageWord(string w) => _st.Dest == Dest.Normal && !(_sectionEnded && w.EndsWith("sxn", StringComparison.Ordinal));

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
    // Tolerance: one pixel, which is what that table is rounded to — Word's own A4, 11906 x 16838, is 7 twips from it and
    // was no paper at all.
    private void MatchPaper()
    {
        if (_paperW <= 0 || _paperH <= 0) return;
        // As the file says it lies, else as the sides say: not every writer adds \landscape to a wide paper.
        foreach (bool landscape in new[] { _landscape, !_landscape })
        foreach (Controls.RichEditorPageSize size in Enum.GetValues<Controls.RichEditorPageSize>())
        {
            if (size == Controls.RichEditorPageSize.Continuous) continue;
            var orientation = landscape
                ? Controls.RichEditorPageOrientation.Landscape
                : Controls.RichEditorPageOrientation.Portrait;
            var (w, h) = PageSetup.PaperDips(size, orientation);
            if (Math.Abs(w * 15 - _paperW) <= 15 && Math.Abs(h * 15 - _paperH) <= 15)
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

        // Of what follows a \chpgn, only words are the band's: "- 1 -".
        if (_chromeWordAt >= 0 && _chromeWordAt < _chromeText.Length && !_chromeText.ToString(_chromeWordAt, _chromeText.Length - _chromeWordAt).Any(char.IsLetterOrDigit))
            _chromeText.Length = _chromeWordAt;
        string text = System.Text.RegularExpressions.Regex.Replace(_chromeText.ToString(), @"\s+", " ").Trim();
        _chromeText.Clear();
        _chromeDepth = -1;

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
        if (_st.Dest is Dest.Normal or Dest.PageChrome) _symbol = null; // the field has a result of its own
        if (_st.Hidden || _st.Deleted) { _run.Clear(); return; }
        // Page chrome banks its text instead of discarding it. This is the ONE place that has to know,
        // because FlushRun is called from everywhere — every group close, every font/bold change — and a
        // footer with a page-number field hit exactly that: the field's closing brace ran FlushRun with the
        // chrome destination still active and the footer text vanished.
        if (_st.Dest == Dest.PageChrome)
        {
            _chromeText.Append(_run);
            _run.Clear();
            return;
        }
        if (_st.Dest != Dest.Normal) { _run.Clear(); return; }
        _para.Inlines.Add(MakeRun(_run.ToString()));
        if (_st.BodyShape) _shapeContents++;
        _run.Clear();
    }

    // The marker is a group of its own inside the link's result: it says something of the one around it.
    private void MarkLink()
    {
        if (_stack.Count == 0) return;
        var link = _stack.Pop();
        link.LinkUnmarked = true;
        _stack.Push(link);
    }

    // The instruction's text, its code-page bytes decoded as body text's are.
    private readonly List<byte> _fldBytes = new();
    private int _fldInstDepth = -1; // the group \fldinst began
    private bool _pageField;        // the field being read is a header or footer's page number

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

    // A backslash is an escape inside a field instruction, so a path has two for every one of its own. A single one is of a
    // file that did not know it, this writer's older ones too: all of them stand for themselves there, "\\server\share". So
    // they do where the only two begin the address: a server's ("\\server/share"), which a file that knew it has four of.
    // (Which is why the writer leaves "\path" its one.)
    private static string FieldWord(string word)
    {
        for (int i = 0; i < word.Length; i++)
            if (word[i] == '\\' && (++i == word.Length || word[i] != '\\')) return word;
        return word.LastIndexOf('\\') == 1 ? word : word.Replace(@"\\", @"\");
    }

    // Called when the group \fldinst began closes.
    private void FinalizeFieldInst()
    {
        string inst = _fldInst.ToString().Trim();
        _fldInst.Clear();
        if (inst.Length == 0) return;
        if (_st.InChrome)
        {
            string field = inst.Split(' ', 2)[0].ToUpperInvariant();
            if (field is "PAGE" or "NUMPAGES") { PageNumberField(total: field == "NUMPAGES"); return; }
        }
        if (inst.StartsWith("SYMBOL ", StringComparison.OrdinalIgnoreCase)) { SymbolField(inst); return; }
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
            word = FieldWord(word);
            if (sw == 'l') place = word;
            else if (sw is not ('o' or 't')) url ??= word;
            sw = '\0';
        }
        if (string.IsNullOrEmpty(url)) return; // a place in the source document, which has no address here
        if (!string.IsNullOrEmpty(place)) url += "#" + place;
        // A script link (javascript:, vbscript:, data:) is dropped as the HTML reader drops it.
        _pendingFieldUrl = HtmlDocumentFormatter.SafeHref(url);
    }

    // SYMBOL 183 \f "Symbol" \s 10, Word's Insert Symbol: the character is here, and the result has only its format.
    private (int Code, bool Unicode, string? Font, int Size)? _symbol;

    private void SymbolField(string inst)
    {
        // The field is in what is not read. Kept, its character went to the next group of the body that ended with no text.
        if (_stack.TryPeek(out var outer) && outer.Dest is not (Dest.Normal or Dest.PageChrome)) return;
        var words = inst.Split((char[]?)null, 3, StringSplitOptions.RemoveEmptyEntries);
        bool hex = words[1].StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        if (!int.TryParse(hex ? words[1].AsSpan(2) : words[1], hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out int code)) return;
        string rest = words.Length > 2 ? words[2] : "";
        string Switch(string pattern) => System.Text.RegularExpressions.Regex.Match(rest, pattern, System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Value.Trim('"') : "";
        int.TryParse(Switch(@"\\s\s*(\d+)"), NumberStyles.None, CultureInfo.InvariantCulture, out int size);
        _symbol = (code, rest.Contains(@"\u", StringComparison.OrdinalIgnoreCase), Switch(@"\\f\s*(""[^""]*""|\S+)") is { Length: > 0 } font ? font : null, size);
    }

    // The first group that ends after the instruction with no text in it has the format (see FlushRun).
    private void TakeSymbol()
    {
        if (_st.Dest is not (Dest.Normal or Dest.PageChrome)) return;
        var (code, unicode, font, size) = _symbol!.Value;
        _symbol = null;
        font ??= _fontNames.GetValueOrDefault(_st.Font >= 0 ? _st.Font : _defaultFont);
        // A symbol font has its characters at U+F000 and up, which is how Word writes them as text.
        if (!unicode && code is > 32 and < 256)
            code = font is "Symbol" or "Webdings" || font?.StartsWith("Wingdings", StringComparison.Ordinal) == true ? 0xF000 + code
                : CachedEnc(1252).GetString([(byte)code])[0];
        if (code is <= 32 or > 0xFFFF || char.IsSurrogate((char)code)) return;
        if (_st.Dest == Dest.PageChrome && code is >= 0xE000 and < 0xF900) return; // it means nothing without its font
        AppendChar((char)code);
        int at = _para.Inlines.Count;
        FlushRun();
        if (_para.Inlines.Count == at || _para.Inlines[at] is not Run run) return; // hidden, or a header's
        if (font is not (null or "Default")) run.FontFamily = font;
        if (size > 0) run.FontSize = size;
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
        r.TextDecorations = RunDecorations.Make(_st.Underline && !(_st.LinkUnmarked && _st.LinkUrl != null), _st.Strike);
        if (_st.Color >= 0 && _st.Color < _colors.Count)
        {
            var col = _colors[_st.Color];
            if (col.A != 0) r.Foreground = new ImmutableSolidColorBrush(col);
        }
        if (TextBackground() is { } back) r.Background = new ImmutableSolidColorBrush(back);
        r.NavigateUri = _st.LinkUrl; // non-null only inside a \fldrslt with a parsed HYPERLINK
        if (_fontNames.TryGetValue(_st.Font >= 0 ? _st.Font : _defaultFont, out var fam) && fam != "Default") r.FontFamily = fam; // "Default": this writer's \f0
        return r;
    }

    // The colour behind the text: its highlight, which Word draws over the shading, or the shading as it looks: a pattern of
    // lines or dots over a fill. Word's Character Shading button is 15 % of black over none, and came in as no colour.
    private Color? TextBackground()
    {
        Color? Known(int i) => i >= 0 && i < _colors.Count && _colors[i].A != 0 ? _colors[i] : null;
        if (Known(_st.Highlight) is { } pen) return pen;
        var fill = Known(_st.Shade);
        double part = Math.Clamp(_st.Pattern, 0, 10000) / 10000.0;
        if (part == 0) return fill;
        Color on = Known(_st.PatternColor) ?? Color.FromArgb(255, 0, 0, 0), under = fill ?? Color.FromArgb(255, 255, 255, 255); // "auto"
        byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * part);
        return Color.FromArgb(255, Mix(under.R, on.R), Mix(under.G, on.G), Mix(under.B, on.B));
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
        _markSkipped = _listTextOld = false;
        if (_listText is { } marker) { _listText = null; ApplyListText(done, marker); } // this paragraph's own, not carried
        else if (_ls > 0 && done.ListType == ListKind.None) ApplyListTable(done);
        ApplyTabStops(done);
        return done;
    }

    private bool _markSkipped; // a paragraph's mark was deleted or hidden, and _para went on past it
    private bool _listTextOld; // _listText is the marker of the paragraph that mark ended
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
    private readonly List<byte> _listTextBytes = new();

    // The marker's \'hh bytes. Two together may be one Korean letter ("가."): read a byte at a time they were symbols, and
    // the numbered list came in as bullets. One alone is a symbol font's (\'b7, Word's bullet) and stays the byte it is.
    private void FlushListTextBytes()
    {
        if (_listTextBytes.Count == 0) return;
        var bytes = _listTextBytes.ToArray();
        _listTextBytes.Clear();
        var enc = RunEnc.IsSingleByte ? Enc : RunEnc;
        if (bytes.Length > 1 && !enc.IsSingleByte && enc.GetString(bytes) is var s && !s.Contains('?') && !s.Contains('\uFFFD'))
            _listTextChars.Append(s);
        else
            foreach (byte b in bytes) _listTextChars.Append((char)b);
    }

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
        if (InCell)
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
    private bool _hangul; // \kis94, in the first line of what Hangul writes and of nothing else

    private void ApplyLineSpacingWords()
    {
        if (_slTwips == 0) { _para.LineSpacing = double.NaN; _para.LineHeight = double.NaN; return; }
        // \slmult is Word's multiple of the natural line (≈1.2 × the size); LineSpacing is HWP's ratio of
        // the size, so ratio = N/240 × 1.2 = N/200 (the writer's inverse). Hangul writes its own percent there, a whole one.
        if (_slMult) { _para.LineSpacing = _hangul ? Math.Round(_slTwips / 2.4) / 100 : _slTwips / 200.0; _para.LineHeight = double.NaN; }
        // In double: Math.Abs(int.MinValue) throws, and one \sl-2147483648 emptied the whole document (2026-11-08).
        else { _para.LineHeight = Math.Abs((double)_slTwips) / 15.0; _para.LineSpacing = double.NaN; } // "at least" ≈ exact
    }

    // ---- tables ----

    private void StartRow()
    {
        if (_curRow == null)
        {
            // A paragraph ends at a table, its mark deleted or not: the table is no part of it.
            if (_markSkipped && (_para.Inlines.Count > 0 || _tableRows != null)) EndParagraph();
            // Paragraphs that ended after the last row, and no cell with them: text between two tables, for all that an
            // \intbl still holds there. Before the first row they are its first cell's.
            if (_tableRows != null && _cellPending.ContainsKey(1)) FinalizeTable();
        }
        _tableRows ??= new List<List<TableCell>>();
        _curRow ??= new List<TableCell>();
        NewRowDefinition();
        _pendingCell = default;
        // Text already read is the first cell's: its paragraph has not ended. Thrown away, the formatted part of
        // "{\b Name}\trowd … \cell" was gone.
        if (_para.Inlines.Count == 0) TakeParagraph();
    }

    // The paragraph is a cell's: a row is open, or it says so (\intbl). A row needs no \trowd of its own, it is laid out as
    // the one before it; and one may be defined at its end only. Not opened until its first cell ends: an \intbl with none
    // is body text after all (FinalizeTable), and an open row would have taken the rest of the document in.
    private bool InCell => _curRow != null || _st.InTable;

    private void NewRowDefinition()
    {
        _curCellx = new List<int>();
        _curCellProps = new List<CellProps>();
        _curRowProps = default;
        _rowDefined = false;
    }

    private void EndCell()
    {
        _tableRows ??= new List<List<TableCell>>();
        _curRow ??= new List<TableCell>(); // the text read so far is this cell's: StartRow here dropped it, and the columns
        _curRow.Add(TakeCell(childDepth: 2)); // whatever \itap still says: \cell ends a cell of the outermost table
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
        _exactWidths.Remove(depth, out var exact);
        return MakeTable(rows, defs.Cellx, defs.Props, defs.Rows, exact);
    }

    private readonly StringBuilder _widthText = new();
    private readonly Dictionary<int, string> _exactWidths = new(); // {\*\arcw}, by the depth of the table

    // A table from its rows: the grid, the merges, the indent and the row heights.
    private TableBlock? MakeTable(List<List<TableCell>>? rows, List<List<int>>? cellxRows, List<List<CellProps>>? props, List<RowProps>? rowProps, string? exact)
    {
        if (rows == null || rows.Count == 0) return null;
        // Rows with nothing in them within the import bounds (TableBlock.ImportRows).
        int keep = TableBlock.ImportRows(rows.Count, CellsIn(rows));
        if (keep < rows.Count) rows = rows.GetRange(0, keep);
        if ((BuildFromGeometry(rows, cellxRows, props, rowProps) ?? BuildPlain(rows)) is not { } tb) return null;
        // What the edges give to a twip, and one more where the one before was rounded: another program's table is its own.
        var widths = exact?.Split(' ').Select(w => double.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN).ToList();
        if (widths?.Count == tb.Columns && !widths.Where((w, c) => !(w > 0 && Math.Abs(w - tb.ColumnWidths[c]) < 0.1)).Any())
            for (int c = 0; c < tb.Columns; c++) tb.ColumnWidths[c] = widths[c];
        // A row's height is a least height in the model; "exactly" (negative) is one too, which cuts no text off.
        if (rowProps != null && rowProps.Exists(r => r.Height != 0))
            for (int r = 0; r < tb.Rows; r++) tb.RowHeights.Add(r < rowProps.Count ? Math.Abs(rowProps[r].Height / 15.0) : 0);
        return tb;
    }

    // A block of the cell being filled at the current depth. A nested table before it is finished with, and goes in
    // ahead of it: held until the cell closed, two nested tables came out as one, after the text between them.
    private void AddToCell(Block block)
    {
        if (!_cellPending.TryGetValue(_itap, out var pending)) _cellPending[_itap] = pending = new List<Block>();
        if (TakeNested(_itap + 1) is { } nested) pending.Add(nested);
        pending.Add(block);
    }

    private readonly ImportCellBudget _cellBudget = new(); // shared by the document's tables

    // The cell that just ended: the paragraphs it collected, the table nested one level deeper (if any),
    // and the paragraph currently being filled — in the order they appeared.
    private TableCell TakeCell(int childDepth)
    {
        FlushRun();
        var cell = new TableCell(TakeParagraph());
        CloseNested(childDepth);
        int at = 0;
        if (_cellPending.Remove(childDepth - 1, out var pending))
            foreach (var b in pending) cell.Blocks.Insert(at++, b);
        return cell;
    }

    // Puts what is open at `depth` and deeper into the cell around it, the deepest first: tables, and rows and paragraphs that
    // never came to their end (damaged input), whose text was thrown away.
    private void CloseNested(int depth)
    {
        if (_nestRow.Count == 0 && _nestRows.Count == 0 && _cellPending.Count == 0) return;
        int saved = _itap;
        for (_itap = MaxNesting; _itap >= depth; _itap--)
        {
            EndNestedRow();
            var table = TakeNested(_itap);
            _cellPending.Remove(_itap, out var loose);
            if (table == null && loose == null) continue;
            if (!_cellPending.TryGetValue(_itap - 1, out var around)) _cellPending[_itap - 1] = around = new List<Block>();
            if (table != null) around.Add(table);
            if (loose != null) around.AddRange(loose);
        }
        _itap = saved;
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
        // In scope for the next row until it has a \trowd (InCell). The same lists: a copy for each row was 1.2 GB for a
        // file of 147 KB.
        _rowDefined = true;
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
        NewRowDefinition(); // the next table's rows are not laid out as this one's
        bool inline = _nextTableInline;
        _nextTableInline = false;
        // What is nested in a table is taken out when the cell around it closes. Anything left was orphaned by cut-off
        // input, and the NEXT table's first cell picked it up.
        CloseNested(2);
        _cellPending.Remove(1, out var open); // what a cell that never ended holds: text, wherever it was to stand
        _nestRow.Clear();
        _nestRows.Clear();
        _nestDefs.Clear();
        _cellPending.Clear();
        _exactWidths.Remove(1, out var exact);
        _exactWidths.Clear();
        _itap = 1;
        if (rows == null || MakeTable(rows, cellxRows, props, rowProps, exact) is not { } table)
        {
            foreach (var b in open ?? []) _doc.Blocks.Add(b);
            return;
        }

        inline &= open == null;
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
            foreach (var inl in _para.Inlines)
            {
                inl.Parent = host;
                host.Inlines.Add(inl);
            }
            _para.Inlines.Clear(); // at once: each taken out of the front moved all the rest
            _para = host; // the caller adds it back
            return;
        }
        _doc.Blocks.Add(table);
        foreach (var b in open ?? []) _doc.Blocks.Add(b);
    }

    // Builds the table from the rows' \cellx, which is where a horizontal merge lives: a merged cell is one whose boundary
    // jumps several columns. The grid is the union of every row's boundaries, and a cell spans the grid columns its boundary
    // swallows. \clmrg cells widen the one before them on top of that (Word writes one \cellx per column with the flags, this
    // writer the wide boundary); a vertical merge has no geometry and is on its flags alone. Null when the rows state no
    // boundary at all. (The WinUI control's, 2026-12-25.)
    private TableBlock? BuildFromGeometry(List<List<TableCell>> rows, List<List<int>>? cellxRows, List<List<CellProps>>? props,
        List<RowProps>? rowProps)
    {
        if (cellxRows == null) return null;
        var union = new HashSet<int>(); // List.Contains per boundary was quadratic in them
        var apart = new HashSet<(int, int)>(); // edges a row has both of, though they are as good as one
        List<int>? read = null;
        foreach (var rc in cellxRows)
        {
            if (ReferenceEquals(rc, read)) continue; // rows with no \trowd of their own share the one before
            read = rc;
            for (int i = 0; i < rc.Count; i++)
            {
                union.Add(rc[i]);
                for (int j = i + 1; j < rc.Count && j <= i + EdgeSlack && (long)rc[j] - rc[i] is > 0 and <= EdgeSlack; j++) apart.Add((rc[i], rc[j]));
            }
        }
        if (union.Count == 0) return null;
        // Where the table begins. Counted from 0, the first column of a table set in by an inch was an inch wider. Not where
        // it says, when that is not left of every column edge: the cells up to there were dropped.
        int origin = rowProps is { Count: > 0 } ? Math.Max(-1440, rowProps.Min(r => r.Left)) : 0;
        if (origin >= union.Min()) origin = 0;
        union.RemoveWhere(b => b <= origin);
        if (union.Count == 0) return null;
        var grid = new List<int>(union);
        grid.Sort();
        // Two rows' edges a rounding apart are one: they made a column of a tenth of a pixel, and a vertical merge ended
        // there. CountAtOrBelow puts the edge left out at the one kept.
        int kept = 0;
        for (int i = 1; i < grid.Count; i++)
        {
            bool same = (long)grid[i] - grid[kept] <= EdgeSlack;
            for (int e = grid[kept]; same && e < grid[i]; e++) same = !apart.Contains((e, grid[i]));
            if (!same) grid[++kept] = grid[i];
        }
        grid.RemoveRange(kept + 1, grid.Count - kept - 1);
        // Per row: where each cell starts in the grid and how many columns it spans. Each begins where the one before it
        // ends: by its own edges alone, one with no edge, or with one not past the cell before, went in over that cell, and
        // its text was gone. A row of more cells than there are edges has columns of its own for them.
        int cols = grid.Count;
        var placed = new List<List<(int start, int span, TableCell cell, CellProps def)>>();
        var covered = new List<(int row, int start, TableCell cell)>(); // merged into the one before; MergeCells takes in what they hold
        for (int r = 0; r < rows.Count; r++)
        {
            var line = new List<(int start, int span, TableCell cell, CellProps def)>();
            var bounds = r < cellxRows.Count ? cellxRows[r] : new List<int>();
            var defs = props != null && r < props.Count ? props[r] : new List<CellProps>();
            int at = 0;
            for (int i = 0; i < rows[r].Count; i++)
            {
                var def = i < defs.Count ? defs[i] : default;
                int start = at;
                at = Math.Max(start + 1, i < bounds.Count ? CountAtOrBelow(bounds[i]) : 0);
                if (def.HMergeCont && line.Count > 0)
                {
                    line[^1] = line[^1] with { span = at - line[^1].start };
                    covered.Add((r, start, rows[r][i]));
                }
                else line.Add((start, at - start, rows[r][i], def));
            }
            cols = Math.Max(cols, at);
            placed.Add(line);
        }
        // Within the import bounds (ImportCellBudget): a run of \cellx made 1,500 columns — and every row
        // padded out to them — from a few KB (round 35). Cells past the columns kept are not placed.
        cols = _cellBudget.Columns(rows.Count, cols, CellsIn(rows));
        var tb = Grid(rows.Count, cols);
        for (int r = 0; r < placed.Count; r++)
            foreach (var (start, _, cell, def) in placed[r])
            {
                if (start >= cols) break;
                tb.Cells[r][start] = cell;
                ApplyCellProps(cell, def);
            }
        foreach (var (r, start, cell) in covered) if (start < cols) tb.Cells[r][start] = cell;
        tb.Indent = Math.Max(0, origin / 15.0); // a row begins a little left of the text in many a Word table
        tb.ColumnWidths.Clear();
        // Positive: the grid is sorted, distinct and past the origin. A few px where two rows' edges nearly meet, which was
        // made 100 (round 37).
        for (int c = 0; c < cols; c++) tb.ColumnWidths.Add(c < grid.Count ? (grid[c] - (c == 0 ? origin : grid[c - 1])) / 15.0 : 100);

        for (int r = 0; r < placed.Count; r++)
            foreach (var (start, span, _, _) in placed[r])
            {
                if (start >= cols) break;
                if (tb.IsCovered(r, start)) continue; // by the one above; a \clvmrg with none above it is a cell like any other
                int rspan = 1;
                while (r + rspan < placed.Count && GoesOn(placed[r + rspan], start, start + span)) rspan++;
                int last = Math.Min(start + span, cols) - 1;
                if (last > start || rspan > 1) tb.MergeCells(r, start, r + rspan - 1, last);
            }
        return tb;

        // Whether a row goes on with the merge above it, over the grid columns [from, to). Every cell it has there must say
        // so: a merge wider than the cell below it covered that cell's neighbour as well, and its text.
        static bool GoesOn(List<(int start, int span, TableCell cell, CellProps def)> line, int from, int to)
        {
            // The cell at `from`: they stand in order, and walked from the first for each cell above, a wide table took the
            // square of its width.
            int lo = 0, hi = line.Count;
            while (lo < hi) { int mid = (lo + hi) / 2; if (line[mid].start < from) lo = mid + 1; else hi = mid; }
            if (lo == line.Count || line[lo].start != from) return false;
            for (; lo < line.Count && line[lo].start < to; lo++)
                if (!line[lo].def.VMergeCont) return false;
            return true;
        }

        // Grid columns up to an edge.
        int CountAtOrBelow(int v)
        {
            int at = grid.BinarySearch(v);
            return at >= 0 ? at + 1 : ~at;
        }
    }

    // Twips two column edges may differ by and still be one, as far as a reader can see: a fifth of a pixel.
    private const int EdgeSlack = 3;

    // Without boundaries (damaged input): as many columns as the widest row, at the default width.
    private TableBlock? BuildPlain(List<List<TableCell>> rows)
    {
        int cols = rows.Max(r => r.Count);
        if (cols == 0) return null;
        cols = _cellBudget.Columns(rows.Count, cols, CellsIn(rows)); // cells past it are not placed
        var tb = Grid(rows.Count, cols);
        for (int r = 0; r < rows.Count; r++)
            for (int c = 0; c < cols && c < rows[r].Count; c++) tb.Cells[r][c] = rows[r][c];
        return tb;
    }

    private static long CellsIn(List<List<TableCell>> rows)
    {
        long n = 0;
        foreach (var r in rows) n += r.Count;
        return n;
    }

    // Empty cells, none merged.
    private static TableBlock Grid(int rows, int cols)
    {
        var tb = TableBlock.Skeleton(rows, cols);
        for (int c = 0; c < cols; c++) tb.ColumnWidths.Add(100);
        for (int r = 0; r < rows; r++)
        {
            var cells = new List<TableCell>(cols);
            var cs = new List<int>(cols);
            var rs = new List<int>(cols);
            for (int c = 0; c < cols; c++) { cells.Add(new TableCell()); cs.Add(1); rs.Add(1); }
            tb.Cells.Add(cells);
            tb.ColSpans.Add(cs);
            tb.RowSpans.Add(rs);
        }
        return tb;
    }

    // ---- images ----

    private int _pictScaleX = 100, _pictScaleY = 100;
    // The shape being read: its rectangle (left, top, right, bottom, twips), and the property whose value is next.
    private int[] _shapeRect = new int[4];
    private readonly StringBuilder _shapeProperty = new();
    private bool _pictInShape;
    private int _shapeContents; // pictures and pieces of text the document's shapes gave so far

    // Decodes the accumulated \pict bytes and places the image: small (<64px) inline, larger as its
    // own block. Twips → px is /15 (1440 twips = 96 px/in). Unsupported blips or undecodable bytes drop.
    private void FinalizePict()
    {
        byte[]? bytes = _pict.Length is >= 4 and <= DocumentPackage.MaxPictureBytes ? _pict.ToArray() : null;
        _pict = new System.IO.MemoryStream(); // not kept: a photo's worth of buffer
        int kind = _nextPictKind; _nextPictKind = 0; // taken before any early return, so a dropped picture's marker is not the next one's
        if (_st.Hidden || _st.Deleted) return;
        if (bytes == null || ImageInfo.TooLargeToDecode(bytes)) return;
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
        }
        if (_st.BodyShape) _shapeContents++;
        string mime = ImageMime.Detect(bytes);

        // A picture inside a table row belongs to the cell being built. Splicing it out as a block
        // would push the cell's half-built paragraph into the document body — a photo in a Word/HWP
        // table came out beside the table, with the surrounding text reordered. Keep it inline.
        bool inlinePic = kind == 1 || (kind != 2 && w < 64 && h < 64);
        if (inlinePic || InCell)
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

    // The hex of a picture, up to whatever ends it, straight into bytes: gathered as text first, a 10 MB photo was 90 MB
    // before it was a picture. Bounded like every other picture source.
    private void ReadPictHex()
    {
        // Through a buffer and in locals: asked of the stream for every byte, its length and its write were a third of
        // the time a photo took. One byte past the bound is kept, as before: that is how FinalizePict tells it was passed.
        long room = DocumentPackage.MaxPictureBytes + 1 - _pict.Length;
        Span<byte> buffer = stackalloc byte[1024];
        ReadOnlySpan<char> s = _s;
        int held = 0, i = _i, nibble = _pictNibble;
        for (; i < s.Length; i++)
        {
            char c = s[i];
            if (c is '{' or '}' or '\\') break;
            int digit = char.IsAsciiHexDigit(c) ? (c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10) : -1;
            if (digit < 0) continue;
            if (nibble < 0) { nibble = digit; continue; }
            if (room > 0)
            {
                room--;
                buffer[held++] = (byte)((nibble << 4) | digit);
                if (held == buffer.Length) { _pict.Write(buffer); held = 0; }
            }
            nibble = -1;
        }
        (_i, _pictNibble) = (i, nibble);
        if (held > 0) _pict.Write(buffer.Slice(0, held));
    }

    // \binN: a picture's bytes are its data; any others are passed over.
    private void SkipBinary(int count)
    {
        int end = (int)Math.Min(_s.Length, (long)_i + count);
        if (_st.Dest == Dest.Pict)
            for (int i = _i; i < end && _pict.Length <= DocumentPackage.MaxPictureBytes; i++) _pict.WriteByte((byte)_s[i]);
        _i = end;
    }

    private static Encoding GetEncoding(int codepage)
    {
        try { return Encoding.GetEncoding(codepage); }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); return Encoding.Latin1; }
    }
}

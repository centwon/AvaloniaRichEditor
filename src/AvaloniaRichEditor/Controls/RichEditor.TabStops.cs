using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Media.TextFormatting.Unicode;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

// The tabs of a paragraph with tab stops (issue #132). The rules are Word's, measured (Word 16, its current layout mode):
//
// - A tab goes to the first stop right of it, or past the last one to the next default stop. A stop past the line's end
//   counts as one AT its end. (Common: "\tqr\tx" at the page's right margin, and a line here is a little narrower.)
// - When the first word after the tab does not fit there, the tab and the word go to a new line, and the tab to the first
//   stop of THAT line. What stood before the tab stays where it was. At the start of a line there is no better place: the
//   word is cut, as any word wider than its line.
// - Center, Right and Decimal move the text that stays on the tab's line, never over what is before the tab nor past the
//   line's end.
// - A paragraph that is centred or right-aligned is laid out like a left-aligned one, and each line moves as a whole.
//
// A tab is one character of the layout, as wide as it was worked out to be: caret, selection, underline and highlight need
// to know nothing about it.
public partial class RichEditor
{
    /// <summary>The tab stops (<see cref="Paragraph.TabStops"/>) of the paragraph the caret is in; empty when it has none.</summary>
    public IReadOnlyList<TabStop> GetTabStops() => ParagraphToTabIn()?.TabStops ?? [];

    // Before the first click there is no caret, and a command starts at the first paragraph (EnsureCaret). Said to have no
    // stops, that one would lose those it has when a dialog hands back what it read.
    private Paragraph? ParagraphToTabIn() => ReportedParagraph() ?? GetAllParagraphsInOrder().FirstOrDefault();

    /// <summary>Sets the tab stops (<see cref="Paragraph.TabStops"/>) of every selected paragraph (the caret paragraph when
    /// nothing is selected), in place of those it had. An empty list takes them away.</summary>
    public void SetTabStops(IReadOnlyList<TabStop> stops)
    {
        var kept = TabStop.Normalize(stops);
        ApplyToSelectedParagraphs(p => p.SharedTabStops = kept, p => p.TabStops.SequenceEqual(kept));
    }

    /// <summary>Where the lines of the paragraph the caret is in start (<c>Left</c>) and how wide they can be, in the
    /// coordinates of this control: what a <see cref="TabStop.Position"/> counts from, and the room there is for one.
    /// <c>ColumnLeft</c> is where they would start without the paragraph's indent and list marker: what the multiples of
    /// <see cref="FlowDocument.DefaultTabStop"/> count from. <see langword="null"/> when there is no document.</summary>
    /// <remarks>Worked out when called, from the size the control was last laid out with.</remarks>
    public (double ColumnLeft, double Left, double Width)? GetCaretTextExtent()
    {
        if (ParagraphToTabIn() is not { } p) return null;
        var (left, width) = TextExtent(p);
        if (IsPaged) left += PagedContentLeftView;
        return (left - DefaultStopsStart(p), left, width);
    }

    // The default stops count from the column's edge, this far left of the text start.
    private static double DefaultStopsStart(Paragraph p) => ParaLeft(p) - 10;

    // In document space, for a paragraph at any depth. The same sums as the render walks', without the heights.
    private (double Left, double Width) TextExtent(Paragraph p)
    {
        if (p.Parent is not TableCell cell || FindCell(cell) is not { } at)
            return (ParaLeft(p), ParagraphWrapWidth(p, ContentLayoutWidth));
        var (left, width) = CellContent(at);
        return (left + CellParaLeft(p), Math.Max(10, width - CellParaLeft(p)));
    }

    private (double Left, double Width) CellContent((TableBlock tb, int r, int c) at)
    {
        double start = 10 + at.tb.Indent;
        if (at.tb.Parent is TableCell outer && FindCell(outer) is { } around) start = CellContent(around).Left;
        else if (at.tb.Parent is InlineTable { Parent: Paragraph host } it)
        {
            var (left, width) = TextExtent(host);
            foreach (var box in BuildTextLayout(host, width).HitTestTextRange(OffsetOfInline(host, it), 1))
            {
                start = left + box.X + InlineTablePad;
                break;
            }
        }
        var x = ColumnEdges(at.tb, start);
        var (r, c) = at.tb.AnchorOf(at.r, at.c);
        var cell = at.tb.Cells[r][c];
        double insetX = CellInsetX(cell);
        double right = x[Math.Min(c + at.tb.SpanOf(r, c).Item1, at.tb.Columns)];
        return (x[c] + insetX, Math.Max(10, right - x[c] - 2 * insetX));
    }

    // Part of a line brings no paragraph format along, but its tabs are nothing without their stops: a line that was empty
    // before `inserted` went into it takes them, unless it has its own.
    private void TakeTabStops(Paragraph inserted, IReadOnlyList<TabStop>? stops)
    {
        if (stops is { Count: > 0 } && BuildPlain(inserted).Contains('\t')
            && _caretPosition.Paragraph is { TabStops.Count: 0 } into && GetParagraphLength(into) == GetParagraphLength(inserted))
            into.TabStops = stops;
    }

    // One tab of a paragraph being laid out. The text source reads it, so it is filled in before the layout is built.
    private sealed class TabPlace
    {
        public int At;                // the paragraph's offset
        public int Seg;               // its segment
        public int LineStart;         // where the line it is on starts
        public double X, Width;       // from that line's start
        public TabLeader Leader;
    }

    // A tab stop past x on a line: where it is, and how text lines up there. Place is NaN when there is none.
    private readonly record struct NextTab(double Place, TabAlignment Alignment, TabLeader Leader);

    private const double DefaultTabInterval = 48;

    // Whether any stop can be reached. The one a hanging indent has at the text start cannot: such a paragraph's tabs are as
    // wide as they are without stops.
    private static bool HasTabStops(Paragraph p) => p.TabStops.Count > 0 && p.TabStops[^1].Position > 0;

    // TextLayout.HitTestPoint for a caret. It measures a point from the glyph under it, but against half the width of the
    // character, and a leader is many glyphs for one: a point anywhere in it was in front of the tab. preedit: a composition the
    // layout has at that offset.
    private static (int TextPosition, bool IsTrailing) CaretHit(TextLayout layout, Point point, Paragraph p, int preeditAt = 0, string preedit = "")
    {
        var hit = layout.HitTestPoint(point);
        int at = hit.TextPosition;
        if (HasTabStops(p) && BuildPlain(p).Insert(preeditAt, preedit) is var text && at < text.Length && text[at] == '\t')
            foreach (var box in layout.HitTestTextRange(at, 1))
                if (point.X > box.Center.X) return (at + 1, false);
        return (at, hit.IsTrailing);
    }

    // The segments with every tab one of its own, or null when there is no tab.
    private static List<LayoutSeg>? SplitAtTabs(List<LayoutSeg> segs, List<TabPlace> tabs)
    {
        if (!segs.Exists(s => s.Text != null && s.Text.Contains('\t'))) return null;
        var split = new List<LayoutSeg>();
        int offset = 0;
        foreach (var seg in segs)
        {
            if (seg.Text is not { } text) { split.Add(seg); offset++; continue; }
            for (int i = 0; i < text.Length;)
            {
                int next = text[i] == '\t' ? i + 1 : text.IndexOf('\t', i);
                if (next < 0) next = text.Length;
                var part = seg;
                part.Text = text.Substring(i, next - i);
                if (text[i] == '\t') tabs.Add(part.Tab = new TabPlace { At = offset + i, Seg = split.Count });
                split.Add(part);
                i = next;
            }
            offset += text.Length;
        }
        return split;
    }

    private static TextLayout LayoutWithTabStops(List<LayoutSeg> segs, List<TabPlace> tabs, Paragraph p,
        GenericTextParagraphProperties props, double maxWidth, double defaultInterval)
    {
        if (p.TextAlignment == TextAlignment.Justify) props = With(props, TextAlignment.Left, props.TextWrapping); // TabPlan.Justify
        var plan = new TabPlan(segs, tabs, p, props, maxWidth, defaultInterval);
        TextLayout layout;
        // The plan breaks lines where TextLayout does, so its first answer stands. It is still TextLayout that breaks them:
        // where they differ, its line starts are taken and the rest is planned from there. Each round settles a tab more.
        for (int round = 0; ; round++)
        {
            plan.Solve();
            layout = new TextLayout(new ParagraphTextSource(segs, plan.Text), props, null, maxWidth);
            if (round == TabPlan.MaxRounds || !plan.Correct(layout)) break;
            layout.Dispose();
        }
        if (p.TextAlignment == TextAlignment.Justify) plan.Justify(layout);
        LastTabRounds = plan.Rounds;
        return layout;
    }

    private static GenericTextParagraphProperties With(GenericTextParagraphProperties props, TextAlignment alignment, TextWrapping wrapping)
        => new(props.FlowDirection, alignment, true, false, props.DefaultTextRunProperties, wrapping, props.LineHeight, 0, 0);

    [ThreadStatic] internal static int LastTabRounds; // test hook: how often the last plan had to be corrected

    // Works out where each tab of a paragraph goes, from the widths of the text measured once.
    private sealed class TabPlan
    {
        internal const int MaxRounds = 8;
        internal int Rounds;

        private readonly List<LayoutSeg> _segs;
        private readonly List<TabPlace> _tabs;
        private readonly Paragraph _p;
        private readonly double _maxWidth, _limit, _interval, _gridStart;
        internal readonly string Text;
        private readonly double[] _before; // the width of all text before an offset, tabs not counted
        private readonly List<(int Start, int End)> _runs = new(); // the text as TextLayout has it in runs: one font each
        private readonly List<(int Start, int End)> _hardLines = new();
        private readonly Dictionary<int, int> _knownStart = new(); // tab -> its line's start, where TextLayout had it elsewhere

        // The line being filled: where it starts, and the x it would put offset 0 at (x of i = _before[i] - _origin).
        private int _lineStart;
        private double _origin;
        private readonly List<(int Measure, int Wrap)> _breaks = new(); // of the piece of text between two tabs
        private int _run;

        internal TabPlan(List<LayoutSeg> segs, List<TabPlace> tabs, Paragraph p, GenericTextParagraphProperties props,
            double maxWidth, double defaultInterval)
        {
            (_segs, _tabs, _p, _maxWidth) = (segs, tabs, p, maxWidth);
            _limit = maxWidth - 0.05; // text placed to END at the line's end must not be a rounding error too wide for it
            _interval = defaultInterval > 0 && double.IsFinite(defaultInterval) ? defaultInterval : DefaultTabInterval;
            _gridStart = DefaultStopsStart(p);
            Text = string.Concat(segs.Select(s => s.Text ?? ObjChar.ToString()));

            // Shaped as in the layout to come, but on endless lines and with tabs of no width.
            _before = new double[Text.Length + 1];
            int at = 0;
            foreach (var s in segs)
            {
                if (s.Text == null) _before[at + 1] = s.DrawTable != null ? s.TableSize.Width : s.ImageSize.Width;
                at += s.Text?.Length ?? 1;
            }
            using var measured = new TextLayout(new ParagraphTextSource(segs, Text), With(props, TextAlignment.Left, TextWrapping.NoWrap));
            foreach (var line in measured.TextLines)
            {
                _hardLines.Add((line.FirstTextSourceIndex, line.FirstTextSourceIndex + line.Length - line.NewLineLength));
                foreach (var run in line.TextRuns)
                {
                    if (!IsText(run, out int start)) continue;
                    _runs.Add((start, start + run.Length));
                    var glyphs = ((ShapedTextRun)run).ShapedBuffer;
                    for (int g = 0; g < glyphs.Length; g++) _before[start + Character(glyphs, g) + 1] += glyphs[g].GlyphAdvance;
                }
            }
            _runs.Sort(); // a line has them in the order they are seen in, where Hebrew or Arabic runs backwards
            for (int i = 1; i < _before.Length; i++) _before[i] += _before[i - 1];
        }

        // Whether a run of a layout is of the paragraph's text (not a tab, a picture or a table), and from where on. Every
        // such run is a part of Text itself.
        private bool IsText(TextRun run, out int start)
        {
            start = 0;
            return run is ShapedTextRun { ShapedBuffer.Length: > 0 }
                && MemoryMarshal.TryGetString(run.Text, out string? of, out start, out _) && ReferenceEquals(of, Text);
        }

        // The character in its run that a glyph is for.
        private static int Character(ShapedBuffer glyphs, int g)
            => glyphs[g].GlyphCluster - Math.Min(glyphs[0].GlyphCluster, glyphs[glyphs.Length - 1].GlyphCluster);

        private double X(int offset) => _before[offset] - _origin;

        private void NewLine(int at) => (_lineStart, _origin) = (at, _before[at]);

        internal void Solve()
        {
            for (int i = 0; i < _segs.Count; i++) if (_segs[i].NewLine) SetNewLine(i, false);
            int k = 0;
            _run = 0;
            foreach (var (start, end) in _hardLines)
            {
                if (k == _tabs.Count) return;
                if (_tabs[k].At >= end) continue;
                NewLine(start);
                Flow(start, _tabs[k].At);
                for (; k < _tabs.Count && _tabs[k].At < end; k++)
                {
                    int next = k + 1 < _tabs.Count ? Math.Min(_tabs[k + 1].At, end) : end;
                    if (_knownStart.TryGetValue(k, out int known)) StartLineAt(known, k);
                    Place(_tabs[k], next);
                }
            }
        }

        private void SetNewLine(int seg, bool value) { var s = _segs[seg]; s.NewLine = value; _segs[seg] = s; }

        // The line of tab k starts at `start`; the tabs between the two are placed.
        private void StartLineAt(int start, int k)
        {
            NewLine(start);
            for (int j = k - 1; j >= 0 && _tabs[j].At >= start; j--) _origin -= _tabs[j].Width;
        }

        private void Place(TabPlace tab, int end)
        {
            int from = tab.At + 1;
            FindBreaks(from, end);
            double chunk = _before[_breaks.Count > 0 ? _breaks[0].Measure : from] - _before[from]; // the first word
            double x = X(tab.At);
            var stop = Next(x);
            bool Fits() => (stop.Alignment == TabAlignment.Left ? stop.Place : x) + chunk <= _limit; // false for no stop
            if (!Fits() && _lineStart < tab.At && FitsOnNewLine(from, end))
            {
                SetNewLine(tab.Seg, true);
                NewLine(tab.At);
                x = 0;
                stop = Next(0);
            }

            double right; // where the tab ends
            if (double.IsNaN(stop.Place)) right = x;
            else if (stop.Alignment == TabAlignment.Left) right = stop.Place;
            else
            {
                // The text up to the next tab, or as much of it as stays on this line, without the spaces it ends in.
                int stays = end;
                while (stays > from && char.IsWhiteSpace(Text[stays - 1])) stays--;
                if (x + _before[stays] - _before[from] > _limit)
                {
                    stays = from;
                    foreach (var b in _breaks)
                        if (x + _before[b.Measure] - _before[from] <= _limit) stays = b.Measure;
                        else break;
                }
                double width = _before[stays] - _before[from];
                double atStop = stop.Alignment switch
                {
                    TabAlignment.Center => width / 2,
                    TabAlignment.Decimal => _before[DecimalPoint(from, stays)] - _before[from],
                    _ => width,
                };
                right = Math.Clamp(stop.Place - atStop, x, Math.Max(x, _limit - width));
            }
            (tab.LineStart, tab.X, tab.Width, tab.Leader) = (_lineStart, x, right - x, stop.Leader);
            _origin -= tab.Width;

            // The tab stays, but nothing fits after it: the text starts the next line. (TextLayout would go back to the last
            // space before the tab.)
            if (from < end && _lineStart < tab.At && right + FirstCharacter(from, end) > _limit)
            {
                SetNewLine(tab.Seg + 1, true);
                NewLine(from);
            }
            Flow(from, end);
        }

        private double FirstCharacter(int from, int end)
            => _before[Math.Min(end, char.IsHighSurrogate(Text[from]) ? from + 2 : from + 1)] - _before[from];

        // Whether moving a tab to a new line gets at least something of its text onto it. Where the first stop is at the very
        // end of the line, the tab would stand alone there.
        private bool FitsOnNewLine(int from, int end)
        {
            var stop = Next(0);
            return stop.Alignment != TabAlignment.Left || from == end || stop.Place + FirstCharacter(from, end) <= _limit;
        }

        private NextTab Next(double x)
        {
            const double here = 0.01; // a tab that starts at a stop goes to the one after it
            foreach (var t in _p.TabStops)
                if (Math.Min(t.Position, _limit) is var place && place > x + here) return new NextTab(place, t.Alignment, t.Leader);
            double grid = (Math.Floor((x + _gridStart + here) / _interval) + 1) * _interval - _gridStart;
            return new NextTab(grid <= _limit ? grid : double.NaN, TabAlignment.Left, TabLeader.None);
        }

        // The offset at the stop of a decimal tab: the first decimal point, or the end of a number before it ("1,234|.50",
        // "(125|) kg", "12| ea", "|.5").
        private int DecimalPoint(int from, int end)
        {
            var format = CultureInfo.CurrentCulture.NumberFormat;
            bool Is(string sign, int at) => sign.Length > 0 && string.CompareOrdinal(Text, at, sign, 0, sign.Length) == 0;
            int i = from;
            while (i < end && !char.IsAsciiDigit(Text[i]) && !Is(format.NumberDecimalSeparator, i)) i++;
            while (i < end && (char.IsAsciiDigit(Text[i])
                               || Is(format.NumberGroupSeparator, i) && i + 1 < end && char.IsAsciiDigit(Text[i + 1]))) i++;
            return i;
        }

        // Fills lines with the text from..to (no tab in it), as TextLayout does: a line ends at the last break that fits, or
        // in the middle of a word that has a line to itself.
        private void Flow(int from, int to)
        {
            if (from >= to) return;
            if (X(to) <= _maxWidth) return;
            FindBreaks(from, to);
            int wrap = -1;
            foreach (var b in _breaks)
            {
                while (X(b.Measure) > _maxWidth)
                {
                    if (wrap > _lineStart) NewLine(wrap);
                    else
                    {
                        int cut = Math.Max(from, _lineStart);
                        while (cut < b.Measure && X(cut + 1) <= _maxWidth) cut++;
                        NewLine(Math.Max(cut, _lineStart + 1));
                    }
                    wrap = -1;
                }
                wrap = b.Wrap;
            }
        }

        // Where the text from..to may be broken: Measure is the end of the word, Wrap the start of the next. TextLayout asks
        // each run by itself, and does not count the end of a run unless it is a space.
        private void FindBreaks(int from, int to)
        {
            _breaks.Clear();
            // Pieces are asked for left to right, each up to twice.
            while (_run > 0 && _runs[_run - 1].End > from) _run--;
            while (_run < _runs.Count && _runs[_run].End <= from) _run++;
            for (int r = _run; r < _runs.Count && _runs[r].Start < to; r++)
            {
                int first = Math.Max(_runs[r].Start, from), last = Math.Min(_runs[r].End, to);
                var breaks = new LineBreakEnumerator(Text.AsSpan(first, last - first));
                while (breaks.MoveNext(out var b))
                    if (b.PositionMeasure != b.PositionWrap || first + b.PositionWrap != last)
                        _breaks.Add((first + b.PositionMeasure, first + b.PositionWrap));
            }
            if (_breaks.Count == 0 || _breaks[^1].Wrap < to) _breaks.Add((to, to));
        }

        // Takes the widths of the layout's text where they are not the measured ones. A character its run's font lacks comes from
        // the font before it on the line, where that has it: behind a tab that went to a new line it may come from another one.
        private bool Remeasure(TextLayout layout)
        {
            double[]? widths = null;
            foreach (var line in layout.TextLines)
                foreach (var run in line.TextRuns)
                {
                    if (!IsText(run, out int start)) continue;
                    var glyphs = ((ShapedTextRun)run).ShapedBuffer;
                    double width = 0;
                    for (int g = 0; g < glyphs.Length; g++) width += glyphs[g].GlyphAdvance;
                    if (Math.Abs(width - (_before[start + run.Length] - _before[start])) < 0.01) continue;
                    if (widths == null)
                    {
                        widths = new double[Text.Length];
                        for (int i = 0; i < widths.Length; i++) widths[i] = _before[i + 1] - _before[i];
                    }
                    Array.Clear(widths, start, run.Length);
                    for (int g = 0; g < glyphs.Length; g++) widths[start + Character(glyphs, g)] += glyphs[g].GlyphAdvance;
                }
            if (widths == null) return false;
            for (int i = 0; i < widths.Length; i++) _before[i + 1] = _before[i] + widths[i];
            return true;
        }

        // Whether the layout has text of another width than planned, or a tab on another line. Everything up to the first such
        // tab is as planned, so where its line really starts is known for good.
        internal bool Correct(TextLayout layout)
        {
            if (Remeasure(layout))
            {
                Rounds++;
                return true;
            }
            var lines = layout.TextLines;
            int l = 0;
            for (int k = 0; k < _tabs.Count; k++)
            {
                while (l + 1 < lines.Count && lines[l + 1].FirstTextSourceIndex <= _tabs[k].At) l++;
                if (lines[l].FirstTextSourceIndex == _tabs[k].LineStart) continue;
                _knownStart[k] = lines[l].FirstTextSourceIndex;
                Rounds++;
                return true;
            }
            return false;
        }

        // Justifies the layout, which was made left-aligned: TextLayout widens every gap of a line (and tabs, which it takes
        // for one), and that moves what stands at a tab stop. Here it is the gaps after the line's last tab.
        internal void Justify(TextLayout layout)
        {
            int k = 0;
            foreach (var line in layout.TextLines)
            {
                int from = line.FirstTextSourceIndex, end = from + line.Length;
                bool last = end >= Text.Length || line.NewLineLength > 0 || line.TextLineBreak?.TextEndOfLine != null;
                for (; k < _tabs.Count && _tabs[k].At < end; k++) from = _tabs[k].At + 1;
                if (last) continue;
                while (end > from && char.IsWhiteSpace(Text[end - 1])) end--;
                var gaps = new HashSet<int>(); // the character that gets wider: the space, or the one before a break without any
                var breaks = new LineBreakEnumerator(Text.AsSpan(from, end - from));
                while (breaks.MoveNext(out var b))
                    if (!b.Required && from + b.PositionWrap < end) gaps.Add(from + (b.PositionMeasure < b.PositionWrap ? b.PositionMeasure : b.PositionMeasure - 1));
                if (gaps.Count > 0 && _maxWidth > line.Width) line.Justify(new WiderGaps(this, gaps, (_maxWidth - line.Width) / gaps.Count));
            }
        }

        private sealed class WiderGaps(TabPlan plan, HashSet<int> gaps, double by) : JustificationProperties
        {
            public override double Width => plan._maxWidth;

            public override void Justify(TextLine line)
            {
                foreach (var run in line.TextRuns)
                {
                    if (!plan.IsText(run, out int start)) continue;
                    var shaped = (ShapedTextRun)run;
                    var glyphs = shaped.ShapedBuffer;
                    for (int g = 0; g < glyphs.Length; g++)
                    {
                        int at = Character(glyphs, g);
                        if (!gaps.Contains(start + at) || g + 1 < glyphs.Length && Character(glyphs, g + 1) == at) continue;
                        glyphs[g] = new GlyphInfo(glyphs[g].GlyphIndex, glyphs[g].GlyphCluster, glyphs[g].GlyphAdvance + by, glyphs[g].GlyphOffset);
                    }
                    shaped.GlyphRun.GlyphInfos = glyphs; // it holds on to what it made of them before
                }
            }
        }
    }

    // The tab as the run of one character: a blank as wide as the tab, or the leader's character repeated over that width.
    // next: the text behind it.
    private static ShapedTextRun TabRun(TabPlace tab, TextRunProperties props, string? next)
    {
        var face = props.Typeface.GlyphTypeface;
        double em = props.FontRenderingEmSize;
        GlyphInfo Shape(string s)
        {
            using var b = TextShaper.Current.ShapeText(s, new TextShaperOptions(face, em, 0, props.CultureInfo));
            return b[0];
        }
        ushort blank = Shape(" ").GlyphIndex;
        var glyphs = new List<GlyphInfo>();
        if (tab.Leader != TabLeader.None)
        {
            var mark = Shape(tab.Leader switch { TabLeader.Dot => ".", TabLeader.Hyphen => "-", _ => "_" });
            double step = mark.GlyphAdvance;
            if (mark.GlyphIndex != 0 && step >= 0.5 && tab.Width >= step)
            {
                if (tab.Leader == TabLeader.Underline)
                {
                    // Up to the very end: the last one lies over the one before it.
                    int n = (int)(tab.Width / step);
                    double rest = tab.Width - n * step;
                    for (int i = 0; i < n; i++) glyphs.Add(new GlyphInfo(mark.GlyphIndex, 0, i == n - 1 ? rest : step));
                    glyphs.Add(new GlyphInfo(mark.GlyphIndex, 0, step));
                }
                else
                {
                    // Counted from the line's start, so the dots of lines below each other are too.
                    double first = Math.Ceiling(tab.X / step) * step - tab.X;
                    int n = (int)((tab.Width - first) / step);
                    if (n > 0)
                    {
                        glyphs.Add(new GlyphInfo(blank, 0, first));
                        for (int i = 0; i < n; i++) glyphs.Add(new GlyphInfo(mark.GlyphIndex, 0, i == n - 1 ? tab.Width - first - (n - 1) * step : step));
                    }
                }
            }
        }
        if (glyphs.Count == 0) glyphs.Add(new GlyphInfo(blank, 0, tab.Width));
        // What TextLayout takes the character for. Not white space: it does not underline that at the end of a run, nor count it
        // when it centres a line. And a letter of the direction the text behind it runs in: TextLayout gives the first character
        // behind a run like this one the run's direction, and a Hebrew word would have its first letter at the wrong end.
        bool rightToLeft = next is [>= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFC', ..];
        var buffer = new ShapedBuffer((rightToLeft ? "\u05D0" : "\u2800").AsMemory(), glyphs.Count, face, em, 0);
        for (int i = 0; i < glyphs.Count; i++) buffer[i] = glyphs[i];
        return new ShapedTextRun(buffer, props);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

// Character/paragraph formatting commands (toolbar/context-menu surface), list toggling with
// hard-line splitting, hyperlinks, and the format painter. Part of RichEditor (split out of the
// main file for readability).
public partial class RichEditor
{
    // ---- Format painter ----
    // Snapshot of character formatting captured from the source selection; non-null while armed.
    private (FontWeight w, FontStyle st, TextDecorationCollection? dec, double size, string? family, IBrush? fg, IBrush? bg)? _painterFmt;

    /// <summary>True while the format painter is armed (the next selection receives the captured formatting).</summary>
    public bool IsFormatPainterActive => _painterFmt != null;

    /// <summary>
    /// Captures character formatting from the current caret/selection and arms the format painter: the
    /// next selection the user makes will receive that formatting. Calling again re-captures; if already
    /// armed, cancels. Bind to a toolbar toggle. Does nothing in a read-only editor.
    /// </summary>
    public void StartFormatPainter()
    {
        if (IsReadOnly) return; // a viewer applies no formatting (as the WinUI control)
        if (_painterFmt != null) { CancelFormatPainter(); return; } // toggle off
        // The selection's first character, whichever way it was made: from a backward one, the character after it was taken.
        var from = _selectionStart.Paragraph == null ? _caretPosition
            : _selectionStart.CompareTo(_selectionEnd) <= 0 ? _selectionStart : _selectionEnd;
        var p = from.Paragraph;
        if (p == null) return;
        int off = from.Offset;
        var src = RunAtOffset(p, off) ?? RunAtOffset(p, Math.Max(0, off - 1)) ?? TypingSource(p, off).Run;
        if (src == null) return;
        _painterFmt = (src.FontWeight, src.FontStyle, src.TextDecorations,
            src.FontSize, src.FontFamily, src.Foreground, src.Background);
        Cursor = CrossCursor;
    }

    /// <summary>Disarms the format painter without applying.</summary>
    public void CancelFormatPainter()
    {
        _painterFmt = null;
        Cursor = IbeamCursor;
    }

    internal void ApplyFormatPainterToSelection()
    {
        if (_painterFmt is not { } f) return;
        if (_selectionStart.Paragraph == null || _selectionStart.CompareTo(_selectionEnd) == 0) return;
        ApplyStyleToSelection(r =>
        {
            r.FontWeight = f.w; r.FontStyle = f.st; r.TextDecorations = f.dec;
            r.FontSize = f.size; r.FontFamily = f.family; r.Foreground = f.fg; r.Background = f.bg;
        });
        CancelFormatPainter();
    }

    /// <summary>Toggles bold on the current selection (or the caret run).</summary>
    public void ToggleBold() => ToggleCharacterFormat(
        r => (int)r.FontWeight >= 600, (r, on) => r.FontWeight = on ? FontWeight.Bold : FontWeight.Normal);
    /// <summary>Toggles italic on the current selection (or the caret run).</summary>
    public void ToggleItalic() => ToggleCharacterFormat(
        r => r.FontStyle == FontStyle.Italic, (r, on) => r.FontStyle = on ? FontStyle.Italic : FontStyle.Normal);

    // Word rule for the toggles: the target as a WHOLE decides the direction — off only when every
    // character already has it, otherwise on for all. Flipping run by run turned "normal BOLD normal"
    // into "BOLD normal BOLD".
    //
    // `forced`: where the renderer draws the format whatever the run says (a plain link's underline — a
    // heading's bold was one until it became a run attribute, see HeadingStyle). Such text counts as having it — the toggle judges what is SHOWN, as the toolbar
    // reports it — and when every targeted character is forced the toggle does nothing and records no undo
    // step: no change it could make would show. It used to flip a hidden flag in a heading (bold on, bold
    // off, the screen unchanged), and push an empty undo step on a link. (Backported from the WinUI port.)
    private void ToggleCharacterFormat(Func<Run, bool> has, Action<Run, bool> set, Func<Run, Paragraph, bool>? forced = null)
    {
        if (IsReadOnly || NotForTheHeldObject(text: true)) return;
        var targets = ToggleTargets();
        if (forced != null && targets.Count > 0 && targets.All(x => forced(x.Run, x.Para))) return;
        bool allOn = targets.Count > 0 && targets.All(x => has(x.Run) || (forced?.Invoke(x.Run, x.Para) ?? false));
        ApplyStyleToSelection(r => set(r, !allOn));
    }

    // What a toggle judges, read WITHOUT touching the document (ApplyPropertyValue would split runs before
    // the undo checkpoint): the runs the command will style, with their paragraphs (a heading's bold is
    // forced per paragraph) — a cell block's every run, a selection's covered runs, the caret word's runs —
    // or, at an empty caret, the run the typed text will take its format from. A run whose covered part
    // holds no visible character (empty, or only line breaks) gets no say.
    private List<(Run Run, Paragraph Para)> ToggleTargets()
    {
        var list = new List<(Run Run, Paragraph Para)>();
        void Covered(Paragraph p, int a, int b)
        {
            int pos = 0;
            foreach (var inl in p.Inlines)
            {
                int len = InlineLen(inl);
                if (inl is Run r && len > 0 && pos < b && pos + len > a)
                {
                    int from = Math.Max(a, pos) - pos, to = Math.Min(b, pos + len) - pos;
                    if (r.Text!.AsSpan(from, to - from).Trim('\n').Length > 0) list.Add((r, p));
                }
                pos += len;
            }
        }
        if (SelectedCellsBlock() is { } cells)
            foreach (var p in CellBlockParagraphs(cells)) Covered(p, 0, int.MaxValue);
        else if (_selectionStart.Paragraph != null && _selectionEnd.Paragraph != null && _selectionStart.CompareTo(_selectionEnd) != 0)
        {
            // What the style will be applied to, by the same walk: with one of its own, the cells of an inline table before the
            // selection's start in its paragraph counted here and were never styled, so bold did not turn off (round 37).
            foreach (var c in new TextRange(_selectionStart, _selectionEnd).Covered()) Covered(c.Paragraph, c.From, c.To);
        }
        else if (_caretPosition.Paragraph is { } cp)
        {
            if (CaretWord(cp) is { } w) Covered(cp, w.Start, w.End);
            else list.Add((CaretFormatRun() ?? new Run(), cp));
        }
        return list;
    }

    // The word the caret is in — Word: with nothing selected a caret inside a word styles that word — or
    // null on a word boundary / empty line, where a style becomes pending for the next typed text.
    private (int Start, int End)? CaretWord(Paragraph p)
    {
        string plain = BuildPlain(p);
        int off = Math.Clamp(_caretPosition.Offset, 0, plain.Length);
        static bool IsWord(char ch) => char.IsLetterOrDigit(ch) || ch == '_';
        bool inWord = (off < plain.Length && IsWord(plain[off])) || (off > 0 && IsWord(plain[off - 1]));
        return inWord ? WordBoundsAt(plain, off) : null;
    }
    /// <summary>Sets the font size of the current selection (or the caret run).</summary>
    public void SetFontSize(double size) { if (double.IsFinite(size) && size > 0) ApplyStyleToSelection(r => r.FontSize = size); }

    // Standard point-size ladder for the 크게/작게 (larger/smaller) commands.
    private static readonly double[] FontSizeLadder =
        { 8, 9, 10, 10.5, 11, 12, 14, 16, 18, 20, 24, 28, 32, 36, 40, 48, 56, 72, 96 };

    /// <summary>Bumps the font size to the next larger step on the standard ladder, each size in the selection from its own.</summary>
    public void IncreaseFontSize() => StepFontSize(+1);
    /// <summary>Drops the font size to the next smaller step on the standard ladder, each size in the selection from its own.</summary>
    public void DecreaseFontSize() => StepFontSize(-1);

    // Run by run: one size for the whole selection, a step from the caret's, made 20 pt text beside 10 pt smaller with
    // "larger" (round 37).
    private void StepFontSize(int dir) => ApplyStyleToSelection(r =>
    {
        double cur = DrawnRunSize(r, DefaultFontSize), next = NextFontSize(cur, dir);
        if (next != cur) r.FontSize = next;
    });

    // The ladder's next size; a size past its end stays (120 pt "larger" went down to 96).
    internal static double NextFontSize(double cur, int dir)
    {
        if (dir > 0) { foreach (var v in FontSizeLadder) if (v > cur + 0.01) return v; }
        else for (int i = FontSizeLadder.Length - 1; i >= 0; i--) if (FontSizeLadder[i] < cur - 0.01) return FontSizeLadder[i];
        return cur;
    }
    /// <summary>Sets the foreground brush of the current selection (or the caret run); pass <see langword="null"/>
    /// to clear back to the automatic default (<see cref="DefaultForeground"/> — matters for dark-theme hosts, where a
    /// stamped explicit black would vanish against the background).</summary>
    public void SetForeground(IBrush? brush) { ApplyStyleToSelection(r => r.Foreground = brush); }
    /// <summary>Sets the font family of the current selection (or the caret run).</summary>
    public void SetFontFamily(string family) { ApplyStyleToSelection(r => r.FontFamily = family); }
    /// <summary>Sets the highlight (background) brush of the current selection; pass <see langword="null"/> to clear.</summary>
    public void SetHighlight(IBrush? brush) { ApplyStyleToSelection(r => r.Background = brush); }
    /// <summary>Sets the host marker (<see cref="Run.Tag"/>) on the current selection (or the caret word), like the other
    /// formatting commands: runs split at the selection's edges, one undo step. <see langword="null"/> or empty clears it.
    /// The editor never writes the marker to its own formats; persisting it is the host's.</summary>
    public void SetRunTag(string? tag)
    {
        string? value = string.IsNullOrEmpty(tag) ? null : tag;
        ApplyStyleToSelection(r => r.Tag = value);
    }

    // Applies a paragraph-level change to EVERY paragraph the selection touches (just the caret's when
    // the selection is collapsed), at any depth — cell and inline-table paragraphs included. Single
    // choke point for the paragraph commands, which each used to poke `_caretPosition.Paragraph`
    // directly: selecting several paragraphs and clicking "center" only aligned the one the caret
    // happened to land on, while the list commands on the same toolbar already applied to the whole
    // selection. NotifyStatus because indent/spacing/heading all change block heights.
    // `unchanged`: true when the action would leave that paragraph as it is. When it holds for every target, nothing
    // is recorded — outdenting at 0 or re-picking the current alignment left an undo step that undid nothing.
    private void ApplyToSelectedParagraphs(Action<Paragraph> action, Func<Paragraph, bool>? unchanged = null)
    {
        if (_caretPosition.Paragraph == null || IsReadOnly || NotForTheHeldObject()) return;
        var targets = SelectedParagraphsInOrder();
        if (targets.Count == 0) targets = new List<Paragraph> { _caretPosition.Paragraph };
        if (unchanged != null && targets.All(unchanged)) return;
        if (Document != null) PushUndo();
        foreach (var p in targets) action(p);
        InvalidateVisual();
        NotifyStatus();
    }

    /// <summary>Adjusts the indent of every selected paragraph by <paramref name="delta"/> pixels
    /// (each clamped 0–400); the caret paragraph alone when nothing is selected.</summary>
    public void Indent(double delta)
    {
        if (!double.IsFinite(delta)) return;
        ApplyToSelectedParagraphs(p => p.Indent = Math.Clamp(p.Indent + delta, 0, 400),
            p => Math.Clamp(p.Indent + delta, 0, 400) == p.Indent);
    }
    /// <summary>Sets the text alignment of every selected paragraph (the caret paragraph when nothing
    /// is selected).</summary>
    public void SetTextAlignment(TextAlignment align)
        => ApplyToSelectedParagraphs(p => p.TextAlignment = align, p => p.TextAlignment == align);
    /// <summary>Sets the absolute line-box height (px) of every selected paragraph ("exactly" spacing).
    /// Prefer <see cref="SetLineSpacing"/> for proportional spacing that scales with font size.</summary>
    // Setting either form clears the other, as on the WinUI control: a fixed height set on a paragraph with a proportional
    // spacing changed nothing on screen (the spacing wins) and the file kept both (2026-11-09). Equals: NaN matches NaN.
    public void SetLineHeight(double height)
    {
        if (!double.IsNaN(height) && (!double.IsFinite(height) || height <= 0)) return;
        ApplyToSelectedParagraphs(p => { p.LineHeight = height; p.LineSpacing = double.NaN; },
            p => p.LineHeight.Equals(height) && double.IsNaN(p.LineSpacing));
    }
    /// <summary>Sets proportional line spacing on every selected paragraph as HWP % ÷ 100 — line box =
    /// largest font size × <paramref name="multiplier"/> (1.6 = 160%). <see cref="double.NaN"/> clears it
    /// (back to the HWP default 160%).</summary>
    public void SetLineSpacing(double multiplier)
    {
        if (!double.IsNaN(multiplier) && (!double.IsFinite(multiplier) || multiplier <= 0)) return;
        ApplyToSelectedParagraphs(p => { p.LineSpacing = multiplier; p.LineHeight = double.NaN; },
            p => p.LineSpacing.Equals(multiplier) && double.IsNaN(p.LineHeight));
    }
    /// <summary>Toggles a bullet list on the selected paragraphs.</summary>
    public void ToggleBullet() { SetListType(ListKind.Bullet); }
    /// <summary>Toggles a numbered list on the selected paragraphs.</summary>
    public void ToggleNumbering() { SetListType(ListKind.Ordered); }
    /// <summary>Applies a specific bullet/number marker style to the selected paragraphs, turning the
    /// list on (never a toggle). The style implies the list kind (bullets vs numbers).</summary>
    public void SetListStyle(ListMarkerStyle style) { SetListType(ListMarkerStyleKind(style), style); }

    /// <summary>Removes the list attribute (bullet/number, marker style, and nesting level) from the
    /// selected paragraphs entirely. Unlike the toggle, this always clears regardless of the current list
    /// kind, so it's discoverable as a "None" list-style pick.</summary>
    public void RemoveList()
    {
        if (_caretPosition.Paragraph == null || Document == null || IsReadOnly || NotForTheHeldObject()) return;
        // Any depth: clearing a list needs no block splicing, so cell paragraphs are cleared too.
        var targets = SelectedParagraphsInOrder();
        if (targets.Count == 0) targets = new List<Paragraph> { _caretPosition.Paragraph };
        // No list anywhere in it: no undo step that undoes nothing (see ApplyToSelectedParagraphs).
        if (targets.All(p => p.ListType == ListKind.None && p.ListMarker == ListMarkerStyle.Default && p.ListLevel == 0)) return;
        PushUndo();
        foreach (var p in targets) ClearList(p);
        UpdateParents(Document);
        InvalidateMeasure(); // the list gutter moves the wrap width, and so the height
        InvalidateVisual();
        NotifyStatus();
    }

    // Turning a list off clears the WHOLE list state, not just the kind: a level left behind keeps indenting the
    // paragraph (the gutter is added by level, whatever the kind), and a marker style left behind came back if the
    // paragraph became a list again.
    private static void ClearList(Paragraph p)
    {
        p.ListType = ListKind.None;
        p.ListMarker = ListMarkerStyle.Default;
        p.ListLevel = 0;
    }

    // The list kind a marker style belongs to (number formats -> Ordered, everything else -> Bullet).
    private static ListKind ListMarkerStyleKind(ListMarkerStyle s) => s switch
    {
        ListMarkerStyle.Decimal or ListMarkerStyle.DecimalParen or ListMarkerStyle.LowerAlpha
            or ListMarkerStyle.UpperAlpha or ListMarkerStyle.LowerRoman => ListKind.Ordered,
        _ => ListKind.Bullet,
    };

    private void SetListType(ListKind kind, ListMarkerStyle? marker = null)
    {
        if (_caretPosition.Paragraph == null || Document == null || IsReadOnly || NotForTheHeldObject()) return;
        // A style pick on paragraphs that already are that list, with that marker and no hard line to split,
        // changes nothing: no undo step that undoes nothing.
        if (marker is { } m0)
        {
            var sel = SelectedParagraphsInOrder();
            if (sel.Count == 0) sel = new List<Paragraph> { _caretPosition.Paragraph };
            if (sel.All(p => p.ListType == kind && p.ListMarker == m0 && !p.Inlines.Any(i => i is Run r && r.Text?.Contains('\n') == true))) return;
        }
        PushUndo();
        // Every selected paragraph at any depth (just the caret's when there's no selection). One rule for the
        // direction, as on the WinUI control: a style pick always turns the list on; the plain bullet/number toggle
        // turns it on unless EVERY selected paragraph already has this kind (the caret's paragraph used to decide, so
        // a mixed selection could lose its bullets). Off clears the whole list state (ClearList), not just the kind.
        var selected = SelectedParagraphsInOrder();
        if (selected.Count == 0) selected.Add(_caretPosition.Paragraph);
        bool turningOff = marker == null && selected.All(p => p.ListType == kind);
        void ApplyMarker(Paragraph par) { if (marker.HasValue) par.ListMarker = marker.Value; }

        if (turningOff)
        {
            foreach (var p in selected) ClearList(p);
            UpdateParents(Document);
            InvalidateMeasure(); // the list gutter moves the wrap width, and so the height
            InvalidateVisual();
            NotifyStatus();
            return;
        }
        // Build a single O(B) index map for top-level blocks so multi-paragraph list toggling stays O(B + N log N)
        // instead of repeating Document.Blocks.Contains / IndexOf per paragraph.
        var topIndex = new Dictionary<Block, int>(Document.Blocks.Count);
        for (int i = 0; i < Document.Blocks.Count; i++) topIndex[Document.Blocks[i]] = i;

        static bool HasEmbeddedNewline(Paragraph par)
        {
            foreach (var inl in par.Inlines)
                if (inl is Run r && r.Text != null && r.Text.Contains('\n')) return true;
            return false;
        }

        // Only top-level paragraphs with embedded hard lines (\n) need to splice Document.Blocks;
        // cell paragraphs and single-line top-level paragraphs are updated directly in place.
        var targetsToSplit = new List<(Paragraph Para, int Index)>();
        foreach (var p in selected)
        {
            if (topIndex.TryGetValue(p, out int bIdx) && HasEmbeddedNewline(p))
            {
                targetsToSplit.Add((p, bIdx));
                continue;
            }
            p.ListType = kind;
            ApplyMarker(p);
        }
        if (targetsToSplit.Count == 0)
        {
            InvalidateMeasure(); // the list gutter moves the wrap width, and so the height
            InvalidateVisual();
            NotifyStatus();
            return;
        }
        // Turning a list on: split each multi-line target's hard lines (\n) into independent list-item paragraphs.
        // Process from the bottom up so earlier block indices stay valid while we splice. The selection
        // anchors and caret are re-mapped onto the split items so the highlight (and caret) are kept.
        var ssP = _selectionStart.Paragraph; int ssO = _selectionStart.Offset;
        var seP = _selectionEnd.Paragraph; int seO = _selectionEnd.Offset;
        var cpP = _caretPosition.Paragraph; int cpO = _caretPosition.Offset;
        TextPointer? nSs = null, nSe = null, nCp = null;

        // Maps an (offset within a multi-line paragraph) onto the matching split item + local offset.
        (Paragraph, int) MapInto(List<Paragraph> items, Paragraph tp, int off)
        {
            string plain = BuildPlain(tp);
            int line = 0, lineStart = 0, lim = Math.Min(off, plain.Length);
            for (int i = 0; i < lim; i++) if (plain[i] == '\n') { line++; lineStart = i + 1; }
            var it = items[Math.Min(line, items.Count - 1)];
            return (it, Math.Min(off - lineStart, GetParagraphLength(it)));
        }

        targetsToSplit.Sort((a, b) => b.Index.CompareTo(a.Index));
        foreach (var (tp, idx) in targetsToSplit)
        {
            var items = SplitByNewlines(tp);
            foreach (var it in items) { it.ListType = kind; ApplyMarker(it); it.Parent = Document; }
            Document.Blocks.RemoveAt(idx);
            for (int k = 0; k < items.Count; k++) Document.Blocks.Insert(idx + k, items[k]);
            if (tp == ssP) { var (p2, o2) = MapInto(items, tp, ssO); nSs = new TextPointer(p2, o2); }
            if (tp == seP) { var (p2, o2) = MapInto(items, tp, seO); nSe = new TextPointer(p2, o2); }
            if (tp == cpP) { var (p2, o2) = MapInto(items, tp, cpO); nCp = new TextPointer(p2, o2); }
        }
        if (nSs != null) _selectionStart = nSs;
        if (nSe != null) _selectionEnd = nSe;
        if (nCp != null) _caretPosition = nCp;
        UpdateParents(Document);
        // A selected inline object moved with its line into a split item (the same instance), but the selection still
        // named the discarded host, which still lists it: the next insert went "just after" it, outside the document.
        if (_selectedInlineTable is { } st && st.it.Parent is Paragraph th) _selectedInlineTable = (th, st.it);
        if (_selectedInline is { } si && si.img.Parent is Paragraph ih) _selectedInline = (ih, si.img);
        InvalidateMeasure(); // the list gutter moves the wrap width, and so the height
        InvalidateVisual();
        NotifyStatus();
    }

    // The line spacing the toolbar's box shows for a paragraph, in percent (unset = the default).
    internal static int ShownSpacingPercent(double lineSpacing)
        => (int)Math.Round((double.IsNaN(lineSpacing) || lineSpacing <= 0 ? DefaultLineSpacing : lineSpacing) * 100);

    // With no paragraph to show it (a picture held selected), no: the box then hears that its value went nowhere.
    internal bool SelectionShowsLineSpacing(int percent)
        => SelectedParagraphsInOrder() is { Count: > 0 } all && all.TrueForAll(p => ShownSpacingPercent(p.LineSpacing) == percent);

    // Every paragraph the current selection touches, in document order and at ANY depth — table cells
    // and nested/inline tables included (or just the caret's paragraph when collapsed). Paragraph-level
    // commands must reach cell paragraphs too; only the ones that splice Document.Blocks need the
    // top-level subset below.
    // The paragraph a selection only ends in front of (Shift+Down from a line's start) has nothing of it highlighted and
    // is not one of them, as in Word (user decision 2026-12-25, in the WinUI control too).
    private List<Paragraph> SelectedParagraphsInOrder()
    {
        var result = new List<Paragraph>();
        if (Document == null) return result;
        if (HoldsObject) { if (HeldObjectHost is { } host) result.Add(host); return result; }
        // An active cell block IS the selection — the rectangle the user sees filled, not the linear
        // document-order run between its two corners (which misses the part of the first/last cell
        // outside the drag offsets and sweeps in cells outside the rectangle).
        if (SelectedCellsBlock() is { } cells) return CellBlockParagraphs(cells);
        // The paragraphs the range covers, as character formatting takes them (PositionOrder). Walked from the start's
        // to the end's in document order, a selection that began after an inline table took its cells in.
        if (_selectionStart.CompareTo(_selectionEnd) != 0)
        {
            var range = new TextRange(_selectionStart, _selectionEnd);
            foreach (var c in range.Covered()) if (!range.OnlyEndsBefore(c.Paragraph)) result.Add(c.Paragraph);
        }
        if (result.Count == 0 && _caretPosition.Paragraph != null) result.Add(_caretPosition.Paragraph);
        return result;
    }

    // A picture or table held selected — or by the block caret, as a click on a table's border holds it — is what a command
    // is for. The caret stays where it was when one is clicked, so bold or centre changed text somewhere else, perhaps off
    // the screen (user decision 2026-12-25). One on a line of text stands for the paragraph it is in; one that is a block of
    // its own has no format a paragraph has.
    private bool HoldsObject => HasBlockSelection || _caretBlock != null;
    private Paragraph? HeldObjectHost => _selectedInline?.p ?? _selectedInlineTable?.host;

    // A command on text, or on a paragraph, with an object held that has none. The toolbar's boxes and buttons show the pick
    // before the editor hears of it: the status event puts them back.
    private bool NotForTheHeldObject(bool text = false)
    {
        if (!HoldsObject || (!text && HeldObjectHost != null)) return false;
        NotifyStatus();
        return true;
    }

    // The paragraph whose format is reported: the one a paragraph command would change where that is not the caret's.
    private Paragraph? ReportedParagraph()
    {
        if (HeldObjectHost is { } host) return host;
        if (_caretPosition.Paragraph is { } p && _caretPosition.Offset == 0 && !HoldsObject
            && !ReferenceEquals(_selectionStart.Paragraph, _selectionEnd.Paragraph) && SelectedCellsBlock() == null
            && new TextRange(_selectionStart, _selectionEnd).OnlyEndsBefore(p)) return SelectedParagraphsInOrder().LastOrDefault() ?? p;
        return _caretPosition.Paragraph;
    }

    // Splits a paragraph into one paragraph per hard line (\n), preserving inline formatting and the
    // paragraph's list/indent/alignment/background. Newlines are dropped (each becomes a paragraph break).
    private List<Paragraph> SplitByNewlines(Paragraph p)
    {
        var result = new List<Paragraph>();
        // Each split line is the same paragraph continued, so it carries the source's full format
        // (heading level, line spacing, marker style, quote bar, margins) — a hand-picked subset
        // here used to drop everything but list/indent/alignment/background.
        Paragraph NewPara()
        {
            var np = new Paragraph();
            np.CopyFormatFrom(p);
            return np;
        }
        // A blank line's item keeps the character format of the line break that made it: with a plain run its line was
        // shorter than the ones around it and typed at 10 pt.
        void Close(Paragraph done, Run? like)
        {
            if (done.Inlines.Count == 0)
            {
                var empty = like != null ? (Run)like.Clone() : new Run();
                empty.Text = "";
                empty.NavigateUri = null;
                empty.Parent = done;
                done.Inlines.Add(empty);
            }
            result.Add(done);
        }
        var cur = NewPara();
        Run? lastBroken = null;
        foreach (var inl in p.Inlines)
        {
            if (inl is Run run && run.Text != null && run.Text.Contains('\n'))
            {
                lastBroken = run;
                var parts = run.Text.Split('\n');
                for (int k = 0; k < parts.Length; k++)
                {
                    if (k > 0) { Close(cur, run); cur = NewPara(); }
                    if (parts[k].Length > 0)
                    {
                        var nr = (Run)run.Clone();
                        nr.Text = parts[k];
                        nr.Parent = cur;
                        cur.Inlines.Add(nr);
                    }
                }
            }
            else
            {
                // MOVE, don't clone. Only a run straddling a '\n' has to become new objects; everything
                // else appears exactly once in the output, and the source paragraph is spliced out of the
                // document on return. Cloning an InlineImage or InlineTable here replaced it with a copy
                // and left the original — with its cell paragraphs — detached, so a caret inside an
                // inline table's cell was orphaned by toggling a bullet on its host paragraph: it pointed
                // into a subtree no longer in the document, and typing went nowhere visible. (Safe to
                // re-parent in place: the enumeration doesn't modify p.Inlines, and the undo checkpoint
                // was taken before any of this.)
                inl.Parent = cur;
                cur.Inlines.Add(inl);
            }
        }
        Close(cur, lastBroken);
        return result;
    }

    /// <summary>Sets the heading level of every selected paragraph (1–6 = h1–h6, 0 = body); the caret
    /// paragraph alone when nothing is selected.
    /// Setting a level writes the heading's format onto its text, like applying a Word style: bold and the
    /// level's size on every run — on first application, on a level change, and on re-applying the same
    /// level (which restores the look after the text was changed). After that they are ordinary run
    /// attributes: bold can be turned off, any size set. Back to body (0) takes both off again; body to body
    /// touches no run.</summary>
    public void SetHeading(int level)
    {
        level = Math.Clamp(level, 0, 6);
        ApplyToSelectedParagraphs(p =>
        {
            HeadingStyle.Retype(p, p.HeadingLevel, level, DefaultFontSize);
            p.HeadingLevel = level;
        // Body to body touches nothing, and neither does the level a title already has while its runs still carry
        // that level's preset: no undo step that undoes nothing. (A run that left the preset makes it an edit —
        // re-applying the level is how the heading's look comes back.)
        }, p => p.HeadingLevel == level
            && (level == 0 || !p.Inlines.Any(i => i is Run r && TextRange.WouldChange(r, x => HeadingStyle.ApplyPreset(x, level)))));
    }

    /// <summary>Toggles blockquote styling (indented, with a quote bar) on every selected paragraph
    /// (the caret paragraph when nothing is selected). When the selection mixes quoted and unquoted paragraphs, all of
    /// them are quoted; it clears only when every paragraph is quoted already.</summary>
    public void ToggleQuote()
    {
        // A mixed selection is quoted whole; it is cleared only when every paragraph is quoted already — the WinUI
        // control's rule (1.4.0). The caret paragraph decided before, so a mixed selection ending in a quote was cleared.
        if (_caretPosition.Paragraph is not { } cp) return;
        var targets = SelectedParagraphsInOrder();
        bool on = targets.Count == 0 ? !cp.IsQuote : !targets.All(p => p.IsQuote);
        ApplyToSelectedParagraphs(p => p.IsQuote = on);
    }

    /// <summary>Toggles strikethrough on the current selection (or the caret run).</summary>
    public void ToggleStrikethrough() => ToggleDecoration(TextDecorationLocation.Strikethrough);
    /// <summary>Toggles underline on the current selection (or the caret run).</summary>
    public void ToggleUnderline() => ToggleDecoration(TextDecorationLocation.Underline,
        // A link is drawn underlined whatever its decorations say (DrawnDecorations), so clearing its flag changes nothing.
        forced: (r, _) => !string.IsNullOrEmpty(r.NavigateUri));

    private void ToggleDecoration(TextDecorationLocation loc, Func<Run, Paragraph, bool>? forced = null)
        => ToggleCharacterFormat(r => HasDeco(r, loc), (r, on) => r.TextDecorations = SetDecoration(r.TextDecorations, loc, on), forced);

    // Sets or clears a single decoration (underline/strikethrough) while preserving the other, so the
    // two can coexist on the same run instead of overwriting each other.
    private static TextDecorationCollection? SetDecoration(TextDecorationCollection? current, TextDecorationLocation loc, bool on)
    {
        var result = new TextDecorationCollection();
        if (current != null)
            foreach (var d in current)
                if (d.Location != loc) result.Add(d);
        if (on) result.Add(new TextDecoration { Location = loc });
        return result.Count > 0 ? result : null;
    }

    private void ApplyStyleToSelection(Action<Run> styleAction)
    {
        // Keyboard shortcuts are blocked in OnKeyDown, but the public commands (ToggleBold etc.)
        // must not mutate a ReadOnly document either.
        if (IsReadOnly || NotForTheHeldObject(text: true)) return;
        // A cell block styles every run of every selected cell, whole cells at a time — the linear
        // range would style only from the drag's offset in the first cell to its offset in the last.
        // A command that would change no run records nothing (TextRange.WouldChange): "no highlight" on text with
        // none, or Clear Formatting on plain text, left an undo step that undid nothing and a modified document.
        if (SelectedCellsBlock() is { } cells)
        {
            var cellParas = CellBlockParagraphs(cells);
            if (!cellParas.Any(p => p.Inlines.Any(inl => inl is Run r && TextRange.WouldChange(r, styleAction)))) return;
            if (Document != null) PushUndo();
            foreach (var p in cellParas)
            {
                foreach (var inl in p.Inlines) if (inl is Run r) TextRange.StyleRun(r, styleAction);
                TextRange.CoalesceRuns(p); // styling a whole paragraph can make its runs identical
            }
            InvalidateVisual();
            NotifyStatus(); // remeasure + the toolbar's state (see the end of this method)
            return;
        }
        if (_selectionStart != null && _selectionEnd != null && _selectionStart.CompareTo(_selectionEnd) != 0)
        {
            var range = new TextRange(_selectionStart, _selectionEnd);
            if (!range.WouldChange(styleAction)) return;
            if (Document != null) PushUndo();
            range.ApplyPropertyValue(styleAction);
        }
        else if (_caretPosition.Paragraph is { } p)
        {
            // No selection (Word behaviour): a caret inside a word styles that word; on a word
            // boundary / empty line the toggle becomes pending and applies to the next typed text.
            if (CaretWord(p) is (var ws, var we))
            {
                var word = new TextRange(new TextPointer(p, ws), new TextPointer(p, we));
                if (!word.WouldChange(styleAction)) return;
                if (Document != null) PushUndo();
                word.ApplyPropertyValue(styleAction);
            }
            else
            {
                // No document change yet — the undo checkpoint comes with the typing that applies it.
                (_pendingCaretStyles ??= new List<Action<Run>>()).Add(styleAction);
            }
        }
        // Font size / family change a run's line height, so the measure (block heights + ScrollViewer
        // extent + the viewport used by Draw-culling) must be re-run, not just the paint — otherwise the
        // selection highlight is drawn against the previous size's layout for one frame.
        InvalidateVisual();
        // StatusChanged too (NotifyStatus also remeasures): the toolbar follows it, and after a keyboard Ctrl+B/I/U its
        // buttons kept the old state until the caret next moved — a toolbar click re-synced only by itself.
        NotifyStatus();
    }

    /// <summary>Clears the character formatting of the selection (or, with no selection, of the caret's word) back to
    /// the paragraph's own look: body text to the host defaults, heading text to the heading's preset; links are
    /// removed too. The same command as the context menu's Clear Formatting. Does nothing in a read-only editor.</summary>
    public void ClearFormatting()
    {
        ApplyStyleToSelection(r =>
        {
            // Back to the paragraph's own look: body text to the host default, heading text to the heading's
            // preset (bold, its size) — the format the heading applied when it was set (HeadingStyle). Writing
            // DefaultFontSize in a heading shrank an H1 from 20 to 14 with a host default of 14.
            int level = r.Parent is Paragraph hp && HeadingStyle.IsHeading(hp.HeadingLevel) ? hp.HeadingLevel : 0;
            r.FontWeight = level > 0 ? FontWeight.Bold : FontWeight.Normal;
            r.FontStyle = FontStyle.Normal;
            r.FontSize = level > 0 ? HeadingStyle.Size(level) : DefaultFontSize;
            r.Foreground = null; // DefaultForeground, so a cleared run follows the host theme
            r.Background = null;
            r.FontFamily = null;
            r.TextDecorations = null;
            r.NavigateUri = null;
        });
    }

    // Applies (or clears, when url is null) a hyperlink. Uses the selection if there is one; otherwise the whole link
    // that was right-clicked, or that the caret is in.
    internal void SetHyperlink(string? url, Run? targetRun)
    {
        if (Document == null || IsReadOnly || (targetRun == null && NotForTheHeldObject(text: true))) return;
        if (_selectionStart.CompareTo(_selectionEnd) == 0 && SelectedCellsBlock() == null
            && ChangeLink(targetRun ?? CaretLinkRun(), url)) return;
        // The selection — or, with none and no link at the caret, the caret's word (at a word boundary: the text typed next), like every
        // other character format. Without a selection this used to do nothing but push an empty undo step, which
        // is why Insert Link was offered only with a selection (converged with the WinUI port, 2026-09-13).
        ApplyStyleToSelection(r => r.NavigateUri = url);
    }

    // The address of the link the caret is in — the character before it (the one the caret follows), else the
    // first. Null when the caret is not in a link. Same rule as the WinUI port's CurrentLinkUri.
    internal string? CaretLinkUri() => CaretLinkRun()?.NavigateUri;

    private Run? CaretLinkRun()
        => _caretPosition.Paragraph is { } p ? RunAtOffset(p, _caretPosition.Offset > 0 ? _caretPosition.Offset - 1 : 0) : null;

    // Gives the whole link `run` belongs to another address, or none — across the runs its formatting splits it into.
    // Only the caret's word, or the clicked run, changed, and the rest stayed linked to the old address. False when the
    // run is no link.
    private bool ChangeLink(Run? run, string? url)
    {
        if (run is not { NavigateUri: { Length: > 0 } uri, Parent: Paragraph p }) return false;
        int start = 0, end = 0;
        bool reached = false;
        foreach (var inl in p.Inlines)
        {
            int len = InlineLen(inl);
            if (len > 0 && !(inl is Run r && r.NavigateUri == uri))
            {
                if (reached) break;
                start = end + len;
            }
            if (ReferenceEquals(inl, run)) reached = true;
            end += len;
        }
        var link = new TextRange(new TextPointer(p, start), new TextPointer(p, end));
        if (!link.WouldChange(r => r.NavigateUri = url)) return true; // unchanged: no empty undo step
        PushUndo();
        link.ApplyPropertyValue(r => r.NavigateUri = url);
        InvalidateVisual();
        NotifyStatus();
        return true;
    }

    private async Task EditHyperlinkAsync(string? current, Run? targetRun)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        var doc = Document;
        string? url = await InputDialog.ShowAsync(owner, Loc("Hyperlink"), current ?? "https://", "https://...");
        Focus(); // back to the caret the dialog was opened from
        if (string.IsNullOrWhiteSpace(url)) return;
        if (!ReferenceEquals(Document, doc) || IsReadOnly) return; // changed while the dialog was open
        ApplyHyperlinkFromDialog(url, targetRun);
    }

    // The address meant by what is in the link dialog, which opens with "https://" typed: an address pasted after that has
    // two schemes, one pasted over it may have none ("www.…" was a link that opened nothing), and as it opened it is none.
    private static string DialogAddress(string typed)
    {
        const string prefix = "https://";
        typed = typed.Trim();
        if (typed.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) return prefix + typed;
        if (!typed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return typed;
        string rest = typed[prefix.Length..].TrimStart();
        return rest.Length == 0 || System.Text.RegularExpressions.Regex.IsMatch(rest, @"^([a-zA-Z][a-zA-Z0-9+.\-]*://|mailto:)") ? rest : typed;
    }

    // The link dialog's OK: the selection, the caret's word, or the clicked link gets the link. With none — a blank
    // spot — the address itself goes in as the link's text, as Word does: arming a link for "the next typed text"
    // showed nothing at all, so the inserted link looked lost (live check, 2026-09-14; the port does the same).
    internal void ApplyHyperlinkFromDialog(string url, Run? targetRun)
    {
        url = DialogAddress(url);
        if (url.Length == 0) return;
        // OK on the unchanged address with nothing selected is not an edit: it re-applied the same link to the caret's
        // word — an undo step that undid nothing, and a modified document.
        if (_selectionStart.CompareTo(_selectionEnd) == 0 && url == (targetRun?.NavigateUri ?? CaretLinkUri())) return;
        bool blank = targetRun == null && _selectionStart.CompareTo(_selectionEnd) == 0
            && _caretPosition.Paragraph is { } p && CaretWord(p) == null && string.IsNullOrEmpty(CaretLinkUri());
        // TypeText is the typing primitive and pushes no checkpoint of its own (the key path coalesces them), so
        // the inserted link is one undo step only with this one.
        if (blank && Document != null) PushUndo();
        SetHyperlink(url, targetRun); // blank: arms the link for the text typed next
        if (blank) TypeText(url);     // …which is the address
    }
}

using System;
using System.Collections.Generic;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

// Find / replace (the Ctrl+F bar): linear search over the paragraph order with wrap-around,
// anchored at the selection. Part of RichEditor (split out of the main file for readability).
public partial class RichEditor
{
    // ---- highlight-all ------------------------------------------------------
    // While non-null, the render walk tints EVERY occurrence of this query (browser/VS Code find UX).
    // Set live by a find UI as the user types, and by FindNext/FindPrev; cleared when the bar closes.
    internal string? FindHighlightQuery { get; private set; }
    internal bool FindHighlightMatchCase { get; private set; }

    /// <summary>Sets (or clears, with null/empty) the query whose matches are highlighted while a find UI
    /// is open. Every match except the current selection is tinted — the current one is already painted as
    /// the selection, and tinting it too blends the two colours into a muddy fill. Independent of the
    /// caret selection; purely visual.</summary>
    public void SetFindHighlight(string? query, bool matchCase)
    {
        string? q = string.IsNullOrEmpty(query) ? null : query;
        if (q == FindHighlightQuery && matchCase == FindHighlightMatchCase) return;
        FindHighlightQuery = q;
        FindHighlightMatchCase = matchCase;
        InvalidateVisual();
    }

    /// <summary>Clears the highlight-all overlay (call when the find UI closes).</summary>
    public void ClearFindHighlight() => SetFindHighlight(null, false);

    // Text as Find compares it: the space a line does not end at (U+00A0, Word's Ctrl+Shift+Space) is a space. It looks like
    // one, and a word typed with a plain space was not found. The same length, so a place in it is a place in the text.
    private static string Searched(string text) => text.Replace('\u00A0', ' ');

    // IndexOf that does not match inside a character. The comparison is by UTF-16 unit, so a query that begins or
    // ends with half of a surrogate pair "matched" in every character that has that half, and replacing the match
    // tore the character in two. A match that starts between the halves of a pair, or ends between them, is
    // skipped; a half that stands alone in the text is still found.
    internal static int IndexOfWhole(string text, string query, int from, StringComparison cmp)
    {
        while (from <= text.Length)
        {
            int idx = text.IndexOf(query, from, cmp);
            if (idx < 0 || query.Length == 0) return idx;
            int end = idx + query.Length;
            bool splits = (idx > 0 && char.IsLowSurrogate(text[idx]) && char.IsHighSurrogate(text[idx - 1]))
                       || (end < text.Length && char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end]));
            if (!splits) return idx;
            from = idx + 1;
        }
        return -1;
    }

    /// <summary>Position of the current selection among all matches of the highlight query:
    /// (current 1-based index or 0 when the selection isn't on a match, total match count).
    /// For a find bar's "n/m" counter.</summary>
    public (int current, int total) GetFindMatchPosition()
    {
        if (FindHighlightQuery is not { } query || Document == null) return (0, 0);
        string q = Searched(query);
        var cmp = FindHighlightMatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        TextPointer s = _selectionStart, e = _selectionEnd;
        if (s.CompareTo(e) > 0) (s, e) = (e, s);
        bool selIsMatch = s.Paragraph != null && ReferenceEquals(s.Paragraph, e.Paragraph)
            && e.Offset - s.Offset == q.Length;
        int total = 0, current = 0;
        foreach (var p in GetAllParagraphsInOrder())
        {
            string text = Searched(BuildPlain(p));
            int from = 0;
            while (from <= text.Length)
            {
                int idx = IndexOfWhole(text, q, from, cmp);
                if (idx < 0) break;
                total++;
                if (selIsMatch && ReferenceEquals(p, s.Paragraph) && idx == s.Offset) current = total;
                from = idx + q.Length; // as Next and Replace All go: "aa" is in "aaaa" twice
            }
        }
        return (current, total);
    }

    // ---- the find UI's entry points (from the WinUI port, 2026-09-19) -----------------------------------------
    // The library had the search engine but no way in: no Ctrl+F, no F3, no bar. The editor raises FindRequested
    // for Ctrl+F / Ctrl+H (and a host's own button); RichEditorView answers it with its built-in bar, and a host
    // with its own find UI subscribes instead (setting RichEditorView.ShowBuiltInFindBar to false).

    /// <summary>Raised when the user asks for the find UI: Ctrl+F (argument <see langword="false"/>) or Ctrl+H
    /// (<see langword="true"/> — with the replace row). <see cref="RichEditorView"/> opens its built-in bar.</summary>
    public event EventHandler<bool>? FindRequested
    {
        add { _findRequested += value; FindUiChanged?.Invoke(this, EventArgs.Empty); }
        remove { _findRequested -= value; FindUiChanged?.Invoke(this, EventArgs.Empty); }
    }
    private EventHandler<bool>? _findRequested;

    internal void RaiseFindRequested(bool withReplace) => _findRequested?.Invoke(this, withReplace);

    // Whether anything answers FindRequested (a RichEditorView's bar, or a host's own find UI). The toolbar shows
    // its Find button only then — without one it would open nothing (the WinUI port shipped exactly that button for
    // a while, found in a live check, 2026-09-19). Like Print.
    internal bool HasFindUi => _findRequested != null;

    // Raised when a FindRequested handler is added or removed, so a toolbar shows or hides its Find button at once.
    internal event EventHandler? FindUiChanged;

    /// <summary>The query of the last <see cref="FindNext"/> / <see cref="FindPrev"/>, which F3 repeats and a find
    /// bar opens pre-filled with. Null before the first search.</summary>
    public string? LastFindQuery { get; private set; }

    /// <summary>Whether the last search matched case.</summary>
    public bool LastFindMatchCase { get; private set; }

    /// <summary>Repeats the last search (F3; backwards for Shift+F3). False when there was none or it found nothing.</summary>
    public bool FindAgain(bool backwards)
    {
        if (string.IsNullOrEmpty(LastFindQuery)) return false;
        bool tinted = FindHighlightQuery != null;
        bool found = backwards ? FindPrev(LastFindQuery!, LastFindMatchCase) : FindNext(LastFindQuery!, LastFindMatchCase);
        if (!tinted) ClearFindHighlight(); // the tint belongs to an open find bar: F3 without one left it for good
        return found;
    }

    // The selection's end (or start) in the text, whichever way it was made: from a match selected right to left, Next
    // found the same one again.
    private TextPointer SelectionEdge(bool end)
        => _selectionStart.Paragraph != null && _selectionEnd.Paragraph != null && (_selectionStart.CompareTo(_selectionEnd) > 0) == end
            ? _selectionStart : _selectionEnd;

    /// <summary>Selects the next occurrence of <paramref name="query"/> after the caret, wrapping around.
    /// Returns <see langword="true"/> if a match was found.</summary>
    public bool FindNext(string query, bool matchCase)
    {
        if (!AllowFindReplace || Document == null || string.IsNullOrEmpty(query)) return false;
        LastFindQuery = query; LastFindMatchCase = matchCase;
        SetFindHighlight(query, matchCase);
        var paras = GetAllParagraphsInOrder();
        var from = SelectionEdge(end: true);
        int pi = from.Paragraph != null ? paras.IndexOf(from.Paragraph) : -1;
        return FindCore(query, matchCase, backwards: false, wrap: true, fromPi: pi, fromOff: from.Offset);
    }

    /// <summary>Selects the previous occurrence of <paramref name="query"/> before the caret, wrapping around.
    /// Returns <see langword="true"/> if a match was found.</summary>
    public bool FindPrev(string query, bool matchCase)
    {
        if (!AllowFindReplace || Document == null || string.IsNullOrEmpty(query)) return false;
        LastFindQuery = query; LastFindMatchCase = matchCase;
        SetFindHighlight(query, matchCase);
        var paras = GetAllParagraphsInOrder();
        var from = SelectionEdge(end: false);
        int pi = from.Paragraph != null ? paras.IndexOf(from.Paragraph) : -1;
        return FindCore(query, matchCase, backwards: true, wrap: true, fromPi: pi, fromOff: from.Offset);
    }

    /// <summary>Replaces the current selection if it matches <paramref name="query"/>, then advances
    /// to the next match. Returns <see langword="true"/> if a further match exists; <see langword="false"/>, doing
    /// nothing, when read-only (like <see cref="ReplaceAll"/> — finding is <see cref="FindNext"/>'s job).</summary>
    public bool ReplaceNext(string query, string replacement, bool matchCase)
    {
        // Read-only does nothing, as in the WinUI control (this used to run the find half, move the selection and return
        // true). The bar checks this too, but a host's own find UI calls in directly. 2026-11-09.
        if (!AllowFindReplace || IsReadOnly || Document == null || string.IsNullOrEmpty(query)) return false;
        var cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        // A match as Find makes one: in the paragraph's own text, where a picture is a character. The range's text leaves
        // pictures out, so "foo[picture]bar" passed for "foobar" and the picture went with it.
        var (ms, me) = _selectionStart.CompareTo(_selectionEnd) <= 0 ? (_selectionStart, _selectionEnd) : (_selectionEnd, _selectionStart);
        bool selMatches = ms.Paragraph is { } mp && ReferenceEquals(mp, me.Paragraph)
            && me.Offset - ms.Offset == query.Length && string.Compare(Searched(BuildPlain(mp)), ms.Offset, Searched(query), 0, query.Length, cmp) == 0;
        string normalized = NormalizeLineBreaks(replacement ?? string.Empty);
        if (selMatches && AlreadyReads(BuildPlain(ms.Paragraph!), ms.Offset, query, normalized))
            (_selectionStart, _selectionEnd) = (ms, me); // no edit; on from its end, whichever way it was selected
        else if (selMatches)
        {
            PushUndo();
            ReplaceLocalText(ms.Paragraph!, ms.Offset, query.Length, normalized);
            _caretPosition = new TextPointer(ms.Paragraph, ms.Offset + normalized.Length);
            CollapseSelectionToCaret();
            MarkTextChanged();
            // The next match's SelectMatch remeasures; with none left (the only match was just replaced) nothing did.
            ResetCaretBlink();
        }
        return FindNext(query, matchCase);
    }

    /// <summary>Replaces every occurrence of <paramref name="query"/> in the document.
    /// Returns the number of occurrences; one that already reads as the replacement is counted and left as it is.</summary>
    public int ReplaceAll(string query, string replacement, bool matchCase)
    {
        if (!AllowFindReplace || Document == null || IsReadOnly || string.IsNullOrEmpty(query)) return 0;
        var paras = GetAllParagraphsInOrder();
        var cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        string normalized = NormalizeLineBreaks(replacement ?? string.Empty);
        // Nothing to replace, or every occurrence already reads as the replacement: no undo step and no "modified" flag
        // (both came from the checkpoint below). They are counted all the same, as Word does.
        int found = 0;
        query = Searched(query);
        if (!paras.Exists(p =>
            {
                string plain = BuildPlain(p), text = Searched(plain);
                for (int i = IndexOfWhole(text, query, 0, cmp); i >= 0; i = IndexOfWhole(text, query, i + query.Length, cmp), found++)
                    if (!AlreadyReads(plain, i, query, normalized)) return true;
                return false;
            })) return found;

        PushUndo();
        _caretBlock = null; _selectedBlock = null; _selectedInline = null; _selectedInlineTable = null; _cellBlockMark = null;
        int count = 0;
        Paragraph? lastPara = null;
        int lastOff = 0;
        foreach (var p in paras)
        {
            if (TextRange.TopLevelBlockOf(Document, p) == null) continue; // detached by an earlier replacement (e.g. removing U+FFFC InlineTable)
            string plain = BuildPlain(p), text = Searched(plain);
            int searchFrom = 0;
            int delta = 0;
            while (count < 1_000_000 && searchFrom <= plain.Length)
            {
                int idx = IndexOfWhole(text, query, searchFrom, cmp);
                if (idx < 0) break;
                int curPos = idx + delta;
                if (!AlreadyReads(plain, idx, query, normalized))
                {
                    ReplaceLocalText(p, curPos, query.Length, normalized);
                }
                delta += normalized.Length - query.Length;
                lastPara = p;
                lastOff = curPos + normalized.Length;
                searchFrom = idx + query.Length;
                count++;
            }
        }
        if (lastPara != null)
        {
            UpdateParents(Document);
            MarkTextChanged();
            _caretPosition = new TextPointer(lastPara, lastOff);
            CollapseSelectionToCaret();
        }
        ResetCaretBlink();
        return count;
    }

    // Whether the occurrence of `query` at `idx` already is the replacement. Replacing it would only delete its letters and
    // type them again, in the format of the text before them.
    private static bool AlreadyReads(string text, int idx, string query, string replacement)
        => replacement.Length == query.Length && string.CompareOrdinal(text, idx, replacement, 0, replacement.Length) == 0;

    private bool FindCore(string query, bool matchCase, bool backwards, bool wrap, int fromPi, int fromOff)
    {
        var paras = GetAllParagraphsInOrder();
        if (paras.Count == 0) return false;
        query = Searched(query);
        var cmp = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        // The last match start in `text` that is < limit (limit = text.Length means "any"). Scans
        // forward keeping the highest qualifying index — cheap, and avoids LastIndexOf's start-index
        // pitfalls. Returns -1 when none.
        int LastMatchBefore(string text, int limit)
        {
            int best = -1, from = 0;
            while (from <= text.Length)
            {
                int idx = IndexOfWhole(text, query, from, cmp);
                if (idx < 0 || idx >= limit) break;
                best = idx;
                from = idx + query.Length; // the matches Next finds and the counter counts
            }
            return best;
        }

        if (!backwards)
        {
            // First match at-or-after (fromPi, fromOff), scanning forward; stops at the first hit.
            for (int pi = Math.Max(0, fromPi); pi < paras.Count; pi++)
            {
                string text = Searched(BuildPlain(paras[pi]));
                int start = pi == fromPi ? Math.Max(0, fromOff) : 0;
                if (start > text.Length) continue;
                int idx = IndexOfWhole(text, query, start, cmp);
                if (idx >= 0) { SelectMatch(paras[pi], idx, query.Length); return true; }
            }
            if (wrap) // first match overall
                for (int pi = 0; pi < paras.Count; pi++)
                {
                    int idx = IndexOfWhole(Searched(BuildPlain(paras[pi])), query, 0, cmp);
                    if (idx >= 0) { SelectMatch(paras[pi], idx, query.Length); return true; }
                }
        }
        else
        {
            // Last match strictly before (fromPi, fromOff), scanning backward; stops at the first hit.
            for (int pi = Math.Min(fromPi, paras.Count - 1); pi >= 0; pi--)
            {
                string text = Searched(BuildPlain(paras[pi]));
                int idx = LastMatchBefore(text, pi == fromPi ? Math.Min(fromOff, text.Length + 1) : text.Length + 1);
                if (idx >= 0) { SelectMatch(paras[pi], idx, query.Length); return true; }
            }
            if (wrap) // last match overall
                for (int pi = paras.Count - 1; pi >= 0; pi--)
                {
                    int idx = LastMatchBefore(Searched(BuildPlain(paras[pi])), int.MaxValue);
                    if (idx >= 0) { SelectMatch(paras[pi], idx, query.Length); return true; }
                }
        }
        return false;
    }

    private void SelectMatch(Paragraph p, int start, int length)
    {
        _caretBlock = null; _selectedBlock = null; _selectedInline = null; _selectedInlineTable = null; _cellBlockMark = null;
        _selectionStart = new TextPointer(p, start);
        _selectionEnd = new TextPointer(p, start + length);
        _caretPosition = new TextPointer(p, start + length);
        ResetCaretBlink();
        InvalidateVisual();
    }

    // Puts `replacement` in the place of `length` characters of `p` — in the run the first of them is in, so it takes that
    // one's format and link, as in Word. Deleted first and typed again, it took the format of the text BEFORE it: a bold
    // word came back plain and a word in a link left it (round 37).
    private void ReplaceLocalText(Paragraph p, int index, int length, string replacement)
    {
        int pos = 0;
        foreach (var inl in p.Inlines)
        {
            int len = InlineLen(inl);
            if (index < pos + len)
            {
                if (inl is not Run run) break; // the match starts with an object (U+FFFC): there is no format to take
                run.Text = run.Text!.Insert(index - pos, replacement);
                DeleteLocalText(p, index + replacement.Length, length);
                return;
            }
            pos += len;
        }
        DeleteLocalText(p, index, length);
        if (replacement.Length > 0) TryInsertTextCore(p, replacement, index);
    }
}

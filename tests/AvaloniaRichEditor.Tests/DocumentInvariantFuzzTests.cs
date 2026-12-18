using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Randomized edit sequences checked against the engine's structural invariants after every step.
// The per-feature suites each drive one command from a clean state; this drives long mixed sequences,
// which is where an invariant that only two commands together can break shows up. Seeded, so a failure
// reproduces exactly.
public class DocumentInvariantFuzzTests
{
    private static TextPointer Caret(RichEditor ed)
        => ed._caretPosition;

    private static void Press(RichEditor ed, Key key, KeyModifiers mods = KeyModifiers.None)
        => ed.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods });

    private static void Type(RichEditor ed, string s)
        => ed.RaiseEvent(new TextInputEventArgs { RoutedEvent = InputElement.TextInputEvent, Text = s });

    // ---- invariants ---------------------------------------------------------

    // Core rule #5: the document starts and ends with a paragraph, and no two non-paragraph blocks are
    // adjacent — that is what lets the caret reach a position before and after every image/table.
    private static void AssertBlockListNormalized(IList<Block> blocks, string where)
    {
        Assert.True(blocks.Count > 0, $"{where}: block list is empty");
        Assert.True(blocks[0] is Paragraph, $"{where}: first block is {blocks[0].GetType().Name}, not a Paragraph");
        Assert.True(blocks[^1] is Paragraph, $"{where}: last block is {blocks[^1].GetType().Name}, not a Paragraph");
        for (int i = 0; i < blocks.Count - 1; i++)
            Assert.False(blocks[i] is not Paragraph && blocks[i + 1] is not Paragraph,
                $"{where}: two non-paragraph blocks are adjacent at {i}");
    }

    // Every cell holds at least one paragraph (TableCell's documented invariant), at any depth, and
    // every block's Parent points at the container that actually holds it.
    private static void AssertStructure(IList<Block> blocks, object parent, string where)
    {
        AssertBlockListNormalized(blocks, where);
        foreach (var b in blocks)
        {
            Assert.True(ReferenceEquals(b.Parent, parent),
                $"{where}: {b.GetType().Name}.Parent is not the list that holds it");
            switch (b)
            {
                case Paragraph p:
                    foreach (var inl in p.Inlines)
                    {
                        Assert.True(ReferenceEquals(inl.Parent, p), $"{where}: inline Parent is wrong");
                        if (inl is InlineTable it)
                            AssertTable(it.Table, it, $"{where} > inline table");
                    }
                    break;
                case TableBlock tb:
                    AssertTable(tb, tb.Parent!, where, expectParent: b.Parent);
                    break;
            }
        }
    }

    private static void AssertTable(TableBlock tb, object owner, string where, object? expectParent = null)
    {
        Assert.True(tb.Rows > 0 && tb.Columns > 0, $"{where}: degenerate table {tb.Rows}x{tb.Columns}");
        Assert.Equal(tb.Rows, tb.Cells.Count);
        foreach (var row in tb.Cells)
            Assert.Equal(tb.Columns, row.Count); // the grid stays rectangular

        // The merge grid, from BOTH directions. Walking only LogicalCells() checks the anchors and says
        // nothing about the covered slots, which is exactly where a merge grid goes wrong: a cell left
        // flagged covered after its anchor was shrunk or overwritten is an ORPHAN — LogicalCells() skips
        // it, so its content is unreachable to rendering, selection, every table command and every
        // formatter, and enough of them leave a table with no logical cells at all.
        Assert.NotEmpty(tb.LogicalCells());
        for (int r = 0; r < tb.Rows; r++)
            for (int c = 0; c < tb.Columns; c++)
            {
                var (cs, rs) = tb.SpanOf(r, c);
                if (tb.IsCovered(r, c))
                {
                    Assert.True(cs == 0 && rs == 0, $"{where}: covered slot ({r},{c}) reports span ({cs},{rs})");
                    var (ar, ac) = tb.AnchorOf(r, c);
                    Assert.True(ar >= 0 && ac >= 0 && ar < tb.Rows && ac < tb.Columns,
                        $"{where}: covered slot ({r},{c}) has off-grid anchor ({ar},{ac})");
                    Assert.False(ar == r && ac == c, $"{where}: covered slot ({r},{c}) is its own anchor");
                    Assert.False(tb.IsCovered(ar, ac),
                        $"{where}: covered slot ({r},{c}) resolves to ({ar},{ac}), which is itself covered");
                    var (acs, ars) = tb.SpanOf(ar, ac);
                    Assert.True(r >= ar && r < ar + ars && c >= ac && c < ac + acs,
                        $"{where}: covered slot ({r},{c}) claims anchor ({ar},{ac}), whose span ({acs},{ars}) does not reach it");
                    continue;
                }
                Assert.True(cs >= 1 && rs >= 1, $"{where}: anchor ({r},{c}) reports span ({cs},{rs})");
                Assert.True(c + cs <= tb.Columns && r + rs <= tb.Rows,
                    $"{where}: span at ({r},{c}) = ({cs},{rs}) runs past the grid");
            }

        foreach (var (r, c, cell) in tb.LogicalCells())
        {
            Assert.True(ReferenceEquals(cell.Parent, tb), $"{where}: cell({r},{c}).Parent is not its table");
            Assert.NotEmpty(cell.Blocks);
            Assert.Contains(cell.Blocks, x => x is Paragraph); // TableCell's "never paragraph-less" rule
            AssertStructure(cell.Blocks, cell, $"{where} > cell({r},{c})");
        }
    }

    // The caret must always name a paragraph the document can actually reach, at an offset inside it.
    private static void AssertCaretReachable(RichEditor ed, string where)
    {
        var caret = Caret(ed);
        if (caret.Paragraph == null) return; // nothing placed yet is legitimate
        var all = new HashSet<Paragraph>(AllParagraphs(ed.Document!.Blocks));
        if (!all.Contains(caret.Paragraph))
        {
            var p = caret.Paragraph;
            string txt = string.Concat(p.Inlines.OfType<Run>().Select(r => r.Text));
            string parent = p.Parent?.GetType().Name ?? "<null>";
            bool topLevel = ed.Document.Blocks.Contains(p);
            Assert.Fail($"{where}: the caret points at a paragraph not in the document " +
                        $"[text='{txt}', Parent={parent}, inDocumentBlocks={topLevel}, " +
                        $"list={p.ListType}, docBlocks={ed.Document.Blocks.Count}]");
        }
        int len = 0;
        foreach (var inl in caret.Paragraph.Inlines) len += inl is Run r ? (r.Text?.Length ?? 0) : 1;
        Assert.InRange(caret.Offset, 0, len);
    }

    private static IEnumerable<Paragraph> AllParagraphs(IEnumerable<Block> blocks)
    {
        foreach (var b in blocks)
        {
            if (b is Paragraph p)
            {
                yield return p;
                foreach (var inl in p.Inlines)
                    if (inl is InlineTable it)
                        foreach (var (_, _, cell) in it.Table.LogicalCells())
                            foreach (var q in AllParagraphs(cell.Blocks)) yield return q;
            }
            else if (b is TableBlock tb)
                foreach (var (_, _, cell) in tb.LogicalCells())
                    foreach (var q in AllParagraphs(cell.Blocks)) yield return q;
        }
    }

    internal static void AssertAllInvariants(RichEditor ed, string where)
    {
        Assert.NotNull(ed.Document);
        AssertStructure(ed.Document!.Blocks, ed.Document, where);
        AssertCaretReachable(ed, where);
    }

    // ---- the sequence -------------------------------------------------------

    // The defect the fuzz found, reduced: turning a list on splits the paragraph's hard lines into new
    // paragraphs and splices them into the document. Non-Run inlines were CLONED into those, so the
    // original inline table (and its cell paragraphs) went out with the discarded source paragraph — a
    // caret inside one of its cells was left pointing into a detached subtree, where typing goes nowhere
    // visible. The inline object must be the same instance on the other side of the toggle.
    [AvaloniaFact]
    public void TogglingAListOnAHostParagraph_KeepsTheSameInlineTableInstance()
    {
        var ed = new RichEditor { Document = new FlowDocument(), PageSize = RichEditorPageSize.Continuous };
        ed.FocusDocumentEnd();
        Type(ed, "before");
        ed.InsertInlineTable(1, 2);

        var host = ed.Document!.Blocks.OfType<Paragraph>().Single(p => p.Inlines.OfType<InlineTable>().Any());
        var original = host.Inlines.OfType<InlineTable>().Single();
        var cellPara = original.Table.Cells[0][0].Para;

        ed.ToggleBullet();

        var after = ed.Document.Blocks.OfType<Paragraph>()
            .SelectMany(p => p.Inlines.OfType<InlineTable>()).Single();
        Assert.Same(original, after);
        Assert.Contains(cellPara, AllParagraphs(ed.Document.Blocks));
    }

    // Seeds 473/484/578/1193/1438/1735, reduced (2026-12-05): a dropped inline table is left selected, and turning a
    // list on swaps its host paragraph for a split copy. The selection still named the discarded host — which still
    // listed the table — so the next insert put the caret "just after the selected table" in a paragraph the document
    // no longer holds, and the new table went there: typed and inserted content vanished.
    [AvaloniaFact]
    public void TogglingAListUnderADroppedInlineTable_KeepsTheNextInsertInTheDocument()
    {
        var ed = new RichEditor { Document = new FlowDocument(), PageSize = RichEditorPageSize.Continuous };
        ed.FocusDocumentEnd();
        Type(ed, "ab");
        ed.InsertInlineTable(1, 2);
        var host = ed.Document!.Blocks.OfType<Paragraph>().Single(p => p.Inlines.OfType<InlineTable>().Any());
        var it = host.Inlines.OfType<InlineTable>().Single();
        Assert.True(ed.DropObject(it, new TextPointer(host, 0), false));

        ed.ToggleBullet();
        ed.InsertInlineTable(1, 1);

        AssertCaretReachable(ed, "after the insert");
        Assert.Equal(2, ed.Document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<InlineTable>()).Count());
    }

    [AvaloniaFact]
    public void TogglingAListUnderASelectedInlineImage_KeepsTheNextInsertInTheDocument()
    {
        var ed = new RichEditor { Document = new FlowDocument(), PageSize = RichEditorPageSize.Continuous };
        ed.FocusDocumentEnd();
        Type(ed, "ab");
        var host = ed.Document!.Blocks.OfType<Paragraph>().First();
        var img = new InlineImage { Width = 16, Height = 16, Parent = host };
        host.Inlines.Add(img);
        Assert.True(ed.DropObject(img, new TextPointer(host, 0), false));

        ed.ToggleBullet();
        ed.InsertInlineTable(1, 1);

        AssertCaretReachable(ed, "after the insert");
        Assert.Single(ed.Document.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<InlineTable>()));
    }

    // Same for an inline image: the selection chrome and resize handles track the instance.
    [AvaloniaFact]
    public void TogglingAListOnAHostParagraph_KeepsTheSameInlineImageInstance()
    {
        var ed = new RichEditor { Document = new FlowDocument(), PageSize = RichEditorPageSize.Continuous };
        ed.FocusDocumentEnd();
        Type(ed, "x");
        var doc = ed.Document!;
        var host = doc.Blocks.OfType<Paragraph>().First();
        var img = new InlineImage { Width = 16, Height = 16 };
        host.Inlines.Add(img);

        ed.ToggleBullet();

        var after = doc.Blocks.OfType<Paragraph>().SelectMany(p => p.Inlines.OfType<InlineImage>()).Single();
        Assert.Same(img, after);
    }

    public static TheoryData<int> Seeds
    {
        // Twenty in CI. The merge axis was added in round 14 and eight of these twenty caught the defect
        // it found, so this width defends the regression; 5000 were run once by hand at that time and were
        // green, which is what says the axis has no second defect rather than that CI is cheap.
        get { var d = new TheoryData<int>(); for (int i = 1; i <= 20; i++) d.Add(i); return d; }
    }

    [AvaloniaTheory]
    [MemberData(nameof(Seeds))]
    public void RandomEditSequence_KeepsEveryStructuralInvariant(int seed)
    {
        var rng = new Random(seed);
        var ed = new RichEditor { Document = new FlowDocument(), PageSize = RichEditorPageSize.Continuous };
        ed.FocusDocumentEnd();

        const int Steps = 300;
        var log = new List<string>();
        for (int i = 0; i < Steps; i++)
        {
            string op = Step(ed, rng);
            log.Add(op);
            // Measure between steps: layout is where a broken grid actually throws.
            ed.Measure(new Avalonia.Size(700, double.PositiveInfinity));
            AssertAllInvariants(ed, $"seed {seed}, step {i} ({op}); history: {string.Join(" -> ", log.TakeLast(8))}");
            // The layout and height caches are invisible: an editor that lived through the edits measures
            // what one given the same document fresh measures. This oracle found a signature that two
            // changes in one edit cancelled, and list commands that never invalidated the measure (2026-09-28).
            var fresh = new RichEditor { Document = ed.Document!.Clone(), PageSize = RichEditorPageSize.Continuous };
            fresh.Measure(new Avalonia.Size(700, double.PositiveInfinity));
            Assert.True(Math.Abs(fresh.DesiredSize.Height - ed.DesiredSize.Height) < 0.01,
                $"seed {seed}, step {i} ({op}): edited editor measures {ed.DesiredSize.Height}, a fresh one {fresh.DesiredSize.Height}; " +
                $"history: {string.Join(" -> ", log.TakeLast(8))}");
        }
    }

    // Undo symmetry over the same sequences (2026-12-18 audit): whatever a step did, when it recorded one undo step,
    // Undo gives back the document exactly as it was before the step and Redo the document as the step left it — and
    // no step records more than one. Its own theory: the Undo/Redo after each step collapses the selection, so run
    // inside the sequence above it would change what those seeds reach. 1,500 seeds were run once by hand, green.
    [AvaloniaTheory]
    [MemberData(nameof(Seeds))]
    public void RandomEditSequence_EveryStepUndoesAndRedoesExactly(int seed)
    {
        static string Json(RichEditor e) => AvaloniaRichEditor.Formatters.DocumentSerializer.Serialize(e.Document!);
        var rng = new Random(seed);
        var ed = new RichEditor { Document = new FlowDocument(), PageSize = RichEditorPageSize.Continuous };
        ed.FocusDocumentEnd();

        var log = new List<string>();
        int checkedSteps = 0;
        for (int i = 0; i < 300; i++)
        {
            string before = Json(ed);
            int n0 = ed._undoManager.UndoCount;
            string op = Step(ed, rng);
            log.Add(op);
            ed.Measure(new Avalonia.Size(700, double.PositiveInfinity));
            if (op is "undo" or "redo" || n0 >= 50) continue; // at the history's cap the count no longer tells
            int recorded = ed._undoManager.UndoCount - n0;
            string where = $"seed {seed}, step {i} ({op}); history: {string.Join(" -> ", log.TakeLast(8))}";
            Assert.True(recorded <= 1, $"{where}: one step recorded {recorded} undo steps");
            string after = Json(ed);
            if (recorded != 1 || after == before) continue;

            ed.Undo();
            Assert.True(Json(ed) == before, $"{where}: Undo did not give back the document from before the step");
            ed.Redo();
            Assert.True(Json(ed) == after, $"{where}: Redo did not give back the document the step left");
            AssertAllInvariants(ed, where);
            checkedSteps++;
        }
        Assert.True(checkedSteps > 50, $"seed {seed}: only {checkedSteps} steps were checked");
    }

    // A 1x1 PNG, so image insertion exercises the real decode/measure path.
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    // Invokes one of the private table-structure operations against the caret's own table, the way the
    // context menu does. No-op when the caret is not in a table.
    private static string TableOp(RichEditor ed, string method, bool below)
    {
        var caret = Caret(ed);
        if (caret.Paragraph == null) return $"{method}(no caret)";
        var loc = RichEditor.FindCell(caret.Paragraph);
        if (loc == null) return $"{method}(not in a table)";

        var (tb, r, c) = loc.Value;
        int idx = method.Contains("Row") ? r : c;
        if (below && method.StartsWith("TableInsert")) idx++;

        Func<TableBlock, int, bool> op = method switch
        {
            "TableInsertRow" => ed.TableInsertRow,
            "TableInsertColumn" => ed.TableInsertColumn,
            "TableDeleteRow" => ed.TableDeleteRow,
            _ => ed.TableDeleteColumn,
        };
        op(tb, idx);
        return method;
    }

    // Merging was the one table operation the generator never produced, even though the invariants above
    // check the merge grid from BOTH directions specifically because round 8's orphan-cell defect lives
    // there — twenty-five lines of assertion that no generated document could ever reach. Mirrors the
    // context menu exactly, IsCleanRect gate included, so anything this finds is reachable by a user.
    private static string MergeOp(RichEditor ed, Random rng, bool unmerge)
    {
        var caret = Caret(ed);
        if (caret.Paragraph == null) return "merge(no caret)";
        var loc = RichEditor.FindCell(caret.Paragraph);
        if (loc == null) return "merge(not in a table)";

        var (tb, r, c) = loc.Value;

        if (unmerge)
        {
            var (cs, rs) = tb.SpanOf(r, c);
            if (cs <= 1 && rs <= 1) return "unmerge(not merged)";
            PushUndo(ed);
            tb.UnmergeCell(r, c);
            FinishMerge(ed, tb, r, c);
            return "unmerge";
        }

        int r1 = rng.Next(r, tb.Rows);
        int c1 = rng.Next(c, tb.Columns);
        if (r1 == r && c1 == c) return "merge(single cell)";
        if (!RichEditor.IsCleanRect(tb, r, c, r1, c1)) return "merge(not a clean rect)";
        PushUndo(ed);
        tb.MergeCells(r, c, r1, c1);
        FinishMerge(ed, tb, r, c);
        return "merge";
    }

    // The rest of what the menu item does after touching the grid. PushUndo is part of it, so a merge
    // lands on the undo stack and the fuzz's undo/redo steps can walk back across one.
    private static void PushUndo(RichEditor ed)
        => ed.PushUndo();

    private static void FinishMerge(RichEditor ed, TableBlock tb, int r, int c)
    {
        ed.UpdateParents(ed.Document!);
        ed.FocusCell(tb.Cells[r][c].Para);
    }

    // Round 14, second axis. Character formatting was absent from the generator entirely: every run-level
    // command splits and re-joins runs inside a paragraph, which is the layer the offset model sits on,
    // and none of it had ever run in combination with a structural edit. Hyperlink goes through the same
    // ApplyStyleToSelection but is private (the public way in is a modal dialog), so it is driven
    // directly. Clipboard is not here — paste is async and wants a real clipboard.
    private static readonly IBrush[] Brushes =
    {
        new ImmutableSolidColorBrush(Colors.Red),
        new ImmutableSolidColorBrush(Colors.Green),
        new ImmutableSolidColorBrush(Color.FromArgb(0x80, 0, 0, 0xFF)),
    };

    // An object dragged somewhere a pointer could drop it (RichEditor.DragBlock.cs): any table, picture,
    // inline picture or inline table, to any offset of any paragraph a user can reach — its own cells
    // included, which a move must refuse and a copy may take.
    private static string DropOp(RichEditor ed, Random rng)
    {
        var objects = new List<object>();
        var paras = new List<Paragraph>();
        void Walk(IEnumerable<Block> blocks)
        {
            foreach (var b in blocks)
            {
                if (b is ImageBlock) objects.Add(b);
                else if (b is TableBlock tb)
                {
                    objects.Add(tb);
                    foreach (var (_, _, cell) in tb.LogicalCells()) Walk(cell.Blocks);
                }
                else if (b is Paragraph p)
                {
                    paras.Add(p);
                    foreach (var inl in p.Inlines)
                        if (inl is InlineImage) objects.Add(inl);
                        else if (inl is InlineTable it)
                        {
                            objects.Add(it);
                            foreach (var (_, _, cell) in it.Table.LogicalCells()) Walk(cell.Blocks);
                        }
                }
            }
        }
        Walk(ed.Document!.Blocks);
        if (objects.Count == 0) return "drop(nothing)";
        var obj = objects[rng.Next(objects.Count)];
        var target = paras[rng.Next(paras.Count)];
        int len = target.Inlines.Sum(i => i is Run r ? (r.Text?.Length ?? 0) : 1);
        bool copy = rng.Next(3) == 0;
        ed.DropObject(obj, new TextPointer(target, rng.Next(len + 1)), copy);
        return copy ? "drop-copy" : "drop-move";
    }

    private static string FormatOp(RichEditor ed, Random rng)
    {
        switch (rng.Next(12))
        {
            case 0: ed.ToggleBold(); return "bold";
            case 1: ed.ToggleItalic(); return "italic";
            case 2: ed.ToggleUnderline(); return "underline";
            case 3: ed.ToggleStrikethrough(); return "strike";
            case 4: ed.SetFontSize(new[] { 8.0, 12.0, 36.0 }[rng.Next(3)]); return "font-size";
            case 5: ed.SetFontFamily(rng.Next(2) == 0 ? "Arial" : "맑은 고딕"); return "font-family";
            case 6: ed.SetForeground(Brushes[rng.Next(Brushes.Length)]); return "foreground";
            case 7: ed.SetHighlight(rng.Next(4) == 0 ? null : Brushes[rng.Next(Brushes.Length)]); return "highlight";
            case 8: ed.IncreaseFontSize(); return "font-bigger";
            case 9: ed.DecreaseFontSize(); return "font-smaller";
            case 10: ed.SetLineSpacing(new[] { 1.0, 1.5, 2.0 }[rng.Next(3)]); return "line-spacing";
            default:
                ed.SetHyperlink(rng.Next(4) == 0 ? null : "https://example.com/", null);
                return "hyperlink";
        }
    }

    // Find/replace walks the document the same way the formatters do and rewrites runs in place.
    private static string FindOp(RichEditor ed, Random rng)
    {
        string[] needles = { "abc", "한글", "a", "" };
        string q = needles[rng.Next(needles.Length)];
        switch (rng.Next(3))
        {
            case 0: ed.FindNext(q, rng.Next(2) == 0); return "find-next";
            case 1: ed.ReplaceNext(q, "Z", rng.Next(2) == 0); return "replace-next";
            default: ed.ReplaceAll(q, rng.Next(2) == 0 ? "" : "ZZ", rng.Next(2) == 0); return "replace-all";
        }
    }

    internal static string Step(RichEditor ed, Random rng)
    {
        switch (rng.Next(37))
        {
            // Cell-block keys through the real key handler (unified with the WinUI port, 2026-09-13): they set
            // up the block — one cell, or grown by cells — that the next Delete, format or merge acts on.
            case 36: return DropOp(ed, rng);
            case 34: Press(ed, Key.F5); return "f5-cell-block";
            case 35:
                Press(ed, new[] { Key.Left, Key.Right, Key.Up, Key.Down }[rng.Next(4)], KeyModifiers.Shift);
                return "shift-arrow";
            case 30: return MergeOp(ed, rng, unmerge: false);
            case 31: return MergeOp(ed, rng, unmerge: true);
            case 32: return FormatOp(ed, rng);
            case 33: return FindOp(ed, rng);
            case 18: ed.InsertImageBytes(Png); return "insert-image";
            // Row/column structure has no editor-level public API (only the context menu reaches it),
            // so the fuzz drives the same private entry points the menu items call.
            case 19: return TableOp(ed, "TableInsertRow", below: true);
            case 20: return TableOp(ed, "TableInsertColumn", below: true);
            case 21: return TableOp(ed, "TableDeleteRow", below: false);
            case 22: return TableOp(ed, "TableDeleteColumn", below: false);
            case 23: ed.SetHeading(rng.Next(0, 7)); return "heading";
            case 24: ed.ToggleQuote(); return "quote";
            case 25: ed.Indent(rng.Next(2) == 0 ? 20 : -20); return "indent";
            case 26: ed.SetTextAlignment((TextAlignment)rng.Next(0, 4)); return "align";
            case 27: Press(ed, Key.Home, rng.Next(2) == 0 ? KeyModifiers.None : KeyModifiers.Shift); return "home";
            case 28: Press(ed, Key.End, rng.Next(2) == 0 ? KeyModifiers.None : KeyModifiers.Shift); return "end";
            case 29: ed.RemoveList(); return "remove-list";
            case 0: Type(ed, "abc"); return "type";
            case 1: Type(ed, "한글"); return "type-cjk";
            case 2: Press(ed, Key.Enter); return "enter";
            case 3: Press(ed, Key.Back); return "backspace";
            case 4: Press(ed, Key.Delete); return "delete";
            case 5: ed.InsertTable(2, 2); return "insert-table";
            case 6: ed.InsertInlineTable(1, 2); return "insert-inline-table";
            case 7: ed.InsertDivider(); return "insert-divider";
            case 8: Press(ed, Key.Tab); return "tab";
            case 9: Press(ed, Key.Tab, KeyModifiers.Shift); return "shift-tab";
            case 10: Press(ed, Key.Left, KeyModifiers.Shift); return "shift-left";
            case 11: Press(ed, Key.Right); return "right";
            case 12: Press(ed, Key.Up); return "up";
            case 13: Press(ed, Key.Down); return "down";
            case 14: Press(ed, Key.A, KeyModifiers.Control); return "select-all";
            case 15: ed.Undo(); return "undo";
            case 16: ed.Redo(); return "redo";
            default: ed.ToggleBullet(); return "toggle-bullet";
        }
    }
}

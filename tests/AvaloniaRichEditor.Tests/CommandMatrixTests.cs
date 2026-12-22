using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

// Every command the editor has — keys, the public API, each context-menu item — run from every kind of selection
// (a caret in text, in a cell, in a nested or inline table's cell; a range, a cell block, a table held by its
// border, a selected picture…) on one document that holds all of it, a fresh editor each time. The per-feature
// suites drive a command from the state it was written for; a command meets the others only here.
//
// What is asserted is what must hold whatever the command is:
//  · editing: a change is exactly one undo step, Undo gives back the document as it was and Redo the edited one,
//    and a command that changed nothing left no step (an undo that undoes nothing, a modified flag on an
//    untouched document);
//  · read-only: nothing changes, nothing is recorded, nothing is marked modified;
//  · AllowTables/AllowImages off: no table and no picture comes in, by any path;
//  · a host that swaps the document from an event handler, or calls in with no document, no caret, or the editor
//    out of the tree: no exception, and the structural invariants the edit fuzz checks.
// Written for the 2026-12-18 audit, where it found the undo steps that undid nothing and the caret a Document
// assignment left in the replaced document.
public class CommandMatrixTests
{
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    internal sealed class Sink
    {
        public FlowDocument Doc = new();
        public Paragraph Heading = null!, List = null!, Host = null!, Tail = null!, Plain = null!, PicHost = null!;
        public TableBlock Outer = null!, Nested = null!;
        public InlineTable Inline = null!;
        public ImageBlock Pic = null!, CellPic = null!;
        public InlineImage InlinePic = null!;
    }

    internal static Sink Build()
    {
        var s = new Sink();
        var doc = s.Doc;
        doc.Blocks.Add(s.Heading = new Paragraph { HeadingLevel = 2, TextAlignment = TextAlignment.Center, Inlines = { new Run { Text = "Heading text" } } });
        doc.Blocks.Add(s.List = new Paragraph
        {
            ListType = ListKind.Ordered, ListMarker = ListMarkerStyle.LowerAlpha, LineSpacing = 1.5, Indent = 24,
            Inlines =
            {
                new Run { Text = "bold ", FontWeight = FontWeight.Bold },
                new Run { Text = "red ", Foreground = Brushes.Red, FontSize = 18 },
                new Run { Text = "link", NavigateUri = "https://example.com/a?b=1" },
            }
        });
        doc.Blocks.Add(s.Plain = new Paragraph { Inlines = { new Run { Text = "plain words here abc abc" } } });
        var outer = s.Outer = new TableBlock(3, 3);
        outer.Cells[0][0].Para.Inlines.Add(new Run { Text = "merged" });
        outer.MergeCells(0, 0, 0, 1);
        outer.Cells[0][2].Para.Inlines.Add(new Run { Text = "c02" });
        outer.Cells[1][0].Background = Brushes.LightYellow;
        outer.Cells[1][0].Para.Inlines.Add(new Run { Text = "first" });
        outer.Cells[1][0].Blocks.Add(new Paragraph { Inlines = { new Run { Text = "second" } } });
        var nested = s.Nested = new TableBlock(2, 2);
        nested.Cells[0][0].Para.Inlines.Add(new Run { Text = "n00" });
        nested.Cells[0][1].Para.Inlines.Add(new Run { Text = "n01" });
        nested.Cells[1][0].Para.Inlines.Add(new Run { Text = "n10" });
        outer.Cells[1][0].Blocks.Add(nested);
        outer.Cells[1][0].Blocks.Add(new Paragraph { Inlines = { new Run { Text = "afterNested" } } });
        s.CellPic = new ImageBlock { Width = 40, Height = 40 };
        s.CellPic.SetImageData(Png, "image/png");
        outer.Cells[1][1].Blocks.Add(s.CellPic);
        outer.Cells[1][2].Para.Inlines.Add(new Run { Text = "c12" });
        outer.Cells[2][0].Para.Inlines.Add(new Run { Text = "c20" });
        outer.Cells[2][1].Para.Inlines.Add(new Run { Text = "c21" });
        doc.Blocks.Add(outer);
        s.Inline = new InlineTable { Table = new TableBlock(2, 2) };
        s.Inline.Table.Cells[0][0].Para.Inlines.Add(new Run { Text = "i0" });
        s.Inline.Table.Cells[0][1].Para.Inlines.Add(new Run { Text = "i1" });
        s.Host = new Paragraph();
        s.Host.Inlines.Add(new Run { Text = "before" });
        s.Host.Inlines.Add(s.Inline);
        s.Host.Inlines.Add(new Run { Text = "after" });
        doc.Blocks.Add(s.Host);
        doc.Blocks.Add(new DividerBlock());
        s.Pic = new ImageBlock { Width = 80, Height = 80 };
        s.Pic.SetImageData(Png, "image/png");
        doc.Blocks.Add(s.Pic);
        s.PicHost = new Paragraph();
        s.PicHost.Inlines.Add(new Run { Text = "pic" });
        s.InlinePic = new InlineImage { Width = 16, Height = 16 };
        s.InlinePic.SetImageData(Png, "image/png");
        s.PicHost.Inlines.Add(s.InlinePic);
        s.PicHost.Inlines.Add(new Run { Text = "ture" });
        doc.Blocks.Add(s.PicHost);
        doc.Blocks.Add(new Paragraph());
        doc.Blocks.Add(s.Tail = new Paragraph { Inlines = { new Run { Text = "tail" } } });
        return s;
    }

    private static void Sel(RichEditor ed, Paragraph p1, int o1, Paragraph p2, int o2)
    {
        ed._selectionStart = new TextPointer(p1, o1);
        ed._selectionEnd = new TextPointer(p2, o2);
        ed._caretPosition = new TextPointer(p2, o2);
    }
    private static void At(RichEditor ed, Paragraph p, int o) => Sel(ed, p, o, p, o);

    // name, state setter, context menu for that state (null = none)
    internal static readonly (string name, Action<RichEditor, Sink> set, Func<RichEditor, Sink, List<Control>>? menu)[] States =
    {
        ("caret-mid-word", (e, s) => At(e, s.Plain, 8), (e, s) => { var l = new List<Control>(); e.BuildTextMenu(l, false, null, null); return l; }),
        ("caret-para-start", (e, s) => At(e, s.Plain, 0), null),
        ("caret-para-end", (e, s) => At(e, s.Plain, 24), null),
        ("caret-heading", (e, s) => At(e, s.Heading, 3), null),
        ("caret-list", (e, s) => At(e, s.List, 2), null),
        ("caret-empty-para", (e, s) => At(e, (Paragraph)s.Doc.Blocks[^2], 0), null),
        ("caret-doc-start", (e, s) => At(e, s.Heading, 0), null),
        ("caret-doc-end", (e, s) => At(e, s.Tail, 4), null),
        ("caret-in-link", (e, s) => At(e, s.List, 11), (e, s) => { var l = new List<Control>(); e.BuildLinkMenu(l, false, s.List.Inlines.OfType<Run>().Last()); return l; }),
        ("sel-in-para", (e, s) => Sel(e, s.Plain, 6, s.Plain, 11), (e, s) => { var l = new List<Control>(); e.BuildTextMenu(l, true, null, null); return l; }),
        ("sel-backwards", (e, s) => Sel(e, s.Plain, 11, s.Plain, 6), null),
        ("sel-two-paras", (e, s) => Sel(e, s.Heading, 3, s.List, 6), (e, s) => { var l = new List<Control>(); e.BuildTextMenu(l, true, null, null); return l; }),
        ("sel-across-table", (e, s) => Sel(e, s.Plain, 6, s.Host, 3), (e, s) => { var l = new List<Control>(); e.BuildTextMenu(l, true, null, null); return l; }),
        ("sel-over-inline-table", (e, s) => Sel(e, s.Host, 3, s.Host, 9), null),
        ("sel-over-inline-pic", (e, s) => Sel(e, s.PicHost, 2, s.PicHost, 5), null),
        ("sel-all", (e, s) => Sel(e, s.Heading, 0, s.Tail, 4), null),
        ("caret-in-cell", (e, s) => At(e, s.Outer.Cells[2][0].Para, 1), (e, s) => { var l = new List<Control>(); e.BuildTextMenu(l, false, null, s.Outer); return l; }),
        ("caret-in-merged-cell", (e, s) => At(e, s.Outer.Cells[0][0].Para, 1), (e, s) => { var l = new List<Control>(); e.BuildTextMenu(l, false, null, s.Outer); return l; }),
        ("caret-in-cell-2nd-para", (e, s) => At(e, (Paragraph)s.Outer.Cells[1][0].Blocks[1], 2), null),
        ("caret-in-nested-cell", (e, s) => At(e, s.Nested.Cells[0][1].Para, 1), (e, s) => { var l = new List<Control>(); e.BuildTextMenu(l, false, null, s.Nested); return l; }),
        ("caret-in-inline-cell", (e, s) => At(e, s.Inline.Table.Cells[0][1].Para, 1), (e, s) => { var l = new List<Control>(); e.BuildTextMenu(l, false, null, s.Inline.Table); return l; }),
        ("caret-in-empty-cell", (e, s) => At(e, s.Outer.Cells[2][2].Para, 0), null),
        ("cell-block-2x2", (e, s) => Sel(e, s.Outer.Cells[1][2].Para, 0, s.Outer.Cells[2][1].Para, 0), (e, s) => { var l = new List<Control>(); e.BuildTableMenu(l, s.Outer, s.Outer.Cells[2][1].Para, true); return l; }),
        ("cell-block-row", (e, s) => Sel(e, s.Outer.Cells[2][0].Para, 0, s.Outer.Cells[2][2].Para, 0), (e, s) => { var l = new List<Control>(); e.BuildTableMenu(l, s.Outer, s.Outer.Cells[2][2].Para, true); return l; }),
        ("cell-block-inline", (e, s) => Sel(e, s.Inline.Table.Cells[0][0].Para, 0, s.Inline.Table.Cells[1][1].Para, 0), (e, s) => { var l = new List<Control>(); e.BuildTableMenu(l, s.Inline.Table, s.Inline.Table.Cells[1][1].Para, true); return l; }),
        ("cell-block-nested", (e, s) => Sel(e, s.Nested.Cells[0][0].Para, 0, s.Nested.Cells[0][1].Para, 0), (e, s) => { var l = new List<Control>(); e.BuildTableMenu(l, s.Nested, s.Nested.Cells[0][1].Para, true); return l; }),
        ("table-block-caret", (e, s) => { At(e, s.Plain, 24); e._caretBlock = s.Outer; e._caretBlockAfter = false; }, (e, s) => { var l = new List<Control>(); e.BuildTableMenu(l, s.Outer, null, false); return l; }),
        ("table-block-caret-after", (e, s) => { At(e, s.Host, 0); e._caretBlock = s.Outer; e._caretBlockAfter = true; }, null),
        ("pic-selected", (e, s) => { At(e, s.Plain, 3); e._selectedBlock = s.Pic; }, (e, s) => { var l = new List<Control>(); e.BuildImageMenu(l, s.Pic); return l; }),
        ("cell-pic-selected", (e, s) => { At(e, s.Plain, 3); e._selectedBlock = s.CellPic; }, (e, s) => { var l = new List<Control>(); e.BuildImageMenu(l, s.CellPic); return l; }),
        ("nested-table-selected", (e, s) => { At(e, s.Plain, 3); e._selectedBlock = s.Nested; }, (e, s) => { var l = new List<Control>(); e.BuildTableMenu(l, s.Nested, null, false); return l; }),
        ("inline-pic-selected", (e, s) => { At(e, s.PicHost, 4); e._selectedInline = (s.PicHost, s.InlinePic); }, (e, s) => { var l = new List<Control>(); e.BuildInlineImageMenu(l, s.PicHost, s.InlinePic); return l; }),
        ("inline-table-selected", (e, s) => { At(e, s.Host, 7); e._selectedInlineTable = (s.Host, s.Inline); }, (e, s) => { var l = new List<Control>(); e.BuildTableMenu(l, s.Inline.Table, null, false); return l; }),
    };

    private const RawInputModifiers C = RawInputModifiers.Control, S = RawInputModifiers.Shift, A = RawInputModifiers.Alt;

    internal static IEnumerable<(string name, Action<InteractionHost, Sink> run)> Commands()
    {
        (string, Action<InteractionHost, Sink>) K(string n, Key k, RawInputModifiers m = RawInputModifiers.None) => ("key:" + n, (h, _) => h.Key(k, m));
        (string, Action<InteractionHost, Sink>) Api(string n, Action<RichEditor, Sink> a) => ("api:" + n, (h, s) => { a(h.Editor, s); h.Pump(); });

        yield return ("type:x", (h, _) => h.Type("x"));
        yield return ("type:space", (h, _) => h.Type(" "));
        yield return K("Enter", Key.Enter); yield return K("Shift+Enter", Key.Enter, S); yield return K("Ctrl+Enter", Key.Enter, C);
        yield return K("Back", Key.Back); yield return K("Delete", Key.Delete);
        yield return K("Ctrl+Back", Key.Back, C); yield return K("Ctrl+Delete", Key.Delete, C);
        yield return K("Shift+Delete", Key.Delete, S); yield return K("Shift+Insert", Key.Insert, S); yield return K("Ctrl+Insert", Key.Insert, C);
        yield return K("Tab", Key.Tab); yield return K("Shift+Tab", Key.Tab, S);
        yield return K("Escape", Key.Escape); yield return K("F5", Key.F5);
        yield return K("Ctrl+X", Key.X, C); yield return K("Ctrl+V", Key.V, C); yield return K("Ctrl+Shift+V", Key.V, C | S);
        yield return K("Ctrl+B", Key.B, C); yield return K("Ctrl+I", Key.I, C); yield return K("Ctrl+U", Key.U, C);
        yield return K("Ctrl+Shift+X", Key.X, C | S); yield return K("Ctrl+Shift+.", Key.OemPeriod, C | S); yield return K("Ctrl+Shift+,", Key.OemComma, C | S);
        yield return K("Ctrl+M", Key.M, C); yield return K("Ctrl+Shift+M", Key.M, C | S);
        yield return K("Ctrl+L", Key.L, C); yield return K("Ctrl+E", Key.E, C); yield return K("Ctrl+R", Key.R, C); yield return K("Ctrl+J", Key.J, C);
        yield return K("Ctrl+Alt+1", Key.D1, C | A); yield return K("Ctrl+Alt+2", Key.D2, C | A); yield return K("Ctrl+Alt+0", Key.D0, C | A);
        yield return K("Ctrl+Shift+8", Key.D8, C | S); yield return K("Ctrl+Shift+7", Key.D7, C | S);
        yield return K("Ctrl+1", Key.D1, C); yield return K("Ctrl+5", Key.D5, C); yield return K("Ctrl+2", Key.D2, C);
        yield return K("Ctrl+K", Key.K, C);
        yield return K("Ctrl+Space", Key.Space, C); yield return K("Ctrl+Shift+C", Key.C, C | S);

        yield return Api("InsertText", (e, _) => e.InsertText("ins\nert"));
        yield return Api("InsertHtml-text", (e, _) => e.InsertHtml("<b>h</b>tml"));
        yield return Api("InsertHtml-table", (e, _) => e.InsertHtml("<p>a</p><table><tr><td>x</td><td>y</td></tr></table><p>b</p>"));
        yield return Api("InsertHtml-img", (e, _) => e.InsertHtml("<p>a<img width=100 height=100 src=\"data:image/png;base64," + Convert.ToBase64String(Png) + "\"/></p>"));
        yield return Api("InsertTable", (e, _) => e.InsertTable(2, 2));
        yield return Api("InsertInlineTable", (e, _) => e.InsertInlineTable(1, 2));
        yield return Api("InsertDivider", (e, _) => e.InsertDivider());
        yield return Api("InsertImageBytes", (e, _) => e.InsertImageBytes(Png));
        yield return Api("InsertImageBlock", (e, _) => e.InsertImageBlock(Png));
        yield return Api("InsertInlineImage", (e, _) => e.InsertInlineImage(Png));
        yield return Api("ToggleBold", (e, _) => e.ToggleBold());
        yield return Api("ToggleItalic", (e, _) => e.ToggleItalic());
        yield return Api("ToggleUnderline", (e, _) => e.ToggleUnderline());
        yield return Api("ToggleStrikethrough", (e, _) => e.ToggleStrikethrough());
        yield return Api("SetFontSize", (e, _) => e.SetFontSize(22));
        yield return Api("SetFontFamily", (e, _) => e.SetFontFamily("Arial"));
        yield return Api("SetForeground", (e, _) => e.SetForeground(Brushes.Green));
        yield return Api("SetForeground-null", (e, _) => e.SetForeground(null));
        yield return Api("SetHighlight", (e, _) => e.SetHighlight(Brushes.Yellow));
        yield return Api("SetHighlight-null", (e, _) => e.SetHighlight(null));
        yield return Api("IncreaseFontSize", (e, _) => e.IncreaseFontSize());
        yield return Api("DecreaseFontSize", (e, _) => e.DecreaseFontSize());
        yield return Api("ClearFormatting", (e, _) => e.ClearFormatting());
        yield return Api("SetRunTag", (e, _) => e.SetRunTag("t"));
        yield return Api("SetHyperlink", (e, _) => e.SetHyperlink("https://example.org/"));
        yield return Api("SetHyperlink-null", (e, _) => e.SetHyperlink(null));
        yield return Api("TrySetHyperlinkAt", (e, _) => e.TrySetHyperlinkAt(new Point(60, 12), "https://example.org/"));
        yield return Api("SetHeading-1", (e, _) => e.SetHeading(1));
        yield return Api("SetHeading-0", (e, _) => e.SetHeading(0));
        yield return Api("SetTextAlignment", (e, _) => e.SetTextAlignment(TextAlignment.Right));
        yield return Api("SetLineHeight", (e, _) => e.SetLineHeight(30));
        yield return Api("SetLineSpacing", (e, _) => e.SetLineSpacing(2.0));
        yield return Api("Indent+", (e, _) => e.Indent(20));
        yield return Api("Indent-", (e, _) => e.Indent(-20));
        yield return Api("ToggleBullet", (e, _) => e.ToggleBullet());
        yield return Api("ToggleNumbering", (e, _) => e.ToggleNumbering());
        yield return Api("SetListStyle", (e, _) => e.SetListStyle(ListMarkerStyle.Square));
        yield return Api("RemoveList", (e, _) => e.RemoveList());
        yield return Api("ToggleQuote", (e, _) => e.ToggleQuote());
        yield return Api("DeleteSelection", (e, _) => e.DeleteSelection());
        yield return Api("SelectAll", (e, _) => e.SelectAll());
        yield return Api("CutAsync", (e, s) => { var t = e.CutAsync(); GC.KeepAlive(t); });
        yield return Api("PasteAsync", (e, s) => { var t = e.PasteAsync(); GC.KeepAlive(t); });
        yield return Api("PasteAsync-plain", (e, s) => { var t = e.PasteAsync(true); GC.KeepAlive(t); });
        yield return Api("ReplaceNext", (e, _) => e.ReplaceNext("abc", "Z", false));
        yield return Api("ReplaceAll", (e, _) => e.ReplaceAll("abc", "ZZ", false));
        yield return Api("ReplaceAll-nomatch", (e, _) => e.ReplaceAll("qqq", "ZZ", false));
        yield return Api("ReplaceAll-same", (e, _) => e.ReplaceAll("abc", "abc", true));
        yield return Api("FindNext", (e, _) => e.FindNext("abc", false));
        yield return Api("InsertRowAbove", (e, _) => e.InsertRowAbove());
        yield return Api("InsertRowBelow", (e, _) => e.InsertRowBelow());
        yield return Api("DeleteRow", (e, _) => e.DeleteRow());
        yield return Api("InsertColumnLeft", (e, _) => e.InsertColumnLeft());
        yield return Api("InsertColumnRight", (e, _) => e.InsertColumnRight());
        yield return Api("DeleteColumn", (e, _) => e.DeleteColumn());
        yield return Api("InsertTableRow", (e, s) => { e.InsertTableRow(s.Outer, 1); });
        yield return Api("DeleteTableRow", (e, s) => { e.DeleteTableRow(s.Outer, 1); });
        yield return Api("InsertTableColumn", (e, s) => { e.InsertTableColumn(s.Nested, 0); });
        yield return Api("DeleteTableColumn", (e, s) => { e.DeleteTableColumn(s.Inline.Table, 0); });
        yield return Api("StartFormatPainter", (e, _) => e.StartFormatPainter());
        yield return Api("NotifyDocumentChanged", (e, _) => e.NotifyDocumentChanged());
        yield return Api("FocusDocumentEnd", (e, _) => e.FocusDocumentEnd());
        yield return Api("PageMargin", (e, _) => e.PageMargin = new PageMargins(30));
        yield return Api("PageOrientation", (e, _) => e.PageOrientation = RichEditorPageOrientation.Landscape);
        yield return Api("PageHeader", (e, _) => e.PageHeader = "hdr");
    }

    private static readonly HashSet<string> SkipMenu = new(new[]
    {
        "InsertImage", "AltText", "ReplaceImage", "SaveImageAs", "EditLink", "InsertLink", "OpenLink", "Copy", "CopyLink",
        "Undo", "Redo", "SelectAll",
    }.Select(RichEditorLocalization.GetString));

    private static IEnumerable<(string path, Control leaf)> Leaves(IEnumerable<object> items, string prefix)
    {
        foreach (var o in items)
        {
            if (o is MenuItem mi)
            {
                if (!mi.IsEnabled) continue;
                string path = prefix + "/" + (mi.Header as string ?? mi.Header?.GetType().Name ?? "?");
                var kids = (mi.ItemsSource ?? mi.Items).Cast<object>().ToList();
                if (kids.Count == 0) { if (!SkipMenu.Contains(mi.Header as string ?? "")) yield return (path, mi); }
                else foreach (var x in Leaves(kids, path)) yield return x;
            }
            else if (o is Panel pn)
            {
                int i = 0;
                foreach (var x in Leaves(pn.Children.Cast<object>(), prefix)) yield return (x.path + "#" + i++, x.leaf);
            }
            else if (o is Button b && b.IsEnabled)
                yield return (prefix + "/btn:" + (b.Content as string ?? (b.Background as ISolidColorBrush)?.Color.ToString() ?? "?"), b);
        }
    }

    private static (int tables, int pics) Count(FlowDocument d)
    {
        int t = 0, p = 0;
        void Walk(IEnumerable<Block> blocks)
        {
            foreach (var b in blocks)
            {
                if (b is ImageBlock) p++;
                else if (b is TableBlock tb) { t++; foreach (var (_, _, c) in tb.LogicalCells()) Walk(c.Blocks); }
                else if (b is Paragraph para)
                    foreach (var inl in para.Inlines)
                        if (inl is InlineImage) p++;
                        else if (inl is InlineTable it) { t++; foreach (var (_, _, c) in it.Table.LogicalCells()) Walk(c.Blocks); }
            }
        }
        Walk(d.Blocks);
        return (t, p);
    }

    // The saved form plus what it leaves out: Run.Tag is the host's, in no format, and SetRunTag is an edit.
    private static string Snapshot(RichEditor ed)
    {
        var sb = new System.Text.StringBuilder(DocumentSerializer.Serialize(ed.Document!));
        var all = new List<Paragraph>();
        TextRange.CollectParagraphs(ed.Document!.Blocks, all);
        foreach (var p in all)
            foreach (var r in p.Inlines.OfType<Run>()) sb.Append('|').Append(r.Tag);
        return sb.ToString();
    }

    private sealed class Case : IDisposable
    {
        public readonly Sink S = Build();
        public readonly RichEditor Ed;
        public readonly InteractionHost Host;
        public Case(Action<RichEditor, Sink> set, Action<RichEditor>? configure = null)
        {
            Ed = new RichEditor { Document = S.Doc, PageSize = RichEditorPageSize.Continuous };
            Host = InteractionHost.Create(Ed);
            Host.Render();
            // Something to paste, rows and columns so that a table could come of it.
            _ = Host.Window.Clipboard!.SetTextAsync("pa\tste\nro\tw2");
            Host.Pump();
            configure?.Invoke(Ed);
            Host.Pump();
            set(Ed, S);
            Ed.MarkSaved();
        }
        public void Dispose() => Host.Dispose();
    }

    private static string Where(Exception e)
        => string.Join(" < ", (e.StackTrace ?? "").Split('\n').Where(l => l.Contains("AvaloniaRichEditor.Controls") || l.Contains("AvaloniaRichEditor.Documents"))
            .Take(2).Select(l => l.Trim().Split(" in ")[0]));

    private static string Line(Exception e) => $"{e.GetType().Name}: {e.Message.Split('\n')[0]}";

    // Every command of a state: the keys and the API, then each enabled leaf of the state's context menu.
    private static IEnumerable<(string name, Action<InteractionHost, Sink> run)> CommandsFor(
        (string name, Action<RichEditor, Sink> set, Func<RichEditor, Sink, List<Control>>? menu) state, bool menus)
    {
        foreach (var c in Commands()) yield return c;
        if (!menus || state.menu == null) yield break;
        List<string> paths;
        using (var c = new Case(state.set)) paths = Leaves(state.menu(c.Ed, c.S), "").Select(x => x.path).ToList();
        foreach (var path in paths)
            yield return ("menu:" + path, (h, s) =>
            {
                var leaf = Leaves(state.menu(h.Editor, s), "").First(x => x.path == path).leaf;
                if (leaf is MenuItem mi) mi.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                else ((Button)leaf).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
    }

    // Page setup is the host's property: kept in the document, and not an undo step.
    private static bool IsPageSetup(string cmd) => cmd is "api:PageMargin" or "api:PageHeader" or "api:PageOrientation";

    [AvaloniaFact]
    public void Editing_EveryChangeIsOneUndoStep_ThatUndoAndRedoReproduce()
    {
        var bad = new List<string>();
        int changes = 0;
        foreach (var state in States)
            foreach (var (cmd, run) in CommandsFor(state, menus: true))
            {
                if (IsPageSetup(cmd)) continue;
                using var c = new Case(state.set);
                var ed = c.Ed;
                string tag = $"{state.name} x {cmd}";
                string before = Snapshot(ed);
                int n0 = ed._undoManager.UndoCount;
                try
                {
                    run(c.Host, c.S); c.Host.Pump(); c.Host.Render();
                    string after = Snapshot(ed);
                    int d = ed._undoManager.UndoCount - n0;
                    if (after == before)
                    {
                        if (d != 0) bad.Add($"an undo step that undoes nothing | {tag}");
                        continue;
                    }
                    changes++;
                    if (d != 1) { bad.Add($"{d} undo steps for one change | {tag}"); continue; }
                    ed.Undo(); c.Host.Pump(); c.Host.Render();
                    if (Snapshot(ed) != before) bad.Add($"Undo does not give the document back | {tag}");
                    ed.Redo(); c.Host.Pump(); c.Host.Render();
                    if (Snapshot(ed) != after) bad.Add($"Redo does not give the edit back | {tag}");
                }
                catch (Exception e) { bad.Add($"{Line(e)} | {tag} @ {Where(e)}"); }
            }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
        Assert.True(changes > 1000, $"only {changes} commands changed the document: the matrix is not reaching the editor");
    }

    // A few states are enough below: what is asked does not depend on where the caret is.
    private static IEnumerable<(string name, Action<RichEditor, Sink> set, Func<RichEditor, Sink, List<Control>>? menu)> SomeStates
        => States.Where(s => s.name is "caret-mid-word" or "sel-across-table" or "caret-in-cell" or "cell-block-2x2" or "table-block-caret"
            or "pic-selected" or "inline-pic-selected" or "inline-table-selected");

    [AvaloniaFact]
    public void ReadOnly_NoCommandChangesRecordsOrMarksAnything()
    {
        var bad = new List<string>();
        foreach (var state in SomeStates)
            foreach (var (cmd, run) in CommandsFor(state, menus: false))
            {
                // A host's own calls: its page setup, and its word that it changed the model.
                if (IsPageSetup(cmd) || cmd == "api:NotifyDocumentChanged") continue;
                using var c = new Case(state.set, ed => ed.IsReadOnly = true);
                string tag = $"{state.name} x {cmd}";
                string before = Snapshot(c.Ed);
                try
                {
                    run(c.Host, c.S); c.Host.Pump(); c.Host.Render();
                    if (Snapshot(c.Ed) != before) bad.Add($"changed | {tag}");
                    if (c.Ed.CanUndo) bad.Add($"undo step | {tag}");
                    if (c.Ed.IsModified) bad.Add($"modified | {tag}");
                }
                catch (Exception e) { bad.Add($"{Line(e)} | {tag} @ {Where(e)}"); }
            }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    [AvaloniaFact]
    public void WithTablesAndImagesOff_NoCommandBringsOneIn()
    {
        var bad = new List<string>();
        foreach (var state in SomeStates)
            foreach (var (cmd, run) in CommandsFor(state, menus: false))
            {
                using var c = new Case(state.set, ed => { ed.AllowTables = false; ed.AllowImages = false; });
                string tag = $"{state.name} x {cmd}";
                var had = Count(c.Ed.Document!);
                try
                {
                    run(c.Host, c.S); c.Host.Pump(); c.Host.Render();
                    var has = Count(c.Ed.Document!);
                    if (has.tables > had.tables) bad.Add($"a table came in | {tag}");
                    if (has.pics > had.pics) bad.Add($"a picture came in | {tag}");
                }
                catch (Exception e) { bad.Add($"{Line(e)} | {tag} @ {Where(e)}"); }
            }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    // Where a host can leave the editor: no document, no caret (nothing was ever clicked), out of the visual tree
    // (a closed tab that still gets its commands).
    [AvaloniaTheory]
    [InlineData("no-document")]
    [InlineData("no-caret")]
    [InlineData("detached")]
    public void CalledInAStateAHostCanLeaveItIn_NoCommandThrows(string how)
    {
        var bad = new List<string>();
        var state = States.First(s => s.name == "caret-mid-word");
        foreach (var (cmd, run) in Commands())
        {
            if (how == "detached" && !cmd.StartsWith("api:")) continue; // no key reaches a control that is not shown
            using var c = new Case(state.set);
            var ed = c.Ed;
            if (how == "no-document") ed.Document = null;
            if (how == "no-caret") { ed._caretPosition = new TextPointer(null, 0); ed._selectionStart = new TextPointer(null, 0); ed._selectionEnd = new TextPointer(null, 0); }
            if (how == "detached") c.Host.Dispose();
            try
            {
                run(c.Host, c.S); c.Host.Pump();
                ed.Measure(new Size(700, double.PositiveInfinity));
                if (ed.Document != null) DocumentInvariantFuzzTests.AssertAllInvariants(ed, cmd);
            }
            catch (Exception e) { bad.Add($"{Line(e)} | {cmd} @ {Where(e)}"); }
        }
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }

    // A host that reacts to an event by replacing or editing the document, while the command that raised it is
    // still on the stack (StatusChanged is raised from inside it) or right after (the others are posted). Then the
    // user types on: the caret must be in the document that is there.
    [AvaloniaTheory]
    [InlineData("status", "new-document")]
    [InlineData("status", "clear")]
    [InlineData("status", "undo")]
    [InlineData("status", "insert")]
    [InlineData("text", "new-document")]
    [InlineData("text", "insert")]
    [InlineData("selection", "clear")]
    public void AHostThatEditsFromAnEventHandler_LeavesAUsableEditor(string ev, string action)
    {
        var bad = new List<string>();
        foreach (var state in States.Where(s => s.name is "caret-mid-word" or "caret-in-cell" or "sel-across-table"))
            foreach (var (cmd, run) in Commands())
            {
                using var c = new Case(state.set);
                var ed = c.Ed;
                int fired = 0; bool busy = false;
                void React()
                {
                    if (busy || fired >= 2) return;
                    busy = true; fired++;
                    try
                    {
                        switch (action)
                        {
                            case "new-document": ed.Document = new FlowDocument(); break;
                            case "clear": ed.Clear(); break;
                            case "undo": ed.Undo(); break;
                            case "insert": ed.InsertText("R"); break;
                        }
                    }
                    finally { busy = false; }
                }
                if (ev == "status") ed.StatusChanged += (_, _) => React();
                if (ev == "text") ed.TextChanged += (_, _) => React();
                if (ev == "selection") ed.SelectionChanged += (_, _) => React();
                string tag = $"{state.name} x {cmd}";
                try
                {
                    run(c.Host, c.S); c.Host.Pump(); c.Host.Render(); c.Host.Pump();
                    c.Host.Type("z"); c.Host.Key(Key.Left, S); c.Host.Key(Key.Delete); c.Host.Render();
                    DocumentInvariantFuzzTests.AssertAllInvariants(ed, tag);
                }
                catch (Exception e) { bad.Add($"{Line(e)} | {tag} @ {Where(e)}"); }
            }
        Assert.True(bad.Count == 0, string.Join("\n", bad.Take(40)));
    }
}

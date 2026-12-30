using System.Linq;
using System.Text.Json;
using Avalonia.Headless.XUnit;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;
using AvaloniaRichEditor.Formatters;
using Xunit;

namespace AvaloniaRichEditor.Tests;

/// <summary><see cref="RichEditor.InsertJson"/> (issue #132): text blocks a host keeps as JSON, put in at the caret.</summary>
public class InsertJsonTests
{
    private static Paragraph P(string text, params TabStop[] stops) => new() { TabStops = stops, Inlines = { new Run { Text = text } } };
    private static string Json(params Block[] blocks) => DocumentSerializer.Serialize(TestHelpers.Doc(blocks));
    private static string[] Lines(RichEditor ed) => ed.Document!.Blocks.OfType<Paragraph>().Select(p => p.Text()).ToArray();

    private static RichEditor Editor(params Block[] blocks) => new() { PageSize = RichEditorPageSize.Continuous, Document = TestHelpers.Doc(blocks) };

    private static void Select(RichEditor ed, Paragraph from, int start, Paragraph to, int end)
        => (ed._selectionStart, ed._selectionEnd, ed._caretPosition) = (new TextPointer(from, start), new TextPointer(to, end), new TextPointer(to, end));

    [AvaloniaFact]
    public void SeveralBlocks_GoInAtTheCaret_WithTheirFormat_AsOneUndoStep()
    {
        var p = P("Hello World");
        var ed = Editor(p);
        Select(ed, p, 6, p, 6);
        string before = ed.ToJson();
        var title = P("Title");
        var item = P("one\ttwo", new TabStop(120, TabAlignment.Right, TabLeader.Dot));
        item.ListType = ListKind.Bullet;

        ed.InsertJson(Json(title, item, P("end ")));

        Assert.Equal(["Hello Title", "one\ttwo", "end World"], Lines(ed));
        var put = (Paragraph)ed.Document!.Blocks[1];
        Assert.Equal((ListKind.Bullet, new TabStop(120, TabAlignment.Right, TabLeader.Dot)), (put.ListType, Assert.Single(put.TabStops)));
        Assert.Equal(("end World", 4), (ed._caretPosition.Paragraph!.Text(), ed._caretPosition.Offset));
        string after = ed.ToJson();
        ed.Undo();
        Assert.Equal(before, ed.ToJson());
        Assert.False(ed.CanUndo);
        ed.Redo();
        Assert.Equal(after, ed.ToJson());
    }

    [AvaloniaFact]
    public void TheSelection_IsReplaced()
    {
        var (a, b) = (P("abc"), P("def"));
        var ed = Editor(a, b);
        Select(ed, a, 1, b, 2);
        ed.InsertJson(Json(P("X")));
        Assert.Equal(["aXf"], Lines(ed));
    }

    // A block of one paragraph is text for the caret's line; without its stops the tabs in it mean nothing.
    [AvaloniaTheory]
    [InlineData("", 0, "a\tb", "a\tb", 100)]
    [InlineData("", 0, "ab", "ab", 0)]          // no tab: nothing to line up
    [InlineData("xy", 0, "a\tb", "xa\tby", 0)] // a line with text keeps its own stops, here none
    [InlineData("", 50, "a\tb", "a\tb", 50)]   // and so does an empty one that has some
    public void OneParagraph_JoinsTheCaretsLine_AndAnEmptyLineTakesItsStops(string line, double had, string block, string text, double stop)
    {
        var p = P(line, had > 0 ? [new TabStop(had)] : []);
        var ed = Editor(p);
        Select(ed, p, line.Length / 2, p, line.Length / 2);
        ed.InsertJson(Json(P(block, new TabStop(100))));
        Assert.Equal([text], Lines(ed));
        Assert.Equal(stop > 0 ? [new TabStop(stop)] : [], p.TabStops);
        ed.Undo();
        Assert.Equal(had > 0 ? [new TabStop(had)] : [], ((Paragraph)ed.Document!.Blocks[0]).TabStops);
    }

    [AvaloniaFact]
    public void ALineSelectedWhole_CountsAsEmpty()
    {
        var p = P("old");
        var ed = Editor(p);
        Select(ed, p, 0, p, 3);
        ed.InsertJson(Json(P("a\tb", new TabStop(100))));
        Assert.Equal(["a\tb"], Lines(ed));
        Assert.Equal([new TabStop(100)], ((Paragraph)ed.Document!.Blocks[0]).TabStops);
    }

    [AvaloniaFact]
    public void BeforeTheFirstClick_ItGoesInAtTheStart()
    {
        var ed = Editor(P("text"));
        Assert.Null(ed._caretPosition.Paragraph);
        ed.InsertJson(Json(P("one"), P("two ")));
        Assert.Equal(["one", "two text"], Lines(ed));
    }

    [AvaloniaFact]
    public void InACell_ItStaysInTheCell()
    {
        var tb = new TableBlock(1, 2);
        var ed = Editor(P(""), tb, P(""));
        var cell = tb.Cells[0][1];
        Select(ed, cell.Para, 0, cell.Para, 0);
        ed.InsertJson(Json(P("one"), P("two")));
        Assert.Equal(["one", "two"], cell.Blocks.OfType<Paragraph>().Select(p => p.Text()));
        Assert.Equal(3, ed.Document!.Blocks.Count);
    }

    [AvaloniaFact]
    public void WhatTheEditorDoesNotAllow_StaysOut()
    {
        var p = P("x");
        var ed = Editor(p);
        ed.AllowTables = ed.AllowImages = false;
        Select(ed, p, 1, p, 1);
        ed.InsertJson(Json(new ImageBlock()));
        Assert.Equal((false, 1), (ed.CanUndo, ed.Document!.Blocks.Count));

        var tb = new TableBlock(1, 1);
        tb.Cells[0][0].Para.Inlines.Add(new Run { Text = "cell" });
        ed.InsertJson(Json(tb));
        Assert.Empty(ed.Document!.Blocks.OfType<TableBlock>());
        Assert.Contains("cell", string.Join("|", Lines(ed)));
    }

    // Not a document, nothing to put in, or an editor that takes nothing: the text stays, and there is no step to undo.
    [AvaloniaTheory]
    [InlineData("{ not json", true, false)]
    [InlineData("{\"name\":\"settings\"}", true, false)]
    [InlineData("", false, false)]
    [InlineData("null", false, false)]
    [InlineData("{\"Blocks\":[]}", false, false)]
    [InlineData(null, false, false)] // one empty paragraph
    [InlineData("P", false, true)]
    public void WhereNothingGoesIn_NothingChanges(string? json, bool throws, bool readOnly)
    {
        var p = P("text");
        var ed = Editor(p);
        ed.IsReadOnly = readOnly;
        ed.MarkSaved();
        Select(ed, p, 2, p, 2);
        string before = ed.ToJson();
        json = json switch { null => Json(P("")), "P" => Json(P("new")), _ => json };
        if (throws) Assert.ThrowsAny<JsonException>(() => ed.InsertJson(json));
        else ed.InsertJson(json);
        Assert.Equal((before, false, false), (ed.ToJson(), ed.CanUndo, ed.IsModified));
    }
}

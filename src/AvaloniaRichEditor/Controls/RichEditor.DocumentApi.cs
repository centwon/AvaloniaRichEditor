using System.Linq;
using System.Threading.Tasks;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

// Document-level I/O API: HTML/JSON/.flow load-save (sync + async snapshot variants), Clear,
// plain-text extraction and undo availability. Part of RichEditor (split out of the main file
// for readability).
public partial class RichEditor
{
    /// <summary>Serializes the document to HTML.</summary>
    public string ToHtml() => Document != null ? Formatters.HtmlDocumentFormatter.ToHtml(Document) : "";

    /// <summary>Replaces the document with one parsed from HTML (empty document if null/empty).</summary>
    public void LoadHtml(string? html)
        => LoadDocument(string.IsNullOrEmpty(html) ? new FlowDocument() : Formatters.HtmlDocumentFormatter.ParseHtml(html, AllowLocalFileImages, AllowRemoteImagesOnPaste, allowTempFileImages: false));

    private int _documentLoadGeneration;

    /// <summary>Replaces the document with one parsed from HTML, downloading remote (<c>http</c>)
    /// images off the UI thread first so a slow network can't freeze the UI. Await from the UI thread.</summary>
    public async Task LoadHtmlAsync(string? html)
    {
        int gen = ++_documentLoadGeneration;
        var parsed = string.IsNullOrEmpty(html)
            ? new FlowDocument()
            : await Formatters.HtmlDocumentFormatter.ParseHtmlAsync(html, AllowLocalFileImages, AllowRemoteImagesOnPaste, allowTempFileImages: false);
        if (gen != _documentLoadGeneration) return;
        LoadDocument(parsed);
    }

    /// <summary>Serializes the document to RTF (Rich Text Format) — readable by Word, WordPad, LibreOffice,
    /// and HWP. Covers paragraphs, runs (bold/italic/underline/strike, size, colour, font), alignment,
    /// headings, lists (as markers), tables, and embedded PNG/JPEG images.</summary>
    public string ToRtf() => Document != null ? Formatters.RtfDocumentFormatter.Write(Document) : "";

    /// <summary>Replaces the document with one parsed from RTF (empty document if null/empty or not RTF).
    /// <para>DAMAGED RTF leaves the open document ALONE — the same reasoning as <see cref="LoadJson"/>,
    /// which reports rather than blanking: replacing open content with an empty document means the next
    /// save writes that blank over the original file. Unlike <c>LoadJson</c> this stays silent rather
    /// than throwing, because <c>LoadRtf</c> shipped in 1.0 as <c>void</c> and a new exception out of it
    /// would kill hosts that have no handler. Hosts that need the failure — a file-open path, which must
    /// tell the user why nothing happened — should call
    /// <see cref="Formatters.RtfDocumentFormatter.TryParse"/> and load the result themselves.</para></summary>
    public void LoadRtf(string? rtf)
    {
        if (string.IsNullOrEmpty(rtf) || !Formatters.RtfDocumentFormatter.LooksLikeRtf(rtf))
        {
            LoadDocument(new FlowDocument());
            return;
        }
        // Keep the open document on failure — but only when there IS one. With no document loaded there
        // is nothing to protect, and bailing would leave the editor inert (null Document, no caret), so
        // an empty document is the better landing spot.
        if (Formatters.RtfDocumentFormatter.TryParse(rtf, out var parsed, out _)) LoadDocument(parsed);
        else if (Document == null) LoadDocument(new FlowDocument());
    }

    /// <summary>Serializes the document to the library's JSON format.</summary>
    public string ToJson() => Document != null ? Formatters.DocumentSerializer.Serialize(Document) : "";

    /// <summary>Replaces the document with one loaded from the library's JSON format.</summary>
    /// <exception cref="System.Text.Json.JsonException"><paramref name="json"/> is not valid JSON.
    /// A damaged file is reported rather than loaded as an empty document — catch this and tell the
    /// user, or the editor would show a blank page and a save would overwrite the original.</exception>
    // Strict about the SHAPE too: valid JSON that is not a document of this library (an object with no
    // "Blocks" — another application's settings file) is a JsonException, so the open document is left
    // alone instead of being replaced by a blank one. A literal null still reads as an empty document.
    public void LoadJson(string json) => LoadDocument(Formatters.DocumentSerializer.DeserializeDocument(json));

    /// <summary>Serializes the document to JSON on a background thread, keeping the UI responsive
    /// for large documents. The DTO (which reads thread-affine brush colors) is built on the calling
    /// thread; only JSON encoding runs in the background. The built DTO is a value snapshot, so edits
    /// made while encoding runs can't tear the output. Call from the UI thread.</summary>
    public Task<string> ToJsonAsync()
    {
        if (Document == null) return Task.FromResult("");
        var (dto, images) = Formatters.DocumentSerializer.BuildDto(Document);
        return Task.Run(() => Formatters.DocumentSerializer.SerializeDto(dto, images));
    }

    /// <summary>Parses JSON into a document on a background thread (image decoding is already
    /// deferred to first render), then swaps it in. Call (and await) from the UI thread.</summary>
    /// <exception cref="System.Text.Json.JsonException"><paramref name="json"/> is not valid JSON;
    /// surfaces from the await. See <see cref="LoadJson"/>.</exception>
    public async Task LoadJsonAsync(string json)
    {
        int gen = ++_documentLoadGeneration;
        // Background: parsing + base64 only. Model objects (brushes, decorations) are Avalonia
        // thread-affine and must be created here on the UI thread, or the compositor crashes on
        // first render ("the calling thread cannot access this object").
        var (dto, pool) = await Task.Run(() => Formatters.DocumentSerializer.ParseJson(json));
        Formatters.DocumentSerializer.EnsureDocumentShape(dto); // not a document of this library -> JsonException (see LoadJson)
        if (gen != _documentLoadGeneration) return;
        LoadDocument(Formatters.DocumentSerializer.FromDto(dto, pool));
    }

    /// <summary>Writes the document to <paramref name="destination"/> as a <c>.flow</c> package
    /// (ZIP: document.json + raw image entries, no base64 overhead) on a background thread. The DTO
    /// is built on the calling thread (snapshot + thread-affine brush reads), like <see cref="ToJsonAsync"/>;
    /// only the zip writing runs in the background.</summary>
    public Task SavePackageAsync(System.IO.Stream destination)
    {
        var (dto, images) = Formatters.DocumentSerializer.BuildDto(Document ?? new FlowDocument());
        return Task.Run(() => Formatters.DocumentPackage.WriteDto(dto, images, destination));
    }

    /// <summary>Reads a <c>.flow</c> package from <paramref name="source"/> on a background thread
    /// (image decoding is already deferred to first render), then swaps the document in. Call (and
    /// await) from the UI thread.</summary>
    /// <exception cref="System.IO.InvalidDataException"><paramref name="source"/> is not a readable
    /// <c>.flow</c> package; surfaces from the await. See <see cref="LoadJson"/>.</exception>
    /// <exception cref="System.Text.Json.JsonException">The package's document is not valid JSON.</exception>
    public async Task LoadPackageAsync(System.IO.Stream source)
    {
        int gen = ++_documentLoadGeneration;
        // Background: zip/JSON parsing + byte extraction only; model built on the UI thread
        // (model brushes/decorations are thread-affine — see LoadJsonAsync).
        var (dto, pool) = await Task.Run(() => Formatters.DocumentPackage.ReadPackage(source));
        Formatters.DocumentSerializer.EnsureDocumentShape(dto); // a package whose document.json is not ours (see LoadJson)
        if (gen != _documentLoadGeneration) return;
        LoadDocument(Formatters.DocumentSerializer.FromDto(dto, pool));
    }

    /// <summary>Clears the document to a single empty paragraph.</summary>
    public void Clear() => LoadDocument(new FlowDocument());

    /// <summary>The document's text content as plain text (paragraphs/cells separated by the platform
    /// newline — CRLF on Windows — so the result shows real line breaks when written to a file or pasted
    /// into a native text control; soft '\n' breaks inside a paragraph are normalized too).
    /// Used for accessibility and quick text extraction.</summary>
    public string GetPlainText()
    {
        if (Document == null) return "";
        var sb = new System.Text.StringBuilder();
        // `first` (not sb.Length): a leading empty paragraph must still place a separator before the
        // next one — checking the buffer length conflated "first paragraph" with "buffer empty" and
        // dropped leading blank lines.
        bool first = true;
        // Every paragraph in document order at ANY depth. The walk used to descend exactly one level
        // (top-level paragraphs + a cell's own paragraphs), so text inside a nested table or an inline
        // table was dropped entirely — including from the accessibility peer, which reads this.
        foreach (var p in GetAllParagraphsInOrder())
        {
            if (!first) sb.Append('\n');
            first = false;
            sb.Append(BuildPlain(p));
        }
        // LF-only renders as a single line in many Windows consumers; normalize every break (paragraph
        // separators above + soft '\n' from BuildPlain) to the platform newline.
        return sb.ToString().ReplaceLineEndings();
    }

    /// <summary>Tells the editor that the host changed <see cref="Document"/> in place — added, removed or edited
    /// blocks, inlines or run text — rather than through the editor's own commands. The model raises no change
    /// notifications, so call this after such an edit and before the user goes on editing. Without it the caret can
    /// keep pointing at a removed paragraph (what the user types next is lost), Enter in an added paragraph becomes a
    /// line break, and a table added at the end has no paragraph after it to type into.
    /// <para>The caret and selection stay where they were if their paragraph is still in the document, and go to the
    /// end of the document otherwise. Undo history is kept, but the host's edit is not an undo step of its own:
    /// undoing an edit made before it restores the document as it was then, without the host's edit.</para></summary>
    public void NotifyDocumentChanged()
    {
        if (Document == null) return;
        // What assigning a document runs (see OnPropertyChanged), minus what only a new document needs.
        NormalizeTableSpans(Document.Blocks);
        NormalizeLineBreaks(Document);
        UpdateParents(Document);
        // The heights are asked for by content, so a paragraph the host left alone keeps its own; the layouts go, since a
        // brush recoloured in place shows in no signature.
        ClearLayoutCaches(carryHeights: true);
        ResetInteractionState(); // a selected block or picture, a drag, a cell mark: any may have been removed

        var paras = GetAllParagraphsInOrder();
        var live = new System.Collections.Generic.HashSet<Paragraph>(paras);
        TextPointer? Keep(TextPointer tp) => tp.Paragraph != null && live.Contains(tp.Paragraph)
            ? new TextPointer(tp.Paragraph, System.Math.Clamp(tp.Offset, 0, GetParagraphLength(tp.Paragraph)))
            : null;
        var caret = Keep(_caretPosition);
        TextPointer? start = Keep(_selectionStart), end = Keep(_selectionEnd);
        if (caret == null)
        {
            var last = paras.LastOrDefault();
            caret = new TextPointer(last, last != null ? GetParagraphLength(last) : 0);
        }
        _caretPosition = caret;
        if (start == null || end == null) CollapseSelectionToCaret();
        else { _selectionStart = start; _selectionEnd = end; }

        // End a coalescing run, so the next keystroke checkpoints a document that has the host's edit in it.
        _editRun = EditRunKind.None;
        _editRunRearm = EditRunKind.None;
        MarkTextChanged();
        InvalidateVisual();
        NotifyStatus();
    }

    /// <summary>True if there is an edit to undo.</summary>
    public bool CanUndo => _undoManager.CanUndo;

    /// <summary>True if there is an undone edit to redo.</summary>
    public bool CanRedo => _undoManager.CanRedo;

    // Swaps in a new document and resets caret/selection/undo to a clean state. Shared by Load*/Clear.
    // internal, not private, so the toolbar's file-open path can load an already-parsed document: it has
    // to parse first to report WHY a damaged file was rejected, and assigning the Document property
    // directly would skip the undo reset and leave the previous file's history undoable into the new one.
    internal void LoadDocument(FlowDocument doc)
    {
        _documentLoadGeneration++;
        Document = doc; // OnPropertyChanged runs UpdateParents/NormalizeBlocks + raises DocumentChanged
        var first = GetAllParagraphsInOrder().FirstOrDefault();
        _caretPosition = new TextPointer(first, 0);
        CollapseSelectionToCaret();
        StartNewHistory();
        MarkSaved(); // freshly loaded content is the baseline, not a pending modification
        NotifyStatus(); // the assignment reported before the caret was here
        InvalidateVisual();
    }

    // Replaces the whole content with plain lines, as an edit: undoable, "modified", and the text as given. It went through
    // LoadHtml — a load, which clears the undo history and the modified flag, and HTML folds runs of spaces and tabs.
    internal void AutomationSetText(string value)
    {
        if (IsReadOnly) return;
        if (Document == null) Document = new FlowDocument();
        PushUndo();
        _caretBlock = null; _selectedBlock = null; _selectedInline = null; _selectedInlineTable = null; _cellBlockMark = null;
        Document.Blocks.Clear();
        Paragraph? last = null;
        foreach (var line in NormalizeLineBreaks(value).Split('\n'))
        {
            last = new Paragraph { Inlines = { new Run { Text = line } } };
            Document.Blocks.Add(last);
        }
        UpdateParents(Document);
        MarkTextChanged();
        _caretPosition = new TextPointer(last, GetParagraphLength(last!));
        CollapseSelectionToCaret();
        ResetCaretBlink();
    }

    /// <summary>Parses an HTML fragment and inserts the resulting blocks at the caret position.</summary>
    public void InsertHtml(string html)
    {
        if (Document == null || IsReadOnly || string.IsNullOrEmpty(html)) return;
        InsertDocument(Formatters.HtmlDocumentFormatter.ParseHtml(html, AllowImages && AllowLocalFileImages, AllowImages && AllowRemoteImagesOnPaste, allowTempFileImages: false),
            fromWeb: true);
    }

    /// <summary>Inserts a document in the library's JSON format (see <see cref="ToJson"/>) at the caret position, in place of
    /// the selection, as one undo step.</summary>
    /// <remarks>A document of a single paragraph goes into the caret's line as text and leaves its paragraph format behind;
    /// only its tab stops come along, when it has a tab and that line was empty and had no stops of its own.</remarks>
    /// <exception cref="System.Text.Json.JsonException"><paramref name="json"/> is not a document in that format, as for
    /// <see cref="LoadJson"/>. Nothing has changed then.</exception>
    public void InsertJson(string json)
    {
        if (Document == null || IsReadOnly || string.IsNullOrEmpty(json)) return;
        var incoming = Formatters.DocumentSerializer.DeserializeDocument(json);
        EnsureCaret();
        InsertDocument(incoming, fromWeb: false);
    }

    private void InsertDocument(FlowDocument incoming, bool fromWeb)
    {
        // Inserting is subject to AllowImages/AllowTables (see AdaptToCapabilities); LoadHtml and LoadJson, which open
        // a document rather than inserting into one, are not.
        var parsed = AdaptToCapabilities(incoming, out bool emptied);
        if (parsed.Blocks.Count == 0 || emptied) return;
        // One empty paragraph is nothing to put in the line the caret is in.
        if (parsed.Blocks is [Paragraph blank] && IsBlank(blank) && SelectionDeleteIsNoOp()) return;
        PushUndo();
        DismissBlockCaret();
        LetGoOfHeldObject();
        InsertParsedDocument(fromWeb ? FitWebTables(parsed) : parsed);
        if (parsed.Blocks is [Paragraph line]) TakeTabStops(line, line.TabStops);
        ResetCaretBlink(); // remeasure and report the caret, as a paste does
    }
}

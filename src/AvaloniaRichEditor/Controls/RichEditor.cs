using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

using System.Threading.Tasks;
using System.Collections.Generic;

/// <summary>A from-scratch rich text editor built on Avalonia's <c>TextLayout</c> engine.
/// Supports inline formatting, paragraphs, lists, tables (merged cells, nested and inline tables),
/// images, HTML/JSON/RTF/<c>.flow</c> import-export, PDF and printing, pagination, find/replace,
/// undo/redo and CJK IME. What the user may do is set by <see cref="IsReadOnly"/> and the
/// <c>Allow*</c> feature flags.</summary>
public partial class RichEditor : Control
{

    internal DispatcherTimer _caretTimer;
    internal UndoManager _undoManager;
    internal bool _isCaretVisible;
    internal TextPointer _caretPosition = new TextPointer(null, 0);
    internal TextPointer _selectionStart = new TextPointer(null, 0);
    internal TextPointer _selectionEnd = new TextPointer(null, 0);
    // The one pointer gesture in progress: drag-select, a resize, an object or text drag (PointerGesture).
    internal readonly PointerGesture _gesture = new();
    internal Point _lastCaretPoint;
    internal double _lastCaretHeight = 20; // line height at the caret (tall on lines with inline images)
    private double _lastCaretLineTop; // of the caret's line, for the page it is on (MapCaretToView)
    internal Block? _selectedBlock; // a block (image/table) selected by clicking it (deletable with Del/Backspace)
    // A "block caret" sits before/after an image/table: Space/Tab indent it, Backspace outdents/deletes,
    // arrows step before -> (table cells) -> after -> next text. Set by clicking or arrow navigation.
    internal Block? _caretBlock;
    internal bool _caretBlockAfter; // false = caret before the block, true = caret after it

    // Internal rich clipboard: preserves run formatting AND inline images for copy/paste within the app.
    // The plain text put on the system clipboard is mirrored here; on paste we use the rich
    // version only when the system clipboard text still matches what we copied.
    internal static List<Inline>? _internalClipboard;
    private static string? _internalClipboardText;
    // When the copied selection spans whole tables/images or multiple top-level blocks, we also
    // keep cloned block structure so paste can rebuild tables instead of flattening to text.
    internal static List<Block>? _internalClipboardBlocks;
    // The tab stops of the one paragraph _internalClipboard was copied from.
    private static IReadOnlyList<TabStop>? _internalClipboardTabStops;

    // Resizing state
    internal List<(Avalonia.Rect rect, TableBlock tb, int colIndex)> _columnBoundaries = new();
    private int _resizingColumnIndex;
    private double _initialMouseX;
    private double _initialColumnWidth;
    private double _initialNextColumnWidth;
    private bool _resizingLastColumn;

    // Row resize state (mirrors column resize; dragging a row's bottom edge sets its min height).
    internal List<(Avalonia.Rect rect, TableBlock tb, int rowIndex, double height)> _rowBoundaries = new();
    private int _resizingRowIndex;
    private double _initialMouseY;
    private double _initialRowHeight;

    // A ONE-cell block — F5, the menu's "셀 선택", a one-cell table selected whole (`whole`), Shift+arrow shrinking
    // back to the anchor. Two selection endpoints in one cell are otherwise a text selection, so this is a
    // marker: the cell plus the exact _selectionStart/_selectionEnd objects the block was made with, live only
    // while those very objects are the selection and still span the cell (MarkedCell). Any caret move or
    // selection change builds new pointers, so the block ends by itself, and a later selection of the same range
    // cannot revive it. A block of several cells needs no state: it is derived from the two endpoints
    // (SelectedCellRange). This replaced a cell-selection MODE flag (unified with the WinUI port, 2026-09-13):
    // every entry point had to reset it, and Shift+arrow across cells turned it off while the renderer still
    // filled the block — Delete then removed characters under a painted cell block (measured). The mode's
    // sticky clicks (a click after a cross-cell drag selected a cell, a double-click to edit) went with it.
    internal (TableCell cell, TextPointer s, TextPointer e, bool whole)? _cellBlockMark;

    // Image resize state. The handle carries the size the image was DRAWN at, not just the block: inside
    // a table cell a picture is scaled down to fit the cell (CellImageSize), so the declared Width can be
    // several times the width the handle sits at. Seeding the drag from the declared size made a drag of
    // a few dozen px land inside the range that still clamps to the same drawn width — the handle looked
    // dead. The drag is relative to what the user can see.
    internal List<(Avalonia.Rect rect, ImageBlock img, double drawnW, double drawnH, ResizeGrip grip)> _imageHandles = new();

    /// <summary>A selected picture's handles: the corner keeps its proportions (as it always did), the middle
    /// of the right edge changes only the width and the middle of the bottom edge only the height — Word's
    /// arrangement, and the only way to change a picture's proportions without a file. From the WinUI port
    /// (2026-09-19). The corner is recorded first, so where the grab areas overlap on a small picture the
    /// press and the cursor (both take the first match) find the corner.</summary>
    internal enum ResizeGrip { Corner, Right, Bottom }

    // The three handles of a picture drawn at `pic`: the visible knob of `knob` px and the grab area around it.
    private static IEnumerable<(Avalonia.Rect knob, Avalonia.Rect grab, ResizeGrip grip)> PictureHandles(Avalonia.Rect pic, double knob)
    {
        const double grab = 18;
        foreach (var (x, y, g) in new[] { (pic.Right, pic.Bottom, ResizeGrip.Corner),
                                          (pic.Right, pic.Y + pic.Height / 2, ResizeGrip.Right),
                                          (pic.X + pic.Width / 2, pic.Bottom, ResizeGrip.Bottom) })
            yield return (new Avalonia.Rect(x - knob / 2, y - knob / 2, knob, knob), new Avalonia.Rect(x - grab / 2, y - grab / 2, grab, grab), g);
    }
    // Rendered rects of block images inside table cells (P4-2b), so a click can select one (top-level
    // block images are found via GetBlockAtPoint; cell images need this registry, like inline images).
    internal List<(Avalonia.Rect rect, ImageBlock img)> _cellImageRects = new();
    // Rendered grid rects of NESTED tables — inline ones and ones inside table cells, drawn by DrawNestedTable;
    // their document position is known only while they are drawn — so a hover or a click can find such a
    // table's border (NestedTableBorderAtPoint). Top-level tables are found from the block layout instead.
    internal List<(Avalonia.Rect rect, TableBlock tb)> _nestedTableRects = new();
    private double _initialImageWidth;
    private double _initialImageHeight;
    private double _initialImageMouseX;
    private double _initialImageMouseY;
    private double _imageAspect;
    private ResizeGrip _resizeGrip;

    // Inline-image selection + resize (mirrors the block-image handle pattern). The on-screen rect
    // of every visible inline image is rebuilt each Render pass for click hit-testing; the resize
    // handle exists only for the selected image. Initial size/aspect state above is shared.
    private readonly List<(Avalonia.Rect rect, Paragraph p, InlineImage img)> _inlineImageRects = new();
    internal readonly List<(Avalonia.Rect rect, Paragraph p, InlineImage img, ResizeGrip grip)> _inlineHandles = new();
    internal (Paragraph p, InlineImage img)? _selectedInline;
    // An inline table selected as an object — its border clicked or right-clicked, a drop — as the WinUI control's
    // _selectedInlineTable. It was selected whole as text, and a key typed then emptied its cells (2026-11-09).
    internal (Paragraph host, InlineTable it)? _selectedInlineTable;

    /// <inheritdoc cref="Document"/>
    public static readonly StyledProperty<FlowDocument?> DocumentProperty =
        AvaloniaProperty.Register<RichEditor, FlowDocument?>(nameof(Document));

    /// <summary>The document model being edited. Assigning a new instance replaces the document
    /// and fires <see cref="DocumentChanged"/>.</summary>
    public FlowDocument? Document
    {
        get => GetValue(DocumentProperty);
        set => SetValue(DocumentProperty, value);
    }

    /// <inheritdoc cref="IsReadOnly"/>
    public static readonly StyledProperty<bool> IsReadOnlyProperty =
        AvaloniaProperty.Register<RichEditor, bool>(nameof(IsReadOnly));

    /// <summary>When <see langword="true"/>, the editor is a viewer: text input, edits, paste, and resizing
    /// are blocked; selection and copy still work, and the caret is hidden (blink, IME, and undo history are
    /// disabled too). Combine with the <see cref="AllowImages"/>/<see cref="AllowTables"/>/etc. flags to
    /// express capability — there is no bundled mode preset.</summary>
    public bool IsReadOnly
    {
        get => GetValue(IsReadOnlyProperty);
        set => SetValue(IsReadOnlyProperty, value);
    }

    /// <inheritdoc cref="ShowTableGuides"/>
    public static readonly StyledProperty<bool> ShowTableGuidesProperty =
        AvaloniaProperty.Register<RichEditor, bool>(nameof(ShowTableGuides), true);

    /// <summary>Whether a table without lines (<see cref="TableBlock.HasBorders"/> false) shows where its cells are, as a
    /// pale dotted guide, while it is edited. On screen only, never in print or PDF, and not while
    /// <see cref="IsReadOnly"/>: a viewer shows what will be printed. A setting of the control, so nothing is saved.
    /// Default: true.</summary>
    public bool ShowTableGuides
    {
        get => GetValue(ShowTableGuidesProperty);
        set => SetValue(ShowTableGuidesProperty, value);
    }

    /// <inheritdoc cref="SelectionBrush"/>
    // Immutable, like the static pens in the render file: a plain SolidColorBrush is an AvaloniaObject
    // and takes the thread affinity of whoever runs this static initializer. As a PROPERTY DEFAULT that
    // is one object shared by every editor in the process, so a second UI thread painting a selection
    // hit "the calling thread cannot access this object" — the same rule the document model follows.
    public static readonly StyledProperty<IBrush> SelectionBrushProperty =
        AvaloniaProperty.Register<RichEditor, IBrush>(
            nameof(SelectionBrush), new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb(80, 0, 120, 215)));

    /// <summary>Fill brush for the text/cell selection highlight.</summary>
    public IBrush SelectionBrush
    {
        get => GetValue(SelectionBrushProperty);
        set => SetValue(SelectionBrushProperty, value);
    }

    /// <inheritdoc cref="CaretBrush"/>
    public static readonly StyledProperty<IBrush> CaretBrushProperty =
        AvaloniaProperty.Register<RichEditor, IBrush>(nameof(CaretBrush), Brushes.Black);

    /// <summary>Brush for the blinking text caret. Until one is set the caret has the colour of text with none of its own
    /// (<see cref="DefaultForeground"/>, black on white paper).</summary>
    public IBrush CaretBrush
    {
        get => GetValue(CaretBrushProperty);
        set => SetValue(CaretBrushProperty, value);
    }

    /// <inheritdoc cref="CanvasBackground"/>
    public static readonly StyledProperty<IBrush?> CanvasBackgroundProperty =
        AvaloniaProperty.Register<RichEditor, IBrush?>(nameof(CanvasBackground));

    /// <summary>Background of the editing canvas in continuous mode. Default <see langword="null"/> = transparent (the
    /// host's background shows through). Where page view draws its grey desk and white paper, they cover it.</summary>
    public IBrush? CanvasBackground
    {
        get => GetValue(CanvasBackgroundProperty);
        set => SetValue(CanvasBackgroundProperty, value);
    }

    /// <inheritdoc cref="ShowCaretWhenReadOnly"/>
    public static readonly StyledProperty<bool> ShowCaretWhenReadOnlyProperty =
        AvaloniaProperty.Register<RichEditor, bool>(nameof(ShowCaretWhenReadOnly));

    /// <summary>Whether a read-only editor still draws the caret. Default <see langword="false"/>.
    /// <para>A viewer has no caret by default: a caret says "you can type here", and browsers and PDF readers show
    /// none. Turn this on for a document reader whose users move by keyboard — arrows, Shift+arrows, Home/End,
    /// PageUp/Down and Ctrl+F all work read-only, and without a caret there is no way to see where they land. The
    /// read-only caret does not blink: a still line reads as a position, a blinking one as a field to type in.</para></summary>
    public bool ShowCaretWhenReadOnly
    {
        get => GetValue(ShowCaretWhenReadOnlyProperty);
        set => SetValue(ShowCaretWhenReadOnlyProperty, value);
    }

    // The OS default UI font (Windows message font, e.g. "맑은 고딕" on Korean Windows) so
    // unstyled documents look native rather than using the app's Avalonia font (often Inter).
    // Platforms without the query keep Avalonia's default.
    private static FontFamily SystemDefaultFontFamily() =>
        SystemFontInfo.MessageFontFaceName() is { } name ? new FontFamily(name) : FontFamily.Default;

    /// <inheritdoc cref="DefaultFontFamily"/>
    public static readonly StyledProperty<FontFamily> DefaultFontFamilyProperty =
        AvaloniaProperty.Register<RichEditor, FontFamily>(
            nameof(DefaultFontFamily), SystemDefaultFontFamily());

    /// <summary>Font family used for runs that don't specify one. Defaults to the OS UI font
    /// (e.g. 맑은 고딕 on Korean Windows); assign to override.</summary>
    public FontFamily DefaultFontFamily
    {
        get => GetValue(DefaultFontFamilyProperty);
        set => SetValue(DefaultFontFamilyProperty, value);
    }

    /// <inheritdoc cref="DefaultFontSize"/>
    public static readonly StyledProperty<double> DefaultFontSizeProperty =
        AvaloniaProperty.Register<RichEditor, double>(nameof(DefaultFontSize), BodyFontSizePt,
            coerce: (_, v) => double.IsFinite(v) && v > 0 ? v : BodyFontSizePt); // text of size 0 cannot be laid out: it threw

    /// <summary>Font size in points (pt) for text with no size of its own (<see cref="Run.FontSize"/> of 0) and for
    /// paragraphs that hold no <see cref="Run"/>. Default: 10.
    /// <para>It is not the size new text gets: whatever is typed, inserted, pasted or loaded carries a size of its own,
    /// 10 pt when nothing else says, and this does not change it. <see cref="SetFontSize"/> does. Clear Formatting, and
    /// turning a heading back into body text, write this size into the text.</para></summary>
    public double DefaultFontSize
    {
        get => GetValue(DefaultFontSizeProperty);
        set => SetValue(DefaultFontSizeProperty, value);
    }

    /// <inheritdoc cref="DefaultForeground"/>
    public static readonly StyledProperty<IBrush> DefaultForegroundProperty =
        AvaloniaProperty.Register<RichEditor, IBrush>(
            nameof(DefaultForeground),
            new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Colors.Black));

    /// <summary>Foreground brush used for runs that don't specify one (and for list markers that follow
    /// them). A dark-theme host sets this to a light brush. Default: black. Text on white paper — page view with page
    /// boundaries, printing, PDF — is black regardless, like a word processor's automatic colour.</summary>
    public IBrush DefaultForeground
    {
        get => GetValue(DefaultForegroundProperty);
        set => SetValue(DefaultForegroundProperty, value);
    }

    // The colour of "automatic" text (no Foreground of its own): DefaultForeground on the host's canvas, black on the
    // white paper — a dark-theme host's light grey drew faint text on the page view's paper and in print (2026-11-09,
    // as the WinUI control).
    internal IBrush AutoForeground => _onPaper || PagedChrome ? Brushes.Black : DefaultForeground;

    // With no brush set for it the caret is automatic text's colour: black, it was not to be seen on a dark canvas.
    private IBrush DrawnCaretBrush => IsSet(CaretBrushProperty) ? CaretBrush : AutoForeground;
    private bool _onPaper; // set while a print page (bitmap, PDF, print dialog) is drawn

    // Cached system font list. The OS reports family names localized to the UI language (e.g.
    // "맑은 고딕" on Korean Windows), and those names resolve back through the same font manager,
    // so they are used as-is for both display and application.
    private static IReadOnlyList<string>? _systemFontChoices;

    private static IReadOnlyList<string> SystemFontChoices()
    {
        if (_systemFontChoices != null) return _systemFontChoices;
        var names = new List<string>();
        foreach (var f in FontManager.Current.SystemFonts) names.Add(f.Name);
        names.Sort(StringComparer.Create(System.Globalization.CultureInfo.CurrentUICulture, ignoreCase: true));
        // Platforms without font enumeration (e.g. headless): widely-available fallback families.
        if (names.Count == 0)
            names.AddRange(new[] { "Arial", "Times New Roman", "Courier New", "Verdana", "Georgia" });
        return _systemFontChoices = names;
    }

    /// <inheritdoc cref="FontFamilyChoices"/>
    public static readonly StyledProperty<IReadOnlyList<string>> FontFamilyChoicesProperty =
        AvaloniaProperty.Register<RichEditor, IReadOnlyList<string>>(
            nameof(FontFamilyChoices), Array.Empty<string>());

    /// <summary>Font families offered in the <see cref="RichEditorToolbar"/>'s font box. Defaults to the installed system fonts, sorted for —
    /// and with names localized by — the OS UI language; assign a non-empty list to curate.</summary>
    public IReadOnlyList<string> FontFamilyChoices
    {
        get
        {
            var v = GetValue(FontFamilyChoicesProperty);
            return v.Count > 0 ? v : SystemFontChoices();
        }
        set => SetValue(FontFamilyChoicesProperty, value);
    }

    static RichEditor()
    {
        AffectsRender<RichEditor>(DocumentProperty, SelectionBrushProperty, CaretBrushProperty, DefaultForegroundProperty,
            CanvasBackgroundProperty, ShowTableGuidesProperty);
        // ReadOnly drives the caret/IME/undo optimization. See RichEditor.Modes.cs.
        IsReadOnlyProperty.Changed.AddClassHandler<RichEditor>((x, e) => x.OnReadOnlyChanged(e.GetNewValue<bool>()));
    }

    private readonly RtbInputMethodClient _imClient;
    internal string? _preeditText; // IME composition text shown inline at the caret while composing.

    // Per-paragraph TextLayout cache. Building a TextLayout shapes/line-breaks text (the most expensive
    // step), and Render + every hit-test would otherwise rebuild the paragraphs they touch each frame —
    // crippling for the 2 Hz caret blink. Keyed by paragraph; reused while the paragraph's content
    // signature and wrap width are unchanged.
    //
    // It holds what was DRAWN or hit-tested, not the document. Measure, pagination and every walk that only
    // advances past a paragraph read its height from _heightCache instead. They used to take the layout, so
    // the cache held one for every paragraph: measured 2026-09-28 (Tests.Render LayoutCacheProbe, real Skia)
    // ~28–39 KB each, 6–9x the document model — 8,000 paragraphs, 236–306 MB of managed heap. And a render
    // trims it back to the LayoutKeep most recently used (TrimLayoutCache), or scrolling to the end would
    // fill it all over again.
    internal sealed class LayoutEntry(long sig, double width, IBrush auto, Avalonia.Media.TextFormatting.TextLayout layout)
    {
        public readonly long Sig = sig; public readonly double Width = width;
        public readonly IBrush Auto = auto; // the AutoForeground baked in — the screen's and the paper's differ
        public readonly Avalonia.Media.TextFormatting.TextLayout Layout = layout;
        public long Stamp; // last use, for TrimLayoutCache
    }
    internal readonly Dictionary<Paragraph, LayoutEntry> _layoutCache = new();
    private long _layoutStamp;

    // A paragraph's height at a wrap width — exactly BuildTextLayout(p, width).Height, under the same
    // signature and trusted-pass rules — and, once pagination asks, where its lines end. Weak-keyed: a
    // paragraph an edit removes takes its entry with it (the layout cache needed a prune for that).
    private sealed class HeightEntry(long sig, double width, double height)
    {
        public readonly long Sig = sig; public readonly double Width = width; public readonly double Height = height;
        public double[]? LineBottoms; // filled lazily by LineBottoms()
    }
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Paragraph, HeightEntry> _heightCache = new();

    // The heights known before undo or redo swapped another copy of the document in (or a host changed it in place), by
    // signature and width, which are all a height depends on. The copy's paragraphs are new objects, so none has an entry
    // of its own and every one was shaped again to be measured: undoing one letter in 8,000 paragraphs took 1.1 s
    // (round 37). Until the next measure, which takes from here what it needs.
    private Dictionary<(long Sig, double Width), HeightEntry>? _carriedHeights;

    // Kept after a render; the slack keeps the trim from sorting on every frame.
    private const int LayoutKeep = 256, LayoutTrimSlack = 128;

    // When set, BuildTextLayout trusts a same-width cache entry without recomputing ParagraphSig.
    // Only enabled for passes that provably don't mutate content (caret blink / scroll repaint via
    // Render, and pointer-hover hit-testing), so the per-frame full-document text hashing is skipped.
    // Edits clear it (Render reads _textChangedPending; hover runs synchronously), so it can't serve
    // a stale layout for changed content.
    internal bool _trustLayoutCache;

    // Per-table geometry cache (mirrors _layoutCache for tables). LayoutTable allocates several arrays
    // + a list and measures every cell on each call, and it runs once per table in Measure, Render and
    // each hit-test. Keyed by table; reused while the table's position (startX/top) and content are
    // unchanged, gated by _trustLayoutCache like the paragraph cache so a trusted pass (blink/scroll/
    // hover) skips the recompute entirely. Edits run untrusted and refresh the entry.
    // `rowH` (the measured per-row heights) is kept alongside so a trusted pass at the SAME startX but a
    // different `top` — which happens every frame in page view, where pagination measures at continuous
    // y and render at per-page slice y — can rebuild only the y-positions/anchors instead of re-measuring
    // every cell (the expensive part, which depends on width/content, not on top).
    internal readonly Dictionary<TableBlock, (double startX, double top, double[] rowH, TableLayout layout)> _tableLayoutCache = new();

    private UndoManager NewUndoManager() => new(_displayImages.CachedFor);

    // An empty history has no run of typing going on. Left over from the document before, the run took the first text
    // typed in the new one for more of the same: no checkpoint, so it could not be undone (round 37).
    private void StartNewHistory()
    {
        _undoManager = NewUndoManager();
        _editRun = EditRunKind.None;
        _editRunRearm = EditRunKind.None;
    }

    /// <summary>Initializes a new <see cref="RichEditor"/> with a single empty paragraph and default settings.</summary>
    public RichEditor()
    {
        _undoManager = NewUndoManager();
        Focusable = true;
        Cursor = IbeamCursor;

        // Enable IME (Korean/Japanese/Chinese) composition by advertising a text-input client.
        _imClient = new RtbInputMethodClient(this);
        AddHandler(Avalonia.Input.InputElement.TextInputMethodClientRequestedEvent, OnTextInputMethodClientRequested);

        // Drag & drop images onto the editor.
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        // Ctrl let go mid-drag: the "+" copy mark follows it (RichEditor.DragBlock.cs). A handler, not an
        // OnKeyUp override — that would be new public surface.
        KeyUp += OnDragKeyUp;

        _caretTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _caretTimer.Tick += OnCaretTick;

        // An editor nobody gives a document starts with an empty one, as WPF's RichTextBox: with none there is no caret and
        // nothing to insert into. As a current value, so a style or a binding still sets the property; and not a change to save.
        SetCurrentValue(DocumentProperty, new FlowDocument());
        MarkSaved();
    }

    // Every table in the blocks — in cells (covered ones too) and inside inline tables — made consistent.
    private static void NormalizeTableSpans(IEnumerable<Block> blocks)
    {
        foreach (var b in blocks)
        {
            if (b is TableBlock tb)
            {
                tb.EnsureSpanConsistency();
                foreach (var row in tb.Cells)
                    foreach (var cell in row) NormalizeTableSpans(cell.Blocks);
            }
            else if (b is Paragraph p)
                foreach (var inl in p.Inlines)
                    if (inl is InlineTable it) NormalizeTableSpans(new Block[] { it.Table });
        }
    }

    /// <inheritdoc/>
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ShowCaretWhenReadOnlyProperty)
        {
            // Re-arm the caret's on-phase: switching to read-only cleared it, and in read-only no blink restarts it.
            _isCaretVisible = true;
            InvalidateVisual();
        }
        if (change.Property == DocumentProperty)
        {
            // Asked once: a DocumentChanged handler that puts another document in, during an undo, opens that one.
            bool history = _swappingHistoryState;
            _swappingHistoryState = false;
            ClearLayoutCaches(carryHeights: history);
            ResetInteractionState(); // selections/modes point into the document being replaced
            // A host's own model is trusted no more than a file: spans describing no grid crashed the editor or
            // hid cells (see TableBlock.EnsureSpanConsistency). Undo swaps in clones, consistent already.
            if (Document != null) NormalizeTableSpans(Document.Blocks);
            // Nor its line breaks: with a "\r\n" in a run the caret stopped between the two (round 37).
            if (Document != null && !history) NormalizeLineBreaks(Document);
            // A document from before heading formats lived on their runs (an older file, a host's own model) gets
            // them now, once — the flag rides along in undo snapshots and saved files, so text the user
            // un-bolded is never re-bolded. See HeadingStyle.Materialize.
            if (Document != null) HeadingStyle.Materialize(Document);
            if (Document != null) UpdateParents(Document);
            // The caret and the selection named paragraphs of the document being replaced: the next keys were typed
            // into that one (nothing appeared, nothing was saved) and Ctrl+C copied from it. They start the new
            // document, as after Load*. Undo and redo place theirs once the swap is done; an editor that had no caret
            // gets none.
            if (!history
                && (_caretPosition.Paragraph != null || _selectionStart.Paragraph != null || _selectionEnd.Paragraph != null))
            {
                _caretPosition = new TextPointer(Document == null ? null : GetAllParagraphsInOrder().FirstOrDefault(), 0);
                CollapseSelectionToCaret();
            }
            // Before DocumentChanged goes out: its handler saw the caret in the document undo had just taken away, and what it
            // typed there was lost (round 37).
            if (history && Document != null)
            {
                _caretPosition = _undoManager.GetPointerFromGlobalIndex(Document, _historyState.CaretGlobalIndex);
                _caretPosition.Offset = _historyState.CaretOffset;
                CollapseSelectionToCaret();
            }
            // A new document starts a new history. Undo and redo swap documents through this property too, and
            // only those keep it: a host that opened a file by assigning it left the previous file's edits
            // undoable, so Ctrl+Z brought the OLD file back into the new one, for the next save to write (round 35).
            if (!history)
            {
                _documentLoadGeneration++;
                StartNewHistory();
            }
            SyncPageSetupOnDocumentChanged(); // apply the loaded doc's page setup to the page properties
            _textChangedPending = true; // wholesale content swap
            SetModified(true);          // a raw Document assignment is a change; Load*/Clear reset it below
            UpdateIsDocumentEmpty();    // at once: the new document is complete (undo/redo swap through here too)
            DocumentChanged?.Invoke(this, EventArgs.Empty);
            // The caret is in another document: the toolbar went on showing the format of the one before it until the
            // caret moved. Undo and redo report once their caret is placed.
            if (!history) { DocumentOpened?.Invoke(); NotifyStatus(); }
            InvalidateMeasure();
            InvalidateVisual();
        }
        if (change.Property == DefaultFontFamilyProperty || change.Property == DefaultFontSizeProperty ||
            change.Property == DefaultForegroundProperty)
        {
            ClearLayoutCaches(); // default font feeds the cached layouts (and heights)
            InvalidateMeasure();
            InvalidateVisual();
        }
        AskForTheReadingPlace(change);
        if (change.Property == ViewModeProperty)
        {
            _pageBreaks = null;  // a view change, not a page-setup change: nothing is recorded or captured
            ClearLayoutCaches(); // shaped at the other mode's width
            InvalidateMeasure();
            InvalidateVisual();
        }
        // The other half of CoercePageMargin's refusal: a margin is usable only for a paper, and the paper changes too.
        // 80 mm margins fit A4 and leave A5 a text column of negative width. The margins then become the default, as a
        // file holding such a pair reads. A setup being applied (a load, undo) sets its own margins after the paper.
        if (change.Property == PageSizeProperty || change.Property == PageOrientationProperty)
        {
            var (paperW, paperH) = PageSetup.PaperMillimetres(PageSize, PageOrientation);
            if (!PageSetup.IsUsableMargin(PageMargin, paperW, paperH))
            {
                _changingPaper = true;
                try { PageMargin = PageSetup.DefaultMargin; }
                finally { _changingPaper = false; }
            }
        }
        if (change.Property == PageSizeProperty || change.Property == ShowPageBoundariesProperty
            || change.Property == PageOrientationProperty || change.Property == PageMarginProperty)
        {
            RecordHostPageSetup(change.Property); // a page property set by code is the host's default (see there)
            CapturePageSetupToDocument(); // persist the page change into the document model
            _pageBreaks = null;   // wrap width / paper changes between modes -> stale break positions
            ClearLayoutCaches(); // cached layouts were shaped at the other mode's width
            InvalidateMeasure();
            InvalidateVisual();
        }
        if (change.Property == PageHeaderProperty || change.Property == PageFooterProperty
            || change.Property == ShowPageNumbersProperty)
        {
            RecordHostPageSetup(change.Property); // a page property set by code is the host's default (see there)
            CapturePageSetupToDocument(); // persist the page change into the document model
            InvalidateVisual(); // margin-band chrome only — pagination is unaffected
        }
        if (change.Property == IsFocusedProperty)
        {
            if (IsFocused)
            {
                _isCaretVisible = true;
                // A viewer's caret does not blink (ShowCaretWhenReadOnly), and with none drawn nothing need repaint —
                // focus started the timer in either mode (1.4.0 audit). As ResetCaretBlink.
                if (!IsReadOnly) _caretTimer.Start();
            }
            else
            {
                _caretTimer.Stop();
                _isCaretVisible = false;
            }
            InvalidateVisual();
        }
    }

    // Drops every piece of interaction state that names a block of the CURRENT document: the block
    // selection, the block caret, the selected inline image, cell-selection mode and any drag in
    // progress. Without this a document swap left them pointing into the document just replaced —
    // which both keeps that whole tree alive for as long as the editor lives, and leaves commands
    // acting on blocks that are no longer in the tree (Delete pushed an undo checkpoint and flipped
    // IsModified for a block it could not find).
    // Cancels every in-flight modal/drag/resize/menu interaction. Shared by ResetInteractionState (document
    // swap) and OnReadOnlyChanged(true) so all interactive flags stay in one place and cannot drift apart.
    private void CancelAllInteractiveModes()
    {
        CancelTableDraw();
        CancelFormatPainter();
        CancelObjectDrag();
        CancelTextDrag();
        // A resize. A drag-select goes on: a viewer selects too (ResetInteractionState ends it with the document).
        if (!_gesture.IsSelecting) _gesture.Reset();
        _preeditText = null;
        CloseOpenContextMenu();
    }

    private void ResetInteractionState()
    {
        _selectedBlock = null;
        _caretBlock = null;
        _caretBlockAfter = false;
        _selectedInline = null;
        _selectedInlineTable = null;
        _cellBlockMark = null; // it holds a cell of the document being replaced
        _pendingCaretStyles = null;
        CancelAllInteractiveModes();
        _gesture.Reset(); // after: the drags end theirs in CancelAllInteractiveModes, cursor and repaint too

        // Registries rebuilt on the next render; clearing them now releases the old blocks immediately.
        _columnBoundaries.Clear();
        _rowBoundaries.Clear();
        _imageHandles.Clear();
        _cellImageRects.Clear();
        _nestedTableRects.Clear();
        _inlineImageRects.Clear();
        _inlineHandles.Clear();
        _caretBar = null; // where the caret was in the one before
    }

    // A document replaced the one before it — not undo or redo, which DocumentChanged reports as well.
    internal event Action? DocumentOpened;

    // Set while undo/redo swaps a snapshot in, so the Document change keeps the history (see OnPropertyChanged).
    private bool _swappingHistoryState;

    private UndoState _historyState;

    private void SwapInHistoryState(UndoState state)
    {
        _swappingHistoryState = true;
        _historyState = state;
        try { Document = state.Document; }
        finally { _swappingHistoryState = false; _historyState = default; }
    }

    private void DoUndo() => ApplyHistory(redo: false);

    private void DoRedo() => ApplyHistory(redo: true);

    // Undo and redo differ only in which stack they take from (they were two copies of this).
    private void ApplyHistory(bool redo)
    {
        if (Document == null) return;
        var state = redo ? _undoManager.Redo(Document, _caretPosition) : _undoManager.Undo(Document, _caretPosition);
        if (state == null) return;
        _editRun = EditRunKind.None;
        CancelObjectDrag();
        CancelTextDrag();
        SwapInHistoryState(state.Value); // and its caret
        if (!ReferenceEquals(Document, state.Value.Document)) return; // a DocumentChanged handler opened another one
        MarkTextChanged();
        _bringCaretIntoView = true; // the undone edit may be off screen: follow it there, as typing does
        InvalidateVisual();
        NotifyStatus();
    }

    // A click (or right-click) on a block picture selects it where it is — under the pointer, on screen — and leaves the
    // caret where it was. ResetCaretBlink's caret scroll then carried the view to that caret, off-screen as often as not:
    // clicking a picture sent the view elsewhere (2026-11-08). The caret blink restarts; the view stays on what was clicked.
    private void ResetCaretBlinkInPlace()
    {
        ResetCaretBlink();
        _bringCaretIntoView = false;
    }

    private void ResetCaretBlink()
    {
        _isCaretVisible = true;
        _caretTimer.Stop();
        // Only while focused and editable: started unconditionally, a host's InsertHtml/ReplaceAll on an unfocused editor
        // (or a caret move in a viewer) left a 2 Hz repaint running for good. As the WinUI port's RestartBlink.
        if (IsFocused && !IsReadOnly) _caretTimer.Start();
        _bringCaretIntoView = true;
        // Any caret move / selection change breaks the undo-coalescing run — except when the
        // current key handler re-armed it (Backspace/Delete move the caret by design).
        _editRun = _editRunRearm;
        _editRunRearm = EditRunKind.None;
        _pendingCaretStyles = null; // a pending caret format only survives until the caret moves
        InvalidateVisual();
        NotifyStatus();
    }

    private bool _bringCaretIntoView;

    // Word-style pending format: style toggles made at an empty caret position (no selection,
    // not inside a word) queue here and apply to the next typed text. Any caret move clears them.
    private List<Action<Run>>? _pendingCaretStyles;

    /// <summary>Raised whenever the caret moves or the document changes, so a host status bar can refresh.
    /// Coarse signal — prefer <see cref="TextChanged"/> or <see cref="SelectionChanged"/> for new code.</summary>
    public event EventHandler? StatusChanged;

    /// <summary>Raised after the document's text, structure, or formatting is modified.</summary>
    public event EventHandler? TextChanged;

    /// <summary>Raised when the caret position or the selected range changes.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Raised when the <see cref="Document"/> is replaced with a different instance.</summary>
    public event EventHandler? DocumentChanged;

    /// <summary>True when the document has been modified since it was loaded (or since
    /// <see cref="MarkSaved"/>). Undo/redo count as modifications — the flag is a "needs saving" hint,
    /// not a content diff against the saved state.</summary>
    public bool IsModified { get; private set; }

    /// <summary>Raised when <see cref="IsModified"/> changes — after the edit that changed it is complete,
    /// so a handler sees the edited document.</summary>
    public event EventHandler? IsModifiedChanged;

    /// <summary>Clears the modified flag; call after persisting the document.</summary>
    public void MarkSaved() { IsModified = false; ReportModified(); }

    // An edit sets the flag at its START — PushUndo checkpoints before mutating — so raising the event there ran
    // the host's handler in the middle of the command, looking at the document from before the edit (measured in
    // the WinUI port 2026-09-14 and here: typing "X" after "ab", the handler read "ab"). The flag flips at once;
    // the report is posted, like TextChanged, and so runs after the command. MarkSaved, a host call, reports at once.
    // That also ends the flash of "modified" at every open: Load* swaps the document in (a raw assignment is an
    // edit) and MarkSaved clears the flag before the posted report runs, which then has nothing to say.
    /// <summary>Counts edits and document swaps, so an asynchronous save can tell whether one came in meanwhile.</summary>
    internal int EditStamp { get; private set; }

    private void SetModified(bool value)
    {
        if (value) { EditStamp++; PostEmptyCheck(); } // every edit passes here, at its start
        if (IsModified == value) return;
        IsModified = value;
        if (_modifiedReportPosted) return;
        _modifiedReportPosted = true;
        Dispatcher.UIThread.Post(() => { _modifiedReportPosted = false; ReportModified(); });
    }

    // The IsModified value handlers were last told, so a flag that flips and flips back unseen raises nothing.
    private bool _modifiedReported, _modifiedReportPosted;
    private void ReportModified()
    {
        if (_modifiedReported == IsModified) return;
        _modifiedReported = IsModified;
        IsModifiedChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Defines the <see cref="IsDocumentEmpty"/> property.</summary>
    public static readonly DirectProperty<RichEditor, bool> IsDocumentEmptyProperty =
        AvaloniaProperty.RegisterDirect<RichEditor, bool>(nameof(IsDocumentEmpty), o => o.IsDocumentEmpty);

    private bool _isDocumentEmpty = true;

    /// <summary>True when the document holds only paragraphs with no characters. A table, picture, divider or
    /// inline object is content, and so is whitespace. Updated after every edit (undo and redo included), when the
    /// <see cref="Document"/> is replaced, and on <see cref="NotifyDocumentChanged"/>; a host that edits the model
    /// directly calls that to have it re-read.</summary>
    public bool IsDocumentEmpty
    {
        get => _isDocumentEmpty;
        private set => SetAndRaise(IsDocumentEmptyProperty, ref _isDocumentEmpty, value);
    }

    // An edit is flagged at its start (see SetModified), so the check is posted to run after the command, like the
    // IsModified report — not from Render, as TextChanged is: an editor that is not drawn still keeps it current.
    private bool _emptyCheckPosted;
    private void PostEmptyCheck()
    {
        if (_emptyCheckPosted) return;
        _emptyCheckPosted = true;
        Dispatcher.UIThread.Post(() => { _emptyCheckPosted = false; UpdateIsDocumentEmpty(); });
    }

    private void UpdateIsDocumentEmpty() => IsDocumentEmpty = Document == null || IsEmptyContent(Document);

    // Set by any edit; flushed (as TextChanged) from Render, off the render stack, so handlers see the
    // already-mutated document and can't re-enter the render pass. Also flips the IsModified flag.
    internal bool _textChangedPending;
    private void MarkTextChanged() { _textChangedPending = true; SetModified(true); _checkpointFresh = false; }

    // True from an undo checkpoint until the next text change: the document is still what that checkpoint holds, so a
    // step that would checkpoint again (the auto-list) must not — the same document twice made a Ctrl+Z that did
    // nothing (1.3.0 audit). Cleared by MarkTextChanged, which every typed or deleted character goes through.
    private bool _checkpointFresh;

    // Kind of edit currently coalescing into one undo checkpoint. A run of same-kind edits shares
    // a single full-document clone (the first-keystroke clone was measured at 162 ms on a
    // 100-image document, so per-keypress clones produce a visible hitch when holding a key).
    private enum EditRunKind { None, Typing, Backspace, Delete }
    private EditRunKind _editRun;
    // Backspace/Delete handlers re-arm the run through this before their trailing ResetCaretBlink
    // (which otherwise ends the run, since those keys move the caret by design).
    private EditRunKind _editRunRearm;

    // Records an undo checkpoint and flags a text change. Single choke point for discrete
    // document mutations; also ends any in-progress coalescing run so the next keystroke
    // checkpoints afresh.
    internal void PushUndo()
    {
        CancelTableDraw(); // an edit goes on past the table: armed, it came with a click much later
        if (Document != null) _undoManager.PushState(Document, _caretPosition);
        _checkpointFresh = true;
        _textChangedPending = true;
        SetModified(true);
        _editRun = EditRunKind.None;
        _editRunRearm = EditRunKind.None;
    }

    // A resize drag (image / inline image / column / row handle) arms this on press and checkpoints
    // only when the pointer actually moves. Checkpointing on press instead made a bare click on a
    // handle — which changes nothing — push an undo step and flip IsModified, so a freshly loaded
    // document reported unsaved changes after a single click.
    private void PushDragUndoOnce()
    {
        if (!_gesture.UndoPending) return;
        _gesture.UndoPending = false;
        PushUndo();
        // Tell the toolbar there is now something to undo: nothing else in a resize raises StatusChanged, so its
        // Undo button stayed greyed out until the next caret move (live check, 2026-12-19).
        NotifyStatus();
    }

    // Undo checkpoint for typed text: coalesces a run of consecutive keystrokes into a single
    // checkpoint. The run ends on any caret move, selection change, or discrete edit
    // (see ResetCaretBlink / PushUndo). Text typed over a selection always starts a step: Ctrl+A moves the selection
    // without a caret move, and the text it replaced shared the step it was typed in — undo went back past it, and
    // redo did not have it either (round 37).
    private void PushUndoTyping()
    {
        CancelTableDraw(); // see PushUndo
        if (_editRun != EditRunKind.Typing || _selectionStart != _selectionEnd)
        {
            if (Document != null) _undoManager.PushState(Document, _caretPosition);
            _checkpointFresh = true;
            _editRun = EditRunKind.Typing;
        }
        _textChangedPending = true;
        SetModified(true);
    }

    // Undo checkpoint for a plain single-character Backspace/Delete: consecutive same-direction
    // deletes share one checkpoint, mirroring PushUndoTyping. Structural deletes (selection,
    // paragraph merge, block/image removal) go through PushUndo instead.
    private void PushUndoDeleting(bool backspace)
    {
        CancelTableDraw(); // see PushUndo
        var kind = backspace ? EditRunKind.Backspace : EditRunKind.Delete;
        if (_editRun != kind && Document != null) _undoManager.PushState(Document, _caretPosition);
        _editRunRearm = kind;
        _textChangedPending = true;
        SetModified(true);
    }

    // Last-seen selection, to fire SelectionChanged only on real movement (not on every repaint/blink).
    // It records what the selection IS, not only where its endpoints are: selecting a picture, or holding a table
    // by its border (the block caret), leaves the caret where it was, and F5 can mark exactly the range already
    // selected — or, in an empty cell, the caret itself. The endpoints did not move, so SelectionChanged never came
    // (measured 2026-09-14; the WinUI port had the same snapshot).
    private (Paragraph? cp, int co, Paragraph? ss, int so, Paragraph? se, int eo,
             object? obj, Block? caretBlock, bool caretBlockAfter, int cell) _selSnapshot;
    private bool SelectionMovedSinceLastSnapshot()
    {
        object? obj = (object?)_selectedInlineTable?.it ?? (object?)_selectedInline?.img ?? _selectedBlock;
        int cell = MarkedCell() is { } m ? (m.whole ? 2 : 1) : 0;
        var now = (_caretPosition.Paragraph, _caretPosition.Offset,
                   _selectionStart.Paragraph, _selectionStart.Offset,
                   _selectionEnd.Paragraph, _selectionEnd.Offset,
                   obj, _caretBlock, _caretBlockAfter, cell);
        if (now == _selSnapshot) return false;
        _selSnapshot = now;
        return true;
    }

    // Dispatches any pending TextChanged/SelectionChanged after the current render, avoiding re-entrancy.
    private void RaisePendingChangeEvents()
    {
        if (IsFocused && !IsReadOnly) Dispatcher.UIThread.Post(TellInputMethod);
        bool text = _textChangedPending;
        _textChangedPending = false;
        bool sel = SelectionMovedSinceLastSnapshot();
        if (!text && !sel) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (text)
            {
                TextChanged?.Invoke(this, EventArgs.Empty);
                CheckImageLimit();
            }
            if (sel) SelectionChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void NotifyStatus()
    {
        InvalidateMeasure(); // content height may have changed -> let the ScrollViewer update its extent
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Snapshot of the formatting at the caret position, for toolbar state reflection.
    /// Obtain via <see cref="GetCaretFormat"/>.</summary>
    public readonly record struct CaretFormat(bool Bold, bool Italic, bool Underline, bool Strike,
        double FontSize, string? FontFamily, TextAlignment Align, ListKind List, int Heading,
        IBrush? Foreground = null, IBrush? Background = null, bool Quote = false, double LineSpacing = 0,
        ListMarkerStyle ListMarker = ListMarkerStyle.Default);

    // As DRAWN: a link is underlined whatever else it carries (DrawnDecorations).
    private static bool HasDeco(Run? r, TextDecorationLocation loc)
        => r != null && (loc == TextDecorationLocation.Underline && IsLink(r) || RunDecorations.Has(r.TextDecorations, loc));

    // The look a hyperlink run is drawn with whatever the run itself says, as on the WinUI control: always underlined (with
    // any strikethrough it also carries), and link blue unless it has a colour of its own — so a link made in the editor and
    // a pasted one look the same. It was drawn in the plain text colour, and lost its underline once it carried a
    // strikethrough (2026-11-09). The caret format reports the same, so the toolbar shows what is on screen.
    private static readonly IBrush LinkBrush = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromRgb(0, 0, 255));
    private static bool IsLink(Run r) => !string.IsNullOrEmpty(r.NavigateUri);
    private static IBrush? DrawnForeground(Run r) => r.Foreground ?? (IsLink(r) ? LinkBrush : null);
    private static TextDecorationCollection? DrawnDecorations(Run r)
        => !IsLink(r) || RunDecorations.Has(r.TextDecorations, TextDecorationLocation.Underline) ? r.TextDecorations
         : RunDecorations.Has(r.TextDecorations, TextDecorationLocation.Strikethrough) ? RunDecorations.Make(true, true)
         : TextDecorations.Underline;

    // Where text typed at logical offset k goes, and whose character format it takes — the ONE rule for
    // insertion (TryInsertTextCore) and for the caret report (CaretFormatRun), so the toolbar shows what
    // typing will produce. Word's rule: the nearest text BEFORE the caret, skipping inline objects; with
    // none before, the nearest after. Until 2026-09-12 insertion and report each had their own rule and
    // disagreed beside images — measured at 6 caret positions: the report fell back to the paragraph's
    // FIRST run, typing wrote a plain new run (or joined the run after the image).
    //   Run  — the format source; null when the paragraph has no run at all.
    //   Into — the typed text goes INTO Run at this local index; -1 = into a new run cloned from Run,
    //          inserted at inline index At.
    //   Link — the typed text continues Run's hyperlink. Only strictly inside a link (the characters on
    //          both sides of the caret carry it): typing at a link's end or start writes plain text, as in
    //          Word. It used to extend the link from either edge. (Backported from the WinUI port.)
    private static (Run? Run, int Into, int At, bool Link) TypingSource(Paragraph p, int k)
    {
        var inls = p.Inlines;
        int holdsPrev = -1, holdsPrevStart = 0; // the inline holding character k-1
        int pos = 0;
        for (int i = 0; i < inls.Count; i++)
        {
            int len = InlineLen(inls[i]);
            if (pos < k && k <= pos + len) { holdsPrev = i; holdsPrevStart = pos; break; }
            pos += len;
        }
        int at = holdsPrev + 1; // a new run goes right after the character before the caret (0 at the start)

        // The run holding character k-1: the typed text joins it.
        if (holdsPrev >= 0 && inls[holdsPrev] is Run t)
        {
            int end = holdsPrevStart + InlineLen(t);
            bool link = !string.IsNullOrEmpty(t.NavigateUri)
                && (k < end || NextTextRun(inls, holdsPrev)?.NavigateUri == t.NavigateUri);
            bool into = link || string.IsNullOrEmpty(t.NavigateUri);
            return (t, into ? k - holdsPrevStart : -1, at, link);
        }
        // Character k-1 is an object (or there is none): the nearest run before, skipping objects...
        for (int i = holdsPrev - 1; i >= 0; i--)
            if (inls[i] is Run b) return (b, -1, at, false);
        // ...else the nearest after. Touching the caret (no object between), the text goes into it.
        for (int i = at; i < inls.Count; i++)
            if (inls[i] is Run a)
            {
                bool touching = i == at;
                return (a, touching && string.IsNullOrEmpty(a.NavigateUri) ? 0 : -1, at, false);
            }
        return (null, -1, at, false);
    }

    // The first run after inline index i that holds a character (empty runs hold none), or null when an
    // object or the paragraph's end comes first.
    private static Run? NextTextRun(IList<Inline> inls, int i)
    {
        for (int j = i + 1; j < inls.Count; j++)
        {
            if (inls[j] is not Run r) return null;
            if (!string.IsNullOrEmpty(r.Text)) return r;
        }
        return null;
    }

    // The run whose character format the caret shows — TypingSource's, so the toolbar shows what typing
    // will produce — with any pending caret format (a toggle at an empty position) previewed on a clone so
    // the document stays untouched. Shared with the character toggles.
    private Run? CaretFormatRun()
    {
        var p = _caretPosition.Paragraph;
        if (p == null) return null;
        return SelectionFirstRun() ?? TypedRun(p, _caretPosition.Offset);
    }

    // The run that shows the format of text typed at an offset; null when it takes none of the paragraph's runs.
    private Run? TypedRun(Paragraph p, int offset)
    {
        var (run, _, _, link) = TypingSource(p, offset);
        bool dropLink = run != null && !link && !string.IsNullOrEmpty(run.NavigateUri);
        bool pending = _pendingCaretStyles is { Count: > 0 };
        if (!dropLink && !pending) return run;
        // A clone: parented to the caret paragraph, so a style reading its paragraph (ClearFormatting's
        // heading-aware size) previews what it will do to the typed run.
        var probe = run != null ? (Run)run.Clone() : new Run();
        probe.Parent = p;
        if (dropLink) probe.NavigateUri = null;
        if (pending) foreach (var a in _pendingCaretStyles!) a(probe);
        return probe;
    }

    // The run the selection's first character is in: what is selected, not the text beside it. Selected right to left,
    // "BOLD" after "plain" showed the format of "plain" (the character before the caret), and the toggle — which goes by
    // the selection — then turned bold off with the button showing it off already. Null with nothing selected, and when the
    // selection starts with an object or at a paragraph's end; the caret's rule decides then.
    private Run? SelectionFirstRun()
    {
        if (_selectionStart.Paragraph == null || _selectionEnd.Paragraph == null) return null;
        int order = _selectionStart.CompareTo(_selectionEnd);
        if (order == 0) return null;
        var s = order > 0 ? _selectionEnd : _selectionStart;
        int pos = 0;
        foreach (var inl in s.Paragraph!.Inlines)
        {
            int len = InlineLen(inl);
            if (len > 0 && s.Offset < pos + len) return inl as Run;
            pos += len;
        }
        return null;
    }

    /// <summary>Returns the formatting snapshot at the current caret position — of the selection's first character when
    /// there is a selection — for toolbar state display.</summary>
    public CaretFormat GetCaretFormat()
    {
        var p = ReportedParagraph();
        var run = CaretFormatRun();
        bool heading = _caretPosition.Paragraph is { HeadingLevel: >= 1 and <= 6 };
        double headingSize = heading ? HeadingFontSize(_caretPosition.Paragraph!.HeadingLevel) : 0;
        return new CaretFormat(
            // As DRAWN (DrawnBold). With no run at all, text typed into a heading takes the heading's preset
            // (InsertText), so that is the report. (Underline: HasDeco already applies the link rule.)
            run != null ? DrawnBold(run) : heading,
            run?.FontStyle == FontStyle.Italic,
            HasDeco(run, TextDecorationLocation.Underline),
            HasDeco(run, TextDecorationLocation.Strikethrough),
            // The size the text is DRAWN at, by the renderer's own rule (DrawnRunSize): the toolbar shows it
            // and IncreaseFontSize steps from it. The raw run size read 10 for unset text drawn at the
            // host's DefaultFontSize and for a heading's unstyled runs drawn at the heading size — and
            // "larger" then SHRANK both to 10.5. (Backported 2026-09-12 from the WinUI port.)
            run != null ? DrawnRunSize(run, DefaultFontSize)
                        : heading ? headingSize : DefaultFontSize,
            run?.FontFamily,
            p?.TextAlignment ?? TextAlignment.Left,
            p?.ListType ?? ListKind.None,
            p?.HeadingLevel ?? 0,
            run != null ? DrawnForeground(run) : null, // as drawn: link blue
            run?.Background,
            p?.IsQuote ?? false,
            p?.LineSpacing ?? double.NaN,
            p?.ListMarker ?? ListMarkerStyle.Default);
    }

    /// <summary>Returns document statistics: total character count, word count, and the caret's
    /// 1-based (line, column) position. Inline images count as one character.</summary>
    public (int chars, int words, int line, int col) GetStatus()
    {
        if (Document == null) return (0, 0, 1, 1);

        // Single pass over the same char stream the old code joined into one big string
        // (paragraphs separated by '\n'): every '\n' breaks a word, isn't counted in chars, and
        // advances the line; every other char counts (an inline image's U+FFFC placeholder counts
        // as one). Avoids the whole-document StringBuilder + the string.Split array on each call.
        static bool IsSep(char ch) => ch == ' ' || ch == '\n' || ch == '\t' || ch == '\r';

        int chars = 0, words = 0;
        int curLine = 1, curCol = 1;       // running (line, col), 1-based, at the next char to consume
        int capLine = 1, capCol = 1;       // captured when the running index reaches the caret
        bool captured = false, inWord = false, firstPara = true;

        void Consume(char ch)
        {
            if (ch == '\n') { curLine++; curCol = 1; inWord = false; }
            else { chars++; curCol++; if (IsSep(ch)) inWord = false; else { if (!inWord) words++; inWord = true; } }
        }

        foreach (var p in GetAllParagraphsInOrder())
        {
            if (!firstPara) Consume('\n'); // the newline that joined consecutive paragraphs
            firstPara = false;

            // Walk the inlines directly (Run text chars + one ObjChar per atomic object inline) instead of
            // building a BuildPlain string per paragraph — this runs on every caret move, so the
            // per-paragraph string allocation added up to hundreds of allocations per arrow key on a
            // large document. `local` is the logical offset within this paragraph (image = 1).
            int caretOff = ReferenceEquals(p, _caretPosition.Paragraph)
                ? Math.Clamp(_caretPosition.Offset, 0, GetParagraphLength(p)) : -1;
            int local = 0;
            void Step(char ch)
            {
                if (!captured && local == caretOff) { capLine = curLine; capCol = curCol; captured = true; }
                Consume(ch);
                local++;
            }
            foreach (var inline in p.Inlines)
            {
                if (inline is Run r && r.Text is { } t) { foreach (char ch in t) Step(ch); }
                else if (inline is not Run) Step(ObjChar);
            }
            if (!captured && local == caretOff) { capLine = curLine; capCol = curCol; captured = true; }
        }

        return (chars, words, captured ? capLine : 1, captured ? capCol : 1);
    }

    // Guarantees the caret can always sit next to any image/table: the document starts and ends
    // with a paragraph, and no two non-paragraph blocks are adjacent without a paragraph between.
    // Without this, an image/table at the very start/end (or two in a row) is impossible to reach
    // or delete with the keyboard.
    private void NormalizeBlocks(FlowDocument doc) => NormalizeBlockList(doc.Blocks, doc);

    // Keep a paragraph at the very start/end of a block list and between any two adjacent non-paragraph
    // blocks, so the caret can always reach a position before/after every image/table WITHOUT inserting
    // extra blank lines around blocks that already sit next to text paragraphs. "Before a table" is then
    // the end of the preceding text line; "after a table" is the start of the next line. Applied to the
    // document AND, recursively, every table cell (P4-2b: a cell is a block container too, so a nested
    // table/image at a cell's edge would otherwise be unreachable).
    private static void NormalizeBlockList(System.Collections.Generic.IList<Block> blocks, object parent)
    {
        // A grid with no cell to hold is not a table: every caret walk takes a table's first or last cell, and
        // arrowing into an empty inline table from a file threw out of the key handler (round 35).
        for (int i = blocks.Count - 1; i >= 0; i--)
            if (blocks[i] is TableBlock t && !HasGrid(t)) blocks.RemoveAt(i);
        // One empty run, as an Enter split leaves and as the WinUI control writes: with none, the same document saved as
        // different JSON in the two controls (2026-11-08).
        static Paragraph Empty(object parent) => new() { Parent = parent, Inlines = { new Run { Text = "" } } };
        if (blocks.Count == 0 || blocks[0] is not Paragraph)
            blocks.Insert(0, Empty(parent));
        if (blocks[blocks.Count - 1] is not Paragraph)
            blocks.Add(Empty(parent));
        for (int i = 0; i < blocks.Count - 1; i++)
        {
            if (blocks[i] is not Paragraph && blocks[i + 1] is not Paragraph)
                blocks.Insert(i + 1, Empty(parent));
        }
        foreach (var b in blocks)
        {
            if (b is TableBlock tb) NormalizeTableCells(tb);
            // An inline table's cells are block containers too (milestone B) but hang off a paragraph's
            // inlines, so this walk never reached them: a deserialized inline-table cell holding only an
            // image stayed paragraph-less and the caret could not enter it.
            else if (b is Paragraph par)
            {
                par.Inlines.RemoveAll(inl => inl is InlineTable e && !HasGrid(e.Table));
                foreach (var inl in par.Inlines)
                    if (inl is InlineTable it)
                        NormalizeTableCells(it.Table);
            }
        }
    }

    // Rows and columns of cells, as Rows/Columns say. (The span grids are made to match elsewhere.)
    private static bool HasGrid(TableBlock t)
    {
        if (t.Rows < 1 || t.Columns < 1 || t.Cells.Count < t.Rows) return false;
        for (int r = 0; r < t.Rows; r++) if (t.Cells[r].Count < t.Columns) return false;
        return true;
    }

    private static void NormalizeTableCells(TableBlock tb)
    {
        foreach (var row in tb.Cells)
            foreach (var cell in row)
                NormalizeBlockList(cell.Blocks, cell);
    }

    internal void UpdateParents(FlowDocument doc)
    {
        NormalizeBlocks(doc);
        foreach (var block in doc.Blocks)
            WireBlockParents(block, doc);
    }

    // Recursively wires a block's Parent (and its descendants') so the Run->Paragraph->TableCell->
    // TableBlock chain is correct at any nesting depth (P4-2b: a TableBlock can live in a cell's blocks).
    private static void WireBlockParents(Block block, object parent)
    {
        block.Parent = parent;
        switch (block)
        {
            case Paragraph p:
                foreach (var inline in p.Inlines)
                {
                    inline.Parent = p;
                    // An inline table's grid is wired like a block table but rooted at the InlineTable
                    // wrapper (whose parent is this paragraph), so a cell paragraph can walk up to its
                    // host: cellPara -> TableCell -> TableBlock -> InlineTable -> host Paragraph.
                    if (inline is InlineTable it)
                        WireBlockParents(it.Table, it);
                }
                break;
            case TableBlock tb:
                for (int r = 0; r < tb.Rows; r++)
                    for (int c = 0; c < tb.Columns; c++)
                    {
                        var cell = tb.Cells[r][c];
                        cell.Parent = tb;
                        foreach (var cb in cell.Blocks)
                            WireBlockParents(cb, cell);
                    }
                break;
        }
    }

    internal int GetParagraphLength(Paragraph? p)
    {
        if (p == null) return 0;
        int len = 0;
        foreach (var inline in p.Inlines) len += InlineLen(inline);
        return len;
    }

    /// <summary>Inserts plain text at the caret, replacing any current selection.
    /// Triggers smart-list detection when <paramref name="text"/> is a space
    /// following a list-prefix pattern at the start of a line. Each call is its own undo step.</summary>
    public void InsertText(string text)
    {
        if (Document == null || IsReadOnly || string.IsNullOrEmpty(text) || NoCaret()) return;
        // The internal callers checkpoint before they call TypeText (typing coalesces its keystrokes into one); a
        // host's call had nobody to, so Ctrl+Z skipped the inserted text and undid the edit before it as well.
        PushUndo();
        DismissBlockCaret();
        TypeText(text);
    }

    // The typing primitive behind InsertText. Pushes no undo checkpoint: every caller has already pushed one.
    // The model's line break is '\n'. The layout breaks a line at every Unicode line-break character, so one left in
    // a run looks like a line break and is not one: Word's manual line break comes in plain text as U+000B (its page
    // break as U+000C), web text carries U+2028/U+2029. The HTML writer put those out as a space, and a click at the
    // end of a line broken by U+2028 landed on the next line. The scan keeps single-character typing allocation-free.
    // (Every run of a loaded document goes through it too: the set is made once, since looking for six characters given as
    // a string set the search up again for every run.)
    private static readonly System.Buffers.SearchValues<char> OtherLineBreaks = System.Buffers.SearchValues.Create("\r\v\f\u0085\u2028\u2029");

    internal static string NormalizeLineBreaks(string text)
    {
        if (text.AsSpan().IndexOfAny(OtherLineBreaks) < 0) return text;
        return text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\v', '\n').Replace('\f', '\n')
                   .Replace('\u0085', '\n').Replace('\u2028', '\n').Replace('\u2029', '\n');
    }

    // The same for a document a loader built: every run, cells and inline tables included. A file or a pasted
    // fragment brought the characters in past the typing and pasting paths above.
    internal static FlowDocument NormalizeLineBreaks(FlowDocument doc)
    {
        var all = new List<Paragraph>();
        TextRange.CollectParagraphs(doc.Blocks, all);
        foreach (var p in all)
            foreach (var inline in p.Inlines)
                // The same string comes back when there was none, which is nearly always: nothing to set.
                if (inline is Run { Text: { } t } r && NormalizeLineBreaks(t) is var n && !ReferenceEquals(n, t)) r.Text = n;
        return doc;
    }

    private void TypeText(string text)
    {
        if (Document == null || IsReadOnly || _caretPosition.Paragraph == null) return;
        // Pasted/external line endings to the model's '\n' (a run may hold soft '\n'; the editor renders
        // multi-line runs). Without this, CRLF leaves a stray '\r' in the run.
        text = NormalizeLineBreaks(text);
        if (_selectionStart != _selectionEnd) DeleteSelectionCore();

        // Smart list: typing the space after "-"/"*" or "N." at a paragraph start turns it into a list.
        if (text == " " && TryAutoList()) return;

        int preCaret = _caretPosition.Offset;
        TryInsertTextCore(_caretPosition.Paragraph, text, _caretPosition.Offset);
        _caretPosition.Offset += text.Length;
        _selectionStart = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
        _selectionEnd = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
        // Word-style pending format: a toggle made at an empty caret position applies to the text
        // typed right after it. Splitting confines it to exactly the inserted range; subsequent
        // keystrokes land in (and inherit from) the styled run.
        if (_pendingCaretStyles is { Count: > 0 } pend)
        {
            _pendingCaretStyles = null;
            new TextRange(new TextPointer(_caretPosition.Paragraph, preCaret),
                          new TextPointer(_caretPosition.Paragraph, preCaret + text.Length))
                .ApplyPropertyValue(r => { foreach (var a in pend) a(r); });
        }
        // Auto-link: typing whitespace right after a web URL turns the URL into a hyperlink.
        // Runs after the insertion so the space itself stays outside the linked range.
        if (AutoLinkOnType && (text == " " || text == "\t")) TryAutoLink(_caretPosition.Paragraph, preCaret);
        MarkTextChanged();
        // Typing has to scroll the caret back into view. Every other edit reaches this through
        // ResetCaretBlink, but the typing path deliberately avoids that call — it would end the undo
        // coalescing run and give every keystroke its own checkpoint — so the flag is set directly.
        // Without it the caret walked off the bottom as text grew, most visibly inside a table cell,
        // which expands downward as its content wraps.
        _bringCaretIntoView = true;
        InvalidateVisual();
        NotifyStatus();
    }

    // If the caret sits right after a list prefix ("-"/"*" -> bullet, "N." -> ordered) at the very start
    // of its paragraph, convert the paragraph to that list (dropping the typed prefix) and swallow the
    // triggering space. Only fires on a plain paragraph (not already a list). Returns true if it acted.
    private bool TryAutoList()
    {
        var p = _caretPosition.Paragraph;
        if (p == null || p.ListType != ListKind.None) return false;
        int caret = _caretPosition.Offset;
        string plain = BuildPlain(p);
        if (caret <= 0 || caret > plain.Length) return false;
        string prefix = plain.Substring(0, caret);
        ListKind kind;
        if (prefix == "-" || prefix == "*") kind = ListKind.Bullet;
        else if (System.Text.RegularExpressions.Regex.IsMatch(prefix, @"^\d+\.$")) kind = ListKind.Ordered;
        else return false;

        // Its own undo step after the typed prefix (Ctrl+Z gives the "-" back), unless the checkpoint the caller has just
        // taken is that step. Either way what is typed next starts a step of its own, as after any checkpoint.
        if (Document != null && !_checkpointFresh) PushUndo();
        _editRun = EditRunKind.None;
        DeleteLocalText(p, 0, prefix.Length);
        p.ListType = kind;
        MarkTextChanged();
        _caretPosition = new TextPointer(p, 0);
        _selectionStart = new TextPointer(p, 0);
        _selectionEnd = new TextPointer(p, 0);
        InvalidateVisual();
        NotifyStatus();
        return true;
    }

    // If the word ending at `endOffset` is a web URL, set NavigateUri on exactly that range.
    // Called when the user types a space after the URL (the space is already inserted and
    // excluded from the range, so it doesn't inherit the link).
    /// <inheritdoc cref="AutoLinkOnType"/>
    public static readonly StyledProperty<bool> AutoLinkOnTypeProperty =
        AvaloniaProperty.Register<RichEditor, bool>(nameof(AutoLinkOnType), true);

    /// <summary>When true (default), typing whitespace/Enter after an <c>http(s)://</c> or <c>www.</c>
    /// token turns it into a hyperlink. Set false to disable auto-linking.</summary>
    // A StyledProperty like every other behaviour flag (IsReadOnly, Allow*), so it can be bound and
    // styled rather than only assigned in code.
    public bool AutoLinkOnType
    {
        get => GetValue(AutoLinkOnTypeProperty);
        set => SetValue(AutoLinkOnTypeProperty, value);
    }

    // Sentence punctuation after a URL is not part of it — but a closing bracket that CLOSES one inside the
    // URL is: Wikipedia's .../wiki/Foo_(bar). Trimming ')' unconditionally linked ".../Foo_(bar", a different
    // page. A closer is dropped only while the token has more closers than openers, so
    // "(see https://example.com)" still loses its ')'. (Backported 2026-09-12 from the WinUI port.)
    internal static string TrimUrlTail(string token)
    {
        while (token.Length > 0)
        {
            char c = token[^1];
            if (c is '.' or ',' or ';' or ':' or '!' or '?' or '"' or '\'') { token = token[..^1]; continue; }
            if (c == ')' && Count(token, ')') > Count(token, '(')) { token = token[..^1]; continue; }
            if (c == ']' && Count(token, ']') > Count(token, '[')) { token = token[..^1]; continue; }
            break;
        }
        return token;

        static int Count(string s, char ch)
        {
            int n = 0;
            foreach (var x in s) if (x == ch) n++;
            return n;
        }
    }

    // Called after a whitespace/Enter commit at `boundary` (the offset just past the token). Applies a
    // NavigateUri to a bare http(s):// or www. URL token, trimming trailing punctuation and validating the
    // result as an absolute http(s) URI with a dotted host. `www.` is prefixed with https://.
    private void TryAutoLink(Paragraph p, int boundary)
    {
        string plain = BuildPlain(p);
        int end = Math.Clamp(boundary, 0, plain.Length);
        int start = end;
        while (start > 0 && !char.IsWhiteSpace(plain[start - 1]) && plain[start - 1] != ObjChar) start--;
        if (end - start < 8) return; // shortest sensible candidate ("http://x", "www.a.bc")
        string token = TrimUrlTail(plain.Substring(start, end - start));
        if (token.Length < 8) return;

        bool www = token.StartsWith("www.", StringComparison.OrdinalIgnoreCase);
        bool http = token.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                 || token.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        if (!www && !http) return;
        string url = www ? "https://" + token : token;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !uri.Host.Contains('.')) return;
        if (RunAtOffset(p, start) is { } r0 && !string.IsNullOrEmpty(r0.NavigateUri)) return; // already linked

        new TextRange(new TextPointer(p, start), new TextPointer(p, start + token.Length))
            .ApplyPropertyValue(r => r.NavigateUri = url);
    }

    // True when DeleteSelectionCore would leave the document as it is: a block of cells that are each already what
    // clearing makes them, or a range that covers no character and no block (Shift+Left from right behind a table
    // reaches into its last cell). Asked before the undo checkpoint — no undo step that undoes nothing.
    private bool SelectionDeleteIsNoOp()
    {
        if (SelectedCellsBlock() is { } cells) return cells.TrueForAll(IsClearedCell);
        return _selectionStart == _selectionEnd || new TextRange(_selectionStart, _selectionEnd).DeletesNothing();
    }

    // What ClearSelectedCells leaves in a cell: one empty paragraph, of whatever format.
    private bool IsClearedCell(TableCell cell) => cell.Blocks is [Paragraph p] && GetParagraphLength(p) == 0;

    private void DeleteSelectionCore()
    {
        // Nothing to delete: the selection collapses where a delete would leave the caret, and the document is
        // neither touched nor reported as changed.
        if (SelectionDeleteIsNoOp())
        {
            if (SelectedCellsBlock() is { } untouched) _caretPosition = new TextPointer(untouched[0].Para, 0);
            else if (_selectionStart != _selectionEnd) _caretPosition = new TextRange(_selectionStart, _selectionEnd).Start;
            CollapseSelectionToCaret();
            return;
        }
        // A cell block clears the selected cells and leaves the grid standing (Excel/HWP). The linear
        // range would instead delete from the drag's offset in the first cell through its offset in the
        // last, leaving head/tail text behind and merging across the grid.
        if (SelectedCellsBlock() is { } cells) { ClearSelectedCells(cells); return; }
        if (_selectionStart != null && _selectionEnd != null && _selectionStart.CompareTo(_selectionEnd) != 0)
        {
            var range = new TextRange(_selectionStart, _selectionEnd);
            range.Delete();

            _caretPosition = new TextPointer(range.Start.Paragraph, range.Start.Offset);
            if (Document != null) UpdateParents(Document);
            MarkTextChanged();
        }

        _selectionStart = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
        _selectionEnd = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
    }

    // Deletes the logical range [index, index+length) from the paragraph, spanning run boundaries
    // (a single-run early-return here once left residue when e.g. an auto-list prefix was split
    // across two runs). Offsets are in pre-deletion coordinates throughout the walk.
    internal void DeleteLocalText(Paragraph? p, int index, int length)
    {
        if (p == null || length <= 0) return;
        int end = index + length;
        int pos = 0;
        Run? firstRemoved = null;
        for (int i = 0; i < p.Inlines.Count && pos < end; )
        {
            var inl = p.Inlines[i];
            int len = InlineLen(inl);
            int segStart = pos, segEnd = pos + len;
            if (segEnd <= index || len == 0) { pos = segEnd; i++; continue; }
            if (inl is Run run)
            {
                int from = Math.Max(index, segStart) - segStart;
                int to = Math.Min(end, segEnd) - segStart;
                run.Text = run.Text!.Remove(from, to - from);
                if (run.Text.Length == 0) { firstRemoved ??= run; p.Inlines.RemoveAt(i); } else i++;
            }
            else
            {
                // An atomic object inline (image, table) whose single position overlaps the range -> remove
                // it. (len==0 and non-overlap were already handled above, so reaching here means overlap.)
                p.Inlines.RemoveAt(i);
            }
            pos = segEnd;
        }
        TextRange.KeepEmptiedFormat(p, firstRemoved); // all the text gone -> keep its format (issue #92)
        if (p.Inlines.Count == 0) p.Inlines.Add(new Run { Text = "", Parent = p });
        TextRange.CoalesceRuns(p); // a removed run can leave equal-format neighbours adjacent
    }

    // Inserts text at localIndex, formatted by TypingSource — the rule the caret report shows. Next to an
    // image this used to write a plain new run (the formatting of the text around the image was lost).
    private void TryInsertTextCore(Paragraph p, string text, int localIndex)
    {
        var (src, into, at, link) = TypingSource(p, localIndex);
        if (src != null && into >= 0)
        {
            src.Text = (src.Text ?? "").Insert(into, text);
            return;
        }
        var run = src != null ? (Run)src.Clone() : new Run();
        // No text in the paragraph to take a format from: in a heading the typed text gets the heading's
        // preset, which the caret report and the caret size already assume.
        if (src == null && HeadingStyle.IsHeading(p.HeadingLevel)) HeadingStyle.ApplyPreset(run, p.HeadingLevel);
        run.Text = text;
        run.Parent = p;
        if (!link) run.NavigateUri = null;
        p.Inlines.Insert(at, run);
    }

    // Vertical space a horizontal-rule (DividerBlock) occupies when laid out.
    private const double DividerHeight = 18;

    // The object-replacement character represents one inline image in the logical text stream.
    private const char ObjChar = '￼';

    // Breathing room (device-independent px) reserved on every side of an inline table inside a text line,
    // so surrounding text/adjacent lines don't touch its border. Shared by the layout (run size + draw
    // inset) and the hit-test descent so the painted box and the clickable box stay aligned.
    private const double InlineTablePad = 2;

    // How far (px) an inline table's bottom sits BELOW the line's text baseline. A small drop makes the
    // table look seated on the line rather than floating exactly on the baseline. Applied via the run's
    // Baseline (so it shifts both paint and hit-test together); the hit-test formula is independent of it.
    private const double InlineTableDrop = 2;

    // Logical length of an inline: a Run's text length, or 1 for an atomic object inline
    // (InlineImage, InlineTable) — each occupies one ObjChar position.
    private static int InlineLen(Inline inline) =>
        inline is Run r ? (r.Text?.Length ?? 0) : 1;

    // The '\n' count of a paragraph's text, without building it (an object is ObjChar, never a break).
    private static int HardLineBreaks(Paragraph p)
    {
        int n = 0;
        foreach (var inline in p.Inlines)
            if (inline is Run { Text: { } t })
                foreach (char ch in t) if (ch == '\n') n++;
        return n;
    }

    // The paragraph's logical text, with each atomic object inline (image, table) collapsed to one
    // ObjChar so that character offsets line up with the TextLayout produced by BuildTextLayout.
    private static string BuildPlain(Paragraph p)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var inline in p.Inlines)
        {
            if (inline is Run r && r.Text != null) sb.Append(r.Text);
            else if (inline is not Run) sb.Append(ObjChar);
        }
        return sb.ToString();
    }

    // A layout segment is either text (Text != null), an inline table (DrawTable != null, length 1), or
    // otherwise an inline image (length 1): the two object kinds occupy one ObjChar position each.
    private struct LayoutSeg
    {
        public string? Text;
        public Avalonia.Media.TextFormatting.TextRunProperties Props;
        // Resolved when the run DRAWS, not when the layout is built: a layout is built to measure every
        // paragraph, including ones never on screen, and the bitmap depends on the scale it is drawn at.
        public System.Func<Point, Avalonia.Media.Imaging.Bitmap?>? Picture;
        public Size ImageSize;
        // Inline table: the measured box and a closure that draws the grid + cell contents at a given
        // document-space origin (delegates to the recursive DrawNestedTable primitive).
        public Size TableSize;
        public System.Action<DrawingContext, Point>? DrawTable;
        // In a paragraph with tab stops: a tab (Text is "\t"), and whether a new line starts in front of this segment.
        public TabPlace? Tab;
        public bool NewLine;
    }

    // Draws an inline image inside a text line; occupies one character position (U+FFFC).
    private sealed class ImageTextRun : Avalonia.Media.TextFormatting.DrawableTextRun
    {
        private static readonly ReadOnlyMemory<char> _obj = "￼".AsMemory();
        private readonly System.Func<Point, Avalonia.Media.Imaging.Bitmap?>? _picture;
        private readonly Size _size;
        private readonly Avalonia.Media.TextFormatting.TextRunProperties _props;

        public ImageTextRun(System.Func<Point, Avalonia.Media.Imaging.Bitmap?>? picture, Size size, Avalonia.Media.TextFormatting.TextRunProperties props)
        { _picture = picture; _size = size; _props = props; }

        public override ReadOnlyMemory<char> Text => _obj;
        public override int Length => 1;
        public override Avalonia.Media.TextFormatting.TextRunProperties Properties => _props;
        public override Size Size => _size;
        public override double Baseline => _size.Height;

        public override void Draw(DrawingContext context, Point origin)
        {
            if (_picture?.Invoke(origin) is { } bmp)
                DrawPicture(context, bmp, new Rect(origin.X, origin.Y, _size.Width, _size.Height));
        }
    }

    // Draws an inline table inside a text line; occupies one character position (U+FFFC). Unlike an
    // image it has internal structure, so it delegates back to the editor's recursive table-draw
    // primitive (DrawNestedTable) via a closure, rendering at the run's document-space origin.
    private sealed class TableTextRun : Avalonia.Media.TextFormatting.DrawableTextRun
    {
        private static readonly ReadOnlyMemory<char> _obj = "￼".AsMemory();
        private readonly Size _size;
        private readonly Avalonia.Media.TextFormatting.TextRunProperties _props;
        private readonly System.Action<DrawingContext, Point> _draw;

        public TableTextRun(Size size, Avalonia.Media.TextFormatting.TextRunProperties props, System.Action<DrawingContext, Point> draw)
        { _size = size; _props = props; _draw = draw; }

        public override ReadOnlyMemory<char> Text => _obj;
        public override int Length => 1;
        public override Avalonia.Media.TextFormatting.TextRunProperties Properties => _props;
        public override Size Size => _size;
        // Put the baseline above the run bottom by (pad + drop) so the table's bottom lands InlineTableDrop
        // px below the line's text baseline (seated on the line, not floating on it). The hit-test docY
        // formula is expressed via the run's full height, so it tracks this shift automatically.
        public override double Baseline => _size.Height - (InlineTablePad + InlineTableDrop);

        public override void Draw(DrawingContext context, Point origin) => _draw(context, origin);
    }

    // Feeds a paragraph's runs/images to Avalonia's text formatter so a single TextLayout drives
    // rendering, caret geometry, hit-testing and selection rects.
    private sealed class ParagraphTextSource : Avalonia.Media.TextFormatting.ITextSource
    {
        private readonly List<LayoutSeg> _segs;
        private readonly int[] _starts;
        private readonly int _totalLength;
        private int _lastIdx;
        private int _endedAt = -1;

        private readonly string? _text;

        // text: all the segments' together, for runs that say by themselves where in the paragraph they are.
        public ParagraphTextSource(List<LayoutSeg> segs, string? text = null)
        {
            _segs = segs;
            _text = text;
            _starts = new int[segs.Count];
            int pos = 0;
            for (int i = 0; i < segs.Count; i++)
            {
                _starts[i] = pos;
                pos += segs[i].Text != null ? segs[i].Text!.Length : 1;
            }
            _totalLength = pos;
        }

        public Avalonia.Media.TextFormatting.TextRun? GetTextRun(int textSourceIndex)
        {
            if (textSourceIndex < 0 || textSourceIndex >= _totalLength || _segs.Count == 0) return null;

            // Fast path: sequential queries during shaping hit _lastIdx or _lastIdx + 1 in O(1);
            // random jumps fall back to O(log R) binary search instead of O(R) linear scans.
            int idx = _lastIdx;
            if (idx >= _segs.Count || textSourceIndex < _starts[idx]
                || (idx + 1 < _segs.Count && textSourceIndex >= _starts[idx + 1]))
            {
                if (idx + 1 < _segs.Count && textSourceIndex >= _starts[idx + 1]
                    && (idx + 2 >= _segs.Count || textSourceIndex < _starts[idx + 2]))
                {
                    idx++;
                }
                else
                {
                    int lo = 0, hi = _segs.Count - 1;
                    while (lo < hi)
                    {
                        int mid = (lo + hi + 1) >> 1;
                        if (_starts[mid] <= textSourceIndex) lo = mid;
                        else hi = mid - 1;
                    }
                    idx = lo;
                }
            }
            _lastIdx = idx;

            var seg = _segs[idx];
            // The line before ends here, with no character of its own; asked again, this is where the next one starts.
            if (seg.NewLine && textSourceIndex == _starts[idx] && _endedAt != textSourceIndex)
            {
                _endedAt = textSourceIndex;
                return new Avalonia.Media.TextFormatting.TextEndOfLine(0);
            }
            if (seg.Tab != null) return TabRun(seg.Tab, seg.Props, idx + 1 < _segs.Count ? _segs[idx + 1].Text : null);
            if (seg.Text != null)
            {
                int start = textSourceIndex - _starts[idx];
                return new Avalonia.Media.TextFormatting.TextCharacters(
                    _text != null ? _text.AsMemory(textSourceIndex, seg.Text.Length - start) : seg.Text.AsMemory(start), seg.Props);
            }
            if (seg.DrawTable != null)
                return new TableTextRun(seg.TableSize, seg.Props, seg.DrawTable);
            return new ImageTextRun(seg.Picture, seg.ImageSize, seg.Props);
        }
    }

    // The body (non-heading) default font size, in points — Run.FontSize's default (HeadingStyle.BodySize).
    internal const double BodyFontSizePt = 10;

    // Font sizes in the model / public API / serialization are points (pt). Avalonia's TextLayout and
    // FormattedText take device-independent pixels (px) at a 96-DPI baseline, where 1pt = 4/3 px.
    // Convert only here, at the render boundary, so the rest of the engine speaks pt.
    internal static double PtToPx(double pt) => pt * (4.0 / 3.0);

    // HWP's default line spacing (160%), applied when a paragraph sets neither LineSpacing nor LineHeight.
    // Paragraph.LineSpacing is HWP's "글자에 따라" ratio: line box = largest font size × ratio.
    internal const double DefaultLineSpacing = 1.6;

    // A heading's preset size (pt) for its level (1–6 = h1–h6); 0/other = body. Written onto the runs when a
    // heading is set (HeadingStyle); used here only where there is no run to read (an empty heading).
    internal static double HeadingFontSize(int level) => HeadingStyle.Size(level);

    // The size (pt) a run is DRAWN at — the one rule, used by BuildTextLayout to draw it, by
    // CaretTextHeight to size the caret, and by GetCaretFormat to report it, so the toolbar cannot show a
    // size the text is not shown at (and IncreaseFontSize, which steps from the reported size, cannot shrink
    // text it means to grow). An unset size (<= 0) falls back to DefaultFontSize. A heading no longer
    // overrides it: its size is on its runs (HeadingStyle).
    private static double DrawnRunSize(Run r, double defaultSize) => r.FontSize <= 0 ? defaultSize : r.FontSize;

    // Whether a run is DRAWN bold — same pairing as DrawnRunSize: BuildTextLayout draws with it and
    // GetCaretFormat reports it. A heading's bold used to be forced; it is a run attribute now (HeadingStyle).
    private static bool DrawnBold(Run r) => (int)r.FontWeight >= 600; // SemiBold and up, as the exporters count it

    // Width reserved to the left of list-item text for its bullet/number marker.
    private const double ListMarkerWidth = 22;

    // Left x where a paragraph's text starts: base indent + manual indent + nesting + (list marker gap).
    // Single source so render and all hit-tests agree on where text begins.
    private static double ParaLeft(Paragraph p)
        => 10 + p.Indent + p.ListLevel * 20 + (p.ListType != ListKind.None ? ListMarkerWidth : 0);

    // Wrap width of a top-level paragraph: the content width less the document's own margin, the
    // paragraph's left gutter (indent + list marker) and its right margin. Single source so the measure
    // walk, BlockExtent and the render walk can never disagree on where a line breaks — the formula was
    // spelled out separately in each.
    internal static double ParagraphWrapWidth(Paragraph p, double maxWidth)
        => Math.Max(10, maxWidth - 20 - ParaLeft(p) - p.MarginRight);

    // The same gutter for a paragraph inside a table cell, measured from the cell's content box: the
    // document's own 10px left margin is dropped (the cell supplies its padding). Single source for the
    // cell walks — render, hit-test, link hit-test, caret and measure must all apply it (rule #1), or
    // the text and the caret/click positions drift apart.
    private static double CellParaLeft(Paragraph p) => ParaLeft(p) - 10;

    // The marker text for a list item: a bullet glyph or a formatted number, per the paragraph's
    // ListMarker style (Default = • for bullets, "N." for numbers).
    internal static string ListMarkerText(ListKind kind, ListMarkerStyle style, int num)
    {
        if (kind == ListKind.Bullet)
            return style switch
            {
                ListMarkerStyle.Circle => "◦",
                ListMarkerStyle.Square => "▪",
                ListMarkerStyle.Dash => "–",
                _ => "•",
            };
        return style switch
        {
            ListMarkerStyle.DecimalParen => $"{num})",
            ListMarkerStyle.LowerAlpha => $"{ToAlpha(num, false)})",
            ListMarkerStyle.UpperAlpha => $"{ToAlpha(num, true)})",
            ListMarkerStyle.LowerRoman => $"{ToRoman(num)})",
            _ => $"{num}.",
        };
    }

    // 1->a, 26->z, 27->aa (bijective base-26), upper- or lower-case.
    internal static string ToAlpha(int n, bool upper)
    {
        if (n < 1) n = 1;
        var sb = new System.Text.StringBuilder();
        while (n > 0) { n--; sb.Insert(0, (char)((upper ? 'A' : 'a') + n % 26)); n /= 26; }
        return sb.ToString();
    }

    // 1->i, 4->iv, 9->ix (lowercase Roman numerals).
    internal static string ToRoman(int n)
    {
        if (n < 1) return n.ToString();
        int[] vals = { 1000, 900, 500, 400, 100, 90, 50, 40, 10, 9, 5, 4, 1 };
        string[] syms = { "m", "cm", "d", "cd", "c", "xc", "l", "xl", "x", "ix", "v", "iv", "i" };
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < vals.Length && n > 0; i++)
            while (n >= vals[i]) { sb.Append(syms[i]); n -= vals[i]; }
        return sb.ToString();
    }

    // Draws a list item's marker (bullet glyph or number) right-aligned just left of the text (small
    // fixed gap), so the marker hugs the content regardless of its width. No-op for non-list paragraphs.
    // The marker takes the item's own text styling (its first run: size, family, weight, colour) so a
    // heading / coloured / enlarged list item gets a matching bullet or number instead of a fixed
    // small black default. Instance method so it can fall back to the editor's default font/size.
    // Test hook: when set, every marker drawn is recorded — numbering is decided by a walk that skips the
    // paragraphs it culls, and nothing else observable says which number a visible item got.
    internal List<(Paragraph p, int num)>? DrawnListMarkers;

    // `baseline` is the baseline of the item's first line (LineBaseline), and the marker sits on it (#105): it was
    // drawn from the line's top, so with any line spacing above the text it stood higher than the text beside it.
    private void DrawListMarker(DrawingContext context, Paragraph p, int num, double textLeft, double baseline)
    {
        if (p.ListType == ListKind.None) return;
        DrawnListMarkers?.Add((p, num));
        string m = ListMarkerText(p.ListType, p.ListMarker, num);
        Run? first = null;
        foreach (var inl in p.Inlines) if (inl is Run r) { first = r; break; }
        double size = first is { FontSize: > 0 } ? first.FontSize : DefaultFontSize;
        var family = first != null && !string.IsNullOrEmpty(first.FontFamily) ? new FontFamily(first.FontFamily) : DefaultFontFamily;
        var weight = first?.FontWeight ?? FontWeight.Normal;
        // The marker follows the first run, heading or not (a heading's format is on its runs). With no run
        // yet, it takes the heading's preset — the format the first typed character will get.
        if (first == null && p.HeadingLevel is >= 1 and <= 6)
        {
            size = HeadingFontSize(p.HeadingLevel);
            weight = FontWeight.Bold;
        }
        var brush = first?.Foreground ?? AutoForeground;
        var ft = new FormattedText(m, System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, new Typeface(family, FontStyle.Normal, weight), PtToPx(size), brush);
        const double gap = 6;
        context.DrawText(ft, new Point(textLeft - gap - ft.Width, baseline - ft.Baseline));
    }

    // An empty list item's marker sits on the baseline the first typed character will have. An empty layout has no
    // line to read one from (the marker went above the paragraph), so measure a copy holding one character in the
    // empty run's format — not cached: the copy is thrown away. Top level and table cells alike (the cell walk missed
    // it, 1.4.0 audit).
    private double EmptyItemBaseline(Paragraph p, double wrapWidth, double top)
    {
        var probe = (Paragraph)p.Clone();
        if (probe.Inlines.FirstOrDefault() is Run pr) pr.Text = "X";
        else probe.Inlines.Add(new Run { Text = "X" });
        return LineBaseline(CreateTextLayout(probe, wrapWidth), 0, top);
    }

    // The baseline, in document coordinates, of the line holding `charIndex` in a layout drawn with its top at `top`.
    private static double LineBaseline(Avalonia.Media.TextFormatting.TextLayout layout, int charIndex, double top)
    {
        var lines = layout.TextLines;
        if (lines.Count == 0) return top;
        int li = Math.Clamp(layout.GetLineIndexFromCharacterIndex(charIndex, false), 0, lines.Count - 1);
        double lineTop = 0;
        for (int i = 0; i < li; i++) lineTop += lines[i].Height;
        return top + lineTop + lines[li].Baseline;
    }

    // A cheap content+formatting fingerprint of a paragraph; when it (and the wrap width) are unchanged
    // the cached TextLayout can be reused. Iterating inlines to hash is far cheaper than re-shaping, and
    // it can never go stale silently the way a manual dirty-flag would. Over-invalidation (e.g. a brush
    // re-instantiated to the same colour) is harmless — it just rebuilds.
    // Caution: brushes are hashed by GetHashCode (identity for mutable brushes), so MUTATING a brush's
    // colour in place (same instance) won't change the signature and the layout would render stale.
    // Formatting commands must assign a NEW brush instead of mutating an existing run's brush.
    internal static long ParagraphSig(Paragraph p)
    {
        unchecked
        {
            long h = 1469598103934665603; // FNV-1a 64-bit offset basis
            void Mix(long v) { h = (h ^ v) * 1099511628211; }
            void MixStr(string? s) { if (s == null) { Mix(0); return; } foreach (char ch in s) Mix(ch); Mix(s.Length + 1); }
            // Wide values (a double's bits, a nested signature) through Avalanche first — see there.
            void MixWide(long v) => Mix(Avalanche(v));

            Mix((long)p.TextAlignment);
            MixWide(BitConverter.DoubleToInt64Bits(p.LineHeight));
            MixWide(BitConverter.DoubleToInt64Bits(p.LineSpacing));
            MixWide(BitConverter.DoubleToInt64Bits(p.Indent));
            Mix((long)p.ListType);
            Mix((long)p.ListMarker);
            Mix(p.ListLevel);
            Mix(p.HeadingLevel); // now drives the layout (heading size/weight applied in BuildTextLayout)
            foreach (var t in p.TabStops)
            {
                MixWide(BitConverter.DoubleToInt64Bits(t.Position));
                Mix((int)t.Alignment * 16 + (int)t.Leader + 1);
            }
            foreach (var inl in p.Inlines)
            {
                if (inl is Run r)
                {
                    MixStr(r.Text);
                    MixStr(r.FontFamily);
                    MixStr(r.NavigateUri);
                    MixWide(BitConverter.DoubleToInt64Bits(r.FontSize));
                    Mix((long)r.FontWeight);
                    Mix((long)r.FontStyle);
                    Mix(r.Foreground?.GetHashCode() ?? 0);
                    Mix(r.Background?.GetHashCode() ?? 0);
                    if (r.TextDecorations != null)
                        foreach (var d in r.TextDecorations) Mix((long)d.Location + 101);
                }
                else if (inl is InlineImage img)
                {
                    Mix(7);
                    MixWide(BitConverter.DoubleToInt64Bits(img.Width));
                    MixWide(BitConverter.DoubleToInt64Bits(img.Height));
                    // Identity only — never the Image getter here: it lazily decodes RawBytes, and
                    // the signature must stay cheap (and decode-free) on every cache lookup (N6-2).
                    Mix(img.RawBytes?.GetHashCode() ?? img.Image?.GetHashCode() ?? 0);
                }
                else if (inl is InlineTable it)
                {
                    // The inline table reserves a run-sized box in this paragraph's layout, so its size
                    // must be part of the signature: a cell edit, a row/column change or a width resize
                    // has to invalidate the host paragraph's cached layout. Fold in the table's dimensions
                    // and a recursive signature of every cell paragraph (covers text edits at any depth).
                    Mix(13);
                    MixWide(BlockSig(it.Table));
                }
            }
            return h;
        }
    }

    // What a cached layout is checked against: the paragraph's signature, and what the document adds to it. (For every
    // paragraph, with tab stops or not: one may stand in a table inside this one.)
    private long LayoutSig(Paragraph p)
    {
        long sig = ParagraphSig(p);
        return Document is { } d && !double.IsNaN(d.DefaultTabStop) ? Avalanche(sig ^ BitConverter.DoubleToInt64Bits(d.DefaultTabStop)) : sig;
    }

    // Signature of one block inside an inline table's cell, for folding into the host paragraph's
    // ParagraphSig. Only the fields that move the block's laid-out box matter — an image's display
    // size and identity, a nested grid's dimensions and its own cells' contents.
    private static long BlockSig(Block b)
    {
        unchecked
        {
            long h = 1469598103934665603;
            void Mix(long v) { h = (h ^ Avalanche(v)) * 1099511628211; }
            switch (b)
            {
                case Paragraph p: return ParagraphSig(p);
                case ImageBlock img:
                    Mix(31);
                    Mix(BitConverter.DoubleToInt64Bits(img.Width));
                    Mix(BitConverter.DoubleToInt64Bits(img.Height));
                    Mix(img.RawBytes?.GetHashCode() ?? img.Image?.GetHashCode() ?? 0);
                    return h;
                case DividerBlock: return 37;
                case TableBlock tb:
                    Mix(41); Mix(tb.Rows); Mix(tb.Columns);
                    foreach (var w in tb.ColumnWidths) Mix(BitConverter.DoubleToInt64Bits(w));
                    foreach (var rh in tb.RowHeights) Mix(BitConverter.DoubleToInt64Bits(rh));
                    for (int r = 0; r < tb.Rows; r++)
                        for (int c = 0; c < tb.Columns; c++)
                        {
                            Mix(r < tb.ColSpans.Count && c < tb.ColSpans[r].Count ? tb.ColSpans[r][c] : 1);
                            Mix(r < tb.RowSpans.Count && c < tb.RowSpans[r].Count ? tb.RowSpans[r][c] : 1);
                        }
                    foreach (var (_, _, cell) in tb.LogicalCells())
                    {
                        Mix((int)cell.VerticalAlignment);
                        foreach (var cb in cell.Blocks) Mix(BlockSig(cb));
                    }
                    return h;
                default: return 43;
            }
        }
    }

    // SplitMix64's finalizer: every input bit reaches every output bit. FNV's step — xor, then multiply by an
    // odd constant — only carries a difference UPWARD, so two values that differ only in their high bits (a
    // double's sign and exponent: NaN vs 1.5 differ in bits 62-63 alone) left the signatures differing only
    // there, and two such changes in one edit could cancel. Measured 2026-09-28 by the fuzz's height oracle:
    // select all + line spacing turned a paragraph's AND its inline table's cell LineSpacing from NaN to 1.5,
    // the host's signature came out unchanged (1 in 28 value/heading pairs), and it kept its old layout and
    // height. Characters are small and go in plain; everything wide goes through here first.
    private static long Avalanche(long x)
    {
        unchecked
        {
            ulong z = (ulong)x;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return (long)(z ^ (z >> 31));
        }
    }

    internal Avalonia.Media.TextFormatting.TextLayout BuildTextLayout(Paragraph p, double maxWidth,
        int preeditOffset = -1, string? preeditText = null)
    {
        // IME composition is transient and paragraph-local; never serve/store it from the cache.
        bool hasPreedit = !string.IsNullOrEmpty(preeditText) && preeditOffset >= 0;
        if (hasPreedit) return CreateTextLayout(p, maxWidth, preeditOffset, preeditText);

        // Trusted pass (no content change since the last build): skip the signature hash and reuse
        // the same-width cached layout directly. Falls through to the verified path on a width/miss.
        var auto = AutoForeground;
        if (_trustLayoutCache && _layoutCache.TryGetValue(p, out var trusted) && trusted.Width == maxWidth && trusted.Auto == auto)
        {
            trusted.Stamp = ++_layoutStamp;
            return trusted.Layout;
        }
        long sig = LayoutSig(p);
        if (_layoutCache.TryGetValue(p, out var cached) && cached.Width == maxWidth && cached.Sig == sig && cached.Auto == auto)
        {
            cached.Stamp = ++_layoutStamp;
            return cached.Layout;
        }

        var layout = CreateTextLayout(p, maxWidth);
        // Entries for deleted paragraphs are never re-accessed and would linger; past a generous cap,
        // drop the ones no longer in the document (live entries survive and aren't reshaped) instead
        // of clearing wholesale. (The per-render bound is TrimLayoutCache; this covers walks with no render.)
        if (_layoutCache.Count > _layoutPruneAt)
        {
            PruneLayoutCaches();
            // A prune that leaves the cache over the cap — every entry live — must not run again on the next build:
            // one render of a table with more than 10,000 cells builds a layout per cell, so each build walked the
            // whole document for nothing, and 20,000 cells took 77 s to draw (1.3.0 audit). Doubling keeps it amortized.
            _layoutPruneAt = Math.Max(LayoutPruneCap, 2 * _layoutCache.Count);
        }
        _layoutCache[p] = new LayoutEntry(sig, maxWidth, auto, layout) { Stamp = ++_layoutStamp };
        return layout;
    }

    private const int LayoutPruneCap = 10000;
    private int _layoutPruneAt = LayoutPruneCap;

    // Builds a paragraph's TextLayout — NOT cached. BuildTextLayout caches it; ParagraphHeight measures with it
    // and lets it go, which is what keeps the cache from holding the whole document (see _heightCache).
    private Avalonia.Media.TextFormatting.TextLayout CreateTextLayout(Paragraph p, double maxWidth,
        int preeditOffset = -1, string? preeditText = null)
    {
        var defaultFamily = DefaultFontFamily;
        double defaultSize = DefaultFontSize; // pt; kept in pt for the run-size fallback below
        var defaultProps = new Avalonia.Media.TextFormatting.GenericTextRunProperties(
            new Typeface(defaultFamily), PtToPx(defaultSize), null, AutoForeground);

        // A heading's look is on its runs (HeadingStyle); the preset here is only for text not typed yet — the
        // composition fallback and the line height of an empty heading.
        bool heading = p.HeadingLevel is >= 1 and <= 6;
        double headingSize = heading ? HeadingFontSize(p.HeadingLevel) : 0;
        // A paragraph with no character stands as its first one will make it: in its empty run's format.
        bool noText = GetParagraphLength(p) == 0;
        if (noText && TypingSource(p, 0).Run is { } typed)
        {
            defaultSize = DrawnRunSize(typed, defaultSize);
            defaultProps = new Avalonia.Media.TextFormatting.GenericTextRunProperties(
                new Typeface(string.IsNullOrEmpty(typed.FontFamily) ? defaultFamily : new FontFamily(typed.FontFamily), typed.FontStyle, typed.FontWeight),
                PtToPx(defaultSize), null, DrawnForeground(typed) ?? AutoForeground, typed.Background);
            heading = false; // the run says it all
        }

        var segs = new List<LayoutSeg>();
        double maxRunPt = 0; // largest run size (pt) in the paragraph; drives proportional line spacing
        Avalonia.Media.TextFormatting.GenericTextRunProperties PropsOf(Run r, TextDecorationCollection? decos)
        {
            var family = string.IsNullOrEmpty(r.FontFamily) ? defaultFamily : new FontFamily(r.FontFamily);
            var weight = r.FontWeight;
            var typeface = new Typeface(family, r.FontStyle, weight);
            double size = DrawnRunSize(r, defaultSize); // pt
            if (size > maxRunPt) maxRunPt = size;
            return new Avalonia.Media.TextFormatting.GenericTextRunProperties(
                typeface,
                PtToPx(size),
                decos,
                DrawnForeground(r) ?? AutoForeground, // a link without its own colour: link blue
                r.Background);
        }
        foreach (var inline in p.Inlines)
        {
            if (inline is Run r && !string.IsNullOrEmpty(r.Text))
                segs.Add(new LayoutSeg { Text = r.Text, Props = PropsOf(r, DrawnDecorations(r)) }); // a link: underlined
            else if (inline is InlineImage img)
            {
                var imageSize = new Size(img.Width > 0 ? img.Width : 16, img.Height > 0 ? img.Height : 16);
                segs.Add(new LayoutSeg
                {
                    Picture = at => PictureToDraw(img, imageSize.Width, imageSize.Height, OutOfView(at.Y, imageSize.Height)),
                    ImageSize = imageSize,
                    Props = defaultProps
                });
            }
            else if (inline is InlineTable itbl)
            {
                // Measure the wrapped table from its own column widths; the inline run occupies that box
                // and delegates drawing to the recursive primitive at its document-space origin. P2 draws
                // with no chrome — caret/selection/handles inside an inline table arrive with P3/P4.
                var box = LayoutTable(itbl.Table, 0, 0);
                var tableRef = itbl.Table;
                segs.Add(new LayoutSeg
                {
                    // Reserve InlineTablePad on every side so text doesn't touch the border; the table is
                    // drawn inset by that pad (record origin + pad).
                    TableSize = new Size(box.TableWidth + 2 * InlineTablePad, box.TotalHeight + 2 * InlineTablePad),
                    Props = defaultProps,
                    // Don't paint here: a DrawableTextRun.Draw can't thread the caret/selection back to the
                    // render walk. Just record the table's document-space origin; the paragraph render
                    // flushes the list right after layout.Draw, drawing each via DrawNestedTable with full
                    // chrome (caret/selection by ref) so a caret inside an inline-table cell renders.
                    DrawTable = (_, origin) => _inlineTableDraws.Add((tableRef, new Point(origin.X + InlineTablePad, origin.Y + InlineTablePad)))
                });
            }
        }

        if (!string.IsNullOrEmpty(preeditText) && preeditOffset >= 0)
        {
            // The composition is drawn with the formatting its committed text will get — the run it is
            // about to make — plus the composition underline. It used to be hardcoded to the body face at
            // the body size, so composing inside a heading (or in any run with its own size, font or
            // colour) showed the syllable small and unstyled and then snapped to its real size the moment
            // the IME committed. An empty paragraph has no run to read, hence the heading's preset.
            var src = ComposedRun(p, preeditOffset) ?? HeadingStyle.EmptyRun(p.HeadingLevel);
            SplicePreedit(segs, preeditOffset, preeditText!, PropsOf(src,
                RunDecorations.Make(underline: true, RunDecorations.Has(src.TextDecorations, TextDecorationLocation.Strikethrough))));
        }

        // Line spacing (HWP "글자에 따라"): line box = largest font size × ratio. An absolute LineHeight
        // applies only when LineSpacing is unset; with neither set, the HWP default 160%.
        double lh;
        if (double.IsNaN(p.LineSpacing) && !double.IsNaN(p.LineHeight)) lh = p.LineHeight;
        else
        {
            double ratio = double.IsNaN(p.LineSpacing) ? DefaultLineSpacing : p.LineSpacing;
            double basePt = maxRunPt > 0 ? maxRunPt : (heading ? headingSize : defaultSize);
            lh = ratio * PtToPx(basePt);
            // Avalonia's LineHeight is an exact override (its additive LineSpacing is internal), so it would
            // clamp a line holding an inline image/table taller than the box onto the next line. Such a
            // paragraph falls back to natural stacking, where the line grows to the object.
            foreach (var s in segs)
                if (Math.Max(s.ImageSize.Height, s.TableSize.Height) > lh) { lh = double.NaN; break; }
        }
        var paraProps = new Avalonia.Media.TextFormatting.GenericTextParagraphProperties(
            FlowDirection.LeftToRight,
            p.TextAlignment,
            true,
            false,
            defaultProps,
            TextWrapping.Wrap,
            lh,
            0,
            0);

        LayoutsBuilt++;
        var tabs = new List<TabPlace>();
        if (HasTabStops(p) && SplitAtTabs(segs, tabs) is { } split)
            return LayoutWithTabStops(split, tabs, p, paraProps, Math.Max(1, maxWidth), Document?.DefaultTabStop ?? double.NaN);
        return new Avalonia.Media.TextFormatting.TextLayout(
            new ParagraphTextSource(segs), paraProps, null, Math.Max(1, maxWidth));
    }

    // The layout a paragraph is actually RENDERED with. While the IME composes, the preedit text is
    // spliced into the caret's paragraph, so it is taller (or wraps further) than its stored content —
    // a measure walk that rebuilds it without the composition sizes the box for text that isn't what
    // gets drawn. Every other paragraph takes the plain cached layout. The preedit build is deliberately
    // uncached (it is transient), so this costs one extra shaping pass for the paragraph being composed
    // into, and nothing at all when no composition is active.
    private Avalonia.Media.TextFormatting.TextLayout PreeditAwareLayout(Paragraph p, double width)
        => !string.IsNullOrEmpty(_preeditText) && ReferenceEquals(_caretPosition.Paragraph, p)
            ? BuildTextLayout(p, width, _caretPosition.Offset, _preeditText)
            : BuildTextLayout(p, width);

    // A paragraph's layout height at `width` without keeping its layout: what Measure, pagination and the
    // walks that only step past a paragraph need. Always equal to BuildTextLayout(p, width).Height — the same
    // trusted-pass shortcut, the same signature check, and a cached layout's own height when there is one.
    internal double ParagraphHeight(Paragraph p, double width) => HeightEntryFor(p, width).Height;

    private HeightEntry HeightEntryFor(Paragraph p, double width)
    {
        if (_trustLayoutCache && _heightCache.TryGetValue(p, out var trusted) && trusted.Width == width) return trusted;
        long sig = LayoutSig(p);
        if (_heightCache.TryGetValue(p, out var e) && e.Width == width && e.Sig == sig) return e;
        if (_carriedHeights != null && _carriedHeights.TryGetValue((sig, width), out var carried))
        {
            _heightCache.AddOrUpdate(p, carried);
            return carried;
        }
        double h;
        if (_layoutCache.TryGetValue(p, out var c) && c.Width == width && c.Sig == sig) h = c.Layout.Height;
        // A cached layout gone stale is almost always the paragraph being edited, on screen: rebuild it into
        // the cache, or the render right after this measure would shape it a second time.
        else if (_layoutCache.ContainsKey(p)) h = BuildTextLayout(p, width).Height;
        else h = CreateTextLayout(p, width).Height;
        var entry = new HeightEntry(sig, width, h);
        _heightCache.AddOrUpdate(p, entry);
        return entry;
    }

    // Where each line of the paragraph ends, from its top (the last is the paragraph's height): pagination's
    // line atoms, from the layout's own line tops — the same geometry Render draws at. Only paragraphs that
    // straddle a page boundary ask, about one per page, so it is cached with the height rather than per call.
    private double[] LineBottoms(Paragraph p, double width)
    {
        var entry = HeightEntryFor(p, width);
        if (entry.LineBottoms is { } cached) return cached;
        var layout = BuildTextLayout(p, width);
        var lines = layout.TextLines;
        var bottoms = new double[lines.Count];
        for (int li = 1; li <= lines.Count; li++)
            bottoms[li - 1] = li < lines.Count ? layout.HitTestTextPosition(lines[li].FirstTextSourceIndex).Y : layout.Height;
        return entry.LineBottoms = bottoms;
    }

    // Everything shaped for the document: layouts, heights and table geometry. For changes the signatures
    // can't see (the default font, the page width mode) and for a new document.
    // carryHeights: for the same document in other objects; see _carriedHeights.
    private void ClearLayoutCaches(bool carryHeights = false)
    {
        if (!carryHeights) _carriedHeights = null;
        else
        {
            _carriedHeights ??= new(); // two undos before a measure: the second finds only what the first carried
            foreach (var (_, e) in _heightCache) _carriedHeights[(e.Sig, e.Width)] = e;
        }
        _layoutCache.Clear();
        _heightCache.Clear();
        _tableLayoutCache.Clear();
    }

    // After a render: drop the least recently used layouts until LayoutKeep remain — but never one this render
    // used (stamped after `renderStart`): a wide table can show more cells than that, and a frame's own working set
    // evicted would be reshaped on the next caret blink. Without it the cache held every paragraph ever DRAWN,
    // and scrolling once to the end draws all of them. A dropped paragraph that comes back into view is shaped
    // again — CPU only; its height is still cached, so nothing moves.
    private void TrimLayoutCache(long renderStart)
    {
        if (_layoutCache.Count <= LayoutKeep + LayoutTrimSlack) return;
        var old = new List<KeyValuePair<Paragraph, LayoutEntry>>();
        foreach (var kv in _layoutCache) if (kv.Value.Stamp <= renderStart) old.Add(kv);
        old.Sort((a, b) => a.Value.Stamp.CompareTo(b.Value.Stamp));
        for (int i = 0; i < old.Count && _layoutCache.Count > LayoutKeep; i++) _layoutCache.Remove(old[i].Key);
    }

    internal int LayoutCacheCount => _layoutCache.Count; // test hook
    internal int LayoutsBuilt; // test hook: paragraphs shaped so far

    // The 10,000-entry cap above was the only thing that ever pruned, and a Dictionary keyed by paragraph keeps a
    // paragraph an edit removed — with its TextLayout, ~30 KB each, and through the layout's picture callback its
    // InlineImage's bytes — until then. Measured 2026-09-28 (Tests.Render LayoutCacheProbe, real Skia): a
    // 2,000-paragraph document rewritten by "select all + type" and a paste, four times, held 346 MB of managed
    // heap, 76 MB after the prune finally ran; 40 MB of inline pictures deleted by editing stayed alive (undo
    // history dropped) until the cache was cleared. Now every content edit also schedules a prune, one second
    // after the last one: the walk costs ~2 ms at 2,000 paragraphs and ~3.4 ms at 8,000, too much per keystroke
    // and nothing once per pause. A pruned entry was, by definition, not in the document, so nothing reshapes.
    private DispatcherTimer? _layoutPruneTimer;

    private void ScheduleLayoutCachePrune()
    {
        if (_layoutPruneTimer == null)
        {
            _layoutPruneTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _layoutPruneTimer.Tick += (_, _) => RunScheduledLayoutCachePrune();
        }
        _layoutPruneTimer.Stop();
        _layoutPruneTimer.Start();
    }

    // The timer's tick; internal so a test can fire it without waiting a second of real time.
    internal void RunScheduledLayoutCachePrune()
    {
        _layoutPruneTimer?.Stop();
        PruneLayoutCaches();
    }

    internal bool LayoutCachePruneScheduled => _layoutPruneTimer?.IsEnabled == true; // test hook

    // Drops cache entries for paragraphs/tables no longer in the document (e.g. deleted while editing),
    // keeping the live ones so nothing reshapes on the next frame.
    internal void PruneLayoutCaches()
    {
        if (Document == null) { ClearLayoutCaches(); return; }
        var liveParas = new HashSet<Paragraph>(GetAllParagraphsInOrder());
        foreach (var key in _layoutCache.Keys.ToList())
            if (!liveParas.Contains(key)) _layoutCache.Remove(key);
        // Nested and inline tables are live too; collecting only the top-level ones evicted their
        // (still-used) geometry every prune, forcing a full re-measure on the next frame.
        var liveTables = new HashSet<TableBlock>();
        CollectTables(Document.Blocks, liveTables);
        foreach (var key in _tableLayoutCache.Keys.ToList())
            if (!liveTables.Contains(key)) _tableLayoutCache.Remove(key);
    }

    // Every table in the document at any depth: top level, nested in a cell, or inline in a paragraph.
    private static void CollectTables(System.Collections.Generic.IEnumerable<Block> blocks, HashSet<TableBlock> into)
    {
        foreach (var b in blocks)
        {
            if (b is TableBlock tb)
            {
                into.Add(tb);
                foreach (var (_, _, cell) in tb.LogicalCells()) CollectTables(cell.Blocks, into);
            }
            else if (b is Paragraph p)
            {
                foreach (var inl in p.Inlines)
                    if (inl is InlineTable it)
                    {
                        into.Add(it.Table);
                        foreach (var (_, _, cell) in it.Table.LogicalCells()) CollectTables(cell.Blocks, into);
                    }
            }
        }
    }

    // The run that shows the format of what is being composed: TypedRun's. Over a selection that is what typing finds once
    // the selection is gone, so it is asked of a copy of its first paragraph without it.
    private Run? ComposedRun(Paragraph p, int offset)
    {
        if (OrderedTextSelection() is not { } sel) return TypedRun(p, offset);
        var first = sel.Start.Paragraph!;
        var copy = (Paragraph)first.Clone();
        int end = ReferenceEquals(sel.End.Paragraph, first) ? sel.End.Offset : GetParagraphLength(first);
        DeleteLocalText(copy, sel.Start.Offset, end - sel.Start.Offset);
        return TypedRun(copy, sel.Start.Offset);
    }

    // Inserts the IME preedit text at a character offset, splitting a text segment if needed.
    private static void SplicePreedit(List<LayoutSeg> segs, int offset, string preedit,
        Avalonia.Media.TextFormatting.TextRunProperties preeditProps)
    {
        int idx = 0;
        for (int i = 0; i < segs.Count; i++)
        {
            int len = segs[i].Text != null ? segs[i].Text!.Length : 1;
            if (offset <= idx + len)
            {
                int local = offset - idx;
                var pre = new LayoutSeg { Text = preedit, Props = preeditProps };
                if (segs[i].Text != null && local > 0 && local < len)
                {
                    var left = new LayoutSeg { Text = segs[i].Text!.Substring(0, local), Props = segs[i].Props };
                    var right = new LayoutSeg { Text = segs[i].Text!.Substring(local), Props = segs[i].Props };
                    segs[i] = left;
                    segs.Insert(i + 1, pre);
                    segs.Insert(i + 2, right);
                }
                else if (local <= 0)
                {
                    segs.Insert(i, pre);
                }
                else
                {
                    segs.Insert(i + 1, pre);
                }
                return;
            }
            idx += len;
        }
        segs.Add(new LayoutSeg { Text = preedit, Props = preeditProps });
    }

    // The top-level block containing p, at any nesting depth. Delegates to the single parent-chain
    // walker (this used to be a second, one-level copy that missed nested/inline tables — so a paste
    // target or a clipboard block capture anchored inside one silently fell back to the document end).
    private Block? FindTopLevelBlock(Paragraph p)
        => Document != null ? TextRange.TopLevelBlockOf(Document, p) : null;

    private void InsertParsedDocument(FlowDocument parsed)
    {
        if (Document == null) return;

        // Inline-only single paragraph: paste inline at the caret to keep the current line's flow.
        // Carries every inline — runs, pictures and inline tables. Taking only the first two dropped an
        // inline table pasted with text around it, from another instance of this editor (round 35); the
        // capability filter (AdaptToCapabilities) has already run by now.
        if (parsed.Blocks.Count == 1 && parsed.Blocks[0] is Paragraph sp && _caretPosition.Paragraph != null)
        {
            var inlines = new List<Inline>();
            foreach (var inl in sp.Inlines) inlines.Add((Inline)inl.Clone());
            if (inlines.Count > 0) { InsertInlines(inlines); return; }
        }

        // Otherwise splice the parsed blocks in at the caret (splitting the caret paragraph).
        InsertBlocksAtCaret(parsed.Blocks);
    }

    // Inserts a list of blocks at the caret, splitting the caret paragraph so the paste lands AT the
    // caret (Word/HWP behaviour): the first pasted paragraph continues the caret line, the last merges
    // with the text after the caret, and any blocks between become siblings. Works whether the caret is
    // in a top-level paragraph or a table cell — a pasted table nests in the cell (P4-2b), the same as
    // InsertTable does there. Falls back to a plain after-block splice when the caret isn't in a normal
    // paragraph.
    internal void InsertBlocksAtCaret(System.Collections.Generic.IReadOnlyList<Block> blocks)
    {
        if (Document == null || blocks.Count == 0) return;
        if (_selectionStart != _selectionEnd) DeleteSelectionCore();

        var p = _caretPosition.Paragraph;
        System.Collections.Generic.IList<Block>? container = p?.Parent switch
        {
            FlowDocument d => d.Blocks,
            TableCell tc => tc.Blocks,
            _ => null
        };
        bool inCell = p?.Parent is TableCell;
        int pi = container != null && p != null ? container.IndexOf(p) : -1;
        if (container == null || p == null || pi < 0)
        {
            InsertBlocksAfterCaretBlock(blocks);
            return;
        }

        // Clone the sources so callers' lists (e.g. the internal clipboard) stay reusable.
        var src = new List<Block>(blocks.Count);
        foreach (var b in blocks) if (b.Clone() is Block cl) src.Add(cl);
        TableNesting.Flatten(src, TableNesting.Max - TableNesting.DepthAt(p));
        if (src.Count == 0) return;

        // One rule for both controls (2026-11-08) — the same paste had saved as different JSON in the two: the first pasted
        // paragraph joins the text before the caret and the last the text after it; a side that is EMPTY takes the format
        // of the pasted paragraph joining it (a list or heading pasted onto an empty line stays one); runs of equal format
        // rejoin and nothing empty is left behind; the caret ends after the pasted content.
        int caretAt = _caretPosition.Offset;
        bool headEmpty = caretAt == 0, tailEmpty = caretAt >= BuildPlain(p).Length;

        // Split the caret paragraph: p keeps the head; tail takes the inlines after the caret (same props).
        int splitAt = SplitInlinesAt(p, caretAt);
        // The tail continues the same paragraph, so it keeps the source's full format (heading level
        // included — unlike Enter, this is a split of one logical paragraph, not a new one).
        var tail = new Paragraph();
        tail.CopyFormatFrom(p);
        while (p.Inlines.Count > splitAt)
        {
            var inl = p.Inlines[splitAt];
            p.Inlines.RemoveAt(splitAt);
            inl.Parent = tail;
            tail.Inlines.Add(inl);
        }

        // Merge the first pasted paragraph into the head line.
        bool headJoined = false;
        if (src[0] is Paragraph fp)
        {
            headJoined = true;
            if (headEmpty) { p.CopyFormatFrom(fp); p.Inlines.Clear(); }
            foreach (var inl in fp.Inlines.ToList()) { fp.Inlines.Remove(inl); inl.Parent = p; p.Inlines.Add(inl); }
            src.RemoveAt(0);
            TidyPasted(p);
            // Single-paragraph block paste: splice inline into `p` and keep the caret right after the pasted
            // content instead of dropping an empty tail and falling back to container[0].
            if (src.Count == 0)
            {
                int caretOffInP = p.Inlines.Sum(InlineLen);
                if (!tailEmpty)
                {
                    foreach (var inl in tail.Inlines.ToList()) { tail.Inlines.Remove(inl); inl.Parent = p; p.Inlines.Add(inl); }
                    TidyPasted(p);
                }
                if (p.Inlines.Count == 0) p.Inlines.Add(new Run { Text = "", Parent = p });
                UpdateParents(Document);
                if (inCell) InvalidateMeasure();
                _caretPosition = new TextPointer(p, caretOffInP);
                _selectionStart = new TextPointer(p, caretOffInP);
                _selectionEnd = new TextPointer(p, caretOffInP);
                return;
            }
        }
        // Merge the last pasted paragraph into the tail (prepended before the original tail text). The
        // caret lands right after that pasted text; otherwise at the start of the tail.
        int caretOff = 0;
        bool caretInTail = false;
        if (src.Count > 0 && src[^1] is Paragraph lp)
        {
            if (tailEmpty) { tail.CopyFormatFrom(lp); tail.Inlines.Clear(); }
            var moved = lp.Inlines.ToList();
            int pos = 0;
            foreach (var inl in moved) { lp.Inlines.Remove(inl); inl.Parent = tail; tail.Inlines.Insert(pos++, inl); }
            caretOff = moved.Sum(InlineLen);
            src.RemoveAt(src.Count - 1);
            TidyPasted(tail);
            caretInTail = true;
        }
        if (p.Inlines.Count == 0) p.Inlines.Add(new Run { Text = "" });
        if (tail.Inlines.Count == 0) tail.Inlines.Add(new Run { Text = "" });

        int at = pi + 1;
        foreach (var b in src) container.Insert(at++, b);
        tail.Parent = p.Parent;
        container.Insert(at, tail);
        // An empty side left next to a pasted block is not text anyone wrote: drop it, and let the normalization in
        // UpdateParents put back a paragraph only where a block needs one (the edges, between two blocks).
        Block? lastBlock = src.Count > 0 ? src[^1] : null;
        if (!headJoined && BuildPlain(p).Length == 0 && !p.Inlines.Any(i => i is not Run)) container.Remove(p);
        if (!caretInTail && BuildPlain(tail).Length == 0 && !tail.Inlines.Any(i => i is not Run)) container.Remove(tail);
        UpdateParents(Document);
        if (inCell) InvalidateMeasure(); // the cell grew -> table row height reflows

        var caretPara = tail;
        if (!caretInTail && !container.Contains(tail))
        {
            // The paragraph after the last pasted block (the normalization guarantees one).
            caretPara = p;
            int li = lastBlock != null ? container.IndexOf(lastBlock) : -1;
            for (int i = li + 1; i < container.Count; i++)
                if (container[i] is Paragraph after) { caretPara = after; break; }
            caretOff = 0;
        }
        _caretPosition = new TextPointer(caretPara, caretOff);
        _selectionStart = new TextPointer(caretPara, caretOff);
        _selectionEnd = new TextPointer(caretPara, caretOff);
    }

    // A pasted seam: drop empty runs when there is anything else (keep one when there is nothing), rejoin equal-format runs.
    private static void TidyPasted(Paragraph p)
    {
        if (p.Inlines.Any(i => !(i is Run r && string.IsNullOrEmpty(r.Text))))
            p.Inlines.RemoveAll(i => i is Run r && string.IsNullOrEmpty(r.Text));
        else if (p.Inlines.Count > 1)
            p.Inlines.RemoveRange(1, p.Inlines.Count - 1);
        if (p.Inlines.Count == 0) p.Inlines.Add(new Run { Text = "", Parent = p });
        TextRange.CoalesceRuns(p);
    }

    // Plain after-block splice (the fallback): inserts cloned blocks after the caret's block — into the
    // enclosing cell when the caret is in one, else the document top level. Used when the caret isn't in
    // a normal paragraph.
    private void InsertBlocksAfterCaretBlock(System.Collections.Generic.IReadOnlyList<Block> blocks)
    {
        if (Document == null) return;
        var (container, at) = BlockInsertTarget();
        var src = new List<Block>(blocks.Count);
        foreach (var b in blocks) if (b.Clone() is Block cl) src.Add(cl);
        TableNesting.Flatten(src, TableNesting.Max - TableNesting.DepthAt(_caretPosition.Paragraph));
        Paragraph? lastPara = null;
        foreach (var cl in src)
        {
            container.Insert(at++, cl);
            if (cl is Paragraph bp) lastPara = bp;
            else if (cl is TableBlock tbb && tbb.Rows > 0 && tbb.Columns > 0) lastPara = tbb.LogicalCells().Select(x => x.cell.Para).LastOrDefault() ?? tbb.Cells[tbb.Rows - 1][tbb.Columns - 1].Para;
        }
        UpdateParents(Document);
        if (!ReferenceEquals(container, Document.Blocks)) InvalidateMeasure(); // cell grew -> table reflows
        if (lastPara != null)
        {
            _caretPosition = new TextPointer(lastPara, GetParagraphLength(lastPara));
            _selectionStart = new TextPointer(lastPara, _caretPosition.Offset);
            _selectionEnd = new TextPointer(lastPara, _caretPosition.Offset);
        }
    }

    // The container + index for the after-block splice fallback: the enclosing cell's block list (after
    // the caret's paragraph) when the caret is in a cell, otherwise the document's top-level list (after
    // the caret's top-level block). A pasted table nests in the cell (P4-2b) — it used to fall back to
    // top level from before nested tables rendered, landing after the whole outer table.
    private (System.Collections.Generic.IList<Block> container, int at) BlockInsertTarget()
    {
        if (Document != null && _caretPosition.Paragraph?.Parent is TableCell tc)
        {
            int pi = tc.Blocks.IndexOf(_caretPosition.Paragraph);
            return (tc.Blocks, pi >= 0 ? pi + 1 : tc.Blocks.Count);
        }
        var caretBlock = _caretPosition.Paragraph != null ? FindTopLevelBlock(_caretPosition.Paragraph) : null;
        int ti = caretBlock != null && Document != null ? Document.Blocks.IndexOf(caretBlock) : -1;
        return (Document!.Blocks, ti >= 0 ? ti + 1 : Document.Blocks.Count);
    }

    // Inserts a block where the caret is, in the caret paragraph's own block list (the document, or a cell's):
    // in the middle of the paragraph it splits and the block goes between the halves; at its start the block goes
    // before it; at its end (or in an empty one) after it — the rule the object drag has (DropBlock). Every
    // insert used to go AFTER the paragraph, so a picture pasted over a word mid-line landed below the whole
    // paragraph (user decision, 2026-09-23).
    private void InsertBlockAtCaret(Block b)
    {
        if (Document == null) return;
        MoveCaretToInsertionPoint();
        if (!TableNesting.Fits(_caretPosition.Paragraph, b)) return;
        bool before = false;
        if (_caretPosition.Paragraph is { Parent: FlowDocument or TableCell } cp)
        {
            int len = GetParagraphLength(cp);
            int off = Math.Clamp(_caretPosition.Offset, 0, len);
            if (off > 0 && off < len)
            {
                // The tail continues cp: Enter's "a heading's next line is body text" is a typing rule (as DropBlock).
                SplitParagraphAtCaret(keepHeading: true);
                _caretPosition = new TextPointer(cp, GetParagraphLength(cp)); // the block goes after the head
            }
            else if (off == 0 && len > 0) before = true;
        }
        // A block image / divider / nested table (P4-2b) inserts inside the current cell when the caret is in one.
        if (_caretPosition.Paragraph?.Parent is TableCell tc)
        {
            int pi = tc.Blocks.IndexOf(_caretPosition.Paragraph);
            int at = pi < 0 ? tc.Blocks.Count : before ? pi : pi + 1;
            tc.Blocks.Insert(at, b);
            // Guarantee a paragraph after the block so the caret has somewhere to land and type.
            if (at + 1 >= tc.Blocks.Count || tc.Blocks[at + 1] is not Paragraph)
                tc.Blocks.Insert(at + 1, new Paragraph { Inlines = { new Run { Text = "" } } });
            UpdateParents(Document);
            // Caret into a nested table's first cell (ready to fill), else the paragraph after the block.
            if (b is TableBlock nt && nt.Cells.Count > 0 && nt.Cells[0].Count > 0)
                _caretPosition = new TextPointer(nt.Cells[0][0].Para, 0);
            else if (tc.Blocks[at + 1] is Paragraph np)
                _caretPosition = new TextPointer(np, 0);
            CollapseSelectionToCaret();
            Focus();
            InvalidateMeasure(); // the cell grew -> table row height reflows
            ResetCaretBlink();
            return;
        }
        int insertIndex = Document.Blocks.Count;
        var caretBlock = _caretPosition.Paragraph != null ? FindTopLevelBlock(_caretPosition.Paragraph) : null;
        if (caretBlock != null)
        {
            int i = Document.Blocks.IndexOf(caretBlock);
            if (i >= 0) insertIndex = before && ReferenceEquals(caretBlock, _caretPosition.Paragraph) ? i : i + 1;
        }
        Document.Blocks.Insert(insertIndex, b);
        UpdateParents(Document); // NormalizeBlocks guarantees a paragraph exists after b

        // Place the caret so the user can keep going without a click: into a new table's first cell
        // (ready to fill it), otherwise the paragraph right after the block (you can't type into an
        // image). ResetCaretBlink re-measures (the new block grows the scroll extent) and scrolls it
        // into view, instead of leaving only its top edge showing until the next click.
        if (b is TableBlock tbl && tbl.Cells.Count > 0 && tbl.Cells[0].Count > 0)
            _caretPosition = new TextPointer(tbl.Cells[0][0].Para, 0);
        else
            for (int k = insertIndex + 1; k < Document.Blocks.Count; k++)
                if (Document.Blocks[k] is Paragraph after) { _caretPosition = new TextPointer(after, 0); break; }
        CollapseSelectionToCaret();
        Focus(); // a toolbar/menu click triggered the insert and took focus — restore it so the caret shows
        ResetCaretBlink();
    }

    /// <summary>Inserts a block image from a <see cref="Avalonia.Media.Imaging.Bitmap"/> at the caret.
    /// When the encoded bytes are available, prefer <see cref="InsertImageBytes(byte[])"/> to avoid re-encoding.</summary>
    public void InsertImage(Avalonia.Media.Imaging.Bitmap image) => InsertBitmapBlock(image, pushUndo: true);

    // `pushUndo` false: the caller took the checkpoint (see InsertImageBytes).
    private void InsertBitmapBlock(Avalonia.Media.Imaging.Bitmap image, bool pushUndo)
    {
        if (Document == null || IsReadOnly || !AllowImages) return;
        if (pushUndo) PushUndo();
        var (w, h) = CapToContentWidth(image.Size.Width, image.Size.Height);
        var ib = new ImageBlock { Image = image, Width = w, Height = h };
        InsertBlockAtCaret(ib);
        InvalidateVisual();
    }

    /// <summary>Inserts an empty <paramref name="rows"/>×<paramref name="cols"/> table at the caret.</summary>
    public void InsertTable(int rows, int cols)
    {
        if (Document == null || IsReadOnly || !AllowTables) return;
        // A table has a cell. A negative size overflowed an array in the next Measure, and a zero one put an
        // empty grid in the document for the caret walks to fall over (round 35).
        if (rows < 1 || cols < 1) return;
        MoveCaretToInsertionPoint();
        if (!TableNesting.CanInsertAt(_caretPosition.Paragraph)) return;
        PushUndo();
        // The (rows, cols) constructor builds Cells, ColumnWidths and the span grids together, all
        // consistent. (An object initializer that rebuilt Cells alone would desync the span grids.)
        var tb = new TableBlock(rows, cols);
        // Equal columns spanning the available width. Inside a cell (P4-2b nested table) that's the
        // enclosing cell's content width (parent column-span widths minus the cell padding), so the nested
        // table fits the cell instead of the whole document; otherwise it fills the document width.
        double avail, minCol;
        if (_caretPosition.Paragraph is { } cp && FindCell(cp) is { } loc)
        {
            var (cs, _) = loc.tb.SpanOf(loc.r, loc.c);
            double cellW = 0;
            for (int k = loc.c; k < loc.c + cs && k < loc.tb.ColumnWidths.Count; k++) cellW += loc.tb.ColumnWidths[k];
            // Fit the enclosing cell's content width with a low per-column floor so a deeply nested table
            // doesn't overflow its cell (the 40px top-level floor would exceed a narrow cell).
            avail = System.Math.Max(20, cellW - 10);
            minCol = 15;
        }
        else { avail = Bounds.Width > 60 ? BlockRoom : 600; minCol = 40; }
        double w = System.Math.Max(minCol, avail / cols);
        for (int c = 0; c < tb.ColumnWidths.Count; c++) tb.ColumnWidths[c] = w;
        InsertBlockAtCaret(tb);
        InvalidateVisual();
    }

    // Splits the caret's (top-level) paragraph at the caret into a new following paragraph, which
    // inherits list/indent/alignment/background (not heading level). Used by Enter.
    // `keepHeading`: the tail CONTINUES the paragraph (a block dropped or inserted mid-heading) — it keeps the
    // level and its text the heading's format. Enter's "a heading's next line is body text" is a typing rule.
    private void SplitParagraphAtCaret(bool keepHeading = false)
    {
        var p = _caretPosition.Paragraph;
        if (Document == null || p == null) return;
        // The paragraph lives either as a top-level block or inside a table cell's block list (P3).
        // Split within whichever container holds it, so the new paragraph becomes a sibling there.
        System.Collections.Generic.IList<Block>? container = p.Parent switch
        {
            FlowDocument d => d.Blocks,
            TableCell tc => tc.Blocks,
            _ => null
        };
        if (container == null) return;
        int idx = container.IndexOf(p);
        if (idx < 0) return;
        // Taken before the split: a new line goes on in the format of the text it leaves (Word, HWP). A heading's next
        // line is body text, and the heading left empty keeps its own preset.
        bool plain = HeadingStyle.IsHeading(p.HeadingLevel);
        var below = plain ? new Run { Text = "" } : EmptyRunInCaretFormat();
        var above = plain ? HeadingStyle.EmptyRun(p.HeadingLevel) : (Run)below.Clone();
        int insertAt = SplitInlinesAt(p, _caretPosition.Offset);
        // Inherit the whole paragraph format (list, indent, alignment, background, line spacing,
        // quote bar, margins, marker style) — but drop back to body text: a heading's Enter starts
        // a normal paragraph (core rule #3).
        var np = new Paragraph();
        np.CopyFormatFrom(p);
        np.HeadingLevel = keepHeading ? p.HeadingLevel : 0;
        while (p.Inlines.Count > insertAt)
        {
            var inl = p.Inlines[insertAt];
            p.Inlines.RemoveAt(insertAt);
            inl.Parent = np;
            np.Inlines.Add(inl);
        }
        // The text carried into the new body paragraph leaves the heading's format behind; a heading left
        // empty keeps it on its empty run, so typing there still writes heading text.
        if (!keepHeading) HeadingStyle.Retype(np, p.HeadingLevel, 0, DefaultFontSize);
        if (np.Inlines.Count == 0) np.Inlines.Add(plain && keepHeading ? HeadingStyle.EmptyRun(np.HeadingLevel) : below);
        if (p.Inlines.Count == 0) p.Inlines.Add(above);
        np.Parent = p.Parent;
        container.Insert(idx + 1, np);
        _caretPosition = new TextPointer(np, 0);
        _selectionStart = new TextPointer(np, 0);
        _selectionEnd = new TextPointer(np, 0);
    }

    // The empty run on a line Enter opens: the format text typed at the caret takes, without its link (nor the blue an
    // HTML import writes on a link's run).
    private Run EmptyRunInCaretFormat()
    {
        var run = CaretFormatRun() is { } typed ? (Run)typed.Clone() : new Run();
        run.Text = "";
        run.NavigateUri = null;
        if (TypingSource(_caretPosition.Paragraph!, _caretPosition.Offset).Run is { NavigateUri: not (null or "") } && Equals(run.Foreground, Brushes.Blue)) run.Foreground = null;
        return run;
    }

    internal List<Paragraph> GetAllParagraphsInOrder()
        => Document == null ? new List<Paragraph>() : ParagraphsInBlocks(Document.Blocks).ToList();

    // Document-order enumeration of every paragraph, descending recursively through table cells (and
    // nested tables — P4-2b) and through inline tables hanging off a paragraph's inlines (milestone B),
    // so navigation/find/select-all reach paragraphs at any depth.
    private static System.Collections.Generic.IEnumerable<Paragraph> ParagraphsInBlocks(System.Collections.Generic.IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            if (block is Paragraph p)
            {
                yield return p;
                // An inline table's cell paragraphs are reachable too, ordered right after their host
                // paragraph (they have no block-list home of their own).
                foreach (var inl in p.Inlines)
                    if (inl is InlineTable it)
                        foreach (var (_, _, cell) in it.Table.LogicalCells())
                            foreach (var q in ParagraphsInBlocks(cell.Blocks))
                                yield return q;
            }
            else if (block is TableBlock tb)
                foreach (var (_, _, cell) in tb.LogicalCells())
                    foreach (var q in ParagraphsInBlocks(cell.Blocks))
                        yield return q;
        }
    }

    // Like ParagraphsInBlocks but does NOT descend into inline tables. Linear caret traversal
    // (GetNext/PreviousParagraph) must treat an inline table's host paragraph as one unit, because the
    // host's own text continues after the table: enumerating the cells here would make "→ at the host's
    // end" jump into the first cell instead of the next block. Inline-table cells are reached by the
    // explicit entry/exit and inter-cell logic in MoveCaretRight/Left. Block tables are still descended
    // (their cells are spatially sequential between sibling paragraphs).
    private static System.Collections.Generic.IEnumerable<Paragraph> ParagraphsInBlocksNav(System.Collections.Generic.IEnumerable<Block> blocks)
    {
        foreach (var block in blocks)
        {
            if (block is Paragraph p) yield return p;
            else if (block is TableBlock tb)
                foreach (var (_, _, cell) in tb.LogicalCells())
                    foreach (var q in ParagraphsInBlocksNav(cell.Blocks))
                        yield return q;
        }
    }

    // Copies the currently selected image, if any: right-click-selected block image, block caret
    // sitting on an image, or a selected inline image. Returns false when nothing image-like is
    // selected (the caller falls back to the text-selection copy).
    private Task? CopySelectedImage()
    {
        if ((_selectedBlock as ImageBlock ?? _caretBlock as ImageBlock) is { } ib)
            return CopyImageToClipboardAsync(ib.RawBytes, ib.RawBytes == null ? ib.Image : null, inline: false, ib.Width, ib.Height);
        if (_selectedInline is { } si)
            return CopyImageToClipboardAsync(si.img.RawBytes, si.img.RawBytes == null ? si.img.Image : null, inline: true, si.img.Width, si.img.Height);
        return null;
    }

    // Where an insert (a table, a picture, a divider; a table put in as a character) goes with something selected:
    // nothing selected is removed — the caret goes to the end of a text selection (in document order, whichever way it
    // was made), or right after a selected picture or table — and the selection is let go of, as on the WinUI control
    // (2026-11-09). The block went in wherever the caret was: at the START of a selection made backwards, and, with a
    // picture or table selected, where the caret had been before the click. A paste replaces the selection instead: its
    // caller deletes it first.
    private void MoveCaretToInsertionPoint()
    {
        if (_caretBlock != null) { DismissBlockCaret(); return; }
        if (_selectedBlock is { } b && BlockListOf(b) is { } list && list.IndexOf(b) is var bi and >= 0)
        {
            for (int i = bi + 1; i < list.Count; i++)
                if (list[i] is Paragraph after) { _caretPosition = new TextPointer(after, 0); break; }
        }
        else if (_selectedInline is { } si && si.p.Inlines.Contains(si.img))
            _caretPosition = new TextPointer(si.p, OffsetOfInline(si.p, si.img) + 1);
        else if (_selectedInlineTable is { } st && st.host.Inlines.Contains(st.it))
            _caretPosition = new TextPointer(st.host, OffsetOfInline(st.host, st.it) + 1);
        else if (_selectionStart.Paragraph != null && _selectionEnd.Paragraph != null && _selectionStart.CompareTo(_selectionEnd) != 0)
        {
            var end = _selectionStart.CompareTo(_selectionEnd) > 0 ? _selectionStart : _selectionEnd;
            _caretPosition = new TextPointer(end.Paragraph, end.Offset);
        }
        _selectedBlock = null;
        _selectedInline = null;
        _selectedInlineTable = null;
        CollapseSelectionToCaret();
    }

    // Pastes an image as an inline (character-like) image at the caret, splitting the run under it
    // like text insertion. Used when the clipboard meta says the image was inline when copied.
    private void InsertInlineImageAtCaret(byte[] bytes, double w, double h, string? mimeType = null)
    {
        if (Document == null || IsReadOnly || !AllowImages) return;
        if (_selectionStart != _selectionEnd) DeleteSelectionCore();
        var p = _caretPosition.Paragraph;
        if (p == null) return;

        var im = new InlineImage { Width = w > 0 ? w : 16, Height = h > 0 ? h : 16 };
        im.SetImageData(bytes, mimeType ?? ImageMime.Detect(bytes));
        if (w <= 0 || h <= 0)
        {
            // No display size in the meta — fall back to the natural size when decodable.
            try
            {
                using var bmp = ImageInfo.Decode(bytes); // bounded: see ImageInfo.MaxDecodePixels
                if (w <= 0) im.Width = bmp.Size.Width;
                if (h <= 0) im.Height = bmp.Size.Height;
            }
            catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
        }
        (im.Width, im.Height) = CapToLine(im.Width, im.Height, p);

        int at = SplitInlinesAt(p, _caretPosition.Offset);
        p.Inlines.Insert(at, im);
        UpdateParents(Document);
        _caretPosition.Offset += 1;
        _selectionStart = new TextPointer(p, _caretPosition.Offset);
        _selectionEnd = new TextPointer(p, _caretPosition.Offset);
        MarkTextChanged();
        InvalidateVisual();
        NotifyStatus();
    }

    // async void (the key and menu handlers fire and forget it): an exception anywhere in it — building the selection, the
    // HTML — would end the process, so all of it is guarded, not only the clipboard write. (Code review 2026-11-01.)
    internal async void CopySelectionToClipboard() => await CopySelectionAsync();

    // The same, for a caller that waits for the clipboard (CopyAsync, CutAsync). What is copied is taken before the
    // first await, so a cut may delete the selection as soon as this returns.
    private async Task CopySelectionAsync()
    {
        try { await CopySelectionToClipboardCore(); }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
    }

    private async Task CopySelectionToClipboardCore()
    {
        bool textSelected = HasTextOrCellSelection;
        // The block caret on a table — its border clicked or right-clicked — holds the table as a unit: Del
        // deletes it, Space indents it. Copy takes it too. With no text selected there was nothing to copy:
        // the menu item was greyed out and Ctrl+C did nothing (live check, 2026-09-13).
        var caretTable = !textSelected ? _caretBlock as TableBlock ?? _selectedBlock as TableBlock ?? _selectedInlineTable?.it.Table : null;
        TextRange range;
        if (caretTable != null && WholeTableEnds(caretTable) is { } ends)
            range = new TextRange(new TextPointer(ends.first, 0), new TextPointer(ends.last, GetParagraphLength(ends.last)));
        else if (textSelected)
            range = new TextRange(_selectionStart, _selectionEnd);
        else return;
        // GetText joins paragraphs with LF; LF-only shows as a single line in many Windows consumers
        // (Notepad, native text boxes), so put the platform newline on the system clipboard. Store the
        // SAME normalized form internally so the paste round-trip match (system text == what we copied)
        // still holds when re-pasting in-app.
        string text = range.GetText().ReplaceLineEndings();
        // Capture the rich fragment synchronously (cloned) before any await / later edits.
        _internalClipboard = range.GetRichInlines();
        _internalClipboardText = text;
        _internalClipboardTabStops = range.Start.Paragraph?.TabStops;
        // A whole table — the block caret's, or one selected whole (staged Ctrl+A, a viewer's right-click) —
        // copies THAT table; see SelectedWholeTable. An INLINE table copies as an inline table: the inline list
        // alone, which paste puts at the caret (InsertInlines) as it was. It came back a block table, splitting
        // the paragraph it was pasted into (user decision, 2026-09-13).
        var whole = caretTable ?? SelectedWholeTable();
        var wholeInline = whole?.Parent as InlineTable;
        // Any other cell block — F5's one cell, a drag or Shift+arrow rectangle — copies as the rectangle it paints,
        // a table of its own, so a one-cell block pastes back as a cell. It came out as the cell's text, and a block
        // of several cells as the WHOLE table around it (live check, 2026-09-14; the port extracts the same way).
        TableBlock? blockCopy = whole == null && CellBlockTable() is { } cbt && SelectedCellRange(cbt) is { } rg
            ? CellBlockAsTable(cbt, rg) : null;
        // The whole table's text as the block's: its cells came out one to a line.
        if ((blockCopy ?? whole) is { } grid)
        {
            text = TableText(grid).ReplaceLineEndings();
            _internalClipboardText = text;
        }
        if (wholeInline != null)
        {
            _internalClipboard = new List<Inline> { (Inline)wholeInline.Clone() };
            _internalClipboardBlocks = null;
        }
        else
            _internalClipboardBlocks = whole != null ? new List<Block> { (Block)whole.Clone() }
                : blockCopy != null ? new List<Block> { blockCopy }
                : CaptureBlockStructure(range);

        // Rich HTML for other apps (Word, browsers). When the selection spans a table or block image,
        // use the captured top-level blocks so the HTML keeps the <table> structure; otherwise a trimmed
        // sub-document that preserves paragraph properties (lists/headings/alignment/indent) and inline
        // images — so formatting and pasted-back pictures survive, and an image-only selection still has
        // content even though its plain text is empty.
        FlowDocument? htmlDoc;
        if (wholeInline != null)
        {
            // The inline table inside a line of its own — the HTML writer marks it inline, so a paste of the
            // HTML into this editor keeps it inline too.
            htmlDoc = new FlowDocument();
            var line = new Paragraph();
            line.Inlines.Add((Inline)wholeInline.Clone());
            htmlDoc.Blocks.Add(line);
        }
        else if (_internalClipboardBlocks is { } caps && caps.Exists(b => b is TableBlock || b is ImageBlock))
        {
            htmlDoc = new FlowDocument();
            foreach (var b in caps) htmlDoc.Blocks.Add(b);
        }
        else htmlDoc = BuildSelectionDocument();
        string? html = BuildSelectionHtml(htmlDoc);

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        // Set the clipboard whenever there's anything to put on it — text OR html. Skipping when the
        // text was empty (e.g. an inline-image-only selection) used to leave a PREVIOUS copy on the
        // system clipboard while the internal slots said otherwise, so paste pulled in stale content.
        if (clipboard != null && (!string.IsNullOrEmpty(text) || !string.IsNullOrEmpty(html)))
        {
            // Another process can hold the clipboard open; an unhandled throw here would
            // crash the process (async void). The internal rich slots above are already set.
            try { await SetClipboardTextAndHtmlAsync(clipboard, text, html); }
            catch (Exception ex) { RichEditorDiagnostics.Report(ex); }
        }
    }

    // If the selection spans whole tables/images or crosses multiple top-level blocks, clone the
    // full top-level blocks so paste can reproduce table structure. Returns null for plain inline
    // selections (those use the run-based clipboard instead).
    internal List<Block>? CaptureBlockStructure(TextRange range)
    {
        if (Document == null) return null;
        if (ReferenceEquals(range.Start.Paragraph, range.End.Paragraph)) return null;
        var startTop = range.Start.Paragraph != null ? FindTopLevelBlock(range.Start.Paragraph) : null;
        var endTop = range.End.Paragraph != null ? FindTopLevelBlock(range.End.Paragraph) : null;
        if (startTop == null || endTop == null) return null;

        // A selection entirely within a single table cell: if it spans multiple paragraphs/blocks inside that cell,
        // capture the trimmed block slice of the cell itself (rather than cloning the enclosing table or flattening
        // the paragraphs onto one line via the inline run clipboard).
        if (FindCell(range.Start.Paragraph!) is { } sc && FindCell(range.End.Paragraph!) is { } ec
            && sc.tb == ec.tb && sc.r == ec.r && sc.c == ec.c)
        {
            var cellBlocks = sc.tb.Cells[sc.r][sc.c].Blocks;
            var startCellBlock = FindBlockInList(cellBlocks, range.Start.Paragraph!);
            var endCellBlock = FindBlockInList(cellBlocks, range.End.Paragraph!);
            if (startCellBlock == null || endCellBlock == null) return null;
            int csi = cellBlocks.IndexOf(startCellBlock);
            int cei = cellBlocks.IndexOf(endCellBlock);
            if (csi < 0 || cei < 0 || csi > cei) return null;
            return TrimBlockSlice(cellBlocks, csi, cei, range);
        }

        int si = Document.Blocks.IndexOf(startTop);
        int ei = Document.Blocks.IndexOf(endTop);
        if (si < 0 || ei < 0 || si > ei) return null;

        bool spansMultiple = si != ei;
        bool hasNonParagraph = false;
        for (int k = si; k <= ei; k++)
            if (!(Document.Blocks[k] is Paragraph)) { hasNonParagraph = true; break; }
        bool touchesInlineTable = !ReferenceEquals(startTop, range.Start.Paragraph)
            || !ReferenceEquals(endTop, range.End.Paragraph);

        if (!spansMultiple && !hasNonParagraph && !touchesInlineTable) return null; // plain inline selection

        return TrimBlockSlice(Document.Blocks, si, ei, range);
    }

    private static Block? FindBlockInList(IList<Block> list, TextElement element)
    {
        for (TextElement? cur = element; cur != null; cur = cur.Parent as TextElement)
            if (cur is Block b && list.Contains(b)) return b;
        return null;
    }

    private static List<Block>? TrimBlockSlice(IList<Block> list, int si, int ei, TextRange range)
    {
        // The end blocks are trimmed to what the selection covers (TextRange.Covered) — what Delete removes.
        // The blocks strictly between are whole, as Delete removes them whole.
        var spans = new Dictionary<Paragraph, (int From, int To)>();
        foreach (var c in range.Covered()) spans[c.Paragraph] = (c.From, c.To);
        var blocks = new List<Block>();
        for (int k = si; k <= ei; k++)
        {
            var b = list[k];
            bool between = k > si && k < ei;
            if (!between && b is Paragraph para)
            {
                var (from, to) = spans.TryGetValue(para, out var span) ? span : (0, 0);
                blocks.Add(TrimParagraph(para, from, to, spans));
            }
            else if (!between && b is TableBlock etb) blocks.Add(TrimTable(etb, spans));
            else if (b.Clone() is Block cl) blocks.Add(cl);
        }
        return blocks.Count > 0 ? blocks : null;
    }

    // A paragraph's covered part [from, to) with its format: an inline object inside the part whole, and an inline
    // table holding an endpoint with only its own covered text (it stays in the document when the selection is
    // deleted, so it is no part of the copy otherwise).
    private static Paragraph TrimParagraph(Paragraph p, int from, int to, Dictionary<Paragraph, (int From, int To)> spans)
    {
        var np = new Paragraph();
        np.CopyFormatFrom(p);
        int idx = 0;
        foreach (var inl in p.Inlines)
        {
            int len = InlineLen(inl);
            int segStart = idx, segEnd = idx + len;
            idx = segEnd;
            if (len == 0) continue;
            if (inl is Run r && r.Text != null)
            {
                int x = Math.Max(from, segStart) - segStart, y = Math.Min(to, segEnd) - segStart;
                if (y > x) { var c = (Run)r.Clone(); c.Text = r.Text.Substring(x, y - x); c.Parent = np; np.Inlines.Add(c); }
            }
            else if (segStart >= from && segEnd <= to)
            {
                var c = (Inline)inl.Clone(); c.Parent = np; np.Inlines.Add(c);
            }
            else if (inl is InlineTable it && TouchesTable(it.Table, spans))
                np.Inlines.Add(new InlineTable { Table = TrimTable(it.Table, spans), Parent = np });
        }
        if (np.Inlines.Count == 0) np.Inlines.Add(new Run { Text = "", Parent = np });
        return np;
    }

    private static bool TouchesTable(TableBlock tb, Dictionary<Paragraph, (int From, int To)> spans)
    {
        var paras = new List<Paragraph>();
        TextRange.CollectParagraphs(new Block[] { tb }, paras);
        foreach (var p in paras)
            if (spans.TryGetValue(p, out var s) && s.From < s.To) return true;
        return false;
    }

    // A table with its structure (rows, columns, merges, widths, cell formats) and only the covered text in its cells —
    // what deleting the selection empties. Blocks other than paragraphs and tables stay in the document, so not here.
    private static TableBlock TrimTable(TableBlock tb, Dictionary<Paragraph, (int From, int To)> spans)
    {
        var copy = (TableBlock)tb.Clone();
        for (int r = 0; r < tb.Cells.Count && r < copy.Cells.Count; r++)
            for (int c = 0; c < tb.Cells[r].Count && c < copy.Cells[r].Count; c++)
            {
                var src = tb.Cells[r][c];
                var dst = copy.Cells[r][c];
                dst.Blocks.Clear();
                foreach (var blk in src.Blocks)
                {
                    if (blk is Paragraph cp)
                    {
                        var (from, to) = spans.TryGetValue(cp, out var s) ? s : (0, 0);
                        dst.Blocks.Add(TrimParagraph(cp, from, to, spans));
                    }
                    else if (blk is TableBlock nested) dst.Blocks.Add(TrimTable(nested, spans));
                }
                if (dst.Blocks.Count == 0) dst.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "" } } });
                foreach (var blk in dst.Blocks) blk.Parent = dst;
            }
        return copy;
    }

    // Inserts cloned blocks (e.g. tables) at the caret, splitting the caret paragraph so the paste lands
    // at the caret rather than after the current block (shares InsertBlocksAtCaret with HTML/RTF paste).
    internal void InsertBlocks(List<Block> blocks) => InsertBlocksAtCaret(blocks);

    // Inserts a list of formatted Runs at the current caret, splitting the run under the caret.
    // Inserts a list of inlines (formatted Runs and/or InlineImages) at the caret, splitting the run
    // under it. Carries inline images through in-app paste (the run-only path dropped them).
    internal void InsertInlines(List<Inline> inlines)
    {
        if (Document == null || _caretPosition.Paragraph == null || inlines.Count == 0) return;
        if (_selectionStart != _selectionEnd) DeleteSelectionCore();

        var p = _caretPosition.Paragraph;
        int insertAt = SplitInlinesAt(p, _caretPosition.Offset);
        int added = 0;
        foreach (var inl in inlines)
        {
            if (inl is InlineImage && !AllowImages) continue; // honor the image feature flag on paste
            if (inl is InlineTable && (!AllowTables || !TableNesting.Fits(p, inl))) continue;
            var clone = (Inline)inl.Clone();
            clone.Parent = p;
            p.Inlines.Insert(insertAt++, clone);
            added += InlineLen(clone);
        }
        TextRange.CoalesceRuns(p);
        UpdateParents(Document);
        _caretPosition.Offset += added;
        _selectionStart = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
        _selectionEnd = new TextPointer(_caretPosition.Paragraph, _caretPosition.Offset);
        InvalidateVisual();
    }

    // Splits the run straddling the given character offset and returns the inline index
    // at which new content should be inserted.
    private int SplitInlinesAt(Paragraph p, int offset)
    {
        int currentIndex = 0;
        for (int i = 0; i < p.Inlines.Count; i++)
        {
            int len = InlineLen(p.Inlines[i]);
            if (offset <= currentIndex) return i;
            if (p.Inlines[i] is Run run && offset < currentIndex + len)
            {
                int local = offset - currentIndex;
                string t1 = run.Text!.Substring(0, local);
                string t2 = run.Text!.Substring(local);
                run.Text = t1;
                var nr = (Run)run.Clone();
                nr.Text = t2;
                nr.Parent = p;
                p.Inlines.Insert(i + 1, nr);
                return i + 1;
            }
            currentIndex += len;
        }
        return p.Inlines.Count;
    }

    private void DrawSelectionHighlight(DrawingContext context, Avalonia.Media.TextFormatting.TextLayout layout,
        int startOffset, int endOffset, double originX, double originY)
    {
        if (endOffset <= startOffset) return;
        var brush = SelectionBrush;
        foreach (var rect in layout.HitTestTextRange(startOffset, endOffset - startOffset))
            context.FillRectangle(brush, new Rect(originX + rect.X, originY + rect.Y, rect.Width, rect.Height));
    }

    // Amber tint painted under every occurrence of the find-highlight query (screen chrome only, never
    // printed). Cheap no-op unless a find UI has set FindHighlightQuery.
    private static readonly IBrush FindMatchBrush =
        new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.FromArgb(70, 255, 190, 0)); // see SelectionBrushProperty

    private void DrawFindHighlights(DrawingContext context, Paragraph p, Avalonia.Media.TextFormatting.TextLayout layout,
        double originX, double originY)
    {
        if (FindHighlightQuery is not { } query) return;
        var cmp = FindHighlightMatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        string text = Searched(BuildPlain(p)), q = Searched(query);

        // The CURRENT match is already marked by the selection, so it must not be tinted as well:
        // amber over the translucent selection blue blends into a muddy low-contrast fill, and the
        // user loses track of which match the caret is on. Highlight-all marks the OTHER matches
        // (browser / VS Code behaviour). Same "selection is a match" test as GetFindMatchPosition.
        int selStart = -1;
        if (_selectionStart.Paragraph != null && ReferenceEquals(_selectionStart.Paragraph, p)
            && ReferenceEquals(_selectionEnd.Paragraph, p))
        {
            int a = Math.Min(_selectionStart.Offset, _selectionEnd.Offset);
            int b = Math.Max(_selectionStart.Offset, _selectionEnd.Offset);
            if (b - a == q.Length) selStart = a;
        }

        int from = 0;
        while (from <= text.Length)
        {
            int idx = IndexOfWhole(text, q, from, cmp);
            if (idx < 0) break;
            if (idx != selStart)
                foreach (var rect in layout.HitTestTextRange(idx, q.Length))
                    context.FillRectangle(FindMatchBrush, new Rect(originX + rect.X, originY + rect.Y, rect.Width, rect.Height));
            from = idx + q.Length; // the matches the counter counts (GetFindMatchPosition)
        }
    }

    private void DeleteBlock(Block b)
    {
        if (Document == null) return;
        PushUndo();
        RemoveBlockToGap(b);
        ResetCaretBlink();
        InvalidateVisual();
        NotifyStatus();
    }

    // The caret goes to the gap, where the picture or table was (or has been put beside it by the caller). It stayed where
    // it had been before the click that selected the block, which may be pages away: the view went back there, and so did
    // what was typed next.
    private void RemoveBlockToGap(Block b, bool placeCaretAtGap = true)
    {
        if (Document == null) return;
        IList<Block> container = b.Parent is TableCell cell ? cell.Blocks : Document.Blocks;
        int idx = container.IndexOf(b);
        RemoveBlockAnywhere(b);
        if (ReferenceEquals(_selectedBlock, b)) _selectedBlock = null;
        if (ReferenceEquals(_caretBlock, b)) _caretBlock = null;
        UpdateParents(Document); // NormalizeBlocks (top level) + re-wire; a cell keeps its paragraph invariant
        if (placeCaretAtGap)
        {
            PlaceCaretAtGap(container, idx);
            CollapseSelectionToCaret();
        }
        InvalidateMeasure();     // a cell shrank -> the table's row height reflows
    }

    // Whether `e` is `ancestor` or lies inside it (a cell paragraph of a table, at any depth).
    private static bool IsWithin(TextElement? e, TextElement ancestor)
    {
        for (object? cur = e; cur != null; cur = (cur as TextElement)?.Parent)
            if (ReferenceEquals(cur, ancestor)) return true;
        return false;
    }

    // The caret after a block left `container` at `idx`: the paragraph now in its place, else the nearest one
    // before it, else the document's first.
    private void PlaceCaretAtGap(IList<Block> container, int idx)
    {
        Paragraph? landing = null;
        for (int i = Math.Max(0, idx); i < container.Count && landing == null; i++)
            if (container[i] is Paragraph p) landing = p;
        for (int i = Math.Min(idx, container.Count) - 1; i >= 0 && landing == null; i--)
            if (container[i] is Paragraph p) landing = p;
        landing ??= GetAllParagraphsInOrder().FirstOrDefault();
        _caretPosition = new TextPointer(landing, 0);
    }

    // Removes a block from whichever container holds it: the document's top-level list or an enclosing
    // table cell (searching recursively through nested tables — P4-2b). Returns true if removed.
    private bool RemoveBlockAnywhere(Block b)
    {
        if (Document == null) return false;
        if (Document.Blocks.Remove(b)) return true;
        return RemoveBlockFromCells(Document.Blocks, b);
    }

    private static bool RemoveBlockFromCells(System.Collections.Generic.IEnumerable<Block> blocks, Block target)
    {
        foreach (var blk in blocks)
        {
            if (blk is TableBlock tb)
            {
                if (RemoveBlockFromTable(tb, target)) return true;
            }
            // An inline table's cells are block containers too (milestone B), but they hang off a
            // paragraph's inlines rather than a block list — so this walk never reached them and a
            // block image / divider / nested table inside one could not be deleted.
            else if (blk is Paragraph p)
            {
                foreach (var inl in p.Inlines)
                    if (inl is InlineTable it && RemoveBlockFromTable(it.Table, target)) return true;
            }
        }
        return false;
    }

    private static bool RemoveBlockFromTable(TableBlock tb, Block target)
    {
        foreach (var row in tb.Cells)
            foreach (var cell in row)
            {
                if (cell.Blocks.Remove(target)) return true;
                if (RemoveBlockFromCells(cell.Blocks, target)) return true;
            }
        return false;
    }

    /// <summary>Undoes the last edit. No-op when <see cref="CanUndo"/> is <see langword="false"/>.</summary>
    public void Undo() => DoUndo();
    /// <summary>Redoes the last undone edit. No-op when <see cref="CanRedo"/> is <see langword="false"/>.</summary>
    public void Redo() => DoRedo();


}

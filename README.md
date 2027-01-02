# AvaloniaRichEditor

[![NuGet](https://img.shields.io/nuget/v/AvaloniaRichEditor.svg)](https://www.nuget.org/packages/AvaloniaRichEditor)
[![Downloads](https://img.shields.io/nuget/dt/AvaloniaRichEditor.svg)](https://www.nuget.org/packages/AvaloniaRichEditor)
[![CI](https://github.com/centwon/AvaloniaRichEditor/actions/workflows/ci.yml/badge.svg)](https://github.com/centwon/AvaloniaRichEditor/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/centwon/AvaloniaRichEditor/blob/main/LICENSE)

**A document editing control for [Avalonia](https://avaloniaui.net)**: paragraphs and lists, tables you can nest
or flow inside a line of text, pictures, a paged view with headers and footers, and PDF export. Documents are
saved and loaded as HTML, RTF and JSON, and you can paste from Word, HWP and the browser.

Use it as a complete editor (toolbar, page view, zoom, status bar) with one line of XAML, or as a plain editing box
in your own layout.

*Read this in other languages: [한국어](https://github.com/centwon/AvaloniaRichEditor/blob/main/README.ko.md)*

<!-- Plain Markdown images, NOT `<p align="center"><img>`: this file is the package README
     (PackageReadmeFile) and nuget.org does not render raw HTML — it printed the tags as literal text, so
     both pictures were broken on the package page while looking fine on GitHub. Centring is not worth a
     broken image. The URLs must also stay ABSOLUTE: nuget.org does not resolve repo-relative paths. -->
![A table with a merged header and a nested table, and a table flowing inside a line of text, on an A4 page](https://raw.githubusercontent.com/centwon/AvaloniaRichEditor/main/docs/images/screenshot.png)

*The demo's sample document: a merged, shaded table header, a nested table, and an inline table flowing
inside a sentence, on an A4 page with a header, footer and page numbers.*

![Typing a sentence, making part of it bold and blue, dragging a table column wider, typing into an empty cell so the row grows, and switching to the A4 page view](https://raw.githubusercontent.com/centwon/AvaloniaRichEditor/main/docs/images/demo.gif)

*Typing, formatting, dragging a column wider, filling a cell until its row grows, and switching to paper.
Every frame shows the control handling real input.*

> The public API is frozen and follows [SemVer](https://semver.org): no breaking change without a major
> bump. Behaviour changes are marked ⚠ in the
> [changelog](https://github.com/centwon/AvaloniaRichEditor/blob/main/CHANGELOG.md).

## Is it for you?

**A good fit** if your app needs people to write or edit *documents*:

- notes, memos, reports or letters written inside your app, with headings, lists, tables and pictures
- documents that are printed or saved as PDF, laid out on paper with margins, headers and page numbers
- content that is exchanged with Word, HWP or a web page (paste in, export as HTML or RTF)
- Korean and other CJK text, with IME composition shown inline as you type

**Not a fit** if you need:

- **WPF's `FlowDocument` API**: the editor began as a port of the ideas behind WPF's `RichTextBox`, but its
  document model and API are its own, so WPF code does not carry over
- **a code editor**: there is no syntax highlighting or monospace grid; see AvaloniaEdit for that
- **real-time co-editing**: there is no collaboration or change-merging layer
- **a single-line or form field**: Avalonia's `TextBox` is lighter

## Requirements

| | |
|---|---|
| Target framework | .NET 10 (`net10.0`) |
| Avalonia | **12.1.0 or later** (12.0.x hangs laying out a blank soft line; tested against 12.1.2) |
| Dependencies | [Avalonia](https://github.com/AvaloniaUI/Avalonia) (with its Avalonia.Skia package) and [HtmlAgilityPack](https://html-agility-pack.net/), nothing else |
| Platforms | Developed and tested on Windows; macOS/Linux are best-effort ([details](#platform-support)) |
| Native AOT | Supported (`IsAotCompatible`) |

## Install

```
dotnet add package AvaloniaRichEditor
```

## Quick start

Both controls live in one namespace:

```xml
<Window xmlns="https://github.com/avaloniaui"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:rte="using:AvaloniaRichEditor.Controls">
```

### A complete editor

`RichEditorView` is the editor with a formatting toolbar, page and zoom controls, Export/Import/Print buttons and a
status bar. It opens in page view.

```xml
<rte:RichEditorView x:Name="View" />
```

```csharp
using AvaloniaRichEditor.Controls;

// Open and save the .flow package (JSON plus its pictures, zipped)
await using (var input = File.OpenRead("report.flow"))
    await View.Editor.LoadPackageAsync(input);

await using (var output = File.Create("report.flow"))
    await View.Editor.SavePackageAsync(output);

// Export to PDF, with selectable text and embedded font subsets
await using (var pdf = File.Create("report.pdf"))
    View.Editor.SavePdf(pdf);

View.IsReadOnly = true; // a viewer: selection, copy and find, no editing
```

`View.Editor` is the `RichEditor` below, and `View.Toolbar` is the toolbar. Use them for anything the view does
not forward. [`samples/AvaloniaRichEditor.Demo`](https://github.com/centwon/AvaloniaRichEditor/tree/main/samples/AvaloniaRichEditor.Demo)
is a full host.

### An editing box in your own layout

`RichEditor` alone has no toolbar and no paper: it flows the document to its own width, like a text box. Formatting
is reached through keyboard shortcuts, the right-click menu, or your own buttons calling its methods.

```xml
<rte:RichEditor x:Name="Editor" MinHeight="120" />
```

```csharp
using Avalonia.Media;
using AvaloniaRichEditor.Controls;
using AvaloniaRichEditor.Documents;

// Load and read back HTML or JSON
Editor.LoadHtml("<p>Hello <b>world</b></p>");
string html = Editor.ToHtml();
string json = Editor.ToJson();

// Your own toolbar buttons
BoldButton.Click  += (_, _) => Editor.ToggleBold();
TableButton.Click += (_, _) => Editor.InsertTable(3, 4);

// React to changes
Editor.TextChanged      += (_, _) => MarkDirty();
Editor.SelectionChanged += (_, _) => UpdateButtons();

// Changed the model yourself? Tell the editor
Editor.Document!.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "Added by code" } } });
Editor.NotifyDocumentChanged();

// Appearance
Editor.DefaultForeground = Brushes.WhiteSmoke;                       // text with no colour of its own (dark themes)
Editor.FontFamilyChoices = new[] { "Segoe UI", "Arial", "맑은 고딕" }; // the toolbar's font list
```

A standalone `RichEditorToolbar` can be pointed at your own `RichEditor` (`Target`) when you want the toolbar but
not the rest of the view.

## Features

![The same document showing inline formatting, the four paragraph alignments, nested bullet and numbered lists, and pictures](https://raw.githubusercontent.com/centwon/AvaloniaRichEditor/main/docs/images/screenshot-text.png)

### Pages, print and PDF

- Word-style **page view**: `PageSize` (A4/A3/A5/B4/B5/Letter/Legal/Tabloid, or Continuous), `PageOrientation`,
  `PageMargin` (four sides, in mm), page breaks at line boundaries, headers, footers and page numbers
- Page setup is **saved with the document** (`FlowDocument.PageSetup`) and applied again when it is loaded
- A bare `RichEditor` flows any document to its width and keeps the paper settings for printing and saving
- **Print and PDF**: per-page rendering (`RenderPrintPage`) and PDF export (`SavePdf`) with selectable, searchable
  text and subset fonts; a raster PDF where the Skia backend isn't available

### Tables

- Merged cells (colspan/rowspan), column and row resizing, Tab to move between cells
- Cells are **full block containers**: several paragraphs, pictures, dividers and **nested tables** (up to 32 deep)
- **Inline tables**, HWP's "treat as character": a table flows inside a line of text like a picture, and stays
  fully editable. Switch between block and inline from the right-click menu
- **Draw-to-size insertion**: pick rows × columns from the grid, then drag on the document to set the size
- Vertical cell alignment; drag a table by its border, or a picture, to move it (`Ctrl` to copy)
- Excel and other tab-separated text pastes as a table, or fills the cells of the table you are in

### Text, paragraphs and lists

- Bold, italic, underline, strikethrough, font family and size, text and highlight colours, hyperlinks
- Alignment, indentation, headings, quotes, and nested bullet and numbered lists numbered per level
- Line spacing as a percentage of the font size, as in HWP (160% by default)
- **Tab stops** from RTF, JSON or the host (`Paragraph.TabStops`): left, center, right and decimal, with dot, hyphen and
  line leaders, laid out as Word does. There is no dialog or ruler for them
- **IME** composition for Korean and other CJK input, shown inline at the caret

### Pictures

- Block pictures and small inline pictures that flow in the text; insert, resize by corner or edge,
  replace, save, alt text

### Editing

- Undo/redo, find and replace with a find bar (`Ctrl+F` / `Ctrl+H` / `F3`), format painter. The bar is a control of its own
  too, `RichEditorFindBar`, for a screen you build yourself
- **Word-standard keyboard shortcuts** from one table (`RichEditorShortcuts`) that the key handler, menus and
  toolbar tooltips all read: formatting, headings `Ctrl+Alt+1..6`, alignment `Ctrl+L/E/R/J`, lists, line spacing,
  indent, font size and more
- Right-click menus for each object (text, link, picture, table, cell) that reflect the caret's state

### Hosting

- Commands a host can call for its own toolbar or menu: formatting toggles, `CopyAsync`/`CutAsync`/`PasteAsync`,
  `SelectAll`/`DeleteSelection`, table row and column commands, link editing, picture insertion
- `HyperlinkClicked` before a link opens: route your own schemes, or set `Handled` to keep the browser from opening
- `Run.Tag` / `SetRunTag`: a marker of your own on a piece of text, kept through editing, undo and copying inside the
  editor (saving it is up to you)
- `IsReadOnly` turns the editor into a viewer, and the `Allow*` flags turn off features (pictures, tables, …)
- `IsModified`, `IsDocumentEmpty` and `TextChanged` for save prompts and empty-state UI
- `ToolbarLevel` (Auto/Minimal/Normal/Maximum) sets how much the toolbar shows
- Built-in **localization** (English, Korean and Spanish; you can add languages) for menus, toolbar and dialogs

## Interchange

| Format | Read | Write | Notes |
|---|---|---|---|
| JSON / `.flow` | ✓ | ✓ | Lossless. `.flow` is the JSON plus its pictures in one zip. [Specification](https://github.com/centwon/AvaloniaRichEditor/blob/main/docs/DOCUMENT_FORMAT.md) |
| HTML | ✓ | ✓ | Text, formatting, lists, pictures and tables, inline tables included. Page setup, row heights and tab stops are not carried. Also the rich clipboard format |
| RTF | ✓ | ✓ | For Word and HWP. Gaps: an inline table arrives there as a block table, picture alt text is not written, and a quote is a left border to them (it is read back as a quote unless they saved the file). Footnotes are read as text at the end |
| PDF | | ✓ | Vector text with subset fonts |
| Plain text | ✓ | ✓ | Clipboard |

- **Clipboard**: copy within the editor keeps the full structure; copy out carries HTML (`CF_HTML` on Windows) and
  plain text; paste takes HTML, RTF, pictures and tab-separated text. Pictures that Word pastes as VML are not read.
- **Web pictures** in pasted or opened HTML are fetched over http(s) from public addresses only, without the system
  proxy. `AllowRemoteImagesOnPaste = false` turns that off.
- **[WinUIRichEditor](https://github.com/centwon/WinUIRichEditor)** is the same editor for WinUI 3. It reads and
  writes the same JSON and `.flow` files, so a document saved by one opens in the other.

## Platform support

The control uses Avalonia's cross-platform APIs. P/Invoke appears in only two places: a Windows-only system font
query (skipped elsewhere) and HarfBuzz font subsetting for PDF export (the native library Avalonia.Skia already
ships).

It is developed and tested on **Windows**. CI builds and tests on Windows, macOS and Linux, but behaviour on real
macOS and Linux machines (fonts, IME, the native clipboard) is **best-effort** and followed up from reports.

- No fonts are assumed: text falls back to `DefaultFontFamily`, and the toolbar's font list comes from
  `FontFamilyChoices`. Set both for your platform and language.
- Clipboard HTML is matched by format and the Windows `CF_HTML` header is handled; plain `text/html` on other
  platforms passes through unchanged.

## Accessibility

The editor exposes an automation peer (`AutomationControlType.Edit` with `IValueProvider`), so screen readers can
read and set its text, the same level as Avalonia's built-in `TextBox`. (Avalonia's public automation model does
not yet have a text-range pattern.) Give the control a label with `AutomationProperties.Name="..."` or `LabeledBy`.

## How it's built

The editor is written from scratch in C# on Avalonia's `TextLayout`. It started as a port of the ideas behind WPF's
`RichTextBox`/`FlowDocument`, whose layout engine (PTS) is unmanaged C++ and not available outside WPF. Layout,
rendering, hit-testing, selection, pagination and IME are all implemented in this library, and one `TextLayout`
per paragraph is the single source for drawing, the caret and hit-testing.

A file-by-file map is in [docs/ARCHITECTURE.md](https://github.com/centwon/AvaloniaRichEditor/blob/main/docs/ARCHITECTURE.md).

## Documentation

| | |
|---|---|
| [Document format specification](https://github.com/centwon/AvaloniaRichEditor/blob/main/docs/DOCUMENT_FORMAT.md) | JSON document format and the `.flow` package |
| [Changelog](https://github.com/centwon/AvaloniaRichEditor/blob/main/CHANGELOG.md) | Release history |

API documentation ships with the package as XML docs, so IntelliSense covers every public member.

## Building

```
dotnet build AvaloniaRichEditor.slnx
dotnet run --project samples/AvaloniaRichEditor.Demo/AvaloniaRichEditor.Demo.csproj
```

| Path | Contents |
|---|---|
| `src/AvaloniaRichEditor` | The control library (`Controls`, document model `Documents`, `Formatters`). NuGet target. |
| `samples/AvaloniaRichEditor.Demo` | A demo app: the view, a sample document, and development harnesses. |
| `tests/` | xUnit v3 suites: model and formatters, headless control tests, and real-Skia render tests. |

## Contributing

Issues and pull requests are welcome at
[github.com/centwon/AvaloniaRichEditor](https://github.com/centwon/AvaloniaRichEditor/issues). Interop reports
are especially useful: if a document looks wrong in Word, HWP or a browser, that is the one kind of defect this
project's own tests cannot see.

## License

[MIT](https://github.com/centwon/AvaloniaRichEditor/blob/main/LICENSE) © 2026 centwon. Depends on
[Avalonia](https://github.com/AvaloniaUI/Avalonia) and [HtmlAgilityPack](https://html-agility-pack.net/)
(both MIT); see
[THIRD-PARTY-NOTICES.md](https://github.com/centwon/AvaloniaRichEditor/blob/main/THIRD-PARTY-NOTICES.md).

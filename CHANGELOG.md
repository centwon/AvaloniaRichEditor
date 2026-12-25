# Changelog

All notable changes to **AvaloniaRichEditor** are documented here.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [1.5.0] - 2026-12-25

### Added

- **Public `RichEditor.SelectAll()` and `RichEditor.DeleteSelection()`** ([#114](https://github.com/centwon/AvaloniaRichEditor/issues/114)): host menus and toolbars can invoke the same staged select-all (`Ctrl+A`) and selection/object deletion (`Delete`) commands as the keyboard and built-in context menu.
- **`RichEditor.HyperlinkClicked` event (`HyperlinkClickedEventArgs`) and `Alt+Click` / `Shift+Click` into links** ([#114](https://github.com/centwon/AvaloniaRichEditor/issues/114)): raised before opening a link (via click, context menu "Open Link", or `OpenLinkAtCaretAsync`), with `Uri` and `Handled` so hosts can route custom URI schemes (such as `entry:...`) or override shell launch; subscribing also enables the context menu's "Open Link" item for non-http(s) links. `Alt+Click` places the caret inside a link for editing and `Shift+Click` extends the selection into it without opening the link.
- **`Run.Tag` (`string?`) and `RichEditor.SetRunTag(string?)`** ([#114](https://github.com/centwon/AvaloniaRichEditor/issues/114)): an optional host-defined marker carried on a run at run time, preserved across run splits, coalescing (runs with different tags do not merge), typing, undo/redo and in-app copy/paste, and left intact by `ClearFormatting()` and the format painter. `SetRunTag` applies it to the selection (or the word at the caret) like the other formatting commands, in one undo step; `null` or empty clears it. The marker is not written to any document format — JSON, `.flow` and HTML output are unchanged — so persisting it is up to the host; HTML the host writes can carry it as `data-are-tag="…"`, which `LoadHtml`/`ParseHtml` read back into `Run.Tag`.

### Changed

- **Changing `PageSize` or `PageOrientation` to a paper the current margins do not fit resets `PageMargin` to the default** (15 mm all round). The property already refused such margins for the paper of the moment, but a later paper change kept them — 80 mm side margins set on A4 left A5 a text column of negative width. A loaded page setup keeps its own margins.
- **HTML: one `<br>` that ends a block is not a line**, as in a browser, and a paragraph ending in a soft line break is written with `<br/><br/>`. HTML written by 1.4.x whose paragraph ends in a soft line break loses that last empty line when read (JSON and `.flow` are not affected).
- **HTML: a blank paragraph made in the editor is written with the blank-line marker** (`data-are-empty="1"`), so `ToHtml()` of a document holding one differs from before.
- **`←`/`→` over a selection go to that end of it**, as in other editors; they moved on from the caret, one character past the end or into the middle. `End` goes past the spaces that end a line (a space a wrap leaves hanging still stays out), so `hello ` + `End` + `world` is no longer `helloworld`.
- **Larger/Smaller step each size in the selection from its own**, not from the caret's: 20 pt beside 10 pt became 10.5, and 120 pt, past the end of the ladder, became 96.
- **A read-only editor leaves the keys it has no use for to the host**: it marked every key as handled, so a dialog's Cancel never saw `Esc` and the host's `F1` or `Ctrl+P` did nothing while the focus was in the text.
- **A new `RichEditor` starts with an empty document**, as WPF's `RichTextBox` does. `Document` was `null` until the host set one: the caret blinked, but every letter was dropped. `IsModified` stays false. **Check a host that tells "nothing opened yet" by `Document == null`.** One whose `Document` a host sets to `null` stays without.
- **Delete Row and Delete Column in the table menu take every row or column of the selected cells**, in one undo step; with all of them selected, the table goes. The public `DeleteRow()`, `DeleteColumn()`, `DeleteTableRow()` and `DeleteTableColumn()` still delete one.
- **A column added to a table that fills the text, or its cell, narrows the columns in proportion** instead of running past the edge and off the paper. A table that was wider already keeps its width. `TableBlock.InsertColumn` is as it was.
- **RTF import: footnotes and endnotes go to the end of the document**, marked `[1]`, `[2]` … in the text and at the note. Their text ran into the sentence they hang from, and that paragraph took the note's alignment.
- **Picking a paper, orientation or margins in the toolbar marks the document modified**: they are saved with it, and closing without saving lost them in silence. A page property the host sets does not.
- **Photos in a PDF are stored as JPEG (quality 95)** instead of without loss: six photos of 12 MB made a file of 65 MB. Pictures with transparency are still stored without loss.
- **RTF import: text that names no font is in the document's default font** (`\deff`), as Word shows it; it was left in the editor's own. A fixed space (`\~`) comes in as one (U+00A0) instead of a plain space. Find, Replace, the match counter and the tint take the two for the same character.
- **RTF carries a paragraph's top, bottom and right margins, quotes, heading levels, row heights and a table's indent**, written and read. RTF pasted or opened from Word now keeps its spacing before and after, so it may stand further apart than before; the items of a list stand close together, as in Word (`\contextualspace`). A quote is a left border to other applications.
- **Line spacing agrees with Hangul (HWP)**: 160 % in RTF from Hangul came in as 192 %, and 160 % from here was 133 % there. RTF has one number for it, which Word takes as a multiple of the font's line and Hangul as a percentage of the font size. Hangul's RTF is now recognised and read in its own percentage, and what is written states both, so that Word and Hangul each read theirs. A blank paragraph, and one of a single character or nothing but a link, has no place for the second and is as narrow in Hangul as before.
- **The colour behind text is itself in Word**: Word has sixteen highlight colours and drew any other from RTF in the nearest, orange as yellow
  and a light grey as white. Those sixteen are still written as a highlight (`\highlight`), any other as shading (`\chcbpat`), which Word and Hangul draw
  as it is. It is taken off in Word as shading, not with the pen, and what reads no shading (WordPad, this editor up to 1.4.1) shows no colour there.
  Word's Character Shading button (15 % grey) and other patterns of shading are read as the colour they look like; they came in as none.
- **Keys**: `Shift+Delete` cuts, `Ctrl+Insert` copies, `Shift+Insert` pastes, and `Ctrl+Tab` types a tab character in a table cell. `Shift+Delete` deleted the selection without leaving it on the clipboard; with nothing selected it still deletes ahead.
- **A formatting command with a picture or table held selected no longer changes the text where the caret was left.** Character formats do nothing; a paragraph command goes to the paragraph of a picture or table that stands in a line of text. The formatting and link keys leave it selected.
- **A paragraph the selection only ends in front of is not a target of paragraph commands**, as in Word: `Shift+↓` from the start of a line, then centre, centred the next paragraph too. A blank last line of the document or of a cell, where Select All ends, still is one.
- **A right-click off the selection moves the caret there and ends the selection**, as in Word and the WinUI control; on the selection the menu is still the selection's. Paste used to overwrite a word selected in another paragraph, and
  a right-click in the text opened the menu of a table whose cells were still selected.
- **The toolbar shows the format of the selection's first character.** It showed the one before the caret: for a word selected right to left, the text in front of it. The public `GetCaretFormat()` returns the same.
- **Deleting or cutting a picture or a table leaves the caret where it was.** The caret stayed where it had been before the click that selected the picture, pages away at times, and the view and the typing went back there.
- **A picture in a line of text is no wider than its line** when it is inserted, pasted, or set to its original size: 240 px, or the table cell's width; in page view it is no taller than the page, whose foot cut it off. **Replace Picture** keeps the width and takes the new picture's own shape; it was stretched into the old one's.
- **Picture files dropped on the text go in where they are dropped**, not at the caret.
- **A host that edits the document model itself sees it on screen only after `NotifyDocumentChanged()`**, as the README asks. Each caret
  blink used to paint the whole editor, which showed such an edit within half a second without the call. A bitmap a host renders the
  editor into has no caret in it.

### Fixed

- **Undo could lose text for good**: typing over a selection went into the undo step of the text it replaced — type, `Ctrl+A`, type one letter, `Ctrl+Z`, and the first text was gone, from redo too. It is a step of its own now. The first text typed after another document was opened, or after `Clear`, `Load*` or read-only was turned off, got no step at all and could not be undone. Tests: `Round37AuditTests`.
- **A picture address in imported HTML could reach another machine**: a network share is never read (a page chooses the address, and Windows offers the user's credentials to it), and one way of writing such an address got past the check. Tests: `LocalImagePathTests`.
- **The table menu acted on the wrong table**: with cells of a table selected, a right-click on a table nested in one of them took the nested table's row and column — Delete Row removed another row of the outer table, or the menu threw. Tests: `Round37AuditTests`.
- **Speed** (measured on one machine, before → after; what is drawn is the same pixels — `Round37PerformanceTests`, `Round37DrawingRenderTests`):
  - Undo and redo shaped every paragraph again: one letter in 8,000 paragraphs, 365 → 14 ms. `NotifyDocumentChanged()` did too: 388 → 7 ms.
  - A table was drawn whole whenever any of it showed, on each caret blink and scroll step: 32 → 1 ms a frame at 4,000 cells.
  - With everything selected, each caret blink walked the whole document: 39 → 7 ms and 23 → 0.1 MB at 16,000 paragraphs.
  - Text of many `<br>` lines took time by the square of their number to open: 1.3 → 0.2 s at 5,000 lines.
  - HTML pictures were kept decoded whole: twelve 12-megapixel photos, 1.5 → 0.7 s and 726 → 209 MB.
  - Each caret blink painted the whole editor again. The caret is a visual of its own now, and a blink paints nothing else: 3.1 → 2.2 ms
    of processor time a blink in a window of text at 100 %, 4.5 → 2.5 ms at 125 %, most of what is left being the window's own.
    A caret brush that is not one colour is still painted with the text. Tests: `CaretBlinkRenderTests`.
  - A PDF kept the pictures of every page until it was saved. Those of a page left behind are let go, but for the ones that come again:
    40 photos on 27 pages took 782 → 134 MB more memory while saving, for a file of the same size. Tests: `PrintedPicturesTests`.
- **Editing** (tests `Round37EditingTests`, `Round37ViewTests`, `Round37SmallFixTests`):
  - `↑` did nothing, however often pressed, in a line taller than about 40 px, under a wide space before a paragraph and with large text at a wide spacing; in a table cell `↓` too. `Shift+↑`/`↓` stopped at a table's last row and at a picture.
  - Replace and Replace All gave the new text the format of the text before it: a bold word came back plain and a link was lost. It takes the format of what it replaces.
  - Paste, a divider or a table inserted at the caret beside a table went into the table's last cell.
  - `Esc` cancels a drag of text, a table or a picture; it still moved when the button came up.
  - A character format on several paragraphs skipped the blank lines between them. Bold over a selection starting after an inline table could not be turned off.
  - `Shift+Enter`, and a paste of several lines of plain text, dropped a format just picked. The menu's vertical alignment and paragraph margins went on one cell or paragraph of those selected.
  - After a row or column command on a table held as a whole, `Delete` took the table. The mouse's back, forward and wheel buttons dropped the selection. The find counter counted overlapping matches. "Treat as character" stretched a picture with only one side set.
  - The caret after a picture that fills its line was drawn at the picture's right edge instead of the next line's start.
  - A press on a table's boundary, on a resize handle or on a link left the caret beside a table, or the frame of a selected picture, on
    the screen until the next blink.
  - During undo and redo `DocumentChanged` is raised with the caret already in the document; a handler's own edit there was lost. A document a handler assigns there is a new one, with its own history.
  - A `\r\n` in a host's own `Run.Text` is one line break. A `DefaultFontSize` of 0 or less threw in the next layout; it is the usual size.
- **Pictures and pages**: a picture taller than the page's content was cut off on screen, in print and in the PDF (a 3:4 photo on landscape paper lost 37 %); inserted in the page view, it is fitted to the page. Saving a PDF left the pictures' print-sized bitmaps in memory (21 → 214 MB). Printed from the continuous view, a table that moved whole to the next page left its top line on the page before. Tests: `Round37PictureRenderTests`, `Round37DrawingRenderTests`.
- **Toolbar and view**: with the focus in the spacing box, anything that rebuilds the toolbar set the paragraph to 100 %, and another document opened then got the first one's value. An export that failed half-way left the file it was to replace at 0 bytes; the document is written out before the file is opened. `Ctrl`+wheel scrolled a long document instead of zooming. The link dialog accepts a pasted `https://…` after the one it opens with, and `www.…`. Tests: `Round37ViewTests`.
- **What the WinUI control's own file-by-file audit found, looked for here** (tests `EditingAudit20261225Tests`, `FormatAudit20261225Tests`; the same names in both repositories):
  - Editing: `↑`/`↓` went past a line of small text, and took minutes, or never ended, under a table with a stated margin of 1e8 px or more. `PageDown`/`PageUp` stopped in front of a picture taller than the window. `Backspace` or `Delete` on a blank line above
    a heading, a list item or a centred line made that line plain. A press on a column, row or picture edge with no drag wrote the drawn size over the stated one, with no undo step. A column could be resized from the middle of a merged cell's text.
    Cutting cells that were already empty left an undo step that undid nothing. The blank item of a list made from soft line breaks lost its format. `Ctrl+Backspace` could type a control character.
  - Find: Next and Previous from a match selected right to left found that match again; `F3` without the find bar left the matches tinted; Previous and the tint took in matches that overlap, which Next and the counter do not.
  - Pasting HTML or RTF with nothing in it removed the selected text and put in nothing; what came with it on the clipboard is pasted. A link over several paragraphs was put on the blank lines too. A document opened by a `DocumentChanged` handler during an undo was marked as edited.
    The status bar's counts and pages are no longer worked out while it is hidden.
  - RTF import, tables: a row with no definition of its own kept only its last cell; so did one with more cells than its definition, or with column edges out of order. The text of cells merged into another was dropped. A nested table was lost when `\cell` came before its level was
    left, and text of a cell that never ended. A vertical merge hid the text of the cell beside a narrower one. A table set in from the margin had a first column too wide.
  - RTF import, the rest: Word's own A4 and Letter are recognised; a later section's paper no longer changes the whole document's; links whose address Word wrote in pieces, pictures stored as bytes (`\bin`), list markers and headers in a code page such as Korean, and letters that follow
    a control word directly are read; a `\u` with no fallback character no longer eats the next control word; a contents entry with no page number (`\tcn`) is not text.
  - RTF export: two tables with nothing between them came back as one; column widths were cut to whole pixels; a picture could lose 1/15 px at each save. A table states its width, so Word does not stretch it to the text column. A merge of 90 × 500 cells takes 14 ms to write instead of 3 s.
    A table with nothing before it, such as one copied by itself, was lines of text in Hangul, and the paragraph after a table had the line spacing of the one above it there.
  - RTF export: a translucent colour lost its transparency, so a faint grey behind text, a paragraph or a cell was black. It goes as it looks on white.
  - RTF import: line spacing given in a group is not the paragraph's when the paragraph goes on past the group, as Word reads it.
  - HTML import: a small picture at the start of a paragraph joined the paragraph above, and one inside a `<span>` or a link broke the line in two; line ends of the source stayed as spaces at the edge of a line; font sizes in words, below one `em`, or in unknown units; the `background`
    shorthand, and `transparent`, which came in as black; an SVG made an empty frame; a hidden column moved the cells beside it; a `<br>` between list items began the numbers again.
  - HTML import, column widths: a table with no `<col>`, as Word and Hangul write them, came in with every column 100 px wide; the widths of its cells are read. A table in a cell is fitted to the cell.
    A pasted table wider than the text is narrowed to it; what ran past the edge could not be scrolled to. Opening a file, and RTF, keep the widths they state.
  - The right border of a table a little wider than the text, as older versions of Word make them, was cut off at the margin in the page views, print and PDF (`PageBottomLineRenderTests`).
- **HTML import** (tests `Round37HtmlImportTests`, `Round37SmallFixTests`): `<pre>` keeps its lines and spaces; a cell's alignment, a row's background and a header cell's bold and centring are read; `<blockquote>` holding paragraphs is a quote; a table in a list item is a table, and text or `<div>`-wrapped items in a list are no longer dropped; text a page does not show (`display:none`, `hidden`, `<svg>`, `<select>`) no longer comes in; `<font>`, `<mark>`, `<ins>`, `font-style: oblique`/`normal`, `!important`, `font-family: inherit`, `width="200px"` and indents in `in`, `cm`, `mm`, `pc` and `em` are read.
- **RTF import** (tests `Round37RtfImportTests`, `Round37SmallFixTests`): hidden text, text deleted under Track Changes and index entries came in as text; rows with slightly different edges made extra 100 px columns; a footer's `PAGE` field put the first page's number on every page; Korean in a link's address was lost; a picture scaled in Word came in at full size, and one with text wrapping not at all; every kind of underline, double strikethrough and text shading (`\chcbpat`) are read; `\page` ran two words together; accented letters of Mac RTF were wrong; a header's tabs and line breaks ran its parts together, and text before a bookmark in one was lost. A paragraph's formatting ends with the group it was given in, as Word reads it; the first column of a table set in from the margin is as wide as the file says; an inline table that opens its line in a file of the WinUI control stays on that line (`Release15DecisionTests`).
- **RTF export of a table cell**: text after a table in a line of the cell ran together with the cell's next paragraph, that paragraph took the line's format, and two tables side by side came back as one. Tests: `Release15DecisionTests`, `RandomDocuments_KeepWhatRtfCarries`.
- **A right-click left an inline picture or table selected**, so the menu's commands went to it. Moving with `Ctrl` and an arrow, `Home` or `End` left the caret in front of a table where it was, and `FocusDocumentEnd()` left a picture selected.
- **The last line of a page lost the bottom of its text when the line spacing was tight** (under about 133 %; 12 of a 30 pt "gj"'s
  rows at 100 %), in the page views, print and PDF. The text of such a line reaches below its box, where the page's clip ended;
  the cut-off part showed at the top of the next page when the paragraph went on there, and a PDF carried that line on both
  pages. Page breaks and line distances are unchanged. Tests: `PageBottomLineRenderTests`, `ALineAtAPageBreak_IsWrittenOnce`.
- **HTML import: a line break takes the formatting around it**: `<br>` came in as a plain 10 pt run, so the caret at the start of the
  line below it read, and typed, at that size, and formatted text or a link holding a break was cut into three runs. A blank line
  (`<p style="…"><br></p>`) keeps its own size too. Tests: `LineBreakFormatTests`.
- **Enter goes on in the same format**: at the end of formatted text it opened a plain 10 pt paragraph. The new line now takes the
  size, weight, font, colours and highlight typing at the caret would have had — a format picked but not typed yet included — and the
  blank line Enter leaves above the text keeps them too. After a heading comes body text, as before, and a link (with its blue) ends.
  Tests: `EnterKeepsFormatTests`.
- **An empty line is as tall as its first character will make it**: its height and caret came from the heading level or the default
  size, whatever its run said, so a 28 pt blank line stood at 10 pt and jumped at the first keystroke — in a table cell too — and an
  IME composition on it was drawn at 10 pt. Tests: `EmptyLineSizeTests`.
- **A document just opened is shown from its top, and the toolbar shows its format**: loading or assigning a document raised no
  `StatusChanged`, so the toolbar kept the size and spacing of the previous one until the caret moved, and `RichEditorView` stayed
  scrolled where that one had been. Undo and redo keep the view where it is.
- **Replacing text with what it already reads leaves it alone**: Replace and Replace All deleted each occurrence and typed it again, so it took the format of the text before it (a bold word lost its bold), and a Replace All that changed nothing still recorded an undo step and marked the document modified. An occurrence that already is the replacement is now counted and left as it is; the comparison is per occurrence, so `foo` → `foo` without match case still turns `Foo` into `foo`. `ReplaceAll` returns the same number as before. Tests: `FindReplaceAuditTests`, red without the fix.
- **Defects the WinUI port's file-by-file review found and this side shared** (tests `PortReviewEditTests`, `PortReviewFormatTests`, `PortReviewHtmlTests`, `PortReviewRtfTests`; 78 of their 102 cases are red without the fixes, the rest guard what must not change):
  - Import memory: the 250,000-cell bound was per table, so a small file with several ragged tables could make millions of padding cells (a 4 KB JSON file: 1.25 million). Padding now has one allowance per document, in JSON, `.flow`, HTML and RTF; cells that are really in the file are never cut.
  - HTML round trip: blank lines and blank list items made in the editor disappeared, in the body and in cells — the marker was written only for a paragraph with no run at all, and the editor's blank paragraph holds an empty one.
  - HTML import: a table's `<caption>` was dropped; two paragraphs in one `<li>`, `<dl>` entries and other block elements were joined into one line; `<col span>` widened only one column; Word's `mso-bidi-font-size` was read as the font size; the bold and colour of a cell's own style were ignored; `<div><br></div>` became two blank lines.
  - RTF import: a paragraph that follows without `\pard` lost its alignment, indent and list; Word's list markers came in as text, and lists copied from Hangul (HWP), which names the marker only in the list table, came in without one — both are lists now; a backslash before a line break; two nested tables in one cell became one, and nested tables lost their column widths, merges and shading; blank paragraphs in a cell; a header's alignment leaked into the body; `HYPERLINK \l` gave a link to the address `\l`; the rest of a table cut off in a damaged file moved into the next table; and the last paragraph of a cell was written without its alignment, indent and spacing when a table stands before it in that cell.
  - Links: removing or changing a link with no selection changed only the caret's word, or only the clicked run of a link split by formatting (`SetHyperlink`, `TrySetHyperlinkAt`, the link dialog and the context menu). They now take the whole link.
  - Editing: the format painter took its format from the wrong end of a backward selection; aligning a selection that starts after an inline table also aligned that table's cells; `Tab` over a selection in front of a URL linked the wrong text; Replace deleted a picture standing between the letters of the query; a table drawn while a picture was selected landed next to the picture; scaling a picture with only one side set distorted it.
  - Toolbar: entering and leaving the spacing box turned 90% into 100%; `112.5%` was read as 1125%; `Enter` did not give the shown spacing to a selection that mixes spacings, nor did picking the font or size already shown to one that mixes those; `Esc` applied the typed spacing instead of abandoning it.
  - Files: an edit made while Export was writing was marked saved. Import reads HTML and text that is not UTF-8 by its declared `charset`, else the system code page — a CP949 page from Word came in as replacement marks — and loads an HTML file's web pictures under the same setting as a paste, without blocking the UI.
  - Accessibility: the automation peer's `SetValue` collapsed runs of spaces and tabs and cleared the undo history. It is now an undoable edit that marks the document modified.
- **The toolbar's Undo button turns on after a column, row or picture resize**: the drag recorded its undo step but raised no `StatusChanged`, so the button stayed greyed out until the caret next moved (`Ctrl+Z` worked all along). The first move of a resize now raises it. Tests: `GuiCheckFindingsTests`, red without the fix.
- **RTF pasted from a .NET application no longer adds an invisible character**: RTF that .NET puts on the clipboard ends in a NUL after the document's closing brace. The parser read it as text, so the paste gained an extra paragraph holding one U+0000. The parser now stops at the end of the root group, which RTF ignores anything after. Tests: `GuiCheckFindingsTests`, red without the fix.
- **`RichEditorView` no longer scrolls a document shorter than the window**: the editor was stretched to the viewport's height with its own 12 + 12 px margin on top, so the content was always 24 px taller than the window. A short document could be scrolled by that much, and one opened after scrolling down came up with its first line cut off at the top. The stretched height now leaves the margin out. Test: `RichEditorViewTests.ShortDocument_DoesNotScroll_EvenAfterTheLongOneWasScrolledDown`, red without the fix.
- **`Delete`/`Backspace` over a selection that holds nothing no longer records an undo step**: a block of table cells that are already empty, and the selection `Shift+←` makes from right behind a table (it reaches into the last cell and covers no character), each pushed a snapshot identical to the document and marked it modified. The delete now checks first whether it would remove anything (`TextRange.DeletesNothing`, cells compared as the formats see them); when not, the selection only collapses. `DeleteSelection()` and `Ctrl+Backspace`/`Ctrl+Delete` follow the same rule. Tests: `NoOpDeleteUndoTests`, red without the fix.
- **Line-break control characters in a loaded document and in a pasted grid become line breaks**: the earlier fix covered typed, pasted and inserted text; a file or fragment read by the JSON, `.flow`, HTML or RTF loader still put U+2028, U+2029, U+0085 (and from JSON a raw `\r`, U+000B or U+000C) into a run, and a tab-separated paste kept one inside a field. The loaders now normalize every run of the document they build, and a break inside a pasted field is a line break in that cell. Tests: `LoaderLineBreakTests`, red without the fix.
- **Find/Replace no longer matches half of a character**: the search compares UTF-16 units, so a query a host passed that began or ended with half of a surrogate pair matched inside every character having that half; Replace All then tore each of those characters in two and left unpaired surrogates in the document. A match that starts or ends between the halves of a pair is skipped (`IndexOfWhole`, used by Find Next/Previous, Replace, Replace All, the match counter and the highlight). A half that really stands alone in the text is still found. Tests: `AuditLeftovers2Tests`, red without the fix.
- **The automation peer's `SetValue` breaks a line at every line-break character**: it made one paragraph per `\n` and cleaned `\r` only, so U+2028, U+2029 and U+0085 stayed inside a paragraph and U+000B/U+000C became a space. It now normalizes the value as typed and pasted text is.
- **A tab character survives an HTML round trip**: HTML collapses a tab with the other whitespace, so `a⇥b` in a run (pasted, inserted by a host, or loaded from JSON or RTF — the `Tab` key itself inserts spaces) came back as `a b`. A tab is now written as `<span style="white-space:pre">&#9;</span>`, which browsers render as a tab, and the reader keeps the text of a span with `white-space: pre`/`pre-wrap`/`break-spaces` as it is; a space next to a tab is written as `&nbsp;`, as next to a soft break. Text without a tab is written exactly as before, and a tab outside such a span is still collapsible whitespace on import. The WinUI port writes the same bytes. Tests: `HtmlTabRoundTripTests` (red without the fix); the round-trip fuzz now generates tabs (green at 3000 seeds).
- **Assigning `RichEditor.Document` no longer leaves the caret and selection in the document it replaced**: the caret kept pointing at a paragraph of the old document, so typing after `editor.Document = other` went into the old document (the new one showed nothing), and a selection made before the swap still copied the old document's text. A host that swapped the document from a `StatusChanged` or `TextChanged` handler lost the keystroke that raised the event. The caret now moves to the start of the new document and the selection collapses (`LoadDocument` and Undo/Redo already placed the caret themselves and are unchanged). Tests: `DocumentSwapCaretTests`, red without the fix.
- **A command that changes nothing no longer records an undo step**: removing a highlight, colour, link or tag that is not there, `ClearFormatting()` on unformatted text, setting the size or font the text already has, picking the heading level a paragraph already has, and `Shift+Tab` on a table that is not indented (or `Tab` on one at the maximum indent) each pushed a snapshot identical to the document, so the next `Ctrl+Z` appeared to do nothing and `CanUndo` turned on for no change. These commands now check whether they would change anything first, for a selection, the word at the caret and a block of selected cells. Tests: `NoOpFormatUndoTests`, `NoOpParagraphUndoTests`, red without the fix.
- **Line-break control characters in typed, pasted and inserted text become line breaks**: U+000B, U+000C, U+0085, U+2028 and U+2029 were stored as they were. The layout broke the line at them, but the model did not treat them as line breaks: HTML export wrote them as plain characters, so the break came back as a space, and with U+2028/U+2029 a click at the end of the line put the caret on the next one. `InsertText`, typing, plain-text paste and Replace now turn them into `\n`, as they already did for `\r\n` and `\r`. Text that arrives through a document loader is not changed. Tests: `LineBreakCharacterTests`, red without the fix.
- **A key pressed mid-resize no longer leaves the resize running**: a column drag keeps the table selected, so `Delete` with the button still held removed the table while the drag went on — the next move wrote widths into the removed table and pushed an empty undo step, so one Undo no longer brought the table back (top-level and nested tables). A key now ends a picture, inline-picture, column or row resize where it stands, as a release would, before it acts. Tests: `ResizeThenDeleteTableTests` (top-level and nested), red without the fix.
- **HTML export no longer merges adjacent list items with different number or bullet styles into one list**: two items at the same level and of the same kind whose marker differed (such as `a)` followed by `1.`) were written inside a single `<ol style="list-style-type:lower-alpha">`, so the second item came back with the first one's style. The writer now remembers the `list-style-type` each open list was written with and starts a new list when it changes (markers HTML writes alike, such as `Default`/`Disc`, stay in one list); table cells use the same writer. External renderers now restart the numbering of the second list. Found by the WinUI port's round-trip fuzz (seed 13779 at 20000 seeds), where a blank paragraph between the items hid it on the first trip. Tests: `ListMarkerTests.Html_AdjacentItemsWithDifferentMarkers_KeepEachMarker` (body and cell), red without the fix.
- **A space right after a soft line break (`Shift+Enter`) no longer disappears on an HTML round trip**: `"\n "` was written as `<br/> `, a space at the start of a line that HTML collapses — and when nothing followed it in the run, a whitespace-only node the reader drops as a separator. A separate `" "` run survived the first trip as `&nbsp;`, was coalesced into `"\n "` on the way back, and was lost on the second. The writer now emits a space directly after a soft break as `&nbsp;`, as it already did for the space before one. Found by the round-trip fuzz at 20000 seeds (seeds 14192 and 19657). Tests: `AuditFix2Tests.HtmlRoundTrip_SpaceAfterSoftBreak_Survives` (one run and split runs), red without the fix.
- **HTML import no longer drops enclosing inline formatting on separator spaces** ([#114](https://github.com/centwon/AvaloniaRichEditor/issues/114)): a whitespace-only text node between two inline elements (such as `<span style="background-color:..."><b>a</b> <i>b</i></span>` or `<a href="..."><b>a</b> <i>b</i></a>`) now inherits the surrounding span/link formatting and `data-are-tag` instead of emitting an unstyled plain space run.
- **Security & native safety hardening (full-codebase audit)**:
  - `PdfFontSubsetter`: specified `CallingConvention.Cdecl` on all HarfBuzz P/Invoke declarations (preventing stack corruption on 32-bit Windows `win-x86`), added native null/bounds checks before `hb_set_add` / `Marshal.Copy`, and restricted PDF stream keyword detection to after the dictionary's closing `>>` so font names containing `"stream"` (such as `BitstreamVeraSans`) no longer abort PDF font subsetting.
  - `ColorUtil`: eliminated polynomial O(m⁴) regex backtracking (ReDoS) in `rgb()`/`rgba()` parsing, anchored the pattern so gradients no longer match as solid colors, and clamped channel/alpha values in `double` before casting to `byte`.
  - `DocumentPackage`: counted oversized image entries toward `MaxPictureTotalBytes` and skipped duplicate `images/<key>` entries so crafted `.flow` archives cannot bypass the 1 GB total cap.
  - Table import bounds: capped imported row count (`TableBlock.ImportRows`) across JSON, HTML and RTF so `rows × columns` cannot bypass `MaxImportCells` (250,000) via >250,000 single-column rows.
  - `HtmlDocumentFormatter` & `ImageMime`: sanitized `FontFamily` before `AttrEscape` (preserving `&amp;` entities and preventing backslash CSS breakout), applied `TryFinite` to `font-size` (blocking `Infinity` from 400-digit numbers), fixed `SafeHref` relative-URL false positives and expanded dangerous-scheme filtering (`ms-msdt:`, `shell:`, `jscript:`, …), capped local/data/aggregate remote image bytes, and restricted `ImageMime.Safe` to the supported raster MIME types, icons (`image/x-icon`, `image/vnd.microsoft.icon`) included (blocking `image/svg+xml` pass-through).
- **Editor correctness, lifecycle & interoperability (full-codebase audit)**:
  - Drag-resizing an `InlineImage` now evicts its host paragraph from `_layoutCache`/`_heightCache` so subsequent moves re-render live instead of freezing on move #1.
  - `InlineTable.Clone()` and `InsertInlines` now wire `Table.Parent`, coalesce runs, and enforce `TableNesting.Max`.
  - Read-only arrow navigation no longer enters `_caretBlock` (preventing the caret from trapping next to tables/images).
  - Single-paragraph block pastes in `InsertBlocksAtCaret` now splice cleanly at the caret instead of jumping the caret to the start of the document.
  - Disposed transient `Bitmap` instances in clipboard/image paste, closed `_openContextMenu` on close/reset/read-only/detach, and cancelled active drags/format painter/table-draw when switching to read-only.
  - Marshalled `RichEditorView.OnLanguageChanged` onto `Dispatcher.UIThread`, synchronized `RichEditorLocalization` tables with null guards, stopped `RichEditorView.OnKeyDown` from swallowing European `AltGr` chords (`Ctrl+Alt+0/+/-`), unsubscribed `RichEditorToolbar` from `Target` on visual-tree detach, subscribed `RichEditorToolbar` to `PageMarginProperty`, and wrapped `Sync()`'s `_suppress` flag in `try/finally`.
  - `RtfDocumentFormatter`: prevented `\pict`/`\shppict`/`\shptxt`/`\pard`/`\sl` inside skipped/header/footer destinations from leaking into the document body, and projected `CellProps` onto union-grid columns in `ApplyMerges` so combined horizontal + vertical merges round-trip intact.
- **Performance, model hygiene, UX, dark-theme contrast & accessibility (full-codebase audit P1)**:
  - Populated the `_blockStarts` block map during `PagedChrome` (`ComputePageBreaks`), replaced `ParagraphTextSource.GetTextRun`'s linear scan with an O(1) cursor + binary search, rewrote `ReplaceAll` as a single pass across paragraphs, trimmed `_layoutCache` after `RenderPrintPage`/`SavePdf`, and stopped `RtfDocumentFormatter.Write` from eagerly decoding byte-backed images.
  - Made `TextPointer.CompareTo` strictly antisymmetric for detached/cross-document pointers, prevented `TextRange.MergeParagraphs` from appending zombie empty runs onto non-empty paragraphs, added null/negative-offset guards to `TextRange`, round-tripped `DividerBlock.Indent` in JSON, rejected overflowing JSON `Version` majors, enforced `TableNesting.Max` in `DocumentSerializer.FromDto`, clamped `MapViewToDoc` slice lengths against `< 0.01` breaks, and guarded formatting/print APIs (`SetFontSize`, `Indent`, `SetLineHeight`, `SetLineSpacing`, `SetHeading`, `RenderPrintPage`, `SavePdf`, `ParseImageMeta`) against `NaN`/`Infinity`/out-of-range inputs.
  - Set explicit dark ink on the light toolbar strip (fixing white-on-light contrast under Dark theme), stopped unfocused `_spacingBox` from recording spurious edits when unchanged, cleared `_sizeCombo` on off-list font sizes, added `AutomationProperties.Name` to toolbar, find bar and `InputDialog` controls, guarded `RichEditorAutomationPeer.SetValue` on `IsEnabled`, made `InputDialog` placeholder contextual (no `"https://..."` in Alt Text), updated `RichEditorView` `MinHeight` on `ZoomFactor` changes, synced `ApplyFitWidth` to `PageMargin`/`ContentLayoutWidth`, and re-localized/synced the FindBar on language and read-only changes.
  - Fixed Demo `PrintPreviewWindow` unregistered `"Demo.*"` localization keys, hardcoded A4 portrait dimensions, and undisposed `RenderTargetBitmap`/`PrintDocument` handles; completed missing `<summary>` XML tags on `TableBlock` and refreshed `docs/ARCHITECTURE.md`.
- **Remaining audit security, formatter, performance & accessibility hardening**:
  - `HtmlDocumentFormatter`: disabled auto-redirect on remote image prefetch and validated every hop against SSRF (blocking loopback, RFC 1918, CGNAT, link-local/metadata, ULA, multicast, userinfo, and non-http(s) URIs) — so with the default `AllowRemoteImagesOnPaste = true`, pictures on private-network hosts (an intranet wiki, for example) are no longer fetched on paste, and because the connection does not use the system proxy, neither is any remote picture on a network that reaches the internet only through a proxy; such pictures come in as failed fetches, as before for unreachable ones; hardened `IsTempPath` to reject symlinks/reparse points escaping `%TEMP%`; inherited own inline text styles on `<p>`/`<h1>`–`<h6>`/`<li>` (without duplicating `Paragraph.Background`), preserved heading typography on media-containing headings, and called `EnsureSpanConsistency()` on malformed overlapping table spans.
  - `ImageInfo` & `PdfFontSubsetter`: added OS/2 BMP (`BITMAPCOREHEADER`), JPEG DNL (`height == 0` + `0xFFDC`), and `.ico`/`.cur` embedded PNG/DIB dimension parsing so oversized images inside `.ico` cannot bypass `MaxDecodePixels`; scoped PDF `/Font` resource lookup per page/Form XObject to avoid cross-page `/F1` collisions.
  - `RtfDocumentFormatter` & `TextRange`: guarded DIB palette size calculation against `int` overflow, emitted paragraph `Background` (`\cbpat`) and black cell backgrounds (`#FF000000`), reset `\pard\intbl` on subsequent cell paragraphs, and compared `Brush.Opacity` and `Overline`/`Baseline` in `TextRange.CoalesceRuns`.
  - Rendering, editing, caching & localization: used `_blockStarts` binary search in `DrawDocumentBlocks` (with list-numbering hard-line rewind and off-screen caret preservation), made `SetListType` O(B + N log N) with in-place updates for single-line paragraphs, added `NotifyStatus()` to `SetListType`/`TryAutoList`/table row·column commands, added generation/snapshot guards for async document loads, clipboard paste, and `InsertImageFromFileAsync`, unified `UndoManager` Undo+Redo budget with `ImageDisplayCache` display-bitmap accounting, clamped `ImageDisplayCache` target dimensions with large-bitmap downgrade, localized `RichEditorAutomationPeer` default name and file picker filters (`en`/`ko`/`es`), added keyboard navigation to the toolbar table-size picker and `Alt+C` match-case toggle in the FindBar.
- **Second-pass audit regressions, security, dark-theme & lifecycle fixes**:
  - Paged off-screen caret & `ImageDisplayCache`: restored `_lastCaretPoint` / `BringIntoView` for off-screen carets in paged view via clipped single-block resolution (including nested and inline tables via `IsWithin`); made `ImageDisplayCache` downgrade frame-aware (`BeginFrame()`, `CanDownscale`, 2 consecutive small-only frames) so shared `byte[]` multi-size draws and headerless images never thrash, and clamped `PictureToDraw` pixel dimensions in `double` before casting to `int`.
  - Security, `ImageInfo`, HTML, RTF & `.flow`: pinned SSRF remote-image connections to the validated non-private IP via `SocketsHttpHandler.ConnectCallback` (closing DNS rebinding TOCTOU) with the system proxy bypassed (through a proxy the callback saw the proxy's address, so a host resolving to a private IP went out unchecked and a proxy on a private address blocked every remote picture), blocked trailing-dot local hostnames, IPv6 zone IDs (`%`), IPv4-compatible/translated, NAT64, discard, 6to4, and Teredo prefixes; canonicalized both `%TEMP%` and target paths component-by-component in `IsTempPath` (fixing macOS `/var -> /private/var` and multi-hop symlinks); anchored `text-decoration` regexes with timeout (preventing ReDoS); guarded HTML writer CSS margins/dimensions with `double.IsFinite`; handled JPEG byte-stuffing/SOS scanning before DNL and removed `.ico` `> 256` entry fallthrough; gated RTF `\par`/`\sect`/`\itap`/`\pn` on `Dest.Normal`, capped `_pictHex` and ran `ImageInfo.TooLargeToDecode` unconditionally, made `ApplyMerges` O(R×C) with fixed negative `\cellx` bounds, and ensured `DocumentPackage.Load` runs `EnsureDocumentShape`.
  - Editor, dark theme, accessibility & Demo AOT: prevented `Alt+Click` inside a selected hyperlink from firing `HyperlinkClicked`, included trailing text after an `InlineTable` in `LastDocumentParagraph()` (`SelectAll` / `FocusDocumentEnd` / `Ctrl+End`), cleared block/table selection in `FindNext`/`ReplaceAll`, cleared `_preeditText` in `CancelAllInteractiveModes`, included `PastePlainTextAsync` in `_pasteGeneration` and direct `Document` swaps in `_documentLoadGeneration`, preserved `AltText` across block↔inline image conversion, added `NotifyStatus()` to `RemoveList`/`SetHyperlink`/`TrySetHyperlinkAt`; wrapped light toolbar and Demo `PrintPreviewWindow` chrome in `ThemeVariantScope(Light)` for Dark theme readability, rebuilt `RichEditorToolbar` on visual-tree attach only when its language, target, read-only state, view mode or font list changed while detached (an unconditional rebuild built the first strip twice and rebuilt it on every tab switch), added `AutomationProperties.Name` to color swatches/hex/spacing/margin controls, darkened `_limitInfo` to WCAG AA `#9A4A00`, wired `Alt+C`/`Ctrl+F`/`Ctrl+H` across both FindBar boxes, and removed private reflection in Demo `BenchHarness`.

## [1.4.1] - 2026-12-05

Two fixes, both found by checking the WinUI control's issue #92 against this one. No API change: the library is 1.4.0
with these fixes.

### Fixed

- **Emptying a paragraph no longer drops its format.** Backspacing, deleting or select-deleting all of a bold 26pt
  line left a plain run behind, so the next character typed came out plain 10pt. The paragraph now keeps an empty run
  in the format of the text deleted from it, as Word keeps the paragraph mark's format (a link is not kept). Same defect
  as the WinUI control's issue #92.
- **An insert after turning a list on no longer disappears.** With an inline table or inline picture selected (a click
  on it, or just after dragging it), turning a bullet or numbered list on replaced its paragraph but left the selection
  naming the old one, so the next table, picture or divider inserted went into a paragraph that was no longer in the
  document and was lost.

## [1.4.0] - 2026-12-05

This release brings the two 1.x controls together: the members the WinUI control has had public since 1.0 are here
under the same names, and where the two behaved differently — selection and editing rules, pasting spreadsheet cells,
merging cells, links, line spacing — they now follow one rule. It also carries a link API and `IsDocumentEmpty` for
hosts, built-in Spanish, moving text by dragging it, list numbering per level, much smaller PDFs, faster hit-testing,
and the fixes of four reviews and an outside audit before release; each fix has a test that failed without it.

**API**: additions only. Code written for 1.3 compiles unchanged.

> ⚠️ **Behaviour changes — check these when you upgrade:**
> - **Backspace / Delete next to a picture or table selects it first**, and deletes it on the second press.
> - **Toggles on a mixed selection turn the format on for all** (lists and quotes); only a selection that has it
>   everywhere turns it off. The caret's paragraph used to decide.
> - **Inserting a table, picture or divider never removes the selection**; it goes in after it. Pasting several lines of
>   plain text makes a paragraph per line.
> - **Cutting a block of cells takes whole rows, columns or the table** when the block spans them; Delete empties it.
> - **Nested lists are numbered per level**: a nested bullet no longer restarts the numbers around it.
> - **Pasting spreadsheet cells** into a table fills it from the caret's cell; a grid is cut to 1,000 columns, then to
>   250,000 cells. **Merging cells** joins them on one line only when every cell is one paragraph.
> - **`AllowRichPaste = false` pastes plain text only** — no picture, no table from spreadsheet cells.
> - **On paper, text with no colour of its own is black** whatever `DefaultForeground` is; **links are always drawn blue
>   and underlined** unless coloured; `SetLineHeight` and `SetLineSpacing` clear each other; `RichEditorView` no longer
>   turns `ShowPageBoundaries` off.
> - **HTML export escapes `&`, `<` and `>` in text** (security: typed markup went out as live markup).

Verified: build with no warnings, 1,588 unit and 93 render tests, CI on Windows, Linux and macOS.

### Fixed — the audit before 1.4.0 (2026-12-05)

An outside review of everything since 1.3.0; each claim was reproduced before it was fixed, and each fix has a test that
fails without it.

- A focused read-only editor blinked its caret and repainted twice a second: focus started the blink whatever the mode.
  A viewer's caret, with `ShowCaretWhenReadOnly`, stays still now, and with none shown nothing repaints.
- Tab-separated text pasted over a selection from inside a table cell to past the table emptied the cell's unselected
  text too: the paste filled the cell the caret was left in. The selection is replaced and the grid goes in as a new
  table, as for a selection from before the table.
- An empty list item in a table cell drew its bullet or number a line's spacing above the paragraph (the top-level fix of
  2026-12-02 missed the cell walk).
- Merging cells where one holds text and a picture: the next cell's text was joined onto the first line, ahead of the
  picture. It goes in after the picture now.
- ⚠ With `AllowRichPaste` off, a picture or spreadsheet cells on the clipboard no longer paste as a picture or a table —
  paste is plain text, as the property says (the WinUI control's rule).
- ⚠ `ToggleQuote` on a mixed selection quotes every paragraph, and clears only when all are quoted — the list toggle's
  rule and the WinUI control's. The caret's paragraph decided, so a mixed selection ending in a quote was cleared.
- `StartFormatPainter` does nothing in a read-only editor; a viewer armed it and showed its cursor.
- A run of weight 600 (SemiBold) set by a host counts as bold everywhere, as HTML and RTF export already counted it and
  as the WinUI control does: `.json` saved it as not bold (it came back Normal), `GetCaretFormat()` reported it not
  bold, and Ctrl+B on it set Bold instead of clearing it.
- HTML import checks whether an element holds a block or a picture once per element (it searched the whole subtree
  again at every level, quadratic in deeply nested Word and Docs HTML) — the WinUI control's memo.
- Tests: `Release14AuditTests`, `ListMarkerBaselineRenderTests` (empty item in a cell).

### Added — the WinUI control's host API, under the same names (2026-12-03)

- `RichEditor`: `ClearFormatting()`, `CopyAsync()`, `CutAsync()`, `PasteAsync(bool plainOnly = false)` — the context
  menu's and Ctrl+C / Ctrl+X / Ctrl+V / Ctrl+Shift+V's commands, for a host's own toolbar (the keys now run these
  methods; what they do is unchanged). `EditHyperlinkAsync()` (Ctrl+K's dialog), `CurrentLinkUri()`,
  `OpenLinkAtCaretAsync()`, `FocusEditor()`, `HasBlockSelection` (a picture or table selected as an object).
  `InsertImageBlock(byte[], string? mimeType = null)` and `InsertInlineImage(byte[], string? mimeType = null)` — an
  inline picture is one character, its own size made smaller to fit the line and 240 wide at most.
- `RichEditor.CanvasBackground` — the continuous canvas's background (default none, the host's shows through); page view
  draws its desk and paper over it. `RichEditor.ShowCaretWhenReadOnly` — a viewer can show a still caret, for readers who
  move by keyboard.
- `RichEditorView.Document`, `IsReadOnly`, `ShowCaretWhenReadOnly` forward to the editor.
- `RichEditorToolbar.ToolbarLevel`, `ShowPageControls` and `ShowFileActions` are styled properties now
  (`ToolbarLevelProperty`, …), so XAML can bind them.
- `Paragraph.CloneFormat()` (an empty paragraph with the same format) and `TableBlock.Extract(r0, c0, r1, c1)` (a block of
  cells as a table of its own — what copying a cell block puts on the clipboard).
- Tests: `HostApiParityTests`, `CanvasBackgroundRenderTests`.

### Changed — pasting tab-separated text and merging cells, the same as the WinUI control (2026-12-03)

- A grid pasted as a new table is cut to 1,000 columns first, then to the rows that 250,000 cells leave — the WinUI
  control's shape (600 × 500 was 600 × 416 here). Filling a table's cells adds rows within the same bound; it added a row
  for every line.
- A selection from outside a table into one of its cells is replaced by the pasted grid as a new table, as every paste
  replaces the selection. It filled the cell and left the selected text in place.
- Merging cells joins them on one line only when every merged cell is a single paragraph. When only the first cell was,
  a merged cell's first paragraph was pulled up onto that line and its others were not; its paragraphs stay paragraphs now.
- Test: `TsvAndMergeParityTests`.
### Fixed — list numbering across nesting levels, and markers above their line (2026-12-02)

- Nested ordered lists shared one count: the first child of "1." showed `b)` and the next parent `3.`, on screen and in
  RTF ([#104](https://github.com/centwon/AvaloniaRichEditor/issues/104)). Each level counts on its own now: an ordered
  item steps its level and starts the deeper ones over, a bullet starts its level and the deeper ones over, and
  anything that is not a list item starts the whole list over. So a nested bullet no longer restarts the numbers of
  the items around it. A table cell counts on its own; the RTF writer numbered every ordered item in a cell `1.`.
  Reported with the cause and a fix by @offetoffe. Test: `ListNumberingTests`.
- A bullet or number was drawn from the top of its line, so with the line spacing above the text it stood higher than
  the text beside it — 4 px at 100%, 8 px at 200% ([#105](https://github.com/centwon/AvaloniaRichEditor/issues/105)).
  It sits on the baseline of its item's first line now, in a table cell and on an empty item too.
  Reported with the cause and a fix by @offetoffe. Test: `ListMarkerBaselineRenderTests`.

### Fixed — a font from a TrueType collection: the whole file in the PDF, and the wrong face (2026-11-22)

- `SavePdf` embedded a collection (`.ttc`: Batang, Gulim, Microsoft YaHei, …) as the whole file. It is now cut to the
  glyphs used, as a plain font of the face the text was drawn with. Measured on Windows, three paragraphs of Korean:
  Batang 7,057,619 → 25,322 bytes, Gulim 5,192,554 → 15,797; thirty paragraphs: Batang 7,058,947 → 20,819, Gulim
  5,193,723 → 14,746 (the same sentence repeated, so fewer different glyphs).
- A PDF cannot say which face of a collection it means and viewers draw the first, so Nirmala UI and Nirmala Text Bold
  and Semilight showed the regular's outlines. The face is found by the PostScript name the PDF carries. Of the 48
  collection faces installed here each found itself; those four now match their own outlines, and the other 44 render
  as before (MuPDF, PDFium). A collection in which that name is missing or appears twice is left as it came.
- Every subset font now leaves out `GDEF`, `GSUB`, `GPOS` and `cmap`, which a font addressed by glyph id does not use.
  With the first, HarfBuzz 8.3.1 failed on large sparse CJK sets and the font stayed whole; with only the layout tables
  gone, re-packing `cmap` crashed the process (an access violation) for a document of 9,971 different characters in
  Microsoft YaHei, which now saves in 4,316,223 bytes (12,546,661 whole). Other fonts shrink a little too (three
  paragraphs in Malgun Gothic, regular and bold: 28,772 → 27,923); 358 installed non-collection fonts render and
  extract as before.
- A visible difference: a subset carries no embedded bitmap strikes, so at small zoom Windows' built-in PDF engine
  draws Batang, Gulim or MS Gothic from outlines where it showed the bitmaps of the whole collection.
- Tests: `VectorPdfTests.ACollection_IsCutToTheFaceTheTextWasDrawnWith`, `ACollectionWhoseFaceCannotBeTold_IsLeftAsItCame`,
  `ASubset_CarriesNoCharacterMap`, and on Windows `ADocumentInACollectionFont_IsASmallPdf`,
  `NirmalaBold_IsCutFromTheBoldFace`, `ASparseSetOfABigFont_IsStillCut`, `AHugeSetOfABigFont_DoesNotCrashHarfBuzz`.

### Fixed — a saved PDF carried nearly whole fonts (2026-11-22)

- `SavePdf` embedded most of a font whenever its ToUnicode map had more than one `bfrange` line in a block: the lines
  were read two values at a time, so a destination and the next line's start passed for a range of glyphs to keep.
  Measured on Windows: three paragraphs of Korean in Malgun Gothic 6,959,570 → 28,772 bytes, thirty paragraphs
  7,403,671 → 238,984, one line of English in Inter 55,662 → 8,930. Pages render and their text extracts as before.
- The same misreading threw on a destination of three or more UTF-16 units, which would have left every font in the
  file whole (reproduced on the map reader; none of the measured documents had such a line).
- Tests: `VectorPdfTests.ToUnicodeRanges_GiveOnlyTheirSourceGlyphs`, `AFontWithToUnicodeRanges_KeepsOnlyTheShownOutlines`,
  `AFewKoreanParagraphs_StaySmall` (Windows), each red before the fix.

### Added — `RichEditor.IsDocumentEmpty`, for a host's own UI (2026-11-20)

- A bindable direct property (`IsDocumentEmptyProperty`), true while the document holds only paragraphs with no
  characters; a table, picture, divider or inline object is content, and so is whitespace. It is updated after every
  edit, undo and redo, when the `Document` is replaced, and on `NotifyDocumentChanged()` — after the edit, not on the
  next frame, so an editor that is not drawn keeps it current too ([#97](https://github.com/centwon/AvaloniaRichEditor/issues/97)).
  Test: `IsDocumentEmptyTests`.

### Fixed — a copied cell block kept no row heights when the table's list was short (2026-11-18)

- A cell block copied or cut as a table dropped every set row height when the table's `RowHeights` did not
  reach the block's last row. Rows past the list now count as unset (0) and any set height is kept, the WinUI control's
  rule (#95). Test: `EditingAndTableImprovementsTests.CellBlockAsTable_WithRowHeightsShorterThanTheBlock_KeepsTheSetHeight`.

### Added — built-in Spanish (2026-11-17)

- `RichEditorLocalization` has a Spanish (`es`) table for every key (contributed in #91), and a test that each built-in
  table has exactly the English table's keys. Two terms were corrected after review: the character-format command is
  "Formato de fuente" (it read "Fuente", the same as the font-name box), and the image-count warning carries the ⚠ the
  other languages show.

### Added — drag selected text to move it, Ctrl to copy (2026-11-17)

- Pressing inside a text selection and dragging moves the text to where it is dropped, or copies it with Ctrl held (the
  drop caret shows a "+"); the dropped text is left selected and the move is one undo step. Several paragraphs move as
  paragraphs. A press that does not move places the caret on release, as a click did. Dropping inside the selection
  does nothing; a selection across table cells is not dragged as text (#92).
- A TSV (Excel) paste with the caret in a table cell fills that table's cells from the caret's cell, adding rows as
  needed, instead of putting a new table inside the cell. Blank lines between pasted rows are dropped (#92).
- Tests: `EditingAndTableImprovementsTests`.

### Fixed — undo after redo, merged cells, nesting depth, saving (2026-11-17)

- Typing right after Redo joined the redone step, so one Undo took back both the typing and the redo. It starts a step of
  its own now.
- Merging cells that held several paragraphs, pictures or tables kept them in cell order (they could come out shuffled);
  merging or splitting cells, and changing a cell's vertical alignment, remeasures the table — an inline table's too.
- Copying several paragraphs inside one cell kept them as paragraphs, with their list format; they came out as one.
- Tables nest at most 32 deep, as the RTF reader already allowed: inserting a table deeper does nothing (and leaves no
  undo step), pasting there pastes plain text, and HTML read deeper is flattened into its cells' content. Any document
  the editor holds can now be saved.
- JSON saving writes no infinite or NaN number: a margin is left out, a column width becomes 100, a row height 0. It threw.
- HTML export takes `;` out of a font name, which ended the `style` declaration early.
- Deleting text keeps one empty run in an emptied paragraph, and deleting an inline picture joins the same-format runs
  on its two sides.
- Drawing a table with the mouse at the top level is no wider than the text area.
- Tests: `EditingAndTableImprovementsTests`, each red before its fix (#92).

### Changed — selection and editing rules, the same as the WinUI control's (2026-11-09)

- List toggle: a mixed selection turns the list on for every paragraph; only a selection that is all this kind turns it
  off (the caret's paragraph used to decide). Off clears the level and marker style too, not just the kind — a nested
  item kept its indent with no marker. Test: `SelectionEditRulesTests`.
- Tab over several selected paragraphs steps each one in (Shift+Tab out) — a list item a level, any other paragraph an
  indent step — instead of typing four spaces over the selection. A list item alone steps its level too.
- "Treat as character" works on a table or picture inside a table cell: it becomes inline in a paragraph of that cell, and
  back (it was top-level only; the table menu had no such item for a table in a cell). A picture turned inline is scaled
  down to the line it joins — the cell's content width, and at most 240 — as on the WinUI control.
- Inserting a table, picture, divider or inline table never removes what is selected: it goes in at the end of a text
  selection (whichever way it was made — a backwards one put it at the start), or right after a selected picture or
  table (it went where the caret had been before the click), and the selection is let go of. A paste still replaces the
  selection.
- Several lines of plain text pasted (the plain-text step of a paste, and Ctrl+Shift+V) become a paragraph per line, with
  the caret paragraph's format and the caret's character format — lines pasted into a list item are list items. They
  went into one paragraph with line breaks.
- The border of an inline table, or of a table inside a cell, selects the table as an object, as a picture is selected:
  a frame shows, Delete removes the table, Ctrl+C copies it, and any other key lets go of it (an inline table's: the key
  works right after it). It selected all the table's cells as text, so a letter typed then emptied them. A right-click
  there, and a viewer's, selects it the same way.
- Cutting a cell block takes its cells with it: the whole table when all of it is selected, whole rows or whole columns
  when the block spans the table; any other block of cells is emptied, as before. Delete and Backspace on a cell block
  empty it — a table whose cells were all selected was removed.
- A Ctrl shortcut lets go of a selected picture or table, as on the WinUI control: Ctrl+Delete and Ctrl+Backspace delete
  it, Ctrl+←/→ go on by a word from right after an inline one, Ctrl+C and Ctrl+X still take it. It stayed selected:
  Ctrl+A then Delete removed only the object, and Ctrl+Delete deleted a word at the caret, which may have been far away.
- A cell block grows over a merged cell reaching into it from outside, and over whatever that brings in, so no merge
  sticks out of it: painting, clearing, formatting and merging all take the grown block. It was the box of its two
  corner cells, and Delete cleared such a merge but not the cells beside it in the rows it spans.

### Performance — the toolbar builds once, its pickers when first opened (2026-11-09)

- A `RichEditorView`'s first frame allocated about 7.8 MB, nearly all of it the toolbar: the strip was built once per
  property set (constructor, `Target`, `ToolbarLevel`), and every build made the pickers' panels too — two colour
  palettes, the 80-cell table grid, the list and line-spacing menus — though most are never opened. A toolbar without a
  `Target` builds no strip now, and each picker's panel is made the first time it opens. `RichEditorToolbar.Palette` is
  read then, so set it before a colour picker first opens. Test: `ToolbarLazyBuildTests`.

### Added — a link API for hosts (2026-11-08)

- `RichEditor.HasSelection`, `GetHyperlinkAt(Point)`, `SetHyperlink(string?)` and `TrySetHyperlinkAt(Point, string?)`, so a
  host can build its own link UI without reflection (contributed in #87). `SetHyperlink` works like the other format
  commands: on the selection (a cell block counts), or the caret's word when nothing is selected. Points are in the
  editor's coordinates, page view included. Changing a clicked link keeps the selection.
- An address of only whitespace removes the link; any other is trimmed — the WinUI control's rule (#89).
- Test: `HyperlinkApiTests`.

### Fixed — documents that opened but could not be saved, and an RTF token that emptied a file (2026-11-08)

- HTML numbers were read with `double.TryParse`, which takes `Infinity`, `NaN`, `1e400` and a 400-digit number. Such a
  value — in `line-height`, `margin-left`, a `<col width>`, the paragraph-spacing marker — went into the model, and every
  later JSON or `.flow` save of the document threw. The HTML reader now keeps only finite numbers, after unit conversion
  too (`1e308pt` is infinite in px).
- Tables nested more than about 12 deep could not be saved: JSON's default depth is 64, while the HTML reader builds
  tables as deep as its DOM bound and the RTF reader to 32 levels. Reading and writing now allow a depth of 320.
- RTF `\sl-2147483648` overflowed `Math.Abs`, and the reader's guard returned an empty document for the whole file.
- Test: `SaveFailureFixesTests`.
- A `.flow` package bounded each picture (256 MB) but not their sum: a document referring to many highly compressed
  pictures inflated without limit. Past 1 GB of pictures the package is now refused as unreadable.
- Pasting HTML requested every distinct remote picture at once, each up to 256 MB. Only the first 64 are fetched now;
  the rest are skipped like a failed download.
- Test: `InputTotalBoundsTests`.
- The RTF writer let a `javascript:` link out (the HTML writer never has), and wrote a `"` in a link's address as it was,
  ending the field's address there. Script links now go out as plain text; a quote goes out as `%22`.
- HTML text colour and highlight were matched anywhere in a style, so `color:` inside a quoted font name became the text
  colour. They are read at the start of a declaration only.
- Test: `LinkAndFontNameEscapeTests`.
- A click below a paragraph's last line (its bottom margin, a cell's bottom padding) put the caret one character past
  where the same x on that line does: Avalonia reports any point under a layout as a trailing-half hit. Test:
  `ClickPastEndOfLineTests.ClickingBelowTheLastLine_LandsWhereTheSameXOnTheLineDoes`.
- The paragraph the editor keeps before, after and between tables was saved with no runs, where the WinUI control saves
  one empty run — the same document as different JSON. It holds one empty run now, as an Enter split leaves, and so does a
  blank line read from RTF (which has no way to write an empty run, so a saved blank line came back different).
  Test: `NormalizedParagraphRunTests`.
- Pasting several paragraphs: a list or heading pasted onto an empty line lost its bullets or heading level, the pasted
  runs stayed unjoined and a stray empty run was left behind — and the WinUI control saved the same paste differently.
  Both follow one rule now: the first pasted paragraph joins the text before the caret and the last the text after it; a
  side that is empty takes the format of the pasted paragraph joining it; equal-format runs rejoin and nothing empty is
  left behind; the caret ends after the pasted content. Test: `PasteSpliceRuleTests`.
- Page view: a table or picture that moved whole to the next page was still drawn on the previous one — its top edge as a
  1-px line at the page's end and, when selected, its frame across the room it left — and the room acted like the object
  (hovering showed the move cursor). Tests: `PageRoomClickTests`, `PageSliceRenderTests`.
- Page view: dragging a table row or a picture larger, past the end of its page, made the page flicker — the row height
  swung back and forth as it moved between pages. The drag's travel is measured on screen now. Test: `RowResizePageViewTests`.
- Drawing a table with the mouse from the empty area below the last line: the preview started under the pointer, but the
  table went in after the last line, above where it was shown. The preview starts at the content's bottom now.
  Test: `TableDrawEmptyAreaTests`.
- The table-drawing preview shows the picked grid's cell lines and a "rows × cols" label, as the WinUI control's does; it
  was one plain rectangle. Test: `TableDrawPreviewRenderTests`.
- Clicking (or right-clicking) a picture while the caret was off-screen scrolled the view to the caret, and clicking a table
  inside a table cell scrolled it to wherever the caret had last been drawn. The view now stays on what was clicked.
  Test: `PictureClickScrollTests` (the table-in-a-cell case has no headless test).

### Changed — the WinUI control's behaviour where the two differed (2026-11-09)

- `RichEditorView` no longer turns `ShowPageBoundaries` off. Set by code, that counted as the host's page setup: a host
  that also set a paper size by code saved `"ShowPageBoundaries":false` and saw a borderless column, where the WinUI
  view saved and showed pages. Test: `ViewPageBoundaryTests`.
- Read-only, `ReplaceNext` does nothing and returns `false`, as `ReplaceAll` does. It moved the selection to the next match
  and returned `true` for a replacement that never happened. Test: `ReplaceNextReadOnlyTests`.
- Text with no colour of its own is black on white paper — page view with page boundaries, printing, PDF — whatever
  `DefaultForeground` is. A dark-theme host's light grey drew faint text on the paper. `DefaultForeground` still colours
  the host's own canvas (continuous view). Test: `AutoForegroundOnPaperRenderTests`.
- A link is drawn link blue unless it has a colour of its own, and always underlined — a struck-through link too. It was
  drawn in the plain text colour, and lost its underline once it carried a strikethrough. The caret format reports the
  link as drawn, so Ctrl+U on any link has nothing to change. Tests: `LinkLookTests`, `CaretFormatReportTests` (updated).
- `SetLineHeight` clears a proportional `LineSpacing`, and `SetLineSpacing` a fixed `LineHeight`. A fixed height set on a
  paragraph with a proportional spacing changed nothing on screen and the file kept both. Test: `LineSpacingExclusiveTests`.
- Pasting from Word or HWP with local file images off kept none of their pictures: their clipboard HTML refers to the
  pictures the copy just wrote under `%TEMP%` (as `file:` or `ms-clipboard-file:`). A paste (`ParseHtml`, `ParseHtmlAsync`)
  now takes pictures from `%TEMP%` only; the editor's `LoadHtml`/`InsertHtml` still read no local file, and nothing
  outside `%TEMP%` is read. Test: `TempFilePasteImageTests`.
- RTF and HTML write a run bold from SemiBold (600) up. Only exactly 700 was written bold, so an ExtraBold or Black run
  lost its weight entirely in Word or a browser. Test: `BoldFromSemiboldTests`.
- RTF: `\par` inside a table cell starts a paragraph, as in the body. It was read as a line break, so a cell's
  paragraphs — from Word, HWP or this library's own RTF — came back as one paragraph and lost their format.
  Test: `RtfCellParagraphTests`.
- RTF: each table row states its definition again right before `\row`, as Word writes it. HWP needs it there, and
  without it dropped the table and pasted the cells as plain lines. Test: `RtfRowDefinitionRepeatTests`.
- RTF: a divider inside a table cell is no longer written as a bottom border, which had no `\pard` after it and could
  run on into the cell's next paragraphs in Word. Test: `RtfCellDividerTests`.
- The toolbar's Export offers PDF, as the WinUI view's does; saving a PDF leaves the document marked modified, since a PDF
  cannot be opened again. Import lists only the files it can read (`.flow`, `.json`, `.html`, `.htm`, `.rtf`), and an empty
  file is nothing to import (it was reported as a JSON fault). Test: `ViewExportImportTests`.

### Performance — hover, click and arrow keys no longer walk the whole document (P3, 2026-11-02)

- The hit-tests walked the document from its first block on every call: a hover twice per mouse move, a click or
  drag once, an arrow key several times. Measured at 16,000 paragraphs (`InteractionCostProbeTests`): a mouse move
  10.8 ms, a click 12.2 ms, an arrow key 23.6 ms plus its re-measure. They now find the point's block in a map of
  block starts the measure walk records anyway, and visit it and its neighbours (the WinUI port keeps the same map).
  The map is used only while that measure stands — any edit or invalidated measure falls back to the walk from the top.
- Test: `BlockMapTests` asks every hit-test the same questions with the map and without it, over a document of every
  block kind.

### Internal — duplicated helpers shared (2026-11-02)

- A run's underline/strikethrough is read and built in one place (`RunDecorations`): the JSON, HTML and RTF formatters
  and `TextRange` each had their own copy. The HTML writer's top-level list nesting is the `ListNesting` its table
  cells already used, instead of a hand-kept copy (the WinUI port already shared it). No output changes.
- Test: `HtmlFormatterTests.TopLevelLists_OpenAndCloseInOrder_OnePerLine` pins the nesting the copy produced.

### Performance — an unchanged frame no longer allocates with the document (2026-11-02)

- The render walk built every paragraph's text before its cull check: a string per paragraph of the whole document on
  every frame — caret blink, scroll, hover — about 6 MB a frame at 4,000 paragraphs, 2 GB over one scroll to the end
  (found by the scroll probe while measuring P7). It is now built only for a drawn list paragraph, as the WinUI port
  already does; emptiness and the culled numbering read the runs.
- Test: `PerFrameAllocationTests` (render project) — four times the document, about the same allocation per frame.

### Changed — Backspace / Delete next to a picture or a table selects it first (user decision, 2026-11-01)

- At a paragraph's start (Backspace) or end (Delete), a picture or table beside it is now **selected** by the first
  press (the blue border) and deleted by the second, as in Word and HWP. One press used to delete a whole table at
  once. The select step is not an edit (no undo step, not modified). A divider is still deleted at once (it has no
  selection chrome); inline pictures and inline tables still behave as characters.
- Links keep opening on a plain click (the WinUI port now does the same).
- Tests: `BlockSelectBeforeDeleteTests`; `TableCellBehaviorTests` updated to the two-press behaviour.

### Fixed — RTF paragraph format and fonts, picture kind through HTML/RTF, CSS alpha, readers, undo, performance (file-by-file audit 2026-11-01)

- **RTF reader**: alignment (`\ql`/`\qc`/`\qr`/`\qj`), left indent (`\li`), cell shading (`\cbpat`) and fonts
  (`\fonttbl`, `\f`, with each font's `\fcharset` code page for its bytes) were not read; `\pard` now resets them.
  The symbol words (`\rquote`, `\lquote`, `\ldblquote`, `\rdblquote`, `\emdash`, `\endash`, `\bullet`, the
  spaces) were dropped, as were Word's old `\pn` bullets and numbers. A `\dibitmap` picture and one with no blip
  type are read by their bytes.
- **Picture kind**: a large inline picture came back a block and a small block picture came back inline from HTML and
  RTF (the size rule decided). Each writer now marks the kind (`data-are-inline`/`data-are-block`,
  `{\*\arpicinl}`/`{\*\arpicblk}`); unmarked input keeps the size rule.
- **CSS colours** go through one parser (`ColorUtil`, from the WinUI port): `#RGBA`/`#RRGGBBAA` and `rgba()` alpha are
  read; a fully transparent colour is no colour.
- **HTML**: `<h4>`–`<h6>` inside a paragraph were not bold or sized (only h1–h3 were).
- **JSON reader**: an enum written as a number (`"ListType":"7"`) or a comma list was taken as a value no code
  handles; it now falls back like an unknown name. A dotless version past the legacy `1`/`2` (`"3"`) is refused like
  any newer major.
- **No undo step for**: `SetHeading(0)` on body text, `SetListStyle` with the style the paragraphs already have, a cell
  background that is already that colour.
- **Images off**: HTML paste and `InsertHtml` no longer fetch pictures when `AllowImages` is false. A dropped file
  larger than a package picture may be (256 MB) is skipped instead of read whole.
- Undo/redo scroll the caret into view; the caret blink timer runs only while focused and editable; both timers stop
  when the control leaves the tree; copy failures are reported instead of escaping an `async void`; a character format
  on a cell block redraws and updates the toolbar at once.
- Performance: the selection's position sort uses the order it already built (each comparison walked the document);
  a table moved sideways reuses its measured rows (an inline table was re-measured between measure and hit-test);
  the HTML reader's style patterns are compiled once; a layout's text run is a slice, not a copy;
  `TableBlock.Clone` no longer builds and throws away a default grid.
- Tests: `Audit4Tests` (the paste/drop limits and the timers have no automated test).

### Fixed — HTML picture sizes, relative font sizes and colours; RTF paste pictures; status bar (review 2026-11-01, third pass)

- HTML: a picture's size came from any property ending in `width`/`height` (`border-width:1px`, `line-height`,
  `max-width`); `font-size` in `em`/`rem`/`%` was read as px (1.2em → 0.9pt); `text-decoration-color`/`border-color`
  were taken as the text colour.
- Paste: when the RTF had pictures this reader cannot decode (WMF/EMF from HWP/Word) and none came through, the HTML
  flavour is used if it has them (from the WinUI port).
- `RichEditorView`: the page count is computed only in page view (in continuous view every keystroke paginated at the
  paper's width and thrashed the height cache), follows paper/orientation/margin changes, and the status bar
  follows a language change.
- HTML: an inline table on a list item's line came back flattened to its cells' text (the WinUI port's widened
  fuzz, seed 1488); a list item's fill, indent, alignment and spacing were not read back (the port fixed this in 1.1); a quoted list
  item lost its quote and a quote that was a heading its level (`data-are-q`, `data-are-h` now on `<blockquote>` too).
- Tests: `ReviewFixes20261101cTests` (the paste fallback and the status bar have no automated test).

### Fixed — no-op edits that checkpointed, missing remeasure after some edits, waits not re-checked (review 2026-11-01, second pass)

- **No undo step for an edit that changes nothing**: Ctrl+X with nothing selected, OK on an unchanged alt text, OK on
  an unchanged link address. Each pushed an undo step and marked the document modified.
- **Remeasure after**: Ctrl+X, the context menu's Cut/Delete, `InsertHtml`, `ReplaceNext` on the last match,
  `ReplaceAll`, and replacing a picture. Before, page breaks and the scroll extent stayed stale (and `StatusChanged`
  was missed) until the caret next moved.
- **Re-checked after an await**: Ctrl+Shift+V, the alt-text and link dialogs, and replacing a picture no longer edit a
  document that was swapped, or went read-only, meanwhile. Replacing a picture is now refused on a read-only editor.
- `ReplaceNext`/`ReplaceAll` normalize the replacement's line endings like typing does (a raw `\r` reached the run).
- The HTML reader's colours are `ImmutableSolidColorBrush`, like the other readers' (CLAUDE.md rule 8).
- RTF: a line break between `\uN` and its fallback character no longer counts as the fallback.
- Tests: `ReviewFixes20261101bTests` (the remeasure and await re-checks have no automated test).

### Fixed — HTML entities in attributes, emoji in HTML, RTF header/footer text, stale paste (code review 2026-11-01)

- **HTML attributes are read with their entities decoded.** HtmlAgilityPack returns attribute text raw, so a pasted
  link `href="…?a=1&amp;b=2"` kept the `&amp;` (wrong address when clicked) and the writer escaped it again — one more
  `amp;` per HTML round trip. A remote `<img src>` with `&amp;` was fetched at the wrong address. Chrome's
  `style="font-family: &quot;Malgun Gothic&quot;"` read as the family `&quot` (the style regex stopped at the `;`).
- **Emoji in `ToHtml()`/clipboard HTML.** `HtmlEntity.Entitize` numbered UTF-16 units, so 😀 went out as
  `&#55357;&#56832;` — two U+FFFD in browsers, Word and HWP. Text is now escaped by code point (`&#128512;`), and the
  reader decodes numeric references past U+FFFF (HtmlAgilityPack left `&#128512;`/`&#x1F600;` as literal text).
- **RTF header/footer text**: `\{ \} \\ \~` and code-page `\'hh` were taken only in body text — a header
  `Report {draft}` came back as `Report draft` from our own RTF, and a Word/HWP header in code-page bytes came in empty.
  `\_` (Word's non-breaking hyphen) is now read as U+2011 instead of being dropped.
- **Paste re-checks the editor after each await**: a document swap or a switch to read-only while the clipboard was
  read or a pasted page's pictures downloaded (up to 5 s) no longer lets the paste land in the new or read-only document.
- **RTF keeps a run's highlight and a link's address** (backported from the WinUI port): the writer emits `\highlightN`
  and a real `{\field{\*\fldinst{HYPERLINK "url"}}{\fldrslt …}}`, and the reader takes both — so a Word/HWP link pasted
  through RTF now arrives as a link. Before, highlights were dropped and a link left as plain underlined text.
- **Remote pictures on paste are read up to 256 MB** (`DocumentPackage.MaxPictureBytes`, the bound every other picture
  source has); `GetByteArrayAsync` buffered up to 2 GB.
- Tests: `ReviewFixes20261101Tests` (the paste and download bounds have no automated test).

### Security — ⚠ text that looked like markup was written to HTML as markup

Found reviewing how a host application round-trips tables through `LoadHtml`/`ToHtml` (2026-10-31).

- **`ToHtml()` and the clipboard HTML did not escape `&`, `<` or `>` in text.** The writer used HtmlAgilityPack's
  one-argument `HtmlEntity.Entitize`, which entitizes non-ASCII characters but leaves those three alone. Typed text
  such as `<img src=x onerror=alert(1)>` went out as a live tag — script in any host or paste target that renders the
  HTML — and came back as nothing on import (data loss). A bare `&` also made the output unparsable to strict
  (XML) readers. Text is now fully escaped; every run of every paragraph and cell goes through the one writer.
- Test: `HtmlAuditTests.TextThatLooksLikeMarkup_IsWrittenAsText` (a paragraph and a cell, two round trips). The fix
  reverted turns it red.

### Fixed — a cell's lone formatted text lost its formatting through HTML

- A cell holding one formatted run is written in the bare form (`<td><b>bold</b></td>`), and the reader handed the
  `<b>` itself to the inline parser, which reads only an element's children — so the cell's own bold, italic,
  underline, strike or styled colour was dropped on import, in our own round trip and in foreign HTML of that shape.
  The reader now parses the element itself (`ParseInline`, the per-node half of `ParseInlines`).
- Test: `HtmlAuditTests.AFormattedRunAloneInACell_KeepsItsFormatting`. The fix reverted turns it red.

### Fixed — ⚠ a selection into an inline table deleted the table's other cells (data loss)

Found by the WinUI port's audit before publishing its 1.3.0 (2026-10-18); the same model here, measured here too.

- **One Shift+Left from just after an inline table, then Delete, emptied every other cell of the table.** In
  `ab[table]cd` the caret right after the table steps into the end of its last cell — nothing is selected yet — and
  Delete cleared all the cells before it. A selection that entered the table with Shift+Right from just before it
  copied the line's text after the table, which it never covered.
- **Cause: the order of positions.** The document order lists an inline table's cells right after the paragraph that
  holds it, and positions were compared by that order — so every cell position sorted after the host's text after the
  table, and a selection from there back into the table read as "everything from the host's text to that cell": every
  other cell. Round 35, 2026-10-15 and the 1.3.0 audit each fixed a case of this in one path; the order stayed.
- **Fix: one rule.** A position inside an inline table sits, for its host paragraph, between the table's offset and the
  next (at any depth; new internal `PositionOrder`). `TextPointer.CompareTo` uses it, and each paragraph's covered part
  follows from it mechanically (`TextRange.Covered`). Delete, formatting, the text, the highlight and the copy all use
  those parts.
- **Copy takes what Delete removes.** A table an endpoint lies in is copied with its structure and only the covered
  text (it was cloned whole while Delete cleared only the covered cells — a cut pasted back more than it took). The
  whole-table check (`SelectedWholeTable`) takes a cell's end in position order: a cell whose last paragraph holds an
  inline table ends at that paragraph's end, not inside the inline table.
- A selection covering an inline table whole now formats the table's text too, and its plain text includes it — as
  selecting the table would.
- An empty paragraph inside the range stays a line of the selection (the first draft kept only paragraphs with a
  covered character, and a blank line between two selected lines vanished from the copied text — the port's AOT
  sweep caught it; the letter-comparing fuzz cannot).
- Tests: `SelectionPositionOrderTests` — the reported cases, the order itself, and a random-selection fuzz (documents
  with inline tables three deep, four ranges per seed: the letters the copy holds are the letters Delete removes).
  Before: 8 of the first 9 ranges differed. After: 0 over 20,000 seeds. Each fix reverted turns a test red.

### Fixed — a hyperlink that wraps was a link on its first line only ([#75](https://github.com/centwon/AvaloniaRichEditor/issues/75))

- Clicking the second or a later line of a wrapped link placed the caret instead of opening it; right-click showed the
  text menu (no Edit/Remove/Open link) and hovering showed no hand cursor. The link hit-test trusted
  `TextLayout.HitTestPoint`'s `IsInside`, which is false on every line after the first. It now checks the point
  against the text span of the line under it (top-level paragraphs and cell paragraphs alike).
- Test: `LayoutCacheBoundTests.AWrappedLink_IsFoundOnItsLastLine` (and a point past the line's end is still not a
  link). The fix reverted turns it red.

## [1.3.0] - 2026-10-17

This release carries what hosts asked for (page margins, row and column commands, the shortcut table, a default text colour
for dark themes, a view mode, a way to tell the editor about edits made to the model directly) and three audits:
round 34 (files no test reached), round 35 and a last pass over all of `src/` before this release. Those audits
found inputs that ended the host process — 11 KB of nested HTML, deeply nested RTF tables, document sizes adding up
to infinity — and inputs that cost gigabytes or minutes; every one has a test that failed before its fix.

**API**: additions, plus one source-compatible change — `SetForeground` takes `IBrush?` (`null` = the default
colour). Code written for 1.2 compiles unchanged.

> ⚠️ **Behaviour changes — check these when you upgrade:**
> - **A bare `RichEditor` shows every document continuous.** Pages are drawn only with `ViewMode = Page`
>   (`RichEditorView` opens in it). A host that set `PageSize` on a bare editor to show pages adds that line.
> - **Line spacing follows HWP**: a percentage of the font size, 160% by default. Files are unchanged, but
>   existing documents render with the new spacing.
> - **A table, picture or divider sits one line gap below the text above it**: their `MarginTop` defaults to
>   `Block.AutoTopMargin` (NaN). Code that does arithmetic with `MarginTop` must expect NaN.
> - **Headings carry their bold and size on their text**: applying a heading writes them onto the runs, and
>   un-bolding heading text now stays un-bolded.
> - **The JSON this writes is smaller and its bytes differ** (defaults left out, non-ASCII as is, no
>   indentation). The schema is unchanged and every earlier reader reads it. A newer major format is refused on
>   load, and so is input that is not a document of this library — no more silently empty documents.
> - **A block goes where the caret is** (a paragraph is split around it), and **Tab in any table's last cell adds
>   a row**.
> - **Rich paste honours `AllowImages` / `AllowTables`**; pasted HTML never reads pictures from network shares,
>   and script links are dropped on every input path.
> - **Untrusted input is bounded**: pictures to 100 megapixels, tables to 1,000 columns / 250,000 cells, HTML to
>   128 levels, RTF table nesting to 32, `.flow` entries to 256 MB.

Verified: build with no warnings, 1,364 unit and 60 render tests, CI on Windows, Linux and macOS.

### Fixed — the last audit before 1.3.0: two crashes, a hang, data loss (2026-10-17)

The whole of `src` read again after rounds 34 and 35; every defect below was measured red first, fixed, and the fix
taken back out to see the test go red again.

- **Sizes a document states could add up to infinity, and the host's window threw at its next measure.** Each number is
  finite — the JSON reader refuses `1e400` since 2026-10-15 — but two pictures 1e308 high, two paragraphs with a 1e308
  top margin, or a run of size 1e308 at 160% line spacing summed past a double's range, and Avalonia's layout pass throws
  on an infinite desired size. Pasted HTML reached it without any file: `<img width="Infinity" height="Infinity">`, a
  `line-height:Infinity`, and our own spacing marker were taken as they came. The editor's measured height is kept finite.
- **Deleting a selection from a line's own text into its inline table deleted the table and the rest of the line.**
  Round 35 fixed a selection reaching the table from the line above; one starting before the table on the same line
  still covered that line to its end. Copy and formatting had the same overreach.
- **A table of more than 10,000 cells all but stopped the editor.** The layout cache pruned itself on every build past
  10,000 entries, walking the whole document each time to find nothing to drop, because a table draws every cell in one
  render: 20,000 cells took 77 s to draw. Now 1.3 s; 250,000 cells (the import bound) 7.4 s.
- **Tab-separated text pasted as a table had no size bound.** Every other importer applies one (round 35); 4.5 KB of
  clipboard text — one line of 1,500 tabs over 300 short lines — made 451,500 cells and did not come back. Bounded the
  same: 1,000 columns, 250,000 cells.
- **A `.flow` package's `document.json` was inflated without a bound.** Round 35 bounded the picture entries; a 379 KB
  package inflated its document to 400 million characters and 1.9 GB. Now refused past 256 MB, like a damaged package.
- **A BMP header claiming `int.MinValue` pixels threw `OverflowException`** out of the picture size menus (original size,
  presets, treat as character), which read the size outside any handler.
- **←/→ in a table nested in an inline table's cell did nothing at its edge**: the caret was in neither the inline
  table's order nor the document's.
- Tests: `Release13AuditTests` (unit), `Release13RenderAuditTests` (real Skia).

### Changed — ⚠ a bare editor shows every document continuous; pages are drawn in page view (2026-10-17)

**`RichEditor.ViewMode`** (`RichEditorViewMode.Continuous`, the default, or `Page`) decides how the document shows on
screen; the page setup stays the document's and is kept, saved and printed either way, like a word processor's draft
view against its print layout. Before, the paper a document named decided the screen too, so an A4 file opened in a
small editing box drew an A4 page on a grey desk. `RichEditorView` opens in page view, so a host using it sees no
change. The toolbar offers paper, orientation and margins only while its target is in page view (they change nothing a
continuous editor shows), and brings them back when the host turns it on.

- ⚠ **A host that sets `PageSize` on a bare `RichEditor` to show pages now also sets `ViewMode = Page`.**
- Tests: `ViewModeTests` — each of the three changes undone turns its test red. The tests that drew pages on a bare
  editor (21) set page view and keep their meaning.

### Added — `RichEditor.NotifyDocumentChanged()`, for a host that edits the document in place (2026-10-17)

The model raises no change notifications (`Paragraph.Inlines` and a cell's `Blocks` are plain lists), so a host that
changed `Document` itself — adding or removing blocks, inlines or run text — left the editor working on what it
had last seen. Measured: removing the paragraph that held the caret made the next typed text go into the removed
paragraph (lost, while `IsModified` turned on); Enter in an added paragraph became a line break, because the
paragraph had no parent to split in; a table added at the end had no paragraph after it, so text typed at the end went
into its last cell. Assigning the same document again does nothing, and assigning it through `null` clears the
undo history. `NotifyDocumentChanged()` re-wires and normalizes the document, drops the layout caches, keeps the caret
and selection in their paragraphs when those are still there (offset clamped) and moves them to the end of the
document otherwise. Undo history is kept; the next keystroke starts a new undo step, so the host's edit is not taken
back with the typing before it.

### Fixed — `InsertText` was not an undo step (2026-10-17)

The editor's own callers record an undo checkpoint before they insert, so the public method recorded none. Ctrl+Z
after a host's `InsertText` undid the edit before it, taking the inserted text along, or did nothing when there was
none. Each call is its own undo step now.

A space after a list prefix (`-`, `*`, `1.`) turns the paragraph into a list, and that took an undo checkpoint of its
own on top of the one just taken: the same document twice, so one Ctrl+Z did nothing (found in the 1.3.0 audit). It
happened through `InsertText(" ")` and, already before, when the space was typed after the caret had moved away from
the prefix and back. The list now takes its own step only when nothing else has just taken it.

- Tests: `HostModelMutationTests` — red without the call, without the run reset and without the checkpoint;
  `SpaceAfterAListPrefix_UndoesStepByStep` red without the fresh-checkpoint check (2 of 3 ways).

### Fixed — data loss and a save that never succeeds (2026-10-15)

- **A number past the range of a double (`1e400`) in a JSON document read as infinity**, which JSON cannot spell: the
  document opened, and every save of it then failed. Such a document is now refused on open (`JsonException`), like any
  other value of the wrong type.
- **HTML: a heading or formatted paragraph holding an inline table lost its formatting on every round trip.** The
  reader counted the inline table (and the `<p>` in its cell) as block content, so it read the `<h1>`/`<p>` as a mere
  container and dropped the heading level, alignment and spacing; the writer, after an empty run, left the table
  unmarked as the start of its paragraph, so the reader merged it into the paragraph above.
- **Copying from the middle of a paragraph, across a table, into the middle of another, then pasting in the editor
  brought back the unselected text of both end paragraphs.** The copy takes what is selected now.
- Tests: `DataLossFixesTests` (JSON, HTML), `DataLossFixesEditorTests` (copy) — each red before its fix.

### Added — `RichEditor.DefaultForeground`, the colour of text that has none (2026-10-11)

Text without its own colour was drawn black, whatever the host's theme, so a dark-theme host showed black text on a
dark page. `DefaultForeground` (default black, so nothing changes unless a host sets it) now colours unstyled runs,
the list markers that follow them, an empty heading's caret line and IME composition text. ClearFormatting now
leaves the colour unset instead of writing black, so cleared text follows the host's brush too.
Named after its siblings `DefaultFontFamily`/`DefaultFontSize`; the WinUI port's `TextForeground` is renamed to
match. Contributed in the fork [olivierjc/AvaloniaRichEditor](https://github.com/olivierjc/AvaloniaRichEditor) and ported here.

### Fixed — host buttons in `RichEditorToolbar.TrailingItems` took focus (2026-10-11)

The pass that clears `Focusable` on the strip ran before the trailing host items were added, so clicking one took
focus from the editor (the caret disappeared and the next keystroke went to the button). The class docs promised
both slots. Found in the same fork.
### Added — "Automatic (default)" in the toolbar's text-colour picker (2026-10-11)

The picker had no way back to the default colour short of ClearFormatting (only the highlight picker had a "none"
button). It now clears the run's colour, so the text follows `DefaultForeground`; `SetForeground` accepts `null` for
that (`IBrush?`, source- and binary-compatible). Same button and API shape as the WinUI port.

- Tests: `ToolbarFocusTests`, `ToolbarClickInteractionTests` (focus, the automatic colour), `CaretFormatReportTests` (ClearFormatting), and a pixel
  test in `RenderPixelTests` (marker and text in the brush, an explicit colour still wins).

### Changed — a heading's bold and size are on its text, as in the WinUI port (2026-10-01)

⚠ **Behaviour change.** A heading was drawn bold and at its level's size whatever its runs said, so its bold could
not be turned off and 10 pt could not be shown in one. Now applying a heading writes bold and the level's size onto
its text — each time, re-applying the same level included — and in between they are ordinary character formats.
The port has worked this way since 2026-09-13, and the two editors disagreed on the same file: a port document whose
heading text the user had un-bolded showed bold here, and saving it dropped the port's `"HeadingFormat": 1` marker,
so the port then re-bolded it for real.
- Files without the marker (everything written before) look as before: the editor writes the old look onto the
  runs once when it receives the document. The marker then travels with it (saved files, undo), so text the user
  un-bolded stays un-bolded. The readers themselves load a file as it was saved.
- Ctrl+B in a heading now toggles; ClearFormatting there returns to the heading's look; Enter's body paragraph
  leaves the heading's format behind; text typed into an empty heading gets it; picking the level already shown in
  the toolbar re-applies it. A block inserted mid-heading leaves the tail a heading in its own format.
- HTML: un-bolded heading text is written `font-weight:normal`, and the reader now honours `font-weight:normal`
  (Google Docs wraps a paste in `<b style="font-weight:normal">`, and everything came in bold). A 10 pt run inside a
  heading is written with its size. RTF: heading runs are written as they are (no forced `\b`).
- Tests: `HeadingStyleTests` (the port's 12 plus the mid-heading insert), three older tests changed to the new rule.
  Each of 15 changes undone on its own turns its test red.

### Changed — one document is the same bytes in both editors (2026-10-01)

- JSON and `.flow` loads join equal-format neighbouring runs, as the HTML and RTF readers already did and as the port
  does: a file split one line into any number of runs, and the same content now loads as the same model.
- Colours are written `#AARRGGBB` in upper case, as the format states and the port writes. `Color.ToString()` wrote a
  known colour's NAME (`"Red"`) and anything else in lower case. Every reader takes either.
- `Alt` and `VAlign` are written where the port writes them (field order is the written order).
- `tests/…/Fixtures/format-1.0-interchange.json` uses every field in the canonical form. The port holds the same file
  and the same test — read it, write it back, byte for byte — so a change to what either editor writes fails in the
  repository that made it.

### Changed — the JSON writer leaves out what every reader assumes (2026-10-01)

**The schema is unchanged** (still `"1.0"`), and every reader since 1.0 reads the new output exactly as before —
checked directly: the tree before this change read 18 documents written the new way (the fixpoint set and corpus
pages) and produced, byte for byte, what it produces from its own output, as JSON and as `.flow`.

- Fields equal to the value a reader assumes when they are absent are not written: a run's `Bold`/`Italic`/
  `Underline`/`Strikethrough` false and `FontSize` 10, a paragraph's `HeadingLevel`, `ListLevel`, `Indent`, `IsQuote`,
  `MarginRight`, `ListType` `None`, `TextAlignment` `Left`, each block kind's own default bottom margin, `Type`
  `Paragraph`/`Run`, a table's `Rows`/`Columns` (readers rebuild them) and its span grids when nothing is merged.
  The legacy `IsListItem` — documented as never written — had been written on every paragraph.
- **Non-ASCII text is written as it is.** Korean went out as `정보…`, six bytes a character and unreadable
  in a diff. Characters HTML is sensitive to (`< > & ' "`) are still escaped, so the JSON can be embedded in a page.
- **Not indented.** Indentation was half of every document.
- Measured on `tests/corpus`: 240.6 → 37.7 KB, 3,043 → 378 KB; the kitchen-sink document 15.9 → 1.3 KB. A `.flow`
  package changes little on disk (its `document.json` was already deflated).
- ⚠ **Hosts that compare saved JSON byte for byte** (snapshot tests) will see the new form.

Also:
- **A newer major format is refused** by `LoadJson`, `LoadJsonAsync` and `LoadPackageAsync` (`JsonException`, like a
  damaged file): it would come in with what this reader does not know turned into empty paragraphs, and a save would
  write that over the file. `DocumentSerializer.Deserialize` stays lenient. An unknown block or inline `Type` within
  the same major is read as text and reported to `RichEditorDiagnostics`.
- A paragraph whose `MarginTop` a host set to `Block.AutoTopMargin` (NaN) threw on save — JSON has no NaN.
- `docs/DOCUMENT_FORMAT.md` caught up with the code: damaged input throws (it said "empty document"), the default page
  margin is 15 mm (it said 12.7/10.6), an absent `MarginTop` on a table, picture or divider is automatic (it said 0),
  and the round-35 import bounds.

### Fixed — round 35: a full audit; the size and depth of untrusted input (2026-10-01)

Every source file was read. Most of what turned up is one axis earlier rounds never measured: how LARGE and how
DEEP a pasted or opened document may be. Tests: `Round35AuditTests`; every fix was reverted once to see its test
go red (the depth ones take the test host down, which is the point).

**Crashes no handler can catch (stack overflow = the host application exits)**
- **2,000 nested `<div>`s — 11 KB of HTML — killed the process on paste.** The HTML walkers recurse once per DOM
  level. The DOM is now flattened to its text below 128 levels (walked without recursion), and
  HtmlAgilityPack's id index — whose subtree removal recursed too — is off. 20,000 levels now parse in ~3 s.
- **Deeply nested tables overflowed the renderer** (150 levels drew, 400 did not), and RTF's `\itap` had no bound:
  a few tens of KB of RTF built them. RTF nesting is read at most 32 deep; HTML's is bounded by the DOM depth.

**Data loss**
- **Deleting a selection that ended inside an inline table deleted the whole line holding that table** — its text
  after the table, and the table itself — though the selection never reached either. Document order puts an
  inline table's cells after their host paragraph, so the host counted as "between" the ends. A drag or
  Shift+→ from the line above makes that selection. The host now contributes only its text before the table
  (after it, for a selection that starts inside one) — for delete, copy text and formatting alike.
- **A host that opened a file by assigning `Document` left the previous file undoable**: Ctrl+Z put the OLD file
  back, for the next save to write over the new one. Assigning a document now starts a new history; undo and
  redo, which swap documents through the same property, keep theirs.
- **Pasting one paragraph that held an inline table among text dropped the table** (HTML or RTF paste — e.g. from
  another instance of this editor).

**Security**
- **A picture's MIME type from a JSON or `.flow` file went into `<img src="data:…">` unescaped**, so
  `image/png" onerror="…` became an attribute of the exported — and clipboard — HTML. Types that are not a plain
  `image/…` are replaced by what the bytes say, on reading and again on writing.

**Memory and time from a few bytes**
- **A picture header claiming 40000×40000 — 1.5 MB of PNG — took 1.6 GB to decode** (real Skia), and pastes kept
  that bitmap on the model. Decoding "to a small width" was worse: 2 GB for 20000×20000 (Skia decodes whole first).
  Pictures claiming over **100 million pixels** are not decoded: paste and import refuse them, and one already in
  a document keeps its bytes but is not drawn.
- **Imported tables are bounded to 1,000 columns and 250,000 cells.** Every reader padded short rows to the widest,
  so one wide row over many narrow ones (JSON), a `colspan` (HTML) or a run of `\cellx` (RTF) multiplied a few MB
  into a billion cells. RTF also looked each boundary up with a linear search per cell.
- **A `.flow` package inflated every `images/` entry, used or not**: 63 KB held 64 MB of zeros. Only the pictures
  the document refers to are read, each up to 256 MB.
- An HTML row with more than 1,000 cells threw `ArgumentOutOfRangeException` out of `ParseHtml`.

**Smaller**
- A table with no rows (from JSON, or a host's model) is dropped: arrowing into such an inline table threw out of
  the key handler. `InsertTable` with a size below 1 inserts nothing (a negative one overflowed in Measure).
- A `ListLevel` outside 0–8 from JSON (or a host) threw out of the HTML export at -1, and at a million wrote a
  million `<ul>`s. It is read as 0–8, as RTF already did, and written clamped.
- `<script>`/`<style>` inside a paragraph's content came in as text.

**Follow-up, the same day — the four the audit had left for later, measured and fixed**
- **A JPEG could slip past the pixel cap.** Fill bytes before a marker — legal JPEG — were read as a segment
  length, the frame header was skipped, the size came back unknown, and a picture of unknown size is decoded
  whatever it claims. Markers without a length field are stepped over too.
- **An RTF paste with many vertical merges froze**: 20,000 two-row merges (1.4 MB) took 29.6 s, because each
  merge scanned the whole grid. A range of plain cells cannot straddle a merge, so it no longer scans: 0.38 s,
  and 2.7 s at the import bound (500×500, 8.7 MB).
- Merging into a cell that starts with a nested table put the merged text into that table's first cell.
- A font name containing `;` ended its RTF font table entry early; the `;` is dropped from the name.

### Changed — the layout cache holds what is on screen, not the whole document (2026-09-30)

Measure, pagination and every walk that only steps past a paragraph (hit-tests, link lookup, block lookup)
now read its **height** from a separate, weak-keyed height cache instead of taking its text layout, and a
render builds layouts only for the paragraphs it draws. After each render the layout cache is trimmed back
to the 256 most recently used — never evicting one the frame itself drew, since a visible table draws every
cell. Measured with `LayoutCacheProbe` (800×600 window, real Skia):

| | before | after |
|---|---|---|
| 8,000 paragraphs, loaded | 8,000 layouts, 270 MB managed | 29 layouts, 39 MB |
| 8,000 paragraphs, scrolled to the end | 8,000 layouts, 276 MB | 343 layouts, 45 MB |
| scrolling, per page (8,000 / 2,000 paragraphs) | 29–36 / 10–11 ms | 29–41 / 14–15 ms |

The cost is that a paragraph scrolling back into view is shaped again (the 2,000-paragraph scroll above);
its height stays cached, so nothing moves. The per-frame walk over all blocks is unchanged and still
dominates large documents.

Fixed along the way, found by a new fuzz oracle (an edited editor measures what a fresh one given the same
document measures):
- **Toggling a bullet or numbered list kept the old height.** The list gutter narrows the wrap width, but the
  list commands only repainted, so the editor measured as before until something else invalidated it.
- **A paragraph's signature could miss two changes made in one edit.** Select all + line spacing set both a
  paragraph's and its inline table cell's line spacing from "default" (NaN) to a value; those differ only in
  a double's top bits, and the signature hash carried differences only upward, so the two cancelled (1 in 28
  value/heading pairs) and the paragraph kept its old layout and height. Wide values now go through a
  full-avalanche mix first.

### Fixed — memory held by paragraphs and pictures an edit removed (2026-09-28)

The per-paragraph layout cache pruned only once it passed 10,000 entries, and it is keyed by paragraph, so a
paragraph that editing took out of the document stayed reachable — with its text layout (~30 KB), and through
the layout's picture callback any inline picture's bytes — until then. Measured with the new
`LayoutCacheProbe` (`tests/AvaloniaRichEditor.Tests.Render`, `RICHEDITOR_PERF=1`, real Skia):

- A 2,000-paragraph document rewritten by "select all + type" and a paste, four times over: managed heap
  141 → 210 → 278 → **346 MB**, back to 76 MB only when the cap finally pruned. Now **81 MB flat**.
- 20 inline pictures (40 MB) deleted by editing, undo history aside: **39.5 MB stayed alive**. Now 5.7 MB.

Every content edit now schedules a prune one second after the last one. The walk costs ~1–2 ms at 2,000
paragraphs and ~3–5 ms at 8,000 — too much per keystroke, nothing once per pause — and it only drops entries
for paragraphs no longer in the document, so nothing reshapes. Found by measuring what the WinUI port asked
about after bounding its own caches.

Not changed here: the cache still held a layout for EVERY paragraph of the document (Measure, Render and
hit-testing shared it) — ~20–40 KB each, 6–9× the document model; 8,000 paragraphs ≈ 240–300 MB. Bounded by
the entry above (2026-09-30).

### Fixed — found by the WinUIRichEditor port's audit (2026-09-24)

The port audited what it had taken in since its last release (these files among it); each defect below
was reproduced here with a failing test before it was fixed.

- **The public row/column commands left an object selected after removing it.** A nested table or a
  picture selected in a row or column that `DeleteTableRow`/`DeleteTableColumn` removed stayed selected
  outside the document, and Delete then edited the detached row — an undo step that changed nothing
  visible — instead of acting at the caret. The selection now lets go of an object the edit took out;
  one still in the document stays selected.
- **Margins saved to RTF came back a hair off.** RTF stores whole twips, so 15 mm went out as 850 twips
  and came back as 14.993 mm: after a round trip none of the toolbar's five steps matched its own preset,
  and the JSON stored a custom margin. A value that is a whole tenth of a millimetre and writes back to
  the same twips is now read as that value; one between tenths (Word's 1.25 inch, 31.75 mm) keeps its
  exact length.
- **Script links (`javascript:`, `vbscript:`, `data:`) were dropped only when reading HTML.** One in a
  JSON or `.flow` file was kept and written back out in exported and clipboard HTML. The JSON reader now
  drops it too, and the HTML writer applies the same check, so a link a host sets with `SetHyperlink`
  does not leave as a script link either.
- **An empty list item came back as an item holding a line break.** The writer marks an empty item
  `data-are-empty` and gives it a `<br>` for outside renderers, as it does a blank paragraph, but the list
  reader honoured neither: the `<br>` was read as content. It now reads an empty item the way it reads a
  blank paragraph; an unmarked empty item in foreign HTML is still dropped. (The port's reader dropped the
  item outright, which let the items either side merge into one list and lose a marker — its fuzz found it.)

### Fixed — audit of the files no test reached (2026-09-23)

Round 34 read the files whose members no test named (context menu, tables, the toolbar's page controls,
formatting, images, find/replace, then rendering, pagination, hit-testing, object drag and the clipboard,
then keyboard/pointer input and the RTF and HTML formatters),
and every suspected defect was reproduced with a failing test before it was fixed.

- **Typing after a table left through its menu went nowhere.** Deleting a table from the right-click menu,
  or turning an inline table back into a block, left the caret in a cell of the removed table.
- **A right-click kept a table held by its border.** After the border was clicked, a right-click elsewhere
  moved the caret but the table stayed held, and a right-click in one of its cells greyed out the cell
  items. Turning a held table into an inline one left the removed table held too.
- **Deleting an inline picture, or making it a block, put the caret past the end of the paragraph** when
  the caret was after the picture.
- **A host setting the paper size from code had its choice overridden by the toolbar.** Page boundaries
  were switched on, and a zoom that matched no preset jumped to fit-width.
- `InsertDivider`, `ReplaceAll` and `ReplaceNext` changed a read-only document; the other editing commands
  already refuse.
- Commands that changed nothing no longer leave an undo step that undoes nothing, or mark the document
  modified: outdent at 0, choosing the current alignment or line spacing, removing a list from text that
  has none, choosing the current margin, "Original size" on a picture already at that size, and Replace
  All with no match.
- **A picture that failed to decode drew the blocks after it too high.** They overlapped the space where
  the picture should be, while clicks still went to the right places.
- **Quote bars and paragraph backgrounds were missing** on paragraphs in table cells, so Quote in a cell
  looked like it did nothing. They were also missing on empty lines, which broke the quote bar at every
  blank line.
- **Pasting a picture or spreadsheet cells over a selection** left the selected text in place instead of
  replacing it, as every other paste does. The deletion and the insert are now one undo step.
- ↓ from a table held by its border did not enter a row when the caret's column had an inline table
  inside a cell.
- Ctrl+drag copied a table or picture even with `AllowTables` / `AllowImages` off. Moving an existing one
  is still allowed.
- The HTML put on the clipboard for other applications dropped the top and bottom margins of paragraphs.
- The raster PDF fallback swapped red and blue where the renderer produces RGBA pixels (Skia on macOS).
- **Security: pasted HTML could make the editor connect to another machine.** An `<img src>` pointing at
  a file on a network share (`file://host/share/x.png`) was opened. On Windows that starts an SMB
  connection, which offers the user's NTLM credentials to that host; the attempt also froze the paste for
  about 20 seconds. Network shares are now never read, whatever `AllowLocalFileImages` says. That setting
  only covers files on this machine.
- **Script links (`javascript:`, `vbscript:`, `data:`) in pasted or loaded HTML are dropped.** The text
  stays and the link does not. Before, the link was kept and written back out into exported HTML and the
  clipboard HTML that other applications receive. The editor itself never opened such links. Variants a
  browser would still accept are caught too: any letter case, leading whitespace, a tab inside the scheme,
  and HTML entities.
- Backspace/Delete on a selected inline picture, and Ctrl+X on one, left the caret past the end of its
  paragraph when the caret was after the picture.

### Changed — margin menu and Tab (2026-09-23)

- The right-click margin menu's **Top** list for a table, picture or divider starts with **Auto (one
  line)**, the default since the previous change. It is checked when the block uses it. Nothing else
  could restore it once a size was picked.
- **A table, picture or divider goes where the caret is.** In the middle of a paragraph the paragraph
  splits and the block goes between the two halves. At the start of a paragraph the block goes before it,
  and at the end after it. This applies to paste, the insert buttons and dropped files. Before, every
  block went after the caret's paragraph, so a picture pasted over a word mid-line landed below the whole
  paragraph. Dragging an object already worked this way.
- **The toolbar has a Quote button** beside the lists (new icon slot `RichEditorIcon.Quote`). Before, the
  default UI had no way to set a quote: the right-click item appeared only with `ShowFormattingMenu`, and
  there was no shortcut.
- **Tab in a table's last cell adds a row to that table**, as in Word and HWP. Only the document's last
  table used to grow; from any other table, Tab jumped into the next table below. In a nested table,
  Tab still moves on to the next cell of the table around it.

### Added — page margins (2026-09-20)

The margins were two constants nothing could reach: a host could pick the paper but not how much of it to
write on, and an RTF from Word or HWP had its own margins dropped, so a document opened here paginated
differently from what its author saw.

- `RichEditor.PageMargin` and `PageSetup.Margin`, four sides in **millimetres** (`PageMargins`), defaulting
  to `PageSetup.DefaultMargin` — 15 mm on every side. Millimetres because that is the unit a page is discussed in: paper sizes
  are defined in mm, Word and HWP show margins in mm, and RTF carries them as physical length. A dedicated
  type rather than Avalonia's `Thickness`, which means device pixels everywhere else in a UI framework.
- They belong to the document: saved in JSON/`.flow` (omitted at the default, so a document that never
  touched them keeps its bytes) and applied on load, like the paper size.
- RTF writes them (`\margl`/`\margr`/`\margt`/`\margb`, and the section-level pair HWP reads) and now
  **reads** them, so a file from another word processor keeps its own margins.
- A margin that would leave no page to write on — negative, NaN, or two sides adding up past the paper — is
  refused: the property keeps its last usable value, and a file falls back to the default.
- A margin band too thin for the header, footer or page number leaves it undrawn, rather than centring the
  line half off the paper and half over the body text. The margins stay exactly what was asked for.
- The toolbar's page controls gained a **margin picker** beside paper and orientation, so the person using
  an app built on `RichEditorView` can change them too: five steps in millimetres (5 / 10 / 15 / 20 / 30)
  in a box built like the line-spacing control — the margin icon, the current step, a chevron for the list. Margins that match no preset (a host's, or a document's) select nothing rather
  than showing one that is not the page's. New icon slot `RichEditorIcon.PageMargin`.

### Changed — a table, picture or divider sits one line gap below the text above it (2026-09-21)

Reported from the demo: a table sat flush against the paragraph above, with none of the air the line
spacing gives between two lines of text. Both ends were at zero — paragraphs carry no bottom margin
(HWP-style) and these blocks carried no top one.

- `Block.AutoTopMargin` (NaN) is the new default `MarginTop` for `TableBlock`, `ImageBlock` and
  `DividerBlock`: the editor resolves it to one line gap of body text, so it follows the document's font
  size and line spacing. A stated margin, **0 included**, is used as given.
- JSON writes nothing for it and reads a missing top margin back as auto, so a file that never expressed
  an opinion — every file written before the field existed — gains the gap.

### Fixed — a picture's own outline was painting over its edge (2026-09-23)

Reported from the demo: at a high zoom, a picture looked cut by a pixel or two. Nothing clipped it — a
picture carries a faint outline marking it as an object, and a pen is centred on the rect it strokes, so
half of that line lay on the picture and replaced its outermost half-pen on every side. The bold border of
a selected picture, and the one around a picture inside a table cell or a selected inline icon, did the
same with twice the weight. All of them now sit half a pen outside the picture, touching none of its
pixels. (A table's borders go the other way — see below — because there the line is the table's own ink.)
That moved the top line of a picture opening a page just above the page's content clip, which cut it off;
the outline, selection border and handles are now drawn after the page's content, bounded by the paper.

### Fixed — a table's outline was cut where a page break crossed it (2026-09-20)

Reported from the demo. A 1px pen is centred on the rect it strokes, so a cell on the table's edge put half
its line outside the table's own box; a page break lands on that box, and the page's clip cut the line in
two — part of its weight at the bottom of one page, the rest at the top of the next (measured: 67% of a
whole line). The edges that are the table's boundary are now drawn half a pen inwards, which keeps a
table's ink inside the box pagination knows about — and lands those lines on whole pixels, so they come out
crisper as well. Interior borders, shared by two cells, are unchanged.

### Added — the keyboard shortcut table is public (2026-09-20)

A host building its own toolbar or menu could not read the gestures the editor acts on, so it had to write
"Ctrl+B" again somewhere the editor cannot see — and the two drift the day a binding changes.

- `RichEditorShortcuts.All` lists every shortcut; `Display(id)` gives the hint text ("Ctrl+B"), `Gesture(id)`
  the primary `KeyGesture` for a menu item.
- The types are now public as `RichEditorShortcutId` (enum) and `RichEditorShortcut` (record), renamed from
  the internal `ShortcutId`/`ShortcutSpec` so they carry the same prefix as the rest of the public surface.
  New commands are appended, so the enum's numeric values keep their meaning.
- `All` hands out a read-only view: the editor's key handler matches against the same table.
- Matching a key event to a command stays internal — a host can match against `All` itself, and how the
  editor routes keys stays free to change.

### Added — row and column commands a host can call (2026-09-20)

The row/column edits were reachable only from the right-click menu, so a host that builds its own toolbar —
or fills a document by script — had to edit `TableBlock` itself, which skips the undo checkpoint, the parent
wiring and the layout invalidation the editor's own commands do.

- Naming the table: `InsertTableRow(table, at)`, `DeleteTableRow`, `InsertTableColumn`, `DeleteTableColumn`.
  `at` == `Rows`/`Columns` appends.
- Acting at the caret: `InsertRowAbove()`, `InsertRowBelow()`, `DeleteRow()`, `InsertColumnLeft()`,
  `InsertColumnRight()`, `DeleteColumn()`. "Below" and "right" go past a merged area, as the menu does.
- Each call is one undo step and returns whether anything changed: `false` for a read-only editor, an index
  out of range, a table belonging to another document, or the last row/column of a table (always kept).
- Works on nested and inline tables. Public API added — the next release is a minor bump.

### Added — a Find button on the toolbar (2026-09-19)

From the WinUI port. It opens whatever answers Ctrl+F (`RichEditorView`'s find bar, or a host's own find UI via
`FindRequested`), and shows only while something does — on a bare editor with a toolbar there is nothing to open.
A viewer's toolbar has it too (find only reads). New icon slot `RichEditorIcon.Find`.

### Added — the find bar, Ctrl+F / Ctrl+H / F3 (2026-09-19)

From the WinUI port. The search engine was there (`FindNext`, `FindPrev`, `ReplaceNext`, `ReplaceAll`, highlight-all)
but nothing reached it.

- `RichEditor.FindRequested` is raised by Ctrl+F (find) and Ctrl+H (find and replace); find works read-only, replace
  only when editable. F3 / Shift+F3 repeat the last search (`FindAgain`, `LastFindQuery`, `LastFindMatchCase`).
- `RichEditorView` answers with a bar under the toolbar: Enter = next, Shift+Enter = previous, Esc = close, a chevron
  for the replace row, match case, and an "n/m" counter; closing it clears the highlight. `ShowBuiltInFindBar = false`
  leaves the request to a host's own UI (`ShowFindBar` / `HideFindBar` open and close it from code).
- Public API added — the next release is a minor bump.

### Fixed — AltGr characters were taken by Ctrl+Alt shortcuts (2026-09-19)

From the WinUI port. AltGr arrives as Ctrl+Alt, so on a layout with AltGr characters the heading shortcuts
Ctrl+Alt+1..6 swallowed German AltGr+2 (²) and AltGr+3 (³). A Ctrl+Alt key that produces a character is now typed.

### Added — Ctrl+K opens the link dialog (2026-09-19)

From the WinUI port. On a link, the dialog opens with its address; elsewhere it inserts one on the selection or the
caret's word, as the context menu's Insert Link does. The menu item shows the shortcut.

### Fixed — Import, and "draw table" mode (2026-09-19)

From the WinUI port's audit, measured here first.

- **Files with a byte-order mark did not import.** Notepad (before Windows 10 1903), Visual Studio and PowerShell 5 write
  one; the format check did not skip it, so HTML, JSON and RTF with a UTF-8 mark and HTML and JSON in UTF-16 all went to
  the JSON reader and failed, with nothing on screen. The mark now sets the encoding.
- **"Draw table" mode** stayed armed across opening a document or an undo (the next click inserted a table into the
  document just opened) and across a lost pointer capture. It is now cancelled. A table drawn inside a table cell was as
  wide as the drag — wider than the cell, drawn over its neighbours; it is now limited to the cell, and the preview shows
  the limited size.
- No public API change.

### Added — handles to stretch a picture's width or height alone (2026-09-19)

From the WinUI port.

- A selected picture has three handles: the **bottom-right corner** keeps its proportions (as before), the **middle of
  the right edge** changes only the width, the **middle of the bottom edge** only the height (Word's arrangement). The
  cursor follows the handle (↘ ↔ ↕). Block pictures, pictures in table cells and inline pictures alike.
- One drag is one undo step. A picture in a cell is resized from the size it is drawn at, so the edge follows the pointer.
- No public API change.

### Fixed — pictures resized out of their proportions were soft, and fine detail aliased (2026-09-19)

- A picture is drawn stretched into its rect, but its display bitmap was decoded to fit INSIDE that rect with the
  source's aspect — one axis came out short (a 4:3 photo shown 400×100 was drawn from a 200×124 bitmap). It is now decoded
  to cover the rect (never above the source).
- Pictures are drawn with high-quality filtering, so shrinking the short axis of a squashed picture no longer skips rows
  (fine lines at random spacing, small text garbled).

### Changed — copying a picture allocates a third as much (2026-09-17)

From the WinUI port, which measured it.

- Copy puts the selection on the clipboard as CF_HTML, with each picture as base64. The HTML writer built every
  picture as strings of the whole payload several times over (the base64, the tag, the paragraph around it, the
  builder growing, the final string, the clipboard `<div>`), then the CF_HTML envelope was made a string and encoded to
  UTF-8 on top. Copying one 10 MB picture allocated **205 MB** (`CopyAllocationProbeTests`, `RICHEDITOR_PERF=1`).
- Base64 is now written a slice at a time into a builder sized for the payload, the `<div>` goes into the same builder,
  and the envelope is built straight as UTF-8 bytes: **67 MB**. Exporting the same document to RTF: 120 → 80 MB (the body
  is sized up front and the result built from it directly). Output is unchanged byte for byte.
- No public API change.

### Changed — pictures are drawn from a bitmap decoded at the size they are drawn (2026-09-16)

From the WinUI port, which measured the cost: six 4000×3000 photos shown 240 px wide held ~280 MB of decoded pixels.

- The editor drew the model's `Image`, whose getter decodes at **source** size and keeps the bitmap on the element —
  and on every undo snapshot, which shares it. A 12 MP photo shown as a thumbnail held 46 MB for as long as the
  document (or its history) did.
- Pictures are now decoded for the device pixels they cover (display size × screen scaling × any zoom transform around
  the editor, with 25% headroom), never above the source, and decoded again larger when drawn larger. Printing and PDF
  export decode at up to 300 DPI. Inline pictures resolve their bitmap when drawn, not when their paragraph is measured.
- Nothing the editor does on its own reads `Image` any more when a picture has bytes: "original size" and the other
  size presets read the size from the file header, and Save Image / Copy decode for the operation and drop the result.
  `Image` itself is unchanged — a host reading it still gets the full-size bitmap.
- No public API change.

### Fixed — the undo history kept deleted pictures outside its memory budget (2026-09-16)

From the WinUI port, which measured it.

- The 64 MB undo budget left pictures out entirely, on the grounds that snapshots share them with the live document.
  That holds only while a picture is in the document: once an edit removes it, the snapshots are its sole owners — and
  here they share the **decoded bitmap** as well as the encoded bytes (4 bytes a pixel: 46 MB for a 12 MP photo).
  Inserting and deleting photos grew the history without bound; the port measured 133 MB of bytes alone behind the
  64 MB budget.
- Encoded bytes and decoded bitmaps that the current document doesn't reference now count against the budget, each
  once however many steps share it; past the budget the oldest steps go (the three-step floor stays). Pictures still in
  the document cost nothing, so undo depth in picture-heavy documents is unchanged. A picture just removed is charged
  from the next checkpoint.
- No public API change.

### Added — line spacing survives HTML and RTF (2026-09-16)

From the WinUI port, which already carried it; both formatters used to drop line spacing on the way out and in.

- HTML: CSS `line-height`. A percentage or a unitless number is a multiple of the font size — exactly
  `LineSpacing`'s HWP ratio — so 160% goes out and comes back as 1.6; `LineHeight` goes out in px; `normal` reads as
  unset. A cell paragraph with line spacing is written as its own element so the value has somewhere to go.
- RTF: `\sl` with `\slmult1` for a ratio (Word's multiple of the natural line ≈ HWP ÷ 1.2, so `\sl` = ratio × 200)
  and `\sl-N\slmult0` for an exact height. An unset paragraph states the default 160% (`\sl320`) so Word and HWP
  show what the editor drew, with an ignorable `{\*\arsl}` that brings it back unset here.

### Changed — line spacing follows HWP: a percentage of the font size, 160% by default (2026-09-15)

- `Paragraph.LineSpacing` now means HWP's "글자에 따라" ratio: a line is the paragraph's largest font size × the
  value (1.6 = 160%). It used to multiply the font's natural line height (≈1.2 × the size, Word's "Multiple"), while
  the toolbar's % and the docs already called it HWP's % ÷ 100 — so choosing 160% gave ≈192%.
- A paragraph that sets neither `LineSpacing` nor `LineHeight` now gets the HWP default 160% (it had the font's
  natural height), and the toolbar shows 160% for it. Values under ~120% now tighten the lines instead of being
  ignored. Saved files are unchanged, but existing documents render with the new spacing.
- A paragraph holding an inline picture or table taller than its line box keeps natural stacking, so the line still
  grows to the object — Avalonia's line height is exact and would have drawn the object over the next line.
- ↓ from a paragraph's last line now lands on the next block however tall the line is; a fixed 30px step fell short
  of a picture below once lines got taller.
- A paragraph's default bottom margin is now 0 (was 10px), as in HWP: line spacing alone separates paragraphs, so a
  list at 100% no longer looks like ~175%. Images and tables keep 10px. Saved files state their margins, so they
  keep theirs; a JSON paragraph without the field, a new paragraph and a pasted one get 0.
- No public API change.

### Added — drag a table or a picture to move it, hold Ctrl to copy (2026-09-15)

From the WinUI port, where it shipped first; the gesture is the same in both.

- Press a table's left or top border (where the move cursor already showed) or a picture, and drag: a grey caret
  shows where it will land, and the release moves it there. With Ctrl down at the release it is copied instead,
  and a "+" beside the caret says so while dragging. Block pictures, pictures in cells, inline pictures, tables,
  tables in cells and inline tables. A click without a drag does what it did before; one undo step either way.
- Dropped at the start of a paragraph the object goes before it, at the end after it, and in the middle the
  paragraph is split around it. Dropped where it already is, nothing changes — no undo step, not modified.
- A table cannot be moved into one of its own cells (the no-drop cursor shows); copying it there is allowed.
- A read-only editor still only selects. Losing the pointer capture or replacing the document mid-drag cancels it.
- No public API change.

### Fixed — table drags: a crash between narrow columns, tables growing out of their cell, a drag that outlived the button (2026-09-15)

Backported from the WinUI port's table-resize audit; every item was measured here first (6 tests red).

- Dragging the edge between two columns that together are narrower than 40px **crashed** the editor
  (`ArgumentException` from `Math.Clamp` — its bounds inverted). Such widths are ordinary: HTML keeps any positive
  `<td width>`, and a table inserted into a cell floors its columns at 15. The pair now keeps its total width.
- An inline table in a cell's paragraph grew past the cell when its last column was dragged (420px in a 190px cell),
  drawn over the neighbouring cell. It is now capped like a nested table.
- A nested table that already overflows its cell (a file says so) snapped its last column down to the room left
  (150 → 40) the moment it was grabbed. The cap no longer goes below the width the drag started from.
- When the pointer capture was lost without a release (the window deactivating mid-drag, another element taking the
  pointer), a column, row or picture drag — or a drag-selection — carried on under a plain hover. Losing the capture
  now ends it.
  - New override: `RichEditor.OnPointerCaptureLost`.

### Fixed — a character no font has printed as a blank in the PDF (2026-09-15)

A character no installed font covers is drawn with the font's `.notdef` glyph — the box the screen shows. When
`SavePdf` cut the embedded fonts down (`hb_subset`), `.notdef` lost its outline by default, so the PDF printed a
**blank** where the screen showed a box. The subsetter now keeps it (`NOTDEF_OUTLINE`).

- Found through CI: `VectorPdfTests` were red on ubuntu since they were added — the runner has no CJK font, so
  the Hangul in them became `.notdef`. CI now installs `fonts-noto-cjk` so the Hangul tests exercise the real
  fallback on Linux, and a new test subsets Inter's program to `.notdef` alone and checks its outline survives —
  on the subsetter directly, because which character reaches `.notdef` depends on the OS (macOS draws even an
  unassigned code point with a fallback font).

### Fixed — a file's table spans, empty picture-pool entries, a chosen Continuous page (2026-09-14)

Measured in the WinUI port first; the loader and the page-setup capture here were the same code.

- A JSON/`.flow` table's spans were trusted as they came. In the port a negative span crashed the editor on load, and
  a slot marked covered that no merge covered (`0,0`, or a `0,1` pair) hid that cell's text from the editor and every
  export; overflowing or overlapping merges drew over their neighbours. Loading, and assigning `Document` (tables in
  cells and inline tables included), now makes the grid consistent — merges inside it, a merge that collides with
  another or with a cell shrunk to 1×1, a covered slot no merge covers made a plain cell. A consistent table is left
  exactly as it was. `TableBlock.EnsureSpanConsistency` does it (its doc already said "safe after deserialization";
  it fixed only the lists' shape).
- `"ColSpans":[null]` and a `null` picture-pool entry (JSON and `.flow`) stopped the load with a
  `NullReferenceException` — not even the documented `JsonException`. They now read as absent.
- A **Continuous** page chosen under a host that defaults to A4 was dropped on save and reopened as A4: a document
  without a page setup follows the host's defaults, and a default-looking setup was omitted. A setup the document
  carries is now written; it is left off only when both the document's and the host's are plain, so plain documents
  keep their bytes.
  - Serialization change: a document that explicitly carries a default `PageSetup` now writes it (it used to be
    omitted); `PageSetupTests` changed accordingly.

### Fixed — the events a host listens to: selection changes and "modified" (2026-09-14)

`SelectionChanged` and `IsModifiedChanged` had no tests. Measured in the WinUI port first, whose code here was the
same, then here:

- Selecting a **picture**, holding a **table by its border**, **F5 in an empty cell**, and F5 with the cell's text
  already selected changed the selection but raised no `SelectionChanged` — only the caret and selection endpoints
  were compared, and none of these moves them. The selected object, the block caret and the cell block now count.
  A host that enables Copy/Delete from this event kept them greyed after a picture was clicked.
- `IsModifiedChanged` was raised **inside** the edit, before it changed the document: typing X after "ab", the
  handler read "ab". It now comes after the command, like `TextChanged`. `MarkSaved` still reports at once.
- **Every open** of a document raised `IsModifiedChanged` twice ("modified", then not). It no longer does (opening
  over a modified document raises it once).
- Unchanged: assigning `Document` directly is an edit (`IsModified` is true); `Load*` and `Clear` start clean.

### Changed — the table menu, item for item the WinUI port's (2026-09-14)

The right-click menu fits what was clicked — text, table or image (user decision) — and the table menu is now the
same in both editors.

- **Cell Background…** joins the table menu and the cells' "Table" submenu: the toolbar's palette as a swatch
  grid, plus None. It goes on the cell block (a one-cell block included), else on the clicked cell. The model and
  every format already carried a cell background; there was no way to set it here.
- Delete Table sits after a separator; Cell Vertical Alignment is greyed, not dropped, when no cell was clicked —
  an item that does not apply is greyed, so the same items stand in the same places.
- **Remove List** is gone again: a list is turned off by its own toggle.
- A table held whole by its border names no cell, so the cell items (Select Cell, rows, columns, merge, cell
  alignment and background) are greyed — they used to act on the cell nearest the border, one nobody chose.
- Editing inside a cell, **Select Cell (F5)** is right in the text menu, just above the "Table" submenu (which now
  starts with the rows).
- **Fixed**: an EMPTY cell's one-cell block (F5) read as "nothing selected" — a right-click dropped it (it moved the
  caret) and Ctrl+C copied nothing. It now counts as a selection and copies as a 1×1 table.
- The demo shows the full formatting menu while editing, as the WinUI demo does.

### Fixed — right-clicking a table with a selection moved the caret away from it (2026-09-14)

With text selected, a right-click in a table cell moved the caret to the clicked cell while the selection stayed
where it was (measured): the caret was drawn in another cell and Shift+arrow extended from there. The caret now
stays with the selection, as a right-click in plain text already did (and the WinUI port does). The menu's
"Table" submenu acts on the caret's table accordingly — built for the table under the pointer, it would have
addressed that table by the caret table's row/column.

### Fixed — found in the live check (2026-09-14)

- **Copying a cell block copies the block**: F5's one cell pasted back as the cell's *text*, and a block of
  several cells copied the *whole table* around it. Copy now takes the rectangle the block paints, as a table of
  its own (merges inside it kept) — a one-cell block pastes back as a cell, as in the WinUI port. The plain text
  on the clipboard is the block's cells, tab-separated.
- **The link dialog opens ready to type**: focus in the box with the caret after `https://` (it opened unfocused),
  and closing it returns to the caret.
- **Insert Link on a blank spot inserts the address as the link** (as Word does) — with no selection and no word
  at the caret, OK showed nothing: the link waited for the next typed text. One undo step takes it back.

### Changed — context-menu items converged with the WinUI port (2026-09-13)

- **Bold / Italic / Underline / Strikethrough, Clear Formatting and Insert Link are enabled without a
  selection** — they act on the caret's word, or on the text typed next, exactly as their shortcuts do.
- **Fixed**: Insert Link without a selection did nothing and left an empty undo step behind (the reason it had
  been greyed out). It now links the caret's word, as one undo step.
- **Open Link is disabled for a link it will not open** — only http/https links are launched; it used to do
  nothing for the rest (mailto:, file:, …).
- The List menu gains **Remove List**, and **Ctrl+Shift+7** toggles a numbered list (shown in the menu).

### Changed — one cell block model, shared with the WinUI port (2026-09-13)

The two repos selected table cells differently; they now follow one rule (user decision).

- **F5** (HWP's key) selects the caret's cell as a **one-cell block** — as the menu's "Select Cell" does, now
  with F5 shown. Delete clears it, formatting and the background take all of it, Copy takes it as a 1×1 table.
  It works in a viewer too (Ctrl+C then copies the cell).
- **Shift+arrow on a cell block grows or shrinks it by whole cells**: the corner it started from stays, the other
  steps one cell — past a merged cell's span — and stops at the table's edge.
- **Fixed**: Shift+arrow across a cell boundary filled both cells as a block while Delete and formatting acted on
  the characters between the two ends — the text before the start in the first cell survived a Delete. The block
  the renderer fills and the one the commands act on now come from one place, the selection's two ends.
- **Changed**: after dragging across cells, a click in the table places a caret — it used to select the clicked
  cell (and a double-click was needed to edit). A plain arrow or a click ends any cell block.

### Fixed — a viewer can copy a table (2026-09-13)

In a read-only editor, right-clicking a table offered Copy greyed out — it acts on the text selection, which
is empty after a right-click — and nothing else took a table out of a viewer. Now:

- Right-clicking a table with nothing selected **selects the whole table** (the cell fill of a staged
  Ctrl+A), so Copy is enabled and takes it, and the fill shows what will be copied. The left/top border band
  counts as the table.
- Clicking a table's left/top border in a viewer selects the whole table too (the editor's block caret has
  nothing to do there); Ctrl+C then copies it. The move cursor already showed on that border.
- Copying a whole-table selection copies **that table**. The block capture took the outermost top-level block,
  so a nested table came out as the table around it and a one-cell table as bare text — in the editable
  editor too (staged Ctrl+A, then Ctrl+C).
- In the editor, the table held by the **block caret** (its border clicked) is copied by Copy and Ctrl+C — with
  no text selected there was nothing to copy. A right-click on the border now does what a click there does
  (block caret, the table's own menu) with Copy enabled; it opened the text menu, or the table menu with Copy
  greyed out.
- **Cut and Delete** take a table held whole — by the block caret, or selected whole (a border click, a staged
  Ctrl+A) — and remove it: Ctrl+X, Delete/Backspace, and the menu's Cut and Delete. Cut copied the table and
  then cleared its cells and Delete emptied them the same way, leaving an empty grid behind; with the block
  caret, Cut removed nothing. A block of SOME cells still has its cells emptied (Excel/HWP).
- A **nested table's** left/top border — an inline table's, or a table's inside a cell — now shows the move
  cursor, and a click there selects the whole table (in the editor and in a viewer, since the block caret is
  top-level only), which Ctrl+C copies. A right-click there selects it too and offers Copy: a viewer's short
  menu, the editor's table menu. It showed
  the I-beam and the surrounding text's menu. Where a nested table's border overlaps its outer table's (a
  cell's padding apart), the inner table wins — for the click, the right-click and a viewer alike.
- An **inline table copies as an inline table**: the clipboard holds it as inline content, so paste puts it at
  the caret — inside a line of text — where it came back a block table splitting the paragraph it was pasted
  into. Its HTML carries the inline marker, so a paste of that into this editor stays inline too (Word/HWP
  take a table). Top-level tables and tables in cells still copy as blocks.
- A **table pasted into a table cell nests in that cell** — the in-app clipboard (a copied or cut table), HTML
  and RTF alike — the same as inserting a table there. It landed after the whole outer table: the paste kept a
  fallback from before nested tables rendered.

Ported from the WinUI peer. No public surface change.

### Changed — SavePdf writes a vector PDF: text stays text (2026-09-12)

`SavePdf` wrote one RGB image per page — a PDF with no text in it (not selectable, not searchable, soft
when zoomed, and large). Pages are now drawn by the editor's own renderer into Skia's PDF backend through
Avalonia's Skia bridge (`DrawingContextHelper.RenderAsync`), so text is written as text with embedded fonts
and a ToUnicode map.

- **Fonts are subset.** Skia embeds each TrueType font whole (the SkiaSharp native build carries no
  subsetter): one page with a line of Korean was 7.7 MB, 7.45 MB of it Malgun Gothic. The fonts are now cut
  to the glyphs the document uses with HarfBuzz's `hb_subset` — the native library Avalonia.Skia already
  ships — keeping glyph ids, so the page content needs no remapping. The same page: **17.9 KB**.
- **Page scale.** A PDF page is in points (1/72 in), the editor draws in DIPs (1/96 in); the page is drawn
  at 72/96 by the page visual itself — the Skia bridge's dpi argument does not scale the drawing, and left
  to it the first cut ran every line a third past the right edge (caught in a saved PDF, now pinned by a test
  against the rasterized page).
- **Fallback.** Where the vector path is unavailable (no Skia rendering backend, e.g. headless drawing), each
  page is one FlateDecode RGB image at `dpi`, as before. Anything the subsetter does not recognise is left as
  Skia wrote it — a larger file, never a broken one.
- The library now references `Avalonia.Skia` (floor 12.1.0). A desktop Avalonia app renders with Skia
  already, so this adds no binaries to one. No public surface change (`dpi` now applies to the fallback only).

### Changed — the caret format report says what the next keystroke writes, and what is on screen (2026-09-12)

The toolbar's caret format (`GetCaretFormat`) disagreed with the typed text and with the screen. Found by
measuring after the WinUI peer fixed the same root.

- **Typing beside an image** — insertion and report had separate rules and disagreed at 6 caret positions: the
  report fell back to the paragraph's first run, typing wrote a plain new run or joined the run after the image.
  One rule now: the nearest text before the caret, skipping images; with none before, the nearest after.
  ⚠️ Behaviour change — typing after an image inside bold text stays bold (Word).
- **Heading bold** — a heading is drawn bold but was reported "not bold", and Ctrl+B flipped a hidden flag with
  no visible change. Now reported as drawn; a toggle that cannot change what is shown (a heading's bold, a plain
  link's underline) does nothing and records no undo step. Heading plus body text: the body changes.
- **Link edges** — ⚠️ typing at a link's end or start no longer extends the link (Word). Inside it still does.
- **ClearFormatting in a heading** wrote the host's `DefaultFontSize` as an explicit size (H1 20 → 14 with a host
  default of 14). The caret beside an image is sized for the text typed there.

No public surface change. `CaretFormatReportTests` (21) + one caret-height test. Suite 921 → 943.

### Fixed — the caret in a heading was sized for 10 pt text (2026-09-12)

A heading's unstyled runs are stored at the 10 pt body default and drawn at the heading size, but the caret
was sized from the stored size — every heading got the same short caret. Measured: 19.0 in an H1 whose text
gets 29.1 at the same size in body text, 19.0 in an H2 (23.3). Body text never showed it because the caret is
clamped to its line box. The caret now uses the renderer's rule (`DrawnRunSize`); explicitly sized runs were
already right and are pinned. Found by measuring after the WinUI peer fixed the mirror-image defect.
`CaretHeadingSizeTests` (6), two falsifications. Suite 915 → 921.

### Fixed / Changed — backported from the WinUI peer's four verification rounds (2026-09-12)

Each item was first checked against this code and found identical — a shared defect, or a shared design the
peer changed by user decision. `PortBackportBundleTests` (26) pins them; 18 falsification runs each failed
only the intended test. Suite 889 → 915.

- **Security-adjacent — rich content pasted into an editor with `AllowImages` / `AllowTables` off kept its
  pictures and tables.** The paste paths checked only `AllowRichPaste` (the in-app inline path alone dropped
  inline images). Now every rich paste (in-app, RTF, HTML) and `InsertHtml` is adapted first: pictures are
  dropped, tables are **unwrapped into their cells' text** in reading order; content the flags remove
  entirely inserts nothing (no empty undo step). Opening a document (`Load*`) is not an insert and is not
  adapted. ⚠️ Behaviour change.
- ⚠️ **`LoadJson` / `LoadJsonAsync` / `LoadPackageAsync` reject input that is not a document of this
  library** instead of replacing the open document with an empty one (which marked it saved, so the next save
  wrote the blank over the original): a JSON object with no `Blocks` (another application's settings file)
  is a `JsonException`, a zip with no `document.json` (a .docx) an `InvalidDataException`. A literal `null`
  still reads as an empty document; the public `DocumentSerializer.Deserialize` stays lenient.
  `DocumentPackage.Load` rejects a zip with no `document.json` too — the test that pinned the old carve-out
  ("not damaged, reads as empty") is reversed.
- ⚠️ **A document with no page setup — and a new one (`Clear`) — starts from the host's page setup**, not
  the previous document's. Opening an A5-landscape file and then a plain one turned the plain one A5
  landscape with the first file's header, and saving wrote them in. Host values are recorded per property;
  values applied from a document and the toolbar's paper/orientation pickers (an edit of the open
  document) are not host values.
- **The caret format reports the size the text is drawn at.** It reported the raw run size — "10" for unset
  text drawn at the host's `DefaultFontSize`, and for a heading's unstyled runs drawn at the heading size —
  and `IncreaseFontSize`, which steps from it, **shrank** both to 10.5. One rule (`DrawnRunSize`) now feeds
  both the layout and the caret format. (Applying a heading resets run sizes to the body default here, so
  this case was common.)
- **An armed format painter is disarmed on a document swap** — it painted the new document's next selection
  with the old one's format.
- **Auto-link: the Tab key links the URL before it** (the contract names space, tab and Enter; Tab inserts
  four spaces and never linked), and **a balanced closing bracket stays in the URL** — Wikipedia's
  `…/Foo_(bar)` was linked as `…/Foo_(bar`.

### Fixed — three user-reported formatting/table defects

- **Bold/italic/underline/strikethrough toggles decide from the whole selection** (Word rule): off only
  when every selected run already has the format, otherwise on for all. They flipped run by run, so
  Ctrl+B over "normal **bold** normal" gave "**normal** bold **normal**".
- ⚠️ **Behaviour change — applying a heading (1–6) resets its runs' font size to the body default**, like
  applying a Word style. The heading size is applied at layout only to body-default runs, so a size baked
  into the runs (an imported `<h1>`, the demo's headings, 11 pt body text) pinned the text: Heading 1 →
  Heading 2 did not change the size. Reverting to body text (0) still touches no run; weights are kept.
- **"Insert row below" / "Insert column right" on a merged cell insert past the whole merged area.** They
  inserted at anchor+1 — inside a vertical merge, which grew over the new row, so only the neighbouring
  columns seemed to get a row.

### Fixed — the caret jumped to the next line when a line wrapped mid-word (affinity, from the peer)

At a soft wrap, "end of line k" and "start of line k+1" are the SAME offset, and a text layout always
answers with the leading one. Where a line wraps at a SPACE that stayed invisible: End trims the space,
so the caret sits before it and renders on the earlier line. Where a line wraps **mid-word** there is
nothing to trim — and the caret went to the next line's left margin.

Measured, on a paragraph of 400 unbroken characters: pressing End moved the caret from **y=116.3, x=10**
to **y=130.8, x=10** — a line down and back to the left margin, when the user asked for the end of the
line they were on. After the fix it lands at **y=116.3, x=570**, the right edge of that same line.

- `TextPointer.AtLineEnd` carries the affinity. It is **display-only**: `Equals` and `CompareTo` ignore
  it, so selection, ordering and every comparison behave exactly as before, and a pointer built anywhere
  else defaults to false. (Same property, same name and same semantics as the WinUI peer's.)
- The caret rectangle is taken from the TRAILING edge of the previous glyph when the affinity is set —
  the equivalent of the trailing-side caret DirectWrite gives the peer.
- End sets it, and only when the line really wraps on that offset (a trimmed space needs no affinity).
- ⚠️ **Vertical movement needed a fix of its own, and the test found it.** Hit-testing at the right edge
  of a wrapped line answers with the NEXT line's first offset — the same ambiguity, arriving from the
  hit-test side. Moving up from the end of a mid-word wrap therefore landed one character INTO the line
  it started on and drew the caret exactly where it already was (measured: idx 337, y 116.3 → 116.3).
  The move now clamps into the line it actually moved to and marks the affinity there.
- `CaretLineAffinityTests` (6). Falsification: ignoring the affinity in the caret rectangle, not setting
  it on End, or dropping the clamp in vertical movement each turns the test covering it red.

**The click path is included too.** Clicking past the right edge of a wrapped line used to answer with
the next line's first offset — measured, a click there landed at offset 379 where the line ends at 378,
one character INTO the line below. `HitTestIndex` now clamps into the line that was actually clicked and
marks the affinity there, so the caret is drawn at that line's end (x=570, not x=23 on the row below).

> **The affinity is set by the CLAMP, not by every trailing-half click** — which is where the peer sets
> it. Measured: zeroing a trailing-click flag changed no test, because the only click that reaches a wrap
> boundary is one the clamp handles. A flag nothing can observe is a liability rather than a feature; it
> is exactly what makes a caret placed after a hard break need a guard at all. Falsification confirms the
> narrower rule: removing the affinity from the clamp turns the click test red.

> ⚠️ **A hard break needs no clamping and gets none.** Measured: clicking right of `abc` in
> `abc<br/>def` already lands at offset 3, before the break, because the layout's own hit-test does not
> push past a newline. The guard in the caret rectangle stays as a defence for `AtLineEnd` being a
> PUBLIC property — a host can set it anywhere, including right after a break.

### Added — cell vertical alignment (backported from the WinUI peer)

`TableCell.VerticalAlignment` (Top/Center/Bottom): content sat at the top of every cell and nothing
could move it. Right-click a cell ▸ **Cell Vertical Alignment**, and it round-trips through JSON/`.flow`
(`VAlign`), HTML (`valign`) and RTF (`\clvertalc`/`\clvertalb`) — the same wire spellings the peer uses.

The property is the small part. **Eight walks place cell content** — the render walk, the two hit-test
walks and the link lookups, at top level and inside nested and inline tables — and each used a hardcoded
`rect.Y + 5`. They now share one `CellContentOffsetY`, because a render walk that offsets content while
a hit-test walk does not still "works" on both sides, on different geometry: the text is drawn in one
place and clicked in another.

- Foreign HTML is read from both spellings (`valign="middle"` and `style="vertical-align:…"`); anything
  unrecognised, including `baseline`, is the default.
- Top is never written, so documents saved before this are byte-identical.
- The table layout cache is untouched: it holds cell RECTANGLES, and the offset is derived from the rect
  at draw and hit-test time, so a cached layout stays valid.
- `CellVerticalAlignmentTests` (22 cases). Falsification: dropping the offset from ONE hit-test site, or
  the alignment from the RTF or JSON writer, turns exactly the tests covering it red.

> ⚠️ **Paragraph identity could not test this, and the first version of the geometry test proved it.**
> A click anywhere in a one-paragraph cell resolves to that paragraph by fallback, so top-aligned and
> bottom-aligned cells reported the identical clickable band (26..234) and the test could not have
> failed. The fixture now puts TWO paragraphs in the cell and measures where the boundary between them
> moves to. Same family as the caret round's `AdjacentTopLevelParagraph` trap: the fallback answers
> correctly for the wrong reason.

### Added — pictures can carry an accessibility description (backported from the WinUI peer)

`ImageBlock.AltText` / `InlineImage.AltText`: the description a screen reader would announce, and what
HTML calls `alt`. This editor had no way to hold one — a document arriving with `<img alt="…">` **lost
it on import**, and nothing it wrote had one — while the WinUI peer has had it since 1.0. It is the half
of image accessibility a document format can actually keep, so it now survives everything that is meant
to be lossless.

- **JSON / `.flow`**: written as `Alt`, the **same wire name the peer uses** — the two write the same
  `.flow` package, so a document with descriptions moves between them unchanged. Omitted when null, so
  existing files are byte-identical.
- **HTML**: written as a standard `alt` attribute (so it also survives a paste into anything else that
  understands one) and read back on import, entity-decoded. An empty `alt=""` is HTML for *decorative*,
  and that comes in as no description rather than as an empty one.
- **RTF**: unchanged — the format has no place for it, same as in the peer.
- **Editing**: an "Alt Text..." item on both image context menus (block and inline), localized in en/ko,
  read-only editors excluded. One undo checkpoint per edit.
- `ImageAltTextTests` (10). Falsification: dropping the description from the clone, the JSON write, the
  HTML write, or the HTML read turns 7 of them red.

> **Two things the tests had to learn the hard way.** Reading an `<img>` **decodes** it, so an import
> test must be an `[AvaloniaFact]` — as a plain `[Fact]` the decode throws, `LoadImage` swallows it, and
> the picture never arrives at all (the assertion then looks like an alt-text failure). And the HTML
> importer turns anything under 64px into an inline icon, so a "block image" fixture has to be bigger
> than that or it comes back inline for reasons that have nothing to do with this feature.

## [1.2.1] - 2026-09-08

### Fixed — the package page showed HTML tags where the pictures should be

nuget.org does not render raw HTML in a README, so `<p align="center"><img …></p>` was printed as literal
text: three pictures, including the new animation, were broken on the package page while looking right on
GitHub. They are plain `![alt](url)` images now — no centring, no width, but visible on both. The README
travels inside the `.nupkg`, so this could only be fixed by a release.

It had been that way since 1.1.0. Nobody had opened the package page after publishing; **doing so is now
part of the release routine** (`Project_Roadmap.md`, 작업 규칙).

No code changed: the library in 1.2.1 is byte-for-byte the library in 1.2.0.

## [1.2.0] - 2026-09-08

An external tool audited the whole of `src/` and reported 25 defects. Each was checked against the code
before anything was touched: **17 held, 8 did not** — one quoted a "before" block that is not in the file,
two missed that `ResetCaretBlink` already routes through `InvalidateMeasure`, and one would have broken a
re-entrancy guard if applied. The report is not kept in the repo; what it claimed and how each claim was
judged is in `Project_Roadmap.md` (round 10). No API was added, removed or changed.

> ⚠️ **The bytes this writes have changed** in HTML: a soft line break now goes out as `<br/>` instead of
> being dropped, and an `<img>` with only one of width/height declared now imports at the aspect ratio
> rather than the other axis's natural size. Documents written by 1.1.0 still open correctly.

> ⚠️ **Avalonia 12.1.0 is now the floor** (was 12.0.1). An app pinned to 12.0.x has to move up. This is not
> housekeeping: on 12.0.x, two consecutive Shift+Enters freeze the editor and exhaust memory — see
> *Changed — the Avalonia floor is 12.1* below.

> ⚠️ **What counts as a damaged `.rtf` has changed.** An oversized control-word parameter is tolerated now
> rather than aborting the parse, so `RtfDocumentFormatter.TryParse` returns `true` for a file it used to
> reject and `LoadRtf` will replace the open document with it. Truncation — the damage files actually
> suffer — is still detected and still refused.

### Fixed — after a merge, a row/column edit parked the caret in a cell nothing can show

Inserting or deleting a row or column puts the caret on a fixed slot — column 0 of the new row, row 0 of
the new column — and did so without asking whether a merge covers it. A covered cell is absent from
`LogicalCells()`, so it is not rendered, not clickable, not walked by any formatter and not reachable by
navigation: the caret sat in a paragraph the document cannot show, and everything typed went there,
invisible, until the next click moved the caret out. Inserting *inside* a merged span is the ordinary way
to reach it — the span grows and the slot the operation aims at stays covered.

`FocusCell` has always redirected a covered cell to its merge anchor; its comment says so. These four
paths assign `_caretPosition` directly and so never reached it. They share the redirect now.

> **How it was found, which is the part worth keeping.** The invariant fuzz checks the merge grid from
> both directions — twenty-five lines written for round 8's orphan-cell defect, describing anchors and
> covered slots in detail. Its generator never merged anything. So that quarter of the assertions had
> never once run against a generated document, and this defect sat behind them. Adding a merge axis
> (mirroring the context menu, `IsCleanRect` gate included, so anything it finds a user can reach) failed
> **8 of the existing 20 seeds immediately**. 5000 seeds were then run by hand and are green, which is
> what says the axis holds no second defect.
>
> Round 8 recorded this exact lesson — *a shape the generator does not produce is silently 0% covered* —
> and the project walked into it again on the very axis that lesson was written about. The fuzz is now
> the only suite that produces merges in combination with other edits; every other merge test is a single
> clean operation from a clean document.

### Added — round-trip tests that save and load more than once

Every round-trip test in the suite saved and loaded exactly once, which cannot see a defect that only
appears as accumulation. This project has shipped two of that shape — an empty paragraph that multiplied
under a block image on every trip (round 8), and RTF carrying no paper size, found by re-reading a
generated file four times and watching `PageSize` change (round 9). Both were caught by a person opening
a file by hand; nothing guarded them.

`FormatFixpointTests` runs thirteen documents through each of the four formats four times over. The
contract is narrower than "nothing is lost", because RTF and HTML are asymmetric by design: **pass 1 may
lose whatever the format cannot represent; pass 2 has nothing left to lose.** Pass 1 is the baseline and
every later pass must equal it exactly, compared through `DocumentSerializer.Serialize` so the comparison
covers everything the model persists rather than a hand-written field list. Cycling *across* formats is
deliberately not tested — four sets of designed losses compound, and a difference at the end could not be
attributed to a defect rather than to the asymmetry each format documents.

All fifty-two cases pass. Four of them did not when the suite was written and were left failing-by-skip
for one round, because the mechanism behind them was not established; it is now, and the two defects
behind it are below. `ARE_FIXPOINT_DOC` runs one case alone, which is how a crashing one can be looked at
without losing the whole run's report.

### Fixed — an IME composition was drawn at the body size no matter what it was typed into

The preedit text — the syllable an IME shows while it is still being composed — was laid out with a
hardcoded body typeface at the body size. Compose inside a heading and the syllable appeared small and
unstyled, then jumped to its real size the moment the composition committed; the same for any run with its
own size, font or colour. It is shaped like the run it is about to join now (the one `TryInsertTextCore`
extends on commit), keeping the composition underline, with a heading-aware fallback for a paragraph that
has no run to read yet.

> Found by eye in the demo while checking the Avalonia upgrade below — not by the upgrade, and not by the
> 842 tests, which had never asserted anything about how the composition is *shaped*, only about the space
> it takes. The first version of this test compared a heading's total height against a body paragraph's,
> which is larger before anything is composed at all: it passed with the defect in place. What it measures
> now is the height the paragraph GAINS when the preedit appears — 29 px either way with the old code.

### Changed — the Avalonia floor is 12.1, because a blank soft line froze the editor on 12.0.x

Type Shift+Enter twice and the paragraph holds `"a\n\nb"` — a line with nothing on it. Laying that out on
Avalonia 12.0.x never returns: the wrapper loops in `PerformTextWrapping` creating empty lines, and memory
climbs by hundreds of megabytes a second until the process dies. It is not this library's code — reduced,
it is `new TextLayout("a\n\nb", …, textWrapping: Wrap)` and nothing else. `NoWrap` is fine. 12.0.2 and
12.0.5 are not; 12.1 is.

There was no way around it from here. Turning wrapping off is not an editor, and laying out one line at a
time would break the rule that a single `TextLayout` is the source of rendering, caret geometry,
hit-testing and selection alike — the thing that keeps them from disagreeing by a character. So the
reference moved instead.

The floor is **12.1.0**, not the 12.1.2 this is built and tested against: a `PackageReference` becomes a
`>=` dependency, so referencing the newest patch would have pushed everyone already on 12.1.0 or 12.1.1 up
for no reason — and at the time of writing 12.1.2 was six days old. 12.1.0 is the earliest release measured
free of the hang.

Two consequences inside the repo, both done: the deprecated `Bitmap.Save(stream)` overload is replaced by
`Save(stream, PngBitmapEncoderOptions.Default)` at all nine call sites, and the two column-drag tests now
drive the pointer through a shown window (`InteractionHost`) instead of raising events at the control with
a hand-made `Pointer`. That synthetic path stopped resizing anything under 12.1 while the real one kept
working — it had been testing itself, not the control.

### Fixed — a table cell grew one blank line every time an RTF file was opened and saved

The writer closes a cell's own paragraph with `\par` before descending into a table nested in that cell.
The reader turned that `\par` into a soft line break in the cell's text — but the `\itap` that follows
closes the paragraph anyway, so the break was pure surplus. It survived into the model, the next save
wrote it out as `\line` *and* still emitted the structural `\par`, and the cell gained another blank line.
Every trip, without limit. A soft break the author actually typed arrives as `\line` and is untouched.

### Fixed — importing the same file twice produced two different run lists

An importer builds one `Run` per source node, so a line arrived split at every `&nbsp;`, every unstyled
`<a>`, every table the parse had to flatten; exporting welds those neighbours back into one text node.
Nothing was lost either way — the text and every offset were identical — but the run list a document had
depended on how many times it had been through an importer. Both the HTML and the RTF reader now finish
with `TextRange.CoalesceAll`, the whole-document form of the coalescing the editor already does after an
edit.

> Chasing this is what found the engine bug below: a run holding **nothing but** a line break — the shape
> RTF's cell flattening produced — was what actually killed the test host.

### Fixed — undo history is bounded by memory now, and the peer's way of measuring it was wrong

The history was bounded by a step count (50) and nothing else, and every step is a full deep clone of
the document. Measured: a 20000-paragraph document retains **12.1 MB per checkpoint**, so fifty steps
is **592 MB** of history sitting behind an editor showing one document. There is a byte budget now
(64 MB, never fewer than 3 steps), matching the WinUI peer.

**Backporting it is what found the peer's mistake.** Its budget charged 2 bytes per character of text —
and text costs a checkpoint *nothing*, because `Clone` shares the strings. A snapshot only adds the
elements that point at them. The measurement is unambiguous:

| document | elements | old model | **actually retained / checkpoint** | per element |
|---|---|---|---|---|
| 3000 paragraphs x 60 chars | 6000 | 0.60 MB | 1814 KB | 310 B |
| 3000 paragraphs x **2 chars** | 6000 | 0.26 MB | **1814 KB (identical)** | 310 B |
| 3000 paragraphs, 5 runs each | 18000 | 2.43 MB | 4814 KB | 274 B |
| 300 paragraphs x 4000 chars | 600 | 2.31 MB | **182 KB** | 311 B |
| 20000 paragraphs x 60 chars | 40000 | 3.97 MB | 12131 KB | 311 B |

The same document at 2 and at 60 characters per paragraph retains **byte for byte the same**, while the
old model put them 2.3x apart. So the budget was trimming history that cost nothing (text-heavy
documents, overcharged ~13x) and keeping history that cost a lot (ordinary ones, undercharged ~3x).

- The estimate counts **elements** (blocks + inlines at any depth, cells included) at a measured
  **310 bytes each**. It now lands within a few percent of real retention; the inline-heavy case is 13%
  conservative, which is the safe direction. The peer measures ~155 on its own model — same law,
  different platform.
- `UndoManager(long maxBytes)` is a test seam: filling the real budget needs a ~200,000-element
  document, so without it the trimming policy could not be tested at all.
- `UndoBudgetTests` (7) guards both bounds and both halves of the estimate; `UndoBudgetProbeTests` is
  the measurement itself. Falsification: deleting the floor, the inline-table descent, or charging per
  character each turns exactly the tests that cover it red.
- ⚠️ **Behaviour**: on large documents the history is now shorter than 50 steps — that is the point. On
  documents with long text it is *longer* than it would have been. No API change.

> ⚠️ **The floor needs SIX pushes to be tested, not four.** `Trim` returns early while the stack is at
> or below `MinSteps`, so a four-push run lands on three steps whether or not the budget loop honours
> the floor — the peer's first version of this test passed with the floor deleted. Six pushes make the
> loop the only thing that can keep the third step.

### Refactor — one list for a paragraph's format fields (backported from the WinUI peer)

`Paragraph.Clone` kept a **second hand-written copy** of `CopyFormatFrom`'s thirteen fields — the two
lists were identical, character for character, and `CopyFormatFrom`'s own note said it "mirrors the field
list in `Clone`", which is a rule only a person can keep. `Clone` calls it now. Behaviour and public API
are unchanged.

The weight is in the **failure shape**, not the duplication: a paragraph property added without updating
`Clone`'s copy works perfectly while the user edits and then **disappears at the first Ctrl+Z**, because
an undo state is a clone. This project has already paid for the same shape once — the note on
`CopyFormatFrom` exists because the split paths each copied a hand-picked subset and dropped line
spacing, the quote bar and the marker style.

`ParagraphCloneFidelityTests` (3) guards both halves of the list **by reflection over the model's own
properties**, not against a list a test maintains — a guard written as its own list is forgotten in
exactly the edit that forgets the real one, and it fails loudly if the model gains a property type it
does not know how to vary.

> **Measured, not assumed: this list had no coverage here at all.** Removing one field (`Background`)
> from the shared list left **all 764 existing tests green**. The fuzz calls `Undo`/`Redo` but only
> checks structural invariants, and the round-trip suites go through the formatters, which never touch
> `Clone`. The peer found the same hole on its side and reported the same measurement (there the guard is
> a fuzz axis that undoes a random edit sequence step by step and compares each restored document).

### Fixed — two defects backported from the WinUI peer's audit round

Both were **confirmed by running them here**, not by reading the source — which matters, because a third
candidate did not survive that check (see below).

- **A lone `-` in a control word was eaten.** A parameter is an optional `-` followed by *digits*; the
  reader consumed the sign on its own, so `{\rtf1\ansi\fs-x hello}` came out as `"x hello"`. The document
  is brace-balanced and complete, and Word reads it as `\fs` followed by the literal text `"-x hello"`.
- **A malformed CSS colour could kill the whole paste.** `rgb(100%, 0%, 0%)` failed the `\d+` match and
  the colour was silently dropped, and — worse — `\d+` puts no ceiling on the digit run while the channels
  were `int.Parse`d, so `rgb(99999999999, 0, 0)` threw `OverflowException` out of `ParseCssColor`, out of
  the walk, and out of `ParseHtml` itself. Percentages are accepted now and channels clamp instead of
  throwing. A bad colour costs that colour, not the paste.

> **The candidate that did not hold: surrogate pairs.** It was reported here as missing on the strength of
> a grep for `IsSurrogatePair`, which finds nothing in this project. Backspace, Delete, ← and → have all
> handled surrogate pairs all along, through `PrevCharBoundary`/`NextCharBoundary`, which spell it
> `IsHighSurrogate`/`IsLowSurrogate`. Nothing to port. One token in one grep is not a source comparison.

### Changed — two allocation hot spots, with no change to what is written or read

The audit's performance findings were checked the same way as its defects; these two were the ones worth
acting on. Neither changes a byte or a routing decision, which is what their tests assert.

- **Writing a picture to RTF allocated one string per byte.** `b.ToString("x2")` in the hex loop put five
  million short-lived strings through Gen0 for a 5 MB image, in an export that is otherwise
  allocation-light. It converts a chunk at a time into a stack buffer now — no per-byte string, and no
  single 10 MB char array either, which is what converting the whole picture in one call would cost. The
  hex is still lowercase, so the bytes are identical.
- **Import decoded the whole file twice to find out what it was.** It built a Latin1 string *and* a UTF-8
  string — each from its own `ToArray()` copy — before looking at either, so opening a 20 MB document
  materialised two 20 MB strings and discarded one. The format is decided from the buffer now (the RTF
  signature and the whitespace that may precede it are single bytes under Latin1), and only the chosen
  encoding runs. Where the old code decoded twice and copied twice, it decodes once and copies never.

> The byte-level RTF sniff has to answer exactly what `LooksLikeRtf(string)` answered — misclassifying is
> silent and total, since an RTF file would be handed to the JSON loader. The two are compared directly in
> the tests rather than the byte one being trusted on its own, including the two non-obvious members of the
> set `TrimStart()` removes: NEL (U+0085) and NBSP (U+00A0). A BOM is deliberately *not* skipped, matching
> the string version and keeping a BOM'd file on the UTF-8 branch where the BOM belongs.

### Fixed — a soft line break was lost on every HTML export

A soft break (Shift+Enter) lives as `\n` inside a `Run`. HTML collapses a bare newline to a single space,
so every one of them disappeared on export — while the reader has always turned `<br>` back into `\n`. The
round trip was lopsided in the direction that loses lines: save, reopen, and the document is missing every
break the user typed with Shift.

This is a regression rather than a gap. `PreserveDroppableSpaces` exists to rescue the space that sits in
front of a soft break, and its comment is written around a `t.Replace("\n", "<br/>")` — the call the
comment describes was not in the file. The replacement runs after that function, so the space is still
found while the newline is a character rather than a tag.

> No test covered it: nothing in the suite asserted a soft break survives an export. Three do now, one of
> them the space-before-a-break case the surrounding code was already built for.

### Fixed — `<img width="200">` stretched the picture

Only one of `width`/`height` declared is the ordinary shape of foreign HTML, and it means "scale to this".
The undeclared axis was filled in from the bitmap's natural size instead, so a 200-wide thumbnail of a
1000-tall photo arrived as 200x1000. The missing axis now follows the aspect ratio; both declared still
wins outright, since an explicit non-uniform size is the author's choice.

### Fixed — merging cells destroyed a cell holding only a picture or a table

The merge asked whether a covered cell had **text**. A cell whose paragraph holds only an `InlineImage` or
an `InlineTable` has no non-empty `Run`, so its inlines were left behind in the covered cell — which
`LogicalCells()` skips. Invisible to render, navigation and extraction, and destroyed outright by the next
unmerge. (An earlier round fixed the neighbouring case, a covered cell's *extra blocks*; this is the
leading paragraph itself.)

### Fixed — RTF silently dropped a picture built from a `Bitmap`

`ImageBlock.Image` and `InlineImage.Image` are public setters, and assigning one **clears `RawBytes`** —
that is the documented contract. The RTF writer gated every picture on `RawBytes != null`, so an image set
that way vanished from the export with no error and no placeholder. All three sites (block, inline, and
inside a table cell) now PNG-encode the bitmap, the same fallback HTML and JSON export already had. An
image with neither bytes nor a bitmap is still dropped — the fallback does not invent one.

### Fixed — one oversized number aborted an entire RTF parse

A control-word parameter wider than `int` — `\cellx99999999999999999`, which truncated clipboard RTF really
does carry — threw `OverflowException` and took the whole document with it. One bad number cost a
fifty-page file. The parameter is read as absent now, which every keyword already handles; the format caps
parameters at 32 bits, so nothing valid is lost. Word tolerates these too.

> This is why the damage contract moved. `DamagedRtfTests` used that exception as its damaged-file
> fixture — the file's own comment noted the fixture was "the other kind of damage", not the kind files
> suffer. It now uses a truncated (unclosed-group) document. The four tests that exercise the diagnostics
> channel rather than RTF moved to a failed image decode: after this change the parser has no throwing
> input left to offer them.

### Fixed — `TextRange.Delete()` could leave a paragraph with no runs

A paragraph always holds at least one `Run`; the offset model, caret placement and formatting at an empty
caret all assume it. The editor's own delete paths restored that afterwards, so the invariant held in
practice — but `TextRange.Delete()` is public API, and called directly on a range covering a paragraph's
entire content it removed every inline and left nothing.

### Fixed — table row/column edits and image size presets left the scrollbar stale

Both change the document's height and both called only `InvalidateVisual()`, which repaints without
re-measuring, so the hosting `ScrollViewer` kept the extent from before the edit: added content sat past
the bottom of the scrollable range until some later, unrelated edit happened to re-measure. Every other
structural edit gets this for free by ending in `ResetCaretBlink()` → `NotifyStatus()` →
`InvalidateMeasure()`; these eight were the ones that reach neither. (The image resize **drag** was never
affected — it invalidates on release.)

The audit also asked for `InvalidateTableChain` here. That is not needed: these operations all go through
`PushUndo()`, which sets `_textChangedPending`, which turns off `_trustLayoutCache` for the next pass — the
table geometry cache is already dropped.

> Measured while writing the tests: `TableInsertColumn` does **not** move the height. Columns keep their
> own widths and measure reports the *available* width, never the content's. The invalidation is for the
> cases where a column does move height — deleting the column that holds the tall cell, and page-break
> recomputation, which runs inside `MeasureOverride`. The test records the no-change case explicitly so it
> does not read as a missing assertion.

### Fixed — the selection highlight could belong to the wrong thread

`SelectionBrushProperty` defaulted to a mutable `SolidColorBrush`. That is an `AvaloniaObject`, so it takes
the thread affinity of whoever runs the static initializer — and as a **property default** it is one object
shared by every editor in the process. A second UI thread painting a selection threw "the calling thread
cannot access this object". `FindMatchBrush` had the same shape. Both are immutable now.

The engine rule that documents this (`CLAUDE.md` #8) was written for the document model, where the
serializer has always used `ImmutableSolidColorBrush`; the control's own property defaults were outside its
scope. Found as a 1-in-4 flake across seven interaction tests, not by reading.

The toolbar's three shared brushes (`ActiveBrush`, `NoColorBrush`, `DimInk`) had the same shape and are
immutable too. They were reported at the time and left alone because nothing was hitting them — which is
exactly the state `SelectionBrush` was in until it started throwing.

> A test now sweeps the whole library for the two shapes that are shared process-wide — `static readonly`
> brush/pen fields, and brush-valued property defaults read off a fresh editor — so the next one is caught
> when it is written rather than when a second UI thread exists. Removing the fix makes it name all three.
> A brush the host sets is still honoured; only the defaults changed.

### Changed — an image's resize handle appears only when it is selected

The corner handle was drawn on every picture at all times, which put a solid accent square on each one:
in a **read-only viewer**, which cannot resize anything, and in any screenshot of the document. Word and
HWP show it on selection; this now matches them. A picture still carries its faint outline when
unselected, so it is still visibly an object.

The hit area moved with the drawing rather than staying behind — a grabbable region with nothing visible
to explain it is worse than either state. Resizing is therefore click-then-drag, one gesture more than
before; clicking a picture already selected it, so the gesture is the one users make anyway.

> `_cellImageRects` is deliberately NOT gated the same way: that registry is what click-selection and the
> context menu look a cell's picture up in, so gating it on selection would leave a cell picture
> permanently unselectable — nothing could select it, so nothing could ever register it.

The six cell-image resize tests now select first, which is what they were always about; the drag
arithmetic they pin is unchanged. `AResizeHandleAppearsOnlyOnceThePictureIsSelected` clicks for real and
fails against the previous behaviour. The README screenshots were retaken after the change.


## [1.1.0] - 2026-08-08

Interoperability. Everything below is a document that survived a round trip through this project and was
still wrong for Word, HWP or a browser — the reader is lenient about exactly what the writer emits, so a
self round trip agrees with itself and sees nothing. Rounds 4-6 and 8 came from the WinUI peer's audits,
each confirmed present here before being changed; round 9 came from running the OUTPUT through the other
programs and **measuring** it there. If you export to `.rtf` or `.html`, or paste into Word or HWP, this
release is worth taking.

Two of these lost data outright: a truncated `.rtf` silently blanked the open document, and opening a Word
file with a header inserted that header as the document's first paragraph.

**Additions** are backward compatible (`RichEditorDiagnostics`, `RtfDocumentFormatter.TryParse`,
`RichEditorToolbar.FontSizes`/`Palette`) — 14 API entries, no removals, no signature changes.

> ⚠️ **The bytes this writes have changed** in HTML (`&nbsp;` runs, `data-are-*` markers, `<br>` in a blank
> paragraph) and RTF (list markers, cell paragraph properties, horizontal merges as geometry, paper size,
> header/footer). Documents written by 1.0.0 still open correctly — every reader change is additive — but
> a byte-for-byte comparison against 1.0.0's output will differ.

### Fixed — RTF carried no paper size at all (round 9)

Round 6 wrote the header/footer half of the page setup and left the paper out: nothing emitted
`\paperw`/`\paperh`/`\landscape` and nothing read them. A document set to A4 therefore arrived on
whatever paper the reader defaults to — Letter in a US install, which reflows every page — and came back
from **this project's own reader as `Continuous`**, losing the setting on every save. JSON and `.flow`
had carried it correctly the whole time, which is what made the gap easy to miss.

The size is recovered by matching the dimensions against `PageSetup.PaperDips`, the same table the
control lays out with, so there is no second copy of the paper list to drift. An unrecognised paper
leaves `PageSize` alone rather than snapping to the nearest name — the rule foreign margins already
follow. `Continuous` states nothing, since it has no paper to state.

> Measured in Word after the change: `PageSetup.PaperSize` = 7 (`wdPaperA4`). The dimensions this writes
> are rounded DIPs (11910 x 16845 twips) rather than the exact A4 twips (11906 x 16838), and Word snaps
> that to A4 on its own — so the DIP table stays the single source instead of gaining an RTF-only twin.

The paper goes out at **both** levels: `\paperw`/`\paperh`/`\landscape` for the document and
`\sectd\pgwsxn`/`\pghsxn`/`\lndscpsxn` for the section. Word reads the first pair, **HWP reads only the
second** — with just the document-level words an A4 document still opened in HWP as Letter, which a human
found by opening the file after the Word harness had passed it. Both are read as well, so a file from
either program arrives complete.

Found by re-reading a generated file four times and watching `PageSize` change; the round 6 chrome tests
could not see it because they only ever asserted the header and footer.

### Fixed — a horizontal cell merge was invisible in Word (round 9)

Vertical merges worked; horizontal ones did not, and the symptom was worse than "not merged". Measured by
opening minimal one-merge documents with Word 16 and asking Word what it built: given `\clmgf`/`\clmrg`,
Word does not merge — it collapses the `\clmgf` cell to **zero width** and leaves the visible neighbour
empty, so a merged heading's text was in a cell nobody can see. Given the same merge spelled as
**geometry** — one `\cellx` at the right edge of the span, no boundary and no `\cell` for the columns it
covers — Word builds exactly the intended table. The measurement, on this project's own table document:
Word saw 12 cells where 10 were intended, with `'가로 병합 2칸'` in a zero-width cell; it now sees 10.

Both halves had to change, because the two spellings are read by different code:

- **The reader learned the geometry.** The column grid is now the **union of every row's `\cellx`**, and a
  row that skips a boundary has a cell spanning it. Previously only the first row's boundaries were kept
  and short rows were padded at the end, so a geometry-merged table came back ragged — cells shifted left
  and a phantom empty one appeared at the end. `\clmgf`/`\clmrg` is still read, so files that use it (and
  every file this project wrote before today) still open correctly.
- **The writer emits the geometry** and no longer emits `\clmgf`/`\clmrg`. Vertical merges keep
  `\clvmgf`/`\clvmrg` untouched: Word honours those, and a vertical continuation still writes a real cell
  in its row, which is why only horizontal coverage removes a boundary.

> ⚠️ Two existing tests asserted the old spelling — `HorizontallyMergedCells_EmitTheMergeFlags` and
> `MergingKeepsTheCellCountPerRow`. They passed for the same reason the defect survived: this reader
> understood the flags its writer emitted, so the pair agreed with each other and with nothing else.
> They now assert what the bytes have to say to an outside reader.

### Fixed — two HTML defects that only a browser could show (round 9)

Round 8 changed what goes OUT in HTML and RTF, and the roadmap's standing lesson says self round trips
cannot judge that: this reader is lenient about this writer, so both defects below round-tripped through
this project perfectly while rendering wrong everywhere else. Both were found by opening the exported
HTML in a browser and MEASURING it, not by reading it.

- **An author's blank line was invisible outside this editor.** It went out as
  `<p data-are-empty="1"></p>`; an element with no content has zero height, so the gap across the blank
  line was the same 16px as between any two adjacent paragraphs — the blank line the user typed simply
  was not there. It now also carries a `<br>`, which is what gives it a line in a browser (and what every
  contenteditable editor emits for the same reason). This is the **both-ways rule** paragraph spacing
  already followed — real markup for outside renderers, the marker for this reader — and the blank line
  had only ever had the marker half.
  > The reader drops that `<br>` when the marker is present. Without that, one blank line becomes two on
  > every save/load — the same accumulating shape as the RTF footer separator and the blank paragraph
  > under an image, and, like both of those, invisible after a single round trip.
- **A picture in a table cell sat beside the caption instead of under it.** A cell paragraph keeps the
  bare-inline form when that form can represent it, and the rule counted PARAGRAPHS to decide — a cell
  holding one paragraph and a block image has only one, so the paragraph went out bare and the `<img>`,
  being inline, landed on its line. `<hr>` and `<table>` are block-level and break the line themselves,
  so an image was the only sibling that could do this.

`HtmlExternalRenderingTests` has 7 tests; reverting each fix fails exactly one of them. The remaining five
pin what must NOT change: a foreign empty `<p>` is still dropped, a foreign `<p><br></p>` is still a blank
line, a plain one-paragraph cell still keeps its bare form, and the promoted cell still reads back as two
blocks.

### Fixed — RTF lost headers and footers in BOTH directions (round 6, from the WinUI port)

The model has carried `PageSetup.Header`/`Footer`/`ShowPageNumbers` since page setup existed, and
JSON/`.flow` persist them. RTF had neither half, and that was two defects — the second worse than the first:

- **Nothing wrote them.** Exporting to Word or HWP silently dropped the header. Now `{\header …}` and
  `{ooter …}` go into the document area, before the body, where Word puts them and readers look.
- **Nothing read them, and `header`/`footer` were UNKNOWN destinations** — so their text flowed into the
  body. Opening a Word document with a header **inserted that header as the document's first paragraph**.
  Measured before and after. The left/right/first-page variants (`\headerl` etc.) read into the same band.

The page number rides at an explicit RIGHT tab stop in the footer (`	qr	x`), because that is how the
editor draws it (footer text left, "3 / 12" right); without the stop it lands on whatever default tab the
reader happens to have. The paper-size table moved to `Documents.PageSetup` so the control's layout and the
writer's tab stop use the very same numbers — and it cannot live on the control, because a formatter
reaching for a control's statics is how a headless formatter stops being headless.

> ⚠️ Three traps, all of them this codebase's recurring shapes, and all found on the peer first:
> ① `FlushRun()` DISCARDS text when the destination is not Normal, and it is called from every group close
>    and every font change — a footer's page-number field closing threw the footer text away. Exactly one
>    place was taught about the chrome; no second copy.
> ② The plain-character path gated on `Dest.Normal` alone, so ASCII headers vanished whole while non-ASCII
>    ones lost only the spaces BETWEEN words — one cause, two symptoms.
> ③ **A separator became content and accumulated.** The `" / "` this writer puts between `\chpgn` and the
>    NUMPAGES field was collected as footer text, so the footer grew a `/` on every save. Everything after
>    the page-number placeholder is that band's decoration, not content. **One round trip looked fine** —
>    which is why the test runs two.

`RtfPageChromeTests` has 10 tests. Falsification: disabling only the writer fails 5, only the reader fails 8.


### Fixed — interop defects backported from the WinUI port (round 5)

Six defects found in **WinUIRichEditor**'s 2026-08-07 audit, each confirmed present in **this** source by
direct comparison before being changed here. `BackportRound5Tests` has 19 tests; reverting the six fixes
fails 17 of them, so none of this is a porting artefact.

**Five of the six share one shape**: the model was never wrong, so a round trip through this project's own
reader agreed with itself, and the defect existed only in what the FORMAT told an outside consumer. Three
were found by a human pasting into Word and HWP, not by a test — which is why several of the new
assertions read the WRITTEN BYTES. A symmetry check cannot see a value that was never written.

**The native formats**

- **A paragraph fill inside a table cell was erased on save.** The legacy one-paragraph cell encoding
  shares a single `Background` field between the cell's fill and the paragraph's, and the cell's
  assignment came last — so with no cell fill the paragraph's was overwritten with `null` and gone, in
  this editor's own save format. Such a paragraph arrives whenever HTML with a styled `<p>` in a `<td>` is
  pasted. Fixed without touching the format: the existing `"Cell"` wrapper is used whenever the paragraph
  has a fill of its own, which readers already understand.

**HTML**

- **A cell's paragraphs lost every paragraph-level property on export.** They went out as bare inlines
  separated by `<br>`, and bare inlines can carry nothing paragraph-level — so a bulleted, centred,
  indented, shaded or heading cell paragraph exported as none of it, including into the clipboard's HTML
  flavour. The reader could always do it (foreign Word tables with bulleted cells parse correctly); only
  the writer could not produce the element form.
- **Two plain paragraphs in one cell collapsed into one on every cycle.** `<br>` is not a paragraph
  boundary to the reader. The collapse is *idempotent*, which is exactly why no round-trip test saw it.
- **A paragraph holding a picture lost its own formatting on import.** The walker's "recurse into anything
  containing block-or-media" branch runs before the one that reads a paragraph element's style, so an
  `<img>` anywhere in the paragraph turned `<p style="…">` into a mere container. Narrowed deliberately: a
  container with real BLOCK children (a `<div>` of `<p>`s) still behaves exactly as before, because
  foreign HTML depends on that.
- **Paragraph spacing was never written.** `MarginTop`/`MarginBottom`/`MarginRight` went out as nothing
  and came back as the defaults. They now go out twice — as real CSS so a browser or Word shows the
  spacing, and as a `data-are-m` marker because only the marker is read back. Reading foreign
  `margin-top` would give every web paste that page's vertical rhythm (the reason `data-are-empty` exists).

**RTF**

- **A list marker became part of the document's text.** The marker went out as bare text + `	ab` — a
  trade-off the comment there called deliberate ("our parser treats it as text") — but the cost was not
  cosmetic: a bulleted item reopened as the plain text `"•	항목"`, the list gone and the bullet now part
  of what the user typed. Perfectly idempotent, so no round-trip test could see it.
  The marker stays literal text (that is what every other reader renders, and the standard
  `{\pntext}{\*\pn}` pair is NOT a substitute — HWP skips both and shows no marker at all, measured on
  the peer against a real HWP paste). An ignorable `{\*rmkb|armkn}` tag in front of it says "the text
  up to the next `	ab` is the marker, not content", which only this reader acts on; its parameter carries
  the exact marker style and `{\*rlvl}` carries the nesting level, so **`ListLevel` now survives RTF**.
  A list item also gets a real hanging indent (`i-360\li<gutter>	x<gutter>`) — without one the tab
  landed on the reader's next DEFAULT tab stop, which in HWP threw the text across the line.
- **A cell paragraph stated none of its own properties.** The cell writer opened every cell with
  `\pard\intbl` and never wrote alignment or indent, so a centred paragraph inside a table exported as
  left-aligned while the identical paragraph at the top level exported correctly. Alignment is now also
  always explicit (`\ql` included): the spec says `\pard` resets to left, but HWP keeps a previously seen
  `\qr`, so one right-aligned paragraph turned every following one right-aligned on paste.

⚠️ One existing test, `RtfTableExportTests.AListParagraphInACell_KeepsItsMarker`, was asserting the
marker glyph came back in the cell's TEXT — it passed only *because* of the injection. It now asserts what
it was really for: the paragraph is still a list, the marker is still literal in the written RTF, and the
text is only its text.


### Fixed — round-trip defects backported from the WinUI port (round 4)

Eleven defects found in **WinUIRichEditor** by widening its model-level round-trip fuzz (24 seeds → 400 →
20000) and by teaching that fuzz to generate images and dividers at all. Each was confirmed present in
**this** source before being changed here, and 22 of the 28 new tests in `Round4BackportTests` fail
against the previous source — none of these is a porting artefact.

**The merge grid**

- **`MergeCells` could leave cells unreachable.** A merge that cut across an existing one overwrote the
  anchor without releasing the cells that anchor owned, so those stayed flagged covered with nothing
  covering them. `LogicalCells()` skips such a cell for good: its content is invisible to rendering,
  selection, every table command and every formatter, and enough of them leave a table with no logical
  cells at all. The range is now **expanded to contain every merge it touches** (the rule a spreadsheet
  applies), then released and re-stamped.
  > **Contract**: any operation that touches the merge grid must leave covered markers in PAIRS — every
  > covered cell has an anchor whose span actually reaches it. Shrinking a span or overwriting an anchor
  > has to release the difference.

**HTML**

- **Nested list items came back reordered / vanished.** A sublist that is a direct child of `<ul>` (the
  shape this writer emits whenever a deeper item follows a shallower one, and for an item with no
  shallower item above it) was never visited, so those items were **lost** — and a document made only of
  them fell through to the raw-markup fallback. `ParseList` now walks `<li>` and `<ul>`/`<ol>` in **one
  pass, in document order**; two passes would fix the loss but silently lift every nested item above its
  parent.
- **Saving an empty document put the editor's own tags on screen as body text.** The export is
  `<p style="…"></p>`, which yields no block, and the "input was not markup" fallback dumped the source.
  An element node anywhere is now the discriminator; plain text still comes through the fallback.
- **Consecutive spaces collapsed.** HTML folds runs of whitespace, so `a  b` came back as `a b` on the
  first save/load. Spaces that follow a space now go out as `&nbsp;` (what Word emits), with the first of
  each run left collapsible so the line can still wrap there. Three further positions where HTML throws
  whitespace away — before a soft break, at the end of a block, and a run of nothing but spaces — are
  encoded too; `MergeCells`' join separator is exactly the third shape.
  - `CollapseWhitespace` used `\s`, which **matches U+00A0**, so it folded the very character that was
    there to survive folding. Whitespace tests are now ASCII-only (`IsCollapsibleWhitespace`), because
    `string.IsNullOrWhiteSpace` has the same problem and a node of only `&nbsp;` is *content*.
  - Side effect: Word/HWP indentation written as runs of `&nbsp;` now keeps its width instead of folding
    to one space.
- **A hyperlink lost the colour the document gave it.** The reader paints links blue over whatever the
  source declared — a deliberate rule, since foreign pages style anchors dark or white — but that also
  ate the user's own choice on every save/load. `data-are-fg` now separates this library's colour from a
  site's; foreign anchors still go blue (both directions are pinned by tests).
- **A list item that was also a heading lost its level** (`<li>` wins the tag) → carried by `data-are-h`.
- **A blank line the author typed was dropped.** Empty elements must keep being dropped — foreign HTML is
  full of empty `<p>`/`<div>` used for spacing — so `data-are-empty` marks this document's own.
- **An image alone in its paragraph jumped into the paragraph above it.** A `<p>` holding only an `<img>`
  is walked as a block, so there was no pending paragraph and the importer rejoined the preceding one.
  Marked with `data-are-opens` — the same fix the inline-table path needed, **and that path did not have
  it here either**, so both shapes were fixed together.

**RTF**

- **A blank paragraph grew under every image on every round trip.** A block picture is written as
  `\pard <pict>\par`, and that `\par` TERMINATES the image's paragraph rather than starting one — the gap
  under a picture widened each time a document was saved and reopened. A blank line the author really did
  put there still survives (it has its own `\pard\par`).
- **An image after a table moved in front of it.** A table is only pending rows until `FinalizeTable`
  runs, so a picture following `\row` was appended first.
- **A divider came back as a blank line.** A rule has no control word in RTF; Word and this writer spell
  it as an empty paragraph with a bottom border — but only the *writing* half existed (`\brdrb` was never
  read), so every divider was gone after one save/load.

**RTF, part 2 — truncation**

- **A truncated `.rtf` silently overwrote the open document.** `TryParse`'s own documentation promised
  that a parse aborting part-way reports failure rather than returning what it read; it did not.
  Truncation does not abort anything — the reader runs out of input and finalizes every partial
  structure as though it had been closed, so a half-copied file was indistinguishable from cleanly
  reading a **shorter** document. `LoadRtf` replaced the open one with the remains, which is precisely
  the data loss `TryParse` was introduced to prevent.
  - The damage it *did* detect is the kind that **throws** — and that is exactly what the
    `DamagedRtfTests` fixture is (`\fs99999999999999999999` overflows an int). Every test in that file
    exercised the one kind of damage the reader already noticed, so the gap sat under full coverage.
  - RTF is brace-balanced, so groups still open at the end are the giveaway (`RtfParser.UnclosedGroups`).
    Detected: truncated inside a group, after readable text, mid-table, and with no closing brace at all.
    Valid input and a genuinely empty document still succeed; trailing junk braces are still tolerated.
  - **`Parse` stays lenient** — it is the paste path, where whatever was readable beats nothing, so it no
    longer routes through `TryParse`. Keeping the strictness in `TryParse` alone is what the two entry
    points were separated for.

**The context menu in a viewer**

- **Right-clicking an image in a read-only editor gave no way to copy the image.** The read-only branch
  came before any object menu and offered a generic Copy, which acts on the TEXT SELECTION — empty, in
  the usual case where the reader has just right-clicked a picture. Matched to the WinUI peer, where the
  object menu wins and gates its own editing verbs.
  - Two halves, and the second is what keeps the first from being a regression: the image hit-test now
    runs BEFORE the read-only branch, and `BuildImageMenu`/`BuildInlineImageMenu` return right after
    Copy when read-only. Everything below that point resizes, converts, replaces, saves or deletes the
    image, so routing a viewer there without the gate would be worse than the gap it closed.
  - Pinned by three tests that right-click for real; two of them fail for different reasons, one per
    half.

**Tests**

- `DocumentInvariantFuzzTests.AssertTable` walked only `LogicalCells()`, so it checked the anchors and
  said nothing about covered slots — the orphan above passed straight through it. It now validates the
  grid from **both** directions.
- `Round4BackportTests` (28) pins every item above. Unit tests 644 → 672.

### Fixed — damaged RTF silently blanked the open document

Opening a damaged `.rtf` replaced whatever was open with an empty document, and the next save wrote that
blank over the original file. `LooksLikeRtf` passed, `Parse` swallowed the parse exception and returned
an empty `FlowDocument`, and `LoadRtf` loaded it.

1.0 had already established the opposite contract — `LoadJson`'s own doc comment says *"a damaged file is
reported rather than loaded as an empty document … or the editor would show a blank page and a save would
overwrite the original"* — and RTF was simply left out of it. This closes that gap.

- **Added**: `RtfDocumentFormatter.TryParse(string, out FlowDocument, out string?)` — separates a damaged
  file from a genuinely empty one. Paths that REPLACE open content (file open) must use it.
- **Behaviour change**: `LoadRtf` now leaves the open document untouched when the RTF fails to parse
  (previously: replaced it with an empty document). The signature stays `void` — a return type is part of
  the IL signature, so changing it would break compiled consumers, and throwing a new exception would kill
  hosts with no handler. When no document is open yet it still loads an empty one: there is nothing to
  protect, and bailing would leave the editor inert.
- `Parse` is unchanged in meaning (empty document on failure) — paste depends on that to fall through to
  HTML/plain text.

### Fixed — toolbar file actions failed without a trace

`ImportAsync`/`ExportAsync` are invoked fire-and-forget from their buttons (`() => _ = ImportAsync()`),
but the storage-provider picker calls sat OUTSIDE the try (and `ExportAsync` had no try at all). An
exception from the picker became an unobserved task exception and vanished — no dialog, no error, nothing
on screen, indistinguishable from "the button did nothing". Both now guard the whole body, picker
included, and report through the new diagnostics channel.

### Added — the toolbar's font sizes and colour palette are replaceable

`RichEditorToolbar.FontSizes` (`double[]`) and `RichEditorToolbar.Palette` (`string[]`) are now public
static properties. The defaults are unchanged — the same sizes and the same 40 swatches this toolbar has
always shown.

- Both are read while the toolbar builds its strip and colour flyouts, so assign them BEFORE creating the
  toolbar. An existing toolbar keeps what it was built with until something rebuilds it.
- The setters reject null and empty arrays, and `FontSizes` rejects sizes that are not positive finite
  numbers. Validating at assignment rather than at use means the exception points at the line that caused
  it instead of surfacing as a crash inside the toolbar build.
- Palette entry FORMAT is not validated: an unparseable entry now renders as **black** instead of throwing.
  Previously `Color.Parse` threw straight out of the build — tolerable when the palette was a private
  constant, not when it is host-supplied, where one typo would take down the whole toolbar.
- Fixed along the way: the size combo matches its selection by item text, but labels were written as
  integers while the caret's size was reflected through an `(int)` cast, so a fractional size (10.5pt)
  could never show as selected. Both now go through one invariant formatter.

### Added — opt-in diagnostics for internally handled faults

`RichEditorDiagnostics.Fault` (+ `RichEditorFaultEventArgs`, `Reset()`). The library handles a few dozen
faults internally and carries on — that part is correct — but a host had no way to see any of it. Nothing
about the control's behaviour changes; an unsubscribed host pays a static read and a null check. Each
distinct fault (one `catch` site, one exception type) reports once, because several wired sites sit in
render/caret-metrics paths where a persistent fault would fire many times a second.

Every swallow site in the library reports — all 38 of them, not a selected few. Partial coverage would be
worse than none: a host that subscribes and sees nothing would conclude nothing failed. Call sites pass
only the exception; the location comes from the compiler (`CallerFilePath`/`CallerLineNumber`), which is
what made uniform wiring affordable — no per-site naming decisions, and no runtime cost when unsubscribed.

> Ported from the WinUI 3 peer (WinUIRichEditor), where these two defects were found. Both existed here
> in identical form — they are shared-design defects, not port artifacts. Names are kept identical across
> the two projects so the surfaces stay converged.

## [1.0.0] - 2026-07-31

**The API is frozen.** From here on the public surface follows SemVer: no breaking change without a
major bump. What made this 1.0 was not new features — the editor has been feature-complete since 0.8.0 —
but verification depth: interaction and render-pixel test infrastructure, a full-source audit, real
Word/HWP/browser checks of the exported formats, and measured performance.

Round-2 backport of platform-agnostic features the WinUI 3 port (WinUIRichEditor) pulled ahead on after
0.9.0, the defects a full read-through of every source file turned up, and the 1.0 verification work
(interaction and render-pixel test infrastructure, interoperability gaps, performance measurement, API
freeze review). New public API is additive apart from the two removals noted below;
355 → 528 unit + 9 → 17 render tests, build 0 warn / 0 err.

### Added
- **`RichEditor.IsModified` / `MarkSaved()` / `IsModifiedChanged`** — a "needs saving" dirty flag. Any edit
  (typing, delete, structural, formatting) sets it; loading a document or calling `MarkSaved()` clears it.
  Undo/redo count as modifications (it is a hint, not a content diff). The built-in toolbar Export clears it.
- **`RichEditor.RemoveList()`** — removes the list attribute (bullet/number, marker style, nesting level)
  from the selected paragraphs entirely, so "None" is reachable as an explicit list-style pick (not only the
  toggle, which required matching the current kind).
- **`RichEditor.AutoLinkOnType`** (default true) — toggle for typing-time auto-linking, and the linker now
  also recognizes `www.` tokens (prefixed `https://`), trims trailing punctuation, validates the result as an
  absolute http(s) URI with a dotted host, and fires on Tab/Enter as well as space.
- **`RichEditor.AllowRemoteImagesOnPaste`** (default true) — privacy opt-out: when false, remote
  (`http`/`https`) `<img>` sources in pasted/loaded HTML are not fetched. `HtmlDocumentFormatter.ParseHtml` /
  `ParseHtmlAsync` gain a matching `allowRemoteImages` parameter. `data:`/`file:` images are unaffected.
- **Find highlight-all.** `SetFindHighlight(query, matchCase)` / `ClearFindHighlight()` tint every occurrence
  of the query (amber, screen-only — never printed); `GetFindMatchPosition()` returns the selection's
  `(current, total)` position among matches for a find bar's "n/m" counter. `FindNext`/`FindPrev` set it.
- **Staged `Ctrl+A` inside a table** (HWP/Excel): the first press selects the cell's own contents, the
  next the whole table, then one enclosing table per press (a table nested in a cell, or an inline
  table’s host cell), and finally the document. A single-cell table has no separate table stage. Outside a table it still selects the document straight away. The stage is derived from
  the current selection, so a click or arrow key in between restarts the sequence.
- **`Select Cell` context-menu command** (ko: 셀 선택) — enters cell-selection mode with the clicked cell
  selected as a block, the only way to select exactly ONE cell (dragging needs two). Once in the mode a
  single click picks another cell, a drag extends the block, and a double-click drops back to a caret
  inside the cell.
- **`Paragraph.CopyFormatFrom(Paragraph)`** — copies every paragraph-level formatting field. One source
  for the edit paths that derive a new paragraph from an existing one (see the Enter fix below).

### API
- **`RichEditor.AutoLinkOnType` is now a `StyledProperty`** (`AutoLinkOnTypeProperty`), like every other
  behaviour flag (`IsReadOnly`, `Allow*`), so it can be bound and styled instead of only assigned in code.
  Same name, same default (`true`); the property was added after 0.9.0, so nothing depended on the old form.
- **`Formatters.RoundTripHarness` is no longer part of the library.** It is the `--roundtrip` CLI dev tool,
  not consumer API, and it uses nothing but the public formatter surface — so it moved into the demo
  project as an internal type. Removing public API is breaking, which is why it happens now, at the 1.0
  freeze, rather than after it.
- **Documentation corrected to match behaviour** ahead of the 1.0 API freeze: the `RichEditor` summary still
  advertised the removed `EditorMode` presets; `HtmlDocumentFormatter` did not mention that inline tables
  round-trip; `RtfDocumentFormatter` did not say that writing covers more than reading (merges and shading
  are export-only, nested tables flatten on import, an inline table splits its host paragraph);
  `RichEditorToolbar` did not state the focus guarantee; and `SetFindHighlight` claimed it tinted every
  match when the current selection is deliberately excluded.

### Interoperability
- **Inline tables survive an HTML round-trip.** HTML has no inline table, so one went out as a `<table>`
  and came back as a *block* table — saving and reloading split every paragraph that held one, and the
  text after the table started a new paragraph. Our own export marks those tables (`data-are-inline`) and
  the import puts them back on the text line. Foreign HTML carries no marker and still lands as a block
  table.
- **RTF import reads nested tables as nested tables.** `\nestcell`/`\nestrow` used to flatten into the
  parent cell's text (tabs and newlines) because the model had no table-in-a-cell; it does now, so a table
  inside a cell survives a Word/HWP paste — at any depth, keyed off `\itap` the way Word tells the levels
  apart — and the parent cell keeps its own paragraphs in their original order around it. Nested column
  widths still come out at the default: they live in the ignorable `{\*\nesttableprops}` group. The
  `{\nonesttables …}` fallback copy is now skipped, so its `\par` no longer lands as a stray line break in
  the parent cell.
- **RTF export carries what a table actually holds.** The writer emitted only plain runs from a cell, so
  merged cells, cell shading, images, list markers, nested tables and inline tables were dropped. Merges
  now emit `\clmgf`/`\clmrg` and `\clvmgf`/`\clvmrg` (a `\cellx` per column either way), shading emits
  `\clcbpat`, a cell writes all of its paragraphs/images/dividers/markers, and tables inside a cell go one
  `\itap` deeper via `\nestcell`/`\nestrow`. An inline table splits its host paragraph (RTF has no inline
  table), so text-then-table-then-rest comes out in order. Visual verification in Word/HWP is pending.

### Security / robustness
Every importer is reachable from a paste or a file the user picked, so all of them take input the
editor did not write. A sweep with malformed and hostile input found three ways to take the host
process down, all now covered by tests.
- **A single `<td colspan="100000000">` exhausted memory.** The HTML importer sized its occupancy grid
  (and then the `TableBlock`) straight from the attribute. `rowspan` was already bounded by the rows
  that exist; `colspan` had no ceiling at all, so pasting one crafted — or merely buggy — table hung
  the application. Column counts are now capped well above any real document.
- **A `.flow`/JSON document declaring a huge table exhausted memory before a cell was read.** The
  `TableBlock` constructor was called with the file's own `Rows`/`Columns`, and everything it allocated
  was discarded on the next three lines in favour of the cells that actually exist. It now starts at
  1×1, and the declared column count (which pads short rows) is capped.
- **A JSON `null` inside `Blocks` threw `NullReferenceException`** instead of being skipped. Null
  entries in `Cells` and `Inlines` were equally unguarded.

### Changed
- **A damaged document is now reported instead of being read as an empty one.** `DocumentPackage.Load`
  swallowed a corrupt package and returned an empty document, while `DocumentSerializer.Deserialize`
  — documented identically — threw. The silent version is the one that loses data: the host cannot
  tell "this file was empty" from "this file is damaged", shows a blank editor, and a save then
  overwrites a recoverable file with nothing. Both now throw (`InvalidDataException` for a package that
  is not readable, `JsonException` for invalid JSON), and `LoadJson`/`LoadJsonAsync`/`LoadPackageAsync`
  document that it surfaces. A package that simply carries no `document.json` is still not an error,
  and the built-in toolbar Import already caught this — a bad file now leaves the open document alone
  rather than replacing it with a blank one.

### Accessibility
- **A read-only editor was a keyboard trap.** The read-only key gate swallowed everything that was not
  caret movement or copy/select-all, Tab included — so focus could enter a viewer and never Tab back
  out. Tab now reaches the focus manager when `IsReadOnly` is set. An editable editor still keeps Tab
  for itself (indent, and moving between table cells), as Word does.

### Fixed
Found by reading every source file end to end; each is covered by a regression test.
- **Turning on a list detached an inline table or image in the same paragraph.** Converting a paragraph
  to a list item splits its hard lines into new paragraphs and splices those into the document — and it
  *cloned* every non-Run inline into them, leaving the original object with the discarded source
  paragraph. A caret inside an inline table's cell was then pointing into a subtree no longer in the
  document: typing went nowhere visible, and the selection chrome for an inline image tracked an object
  that had been replaced by a copy. Only a run straddling a newline has to become new objects; every
  other inline is now moved, so it is the same instance on both sides of the toggle. Found by a
  randomized edit-sequence run checked against the structural invariants after every step.
- **Interaction state survived a document swap.** Assigning a new `Document` left the selected block,
  the block caret, the selected inline image and cell-selection mode pointing into the document just
  replaced. That kept the whole old tree alive for the lifetime of the editor, and left the commands
  reading those fields acting on blocks no longer in the tree — Delete pushed an undo checkpoint and
  flipped `IsModified` for a block it could not find. All per-document interaction state, including any
  drag in progress, is now cleared with the caches.
- **A new `Cursor` was allocated on every mouse move** while "draw table" was armed but not yet
  dragging — a native handle per event, in the one method whose own comment says cursors are cached
  because it runs per mouse move. It uses the cached cursor now.

Four of these came out of the Word/HWP visual check the roadmap had been carrying as pending — they
are the failures a round-trip through *our own* reader cannot show, because our reader tolerates the
malformed output our writer produced.
- **Exported tables had no borders in Word or HWP.** The writer emitted no `\clbrdr*` at all, so every
  table — top-level, nested, or from an inline table — arrived as an invisible grid: present and
  selectable, but with no lines, so an exported document did not look like the one on screen until
  borders were applied by hand. Each cell now carries a plain single border on all four sides.
- **Word glued a cell's text onto its nested table's first cell.** A paragraph that preceded a nested
  table inside the same cell was never terminated with `\par` before the writer descended, so
  "…형제 문단)" and "중첩1" ran together in both Word and HWP.
- **Word dropped the paragraphs that followed a nested table in the same cell.** They were written
  while `\itap` still pointed at the *inner* table's level, so Word booked them into a table that had
  already been closed and discarded them outright. The cell's own level is now re-declared as soon as
  the nested table ends, rather than only just before the closing `\cell`.
- **An inline table exported to HTML became a full-width band on its own line.** It inherited the
  block table's `width:100%`, so every consumer except our own importer (which reads the
  `data-are-inline` marker) laid it out as a block. It is now sized to its own columns and marked
  `display:inline-table`, so it sits in the text line in browsers and Word too.

- **The resize handle on an image inside a table cell did nothing.** A cell scales a picture down to
  fit its width, so the handle sits at the *drawn* right edge — but the drag arithmetic started from the
  image's *declared* width, which for anything inserted into a cell is normally several times larger
  (insertion caps to the document width, not the cell's). A drag of a few dozen pixels only moved the
  declared size within the range that still clamps to the same drawn width, so nothing moved at all; at
  greater nesting depth, where cells are narrower, it was worse. The handle now carries the size it was
  drawn at and the drag is measured against that. The resize also evicts the enclosing table chain and
  re-measures, like the column/row drags already did, so the row grows with the image on the same frame
  instead of after the next edit.
- **RTF import ignored cell merges and shading.** The writer has always emitted `\clmgf`/`\clmrg`,
  `\clvmgf`/`\clvmrg` and `\clcbpat`, and Word and HWP honour them — but the reader skipped all five, so
  a document exported and reloaded through *our own* format came back with the grid un-merged and the
  cell colours gone. Both are now read back.
- **An inline table did not survive an RTF round trip.** RTF has no inline table, so it goes out as a
  block table and came back as one, splitting its host paragraph permanently. Our own ignorable
  `{\*\arinline}` marker now rides along: other applications skip it and see exactly the block table
  they saw before, while our reader puts the table back on its text line. An inline table nested inside
  a table cell is still written (and read) as a nested block table.
- **A block inside an inline table's cell could not be deleted.** The block-removal walk searched the
  document's top level and then recursed through *block* table cells only, so an image, divider or
  nested table living in an inline table's cell was never found: Delete pushed an undo checkpoint,
  dropped the selection, and left the block on screen.
- **An inline table's host paragraph kept a stale layout when a non-paragraph block in one of its cells
  changed.** The host paragraph's cache signature folded in the inline table's cell *paragraphs* only, so
  resizing an image (or editing a table) inside such a cell changed the table's measured box without
  invalidating the line it sits on — the text kept its old line box until some other edit forced a rebuild.
- **An HTML round-trip inserted a space after every inline table.** The exported `</table>` carried the
  pretty-printing newline that block tables get, and inside a text line that whitespace text node parsed
  back as a space — so saving and reloading grew one space per inline table, per cycle.
- **README described RTF import as flattening nested tables**, which stopped being true when
  `\nestcell`/`\nestrow` began importing as real nested tables. It now states the losses that remain
  (merge flags, shading, and a nested table's column widths).
- **RTF import dropped text before any ignorable group.** The pending run was flushed at the group's
  closing brace with the skipped destination still active, which threw it away. Word writes such groups
  routinely (bookmarks, fields, and a nested table's `{\*\nesttableprops …}`), so ordinary Word documents
  imported with text missing. The run is now committed before descending into a group.
- **RTF import restarted a table row from inside a skipped group.** `\trowd`/`\cell`/`\row`/`\cellx` acted
  regardless of destination, and Word puts a nested table's row definition in `{\*\nesttableprops \trowd
  …\nestrow}` — so the parent cell's accumulated text was discarded mid-cell. All four are now guarded on
  the destination.
- **`Ctrl+Shift+X` cut the selection instead of striking it through.** The cut branch matched `Ctrl+X`
  without excluding Shift, so it swallowed the strikethrough shortcut added in 0.9.0 — pressing it made
  the selected text disappear. (`Ctrl+Z` already guarded the same way for `Ctrl+Shift+Z`.)
- **Enter, block paste and list conversion dropped paragraph formatting.** Three edit paths built the new
  paragraph by hand-copying five fields, silently losing line spacing, absolute line height, the right
  margin, the bullet/number marker style and the quote bar — so pressing Enter in a 1.5-spaced paragraph
  reverted the next one to single spacing. All three now go through `Paragraph.CopyFormatFrom`; Enter
  still drops back to body text (core rule #3).
- **Merging table cells destroyed everything past a covered cell's first paragraph.** `MergeCells` only
  folded in `.Para`, a leftover from the single-paragraph-cell era; extra paragraphs, block images,
  dividers and nested tables stayed in the covered cell, which `LogicalCells()` skips — invisible, and
  wiped outright by a later unmerge. They now move to the anchor cell in document order.
- **`TextPointer.CompareTo` never descended into nested or inline tables**, so a pointer inside one was
  reported "not found" (index -1) and always sorted first — selection ordering, range deletion and
  highlighting came out backwards for milestone A/B content. It now walks the same recursive document
  order as `ParagraphsInBlocks` / `CollectParagraphs`.
- **Find highlight-all muddied the current match.** The amber tint painted over the translucent selection
  blue, blending to a low-contrast fill that hid which match the caret was on. Highlight-all now marks the
  *other* matches (browser / VS Code behaviour); the current one stays a clean selection.
- **List markers were never drawn inside table cells.** `DrawListMarker` was called only from the
  top-level paragraph path, so a bulleted/numbered cell paragraph kept its `ListType` in the model but
  rendered as plain text. `DrawCellBlockList` now draws one marker per hard line (numbering restarts per
  cell), and the marker gutter is applied by *every* cell walk through the new `CellParaLeft` — render,
  hit-test, link hit-test, caret line layout and measure — so the text, the click position and the caret
  can't drift apart (core rule #1).
- **List commands only reached the first selected paragraph inside a table cell.** `ToggleBullet` /
  `ToggleNumbering` / `SetListStyle` / `RemoveList` collected only *top-level* selected paragraphs and
  otherwise fell back to "just the caret's paragraph", so selecting several paragraphs in one cell listed
  the first alone. Selection collection is now container-agnostic (`SelectedParagraphsInOrder`); only the
  hard-line splitting path, which splices `Document.Blocks`, stays top-level — cell paragraphs toggle in
  place.
- **Clicking a resize handle marked the document modified.** Image, inline-image, column and row handles
  pushed an undo checkpoint on pointer-*press*, so a bare click (no drag) left a no-op undo step and
  flipped `IsModified` — a freshly loaded document reported unsaved changes. The checkpoint is now taken
  on the drag's first actual movement.
- **HTML `font-weight` was read from the whole style string.** The check looked for `bold`/`:600`…
  anywhere in the declaration list, so `font-weight:normal;width:600px` parsed as bold. It now reads the
  declaration's own value and compares numerically (`>= 600`), which also covers values like 650.
- **An RTF picture inside a table row escaped its cell.** `\pict` data 64 px or larger was always spliced
  in as a document-level image block — mid-row that pushed the half-built cell paragraph into the document
  body, so a photo in a Word/HWP table came out beside the table with the surrounding text reordered.
  Pictures stay inline while a row is open.
- **Inline-table cells were never normalized.** Core rule #5 (every cell holds at least one paragraph)
  recursed into block-table cells only, so an inline-table cell whose only block is an image — as a
  deserialized `.flow` can contain — stayed paragraph-less and the caret could not enter it.
- **`LoadHtml` / `LoadHtmlAsync` / `InsertHtml` ignored `AllowRemoteImagesOnPaste`.** The flag reached the
  paste path only, so the documented privacy opt-out did not apply to loaded or inserted HTML.

- **A nested or inline table never showed cell-block selection.** `DrawNestedTable` didn't ask for the
  selected cell range, so selecting several of an inner table's cells — by drag, or with the staged
  Ctrl+A — painted no fill and looked like nothing had happened. It now applies the same chrome as a
  top-level table.
- **Undo/redo threw the caret to the start of the document when the edit was made at depth.**
  `UndoManager` identifies the caret by its index in document paragraph order, and both that walk and its
  inverse stopped at each cell's *first* paragraph — a leftover from the single-paragraph-cell era. A
  caret in a cell's 2nd+ paragraph (milestone A/P3), in a nested table (P4-2b) or in an inline table
  (milestone B) was therefore never numbered, so the lookup fell back to index 0 and undo dropped the
  caret at the top of the document instead of where the edit happened. Both walks now descend
  recursively through cells and inline tables, in the same order as `TextPointer.CompareTo` /
  `ParagraphsInBlocks` (anchor cells only).
- **Deleting a selection spanning two paragraphs of the SAME table cell left a stray paragraph break.**
  The merge was gated on "are both endpoints top-level blocks?", so two paragraphs of one cell — which
  cells have hosted since milestone A/P3 — were classified as "crosses the grid" and never joined; any
  blocks spanned between them were only blanked, not removed. The test is now "are they siblings in one
  block list?", which covers a cell exactly as it covers the document's top level. A selection that
  genuinely crosses cells still preserves the grid structure, as before.
- **Deleting a selection anchored inside a nested or inline table left the blocks between it and the
  other endpoint behind.** `TextRange.TopLevelBlockOf` (and its copy `RichEditor.FindTopLevelBlock`)
  scanned each cell's block list one level deep, so a paragraph in a nested/inline table resolved to
  "no top-level block" and the between-blocks removal was skipped entirely. Both now share one
  parent-chain walker, which resolves a paragraph at any depth. This also fixes the paste target and
  the clipboard block capture, which silently fell back to the document end from such a caret.
- **`GetPlainText()` dropped all text inside nested and inline tables** — it descended exactly one
  level (top-level paragraphs plus a cell's own paragraphs). The accessibility peer reads this method,
  so that content was invisible to assistive technology too. It now uses the recursive document order.
- **`GetImageCount()` under-counted images in nested and inline tables**, so the
  `RecommendedImageLimitExceeded` soft-limit warning fired late or not at all.
- **Paragraph commands ignored the selection and only changed the caret's paragraph.**
  `SetTextAlignment`, `SetHeading`, `SetLineSpacing`, `SetLineHeight`, `Indent` and `ToggleQuote` each
  poked `_caretPosition.Paragraph` directly, so selecting several paragraphs and clicking "center"
  aligned just the one the caret happened to land on — while the list commands on the same toolbar
  already applied to the whole selection. All six now go through one selection-aware choke point that
  reaches paragraphs at any depth (table cells and inline tables included). `ToggleQuote` takes its
  direction from the caret paragraph and applies it uniformly, so a mixed selection ends up consistent
  rather than inverted item by item (the same rule the list toggle uses).
- **Backspace at the very start of the document (or Delete at its end) left a no-op undo step** and
  flipped `IsModified`, so a freshly loaded document reported unsaved changes after one stray key
  press. The checkpoint is now taken only when there is an adjacent block to merge or remove —
  the guard `Ctrl+Backspace`/`Ctrl+Delete` already had.
- **One `Enter` pushed two identical undo checkpoints**, so the first `Ctrl+Z` after it appeared to do
  nothing (it restored an already-current state) and a second press was needed to undo the split. The
  redundant inner checkpoint is gone; Enter is one step, like every other structural edit.

- **The table cell block was painted but never operated on.** `SelectedCellRange` fed the renderer and
  the context menu and nothing else, so every edit/format command walked the linear text run between the
  drag's two endpoints instead. The two disagree in both directions: the linear run starts at the drag's
  *offset* inside the first cell (so a Delete left the text before it standing, and character formatting
  covered only part of the corner cells), and document order between two corners sweeps in cells that
  lie **outside** the painted rectangle (a vertical block in a 3-column table also caught the cells to
  its right). Delete, character formatting, paragraph formatting and the list commands now all consult
  the cell block first. Per Excel/HWP, `Delete` on a cell block clears the selected cells and leaves the
  grid standing — removing rows or columns stays an explicit menu action.
- **A single cell could not be selected as a unit.** `SelectedCellRange` returned null outright when both
  endpoints were in one cell, so the only way into cell-selection mode was a drag across two or more
  cells. A one-cell block is now a first-class selection, reachable from the new **Select Cell** context
  menu command (and by a single click once in cell-selection mode, which already worked).
- **An inline table inside a table cell could not be entered or drag-selected with the mouse.** The
  top-level paragraph hit-test descended into an inline table's cells, but `HitTestBlockList` — the walk
  for a cell's own contents — had no such descent, so a click stopped at the host paragraph's
  object-replacement character. The table rendered (the cell render walk does flush inline-table draws),
  it just wasn't reachable: the exact state you get by pasting a paragraph containing an inline table
  into a cell. Both walks now share one geometry helper (rule #1). The same gap in the *link* walks is
  fixed with it, so a hyperlink inside an inline table is now hoverable and clickable at any depth —
  previously it read as plain text everywhere, top level included.
- **A table row did not grow while the IME was composing in one of its cells.** The render walk splices
  the preedit text into the caret's paragraph, but the measure walk rebuilt that paragraph without it,
  so the row stayed sized for the text without the composition and the composed glyphs spilled past the
  cell's bottom border — on every wrap while typing Korean/Japanese/Chinese into a narrow cell. The cell
  measure now uses the same layout the renderer draws, and starting or ending a composition evicts the
  cached table geometry up the enclosing chain (a nested cell pushes its host row; an inline table
  re-shapes the paragraph line it sits in), since composition changes no model content and nothing else
  would invalidate it. Top-level paragraphs had the same measure gap with a milder symptom — the render
  walk does advance by the preedit height, so nothing overlapped, but the reported extent stayed a line
  short and a composition at the end of a document could not be scrolled to. `MeasureContentHeight` now
  applies the composition height there too; `BlockExtent` deliberately keeps handing the hit-tests and
  pagination the plain layout, whose indices are logical offsets rather than display positions.
- **Clicking the empty space to the right of a line put the caret one past the paragraph's end.**
  `HitTestIndex` passed Avalonia's `TextPosition + IsTrailing` straight through, and past the end of a
  line that is the paragraph's length + 1 — an offset that doesn't exist. Two everyday consequences:
  **Backspace deleted nothing** (the delete range fell outside every run), and **typing there started a
  new unformatted run**, so text typed after clicking to the right of a bold or coloured line came out
  unstyled. Reproduced regardless of script or line length. The offset is now clamped to the paragraph's
  real length in the one place every caret placement, drag selection, link and cell hit-test goes
  through.
- **Right-clicking inside an inline table offered no table operations.** The menu picked its target with
  `GetBlockAtPoint`, which only sees top-level blocks; an inline table's grid hangs off a paragraph's
  inlines, so the click fell through to the plain text menu with no row/column/merge/delete at all. The
  target is now resolved from the hit position (`ContextMenuTargetTable`), which reaches a table at any
  depth — the menu builder already handled inline tables, only the routing was missing.
- **Resizing an inline table's row did not reflow its host paragraph until the next edit.** An inline
  table is laid out inside the host paragraph's line box, and a resize drag mutates size without going
  through an edit, so the frame runs as a "trusted" pass that returns the cached paragraph layout
  without re-checking its signature. Only the table cache was evicted, so the paragraph kept its old
  line box until a click or keystroke forced a rebuild. Both resize handlers now evict the whole
  enclosing chain — the table, every table around it, and the host paragraph of any inline table on the
  way (measured: 80 → 80 before, 80 → 206 after). The IME composition path, which is stale for the same
  reason, now shares that helper.
- **Pressing Space with the caret on a table's right-hand side opened the gap in front of it.** Indent
  is the "space before a block" feature, but it fired from either side of the block caret, so the
  whitespace appeared on the table's far side, nowhere near the caret. Indent/outdent (Space, Tab,
  Shift+Tab) now belongs to the leading side only; on the trailing side the key types normally.
- **Typing with a block caret active inserted at the wrong place.** Dismissing the block caret left the
  text caret wherever it happened to be when the block caret was set, so a letter typed with the caret
  sitting *after* a table went back into that table's last cell, and one typed *before* a table landed
  in its first cell. The text caret now moves to the position the block caret stood for — the end of
  the paragraph before the block, or the start of the one after it.
- **A bare modifier press acted as a keystroke.** Pressing Shift on its own — the first half of
  Shift+Tab — dismissed the block caret, and with the caret-placement fix above that visibly moved the
  caret out from under the shortcut being typed. The same fall-through cancelled a selected image
  before its Ctrl+C could arrive. Modifier keys (Shift/Ctrl/Alt/Win, Caps/Num/Scroll Lock) are now
  ignored by the key handler, which acts on none of them.
- **Toolbar buttons stole focus, so the caret vanished and typing stopped.** The caret is only painted
  while the editor is focused, and nothing handed focus back after a click. The command itself still ran
  against the remembered caret position, which is why the buttons looked like they worked while the
  keyboard had gone dead — the outdent button made it obvious, but every button behaved this way. No
  toolbar button takes focus now. The combo boxes still do (their dropdowns need it) and give it back
  when the dropdown closes, rather than on every selection change, which would pull focus away while
  arrowing through an open list.
- **Typing never scrolled the caret back into view.** Every other edit reaches the bring-into-view
  request through `ResetCaretBlink`, but the typing path deliberately skips that call — it would end
  the undo coalescing run and give each keystroke its own checkpoint — so nothing asked the host to
  scroll. The caret walked off the bottom as text grew, most visibly inside a table cell, which expands
  downward as its content wraps. Typing now raises the request without disturbing the coalescing.
- **Shift+Tab outside a table typed four spaces.** It fell into the same branch as plain Tab, so the
  key did the opposite of what it means. It now undoes what Tab did — removing up to four spaces
  immediately before the caret — and falls back to outdenting the paragraph when there are none, so an
  indent set from the toolbar is still reachable from the keyboard.
- **Clicking while the IME was composing landed at the wrong offset.** The glyphs on screen include the
  preedit but the hit-test read the plain layout, so a click resolved to the position it would have had
  without the composition — drifting further the longer the composition grew, and clamping to the end of
  the paragraph once the click passed where the uncomposed text ended. The composed layout is now
  hit-tested and its display index mapped back to a logical offset (before the composition maps through,
  after it shifts back by its length, inside it resolves to its start). Inside a table cell the walk also
  advanced by the uncomposed height while the cell's rect grew with the composition, so clicks on the
  composition's own wrapped lines were attributed to the block below it.
- **Moving the caret now ends a cell block.** The mode survived arrow keys, so the cell stayed filled
  while the collapsed selection meant the edit commands acted on one character — the same paint versus
  operation mismatch, reached by pressing → after selecting a cell.

### Changed
- **↑/↓ now walk into a table's rows (HWP), instead of stopping beside it and then skipping it.**
  Arriving at a table from the paragraph above, ↓ enters its first row in the column under the caret;
  ↑ from below enters the last row. Inside, the arrows step row to row, and from the far row they leave
  to the neighbouring paragraph. Previously vertical navigation parked on the block caret next to the
  table and a second press jumped over the whole thing, so a table's cells could not be reached by
  keyboard at all without Tab, →, or a click. The block caret is unchanged and still reached with ←/→
  or by clicking the table's outer border — that is where indenting and deleting the table as a unit
  live. An **image** keeps the old behaviour: it has no text to enter, so ↑/↓ still stop on its block
  caret.
- **The synchronous `ParseHtml` / `LoadHtml` / `InsertHtml` no longer load remote images.** They used to
  download every `http(s)` `<img>` on the calling thread (a 5 s per-parse budget), so loading web content
  from the UI thread froze the app for up to that long — a hung UI is a worse failure than a missing
  image. The synchronous path now performs no network I/O at all; `data:` and `file:` images are
  unaffected. Use `ParseHtmlAsync` / `LoadHtmlAsync` (what paste already uses) to fetch remote images.

### Performance
- **`FindCell` no longer scans the document.** It resolved a paragraph's table cell by recursing through
  every table and inline table in the document; it now walks the `Paragraph → TableCell → TableBlock`
  parent chain (wired by `UpdateParents`). It runs per keystroke, per pointer move and per menu build.
- **`PruneLayoutCaches` no longer evicts live nested/inline tables' geometry.** It collected only
  top-level tables as "live", so past the cache cap every prune dropped the still-used entries for
  tables in cells and inline tables, forcing a full re-measure on the next frame.

## [0.9.0] - 2026-07-07

Backported the features the WinUI 3 port (WinUIRichEditor) had pulled ahead on. Includes a breaking
API removal (`EditorMode`) and a default-behavior change (`PageSize` now `Continuous`), so the minor
version is bumped (pre-1.0).

### Added
- **Per-document page setup.** `FlowDocument.PageSetup` (paper size, orientation, page boundaries,
  header/footer, page numbers) is serialized in JSON/`.flow` and applied to the editor on load; changing a
  page property captures it back into the document. A default (Continuous) or absent setup is omitted, so
  plain documents keep their exact bytes.
- **`IncreaseFontSize()` / `DecreaseFontSize()`** — step the caret's font size along the standard point ladder.
- **Central shortcut table (`RichEditorShortcuts`, Word-standard).** One source of truth shared by the key
  handler, the context-menu hints, and (via `Display`) the toolbar. New shortcuts: align `Ctrl+L/E/R/J`,
  headings `Ctrl+Alt+1..6`, body `Ctrl+Shift+N`, bullet list `Ctrl+Shift+L`, line spacing `Ctrl+1/5/2`,
  strikethrough `Ctrl+Shift+X`, font size `Ctrl+Shift+.`/`,`, indent `Ctrl+M`/`Ctrl+Shift+M`, redo `Ctrl+Shift+Z`.
- **`RichEditor.ShowFormattingMenu`** (default false) — a slim right-click menu (clipboard + quick B/I/U
  toggles + object menus); opt in for the full formatting groups when there's no toolbar.
- **`ToolbarLevel`** `{ Auto, Minimal, Normal, Maximum }` on `RichEditorToolbar` — a density knob. A read-only
  target now shows a *view toolbar* (page/zoom + Export/Print) instead of hiding the strip.
- **Toolbar-native page/zoom + file actions.** `RichEditorToolbar` builds the zoom·paper·orientation controls
  and Export/Import/Print itself (`ShowPageControls`/`ShowFileActions`/`PrintRequested`), so a standalone
  toolbar carries them; `RichEditorView` delegates to these instead of injecting its own chrome.

### Changed
- **Default `PageSize` is now `Continuous`** (was `A4`), unified with the WinUI port — the editor reflows to
  width out of the box; choose a concrete paper size for page view.
- **Right-click menu reorganized HWP-style**: character/paragraph/list/heading groups, alignment as a radio
  group, list/heading promoted to the top level with current-state radios/checks, shortcut hints on items;
  object menus regrouped edit → shape → file → delete.

### Removed
- **`EditorMode` enum (breaking).** Capability is expressed directly through `IsReadOnly` + the `Allow*`
  flags — a "viewer" is `IsReadOnly = true` plus a minimal/no toolbar, not a preset.

## [0.8.0] - 2026-06-20

### Added
- **Inline tables — HWP-style "treat as character" (Milestone B).** A table can now flow inside a text
  line as a single character (`InlineTable`, occupying one `U+FFFC` position like an inline image) while
  staying fully editable. Built on Milestone A's recursive primitives.
  - **Full editing**: click into a cell, type (the host line grows to fit), select, navigate. Arrow keys
    enter the table at its character boundary, traverse its cells, and exit back to the host text on the
    far side; Tab/Shift+Tab traverse the cells; resize handles and the cell right-click menu work as for
    block tables.
  - **Treat-as-character toggle**: a top-level block table ⇄ inline table via the right-click "treat as
    character" check item (mirrors the inline-image toggle).
  - **`InsertInlineTable(rows, cols)`** public API inserts an inline table at the caret.
  - Serializes through JSON / `.flow` (recursive table DTO) and HTML (`<table>`, best-effort since HTML has
    no inline-table concept); in-app copy/paste preserves it.
- **Draw-to-size table insertion.** Picking rows × columns from the insert-table grid (context menu or
  toolbar) now arms a draw mode: drag on the document to create the table at that size (a plain click
  falls back to the default size; Esc/right-click cancels).
- **Blocks inside table cells (Milestone A).** A table cell is now a block list (`TableCell.Blocks`)
  instead of a single paragraph, so a cell can hold multiple paragraphs, block images, dividers, and
  **nested tables** to arbitrary depth. Render, hit-testing and measurement share one recursive
  primitive (`DrawCellBlockList`/`HitTestBlockList` ↔ `LayoutTable`/`MeasureCellContentHeight`).
  - **Enter inside a cell** splits into a sibling paragraph (the table grows to fit) instead of inserting
    a hard `\n`. Shift+Enter still inserts a soft line break.
  - **Insert table/image/divider** with the caret in a cell now nests the block inside that cell; a
    nested table's columns are sized to fit the cell width.
  - Arrow keys, click placement, selection, and hyperlinks all descend into nested cells. Crossing a
    nested-table boundary uses paragraph-order navigation (block carets remain top-level only).
  - **Tab/Shift+Tab** traverse every cell in document order, entering and exiting nested tables; Tab past
    the document's last cell adds a row to the top-level table.
  - Block images inside a cell get the same chrome as top-level ones: click to select, drag the corner to
    resize (clamped to the cell), Delete/Backspace to remove, and a right-click image menu. Nested tables
    get resize handles (the outer-right edge clamped to the cell) and a right-click menu that targets the
    innermost table.

### Changed
- **HTML table export/import fidelity.** Table cells now export their full block content (nested tables,
  block images, multiple paragraphs) and import it back as blocks (previously cells were parsed as inline
  text only, so nested tables were dropped on load). Per-column widths round-trip via a `<colgroup>`.
- The editor surface fills the scroll viewport (`RichEditorView`), so clicking — or drawing a table — in
  the empty area below short content works.
- **Document format**: multi-block / non-paragraph cells serialize as a `Type:"Cell"` wrapper carrying a
  recursive `Blocks` list; a plain one-paragraph cell still serializes in the legacy single-paragraph form
  (with the cell background on it), so older readers keep loading these documents. See
  [`docs/DOCUMENT_FORMAT.md`](docs/DOCUMENT_FORMAT.md).

### Fixed
- HTML/`.htm` files failed to import (parsed as JSON → empty document); the importer now detects HTML.
- **Copy inside a table cell** captured the whole table (paste reproduced the entire table); a selection
  within a single cell now copies just the cell content.
- **Paste with the caret in a cell** landed after the table instead of in the cell; multi-block paste now
  splits the caret paragraph and inserts at the caret (in cells and at the top level alike).
- **Right-click inside a cell** showed only the table-structure menu; it now shows the same text menu as a
  top-level paragraph, with row/column/merge operations under a "Table" submenu.

## [0.7.1] - 2026-06-18

A patch release: bug fixes (mostly fallout from the 0.7.0 points migration) and idle/input hot-path
allocation cleanups. No public API or document-format changes.

### Fixed
- **HTML import font size**: text without an explicit `font-size` (notably every table cell, and
  inline-wrapped top-level text like a bare `<span>`) was imported at a stale **14pt** — a leftover from
  the px-era default before the points migration — instead of the **10pt** body default, so a pasted
  table read larger than the surrounding text. It now matches the rest of the document at 10pt.
- **RTF round-trip dropped astral characters** (emoji and other non-BMP text): the writer emits a
  surrogate pair as two `\u` units, but the reader decoded each via `ConvertFromUtf32`, which throws on a
  lone surrogate and silently dropped the character. The reader now appends each `\u` as a raw UTF-16
  code unit so the halves recombine.
- **Inline-image serialization** no longer risks a `NaN` width/height reaching `System.Text.Json` (which
  rejects raw `NaN`): inline images now go through the same `NaN → null` guard as block images and read
  back at the default size.
- **Accessibility `IValueProvider.SetValue`** preserved no line breaks — a multi-line value collapsed
  into one paragraph. Each line is now its own paragraph, round-tripping with `GetPlainText`.
- **`Ctrl+Delete`/`Ctrl+Backspace` (delete word)** no longer pushes an empty undo checkpoint when there
  is nothing to delete at a paragraph boundary.

### Performance
- The blinking text caret no longer allocates a `Pen` every repaint (cached, rebuilt only when
  `CaretBrush` changes), matching the other render pens.
- Drawing the selection highlight finds both selection endpoints in a single pass instead of two
  `IndexOf` scans of the paragraph list (runs every render frame a selection exists — once per visible
  page in page view).
- `GetStatus` (status-bar char/word/line/column, recomputed on every caret move) walks the inlines
  directly instead of building a per-paragraph string, removing the per-keystroke string allocations on
  large documents.
- Cursor hover detects the table-select border in one document walk instead of two (it previously called
  `GetBlockAtPoint` and then re-walked via `GetTableRect`).

## [0.7.0] - 2026-06-18

The first release to **drop the pre-release suffix** (alpha/beta) — on the 0.x line the API may still
evolve before 1.0, but the editor is feature-complete and usable for general work. Headlines: a
**breaking** switch to point-based font sizes, proportional line spacing, bullet/number marker styles,
RTF export, a SemVer document-format version (`"1.0"`), and a reworked, combo-consistent toolbar.

### Added
- **Bullet and number list styles** (`Paragraph.ListMarker` / `RichEditor.SetListStyle(ListMarkerStyle)`):
  bullets can be a disc (•), circle (◦), square (▪) or dash (–), and numbered lists can use `1.`, `1)`,
  `a)`, `A)` or `i)`. Each list button on the toolbar gains a ▾ dropdown to pick the marker, and the
  right-click List menu adds Bullet Style / Number Style submenus. Round-trips through JSON; HTML maps to
  the closest `list-style-type` and RTF emits the literal marker (the `)` suffix and dash bullet have no
  equivalent there — lossy by design). The bullet/numbered-list toolbar buttons also get vector icons.
- **Proportional line spacing** (`Paragraph.LineSpacing` / `RichEditor.SetLineSpacing(double)`): line
  spacing as a multiple of the natural single-line height (1.0 = single, 1.5 = 1.5 lines, 2.0 = double —
  i.e. HWP's % ÷ 100 or Word's "Multiple"), which **scales with font size**. The toolbar's line-spacing
  dropdown now shows HWP-style percentages (100–300%). The existing `Paragraph.LineHeight` is retained as
  an absolute-pixel ("exactly") value; `LineSpacing` takes priority when both are set. Round-trips through
  JSON. (Also corrects `LineHeight`'s XML doc, which described a multiplier the field never implemented.)
- **RTF export** (`RichEditor.ToRtf()` / `RtfDocumentFormatter.Write`), making RTF symmetric with the
  existing import: the document saves as Rich Text Format readable by Word, WordPad, LibreOffice, and
  HWP. Covers paragraphs, runs (bold/italic/underline/strike, size, colour, font family), alignment and
  indent, headings (exported at their displayed size/weight), lists (as markers), tables, and embedded
  PNG/JPEG images; non-ASCII text is emitted as `\u` escapes so the output is code-page independent.
- **`RichEditor.LoadRtf(string)`** loads a document from RTF, and the bundled `RichEditorView`'s
  Export/Import buttons now offer `.rtf` alongside JSON/`.flow`/HTML (import sniffs the `{\rtf` header).
  Round-trip (write → parse) preserves text, character formatting, colour, tables, images, and Unicode.
- **More paragraph styles**: the paragraph-style dropdown now offers **Heading 1–6** (was 1–3), and a
  new **Quote** toggle (`RichEditor.ToggleQuote()`) applies blockquote styling, available in the
  right-click List submenu. `CaretFormat` gains a `Quote` flag so hosts can reflect the quote state.
- **Justify alignment**: text can now be justified (both edges flush) via the toolbar alignment
  dropdown and the right-click Alignment submenu. Round-trips through JSON, HTML (`text-align:justify`),
  and RTF (`\qj`). A real-Skia render test confirms Avalonia stretches non-last lines to the margin.

### Changed
- **Document format version is now a SemVer string, starting at `"1.0"`** (was an incrementing integer,
  last `2`). It marks the stable baseline (image pool + pt font sizes + proportional line spacing) and is
  tracked independently of the NuGet package version. The reader accepts both the new string and the
  legacy integer forms, so older files still load. The `.flow` package now also carries a `meta.json`
  container marker (`{"format":"flow","version":"1.0"}`) so the container layout can version separately;
  readers tolerate its absence. `DocumentSerializer.CurrentSchemaVersion` changes type `int` → `string`.
- **BREAKING — font sizes are now points (pt), not pixels.** `Run.FontSize`, `RichEditor.DefaultFontSize`,
  `CaretFormat.FontSize`, and the JSON/`.flow`/HTML/RTF serializers all carry **pt**; the value is
  converted to device-independent pixels (×4/3 at 96 DPI) only at the render boundary. The body default
  is now **10pt** (was 14px) and the toolbar size list is in pt (8–72). Headings render at a pt ladder
  (h1–h6 = 20/16/14/12/11/10). No runtime migration — old px-valued files are simply reinterpreted as pt
  (and appear ~33% larger); the document-format version (see above) marks the pt baseline. See
  `docs/DOCUMENT_FORMAT.md` (`FontSize` field + schema notes).
- **Image context menu**: the size presets (Original / 1/2 / 1/3 / 1/4) now live in a single **Size**
  submenu instead of cluttering the top level, and the fractions now scale the **current displayed
  size** (so they compound) rather than always restarting from the natural size. "Original" still
  resets to the natural size. Applies to both block and inline images.
- **Left-clicking a block image now selects it** (blue border), matching right-click and inline-image
  behaviour, so it can be deleted with Delete/Backspace without first opening the context menu.
- **Toolbar UI refresh**: the line-spacing control and the bullet/numbered-list controls are now
  combo-style bordered boxes — `[icon | current value/marker | ▾ menu]` — matching the other combos in
  border, height (28px) and dropdown placement (menus open below the box like a ComboBox). The line-spacing
  box adds an editable `%` field (type a value, or step ±10% with ▲▼); the list boxes show the caret
  paragraph's current marker live and dim it when the list is inactive. Built-in vector icons are larger
  (16→20px) with lighter strokes, and the rarely-used Format Painter toolbar button was removed (the
  `RichEditor.StartFormatPainter()` API is unchanged). `CaretFormat` gains `LineSpacing` and `ListMarker`
  fields so the toolbar can reflect the caret paragraph's spacing and list marker.

### Fixed
- **Caret and selection geometry at large font sizes / line spacing.** The caret no longer drops below
  (or rises above) the glyph on lines expanded by line spacing — it now centres within the line box, the
  way Avalonia positions the text (inline-image lines still baseline-align). And changing the font size of
  a selection now updates the highlight in the same frame instead of a frame late (`ApplyStyleToSelection`
  was invalidating only the visual, not the measure, leaving the layout stale until the next interaction).

## [0.6.0-beta] - 2026-06-16

First **beta**. The public API is stabilizing (the whole surface is tracked by the PublicAPI analyzer;
this release promotes `TextRange.GetRichInlines`), and the geometry-worker unification — render, measure,
hit-testing, and pagination now derive every block's position/height/layout from one shared source —
closes the last structural drift-risk. Headlines: rich-HTML copy export, a heading-formatting data-loss
fix, live (no-snap) table resize, and image-decode hardening. The remaining gates before `1.0` are
verification depth (render pixel tests, cross-platform functional checks, large-document performance),
not features.

### Added
- **Copy now exports rich HTML.** Copying a selection puts Windows `CF_HTML` ("HTML Format") on the
  clipboard alongside the plain text, so pasting into Word, browsers, or other rich editors preserves
  formatting — making copy/paste symmetric with the existing HTML *import*. The HTML is built from a
  trimmed sub-document that keeps paragraph properties (lists, headings, alignment, indent), tables, and
  inline images, so bullets/numbers, headings, table grids, and pasted-back pictures survive.
  For maximum consumer compatibility the markup uses double-quoted attributes, quoted font-family names,
  `pt` font sizes, `<s>`/`<u>` tags, and explicit `list-style-type`. Note: Word and HWP honour different
  subsets of clipboard CSS, so exact font/size/colour fidelity varies by target app — a documented limit.

### Changed
- **`GetPlainText()` and copied plain text now use the platform newline** (CRLF on Windows) instead of a
  bare `\n`, so extracted/copied text shows real line breaks in files and native text controls rather
  than running together on one line. Soft line breaks inside a paragraph are normalized too.
- **List markers follow the item's own text style.** Bullets/numbers now take the first run's font
  size, family, weight, and colour instead of a fixed 14 px black default, so a heading or coloured
  list item gets a matching marker.
- **Page-outline view uses thinner grey margins.** The desk gap above/between pages and on the sides
  shrank from 24 px to ~2 pt (`PageGap`), so pages sit close together with just a sliver of desk instead
  of a wide grey band; the fit-to-width side margin now follows the same constant.
- **Headings are a render-time style, not baked into runs.** Setting a heading level now styles the
  paragraph (larger + bold) at layout time and leaves each run's own font size untouched, so toggling a
  heading on and back to body text no longer overwrites manually-set sizes. (`GetCaretFormat` / the
  toolbar report a heading run's underlying size, not the displayed heading size.)

### Fixed
- **Heading toggle no longer loses formatting**: applying a heading and switching back to body text used
  to flatten every run to 14 px / normal weight, discarding manually-set sizes — see the render-time
  heading change above.
- **A decode-failing image is no longer dropped on save.** When a picture's encoded bytes can't be
  decoded on this platform, the bytes are now kept (the format may decode elsewhere) instead of being
  cleared on first render, so a later save still round-trips the image. The decode just isn't retried.
- **Table/cell resize is now live.** Dragging a column or row border (or a cell handle) resizes the
  table continuously during the drag instead of snapping to the new size only after the mouse stops.
- **`InsertHtml` honours `IsReadOnly`** (no-ops on a read-only editor), matching the other mutating commands.
- `GetPlainText()` no longer drops a leading blank line (an empty first paragraph now contributes its
  separator).
- Pasted text with `\r\n` line endings no longer leaves stray `\r` characters in runs (normalized to
  the model's `\n` on insert).
- HTML export now escapes `"`/`<`/`>`/`&` in `NavigateUri` and `FontFamily` attribute values, so a
  quote in a URL or font name can't break the emitted (double-quoted) markup.
- `TableBlock.InsertColumn` keeps column widths aligned with columns when the width list was shorter
  than the column count; JSON table load pads jagged/short rows so the grid stays rectangular.

### Performance
- Caret moves no longer re-hash every paragraph: `MeasureOverride` trusts the layout cache when no edit
  is pending, and drag-selection hit-testing trusts it too (previously each mouse-move/arrow-key
  re-fingerprinted the whole document).
- `GetStatus()` computes character/word/line/column in a single pass without building a whole-document
  string or a `string.Split` array.
- Find/Replace stops at the first qualifying match instead of materializing every match in the document.
- Table geometry is reused across page-view passes (same column widths and measured row heights at a
  different vertical offset no longer re-measure every cell).
- **Adjacent same-format runs coalesce** after merges, deletes, and style toggles, so the run list no
  longer fragments over an editing session (cheaper layout fingerprinting, less memory).
- **`TextPointer.CompareTo`** compares two positions in a single early-exiting document pass (was two
  full traversals per comparison).
- **One geometry source**: render, measure, hit-testing, and pagination now all derive each block's
  top/height/layout from a single shared pass (`BlockExtent`) instead of duplicating the per-block height
  math, eliminating a class of caret / hit-test / page-break drift bugs.

### Accessibility
- The automation peer now reports when the editor's read-only state toggles. (Caret/selection exposure
  still isn't possible — Avalonia's public automation model has no `ITextProvider`.)

## [0.5.0-alpha] - 2026-06-14

A self-contained `RichEditorView` (built-in page/zoom/file-action toolbar + status bar), a Word-style
table-size picker in the context menu, font-combo and context-menu font fixes, and idle-render
performance work — bundled with the page-layout redesign.

### Added
- **`RichEditorView` is now a complete drop-in view**: its toolbar carries built-in page controls
  (paper size, orientation, page outline) and a zoom combo, plus a bottom **status bar** (character/word
  counts, caret line/column, page count, image-limit warning). Toggle via `ShowStatusBar` /
  `ShowFileActions`.
- **`FitToWidth`** (default on) auto-scales the document to fill the viewport width — no horizontal
  scrollbar — recomputing on resize and paper/orientation/outline changes. An explicit `ZoomFactor`
  (or Ctrl+wheel / Ctrl+`+`/`-`) turns it off; Ctrl+`0` restores fit.
- **Built-in Export / Import / Print toolbar buttons.** Export/Import use the platform file picker
  (JSON / `.flow` / HTML); Print is delegated to the host via the new **`PrintRequested`** event, so the
  library keeps no platform print dependency. New `RichEditorIcon.Export` / `Import` / `Print` icon
  slots with built-in vector glyphs.
- **Selectable paper size** — `PageSize` (`RichEditorPageSize`: `Continuous`, `A4`, `A3`, `A5`, `B4`,
  `B5`, `Letter`, `Legal`, `Tabloid`) fixes the text-column width to the chosen sheet's content width;
  `Continuous` reflows to the control width as before. B4/B5 use the JIS series.
- **`PageOrientation`** (`Portrait`/`Landscape`) swaps the paper's width and height across the editor
  view, print, and PDF.
- **`ShowPageBoundaries`** — for a concrete paper size, toggles between the full Word-style page stack
  (grey desk, paper sheets, margins) and a lighter centered fixed-width column that flows continuously
  with a faint dashed separator and a small whitespace gap at each page boundary.
- **`GetPaperPixelSize()`** returns the current paper's pixel size at 96 DPI (orientation-aware), for
  host fit-to-width and print math.

### Changed
- **Page layout redesign**: the single `PageView` bool is replaced by the orthogonal `PageSize` +
  `ShowPageBoundaries` (+ `PageOrientation`). The default is now **A4 with boundaries** (was the
  continuous layout). Hosts that want the old continuous behaviour set `PageSize = Continuous`.
- Print/PDF now follow the selected paper size and orientation (`Continuous` falls back to A4).
- **Package file extension `.ardx` → `.flow`** (a shorter, more memorable name evoking the
  `FlowDocument` model; the ZIP package format itself is unchanged, and the stream-based
  `DocumentPackage` / `SavePackageAsync` API is untouched).
- **`RichEditorView` defaults** to A4 + no page outline + fit-to-width (a bare flowing column).
- **Font-family combo** now renders each font name in its own typeface (in both the dropdown and the
  selected display), scoped to the combo so the rest of the toolbar is unaffected.
- **Context-menu "Insert Table"** is now a drag-to-size grid picker (matching the toolbar), replacing
  the fixed 2×2 item.
- **Performance**: passes that cannot have changed content (caret blink, scroll, pointer hover) reuse
  the cached paragraph and table layouts without re-hashing every paragraph's text, and stale cache
  entries for deleted paragraphs/tables are pruned — removing full-document work from the idle blink
  and from mouse-move hit-testing.

### Removed
- **`PageView`** (property + `PageViewProperty`). Replaced by `PageSize`/`ShowPageBoundaries`.

### Fixed
- Page-view hit-testing used a hardcoded A4 page height, so clicks/caret landed wrong for non-A4
  paper sizes; it now uses the selected paper's height.
- The right-click context menu now uses a stable UI font instead of inheriting (and drifting with)
  the editor's selected font.

## [0.4.0-alpha] - 2026-06-14

Clipboard interop (Word/HWP RTF, async HTML) and a round of editor UX fixes.

### Added
- **RTF clipboard paste** (`RtfDocumentFormatter`): pasting from Word or the Korean HWP now uses
  their "Rich Text Format" — tried before CF_HTML because RTF embeds image bytes inline (Word's
  CF_HTML only references temp files that may be gone). Parses paragraphs, bold/italic/underline/
  strike, font size, foreground colour (CJK text via the document `\ansicpg` code page), embedded
  PNG/JPEG images, simple tables (with source column widths from `\cellx`), and flattens nested
  tables / text boxes so their text isn't lost. Zero external dependencies. Browsers don't put RTF
  on the clipboard, so HTML paste is unchanged.
- **`HtmlDocumentFormatter.ParseHtmlAsync` / `RichEditor.LoadHtmlAsync`**: parse HTML while
  downloading remote (`http`) images concurrently off the UI thread, so a slow network no longer
  freezes the UI when pasting web content. The model is still built on the calling thread (Avalonia
  objects are thread-affine). Rich paste now uses this path; the synchronous `ParseHtml` keeps its
  budgeted inline download for sync callers.

### Changed
- Inserting a table fills the document width with equal columns (was a fixed 100 px each); inserting
  an image larger than the document width scales it down to fit (aspect ratio kept, bytes intact).
- After inserting a table/image/divider the caret moves into it (a table's first cell) or just after
  it, the editor refocuses, and the block scrolls into view — no click needed to see it.
- Selecting a whole table now shows an accent frame + fill, and hovering its outer left/top border
  shows a move cursor to signal it's selectable.

### Fixed
- Dragging a table's row/column border to resize no longer hitches when the caret is outside the
  table (the resize now re-measures the content height mid-drag).
- The bundled `RichEditorView` no longer clips the document's left/top edge, and reserves a right
  gutter so a full-width table/image's resize handle isn't hidden under the scrollbar.

## [0.3.0-alpha] - 2026-06-13

Toolbar polish, a bundled-view zoom, and host-injectable toolbar items.

### Added
- **`RichEditorView.ZoomFactor`** (1.0 = 100%, clamped 0.2–5.0): visual zoom for the document
  area only — the toolbar never scales. In page view the page scales to the zoom; in the
  continuous layout the editor reflows to the zoomed width.
- **`RichEditorToolbar.LeadingItems` / `TrailingItems`**: host controls (e.g. app-shell
  save/open/zoom buttons) injected before/after the formatting buttons in the same wrapping
  strip, so the whole toolbar stays one row that wraps together when narrow.
- **Built-in vector toolbar icons**: the toolbar's default glyphs are now hand-drawn vector
  paths (still zero icon dependencies). A host `RichEditorIcons.Provider` still overrides them.

### Changed
- The toolbar **wraps to additional rows** when the host is narrower than the strip, instead of
  showing a horizontal scrollbar.
- Undo/redo moved to the **start** of the toolbar (quick-access convention).
- `RichEditorView` anchors a short document to the **top** of the scroller (was vertically
  centered) and enables **horizontal scrolling in page view** so a zoomed-in page isn't clipped.

### Fixed
- `SavePackageAsync` / `ToJsonAsync` threw "the calling thread cannot access this object" for
  documents with colored text: the DTO (which reads thread-affine brush colors) is now built on
  the calling thread, with only JSON/zip writing offloaded (issue #1).

## [0.2.0-alpha] - 2026-06-13

Second pre-release: page layout, print/PDF output, the library toolbar/localization layer,
the `.ardx` package format, and a large editing-behaviour audit. First version published to NuGet.

### Added (page layout & print, 2026-06-12)
- **Word-style page view**: the `PageView` styled property (default `false` — existing hosts are
  unaffected) renders the document as a stack of A4 pages on a grey desk, breaking content at
  line boundaries; paragraphs straddling a page boundary continue on the next page. Editing,
  hit-testing, IME and selection all work across pages.
- **Print rendering**: `GetPrintPageCount()` and `RenderPrintPage(pageIndex, dpi = 96)` render
  one A4 page to a bitmap (300 DPI = print quality) with editing chrome (caret, selection,
  resize handles) stripped. Printing paginates even when `PageView` is off.
- **PDF export**: `SavePdf(Stream, dpi = 300)` writes a raster PDF (one image per page,
  Flate-compressed, no external dependencies). Text is not selectable in the output —
  full-fidelity for print/archive; vector PDF is a possible future addition.
- The demo gains a "Pages" view toggle and a print-preview window with printer selection,
  print (Windows, `System.Drawing.Printing` — demo-side only), and save-as-PDF.

### Fixed
- Tables with a custom bottom margin rendered with a hardcoded 10px gap (measure/hit-testing
  already honored `MarginBottom`; the render pass now matches).

### Fixed (2026-06-12 audit sweep)
- Partial formatting/deletion inside a styled run no longer drops the font family and highlight
  on the tail half (run split now clones every field).
- Copy no longer crashes the process when another application holds the clipboard open.
- Clicks on empty space below ~2,000px of content now place the caret (hit-test fill covered a
  fixed height instead of the control bounds).
- "Clear formatting" also resets font family and highlight.
- Pasting HTML with remote images no longer freezes the UI for 5s per image (shared HttpClient
  plus a 5-second total budget per paste; over-budget images are skipped).
- Backspace/Delete/arrows treat emoji (surrogate pairs) as one character instead of leaving a
  broken half behind.
- Deleting a selection that spans table cells keeps the cell structure (text no longer migrates
  across the grid).
- Mutating public APIs (`InsertText`, paste, formatting commands) consistently no-op when
  `IsReadOnly` is set.
- Tab-indented plain text no longer pastes as a bogus table (tighter TSV grid heuristic).

### Changed (editing behaviour)
- **Formatting toggles without a selection are now Word-style**: a caret inside a word styles
  that word; at an empty position the toggle becomes a *pending format* applied to the next
  typed text (previously the whole paragraph was styled). The pending state shows in
  `GetCaretFormat()` and clears on any caret move.
- Backspace/Delete runs coalesce into one undo checkpoint per run (like typing), removing the
  per-keypress full-document clone hitch on large documents.

### Added (editing)
- **Shift+Enter** inserts a soft line break (no paragraph split).
- **Ctrl+Shift+V** pastes as plain text (skips rich/HTML/image formats and the TSV-table heuristic).
- **URL auto-link**: typing a space after `http(s)://…` turns the URL into a hyperlink
  (the space stays unlinked).
- **`AllowLocalFileImages`** styled property (default `true`): when `false`, `file://` image
  sources in ingested HTML are skipped instead of read from disk — closes the path by which
  untrusted HTML pulls local files into the document. `HtmlDocumentFormatter.ParseHtml` gains a
  matching optional parameter.

### Added
- **`RichEditorToolbar`** (N3.6 layer ②): optional formatting toolbar driven by a single
  `Target` property — calls the editor's public commands, reflects the caret's formatting
  (B/I/U/S, lists, font family/size, heading, alignment, undo/redo), and follows the editor's
  feature flags (`AllowImages`/`AllowTables` hide insert buttons; `IsReadOnly` hides the strip).
  Includes color-palette and table-size-grid flyouts promoted from the demo.
- **`RichEditorView`** (N3.6 layer ③): one-line drop-in bundling editor + toolbar + scroller,
  pre-wired. Reach `Editor`/`Toolbar` for everything else.
- **`RichEditorLocalization`**: key-based UI strings for the built-in chrome (context menus,
  toolbar, dialogs). Korean and English ship in-box and follow the OS UI language; hosts can
  add or override languages at runtime via `Register()` (per-key merge, English fallback).
  AOT-safe (plain dictionaries, no satellite assemblies).

### Added (editing)
- **HWP-style "Inline with text" (글자처럼 취급) toggle** on the image context menu: a block image
  can be demoted to an inline image that flows with the text as a single character, and an inline
  image promoted back to a block (disabled inside table cells, which cannot host blocks). Bytes,
  mime type and display size survive the round trip; both directions are undoable.

### Added (file format)
- **`.ardx` package format**: a ZIP container with `document.json` plus raw image entries keyed by
  content hash (stored uncompressed — the win over plain JSON is dropping the ~33% base64
  overhead). New APIs: `RichEditor.SavePackageAsync(Stream)` / `LoadPackageAsync(Stream)`
  (snapshot + background, like the JSON async pair) and `DocumentPackage.Save/Load`. The JSON
  string contract is unchanged.

### Changed
- **JSON schema v2 — image pool deduplication**: identical images (same encoded bytes) are now
  stored once in a document-level pool keyed by SHA-256 and referenced from blocks, instead of
  inline base64 per image. Documents that repeat a logo/screenshot shrink accordingly, and loading
  shares a single byte array per pooled image in memory. v1 documents (inline base64) still load.
- **Font pickers list the installed system fonts** by default (`FontFamilyChoices` empty =
  system list, sorted and localized by the OS UI language — e.g. "맑은 고딕" on Korean Windows);
  assigning a non-empty list still curates as before.
- **Default font is the OS UI font** (Windows message font via `SystemParametersInfo`,
  e.g. Malgun Gothic on Korean Windows) instead of Avalonia's app font; non-Windows platforms
  keep `FontFamily.Default`. The toolbar's font combo shows the effective default as placeholder
  text when the text at the caret carries no explicit font.
- **Image storage model (N6-2)**: images now keep their original encoded bytes
  (`ImageBlock.RawBytes`/`InlineImage.RawBytes` + `MimeType`); the `Bitmap` is a lazy render cache.
  Saving no longer re-encodes to PNG (a pasted ~80KB JPEG stays ~80KB instead of ballooning),
  JSON/HTML export embed the original format, and opening a document defers all image decoding
  to first render. Drag-handle resizes only change Width/Height (no generation loss).
  Legacy documents (no `MimeType` field) still load, treated as PNG.

### Added
- `RichEditor.InsertImageBytes(byte[])` — insert an image from its encoded bytes, preserving the
  original format. Preferred over `InsertImage(Bitmap)` when bytes are available.
- Image context menu: 1/2, 1/3, 1/4 scale presets (relative to natural size; display size only,
  no re-encoding).
- `RichEditor.ToJsonAsync()` / `LoadJsonAsync()` — JSON save/load on a background thread (N6-3).
  `ToJsonAsync` snapshots the document first, so edits made during serialization can't tear the
  output. The synchronous `ToJson`/`LoadJson` remain unchanged.
- **Block margins**: `MarginTop`/`MarginBottom` moved up to `Block`, so images, tables, and
  dividers now have adjustable vertical spacing (previously a fixed 10px gap); paragraphs gain
  `MarginRight` (narrows the wrap width — paragraph-only, since nothing flows around blocks),
  and the left margin reuses the existing `Indent`. A right-click "Margin" submenu offers per-side
  presets. Documents saved before these fields existed load with the historical fixed spacing.
- **Pluggable chrome icons**: `RichEditorIcons.Provider` lets a host swap the built-in text glyphs
  on the toolbar and context menus for any icon library (e.g. FluentIcons.Avalonia), keyed by the
  `RichEditorIcon` slot enum (41 slots). The library still ships no icon assets; a null provider
  (or null per slot) keeps the lightweight built-in glyphs. The demo app maps all slots to
  Fluent UI System Icons as a reference.
- **Soft image-count limit (N6-6)**: `MaxRecommendedImages` styled property (default 50, ≤0
  disables) and the edge-triggered `RecommendedImageLimitExceeded` event let hosts warn the user
  when a document grows past the smooth-editing range measured in benchmarks; editing is never
  blocked. `GetImageCount()` reports the current count (block + inline + table-cell images).

## [0.1.0-alpha] - 2026-06-10

First public pre-release. The control is feature-complete for everyday rich-text
editing on Windows; the public API may still change before `1.0`.

### Added
- **Rich text editing** from scratch on Avalonia's `TextLayout` engine (no PTS/unmanaged dependency):
  rendering, layout, hit-testing, selection, caret, and IME all implemented directly.
- **Inline formatting**: bold / italic / underline / strikethrough, font family & size,
  foreground & highlight colors, hyperlinks (hover cursor + click to open).
- **Paragraphs** with alignment, line spacing, indentation, headings (h1–h6), and
  bullet / numbered lists.
- **Tables** with cell merge (colspan/rowspan), column & row resize, and Tab cell navigation.
- **Images**: inline icons and block images (insert, resize, replace, save).
- **Clipboard**: internal rich copy/paste (structure-preserving), external HTML paste,
  image paste/drag-drop, and Excel/TSV table paste.
- **HTML and JSON** import/export (round-trippable). JSON documents now carry a
  `"version"` schema field (legacy documents without it load as version 1).
- **Find / replace**, **undo / redo** (with typing coalescing), and per-object
  right-click context menus.
- **Korean/CJK IME** composition with inline preedit.
- **Editor modes**: `ReadOnly` / `Basic` / `Full` presets plus feature flags
  (`AllowImages`, `AllowTables`, `AllowRichPaste`, `AllowFindReplace`).
- **Public API**: `RichEditor` control with `ToHtml`/`LoadHtml`, `ToJson`/`LoadJson`,
  `Clear`, `CanUndo`/`CanRedo`, `TextChanged`/`SelectionChanged`/`DocumentChanged` events,
  and styled properties (`SelectionBrush`, `CaretBrush`, `DefaultFontFamily`, `DefaultFontSize`).
- **Accessibility**: `RichEditorAutomationPeer` (IValueProvider) exposing document plain text.
- **Packaging**: NuGet package with XML docs, symbol package (snupkg), SourceLink,
  MIT license, and bundled README.

### Known limitations
- Windows-first; macOS/Linux are best-effort (CI builds & tests pass on all three).
- Word images exported as VML (not standard `<img>`) are not imported.
- Precise pagination / PDF printing is not implemented (browser print fallback only).

[Unreleased]: https://github.com/centwon/AvaloniaRichEditor/compare/v1.4.1...HEAD
[1.4.1]: https://github.com/centwon/AvaloniaRichEditor/compare/v1.4.0...v1.4.1
[1.4.0]: https://github.com/centwon/AvaloniaRichEditor/compare/v1.3.0...v1.4.0
[1.3.0]: https://github.com/centwon/AvaloniaRichEditor/compare/v1.2.1...v1.3.0
[1.2.1]: https://github.com/centwon/AvaloniaRichEditor/compare/v1.2.0...v1.2.1
[1.2.0]: https://github.com/centwon/AvaloniaRichEditor/compare/v1.1.0...v1.2.0
[1.1.0]: https://github.com/centwon/AvaloniaRichEditor/compare/v1.0.0...v1.1.0
[1.0.0]: https://github.com/centwon/AvaloniaRichEditor/compare/v0.9.0...v1.0.0
[0.9.0]: https://github.com/centwon/AvaloniaRichEditor/compare/v0.8.0...v0.9.0
[0.8.0]: https://github.com/centwon/AvaloniaRichEditor/compare/v0.7.1...v0.8.0
[0.7.1]: https://github.com/centwon/AvaloniaRichEditor/compare/v0.7.0...v0.7.1
[0.7.0]: https://github.com/centwon/AvaloniaRichEditor/compare/v0.6.0-beta...v0.7.0
[0.6.0-beta]: https://github.com/centwon/AvaloniaRichEditor/compare/v0.5.0-alpha...v0.6.0-beta
[0.5.0-alpha]: https://github.com/centwon/AvaloniaRichEditor/compare/v0.4.0-alpha...v0.5.0-alpha
[0.4.0-alpha]: https://github.com/centwon/AvaloniaRichEditor/compare/v0.3.0-alpha...v0.4.0-alpha
[0.3.0-alpha]: https://github.com/centwon/AvaloniaRichEditor/compare/v0.2.0-alpha...v0.3.0-alpha
[0.2.0-alpha]: https://github.com/centwon/AvaloniaRichEditor/compare/v0.1.0-alpha...v0.2.0-alpha
[0.1.0-alpha]: https://github.com/centwon/AvaloniaRichEditor/releases/tag/v0.1.0-alpha

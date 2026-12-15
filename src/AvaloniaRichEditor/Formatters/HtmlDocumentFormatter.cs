using HtmlAgilityPack;
using System.Collections.Generic;
using System.Linq;
using AvaloniaRichEditor.Documents;
using Avalonia.Media;
using System;
using System.Text;

namespace AvaloniaRichEditor.Formatters
{
    /// <summary>Converts between <see cref="FlowDocument"/> and HTML.
    /// Supports full round-trip for bold/italic/underline/strikethrough, colors, sizes, alignment,
    /// headings, lists, tables (with cell merge, per-cell background, nested tables), images,
    /// hyperlinks, and horizontal rules.
    /// <para>HTML has no inline table, so an <see cref="InlineTable"/> is emitted as a
    /// <c>&lt;table&gt;</c> carrying a <c>data-are-inline</c> marker; this parser reads that back onto the
    /// text line, while HTML from other applications keeps producing a block-level
    /// <see cref="TableBlock"/>.</para></summary>
    public static class HtmlDocumentFormatter
    {
        // Tags that introduce/contain block-level structure. Their presence means we must
        // recurse rather than flatten a container's whole subtree into one paragraph.
        private static readonly HashSet<string> BlockOrMedia = new(StringComparer.OrdinalIgnoreCase)
        {
            "div","p","table","ul","ol","li","img","h1","h2","h3","h4","h5","h6",
            "section","article","figure","figcaption","header","footer","main","aside","tr","blockquote","hr","pre"
        };

        // Block-level leaf tags that map to their own Paragraph when they have no nested blocks.
        private static readonly HashSet<string> BlockLeaf = new(StringComparer.OrdinalIgnoreCase)
        {
            "p","h1","h2","h3","h4","h5","h6","li","blockquote","div","section","article",
            "figure","figcaption","header","footer","main","aside","pre","caption"
        };

        // Shared across all parses: a new HttpClient per <img> leaks sockets.
        private static readonly System.Net.Http.HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };
        private static readonly TimeSpan RemoteImageBudget = TimeSpan.FromSeconds(5);
        // Only the first this-many distinct remote pictures are fetched; the rest are skipped like a failed fetch. All are
        // requested at once, each up to MaxPictureBytes, and the pasted page chose how many: a page of a thousand <img>
        // was a thousand simultaneous downloads (2026-11-08).
        internal const int MaxRemoteImages = 64;
        // Per-parse flags (set from the parameters below); LoadImage is deeply nested, so these ride
        // on the thread instead of being threaded through every walker.
        [ThreadStatic] private static bool _blockLocalFileImages;
        // When set, files under %TEMP% still load while local files are blocked — the paste exemption (see ParseHtml).
        [ThreadStatic] private static bool _allowTempFileImages;
        // When set, remote (http) <img> sources are skipped entirely (no fetch) — the privacy opt-out
        // pasting HTML otherwise issues HTTP requests, e.g. to tracking pixels.
        [ThreadStatic] private static bool _blockRemoteImages;
        // When set (by ParseHtmlAsync), remote <img> bytes have already been fetched off the UI
        // thread; LoadImage reads them from here instead of blocking on a synchronous download.
        [ThreadStatic] private static System.Collections.Generic.Dictionary<string, byte[]?>? _prefetchedRemoteImages;
        // Per-parse memo for HasBlockOrMedia: Descendants().Any() per node is O(n²) on deep documents (Word/Docs
        // HTML nests hard); the memoized child recursion is O(n) total. As the WinUI control's.
        [ThreadStatic] private static System.Collections.Generic.Dictionary<HtmlNode, bool>? _blockOrMediaMemo;

        /// <summary>Parses an HTML string into a <see cref="FlowDocument"/>.
        /// When <paramref name="allowLocalFileImages"/> is false, <c>file://</c> image sources are
        /// skipped instead of read from disk (see <see cref="Controls.RichEditor.AllowLocalFileImages"/>) — EXCEPT files under
        /// the user's temp directory, which still load: Word and HWP clipboard HTML reference the pictures the copy itself
        /// just wrote there, and refusing them drops every image pasted from those applications. (The editor's own
        /// <see cref="Controls.RichEditor.LoadHtml"/> and <see cref="Controls.RichEditor.InsertHtml"/> do not take this exemption.)
        /// Remote (<c>http</c>) images are <b>not</b> loaded: this overload never performs network I/O,
        /// so it cannot stall the calling thread. Use <see cref="ParseHtmlAsync(string, bool, bool)"/> to fetch them.</summary>
        public static FlowDocument ParseHtml(string html, bool allowLocalFileImages = true, bool allowRemoteImages = true)
            => ParseHtml(html, allowLocalFileImages, allowRemoteImages, allowTempFileImages: true);

        // allowTempFileImages: whether files under %TEMP% still load when local files are blocked — the paste exemption,
        // as the WinUI control's (2026-11-09). The editor's LoadHtml/InsertHtml pass false.
        internal static FlowDocument ParseHtml(string html, bool allowLocalFileImages, bool allowRemoteImages, bool allowTempFileImages)
        {
            _blockLocalFileImages = !allowLocalFileImages;
            _allowTempFileImages = allowTempFileImages;
            _blockRemoteImages = !allowRemoteImages;
            _prefetchedRemoteImages = null; // no prefetch => remote images are skipped, never fetched here
            _blockOrMediaMemo = null; // fresh memo per parse
            var doc = LoadHtmlDoc(ref html);
            try { return BuildDocument(doc, html); }
            finally { _blockOrMediaMemo = null; } // don't retain the DOM past the parse
        }

        /// <summary>Same as <see cref="ParseHtml(string, bool, bool)"/> but downloads remote (<c>http</c>) images
        /// concurrently off the UI thread first, so a slow network can't freeze the UI while pasting
        /// web content. The document model is still built on the calling thread (Avalonia model
        /// objects are thread-affine), so await this from the UI thread.</summary>
        public static System.Threading.Tasks.Task<FlowDocument> ParseHtmlAsync(string html, bool allowLocalFileImages = true, bool allowRemoteImages = true)
            => ParseHtmlAsync(html, allowLocalFileImages, allowRemoteImages, allowTempFileImages: true);

        // See the synchronous overload for allowTempFileImages.
        internal static async System.Threading.Tasks.Task<FlowDocument> ParseHtmlAsync(string html, bool allowLocalFileImages, bool allowRemoteImages, bool allowTempFileImages)
        {
            var doc = LoadHtmlDoc(ref html);
            // Off-thread: network only — no model objects created here. Skip the network entirely when
            // remote images are opted out (privacy).
            var prefetched = allowRemoteImages
                ? await PrefetchRemoteImagesAsync(doc).ConfigureAwait(true)
                : new System.Collections.Generic.Dictionary<string, byte[]?>();
            // Back on the calling (UI) thread: build the model, reading the prefetched image bytes.
            _blockLocalFileImages = !allowLocalFileImages;
            _allowTempFileImages = allowTempFileImages;
            _blockRemoteImages = !allowRemoteImages;
            _prefetchedRemoteImages = prefetched;
            _blockOrMediaMemo = null; // fresh memo per parse
            try { return BuildDocument(doc, html); }
            finally { _prefetchedRemoteImages = null; _blockOrMediaMemo = null; }
        }

        // Excel's CF_HTML fragment markers can sit *inside* the <table>, so the extracted fragment
        // has orphan <tr>/<td> with no wrapping <table>. Wrap it so it's recognized.
        private static HtmlDocument LoadHtmlDoc(ref string html)
        {
            if (RxTr.IsMatch(html)
                && !RxTable.IsMatch(html))
                html = "<table>" + html + "</table>";
            // No id index: nothing here looks elements up by id, and keeping it makes removing a subtree walk that
            // subtree recursively (HtmlNode.RemoveAllIDforNode) — the very overflow CapDepth exists to prevent.
            var doc = new HtmlDocument { OptionUseIdAttribute = false };
            doc.LoadHtml(html);
            CapDepth(doc.DocumentNode);
            return doc;
        }

        // How deep the walkers below may recurse. They recurse once per DOM level, and 2,000 nested <div>s — 11 KB
        // of markup — overflowed the stack (measured, round 35): a StackOverflowException cannot be caught, so
        // one paste took the host application down. Far deeper than any real page, and also the bound on how
        // deeply imported tables nest (a table is three levels: table, tr, td), which the renderer recurses through too.
        internal const int MaxDomDepth = 128;

        // Anything deeper than MaxDomDepth is flattened to its text, in place. Walked with an explicit stack, since
        // the point is not to recurse; HtmlAgilityPack itself parses and enumerates such a tree without trouble.
        private static void CapDepth(HtmlNode root)
        {
            var stack = new Stack<(HtmlNode node, int depth)>();
            stack.Push((root, 0));
            while (stack.Count > 0)
            {
                var (node, depth) = stack.Pop();
                if (depth < MaxDomDepth)
                {
                    foreach (var child in node.ChildNodes) stack.Push((child, depth + 1));
                    continue;
                }
                // Text inside a <tr> or a <ul> is dropped by the table and list readers, so the flattening happens
                // at the nearest element that holds text — the cell or item around it — or it would be lost.
                while (node.ParentNode != null && node.Name.ToLowerInvariant() is "table" or "thead" or "tbody"
                       or "tfoot" or "tr" or "colgroup" or "ul" or "ol")
                    node = node.ParentNode;
                if (!node.HasChildNodes) continue;
                var text = new StringBuilder();
                var inner = new Stack<HtmlNode>();
                for (int i = node.ChildNodes.Count - 1; i >= 0; i--) inner.Push(node.ChildNodes[i]);
                while (inner.Count > 0)
                {
                    var n = inner.Pop();
                    if (n.NodeType == HtmlNodeType.Text) { text.Append(n.InnerText); continue; }
                    if (IsIgnored(n.Name)) continue;
                    for (int i = n.ChildNodes.Count - 1; i >= 0; i--) inner.Push(n.ChildNodes[i]);
                }
                node.RemoveAllChildren();
                node.AppendChild(node.OwnerDocument.CreateTextNode(text.ToString()));
            }
        }

        // Elements whose content is never document text.
        private static bool IsIgnored(string name) => name.ToLowerInvariant() is
            "#comment" or "script" or "style" or "head" or "meta" or "link" or "template" or "title";

        private static FlowDocument BuildDocument(HtmlDocument doc, string html)
        {
            var flowDoc = new FlowDocument();
            var root = doc.DocumentNode.Descendants("body").FirstOrDefault() ?? doc.DocumentNode;
            WalkBlocks(root, flowDoc);
            TableNesting.Flatten(flowDoc.Blocks, TableNesting.Max);

            if (flowDoc.Blocks.Count == 0)
            {
                // The fallback is for input that was never markup — a caller handing us plain text should
                // get that text, not an empty document. It must NOT fire for input that WAS markup and
                // simply had no content: our own export of an empty document is `<p style="…"></p>`, whose
                // walk yields no block, and dumping the source then put the editor's own tags on screen as
                // literal body text (save an empty document as HTML, reopen it, and there they were).
                // An element node anywhere is the discriminator: markup in, empty paragraph out.
                bool wasMarkup = root.Descendants().Any(n => n.NodeType == HtmlNodeType.Element);
                var p = new Paragraph();
                if (!wasMarkup) p.Inlines.Add(new Run { Text = Decode(html) });
                flowDoc.Blocks.Add(p);
            }
            // One run per source node fragments a line that the model would otherwise hold as one run —
            // an &nbsp;, an <a> that carries no formatting, the text of a table this parse flattened. The
            // export then welds those neighbours back into a single text node, so importing our own export
            // twice gave two different run lists for the same text.
            TextRange.CoalesceAll(flowDoc);
            // The reader writes every heading's bold and size onto its runs (HeadingSize, from the <h1>..<h6> it
            // came from), so the document is marked as carrying them: the editor must not convert it again —
            // that would re-bold heading text this library exported un-bolded (font-weight:normal).
            flowDoc.HeadingFormatsApplied = true;
            return flowDoc;
        }

        // Downloads every distinct remote <img src="http…"> concurrently, sharing one 5 s budget for
        // the whole batch. Failures/timeouts map to null (the image is skipped, the rest is kept).
        private static async System.Threading.Tasks.Task<System.Collections.Generic.Dictionary<string, byte[]?>> PrefetchRemoteImagesAsync(HtmlDocument doc)
        {
            var result = new System.Collections.Generic.Dictionary<string, byte[]?>();
            var urls = doc.DocumentNode.Descendants("img")
                .Select(n => Attr(n, "src"))
                .Where(s => s.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                         || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                .Distinct()
                .Take(MaxRemoteImages)
                .ToList();
            if (urls.Count == 0) return result;

            using var cts = new System.Threading.CancellationTokenSource(RemoteImageBudget);
            long totalDownloaded = 0;
            async System.Threading.Tasks.Task<(string, byte[]?)> Fetch(string url)
            {
                // Read up to the per-picture and aggregate bounds every other source has.
                try
                {
                    using var resp = await Http.GetAsync(url, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                    resp.EnsureSuccessStatusCode();
                    if (resp.Content.Headers.ContentLength > DocumentPackage.MaxPictureBytes) return (url, null);
                    using var body = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                    using var ms = new System.IO.MemoryStream();
                    var chunk = new byte[81920];
                    int n;
                    while ((n = await body.ReadAsync(chunk, cts.Token).ConfigureAwait(false)) > 0)
                    {
                        if (System.Threading.Interlocked.Add(ref totalDownloaded, n) > DocumentPackage.MaxPictureTotalBytes)
                            return (url, null);
                        ms.Write(chunk, 0, n);
                        if (ms.Length > DocumentPackage.MaxPictureBytes) return (url, null);
                    }
                    return (url, ms.ToArray());
                }
                catch (Exception ex) { RichEditorDiagnostics.Report(ex); return (url, null); }
            }
            foreach (var (url, bytes) in await System.Threading.Tasks.Task.WhenAll(urls.Select(Fetch)).ConfigureAwait(false))
                result[url] = bytes;
            return result;
        }

        // Recursively walks the DOM, emitting Paragraph/TableBlock/ImageBlock as it goes.
        // Consecutive inline siblings are accumulated into a single paragraph and flushed
        // whenever a block-level element is encountered.
        private static void WalkBlocks(HtmlNode node, FlowDocument flow, string? linkUri = null)
        {
            Paragraph? current = null;

            // A whitespace-only #text between inline siblings is a WORD SEPARATOR, not layout padding:
            // `<span>a</span> <span>b</span>` reads "a b" everywhere, and dropping it merged them ("ab").
            // MergeCells joins a covered cell's text with exactly that space, which is how a merged cell
            // lost a word boundary on the second HTML round trip.
            //
            // It is DEFERRED rather than appended on sight, and that distinction is the whole design: the
            // same whitespace before `</p>` is padding, which a browser drops — appending eagerly grew a
            // trailing space on every cycle, the "separator becomes content and accumulates" failure this
            // codebase has now hit several times.
            bool pendingSpace = false;
            void Flush()
            {
                if (current != null && current.Inlines.Count > 0) flow.Blocks.Add(current);
                current = null;
                pendingSpace = false; // never carries across a block boundary
            }

            // Call immediately before adding inline content, once that content is certain.
            void TakeSpace()
            {
                if (!pendingSpace) return;
                pendingSpace = false;
                if (current is { } p && p.Inlines.Count > 0 && p.Inlines[^1] is Run prev
                    && !string.IsNullOrEmpty(prev.Text)
                    && !prev.Text.EndsWith(" ", StringComparison.Ordinal)
                    && !prev.Text.EndsWith("\n", StringComparison.Ordinal))
                    p.Inlines.Add(new Run { Text = " " });
            }

            foreach (var child in node.ChildNodes)
            {
                string name = child.Name.ToLowerInvariant();

                // Propagate hyperlink context: an <a href> may wrap block-level content
                // (cards, headings, images). Children rendered as their own paragraphs must
                // still carry the link so the whole card is clickable.
                string? childLink = linkUri;
                if (name == "a")
                {
                    var href = Attr(child, "href");
                    if (!string.IsNullOrEmpty(href)) childLink = SafeHref(href);
                }
                bool hasLink = !string.IsNullOrEmpty(childLink);

                if (name == "table")
                {
                    var tbl = ParseTable(child);
                    // Our own export marks a table that was inline (see EmitTable): put it back on the text
                    // line instead of flushing the paragraph, following the same ladder as the small-icon
                    // <img> case — the pending paragraph, else the preceding one, else a new one.
                    if (tbl != null && Attr(child, "data-are-inline") == "1")
                    {
                        var it = new InlineTable { Table = tbl };
                        // `data-are-opens` says the table was the FIRST thing in its paragraph. There is
                        // then no earlier paragraph of its own to rejoin, and taking the preceding one
                        // merges two paragraphs and swallows it — and "a paragraph holding nothing but
                        // the table" is the ordinary shape of an inline table, so this is the common case.
                        bool opensParagraph = Attr(child, "data-are-opens") == "1";
                        if (current == null && !opensParagraph
                            && flow.Blocks.Count > 0 && flow.Blocks[flow.Blocks.Count - 1] is Paragraph lastPara)
                        {
                            // Reopen that paragraph as the pending one (Flush re-adds it): HTML parsers
                            // close a <p> when a <table> starts, so the text that followed the table
                            // arrives as a later sibling and has to land back on the same line.
                            flow.Blocks.RemoveAt(flow.Blocks.Count - 1);
                            current = lastPara;
                        }
                        current ??= new Paragraph();
                        TakeSpace();
                        current.Inlines.Add(it);
                        continue;
                    }
                    Flush();
                    if (tbl != null) flow.Blocks.Add(tbl);
                }
                else if (name == "img")
                {
                    var (bytes, bmp, w, h, alt) = LoadImage(child);
                    if (bmp != null && bytes != null)
                    {
                        if (Attr(child, "data-are-inline") == "1" || (Attr(child, "data-are-block") != "1" && w < IconMaxSize && h < IconMaxSize))
                        {
                            // Small icon/logo -> keep on a text line rather than its own block.
                            var icon = new InlineImage { Width = w, Height = h, AltText = alt };
                            icon.SetImageData(bytes, ImageMime.Detect(bytes), bmp);
                            TakeSpace();
                            // Same rule as an inline table: `data-are-opens` says the image began its own
                            // paragraph. A <p> holding nothing but an image is walked as a block (an <img>
                            // is block-or-media), so `current` is null by the time we get here, and
                            // rejoining the PRECEDING paragraph swallowed the image's line — on every
                            // second round trip a picture on its own line jumped up into the paragraph
                            // above it.
                            bool imgOpens = Attr(child, "data-are-opens") == "1";
                            if (current != null)
                                current.Inlines.Add(icon);                       // inline with pending text
                            else if (!imgOpens && flow.Blocks.Count > 0 && flow.Blocks[flow.Blocks.Count - 1] is Paragraph lastP)
                                lastP.Inlines.Add(icon);                          // join the preceding line (e.g. a title)
                            else
                            {
                                current = new Paragraph();
                                current.Inlines.Add(icon);
                            }
                        }
                        else
                        {
                            Flush();
                            var ib = new ImageBlock { Width = w, Height = h, AltText = alt };
                            ib.SetImageData(bytes, ImageMime.Detect(bytes), bmp);
                            flow.Blocks.Add(ib);
                        }
                    }
                }
                else if (name == "ul" || name == "ol")
                {
                    Flush();
                    ParseList(child, flow, name == "ol" ? ListKind.Ordered : ListKind.Bullet, 0, linkUri);
                }
                else if (name == "hr")
                {
                    Flush();
                    flow.Blocks.Add(new DividerBlock());
                }
                else if (name == "br")
                {
                    // A bare space before a <br/> is padding: it renders at the end of a line, invisibly.
                    // A space this library MEANT to keep there is written as &nbsp; (see EmitInline), so
                    // it arrives as content and never reaches this branch.
                    pendingSpace = false;
                    current ??= new Paragraph();
                    current.Inlines.Add(new Run { Text = "\n" });
                }
                else if (name == "#text")
                {
                    string t = Decode(child.InnerText);
                    if (!IsCollapsibleWhitespace(t))
                    {
                        TakeSpace();
                        current ??= new Paragraph();
                        current.Inlines.Add(new Run
                        {
                            Text = CollapseWhitespace(t),
                            NavigateUri = linkUri,
                            Foreground = hasLink ? Brushes.Blue : null
                        });
                    }
                    else if (current is { Inlines.Count: > 0 })
                    {
                        // Only between inline siblings: after a Flush() there is no pending paragraph, so
                        // the newlines a pretty-printer puts BETWEEN blocks stay ignored as before.
                        pendingSpace = true;
                    }
                }
                else if (IsIgnored(name))
                {
                    // ignore
                }
                else if (HasBlockOrMedia(child))
                {
                    // Container with nested block/media content -> recurse to preserve structure.
                    Flush();
                    // A paragraph element whose only block-or-media content is MEDIA is still a paragraph.
                    // This branch runs before the BlockLeaf one below, so `<p style="…">text<img/></p>` was
                    // walked as a mere container and the element's own paragraph formatting — alignment,
                    // indent, fill, heading level, quote — was dropped on the way in. Every picture with a
                    // caption line lost it, in a cell or not.
                    //
                    // A container with real BLOCK children (a <div> wrapping <p>s) is deliberately left as
                    // it was: whether formatting should inherit down to them is a separate question, and
                    // foreign HTML depends on today's answer.
                    if (BlockLeaf.Contains(name) && !HasBlockChild(child))
                    {
                        int at = flow.Blocks.Count;
                        WalkBlocks(child, flow, childLink);
                        for (int i = at; i < flow.Blocks.Count; i++)
                            if (flow.Blocks[i] is Paragraph made) ApplyBlockLeafFormat(child, name, made);
                    }
                    else WalkBlocks(child, flow, childLink);
                }
                else if (BlockLeaf.Contains(name))
                {
                    // Block-level element with only inline content -> its own paragraph.
                    Flush();
                    var p = new Paragraph();
                    ApplyBlockLeafFormat(child, name, p);
                    double size = HeadingSize(name, out var headingWeight);
                    ParseInlines(child, p, headingWeight, FontStyle.Normal, null, childLink, size, hasLink);
                    // Empty elements are dropped — foreign HTML uses them for spacing — unless this export
                    // marked one as a blank line the author actually typed (see data-are-empty).
                    bool markedEmpty = Attr(child, "data-are-empty") == "1";
                    // A marked paragraph carries a <br> so a browser gives it a line; that <br> is the
                    // blank line's rendering, not its content, and reading it back would make every
                    // save/load turn one blank line into two.
                    if (markedEmpty) p.Inlines.Clear();
                    if (p.Inlines.Count > 0 || markedEmpty)
                        flow.Blocks.Add(p);
                }
                else
                {
                    // Inline element (span, a, b, i, font, ...) -> accumulate into current paragraph.
                    current ??= new Paragraph();
                    // Unlike the branches above, this one may contribute NOTHING (an empty or ignorable
                    // element), and a separator with no content after it is a trailing space — so take
                    // it back if nothing followed.
                    int before = current.Inlines.Count;
                    TakeSpace();
                    int afterSpace = current.Inlines.Count;
                    // The element itself, not just its children: its own b/i/u/s/style/href apply (ParseInline
                    // reads an <a>'s href itself, so the context passed is the one around it).
                    ParseInline(child, current, uri: linkUri, inLink: !string.IsNullOrEmpty(linkUri));
                    if (afterSpace > before && current.Inlines.Count == afterSpace)
                        current.Inlines.RemoveAt(afterSpace - 1);
                }
            }

            Flush();
        }

        // Recursively flattens a <ul>/<ol> into list-item paragraphs tagged with their nesting level.
        private static void ParseList(HtmlNode listNode, FlowDocument flow, ListKind kind, int level, string? linkUri)
        {
            // Bullet glyph / number format from the list's CSS list-style-type (Default when absent/unknown).
            var marker = ListMarkerFromCss(ReadStyleValue(listNode, "list-style-type"));

            // ONE pass, in document order. Two things live side by side here and the order between them
            // is the content's order, not a category order:
            //   <li>            — an item at this level.
            //   <ul>/<ol>       — a sublist that is a DIRECT child, with no <li> wrapping it. Our own
            //                     export makes exactly that shape whenever a deeper item follows a
            //                     shallower one (A / B-indented / C emits
            //                     <ul><li>A</li><ul><li>B</li></ul><li>C</li></ul>), and also for an item
            //                     with no shallower item above it at all (indent the only list item in a
            //                     document and you get <ol><ol><li>…).
            // Iterating only <li> never reached the second shape: those items VANISHED, and when they
            // were the whole document the parse produced zero blocks and the raw-text fallback dumped the
            // entire file as literal markup. Handling the two in separate passes — sublists first, then
            // items — fixes that but silently REORDERS the first, lifting every nested item above the one
            // it belongs under. Walking the children once is what gets both right.
            foreach (var child in listNode.ChildNodes)
            {
                bool isSub = child.Name.Equals("ul", StringComparison.OrdinalIgnoreCase)
                          || child.Name.Equals("ol", StringComparison.OrdinalIgnoreCase);
                if (isSub)
                {
                    ParseList(child, flow, child.Name.Equals("ol", StringComparison.OrdinalIgnoreCase) ? ListKind.Ordered : ListKind.Bullet,
                              level + 1, linkUri);
                    continue;
                }
                if (!child.Name.Equals("li", StringComparison.OrdinalIgnoreCase)) continue;

                var p = new Paragraph { ListType = kind, ListLevel = Math.Min(level, 8), ListMarker = marker }; // RTF's and JSON's range
                // An <li> that was also a heading (see the export's data-are-h): HTML has no tag for both.
                int liHeading = child.GetAttributeValue("data-are-h", 0);
                if (liHeading >= 1 && liHeading <= 6) p.HeadingLevel = liHeading;
                // A list item is a paragraph and carries paragraph formatting like any other: its fill, indent, alignment and
                // spacing went out and came back plain. The WinUI port fixed this in 1.1 (its consumer smoke test); `name` is "li"
                // so the heading-from-tag rule leaves data-are-h above alone. (Code review 2026-11-01.)
                ApplyBlockLeafFormat(child, "li", p);
                // Our own inline table on the item's line: the inline reader knows no tables and flattened it to its cells' text —
                // structure, other cells and their links gone (the port's fuzz, seed 1488, 2026-11-01). The item is read the way
                // a <p> holding one is (WalkBlocks), its sublists left to the loop below, and what that made lands in this item.
                if (child.ChildNodes.Any(n => n.Name.Equals("table", StringComparison.OrdinalIgnoreCase) && Attr(n, "data-are-inline") == "1"))
                {
                    var item = child.CloneNode(true);
                    foreach (var sub in item.ChildNodes.Where(n => n.Name.Equals("ul", StringComparison.OrdinalIgnoreCase) || n.Name.Equals("ol", StringComparison.OrdinalIgnoreCase)).ToList())
                        sub.Remove();
                    var walked = new FlowDocument();
                    WalkBlocks(item, walked, linkUri);
                    foreach (var made in walked.Blocks.OfType<Paragraph>())
                        foreach (var inl in made.Inlines) { inl.Parent = p; p.Inlines.Add(inl); }
                }
                else ParseInlines(child, p, uri: linkUri, inLink: !string.IsNullOrEmpty(linkUri));
                // An empty item is dropped like any empty element — unless our export marked it as a blank item
                // the author made (data-are-empty, as for paragraphs), and then the <br> it carries for outside
                // renderers is rendering, not content. Neither was read here: a blank numbered item came back
                // holding a line break, and in the port (which writes no <br>) it vanished, letting the items
                // either side merge into one list and lose a marker (the port's fuzz, seed 8178, 2026-09-24).
                bool markedEmpty = Attr(child, "data-are-empty") == "1";
                if (markedEmpty) p.Inlines.Clear();
                if (p.Inlines.Count > 0 || markedEmpty) flow.Blocks.Add(p);

                // A sublist nested INSIDE the item (the shape most other producers emit) still follows it.
                foreach (var nested in child.ChildNodes.Where(n => n.Name.Equals("ul", StringComparison.OrdinalIgnoreCase) || n.Name.Equals("ol", StringComparison.OrdinalIgnoreCase)))
                    ParseList(nested, flow, nested.Name.Equals("ol", StringComparison.OrdinalIgnoreCase) ? ListKind.Ordered : ListKind.Bullet, level + 1, linkUri);
            }
        }

        // The raw value of a CSS property from a node's style attribute (e.g. "list-style-type" -> "circle"),
        // or null if absent.
        // A cell's vertical alignment from the valign attribute or CSS vertical-align. Foreign HTML
        // uses both, and anything unrecognised (including "baseline") means the default.
        private static CellVerticalAlignment ReadCellVAlign(HtmlNode td)
        {
            string v = Attr(td, "valign").ToLowerInvariant();
            if (v.Length == 0) v = ReadStyleValue(td, "vertical-align")?.ToLowerInvariant() ?? "";
            return v switch
            {
                "middle" or "center" => CellVerticalAlignment.Center,
                "bottom" => CellVerticalAlignment.Bottom,
                _ => CellVerticalAlignment.Top,
            };
        }

        private static string? ReadStyleValue(HtmlNode node, string prop)
        {
            var style = Attr(node, "style");
            if (string.IsNullOrEmpty(style)) return null;
            var m = System.Text.RegularExpressions.Regex.Match(style, prop + @"\s*:\s*([^;]+)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }

        // Paragraph text alignment from a node's align attr or style text-align.
        private static TextAlignment ReadAlign(HtmlNode node)
        {
            string a = Attr(node, "align").ToLowerInvariant();
            var style = Attr(node, "style").ToLowerInvariant();
            var m = RxTextAlign.Match(style);
            if (m.Success) a = m.Groups[1].Value;
            return a switch { "center" => TextAlignment.Center, "right" => TextAlignment.Right, "justify" => TextAlignment.Justify, _ => TextAlignment.Left };
        }

        // Heading sizes in points (pt), mirroring RichEditor.HeadingFontSize so headings render and
        // round-trip consistently.
        // Constant patterns, built once: the static Regex calls went through a 15-entry cache that this file's
        // patterns alone outnumber, so a paste re-parsed them per style attribute.
        private static readonly System.Text.RegularExpressions.Regex RxTr = new("<tr[\\s>]", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly System.Text.RegularExpressions.Regex RxTable = new("<table", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly System.Text.RegularExpressions.Regex RxTextAlign = new("text-align\\s*:\\s*(left|center|right|justify)");
        private static readonly System.Text.RegularExpressions.Regex RxCssSpace = new("[ \t\r\n\f\v]+");
        private static readonly System.Text.RegularExpressions.Regex RxFontWeight = new(@"(?<![\w-])font-weight\s*:\s*([^;]+)");
        private static readonly System.Text.RegularExpressions.Regex RxUnderline = new("text-decoration[^;]*underline");
        private static readonly System.Text.RegularExpressions.Regex RxLineThrough = new("text-decoration[^;]*line-through");
        // Colour and highlight are read at the start of a declaration only: matched anywhere, a `color:` inside a font family's
        // quoted name was the text colour (2026-11-08).
        private static readonly System.Text.RegularExpressions.Regex RxColor = new("(?:^|;)\\s*color\\s*:\\s*([^;]+)");
        private static readonly System.Text.RegularExpressions.Regex RxBackground = new("(?:^|;)\\s*background(?:-color)?\\s*:\\s*([^;]+)");
        private static readonly System.Text.RegularExpressions.Regex RxFontFamily = new("font-family\\s*:\\s*([^;]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly System.Text.RegularExpressions.Regex RxFontSize = new("font-size\\s*:\\s*([0-9]+(?:\\.[0-9]+)?)\\s*(px|pt|rem|em|%)?");
        private static readonly System.Text.RegularExpressions.Regex RxMarginLeft = new("margin-left\\s*:\\s*([0-9]+(?:\\.[0-9]+)?)\\s*(px|pt)?");
        private static readonly System.Text.RegularExpressions.Regex RxPaddingLeft = new("padding-left\\s*:\\s*([0-9]+(?:\\.[0-9]+)?)\\s*(px|pt)?");

        private static double HeadingSize(string name, out FontWeight weight)
        {
            switch (name)
            {
                case "h1": weight = FontWeight.Bold; return 20;
                case "h2": weight = FontWeight.Bold; return 16;
                case "h3": weight = FontWeight.Bold; return 14;
                case "h4": weight = FontWeight.Bold; return 12;
                case "h5": weight = FontWeight.Bold; return 11;
                case "h6": weight = FontWeight.Bold; return 10;
                default: weight = FontWeight.Normal; return 10;
            }
        }

        private static bool HasBlockOrMedia(HtmlNode n)
        {
            var memo = _blockOrMediaMemo ??= new System.Collections.Generic.Dictionary<HtmlNode, bool>();
            if (memo.TryGetValue(n, out var known)) return known;
            bool result = false;
            foreach (var c in n.ChildNodes)
                if (BlockOrMedia.Contains(c.Name) || HasBlockOrMedia(c)) { result = true; break; }
            memo[n] = result;
            return result;
        }

        // Block-level content only — BlockOrMedia without <img>. The distinction is what separates "this
        // element is a container of paragraphs" from "this element IS a paragraph that happens to hold a
        // picture", and only the second can carry its formatting onto what the walk produces.
        // Our own INLINE table is not block content either: it sits on its paragraph's text line, and the <p>s in its
        // cells belong to the table, not to the element holding it. Counted as a block (and descended into), it made an
        // <h1> or a styled <p> holding an inline table a mere container, so the heading level, style and alignment were
        // dropped and the next cycle wrote a plain <p> (fuzz seeds 1008 and 4857).
        private static bool HasBlockChild(HtmlNode n)
        {
            foreach (var c in n.ChildNodes)
            {
                if (c.Name.Equals("table", StringComparison.OrdinalIgnoreCase) && Attr(c, "data-are-inline") == "1")
                    continue;
                if ((BlockOrMedia.Contains(c.Name) && !c.Name.Equals("img", StringComparison.OrdinalIgnoreCase))
                    || HasBlockChild(c)) return true;
            }
            return false;
        }

        // The paragraph-level formatting an element carries. Only values the element actually states are
        // written, so applying this to a paragraph the walk already produced cannot clobber that
        // paragraph's own formatting with defaults.
        private static void ApplyBlockLeafFormat(HtmlNode node, string name, Paragraph p)
        {
            if (name.Length == 2 && name[0] == 'h' && name[1] >= '1' && name[1] <= '6') p.HeadingLevel = name[1] - '0';
            // The markers the writer adds where the tag could not say it (see data-are-h / data-are-q there).
            if (node.GetAttributeValue("data-are-h", 0) is >= 1 and <= 6 and var mh) p.HeadingLevel = mh;
            if (Attr(node, "data-are-q") == "1") p.IsQuote = true;
            if (ReadBackground(node) is { } bg) p.Background = bg;
            if (ReadIndentPx(node) is > 0 and var ind) p.Indent = ind;
            if (name == "blockquote") p.IsQuote = true;
            if (ReadAlign(node) is var al && al != TextAlignment.Left) p.TextAlignment = al;
            ApplyLineHeightStyle(node, p);
            ApplyMarginMarker(node, p);
        }

        // Paragraph spacing, read ONLY from this library's own marker (see EmitParagraphElement). Foreign
        // margin-top/bottom is deliberately ignored: reading it would give every web paste that page's
        // vertical rhythm.
        private static void ApplyMarginMarker(HtmlNode node, Paragraph p)
        {
            var v = Attr(node, "data-are-m");
            if (string.IsNullOrEmpty(v)) return;
            var parts = v.Split(',');
            if (parts.Length != 3) return;
            if (TryFinite(parts[0], System.Globalization.NumberStyles.Float, out double t)) p.MarginTop = t;
            if (TryFinite(parts[1], System.Globalization.NumberStyles.Float, out double b)) p.MarginBottom = b;
            if (TryFinite(parts[2], System.Globalization.NumberStyles.Float, out double r)) p.MarginRight = r;
        }

        // CSS line-height into the paragraph: "160%" or a unitless "1.6" is a multiple of the font size —
        // exactly LineSpacing's HWP ratio — and "24px" is the absolute LineHeight. "normal"/absent = unset.
        // The inverse of EmitParagraphElement's line-height (ported from the WinUI peer).
        private static void ApplyLineHeightStyle(HtmlNode node, Paragraph p)
        {
            var v = ReadStyleValue(node, "line-height")?.Trim();
            if (string.IsNullOrEmpty(v) || v.Equals("normal", StringComparison.OrdinalIgnoreCase)) return;
            const System.Globalization.NumberStyles fl = System.Globalization.NumberStyles.Float;
            if (v.EndsWith("%", StringComparison.Ordinal) && TryFinite(v[..^1], fl, out var pct) && pct > 0)
                p.LineSpacing = pct / 100.0;
            else if (v.EndsWith("px", StringComparison.OrdinalIgnoreCase) && TryFinite(v[..^2], fl, out var px) && px > 0)
                p.LineHeight = px;
            else if (TryFinite(v, fl, out var mult) && mult > 0)
                p.LineSpacing = mult;
        }

        // HTML collapses runs of COLLAPSIBLE whitespace to one space. A non-breaking space is not
        // collapsible — that is the whole point of it, and the export relies on it to carry the editor's
        // consecutive spaces (see PreserveRunsOfSpaces). Regex `\s` matches U+00A0 (Unicode class Zs), so
        // the old `\s+` folded exactly the character that was there to survive folding.
        //
        // The model has no non-breaking space of its own, so an nbsp becomes a plain space AFTER the
        // fold. Foreign HTML gains from this too: Word and HWP pad with runs of &nbsp;, which used to
        // arrive as a single space and now keep their width.
        private static string CollapseWhitespace(string s)
        {
            s = RxCssSpace.Replace(s, " ");
            return s.Replace(' ', ' ');
        }

        // Whitespace that HTML would collapse away, i.e. what makes a text node pure layout rather than
        // content. A node of nothing but &nbsp; is CONTENT and must not be mistaken for a separator,
        // which is why this is not string.IsNullOrWhiteSpace (that counts U+00A0 as whitespace).
        private static bool IsCollapsibleWhitespace(string s)
        {
            if (s.Length == 0) return true;
            foreach (char ch in s)
                if (ch is not (' ' or '\t' or '\r' or '\n' or '\f' or '\v')) return false;
            return true;
        }

        // Ceiling on the column count an imported table may claim. Foreign HTML controls colspan, and
        // the grid is allocated from it. Far beyond any real document (Word tops out at 63 columns).
        private const int MaxTableColumns = TableBlock.MaxImportColumns;

        private static TableBlock? ParseTable(HtmlNode node)
        {
            var rows = node.Descendants("tr")
                // Exclude rows belonging to a nested table.
                .Where(tr => tr.Ancestors("table").FirstOrDefault() == node)
                .ToList();
            if (rows.Count == 0) return null;
            int R = TableBlock.ImportRows(rows.Count);
            if (R == 0) return null;

            var cellNodes = new List<List<HtmlNode>>(R);
            for (int i = 0; i < R; i++)
                cellNodes.Add(rows[i].ChildNodes.Where(n => n.Name == "td" || n.Name == "th").ToList());

            // Occupancy-fill pass: place each <td>/<th> at the next free column of its row, reserving
            // colspan×rowspan cells in a growable grid. This yields each cell's anchor column and the
            // true column count (which colspan/rowspan can push beyond a single row's cell count).
            var occupied = new List<List<bool>>();
            for (int i = 0; i < R; i++) occupied.Add(new List<bool>());
            var placements = new List<List<(int col, int cs, int rs, HtmlNode node)>>();
            for (int i = 0; i < R; i++) placements.Add(new List<(int, int, int, HtmlNode)>());
            int colCount = 0;

            static void Ensure(List<bool> row, int upTo) { while (row.Count <= upTo) row.Add(false); }

            for (int r = 0; r < R; r++)
            {
                int col = 0;
                foreach (var td in cellNodes[r])
                {
                    // Past the widest a table may be, nothing more of this row can be placed — and each <td>
                    // would still grow the occupancy grid by up to its colspan.
                    if (col >= MaxTableColumns) break;
                    Ensure(occupied[r], col);
                    while (col < occupied[r].Count && occupied[r][col]) col++;
                    // Both spans are attacker-controlled (any pasted web page is foreign input) and the
                    // occupancy grid is sized from them, so both need a ceiling. rowspan is naturally
                    // bounded by the rows that actually exist; colspan had none, so a single
                    // colspan="100000000" grew the grid — and then the TableBlock — until the process
                    // ran out of memory. No real table is anywhere near the cap.
                    int cs = Math.Clamp(td.GetAttributeValue("colspan", 1), 1, MaxTableColumns);
                    int rs = Math.Max(1, Math.Min(td.GetAttributeValue("rowspan", 1), R - r));
                    placements[r].Add((col, cs, rs, td));
                    for (int rr = r; rr < r + rs; rr++)
                    {
                        Ensure(occupied[rr], col + cs - 1);
                        for (int cc = col; cc < col + cs; cc++) occupied[rr][cc] = true;
                    }
                    col += cs;
                    colCount = Math.Max(colCount, col);
                }
            }
            if (colCount == 0) return null;
            colCount = TableBlock.ImportColumns(R, colCount);

            var tb = new TableBlock(R, colCount);
            // Restore per-column widths from <colgroup><col style="width:Npx">, if the export emitted them
            // (excludes a nested table's own cols). Falls back to the default width when absent.
            var colNodes = node.Descendants("col")
                .Where(co => co.Ancestors("table").FirstOrDefault() == node)
                .ToList();
            if (colNodes.Count > 0)
            {
                tb.ColumnWidths.Clear();
                for (int c = 0; c < colCount; c++)
                {
                    double cw = c < colNodes.Count ? ReadPx(colNodes[c], "width", "width") : 0;
                    tb.ColumnWidths.Add(cw > 0 ? cw : 100);
                }
            }
            for (int r = 0; r < R; r++)
                foreach (var (col, cs, rs, td) in placements[r])
                {
                    // A cell that starts past the columns kept has nowhere to go: indexing it threw
                    // ArgumentOutOfRangeException out of ParseHtml for any row wider than the cap (round 35).
                    if (col >= colCount) continue;
                    if (cs > 1 || rs > 1) tb.SetSpan(r, col, cs, rs);
                    var cell = tb.Cells[r][col];
                    cell.Background = ReadBackground(td); // cell-level background lives on the cell
                    cell.VerticalAlignment = ReadCellVAlign(td);
                    // Parse the cell as blocks so nested tables / block images / multiple paragraphs survive
                    // the round-trip (mirrors the export's per-cell block emit). WalkBlocks yields the same
                    // block types as a top-level walk; a plain inline cell yields a single paragraph.
                    var cellFlow = new FlowDocument();
                    WalkBlocks(td, cellFlow);
                    cell.Blocks.Clear();
                    foreach (var b in cellFlow.Blocks) cell.Blocks.Add(b);
                    if (cell.Blocks.Count == 0) cell.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "" } } });
                }
            return tb;
        }

        // Images below this size (px, both dimensions) are treated as inline icons/logos/emoji
        // and skipped — this editor renders every image as its own block line, so tiny icons
        // would otherwise land on their own awkward line after each heading.
        private const double IconMaxSize = 64;

        // Loads an <img> and returns the original encoded bytes, the decoded bitmap, and its
        // intended display size (declared px when present, otherwise natural size).
        // Returns (null,null,0,0) on failure/unsupported source.
        private static (byte[]?, Avalonia.Media.Imaging.Bitmap?, double, double, string?) LoadImage(HtmlNode node)
        {
            var src = Attr(node, "src");
            // Blank alt is "decorative" in HTML, and the model spells that as null.
            var altAttr = Attr(node, "alt");
            string? alt = string.IsNullOrWhiteSpace(altAttr) ? null : altAttr;
            if (string.IsNullOrEmpty(src)) return (null, null, 0, 0, null);

            double declW = ReadPx(node, "width", "width");
            double declH = ReadPx(node, "height", "height");

            try
            {
                byte[]? bytes = null;
                if (src.StartsWith("data:image", StringComparison.OrdinalIgnoreCase))
                {
                    var comma = src.IndexOf(',');
                    if (comma >= 0 && (long)(src.Length - comma - 1) <= (long)DocumentPackage.MaxPictureBytes * 4 / 3 + 4)
                        bytes = System.Convert.FromBase64String(src.Substring(comma + 1));
                }
                else if (src.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                      || src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    if (_blockRemoteImages) return (null, null, 0, 0, null); // remote images opted out
                    // Only the async path fetches. The synchronous parse never touches the network:
                    // downloading on the calling thread froze the UI for up to the whole budget, and a
                    // hung UI is a worse failure than a missing image (ParseHtmlAsync loads them).
                    if (_prefetchedRemoteImages == null) return (null, null, 0, 0, null);
                    // ParseHtmlAsync already fetched these off the UI thread; null = failed/timed out.
                    _prefetchedRemoteImages.TryGetValue(src, out bytes);
                    if (bytes == null) return (null, null, 0, 0, null);
                }
                else if (src.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
                      || src.StartsWith("ms-clipboard-file:", StringComparison.OrdinalIgnoreCase))
                {
                    // Some clipboard paths REWRITE file:/// references to the ms-clipboard-file: scheme — treat it as file:, or
                    // every HWP/Word picture reference misses this branch (as the WinUI control, 2026-11-09).
                    if (src.StartsWith("ms-clipboard-file:", StringComparison.OrdinalIgnoreCase))
                        src = "file:" + src.Substring("ms-clipboard-file:".Length);
                    var uri = new Uri(src);
                    // A file on ANOTHER machine (file://host/share/…) is a UNC path, and on Windows touching it
                    // opens an SMB connection that offers the user's NTLM credentials to that host — from a
                    // paste, with an <img src> the copied page chose. AllowLocalFileImages is about this
                    // machine's files; a network share is never read (measured: a 21 s connect attempt).
                    if (uri.IsUnc) return (null, null, 0, 0, null);
                    var path = uri.LocalPath;
                    // Blocked local files still allow %TEMP% for a caller that takes the paste exemption: Word/HWP CF_HTML
                    // reference the pictures the COPY itself just wrote there. Anything else (a hostile page referencing user
                    // files) stays blocked.
                    if (_blockLocalFileImages && !(_allowTempFileImages && IsTempPath(path))) return (null, null, 0, 0, null);
                    var fi = new System.IO.FileInfo(path);
                    if (fi.Exists && fi.Length <= DocumentPackage.MaxPictureBytes) bytes = System.IO.File.ReadAllBytes(path);
                }
                if (bytes == null) return (null, null, 0, 0, null);
                var bitmap = ImageInfo.Decode(bytes); // bounded: a pasted page chooses the picture (ImageInfo.MaxDecodePixels)
                // Only ONE of width/height declared is the common case in foreign HTML, and it means
                // "scale to this" — the other axis follows the aspect ratio. Taking the natural size for
                // the missing axis stretched a 200-wide thumbnail of a 1000-tall photo to 200x1000.
                bool hasW = !double.IsNaN(declW) && declW > 0;
                bool hasH = !double.IsNaN(declH) && declH > 0;
                double natW = bitmap.Size.Width, natH = bitmap.Size.Height;
                double w = natW, h = natH;
                if (hasW && hasH) { w = declW; h = declH; }
                else if (hasW) { w = declW; if (natW > 0) h = declW * (natH / natW); }
                else if (hasH) { h = declH; if (natH > 0) w = declH * (natW / natH); }
                return (bytes, bitmap, w, h, alt);
            }
            catch (Exception ex) { RichEditorDiagnostics.Report(ex); return (null, null, 0, 0, null); }
        }

        // An attribute's value with its entities decoded. HtmlAgilityPack hands attribute text back raw (its
        // BackwardCompatibility default), so a link's `&amp;` stayed in the URL — and the writer escaped it again,
        // growing by one `amp;` per HTML round trip — and Chrome's `font-family: &quot;Malgun Gothic&quot;` read as
        // the family "&quot" (the style regexes stop at the `;` inside `&quot;`). Skips the copy when there is no
        // `&`, which a data: URI picture never has.
        private static string Attr(HtmlNode node, string name)
        {
            string v = node.GetAttributeValue(name, "");
            return v.Contains('&') ? Decode(v) : v;
        }

        // HtmlEntity.DeEntitize, plus numeric references past U+FFFF: it makes a char of the number, which fails
        // for an emoji's &#128512; / &#x1F600; and leaves the reference in the text as it was.
        private static readonly System.Text.RegularExpressions.Regex AstralRef =
            new(@"&#(?:[xX]([0-9a-fA-F]{5,6})|([0-9]{5,7}));", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static string Decode(string text)
        {
            if (text.Contains("&#", StringComparison.Ordinal))
                text = AstralRef.Replace(text, m =>
                {
                    int cp = m.Groups[1].Success
                        ? int.Parse(m.Groups[1].Value, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture)
                        : int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                    return cp is > 0xFFFF and <= 0x10FFFF ? char.ConvertFromUtf32(cp) : m.Value;
                });
            return HtmlEntity.DeEntitize(text);
        }

        // A link's address, or null for a script link (javascript:, vbscript:, data:). The text stays; only the
        // link goes. Kept, a pasted page's script link was written back out as an <a href> — into exported HTML
        // and the clipboard HTML other applications receive — although the editor itself never launches it
        // (user decision, 2026-09-23: drop on read). Checked the way a browser reads a scheme: entities decoded,
        // case ignored, whitespace and control characters (a tab inside "java\tscript:") not counted.
        internal static string? SafeHref(string href)
        {
            var sb = new StringBuilder();
            bool hasColon = false;
            foreach (char ch in Decode(href))
            {
                if (ch <= ' ') continue;
                if (ch == ':') { hasColon = true; break; }
                sb.Append(char.ToLowerInvariant(ch));
                if (sb.Length > 16) break; // longer than any blocked scheme below
            }
            if (!hasColon) return href; // relative URL (e.g. "data" or "javascript/guide.html")
            string scheme = sb.ToString();
            // Script/executable schemes are dropped on read; file: links stay as data (OpenUrl never launches them).
            return scheme is "javascript" or "vbscript" or "data" or "ms-msdt"
                or "jscript" or "livescript" or "mhtml" or "shell" ? null : href;
        }

        // double.TryParse takes "Infinity", "NaN" and 1e400 (and so a 400-digit number), and JSON cannot write any of them:
        // one such value from a pasted page made every later save of the document throw (2026-11-08).
        private static bool TryFinite(string? s, System.Globalization.NumberStyles style, out double v)
            => double.TryParse(s, style, System.Globalization.CultureInfo.InvariantCulture, out v) && TryFinite(v, out v);
        private static bool TryFinite(string? s, out double v)
            => TryFinite(s, System.Globalization.NumberStyles.Float | System.Globalization.NumberStyles.AllowThousands, out v);
        private static bool TryFinite(double d, out double v) { v = d; return double.IsFinite(d); }

        private static bool IsTempPath(string path)
        {
            try
            {
                string temp = System.IO.Path.GetFullPath(System.IO.Path.GetTempPath())
                    .TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
                return System.IO.Path.GetFullPath(path).StartsWith(temp, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) { RichEditorDiagnostics.Report(ex); return false; }
        }

        private static double ReadPx(HtmlNode node, string attr, string cssProp)
        {
            var a = Attr(node, attr);
            if (TryFinite(a, out var v)) return v;
            var style = Attr(node, "style");
            if (!string.IsNullOrEmpty(style))
            {
                // The property itself, not one ending in its name: border-width:1px read as the picture's width, line-height as its
                // height, max-width as a size to force. (Code review 2026-11-01.)
                var m = System.Text.RegularExpressions.Regex.Match(style, "(?<![\\w-])" + cssProp + "\\s*:\\s*([0-9]+(?:\\.[0-9]+)?)px",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (m.Success && TryFinite(m.Groups[1].Value, out var px)) return px;
            }
            return double.NaN;
        }

        // `ownColor` is set once a `data-are-fg` span has been entered: the colour in scope is the
        // document's own, so the link-blue rule below must leave it alone. It is INHERITED rather than
        // re-read per node, because the marker sits on the span while the text it colours is its child.
        private static void ParseInlines(HtmlNode node, Paragraph p, FontWeight weight = FontWeight.Normal, FontStyle style = FontStyle.Normal, IBrush? color = null, string? uri = null, double baseSize = 10, bool inLink = false, IBrush? background = null, string? family = null, bool underline = false, bool strike = false, bool ownColor = false, string? tag = null)
        {
            foreach (var child in node.ChildNodes)
                ParseInline(child, p, weight, style, color, uri, baseSize, inLink, background, family, underline, strike, ownColor, tag);
        }

        // One inline node: its own element (b/i/u/s, a, a styled span…) applies to what it holds. The block walk
        // calls this for an inline element sitting straight in a block container (<td><b>x</b></td>); handing it
        // to ParseInlines read only its children, and the element's own formatting was lost.
        private static void ParseInline(HtmlNode child, Paragraph p, FontWeight weight = FontWeight.Normal, FontStyle style = FontStyle.Normal, IBrush? color = null, string? uri = null, double baseSize = 10, bool inLink = false, IBrush? background = null, string? family = null, bool underline = false, bool strike = false, bool ownColor = false, string? tag = null)
        {
            var cw = weight;
            var cs = style;
            var cc = color;
            var cu = uri;
            double sz = baseSize;
            var cbg = background;
            var cfam = family;
            bool cunder = underline;
            bool cstrike = strike;
            var ctag = tag;

            string name = child.Name.ToLowerInvariant();

            if (name == "br") { p.Inlines.Add(new Run { Text = "\n" }); return; }
            // Nested lists are block-level (handled by ParseList) — don't fold their text inline.
            if (name == "ul" || name == "ol") return;
            // The block walk skips these, but a paragraph's own content came through here, and a page's
            // <script> or <style> inside it landed in the document as text (round 35).
            if (IsIgnored(name)) return;

            if (name == "b" || name == "strong") cw = FontWeight.Bold;
            if (name == "i" || name == "em") cs = FontStyle.Italic;
            if (name == "u") cunder = true;
            if (name == "s" || name == "strike" || name == "del") cstrike = true;
            // h1..h6 (h4..h6 were missing here, so a heading inside a paragraph lost its bold and size).
            if (name.Length == 2 && name[0] == 'h' && name[1] is >= '1' and <= '6') { sz = HeadingSize(name, out var hw); cw = hw; }

            if (name == "a")
            {
                var href = Attr(child, "href");
                if (!string.IsNullOrEmpty(href)) cu = SafeHref(href);
            }
            bool childInLink = inLink || (name == "a" && cu != null);

            bool childOwnColor = ownColor || Attr(child, "data-are-fg") == "1";
            var attrTag = Attr(child, "data-are-tag");
            if (!string.IsNullOrEmpty(attrTag)) ctag = attrTag;

            ApplyInlineStyle(Attr(child, "style"), ref cw, ref cs, ref cc, ref sz, ref cbg, ref cfam, ref cunder, ref cstrike);

            // Links stay visually distinct (blue) regardless of the SITE'S own inline color (e.g.
            // dark anchors or white button text), and get underlined via NavigateUri. A colour this
            // library wrote is not a site's styling, though, and overriding it lost the user's own
            // choice of link colour on every HTML save/load; `data-are-fg` marks that case.
            if (childInLink && !childOwnColor) cc = Brushes.Blue;

            if (name == "#text")
            {
                string text = Decode(child.InnerText);
                if (IsCollapsibleWhitespace(text))
                {
                    // Keep a single separating space between inline runs, but skip pure indentation.
                    // A node of nothing but &nbsp; is content, not indentation, and falls through.
                    // Carry the enclosing inline formatting (background, link, font, tag, …) onto the
                    // separator space so <span style="background-color:..."><b>a</b> <i>b</i></span> does
                    // not drop the span's formatting on the space and cut it in two (issue #114).
                    if (p.Inlines.Count > 0 && p.Inlines[^1] is Run last && last.Text != null &&
                        !last.Text.EndsWith(" ") && !last.Text.EndsWith("\n"))
                        p.Inlines.Add(new Run { Text = " ", FontWeight = cw, FontStyle = cs, Foreground = cc, FontSize = sz, NavigateUri = cu, Background = cbg, FontFamily = cfam, TextDecorations = RunDecorations.Make(cunder, cstrike), Tag = ctag });
                    return;
                }
                p.Inlines.Add(new Run { Text = CollapseWhitespace(text), FontWeight = cw, FontStyle = cs, Foreground = cc, FontSize = sz, NavigateUri = cu, Background = cbg, FontFamily = cfam, TextDecorations = RunDecorations.Make(cunder, cstrike), Tag = ctag });
            }
            else if (name == "img")
            {
                var (bytes, bmp, w, h, alt) = LoadImage(child);
                if (bmp != null && bytes != null)
                {
                    var im = new InlineImage { Width = w, Height = h, AltText = alt };
                    im.SetImageData(bytes, ImageMime.Detect(bytes), bmp);
                    p.Inlines.Add(im);
                }
            }
            else
            {
                ParseInlines(child, p, cw, cs, cc, cu, sz, childInLink, cbg, cfam, cunder, cstrike, childOwnColor, ctag);
            }
        }

        private static void ApplyInlineStyle(string styleAttr, ref FontWeight weight, ref FontStyle style, ref IBrush? color, ref double size, ref IBrush? background, ref string? family, ref bool underline, ref bool strike)
        {
            if (string.IsNullOrEmpty(styleAttr)) return;
            string s = styleAttr.ToLowerInvariant();

            // Scope to the declaration's own value: searching the whole style string made
            // "font-weight:normal;width:600px" bold. A number is compared (>= 600), so 650 works too.
            var fw = RxFontWeight.Match(s);
            if (fw.Success)
            {
                string v = fw.Groups[1].Value.Trim();
                bool numeric = double.TryParse(v, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out double n);
                if (v.Contains("bold") || (numeric && n >= 600)) // bold / bolder
                    weight = FontWeight.Bold;
                // Normal UN-bolds what an enclosing element made bold — CSS does, and this library's own export
                // relies on it for un-bolded heading text (<h1> is bold). It was ignored: Google Docs wraps a
                // paste in <b style="font-weight:normal">, and everything came in bold.
                else if (v is "normal" or "lighter" || (numeric && n < 600))
                    weight = FontWeight.Normal;
            }
            if (s.Contains("font-style:italic") || s.Contains("font-style: italic")) style = FontStyle.Italic;
            if (RxUnderline.IsMatch(s)) underline = true;
            if (RxLineThrough.IsMatch(s)) strike = true;

            // color: (but not background-color)
            var m = RxColor.Match(s);
            if (m.Success)
            {
                var brush = ParseCssColor(m.Groups[1].Value.Trim());
                if (brush != null) color = brush;
            }

            var bm = RxBackground.Match(s);
            if (bm.Success)
            {
                var brush = ParseCssColor(bm.Groups[1].Value.Trim());
                if (brush != null) background = brush;
            }

            // font-family: read from the original (non-lowercased) attribute to preserve casing.
            var famMatch = RxFontFamily.Match(styleAttr);
            if (famMatch.Success)
            {
                // Take the first family from a fallback list and strip quotes, e.g. "'Times New Roman', serif" -> Times New Roman.
                string fam = famMatch.Groups[1].Value.Split(',')[0].Trim().Trim('\'', '"').Trim();
                if (!string.IsNullOrEmpty(fam)) family = fam;
            }

            // Accept px and pt (external editors/HWP paste often uses pt). The model stores pt, so pt
            // passes through and px (or a bare number) converts px -> pt (×72/96 = ×0.75).
            // em/rem/% are relative (to the inherited size, the 10pt body for rem): read as px, 1.2em came out at 0.9pt.
            var fm = RxFontSize.Match(s);
            if (fm.Success && TryFinite(fm.Groups[1].Value, out double val) && val > 0)
            {
                double pt = fm.Groups[2].Value switch
                {
                    "pt" => val,
                    "em" => val * (size > 0 ? size : 10),
                    "rem" => val * 10,
                    "%" => val / 100 * (size > 0 ? size : 10),
                    _ => val * 72.0 / 96.0,
                };
                if (TryFinite(pt, out double finitePt) && finitePt > 0) size = finitePt;
            }
        }

        // Left indent (px) from style margin-left / padding-left (px or pt).
        private static double ReadIndentPx(HtmlNode node)
        {
            var style = Attr(node, "style").ToLowerInvariant();
            var m = RxMarginLeft.Match(style);
            if (!m.Success) m = RxPaddingLeft.Match(style);
            if (m.Success && TryFinite(m.Groups[1].Value, out var v) && v > 0 && TryFinite(m.Groups[2].Value == "pt" ? v * 96.0 / 72.0 : v, out var px))
                return px;
            return 0;
        }

        // Background color from a node's style="background[-color]:..." or legacy bgcolor="..." attr.
        private static IBrush? ReadBackground(HtmlNode node)
        {
            var style = Attr(node, "style");
            if (!string.IsNullOrEmpty(style))
            {
                var m = RxBackground.Match(style.ToLowerInvariant());
                if (m.Success)
                {
                    var b = ParseCssColor(m.Groups[1].Value.Trim());
                    if (b != null) return b;
                }
            }
            var bg = Attr(node, "bgcolor");
            return string.IsNullOrEmpty(bg) ? null : ParseCssColor(bg.Trim());
        }

        // CSS colour -> an immutable brush (CLAUDE.md rule 8); a fully transparent one (rgba(…,0), "transparent") is no
        // colour at all. Parsing is ColorUtil's (alpha, every CSS name, CSS #RRGGBBAA order).
        private static IBrush? ParseCssColor(string value)
            => ColorUtil.Parse(value, css: true) is { A: > 0 } c ? new Avalonia.Media.Immutable.ImmutableSolidColorBrush(c) : null;

        private static string CssListStyle(ListKind kind, ListMarkerStyle marker) => marker switch
        {
            ListMarkerStyle.Circle => "circle",
            ListMarkerStyle.Square => "square",
            ListMarkerStyle.LowerAlpha => "lower-alpha",
            ListMarkerStyle.UpperAlpha => "upper-alpha",
            ListMarkerStyle.LowerRoman => "lower-roman",
            _ => kind == ListKind.Ordered ? "decimal" : "disc",
        };

        // Reverse of CssListStyle: a CSS list-style-type value to a marker style (Default when unknown).
        private static ListMarkerStyle ListMarkerFromCss(string? cssValue) => (cssValue ?? "").Trim().ToLowerInvariant() switch
        {
            "circle" => ListMarkerStyle.Circle,
            "square" => ListMarkerStyle.Square,
            "lower-alpha" or "lower-latin" => ListMarkerStyle.LowerAlpha,
            "upper-alpha" or "upper-latin" => ListMarkerStyle.UpperAlpha,
            "lower-roman" => ListMarkerStyle.LowerRoman,
            _ => ListMarkerStyle.Default,
        };

        /// <summary>Serializes <paramref name="doc"/> to an HTML string.</summary>
        public static string ToHtml(FlowDocument doc)
        {
            var sb = new StringBuilder(EstimateCapacity(doc));
            AppendHtml(sb, doc);
            return sb.ToString();
        }

        // Pictures are written as base64 data URIs, so a document's HTML is about 4/3 of its image bytes in chars.
        // Sized up front, the builder is ONE allocation of that payload; and each picture's tag used to be built as
        // its own strings first (the base64, the <img>, the <p> around it). From the WinUI peer's probe
        // (2026-09-16, CopyAllocationProbeTests): copying one 10 MB picture allocated 165 MB building its HTML.
        internal static int EstimateCapacity(FlowDocument doc)
        {
            long chars = 4096;
            foreach (var bytes in DocumentPictures.Bytes(doc.Blocks)) chars += (bytes.Length + 2) / 3 * 4 + 256;
            return (int)Math.Min(chars, int.MaxValue / 2);
        }

        /// <summary>Appends the HTML for <paramref name="doc"/> to <paramref name="sb"/> — for a caller wrapping it
        /// (the clipboard's selection &lt;div&gt;), which would otherwise copy the whole payload once more.</summary>
        internal static void AppendHtml(StringBuilder sb, FlowDocument doc)
        {
            // The same nesting as a table cell's (ListNesting), with the pretty-printing newlines. This was a copy
            // of it, kept in step by hand (dedup, 2026-11-02; the WinUI port already shared it).
            var lists = new ListNesting(sb);

            foreach (var block in doc.Blocks)
            {
                if (block is Paragraph p)
                {
                    if (p.IsListItem) lists.Sync(p.ListType, p.ListMarker, p.ListLevel);
                    else lists.CloseAll();
                    EmitParagraphElement(sb, p, newlineAfter: true);
                }
                else if (block is DividerBlock)
                {
                    lists.CloseAll();
                    sb.Append("<hr/>\n");
                }
                else if (block is TableBlock tb)
                {
                    lists.CloseAll();
                    EmitTable(sb, tb);
                }
                else if (block is ImageBlock ib && (ib.RawBytes != null || ib.Image != null))
                {
                    // RawBytes checked first so export doesn't force a lazy bitmap decode.
                    lists.CloseAll();
                    sb.Append("<p>");
                    AppendImgTag(sb, ib.RawBytes, ib.MimeType, ib.RawBytes == null ? ib.Image : null, ib.Width, ib.Height, ib.AltText);
                    sb.Append("</p>\n");
                }
            }
            lists.CloseAll();
        }

        // A Paragraph's MarginBottom default (0, as in HWP). Only a paragraph that DIFFERS from it carries
        // spacing worth writing — emitting the default on every paragraph would change nothing and bloat every export.
        private const double DefaultMarginBottom = 0;

        // Opens and closes the <ul>/<ol> nesting around a run of list-item paragraphs. One instance per
        // block list — the document's top level has its own, and so does each <td>, because a list inside
        // a cell has to open and close inside that cell.
        private sealed class ListNesting
        {
            private readonly StringBuilder _sb;
            private readonly System.Collections.Generic.List<ListKind> _open = new();
            // Inside a <td> the pretty-printing newlines are not decoration: the cell's content is parsed
            // as inline, so each one becomes a whitespace text node and comes back as content.
            private readonly string _nl;

            public ListNesting(StringBuilder sb, bool tight = false) { _sb = sb; _nl = tight ? "" : "\n"; }

            private void CloseOne()
            {
                _sb.Append(_open[^1] == ListKind.Ordered ? "</ol>" : "</ul>").Append(_nl);
                _open.RemoveAt(_open.Count - 1);
            }

            public void CloseAll() { while (_open.Count > 0) CloseOne(); }

            public void Sync(ListKind kind, ListMarkerStyle marker, int level)
            {
                // The readers clamp the level to 0..8; a host's own model need not be. Below 0 this closed every
                // list and then read the top of the empty stack — an exception out of the export, and so out of
                // every copy — and a huge level opened that many lists (round 35).
                level = Math.Clamp(level, 0, 8);
                while (_open.Count > level + 1) CloseOne();
                if (_open.Count == level + 1 && _open[^1] != kind) CloseOne();
                // Explicit list-style-type: Word's clipboard import otherwise renders <ol> as bullets
                // instead of numbers. The bullet glyph / number format maps to the closest CSS value
                // (the ")" suffix and the dash bullet have no CSS equivalent — lossy, by design for HTML).
                while (_open.Count < level + 1)
                {
                    string lst = CssListStyle(kind, marker);
                    _sb.Append(kind == ListKind.Ordered ? $"<ol style=\"list-style-type:{lst}\">" : $"<ul style=\"list-style-type:{lst}\">").Append(_nl);
                    _open.Add(kind);
                }
            }
        }

        // One paragraph as its own HTML element, carrying the paragraph-level formatting the reader knows
        // how to read back. Shared by the document's top level and by table cells, which is the point: a
        // cell paragraph used to go out as bare inlines, and bare inlines can express NOTHING
        // paragraph-level, so a bulleted / centred / indented / shaded / heading cell paragraph lost all of
        // it on export — including into the clipboard's HTML flavour. The reader has always handled the
        // element form inside a <td> (foreign Word tables with bulleted cells parse correctly); only the
        // writer could not produce it.
        //
        // newlineAfter is false inside a <td>, where a pretty-printing newline is not decoration: the
        // cell's content is parsed as inline, so it becomes a whitespace text node and comes back as content.
        private static void EmitParagraphElement(StringBuilder sb, Paragraph p, bool newlineAfter)
        {
            string tag = p.IsListItem ? "li"
                : p.IsQuote ? "blockquote"
                : (p.HeadingLevel >= 1 && p.HeadingLevel <= 6 ? $"h{p.HeadingLevel}" : "p");
            string align = p.TextAlignment switch { TextAlignment.Center => "center", TextAlignment.Right => "right", TextAlignment.Justify => "justify", _ => "left" };
            string pStyle = $"text-align:{align};";
            if (p.Background is ISolidColorBrush pbg) pStyle += $"background-color:{CssColor(pbg.Color)};";
            if (p.Indent > 0) pStyle += $"margin-left:{p.Indent.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}px;";
            // Line spacing as CSS line-height: % is a multiple of the font size, the same as LineSpacing's
            // HWP ratio, so it maps 1:1; an absolute LineHeight goes out in px. Unset writes nothing.
            if (!double.IsNaN(p.LineSpacing) && p.LineSpacing > 0)
                pStyle += $"line-height:{(p.LineSpacing * 100).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)}%;";
            else if (!double.IsNaN(p.LineHeight) && p.LineHeight > 0)
                pStyle += $"line-height:{p.LineHeight.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}px;";
            // A paragraph can be a list item AND a heading, but the tag can only be one of
            // <li>/<h1..6>, and <li> wins because the list structure is what HTML cannot
            // otherwise express. The heading level would then be dropped outright, so it rides
            // along as a marker. An empty paragraph is likewise a blank LINE the author typed,
            // and the importer drops elements with no inline content (foreign HTML is full of
            // empty <p>/<div> used for spacing) — so it is marked too.
            // The tag is ONE of <li>/<blockquote>/<h1..6>, in that order, so whatever loses rides along as a marker: the
            // heading level under <li> or <blockquote>, the quote under <li>. A quote that was a heading lost its level, and a
            // quoted list item its quote (the port's fuzz dump, seed 1488; code review 2026-11-01).
            string extraAttr = (p.IsListItem || p.IsQuote) && p.HeadingLevel >= 1 && p.HeadingLevel <= 6
                ? $" data-are-h=\"{p.HeadingLevel}\"" : "";
            if (p.IsListItem && p.IsQuote) extraAttr += " data-are-q=\"1\"";
            // Paragraph spacing went out as nothing at all and came back as the defaults. It goes out
            // TWICE on purpose: as real CSS so a browser or Word shows the spacing, and as a marker
            // because only the marker is read back. Reading foreign margin-top/bottom would give every
            // web paste that page's vertical rhythm — the same reason data-are-empty exists. margin-left
            // is not here: it is Indent, and reading that from foreign HTML is long-standing behaviour.
            string Px(double v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            if (p.MarginTop != 0) pStyle += $"margin-top:{Px(p.MarginTop)}px;";
            if (p.MarginBottom != DefaultMarginBottom) pStyle += $"margin-bottom:{Px(p.MarginBottom)}px;";
            if (p.MarginRight != 0) pStyle += $"margin-right:{Px(p.MarginRight)}px;";
            if (p.MarginTop != 0 || p.MarginBottom != DefaultMarginBottom || p.MarginRight != 0)
                extraAttr += $" data-are-m=\"{Px(p.MarginTop)},{Px(p.MarginBottom)},{Px(p.MarginRight)}\"";
            if (p.Inlines.Count == 0) extraAttr += " data-are-empty=\"1\"";
            sb.Append($"<{tag}{extraAttr} style=\"{pStyle}\">");
            // "First" means the first inline that writes anything: an empty run before the table writes nothing, and
            // counting it left the table unmarked, so the reader merged it into the paragraph above.
            bool opens = true;
            for (int i = 0; i < p.Inlines.Count; i++)
            {
                EmitInline(sb, p.Inlines[i], opens, i == p.Inlines.Count - 1, tag[0] == 'h' ? p.HeadingLevel : 0);
                if (!EmitsNothing(p.Inlines[i])) opens = false;
            }
            // The marker alone told only THIS reader about the blank line. An element with no content has
            // zero height, so in a browser the author's blank line was invisible — measured: the gap
            // across it was the same 16px as between any two adjacent paragraphs. The <br> is what gives
            // it a line everywhere else (it is what contenteditable editors emit for the same reason);
            // the marker still carries it back here, and the reader drops this <br> so one blank line
            // does not become two. Same both-ways rule as the paragraph spacing above.
            if (p.Inlines.Count == 0) sb.Append("<br>");
            sb.Append($"</{tag}>");
            if (newlineAfter) sb.Append('\n');
        }

        // Whether a cell paragraph has to go out as its own element. The bare-inline form is kept for plain
        // cell text — it is what makes a one-line cell come back as one line — so only a paragraph carrying
        // something the bare form cannot express is promoted.
        private static bool NeedsOwnElement(Paragraph p)
            => p.IsListItem || p.IsQuote
               || (p.HeadingLevel >= 1 && p.HeadingLevel <= 6)
               || p.TextAlignment != TextAlignment.Left
               || p.Background != null
               || p.Indent > 0
               || (!double.IsNaN(p.LineSpacing) && p.LineSpacing > 0)
               || (!double.IsNaN(p.LineHeight) && p.LineHeight > 0)
               || p.MarginTop != 0 || p.MarginBottom != DefaultMarginBottom || p.MarginRight != 0;

        // An inline the reader gets nothing back from: an empty run (at most an empty <b></b>), or a picture with no image.
        private static bool EmitsNothing(Inline inline)
            => inline is Run { Text: null or "" } || (inline is InlineImage im && im.RawBytes == null && im.Image == null);

        // Emits a table as an HTML <table>. Shared by block tables and inline tables (milestone B). Cell
        // content emits every paragraph (separated by <br>), block images, and nested tables (recursing),
        // so the structure survives a copy to Word/HWP.
        private static double SumColumnWidths(TableBlock tb)
        {
            double w = 0;
            for (int c = 0; c < tb.Columns; c++) w += c < tb.ColumnWidths.Count ? tb.ColumnWidths[c] : 100;
            return w;
        }

        // `opensParagraph` says this inline table was the FIRST thing in its paragraph, so on import there
        // is no earlier paragraph of its own to rejoin — see the reader's data-are-opens handling.
        private static void EmitTable(StringBuilder sb, TableBlock tb, bool asInline = false, bool opensParagraph = false)
        {
            // `data-are-inline` is ours: HTML has no inline table, so an InlineTable came back from our own
            // export as a block table, splitting the paragraph it lived in. External HTML never carries the
            // attribute and keeps landing as a block table, as before.
            string mark = asInline ? " data-are-inline=\"1\"" : "";
            if (asInline && opensParagraph) mark += " data-are-opens=\"1\"";
            // A block table fills the text column; an inline table is a character-sized object, so
            // stretching it to 100% turned it into a full-width band on its own line in every consumer
            // but our own importer. Size it to its own columns and let it sit in the line instead.
            string sizing = asInline
                ? $"width:{(int)System.Math.Max(1, SumColumnWidths(tb))}px; display:inline-table; vertical-align:middle;"
                : "width:100%;";
            sb.Append($"<table{mark} border=\"1\" style=\"border-collapse:collapse; {sizing}\">\n");
            // Per-column widths as a <colgroup> so the import restores the exact column proportions
            // (without it every column came back at the default width — the table looked squished).
            if (tb.ColumnWidths.Count > 0)
            {
                sb.Append("<colgroup>");
                for (int c = 0; c < tb.Columns; c++)
                {
                    double cw = c < tb.ColumnWidths.Count ? tb.ColumnWidths[c] : 100;
                    sb.Append($"<col style=\"width:{(int)System.Math.Max(1, cw)}px\"/>");
                }
                sb.Append("</colgroup>\n");
            }
            for (int r = 0; r < tb.Rows; r++)
            {
                sb.Append("<tr>\n");
                for (int c = 0; c < tb.Columns; c++)
                {
                    if (tb.IsCovered(r, c)) continue; // covered cells are emitted via their anchor's span
                    var cell = tb.Cells[r][c];
                    var (cs, rs) = tb.SpanOf(r, c);
                    var span = (cs > 1 ? $" colspan=\"{cs}\"" : "") + (rs > 1 ? $" rowspan=\"{rs}\"" : "");
                    // The attribute form rather than CSS: it is what the peer writes (so the two produce
                    // the same bytes) and what Word and HWP actually honour on import.
                    if (cell.VerticalAlignment != CellVerticalAlignment.Top)
                        span += $" valign=\"{(cell.VerticalAlignment == CellVerticalAlignment.Center ? "middle" : "bottom")}\"";
                    if (cell.Background is ISolidColorBrush cbg)
                        sb.Append($"<td{span} style=\"background-color:{CssColor(cbg.Color)}\">");
                    else
                        sb.Append($"<td{span}>");
                    // <br> separates two CONSECUTIVE paragraphs emitted in the bare form. After a block
                    // element (an element-form paragraph, a nested table, an image, a rule) the paragraph
                    // boundary already exists, and an extra <br> there is not a separator at all — it
                    // parses back as a newline INSIDE the next paragraph and grows by one on every cycle.
                    // So the flag has to mean "the previous block was a BARE paragraph", not "some
                    // paragraph has been emitted".
                    bool prevWasBareParagraph = false;
                    // A cell can hold list items, so it needs its own nesting — opened and closed inside
                    // this <td>, never spanning cells, and tight because a newline here becomes content.
                    var cellLists = new ListNesting(sb, tight: true);
                    // <br> is not a paragraph boundary to the reader, so two plain paragraphs in one cell
                    // came back as ONE on every cycle — and the collapse is idempotent, which is exactly
                    // why a round-trip test never saw it. So a paragraph goes out as an ELEMENT whenever
                    // the bare form cannot represent it: more than one paragraph in the cell, or
                    // formatting on this one. A lone plain paragraph keeps the bare form, so the common
                    // cell's bytes do not change and the whitespace rules earned there still stand.
                    // An <img> is INLINE, so a bare paragraph followed by a block image in the same cell
                    // shared the image's line — the picture sat beside the text instead of under it.
                    // Counting paragraphs alone missed this: the cell has only ONE. <hr> and <table> are
                    // block-level and break the line by themselves, so only an image forces the issue.
                    bool needsElementForm = cell.Blocks.Count(b => b is Paragraph) > 1
                                            || cell.Blocks.Any(b => b is ImageBlock);
                    foreach (var cblk in cell.Blocks)
                    {
                        if (cblk is Paragraph styled && (needsElementForm || NeedsOwnElement(styled)))
                        {
                            // Element form: the paragraph's own formatting survives. It is block-level, so
                            // it is its own boundary and takes no <br> on either side.
                            if (styled.IsListItem) cellLists.Sync(styled.ListType, styled.ListMarker, styled.ListLevel);
                            else cellLists.CloseAll();
                            EmitParagraphElement(sb, styled, newlineAfter: false);
                            prevWasBareParagraph = false;
                        }
                        else if (cblk is Paragraph cpara)
                        {
                            cellLists.CloseAll();
                            if (prevWasBareParagraph) sb.Append("<br>");
                            prevWasBareParagraph = true;
                            // Same boundary rule as a top-level paragraph: a <td>'s content is parsed as
                            // inline, so a space at its end is dropped unless it goes out non-breaking.
                            bool opens = true; // as for a top-level paragraph
                            for (int i = 0; i < cpara.Inlines.Count; i++)
                            {
                                EmitInline(sb, cpara.Inlines[i], opens, i == cpara.Inlines.Count - 1);
                                if (!EmitsNothing(cpara.Inlines[i])) opens = false;
                            }
                        }
                        else if (cblk is ImageBlock cib && (cib.RawBytes != null || cib.Image != null))
                        { cellLists.CloseAll(); AppendImgTag(sb, cib.RawBytes, cib.MimeType, cib.RawBytes == null ? cib.Image : null, cib.Width, cib.Height, cib.AltText); prevWasBareParagraph = false; }
                        else if (cblk is TableBlock nt)
                        { cellLists.CloseAll(); EmitTable(sb, nt); prevWasBareParagraph = false; } // nested table
                        else if (cblk is DividerBlock)
                        { cellLists.CloseAll(); sb.Append("<hr/>"); prevWasBareParagraph = false; }
                    }
                    cellLists.CloseAll();
                    sb.Append("</td>\n");
                }
                sb.Append("</tr>\n");
            }
            // An inline table sits INSIDE a text line, so the pretty-printing newline after </table>
            // becomes a whitespace text node between the table and the text that follows it — which the
            // parser normalizes to a space, inserting one after every inline table on each save/load.
            sb.Append(asInline ? "</table>" : "</table>\n");
        }

        // Emits a single inline (Run with all its styling, an inline image, or an inline table) as HTML.
        // `opensParagraph`/`closesParagraph` mark the first and last inline of their paragraph. The first
        // drives the "this opened its own paragraph" marker on images and tables; the last gates the
        // trailing-space encoding, because HTML drops whitespace at the end of a block.
        private static void EmitInline(StringBuilder sb, Inline inline, bool opensParagraph = false, bool closesParagraph = false, int heading = 0)
        {
            if (inline is InlineImage im && (im.RawBytes != null || im.Image != null))
            {
                AppendImgTag(sb, im.RawBytes, im.MimeType, im.RawBytes == null ? im.Image : null, im.Width, im.Height, im.AltText, opensParagraph, inline: true);
                return;
            }
            // An inline table has no HTML inline equivalent; emit it as a <table> so its content survives
            // (it pastes as a block-level table into Word/HWP rather than truly in-line — best effort).
            if (inline is InlineTable itbl)
            {
                EmitTable(sb, itbl.Table, asInline: true, opensParagraph);
                return;
            }
            if (inline is not Run r || r.Text == null) return;

            // Escaped, so text that looked like markup ("<img onerror=…>") goes out as text, not a live tag.
            string t = TextEscape(r.Text);
            t = PreserveRunsOfSpaces(t);
            t = PreserveDroppableSpaces(t, closesParagraph);
            // A soft break (Shift+Enter) lives INSIDE a run as `\n`. HTML collapses that to a single
            // space, so without this the line break was lost on every export — while the reader turns
            // `<br>` back into `\n` (see the "br" branch in the parser), leaving the round trip lopsided.
            // Must run after PreserveDroppableSpaces, which finds the space in front of a `\n` while the
            // newline is still a character rather than a tag.
            t = t.Replace("\n", "<br/>", StringComparison.Ordinal);

            var styles = new System.Collections.Generic.List<string>();
            // Quote the family name: a multi-word value (e.g. Times New Roman) unquoted is invalid CSS,
            // and Word/HWP then drop the ENTIRE style declaration — taking size/colour with it.
            // Strip characters that would break the CSS string or declaration BEFORE AttrEscape so HTML entities
            // (&amp;, &quot;, …) emitted by AttrEscape keep their trailing ';'.
            if (!string.IsNullOrEmpty(r.FontFamily))
            {
                string cleanFam = SanitizeCssFontFamily(r.FontFamily);
                if (!string.IsNullOrEmpty(cleanFam)) styles.Add($"font-family:'{AttrEscape(cleanFam)}'");
            }
            // Size in pt, not px: Word/HWP clipboard import ignores px font-size (a well-known quirk) but
            // honours pt. The model already stores pt, so emit it directly — when it differs from what the
            // reader assumes for this element: the body default, or inside <h1>..<h6> the heading's size, which
            // the reader gives everything in it. 10pt in a heading would be dropped as "the default" and come
            // back at the heading's size.
            bool inHeading = HeadingStyle.IsHeading(heading);
            double assumed = inHeading ? HeadingStyle.Size(heading) : 10;
            if (r.FontSize > 0 && System.Math.Abs(r.FontSize - assumed) > 0.01)
                styles.Add($"font-size:{r.FontSize.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)}pt");
            // <h1>..<h6> is bold to every reader (browsers, Word, this one), so un-bolded heading text says so.
            // Bold is one bit: SemiBold and up (600+), as on the WinUI control (2026-11-09).
            if (inHeading && (int)r.FontWeight < 600) styles.Add("font-weight:normal");
            if (r.Foreground is ISolidColorBrush fg) styles.Add($"color:{CssColor(fg.Color)}");
            if (r.Background is ISolidColorBrush bg) styles.Add($"background-color:{CssColor(bg.Color)}");

            // `data-are-fg` says the colour on this span is the DOCUMENT'S, not a site's styling. The
            // reader paints links blue on top of whatever colour the source declared (a deliberate rule:
            // foreign pages give anchors dark or white button text that would vanish here), and that rule
            // used to eat the user's own choice of link colour on every save/load. The marker is what
            // tells the two apart — same idiom as data-are-inline. Emitted only where it can matter.
            bool markOwnColor = r.Foreground is ISolidColorBrush && !string.IsNullOrEmpty(r.NavigateUri);
            bool hasTag = !string.IsNullOrEmpty(r.Tag);
            if (styles.Count > 0 || hasTag)
            {
                string fgAttr = markOwnColor ? " data-are-fg=\"1\"" : "";
                string tagAttr = hasTag ? $" data-are-tag=\"{AttrEscape(r.Tag!)}\"" : "";
                string styleAttr = styles.Count > 0 ? $" style=\"{string.Join(";", styles)}\"" : "";
                t = $"<span{fgAttr}{tagAttr}{styleAttr}>{t}</span>";
            }
            // Underline/strikethrough as <u>/<s> TAGS, not CSS text-decoration: clipboard importers
            // (Word/HWP) reliably honour the tags but routinely drop CSS text-decoration — and an
            // unrecognized decoration declaration can make Word discard the whole style (losing colour).
            if (RunDecorations.Has(r.TextDecorations, TextDecorationLocation.Underline)) t = $"<u>{t}</u>";
            if (RunDecorations.Has(r.TextDecorations, TextDecorationLocation.Strikethrough)) t = $"<s>{t}</s>";
            if ((int)r.FontWeight >= 600) t = $"<b>{t}</b>";
            if (r.FontStyle == FontStyle.Italic) t = $"<i>{t}</i>";
            // The readers drop script links, but a host's SetHyperlink reaches here without passing one — the
            // same check, so no script link leaves in exported or clipboard HTML whatever put it in the document.
            if (!string.IsNullOrEmpty(r.NavigateUri) && SafeHref(r.NavigateUri) is { } href)
                t = $"<a href=\"{AttrEscape(href)}\">{t}</a>";
            sb.Append(t);
        }

        private static string SanitizeCssFontFamily(string family)
        {
            var sb = new StringBuilder(family.Length);
            foreach (char ch in family)
                if (ch >= ' ' && ch != '\'' && ch != ';' && ch != '\\') sb.Append(ch);
            return sb.ToString();
        }

        // Text content: & < > " as entities, everything past ASCII as a numeric reference by CODE POINT. HtmlEntity.Entitize
        // numbers UTF-16 units, so an emoji went out as two surrogate references (&#55357;&#56832;), which every HTML
        // reader but ours turns into two U+FFFD.
        private static string TextEscape(string s)
        {
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                if (ch == '&') sb.Append("&amp;");
                else if (ch == '<') sb.Append("&lt;");
                else if (ch == '>') sb.Append("&gt;");
                else if (ch == '"') sb.Append("&quot;");
                else if (ch > 127)
                {
                    int cp = char.IsSurrogatePair(s, i) ? char.ConvertToUtf32(ch, s[++i]) : ch;
                    sb.Append("&#").Append(cp).Append(';');
                }
                else sb.Append(ch);
            }
            return sb.ToString();
        }

        // Escapes a value placed inside a DOUBLE-quoted HTML attribute (style/href/src). Double quotes
        // are used throughout the export because clipboard-HTML consumers (Word/HWP) parse single-quoted
        // attributes unreliably — single-quoted style attributes were silently dropped on paste.
        private static string AttrEscape(string s) =>
            s.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");

        // CSS-safe color: #RRGGBB when opaque, else rgba(). (Avalonia's Color.ToString() is #AARRGGBB, invalid in CSS.)
        private static string CssColor(Color c) =>
            c.A == 255
                ? $"#{c.R:X2}{c.G:X2}{c.B:X2}"
                : $"rgba({c.R},{c.G},{c.B},{(c.A / 255.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)})";

        // HTML collapses a run of whitespace to ONE space, so `a  b` came back as `a b` — the editor's own
        // double space, gone on the first save/load. Encode every space that FOLLOWS a space as &nbsp;,
        // which is what Word emits and what every browser renders identically.
        //
        // Why alternate instead of making them all non-breaking: a solid run of &nbsp; is unbreakable, so
        // a line padded with spaces would refuse to wrap and push the layout wide. Keeping the first space
        // of each run collapsible leaves a legal wrap point exactly where one belongs.
        //
        // Only runs of two or more are touched, so ordinary prose exports byte-for-byte as before.
        private static string PreserveRunsOfSpaces(string s)
        {
            if (s.Length < 2 || !s.Contains("  ", StringComparison.Ordinal)) return s;
            var sb = new StringBuilder(s.Length + 16);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == ' ' && i > 0 && s[i - 1] == ' ') sb.Append("&nbsp;");
                else sb.Append(s[i]);
            }
            return sb.ToString();
        }

        // Spaces that land where HTML throws whitespace away, made non-breaking so they come back. Three
        // positions, all found by a fuzz rather than by reading:
        //
        // · Before a soft break. `t.Replace("\n", "<br/>")` splits the run's text, so `" \nx"` leaves a
        //   whitespace-ONLY text node in front of the <br/>; when that node opens the paragraph there is
        //   no previous inline to hang a separator on and the space is simply gone.
        // · At the very end of a block, which HTML drops outright. A paragraph ending in a plain `" "` run
        //   — what MergeCells leaves when it joins a covered cell — lost it on every other round trip.
        // · A run of NOTHING BUT SPACES, wherever it sits. It goes out as a whitespace-only text node and
        //   the reader cannot tell that from a pretty-printer's indentation, so its separator logic
        //   decides the fate of authored content. A run made only of spaces is authored by construction —
        //   it exists as its own run — so it is written as content and the question never arises.
        //   Cost, accepted: that one space is non-breaking, so a line cannot wrap at it.
        //
        // Deliberately NOT every boundary space: making every run-boundary space non-breaking would weld
        // words together and stop the line wrapping between them, which is the one thing &nbsp; must not
        // be used for. Encoding the leading spaces of any opening run was tried in the port and reverted —
        // it turned one leading space into two on the next cycle in 71 of 3000 fuzz seeds.
        private static string PreserveDroppableSpaces(string s, bool atEnd)
        {
            if (s.Length == 0) return s;
            if (s.AsSpan().TrimStart(' ').Length == 0)
                return string.Concat(Enumerable.Repeat("&nbsp;", s.Length));
            if (s.Contains(" \n", StringComparison.Ordinal))
            {
                var sb = new StringBuilder(s.Length + 16);
                for (int i = 0; i < s.Length; i++)
                {
                    if (s[i] == ' ' && i + 1 < s.Length && s[i + 1] == '\n') sb.Append("&nbsp;");
                    else sb.Append(s[i]);
                }
                s = sb.ToString();
            }
            if (!atEnd || s.Length == 0 || s[^1] != ' ') return s;
            int j = s.Length;
            while (j > 0 && s[j - 1] == ' ') j--;
            return s[..j] + string.Concat(Enumerable.Repeat("&nbsp;", s.Length - j));
        }

        // Emits a data: URI <img>. RawBytes (with their MIME type) are used verbatim when present;
        // a bitmap set without bytes is PNG-encoded as before.
        // `opensParagraph` carries the same meaning as it does for an inline table: this image was the
        // FIRST thing in its paragraph, so on import there is no earlier paragraph of its own to rejoin.
        private static void AppendImgTag(StringBuilder sb, byte[]? raw, string? mime, Avalonia.Media.Imaging.Bitmap? bmp, double w, double h, string? alt = null, bool opensParagraph = false, bool inline = false)
        {
            byte[] data;
            string m;
            if (raw != null)
            {
                data = raw;
                m = ImageMime.Safe(mime ?? "image/png", raw); // it goes into the attribute as it is
            }
            else if (bmp != null)
            {
                try
                {
                    using var ms = new System.IO.MemoryStream();
                    bmp.Save(ms, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    data = ms.ToArray();
                }
                catch (Exception ex) { RichEditorDiagnostics.Report(ex); return; }
                m = "image/png";
            }
            else return;
            sb.Append("<img src=\"data:").Append(m).Append(";base64,");
            AppendBase64(sb, data);
            sb.Append('"');
            if (!double.IsNaN(w) && w > 0) sb.Append(" width=\"").Append((int)w).Append('"');
            if (!double.IsNaN(h) && h > 0) sb.Append(" height=\"").Append((int)h).Append('"');
            // The accessibility description. Standard HTML, so it also survives a paste into anything
            // else that understands <img alt>.
            if (!string.IsNullOrEmpty(alt)) sb.Append(" alt=\"").Append(AttrEscape(alt)).Append('"');
            if (opensParagraph) sb.Append(" data-are-opens=\"1\"");
            // Ours: which the picture was. The reader otherwise decides by size (under 64 px = inline), so an inline
            // picture made bigger came back a block that split its line, and a small block came back inline.
            sb.Append(inline ? " data-are-inline=\"1\"" : " data-are-block=\"1\"");
            sb.Append("/>");
        }

        // Base64 straight into the builder, a slice at a time: no string of the whole payload is ever made.
        // Slices are whole multiples of 3 bytes, so no padding appears between them.
        internal static void AppendBase64(StringBuilder sb, ReadOnlySpan<byte> data)
        {
            const int SliceBytes = 3 * 16 * 1024;
            char[] chars = System.Buffers.ArrayPool<char>.Shared.Rent(SliceBytes / 3 * 4);
            try
            {
                while (!data.IsEmpty)
                {
                    var slice = data[..Math.Min(SliceBytes, data.Length)];
                    Convert.TryToBase64Chars(slice, chars, out int written);
                    sb.Append(chars, 0, written);
                    data = data[slice.Length..];
                }
            }
            finally { System.Buffers.ArrayPool<char>.Shared.Return(chars); }
        }
    }
}

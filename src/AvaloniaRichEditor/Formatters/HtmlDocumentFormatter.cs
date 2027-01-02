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
    public static partial class HtmlDocumentFormatter
    {
        // Tags that introduce/contain block-level structure. Their presence means we must
        // recurse rather than flatten a container's whole subtree into one paragraph.
        private static readonly HashSet<string> BlockOrMedia = new(StringComparer.OrdinalIgnoreCase)
        {
            "div","p","table","ul","ol","li","img","h1","h2","h3","h4","h5","h6",
            "section","article","figure","figcaption","header","footer","main","aside","tr","blockquote","hr","pre",
            // Without these a <dl> ran together ("TermDefinition"), as did two <address> or <center> lines.
            "dl","dt","dd","address","center","nav","form","fieldset","legend","details","summary"
        };

        // Block-level leaf tags that map to their own Paragraph when they have no nested blocks.
        private static readonly HashSet<string> BlockLeaf = new(StringComparer.OrdinalIgnoreCase)
        {
            "p","h1","h2","h3","h4","h5","h6","li","blockquote","div","section","article",
            "figure","figcaption","header","footer","main","aside","pre","caption",
            "dl","dt","dd","address","center","nav","form","fieldset","legend","details","summary"
        };

        // Shared across all parses: a new HttpClient per <img> leaks sockets. Auto-redirect and cookies are
        // disabled, and ConnectCallback resolves + validates the target IP directly on the socket to prevent
        // DNS rebinding (TOCTOU) and SSRF against loopback/private/link-local hosts.
        internal static readonly System.Net.Http.SocketsHttpHandler RemoteImageHandler = new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            // Through a proxy ConnectCallback gets the proxy's endpoint, so the IP check would vet the proxy and let
            // the proxy reach any host (and block everything when the proxy itself sits on a private address).
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectCallback = ConnectSafeRemoteAsync,
        };
        private static readonly System.Net.Http.HttpClient Http = new(RemoteImageHandler) { Timeout = TimeSpan.FromSeconds(5) };

        private static async System.Threading.Tasks.ValueTask<System.IO.Stream> ConnectSafeRemoteAsync(
            System.Net.Http.SocketsHttpConnectionContext context, System.Threading.CancellationToken ct)
        {
            string host = context.DnsEndPoint.Host;
            System.Net.IPAddress[] addresses;
            if (System.Net.IPAddress.TryParse(host, out var literalIp))
            {
                addresses = [literalIp];
            }
            else
            {
                addresses = await System.Net.Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
                if (addresses.Length == 0)
                    throw new System.Net.Http.HttpRequestException("Remote host resolved to no addresses.");
            }
            foreach (var ip in addresses)
                if (IsPrivateOrRestrictedAddress(ip))
                    throw new System.Net.Http.HttpRequestException("Blocked remote image connection to restricted IP.");

            Exception? lastError = null;
            foreach (var ip in addresses)
            {
                var socket = new System.Net.Sockets.Socket(ip.AddressFamily, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp)
                {
                    NoDelay = true
                };
                try
                {
                    await socket.ConnectAsync(new System.Net.IPEndPoint(ip, context.DnsEndPoint.Port), ct).ConfigureAwait(false);
                    return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
                }
                catch (Exception ex)
                {
                    socket.Dispose();
                    lastError = ex;
                }
            }
            throw lastError ?? new System.Net.Http.HttpRequestException("Unable to connect to remote host.");
        }
        private static readonly TimeSpan RemoteImageBudget = TimeSpan.FromSeconds(5);
        private const int MaxRemoteRedirects = 5;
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
        [ThreadStatic] private static System.Collections.Generic.Dictionary<HtmlNode, bool>? _preservedMemo;
        // Per-parse memo of what a style attribute makes of the format around it: the cells of a pasted sheet all have the same one.
        [ThreadStatic] private static System.Collections.Generic.Dictionary<StyledFormat, StyledFormat>? _styleMemo;
        private readonly record struct StyledFormat(string? StyleAttr, FontWeight Weight, FontStyle Style, IBrush? Color, double Size, IBrush? Background, string? Family, bool Underline, bool Strike);
        [ThreadStatic] private static ImportCellBudget? _cellBudget; // the parse's, shared by all its tables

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
            _cellBudget = new ImportCellBudget();
            var doc = LoadHtmlDoc(html);
            try { return Finish(BuildDocument(doc, html)); }
            finally { _blockOrMediaMemo = _preservedMemo = null; _styleMemo = null; _cellBudget = null; } // don't retain the DOM past the parse
        }

        // The reader writes every heading's bold and size onto its runs (HeadingSize, from the <h1>..<h6> it came from), so the
        // document is marked as carrying them: the editor must not convert it again — that would re-bold heading text this
        // library exported un-bolded (font-weight:normal).
        // One run per source node fragments a line that the model would otherwise hold as one run — an &nbsp;, an <a> that
        // carries no formatting, the text of a table this parse flattened. The export then welds those neighbours back into a
        // single text node, so importing our own export twice gave two different run lists for the same text.
        private static FlowDocument Finish(FlowDocument doc)
        {
            doc.HeadingFormatsApplied = true;
            Controls.RichEditor.NormalizeLineBreaks(doc);
            var all = new List<Paragraph>();
            TextRange.CollectParagraphs(doc.Blocks, all);
            foreach (var p in all) FoldSourceBreaks(p);
            TextRange.CoalesceAll(doc);
            return doc;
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
            var doc = LoadHtmlDoc(html);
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
            _cellBudget = new ImportCellBudget();
            try { return Finish(BuildDocument(doc, html)); }
            finally { _prefetchedRemoteImages = null; _blockOrMediaMemo = _preservedMemo = null; _styleMemo = null; _cellBudget = null; }
        }

        private static HtmlDocument LoadHtmlDoc(string html)
        {
            // No id index: nothing here looks elements up by id, and keeping it makes removing a subtree walk that
            // subtree recursively (HtmlNode.RemoveAllIDforNode) — the very overflow CapDepth exists to prevent.
            // No syntax check: it makes a list of errors, which nothing here reads, and changes nothing in the tree.
            var doc = new HtmlDocument { OptionUseIdAttribute = false, OptionCheckSyntax = false, OptionMaxNestedChildNodes = MaxParseDepth };
            try { doc.LoadHtml(html); }
            catch (Exception ex) when (ex.GetType() == typeof(Exception)) { EndWithTheText(doc, html); } // MaxParseDepth: it has no type of its own
            if (html.Contains("<tr", StringComparison.OrdinalIgnoreCase)) { LiftRows(doc); WrapOrphanRows(doc); }
            CapDepth(doc.DocumentNode);
            DropHidden(doc.DocumentNode);
            if (html.Contains("<tr", StringComparison.OrdinalIgnoreCase) || html.Contains("<table", StringComparison.OrdinalIgnoreCase)) MoveLooseText(doc);
            return doc;
        }

        // A row that stands in a cell of another one with no <table> of its own there ("<tr><td>a<div><tr><td>b"), which is no
        // HTML: a browser ends the cell at it, and the row comes after the one it was in. Left where it was, it was read as a row
        // of the table and once more as what the cell holds.
        private static void LiftRows(HtmlDocument doc)
        {
            List<(HtmlNode Row, HtmlNode Around)>? inside = null;
            var stack = new Stack<(HtmlNode Node, HtmlNode? Row, bool InCell)>(); // the outermost row (or caption) around a node, up to its table
            stack.Push((doc.DocumentNode, null, false));
            while (stack.Count > 0)
            {
                var (node, row, inCell) = stack.Pop();
                if (node.Name == "table") (row, inCell) = (null, false);
                else if (node.Name == "caption" && row == null) (row, inCell) = (node, true); // ends at a row likewise
                else if (node.Name is "td" or "th") inCell = row != null;
                else if (node.Name == "tr" && node.ChildNodes.Any(c => c.Name is "td" or "th"))
                {
                    if (inCell) (inside ??= new()).Add((node, row!));
                    row ??= node;
                }
                for (int i = node.ChildNodes.Count - 1; i >= 0; i--) stack.Push((node.ChildNodes[i], row, inCell));
            }
            if (inside == null) return;

            // Each list of children is put together once, however many rows come and go: there may be very many.
            doc.OptionMaxNestedChildNodes = 0;
            var taken = inside.Select(i => i.Row).ToHashSet();
            foreach (var from in inside.Select(i => i.Row.ParentNode).ToHashSet()) Rebuild(from, n => taken.Contains(n) ? Array.Empty<HtmlNode>() : new[] { n });
            var after = inside.ToLookup(i => i.Around, i => i.Row);
            foreach (var to in inside.Select(i => i.Around.ParentNode).ToHashSet()) Rebuild(to, n => after[n].Prepend(n));
        }

        private static void Rebuild(HtmlNode parent, Func<HtmlNode, IEnumerable<HtmlNode>> become)
        {
            var children = parent.ChildNodes.ToArray();
            parent.ChildNodes.Clear();
            foreach (var child in children)
                foreach (var n in become(child)) parent.ChildNodes.Append(n);
        }

        // What stands in a table and in no cell of it is no HTML either, and a browser shows it in front of the table. It was
        // dropped: "<table><tr><td>a</td></tr>Note</table>" lost the note, and a table with no row in it all it held.
        private static void MoveLooseText(HtmlDocument doc)
        {
            // Nearly every page has nothing of the kind: looked for first, without making anything.
            bool any = false;
            var open = new Stack<HtmlNode>();
            open.Push(doc.DocumentNode);
            while (open.Count > 0)
            {
                var node = open.Pop();
                bool table = node.Name is "table" or "tbody" or "thead" or "tfoot", row = node.Name == "tr", caption = node.Name != "table";
                var kids = node.ChildNodes;
                for (int i = 0; i < kids.Count; i++)
                {
                    var n = kids[i];
                    if (n.NodeType == HtmlNodeType.Text) any |= (table || row) && !IsCollapsibleWhitespace(n.InnerText);
                    else if (table && n.Name == "caption") { any |= caption; caption = true; } // one is read, and only the table's own
                    else if (table) any |= n.Name is not ("tr" or "tbody" or "thead" or "tfoot" or "col" or "colgroup") && !IsIgnored(n.Name);
                    else if (row) any |= n.Name is not ("td" or "th") && !IsIgnored(n.Name);
                    if (n.HasChildNodes) open.Push(n);
                }
                if (any) break;
            }
            if (!any) return;

            var tables = new List<HtmlNode>();
            var holdsRows = new HashSet<HtmlNode>(); // between a row with cells and its table
            var saying = new HashSet<HtmlNode>();    // with text or a picture in it
            open.Clear();
            open.Push(doc.DocumentNode);
            while (open.Count > 0)
            {
                var node = open.Pop();
                if (node.Name == "table") tables.Add(node);
                if (node.Name == "tr" && node.ChildNodes.Any(c => c.Name is "td" or "th"))
                    for (var n = node; n != null && n.Name != "table" && holdsRows.Add(n);) n = n.ParentNode;
                if (node.Name == "img" || (node.NodeType == HtmlNodeType.Text && !IsCollapsibleWhitespace(node.InnerText)))
                    for (var n = node; n != null && saying.Add(n);) n = n.ParentNode;
                if (!IsIgnored(node.Name))
                    for (int i = node.ChildNodes.Count - 1; i >= 0; i--) open.Push(node.ChildNodes[i]);
            }

            doc.OptionMaxNestedChildNodes = 0;
            var loose = new Dictionary<HtmlNode, List<HtmlNode>>();
            foreach (var table in tables)
            {
                var order = new List<HtmlNode>();
                var from = new HashSet<HtmlNode>();
                var caption = table.ChildNodes.FirstOrDefault(n => n.Name == "caption"); // the one that is read
                open.Clear();
                open.Push(table);
                while (open.Count > 0)
                {
                    var part = open.Pop();
                    if (part != table && !holdsRows.Contains(part))
                    {
                        if (part == caption || !saying.Contains(part)) continue;
                        order.Add(part);
                        from.Add(part.ParentNode);
                        if (part.Name is "td" or "th") part.Name = "div"; // a cell of no row, and not of one it may come to stand in
                        continue;
                    }
                    for (int i = part.ChildNodes.Count - 1; i >= 0; i--)
                        if (!(part.Name == "tr" && part.ChildNodes[i].Name is "td" or "th")) open.Push(part.ChildNodes[i]);
                }
                if (order.Count == 0) continue;
                var taken = order.ToHashSet();
                foreach (var parent in from) Rebuild(parent, n => taken.Contains(n) ? Array.Empty<HtmlNode>() : new[] { n });
                loose[table] = order;
            }
            foreach (var parent in loose.Keys.Select(t => t.ParentNode).Where(p => p != null).ToHashSet()) Rebuild(parent, InFront);

            IEnumerable<HtmlNode> InFront(HtmlNode n) => loose.TryGetValue(n, out var before) ? before.SelectMany(InFront).Append(n) : new[] { n };
        }

        // Excel's CF_HTML fragment markers sit inside the <table>, leaving rows with no table around them: they get one, and
        // nothing beside them does. Told by the elements: a "<tr" in a comment, a script or an attribute is no row, and with
        // the whole source put in a table for it, everything the page said was lost. The same as the WinUI control.
        private static void WrapOrphanRows(HtmlDocument doc)
        {
            var rows = new List<HtmlNode>();
            var saying = new HashSet<HtmlNode>(); // those with text in them, as InnerText tells it: a title has some
            var stack = new Stack<HtmlNode>();
            stack.Push(doc.DocumentNode);
            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (node.Name == "table") return;
                if (node.Name == "tr" && IsRow(node)) rows.Add(node);
                if (node.NodeType == HtmlNodeType.Text && node.ParentNode.Name is not ("script" or "style") && !IsCollapsibleWhitespace(node.InnerText))
                    for (var n = node; n != null && saying.Add(n);) n = n.ParentNode;
                for (int i = node.ChildNodes.Count - 1; i >= 0; i--) stack.Push(node.ChildNodes[i]);
            }

            var done = new HashSet<HtmlNode>();
            foreach (var row in rows)
            {
                var around = row.ParentNode;
                while (around.Name is "tbody" or "thead" or "tfoot") around = around.ParentNode;
                if (!done.Add(around) || around.AncestorsAndSelf("table").Any()) continue;

                var children = around.ChildNodes.ToArray(); // put back in one pass: there may be very many
                around.ChildNodes.Clear();
                for (int i = 0; i < children.Length;)
                {
                    int to = i;
                    bool any = false;
                    for (; to < children.Length; to++)
                        if (IsRow(children[to])) any = true;
                        else if (!BesideRows(children[to])) break;
                    var into = around.ChildNodes;
                    if (any)
                    {
                        var table = doc.CreateElement("table");
                        into.Append(table);
                        into = table.ChildNodes;
                    }
                    else if (to == i) to++;
                    for (; i < to; i++) into.Append(children[i]);
                }
            }

            // With a cell in it: the text of a <tr> that has none would be lost in a table.
            static bool IsRow(HtmlNode n) => n.Name == "tr" ? n.ChildNodes.Any(c => c.Name is "td" or "th")
                : n.Name is "tbody" or "thead" or "tfoot" && n.ChildNodes.Any(IsRow);
            bool BesideRows(HtmlNode n) => n.NodeType == HtmlNodeType.Comment || n.Name is "col" or "colgroup" or "caption"
                || (n.NodeType == HtmlNodeType.Text || n.Name == "tr") && !saying.Contains(n);
        }

        // How deep the walkers below may recurse. They recurse once per DOM level, and 2,000 nested <div>s — 11 KB
        // of markup — overflowed the stack (measured, round 35): a StackOverflowException cannot be caught, so
        // one paste took the host application down. Far deeper than any real page, and also the bound on how
        // deeply imported tables nest (a table is three levels: table, tr, td), which the renderer recurses through too.
        internal const int MaxDomDepth = 128;

        // How deep the parser goes. No page comes near it, and none of the elements down there are kept (MaxDomDepth): from there on
        // the source gives its text and no more.
        internal const int MaxParseDepth = 1000;

        // Puts the text of what the parser had not read yet where it stopped: at the node it was adding, the last one of all.
        private static void EndWithTheText(HtmlDocument doc, string html)
        {
            var last = doc.DocumentNode;
            while (last.LastChild != null) last = last.LastChild;
            for (var n = last.ParentNode; n != null; n = n.ParentNode) if (IsIgnored(n.Name) && n.Name != "head") last = n; // in a <script>: from its tag on
            var text = new StringBuilder();
            for (int at = last.StreamPosition; at < html.Length;)
            {
                int tag = html.IndexOf('<', at);
                text.Append(html, at, (tag < 0 ? html.Length : tag) - at);
                if (tag < 0) break;
                at = tag + 1;
                if (at == html.Length || !(char.IsLetter(html[at]) || html[at] is '/' or '!' or '?')) { text.Append('<'); continue; }
                int name = at;
                while (name < html.Length && char.IsLetter(html[name])) name++;
                string element = html[at..name];
                string end = string.CompareOrdinal(html, at, "!--", 0, 3) == 0 ? "-->"
                    : IsIgnored(element) && element.ToLowerInvariant() is not ("meta" or "link") ? $"</{element}>" : ">";
                at = html.IndexOf(end, at, StringComparison.OrdinalIgnoreCase) is >= 0 and var found ? found + end.Length : html.Length;
            }
            doc.OptionMaxNestedChildNodes = 0;
            var around = last.ParentNode;
            around.ChildNodes.RemoveAt(around.ChildNodes.Count - 1);
            around.ChildNodes.Append(doc.CreateTextNode(text.ToString()));
        }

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
            "#comment" or "script" or "style" or "head" or "meta" or "link" or "template" or "title" or "svg" or "select";

        // What a browser does not show — a mail's preheader, a page's closed menus — came in as text (round 37).
        // Emptied and renamed to an element that is ignored, not taken out: HtmlNode.Remove looks its node up among its
        // siblings (40,000 of them took seconds), and markup with nothing else in it was read as plain text. A <col> stays: its
        // cells are there (ParseTable).
        private static void DropHidden(HtmlNode root)
        {
            // Walked with a stack of its own: Descendants() makes an enumerator for every node, text included, and with the
            // search below run on every element this pass was a seventh of all that reading a page allocated.
            List<HtmlNode>? hidden = null;
            var open = new Stack<HtmlNode>();
            open.Push(root);
            while (open.Count > 0)
            {
                var kids = open.Pop().ChildNodes;
                for (int i = 0; i < kids.Count; i++)
                {
                    var n = kids[i];
                    if (n.NodeType != HtmlNodeType.Element) continue;
                    KeepOneOfEachProperty(n);
                    if (n.Name is not ("col" or "colgroup") && IsHidden(n)) (hidden ??= new()).Add(n);
                    if (n.HasChildNodes) open.Push(n);
                }
            }
            if (hidden == null) return;
            foreach (var n in hidden)
            {
                n.RemoveAllChildren();
                n.Name = "template";
            }
        }

        // ("none" has to be in the style for display to be none, and few styles have it: the search is not run on the others.)
        private static bool IsHidden(HtmlNode n)
        {
            if (!n.HasAttributes) return false;
            if (n.Attributes.Contains("hidden") || (n.Name == "br" && IsClosingMarker(n))) return true;
            string style = Attr(n, "style");
            return style.Contains("none", StringComparison.OrdinalIgnoreCase)
                   && RxDisplay.Match(style) is { Success: true } m && m.Groups[1].Value.Equals("none", StringComparison.OrdinalIgnoreCase);
        }

        // <br class="Apple-interchange-newline">, which Chrome and Safari put last in what they copy and Google Docs always
        // does: it says the copied text ended with its paragraph. Read as a line it was a blank one under every paste. (In front
        // of the text it says the same of the paragraph before, and there the break is real.)
        private static bool IsClosingMarker(HtmlNode br)
        {
            if (!Attr(br, "class").Contains("Apple-interchange-newline", StringComparison.OrdinalIgnoreCase)) return false;
            for (HtmlNode? n = br; n != null; n = n.ParentNode)
                if (!IsLastOfItsNode(n)) return false;
            return true;
        }

        // Of two declarations of one property in a style attribute the last is the one that counts, or the last that says
        // !important. Everything here reads the first it finds, so the others are taken out of the attribute before anything
        // reads it. A value nothing here can read counts only when there is no other: pages write one for old browsers in front
        // of it ("color:#333;color:var(--ink)", "font-size:16px;font-size:2vw").
        private static void KeepOneOfEachProperty(HtmlNode n)
        {
            if (!n.HasAttributes || n.Attributes["style"] is not { Value: { Length: > 0 } raw } attribute) return;
            string style = raw.Contains('&') ? Decode(raw) : raw;
            var all = Declarations(style);
            if (all == null) return;
            var chosen = new Dictionary<string, (int At, int Rank)>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < all.Count; i++)
            {
                var (start, colon, end) = all[i];
                string property = PropertyKey(style.AsSpan(start, colon - start).Trim()).ToString();
                var value = style.AsSpan(colon + 1, end - colon - 1).Trim();
                int rank = (IsReadableValue(property, value) ? 2 : 0) + (value.Contains('!') && RxImportant.IsMatch(value) ? 1 : 0);
                if (!chosen.TryGetValue(property, out var best) || rank >= best.Rank) chosen[property] = (i, rank);
            }
            if (chosen.Count == all.Count) return;
            var kept = new StringBuilder(style.Length);
            foreach (var (at, _) in chosen.Values.OrderBy(c => c.At))
                kept.Append(style, all[at].Start, all[at].End - all[at].Start).Append(';');
            attribute.Value = kept.Replace("&", "&amp;").ToString(); // as it stands in the source: Attr decodes it
        }

        // Where the declarations of a style stand, or null when no property is in it twice. A ';' in quotes or parentheses is
        // part of a value.
        private static List<(int Start, int Colon, int End)>? Declarations(string style)
        {
            List<(int Start, int Colon, int End)>? all = null;
            int start = 0, colon = -1, depth = 0;
            char quote = '\0';
            for (int i = 0; i <= style.Length; i++)
            {
                char ch = i < style.Length ? style[i] : ';';
                if (i < style.Length)
                {
                    if (quote != '\0') { if (ch == quote) quote = '\0'; continue; }
                    if (ch is '"' or '\'') { quote = ch; continue; }
                    if (ch == '(') depth++;
                    else if (ch == ')') depth = Math.Max(0, depth - 1);
                    if (ch == ':' && colon < 0) colon = i;
                    if (ch != ';' || depth > 0) continue;
                }
                if (colon >= 0) (all ??= new()).Add((start, colon, i));
                (start, colon) = (i + 1, -1);
            }
            if (all is not { Count: > 1 }) return null;
            // Nearly every style has a handful and none of them twice: found out without making a string of any.
            if (all.Count > 24) return all;
            for (int i = 1; i < all.Count; i++)
                for (int k = 0; k < i; k++)
                    if (Property(all[i]).Equals(Property(all[k]), StringComparison.OrdinalIgnoreCase)) return all;
            return null;

            ReadOnlySpan<char> Property((int Start, int Colon, int End) d) => PropertyKey(style.AsSpan(d.Start, d.Colon - d.Start).Trim());
        }

        // The shorthand and the one property of it that is read here set the same thing.
        private static ReadOnlySpan<char> PropertyKey(ReadOnlySpan<char> name)
            => name.Equals("background-color", StringComparison.OrdinalIgnoreCase) ? "background"
               : name.Equals("text-decoration-line", StringComparison.OrdinalIgnoreCase) ? "text-decoration" : name;

        private static bool IsReadableValue(string property, ReadOnlySpan<char> value)
        {
            property = property.ToLowerInvariant();
            if (property == "display") return true; // whatever is not "none" is shown
            if (value.IsEmpty || (value.Length > 1 && value[0] == '-' && char.IsAsciiLetter(value[1]))) return false; // -webkit-center
            string v = RxImportant.Replace(value.ToString(), "").Trim().ToLowerInvariant();
            for (int open = v.IndexOf('('); open >= 0; open = v.IndexOf('(', open + 1))
            {
                int name = open;
                while (name > 0 && (char.IsAsciiLetterOrDigit(v[name - 1]) || v[name - 1] == '-')) name--;
                if (v[name..open] is "url") break; // the rest is an address
                if (v[name..open] is not ("" or "rgb" or "rgba" or "hsl" or "hsla")) return false; // var, calc, a gradient, oklch
            }
            if (property == "color" && v is not ("inherit" or "initial" or "unset" or "revert" or "currentcolor"))
                return ColorUtil.Parse(v, css: true) is { A: > 0 }; // text that is not to be seen has its look from something else
            int digits = v.Length > 0 && v[0] is '-' or '+' ? 1 : 0, unit = digits;
            while (unit < v.Length && (char.IsAsciiDigit(v[unit]) || v[unit] == '.')) unit++;
            if (unit == digits) return !(property is "width" or "height" && v.EndsWith("-content", StringComparison.Ordinal));
            string suffix = v[unit..].Trim();
            bool length = suffix is "px" or "pt" or "pc" or "in" or "cm" or "mm" or "em" or "rem";
            return property switch // the units each is read in
            {
                "height" => suffix == "px",
                "width" => length,
                "margin-left" or "padding-left" => length || suffix == "",
                "font-size" => length || suffix is "" or "%",
                "line-height" => suffix is "" or "px" or "%",
                _ => true,
            };
        }

        private static FlowDocument BuildDocument(HtmlDocument doc, string html)
        {
            var flowDoc = new FlowDocument();
            var root = doc.DocumentNode.Descendants("body").FirstOrDefault() ?? doc.DocumentNode;
            WalkBlocks(root, flowDoc, inherited: InheritedTextStyle.FromBlockLeaf(root, root.Name, InheritedTextStyle.Default));
            TableNesting.Flatten(flowDoc.Blocks, TableNesting.Max);

            if (flowDoc.Blocks.Count == 0)
            {
                // The fallback is for input that was never markup — a caller handing us plain text should
                // get that text, not an empty document. It must NOT fire for input that WAS markup and
                // simply had no content: our own export of an empty document is `<p style="…"></p>`, whose
                // walk yields no block, and dumping the source then put the editor's own tags on screen as
                // literal body text (save an empty document as HTML, reopen it, and there they were).
                // An element node anywhere is the discriminator: markup in, empty paragraph out. (Of the whole input: an empty
                // <body> holds none.)
                bool wasMarkup = doc.DocumentNode.Descendants().Any(n => n.NodeType == HtmlNodeType.Element);
                var p = new Paragraph();
                if (!wasMarkup) p.Inlines.Add(new Run { Text = Decode(html) });
                flowDoc.Blocks.Add(p);
            }
            return flowDoc;
        }

        // Downloads every distinct remote <img src="http…"> concurrently, sharing one 5 s budget for
        // the whole batch. Failures/timeouts map to null (the image is skipped, the rest is kept).
        internal static async System.Threading.Tasks.Task<System.Collections.Generic.Dictionary<string, byte[]?>> PrefetchRemoteImagesAsync(HtmlDocument doc)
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
                // Follow redirects manually so every hop is re-checked for SSRF (non-http(s) or private/loopback IP).
                try
                {
                    if (!Uri.TryCreate(url, UriKind.Absolute, out var current)) return (url, null);
                    for (int hop = 0; hop <= MaxRemoteRedirects; hop++)
                    {
                        if (!IsSafeRemoteUri(current)) return (url, null);
                        using var resp = await Http.GetAsync(current, System.Net.Http.HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                        int code = (int)resp.StatusCode;
                        if (code is 301 or 302 or 303 or 307 or 308)
                        {
                            var loc = resp.Headers.Location;
                            if (loc == null || hop == MaxRemoteRedirects) return (url, null);
                            if (!Uri.TryCreate(current, loc, out var next)) return (url, null);
                            current = next;
                            continue;
                        }
                        if (!resp.IsSuccessStatusCode) return (url, null);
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
                    return (url, null);
                }
                catch (Exception ex) { RichEditorDiagnostics.Report(ex); return (url, null); }
            }
            foreach (var (url, bytes) in await System.Threading.Tasks.Task.WhenAll(urls.Select(Fetch)).ConfigureAwait(false))
                result[url] = bytes;
            return result;
        }

        // The text style a block element gives everything inside it: a <p style="color:red;font-size:14pt">, an <li> or an
        // <h1> passes its run formatting down. Background is an inline wrapper's only: on a block element it is
        // the paragraph's (ApplyBlockLeafFormat), not its runs'.
        private readonly struct InheritedTextStyle
        {
            public FontWeight Weight { get; init; }
            public FontStyle Style { get; init; }
            public IBrush? Color { get; init; }
            public double Size { get; init; }
            public string? Family { get; init; }
            public bool Underline { get; init; }
            public bool Strike { get; init; }
            public IBrush? Background { get; init; }
            /// <summary>The table cell's alignment, for the paragraphs in it that state none.</summary>
            public TextAlignment Align { get; init; }
            /// <summary>The marker of a host's own (<see cref="Run.Tag"/>) on an inline wrapper around a picture.</summary>
            public string? Tag { get; init; }
            /// <summary>What an element around fills its box with. The model fills paragraphs and cells: see <see cref="BlockFill"/>.</summary>
            public IBrush? Fill { get; init; }

            // The colour of the text and the one behind it are a pair: light text on a dark box, taken without the box, was not to
            // be seen on the page. A box alone stays unread, as ever: what colour its text has is then in a style sheet.
            public IBrush? BlockFill => Color != null ? Fill : null;

            public static readonly InheritedTextStyle Default = new()
            {
                Weight = FontWeight.Normal,
                Style = FontStyle.Normal,
                Size = 10,
            };

            // What a block element gives the text in it, over what it inherits: the font, size and colour an outer <div> states are
            // those of the blocks in it. Each of them used to start afresh, and code copied from VS Code, which says its font once
            // around all the lines, came in without it.
            public static InheritedTextStyle FromBlockLeaf(HtmlNode node, string name, InheritedTextStyle around)
            {
                double size = HeadingSize(name, out var weight);
                if (name != "th" && !(name.Length == 2 && name[0] == 'h')) weight = around.Weight;
                if (!(name.Length == 2 && name[0] == 'h')) size = around.Size;
                var (style, color, family, underline, strike) = (around.Style, around.Color, around.Family, around.Underline, around.Strike);
                IBrush? ignoredBg = null; // background-color belongs on Paragraph.Background, not runs
                ApplyElement(node, name, ref weight, ref style, ref color, ref size, ref ignoredBg, ref family, ref underline, ref strike); // <pre>, and the <b> around a list's items
                ApplyInlineStyle(Attr(node, "style"), ref weight, ref style, ref color, ref size, ref ignoredBg, ref family, ref underline, ref strike);
                return new InheritedTextStyle
                {
                    Weight = weight, Style = style, Color = color, Size = size,
                    Family = family, Underline = underline, Strike = strike, Fill = ReadBackground(node) ?? around.Fill,
                };
            }
        }

        // The line of text a walk has open. An object, because an inline element on the line walks into the same one.
        private sealed class OpenLine
        {
            public Paragraph? Current;
            public bool PendingSpace;
            public InheritedTextStyle SpaceStyle;
            public string? SpaceLink;
            public int Start; // the blocks before the element being walked
        }

        // Recursively walks the DOM, emitting Paragraph/TableBlock/ImageBlock as it goes. Consecutive inline
        // siblings accumulate into a single paragraph, flushed whenever a block-level element is encountered.
        private static void WalkBlocks(HtmlNode node, FlowDocument flow, string? linkUri = null, InheritedTextStyle? inherited = null)
        {
            var line = new OpenLine { Start = flow.Blocks.Count };
            WalkBlocks(node, flow, linkUri, inherited ?? InheritedTextStyle.Default, line);
            FlushLine(flow, line, goesOn: GoesOnWithATable(node));
        }

        // beforeBlock: what ends the line is a block or a picture, not the end of the element. A line end of a <pre> right
        // before one is the end of this line and no other, as PreText has it for the last one of all.
        // goesOn: the element ends, its paragraph does not (GoesOnWithATable).
        private static void FlushLine(FlowDocument flow, OpenLine line, bool beforeBlock = false, bool goesOn = false)
        {
            if (line.Current != null)
            {
                if (beforeBlock && line.Current.Inlines.LastOrDefault() is Run { Text: { Length: > 1 } text } last && text[^1] == '\n') last.Text = text[..^1];
                else if (!goesOn) DropClosingBreak(line.Current);
                if (line.Current.Inlines.Count > 0) flow.Blocks.Add(line.Current);
            }
            line.Current = null;
            line.PendingSpace = false; // never carries across a block boundary
        }

        private static Run StyledRun(string text, InheritedTextStyle style, string? linkUri) => new()
        {
            Text = text,
            FontWeight = style.Weight,
            FontStyle = style.Style,
            FontSize = style.Size,
            FontFamily = style.Family,
            TextDecorations = RunDecorations.Make(style.Underline, style.Strike),
            NavigateUri = linkUri,
            Background = style.Background,
            Foreground = !string.IsNullOrEmpty(linkUri) ? Brushes.Blue : style.Color,
            Tag = style.Tag
        };

        private static void WalkBlocks(HtmlNode node, FlowDocument flow, string? linkUri, InheritedTextStyle inh, OpenLine line)
        {
            // A whitespace-only #text between inline siblings is a WORD SEPARATOR, not layout padding:
            // `<span>a</span> <span>b</span>` reads "a b" everywhere, and dropping it merged them ("ab").
            // MergeCells joins a covered cell's text with exactly that space, which is how a merged cell
            // lost a word boundary on the second HTML round trip.
            //
            // It is DEFERRED rather than appended on sight, and that distinction is the whole design: the
            // same whitespace before `</p>` is padding, which a browser drops — appending eagerly grew a
            // trailing space on every cycle, the "separator becomes content and accumulates" failure this
            // codebase has now hit four times. A separator is only real once more inline content follows it.
            void Flush() => FlushLine(flow, line, beforeBlock: true);

            // Call immediately before adding inline content, once that content is certain.
            void TakeSpace()
            {
                if (!line.PendingSpace) return;
                line.PendingSpace = false;
                if (line.Current is { } p && p.Inlines.Count > 0 && p.Inlines[^1] is Run prev
                    && !string.IsNullOrEmpty(prev.Text)
                    && !EndsInSpace(prev.Text))
                    p.Inlines.Add(StyledRun(" ", line.SpaceStyle, line.SpaceLink)); // as where it stands, not as what follows it
            }

            Paragraph NewLine() => new() { TextAlignment = inh.Align, Background = inh.BlockFill };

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
                    var tbl = ParseTable(child, inh);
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
                        if (line.Current == null && !opensParagraph && flow.Blocks.Count > 0 && flow.Blocks[^1] is Paragraph lastPara)
                        {
                            // Reopen that paragraph as the pending one (Flush re-adds it): HTML parsers
                            // close a <p> when a <table> starts, so the text that followed the table
                            // arrives as a later sibling and has to land back on the same line.
                            flow.Blocks.RemoveAt(flow.Blocks.Count - 1);
                            line.Current = lastPara;
                        }
                        line.Current ??= NewLine();
                        TakeSpace();
                        line.Current.Inlines.Add(it);
                        continue;
                    }
                    Flush();
                    // A caption is text on its own line over the table (under it with caption-side:bottom); it was dropped.
                    var caption = child.ChildNodes.FirstOrDefault(n => n.Name.Equals("caption", StringComparison.OrdinalIgnoreCase));
                    bool below = caption != null && (ReadStyleValue(caption, "caption-side") ?? ReadStyleValue(child, "caption-side"))?.StartsWith("bottom", StringComparison.OrdinalIgnoreCase) == true;
                    void WalkCaption()
                    {
                        var holder = child.OwnerDocument.CreateElement("div");
                        holder.AppendChild(caption!.CloneNode(true));
                        WalkBlocks(holder, flow, linkUri, InheritedTextStyle.FromBlockLeaf(child, name, inh) with { Align = inh.Align });
                    }
                    if (caption != null && !below) WalkCaption();
                    if (tbl != null) flow.Blocks.Add(tbl);
                    if (caption != null && below) WalkCaption();
                }
                else if (name == "img")
                {
                    var (bytes, bmp, w, h, alt) = LoadImage(child);
                    if (bytes != null)
                    {
                        if (Attr(child, "data-are-inline") == "1" || (Attr(child, "data-are-block") != "1" && w < IconMaxSize && h < IconMaxSize))
                        {
                            // Small icon/logo -> keep on a text line rather than its own block.
                            var icon = new InlineImage { Width = w, Height = h, AltText = alt };
                            icon.SetImageData(bytes, ImageMime.Detect(bytes), bmp);
                            TakeSpace();
                            // Same rule as an inline table: `data-are-opens` says the image began its own
                            // paragraph. A <p> holding nothing but an image is walked as a block (an <img> is
                            // block-or-media), so `current` is null by the time we get here, and rejoining the
                            // PRECEDING paragraph swallowed the image's line — on every second round trip a
                            // picture on its own line jumped up into the paragraph above it.
                            // And only a line of the same element: a page's <p> that begins with an icon has no marker, and the
                            // icon went to the end of the paragraph above. So did one after a page's closed paragraph: only a picture
                            // of ours is known to go on with it.
                            bool imgOpens = Attr(child, "data-are-opens") == "1", ours = Attr(child, "data-are-inline") == "1";
                            if (line.Current != null)
                                line.Current.Inlines.Add(icon);
                            else if (ours && !imgOpens && flow.Blocks.Count > line.Start && flow.Blocks[flow.Blocks.Count - 1] is Paragraph lastP)
                                lastP.Inlines.Add(icon);
                            else
                            {
                                line.Current = NewLine();
                                line.Current.Inlines.Add(icon);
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
                    ParseList(child, flow, name == "ol" ? ListKind.Ordered : ListKind.Bullet, 0, linkUri, inh);
                }
                else if (name == "hr")
                {
                    Flush();
                    flow.Blocks.Add(new DividerBlock());
                }
                else if (name == "br")
                {
                    // A bare space before a <br/> is padding: it renders at the end of a line, invisibly.
                    // A space this library MEANT to keep there is written as &nbsp; (see EmitInline), so it
                    // arrives as content and never reaches this branch.
                    line.PendingSpace = false;
                    line.Current ??= NewLine();
                    // The break belongs to the text around it, and takes its formatting: plain, it cut that text into three runs,
                    // and the caret at the start of the line below read — and typed — at the default size.
                    line.Current.Inlines.Add(StyledRun("\n", inh, linkUri));
                }
                else if (name == "#text" && PreOf(child) == null && !IsPreservedText(child))
                {
                    string t = Decode(child.InnerText);
                    if (!IsCollapsibleWhitespace(t))
                    {
                        TakeSpace();
                        line.Current ??= NewLine();
                        line.Current.Inlines.Add(StyledRun(CollapseWhitespace(t), inh, linkUri));
                    }
                    else if (line.Current is { Inlines.Count: > 0 })
                    {
                        // Only between inline siblings: after a Flush() there is no pending paragraph, so
                        // the newlines a pretty-printer puts BETWEEN blocks stay ignored as before.
                        (line.PendingSpace, line.SpaceStyle, line.SpaceLink) = (true, inh, linkUri);
                    }
                }
                else if (IsIgnored(name))
                {
                    // ignore
                }
                else if (!BlockOrMedia.Contains(name) && HasBlockOrMedia(child) && !HasBlockChild(child))
                {
                    // An inline element with a picture in it and nothing that is a block: still part of this line. Walked as a
                    // container, <p>see <span><img></span> here</p> was three lines.
                    WalkBlocks(child, flow, childLink, InlineWrapper(child, name), line);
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
                    // A container with real BLOCK children (a <div> wrapping <p>s) gives them its text's look (FromBlockLeaf)
                    // and not its paragraph's: its indent and line height stay unread, as does its alignment (see below).
                    if (BlockLeaf.Contains(name) && !HasBlockChild(child))
                    {
                        int at = flow.Blocks.Count;
                        WalkBlocks(child, flow, childLink, InheritedTextStyle.FromBlockLeaf(child, name, inh));
                        var own = new Paragraph(); // read once, however many lines the pictures make of it
                        ApplyBlockLeafFormat(child, name, own, inh.Align, InheritedTextStyle.FromBlockLeaf(child, name, inh).BlockFill);
                        for (int i = at; i < flow.Blocks.Count; i++)
                        {
                            if (flow.Blocks[i] is not Paragraph made) continue;
                            var align = own.TextAlignment == TextAlignment.Left ? made.TextAlignment : own.TextAlignment;
                            made.CopyFormatFrom(own);
                            made.TextAlignment = align;
                        }
                    }
                    else
                    {
                        // An inline wrapper (a <span>/<b>/<a> inside a media-holding <h1>) adds its own formatting to the
                        // inherited style, so what it holds does not fall back to unstyled 10pt.
                        int at = flow.Blocks.Count;
                        // In a cell that states an alignment, a container's own goes before the cell's. (Where nothing around it
                        // states one, a container's is not read, as ever: see above.)
                        var align = inh.Align == TextAlignment.Left ? inh.Align : OwnAlign(child, name) ?? inh.Align;
                        var start = !BlockOrMedia.Contains(name) ? InlineWrapper(child, name)
                            : Attr(child, "data-are-base") == "1" ? inh // what this editor wraps a copy in for other programs
                            : InheritedTextStyle.FromBlockLeaf(child, name, inh) with { Align = align };
                        WalkBlocks(child, flow, childLink, start);
                        // <blockquote><p>…</p></blockquote>, the way nearly everything writes a quote: the paragraphs in it are
                        // quotes. Only a blockquote of bare text was one (round 37).
                        if (name == "blockquote")
                            for (int i = at; i < flow.Blocks.Count; i++)
                                if (flow.Blocks[i] is Paragraph quoted) quoted.IsQuote = true;
                    }
                }
                else if (BlockLeaf.Contains(name))
                {
                    // Block-level element with only inline content -> its own paragraph.
                    Flush();
                    var p = new Paragraph();
                    var leafStyle = InheritedTextStyle.FromBlockLeaf(child, name, inh);
                    ApplyBlockLeafFormat(child, name, p, inh.Align, leafStyle.BlockFill);
                    ParseInlines(child, p, leafStyle.Weight, leafStyle.Style, leafStyle.Color, childLink, leafStyle.Size, hasLink,
                        background: null, family: leafStyle.Family, underline: leafStyle.Underline, strike: leafStyle.Strike);
                    // Empty elements are dropped — foreign HTML uses them for spacing — unless this export
                    // marked one as a blank line the author actually typed (see data-are-empty).
                    bool markedEmpty = Attr(child, "data-are-empty") == "1";
                    // A marked paragraph carries a <br> so a browser gives it a line; that <br> is the
                    // blank line's rendering, not its content, and reading it back would make every
                    // save/load turn one blank line into two.
                    if (markedEmpty) MakeBlank(p);
                    else if (name != "pre" && !GoesOnWithATable(child)) DropClosingBreak(p);
                    if (p.Inlines.Count > 0 || markedEmpty)
                        flow.Blocks.Add(p);
                    // A <p> of ours that begins with an inline table: the parser closed it at the table, which now goes into it.
                    else if (child.NextSibling is { } next && IsInlineTable(next) && Attr(next, "data-are-opens") == "1")
                        line.Current = p;
                }
                else
                {
                    bool underPicture = line.Current == null && name == "#text" && flow.Blocks.Count > line.Start && flow.Blocks[^1] is ImageBlock;
                    line.Current ??= NewLine();
                    // Unlike the branches above, this one may contribute NOTHING (an empty or ignorable
                    // element), and a separator with no content after it is the trailing space again — so
                    // take it back if nothing followed.
                    int before = line.Current.Inlines.Count;
                    TakeSpace();
                    int afterSpace = line.Current.Inlines.Count;
                    // The node itself (not just its children) goes through the inline path, so a bare
                    // formatted element with no block wrapper keeps its own tag/style formatting.
                    // Parent link context is passed; the node's own <a>/style is read inside.
                    ParseInline(child, line.Current, inh.Weight, inh.Style, inh.Color, uri: linkUri, baseSize: inh.Size,
                        inLink: !string.IsNullOrEmpty(linkUri), background: inh.Background, family: inh.Family,
                        underline: inh.Underline, strike: inh.Strike, tag: inh.Tag);
                    if (afterSpace > before && line.Current.Inlines.Count == afterSpace)
                        line.Current.Inlines.RemoveAt(afterSpace - 1);
                    // A picture that is a block here stood on the line that this line end of the <pre> ends.
                    if (underPicture && line.Current.Inlines.LastOrDefault() is Run { Text: ['\n', ..] } first)
                    {
                        first.Text = first.Text[1..];
                        if (first.Text.Length == 0) line.Current = null;
                    }
                }
            }

            InheritedTextStyle InlineWrapper(HtmlNode node, string name)
            {
                var cw = inh.Weight; var cs = inh.Style; var cc = inh.Color;
                double sz = inh.Size; IBrush? cbg = inh.Background; var cfam = inh.Family;
                bool cunder = inh.Underline, cstrike = inh.Strike;
                ApplyElement(node, name, ref cw, ref cs, ref cc, ref sz, ref cbg, ref cfam, ref cunder, ref cstrike);
                ApplyInlineStyle(Attr(node, "style"), ref cw, ref cs, ref cc, ref sz, ref cbg, ref cfam, ref cunder, ref cstrike);
                string tag = Attr(node, "data-are-tag");
                return new InheritedTextStyle
                {
                    Weight = cw, Style = cs, Color = cc, Size = sz, Background = cbg,
                    Family = cfam, Underline = cunder, Strike = cstrike, Align = inh.Align, Fill = inh.Fill, Tag = tag.Length > 0 ? tag : inh.Tag,
                };
            }
        }

        private static bool IsList(HtmlNode n)
            => n.Name.Equals("ul", StringComparison.OrdinalIgnoreCase) || n.Name.Equals("ol", StringComparison.OrdinalIgnoreCase);

        private static bool IsInlineTable(HtmlNode n)
            => n.Name.Equals("table", StringComparison.OrdinalIgnoreCase) && Attr(n, "data-are-inline") == "1";

        // Whether the paragraph of this element goes on after it: a <table> closes the <p> it stands in, and one of ours that
        // is a character of that paragraph goes back into it (WalkBlocks). A <br> right before the table closes nothing.
        private static bool GoesOnWithATable(HtmlNode n)
            => n.NextSibling is { } next && IsInlineTable(next) && Attr(next, "data-are-opens") != "1";

        // The lists of an item, however many elements they are in — a menu's are in a <div>. What a list or a table holds is
        // that one's.
        private static List<HtmlNode> ListsIn(HtmlNode item)
        {
            var found = new List<HtmlNode>();
            void Look(HtmlNode n)
            {
                foreach (var c in n.ChildNodes)
                    if (IsList(c)) found.Add(c);
                    else if (!c.Name.Equals("table", StringComparison.OrdinalIgnoreCase)) Look(c);
            }
            Look(item);
            return found;
        }

        // Whether an element holds <li>s of the list it stands in, or a table that is a block — a list in it has its own.
        private static bool HoldsItems(HtmlNode n)
            => n.ChildNodes.Any(c => c.Name.Equals("li", StringComparison.OrdinalIgnoreCase) || (!IsList(c) && HoldsItems(c)));
        private static bool HoldsBlockTable(HtmlNode n)
            => n.ChildNodes.Any(c => !IsInlineTable(c) && (c.Name.Equals("table", StringComparison.OrdinalIgnoreCase) || (!IsList(c) && HoldsBlockTable(c))));

        // Recursively flattens a <ul>/<ol> into list-item paragraphs tagged with their nesting level.
        private static void ParseList(HtmlNode listNode, FlowDocument flow, ListKind kind, int level, string? linkUri, InheritedTextStyle around, ListMarkerStyle? markerOf = null)
        {
            around = InheritedTextStyle.FromBlockLeaf(listNode, listNode.Name, around);
            // Bullet glyph / number format from the list's CSS list-style-type, or its type attribute (Default when absent/unknown).
            var marker = markerOf ?? ListMarkerFromCss(ReadStyleValue(listNode, "list-style-type")
                ?? Attr(listNode, "type") switch { "a" => "lower-alpha", "A" => "upper-alpha", "i" => "lower-roman", var type => type });

            // ONE pass, in document order. Two things live side by side here and the order between them
            // is the content's order, not a category order:
            //   <li>            — an item at this level.
            //   <ul>/<ol>       — a sublist that is a DIRECT child, with no <li> wrapping it. Our own export
            //                     makes exactly that shape whenever the deeper item follows a shallower one
            //                     (A / B-indented / C emits <ul><li>A</li><ul><li>B</li></ul><li>C</li></ul>),
            //                     and also for an item with no shallower item above it at all (indent the
            //                     only list item in a document and you get <ol><ol><li>…).
            // Handling these in two separate passes — sublists first, then items — is what a previous fix for
            // the second shape did, and it silently REORDERED the first: every nested item was emitted ahead
            // of the item it belongs under, so an ordinary sub-bullet moved above its parent on every HTML
            // round trip. Walk the children once and the order takes care of itself.
            // What stands between the items — text, or a paragraph — is no item, and is kept as what it is (it was not read at
            // all: round 37). Gathered, so that a line of text and tags stays one paragraph. A <br> or an &nbsp;
            // between two items, which old pages are full of, is nothing to keep: a paragraph there began the numbers again.
            HtmlNode? loose = null;
            void FlushLoose()
            {
                if (loose != null && loose.Descendants().Any(n => n.NodeType == HtmlNodeType.Text
                        ? !string.IsNullOrWhiteSpace(Decode(n.InnerText)) : n.Name.ToLowerInvariant() is "img" or "hr" or "table"))
                    WalkBlocks(loose, flow, linkUri, around);
                loose = null;
            }
            foreach (var child in listNode.ChildNodes)
            {
                bool isItem = child.Name.Equals("li", StringComparison.OrdinalIgnoreCase);
                bool isSub = IsList(child);
                if (!isItem && !isSub)
                {
                    if (IsIgnored(child.Name)) continue;
                    if (loose == null && child.Name == "#text" && IsCollapsibleWhitespace(child.InnerText)) continue;
                    if (HoldsItems(child)) // items a <div> wraps are this list's all the same
                    {
                        FlushLoose();
                        ParseList(child, flow, kind, level, linkUri, around, marker);
                        continue;
                    }
                    loose ??= child.OwnerDocument.CreateElement("div");
                    loose.AppendChild(child.CloneNode(true));
                    continue;
                }
                FlushLoose();
                if (isSub)
                {
                    ParseList(child, flow, child.Name.Equals("ol", StringComparison.OrdinalIgnoreCase) ? ListKind.Ordered : ListKind.Bullet,
                              level + 1, linkUri, around);
                    continue;
                }

                var p = new Paragraph { ListType = kind, ListLevel = Math.Min(level, 8), ListMarker = marker }; // RTF's and JSON's range
                // An <li> that was also a heading (see the export's data-are-h): HTML has no tag for both.
                int liHeading = child.GetAttributeValue("data-are-h", 0);
                if (liHeading >= 1 && liHeading <= 6) p.HeadingLevel = liHeading;
                // A list item is a paragraph and carries paragraph formatting like any other: its fill, indent, alignment and
                // spacing went out and came back plain. The WinUI port fixed this in 1.1 (its consumer smoke test); `name` is "li"
                // so the heading-from-tag rule leaves data-are-h above alone. (Code review 2026-11-01.)
                var liStyle = InheritedTextStyle.FromBlockLeaf(child, "li", around);
                ApplyBlockLeafFormat(child, "li", p, TextAlignment.Left, liStyle.BlockFill);
                // Our own inline table on the item's line: the inline reader knows no tables and flattened it to its cells' text —
                // structure, other cells and their links gone (the port's fuzz, seed 1488, 2026-11-01). The item is read the way
                // a <p> holding one is (WalkBlocks), its sublists left to the loop below, and what that made lands in this item.
                // A page's own table is a block, which no list line holds: it follows the item, and so does what comes after it
                // (round 37: its cells ran together in the item's text).
                List<Block>? following = null;
                bool blockTable = HoldsBlockTable(child), walked = blockTable || child.ChildNodes.Any(IsInlineTable);
                if (walked)
                {
                    var item = child.CloneNode(true);
                    // An empty block in its place: the words after it start a line.
                    foreach (var sub in item.ChildNodes.Where(IsList).ToList()) item.ReplaceChild(item.OwnerDocument.CreateElement("div"), sub);
                    var parts = new FlowDocument();
                    WalkBlocks(item, parts, linkUri, liStyle);
                    foreach (var b in parts.Blocks)
                    {
                        if (following != null || b is not Paragraph { ListType: ListKind.None } made) { (following ??= new List<Block>()).Add(b); continue; }
                        if (blockTable && p.Inlines.Count > 0) p.Inlines.Add(new Run { Text = "\n", FontSize = liStyle.Size });
                        foreach (var inl in made.Inlines) { inl.Parent = p; p.Inlines.Add(inl); }
                    }
                }
                else ParseInlines(child, p, liStyle.Weight, liStyle.Style, liStyle.Color, uri: linkUri, baseSize: liStyle.Size,
                    inLink: !string.IsNullOrEmpty(linkUri), background: null, family: liStyle.Family,
                    underline: liStyle.Underline, strike: liStyle.Strike);
                // An empty item is dropped like any empty element — unless our export marked it as a blank item
                // the author made (data-are-empty, as for paragraphs), and then the <br> it carries for outside
                // renderers is rendering, not content. Neither was read here: a blank numbered item came back
                // holding a line break, and in the port (which writes no <br>) it vanished, letting the items
                // either side merge into one list and lose a marker (the port's fuzz, seed 8178, 2026-09-24).
                bool markedEmpty = Attr(child, "data-are-empty") == "1";
                if (markedEmpty) MakeBlank(p);
                else if (!walked) DropClosingBreak(p); // the walk has taken it, and the one before it is the author's
                if (p.Inlines.Count > 0 || markedEmpty) flow.Blocks.Add(p);
                if (following != null) foreach (var b in following) flow.Blocks.Add(b);

                // A sublist nested INSIDE the item (the shape most other producers emit) still follows it, in an element of the
                // item too: only its own children were looked at, and a menu's submenus were gone. (The walk reads those itself.)
                foreach (var nested in walked ? child.ChildNodes.Where(IsList) : ListsIn(child))
                    ParseList(nested, flow, nested.Name.Equals("ol", StringComparison.OrdinalIgnoreCase) ? ListKind.Ordered : ListKind.Bullet, level + 1, linkUri, liStyle);
            }
            FlushLoose();
        }

        // A <br> that ends its block makes no line of its own: "text<br>" is one line in every browser, and "<div><br></div>" —
        // how contenteditable editors and mail programs write a blank line — is one blank line. Kept as a break it was one line
        // more each time. The writer says a break that really ends a paragraph with a second <br/> (EmitClosingBreak).
        private static void DropClosingBreak(Paragraph p)
        {
            if (p.Inlines.Count == 0 || p.Inlines[^1] is not Run { Text: "\n" } br) return;
            p.Inlines.Remove(br);
            if (p.Inlines.Count == 0) { br.Text = ""; p.Inlines.Add(br); } // nothing else in it: a blank line, in its format
        }

        // A blank line as the editor makes one: an empty run, not no inlines (the two save differently).
        private static void MakeBlank(Paragraph p)
        {
            p.Inlines.Clear();
            p.Inlines.Add(new Run { Text = "" });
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
            if (!MayState(style, prop)) return null;
            var m = System.Text.RegularExpressions.Regex.Match(style, @"(?<![\w-])" + prop + @"\s*:\s*([^;]+)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }

        // Whether the name of a property is in a style at all. A style names few of the ones asked for here, and each search goes
        // through the whole of it.
        private static bool MayState(string style, string property) => style.Contains(property, StringComparison.OrdinalIgnoreCase);

        private static System.Text.RegularExpressions.Match First(System.Text.RegularExpressions.Regex rx, string property, string style)
            => MayState(style, property) ? rx.Match(style) : System.Text.RegularExpressions.Match.Empty;

        // The text alignment a node's align attribute or text-align states, or null when it states none.
        private static TextAlignment? StatedAlign(HtmlNode node)
        {
            string a = Attr(node, "align").ToLowerInvariant();
            var style = Attr(node, "style").ToLowerInvariant();
            var m = First(RxTextAlign, "text-align", style);
            if (m.Success) a = m.Groups[1].Value;
            return a switch
            {
                "center" => TextAlignment.Center, "right" or "end" => TextAlignment.Right, "justify" => TextAlignment.Justify,
                "left" or "start" => TextAlignment.Left, _ => null,
            };
        }

        // That, or what the element itself is for.
        private static TextAlignment? OwnAlign(HtmlNode node, string name) => StatedAlign(node) ?? (name == "center" ? TextAlignment.Center : null);

        // Heading sizes in points (pt), mirroring RichEditor.HeadingFontSize.
        // Constant patterns, built once: the static Regex calls went through a 15-entry cache that this file's
        // patterns alone outnumber, so a paste re-parsed them per style attribute.
        private static readonly System.Text.RegularExpressions.Regex RxTextAlign = new("(?<![\\w-])text-align\\s*:\\s*(left|center|right|justify|start|end)");
        private static readonly System.Text.RegularExpressions.Regex RxCssSpace = new("[ \t\r\n\f\v]+");
        private static readonly System.Text.RegularExpressions.Regex RxFontWeight = new(@"(?<![\w-])font-weight\s*:\s*([^;]+)");
        // Colour and highlight are read at the start of a declaration only: matched anywhere, a `color:` inside a font family's
        // quoted name was the text colour (2026-11-08).
        private static readonly System.Text.RegularExpressions.Regex RxColor = new("(?:^|;)\\s*color\\s*:\\s*([^;]+)");
        private static readonly System.Text.RegularExpressions.Regex RxBackground = new("(?:^|;)\\s*background(?:-color)?\\s*:\\s*([^;]+)");
        private static readonly System.Text.RegularExpressions.Regex RxFontFamily = new("(?<![\\w-])font-family\\s*:\\s*([^;]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        // The property itself, not one ending in its name: Word writes mso-bidi-font-size and mso-fareast-font-family for
        // other scripts beside (or without) the real one, and the first match won.
        // A number with its unit, or one of the words (medium, larger).
        private static readonly System.Text.RegularExpressions.Regex RxFontSize = new("(?<![\\w-])font-size\\s*:\\s*(?:([0-9]*\\.?[0-9]+)\\s*([a-z%]*)|([a-z-]+))");
        private static readonly System.Text.RegularExpressions.Regex RxMarginLeft = new("(?<![\\w-])margin-left\\s*:\\s*([0-9]*\\.?[0-9]+)\\s*([a-z%]*)");
        private static readonly System.Text.RegularExpressions.Regex RxPaddingLeft = new("(?<![\\w-])padding-left\\s*:\\s*([0-9]*\\.?[0-9]+)\\s*([a-z%]*)");
        private static readonly System.Text.RegularExpressions.Regex RxFontStyle = new("(?<![\\w-])font-style\\s*:\\s*([a-z]+)");
        private static readonly System.Text.RegularExpressions.Regex RxImportant = new("\\s*!\\s*important", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        private static readonly System.Text.RegularExpressions.Regex RxDisplay = new("(?:^|;)\\s*display\\s*:\\s*([a-z-]+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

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
                case "th": weight = FontWeight.Bold; return 10;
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
        private static void ApplyBlockLeafFormat(HtmlNode node, string name, Paragraph p, TextAlignment inheritedAlign, IBrush? fillAround)
        {
            if (name.Length == 2 && name[0] == 'h' && name[1] >= '1' && name[1] <= '6') p.HeadingLevel = name[1] - '0';
            // The markers the writer adds where the tag could not say it (see data-are-h / data-are-q there).
            if (node.GetAttributeValue("data-are-h", 0) is >= 1 and <= 6 and var mh) p.HeadingLevel = mh;
            if (Attr(node, "data-are-q") == "1") p.IsQuote = true;
            if ((ReadBackground(node) ?? fillAround) is { } bg) p.Background = bg;
            if (ReadIndentPx(node) is > 0 and var ind) p.Indent = ind;
            if (name == "blockquote") p.IsQuote = true;
            if ((OwnAlign(node, name) ?? inheritedAlign) is var al && al != TextAlignment.Left) p.TextAlignment = al;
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
            // (Nothing to fold in most text: single spaces.)
            if (s.AsSpan().IndexOfAny("\t\r\n\f\v") >= 0 || s.Contains("  ", StringComparison.Ordinal))
                s = s.AsSpan().IndexOfAny('\r', '\n') < 0 ? RxCssSpace.Replace(s, " ")
                    : RxCssSpace.Replace(s, m => m.ValueSpan.IndexOfAny('\r', '\n') < 0 ? " " : SourceBreakText);
            return s.Replace('\u00A0', FixedSpace);
        }

        // The space a line end of the source folds to, until the paragraph is whole: a space inside a line, nothing at the edge
        // of one. "<p>\n  text\n</p>", which every page and mail with formatted source is full of, came in as " text ". Only
        // these: a plain space at an edge may be one an editor meant, and the writer's own go out as &nbsp;.
        // A noncharacter, which no text holds (Decode).
        private const char SourceBreak = '\uFDD0';
        private const string SourceBreakText = "\uFDD0";
        // An &nbsp; until then: a space, but not one that a line end next to it folds into. Word writes the two spaces after a
        // full stop as an &nbsp; and a space, and breaks its source at the space.
        private const char FixedSpace = '\uFDD1';

        private static bool EndsInSpace(string s) => s.Length > 0 && s[^1] is ' ' or '\n' or SourceBreak or FixedSpace;

        private static void FoldSourceBreaks(Paragraph p)
        {
            if (!p.Inlines.Any(i => i is Run { Text: { } t } && t.AsSpan().IndexOfAny(SourceBreak, FixedSpace) >= 0)) return;
            var sb = new StringBuilder();
            // Back from the end: the breaks with nothing after them on their line. (Looked for ahead from each one, a paragraph
            // of nothing else took its length squared.)
            bool ends = true;
            for (int i = p.Inlines.Count - 1; i >= 0; i--)
            {
                if (p.Inlines[i] is not Run run) { ends = false; continue; }
                string text = run.Text ?? "";
                if (!text.Contains(SourceBreak))
                {
                    if (text.Length > 0) ends = text[0] == '\n';
                    continue;
                }
                var kept = new char[text.Length];
                int at = text.Length;
                for (int k = text.Length - 1; k >= 0; k--)
                {
                    if (text[k] != SourceBreak) ends = text[k] == '\n';
                    else if (ends) continue;
                    kept[--at] = text[k];
                }
                run.Text = new string(kept, at, kept.Length - at);
            }
            bool edge = true, space = false; // nothing on the line yet; a space came last
            for (int i = 0; i < p.Inlines.Count; i++)
            {
                if (p.Inlines[i] is not Run run) { edge = space = false; continue; }
                string text = run.Text ?? "";
                if (text.AsSpan().IndexOfAny(SourceBreak, FixedSpace) < 0)
                {
                    if (text.Length > 0) { edge = text[^1] == '\n'; space = text[^1] == ' '; }
                    continue;
                }
                sb.Clear();
                foreach (char ch in text)
                {
                    if (ch == SourceBreak && (edge || space)) continue;
                    sb.Append(ch is SourceBreak or FixedSpace ? ' ' : ch);
                    edge = ch == '\n';
                    space = ch is ' ' or SourceBreak;
                }
                run.Text = sb.ToString();
            }
            for (int i = p.Inlines.Count - 1; i >= 0 && p.Inlines.Count > 1; i--)
                if (p.Inlines[i] is Run { Text: "" }) p.Inlines.RemoveAt(i);
        }

        // Whitespace that HTML would collapse away, i.e. what makes a text node pure layout rather than
        // content. A node of nothing but &nbsp; is CONTENT and must not be mistaken for a separator,
        // which is why this is not string.IsNullOrWhiteSpace (that counts U+00A0 as whitespace).
        // Text in an element that turns whitespace collapsing off (white-space: pre, pre-wrap, break-spaces — not pre-line,
        // which still collapses tabs and spaces), however far in: an editor says it once, around all the code it copies.
        // Whitespace next to a block in there is layout all the same.
        private static readonly System.Text.RegularExpressions.Regex RxWhiteSpace =
            new(@"(?<![\w-])white-space\s*:\s*(normal|nowrap|pre-line|pre-wrap|pre|break-spaces|initial|inherit|unset)(?![\w-])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        private static bool IsPreservedText(HtmlNode textNode)
        {
            if (textNode.ParentNode is not { } parent || !PreservesSpace(parent)) return false;
            return !IsCollapsibleWhitespace(textNode.InnerText) || !(IsBlock(textNode.PreviousSibling) || IsBlock(textNode.NextSibling));

            static bool IsBlock(HtmlNode? side) => side != null
                && ((BlockOrMedia.Contains(side.Name) && side.Name != "img") || (HasBlockOrMedia(side) && HasBlockChild(side)));
        }

        private static bool PreservesSpace(HtmlNode node)
        {
            var memo = _preservedMemo ??= new Dictionary<HtmlNode, bool>(); // once for an element, not for each text in it
            if (memo.TryGetValue(node, out bool preserved)) return preserved;
            string stated = First(RxWhiteSpace, "white-space", Attr(node, "style")) is { Success: true } m ? m.Groups[1].Value.ToLowerInvariant()
                : node.Name == "pre" ? "pre" : "inherit";
            return memo[node] = stated is "pre" or "pre-wrap" or "break-spaces"
                || (stated is "inherit" or "unset" && node.ParentNode is { } around && PreservesSpace(around));
        }

        // The <pre> a text node is in, through inline elements only (<pre><code>…), or null. Its spaces and line ends are
        // its content: folded, pasted code came in as one line (round 37).
        private static HtmlNode? PreOf(HtmlNode textNode)
        {
            for (var n = textNode.ParentNode; n != null; n = n.ParentNode)
            {
                if (n.Name.Equals("pre", StringComparison.OrdinalIgnoreCase)) return n;
                if (BlockOrMedia.Contains(n.Name)) return null;
            }
            return null;
        }

        // The text of a node whose spaces are kept, less the line end right after the opening tag of its `pre` and the one
        // right before the closing tag of its block: neither makes a line in a browser. An &nbsp; is a space here as it is in
        // other text: VS Code on Windows writes every other space of the code it copies as one, and the code came in with
        // characters no compiler takes for a space.
        private static string PreText(HtmlNode textNode, HtmlNode? pre, string text)
        {
            text = text.Replace('\u00A0', FixedSpace);
            if (ReferenceEquals(pre?.FirstChild, textNode) && text.StartsWith('\n')) text = text.Substring(1);
            if (!text.EndsWith('\n')) return text;
            for (var n = textNode; n != null && !BlockOrMedia.Contains(n.Name) && n.Name is not ("td" or "th"); n = n.ParentNode)
                if (n.NextSibling != null) return text;
            return text.Substring(0, text.Length - 1);
        }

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

        private static TableBlock? ParseTable(HtmlNode node, InheritedTextStyle around)
        {
            // Its rows and its <col>s (or a <colgroup> without one), in one walk that does not go into a table in it: those are that one's.
            var rows = new List<HtmlNode>();
            var cols = new List<HtmlNode>();
            bool holdsTable = false;
            void Collect(HtmlNode n)
            {
                for (int i = 0; i < n.ChildNodes.Count; i++)
                {
                    var child = n.ChildNodes[i];
                    if (child.Name == "table") { holdsTable = true; continue; }
                    if (child.Name == "tr") rows.Add(child);
                    else if (child.Name == "col" || (child.Name == "colgroup" && !child.ChildNodes.Any(k => k.Name == "col"))) cols.Add(child);
                    if (child.HasChildNodes) Collect(child);
                }
            }
            Collect(node);
            if (rows.Count == 0) return null;
            var cellNodes = new List<List<HtmlNode>>(rows.Count);
            foreach (var tr in rows)
                cellNodes.Add(tr.ChildNodes.Where(n => n.Name == "td" || n.Name == "th").ToList());
            long own = cellNodes.Sum(row => (long)row.Count);
            int R = TableBlock.ImportRows(rows.Count, own); // rows with nothing in them are bounded

            // Occupancy pass: place each <td>/<th> at the next free column of its row. This yields each cell's anchor
            // column and the true column count (which colspan/rowspan can push beyond a single row's cell count).
            // Kept is, for each column, the row it is free again from: the rows are placed in order, so nothing else of
            // the cells above matters.
            var freeFrom = new List<int>();
            var placements = new List<List<(int col, int cs, int rs, HtmlNode node)>>();
            for (int i = 0; i < R; i++) placements.Add(new List<(int, int, int, HtmlNode)>());
            int colCount = 0;

            for (int r = 0; r < R; r++)
            {
                int col = 0;
                foreach (var td in cellNodes[r])
                {
                    while (col < freeFrom.Count && freeFrom[col] > r) col++;
                    if (col >= MaxTableColumns) break; // past the widest a table may be: nothing more of this row can be placed
                    // Both spans are attacker-controlled (any pasted web page is foreign input) and the table
                    // is sized from them, so both need a ceiling. rowspan is naturally bounded by the rows
                    // that actually exist; colspan had none, and one number could take all the memory
                    // there is. No real table is anywhere near the cap.
                    int cs = Math.Clamp(td.GetAttributeValue("colspan", 1), 1, MaxTableColumns);
                    int rs = Math.Max(1, Math.Min(td.GetAttributeValue("rowspan", 1), R - r));
                    placements[r].Add((col, cs, rs, td));
                    while (freeFrom.Count < col + cs) freeFrom.Add(0);
                    for (int cc = col; cc < col + cs; cc++) freeFrom[cc] = Math.Max(freeFrom[cc], r + rs);
                    col += cs;
                    colCount = Math.Max(colCount, col);
                }
            }
            if (colCount == 0) return null;
            colCount = (_cellBudget ??= new ImportCellBudget()).Columns(R, colCount, own);

            var tb = new TableBlock(R, colCount);
            // Restore per-column widths from <colgroup><col style="width:Npx">, if the export emitted them
            // (excludes a nested table's own cols). Falls back to the default width when absent.
            // One width per column: a <col> (or a <colgroup> without one) stands for `span` of them. Counted as one, every
            // width right of it went to the wrong column — Excel writes equal neighbours that way.
            var colWidths = new List<double>();
            static int Span(HtmlNode col) => Math.Clamp(col.GetAttributeValue("span", 1), 1, MaxTableColumns);
            // A hidden column is one all the same (Excel leaves its cells), unless its cells are gone too.
            if (cols.Sum(co => (long)Span(co)) > colCount) cols.RemoveAll(IsHidden);
            foreach (var co in cols)
            {
                double cw = StatedWidth(co);
                for (int n = Span(co); n > 0 && colWidths.Count < colCount; n--) colWidths.Add(cw);
            }
            while (colWidths.Count < colCount) colWidths.Add(0);
            // Word, Hangul and most pages state the widths on the cells, with no <col>: every column came in at 100. The widest of
            // a column's own cells; what a merged cell has left over the known ones is shared by the rest. A few px is how a page
            // says "as narrow as the text", which no column here is.
            var stated = new double[colCount];
            foreach (var (col, cs, _, td) in placements.SelectMany(row => row).Where(x => x.Item1 < colCount).OrderBy(x => x.Item2))
            {
                if (StatedWidth(td) is not (>= 16 and var w)) continue;
                if (cs == 1) { stated[col] = Math.Max(stated[col], w); continue; }
                int end = Math.Min(col + cs, colCount), open = 0;
                for (int c = col; c < end; c++)
                    if (Math.Max(colWidths[c], stated[c]) is > 0 and var known) w -= known; else open++;
                for (int c = col; c < end && w >= 16.0 * open; c++)
                    if (!(colWidths[c] > 0) && stated[c] == 0) stated[c] = w / open;
            }
            for (int c = 0; c < colCount; c++) if (!(colWidths[c] > 0)) colWidths[c] = stated[c];
            if (colWidths.Any(w => w > 0))
            {
                tb.ColumnWidths.Clear();
                foreach (double w in colWidths) tb.ColumnWidths.Add(w > 0 ? w : 100);
            }
            var tableStyle = InheritedTextStyle.FromBlockLeaf(node, "table", around);
            var (partNode, partStyle) = (node, tableStyle);
            for (int r = 0; r < R; r++)
            {
                if (placements[r].Count == 0) continue;
                var (rowFill, rowAlign) = (ReadBackground(rows[r]), StatedAlign(rows[r]));
                if (rows[r].ParentNode is { } part && part != partNode) // the <table>, or a part of it
                    (partNode, partStyle) = (part, part == node ? tableStyle : InheritedTextStyle.FromBlockLeaf(part, part.Name, tableStyle));
                var rowStyle = InheritedTextStyle.FromBlockLeaf(rows[r], "tr", partStyle);
                foreach (var (col, cs, rs, td) in placements[r])
                {
                    // A cell that starts past the columns kept has nowhere to go: indexing it threw
                    // ArgumentOutOfRangeException out of ParseHtml for any row wider than the cap (round 35).
                    if (col >= colCount) continue;
                    if (cs > 1 || rs > 1) tb.SetSpan(r, col, cs, rs);
                    var cell = tb.Cells[r][col];
                    // Cell-level background lives on the cell. A row's fill and alignment are its cells', and a header cell is
                    // bold and centred: how the web and mail write a table (round 37).
                    var cellStyle = InheritedTextStyle.FromBlockLeaf(td, td.Name, rowStyle);
                    cell.Background = ReadBackground(td) ?? rowFill ?? cellStyle.BlockFill;
                    var align = StatedAlign(td) ?? rowAlign ?? (td.Name == "th" ? TextAlignment.Center : TextAlignment.Left);
                    cell.VerticalAlignment = ReadCellVAlign(td);
                    // Parse the cell as blocks so nested tables / block images / multiple paragraphs survive
                    // the round-trip (mirrors the export's per-cell block emit). WalkBlocks yields the same
                    // block types as a top-level walk; a plain inline cell yields a single paragraph.
                    var cellFlow = new FlowDocument();
                    WalkBlocks(td, cellFlow, inherited: cellStyle with { Align = align, Fill = null }); // what is around it fills the cell
                    cell.Blocks.Clear();
                    foreach (var b in cellFlow.Blocks) cell.Blocks.Add(b);
                    if (cell.Blocks.Count == 0) cell.Blocks.Add(new Paragraph { Inlines = { new Run { Text = "" } } });
                }
            }
            // Repair any overlapping colspan/rowspan declarations in malformed foreign HTML.
            tb.EnsureSpanConsistency();
            // As in a browser, a column that states no width is as wide as the tables in it, and a table is no wider than its cell. Not
            // for ours, which name their columns and keep what they were given.
            if (cols.Count == 0 && holdsTable)
            {
                foreach (var (r, c, cell) in tb.LogicalCells())
                {
                    var open = Enumerable.Range(c, tb.SpanOf(r, c).cs).Where(k => !(colWidths[k] > 0)).ToList();
                    if (open.Count == 0) continue;
                    double more = cell.Blocks.OfType<TableBlock>().Select(t => t.Indent + t.ColumnWidths.Sum() + 10).DefaultIfEmpty().Max()
                                  - tb.ColumnWidths.Skip(c).Take(tb.SpanOf(r, c).cs).Sum();
                    if (more > 0) foreach (int k in open) tb.ColumnWidths[k] += more / open.Count;
                }
                tb.FitNested();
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
            // One line: Hangul writes three, and the box it is edited in takes no line break. The same as the WinUI control.
            if (altAttr.AsSpan().IndexOfAny('\r', '\n') >= 0)
                altAttr = string.Join(' ', altAttr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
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
                    // Without base64 it is the text of a drawing (SVG), which nothing here decodes: not a fault to report either.
                    if (comma >= 0 && src.AsSpan(0, comma).TrimEnd().EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
                        && (long)(src.Length - comma - 1) <= (long)DocumentPackage.MaxPictureBytes * 4 / 3 + 4)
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
                    if (LocalImagePath(src) is not { } path) return (null, null, 0, 0, null);
                    // Blocked local files still allow %TEMP% for a caller that takes the paste exemption: Word/HWP CF_HTML
                    // reference the pictures the COPY itself just wrote there. Anything else (a hostile page referencing user
                    // files) stays blocked.
                    if (_blockLocalFileImages && !(_allowTempFileImages && IsTempPath(path))) return (null, null, 0, 0, null);
                    var fi = new System.IO.FileInfo(path);
                    if (fi.Exists && fi.Length <= DocumentPackage.MaxPictureBytes) bytes = System.IO.File.ReadAllBytes(path);
                }
                // An SVG, or the page a server answers with in place of the picture: nothing here decodes it.
                if (bytes == null || IsMarkup(bytes)) return (null, null, 0, 0, null);
                // A photo is turned as it says, as in a browser — but not one whose stated size is the lying picture's: so ours
                // were drawn, and saved, until 1.5.
                var upright = ImageInfo.Upright(bytes);
                static bool Wide(byte[] b) => ImageInfo.GetPixelSize(b) is var (width, height) && width > height;
                if (!(declW > 0 && declH > 0 && Wide(bytes) == declW > declH && Wide(upright) != declW > declH)) bytes = upright;
                var (natW, natH, bitmap) = Probe(bytes);
                // Only ONE of width/height declared is the common case in foreign HTML, and it means
                // "scale to this" — the other axis follows the aspect ratio. Taking the natural size for
                // the missing axis stretched a 200-wide thumbnail of a 1000-tall photo to 200x1000.
                bool hasW = !double.IsNaN(declW) && declW > 0;
                bool hasH = !double.IsNaN(declH) && declH > 0;
                double w = natW, h = natH;
                if (hasW && hasH) { w = declW; h = declH; }
                else if (hasW) { w = declW; if (natW > 0) h = declW * (natH / natW); }
                else if (hasH) { h = declH; if (natH > 0) w = declH * (natW / natH); }
                return (bytes, bitmap, w, h, alt);
            }
            catch (Exception ex) { RichEditorDiagnostics.Report(ex); return (null, null, 0, 0, null); }
        }

        // A picture's natural size, and that it can be decoded at all. With the size in its header it is decoded small and let
        // go: kept whole on the model, twelve 12 MP photos were 509 MB nobody had looked at yet (round 37). It is drawn from
        // ImageDisplayCache like any other. A header ImageInfo does not read leaves the whole decode, kept as it was.
        private static (double W, double H, Avalonia.Media.Imaging.Bitmap? Bitmap) Probe(byte[] bytes)
        {
            var (w, h) = ImageInfo.GetPixelSize(bytes);
            if (w > 0 && h > 0 && !ImageInfo.TooLargeToDecode(bytes))
            {
                using var ms = new System.IO.MemoryStream(bytes);
                // Throws for one it cannot read. By its shorter side: a rule 1000 by 1 has no height left at 16 wide.
                (w <= h ? Avalonia.Media.Imaging.Bitmap.DecodeToWidth(ms, (int)Math.Min(w, 16))
                        : Avalonia.Media.Imaging.Bitmap.DecodeToHeight(ms, (int)Math.Min(h, 16))).Dispose();
                return (w, h, null);
            }
            var bitmap = ImageInfo.Decode(bytes); // bounded: a pasted page chooses the picture (ImageInfo.MaxDecodePixels)
            return (bitmap.Size.Width, bitmap.Size.Height, bitmap);
        }

        private static bool IsMarkup(byte[] bytes)
        {
            int i = bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
            while (i < bytes.Length && bytes[i] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n') i++;
            return i >= bytes.Length || bytes[i] == (byte)'<';
        }

        // The local file a file: picture names, or null for one on another machine.
        internal static string? LocalImagePath(string src)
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
            // The path is asked as well as the address: escaped slashes (file:///%2Fhost/share/…) are not a UNC address,
            // and still name \\host\share once decoded (round 37). The \\?\ and \\.\ forms go with it.
            if (uri.IsUnc) return null;
            return OperatingSystem.IsWindows() && System.IO.Path.GetFullPath(uri.LocalPath).StartsWith(@"\\", StringComparison.Ordinal)
                ? null : uri.LocalPath;
        }

        // An attribute's value with its entities decoded. HtmlAgilityPack hands attribute text back raw (its
        // BackwardCompatibility default), so a link's `&amp;` stayed in the URL — and the writer escaped it again,
        // growing by one `amp;` per HTML round trip — and Chrome's `font-family: &quot;Malgun Gothic&quot;` read as
        // the family "&quot" (the style regexes stop at the `;` inside `&quot;`). Skips the copy when there is no
        // `&`, which a data: URI picture never has.
        private static string Attr(HtmlNode node, string name)
        {
            string v = node.GetAttributeValue(name, "");
            if (v.Contains('&')) v = Decode(v);
            // Part of no value: with it a colour or a numeric weight was not read, and a font was named "Arial !important".
            return name == "style" && v.Contains('!') ? RxImportant.Replace(v, "") : v;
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
            text = HtmlEntity.DeEntitize(text);
            // The characters the reader marks spaces with (SourceBreak): not text, whoever writes them.
            return text.AsSpan().IndexOfAny(SourceBreak, FixedSpace) < 0 ? text : text.Replace(SourceBreak, '\uFFFD').Replace(FixedSpace, '\uFFFD');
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

        internal static bool IsSafeRemoteUri(Uri uri)
        {
            if (uri == null || !uri.IsAbsoluteUri) return false;
            if (!uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase)
                && !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrEmpty(uri.UserInfo)) return false;
            string host = uri.DnsSafeHost;
            if (string.IsNullOrWhiteSpace(host)) return false;
            // Reject IPv6 zone IDs (e.g. [::1%251]): on .NET 10 ScopeId != 0 makes IsLoopback return false.
            if (host.IndexOf('%') >= 0) return false;
            string trimmed = host.TrimEnd('.');
            if (string.IsNullOrWhiteSpace(trimmed)) return false;
            if (trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || trimmed.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
                || trimmed.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
                || trimmed.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
                return false;
            if (System.Net.IPAddress.TryParse(trimmed, out var ip))
                return !IsPrivateOrRestrictedAddress(ip);
            return true;
        }

        internal static bool IsPrivateOrRestrictedAddress(System.Net.IPAddress ip)
        {
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 && ip.ScopeId != 0)
                return true; // reject any scoped / zone-ID IPv6 address
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            if (System.Net.IPAddress.IsLoopback(ip)
                || ip.Equals(System.Net.IPAddress.Any)
                || ip.Equals(System.Net.IPAddress.None)
                || ip.Equals(System.Net.IPAddress.IPv6Any)
                || ip.Equals(System.Net.IPAddress.IPv6None))
                return true;
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            {
                var b = ip.GetAddressBytes();
                return b[0] == 0                                          // 0.0.0.0/8
                    || b[0] == 10                                         // 10.0.0.0/8
                    || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)         // 100.64.0.0/10 CGNAT
                    || b[0] == 127                                        // 127.0.0.0/8 loopback
                    || (b[0] == 169 && b[1] == 254)                       // 169.254.0.0/16 link-local / cloud metadata
                    || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)          // 172.16.0.0/12
                    || (b[0] == 192 && b[1] == 0 && b[2] == 0)            // 192.0.0.0/24
                    || (b[0] == 192 && b[1] == 168)                       // 192.168.0.0/16
                    || (b[0] == 198 && (b[1] == 18 || b[1] == 19))        // 198.18.0.0/15 benchmark
                    || b[0] >= 224;                                       // multicast & reserved
            }
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            {
                if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast || ip.IsIPv6UniqueLocal)
                    return true;
                var b = ip.GetAddressBytes();
                if ((b[0] & 0xFE) == 0xFC) return true; // fc00::/7 ULA
                if (b[0] == 0xFE && (b[1] & 0xC0) == 0x80) return true; // fe80::/10 link-local
                if (b[0] == 0xFF) return true; // ff00::/8 multicast
                // IPv4-compatible ::/96 (includes ::, ::1, ::127.0.0.1, ::10.0.0.1)
                bool first12Zero = true;
                for (int i = 0; i < 12; i++) if (b[i] != 0) { first12Zero = false; break; }
                if (first12Zero) return true;
                // IPv4-translated ::ffff:0:0:0/96
                if (b[0] == 0 && b[1] == 0 && b[2] == 0 && b[3] == 0 && b[4] == 0 && b[5] == 0
                    && b[6] == 0 && b[7] == 0 && b[8] == 0xFF && b[9] == 0xFF && b[10] == 0 && b[11] == 0)
                    return true;
                // NAT64 64:ff9b::/96 and 64:ff9b:1::/48
                if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B) return true;
                // Discard-Only 100::/64
                if (b[0] == 0x01 && b[1] == 0x00 && b[2] == 0 && b[3] == 0 && b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0)
                    return true;
                // 6to4 2002::/16 and Teredo 2001::/32
                if (b[0] == 0x20 && b[1] == 0x02) return true;
                if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00) return true;
            }
            return false;
        }

        // Canonicalizes a path component-by-component, resolving symlinks/junctions at every existing segment
        // (up to 32 hops). Handles macOS /var -> /private/var, symlinked %TEMP%, and Unix multi-hop symlinks.
        private static string? ResolveCanonicalPath(string path)
        {
            string full = System.IO.Path.GetFullPath(path);
            for (int hops = 0; hops < 32; hops++)
            {
                string? root = System.IO.Path.GetPathRoot(full);
                if (string.IsNullOrEmpty(root)) return full;
                string rel = full.Substring(root.Length);
                var parts = rel.Split(new[] { System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar },
                    StringSplitOptions.RemoveEmptyEntries);
                string cur = root;
                bool restarted = false;
                for (int i = 0; i < parts.Length; i++)
                {
                    cur = System.IO.Path.Combine(cur, parts[i]);
                    bool isLast = i == parts.Length - 1;
                    System.IO.FileSystemInfo? info = System.IO.Directory.Exists(cur)
                        ? new System.IO.DirectoryInfo(cur)
                        : (isLast && System.IO.File.Exists(cur) ? new System.IO.FileInfo(cur) : null);
                    if (info == null) continue;
                    if (info.Attributes.HasFlag(System.IO.FileAttributes.ReparsePoint) || info.LinkTarget != null)
                    {
                        var target = info.ResolveLinkTarget(returnFinalTarget: true);
                        if (target == null) return null; // unreadable or broken reparse point -> fail closed
                        string resolved = System.IO.Path.GetFullPath(target.FullName);
                        for (int j = i + 1; j < parts.Length; j++)
                            resolved = System.IO.Path.Combine(resolved, parts[j]);
                        if (string.Equals(resolved, full, StringComparison.Ordinal))
                            return full;
                        full = resolved;
                        restarted = true;
                        break;
                    }
                }
                if (!restarted) return full;
            }
            return null; // symlink loop
        }

        internal static bool IsTempPath(string path)
        {
            try
            {
                string? canonicalTemp = ResolveCanonicalPath(System.IO.Path.GetTempPath());
                string? canonicalPath = ResolveCanonicalPath(path);
                if (string.IsNullOrEmpty(canonicalTemp) || string.IsNullOrEmpty(canonicalPath)) return false;
                string tempPrefix = canonicalTemp.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
                    + System.IO.Path.DirectorySeparatorChar;
                var cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                return canonicalPath.StartsWith(tempPrefix, cmp);
            }
            catch (Exception ex) { RichEditorDiagnostics.Report(ex); return false; }
        }

        private static double ReadPx(HtmlNode node, string attr, string cssProp)
        {
            var a = Attr(node, attr);
            if (TryFinite(a.EndsWith("px", StringComparison.OrdinalIgnoreCase) ? a[..^2] : a, out var v)) return v;
            var style = Attr(node, "style");
            if (MayState(style, cssProp))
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
            // A block inside inline content (the <p>s or <div>s of one <li>) starts and ends a line. The item is one paragraph
            // here, so that is a soft break; read straight through, "first" and "second" became "firstsecond".
            bool afterBlock = false;
            HtmlNode? passed = null; // the last that gave this paragraph nothing
            foreach (var child in node.ChildNodes)
            {
                bool block = StartsLine(child.Name);
                if (afterBlock && child.Name == "#text" && IsCollapsibleWhitespace(child.InnerText)) continue; // layout between blocks
                // The blank line a <br> makes under the list that ends the item has no place here: the list comes after this paragraph.
                if (passed != null && child.Name == "br" && EndsItsItem(child) && passed.DescendantsAndSelf().Any(IsList)) continue;
                // The break goes in first, so that a block that begins this one sees that the line has ended. Taken out again
                // when nothing follows it.
                int before = p.Inlines.Count;
                bool broken = before > 0 && (block || afterBlock) && p.Inlines[before - 1] is not Run { Text: "\n" };
                if (broken) { p.Inlines.Add(Break()); before++; }
                ParseInline(child, p, weight, style, color, uri, baseSize, inLink, background, family, underline, strike, ownColor, tag);
                if (p.Inlines.Count == before)
                {
                    if (broken) p.Inlines.RemoveAt(--before);
                    // A list, a rule or an empty block gives this paragraph nothing (a list's items follow it), but what stands
                    // before it and after it are not one line: "text" and "after" were one word.
                    passed = child;
                    if (before > 0 && !afterBlock) afterBlock = block || child.Name.ToLowerInvariant() is "ul" or "ol" or "hr" || (HasBlockOrMedia(child) && HasBlockChild(child));
                    continue;
                }
                (afterBlock, passed) = (block, null);
            }

            Run Break() => new() { Text = "\n", FontWeight = weight, FontStyle = style, Foreground = color, FontSize = baseSize, NavigateUri = uri, Background = background, FontFamily = family, TextDecorations = RunDecorations.Make(underline, strike), Tag = tag };
        }

        // Nothing but white space and comments follows it in its item.
        private static bool EndsItsItem(HtmlNode n)
        {
            for (; n.ParentNode != null && !n.Name.Equals("li", StringComparison.OrdinalIgnoreCase); n = n.ParentNode)
                if (!IsLastOfItsNode(n)) return false;
            return true;
        }

        private static bool IsLastOfItsNode(HtmlNode n)
        {
            for (var next = n.NextSibling; next != null; next = next.NextSibling)
                if (next.NodeType != HtmlNodeType.Comment && !(next.NodeType == HtmlNodeType.Text && IsCollapsibleWhitespace(next.InnerText)))
                    return false;
            return true;
        }

        private static bool StartsLine(string name)
            => BlockOrMedia.Contains(name) && !(name.ToLowerInvariant() is "img" or "ul" or "ol" or "li" or "hr");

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

            Run Styled(string t) => new() { Text = t, FontWeight = cw, FontStyle = cs, Foreground = cc, FontSize = sz, NavigateUri = cu, Background = cbg, FontFamily = cfam, TextDecorations = RunDecorations.Make(cunder, cstrike), Tag = ctag };

            string name = child.Name.ToLowerInvariant();

            if (name == "br")
            {
                // With the formatting of the text around it (see WalkBlocks).
                p.Inlines.Add(Styled("\n"));
                return;
            }
            // Nested lists are block-level (handled by ParseList) — don't fold their text inline.
            if (name == "ul" || name == "ol") return;
            // The block walk skips these, but a paragraph's own content came through here, and a page's
            // <script> or <style> inside it landed in the document as text (round 35).
            if (IsIgnored(name)) return;

            ApplyElement(child, name, ref cw, ref cs, ref cc, ref sz, ref cbg, ref cfam, ref cunder, ref cstrike);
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
                var pre = PreOf(child);
                if (pre != null || IsPreservedText(child))
                {
                    // Verbatim: this is how the writer carries a tab (EmitInline), and what the element asks for.
                    text = PreText(child, pre, text.Replace("\r\n", "\n").Replace('\r', '\n'));
                    if (text.Length > 0)
                        p.Inlines.Add(Styled(text));
                    return;
                }
                if (IsCollapsibleWhitespace(text))
                {
                    // Keep a single separating space between inline runs, but skip pure indentation.
                    // A node of nothing but &nbsp; is content, not indentation, and falls through.
                    // Carry the enclosing inline formatting (background, link, font, tag, …) onto the
                    // separator space so <span style="background-color:..."><b>a</b> <i>b</i></span> does
                    // not drop the span's formatting on the space and cut it in two (issue #114).
                    if (p.Inlines.Count > 0 && p.Inlines[^1] is Run last && last.Text != null && !EndsInSpace(last.Text))
                        p.Inlines.Add(Styled(CollapseWhitespace(text)));
                    return;
                }
                p.Inlines.Add(Styled(CollapseWhitespace(text)));
            }
            else if (name == "img")
            {
                var (bytes, bmp, w, h, alt) = LoadImage(child);
                if (bytes != null)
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

        // What an inline element says by itself, before its style attribute.
        private static void ApplyElement(HtmlNode node, string name, ref FontWeight weight, ref FontStyle style, ref IBrush? color, ref double size, ref IBrush? background, ref string? family, ref bool underline, ref bool strike)
        {
            switch (name)
            {
                case "b" or "strong": weight = FontWeight.Bold; break;
                case "i" or "em": style = FontStyle.Italic; break;
                case "u" or "ins": underline = true; break;
                case "s" or "strike" or "del": strike = true; break;
                case "pre" or "code" or "kbd" or "samp" or "tt": family = CodeFont; break;
                case "mark": if (!StatesNoBackground(Attr(node, "style"))) background = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Colors.Yellow); break;
                case "font": // older mail and boards write nothing else, and came in without any of it (round 37)
                    if (ParseCssColor(Attr(node, "color").Trim()) is { } c) color = c;
                    string face = Attr(node, "face").Split(',')[0].Trim().Trim('\'', '"');
                    if (face.Length > 0) family = face;
                    string n = Attr(node, "size").Trim();
                    if (int.TryParse(n, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int step))
                        size = FontSizes[Math.Clamp(n[0] is '+' or '-' ? 3L + step : step, 1, 7) - 1];
                    break;
            }
        }

        private const string CodeFont = "Courier New"; // of <pre> and <code>; both Windows and macOS have it

        private static readonly double[] FontSizes = { 7.5, 10, 12, 13.5, 18, 24, 36 }; // <font size="1"> to "7", in points

        // A <mark> that takes its own yellow off: WordPress writes coloured text as one with a transparent background.
        private static bool StatesNoBackground(string style)
            => First(RxBackground, "background", style.ToLowerInvariant()) is { Success: true } m && m.Groups[1].Value.Trim() is var value
               && (value is "none" or "initial" or "unset" || ColorUtil.Parse(value, css: true) is { A: 0 });

        // The colour a (lower-cased) style puts behind what it is on, or null.
        private static IBrush? StatedBackground(string style)
            => First(RxBackground, "background", style) is { Success: true } m ? ParseCssBackground(m.Groups[1].Value) : null;

        // Whether a text-decoration declaration of the (lower-cased) style names this line. By hand, not by a pattern: one
        // look at each declaration, so the work goes by the style's length.
        private static bool StatesDecoration(string style, string line)
        {
            for (int at = 0; at < style.Length;)
            {
                int end = style.IndexOf(';', at);
                if (end < 0) end = style.Length;
                var declaration = style.AsSpan(at, end - at);
                int colon = declaration.IndexOf(':');
                if (colon > 0 && declaration[..colon].Trim() is "text-decoration" or "text-decoration-line")
                    return declaration[colon..].IndexOf(line, StringComparison.Ordinal) >= 0;
                at = end + 1;
            }
            return false;
        }

        private static void ApplyInlineStyle(string styleAttr, ref FontWeight weight, ref FontStyle style, ref IBrush? color, ref double size, ref IBrush? background, ref string? family, ref bool underline, ref bool strike)
        {
            if (string.IsNullOrEmpty(styleAttr)) return;
            var around = new StyledFormat(styleAttr, weight, style, color, size, background, family, underline, strike);
            var memo = _styleMemo ??= new System.Collections.Generic.Dictionary<StyledFormat, StyledFormat>();
            if (!memo.TryGetValue(around, out var result))
            {
                ReadInlineStyle(styleAttr, ref weight, ref style, ref color, ref size, ref background, ref family, ref underline, ref strike);
                memo[around] = result = new StyledFormat(null, weight, style, color, size, background, family, underline, strike);
            }
            (_, weight, style, color, size, background, family, underline, strike) = result;
        }

        private static void ReadInlineStyle(string styleAttr, ref FontWeight weight, ref FontStyle style, ref IBrush? color, ref double size, ref IBrush? background, ref string? family, ref bool underline, ref bool strike)
        {
            string s = styleAttr.ToLowerInvariant();

            // Scope to the declaration's own value: searching the whole style string made
            // "font-weight:normal;width:600px" bold. A number is compared (>= 600), so 650 works too.
            var fw = First(RxFontWeight, "font-weight", s);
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
            var fst = First(RxFontStyle, "font-style", s);
            if (fst.Success) style = fst.Groups[1].Value switch { "italic" or "oblique" => FontStyle.Italic, "normal" => FontStyle.Normal, _ => style };
            if (StatesDecoration(s, "underline")) underline = true;
            if (StatesDecoration(s, "line-through")) strike = true;

            // color: (but not background-color)
            if (First(RxColor, "color", s) is { Success: true } m && ParseCssColor(m.Groups[1].Value.Trim()) is { } brush) color = brush;
            if (StatedBackground(s) is { } behind) background = behind;

            // font-family: read from the original (non-lowercased) attribute to preserve casing.
            var famMatch = First(RxFontFamily, "font-family", styleAttr);
            if (famMatch.Success)
            {
                // Take the first family from a fallback list and strip quotes, e.g. "'Times New Roman', serif" -> Times New Roman.
                string fam = famMatch.Groups[1].Value.Split(',')[0].Trim().Trim('\'', '"').Trim();
                if (fam.Length > 0 && fam.ToLowerInvariant() is not ("inherit" or "initial" or "unset" or "revert")) family = fam;
            }

            // Accept px and pt (external editors/HWP paste often uses pt). The model stores pt, so pt
            // passes through and px (or a bare number) converts px -> pt (×72/96 = ×0.75).
            // em/rem/% are relative (to the inherited size, the 10pt body for rem): read as px, 1.2em came out at 0.9pt.
            // A size in a unit that is none of these (5vw) says nothing here, and was read as pixels too.
            var fm = First(RxFontSize, "font-size", s);
            double was = size > 0 ? size : 10;
            if (fm.Groups[3].Success)
                size = fm.Groups[3].Value switch
                {
                    "xx-small" => 6.75, "x-small" => 7.5, "small" => 10, "medium" => 12, "large" => 13.5, "x-large" => 18,
                    "xx-large" => 24, "xxx-large" => 36, "smaller" => was / 1.2, "larger" => was * 1.2, _ => size,
                };
            else if (fm.Success && TryFinite(fm.Groups[1].Value, out double val) && val > 0)
            {
                double pt = fm.Groups[2].Value switch
                {
                    "pt" => val,
                    "em" => val * was,
                    "rem" => val * 10,
                    "%" => val / 100 * was,
                    "" or "px" => val * 72.0 / 96.0,
                    "in" => val * 72, "cm" => val * 72 / 2.54, "mm" => val * 72 / 25.4, "pc" => val * 12,
                    _ => 0,
                };
                if (TryFinite(pt, out double finitePt) && finitePt > 0) size = finitePt;
            }
        }

        // Left indent (px) from style margin-left / padding-left (px or pt).
        private static double ReadIndentPx(HtmlNode node)
        {
            var style = Attr(node, "style").ToLowerInvariant();
            var m = First(RxMarginLeft, "margin-left", style);
            if (!m.Success) m = First(RxPaddingLeft, "padding-left", style);
            if (m.Success && TryFinite(m.Groups[1].Value, out var v) && v > 0 && TryFinite(v * PxPer(m.Groups[2].Value), out var px))
                return px;
            return 0;
        }

        // Any other unit than pt was read as px: Word's 1.0in indent came in one pixel wide.
        private static double PxPer(string unit) => unit switch
        {
            "pt" => 96.0 / 72.0, "pc" => 16, "in" => 96, "cm" => 96 / 2.54, "mm" => 96 / 25.4,
            "em" or "rem" => 10 * 96.0 / 72.0, // of the 10pt body
            "%" => 0,
            _ => 1,
        };

        // The width a column or a cell states, in pixels; 0 when it states none, or a share of the table's. Hangul writes points.
        private static double StatedWidth(HtmlNode node)
        {
            if (ReadPx(node, "width", "width") is > 0 and var px) return px;
            if (ReadStyleValue(node, "width") is not { } stated) return 0;
            var m = System.Text.RegularExpressions.Regex.Match(stated.ToLowerInvariant(), "^([0-9.]+)(pt|pc|in|cm|mm|r?em)$");
            return m.Success && TryFinite(m.Groups[1].Value, out var v) && TryFinite(v * PxPer(m.Groups[2].Value), out px) ? px : 0;
        }

        // Background color from a node's style="background[-color]:..." or legacy bgcolor="..." attr.
        private static IBrush? ReadBackground(HtmlNode node)
        {
            var style = Attr(node, "style");
            if (!string.IsNullOrEmpty(style) && StatedBackground(style.ToLowerInvariant()) is { } b) return b;
            var bg = Attr(node, "bgcolor");
            return string.IsNullOrEmpty(bg) ? null : ParseCssColor(bg.Trim());
        }

        // The colour in a background: the value itself, or the colour among the parts of the shorthand
        // ("#fff url(x.png) no-repeat"), which was read as no colour at all.
        private static IBrush? ParseCssBackground(string value)
        {
            value = value.Trim();
            if (ParseCssColor(value) is { } whole) return whole;
            if (!value.Contains(' ')) return null;
            int depth = 0, from = 0;
            for (int i = 0; i <= value.Length; i++)
            {
                char ch = i < value.Length ? value[i] : ' ';
                if (ch == '(') depth++;
                else if (ch == ')') depth--;
                else if (ch == ' ' && (depth <= 0 || i == value.Length))
                {
                    if (i > from && ParseCssColor(value[from..i]) is { } part) return part;
                    from = i + 1;
                }
            }
            return null;
        }

        // CSS colour -> an immutable brush (no thread affinity); a fully transparent one (rgba(…,0), "transparent") is no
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
    }
}

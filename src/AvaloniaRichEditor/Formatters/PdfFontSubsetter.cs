using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace AvaloniaRichEditor.Formatters;

// Cuts the fonts in a PDF written by Skia's PDF backend (SavePdf's vector path) down to the glyphs the
// document uses. Skia embeds each TrueType font WHOLE — the SkiaSharp native build carries no subsetter —
// so one page with a line of Korean carried all of Malgun Gothic: measured 7.7 MB, 7.45 MB of it that one
// font. HarfBuzz, which Avalonia.Skia already ships on every platform, exports hb_subset: each FontFile2
// program is subset with RETAIN_GIDS, so glyph ids — the codes in the page content (Identity-H,
// CIDToGIDMap Identity) — stay valid and nothing changes but that stream, its /Length and /Length1, and the
// xref offsets.
//
// The glyphs a font needs are the union of two readings that back each other up: the codes the content
// streams show (the ground truth) and the font's ToUnicode map. NOT the /W widths, though they look like
// a glyph list: Skia leaves out glyphs whose width equals /DW (Malgun's Hangul, all 1000, never appear)
// and writes runs of equal width as c1 c2 w ranges that span glyphs never shown — reading /W kept 72
// outlines of Inter for a dozen used (measured).
//
// A font out of a collection (.ttc) arrives as the whole file, and nothing in the PDF numbers the face: a viewer
// draws the first, so Nirmala UI Bold printed with the regular's outlines (measured 2026-11-22). The descriptor's
// FontName is that face's PostScript name (each of the 48 faces installed on a Windows 11 matched itself alone),
// so the subset is cut from the face of that name and is a plain font. With no such face, or two, it is left.
//
// Scope, deliberately narrow: the shape Skia writes (one classic xref section, direct lengths, Flate
// streams). Anything else is left exactly as it came — a larger file, never a broken one.
internal static class PdfFontSubsetter
{
    private static readonly Encoding Latin1 = Encoding.Latin1; // one char per byte: string index == byte offset

    public static byte[] Subset(byte[] pdf)
    {
        try { return SubsetCore(pdf) ?? pdf; }
        catch (Exception ex) { RichEditorDiagnostics.Report(ex); return pdf; }
    }

    internal sealed class PdfObject
    {
        public int Number, Start, End;     // End = where the next object (or the xref) begins
        public string Dict = "";
        public int DataStart = -1, DataLength = -1;
    }

    private static byte[]? SubsetCore(byte[] pdf)
    {
        string text = Latin1.GetString(pdf);

        // ---- the xref: one classic section, no incremental updates ----
        int startxref = text.LastIndexOf("startxref", StringComparison.Ordinal);
        if (startxref < 0) return null;
        var sx = Regex.Match(text.Substring(startxref), @"^startxref\s+(\d+)");
        if (!sx.Success) return null;
        int xrefAt = int.Parse(sx.Groups[1].Value, CultureInfo.InvariantCulture);
        if (xrefAt <= 0 || xrefAt >= text.Length || string.CompareOrdinal(text, xrefAt, "xref", 0, 4) != 0) return null;
        var head = Regex.Match(text.Substring(xrefAt, Math.Min(64, text.Length - xrefAt)), @"^xref\s+0\s+(\d+)\s+");
        if (!head.Success) return null;
        int count = int.Parse(head.Groups[1].Value, CultureInfo.InvariantCulture);
        int trailerAt = text.IndexOf("trailer", xrefAt, StringComparison.Ordinal);
        if (trailerAt < 0 || trailerAt > startxref) return null;
        string trailer = text.Substring(trailerAt, startxref - trailerAt);
        if (trailer.Contains("/Prev", StringComparison.Ordinal)) return null;

        var objects = new List<PdfObject>();
        int entries = xrefAt + head.Length;
        for (int n = 0; n < count; n++)
        {
            string e = text.Substring(entries + n * 20, 18); // "oooooooooo ggggg n", then a 2-byte EOL
            if (e[17] == 'f') { if (n != 0) return null; continue; }
            objects.Add(new PdfObject { Number = n, Start = int.Parse(e.AsSpan(0, 10), CultureInfo.InvariantCulture) });
        }
        objects.Sort((a, b) => a.Start.CompareTo(b.Start));
        var byNumber = new Dictionary<int, PdfObject>();
        for (int i = 0; i < objects.Count; i++)
        {
            var o = objects[i];
            o.End = i + 1 < objects.Count ? objects[i + 1].Start : xrefAt;
            if (!ParseObject(text, o)) return null;
            byNumber[o.Number] = o;
        }

        // ---- font chains: Type0 → CIDFontType2 → FontDescriptor → FontFile2 ----
        var fontFileOfType0 = new Dictionary<int, int>();
        var cmapOfType0 = new Dictionary<int, int>();
        var used = new Dictionary<int, HashSet<int>>(); // font file object → glyph ids
        var nameOfFile = new Dictionary<int, string?>(); // font file object → FontName; null when descriptors differ
        foreach (var o in objects)
        {
            if (!Has(o.Dict, @"/Subtype\s*/Type0")) continue;
            if (Ref(o.Dict, @"/DescendantFonts\s*\[\s*(\d+)\s+0\s+R") is not int cid || !byNumber.TryGetValue(cid, out var cidFont)) continue;
            if (!Has(cidFont.Dict, @"/Subtype\s*/CIDFontType2") || !Has(cidFont.Dict, @"/CIDToGIDMap\s*/Identity")) continue;
            if (Ref(cidFont.Dict, @"/FontDescriptor\s+(\d+)\s+0\s+R") is not int fd || !byNumber.TryGetValue(fd, out var descriptor)) continue;
            if (Ref(descriptor.Dict, @"/FontFile2\s+(\d+)\s+0\s+R") is not int ff || !byNumber.ContainsKey(ff)) continue;
            fontFileOfType0[o.Number] = ff;
            string? name = Regex.Match(descriptor.Dict, @"/FontName\s*/([^\s/<>\[\]()]+)") is { Success: true } fn ? fn.Groups[1].Value : null;
            nameOfFile[ff] = !nameOfFile.TryGetValue(ff, out var other) || other == name ? name : null;
            if (!used.ContainsKey(ff)) used[ff] = new HashSet<int> { 0 }; // .notdef always
            if (Ref(o.Dict, @"/ToUnicode\s+(\d+)\s+0\s+R") is int tu) cmapOfType0[o.Number] = tu;
        }
        if (fontFileOfType0.Count == 0) return null;

        foreach (var (type0, tu) in cmapOfType0)
            if (byNumber.TryGetValue(tu, out var cmap) && Inflate(pdf, cmap) is string c)
                AddCMapSources(c, used[fontFileOfType0[type0]]);

        // Resource names → Type0 fonts, scoped per Page/Form XObject so `/F1` on page 1 and `/F1` on page 2
        // don't overwrite each other. Fallback map holds all candidates for any stream not linked to a page/form.
        var fallbackFonts = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        void AddFontEntries(string fontDictBody, Dictionary<string, int>? target)
        {
            foreach (Match r in Regex.Matches(fontDictBody, @"/([^\s/<>\[\]()]+)\s+(\d+)\s+0\s+R"))
            {
                if (!int.TryParse(r.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int f)
                    || !fontFileOfType0.ContainsKey(f))
                    continue;
                string fname = r.Groups[1].Value;
                if (target != null) target[fname] = f;
                if (!fallbackFonts.TryGetValue(fname, out var list)) fallbackFonts[fname] = list = new List<int>();
                if (!list.Contains(f)) list.Add(f);
            }
        }
        Dictionary<string, int>? ExtractFontsFromResources(string dict)
        {
            string? resText = null;
            if (Ref(dict, @"/Resources\s+(\d+)\s+0\s+R") is int resNum && byNumber.TryGetValue(resNum, out var resObj))
                resText = resObj.Dict;
            else
            {
                int ri = dict.IndexOf("/Resources", StringComparison.Ordinal);
                if (ri >= 0) resText = dict.Substring(ri);
            }
            if (resText == null) return null;
            string? fontBody = null;
            if (Regex.Match(resText, @"/Font\s*<<([^<>]*)>>") is { Success: true } direct)
                fontBody = direct.Groups[1].Value;
            else if (Ref(resText, @"/Font\s+(\d+)\s+0\s+R") is int fontObjNum && byNumber.TryGetValue(fontObjNum, out var fontObj))
                fontBody = fontObj.Dict;
            if (fontBody == null) return null;
            var map = new Dictionary<string, int>(StringComparer.Ordinal);
            AddFontEntries(fontBody, map);
            return map.Count > 0 ? map : null;
        }

        // Seed fallback from all inline /Font dictionaries in case a stream isn't reached via /Page or /Form.
        foreach (Match res in Regex.Matches(text, @"/Font\s*<<([^<>]*)>>"))
            AddFontEntries(res.Groups[1].Value, target: null);

        var fontsForStream = new Dictionary<int, Dictionary<string, int>>();
        foreach (var o in objects)
        {
            if (Has(o.Dict, @"/Type\s*/Page(?![\w])"))
            {
                var pageFonts = ExtractFontsFromResources(o.Dict);
                if (pageFonts == null) continue;
                if (Ref(o.Dict, @"/Contents\s+(\d+)\s+0\s+R") is int single)
                    fontsForStream[single] = pageFonts;
                else if (Regex.Match(o.Dict, @"/Contents\s*\[([^\]]*)\]") is { Success: true } arr)
                    foreach (Match cm in Regex.Matches(arr.Groups[1].Value, @"(\d+)\s+0\s+R"))
                        if (int.TryParse(cm.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int cNum))
                            fontsForStream[cNum] = pageFonts;
            }
            else if (o.DataStart >= 0 && Has(o.Dict, @"/Subtype\s*/Form(?![\w])"))
            {
                if (ExtractFontsFromResources(o.Dict) is { } formFonts)
                    fontsForStream[o.Number] = formFonts;
            }
        }

        var fontFiles = new HashSet<int>(fontFileOfType0.Values);
        foreach (var o in objects)
        {
            if (o.DataStart < 0 || fontFiles.Contains(o.Number) || Has(o.Dict, @"/Subtype\s*/Image")) continue;
            if (Inflate(pdf, o) is string content && content.Contains("Tf", StringComparison.Ordinal))
            {
                if (fontsForStream.TryGetValue(o.Number, out var scoped))
                    CollectShownGlyphs(content, scoped, type0 => used[fontFileOfType0[type0]]);
                else
                    CollectShownGlyphsFallback(content, fallbackFonts, type0 => used[fontFileOfType0[type0]]);
            }
        }

        // ---- subset each font program ----
        var replaced = new Dictionary<int, (string Dict, byte[] Data)>();
        foreach (var (ff, glyphs) in used)
        {
            var o = byNumber[ff];
            if (!Has(o.Dict, @"/Filter\s*/FlateDecode") || InflateBytes(pdf, o) is not byte[] program) continue;
            if (program.Length < 12) continue;
            bool collection = program.AsSpan(0, 4).SequenceEqual("ttcf"u8);
            int face = collection ? FaceIndex(program, nameOfFile[ff]) : 0;
            if (face < 0) continue;
            if (HarfBuzz.Subset(program, face, glyphs) is not byte[] subset) continue;
            if (!collection && subset.Length >= program.Length) continue; // a collection goes whatever it saves: the wrong face shows
            byte[] packed = Deflate(subset);
            string dict = Regex.Replace(o.Dict, @"/Length\s+\d+", "/Length " + packed.Length.ToString(CultureInfo.InvariantCulture));
            dict = Regex.Replace(dict, @"/Length1\s+\d+", "/Length1 " + subset.Length.ToString(CultureInfo.InvariantCulture));
            replaced[ff] = (dict, packed);
        }
        if (replaced.Count == 0) return null;

        // ---- write it back: same objects in the same order, a fresh xref ----
        using var ms = new MemoryStream(pdf.Length);
        void Ascii(string s) { var b = Latin1.GetBytes(s); ms.Write(b, 0, b.Length); }
        ms.Write(pdf, 0, objects[0].Start);
        var offsets = new Dictionary<int, long>();
        foreach (var o in objects)
        {
            offsets[o.Number] = ms.Position;
            if (replaced.TryGetValue(o.Number, out var r))
            {
                Ascii($"{o.Number} 0 obj\n{r.Dict}\nstream\n");
                ms.Write(r.Data, 0, r.Data.Length);
                Ascii("\nendstream\nendobj\n");
            }
            else ms.Write(pdf, o.Start, o.End - o.Start);
        }
        long xref = ms.Position;
        var sb = new StringBuilder();
        sb.Append("xref\n0 ").Append(count).Append('\n').Append("0000000000 65535 f \n");
        for (int n = 1; n < count; n++) sb.Append(offsets[n].ToString("D10", CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        Ascii(sb.ToString());
        Ascii(trailer);
        Ascii($"startxref\n{xref.ToString(CultureInfo.InvariantCulture)}\n%%EOF\n");
        return ms.ToArray();
    }

    // "N 0 obj <<dict>> [stream ... endstream] endobj": the dictionary text and, for a stream, where its
    // data lies (by its direct /Length — an indirect one is out of scope).
    internal static bool ParseObject(string text, PdfObject o)
    {
        var m = Regex.Match(text.Substring(o.Start, Math.Min(32, o.End - o.Start)), @"^(\d+)\s+0\s+obj\s*");
        if (!m.Success || int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) != o.Number) return false;
        int bodyStart = o.Start + m.Length;
        int endobj = text.IndexOf("endobj", bodyStart, o.End - bodyStart, StringComparison.Ordinal);
        if (endobj < 0) return false;
        int dictEnd = FindDictionaryEnd(text, bodyStart, endobj);
        int searchFrom = dictEnd >= 0 ? dictEnd : bodyStart;
        int streamKw = FindStreamKeyword(text, searchFrom, endobj);
        bool isStream = streamKw >= 0;
        o.Dict = text.Substring(bodyStart, (isStream ? streamKw : endobj) - bodyStart).Trim();
        if (!isStream) return true;
        if (Regex.Match(o.Dict, @"/Length\s+(\d+)(?!\s+\d+\s+R)") is not { Success: true } len) return false;
        if (!int.TryParse(len.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int dataLen)) return false;
        int data = streamKw + 6;
        if (data < o.End && text[data] == '\r') data++;
        if (data < o.End && text[data] == '\n') data++;
        o.DataStart = data;
        o.DataLength = dataLen;
        return (long)o.DataStart + o.DataLength <= o.End;
    }

    // Index just past the closing ">>" of the object's top-level dictionary, skipping nested <<...>> and PDF
    // literal strings (...) and hex strings <...>. Avoids mistaking "stream" inside a font name like /BitstreamVeraSans for a stream.
    private static int FindDictionaryEnd(string text, int start, int end)
    {
        int i = start;
        while (i < end && char.IsWhiteSpace(text[i])) i++;
        if (i + 1 >= end || text[i] != '<' || text[i + 1] != '<') return -1;
        int depth = 0, paren = 0;
        for (; i < end; i++)
        {
            char c = text[i];
            if (paren > 0)
            {
                if (c == '\\' && i + 1 < end) { i++; continue; }
                if (c == '(') paren++;
                else if (c == ')') paren--;
                continue;
            }
            if (c == '(') { paren = 1; continue; }
            if (c == '<' && i + 1 < end && text[i + 1] == '<') { depth++; i++; continue; }
            // A hex string: its '>' followed by the dictionary's ">>" must not be read as the close itself.
            if (c == '<') { int close = text.IndexOf('>', i + 1, end - i - 1); if (close < 0) return -1; i = close; continue; }
            if (c == '>' && i + 1 < end && text[i + 1] == '>')
            {
                depth--;
                i++;
                if (depth == 0) return i + 1;
            }
        }
        return -1;
    }

    private static int FindStreamKeyword(string text, int start, int end)
    {
        int i = start;
        while (i < end && char.IsWhiteSpace(text[i])) i++;
        if (i + 6 < end && string.CompareOrdinal(text, i, "stream", 0, 6) == 0
            && (text[i + 6] == '\n' || text[i + 6] == '\r'))
            return i;
        return -1;
    }

    private static bool Has(string dict, string pattern) => Regex.IsMatch(dict, pattern);

    private static int? Ref(string dict, string pattern)
        => Regex.Match(dict, pattern) is { Success: true } m ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;

    private static byte[]? InflateBytes(byte[] pdf, PdfObject o)
    {
        if (o.DataStart < 0 || !Has(o.Dict, @"/Filter\s*/FlateDecode")) return null;
        try
        {
            using var z = new ZLibStream(new MemoryStream(pdf, o.DataStart, o.DataLength), CompressionMode.Decompress);
            using var outMs = new MemoryStream();
            z.CopyTo(outMs);
            return outMs.ToArray();
        }
        catch (InvalidDataException) { return null; }
    }

    private static string? Inflate(byte[] pdf, PdfObject o) => InflateBytes(pdf, o) is byte[] b ? Latin1.GetString(b) : null;

    private static byte[] Deflate(byte[] data)
    {
        using var outMs = new MemoryStream();
        using (var z = new ZLibStream(outMs, CompressionLevel.Optimal, leaveOpen: true)) z.Write(data, 0, data.Length);
        return outMs.ToArray();
    }

    // ToUnicode: every source code in bfchar pairs and bfrange ranges.
    internal static void AddCMapSources(string cmap, HashSet<int> glyphs)
    {
        foreach (Match block in Regex.Matches(cmap, @"beginbfchar(.*?)endbfchar", RegexOptions.Singleline))
            foreach (Match pair in Regex.Matches(block.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<[0-9A-Fa-f]*>"))
                glyphs.Add(int.Parse(pair.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        foreach (Match block in Regex.Matches(cmap, @"beginbfrange(.*?)endbfrange", RegexOptions.Singleline))
            // Each match takes the whole line, <lo> <hi> and its <dst> or [<dst> …]: left over, a <dst> paired with the
            // next line's <lo> as a range, keeping nearly the whole font — or overflowing int.Parse past two units.
            foreach (Match range in Regex.Matches(block.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*(?:<[^>]*>|\[[^\]]*\])"))
            {
                int lo = int.Parse(range.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                int hi = int.Parse(range.Groups[2].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                for (int g = lo; g <= hi && g - lo < 65536; g++) glyphs.Add(g);
            }
    }

    // The only face of a collection with this PostScript name (name ID 6, in any of its records), or -1.
    internal static int FaceIndex(byte[] font, string? fontName)
    {
        if (fontName == null) return -1;
        string wanted = fontName.Substring(fontName.IndexOf('+') + 1); // past the "ABCDEF+" tag
        try
        {
            int found = -1;
            for (int i = 0, count = I32(font, 8); i < count; i++)
            {
                if (!HasPostScriptName(font, I32(font, 12 + i * 4), wanted)) continue;
                if (found >= 0) return -1;
                found = i;
            }
            return found;
        }
        catch (ArgumentOutOfRangeException) { return -1; } // a damaged collection: this font stays, the others are still cut
    }

    internal static bool HasPostScriptName(byte[] font, int face, string wanted)
    {
        for (int t = 0, tables = U16(font, face + 4); t < tables; t++)
        {
            int entry = face + 12 + t * 16;
            if (!font.AsSpan(entry, 4).SequenceEqual("name"u8)) continue;
            int table = I32(font, entry + 8);
            int strings = table + U16(font, table + 4);
            for (int k = 0, records = U16(font, table + 2); k < records; k++)
            {
                int r = table + 6 + k * 12;
                if (U16(font, r + 6) != 6) continue;
                var encoding = U16(font, r) == 1 ? Latin1 : Encoding.BigEndianUnicode; // platform 1 (Mac) is one byte a character
                if (encoding.GetString(font.AsSpan(strings + U16(font, r + 10), U16(font, r + 8))) == wanted) return true;
            }
        }
        return false;
    }

    private static int U16(byte[] b, int at) => BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(at, 2));
    private static int I32(byte[] b, int at) => BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(at, 4));

    // The codes shown in a content stream: a small tokenizer that follows the font selected by Tf and reads
    // the 2-byte codes of every hex string (Skia writes glyph ids as <hhhh…>, alone or inside TJ arrays).
    private static void CollectShownGlyphs(string content, Dictionary<string, int> fontByName, Func<int, HashSet<int>> glyphsOf)
        => CollectShownGlyphsCore(content, name => fontByName.TryGetValue(name, out int obj) ? obj : -1, null, glyphsOf);

    private static void CollectShownGlyphsFallback(string content, Dictionary<string, List<int>> fontByName, Func<int, HashSet<int>> glyphsOf)
        => CollectShownGlyphsCore(content, null, name => fontByName.TryGetValue(name, out var list) ? list : null, glyphsOf);

    private static void CollectShownGlyphsCore(
        string content,
        Func<string, int>? singleResolver,
        Func<string, List<int>?>? multiResolver,
        Func<int, HashSet<int>> glyphsOf)
    {
        int singleFont = -1;
        List<int>? multiFonts = null;
        string? lastName = null;
        for (int i = 0; i < content.Length; i++)
        {
            char c = content[i];
            if (c == '%') { while (i < content.Length && content[i] != '\n' && content[i] != '\r') i++; continue; }
            if (c == '(')
            {
                int depth = 1;
                for (i++; i < content.Length && depth > 0; i++)
                {
                    if (content[i] == '\\') { i++; continue; }
                    if (content[i] == '(') depth++;
                    else if (content[i] == ')') depth--;
                }
                i--;
                continue;
            }
            if (c == '<')
            {
                if (i + 1 < content.Length && content[i + 1] == '<') { i++; continue; }
                int close = content.IndexOf('>', i + 1);
                if (close < 0) return;
                if (singleFont >= 0 || (multiFonts != null && multiFonts.Count > 0))
                {
                    var hex = new StringBuilder();
                    for (int k = i + 1; k < close; k++) if (Uri.IsHexDigit(content[k])) hex.Append(content[k]);
                    if (singleFont >= 0)
                    {
                        var set = glyphsOf(singleFont);
                        for (int k = 0; k + 4 <= hex.Length; k += 4)
                            set.Add(int.Parse(hex.ToString(k, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    }
                    else if (multiFonts != null)
                    {
                        for (int k = 0; k + 4 <= hex.Length; k += 4)
                        {
                            int gid = int.Parse(hex.ToString(k, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                            foreach (int f in multiFonts) glyphsOf(f).Add(gid);
                        }
                    }
                }
                i = close;
                continue;
            }
            if (c == '/')
            {
                int s = ++i;
                while (i < content.Length && !char.IsWhiteSpace(content[i]) && "/[]<>()%{}".IndexOf(content[i]) < 0) i++;
                lastName = content.Substring(s, i - s);
                i--;
                continue;
            }
            if (c == 'T' && i + 1 < content.Length && content[i + 1] == 'f'
                && (i + 2 >= content.Length || char.IsWhiteSpace(content[i + 2]))
                && (i == 0 || char.IsWhiteSpace(content[i - 1])))
            {
                singleFont = lastName != null && singleResolver != null ? singleResolver(lastName) : -1;
                multiFonts = lastName != null && multiResolver != null ? multiResolver(lastName) : null;
                i++;
            }
        }
    }

    // hb_subset through the HarfBuzz native library Avalonia.Skia ships (its managed binding covers shaping
    // only). RETAIN_GIDS keeps every glyph at its id — removed ones become empty — so the PDF's codes need
    // no remapping.
    internal static class HarfBuzz
    {
        private const string Lib = "libHarfBuzzSharp";
        // RETAIN_GIDS, and NO_LAYOUT_CLOSURE: the page content is already-shaped glyph ids, so the glyphs a
        // GSUB substitution could reach (ligatures, alternates) are dead weight — with the closure, Inter kept
        // 73 outlines for a line of text. NOTDEF_OUTLINE (0x40): a character no installed font has is drawn with
        // .notdef — the box the screen shows — and hb_subset drops that outline by default, so the PDF printed a
        // blank there (measured 2026-09-15: Hangul on the Ubuntu CI runner, which has no CJK font).
        private const uint RetainGids = 0x2 | 0x40 | 0x200;
        private const int MemoryModeDuplicate = 0;
        // Tables nothing reads go: the page holds shaped glyph ids and the font is a CIDFontType2 with an Identity map, so
        // neither the layout tables nor cmap have a use. Both have to go. Re-packing GDEF for a sparse set of a big CJK
        // font makes hb_subset 8.3.1 fail, which left the font whole (measured: YaHei UI, JhengHei UI); without GDEF it
        // gets as far as cmap, and re-packing that for a set of thousands fails too or, worse, reads through a null
        // pointer — an access violation, which kills the process (measured: YaHei with 9,971 different characters).
        private const int DropTableTagSet = 3; // HB_SUBSET_SETS_DROP_TABLE_TAG
        private static readonly uint[] UnusedTables = { 0x47444546, 0x47535542, 0x47504F53, 0x636D6170 }; // GDEF, GSUB, GPOS, cmap

        public static byte[]? Subset(byte[] font, int index, HashSet<int> glyphs)
        {
            IntPtr blob = IntPtr.Zero, face = IntPtr.Zero, input = IntPtr.Zero, sub = IntPtr.Zero, outBlob = IntPtr.Zero;
            var pin = GCHandle.Alloc(font, GCHandleType.Pinned);
            try
            {
                blob = hb_blob_create(pin.AddrOfPinnedObject(), (uint)font.Length, MemoryModeDuplicate, IntPtr.Zero, IntPtr.Zero);
                if (blob == IntPtr.Zero) return null;
                face = hb_face_create(blob, (uint)index);
                input = hb_subset_input_create_or_fail();
                if (face == IntPtr.Zero || input == IntPtr.Zero) return null;
                hb_subset_input_set_flags(input, RetainGids);
                var set = hb_subset_input_glyph_set(input);
                if (set == IntPtr.Zero) return null;
                foreach (int g in glyphs) hb_set_add(set, (uint)g);
                var dropped = hb_subset_input_set(input, DropTableTagSet);
                if (dropped == IntPtr.Zero) return null;
                foreach (uint tag in UnusedTables) hb_set_add(dropped, tag);
                sub = hb_subset_or_fail(face, input);
                if (sub == IntPtr.Zero) return null;
                outBlob = hb_face_reference_blob(sub);
                if (outBlob == IntPtr.Zero) return null;
                IntPtr data = hb_blob_get_data(outBlob, out uint length);
                if (data == IntPtr.Zero || length == 0 || length > int.MaxValue) return null;
                var result = new byte[length];
                Marshal.Copy(data, result, 0, (int)length);
                return result;
            }
            finally
            {
                if (outBlob != IntPtr.Zero) hb_blob_destroy(outBlob);
                if (sub != IntPtr.Zero) hb_face_destroy(sub);
                if (input != IntPtr.Zero) hb_subset_input_destroy(input);
                if (face != IntPtr.Zero) hb_face_destroy(face);
                if (blob != IntPtr.Zero) hb_blob_destroy(blob);
                pin.Free();
            }
        }

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_blob_create(IntPtr data, uint length, int mode, IntPtr userData, IntPtr destroy);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_face_create(IntPtr blob, uint index);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_subset_input_create_or_fail();
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern void hb_subset_input_set_flags(IntPtr input, uint flags);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_subset_input_glyph_set(IntPtr input);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_subset_input_set(IntPtr input, int setType);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern void hb_set_add(IntPtr set, uint codepoint);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_subset_or_fail(IntPtr face, IntPtr input);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_face_reference_blob(IntPtr face);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr hb_blob_get_data(IntPtr blob, out uint length);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern void hb_blob_destroy(IntPtr blob);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern void hb_face_destroy(IntPtr face);
        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)] private static extern void hb_subset_input_destroy(IntPtr input);
    }
}

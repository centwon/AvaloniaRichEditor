namespace AvaloniaRichEditor.Documents;

/// <summary>Reads an image's pixel dimensions directly from its encoded header, without decoding it.
/// From the WinUI port (2026-09-16): the renderer needs the source size to decode a picture at the size it
/// is drawn, and the size presets need it for "original size" — both used to decode the whole bitmap (and
/// keep it on the model) just to read <c>.Size</c>.</summary>
internal static class ImageInfo
{
    /// <summary>Returns the (width, height) in pixels, or (0, 0) when the format/header isn't recognized.</summary>
    public static (double Width, double Height) GetPixelSize(byte[] b)
    {
        if (b == null || b.Length < 8) return (0, 0);

        // PNG: 8-byte signature, then IHDR (length+type) — width @16, height @20, big-endian.
        if (b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b.Length >= 24)
            return (BE32(b, 16), BE32(b, 20));

        // GIF: "GIF", logical screen width @6 / height @8, little-endian 16-bit.
        if (b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' && b.Length >= 10)
            return (LE16(b, 6), LE16(b, 8));

        // BMP: BITMAPCOREHEADER (12 bytes: 16-bit LE width @18 / height @20) or BITMAPINFOHEADER+
        // (40+ bytes: signed 32-bit LE width @18 / height @22; height may be negative = top-down).
        if (b[0] == (byte)'B' && b[1] == (byte)'M' && b.Length >= 22)
        {
            long dibSize = LE32(b, 14);
            if (dibSize == 12)
                return (LE16(b, 18), LE16(b, 20));
            if (b.Length >= 26)
            {
                // Widened before Abs: Math.Abs(int.MinValue) throws, and the image menus read this outside any catch.
                long w = (int)LE32(b, 18);
                long h = (int)LE32(b, 22);
                return (System.Math.Abs(w), System.Math.Abs(h));
            }
        }

        // JPEG: scan for a Start-Of-Frame marker; height @marker+5, width @marker+7 (big-endian).
        // When SOF declares height == 0 (DNL mode), scan past SOS entropy data (skipping 0xFF 0x00
        // byte-stuffing and RST0..RST7) for a DNL (0xFFDC) marker carrying the true height.
        if (b[0] == 0xFF && b[1] == 0xD8)
        {
            int i = 2;
            int dnlWidth = -1;
            bool inEntropy = false;
            while (i + 1 < b.Length)
            {
                if (inEntropy)
                {
                    if (b[i] != 0xFF) { i++; continue; }
                    byte next = b[i + 1];
                    if (next == 0x00 || next == 0xFF || (next >= 0xD0 && next <= 0xD7)) { i += (next == 0xFF ? 1 : 2); continue; }
                    inEntropy = false; // real marker ends the entropy scan
                }
                if (b[i] != 0xFF) { i++; continue; }
                byte marker = b[i + 1];
                // A marker may be preceded by any number of 0xFF fill bytes, and a few markers carry no length.
                // Reading either as a segment length skipped past the frame header, and a picture whose size could
                // not be read was decoded whatever it claimed — the pixel cap's way round (round 35).
                if (marker == 0xFF) { i++; continue; }
                if (marker == 0x00 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD9)) { i += 2; continue; }
                if (i + 3 >= b.Length) break;
                if (dnlWidth < 0 && marker >= 0xC0 && marker <= 0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC)
                {
                    if (i + 9 >= b.Length) break;
                    int h = BE16(b, i + 5), w = BE16(b, i + 7);
                    if (h > 0) return (w, h);
                    dnlWidth = w;
                }
                else if (dnlWidth >= 0 && marker == 0xDC && i + 6 <= b.Length)
                {
                    return (dnlWidth, BE16(b, i + 4));
                }
                int seg = BE16(b, i + 2);
                if (seg < 2) break;
                i += 2 + seg;
                if (marker == 0xDA) inEntropy = true; // SOS header followed by entropy-coded scan data
            }
            if (dnlWidth >= 0) return (dnlWidth, 0);
        }

        // ICO / CUR: 00 00 01 00 (icon) or 00 00 02 00 (cursor). Inspect embedded PNG/DIB entries so an
        // oversized PNG wrapped inside an .ico container cannot bypass MaxDecodePixels.
        if (b.Length >= 22 && b[0] == 0 && b[1] == 0 && (b[2] == 1 || b[2] == 2) && b[3] == 0)
        {
            int count = LE16(b, 4);
            if (count > 0)
            {
                const int maxScanEntries = 4096;
                if (count > maxScanEntries) return (MaxDecodePixels, 2); // reject absurd directory counts
                int available = System.Math.Min(count, (b.Length - 6) / 16);
                double maxW = 0, maxH = 0;
                for (int k = 0; k < available; k++)
                {
                    int entry = 6 + k * 16;
                    if (entry + 16 > b.Length) break;
                    double ew = b[entry] == 0 ? 256 : b[entry];
                    double eh = b[entry + 1] == 0 ? 256 : b[entry + 1];
                    long size = LE32(b, entry + 8);
                    long off = LE32(b, entry + 12);
                    if (off >= 6 && size >= 24 && off + size <= b.Length)
                    {
                        int io = (int)off;
                        if (b[io] == 0x89 && b[io + 1] == 0x50 && b[io + 2] == 0x4E && b[io + 3] == 0x47)
                        {
                            ew = BE32(b, io + 16);
                            eh = BE32(b, io + 20);
                        }
                        else if (size >= 40 && LE32(b, io) >= 40)
                        {
                            ew = System.Math.Abs((long)(int)LE32(b, io + 4));
                            eh = System.Math.Abs((long)(int)LE32(b, io + 8)) / 2; // ICO DIB includes AND mask
                        }
                    }
                    if (ew * eh > maxW * maxH) { maxW = ew; maxH = eh; }
                }
                if (maxW > 0 && maxH > 0) return (maxW, maxH);
            }
        }

        // WEBP: "RIFF"…"WEBP", then one of the three first-chunk layouts. Covering all of them matters —
        // most .webp files in the wild are plain lossy 'VP8 ' (no extended header), which used to be
        // rejected here (drag-and-drop refused the file, paste couldn't size it).
        if (b.Length >= 25 && b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F'
            && b[8] == (byte)'W' && b[9] == (byte)'E' && b[10] == (byte)'B' && b[11] == (byte)'P'
            && b[12] == (byte)'V' && b[13] == (byte)'P' && b[14] == (byte)'8')
        {
            // 'VP8X' extended header: canvas size @24/27 as 24-bit LE minus 1.
            if (b[15] == (byte)'X' && b.Length >= 30)
            {
                int w = (b[24] | (b[25] << 8) | (b[26] << 16)) + 1;
                int h = (b[27] | (b[28] << 8) | (b[29] << 16)) + 1;
                return (w, h);
            }
            // 'VP8 ' lossy: 3-byte frame tag @20, sync code 9D 01 2A @23, then 14-bit LE width @26 / height @28.
            if (b[15] == (byte)' ' && b.Length >= 30 && b[23] == 0x9D && b[24] == 0x01 && b[25] == 0x2A)
                return (LE16(b, 26) & 0x3FFF, LE16(b, 28) & 0x3FFF);
            // 'VP8L' lossless: signature 0x2F @20, then a 28-bit field: (width-1) low 14 bits, (height-1) next 14.
            if (b[15] == (byte)'L' && b[20] == 0x2F)
            {
                uint bits = (uint)(b[21] | (b[22] << 8) | (b[23] << 16) | (b[24] << 24));
                return ((int)(bits & 0x3FFF) + 1, (int)((bits >> 14) & 0x3FFF) + 1);
            }
        }

        return (0, 0);
    }

    // Pictures whose header claims more pixels than this are not decoded — treated as undecodable bytes are: paste,
    // import and insert refuse them, and one already in a document keeps its bytes (a save writes them back) but is
    // not drawn. A few hundred KB of PNG can claim 40000x40000; decoding it took 1.6 GB, and a
    // decode "to a small width" took more (2 GB for 20000x20000 — Skia decodes whole, then scales), measured on
    // real Skia in round 35. 100 MP is past every camera but the 200 MP phone modes.
    internal const double MaxDecodePixels = 100_000_000;

    /// <summary>True when decoding would exceed <see cref="MaxDecodePixels"/>: by the header, or by the size the decoder
    /// itself reads, which is the one it allocates.</summary>
    internal static bool TooLargeToDecode(byte[] b)
    {
        var (w, h) = GetPixelSize(b);
        if (w * h > MaxDecodePixels) return true;
        try
        {
            using var codec = SkiaSharp.SKCodec.Create(new System.IO.MemoryStream(b)); // reads the header only
            return codec != null && (double)codec.Info.Width * codec.Info.Height > MaxDecodePixels;
        }
        catch (System.Exception ex) { RichEditorDiagnostics.Report(ex); return false; } // no such decoder here: the header's word
    }

    /// <summary>Decodes <paramref name="b"/> whole, or throws — for too large a picture as for undecodable bytes,
    /// so every caller's existing failure path handles both.</summary>
    internal static Avalonia.Media.Imaging.Bitmap Decode(byte[] b)
    {
        if (TooLargeToDecode(b)) throw new System.InvalidOperationException($"The picture claims more than {MaxDecodePixels:0} pixels.");
        using var ms = new System.IO.MemoryStream(b);
        return new Avalonia.Media.Imaging.Bitmap(ms);
    }

    /// <summary>The picture as it is to be seen: a photograph whose camera wrote it lying and says how to turn it (EXIF) is
    /// turned, and encoded again; any other is the array given. For a picture that comes in — everything after that shows the
    /// bytes as they are, and so does Word with the pictures of an RTF.</summary>
    internal static byte[] Upright(byte[] b)
    {
        if (b is not [0xFF, 0xD8, ..]) return b; // cameras write JPEG
        try
        {
            using var codec = SkiaSharp.SKCodec.Create(new System.IO.MemoryStream(b));
            if (codec == null || codec.EncodedOrigin == SkiaSharp.SKEncodedOrigin.TopLeft || TooLargeToDecode(b)) return b;
            using var lying = SkiaSharp.SKBitmap.Decode(codec);
            if (lying == null) return b;
            int origin = (int)codec.EncodedOrigin, w = lying.Width, h = lying.Height;
            bool turned = origin >= 5; // 5 to 8 stand on a side
            float right = turned ? h : w, bottom = turned ? w : h;
            // Where the picture's columns and rows go: 2, 3, 6 and 7 begin at the right, 3, 4, 7 and 8 at the bottom.
            float x = origin is 2 or 3 or 6 or 7 ? -1 : 1, y = origin is 3 or 4 or 7 or 8 ? -1 : 1;
            var matrix = turned
                ? new SkiaSharp.SKMatrix(0, x, x < 0 ? right : 0, y, 0, y < 0 ? bottom : 0, 0, 0, 1)
                : new SkiaSharp.SKMatrix(x, 0, x < 0 ? right : 0, 0, y, y < 0 ? bottom : 0, 0, 0, 1);
            using var upright = new SkiaSharp.SKBitmap(lying.Info.WithSize((int)right, (int)bottom)); // in the same colors
            using (var canvas = new SkiaSharp.SKCanvas(upright))
            {
                canvas.SetMatrix(matrix);
                canvas.DrawBitmap(lying, 0, 0);
            }
            using var file = upright.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 95);
            return file?.ToArray() ?? b;
        }
        catch (System.Exception ex) { RichEditorDiagnostics.Report(ex); return b; }
    }

    private static int BE16(byte[] b, int i) => (b[i] << 8) | b[i + 1];
    private static long BE32(byte[] b, int i) => ((long)b[i] << 24) | ((long)b[i + 1] << 16) | ((long)b[i + 2] << 8) | b[i + 3];
    private static int LE16(byte[] b, int i) => b[i] | (b[i + 1] << 8);
    private static long LE32(byte[] b, int i) => (uint)(b[i] | (b[i + 1] << 8) | (b[i + 2] << 16) | (b[i + 3] << 24));
}

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Controls;

/// <summary>The bitmaps pictures are DRAWN with: decoded at the device-pixel size they are drawn at (with
/// headroom), never above the source, and decoded again larger when a draw asks for more (zoom in, a resize).
/// <para>From the WinUI port, which measured the cost of the alternative (2026-09-16): six 4000x3000 photos
/// shown 240 px wide held ~280 MB of decoded pixels; decoded to the display size, the cost followed the display
/// and not the source. Here the renderer called the model's <c>Image</c> getter, which decodes at source size
/// and keeps the bitmap on the element — and on every undo snapshot, since Clone shares it.</para>
/// <para>Entries hang off the encoded byte array weakly, so a picture's display bitmap goes when its bytes do
/// (deleted, and out of the undo history). Replaced bitmaps are left to the GC rather than disposed: a scene
/// already handed to the compositor may still draw the old one.</para></summary>
internal sealed class ImageDisplayCache
{
    private sealed class Entry
    {
        public Bitmap? Bitmap;   // null = undecodable, remembered so the render path doesn't retry every frame
        public bool AtSourceSize; // no request can get more detail from these bytes
        public bool CanDownscale; // true when ImageInfo read the source size so DecodeToWidth can shrink it
        // The size the decode was ASKED for. A later request is compared with this, not with what came back:
        // a decoder may round below the target, and comparing against the result re-decoded every frame.
        public int TargetWidth, TargetHeight;
        // Per-frame high-water mark so an image drawn both large and small in the same frame never thrashes.
        public long LastFrameId;
        public int FrameMaxW, FrameMaxH;
        public int SmallFrames;
        public int Page; // the printed page that drew it last (NextPage)
    }

    private readonly ConditionalWeakTable<byte[], Entry> _entries = new();
    private long _frameId = 1;

    /// <summary>Advances the render frame counter so downgrade decisions inspect the maximum requested size
    /// across an entire frame (avoiding thrashing when the same <c>byte[]</c> is drawn at two sizes).</summary>
    public void BeginFrame()
    {
        _frameId++;
        _ahead.Clear(); // this frame asks again for what it still wants
    }

    private int _page;

    /// <summary>Before each page of a print: disposes the bitmaps that the page just drawn did not use, except those of
    /// <paramref name="keep"/>. Every picture of the document stayed until the last page: 40 photos took 780 MB (measured
    /// 2026-12-25). Those of the page before stay, since a paragraph or a table row may run on over the break.</summary>
    /// <remarks>Only for a cache whose bitmaps are drawn at once, as a printed page's are: a scene handed to the compositor
    /// may still draw its own (see the class).</remarks>
    public void NextPage(IReadOnlySet<byte[]> keep)
    {
        Release((bytes, e) => e.Page < _page && !keep.Contains(bytes));
        _page++;
    }

    /// <summary>Disposes them all: the print is over.</summary>
    public void Clear() => Release((_, _) => true);

    private void Release(Func<byte[], Entry, bool> which)
    {
        List<KeyValuePair<byte[], Entry>>? gone = null;
        foreach (var kv in _entries) if (kv.Value.Bitmap != null && which(kv.Key, kv.Value)) (gone ??= []).Add(kv);
        if (gone == null) return;
        foreach (var (bytes, entry) in gone)
        {
            _entries.Remove(bytes);
            entry.Bitmap!.Dispose();
        }
    }

    // Decodes aim this much above the requested size, so a slow zoom doesn't re-decode on every notch.
    internal const double Headroom = 1.25;

    internal const int MaxDisplayDim = 16384; // 16384x16384 = 268 MP > MaxDecodePixels; prevents int overflow
    private const long DowngradePixelThreshold = 1_000_000; // > ~4 MB decoded bitmap before considering downgrade

    /// <summary>The bitmap to draw <paramref name="rawBytes"/> with at <paramref name="pixelWidth"/> ×
    /// <paramref name="pixelHeight"/> device pixels. <paramref name="modelBitmap"/> is the element's own decoded
    /// bitmap if it already has one (read without decoding); it is used when it is sharp enough, since it costs
    /// nothing more. With <paramref name="ahead"/> — a picture drawn out of view — nothing is decoded here: what there is
    /// so far is returned, null if nothing, and the decoding goes on beside the painting.</summary>
    public Bitmap? Get(byte[] rawBytes, Bitmap? modelBitmap, int pixelWidth, int pixelHeight, bool ahead = false)
    {
        int clampedW = Math.Clamp(pixelWidth, 1, MaxDisplayDim);
        int clampedH = Math.Clamp(pixelHeight, 1, MaxDisplayDim);
        if (modelBitmap != null && !Smaller(modelBitmap, clampedW, clampedH)) return modelBitmap;

        int tw = (int)Math.Min(MaxDisplayDim, Math.Ceiling(clampedW * Headroom));
        int th = (int)Math.Min(MaxDisplayDim, Math.Ceiling(clampedH * Headroom));

        if (_entries.TryGetValue(rawBytes, out var entry))
        {
            if (entry.Bitmap == null) return modelBitmap;
            entry.Page = _page;
            if (entry.LastFrameId != _frameId)
            {
                bool prevFrameWasSmall = entry.CanDownscale
                    && (long)entry.Bitmap.PixelSize.Width * entry.Bitmap.PixelSize.Height > DowngradePixelThreshold
                    && entry.FrameMaxW > 0
                    && entry.Bitmap.PixelSize.Width > entry.FrameMaxW * 2
                    && entry.Bitmap.PixelSize.Height > entry.FrameMaxH * 2;
                entry.SmallFrames = prevFrameWasSmall ? entry.SmallFrames + 1 : 0;
                entry.LastFrameId = _frameId;
                entry.FrameMaxW = tw;
                entry.FrameMaxH = th;
            }
            else
            {
                if (tw > entry.FrameMaxW) entry.FrameMaxW = tw;
                if (th > entry.FrameMaxH) entry.FrameMaxH = th;
            }

            bool sharpEnough = entry.AtSourceSize || (clampedW <= entry.TargetWidth && clampedH <= entry.TargetHeight);
            // Downgrade only after 2 consecutive whole frames where every draw of this byte[] stayed small
            // (e.g. after returning from 300-DPI print or deep zoom), never thrashing on multi-size draws or
            // headerless images that Decode cannot shrink.
            bool shouldDowngrade = entry.SmallFrames >= 2
                && entry.CanDownscale
                && (long)entry.Bitmap.PixelSize.Width * entry.Bitmap.PixelSize.Height > DowngradePixelThreshold
                && entry.Bitmap.PixelSize.Width > tw * 2
                && entry.Bitmap.PixelSize.Height > th * 2;
            if (sharpEnough && !shouldDowngrade) return entry.Bitmap;
        }

        if (ahead) { DecodeAhead(rawBytes, tw, th); return entry?.Bitmap ?? modelBitmap; }
        // It came into view while it was being decoded: the rest of that takes less than a decode of its own.
        var decoded = _decoding is { } d && ReferenceEquals(d.Bytes, rawBytes) && (d.Width, d.Height) == (tw, th)
            ? d.Work.GetAwaiter().GetResult() : Decode(rawBytes, tw, th);
        _ahead.RemoveAll(a => ReferenceEquals(a.Bytes, rawBytes));
        return Keep(rawBytes, entry, tw, th, decoded) ? decoded.bitmap ?? modelBitmap : entry!.Bitmap;
    }

    // False when it is not kept: a failed upgrade leaves the bitmap there was.
    private bool Keep(byte[] rawBytes, Entry? entry, int tw, int th, (Bitmap? bitmap, bool atSourceSize, bool canDownscale) decoded)
    {
        if (decoded.bitmap == null && entry?.Bitmap != null) return false;
        _entries.AddOrUpdate(rawBytes, new Entry
        {
            Bitmap = decoded.bitmap,
            AtSourceSize = decoded.atSourceSize,
            CanDownscale = decoded.canDownscale,
            TargetWidth = tw,
            TargetHeight = th,
            LastFrameId = _frameId,
            FrameMaxW = tw,
            FrameMaxH = th,
            Page = _page,
        });
        return true;
    }

    // ---- decoding ahead ------------------------------------------------------------------------------
    // A paint draws one viewport more on each side than the screen shows, and decoded every picture it met there: each
    // 12-megapixel photo a scroll came near held it up by 53 ms, four frames (measured 2026-12-31). Those out of view are
    // now decoded on another thread, one at a time, and are there by the time the scroll gets to them. Nobody is told: what
    // brings one into view paints anyway, and a paint for it alone took the place of one of the scroll's (26 ms for 13).

    private readonly List<(byte[] Bytes, int Width, int Height)> _ahead = new(); // this frame's, not begun yet
    private (byte[] Bytes, int Width, int Height, Entry? Before, Task<(Bitmap? bitmap, bool atSourceSize, bool canDownscale)> Work)? _decoding;

    private void DecodeAhead(byte[] rawBytes, int width, int height)
    {
        if (_decoding is { } d && ReferenceEquals(d.Bytes, rawBytes) && d.Width >= width && d.Height >= height) return;
        int i = _ahead.FindIndex(a => ReferenceEquals(a.Bytes, rawBytes));
        if (i < 0) _ahead.Add((rawBytes, width, height));
        else _ahead[i] = (rawBytes, Math.Max(width, _ahead[i].Width), Math.Max(height, _ahead[i].Height)); // drawn twice
        if (_decoding == null) DecodeNext();
    }

    private void DecodeNext()
    {
        var (bytes, width, height) = _ahead[0];
        _ahead.RemoveAt(0);
        _entries.TryGetValue(bytes, out var before);
        var ui = Dispatcher.UIThread;
        _decoding = (bytes, width, height, before, Task.Run(() =>
        {
            try { return Decode(bytes, width, height); }
            finally { ui.Post(Decoded); }
        }));
    }

    private void Decoded()
    {
        var (bytes, width, height, before, work) = _decoding!.Value;
        _decoding = null;
        _entries.TryGetValue(bytes, out var now);
        // Not when it came into view meanwhile, and was kept there.
        if (ReferenceEquals(now, before)) Keep(bytes, now, width, height, work.GetAwaiter().GetResult());
        if (_ahead.Count > 0) DecodeNext();
    }

    private static bool Smaller(Bitmap bmp, int w, int h)
        => w > bmp.PixelSize.Width + 1 || h > bmp.PixelSize.Height + 1; // +1: request vs aspect-fitted rounding

    // The smallest size with the source's aspect that COVERS boxW × boxH, never enlarging. A picture is drawn
    // stretched into its rect, which need not have the source's proportions (an <img width height>, the edge
    // handles); fitting INSIDE the box left the long axis short and the picture soft along it (from the WinUI
    // port, 2026-09-19). One uniform scale also keeps requests totally ordered, so pictures sharing bytes at
    // different proportions converge on one decode. The source size comes from the header; when the header
    // isn't one ImageInfo reads, the picture is decoded whole, as it always was.
    private static (Bitmap? bitmap, bool atSourceSize, bool canDownscale) Decode(byte[] rawBytes, int boxW, int boxH)
    {
        try
        {
            var (natW, natH) = ImageInfo.GetPixelSize(rawBytes);
            if (ImageInfo.TooLargeToDecode(rawBytes)) return (null, true, false); // DecodeToWidth decodes whole first
            bool knownSize = natW > 0 && natH > 0;
            using var ms = new System.IO.MemoryStream(rawBytes);
            double s = knownSize ? Math.Max(boxW / natW, boxH / natH) : 1;
            if (s >= 1) return (new Bitmap(ms), true, knownSize);
            // Ceiling: rounding down would land a pixel short of the box. The epsilon keeps an exact fit from
            // rounding up past it on floating-point noise.
            int width = Math.Min((int)natW, Math.Max(1, (int)Math.Ceiling(natW * s - 1e-9)));
            return (Bitmap.DecodeToWidth(ms, width, BitmapInterpolationMode.HighQuality), false, true);
        }
        catch (Exception ex)
        {
            RichEditorDiagnostics.Report(ex);
            return (null, true, false);
        }
    }

    // ---- test seam ----
    internal Bitmap? CachedFor(byte[] rawBytes) => _entries.TryGetValue(rawBytes, out var e) ? e.Bitmap : null;
}

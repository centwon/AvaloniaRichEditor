using Avalonia.Media.Imaging;

namespace AvaloniaRichEditor.Documents;

/// <summary>A block-level image (its own line/paragraph), as opposed to a small in-line
/// <see cref="InlineImage"/>. Used for larger pictures; supports resize.</summary>
public class ImageBlock : Block
{
    /// <summary>Creates a block picture. Its top margin is <see cref="Block.AutoTopMargin"/>: one line
    /// gap below whatever precedes it, since a paragraph carries no bottom margin of its own.</summary>
    public ImageBlock()
    {
        MarginTop = AutoTopMargin;
    }

    private Bitmap? _cachedBitmap;
    // Set when a decode of RawBytes threw, so the render path doesn't retry the bad bytes every frame.
    // Crucially the bytes themselves are KEPT (the format may decode on another platform/codec, and a
    // save must not silently drop the picture); only the decode attempt is suppressed.
    private bool _decodeFailed;

    /// <summary>Original encoded image bytes (JPEG/PNG/...). When present this is the data source
    /// of truth: serialization stores these bytes verbatim (no re-encoding) and <see cref="Image"/>
    /// is decoded from them lazily on first access.</summary>
    public byte[]? RawBytes { get; private set; }

    /// <summary>MIME type of <see cref="RawBytes"/> (e.g. "image/jpeg").</summary>
    public string? MimeType { get; private set; }

    /// <summary>Decoded bitmap (render cache). Lazily created from <see cref="RawBytes"/> on first
    /// access. Setting a bitmap directly discards the raw bytes — serialization then falls back to
    /// PNG-encoding the bitmap.</summary>
    public Bitmap? Image
    {
        get
        {
            if (_cachedBitmap == null && RawBytes != null && !_decodeFailed)
            {
                try { _cachedBitmap = ImageInfo.Decode(RawBytes); } // bounded: see ImageInfo.MaxDecodePixels
                // undecodable now: stop retrying, but keep the bytes
                catch (System.Exception ex) { RichEditorDiagnostics.Report(ex); _decodeFailed = true; }
            }
            return _cachedBitmap;
        }
        set { _cachedBitmap = value; RawBytes = null; MimeType = null; _decodeFailed = false; }
    }

    /// <summary>The decoded bitmap if one exists, WITHOUT decoding — what the undo budget measures
    /// (<see cref="Image"/>'s getter would decode just to be weighed).</summary>
    internal Bitmap? CachedBitmap => _cachedBitmap;

    /// <summary>Sets the image from its original encoded bytes. Pass <paramref name="decoded"/>
    /// when a bitmap is already in hand to seed the render cache and avoid a second decode.</summary>
    public void SetImageData(byte[] bytes, string? mimeType, Bitmap? decoded = null)
    {
        System.ArgumentNullException.ThrowIfNull(bytes);
        RawBytes = bytes;
        MimeType = mimeType ?? "image/png";
        _cachedBitmap = decoded;
        _decodeFailed = false; // new bytes deserve a fresh decode attempt
    }

    /// <summary>Display width in device-independent pixels. <see cref="double.NaN"/> = natural size.</summary>
    public double Width { get; set; } = double.NaN;
    /// <summary>Display height in device-independent pixels. <see cref="double.NaN"/> = natural size.</summary>
    public double Height { get; set; } = double.NaN;

    // The size it is drawn at. A side that is not set follows the other in the picture's own proportions; with neither set,
    // or a picture that does not tell its size, it is 200.
    internal (double Width, double Height) DrawnSize
    {
        get
        {
            if (Width > 0 != Height > 0)
            {
                var (w, h) = RawBytes != null ? ImageInfo.GetPixelSize(RawBytes) : (_cachedBitmap?.Size.Width ?? 0, _cachedBitmap?.Size.Height ?? 0);
                if (w > 0 && h > 0) return Width > 0 ? (Width, Width * h / w) : (Height * w / h, Height);
            }
            return (Width > 0 ? Width : 200, Height > 0 ? Height : 200);
        }
    }

    /// <summary>Accessibility description of the image (HTML <c>alt</c>). Null = none.</summary>
    public string? AltText { get; set; }

    /// <inheritdoc/>
    public override TextElement Clone()
    {
        // RawBytes and the decoded bitmap are immutable as used here, so clones (undo snapshots)
        // share the references — no extra memory per checkpoint.
        var c = new ImageBlock
        {
            Width = this.Width,
            Height = this.Height,
            AltText = this.AltText,
            Indent = this.Indent,
            MarginTop = this.MarginTop,
            MarginBottom = this.MarginBottom
        };
        c.RawBytes = RawBytes;
        c.MimeType = MimeType;
        c._cachedBitmap = _cachedBitmap;
        c._decodeFailed = _decodeFailed;
        return c;
    }
}

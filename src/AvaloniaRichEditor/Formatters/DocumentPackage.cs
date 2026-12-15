using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using AvaloniaRichEditor.Documents;

namespace AvaloniaRichEditor.Formatters;

/// <summary>Reads and writes the <c>.flow</c> package format (roadmap N6-7): a ZIP container with
/// <c>meta.json</c> (container format marker: <c>{"format":"flow","version":"1.0"}</c>),
/// <c>document.json</c> (the library's JSON schema, its image pool referencing zip entries instead
/// of embedding base64) and <c>images/&lt;sha256&gt;</c> entries holding the original encoded bytes
/// stored uncompressed — they are already JPEG/PNG-compressed, so the win over plain JSON is
/// dropping the ~33% base64 overhead, not deflate. The JSON string contract
/// (<see cref="DocumentSerializer"/>) is unchanged; this is an additional layer for file-based
/// interchange.</summary>
public static class DocumentPackage
{
    // The largest picture entry read back. Well past any photograph's encoded size.
    internal const long MaxPictureBytes = 256L * 1024 * 1024;

    // The largest document.json read back — the same bound (user decision, 2026-10-17). Without pictures, which are
    // entries of their own, a document's JSON is a few MB; inflated without a bound, a 379 KB package came out at
    // 400 million characters and 1.9 GB (1.3.0 audit).
    internal const long MaxDocumentBytes = 256L * 1024 * 1024;

    // The most picture bytes one package reads back, all its pictures together. Each picture had its bound but their sum
    // had none: a document referring to many keys of highly compressed zeros inflated to tens of GB. Past it the package is
    // refused like a damaged one — opened without its pictures, the next save would drop them (2026-11-08).
    internal const long MaxPictureTotalBytes = 1024L * 1024 * 1024;

    /// <summary>Writes <paramref name="document"/> to <paramref name="destination"/> as a .flow
    /// package. The stream is left open.</summary>
    public static void Save(FlowDocument document, Stream destination)
    {
        var (dto, images) = DocumentSerializer.BuildDto(document);
        WriteDto(dto, images, destination);
    }

    // Pure-data half of Save: strips bytes from the DTO pool and writes the zip. No model/brush
    // reads, so async save paths can run this off the UI thread after building the DTO on it.
    internal static void WriteDto(FlowDocumentDto dto, Dictionary<string, (byte[] Bytes, string Mime)> images, Stream destination)
    {
        if (images.Count > 0)
        {
            // Pool entries carry only the mime type; the bytes live in zip entries with the same key.
            dto.Images = new Dictionary<string, ImagePoolDto>();
            foreach (var (key, img) in images)
                dto.Images[key] = new ImagePoolDto { MimeType = img.Mime };
        }

        using var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);

        // Container manifest: marks the package format independently of the JSON document schema, so the
        // .flow layout can evolve (extra entries, etc.) and a reader can tell a too-new package apart.
        // The version mirrors the document format version (single source). Readers tolerate its absence.
        var metaEntry = zip.CreateEntry("meta.json", CompressionLevel.Optimal);
        using (var s = metaEntry.Open())
        {
            var meta = System.Text.Encoding.UTF8.GetBytes(
                $"{{\"format\":\"flow\",\"version\":\"{DocumentSerializer.CurrentSchemaVersion}\"}}");
            s.Write(meta, 0, meta.Length);
        }

        var docEntry = zip.CreateEntry("document.json", CompressionLevel.Optimal); // text deflates well
        using (var s = docEntry.Open())
            JsonSerializer.Serialize(s, dto, DocumentJsonContext.Wire.FlowDocumentDto);
        foreach (var (key, img) in images)
        {
            // Already-compressed image bytes: store as-is (deflate would cost CPU for ~0% gain).
            var entry = zip.CreateEntry("images/" + key, CompressionLevel.NoCompression);
            using var s = entry.Open();
            s.Write(img.Bytes, 0, img.Bytes.Length);
        }
    }

    /// <summary>Reads a <c>.flow</c> package from <paramref name="source"/>. Image decoding is deferred
    /// to first render. The stream is left open.</summary>
    /// <exception cref="InvalidDataException">The stream is not a readable <c>.flow</c> package: not a zip,
    /// damaged, or a zip with no <c>document.json</c> (a .docx, say — every package this library writes
    /// has one).</exception>
    /// <exception cref="JsonException">The package's <c>document.json</c> is not valid JSON.</exception>
    public static FlowDocument Load(Stream source)
    {
        var (dto, pool) = ReadPackage(source);
        DocumentSerializer.EnsureDocumentShape(dto);
        return DocumentSerializer.FromDto(dto, pool);
    }

    // Thread-free half of Load: zip + JSON parsing and byte extraction only, no model objects.
    // Async loaders run this on a background thread and build the model with FromDto on the UI
    // thread (model brushes/decorations are Avalonia thread-affine objects).
    internal static (FlowDocumentDto? Dto, Dictionary<string, (byte[] Bytes, string Mime)> Pool) ReadPackage(Stream source, long maxPictureTotal = MaxPictureTotalBytes)
    {
        var pool = new Dictionary<string, (byte[] Bytes, string Mime)>();
        try
        {
            using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
            var docEntry = zip.GetEntry("document.json");
            // A zip without document.json is some other zip — a .docx is one. It used to read as an EMPTY
            // document, which replaced whatever was open and marked it saved, so the next save wrote the
            // blank over the original. Reported like any other unreadable package. (Backported 2026-09-12
            // from the WinUI port, where it was a user decision.)
            if (docEntry == null) throw new InvalidDataException("The zip has no document.json.");
            FlowDocumentDto? dto;
            using (var json = new MemoryStream())
            {
                using (var s = docEntry.Open())
                {
                    var chunk = new byte[81920];
                    int n;
                    while ((n = s.Read(chunk, 0, chunk.Length)) > 0)
                    {
                        json.Write(chunk, 0, n);
                        if (json.Length > MaxDocumentBytes) throw new InvalidDataException("The package's document.json is too large.");
                    }
                }
                json.Position = 0;
                dto = JsonSerializer.Deserialize(json, DocumentJsonContext.Default.FlowDocumentDto);
            }

            // Blocks referencing the same hash share one byte[] instance, like the JSON pool path.
            // Only the pictures the document USES are read, each up to MaxPictureBytes: every images/ entry used to
            // be inflated whole, so a 63 KB package held 64 MB of zeros nothing referred to (round 35) — a zip bomb
            // needs no more than that.
            var used = DocumentSerializer.ImageRefs(dto);
            long total = 0;
            var imgChunk = new byte[81920];
            foreach (var entry in zip.Entries)
            {
                if (!entry.FullName.StartsWith("images/", StringComparison.Ordinal)) continue;
                string key = entry.FullName.Substring("images/".Length);
                if (key.Length == 0 || !used.Contains(key) || pool.ContainsKey(key)) continue;
                using var es = entry.Open();
                using var ms = new MemoryStream();
                int n;
                while ((n = es.Read(imgChunk, 0, imgChunk.Length)) > 0 && ms.Length <= MaxPictureBytes)
                {
                    ms.Write(imgChunk, 0, n);
                    if (total + ms.Length > maxPictureTotal) throw new InvalidDataException("The package's pictures are too large.");
                }
                total += ms.Length;
                if (total > maxPictureTotal) throw new InvalidDataException("The package's pictures are too large.");
                if (ms.Length > MaxPictureBytes) continue; // not a picture anyone took; still counted against total
                var bytes = ms.ToArray();
                // A null pool entry ("k": null) threw NullReferenceException out of the load.
                string mime = ImageMime.Safe(dto?.Images != null && dto.Images.TryGetValue(key, out var meta) ? meta?.MimeType : null, bytes);
                pool[key] = (bytes, mime);
            }
            return (dto, pool);
        }
        // A corrupt package used to come back as an empty document. That is the worst outcome
        // available: the host has no way to tell "this file was empty" from "this file is damaged",
        // shows the user a blank editor, and a save then overwrites a recoverable file with nothing.
        // Malformed input is reported; the caller decides what to tell the user. (2026-07-31)
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("The stream is not a readable .flow package.", ex);
        }
    }
}

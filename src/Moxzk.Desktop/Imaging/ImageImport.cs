using Avalonia;
using Avalonia.Platform;
using SkiaSharp;
using Avalonia.Media.Imaging;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

public sealed record ImportedPage(PageDocument Document, Bitmap Image, Bitmap Thumbnail) : IDisposable
{
    public void Dispose() { Image.Dispose(); Thumbnail.Dispose(); }
}

public static class ImageImport
{
    internal static IReadOnlyList<string> Extensions { get; } = [".png", ".jpg", ".jpeg", ".jfif", ".webp", ".bmp", ".gif"];
    private const int MaxThumbnailEdge = 320;

    public static async Task<ImportedPage> ReadAsync(string name, Stream input, CancellationToken token = default)
    {
        // Bound compressed input before invoking the native image decoder.
        const int maxBytes = 64 * 1024 * 1024;
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if (bytes.Length + read > maxBytes) throw new InvalidDataException("ภาพมีขนาดเกิน 64 MB");
            bytes.Write(buffer, 0, read);
        }
        token.ThrowIfCancellationRequested();
        if (bytes.Length == 0) throw new InvalidDataException("ไฟล์ว่าง");
        var data = bytes.ToArray();
        return await Task.Run(() => Decode(data, name, null), token).ConfigureAwait(false);
    }

    public static Task<ImportedPage> DecodeAsync(PageDocument page, CancellationToken cancellationToken = default) =>
        Task.Run(() => Decode(page.Artwork, page.Name, page), cancellationToken);

    internal static Task DecodeProjectAsync(IReadOnlyList<PageDocument> pages, ImportedPage?[] staged,
        CancellationToken token, int selected = 0, Action? pageChecked = null)
    {
        if (pages.Count == 0) return Task.CompletedTask;
        var order = Enumerable.Range(0, pages.Count).OrderBy(i => Math.Abs(i - selected)).ToArray();
        var keep = PageImages.NearbyIndices(pages, selected).ToHashSet();
        var largest = pages.Max(page => 4L * page.PixelWidth * page.PixelHeight);
        var options = new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1,
                (int)Math.Clamp(PageImages.Budget / largest, 1, 6))
        };
        return Parallel.ForEachAsync(order, options, (i, _) =>
        {
            var page = pages[i];
            if (keep.Contains(i)) staged[i] = Decode(page.Artwork, page.Name, page);
            else VerifyArtworkHeader(page);
            pageChecked?.Invoke();
            return ValueTask.CompletedTask;
        });
    }

    private static void VerifyArtworkHeader(PageDocument page)
    {
        using var codec = SkiaBuffers.CreateCodec(page.Artwork, out var stream);
        using (stream) ValidateHeader(codec, page);
    }

    internal static Task<Bitmap> DecodeThumbnailAsync(PageDocument page, CancellationToken cancellationToken = default) =>
        Task.Run(() => DecodeStored(page, thumbnail: true), cancellationToken);

    internal static Bitmap DecodeArtwork(PageDocument page) => DecodeStored(page, thumbnail: false);

    // Existing projects use the encoded pixel grid, including for old EXIF-tagged
    // artwork. Rotating that grid would detach accepted patches, paint and lettering.
    private static void ValidateHeader(SKCodec? codec, PageDocument page)
    {
        if (codec is null) throw new InvalidDataException($"อ่านภาพในโปรเจกต์ไม่ได้: {page.Name}");
        if ((long)codec.Info.Width * codec.Info.Height > 32_000_000)
            throw new InvalidDataException($"ภาพมีความละเอียดเกิน 32 ล้านพิกเซล: {page.Name}");
        if (codec.Info.Width != page.PixelWidth || codec.Info.Height != page.PixelHeight)
            throw new InvalidDataException($"ขนาดภาพไม่ตรงกับข้อมูลของหน้า {page.Name}");
    }

    private static Bitmap DecodeStored(PageDocument page, bool thumbnail)
    {
        using var stream = SkiaBuffers.OpenReadStream(page.Artwork);
        using (var header = new SKManagedStream(stream, false))
        using (var codec = SKCodec.Create(header))
        {
            ValidateHeader(codec, page);
            if (codec.EncodedOrigin != SKEncodedOrigin.TopLeft)
            {
                using var pixels = SkiaBuffers.DecodeRawPixels(codec);
                if (!thumbnail) return ToBitmap(pixels);
                using var full = ToBitmap(pixels);
                return Thumbnail(full);
            }
        }

        // Keep the normal fast path, including downsampled decoding for distant pages.
        stream.Position = 0;
        if (thumbnail && Math.Max(page.PixelWidth, page.PixelHeight) > MaxThumbnailEdge)
            return page.PixelWidth >= page.PixelHeight
                ? Bitmap.DecodeToWidth(stream, MaxThumbnailEdge, BitmapInterpolationMode.HighQuality)
                : Bitmap.DecodeToHeight(stream, MaxThumbnailEdge, BitmapInterpolationMode.HighQuality);
        if (!thumbnail) SkiaBuffers.RecordDecode();
        var image = new Bitmap(stream);
        if (image.PixelSize == new PixelSize(page.PixelWidth, page.PixelHeight)) return image;
        image.Dispose();
        throw new InvalidDataException($"ขนาดภาพไม่ตรงกับข้อมูลของหน้า {page.Name}");
    }

    private static Bitmap ToBitmap(SKBitmap pixels) =>
        new(PixelFormat.Bgra8888, AlphaFormat.Premul, pixels.GetPixels(),
            new PixelSize(pixels.Width, pixels.Height), new Vector(96, 96), pixels.RowBytes);

    private static Bitmap DecodeImport(ref ReadOnlyMemory<byte> data, string name)
    {
        // Some decoders return a partially populated bitmap on truncated input. Check
        // the result of the one full decode and use those very pixels for the thumbnail.
        using var codec = SkiaBuffers.CreateCodec(data, out var stream);
        using (stream)
        {
            if (codec == null) throw new ArgumentException($"ไม่รองรับชนิดภาพหรือส่วนหัวเสียหาย · {name}");
            var info = codec.Info;
            if ((long)info.Width * info.Height > 32_000_000) throw new InvalidDataException("ภาพมีความละเอียดเกิน 32 ล้านพิกเซล");
            if (codec.EncodedFormat == SKEncodedImageFormat.Png && data.Span.LastIndexOf("IEND"u8) is var end &&
                (end < 0 || end + 8 > data.Length) ||
                codec.EncodedFormat == SKEncodedImageFormat.Jpeg && data.Span.LastIndexOf((ReadOnlySpan<byte>)[255, 217]) < 0)
                throw new InvalidDataException("ข้อมูลท้ายภาพไม่ครบ");
            using var pixels = SkiaBuffers.DecodeRawPixels(codec);
            if (codec.EncodedOrigin == SKEncodedOrigin.TopLeft) return ToBitmap(pixels);

            using var oriented = SkiaBuffers.Orient(pixels, codec.EncodedOrigin);
            using var normalized = oriented.Encode(SKEncodedImageFormat.Png, 100)
                ?? throw new InvalidDataException("บันทึกภาพหลังปรับทิศทางไม่ได้");
            if (normalized.Size > 64 * 1024 * 1024)
                throw new InvalidDataException("ภาพหลังปรับทิศทางมีขนาดเกิน 64 MB");
            data = normalized.ToArray();
            return ToBitmap(oriented);
        }
    }

    private static Bitmap Thumbnail(Bitmap image)
    {
        var size = image.PixelSize;
        var scale = Math.Min(1, (double)MaxThumbnailEdge / Math.Max(size.Width, size.Height));
        var thumbnailSize = new PixelSize(Math.Max(1, (int)Math.Round(size.Width * scale)),
            Math.Max(1, (int)Math.Round(size.Height * scale)));
        return image.CreateScaledBitmap(thumbnailSize, BitmapInterpolationMode.HighQuality);
    }

    private static ImportedPage Decode(ReadOnlyMemory<byte> data, string name, PageDocument? stored)
    {
        var image = stored == null ? DecodeImport(ref data, name) : DecodeArtwork(stored);
        try
        {
            var thumbnail = Thumbnail(image);
            var page = stored ?? new PageDocument(Guid.NewGuid(), name, data, image.PixelSize.Width, image.PixelSize.Height, []);
            return new ImportedPage(page, image, thumbnail);
        }
        catch { image.Dispose(); throw; }
    }
}

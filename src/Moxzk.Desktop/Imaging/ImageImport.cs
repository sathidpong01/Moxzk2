using Avalonia;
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

    public static async Task<ImportedPage> ReadAsync(string name, Stream input)
    {
        // Bound compressed input before invoking the native image decoder.
        const int maxBytes = 64 * 1024 * 1024;
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            if (bytes.Length + read > maxBytes) throw new InvalidDataException("ภาพมีขนาดเกิน 64 MB");
            bytes.Write(buffer, 0, read);
        }
        var data = bytes.ToArray();
        return await Task.Run(() => Decode(data, name, null)).ConfigureAwait(false);
    }

    public static Task<ImportedPage> DecodeAsync(PageDocument page, CancellationToken cancellationToken = default) =>
        Task.Run(() => Decode(page.Artwork, page.Name, page), cancellationToken);

    internal static Task DecodeProjectAsync(IReadOnlyList<PageDocument> pages, ImportedPage[] staged, CancellationToken token)
    {
        // Each worker owns one slot. The caller can release partial results once all workers stop.
        var options = new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1, 6)
        };
        return Parallel.ForAsync(0, pages.Count, options, (index, _) =>
        {
            var page = pages[index];
            staged[index] = Decode(page.Artwork, page.Name, page);
            return ValueTask.CompletedTask;
        });
    }

    private static ImportedPage Decode(ReadOnlyMemory<byte> data, string name, PageDocument? stored)
    {
        using var stream = System.Runtime.InteropServices.MemoryMarshal.TryGetArray(data, out var bytes)
            ? new MemoryStream(bytes.Array!, bytes.Offset, bytes.Count, writable: false)
            : new MemoryStream(data.ToArray(), writable: false);
        var image = new Bitmap(stream);
        try
        {
            if ((long)image.PixelSize.Width * image.PixelSize.Height > 32_000_000)
                throw new InvalidDataException("ภาพมีความละเอียดเกิน 32 ล้านพิกเซล");
            if (stored is not null && (image.PixelSize.Width != stored.PixelWidth || image.PixelSize.Height != stored.PixelHeight))
                throw new InvalidDataException($"ขนาดภาพไม่ตรงกับข้อมูลของหน้า {name}");
            const int maxThumbnailEdge = 320;
            var size = image.PixelSize;
            var scale = Math.Min(1, (double)maxThumbnailEdge / Math.Max(size.Width, size.Height));
            var thumbnailSize = new PixelSize(Math.Max(1, (int)Math.Round(size.Width * scale)),
                Math.Max(1, (int)Math.Round(size.Height * scale)));
            var thumbnail = image.CreateScaledBitmap(thumbnailSize, BitmapInterpolationMode.HighQuality);
            var page = stored ?? new PageDocument(Guid.NewGuid(), name, data, image.PixelSize.Width, image.PixelSize.Height, []);
            return new ImportedPage(page, image, thumbnail);
        }
        catch { image.Dispose(); throw; }
    }
}

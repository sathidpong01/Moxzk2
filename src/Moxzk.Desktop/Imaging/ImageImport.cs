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

    private static readonly HashSet<(string Hash, int Width, int Height)> Verified = [];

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
            var key = (Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(page.Artwork.Span)),
                page.PixelWidth, page.PixelHeight);
            if (keep.Contains(i)) staged[i] = Decode(page.Artwork, page.Name, page);
            else
            {
                bool known;
                lock (Verified) known = Verified.Contains(key);
                if (!known)
                {
                    using var checkedImage = DecodeArtwork(page);
                }
            }
            // Only reuse a successful decode for identical bytes and dimensions in this process.
            lock (Verified)
            {
                if (Verified.Count >= 4096) Verified.Clear();
                Verified.Add(key);
            }
            pageChecked?.Invoke();
            return ValueTask.CompletedTask;
        });
    }

    internal static Bitmap DecodeArtwork(PageDocument page) => DecodeArtwork(page.Artwork, page.Name, page);

    private static Bitmap DecodeArtwork(ReadOnlyMemory<byte> data, string name, PageDocument? stored)
    {
        using var stream = System.Runtime.InteropServices.MemoryMarshal.TryGetArray(data, out var bytes)
            ? new MemoryStream(bytes.Array!, bytes.Offset, bytes.Count, writable: false)
            : new MemoryStream(data.ToArray(), writable: false);
        using (var header = new SkiaSharp.SKManagedStream(stream, false))
        using (var codec = SkiaSharp.SKCodec.Create(header))
        {
            if (codec is null && stored is null) throw new ArgumentException($"อ่านภาพไม่ได้: {name}", nameof(data));
            if (codec is null) throw new InvalidDataException($"อ่านภาพในโปรเจกต์ไม่ได้: {name}");
            if ((long)codec.Info.Width * codec.Info.Height > 32_000_000)
                throw new InvalidDataException($"ภาพมีความละเอียดเกิน 32 ล้านพิกเซล: {name}");
            if (stored is not null && (codec.Info.Width != stored.PixelWidth || codec.Info.Height != stored.PixelHeight))
                throw new InvalidDataException($"ขนาดภาพไม่ตรงกับข้อมูลของหน้า {name}");
        }
        stream.Position = 0;
        var image = new Bitmap(stream);
        try
        {
            if ((long)image.PixelSize.Width * image.PixelSize.Height > 32_000_000)
                throw new InvalidDataException("ภาพมีความละเอียดเกิน 32 ล้านพิกเซล");
            if (stored is not null && (image.PixelSize.Width != stored.PixelWidth || image.PixelSize.Height != stored.PixelHeight))
                throw new InvalidDataException($"ขนาดภาพไม่ตรงกับข้อมูลของหน้า {name}");
            return image;
        }
        catch { image.Dispose(); throw; }
    }

    private static ImportedPage Decode(ReadOnlyMemory<byte> data, string name, PageDocument? stored)
    {
        var image = DecodeArtwork(data, name, stored);
        try
        {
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

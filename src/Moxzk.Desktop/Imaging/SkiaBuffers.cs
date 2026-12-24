using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using SkiaSharp;

namespace Moxzk.Desktop.Imaging;

internal static class SkiaBuffers
{
    internal static int CpuThreads => Math.Clamp(Environment.ProcessorCount / 2, 4, 8);

    private readonly record struct PageKey(byte[] ArrayRef, int Offset, int Length, int PixelWidth, int PixelHeight);

    private sealed class CachedPage(PageKey key, SKImage image)
    {
        public PageKey Key { get; } = key;
        public SKImage Image { get; } = image;
        public List<(CleanPatch Patch, SKImage Image)> Patches { get; } = [];
        public long Stamp { get; set; }

        public void DisposeImages()
        {
            Image.Dispose();
            foreach (var (_, patch) in Patches) patch.Dispose();
            Patches.Clear();
        }
    }

    private static readonly object CacheLock = new();
    private static readonly List<CachedPage> PageCache = new(2);
    private static long _clock;

    internal static SKCodec? CreateCodec(ReadOnlyMemory<byte> data, out MemoryStream? stream)
    {
        stream = MemoryMarshal.TryGetArray(data, out var segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(data.ToArray(), writable: false);
        var skStream = new SKManagedStream(stream, disposeManagedStream: false);
        var codec = SKCodec.Create(skStream);
        if (codec is null)
        {
            skStream.Dispose();
            stream.Dispose();
            stream = null;
        }
        return codec;
    }

    internal static bool VerifyHeader(
        ReadOnlyMemory<byte> data,
        int expectedWidth,
        int expectedHeight,
        SKEncodedImageFormat? requiredFormat = null,
        long maxPixels = 32_000_000)
    {
        using var codec = CreateCodec(data, out var stream);
        using (stream)
        {
            if (codec is null) return false;
            if (requiredFormat is { } format && codec.EncodedFormat != format) return false;
            if (codec.Info.Width != expectedWidth || codec.Info.Height != expectedHeight) return false;
            return (long)codec.Info.Width * codec.Info.Height <= maxPixels;
        }
    }

    internal static SKBitmap? DecodeBitmap(ReadOnlyMemory<byte> data)
    {
        using var codec = CreateCodec(data, out var stream);
        using (stream)
            return codec is null ? null : SKBitmap.Decode(codec);
    }

    internal static SKImage DecodeImage(ReadOnlyMemory<byte> data, int expectedWidth, int expectedHeight,
        string sizeMismatchMessage, string decodeFailureMessage, Func<string, Exception> errorFactory)
    {
        using var codec = CreateCodec(data, out var stream);
        using (stream)
        {
            if (codec is null || codec.Info.Width != expectedWidth || codec.Info.Height != expectedHeight)
                throw errorFactory(sizeMismatchMessage);
            using var bitmap = SKBitmap.Decode(codec) ?? throw errorFactory(decodeFailureMessage);
            return SKImage.FromBitmap(bitmap) ?? throw errorFactory(decodeFailureMessage);
        }
    }

    internal static SKBitmap CropPage(
        PageDocument page,
        int left,
        int top,
        int right,
        int bottom,
        string sizeMismatchMessage,
        string decodeFailureMessage,
        Func<string, Exception> errorFactory)
    {
        var width = right - left;
        var height = bottom - top;
        if (!MemoryMarshal.TryGetArray(page.Artwork, out var segment) || segment.Array is null)
        {
            using var image = DecodeImage(page.Artwork, page.PixelWidth, page.PixelHeight, sizeMismatchMessage, decodeFailureMessage, errorFactory);
            return RenderCrop(image, left, top, width, height);
        }

        var key = new PageKey(segment.Array, segment.Offset, segment.Count, page.PixelWidth, page.PixelHeight);
        lock (CacheLock)
        {
            var entry = GetOrAddLocked(key, page, sizeMismatchMessage, decodeFailureMessage, errorFactory);
            return RenderCrop(entry.Image, left, top, width, height);
        }
    }

    internal static SKBitmap CropPageWithPatches(
        PageDocument page,
        int left,
        int top,
        int right,
        int bottom,
        CancellationToken token)
    {
        var width = right - left;
        var height = bottom - top;
        static Exception Error(string message) => new CleanException(message);

        if (!MemoryMarshal.TryGetArray(page.Artwork, out var segment) || segment.Array is null)
        {
            using var image = DecodeImage(page.Artwork, page.PixelWidth, page.PixelHeight,
                "อ่านภาพหรือขนาดภาพต้นฉบับไม่ได้", "อ่านภาพต้นฉบับไม่ได้", Error);
            var crop = new SKBitmap(width, height);
            try
            {
                using var canvas = new SKCanvas(crop);
                canvas.Clear(SKColors.White);
                canvas.Translate(-left, -top);
                canvas.DrawImage(image, 0, 0);
                foreach (var patch in page.Patches)
                {
                    token.ThrowIfCancellationRequested();
                    using var patchBmp = DecodeBitmap(patch.Image) ?? throw new CleanException("อ่านชั้นแก้ภาพไม่ได้");
                    canvas.DrawBitmap(patchBmp, patch.X, patch.Y);
                }
                return crop;
            }
            catch
            {
                crop.Dispose();
                throw;
            }
        }

        var key = new PageKey(segment.Array, segment.Offset, segment.Count, page.PixelWidth, page.PixelHeight);
        lock (CacheLock)
        {
            var entry = GetOrAddLocked(key, page, "อ่านภาพหรือขนาดภาพต้นฉบับไม่ได้", "อ่านภาพต้นฉบับไม่ได้", Error);
            if (!page.Patches.IsEmpty)
                SyncPatchesLocked(entry, page.Patches, token);
            var crop = new SKBitmap(width, height);
            try
            {
                using var canvas = new SKCanvas(crop);
                canvas.Clear(SKColors.White);
                canvas.Translate(-left, -top);
                canvas.DrawImage(entry.Image, 0, 0);
                if (!page.Patches.IsEmpty)
                {
                    var targetRect = new SKRect(left, top, right, bottom);
                    foreach (var patch in page.Patches)
                    {
                        token.ThrowIfCancellationRequested();
                        var patchRect = new SKRect(patch.X, patch.Y, patch.X + patch.Width, patch.Y + patch.Height);
                        if (!targetRect.IntersectsWith(patchRect)) continue;
                        var img = entry.Patches.First(p => p.Patch.Equals(patch)).Image;
                        canvas.DrawImage(img, patch.X, patch.Y);
                    }
                }
                return crop;
            }
            catch
            {
                crop.Dispose();
                throw;
            }
        }
    }

    internal static void ReleaseResources()
    {
        lock (CacheLock)
        {
            foreach (var entry in PageCache) entry.DisposeImages();
            PageCache.Clear();
        }
    }

    private static CachedPage GetOrAddLocked(
        PageKey key,
        PageDocument page,
        string sizeMismatchMessage,
        string decodeFailureMessage,
        Func<string, Exception> errorFactory)
    {
        for (var i = 0; i < PageCache.Count; i++)
        {
            if (PageCache[i].Key == key)
            {
                PageCache[i].Stamp = ++_clock;
                return PageCache[i];
            }
        }
        var image = DecodeImage(page.Artwork, page.PixelWidth, page.PixelHeight, sizeMismatchMessage, decodeFailureMessage, errorFactory);
        if (PageCache.Count >= 2)
        {
            var oldest = 0;
            for (var i = 1; i < PageCache.Count; i++)
                if (PageCache[i].Stamp < PageCache[oldest].Stamp) oldest = i;
            PageCache[oldest].DisposeImages();
            PageCache.RemoveAt(oldest);
        }
        var entry = new CachedPage(key, image) { Stamp = ++_clock };
        PageCache.Add(entry);
        return entry;
    }

    private static void SyncPatchesLocked(CachedPage entry, ImmutableArray<CleanPatch> patches, CancellationToken token)
    {
        var active = patches.ToHashSet();
        for (var i = entry.Patches.Count - 1; i >= 0; i--)
        {
            if (!active.Contains(entry.Patches[i].Patch))
            {
                entry.Patches[i].Image.Dispose();
                entry.Patches.RemoveAt(i);
            }
        }
        foreach (var patch in patches)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Patches.Any(p => p.Patch.Equals(patch))) continue;
            using var decoded = DecodeBitmap(patch.Image) ?? throw new CleanException("อ่านชั้นแก้ภาพไม่ได้");
            var img = SKImage.FromBitmap(decoded) ?? throw new CleanException("อ่านชั้นแก้ภาพไม่ได้");
            entry.Patches.Add((patch, img));
        }
    }

    private static SKBitmap RenderCrop(SKImage source, int left, int top, int width, int height)
    {
        var crop = new SKBitmap(width, height);
        using var canvas = new SKCanvas(crop);
        canvas.Clear(SKColors.White);
        canvas.DrawImage(source, new SKRect(left, top, left + width, top + height), new SKRect(0, 0, width, height));
        return crop;
    }
}

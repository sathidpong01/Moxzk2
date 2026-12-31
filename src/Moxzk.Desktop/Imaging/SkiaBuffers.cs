using System.Collections.Immutable;
using System.Runtime.CompilerServices;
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
        public Dictionary<CleanPatch, SKImage> Patches { get; } = [];
        public long Stamp { get; set; }

        public void DisposeImages()
        {
            Image.Dispose();
            foreach (var patch in Patches.Values) patch.Dispose();
            Patches.Clear();
        }
    }

    private static readonly object CacheLock = new();
    private static readonly List<CachedPage> PageCache = new(2);
    private static long _clock;

    internal static MemoryStream OpenReadStream(ReadOnlyMemory<byte> data) =>
        MemoryMarshal.TryGetArray(data, out var segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(data.ToArray(), writable: false);

    internal static SKCodec? CreateCodec(ReadOnlyMemory<byte> data, out MemoryStream? stream)
    {
        stream = OpenReadStream(data);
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

    internal static ReadOnlySpan<byte> BgraSpan(SKBitmap bitmap) =>
        bitmap.ColorType == SKColorType.Bgra8888 ? bitmap.GetPixelSpan() : default;

    internal static Span<byte> WritableBgraSpan(SKBitmap bitmap) =>
        bitmap.ColorType == SKColorType.Bgra8888
            ? MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(bitmap.GetPixelSpan()), bitmap.ByteCount)
            : default;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static SKColor ReadPixel(SKBitmap bitmap, ReadOnlySpan<byte> bgra, int rowBytes, int x, int y)
    {
        if (!bgra.IsEmpty)
        {
            var i = y * rowBytes + (x << 2);
            var a = bgra[i + 3];
            if (a == 255) return new SKColor(bgra[i + 2], bgra[i + 1], bgra[i], 255);
            if (a == 0) return SKColors.Transparent;
            if (bitmap.AlphaType != SKAlphaType.Premul) return new SKColor(bgra[i + 2], bgra[i + 1], bgra[i], a);
        }
        return bitmap.GetPixel(x, y);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void WritePixel(SKBitmap bitmap, Span<byte> bgra, int rowBytes, int x, int y, SKColor color)
    {
        if (!bgra.IsEmpty && color.Alpha is 255 or 0)
        {
            var i = y * rowBytes + (x << 2);
            if (color.Alpha == 0) bgra.Slice(i, 4).Clear();
            else { bgra[i] = color.Blue; bgra[i + 1] = color.Green; bgra[i + 2] = color.Red; bgra[i + 3] = 255; }
            return;
        }
        bitmap.SetPixel(x, y, color);
    }

    private static long _decodeCount;
    internal static long DecodeCount => Interlocked.Read(ref _decodeCount);
    internal static void RecordDecode() => Interlocked.Increment(ref _decodeCount);
    internal static void ResetDecodeCount() => Interlocked.Exchange(ref _decodeCount, 0);

    internal static SKBitmap DecodeRawPixels(SKCodec codec)
    {
        var pixels = new SKBitmap(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            RecordDecode();
            if (codec.GetPixels(pixels.Info, pixels.GetPixels()) != SKCodecResult.Success)
                throw new InvalidDataException("ข้อมูลภาพไม่ครบหรือเสียหาย");
            return pixels;
        }
        catch { pixels.Dispose(); throw; }
    }

    internal static SKBitmap Orient(SKBitmap source, SKEncodedOrigin origin)
    {
        var w = source.Width;
        var h = source.Height;
        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var target = new SKBitmap(swap ? h : w, swap ? w : h, source.ColorType, source.AlphaType);
        try
        {
            using var canvas = new SKCanvas(target);
            canvas.SetMatrix(origin switch
            {
                SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
                SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
                SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
                SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
                SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
                _ => SKMatrix.Identity
            });
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(source, 0, 0);
            return target;
        }
        catch { target.Dispose(); throw; }
    }

    internal static SKBitmap? DecodeBitmap(ReadOnlyMemory<byte> data)
    {
        RecordDecode();
        using var codec = CreateCodec(data, out var stream);
        using (stream)
            return codec is null ? null : SKBitmap.Decode(codec);
    }

    internal static SKImage DecodeImage(ReadOnlyMemory<byte> data, int expectedWidth, int expectedHeight,
        string sizeMismatchMessage, string decodeFailureMessage, Func<string, Exception> errorFactory)
    {
        RecordDecode();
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
                        canvas.DrawImage(entry.Patches[patch], patch.X, patch.Y);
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
        List<CleanPatch>? removed = null;
        foreach (var existing in entry.Patches.Keys)
            if (!active.Contains(existing)) (removed ??= []).Add(existing);
        if (removed is not null)
            foreach (var key in removed)
            {
                entry.Patches[key].Dispose();
                entry.Patches.Remove(key);
            }
        foreach (var patch in patches)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Patches.ContainsKey(patch)) continue;
            using var decoded = DecodeBitmap(patch.Image) ?? throw new CleanException("อ่านชั้นแก้ภาพไม่ได้");
            var img = SKImage.FromBitmap(decoded) ?? throw new CleanException("อ่านชั้นแก้ภาพไม่ได้");
            entry.Patches[patch] = img;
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

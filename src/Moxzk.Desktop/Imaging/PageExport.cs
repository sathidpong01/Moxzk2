using System.Buffers;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Persistence;
using SkiaSharp;

namespace Moxzk.Desktop.Imaging;

public enum ExportImageFormat { Png, Webp }

public static class PageExport
{
    private sealed class ExportSurface(PageDocument page, Bitmap artwork) : Control, IDisposable
    {
        private readonly Dictionary<Guid, Avalonia.Media.TextFormatting.TextLayout> _layouts =
            page.Texts.ToDictionary(t => t.Id, PageDrawing.CreateTextLayout);
        private readonly PatchDrawing _patches = new();
        public override void Render(DrawingContext context)
        { _patches.Update(page); PageDrawing.Draw(context, page, artwork, t => _layouts[t.Id], _patches); }
        public void Dispose() { _patches.Dispose(); foreach (var layout in _layouts.Values) layout.Dispose(); }
    }

    public static RenderTargetBitmap Render(PageDocument page, Bitmap artwork)
    {
        Dispatcher.UIThread.VerifyAccess();
        using var surface = new ExportSurface(page, artwork) { Width = page.PixelWidth, Height = page.PixelHeight };
        surface.Measure(new Size(page.PixelWidth, page.PixelHeight));
        surface.Arrange(new Rect(0, 0, page.PixelWidth, page.PixelHeight));
        var result = new RenderTargetBitmap(new PixelSize(page.PixelWidth, page.PixelHeight), new Vector(96, 96));
        try { result.Render(surface); return result; }
        catch { result.Dispose(); throw; }
    }

    public static async Task PngAsync(string path, PageDocument page, Bitmap artwork, CancellationToken cancellationToken = default)
    {
        CheckExtension(path, ".png");
        cancellationToken.ThrowIfCancellationRequested();
        using var bitmap = await Dispatcher.UIThread.InvokeAsync(() => RenderForExport(page, artwork));
        await Task.Run(() => AtomicFile.WriteAsync(path, (stream, token) =>
        {
            token.ThrowIfCancellationRequested();
            bitmap.Save(stream, PngBitmapEncoderOptions.Default);
            return Task.CompletedTask;
        }, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public static async Task WebpAsync(string path, PageDocument page, Bitmap artwork, int quality = 92, CancellationToken cancellationToken = default)
    {
        CheckExtension(path, ".webp");
        cancellationToken.ThrowIfCancellationRequested();
        var (pixels, width, height, byteLength) = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            using var bitmap = RenderForExport(page, artwork);
            return CopyPixelsRented(bitmap);
        });
        try
        {
            var encoded = await Task.Run(() => EncodeRented(pixels, width, height, byteLength, ExportImageFormat.Webp, quality, cancellationToken), cancellationToken).ConfigureAwait(false);
            await AtomicFile.WriteAsync(path, (stream, token) => stream.WriteAsync(encoded, token).AsTask(), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    public static Task ZipAsync(string path, ImmutableArray<PageDocument> pages, IReadOnlyDictionary<Guid, Bitmap>? artwork = null,
        CancellationToken cancellationToken = default, IReadOnlyDictionary<Guid, int>? pageNumbers = null,
        ExportImageFormat format = ExportImageFormat.Png, int webpQuality = 92)
    {
        CheckExtension(path, ".zip");
        var extension = format == ExportImageFormat.Webp ? ".webp" : ".png";
        var invalid = Path.GetInvalidFileNameChars();
        var windowSize = Math.Clamp(Environment.ProcessorCount, 2, 4);

        return Task.Run(() => AtomicFile.WriteAsync(path, async (stream, token) =>
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            using var slots = new SemaphoreSlim(windowSize, windowSize);
            var channel = Channel.CreateBounded<(int Index, Task<byte[]> EncodeTask)>(
                new BoundedChannelOptions(windowSize) { SingleWriter = true, SingleReader = true });
            var consumer = Task.Run(async () =>
            {
                await foreach (var (i, encodeTask) in channel.Reader.ReadAllAsync(token).ConfigureAwait(false))
                {
                    var encoded = await encodeTask.ConfigureAwait(false);
                    var page = pages[i];
                    var name = Path.GetFileNameWithoutExtension(page.Name);
                    name = string.Concat(name.Where(c => !invalid.Contains(c) && c is not '/' and not '\\')).Trim(' ', '.');
                    if (name.Length > 80) name = name[..(char.IsHighSurrogate(name[79]) ? 79 : 80)];
                    var number = pageNumbers?.GetValueOrDefault(page.Id) ?? i + 1;
                    await using var entry = archive.CreateEntry($"{number:D4}-{(name.Length == 0 ? "page" : name)}{extension}", CompressionLevel.NoCompression).Open();
                    await entry.WriteAsync(encoded, token).ConfigureAwait(false);
                }
            }, token);

            Exception? producerError = null;
            try
            {
                for (var i = 0; i < pages.Length; i++)
                {
                    token.ThrowIfCancellationRequested();
                    await slots.WaitAsync(token).ConfigureAwait(false);
                    var page = pages[i];
                    byte[] pixels;
                    int width, height, byteLength;
                    try
                    {
                        using var source = artwork is null ? ImageImport.DecodeArtwork(page) : null;
                        (pixels, width, height, byteLength) = await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            using var rendered = RenderForExport(page, source ?? artwork![page.Id]);
                            return CopyPixelsRented(rendered);
                        });
                    }
                    catch
                    {
                        slots.Release();
                        throw;
                    }
                    var encodeTask = Task.Run(() =>
                    {
                        try { return EncodeRented(pixels, width, height, byteLength, format, webpQuality, token); }
                        finally
                        {
                            ArrayPool<byte>.Shared.Return(pixels);
                            slots.Release();
                        }
                    });
                    await channel.Writer.WriteAsync((i, encodeTask), token).ConfigureAwait(false);
                }
                channel.Writer.TryComplete();
            }
            catch (Exception ex)
            {
                producerError = ex;
                channel.Writer.TryComplete(ex);
            }

            try { await consumer.ConfigureAwait(false); }
            catch when (producerError is not null) { }

            // Drain any remaining queued tasks on cancellation/error so rented buffers are always returned.
            while (channel.Reader.TryRead(out var leftover))
                try { await leftover.EncodeTask.ConfigureAwait(false); } catch { }

            if (producerError is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(producerError).Throw();
        }, cancellationToken), cancellationToken);
    }

    private static (byte[] Buffer, int Width, int Height, int ByteLength) CopyPixelsRented(RenderTargetBitmap bitmap)
    {
        var width = bitmap.PixelSize.Width;
        var height = bitmap.PixelSize.Height;
        var stride = width * 4;
        var byteLength = stride * height;
        var buffer = ArrayPool<byte>.Shared.Rent(byteLength);
        var pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(new PixelRect(0, 0, width, height), pinned.AddrOfPinnedObject(), byteLength, stride);
            return (buffer, width, height, byteLength);
        }
        catch
        {
            ArrayPool<byte>.Shared.Return(buffer);
            throw;
        }
        finally { pinned.Free(); }
    }

    private static byte[] EncodeRented(byte[] buffer, int width, int height, int byteLength,
        ExportImageFormat format, int webpQuality, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pinned = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try
        {
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var image = SKImage.FromPixels(info, pinned.AddrOfPinnedObject(), width * 4)
                ?? throw new InvalidOperationException("ไม่สามารถสร้างภาพส่งออกได้");
            using var data = format == ExportImageFormat.Webp
                ? image.Encode(SKEncodedImageFormat.Webp, Math.Clamp(webpQuality, 1, 100))
                : image.Encode(SKEncodedImageFormat.Png, 100);
            if (data is null) throw new InvalidOperationException("ไม่สามารถเข้ารหัสภาพส่งออกได้");
            token.ThrowIfCancellationRequested();
            return data.ToArray();
        }
        finally { pinned.Free(); }
    }

    private static RenderTargetBitmap RenderForExport(PageDocument page, Bitmap artwork)
    {
        if (TextFitting.FirstOverflow([page]) is { } clipped)
            throw new InvalidOperationException($"ยังไม่ส่งออก · {page.Name} · กรอบคำแปลลำดับที่ {page.Texts.IndexOf(clipped.Text) + 1} ล้นกรอบ · ย่ออักษรให้พอดีหรือเพิ่มความกว้าง/สูงในตำแหน่งและขนาด");
        return Render(page, artwork);
    }

    private static void CheckExtension(string path, string extension)
    {
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"ไฟล์ส่งออกต้องใช้นามสกุล {extension}", nameof(path));
    }
}

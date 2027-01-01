using System.Buffers;
using System.Collections.Immutable;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Persistence;
using SkiaSharp;

namespace Moxzk.Desktop.Imaging;

public enum ExportImageFormat { Png, Webp, Jpeg }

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

    public static async Task PngAsync(string path, PageDocument page, Bitmap artwork, CancellationToken cancellationToken = default, bool allowOverflow = false)
    {
        CheckExtension(path, ".png");
        cancellationToken.ThrowIfCancellationRequested();
        using var bitmap = await Dispatcher.UIThread.InvokeAsync(() => RenderForExport(page, artwork, allowOverflow));
        await Task.Run(() => AtomicFile.WriteAsync(path, (stream, token) =>
        {
            token.ThrowIfCancellationRequested();
            bitmap.Save(stream, PngBitmapEncoderOptions.Default);
            return Task.CompletedTask;
        }, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    public static Task WebpAsync(string path, PageDocument page, Bitmap artwork, int quality = 92,
        CancellationToken cancellationToken = default, bool allowOverflow = false) =>
        EncodedAsync(path, page, artwork, ExportImageFormat.Webp, quality, cancellationToken, allowOverflow);

    public static Task JpegAsync(string path, PageDocument page, Bitmap artwork, int quality = 92,
        CancellationToken cancellationToken = default, bool allowOverflow = false) =>
        EncodedAsync(path, page, artwork, ExportImageFormat.Jpeg, quality, cancellationToken, allowOverflow);

    private static string Extension(ExportImageFormat format) => format switch
    {
        ExportImageFormat.Png => ".png",
        ExportImageFormat.Webp => ".webp",
        ExportImageFormat.Jpeg => ".jpg",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    private static async Task EncodedAsync(string path, PageDocument page, Bitmap artwork, ExportImageFormat format,
        int quality, CancellationToken cancellationToken, bool allowOverflow)
    {
        CheckExtension(path, Extension(format));
        cancellationToken.ThrowIfCancellationRequested();
        var (pixels, width, height, byteLength) = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            using var bitmap = RenderForExport(page, artwork, allowOverflow);
            return CopyPixelsRented(bitmap);
        });
        try
        {
            var encoded = await Task.Run(() => EncodeRented(pixels, width, height, byteLength, format, quality, cancellationToken), cancellationToken).ConfigureAwait(false);
            await AtomicFile.WriteAsync(path, (stream, token) => stream.WriteAsync(encoded, token).AsTask(), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(pixels);
        }
    }

    public static Task<bool> FolderAsync(string folder, ImmutableArray<PageDocument> pages, ExportImageFormat format = ExportImageFormat.Png,
        int quality = 92, CancellationToken cancellationToken = default, bool allowOverflow = false,
        Func<IReadOnlyList<string>, Task<bool>>? confirmOverwrite = null) => Task.Run(async () =>
    {
        var extension = Extension(format);
        var paths = Enumerable.Range(1, pages.Length).Select(i => Path.Combine(folder, $"{i:D4}{extension}")).ToArray();
        var originals = paths.Select(InspectTarget).ToArray();
        var conflicts = paths.Where((_, i) => originals[i] != null).Select(path => Path.GetFileName(path)).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        if (conflicts.Length > 0)
        {
            if (confirmOverwrite is null) throw new ExportConflictException();
            if (!await Dispatcher.UIThread.InvokeAsync(() => confirmOverwrite(conflicts))) return false;
        }

        // Render the whole set before replacing any approved file.
        var staged = new List<string>();
        try
        {
            for (var i = 0; i < pages.Length; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = pages[i];
                var temp = Path.Combine(folder, $".moxzk-{Guid.NewGuid():N}{extension}");
                using var source = ImageImport.DecodeArtwork(page);
                if (format == ExportImageFormat.Png)
                    await PngAsync(temp, page, source, cancellationToken, allowOverflow).ConfigureAwait(false);
                else
                    await EncodedAsync(temp, page, source, format, quality, cancellationToken, allowOverflow).ConfigureAwait(false);
                staged.Add(temp);
            }
            cancellationToken.ThrowIfCancellationRequested();
            for (var i = 0; i < paths.Length; i++)
                if (InspectTarget(paths[i]) != originals[i]) throw new ExportConflictException();
            cancellationToken.ThrowIfCancellationRequested();
            PublishFolder(staged, paths, originals);
            return true;
        }
        finally
        {
            foreach (var path in staged) DeleteTemporary(path);
        }
    }, cancellationToken);

    private readonly record struct FileStamp(long Length, DateTime Modified);

    private static FileStamp? InspectTarget(string path)
    {
        var file = new FileInfo(path);
        if (file.Exists) return new(file.Length, file.LastWriteTimeUtc);
        if (Directory.Exists(path)) throw new ExportDirectoryConflictException();
        return null;
    }

    private static void PublishFolder(List<string> staged, string[] paths, FileStamp?[] originals)
    {
        // Keep originals until all pages have been published, in case a later file is locked.
        var published = 0;
        try
        {
            for (; published < paths.Length; published++)
            {
                if (originals[published] is null)
                    File.Move(staged[published], paths[published]);
                else
                    File.Replace(staged[published], paths[published], staged[published] + ".bak");
            }
        }
        catch
        {
            for (var i = published - 1; i >= 0; i--)
            {
                // If recovery itself fails, leave the backup on disk.
                try
                {
                    if (originals[i] is null) File.Delete(paths[i]);
                    else File.Move(staged[i] + ".bak", paths[i], overwrite: true);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            throw;
        }
        for (var i = 0; i < paths.Length; i++)
            if (originals[i] != null) DeleteTemporary(staged[i] + ".bak");
    }

    private static void DeleteTemporary(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal sealed class ExportConflictException : IOException;
    internal sealed class ExportDirectoryConflictException : IOException;

    public static Task ZipAsync(string path, ImmutableArray<PageDocument> pages, IReadOnlyDictionary<Guid, Bitmap>? artwork = null,
        CancellationToken cancellationToken = default, IReadOnlyDictionary<Guid, int>? pageNumbers = null,
        ExportImageFormat format = ExportImageFormat.Png, int webpQuality = 92, bool allowOverflow = false)
    {
        CheckExtension(path, ".zip");
        var extension = Extension(format);
        var invalid = Path.GetInvalidFileNameChars();
        var windowSize = Math.Clamp(Environment.ProcessorCount, 2, 4);

        return Task.Run(() => AtomicFile.WriteAsync(path, async (stream, token) =>
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            // Keep encoders parallel, but give the archive a single ordered writer.
            var pending = new Queue<Task<byte[]>>(windowSize);
            try
            {
                for (int i = 0, next = 0; i < pages.Length; i++)
                {
                    while (next < pages.Length && pending.Count < windowSize)
                    {
                        token.ThrowIfCancellationRequested();
                        var snapshot = pages[next++];
                        using var source = artwork is null ? ImageImport.DecodeArtwork(snapshot) : null;
                        var (pixels, width, height, byteLength) = await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            using var rendered = RenderForExport(snapshot, source ?? artwork![snapshot.Id], allowOverflow);
                            return CopyPixelsRented(rendered);
                        });
                        // Even on cancellation the delegate must run to return the rented buffer.
                        pending.Enqueue(Task.Run(() =>
                        {
                            try { return EncodeRented(pixels, width, height, byteLength, format, webpQuality, token); }
                            finally { ArrayPool<byte>.Shared.Return(pixels); }
                        }));
                    }
                    var encoded = await pending.Dequeue().ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    var page = pages[i];
                    var name = Path.GetFileNameWithoutExtension(page.Name);
                    name = string.Concat(name.Where(c => !invalid.Contains(c) && c is not '/' and not '\\')).Trim(' ', '.');
                    if (name.Length > 80) name = name[..(char.IsHighSurrogate(name[79]) ? 79 : 80)];
                    var number = pageNumbers?.GetValueOrDefault(page.Id) ?? i + 1;
                    await using var entry = archive.CreateEntry($"{number:D4}-{(name.Length == 0 ? "page" : name)}{extension}", CompressionLevel.NoCompression).Open();
                    await entry.WriteAsync(encoded, token).ConfigureAwait(false);
                }
            }
            catch
            {
                // Observe all outstanding encoders without masking the original failure.
                try { await Task.WhenAll(pending).ConfigureAwait(false); } catch { }
                throw;
            }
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
            using var data = format switch
            {
                ExportImageFormat.Webp => image.Encode(SKEncodedImageFormat.Webp, Math.Clamp(webpQuality, 1, 100)),
                ExportImageFormat.Jpeg => image.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(webpQuality, 1, 100)),
                _ => image.Encode(SKEncodedImageFormat.Png, 100)
            };
            if (data is null) throw new InvalidOperationException("ไม่สามารถเข้ารหัสภาพส่งออกได้");
            token.ThrowIfCancellationRequested();
            return data.ToArray();
        }
        finally { pinned.Free(); }
    }

    private static RenderTargetBitmap RenderForExport(PageDocument page, Bitmap artwork, bool allowOverflow)
    {
        if (!allowOverflow && TextFitting.FirstOverflow([page]) is { } clipped)
            throw new InvalidOperationException($"ยังไม่ส่งออก · {page.Name} · กรอบคำแปลลำดับที่ {page.Texts.IndexOf(clipped.Text) + 1} ล้นกรอบ · ย่ออักษรให้พอดีหรือเพิ่มความกว้าง/สูงในตำแหน่งและขนาด");
        return Render(page, artwork);
    }

    private static void CheckExtension(string path, string extension)
    {
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"ไฟล์ส่งออกต้องใช้นามสกุล {extension}", nameof(path));
    }
}

using System.Collections.Immutable;
using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Persistence;

namespace Moxzk.Desktop.Imaging;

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

    public static Task ZipAsync(string path, ImmutableArray<PageDocument> pages, IReadOnlyDictionary<Guid, Bitmap>? artwork = null,
        CancellationToken cancellationToken = default, IReadOnlyDictionary<Guid, int>? pageNumbers = null)
    {
        CheckExtension(path, ".zip");
        return Task.Run(() => AtomicFile.WriteAsync(path, async (stream, token) =>
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            for (var i = 0; i < pages.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var page = pages[i];
                // Own a single source from the export snapshot, independent of Canvas eviction.
                using var source = artwork is null ? ImageImport.DecodeArtwork(page) : null;
                using var bitmap = await Dispatcher.UIThread.InvokeAsync(() => RenderForExport(page, source ?? artwork![page.Id]));
                var name = Path.GetFileNameWithoutExtension(page.Name);
                var invalid = Path.GetInvalidFileNameChars();
                name = string.Concat(name.Where(c => !invalid.Contains(c) && c is not '/' and not '\\')).Trim(' ', '.');
                if (name.Length > 80) name = name[..(char.IsHighSurrogate(name[79]) ? 79 : 80)];
                var number = pageNumbers?.GetValueOrDefault(page.Id) ?? i + 1;
                using var entry = archive.CreateEntry($"{number:D4}-{(name.Length == 0 ? "page" : name)}.png", CompressionLevel.NoCompression).Open();
                token.ThrowIfCancellationRequested();
                bitmap.Save(entry, PngBitmapEncoderOptions.Default);
            }
        }, cancellationToken), cancellationToken);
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

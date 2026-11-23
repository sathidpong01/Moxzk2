using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using Moxzk.Desktop.Editing;
using RapidOcrNet;
using SkiaSharp;
using Moxzk.Desktop.Processing.Gpu;

namespace Moxzk.Desktop.Cleaning;

public static class CleanMaskSuggestion
{
    private static readonly SerializedModel<TextDetector> Model = new();
    internal static void ReleaseResources() => Model.Dispose();
    internal static bool ReleaseCachedModel() => Model.TryReleaseCache();

    public static async Task<byte[]> CreateAsync(CleanArea area, SourceRegion region, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!GpuWorker.IsWorker && GpuAcceleration.Enabled && double.IsFinite(region.X + region.Y + region.Width + region.Height) &&
            await GpuAcceleration.TryAsync(new("mask", area, region), token).ConfigureAwait(false) is { Mask: { } result }) return result;
        return await CreateLocalAsync(area, region, token).ConfigureAwait(false);
    }
    private static Task<byte[]> CreateLocalAsync(CleanArea area, SourceRegion region, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (area.Width is < 1 or > 1024 || area.Height is < 1 or > 1024 || area.X < 0 || area.Y < 0 || area.Image.Length is < 1 or > 8 * 1024 * 1024 ||
            !double.IsFinite(region.X) || !double.IsFinite(region.Y) || !double.IsFinite(region.Width) || !double.IsFinite(region.Height) ||
            region.Width < 1 || region.Height < 1 || region.X < area.X || region.Y < area.Y ||
            region.X + region.Width > area.X + (long)area.Width || region.Y + region.Height > area.Y + (long)area.Height)
            throw new CleanException("พื้นที่เตรียม mask ไม่ถูกต้อง · เปิด Clean ใหม่ได้ งานเดิมยังอยู่");
        try
        {
            using var input = new SKMemoryStream(area.Image);
            using var codec = SKCodec.Create(input);
            if (codec is null || codec.Info.Width != area.Width || codec.Info.Height != area.Height)
                throw new CleanException("อ่านภาพหรือขนาดพื้นที่เตรียม mask ไม่ได้");
            using var image = SKBitmap.Decode(codec) ?? throw new CleanException("อ่านพื้นที่เตรียม mask ไม่ได้");
            var modelPath = Path.Combine(AppContext.BaseDirectory, "models", "v5", RapidOcr.DefaultDetModelPath);
            // Check the installed bytes on every request, including missing/replaced models.
            string identity;
            using (var file = File.OpenRead(modelPath)) identity = Convert.ToHexString(SHA256.HashData(file));
            var options = RapidOcrOptions.Default;
            var boxes = Model.Run(identity, () =>
            {
                var detector = new TextDetector();
                try { using var settings = RapidOcr.GetDefaultSessionOptions(4); GpuWorker.Configure(settings, "mask"); detector.InitModel(modelPath, settings); return detector; }
                catch { detector.Dispose(); throw; }
            }, detector => detector.GetTextBoxes(image, ScaleParam.GetScaleParam(image, 1024), options.BoxScoreThresh, options.BoxThresh, options.UnClipRatio, token), token)
                ?? throw new CleanException("เตรียม mask ไม่สำเร็จ · ลองอีกครั้งหรือระบายเองได้ งานเดิมยังอยู่");
            token.ThrowIfCancellationRequested();
            using var polygons = new SKBitmap(area.Width, area.Height);
            using (var canvas = new SKCanvas(polygons))
            using (var paint = new SKPaint { Color = SKColors.White, IsAntialias = false })
            {
                canvas.Clear(SKColors.Black);
                foreach (var box in boxes)
                {
                    token.ThrowIfCancellationRequested();
                    if (box.BoxPoints is not { Length: 4 } points) continue;
                    using var path = new SKPath(); path.MoveTo(points[0].X, points[0].Y);
                    foreach (var point in points.Skip(1)) path.LineTo(point.X, point.Y);
                    path.Close(); canvas.DrawPath(path, paint);
                }
            }
            using var expanded = new SKBitmap(area.Width, area.Height);
            using var dilation = SKImageFilter.CreateDilate(2, 2);
            using (var canvas = new SKCanvas(expanded))
            using (var paint = new SKPaint { ImageFilter = dilation })
            { canvas.Clear(SKColors.Black); canvas.DrawBitmap(polygons, 0, 0, paint); }
            var mask = new byte[area.Width * area.Height];
            for (var y = 0; y < area.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                if (area.Y + y + .5 < region.Y || area.Y + y + .5 >= region.Y + region.Height) continue;
                for (var x = 0; x < area.Width; x++)
                    if (area.X + x + .5 >= region.X && area.X + x + .5 < region.X + region.Width && expanded.GetPixel(x, y).Red > 0)
                        mask[y * area.Width + x] = 255;
            }
            return mask;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OnnxRuntimeException or DllNotFoundException or TypeInitializationException)
        {
            token.ThrowIfCancellationRequested();
            throw new CleanException("เตรียม mask ไม่สำเร็จ · ตรวจไฟล์ models/v5 ในชุดแอป หรือระบายเองได้ งานเดิมยังอยู่", ex);
        }
    }, token);
}

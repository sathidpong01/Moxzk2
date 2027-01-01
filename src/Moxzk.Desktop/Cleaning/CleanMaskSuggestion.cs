using Microsoft.ML.OnnxRuntime;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using RapidOcrNet;
using SkiaSharp;
using Moxzk.Desktop.Processing.Gpu;

namespace Moxzk.Desktop.Cleaning;

public static class CleanMaskSuggestion
{
    private static readonly SerializedModel<TextDetector> Model = new();
    internal static void ReleaseResources() => Model.Dispose();
    internal static bool ReleaseCachedModel() => Model.TryReleaseCache();

    // Script classification and masks use the same detector, scale and thresholds on CPU.
    internal static IReadOnlyList<TextBox>? DetectBoxes(SKBitmap image, int maximumSide, float minimumScore, CancellationToken token)
    {
        var modelPath = Path.Combine(AppContext.BaseDirectory, "models", "v5", RapidOcr.DefaultDetModelPath);
        var identity = VerifiedFile.TryGetHash(modelPath) ?? throw new FileNotFoundException("Missing detector model.", modelPath);
        var options = RapidOcrOptions.Default;
        return Model.Run(identity, () =>
        {
            var detector = new TextDetector();
            try
            {
                // Larger CPU pools compete with the recognizers on small crops.
                using var settings = RapidOcr.GetDefaultSessionOptions(GpuWorker.IsWorker ? SkiaBuffers.CpuThreads : Math.Min(4, Environment.ProcessorCount));
                GpuWorker.Configure(settings, "mask");
                detector.InitModel(modelPath, settings);
                return detector;
            }
            catch { detector.Dispose(); throw; }
        }, detector => detector.GetTextBoxes(image, ScaleParam.GetScaleParam(image, maximumSide), minimumScore, options.BoxThresh, options.UnClipRatio, token), token);
    }

    internal static SKPoint[][] DetectPolygons(SKBitmap image, int maximumSide, float minimumScore, CancellationToken token)
    {
        return DetectBoxes(image, maximumSide, minimumScore, token)
            ?.Where(box => box.BoxPoints is { Length: 4 }).Select(box => box.BoxPoints.Select(p => new SKPoint(p.X, p.Y)).ToArray()).ToArray()
            ?? throw new CleanException("เตรียมมาสก์ไม่สำเร็จ · ลองอีกครั้งหรือระบายเองได้ งานเดิมยังอยู่");
    }

    // Apply page-dependent protection on the host, including masks supplied by the GPU worker.
    internal static Task<(byte[] Mask, bool Review)> ForPageAsync(PageDocument page, CleanArea area,
        SourceRegion region, CancellationToken token, bool useGpu = true, SKBitmap? source = null) =>
        ForPageAsync(page, area, region, pageSeg: null, fullPageBitmap: null, token, useGpu, source);

    internal static async Task<(byte[] Mask, bool Review)> ForPageAsync(PageDocument page, CleanArea area,
        SourceRegion region, PageSegmentationMap? pageSeg, SKBitmap? fullPageBitmap,
        CancellationToken token, bool useGpu = true, SKBitmap? source = null)
    {
        if (pageSeg is null && TextSegmenter.IsInstalled && !region.IsBalloonTarget())
            pageSeg = await TextSegmenter.SegmentPageAsync(page, fullPageBitmap, token, allowGpu: useGpu).ConfigureAwait(false);
        if (pageSeg is not null)
        {
            return await Task.Run(() =>
            {
                using var decoded = source is null ? DecodeArea(area) : null;
                var image = source ?? decoded ?? throw new CleanException("อ่านภาพตรวจขอบข้อความไม่ได้");
                return (AdaptiveCleanMask.BuildMask(image, area, region, page, pageSeg, fullPageBitmap, token), false);
            }, token).ConfigureAwait(false);
        }
        var mask = useGpu ? await CreateAsync(area, region, token).ConfigureAwait(false)
            : await CreateLocalAsync(area, region, token, source).ConfigureAwait(false);
        if (!region.Kind.IsOutsideBalloon() || region.Balloon is not null) return (mask, false);
        return await Task.Run(() =>
        {
            using var decoded = source is null ? DecodeArea(area) : null;
            var image = source ?? decoded ?? throw new CleanException("อ่านภาพตรวจขอบข้อความไม่ได้");
            return (mask, FreeTextOutline.Extend(image, area, region, page, mask, token));
        }, token).ConfigureAwait(false);
    }

    public static async Task<byte[]> CreateAsync(CleanArea area, SourceRegion region, CancellationToken token = default, bool useGpu = true)
    {
        token.ThrowIfCancellationRequested();
        if (useGpu && !GpuWorker.IsWorker && GpuAcceleration.Enabled && double.IsFinite(region.X + region.Y + region.Width + region.Height) &&
            await GpuAcceleration.TryAsync(new("mask", area, region), token).ConfigureAwait(false) is { Mask: { } result }) return result;
        return await CreateLocalAsync(area, region, token).ConfigureAwait(false);
    }
    internal static Task<byte[]> CreateLocalAsync(CleanArea area, SourceRegion region, CancellationToken token, SKBitmap? predecodedSource = null) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (area.Width is < 1 or > 1024 || area.Height is < 1 or > 1024 || area.X < 0 || area.Y < 0 || area.Image.Length is < 1 or > 8 * 1024 * 1024 ||
            !double.IsFinite(region.X) || !double.IsFinite(region.Y) || !double.IsFinite(region.Width) || !double.IsFinite(region.Height) ||
            region.Width < 1 || region.Height < 1 || region.X < area.X || region.Y < area.Y ||
            region.X + region.Width > area.X + (long)area.Width || region.Y + region.Height > area.Y + (long)area.Height)
            throw new CleanException("พื้นที่เตรียมมาสก์ไม่ถูกต้อง · เปิดเครื่องมือลบข้อความใหม่ได้ งานเดิมยังอยู่");
        try
        {
            using var decoded = predecodedSource is null ? DecodeArea(area) : null;
            var image = predecodedSource ?? decoded;
            if (image is null || image.Width != area.Width || image.Height != area.Height)
                throw new CleanException("อ่านภาพหรือขนาดพื้นที่เตรียมมาสก์ไม่ได้");
            var detectedShape = region.TextShape;
            var useEffectShape = region.Kind == TextRegionKind.SoundEffect && detectedShape is not null && detectedShape.IsInside(region);
            var boxes = useEffectShape ? [] : DetectPolygons(image, 1024, RapidOcrOptions.Default.BoxScoreThresh, token);
            token.ThrowIfCancellationRequested();
            using var polygons = new SKBitmap(area.Width, area.Height);
            using (var canvas = new SKCanvas(polygons))
            using (var paint = new SKPaint { Color = SKColors.White, IsAntialias = false })
            {
                canvas.Clear(SKColors.Black);
                foreach (var points in boxes)
                {
                    token.ThrowIfCancellationRequested();
                    using var path = new SKPath(); path.MoveTo(points[0].X, points[0].Y);
                    foreach (var point in points.Skip(1)) path.LineTo(point.X, point.Y);
                    path.Close(); canvas.DrawPath(path, paint);
                }
                // Keep the entire outlined effect from the full-page pass.
                // The small crop can otherwise detect only its plain inner strokes.
                if (detectedShape is { } shape && shape.IsInside(region) &&
                    (useEffectShape || !boxes.Any(points => points.Any(p => p.X + area.X >= region.X && p.X + area.X < region.X + region.Width &&
                        p.Y + area.Y >= region.Y && p.Y + area.Y < region.Y + region.Height))))
                {
                    var points = shape.Points();
                    using var path = new SKPath();
                    path.MoveTo((float)(points[0].X - area.X), (float)(points[0].Y - area.Y));
                    foreach (var point in points.Skip(1)) path.LineTo((float)(point.X - area.X), (float)(point.Y - area.Y));
                    path.Close(); canvas.DrawPath(path, paint);
                }
            }
            using var expanded = new SKBitmap(area.Width, area.Height);
            var growth = region.Kind == TextRegionKind.SoundEffect
                ? Math.Clamp((int)Math.Round(Math.Min(region.Width, region.Height) * .065), 2, 8) : 2;
            // Leave room for an outlined glyph's fringe beyond the detected polygon.
            var margin = useEffectShape ? growth : 0;
            using var dilation = SKImageFilter.CreateDilate(growth, growth);
            using (var canvas = new SKCanvas(expanded))
            using (var paint = new SKPaint { ImageFilter = dilation })
            { canvas.Clear(SKColors.Black); canvas.DrawBitmap(polygons, 0, 0, paint); }
            var mask = new byte[area.Width * area.Height];
            if (expanded.ColorType == SKColorType.Bgra8888)
            {
                var expSpan = expanded.GetPixelSpan();
                var rowBytes = expanded.RowBytes;
                for (var y = 0; y < area.Height; y++)
                {
                    token.ThrowIfCancellationRequested();
                    if (area.Y + y + .5 < region.Y - margin || area.Y + y + .5 >= region.Y + region.Height + margin) continue;
                    var row = expSpan.Slice(y * rowBytes, area.Width * 4);
                    var maskRow = mask.AsSpan(y * area.Width, area.Width);
                    for (var x = 0; x < area.Width; x++)
                        if (area.X + x + .5 >= region.X - margin && area.X + x + .5 < region.X + region.Width + margin && row[x * 4 + 2] > 0)
                            maskRow[x] = 255;
                }
            }
            else
            {
                for (var y = 0; y < area.Height; y++)
                {
                    token.ThrowIfCancellationRequested();
                    if (area.Y + y + .5 < region.Y - margin || area.Y + y + .5 >= region.Y + region.Height + margin) continue;
                    for (var x = 0; x < area.Width; x++)
                        if (area.X + x + .5 >= region.X - margin && area.X + x + .5 < region.X + region.Width + margin && expanded.GetPixel(x, y).Red > 0)
                            mask[y * area.Width + x] = 255;
                }
            }
            DetachedTextTail.Extend(image, area, region, mask, token);
            DetachedTextTail.ExtendBalloonInterior(image, area, region, mask, token);
            return mask;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OnnxRuntimeException or DllNotFoundException or TypeInitializationException)
        {
            token.ThrowIfCancellationRequested();
            throw new CleanException("เตรียมมาสก์ไม่สำเร็จ · ตรวจไฟล์ models/v5 ในชุดแอป หรือระบายเองได้ งานเดิมยังอยู่", ex);
        }
    }, token);

    private static SKBitmap? DecodeArea(CleanArea area)
    {
        using var input = new SKMemoryStream(area.Image);
        using var codec = SKCodec.Create(input);
        return codec is not null && codec.Info.Width == area.Width && codec.Info.Height == area.Height
            ? SKBitmap.Decode(codec) : null;
    }
}

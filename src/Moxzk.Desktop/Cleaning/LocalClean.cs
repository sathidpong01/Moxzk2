using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using SkiaSharp;
using Moxzk.Desktop.Processing.Gpu;

namespace Moxzk.Desktop.Cleaning;

public sealed class CleanException(string message, Exception? inner = null) : Exception(message, inner);
public sealed record CleanArea(int X, int Y, int Width, int Height, byte[] Image);
internal enum CleanBackend { FlatFill, Gpu, Cpu }
public sealed record CleanResult(CleanPatch Patch, byte[] Preview)
{
    internal CleanBackend Backend { get; init; }
    internal bool Residue { get; init; }
    internal bool ReviewOutline { get; init; }
    internal bool FellBackToCpu { get; init; }
}

public static class LocalClean
{
    internal static readonly System.Diagnostics.ActivitySource Trace = new("Moxzk.Clean");
    private static readonly SerializedModel<InferenceSession> Model = new();
    internal static void ReleaseResources() { Model.Dispose(); SkiaBuffers.ReleaseResources(); }
    internal static bool ReleaseCachedModel() => Model.TryReleaseCache();

    public const long ModelSize = 206291843;
    public const string ModelHash = "DE31FFA5BA26916B8EA35319F6C12151FF9654D4261BCCF0583A69BB095315F9";
    public const string ModelUrl = "https://huggingface.co/ogkalu/lama-manga-onnx-dynamic/resolve/ee4ed4a8447b6730fc41d34f90876b6c48af925a/lama-manga-dynamic.onnx";
    public static string ModelPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moxzk", "Avalonia", "models", "lama-manga-dynamic.onnx");
    private static readonly HttpClient Download = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20), PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromMinutes(15) };

    public static async Task EnsureModelAsync(IProgress<double>? progress, CancellationToken token)
    {
        if (File.Exists(ModelPath)) return;
        using var response = await Download.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await InstallModelAsync(input, progress, token).ConfigureAwait(false);
    }

    public static Task InstallModelAsync(Stream input, IProgress<double>? progress, CancellationToken token) =>
        VerifiedFile.InstallAsync(
            ModelPath,
            ModelSize,
            ModelHash,
            input,
            progress,
            "ไฟล์โมเดลมีขนาดไม่ถูกต้อง",
            "ตรวจสอบโมเดลไม่ผ่าน · ดาวน์โหลดใหม่ได้ โดยงานเดิมยังอยู่",
            msg => new CleanException(msg),
            token);

    internal const int MaxTileSize = 1024;
    internal const int TileOverlap = 96;
    internal const int OutsideContextPadding = 160;
    internal readonly record struct CleanTileBounds(int X, int Y, int Width, int Height, int InferX, int InferY, int InferWidth, int InferHeight);

    internal static (int X, int Y, int Right, int Bottom) ComputeInferenceBounds(PageDocument page, SourceRegion region, CleanTileBounds outputTile)
    {
        if (region.IsBalloonTarget())
            return (outputTile.InferX, outputTile.InferY, outputTile.InferX + outputTile.InferWidth, outputTile.InferY + outputTile.InferHeight);
        if (outputTile.Width > MaxTileSize || outputTile.Height > MaxTileSize)
            return (outputTile.InferX, outputTile.InferY, outputTile.InferX + outputTile.InferWidth, outputTile.InferY + outputTile.InferHeight);

        var ix0 = Math.Max(0, (int)Math.Floor(region.X) - OutsideContextPadding);
        var iy0 = Math.Max(0, (int)Math.Floor(region.Y) - OutsideContextPadding);
        var ix1 = Math.Min(page.PixelWidth, (int)Math.Ceiling(region.X + region.Width) + OutsideContextPadding);
        var iy1 = Math.Min(page.PixelHeight, (int)Math.Ceiling(region.Y + region.Height) + OutsideContextPadding);
        if (ix1 - ix0 > MaxTileSize)
        {
            var mid = (ix0 + ix1) / 2;
            ix0 = Math.Clamp(mid - MaxTileSize / 2, 0, Math.Max(0, page.PixelWidth - MaxTileSize));
            ix1 = Math.Min(page.PixelWidth, ix0 + MaxTileSize);
        }
        if (iy1 - iy0 > MaxTileSize)
        {
            var mid = (iy0 + iy1) / 2;
            iy0 = Math.Clamp(mid - MaxTileSize / 2, 0, Math.Max(0, page.PixelHeight - MaxTileSize));
            iy1 = Math.Min(page.PixelHeight, iy0 + MaxTileSize);
        }
        return (ix0, iy0, ix1, iy1);
    }

    private static (int X, int Y, int Right, int Bottom) CropBounds(PageDocument page, SourceRegion region)
    {
        var x = Math.Max(0, (int)Math.Floor(region.X) - TileOverlap);
        var y = Math.Max(0, (int)Math.Floor(region.Y) - TileOverlap);
        var right = Math.Min(page.PixelWidth, (int)Math.Ceiling(region.X + region.Width) + TileOverlap);
        var bottom = Math.Min(page.PixelHeight, (int)Math.Ceiling(region.Y + region.Height) + TileOverlap);
        return (x, y, right, bottom);
    }

    internal static CleanTileBounds[] GetTileBounds(PageDocument page, SourceRegion region)
    {
        var (x, y, right, bottom) = CropBounds(page, region);
        return ComputeTileBounds(x, y, right, bottom, page.PixelWidth, page.PixelHeight);
    }

    internal static CleanTileBounds[] ComputeTileBounds(int cropX, int cropY, int cropRight, int cropBottom, int pageWidth, int pageHeight)
    {
        var width = cropRight - cropX;
        var height = cropBottom - cropY;
        if (width <= 0 || height <= 0) return [];
        if (width <= MaxTileSize && height <= MaxTileSize)
            return [new(cropX, cropY, width, height, cropX, cropY, width, height)];

        var xRanges = SplitAxis(cropX, cropRight, pageWidth);
        var yRanges = SplitAxis(cropY, cropBottom, pageHeight);
        var tiles = new CleanTileBounds[xRanges.Length * yRanges.Length];
        var index = 0;
        foreach (var yr in yRanges)
        foreach (var xr in xRanges)
            tiles[index++] = new(xr.OutStart, yr.OutStart, xr.OutEnd - xr.OutStart, yr.OutEnd - yr.OutStart,
                xr.InfStart, yr.InfStart, xr.InfEnd - xr.InfStart, yr.InfEnd - yr.InfStart);
        return tiles;
    }

    private static (int OutStart, int OutEnd, int InfStart, int InfEnd)[] SplitAxis(int start, int end, int limit)
    {
        var length = end - start;
        if (length <= MaxTileSize) return [(start, end, start, end)];
        const int maxStep = MaxTileSize - 2 * TileOverlap; // 832px => infer span <= 1024px with 96px overlap each side.
        var count = (length + maxStep - 1) / maxStep;
        var ranges = new (int, int, int, int)[count];
        for (var i = 0; i < count; i++)
        {
            var o0 = start + (int)((long)length * i / count);
            var o1 = i == count - 1 ? end : start + (int)((long)length * (i + 1) / count);
            var i0 = Math.Max(0, o0 - TileOverlap);
            var i1 = Math.Min(limit, o1 + TileOverlap);
            // If touching one page edge leaves room on the other side, still never exceed MaxTileSize.
            if (i1 - i0 > MaxTileSize)
                i1 = i0 + MaxTileSize;
            ranges[i] = (o0, o1, i0, i1);
        }
        return ranges;
    }

    internal static bool HasReplacement(PageDocument page, SourceRegion region) =>
        !string.IsNullOrWhiteSpace(region.Source) && region.TextId is { } id &&
        page.Texts.Any(t => t.Id == id && !string.IsNullOrWhiteSpace(t.Text));

    internal static bool HasBrushPaint(PageDocument page, SourceRegion region, CancellationToken token)
    {
        foreach (var tile in page.Paint)
        {
            token.ThrowIfCancellationRequested();
            int left = Math.Max(0, (int)Math.Floor(region.X) - tile.X);
            int top = Math.Max(0, (int)Math.Floor(region.Y) - tile.Y);
            int right = Math.Min(PaintTile.Extent(tile.X, page.PixelWidth), (int)Math.Ceiling(region.X + region.Width) - tile.X);
            int bottom = Math.Min(PaintTile.Extent(tile.Y, page.PixelHeight), (int)Math.Ceiling(region.Y + region.Height) - tile.Y);
            if (left >= right || top >= bottom) continue;
            using var stream = Imaging.SkiaBuffers.OpenReadStream(tile.Image);
            using var bitmap = SKBitmap.Decode(stream);
            if (bitmap == null || bitmap.Width < right || bitmap.Height < bottom) return true;
            for (int y = top; y < bottom; y++)
                for (int x = left; x < right; x++)
                    if (bitmap.GetPixel(x, y).Alpha != 0) return true;
        }
        return false;
    }

    internal static bool NeedsClean(PageDocument page, SourceRegion region) =>
        region.Kind != TextRegionKind.BackgroundText && HasReplacement(page, region) &&
        FrameWork.Evaluate(page, region, page.Texts.First(t => t.Id == region.TextId),
            Processing.WorkflowRecipe.FullAutomatic with { Fit = Processing.StepPolicy.Skip }).Clean == WorkState.Pending;

    // Existing projects store patch bounds, not the source ID. Prefer keeping a possible manual repair.
    // Supports either a single exact CropBounds patch OR a complete disjoint tile set for >1024px regions.
    internal static bool HasMatchingPatch(PageDocument page, SourceRegion region)
    {
        var (x, y, right, bottom) = CropBounds(page, region);
        var width = right - x;
        var height = bottom - y;
        if (page.Patches.Any(p => p.X == x && p.Y == y && p.Width == width && p.Height == height))
            return true;
        if (width <= MaxTileSize && height <= MaxTileSize)
            return false;
        var tiles = ComputeTileBounds(x, y, right, bottom, page.PixelWidth, page.PixelHeight);
        return tiles.Length > 0 && tiles.All(t =>
            page.Patches.Any(p => p.X == t.X && p.Y == t.Y && p.Width == t.Width && p.Height == t.Height));
    }

    private static void ValidatePageAndRegion(PageDocument page, SourceRegion region)
    {
        if (page.Artwork.Length is < 1 or > 64 * 1024 * 1024 || page.PixelWidth < 1 || page.PixelHeight < 1 || (long)page.PixelWidth * page.PixelHeight > 32_000_000 ||
            !double.IsFinite(region.X) || !double.IsFinite(region.Y) || !double.IsFinite(region.Width) || !double.IsFinite(region.Height) ||
            region.X < 0 || region.Y < 0 || region.Width < 1 || region.Height < 1 || region.X + region.Width > page.PixelWidth || region.Y + region.Height > page.PixelHeight)
            throw new CleanException("ภาพหรือกรอบต้นฉบับไม่ถูกต้อง");
    }

    public static Task<CleanArea> PrepareAsync(PageDocument page, SourceRegion region, CancellationToken token = default) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        ValidatePageAndRegion(page, region);
        var (x, y, right, bottom) = CropBounds(page, region);
        if (right <= x || bottom <= y || right - x > MaxTileSize || bottom - y > MaxTileSize)
            throw new CleanException("พื้นที่ใหญ่เกินไป · แบ่งกรอบต้นฉบับให้เล็กลงก่อนลบข้อความ (รวมบริบทรอบกรอบไม่เกิน 1024 px)");
        using var crop = SkiaBuffers.CropPageWithPatches(page, x, y, right, bottom, token);
        using var png = crop.Encode(SKEncodedImageFormat.Png, 100);
        return new CleanArea(x, y, crop.Width, crop.Height, png.ToArray());
    }, token);

    public static Task<CleanResult> GenerateAsync(CleanArea area, byte[] mask, CancellationToken token = default) =>
        GenerateAsync(area, mask, token, includePreview: true, predecodedSource: null, softFeather: false);

    internal static async Task<CleanResult> GenerateAsync(CleanArea area, byte[] mask, CancellationToken token,
        bool includePreview, SKBitmap? predecodedSource, bool softFeather = false)
    {
        token.ThrowIfCancellationRequested();
        var attemptGpu = !GpuWorker.IsWorker && GpuAcceleration.Enabled &&
            area.Width is >= 1 and <= 1024 && area.Height is >= 1 and <= 1024 &&
            mask.Length == area.Width * area.Height && mask.Any(v => v != 0);
        if (attemptGpu && await GpuAcceleration.TryAsync(new("clean", area, Mask: mask, SoftFeather: softFeather), token).ConfigureAwait(false) is { Clean: { } result })
            return result with { Backend = CleanBackend.Gpu };
        var local = await GenerateLocalAsync(area, mask, token, includePreview, predecodedSource, softFeather).ConfigureAwait(false);
        return local with { Backend = CleanBackend.Cpu, FellBackToCpu = attemptGpu };
    }

    /// <summary>
    /// Cleans a region of any size. Regions whose padded CropBounds fit within 1024x1024 emit one CleanResult;
    /// larger regions are processed in overlapping &lt;=1024x1024 tiles (96px overlap) and return strictly disjoint
    /// CleanPatch results each &lt;=1024x1024. Pass <paramref name="mask"/> sized to CropBounds (or empty to compute masks per tile).
    /// </summary>
    public static async Task<CleanResult[]> CleanRegionAutoAsync(PageDocument page, SourceRegion region, byte[] mask,
        CancellationToken token, bool adaptContext = true, bool includePreview = true, SKBitmap? predecodedSource = null)
    {
        token.ThrowIfCancellationRequested();
        if (mask.Length == 0)
            return await CleanRegionAutoAsync(page, region, token, adaptContext, includePreview, refineMask: true, predecodedSource).ConfigureAwait(false);

        ValidatePageAndRegion(page, region);
        var (cx, cy, cRight, cBottom) = CropBounds(page, region);
        var cw = cRight - cx;
        var ch = cBottom - cy;
        if (cw <= 0 || ch <= 0) throw new CleanException("ภาพหรือกรอบต้นฉบับไม่ถูกต้อง");
        if (mask.Length != cw * ch)
            throw new CleanException("ขนาดมาสก์ไม่ตรงกับพื้นที่ลบข้อความ");

        if (cw <= MaxTileSize && ch <= MaxTileSize)
        {
            if (!mask.Any(v => v != 0)) return [];
            var (area, ownedCrop) = await PrepareAreaFromSourceAsync(page, cx, cy, cRight, cBottom, predecodedSource, token).ConfigureAwait(false);
            using (ownedCrop)
            {
                var cropBmp = ownedCrop ?? (predecodedSource is { } ps && ps.Width == cw && ps.Height == ch ? ps : null);
                var single = await GenerateForDetectedTextAsync(area, region, mask, token, adaptContext, includePreview, cropBmp).ConfigureAwait(false);
                return [single];
            }
        }

        if (!mask.Any(v => v != 0)) return [];
        var tiles = ComputeTileBounds(cx, cy, cRight, cBottom, page.PixelWidth, page.PixelHeight);
        var results = new CleanResult[tiles.Length];
        for (var i = 0; i < tiles.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var t = tiles[i];
            var tileMask = new byte[t.InferWidth * t.InferHeight];
            var copyLeft = Math.Max(cx, t.InferX);
            var copyTop = Math.Max(cy, t.InferY);
            var copyRight = Math.Min(cRight, t.InferX + t.InferWidth);
            var copyBottom = Math.Min(cBottom, t.InferY + t.InferHeight);
            for (var y = copyTop; y < copyBottom; y++)
            {
                var srcOff = (y - cy) * cw + (copyLeft - cx);
                var dstOff = (y - t.InferY) * t.InferWidth + (copyLeft - t.InferX);
                mask.AsSpan(srcOff, copyRight - copyLeft).CopyTo(tileMask.AsSpan(dstOff, copyRight - copyLeft));
            }
            results[i] = await CleanTileAsync(page, region, t, tileMask, token, adaptContext, includePreview, predecodedSource).ConfigureAwait(false);
        }
        return results;
    }

    /// <summary>
    /// Cleans a region of any size by preparing masks per &lt;=1024x1024 tile (avoiding allocating masks larger than 1024x1024).
    /// Returns a single result when CropBounds fits in 1024x1024, or strictly disjoint &lt;=1024x1024 tile patches otherwise.
    /// </summary>
    public static Task<CleanResult[]> CleanRegionAutoAsync(PageDocument page, SourceRegion region,
        CancellationToken token = default, bool adaptContext = true, bool includePreview = true,
        bool refineMask = true, SKBitmap? predecodedSource = null) =>
        CleanRegionAutoAsync(page, region, pageSeg: null, token, adaptContext, includePreview, refineMask, predecodedSource);

    internal static async Task<CleanResult[]> CleanRegionAutoAsync(PageDocument page, SourceRegion region,
        PageSegmentationMap? pageSeg, CancellationToken token = default, bool adaptContext = true, bool includePreview = true,
        bool refineMask = true, SKBitmap? predecodedSource = null)
    {
        token.ThrowIfCancellationRequested();
        ValidatePageAndRegion(page, region);
        var tiles = GetTileBounds(page, region);
        if (tiles.Length == 0) throw new CleanException("ภาพหรือกรอบต้นฉบับไม่ถูกต้อง");

        var isOutside = !region.IsBalloonTarget();
        if (pageSeg is null && isOutside && TextSegmenter.IsInstalled)
            pageSeg = await TextSegmenter.SegmentPageAsync(page, predecodedSource is { } full && full.Width == page.PixelWidth && full.Height == page.PixelHeight ? full : null, token).ConfigureAwait(false);

        if (tiles.Length == 1)
        {
            var t = tiles[0];
            var (ix0, iy0, ix1, iy1) = ComputeInferenceBounds(page, region, t);
            var fullPage = predecodedSource is { } ps && ps.Width == page.PixelWidth && ps.Height == page.PixelHeight ? ps : null;
            var (area, ownedCrop) = await PrepareAreaFromSourceAsync(page, ix0, iy0, ix1, iy1, predecodedSource, token).ConfigureAwait(false);
            using (ownedCrop)
            {
                var cropBmp = ownedCrop ?? (predecodedSource is { } ps2 && ps2.Width == area.Width && ps2.Height == area.Height ? ps2 : null);
                var (mask, review) = await CleanMaskSuggestion.ForPageAsync(page, area, region, pageSeg, fullPage, token, false, cropBmp).ConfigureAwait(false);
                var expected = refineMask ? mask.ToArray() : mask;
                if (refineMask && cropBmp is not null)
                    await Task.Run(() => ResidualInk.Refine(cropBmp, area, region, page, mask, token), token).ConfigureAwait(false);
                if (!mask.Any(v => v != 0)) return [];
                var single = await GenerateForDetectedTextAsync(area, region, mask, token, adaptContext, includePreview, cropBmp).ConfigureAwait(false);
                var verified = VerifyAutoClean(page, region, area, single, cropBmp, expected, token);
                if (isOutside && verified.Residue && cropBmp is not null)
                    verified = await TryRetryOutsideResidueAsync(page, region, area, cropBmp, mask, expected, verified, includePreview, token).ConfigureAwait(false);
                var matchesOutput = area.X == t.X && area.Y == t.Y && area.Width == t.Width && area.Height == t.Height;
                var finalResult = matchesOutput
                    ? verified with { ReviewOutline = review }
                    : await Task.Run(() => CropResultToTile(verified, area, t, includePreview, cropBmp), token).ConfigureAwait(false) with { ReviewOutline = review };
                return [finalResult];
            }
        }

        var fullPageForTiles = predecodedSource is { } fp && fp.Width == page.PixelWidth && fp.Height == page.PixelHeight ? fp : null;
        var prepared = new (CleanTileBounds Tile, CleanArea Area, byte[] Mask, byte[] Expected, bool HasMask, bool Review)[tiles.Length];
        var anyMask = false;
        for (var i = 0; i < tiles.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var t = tiles[i];
            var (area, ownedCrop) = await PrepareAreaFromSourceAsync(page, t.InferX, t.InferY, t.InferX + t.InferWidth, t.InferY + t.InferHeight, predecodedSource, token).ConfigureAwait(false);
            using (ownedCrop)
            {
                var tileRegion = ClampRegionToBounds(region, t.InferX, t.InferY, t.InferX + t.InferWidth, t.InferY + t.InferHeight);
                byte[] tileMask, expected;
                bool hasMask;
                bool review = false;
                if (tileRegion is null)
                {
                    tileMask = new byte[t.InferWidth * t.InferHeight];
                    expected = tileMask;
                    hasMask = false;
                }
                else
                {
                    (tileMask, review) = await CleanMaskSuggestion.ForPageAsync(page, area, tileRegion, pageSeg, fullPageForTiles, token, false, ownedCrop).ConfigureAwait(false);
                    expected = refineMask ? tileMask.ToArray() : tileMask;
                    if (refineMask && ownedCrop is not null)
                        await Task.Run(() => ResidualInk.Refine(ownedCrop, area, tileRegion, page, tileMask, token), token).ConfigureAwait(false);
                    hasMask = tileMask.Any(v => v != 0);
                }
                anyMask |= hasMask;
                prepared[i] = (t, area, tileMask, expected, hasMask, review);
            }
        }
        if (!anyMask) return [];

        var results = new CleanResult[prepared.Length];
        for (var i = 0; i < prepared.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var (t, area, tileMask, expected, hasMask, review) = prepared[i];
            if (!hasMask)
            {
                results[i] = await Task.Run(() => CreateEmptyTileResult(page, area, t, includePreview, predecodedSource), token).ConfigureAwait(false);
                continue;
            }
            var tileRegion = ClampRegionToBounds(region, t.InferX, t.InferY, t.InferX + t.InferWidth, t.InferY + t.InferHeight) ?? region;
            using var tileBmp = await Task.Run(() => SkiaBuffers.DecodeBitmap(area.Image), token).ConfigureAwait(false);
            var inferred = await GenerateForDetectedTextAsync(area, tileRegion, tileMask, token, adaptContext, includePreview: false, tileBmp).ConfigureAwait(false);
            inferred = VerifyAutoClean(page, tileRegion, area, inferred, tileBmp, expected, token, t);
            results[i] = await Task.Run(() => CropResultToTile(inferred, area, t, includePreview, tileBmp), token).ConfigureAwait(false);
            if (review) results[i] = results[i] with { ReviewOutline = true };
        }
        return results;
    }

    internal static async Task<CleanResult> TryRetryOutsideResidueAsync(
        PageDocument page,
        SourceRegion region,
        CleanArea area,
        SKBitmap cropBmp,
        byte[] firstMask,
        byte[] expected,
        CleanResult firstResult,
        bool includePreview,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var expandedMask = await Task.Run(() => AdaptiveCleanMask.ExpandForRetry(cropBmp, area, region, page, firstMask, token), token).ConfigureAwait(false);
        if (expandedMask.AsSpan().SequenceEqual(firstMask)) return firstResult;
        try
        {
            var retry = await GenerateForDetectedTextAsync(area, region, expandedMask, token, adaptContext: false, includePreview, cropBmp).ConfigureAwait(false);
            return VerifyAutoClean(page, region, area, retry, cropBmp, expected, token);
        }
        catch (CleanException)
        {
            token.ThrowIfCancellationRequested();
            return firstResult;
        }
    }

    // Validate the entire inference crop before trimming off the tile overlap.
    private static CleanResult VerifyAutoClean(PageDocument page, SourceRegion region, CleanArea area,
        CleanResult result, SKBitmap? source, byte[] expected, CancellationToken token, CleanTileBounds? tile = null)
    {
        if (region.Kind == TextRegionKind.Balloon)
            result = ResidualInk.RepairDialogue(area, region, page, result, token, source);
        var inspection = ResidualInk.Inspect(area, region, result, token, source, result.Backend != CleanBackend.FlatFill, expected, tile);
        if (inspection.Damaged)
            throw new CleanException("พื้นภาพอาจเสียหายหลัง Clean · เก็บภาพเดิม");
        return result with { Residue = inspection.Residue };
    }

    private static async Task<CleanResult> CleanTileAsync(PageDocument page, SourceRegion region, CleanTileBounds t,
        byte[] tileMask, CancellationToken token, bool adaptContext, bool includePreview, SKBitmap? predecodedSource)
    {
        var (area, ownedCrop) = await PrepareAreaFromSourceAsync(page, t.InferX, t.InferY, t.InferX + t.InferWidth, t.InferY + t.InferHeight, predecodedSource, token).ConfigureAwait(false);
        using (ownedCrop)
        {
            var cropBmp = ownedCrop ?? (predecodedSource is { } ps && ps.Width == t.InferWidth && ps.Height == t.InferHeight ? ps : null);
            if (!tileMask.Any(v => v != 0))
                return await Task.Run(() => CreateEmptyTileResult(page, area, t, includePreview, predecodedSource), token).ConfigureAwait(false);
            var tileRegion = ClampRegionToBounds(region, t.InferX, t.InferY, t.InferX + t.InferWidth, t.InferY + t.InferHeight) ?? region;
            var inferred = await GenerateForDetectedTextAsync(area, tileRegion, tileMask, token, adaptContext, includePreview: false, cropBmp).ConfigureAwait(false);
            return await Task.Run(() => CropResultToTile(inferred, area, t, includePreview, cropBmp), token).ConfigureAwait(false);
        }
    }

    internal static SourceRegion? ClampRegionToBounds(SourceRegion region, int left, int top, int right, int bottom)
    {
        var x0 = Math.Max(region.X, left);
        var y0 = Math.Max(region.Y, top);
        var x1 = Math.Min(region.X + region.Width, right);
        var y1 = Math.Min(region.Y + region.Height, bottom);
        if (x1 - x0 < 1 || y1 - y0 < 1) return null;
        return region with
        {
            X = x0,
            Y = y0,
            Width = x1 - x0,
            Height = y1 - y0,
            TextShape = region.TextShape is { } shape && shape.Points().All(p => p.X >= x0 && p.X <= x1 && p.Y >= y0 && p.Y <= y1) ? shape : null
        };
    }

    private static Task<(CleanArea Area, SKBitmap? OwnedCrop)> PrepareAreaFromSourceAsync(
        PageDocument page, int left, int top, int right, int bottom, SKBitmap? predecodedSource, CancellationToken token) =>
        Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var width = right - left;
            var height = bottom - top;
            SKBitmap? owned = null;
            SKBitmap target;
            if (predecodedSource is not null && predecodedSource.Width == page.PixelWidth && predecodedSource.Height == page.PixelHeight)
            {
                owned = new SKBitmap(width, height);
                using var canvas = new SKCanvas(owned);
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(predecodedSource, new SKRect(left, top, right, bottom), new SKRect(0, 0, width, height));
                if (!page.Patches.IsEmpty)
                {
                    var targetRect = new SKRect(left, top, right, bottom);
                    foreach (var patch in page.Patches)
                    {
                        var pr = new SKRect(patch.X, patch.Y, patch.X + patch.Width, patch.Y + patch.Height);
                        if (!targetRect.IntersectsWith(pr)) continue;
                        using var pb = SkiaBuffers.DecodeBitmap(patch.Image) ?? throw new CleanException("อ่านชั้นแก้ภาพไม่ได้");
                        canvas.DrawBitmap(pb, patch.X - left, patch.Y - top);
                    }
                }
                target = owned;
            }
            else if (predecodedSource is not null && predecodedSource.Width == width && predecodedSource.Height == height)
            {
                target = predecodedSource;
            }
            else
            {
                owned = SkiaBuffers.CropPageWithPatches(page, left, top, right, bottom, token);
                target = owned;
            }
            using var png = target.Encode(SKEncodedImageFormat.Png, 100);
            return (new CleanArea(left, top, target.Width, target.Height, png.ToArray()), owned);
        }, token);

    private static CleanResult CreateEmptyTileResult(PageDocument page, CleanArea inferArea, CleanTileBounds t, bool includePreview, SKBitmap? predecodedSource)
    {
        using var patch = new SKBitmap(t.Width, t.Height);
        patch.Erase(SKColors.Transparent);
        var tileArea = new CleanArea(t.X, t.Y, t.Width, t.Height, []);
        if (!includePreview)
            return EncodeResult(tileArea, patch, null) with { Backend = CleanBackend.FlatFill };
        using var decoded = predecodedSource is { } ps && ps.Width == inferArea.Width && ps.Height == inferArea.Height ? null : SkiaBuffers.DecodeBitmap(inferArea.Image);
        var src = predecodedSource is { } p && p.Width == inferArea.Width && p.Height == inferArea.Height ? p : decoded!;
        using var preview = new SKBitmap(t.Width, t.Height);
        src.ExtractSubset(preview, new SKRectI(t.X - inferArea.X, t.Y - inferArea.Y, t.X - inferArea.X + t.Width, t.Y - inferArea.Y + t.Height));
        return EncodeResult(tileArea, patch, preview) with { Backend = CleanBackend.FlatFill };
    }

    internal static CleanResult CropResultToTile(CleanResult inferred, CleanArea inferArea, CleanTileBounds t, bool includePreview, SKBitmap? predecodedInferSource)
    {
        var ox = t.X - inferred.Patch.X;
        var oy = t.Y - inferred.Patch.Y;
        var tileArea = new CleanArea(t.X, t.Y, t.Width, t.Height, []);
        using var fullPatch = SkiaBuffers.DecodeBitmap(inferred.Patch.Image) ?? throw new CleanException("อ่านผลลบข้อความไม่ได้");
        using var tilePatch = new SKBitmap(t.Width, t.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (!fullPatch.ExtractSubset(tilePatch, new SKRectI(ox, oy, ox + t.Width, oy + t.Height)))
        {
            using var canvas = new SKCanvas(tilePatch);
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(fullPatch, new SKRect(ox, oy, ox + t.Width, oy + t.Height), new SKRect(0, 0, t.Width, t.Height));
        }
        SKBitmap? composite = null;
        try
        {
            if (includePreview)
            {
                using var decoded = predecodedInferSource is null ? SkiaBuffers.DecodeBitmap(inferArea.Image) : null;
                var inferSrc = predecodedInferSource ?? decoded ?? throw new CleanException("อ่านพื้นที่ลบข้อความไม่ได้");
                var sx = t.X - inferArea.X;
                var sy = t.Y - inferArea.Y;
                using var srcSlice = new SKBitmap(t.Width, t.Height);
                if (!inferSrc.ExtractSubset(srcSlice, new SKRectI(sx, sy, sx + t.Width, sy + t.Height)))
                {
                    using var canvas = new SKCanvas(srcSlice);
                    canvas.Clear(SKColors.White);
                    canvas.DrawBitmap(inferSrc, new SKRect(sx, sy, sx + t.Width, sy + t.Height), new SKRect(0, 0, t.Width, t.Height));
                }
                composite = Composite(srcSlice, tilePatch);
            }
            return EncodeResult(tileArea, tilePatch, composite) with { Backend = inferred.Backend, Residue = inferred.Residue, FellBackToCpu = inferred.FellBackToCpu };
        }
        finally { composite?.Dispose(); }
    }

    internal static async Task<CleanResult> GenerateForDetectedTextAsync(CleanArea area, SourceRegion region, byte[] mask, CancellationToken token,
        bool adaptContext = true, bool includePreview = true, SKBitmap? predecodedSource = null)
    {
        using var decoded = predecodedSource is null ? SkiaBuffers.DecodeBitmap(area.Image) : null;
        var source = predecodedSource ?? decoded;
        var isBalloon = region.IsBalloonTarget();
        if (isBalloon)
        {
            using var flat = Trace.StartActivity("flat");
            if (await Task.Run(() => FlatBalloonFill.TryCreate(area, region, mask, token, includePreview, source), token).ConfigureAwait(false) is { } filled)
                return filled with { Backend = CleanBackend.FlatFill };
        }
        using var lama = Trace.StartActivity("lama");
        await EnsureModelAsync(null, token).ConfigureAwait(false);
        var softFeather = !isBalloon;
        if (adaptContext && isBalloon && await Task.Run(() => CleanInferenceCrop.TryCreate(area, region, mask, token, source), token).ConfigureAwait(false) is { } crop)
        {
            try
            {
                using var cropBitmap = SkiaBuffers.DecodeBitmap(crop.Area.Image);
                var result = await GenerateAsync(crop.Area, crop.Mask, token, includePreview: false, predecodedSource: cropBitmap, softFeather: false).ConfigureAwait(false);
                return await Task.Run(() => CleanInferenceCrop.Expand(area, result, includePreview, source), token).ConfigureAwait(false);
            }
            catch (CleanException) { token.ThrowIfCancellationRequested(); }
        }
        return await GenerateAsync(area, mask, token, includePreview, source, softFeather: softFeather).ConfigureAwait(false);
    }

    internal static SKBitmap Composite(SKBitmap source, SKBitmap patch, int x = 0, int y = 0)
    {
        var composite = new SKBitmap(source.Width, source.Height);
        try
        {
            using var canvas = new SKCanvas(composite);
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(source, 0, 0);
            canvas.DrawBitmap(patch, x, y);
            return composite;
        }
        catch { composite.Dispose(); throw; }
    }

    internal static CleanResult CreateResult(CleanArea area, SKBitmap source, SKBitmap patch, bool includePreview = true)
    {
        using var composite = includePreview ? Composite(source, patch) : null;
        return EncodeResult(area, patch, composite);
    }

    internal static CleanResult EncodeResult(CleanArea area, SKBitmap patch, SKBitmap? composite)
    {
        using var png = patch.Encode(SKEncodedImageFormat.Png, 100);
        using var preview = composite?.Encode(SKEncodedImageFormat.Png, 100);
        return new(new CleanPatch(Guid.NewGuid(), area.X, area.Y, area.Width, area.Height, png.ToArray()), preview?.ToArray() ?? []);
    }

    private static Task<CleanResult> GenerateLocalAsync(CleanArea area, byte[] mask, CancellationToken token,
        bool includePreview = true, SKBitmap? predecodedSource = null, bool softFeather = false) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (area.Width is < 1 or > 1024 || area.Height is < 1 or > 1024 || mask.Length != area.Width * area.Height || !mask.Any(v => v != 0))
            throw new CleanException("ระบายพื้นที่ที่ต้องการลบก่อนสร้างตัวอย่าง");
        try
        {
            if (!File.Exists(ModelPath)) throw new FileNotFoundException("Missing LaMa model.", ModelPath);
            if (!VerifiedFile.Verify(ModelPath, ModelSize, ModelHash))
            {
                File.Delete(ModelPath);
                throw new CleanException("ตรวจสอบโมเดลไม่ผ่าน · กดดาวน์โหลดและสร้างตัวอย่างใหม่ งานเดิมยังอยู่");
            }
            token.ThrowIfCancellationRequested();
            using var decoded = predecodedSource is null ? SkiaBuffers.DecodeBitmap(area.Image) : null;
            var source = predecodedSource ?? decoded ?? throw new CleanException("อ่านพื้นที่ลบข้อความ ไม่ได้");
            if (source.Width != area.Width || source.Height != area.Height) throw new CleanException("ขนาดพื้นที่ลบข้อความ ไม่ถูกต้อง");
            var width = CleanInferenceCrop.PaddedSize(area.Width);
            var height = CleanInferenceCrop.PaddedSize(area.Height);
            var plane = height * width;
            var image = new DenseTensor<float>(new[] { 1, 3, height, width });
            var inputMask = new DenseTensor<float>(new[] { 1, 1, height, width });
            var imgSpan = image.Buffer.Span;
            var rOut = imgSpan[..plane];
            var gOut = imgSpan.Slice(plane, plane);
            var bOut = imgSpan.Slice(plane * 2, plane);
            var mOut = inputMask.Buffer.Span;
            const float inv255 = 1f / 255f;
            if (source.ColorType == SKColorType.Bgra8888)
            {
                var srcSpan = source.GetPixelSpan();
                var srcRowBytes = source.RowBytes;
                for (var y = 0; y < height; y++)
                {
                    var sy = Math.Min(y, area.Height - 1);
                    var srcRow = srcSpan.Slice(sy * srcRowBytes, area.Width * 4);
                    var maskRow = mask.AsSpan(sy * area.Width, area.Width);
                    var dstOffset = y * width;
                    for (var x = 0; x < width; x++)
                    {
                        var sx = Math.Min(x, area.Width - 1);
                        var px = sx * 4;
                        var dst = dstOffset + x;
                        bOut[dst] = srcRow[px] * inv255;
                        gOut[dst] = srcRow[px + 1] * inv255;
                        rOut[dst] = srcRow[px + 2] * inv255;
                        mOut[dst] = maskRow[sx] > 0 ? 1f : 0f;
                    }
                }
            }
            else
            {
                for (var y = 0; y < height; y++)
                {
                    var sy = Math.Min(y, area.Height - 1);
                    var dstOffset = y * width;
                    for (var x = 0; x < width; x++)
                    {
                        var sx = Math.Min(x, area.Width - 1);
                        var c = source.GetPixel(sx, sy);
                        var dst = dstOffset + x;
                        rOut[dst] = c.Red * inv255;
                        gOut[dst] = c.Green * inv255;
                        bOut[dst] = c.Blue * inv255;
                        mOut[dst] = mask[sy * area.Width + sx] > 0 ? 1f : 0f;
                    }
                }
            }
            return Model.Run(ModelHash, () =>
            {
                using var options = new SessionOptions { IntraOpNumThreads = SkiaBuffers.CpuThreads };
                GpuWorker.Configure(options, "clean");
                return new InferenceSession(ModelPath, options);
            }, session =>
            {
                token.ThrowIfCancellationRequested();
                using var run = new RunOptions();
                using var cancellation = token.Register(() => run.Terminate = true);
                using var inference = Trace.StartActivity("inferenceAndCompose");
                using var output = session.Run(new[] { NamedOnnxValue.CreateFromTensor("image", image), NamedOnnxValue.CreateFromTensor("mask", inputMask) }, session.OutputNames, run);
                token.ThrowIfCancellationRequested();
                var tensor = output.First().AsTensor<float>();
                if (!tensor.Dimensions.SequenceEqual(new[] { 1, 3, height, width })) throw new CleanException("ขนาดผลการลบข้อความ ไม่ตรงกับพื้นที่");
                using var patch = CleanCompositor.BuildPatchBitmap(area.Width, area.Height, mask, tensor, width, softFeather, Channel);
                token.ThrowIfCancellationRequested();
                return CreateResult(area, source, patch, includePreview);
            }, token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OnnxRuntimeException or DllNotFoundException or TypeInitializationException)
        {
            token.ThrowIfCancellationRequested();
            throw new CleanException("สร้างตัวอย่างภาพหลังลบข้อความ ไม่สำเร็จ · ตรวจโมเดลและลองพื้นที่เล็กลง งานเดิมยังอยู่", ex);
        }
    }, token);

    private static byte Channel(float value) => float.IsFinite(value) ? (byte)Math.Clamp(value * 255, 0, 255) : throw new CleanException("โมเดลส่งค่าสีที่ไม่ถูกต้อง");
}

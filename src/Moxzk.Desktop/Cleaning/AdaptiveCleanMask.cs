using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using SkiaSharp;

namespace Moxzk.Desktop.Cleaning;

internal static class AdaptiveCleanMask
{
    private static readonly (int Dx, int Dy)[] EightDirs =
    [
        (1, 0), (-1, 0), (0, 1), (0, -1),
        (1, 1), (-1, 1), (1, -1), (-1, -1)
    ];

    internal static bool IsBalloonTarget(this SourceRegion region) =>
        region.Balloon is not null && !region.Kind.IsOutsideBalloon();

    internal static byte[] BuildMask(
        SKBitmap areaBitmap,
        CleanArea area,
        SourceRegion region,
        PageDocument page,
        PageSegmentationMap? pageSeg,
        SKBitmap? fullPageBitmap,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var aw = area.Width;
        var ah = area.Height;
        var isBalloon = region.IsBalloonTarget();
        var margin = isBalloon ? 0 : 4;
        var bx0 = Math.Max(0, (int)Math.Floor(region.X) - area.X - margin);
        var by0 = Math.Max(0, (int)Math.Floor(region.Y) - area.Y - margin);
        var bx1 = Math.Min(aw, (int)Math.Ceiling(region.X + region.Width) - area.X + margin);
        var by1 = Math.Min(ah, (int)Math.Ceiling(region.Y + region.Height) - area.Y + margin);

        var rx0 = Math.Max(0, (int)Math.Floor(region.X) - area.X);
        var ry0 = Math.Max(0, (int)Math.Floor(region.Y) - area.Y);
        var rx1 = Math.Min(aw, (int)Math.Ceiling(region.X + region.Width) - area.X);
        var ry1 = Math.Min(ah, (int)Math.Ceiling(region.Y + region.Height) - area.Y);

        if (pageSeg is null || bx1 <= bx0 || by1 <= by0)
            return [];

        var threshold = isBalloon ? 0.28f : 0.30f;
        var regionPixels = Math.Max(1, (rx1 - rx0) * (ry1 - ry0));
        var covered = 0;
        for (var y = ry0; y < ry1; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = rx0; x < rx1; x++)
                if (pageSeg.Sample(area.X + x, area.Y + y) >= threshold)
                    covered++;
        }

        PageSegmentationMap? cropSeg = null;
        var cropOriginX = 0;
        var cropOriginY = 0;
        if (!isBalloon && TextSegmenter.IsInstalled)
        {
            var coverage = covered / (double)regionPixels;
            var needsHighRes = (Math.Max(page.PixelWidth, page.PixelHeight) > 1420 && Math.Min(region.Width, region.Height) < 160) ||
                               coverage < 0.10;
            if (needsHighRes)
            {
                var sourceForCrop = fullPageBitmap ?? areaBitmap;
                var srcOriginX = fullPageBitmap is not null ? 0 : area.X;
                var srcOriginY = fullPageBitmap is not null ? 0 : area.Y;
                var pad = Math.Max(96, (int)(Math.Max(region.Width, region.Height) * 0.5));
                var cx0 = Math.Max(0, (int)Math.Floor(region.X) - srcOriginX - pad);
                var cy0 = Math.Max(0, (int)Math.Floor(region.Y) - srcOriginY - pad);
                var cx1 = Math.Min(sourceForCrop.Width, (int)Math.Ceiling(region.X + region.Width) - srcOriginX + pad);
                var cy1 = Math.Min(sourceForCrop.Height, (int)Math.Ceiling(region.Y + region.Height) - srcOriginY + pad);
                if (cx1 - cx0 > 1024)
                {
                    var mid = (cx0 + cx1) / 2;
                    cx0 = Math.Clamp(mid - 512, 0, Math.Max(0, sourceForCrop.Width - 1024));
                    cx1 = Math.Min(sourceForCrop.Width, cx0 + 1024);
                }
                if (cy1 - cy0 > 1024)
                {
                    var mid = (cy0 + cy1) / 2;
                    cy0 = Math.Clamp(mid - 512, 0, Math.Max(0, sourceForCrop.Height - 1024));
                    cy1 = Math.Min(sourceForCrop.Height, cy0 + 1024);
                }
                var rect = new SKRectI(cx0, cy0, cx1, cy1);
                if (rect.Width >= 32 && rect.Height >= 32)
                {
                    cropSeg = TextSegmenter.SegmentCropLocal(sourceForCrop, rect, token);
                    cropOriginX = srcOriginX + rect.Left;
                    cropOriginY = srcOriginY + rect.Top;
                }
            }
        }

        var core = new byte[aw * ah];
        for (var y = by0; y < by1; y++)
        {
            token.ThrowIfCancellationRequested();
            var pageY = area.Y + y;
            var rowOff = y * aw;
            for (var x = bx0; x < bx1; x++)
            {
                var pageX = area.X + x;
                var prob = pageSeg.Sample(pageX, pageY);
                if (cropSeg is not null)
                {
                    var lx = pageX - cropOriginX;
                    var ly = pageY - cropOriginY;
                    if (lx >= 0 && lx < cropSeg.PageWidth && ly >= 0 && ly < cropSeg.PageHeight)
                        prob = Math.Max(prob, cropSeg.Sample(lx, ly));
                }
                if (prob >= threshold)
                    core[rowOff + x] = 255;
            }
        }

        if (isBalloon)
        {
            var dilated = DilateCircular(core, aw, ah, 3, rx0, ry0, rx1, ry1, token);
            DetachedTextTail.ExtendBalloonInterior(areaBitmap, area, region, dilated, token);
            ClearProtectedNeighbors(dilated, area, region, page);
            return dilated;
        }

        var withHalo = ExpandWhiteHaloAndBacking(areaBitmap, area, region, core, maxHaloDist: 8, maxBackingDist: 6, token);
        var dilRadius = region.Kind == TextRegionKind.SoundEffect || Math.Min(region.Width, region.Height) >= 120 ? 4 : 3;
        var dx0 = Math.Max(0, rx0 - 10);
        var dy0 = Math.Max(0, ry0 - 10);
        var dx1 = Math.Min(aw, rx1 + 10);
        var dy1 = Math.Min(ah, ry1 + 10);
        var finalMask = DilateCircular(withHalo, aw, ah, dilRadius, dx0, dy0, dx1, dy1, token);
        ClearProtectedNeighbors(finalMask, area, region, page);
        return finalMask;
    }

    internal static byte[] ExpandForRetry(
        SKBitmap areaBitmap,
        CleanArea area,
        SourceRegion region,
        PageDocument page,
        byte[] existingMask,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var aw = area.Width;
        var ah = area.Height;
        var rx0 = Math.Max(0, (int)Math.Floor(region.X) - area.X);
        var ry0 = Math.Max(0, (int)Math.Floor(region.Y) - area.Y);
        var rx1 = Math.Min(aw, (int)Math.Ceiling(region.X + region.Width) - area.X);
        var ry1 = Math.Min(ah, (int)Math.Ceiling(region.Y + region.Height) - area.Y);
        var withHalo = ExpandWhiteHaloAndBacking(areaBitmap, area, region, existingMask, maxHaloDist: 10, maxBackingDist: 8, token);
        var dx0 = Math.Max(0, rx0 - 12);
        var dy0 = Math.Max(0, ry0 - 12);
        var dx1 = Math.Min(aw, rx1 + 12);
        var dy1 = Math.Min(ah, ry1 + 12);
        var expanded = DilateCircular(withHalo, aw, ah, 3, dx0, dy0, dx1, dy1, token);
        ClearProtectedNeighbors(expanded, area, region, page);
        return expanded;
    }

    internal static byte[] ExpandWhiteHaloAndBacking(
        SKBitmap image,
        CleanArea area,
        SourceRegion region,
        byte[] core,
        int maxHaloDist,
        int maxBackingDist,
        CancellationToken token)
    {
        var aw = area.Width;
        var ah = area.Height;
        var mask = (byte[])core.Clone();
        var rx0 = Math.Max(0, (int)Math.Floor(region.X) - area.X);
        var ry0 = Math.Max(0, (int)Math.Floor(region.Y) - area.Y);
        var rx1 = Math.Min(aw, (int)Math.Ceiling(region.X + region.Width) - area.X);
        var ry1 = Math.Min(ah, (int)Math.Ceiling(region.Y + region.Height) - area.Y);

        var bgra = SkiaBuffers.BgraSpan(image);
        var rowBytes = image.RowBytes;
        var luma = new byte[aw * ah];
        for (var y = 0; y < ah; y++)
        {
            if ((y & 63) == 0) token.ThrowIfCancellationRequested();
            var off = y * aw;
            for (var x = 0; x < aw; x++)
            {
                var c = SkiaBuffers.ReadPixel(image, bgra, rowBytes, x, y);
                luma[off + x] = (byte)((77 * c.Red + 150 * c.Green + 29 * c.Blue) >> 8);
            }
        }

        var bgMedian = SamplePerimeterMedianLuma(luma, aw, ah, rx0, ry0, rx1, ry1);
        var hx0 = Math.Max(0, rx0 - 12);
        var hy0 = Math.Max(0, ry0 - 12);
        var hx1 = Math.Min(aw, rx1 + 12);
        var hy1 = Math.Min(ah, ry1 + 12);

        if (bgMedian < 232)
        {
            var dist = new int[aw * ah];
            Array.Fill(dist, int.MaxValue);
            var queue = new Queue<int>();
            for (var y = hy0; y < hy1; y++)
            {
                var off = y * aw;
                for (var x = hx0; x < hx1; x++)
                {
                    var idx = off + x;
                    if (core[idx] != 0)
                    {
                        dist[idx] = 0;
                        queue.Enqueue(idx);
                    }
                }
            }
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                var d = dist[cur];
                if (d >= maxHaloDist) continue;
                var cx = cur % aw;
                var cy = cur / aw;
                var nextD = d + 1;
                for (var ny = Math.Max(hy0, cy - 1); ny <= Math.Min(hy1 - 1, cy + 1); ny++)
                for (var nx = Math.Max(hx0, cx - 1); nx <= Math.Min(hx1 - 1, cx + 1); nx++)
                {
                    var ni = ny * aw + nx;
                    if (dist[ni] <= nextD) continue;
                    if (luma[ni] < 218) continue;
                    // Anti-leak guard: distant white pixels (d >= 4) must be bounded by darker non-white art within 10px
                    // along at least one of the 8 compass rays so white outlines are captured without leaking into open paper.
                    if (nextD >= 4 && !HasDarkBoundaryWithin(luma, aw, ah, nx, ny, 10, 212)) continue;
                    dist[ni] = nextD;
                    mask[ni] = 255;
                    queue.Enqueue(ni);
                }
            }
        }

        if (bgMedian < 220)
        {
            var backingThreshold = (int)Math.Max(215, bgMedian + 25);
            var dist = new int[aw * ah];
            Array.Fill(dist, int.MaxValue);
            var queue = new Queue<int>();
            for (var y = ry0; y < ry1; y++)
            {
                var off = y * aw;
                for (var x = rx0; x < rx1; x++)
                {
                    var idx = off + x;
                    if (core[idx] != 0)
                    {
                        dist[idx] = 0;
                        queue.Enqueue(idx);
                    }
                }
            }
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                var d = dist[cur];
                if (d >= maxBackingDist) continue;
                var cx = cur % aw;
                var cy = cur / aw;
                var nextD = d + 1;
                for (var ny = Math.Max(ry0, cy - 1); ny <= Math.Min(ry1 - 1, cy + 1); ny++)
                for (var nx = Math.Max(rx0, cx - 1); nx <= Math.Min(rx1 - 1, cx + 1); nx++)
                {
                    var ni = ny * aw + nx;
                    if (dist[ni] <= nextD) continue;
                    if (luma[ni] < backingThreshold) continue;
                    if (nextD >= 4 && !HasDarkBoundaryWithin(luma, aw, ah, nx, ny, 10, 210)) continue;
                    dist[ni] = nextD;
                    mask[ni] = 255;
                    queue.Enqueue(ni);
                }
            }
        }

        return mask;
    }

    private static bool HasDarkBoundaryWithin(byte[] luma, int w, int h, int x, int y, int maxSteps, byte darkLimit)
    {
        foreach (var (dx, dy) in EightDirs)
        {
            for (var step = 1; step <= maxSteps; step++)
            {
                var nx = x + dx * step;
                var ny = y + dy * step;
                if (nx < 0 || nx >= w || ny < 0 || ny >= h) break;
                if (luma[ny * w + nx] < darkLimit) return true;
            }
        }
        return false;
    }

    private static int SamplePerimeterMedianLuma(byte[] luma, int w, int h, int rx0, int ry0, int rx1, int ry1)
    {
        Span<int> hist = stackalloc int[256];
        hist.Clear();
        var count = 0;
        var ox0 = Math.Max(0, rx0 - 18);
        var oy0 = Math.Max(0, ry0 - 18);
        var ox1 = Math.Min(w, rx1 + 18);
        var oy1 = Math.Min(h, ry1 + 18);
        var ix0 = rx0 - 6;
        var iy0 = ry0 - 6;
        var ix1 = rx1 + 6;
        var iy1 = ry1 + 6;
        for (var y = oy0; y < oy1; y++)
        {
            var off = y * w;
            for (var x = ox0; x < ox1; x++)
            {
                if (x >= ix0 && x < ix1 && y >= iy0 && y < iy1) continue;
                hist[luma[off + x]]++;
                count++;
            }
        }
        if (count == 0) return 255;
        var remaining = count / 2;
        for (var i = 0; i < 256; i++)
        {
            remaining -= hist[i];
            if (remaining < 0) return i;
        }
        return 255;
    }

    internal static byte[] DilateCircular(byte[] src, int w, int h, int radius, int cx0, int cy0, int cx1, int cy1, CancellationToken token)
    {
        var dst = new byte[w * h];
        var r2 = radius * radius + 1;
        for (var y = Math.Max(0, cy0); y < Math.Min(h, cy1); y++)
        {
            if ((y & 31) == 0) token.ThrowIfCancellationRequested();
            var srcRow = y * w;
            for (var x = Math.Max(0, cx0); x < Math.Min(w, cx1); x++)
            {
                if (src[srcRow + x] == 0) continue;
                var ny0 = Math.Max(cy0, y - radius);
                var ny1 = Math.Min(cy1 - 1, y + radius);
                var nx0 = Math.Max(cx0, x - radius);
                var nx1 = Math.Min(cx1 - 1, x + radius);
                for (var ny = ny0; ny <= ny1; ny++)
                {
                    var dy = ny - y;
                    var dy2 = dy * dy;
                    var dstRow = ny * w;
                    for (var nx = nx0; nx <= nx1; nx++)
                    {
                        var dx = nx - x;
                        if (dx * dx + dy2 <= r2)
                            dst[dstRow + nx] = 255;
                    }
                }
            }
        }
        return dst;
    }

    internal static void ClearProtectedNeighbors(byte[] mask, CleanArea area, SourceRegion region, PageDocument page)
    {
        var w = area.Width;
        var h = area.Height;
        var regionArea = Math.Max(1.0, region.Width * region.Height);
        foreach (var r in page.Regions)
        {
            if (r.Id == region.Id) continue;
            if (r.Kind != TextRegionKind.BackgroundText && LocalClean.HasReplacement(page, r)) continue;
            // Do not erase the current target's mask when a duplicate or enclosing untranslated box covers most of it.
            if (r.Kind != TextRegionKind.BackgroundText)
            {
                var ix = Math.Max(0, Math.Min(region.X + region.Width, r.X + r.Width) - Math.Max(region.X, r.X));
                var iy = Math.Max(0, Math.Min(region.Y + region.Height, r.Y + r.Height) - Math.Max(region.Y, r.Y));
                if (ix * iy > regionArea * 0.5) continue;
            }
            var left = Math.Clamp((int)r.X - area.X, 0, w);
            var top = Math.Clamp((int)r.Y - area.Y, 0, h);
            var right = Math.Clamp((int)Math.Ceiling(r.X + r.Width) - area.X, 0, w);
            var bottom = Math.Clamp((int)Math.Ceiling(r.Y + r.Height) - area.Y, 0, h);
            if (left >= right || top >= bottom) continue;
            for (var y = top; y < bottom; y++)
                Array.Clear(mask, y * w + left, right - left);
        }
    }
}

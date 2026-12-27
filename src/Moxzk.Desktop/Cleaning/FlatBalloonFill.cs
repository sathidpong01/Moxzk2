using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using SkiaSharp;

namespace Moxzk.Desktop.Cleaning;

internal static class FlatBalloonFill
{
    private const int BalloonMargin = 3;
    private const int SurfaceMargin = 4;
    private const int ColorTolerance = 10;

    public static CleanResult? TryCreate(CleanArea area, SourceRegion region, byte[] mask, CancellationToken token,
        bool includePreview = true, SKBitmap? predecodedSource = null)
    {
        token.ThrowIfCancellationRequested();
        var isSurface = region.Kind is TextRegionKind.Aside or TextRegionKind.FreeText;
        if (!isSurface && (region.Balloon is null || region.Kind.IsOutsideBalloon())) return null;
        if (area.Width is < 1 or > 1024 || area.Height is < 1 or > 1024 ||
            mask.Length != area.Width * area.Height) return null;

        var text = CleanInferenceCrop.MaskBounds(area, mask, token);
        if (text.Width < 4 || text.Height < 4) return null;
        var margin = isSurface ? SurfaceMargin : BalloonMargin;
        var left = text.Left; var top = text.Top; var right = text.Right; var bottom = text.Bottom;
        int sLeft, sTop, sRight, sBottom;
        if (isSurface)
        {
            sLeft = Math.Max(0, left - margin);
            sTop = Math.Max(0, top - margin);
            sRight = Math.Min(area.Width, right + margin);
            sBottom = Math.Min(area.Height, bottom + margin);
        }
        else
        {
            sLeft = left - margin;
            sTop = top - margin;
            sRight = right + margin;
            sBottom = bottom + margin;
            if (sLeft < 0 || sTop < 0 || sRight > area.Width || sBottom > area.Height ||
                !region.Balloon!.Contains(area.X + left - 1, area.Y + top - 1, area.X + right + 1, area.Y + bottom + 1))
                return null;
        }

        using var decoded = predecodedSource is null ? SkiaBuffers.DecodeBitmap(area.Image) : null;
        var source = predecodedSource ?? decoded;
        if (source is null || source.Width != area.Width || source.Height != area.Height) return null;
        var srcBgra = SkiaBuffers.BgraSpan(source);
        var srcRow = source.RowBytes;

        // Compute Chebyshev distance (capped at margin + 1) from mask pixels
        // so curved, double, and free-standing surfaces are verified against the true contour ring rather than
        // a rigid rectangular box that clips corners against curved borders.
        var rw = sRight - sLeft;
        var rh = sBottom - sTop;
        var dist = new byte[rw * rh];
        var inf = (byte)(margin + 1);
        for (var y = 0; y < rh; y++)
        {
            token.ThrowIfCancellationRequested();
            var my = (sTop + y) * area.Width;
            var ry = y * rw;
            for (var x = 0; x < rw; x++)
                dist[ry + x] = mask[my + sLeft + x] != 0 ? (byte)0 : inf;
        }
        for (var y = 0; y < rh; y++)
        {
            var ry = y * rw;
            for (var x = 0; x < rw; x++)
            {
                var d = dist[ry + x];
                if (d == 0) continue;
                if (x > 0 && dist[ry + x - 1] + 1 < d) d = (byte)(dist[ry + x - 1] + 1);
                if (y > 0)
                {
                    var up = ry - rw;
                    if (dist[up + x] + 1 < d) d = (byte)(dist[up + x] + 1);
                    if (x > 0 && dist[up + x - 1] + 1 < d) d = (byte)(dist[up + x - 1] + 1);
                    if (x + 1 < rw && dist[up + x + 1] + 1 < d) d = (byte)(dist[up + x + 1] + 1);
                }
                dist[ry + x] = d;
            }
        }
        for (var y = rh - 1; y >= 0; y--)
        {
            var ry = y * rw;
            for (var x = rw - 1; x >= 0; x--)
            {
                var d = dist[ry + x];
                if (d == 0) continue;
                if (x + 1 < rw && dist[ry + x + 1] + 1 < d) d = (byte)(dist[ry + x + 1] + 1);
                if (y + 1 < rh)
                {
                    var dn = ry + rw;
                    if (dist[dn + x] + 1 < d) d = (byte)(dist[dn + x] + 1);
                    if (x > 0 && dist[dn + x - 1] + 1 < d) d = (byte)(dist[dn + x - 1] + 1);
                    if (x + 1 < rw && dist[dn + x + 1] + 1 < d) d = (byte)(dist[dn + x + 1] + 1);
                }
                dist[ry + x] = d;
            }
        }

        // Guard: collect median background color from the perimeter ring (d=2..3 for balloons, d=2..4 for Aside/FreeText).
        // Track dark ink touching d=1 and reject solid contiguous bars crossing the border (e.g. cut strokes/panel edges).
        Span<int> red = stackalloc int[256]; red.Clear();
        Span<int> green = stackalloc int[256]; green.Clear();
        Span<int> blue = stackalloc int[256]; blue.Clear();
        var ringCount = 0;
        var borderTouch = 0;
        var paperSpecks = 0;
        var d1Dark = new bool[rw * rh];
        for (var y = 0; y < rh; y++)
        {
            token.ThrowIfCancellationRequested();
            var ry = y * rw;
            var ay = sTop + y;
            for (var x = 0; x < rw; x++)
            {
                var d = dist[ry + x];
                if (d == 0 || d > margin) continue;
                var ax = sLeft + x;
                var pixel = SkiaBuffers.ReadPixel(source, srcBgra, srcRow, ax, ay);
                if (d == 1)
                {
                    if (ResidualInk.Dark(pixel)) { borderTouch++; d1Dark[ry + x] = true; }
                    continue;
                }
                if (ax > 0 && ax + 1 < area.Width &&
                    ResidualInk.IsPaperSpeck(pixel,
                        SkiaBuffers.ReadPixel(source, srcBgra, srcRow, ax - 1, ay),
                        SkiaBuffers.ReadPixel(source, srcBgra, srcRow, ax + 1, ay)))
                    paperSpecks++;
                red[pixel.Red]++; green[pixel.Green]++; blue[pixel.Blue]++;
                ringCount++;
            }
        }
        if (ringCount < 24) return null;
        if (isSurface && paperSpecks > 0) return null;

        // Reject any substantial contiguous dark stroke along d=1 for Aside/FreeText (protects cut panel lines).
        // Balloons still enforce borderLimit (4.5% for balloons vs 2% for Aside/FreeText), rejecting solid border bars.
        if (isSurface && borderTouch >= 12 && HasContiguousDarkRun(d1Dark, rw, rh, 12)) return null;
        var borderLimit = isSurface ? Math.Max(3, ringCount / 50) : Math.Max(4, ringCount * 9 / 200);
        if (borderTouch > borderLimit) return null;

        var color = new SKColor(Median(red, ringCount), Median(green, ringCount), Median(blue, ringCount));
        var isPureWhite = color.Red >= 245 && color.Green >= 245 && color.Blue >= 245;

        // Aside/FreeText require >=97% ring uniformity at d=2..4; balloons require >=95% (93.5% if pure white with no specks).
        var allowed = isSurface
            ? ringCount * 3 / 100
            : (isPureWhite && paperSpecks == 0 ? ringCount * 13 / 200 : ringCount * 5 / 100);
        var midX = (left + right) / 2;
        var midY = (top + bottom) / 2;
        Span<long> sR = stackalloc long[4]; sR.Clear();
        Span<long> sG = stackalloc long[4]; sG.Clear();
        Span<long> sB = stackalloc long[4]; sB.Clear();
        Span<int> cnt = stackalloc int[4]; cnt.Clear();
        for (var y = 0; y < rh; y++)
        {
            token.ThrowIfCancellationRequested();
            var ry = y * rw;
            var ay = sTop + y;
            var vSide = ay < midY ? 2 : 3;
            for (var x = 0; x < rw; x++)
            {
                var d = dist[ry + x];
                if (d < 2 || d > margin) continue;
                var ax = sLeft + x;
                var pixel = SkiaBuffers.ReadPixel(source, srcBgra, srcRow, ax, ay);
                if (!Matches(pixel, color))
                {
                    if (--allowed < 0) return null;
                    continue;
                }
                var hSide = ax < midX ? 0 : 1;
                sR[hSide] += pixel.Red; sG[hSide] += pixel.Green; sB[hSide] += pixel.Blue; cnt[hSide]++;
                sR[vSide] += pixel.Red; sG[vSide] += pixel.Green; sB[vSide] += pixel.Blue; cnt[vSide]++;
            }
        }
        if (cnt[0] + cnt[1] == 0) return null;
        for (var side = 0; side < 4; side++)
        {
            if (cnt[side] == 0) continue;
            if (Math.Abs(sR[side] - color.Red * (long)cnt[side]) > 3L * cnt[side] ||
                Math.Abs(sG[side] - color.Green * (long)cnt[side]) > 3L * cnt[side] ||
                Math.Abs(sB[side] - color.Blue * (long)cnt[side]) > 3L * cnt[side])
                return null;
        }

        // Check exposed interior gaps between text lines/columns, skipping the antialiased glyph halo
        // (1px halo for Aside/FreeText; 2px halo for pure-white balloons to ignore WebP ringing around kanji).
        var backgroundPixels = 0; var differentPixels = 0; var interiorSpecks = 0;
        var useTwoPxHalo = !isSurface && isPureWhite;
        for (var y = top; y < bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = left; x < right; x++)
            {
                var index = y * area.Width + x;
                if (mask[index] != 0) continue;
                if (x <= 0 || x + 1 >= area.Width || y <= 0 || y + 1 >= area.Height) continue;
                if (mask[index - 1] != 0 || mask[index + 1] != 0 ||
                    mask[index - area.Width] != 0 || mask[index + area.Width] != 0) continue;
                if (useTwoPxHalo && x >= 2 && x + 2 < area.Width && y >= 2 && y + 2 < area.Height &&
                    (mask[index - 2] != 0 || mask[index + 2] != 0 ||
                     mask[index - 2 * area.Width] != 0 || mask[index + 2 * area.Width] != 0 ||
                     mask[index - area.Width - 1] != 0 || mask[index - area.Width + 1] != 0 ||
                     mask[index + area.Width - 1] != 0 || mask[index + area.Width + 1] != 0))
                    continue;
                var px = SkiaBuffers.ReadPixel(source, srcBgra, srcRow, x, y);
                backgroundPixels++;
                if (isSurface && ResidualInk.IsPaperSpeck(px,
                        SkiaBuffers.ReadPixel(source, srcBgra, srcRow, x - 1, y),
                        SkiaBuffers.ReadPixel(source, srcBgra, srcRow, x + 1, y)))
                    interiorSpecks++;
                if (!Matches(px, color)) differentPixels++;
            }
        }
        if (isSurface && interiorSpecks > 0) return null;
        var diffLimit = !isSurface && isPureWhite && paperSpecks == 0
            ? backgroundPixels * 3 / 100
            : backgroundPixels / 50;
        if (differentPixels > diffLimit) return null;

        using var patch = new SKBitmap(area.Width, area.Height);
        patch.Erase(SKColors.Transparent);
        var dstBgra = SkiaBuffers.WritableBgraSpan(patch);
        var dstRow = patch.RowBytes;
        for (var y = top; y < bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = left; x < right; x++)
                if (mask[y * area.Width + x] != 0) SkiaBuffers.WritePixel(patch, dstBgra, dstRow, x, y, color);
        }
        return LocalClean.CreateResult(area, source, patch, includePreview);
    }

    private static bool HasContiguousDarkRun(bool[] d1Dark, int rw, int rh, int threshold)
    {
        var visited = new bool[d1Dark.Length];
        var queue = new List<int>(threshold * 2);
        for (var i = 0; i < d1Dark.Length; i++)
        {
            if (!d1Dark[i] || visited[i]) continue;
            visited[i] = true;
            queue.Clear();
            queue.Add(i);
            for (var q = 0; q < queue.Count; q++)
            {
                var cx = queue[q] % rw;
                var cy = queue[q] / rw;
                for (var ny = Math.Max(0, cy - 1); ny <= Math.Min(rh - 1, cy + 1); ny++)
                for (var nx = Math.Max(0, cx - 1); nx <= Math.Min(rw - 1, cx + 1); nx++)
                {
                    var ni = ny * rw + nx;
                    if (!d1Dark[ni] || visited[ni]) continue;
                    visited[ni] = true;
                    queue.Add(ni);
                    if (queue.Count >= threshold) return true;
                }
            }
        }
        return false;
    }

    private static byte Median(ReadOnlySpan<int> counts, int count)
    {
        var remaining = count / 2;
        for (var i = 0; i < counts.Length; i++)
        {
            remaining -= counts[i];
            if (remaining < 0) return (byte)i;
        }
        return 255;
    }

    private static bool Matches(SKColor sample, SKColor reference) =>
        sample.Alpha == 255 && reference.Alpha == 255 &&
        Math.Abs(sample.Red - reference.Red) <= ColorTolerance &&
        Math.Abs(sample.Green - reference.Green) <= ColorTolerance &&
        Math.Abs(sample.Blue - reference.Blue) <= ColorTolerance;
}

using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using SkiaSharp;

namespace Moxzk.Desktop.Cleaning;

internal static class FlatBalloonFill
{
    private const int BackgroundMargin = 3;
    private const int ColorTolerance = 10;

    public static CleanResult? TryCreate(CleanArea area, SourceRegion region, byte[] mask, CancellationToken token,
        bool includePreview = true, SKBitmap? predecodedSource = null)
    {
        token.ThrowIfCancellationRequested();
        if (region.Balloon is not { } balloon || region.Kind.IsOutsideBalloon() ||
            area.Width is < 1 or > 1024 || area.Height is < 1 or > 1024 ||
            mask.Length != area.Width * area.Height) return null;

        var text = CleanInferenceCrop.MaskBounds(area, mask, token);
        if (text.Width < 4 || text.Height < 4) return null;
        var left = text.Left; var top = text.Top; var right = text.Right; var bottom = text.Bottom;
        var sLeft = left - BackgroundMargin;
        var sTop = top - BackgroundMargin;
        var sRight = right + BackgroundMargin;
        var sBottom = bottom + BackgroundMargin;
        if (sLeft < 0 || sTop < 0 || sRight > area.Width || sBottom > area.Height ||
            !balloon.Contains(area.X + left - 1, area.Y + top - 1, area.X + right + 1, area.Y + bottom + 1))
            return null;

        using var decoded = predecodedSource is null ? SkiaBuffers.DecodeBitmap(area.Image) : null;
        var source = predecodedSource ?? decoded;
        if (source is null || source.Width != area.Width || source.Height != area.Height) return null;
        var srcBgra = SkiaBuffers.BgraSpan(source);
        var srcRow = source.RowBytes;

        // Compute Chebyshev distance (capped at BackgroundMargin + 1) from mask pixels
        // so curved and double balloons are verified against the true contour ring rather than
        // a rigid rectangular box that clips corners against curved borders.
        var rw = sRight - sLeft;
        var rh = sBottom - sTop;
        var dist = new byte[rw * rh];
        const byte inf = BackgroundMargin + 1;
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

        // Guard: collect median background color from the 2..3px perimeter ring (skipping 1px glyph fringe
        // while staying inside curved/double balloons). Reject only when substantial dark ink touches d=1
        // (cut stroke or border contact) rather than letting a single speck or nearby lobe trigger LaMa.
        Span<int> red = stackalloc int[256]; red.Clear();
        Span<int> green = stackalloc int[256]; green.Clear();
        Span<int> blue = stackalloc int[256]; blue.Clear();
        var ringCount = 0;
        var borderTouch = 0;
        for (var y = 0; y < rh; y++)
        {
            token.ThrowIfCancellationRequested();
            var ry = y * rw;
            var ay = sTop + y;
            for (var x = 0; x < rw; x++)
            {
                var d = dist[ry + x];
                if (d is 0 or > BackgroundMargin) continue;
                var ax = sLeft + x;
                var pixel = SkiaBuffers.ReadPixel(source, srcBgra, srcRow, ax, ay);
                if (d == 1)
                {
                    if (ResidualInk.Dark(pixel)) borderTouch++;
                    continue;
                }
                red[pixel.Red]++; green[pixel.Green]++; blue[pixel.Blue]++;
                ringCount++;
            }
        }
        if (ringCount < 24 || borderTouch > Math.Max(3, ringCount / 50)) return null;
        var color = new SKColor(Median(red, ringCount), Median(green, ringCount), Median(blue, ringCount));

        // Require >=95% ring uniformity and tight mean channel deviation on each side independently
        // so smooth horizontal, vertical, or diagonal gradients cannot cancel out across opposite sides.
        var allowed = ringCount * 5 / 100;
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
                if (d is < 2 or > BackgroundMargin) continue;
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

        // Check the exposed gaps between text lines too. Leave a one-pixel
        // halo to avoid classifying antialiased glyph edges as background.
        var backgroundPixels = 0; var differentPixels = 0;
        for (var y = top; y < bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = left; x < right; x++)
            {
                var index = y * area.Width + x;
                if (mask[index] == 0 && mask[index - 1] == 0 && mask[index + 1] == 0 &&
                    mask[index - area.Width] == 0 && mask[index + area.Width] == 0)
                {
                    backgroundPixels++;
                    if (!Matches(SkiaBuffers.ReadPixel(source, srcBgra, srcRow, x, y), color)) differentPixels++;
                }
            }
        }
        if (differentPixels > backgroundPixels / 50) return null;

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

using Moxzk.Desktop.Editing;
using SkiaSharp;

namespace Moxzk.Desktop.Cleaning;

internal static class FlatBalloonFill
{
    private const int BackgroundMargin = 6;
    private const int ColorTolerance = 10;

    public static CleanResult? TryCreate(CleanArea area, SourceRegion region, byte[] mask, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (region.Balloon is not { } balloon || area.Width is < 1 or > 1024 || area.Height is < 1 or > 1024 ||
            mask.Length != area.Width * area.Height) return null;

        var left = area.Width; var top = area.Height; var right = 0; var bottom = 0;
        for (var y = 0; y < area.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = mask.AsSpan(y * area.Width, area.Width);
            var first = row.IndexOfAnyExcept((byte)0);
            if (first < 0) continue;
            left = Math.Min(left, first); top = Math.Min(top, y);
            right = Math.Max(right, row.LastIndexOfAnyExcept((byte)0) + 1); bottom = y + 1;
        }

        var text = new SKRectI(left, top, right, bottom);
        if (text.Width < 4 || text.Height < 4) return null;
        var support = new SKRectI(left - BackgroundMargin, top - BackgroundMargin, right + BackgroundMargin, bottom + BackgroundMargin);
        if (support.Left < 0 || support.Top < 0 || support.Right > area.Width || support.Bottom > area.Height ||
            !balloon.Contains(area.X + support.Left, area.Y + support.Top, area.X + support.Right, area.Y + support.Bottom))
            return null;

        using var source = SKBitmap.Decode(area.Image);
        if (source is null || source.Width != area.Width || source.Height != area.Height) return null;
        var pixels = source.Pixels;
        var color = MedianBackground(pixels, area.Width, support, text);
        if (!Uniform(pixels, area.Width, new(support.Left, support.Top, support.Right, top), color) ||
            !Uniform(pixels, area.Width, new(support.Left, bottom, support.Right, support.Bottom), color) ||
            !Uniform(pixels, area.Width, new(support.Left, top, left, bottom), color) ||
            !Uniform(pixels, area.Width, new(right, top, support.Right, bottom), color)) return null;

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
                    if (!Matches(pixels[index], color)) differentPixels++;
                }
            }
        }
        if (differentPixels > backgroundPixels / 50) return null;

        using var patch = new SKBitmap(area.Width, area.Height);
        patch.Erase(SKColors.Transparent);
        for (var y = top; y < bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = left; x < right; x++)
                if (mask[y * area.Width + x] != 0) patch.SetPixel(x, y, color);
        }
        return LocalClean.CreateResult(area, source, patch);
    }

    private static SKColor MedianBackground(SKColor[] pixels, int stride, SKRectI support, SKRectI text)
    {
        Span<int> red = stackalloc int[256]; red.Clear();
        Span<int> green = stackalloc int[256]; green.Clear();
        Span<int> blue = stackalloc int[256]; blue.Clear();
        var count = 0;
        for (var y = support.Top; y < support.Bottom; y++)
        for (var x = support.Left; x < support.Right; x++)
        {
            if (x >= text.Left && x < text.Right && y >= text.Top && y < text.Bottom) continue;
            var pixel = pixels[y * stride + x];
            red[pixel.Red]++; green[pixel.Green]++; blue[pixel.Blue]++; count++;
        }
        return new(Median(red, count), Median(green, count), Median(blue, count));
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

    private static bool Uniform(SKColor[] pixels, int stride, SKRectI bounds, SKColor color)
    {
        // Require all four sides independently to agree. A frame too close
        // to the balloon border or over artwork goes to LaMa.
        var allowed = bounds.Width * bounds.Height / 25;
        var count = 0; var red = 0; var green = 0; var blue = 0;
        for (var y = bounds.Top; y < bounds.Bottom; y++)
        for (var x = bounds.Left; x < bounds.Right; x++)
        {
            var pixel = pixels[y * stride + x];
            if (!Matches(pixel, color))
            {
                if (--allowed < 0) return false;
                continue;
            }
            count++; red += pixel.Red; green += pixel.Green; blue += pixel.Blue;
        }
        return Math.Abs(red - color.Red * count) <= 3 * count &&
            Math.Abs(green - color.Green * count) <= 3 * count &&
            Math.Abs(blue - color.Blue * count) <= 3 * count;
    }

    private static bool Matches(SKColor sample, SKColor reference) =>
        sample.Alpha == 255 && reference.Alpha == 255 &&
        Math.Abs(sample.Red - reference.Red) <= ColorTolerance &&
        Math.Abs(sample.Green - reference.Green) <= ColorTolerance &&
        Math.Abs(sample.Blue - reference.Blue) <= ColorTolerance;
}

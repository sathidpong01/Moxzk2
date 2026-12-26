using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using SkiaSharp;

namespace Moxzk.Desktop.Cleaning;

internal sealed record CleanInferenceCrop(CleanArea Area, byte[] Mask)
{
    internal static CleanInferenceCrop? TryCreate(CleanArea area, SourceRegion region, byte[] mask, CancellationToken token,
        SKBitmap? predecodedSource = null)
    {
        if (region.Kind != TextRegionKind.Balloon || region.Balloon is not { } balloon ||
            area.Width is < 1 or > 1024 || area.Height is < 1 or > 1024 ||
            mask.Length != area.Width * area.Height) return null;

        var text = MaskBounds(area, mask, token);
        if (text.IsEmpty || text.Width < region.Width * .55 || text.Height < region.Height * .55 ||
            text.Left < 2 || text.Top < 2 || text.Right > area.Width - 2 || text.Bottom > area.Height - 2 ||
            !balloon.Contains(area.X + text.Left - 16, area.Y + text.Top - 16,
            area.X + text.Right + 16, area.Y + text.Bottom + 16)) return null;

        // Preserve more context for longer lines and keep the same eight-pixel grid as the full crop.
        var margin = Math.Clamp((Math.Max(text.Width, text.Height) + 3) / 4, 56, 88);
        var bounds = new SKRectI(Math.Max(0, (text.Left - margin) / 8 * 8), Math.Max(0, (text.Top - margin) / 8 * 8),
            Math.Min(area.Width, (text.Right + margin + 7) / 8 * 8), Math.Min(area.Height, (text.Bottom + margin + 7) / 8 * 8));
        if (PaddedSize(bounds.Width) * PaddedSize(bounds.Height) * 5 > PaddedSize(area.Width) * PaddedSize(area.Height) * 4) return null;

        using var decoded = predecodedSource is null ? SkiaBuffers.DecodeBitmap(area.Image) : null;
        var source = predecodedSource ?? decoded;
        if (source is null || source.Width != area.Width || source.Height != area.Height ||
            !HasQuietMaskEdges(source, text, mask, token)) return null;
        using var cropped = new SKBitmap();
        if (!source.ExtractSubset(cropped, bounds)) return null;
        using var png = cropped.Encode(SKEncodedImageFormat.Png, 100);
        var croppedMask = new byte[bounds.Width * bounds.Height];
        for (var y = 0; y < bounds.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            mask.AsSpan((bounds.Top + y) * area.Width + bounds.Left, bounds.Width)
                .CopyTo(croppedMask.AsSpan(y * bounds.Width, bounds.Width));
        }
        return new(new(area.X + bounds.Left, area.Y + bounds.Top, bounds.Width, bounds.Height, png.ToArray()), croppedMask);
    }

    private static bool HasQuietMaskEdges(SKBitmap source, SKRectI bounds, byte[] mask, CancellationToken token)
    {
        var bgra = SkiaBuffers.BgraSpan(source);
        var rowBytes = source.RowBytes;
        var stride = source.Width;
        for (var y = bounds.Top; y < bounds.Bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = bounds.Left; x < bounds.Right; x++)
            {
                var i = y * stride + x;
                if (mask[i] == 0) continue;
                // A dark stroke immediately outside the mask may be artwork or partly detected text.
                if (TouchesInk(bgra, x, y, -1, 0) || TouchesInk(bgra, x, y, 1, 0) || TouchesInk(bgra, x, y, 0, -1) || TouchesInk(bgra, x, y, 0, 1)) return false;
            }
        }
        return true;

        bool TouchesInk(ReadOnlySpan<byte> span, int x, int y, int dx, int dy)
        {
            var i1 = (y + dy) * stride + (x + dx);
            var i2 = (y + 2 * dy) * stride + (x + 2 * dx);
            return mask[i1] == 0 && mask[i2] == 0 &&
                IsDark(SkiaBuffers.ReadPixel(source, span, rowBytes, x + dx, y + dy)) &&
                IsDark(SkiaBuffers.ReadPixel(source, span, rowBytes, x + 2 * dx, y + 2 * dy));
        }
        static bool IsDark(SKColor pixel) => pixel.Red + pixel.Green + pixel.Blue < 3 * 192;
    }

    internal static SKRectI MaskBounds(CleanArea area, byte[] mask, CancellationToken token)
    {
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
        return right == 0 ? SKRectI.Empty : new(left, top, right, bottom);
    }

    internal static int PaddedSize(int size) => Math.Max(64, (size + 7) / 8 * 8);

    internal static CleanResult Expand(CleanArea area, CleanResult result, bool includePreview = true, SKBitmap? predecodedSource = null)
    {
        using var decoded = predecodedSource is null ? SkiaBuffers.DecodeBitmap(area.Image) : null;
        var source = predecodedSource ?? decoded ?? throw new CleanException("อ่านพื้นที่ลบข้อความไม่ได้");
        using var croppedPatch = SkiaBuffers.DecodeBitmap(result.Patch.Image) ?? throw new CleanException("อ่านผลลบข้อความไม่ได้");
        using var patch = new SKBitmap(area.Width, area.Height);
        using (var canvas = new SKCanvas(patch))
        {
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(croppedPatch, result.Patch.X - area.X, result.Patch.Y - area.Y);
        }
        return LocalClean.CreateResult(area, source, patch, includePreview) with { Backend = result.Backend, FellBackToCpu = result.FellBackToCpu };
    }
}

using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using SkiaSharp;

namespace Moxzk.Desktop.Cleaning;

internal static class DetachedTextTail
{
    private const int InkLuminance = 190;
    private const int MaskPadding = 2;

    internal sealed record InkComponent(SKRectI Bounds, List<int> Pixels, int MaskedPixels)
    {
        public double CenterX => Bounds.MidX;
    }

    internal static void Extend(SKBitmap image, CleanArea area, SourceRegion region, byte[] mask, CancellationToken token)
    {
        if (region.Kind is not (TextRegionKind.FreeText or TextRegionKind.SoundEffect) || region.Balloon is not null ||
            region.TextShape is not { } shape || !shape.IsInside(region) || region.Width < 12 || region.Height < 16 ||
            region.Height < region.Width) return;

        var left = (int)Math.Ceiling(region.X - area.X);
        var right = (int)Math.Floor(region.X + region.Width - area.X);
        var bottom = (int)Math.Ceiling(region.Y + region.Height - area.Y);
        var top = bottom - Math.Clamp((int)region.Height / 3, 12, 28);
        var searchBottom = Math.Min(area.Height, bottom + Math.Clamp((int)region.Height, 36, 72));
        if (searchBottom - bottom < 12) return;

        var search = new SKRectI(left, Math.Max(0, top), right, searchBottom);
        var components = ReadComponents(image, mask, search, token);
        var maximumStrokeWidth = Math.Clamp(search.Width / 4 + 1, 6, 12);
        List<InkComponent>? tail = null;
        foreach (var stroke in components)
        {
            var bounds = stroke.Bounds;
            if (stroke.MaskedPixels < 4 || bounds.Top <= search.Top || bounds.Bottom >= search.Bottom ||
                bounds.Left <= search.Left || bounds.Right >= search.Right || bounds.Bottom < bottom + 4 ||
                bounds.Width > maximumStrokeWidth || bounds.Height < Math.Max(8, bounds.Width * 3)) continue;

            var dots = FindDots(stroke, components, search);
            if (dots.Count < 2) continue;
            // A continuous stroke followed by isolated dots distinguishes an
            // elongated text ending from nearby panel borders and artwork.
            if (tail is not null) return;
            tail = [stroke, .. dots];
        }
        if (tail is null) return;

        foreach (var component in tail) Paint(component, search, area, mask, token);

        // A confirmed effect can also have an antialiased cap just above its
        // crop. Recover only short ink pieces that touch the original mask.
        var frameTop = (int)Math.Ceiling(region.Y - area.Y);
        if (frameTop == 0) return;
        var topEdge = new SKRectI(left, Math.Max(0, frameTop - 2), right, frameTop + 3);
        foreach (var edge in ReadComponents(image, mask, topEdge, token))
            if (edge.MaskedPixels > 0 && edge.Bounds.Top < frameTop &&
                edge.Bounds.Width <= Math.Max(12, topEdge.Width / 2))
                Paint(edge, topEdge, area, mask, token);
    }

    internal static void ExtendBalloonInterior(SKBitmap image, CleanArea area, SourceRegion region, byte[] mask, CancellationToken token)
    {
        if (region.Kind != TextRegionKind.Balloon || region.Balloon is not { } balloon ||
            region.Width < 12 || region.Height < 12) return;

        var left = Math.Max(0, (int)Math.Ceiling(Math.Max(region.X, balloon.X + 4) - area.X));
        var top = Math.Max(0, (int)Math.Ceiling(Math.Max(region.Y, balloon.Y + 4) - area.Y));
        var right = Math.Min(area.Width, (int)Math.Floor(Math.Min(region.X + region.Width, balloon.X + balloon.Width - 4) - area.X));
        var bottom = Math.Min(area.Height, (int)Math.Floor(Math.Min(region.Y + region.Height, balloon.Y + balloon.Height - 4) - area.Y));
        if (right - left < 4 || bottom - top < 4) return;

        var hasMask = false;
        var rLeft = Math.Max(0, (int)Math.Ceiling(region.X - area.X));
        var rTop = Math.Max(0, (int)Math.Ceiling(region.Y - area.Y));
        var rRight = Math.Min(area.Width, (int)Math.Floor(region.X + region.Width - area.X));
        var rBottom = Math.Min(area.Height, (int)Math.Floor(region.Y + region.Height - area.Y));
        for (var y = rTop; y < rBottom && !hasMask; y++)
        {
            var row = mask.AsSpan(y * area.Width + rLeft, Math.Max(0, rRight - rLeft));
            if (row.IndexOfAnyExcept((byte)0) >= 0) hasMask = true;
        }
        if (!hasMask) return;

        var search = new SKRectI(left, top, right, bottom);
        var bgra = SkiaBuffers.BgraSpan(image);
        var rowBytes = image.RowBytes;
        int light = 0, total = 0;
        for (var y = search.Top; y < search.Bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = search.Left; x < search.Right; x++)
            {
                var c = SkiaBuffers.ReadPixel(image, bgra, rowBytes, x, y);
                total++;
                if (77 * c.Red + 150 * c.Green + 29 * c.Blue > 210 * 256) light++;
            }
        }
        if (total == 0 || light * 100 < total * 55) return;

        foreach (var component in ReadComponents(image, mask, search, token))
        {
            var b = component.Bounds;
            if (b.Left <= search.Left || b.Right >= search.Right || b.Top <= search.Top || b.Bottom >= search.Bottom) continue;
            if (b.Width > search.Width * 0.85 && b.Height > search.Height * 0.85) continue;
            Paint(component, search, area, mask, token);
        }
    }

    private static void Paint(InkComponent component, SKRectI search, CleanArea area, byte[] mask, CancellationToken token)
    {
        foreach (var pixel in component.Pixels)
        {
            token.ThrowIfCancellationRequested();
            var x = search.Left + pixel % search.Width;
            var y = search.Top + pixel / search.Width;
            var start = Math.Max(0, x - MaskPadding);
            var end = Math.Min(area.Width, x + MaskPadding + 1);
            for (var row = Math.Max(0, y - MaskPadding); row < Math.Min(area.Height, y + MaskPadding + 1); row++)
                mask.AsSpan(row * area.Width + start, end - start).Fill(255);
        }
    }

    // Ink that continues well beyond a free-standing caption can belong to drawing or panel lines.
    // Ignore short adjacent glyphs/columns that stay within 16px outside the region bounds.
    internal const int CrossingOuterMargin = 24;
    internal const int CrossingMinOutsideExtent = 16;

    internal sealed record CrossingComponent(InkComponent Component, List<SKPointI> InsidePoints, int OutsideExtent);

    internal static List<CrossingComponent> ReadCrossingComponents(SKBitmap image, SourceRegion region, int dx, int dy,
        CancellationToken token, int outerMargin = CrossingOuterMargin, int minOutsideExtent = CrossingMinOutsideExtent)
    {
        var result = new List<CrossingComponent>();
        if (region.Kind is not (TextRegionKind.Aside or TextRegionKind.FreeText) ||
            region.Width * region.Height > 1024 * 1024) return result;
        var left = (int)region.X - dx;
        var top = (int)region.Y - dy;
        var right = (int)Math.Ceiling(region.X + region.Width) - dx;
        var bottom = (int)Math.Ceiling(region.Y + region.Height) - dy;
        var search = new SKRectI(Math.Max(0, left - outerMargin), Math.Max(0, top - outerMargin),
            Math.Min(image.Width, right + outerMargin), Math.Min(image.Height, bottom + outerMargin));
        if (search.Width <= 0 || search.Height <= 0) return result;
        foreach (var component in ReadComponents(image, null, search, token))
        {
            token.ThrowIfCancellationRequested();
            var box = component.Bounds;
            var outLeft = Math.Max(0, left - box.Left);
            var outTop = Math.Max(0, top - box.Top);
            var outRight = Math.Max(0, box.Right - right);
            var outBottom = Math.Max(0, box.Bottom - bottom);
            var maxOut = Math.Max(Math.Max(outLeft, outRight), Math.Max(outTop, outBottom));
            if (maxOut <= minOutsideExtent) continue;
            var inside = new List<SKPointI>();
            foreach (var index in component.Pixels)
            {
                var x = search.Left + index % search.Width;
                var y = search.Top + index / search.Width;
                if (x >= left && x < right && y >= top && y < bottom) inside.Add(new(x, y));
            }
            if (inside.Count >= 8) result.Add(new(component, inside, maxOut));
        }
        return result;
    }

    internal static IEnumerable<SKPointI> CrossingInk(SKBitmap image, SourceRegion region, int dx, int dy, CancellationToken token)
    {
        foreach (var item in ReadCrossingComponents(image, region, dx, dy, token))
            foreach (var pt in item.InsidePoints) yield return pt;
    }

    // Only the opt-in benchmark installs a scope. Normal runs retain no pixel data.
    internal static readonly AsyncLocal<Func<SKBitmap, byte[]?, SKRectI, CancellationToken, List<InkComponent>>?> Study = new();

    internal static List<InkComponent> ReadComponents(SKBitmap image, byte[]? mask, SKRectI search, CancellationToken token) =>
        Study.Value?.Invoke(image, mask, search, token) ?? ScanComponents(image, mask, search, token);

    internal static List<InkComponent> ScanComponents(SKBitmap image, byte[]? mask, SKRectI search, CancellationToken token)
    {
        var ink = new bool[search.Width * search.Height];
        var bgra = SkiaBuffers.BgraSpan(image);
        var rowBytes = image.RowBytes;
        for (var y = 0; y < search.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < search.Width; x++)
            {
                var color = SkiaBuffers.ReadPixel(image, bgra, rowBytes, search.Left + x, search.Top + y);
                ink[y * search.Width + x] = 77 * color.Red + 150 * color.Green + 29 * color.Blue <= InkLuminance * 256;
            }
        }

        var components = new List<InkComponent>();
        for (var seed = 0; seed < ink.Length; seed++)
        {
            if (!ink[seed]) continue;
            ink[seed] = false;
            var pixels = new List<int> { seed };
            var bounds = new SKRectI(search.Right, search.Bottom, search.Left, search.Top);
            var masked = 0;
            for (var i = 0; i < pixels.Count; i++)
            {
                if ((i & 255) == 0) token.ThrowIfCancellationRequested();
                var x = pixels[i] % search.Width;
                var y = pixels[i] / search.Width;
                var imageX = search.Left + x;
                var imageY = search.Top + y;
                bounds = new(Math.Min(bounds.Left, imageX), Math.Min(bounds.Top, imageY),
                    Math.Max(bounds.Right, imageX + 1), Math.Max(bounds.Bottom, imageY + 1));
                if (mask != null && mask[imageY * image.Width + imageX] != 0) masked++;
                for (var ny = Math.Max(0, y - 1); ny <= Math.Min(search.Height - 1, y + 1); ny++)
                for (var nx = Math.Max(0, x - 1); nx <= Math.Min(search.Width - 1, x + 1); nx++)
                {
                    var neighbor = ny * search.Width + nx;
                    if (!ink[neighbor]) continue;
                    ink[neighbor] = false;
                    pixels.Add(neighbor);
                }
            }
            if (pixels.Count >= 2) components.Add(new(bounds, pixels, masked));
        }
        return components;
    }

    private static List<InkComponent> FindDots(InkComponent stroke, List<InkComponent> components, SKRectI search)
    {
        var maximumGap = Math.Clamp(stroke.Bounds.Height / 3, 4, 10);
        var maximumDotSize = Math.Clamp(stroke.Bounds.Width + 1, 3, 8);
        var last = stroke;
        var dots = new List<InkComponent>(3);
        while (dots.Count < 3)
        {
            // Components are scanned top to bottom. Keep the next isolated,
            // similar-sized mark near the column of the previous one.
            var next = components.Find(dot => dot.MaskedPixels == 0 &&
                dot.Bounds.Top > last.Bounds.Bottom && dot.Bounds.Top - last.Bounds.Bottom <= maximumGap &&
                dot.Bounds.Left > search.Left && dot.Bounds.Right < search.Right && dot.Bounds.Bottom < search.Bottom &&
                dot.Bounds.Width <= maximumDotSize && dot.Bounds.Height <= maximumDotSize &&
                Math.Abs(dot.CenterX - last.CenterX) <= maximumDotSize &&
                Math.Abs(dot.CenterX - stroke.CenterX) <= maximumDotSize + 1);
            if (next is null) break;
            dots.Add(next);
            last = next;
        }
        return dots;
    }
}

using Avalonia;
using Moxzk.Desktop.Editing;
using SkiaSharp;

namespace Moxzk.Desktop.Imaging;

internal sealed class PageColorSampler : IDisposable
{
    private readonly PageDocument _page;
    private readonly SKImage? _artwork;
    private readonly SKColorSpace _space = SKColorSpace.CreateSrgb();
    private readonly SKBitmap _pixels;
    private readonly SKCanvas _canvas;
    private readonly Dictionary<CleanPatch, SKImage?> _patches = [];
    private readonly Dictionary<PaintTile, SKImage?> _paint = [];

    internal PageColorSampler(PageDocument page)
    {
        _page = page;
        _artwork = Decode(page.Artwork);
        _pixels = new(new SKImageInfo(3, 3, SKColorType.Bgra8888, SKAlphaType.Premul, _space));
        _canvas = new(_pixels);
    }

    internal uint? Sample(Point point, bool average, bool includePaint, bool includePatches = true)
    {
        if (_artwork is null || !new Rect(0, 0, _page.PixelWidth, _page.PixelHeight).ContainsExclusive(point)) return null;
        var radius = average ? 1 : 0;
        var x = Math.Max(0, (int)point.X - radius);
        var y = Math.Max(0, (int)point.Y - radius);
        var right = Math.Min(_page.PixelWidth, (int)point.X + radius + 1);
        var bottom = Math.Min(_page.PixelHeight, (int)point.Y + radius + 1);
        _canvas.Clear(SKColors.White);
        _canvas.DrawImage(_artwork, -x, -y);
        if (includePatches)
            foreach (var patch in _page.Patches)
            {
                if (!Intersects(patch.X, patch.Y, patch.Width, patch.Height)) continue;
                if (!_patches.TryGetValue(patch, out var image))
                    _patches[patch] = image = Decode(patch.Image);
                if (image is not null) _canvas.DrawImage(image, patch.X - x, patch.Y - y);
            }
        if (includePaint)
            foreach (var tile in _page.Paint)
            {
                if (!Intersects(tile.X, tile.Y, PaintTile.Edge, PaintTile.Edge)) continue;
                if (!_paint.TryGetValue(tile, out var image))
                    _paint[tile] = image = Decode(tile.Image);
                if (image is not null) _canvas.DrawImage(image, tile.X - x, tile.Y - y);
            }

        var red = 0;
        var green = 0;
        var blue = 0;
        var count = (right - x) * (bottom - y);
        for (var row = 0; row < bottom - y; row++)
            for (var column = 0; column < right - x; column++)
            {
                var color = _pixels.GetPixel(column, row);
                red += color.Red;
                green += color.Green;
                blue += color.Blue;
            }
        return (uint)new SKColor(Mean(red), Mean(green), Mean(blue));

        bool Intersects(int left, int top, int width, int height) =>
            left < right && top < bottom && left + width > x && top + height > y;
        byte Mean(int total) => (byte)Math.Round((double)total / count);
    }

    private static SKImage? Decode(ReadOnlyMemory<byte> data)
    {
        using var pixels = SKBitmap.Decode(data.Span);
        if (pixels is null) return null;
        pixels.SetImmutable();
        return SKImage.FromBitmap(pixels);
    }

    public void Dispose()
    {
        foreach (var image in _patches.Values) image?.Dispose();
        foreach (var image in _paint.Values) image?.Dispose();
        _canvas.Dispose();
        _pixels.Dispose();
        _space.Dispose();
        _artwork?.Dispose();
    }
}

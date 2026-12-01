using System.Collections.Immutable;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Moxzk.Desktop.Editing;
using SkiaSharp;

namespace Moxzk.Desktop.Imaging;

internal enum PaintTool { None, Brush, Eyedropper, Eraser }

internal sealed class PaintStroke(Guid documentId, PageDocument page, uint color, double size, double hardness, double opacity, bool erase) : IDisposable
{
    private sealed class Tile(SKBitmap original) : IDisposable
    {
        public SKBitmap Original { get; } = original;
        public SKBitmap Pixels { get; } = new(original.Info);
        public Bitmap? Preview { get; set; }
        public void Dispose() { Preview?.Dispose(); Pixels.Dispose(); Original.Dispose(); }
    }

    private readonly Dictionary<(int X, int Y), Tile> _tiles = new();
    private readonly Dictionary<(int X, int Y), PaintTile> _original = page.Paint.ToDictionary(t => (t.X, t.Y));
    private readonly SKPath _path = new();
    private readonly SKColorSpace _colorSpace = SKColorSpace.CreateSrgb();
    private Point? _first, _last;
    private bool _hasLine;
    public Guid DocumentId { get; } = documentId;
    public PageDocument Page { get; } = page;
    public bool Contains(int x, int y) => _tiles.ContainsKey((x, y));
    public IEnumerable<((int X, int Y) Origin, Bitmap Image)> Preview =>
        _tiles.Where(item => item.Value.Preview is not null).Select(item => (item.Key, item.Value.Preview!));

    public void Add(Point point)
    {
        if (_last == point || !double.IsFinite(point.X) || !double.IsFinite(point.Y)) return;
        var last = _last ?? point;
        if (_first is null)
        {
            _first = point;
            _path.MoveTo((float)point.X, (float)point.Y);
        }
        else
        {
            _path.LineTo((float)point.X, (float)point.Y);
            _hasLine = true;
        }
        _last = point;
        var radius = size / 2;
        var sigma = (float)(radius * (1 - hardness) / 2);
        var reach = radius + 3 * sigma + 2;
        var left = (int)Math.Clamp(Math.Floor(Math.Min(point.X, last.X) - reach), 0, Page.PixelWidth);
        var top = (int)Math.Clamp(Math.Floor(Math.Min(point.Y, last.Y) - reach), 0, Page.PixelHeight);
        var right = (int)Math.Clamp(Math.Ceiling(Math.Max(point.X, last.X) + reach), 0, Page.PixelWidth);
        var bottom = (int)Math.Clamp(Math.Ceiling(Math.Max(point.Y, last.Y) + reach), 0, Page.PixelHeight);
        if (left >= right || top >= bottom) return;
        using var blur = sigma >= 0.5f ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, sigma) : null;
        using var brush = new SKPaint
        {
            Color = new SKColor(color).WithAlpha((byte)Math.Round(opacity * 255)),
            IsAntialias = true, MaskFilter = blur,
            Style = _hasLine ? SKPaintStyle.Stroke : SKPaintStyle.Fill,
            StrokeWidth = (float)size, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round,
            BlendMode = erase ? SKBlendMode.DstOut : SKBlendMode.SrcOver,
        };
        for (var y = top / PaintTile.Edge * PaintTile.Edge; y < bottom; y += PaintTile.Edge)
        for (var x = left / PaintTile.Edge * PaintTile.Edge; x < right; x += PaintTile.Edge)
        {
            var origin = (x, y);
            if (!_tiles.TryGetValue(origin, out var tile))
            {
                if (erase && !_original.ContainsKey(origin)) continue;
                var original = new SKBitmap(new SKImageInfo(PaintTile.Extent(x, Page.PixelWidth), PaintTile.Extent(y, Page.PixelHeight),
                    SKColorType.Bgra8888, SKAlphaType.Premul, _colorSpace));
                original.Erase(SKColors.Transparent);
                if (_original.TryGetValue(origin, out var stored))
                {
                    using var source = SKBitmap.Decode(stored.Image.ToArray());
                    using var target = new SKCanvas(original);
                    target.DrawBitmap(source, 0, 0);
                }
                _tiles.Add(origin, tile = new Tile(original));
            }
            using (var canvas = new SKCanvas(tile.Pixels))
            {
                canvas.Clear(SKColors.Transparent);
                canvas.DrawBitmap(tile.Original, 0, 0);
                canvas.Translate(-x, -y);
                if (_hasLine) canvas.DrawPath(_path, brush);
                else canvas.DrawCircle((float)point.X, (float)point.Y, (float)radius, brush);
            }
            tile.Preview?.Dispose();
            tile.Preview = new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, tile.Pixels.GetPixels(),
                new PixelSize(tile.Pixels.Width, tile.Pixels.Height), new Vector(96, 96), tile.Pixels.RowBytes);
        }
    }

    public ImmutableArray<PaintTile> Complete()
    {
        var result = _original.ToDictionary();
        var changed = false;
        foreach (var (origin, tile) in _tiles)
        {
            if (tile.Original.GetPixelSpan().SequenceEqual(tile.Pixels.GetPixelSpan())) continue;
            changed = true;
            var pixels = tile.Pixels.GetPixelSpan();
            var visible = false;
            for (var i = 3; i < pixels.Length; i += 4)
                if (pixels[i] != 0) { visible = true; break; }
            if (!visible) { result.Remove(origin); continue; }
            using var png = tile.Pixels.Encode(SKEncodedImageFormat.Png, 100);
            result[origin] = new(origin.X, origin.Y, png.ToArray());
        }
        return changed ? result.Values.OrderBy(tile => tile.Y).ThenBy(tile => tile.X).ToImmutableArray() : Page.Paint;
    }

    public void Dispose()
    {
        foreach (var tile in _tiles.Values) tile.Dispose();
        _path.Dispose();
        _colorSpace.Dispose();
    }

    internal static uint? Sample(PageDocument page, Point point, bool average, bool includePaint)
    {
        if (point.X < 0 || point.Y < 0 || point.X >= page.PixelWidth || point.Y >= page.PixelHeight) return null;
        var radius = average ? 1 : 0;
        var x = Math.Max(0, (int)point.X - radius);
        var y = Math.Max(0, (int)point.Y - radius);
        var right = Math.Min(page.PixelWidth, (int)point.X + radius + 1);
        var bottom = Math.Min(page.PixelHeight, (int)point.Y + radius + 1);
        using var space = SKColorSpace.CreateSrgb();
        using var target = new SKBitmap(new SKImageInfo(right - x, bottom - y, SKColorType.Bgra8888, SKAlphaType.Premul, space));
        using var canvas = new SKCanvas(target);
        using var image = SKBitmap.Decode(page.Artwork.ToArray());
        if (image is null) return null;
        canvas.Clear(SKColors.White);
        canvas.Translate(-x, -y);
        canvas.DrawBitmap(image, 0, 0);
        foreach (var patch in page.Patches)
        {
            if (patch.X >= right || patch.Y >= bottom || patch.X + patch.Width <= x || patch.Y + patch.Height <= y) continue;
            using var bitmap = SKBitmap.Decode(patch.Image.ToArray());
            canvas.DrawBitmap(bitmap, patch.X, patch.Y);
        }
        if (includePaint)
            foreach (var tile in page.Paint)
            {
                if (tile.X >= right || tile.Y >= bottom || tile.X + PaintTile.Edge <= x || tile.Y + PaintTile.Edge <= y) continue;
                using var bitmap = SKBitmap.Decode(tile.Image.ToArray());
                canvas.DrawBitmap(bitmap, tile.X, tile.Y);
            }
        var samples = target.Pixels;
        byte Mean(Func<SKColor, byte> channel) => (byte)Math.Round(samples.Average(pixel => channel(pixel)));
        return (uint)new SKColor(Mean(c => c.Red), Mean(c => c.Green), Mean(c => c.Blue));
    }
}

using Moxzk.Desktop.Editing;
using SkiaSharp;

namespace Moxzk.Desktop.Imaging;

// The mask lives only during preparation. SourceRegion remains the OCR/Clean crop.
internal sealed class BalloonSafeArea
{
    private readonly int _width, _height;
    private readonly double _dx, _dy;
    private readonly BalloonBounds _box;
    private readonly byte[] _pixels;
    private readonly int[] _queue;
    private readonly CancellationToken _token;

    private BalloonSafeArea(BalloonBounds box, CancellationToken token)
    {
        _box = box;
        _token = token;
        var scale = Math.Min(1, 512 / Math.Max(box.Width, box.Height));
        _width = (int)Math.Ceiling(box.Width * scale);
        _height = (int)Math.Ceiling(box.Height * scale);
        _dx = box.Width / _width;
        _dy = box.Height / _height;
        _pixels = new byte[_width * _height];
        _queue = new int[_pixels.Length];
    }

    internal static BalloonBounds? Find(SKBitmap image, PageDocument page, SourceRegion source,
        double outline, CancellationToken token) => Analyze(image, page, source, outline, token)?.Frame;

    internal BalloonBounds? Frame { get; private set; }
    internal double CenterX { get; private set; }
    internal double CenterY { get; private set; }
    internal double Height { get; private set; }
    internal double UsableArea { get; private set; }
    private double[] _widths = [];

    // A line must clear both edges over its full height, including Thai marks.
    internal double WidthAt(double top, double bottom)
    {
        if (top < _box.Y || bottom > _box.Y + _box.Height || bottom <= top) return 0;
        var width = _box.Width;
        for (int y = Y(top), last = Y(bottom); y <= last; y++) width = Math.Min(width, _widths[y]);
        return width;
    }

    internal static BalloonSafeArea? Analyze(SKBitmap image, PageDocument page, SourceRegion source,
        double outline, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source.Kind != TextRegionKind.Balloon || source.Balloon is not { } box ||
            !box.IsInside(page) || !box.Contains(source.X, source.Y, source.X + source.Width, source.Y + source.Height) ||
            image.Width != page.PixelWidth || image.Height != page.PixelHeight ||
            Math.Min(box.Width, box.Height) < 16) return null;
        var area = new BalloonSafeArea(box, token);
        if (!area.Fill(image, source)) return null;
        area.ReserveNeighbours(page, source);
        // Fill already removes a 1% rim. Reserve the outline and an extra pixel here.
        var margin = Math.Max(1, Math.Min(box.Width, box.Height) * .01) + outline;
        area.Erode((int)Math.Ceiling(margin / area._dx), (int)Math.Ceiling(margin / area._dy));
        area.Measure(source);
        return area.Height > 0 ? area : null;
    }

    internal static double[]? OutlineRadii(SKBitmap image, SourceRegion source, CancellationToken token)
    {
        if (source.Balloon is not { } box || Math.Min(box.Width, box.Height) < 16 ||
            box.X < 0 || box.Y < 0 || box.X + box.Width > image.Width || box.Y + box.Height > image.Height) return null;
        var area = new BalloonSafeArea(box, token);
        if (!area.Fill(image, source)) return null;
        // Read the enclosed background before reserving neighbours or adding outline margins.
        var radius = new double[96];
        for (var i = 0; i < radius.Length; i++)
        {
            var angle = i * Math.Tau / radius.Length;
            var dx = Math.Cos(angle) * area._width / 2;
            var dy = Math.Sin(angle) * area._height / 2;
            for (var j = 1; j <= 142; j++)
            {
                var x = (int)(area._width / 2d + dx * j / 100);
                var y = (int)(area._height / 2d + dy * j / 100);
                if (x < 0 || y < 0 || x >= area._width || y >= area._height ||
                    area._pixels[y * area._width + x] == 0) break;
                radius[i] = j;
            }
        }
        return radius;
    }

    private int X(double x) => Math.Clamp((int)((x - _box.X) / _dx), 0, _width - 1);
    private int Y(double y) => Math.Clamp((int)((y - _box.Y) / _dy), 0, _height - 1);

    private bool Fill(SKBitmap image, SourceRegion source)
    {
        var counts = new int[256];
        var bgra = SkiaBuffers.BgraSpan(image);
        var rowBytes = image.RowBytes;
        for (int y = 0, i = 0; y < _height; y++)
        {
            _token.ThrowIfCancellationRequested();
            for (var x = 0; x < _width; x++, i++)
            {
                var c = SkiaBuffers.ReadPixel(image, bgra, rowBytes, (int)(_box.X + (x + .5) * _dx), (int)(_box.Y + (y + .5) * _dy));
                _pixels[i] = (byte)((77 * c.Red + 150 * c.Green + 29 * c.Blue) >> 8);
                counts[_pixels[i]]++;
            }
        }
        var background = Array.IndexOf(counts, counts.Max());
        for (var i = 0; i < _pixels.Length; i++)
            _pixels[i] = (byte)(Math.Abs(_pixels[i] - background) <= 24 ? 1 : 0);

        // Break thin connections to the outside before flooding from the lettering.
        var radius = Math.Max(1, (int)Math.Round(Math.Min(_width, _height) * .01));
        Erode(radius, radius);
        var left = X(source.X);
        var right = X(source.X + source.Width);
        var top = Y(source.Y);
        var bottom = Y(source.Y + source.Height);
        // The nearest background pixel may be inside a closed glyph. Try the other
        // components touching the OCR crop, visiting each pixel at most once.
        var found = false;
        for (var y = top; y <= bottom && !found; y++)
        for (var x = left; x <= right; x++)
        {
            var i = y * _width + x;
            if (_pixels[i] != 1) continue;
            var size = Flood(i, 1, 2);
            if (size >= _pixels.Length * .16) { found = true; break; }
            for (var k = 0; k < size; k++) _pixels[_queue[k]] = 0;
        }
        if (!found) return false;

        // Only enclosed holes (e.g. ink) are filled. Border pixels are all zero after erosion.
        for (var i = 0; i < _pixels.Length; i++)
            if (_pixels[i] != 2) _pixels[i] = 0;
        Flood(0, 0, 3);
        var covered = 0;
        for (var i = 0; i < _pixels.Length; i++)
        {
            _pixels[i] = (byte)(_pixels[i] == 3 ? 0 : 1);
            if (i % _width >= left && i % _width <= right && i / _width >= top && i / _width <= bottom)
                covered += _pixels[i];
        }
        return covered >= (right - left + 1) * (bottom - top + 1) * .65;
    }

    private int Flood(int seed, byte from, byte to)
    {
        var end = 0;
        Visit(seed);
        for (var head = 0; head < end; head++)
        {
            if ((head & 4095) == 0) _token.ThrowIfCancellationRequested();
            var i = _queue[head];
            if (i % _width != 0) Visit(i - 1);
            if (i % _width != _width - 1) Visit(i + 1);
            if (i >= _width) Visit(i - _width);
            if (i + _width < _pixels.Length) Visit(i + _width);
        }
        return end;

        void Visit(int i)
        {
            if (_pixels[i] != from) return;
            _pixels[i] = to;
            _queue[end++] = i;
        }
    }

    // Two linear passes, reusing the flood queue as scratch storage.
    private void Erode(int rx, int ry)
    {
        for (var y = 0; y < _height; y++)
        {
            var run = 0;
            for (var x = 0; x < _width; x++)
            {
                var i = y * _width + x;
                run = _pixels[i] == 0 ? 0 : run + 1;
                if (x >= rx) _queue[i - rx] = run > 2 * rx ? 1 : 0;
            }
        }
        Array.Clear(_pixels);
        for (var x = rx; x < _width - rx; x++)
        {
            var run = 0;
            for (var y = 0; y < _height; y++)
            {
                var i = y * _width + x;
                run = _queue[i] == 0 ? 0 : run + 1;
                if (run > 2 * ry) _pixels[i - ry * _width] = 1;
            }
        }
    }

    private void ReserveNeighbours(PageDocument page, SourceRegion source)
    {
        foreach (var text in page.Texts)
        {
            if (text.Id == source.TextId) continue;
            Clear(text.X - text.OutlineWidth, text.Y - text.OutlineWidth,
                text.X + text.Width + text.OutlineWidth, text.Y + text.Height + text.OutlineWidth);
        }
        foreach (var r in page.Regions)
        {
            if (r.Id == source.Id) continue;
            Clear(r.X, r.Y, r.X + r.Width, r.Y + r.Height);
            if (r.Kind != TextRegionKind.Balloon || r.Balloon is not { } other) continue;
            // Divide shared space at the midpoint of the gap, symmetrically for both speakers.
            var l = Math.Max(_box.X, other.X);
            var t = Math.Max(_box.Y, other.Y);
            var b = Math.Min(_box.Y + _box.Height, other.Y + other.Height);
            var u = Math.Min(_box.X + _box.Width, other.X + other.Width);
            if (l >= u || t >= b) continue;
            var xGap = Math.Max(r.X, source.X) - Math.Min(r.X + r.Width, source.X + source.Width);
            var yGap = Math.Max(r.Y, source.Y) - Math.Min(r.Y + r.Height, source.Y + source.Height);
            if (xGap >= yGap)
            {
                var mid = Math.Max(r.X, source.X) - xGap / 2;
                if (r.X > source.X) l = Math.Max(l, mid); else u = Math.Min(u, mid);
            }
            else
            {
                var mid = Math.Max(r.Y, source.Y) - yGap / 2;
                if (r.Y > source.Y) t = Math.Max(t, mid); else b = Math.Min(b, mid);
            }
            Clear(l, t, u, b);
        }

        void Clear(double l, double t, double u, double b)
        {
            if (u <= l || b <= t || u <= _box.X || b <= _box.Y ||
                l >= _box.X + _box.Width || t >= _box.Y + _box.Height) return;
            var start = X(l);
            var count = X(u) - start + 1;
            for (var y = Y(t); y <= Y(b); y++) Array.Clear(_pixels, y * _width + start, count);
        }
    }

    private void Measure(SourceRegion source)
    {
        var cx = X(source.X + source.Width / 2);
        var cy = Y(source.Y + source.Height / 2);
        var left = new int[_height];
        var right = new int[_height];
        for (var y = 0; y < _height; y++)
        {
            var l = cx;
            var r = cx;
            while (l >= 0 && _pixels[y * _width + l] != 0) l--;
            while (r < _width && _pixels[y * _width + r] != 0) r++;
            left[y] = l + 1;
            right[y] = r;
        }
        BalloonBounds? frame = null;
        BalloonBounds? fallbackFrame = null;
        double best = 0;
        double fallbackBest = 0;
        var start = 0;
        var end = _width;
        for (var top = cy; top >= 0; top--)
        {
            _token.ThrowIfCancellationRequested();
            start = Math.Max(start, left[top]);
            end = Math.Min(end, right[top]);
            if (end <= start) break;
            var l = start;
            var r = end;
            for (var bottom = cy; bottom < _height; bottom++)
            {
                l = Math.Max(l, left[bottom]);
                r = Math.Min(r, right[bottom]);
                if (r <= l) break;
                var w = (r - l) * _dx;
                var h = (bottom - top + 1) * _dy;
                if (w < 24 || h < 12) continue;
                // Prefer wider alternatives of comparable area for horizontal Thai.
                var score = w * w * h;
                if (score > fallbackBest)
                {
                    fallbackBest = score;
                    fallbackFrame = new(_box.X + l * _dx, _box.Y + top * _dy, w, h);
                }
                if (w < Math.Max(12, source.Width) || w * h < source.Width * source.Height * .85) continue;
                if (score <= best) continue;
                best = score;
                frame = new(_box.X + l * _dx, _box.Y + top * _dy, w, h);
            }
        }
        Frame = frame;
        if (right[cy] <= left[cy]) return;
        var anchor = frame ?? fallbackFrame;
        CenterX = anchor is null ? _box.X + (left[cy] + right[cy]) * _dx / 2 : anchor.X + anchor.Width / 2;
        _widths = new double[_height];
        for (var y = 0; y < _height; y++)
            _widths[y] = Math.Max(0, 2 * Math.Min(CenterX - (_box.X + left[y] * _dx),
                _box.X + right[y] * _dx - CenterX));
        var seedY = anchor is null ? cy : Math.Clamp(Y(anchor.Y + anchor.Height / 2), 0, _height - 1);
        if (_widths[seedY] < 12) seedY = cy;
        var scanFirst = seedY;
        var scanLast = seedY;
        while (scanFirst > 0 && _widths[scanFirst - 1] >= 12) scanFirst--;
        while (scanLast + 1 < _height && _widths[scanLast + 1] >= 12) scanLast++;
        var peak = 0.0;
        for (var y = scanFirst; y <= scanLast; y++) peak = Math.Max(peak, _widths[y]);
        var minRow = Math.Max(12, peak * 0.45);
        var first = seedY;
        var last = seedY;
        while (first > scanFirst && _widths[first - 1] >= minRow) first--;
        while (last < scanLast && _widths[last + 1] >= minRow) last++;
        CenterY = _box.Y + (first + last + 1) * _dy / 2;
        Height = (last - first + 1) * _dy;
        for (var y = first; y <= last; y++) UsableArea += _widths[y] * _dy;
    }
}

using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using SkiaSharp;

namespace Moxzk.Desktop.Cleaning;

internal static class FreeTextOutline
{
    internal const string CheckMessage = "ตรวจขอบขาวรอบข้อความลอย · อาจเหลือรอยที่ขอบมาสก์";

    // Only follow a narrow white band from masked ink to a visible change of background.
    // Never use newly admitted pixels as seeds for a second expansion.
    internal static bool Extend(SKBitmap image, CleanArea area, SourceRegion region, PageDocument page,
        byte[] mask, CancellationToken token)
    {
        if (region.Kind != TextRegionKind.FreeText || region.Balloon != null || !mask.Contains((byte)255)) return false;
        var w = area.Width;
        var h = area.Height;
        // The Clean crop already has 96 px of context. Inspect past the detector rectangle
        // without enlarging the saved patch or changing tile ownership.
        var search = new SKRectI(Math.Max(0, (int)region.X - area.X - 16), Math.Max(0, (int)region.Y - area.Y - 16),
            Math.Min(w, (int)Math.Ceiling(region.X + region.Width) - area.X + 16),
            Math.Min(h, (int)Math.Ceiling(region.Y + region.Height) - area.Y + 16));
        // The same bitmap is sampled many times around each contour.
        var light = new byte[mask.Length];
        var pixels = SkiaBuffers.BgraSpan(image);
        for (int y = search.Top; y < search.Bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = search.Left; x < search.Right; x++)
            {
                var c = SkiaBuffers.ReadPixel(image, pixels, image.RowBytes, x, y);
                if (c.Alpha == 255) light[y * w + x] = Math.Min(c.Red, Math.Min(c.Green, c.Blue));
            }
        }
        int Light(int i) => light[i];
        var added = new HashSet<int>();
        int? covered = null;
        var neighbours = page.Regions.Where(r => r.Id != region.Id && r.X < search.Right + area.X &&
            r.X + r.Width > search.Left + area.X && r.Y < search.Bottom + area.Y && r.Y + r.Height > search.Top + area.Y).ToArray();
        foreach (var component in DetachedTextTail.ReadComponents(image, mask, search, token))
        {
            var b = component.Bounds;
            if (component.Pixels.Count < 24 || component.MaskedPixels != component.Pixels.Count ||
                b.Left == search.Left || b.Top == search.Top || b.Right == search.Right || b.Bottom == search.Bottom || Math.Max(b.Width, b.Height) > 180) continue;
            var candidates = new HashSet<int>();
            int boundary = 0, bands = 0, black = 0;
            foreach (var index in component.Pixels)
            {
                int p = (search.Top + index / search.Width) * w + search.Left + index % search.Width;
                int x = p % w, y = p / w;
                if (Light(p) > 130) continue;
                if (Light(p) < 65) black++;
                Scan(1, w - x); Scan(-1, x + 1); Scan(w, h - y); Scan(-w, y + 1);

                void Scan(int step, int remaining)
                {
                    if (Light(p + step) < 150) return;
                    boundary++;
                    // Skip at most one antialiased pixel. A white run without a darker
                    // far edge is probably paper, not a bounded outline.
                    int d = Light(p + step) >= 235 ? 1 : 2;
                    int start = d;
                    while (d < remaining && d <= 10 && Light(p + step * d) >= 235) d++;
                    if (d - start < 2 || d > 10 || d + 2 >= remaining ||
                        Light(p + step * d) >= 235 || Light(p + step * (d + 1)) > 218 || Light(p + step * (d + 2)) > 218) return;
                    bands++;
                    for (int j = start; j < d; j++)
                    {
                        var q = p + step * j;
                        candidates.Add(q);
                    }
                }
            }
            if (bands < 12 || bands * 2 < boundary || black * 2 < component.Pixels.Count) continue;
            var missed = candidates.Count(p => mask[p] == 0);
            if (missed == 0) continue;
            // A few isolated tips or a sparse detection cannot establish the whole glyph.
            // Keep the original suggestion intact and let the existing review flow flag it.
            if (missed < 12 || (covered ??= mask.Count(v => v != 0)) < region.Width * region.Height * .10) return true;
            // Cover the antialiased fringe only near confirmed white bands. Stop at
            // dark artwork and never extend into another source region.
            foreach (var seed in candidates)
            {
                token.ThrowIfCancellationRequested();
                int sx = seed % w, sy = seed / w;
                for (int yy = Math.Max(0, sy - 4); yy <= Math.Min(h - 1, sy + 4); yy++)
                for (int xx = Math.Max(0, sx - 4); xx <= Math.Min(w - 1, sx + 4); xx++)
                {
                    int p = yy * w + xx;
                    if (mask[p] != 0 || added.Contains(p) || Light(p) < 160) continue;
                    int distance = Math.Max(Math.Abs(xx - sx), Math.Abs(yy - sy));
                    bool blocked = false;
                    for (int k = 1; k < distance; k++)
                    {
                        int xMid = sx + (xx - sx) * k / distance;
                        int yMid = sy + (yy - sy) * k / distance;
                        if (Light(yMid * w + xMid) < 160) { blocked = true; break; }
                    }
                    if (blocked) continue;
                    double x = area.X + xx + .5, y = area.Y + yy + .5;
                    if (neighbours.Any(r => x >= r.X && x < r.X + r.Width &&
                        y >= r.Y && y < r.Y + r.Height)) continue;
                    added.Add(p);
                }
            }
        }
        foreach (var p in added) mask[p] = 255;
        return false;
    }
}

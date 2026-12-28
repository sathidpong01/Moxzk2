using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using SkiaSharp;

namespace Moxzk.Desktop.Cleaning;

internal static class CleanResidue
{
    internal const string Message = "อาจมีคราบข้อความ";
    internal const string Empty = "ไม่พบมาสก์ข้อความ · ตรวจกรอบหรือระบายมาสก์เอง";
    internal const string Protected = "มาสก์ว่างหลังป้องกันเส้นภาพหรือกรอบข้างเคียง · ตรวจมาสก์เอง";

    internal static bool Check(CleanArea area, SourceRegion region, byte[] expected, CleanResult result,
        CancellationToken token) => ResidualInk.Inspect(area, region, result, token, null, false, expected).Residue;

    // Seed with the original suggestion. Refine can protect the entire dark outline of white kana.
    // Trace through unmasked pixels to reject panel lines, but count only owned, masked pixels.
    internal static bool Remains(CleanArea area, SourceRegion region, byte[] expected,
        SKBitmap before, SKBitmap after, CancellationToken token, LocalClean.CleanTileBounds? tile = null)
    {
        int w = area.Width, h = area.Height;
        if (expected.Length != w * h || before.Width != w || before.Height != h || after.Width != w || after.Height != h ||
            before.ColorType != SKColorType.Bgra8888 || after.ColorType != SKColorType.Bgra8888) return false;
        int left = Math.Max(0, (int)region.X - area.X), top = Math.Max(0, (int)region.Y - area.Y);
        int right = Math.Min(w, (int)Math.Ceiling(region.X + region.Width) - area.X);
        int bottom = Math.Min(h, (int)Math.Ceiling(region.Y + region.Height) - area.Y);
        bool Owned(int x, int y) => tile is not { } t ||
            (x + area.X >= t.X && x + area.X < t.X + t.Width && y + area.Y >= t.Y && y + area.Y < t.Y + t.Height);
        bool checkFringe = region.Kind == TextRegionKind.FreeText && region.Balloon is null;
        var rim = checkFringe ? new byte[w * h] : null;
        var original = Contrast(before);
        var clean = Contrast(after);
        var seen = new bool[w * h];
        var queue = new Queue<int>();
        int evidence = 0;
        int minX = right, maxX = left, minY = bottom, maxY = top;
        for (int y = top; y < bottom; y++)
        for (int x = left; x < right; x++)
        {
            int seed = y * w + x;
            var ink = original[seed];
            if (x == left) token.ThrowIfCancellationRequested();
            if (expected[seed] == 0 || !Owned(x, y)) continue;
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            if (ink == 0 || seen[seed]) continue;
            int x0 = x, x1 = x, y0 = y, y1 = y, supported = 0, retained = 0, fringe = 0, size = 0;
            seen[seed] = true;
            queue.Enqueue(seed);
            void Visit(int i)
            {
                if (seen[i] || original[i] != ink) return;
                seen[i] = true;
                queue.Enqueue(i);
            }
            while (queue.TryDequeue(out int i))
            {
                if ((size++ & 4095) == 0) token.ThrowIfCancellationRequested();
                int u = i % w, v = i / w;
                x0 = Math.Min(x0, u); x1 = Math.Max(x1, u);
                y0 = Math.Min(y0, v); y1 = Math.Max(y1, v);
                if (u > 0) Visit(i - 1);
                if (u < w - 1) Visit(i + 1);
                if (v > 0) Visit(i - w);
                if (v < h - 1) Visit(i + w);
                if (expected[i] == 0 || !Owned(u, v) || u < left || u >= right || v < top || v >= bottom) continue;
                supported++;
                if (clean[i] != ink) continue;
                if (checkFringe && size <= 160 * 160 && ink == 1 && supported <= 64 && (WhiteRim(i, 1, right - u) || WhiteRim(i, -1, u - left + 1) ||
                    WhiteRim(i, w, bottom - v) || WhiteRim(i, -w, v - top + 1))) fringe++;
                if (Bounded(i, 1, u, w, ink) || Bounded(i, w, v, h, ink)) retained++;
            }
            // Reject halftone dots, solid fields and strokes continuing into the artwork.
            int dx = x1 - x0 + 1, dy = y1 - y0 + 1;
            if (x0 < left - 12 || x1 >= right + 12 || y0 < top - 12 || y1 >= bottom + 12 ||
                Math.Min(dx, dy) < 6 || Math.Max(dx, dy) > 160 || Math.Max(dx, dy) > 6 * Math.Min(dx, dy) ||
                size * 10 > dx * dy * 7) continue;
            // A mask can graze only the tip of a large outlined glyph. Require a surviving
            // white rim fading back to the background within the same mask, not just black ink.
            if (supported <= 64 && fringe >= 8 && size >= 120 && supported * 4 < size && fringe * 2 >= supported) return true;
            if (supported < 20 || retained < 14 || retained * 5 < supported) continue;
            evidence += retained;
            if (evidence >= 60) return true;
        }
        // A tiny mask can remove only one stroke. Check adjacent ink for a surviving
        // white outline on BOTH sides. This is review evidence only, never a larger mask.
        if (!checkFringe) return false;
        const int reach = 12;
        if (maxX <= minX || maxY <= minY ||
            (maxX - minX + 1) * (maxY - minY + 1) * 4 > (right - left) * (bottom - top)) return false;
        int outlined = 0;
        for (int y = Math.Max(top, minY - reach); y < Math.Min(bottom, maxY + reach + 1); y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = Math.Max(left, minX - reach); x < Math.Min(right, maxX + reach + 1); x++)
            {
                int i = y * w + x;
                if (!Owned(x, y) || expected[i] != 0 || original[i] != 1 || clean[i] != 1) continue;
                if (!(WhiteRim(i, 1, right - x, false) && WhiteRim(i, -1, x - left + 1, false) ||
                      WhiteRim(i, w, bottom - y, false) && WhiteRim(i, -w, y - top + 1, false))) continue;
                for (int row = Math.Max(minY, y - reach); row <= Math.Min(maxY, y + reach); row++)
                {
                    int start = Math.Max(minX, x - reach), end = Math.Min(maxX, x + reach);
                    if (!expected.AsSpan(row * w + start, end - start + 1).Contains((byte)255)) continue;
                    if (++outlined >= 8) return true;
                    break;
                }
            }
        }
        return false;

        bool WhiteRim(int i, int step, int available, bool masked = true)
        {
            int white = 0;
            for (int n = 1; n < Math.Min(available, 15); n++)
            {
                i += step;
                if ((masked && expected[i] == 0) || !Owned(i % w, i / w)) break;
                if (rim![i] == 2) white++;
                else if (white >= 2 && rim[i] == 4) return true;
                else if (white == 0 && n >= 6) break;
                else if (white == 1) white = 0;
            }
            return false;
        }

        bool Bounded(int i, int step, int pos, int length, byte ink)
        {
            int a = 1, b = 1, edge = 3 - ink;
            while (a <= pos && a <= 16 && (original[i - a * step] != edge || clean[i - a * step] != edge)) a++;
            while (b < length - pos && a + b <= 18 && (original[i + b * step] != edge || clean[i + b * step] != edge)) b++;
            return a <= pos && a <= 16 && b < length - pos && a + b <= 18;
        }

        byte[] Contrast(SKBitmap bitmap)
        {
            var map = new byte[w * h];
            var pixels = SkiaBuffers.BgraSpan(bitmap);
            for (int row = 0; row < h; row++)
            {
                token.ThrowIfCancellationRequested();
                for (int col = 0; col < w; col++)
                {
                    int i = row * bitmap.RowBytes + 4 * col;
                    int luma = (pixels[i] + 2 * pixels[i + 1] + pixels[i + 2]) / 4;
                    // OR the two classifications. Only matching white (2) or background (4) survives unchanged.
                    if (rim != null)
                        rim[row * w + col] |= luma >= 245 ? (byte)2 : luma >= 235 ? (byte)1 : (byte)4;
                    map[row * w + col] = luma < 90 ? (byte)1 : luma > 210 ? (byte)2 : (byte)0;
                }
            }
            return map;
        }
    }
}

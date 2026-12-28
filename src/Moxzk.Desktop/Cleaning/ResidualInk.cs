using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using SkiaSharp;

namespace Moxzk.Desktop.Cleaning;

internal static class ResidualInk
{
    // Work on original connected strokes. A mask can cut a single stroke in half.
    internal static void Refine(CleanArea area, SourceRegion region, PageDocument page, byte[] mask, CancellationToken token)
    {
        using var source = SkiaBuffers.DecodeBitmap(area.Image) ?? throw new CleanException("เปิดภาพตรวจมาสก์ไม่ได้");
        Refine(source, area, region, page, mask, token);
    }

    internal static void Refine(SKBitmap source, CleanArea area, SourceRegion region, PageDocument page, byte[] mask, CancellationToken token)
    {
        var srcBgra = SkiaBuffers.BgraSpan(source);
        var srcRow = source.RowBytes;
        var w = area.Width;
        var h = area.Height;
        int Left(SourceRegion r) => Math.Clamp((int)r.X - area.X, 0, w);
        int Top(SourceRegion r) => Math.Clamp((int)r.Y - area.Y, 0, h);
        int Right(SourceRegion r) => Math.Clamp((int)Math.Ceiling(r.X + r.Width) - area.X, 0, w);
        int Bottom(SourceRegion r) => Math.Clamp((int)Math.Ceiling(r.Y + r.Height) - area.Y, 0, h);
        var left = Left(region);
        var right = Right(region);
        var top = Top(region);
        var bottom = Bottom(region);
        if (region.Kind is TextRegionKind.Balloon or TextRegionKind.Aside or TextRegionKind.FreeText &&
            mask.Any(v => v != 0))
        {
            var white = 0;
            for (var y = top; y < bottom; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = left; x < right; x++)
                {
                    var c = SkiaBuffers.ReadPixel(source, srcBgra, srcRow, x, y);
                    if (White(c)) white++;
                }
            }
            if (white > (right - left) * (bottom - top) * .60)
            {
                var dots = new List<(int X, int Y, int Radius, bool Covered)>();
                var search = new SKRectI(left, top, right, bottom);
                var components = DetachedTextTail.ReadComponents(source, mask, search, token);
                var japanese = region.Source.Any(c => c is >= 'ぁ' and <= 'ヿ');
                var dash = region.Source.TrimEnd().EndsWith('ー') || region.Source.IndexOfAny(['—', '–', '―']) >= 0;
                foreach (var component in components)
                {
                    var points = component.Pixels;
                    var covered = component.MaskedPixels;
                    var box = component.Bounds;
                    int x0 = box.Left, y = box.Top, x1 = box.Right - 1, y1 = box.Bottom - 1;
                    int width = box.Width, height = box.Height;
                    if (width <= 12 && height <= 12 && Math.Abs(width - height) <= 2 && points.Count >= 3 &&
                        points.Count >= width * height * .5)
                        dots.Add(((x0 + x1) / 2, (y + y1) / 2, (Math.Max(width, height) + 1) / 2, covered > 0));
                    if (x0 <= left + 1 || y <= top + 1 || x1 >= right - 2 || y1 >= bottom - 2) continue;
                    if (region.Kind != TextRegionKind.Balloon || covered == points.Count) continue;
                    // A thin terminal dash may almost touch the preceding kana at its top.
                    if (dash && width <= 4 && height >= Math.Max(10, width * 5) && height < search.Height * .6 &&
                        covered >= points.Count * .20 && points.Count >= height * width * .65 &&
                        WhiteBorder(source, srcBgra, srcRow, x0, y + 2, x1, y1, openTop: true))
                    {
                        foreach (var p in points) Grow(left + p % search.Width, top + p / search.Width, 1);
                        continue;
                    }
                    if (covered == 0)
                    {
                        // Small aligned ruby kana beside a masked Japanese column, surrounded by white.
                        if (!japanese || components.Count > 512 || width is < 3 or > 11 || height is < 3 or > 12 ||
                            points.Count < 6 || height > search.Height / 6 || width > search.Width / 5) continue;
                        bool paired = components.Any(c => c != component && Math.Abs(c.CenterX - box.MidX) <= 2 &&
                            Math.Abs(c.Bounds.MidY - box.MidY) >= height && Math.Abs(c.Bounds.MidY - box.MidY) <= height * 2 &&
                            Math.Abs(c.Bounds.Width - width) <= 2 && Math.Abs(c.Bounds.Height - height) <= 2);
                        bool beside = components.Any(c => c.MaskedPixels >= c.Pixels.Count * .6 &&
                            c.Bounds.Height >= height * 1.5 && c.Bounds.Right <= x0 && c.Bounds.Right >= x0 - width &&
                            c.Bounds.Top <= box.MidY && c.Bounds.Bottom >= box.MidY);
                        if (paired && beside && WhiteBorder(source, srcBgra, srcRow, x0, y, x1, y1))
                            foreach (var p in points) Grow(left + p % search.Width, top + p / search.Width, 1);
                        continue;
                    }
                    bool partialGlyph = covered >= points.Count * .45 && width <= 80 && height <= 80;
                    bool extension = height >= width * 4 && width is >= 4 and <= 24 &&
                        covered >= points.Count * .20 && region.Source.IndexOfAny(['!', '！', '～', '~', '…']) >= 0 &&
                        width * height > points.Count * 1.4;
                    if (!(partialGlyph || extension) || !WhiteBorder(source, srcBgra, srcRow, x0, y, x1, y1)) continue;
                    foreach (var p in points) Grow(left + p % search.Width, top + p / search.Width, 1);
                }
                // Require a regular triplet with evidence that the mask already recognized two dots.
                if (dots.Count <= 64)
                foreach (bool horizontal in new[] { false, true })
                foreach (var a in dots.Where(p => p.Covered))
                foreach (var b in dots.Where(p => p.Covered))
                foreach (var c in dots.Where(p => !p.Covered))
                {
                    int gap = horizontal ? b.X - a.X : b.Y - a.Y;
                    if (gap < a.Radius * 2 + 1 || gap > 44 ||
                        Math.Abs(horizontal ? b.Y - a.Y : b.X - a.X) > 2 ||
                        Math.Abs(horizontal ? c.Y - b.Y : c.X - b.X) > 2 ||
                        Math.Abs((horizontal ? c.X - b.X : c.Y - b.Y) - gap) > Math.Max(2, gap / 5) ||
                        Math.Abs(a.Radius - c.Radius) > 1 || Math.Abs(b.Radius - c.Radius) > 1) continue;
                    var radius = c.Radius;
                    if (WhiteBorder(source, srcBgra, srcRow, c.X - radius, c.Y - radius, c.X + radius, c.Y + radius))
                        Grow(c.X, c.Y, radius + 1);
                }
            }
        }
        void Grow(int x, int y, int n)
        {
            for (int j = Math.Max(top, y - n); j <= Math.Min(bottom - 1, y + n); j++)
            for (int k = Math.Max(left, x - n); k <= Math.Min(right - 1, x + n); k++)
                mask[j * w + k] = 255;
        }
        // Protect true continuous drawing/panel lines extending >16px outside Aside/FreeText bounds
        // by clearing mask pixels within 2px of those lines so LaMa keeps the panel lines intact.
        if (region.Kind is TextRegionKind.Aside or TextRegionKind.FreeText && mask.Any(v => v != 0))
        {
            foreach (var crossing in DetachedTextTail.ReadCrossingComponents(source, region, area.X, area.Y, token))
            {
                if (crossing.Component.Pixels.Count < 16) continue;
                var b = crossing.Component.Bounds;
                // Distinguish thin/elongated panel lines or large connected artwork from small isolated marks.
                var span = Math.Max(b.Width, b.Height);
                var thin = Math.Min(b.Width, b.Height);
                var isPanelOrArtLine = span >= 28 && (thin <= 14 || crossing.Component.Pixels.Count >= 120);
                if (!isPanelOrArtLine) continue;
                foreach (var pt in crossing.InsidePoints)
                {
                    token.ThrowIfCancellationRequested();
                    var y0 = Math.Max(0, pt.Y - 2);
                    var y1 = Math.Min(h - 1, pt.Y + 2);
                    var x0 = Math.Max(0, pt.X - 2);
                    var x1 = Math.Min(w - 1, pt.X + 2);
                    for (var y = y0; y <= y1; y++)
                        Array.Clear(mask, y * w + x0, x1 - x0 + 1);
                }
            }
        }
        foreach (var r in page.Regions.Where(r => r.Id != region.Id &&
            (r.Kind == TextRegionKind.BackgroundText || !LocalClean.HasReplacement(page, r))))
            for (int y = Top(r); y < Bottom(r); y++)
                Array.Clear(mask, y * w + Left(r), Right(r) - Left(r));
    }

    internal static bool IsPaperSpeck(SKColor ink, SKColor left, SKColor right)
    {
        // Compare all channels against nearby paper. A saturated colour isn't black halftone ink.
        const int minimumContrast = 22;
        static int Paper(SKColor c) => Math.Min(c.Red, Math.Min(c.Green, c.Blue));
        var background = Math.Min(Paper(left), Paper(right));
        return ink.Alpha > 200 && left.Alpha > 240 && right.Alpha > 240 && background >= 200 &&
            Math.Max(ink.Red, Math.Max(ink.Green, ink.Blue)) <= Math.Min(189, background - minimumContrast);
    }

    private static bool HasGlyphEvidence(int erased, int paper, int pixels)
    {
        const double minimumPaper = .45, minimumExplained = .60;
        var requiredInk = Math.Clamp((int)Math.Ceiling(pixels * .01), 8, 32);
        return erased >= requiredInk && paper >= pixels * minimumPaper && paper + erased >= pixels * minimumExplained;
    }

    internal static bool Damaged(CleanArea area, SourceRegion region, CleanResult result, CancellationToken token, SKBitmap? predecodedSource = null) =>
        Inspect(area, region, result, token, predecodedSource, true, null).Damaged;

    internal static (bool Damaged, bool Residue) Inspect(CleanArea area, SourceRegion region, CleanResult result,
        CancellationToken token, SKBitmap? predecodedSource, bool checkDamage, byte[]? expected,
        LocalClean.CleanTileBounds? tile = null)
    {
        token.ThrowIfCancellationRequested();
        using var decoded = predecodedSource is null ? Decode(area.Image) : null;
        var before = predecodedSource ?? decoded!;
        using var patch = result.Preview.Length == 0 ? Decode(result.Patch.Image) : null;
        using var after = patch is null ? Decode(result.Preview) :
            LocalClean.Composite(before, patch, result.Patch.X - area.X, result.Patch.Y - area.Y);
        if (before.Width != after.Width || before.Height != after.Height)
            throw new CleanException("ขนาดภาพตรวจหลังลบไม่ตรงกับต้นฉบับ");
        if (checkDamage && Damaged(before, after, region, area.X, area.Y, token)) return (true, false);
        return (false, expected != null && CleanResidue.Remains(area, region, expected, before, after, token, tile));
    }

    private static SKBitmap Decode(ReadOnlyMemory<byte> bytes) =>
        SkiaBuffers.DecodeBitmap(bytes) ?? throw new CleanException("เปิดภาพตรวจหลังลบไม่ได้");

    // Repeated new dark streaks on a dotted field indicate a failed reconstruction.
    internal static bool Damaged(SKBitmap before, SKBitmap after, SourceRegion r, int dx, int dy, CancellationToken token)
    {
        int left = Math.Max(1, (int)r.X - dx), right = Math.Min(before.Width - 1, (int)(r.X + r.Width) - dx);
        int top = Math.Max(0, (int)r.Y - dy), bottom = Math.Min(before.Height, (int)(r.Y + r.Height) - dy);
        int specks = 0, rows = 0;
        var beforeBgra = SkiaBuffers.BgraSpan(before);
        var beforeRow = before.RowBytes;
        var afterBgra = SkiaBuffers.BgraSpan(after);
        var afterRow = after.RowBytes;
        // Gate by meaningful art-line loss (ratio and minimum erased ink) per crossing line component
        // rather than a raw >=12px border ink threshold.
        foreach (var crossing in DetachedTextTail.ReadCrossingComponents(before, r, dx, dy, token))
        {
            int insideDark = 0, lost = 0;
            foreach (var point in crossing.InsidePoints)
            {
                if (!Dark(SkiaBuffers.ReadPixel(before, beforeBgra, beforeRow, point.X, point.Y))) continue;
                insideDark++;
                if (White(SkiaBuffers.ReadPixel(after, afterBgra, afterRow, point.X, point.Y))) lost++;
            }
            if (insideDark == 0) continue;
            if (lost >= Math.Max(48, insideDark / 4) || (insideDark >= 24 && lost >= 24 && lost * 2 >= insideDark))
                return true;
        }
        for (int y = top; y < bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            int added = 0;
            for (int x = left; x < right; x++)
            {
                var pixel = SkiaBuffers.ReadPixel(before, beforeBgra, beforeRow, x, y);
                if (IsPaperSpeck(pixel,
                    SkiaBuffers.ReadPixel(before, beforeBgra, beforeRow, x - 1, y),
                    SkiaBuffers.ReadPixel(before, beforeBgra, beforeRow, x + 1, y)))
                    specks++;
                if (White(pixel) && Dark(SkiaBuffers.ReadPixel(after, afterBgra, afterRow, x, y))) added++;
            }
            if (added >= Math.Max(6, (right - left) * .12)) rows++;
        }
        return specks >= Math.Max(12, (right - left) * (bottom - top) * .01) && rows >= Math.Max(3, (bottom - top) * .06);
    }

    // A second inference can reconstruct the adjacent glyph. Resolve only pixels
    // covered by both masks where the first patch already produced flat white.
    internal static CleanResult MergeOverlap(CleanArea area, CleanResult result, CleanPatch previous, CancellationToken token)
    {
        using var prior = Decode(previous.Image);
        using var patch = Decode(result.Patch.Image);
        var priorBgra = SkiaBuffers.BgraSpan(prior);
        var priorRow = prior.RowBytes;
        var patchBgra = SkiaBuffers.WritableBgraSpan(patch);
        var patchRow = patch.RowBytes;
        var changed = false;
        int dx = area.X - previous.X, dy = area.Y - previous.Y;
        for (int y = Math.Max(0, -dy); y < Math.Min(area.Height, prior.Height - dy); y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = Math.Max(0, -dx); x < Math.Min(area.Width, prior.Width - dx); x++)
            {
                var pixel = SkiaBuffers.ReadPixel(patch, patchBgra, patchRow, x, y);
                if (pixel.Alpha != 255 || pixel == SKColors.White) continue;
                int px = x + dx, py = y + dy;
                if (!White(SkiaBuffers.ReadPixel(prior, priorBgra, priorRow, px, py)) || !WhiteBorder(prior, priorBgra, priorRow, px, py, px, py)) continue;
                SkiaBuffers.WritePixel(patch, patchBgra, patchRow, x, y, SKColors.Transparent);
                changed = true;
            }
        }
        if (!changed) return result;
        using var original = result.Preview.Length == 0 ? null : Decode(area.Image);
        if (original is not null)
        {
            using var canvas = new SKCanvas(original);
            canvas.DrawBitmap(prior, -dx, -dy);
        }
        return (original is null ? LocalClean.EncodeResult(area, patch, null) : LocalClean.CreateResult(area, original, patch)) with
            { Backend = result.Backend, FellBackToCpu = result.FellBackToCpu };
    }

    // One local pass on the new patch only. Keep connected contours and non-white artwork.
    internal static CleanResult RepairDialogue(CleanArea area, SourceRegion r, PageDocument page,
        CleanResult result, CancellationToken token, SKBitmap? predecodedSource = null)
    {
        token.ThrowIfCancellationRequested();
        if (r.Kind != TextRegionKind.Balloon) return result;
        var asciiLetters = 0;
        var nonAsciiLetters = 0;
        var cjkChars = 0;
        foreach (var ch in r.Source)
        {
            if (char.IsAsciiLetter(ch)) asciiLetters++;
            else if (ch is >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff') { cjkChars++; nonAsciiLetters++; }
            else if (char.IsLetter(ch)) nonAsciiLetters++;
        }
        var isEnglish = asciiLetters >= 3 && nonAsciiLetters == 0;
        var isCjk = cjkChars >= 2;
        if (!isEnglish && !isCjk) return result;
        var box = new SKRectI(Math.Max(0, (int)r.X - area.X), Math.Max(0, (int)r.Y - area.Y),
            Math.Min(area.Width, (int)Math.Ceiling(r.X + r.Width) - area.X),
            Math.Min(area.Height, (int)Math.Ceiling(r.Y + r.Height) - area.Y));
        if (box.Width < 12 || box.Height < 12) return result;
        using var decoded = predecodedSource is null ? Decode(area.Image) : null;
        var original = predecodedSource ?? decoded!;
        using var patch = Decode(result.Patch.Image);
        using var preview = result.Preview.Length == 0 ? LocalClean.Composite(original, patch) : Decode(result.Preview);
        if (original.Width != area.Width || original.Height != area.Height || patch.Width != area.Width ||
            patch.Height != area.Height || preview.Width != area.Width || preview.Height != area.Height ||
            result.Patch.X != area.X || result.Patch.Y != area.Y)
            throw new CleanException("ขนาดหรือพิกัดภาพซ่อมข้อความไม่ตรงกับพื้นที่ลบ");
        var previewBgra = SkiaBuffers.BgraSpan(preview);
        var previewRow = preview.RowBytes;
        int white = 0, dark = 0;
        for (int y = box.Top; y < box.Bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = box.Left; x < box.Right; x++)
            {
                var c = SkiaBuffers.ReadPixel(preview, previewBgra, previewRow, x, y);
                if (White(c)) white++;
                if (Dark(c)) dark++;
            }
        }
        if (dark < 4 || white < box.Width * box.Height * .84) return result;
        var origBgra = SkiaBuffers.BgraSpan(original);
        var origRow = original.RowBytes;
        var patchBgra = SkiaBuffers.WritableBgraSpan(patch);
        var patchRow = patch.RowBytes;
        var changed = false;
        var search = new SKRectI(Math.Max(0, box.Left - 8), Math.Max(0, box.Top - 8),
            Math.Min(area.Width, box.Right + 8), Math.Min(area.Height, box.Bottom + 8));
        var parts = DetachedTextTail.ReadComponents(preview, null, search, token);
        if (parts.Count > 128) return result;
        var borders = parts.Select(c => c.Bounds).Where(b => b.Left <= search.Left || b.Right >= search.Right ||
            b.Top <= search.Top || b.Bottom >= search.Bottom).ToArray();
        foreach (var component in parts)
        {
            token.ThrowIfCancellationRequested();
            var b = component.Bounds;
            if (b.Left <= box.Left || b.Top <= box.Top || b.Right >= box.Right ||
                b.Bottom >= box.Bottom || b.Height > box.Height * .48 || b.Width > box.Width * .55 ||
                component.Pixels.Count < 3 || borders.Any(edge => edge.Left - 3 < b.Right && edge.Right + 3 > b.Left &&
                    edge.Top - 3 < b.Bottom && edge.Bottom + 3 > b.Top)) continue;
            if (page.Regions.Any(other => other.Id != r.Id &&
                other.X < area.X + b.Right + 1 && other.X + other.Width > area.X + b.Left - 1 &&
                other.Y < area.Y + b.Bottom + 1 && other.Y + other.Height > area.Y + b.Top - 1)) continue;
            // Require evidence of removed glyphs in the same row (or column for CJK) on the original white field.
            int erased = 0, paper = 0;
            for (int y = b.Top; y < b.Bottom; y++)
            for (int x = box.Left; x < box.Right; x++)
            {
                var c = SkiaBuffers.ReadPixel(original, origBgra, origRow, x, y);
                if (White(c)) paper++;
                if (Dark(c) && White(SkiaBuffers.ReadPixel(preview, previewBgra, previewRow, x, y))) erased++;
            }
            // A thin remnant can coincide with a densely printed baseline.
            var hasRowEvidence = HasGlyphEvidence(erased, paper, box.Width * b.Height);
            var hasColumnEvidence = false;
            if (!hasRowEvidence && isCjk)
            {
                int vErased = 0, vPaper = 0;
                for (int y = box.Top; y < box.Bottom; y++)
                for (int x = b.Left; x < b.Right; x++)
                {
                    var c = SkiaBuffers.ReadPixel(original, origBgra, origRow, x, y);
                    if (White(c)) vPaper++;
                    if (Dark(c) && White(SkiaBuffers.ReadPixel(preview, previewBgra, previewRow, x, y))) vErased++;
                }
                hasColumnEvidence = HasGlyphEvidence(vErased, vPaper, b.Width * box.Height);
            }
            if (!hasRowEvidence && !hasColumnEvidence) continue;
            // Match the local paper instead of painting a white rectangle over shaded artwork.
            int samples = 0, red = 0, green = 0, blue = 0;
            for (int y = b.Top - 1; y <= b.Bottom; y++)
            for (int x = b.Left - 1; x <= b.Right; x++)
            {
                if (x >= b.Left && x < b.Right && y >= b.Top && y < b.Bottom) continue;
                var c = SkiaBuffers.ReadPixel(preview, previewBgra, previewRow, x, y);
                if (!White(c)) continue;
                red += c.Red; green += c.Green; blue += c.Blue;
                samples++;
            }
            if (samples < (b.Width + b.Height + 2) * 1.6) continue; // At least 80% paper on the perimeter.
            var fill = new SKColor((byte)(red / samples), (byte)(green / samples), (byte)(blue / samples));
            foreach (int pixel in component.Pixels)
            {
                int px = search.Left + pixel % search.Width, py = search.Top + pixel / search.Width;
                for (int y = py - 1; y <= py + 1; y++)
                for (int x = px - 1; x <= px + 1; x++)
                    SkiaBuffers.WritePixel(patch, patchBgra, patchRow, x, y, fill);
            }
            changed = true;
        }
        if (!changed) return result;
        using var check = LocalClean.Composite(original, patch);
        var checkBgra = SkiaBuffers.BgraSpan(check);
        var checkRow = check.RowBytes;
        int remaining = 0;
        for (int y = box.Top; y < box.Bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = box.Left; x < box.Right; x++)
                if (Dark(SkiaBuffers.ReadPixel(check, checkBgra, checkRow, x, y))) remaining++;
        }
        if (remaining >= dark) return result;
        return LocalClean.EncodeResult(area, patch, result.Preview.Length == 0 ? null : check) with
            { Backend = result.Backend, FellBackToCpu = result.FellBackToCpu };
    }

    internal static bool Dark(SKColor c) => c.Alpha > 200 && Math.Max(c.Red, Math.Max(c.Green, c.Blue)) < 155;
    internal static bool White(SKColor c) => c.Alpha > 240 && Math.Min(c.Red, Math.Min(c.Green, c.Blue)) > 235;

    private static bool WhiteBorder(SKBitmap image, ReadOnlySpan<byte> bgra, int rowBytes, int l, int t, int r, int b, bool openTop = false)
    {
        l -= 2; r += 2; t -= 2; b += 2;
        if (l < 0 || t < 0 || r >= image.Width || b >= image.Height) return false;
        for (int x = l; x <= r; x++)
            if ((!openTop && !White(SkiaBuffers.ReadPixel(image, bgra, rowBytes, x, t))) || !White(SkiaBuffers.ReadPixel(image, bgra, rowBytes, x, b))) return false;
        for (int y = t; y <= b; y++)
            if (!White(SkiaBuffers.ReadPixel(image, bgra, rowBytes, l, y)) || !White(SkiaBuffers.ReadPixel(image, bgra, rowBytes, r, y))) return false;
        return true;
    }
}

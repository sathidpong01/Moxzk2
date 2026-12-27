using Moxzk.Desktop.Editing;
using SkiaSharp;

namespace Moxzk.Desktop.Ocr;

// A second read is optional evidence for review. Never change the source or the Clean mask here.
internal static class OneOcrRetry
{
    internal enum Mode { Enlarge, Thin, Thicken, RemoveRules }

    internal static Mode? Select(TextRegionKind kind, int width, int height, OneOcr.Result first)
    {
        if (width < 20 || height < 20 || width > 640 || height > 640 || width * height > 120_000 ||
            first.ColumnAlternative != null || first.AverageConfidence is >= .83f) return null;
        var text = first.Text;
        if (kind == TextRegionKind.FreeText && width >= 80 && width > height &&
            text.Contains('\n') && text.Count(char.IsAsciiLetter) >= 5) return Mode.RemoveRules;
        if (kind != TextRegionKind.Balloon) return null;
        if (text.Length == 0 && width >= 40 && height <= width * 3)
            return width > height ? Mode.Thin : Mode.Enlarge;
        if (text.Any(JapaneseOcr.IsKana) && text.Any(c => c is ';' or ':' || char.IsAsciiLetter(c)))
            return Mode.Enlarge;
        if (!text.Any(char.IsAsciiLetter) || text.Any(c => c > 127)) return null;
        if (text.Contains('0') && text.Contains('O')) return Mode.Thicken;
        if (text.Any(char.IsAsciiDigit) && text.Any(c => c is '!' or '?')) return Mode.Thin;
        return null;
    }

    internal static bool Offer(Mode mode, OneOcr.Result first, OneOcr.Result second)
    {
        var s = second.Text;
        if (string.IsNullOrWhiteSpace(s) || s.Length > 20000 || s == first.Text ||
            second.AverageConfidence is not { } score || !float.IsFinite(score)) return false;
        if (first.Text.Length == 0)
            return (score >= .68f && s.Count(char.IsAsciiLetter) >= 2 && s.All(c => c < 128 && !char.IsDigit(c))) ||
                (score >= .85f && s.Count(JapaneseOcr.IsKana) >= 2 && !s.Any(char.IsAsciiLetterOrDigit));
        static string Letters(string text) => string.Concat(text.Where(char.IsAsciiLetterOrDigit));
        var original = Letters(first.Text);
        var candidate = Letters(s);
        return mode switch
        {
            Mode.RemoveRules => score >= .8f && score > first.AverageConfidence &&
                candidate.Length > original.Length && candidate.StartsWith(original, StringComparison.OrdinalIgnoreCase) &&
                s.Count(c => c == '\n') > first.Text.Count(c => c == '\n'),
            Mode.Thicken => score >= .5f && s.All(c => c < 128 && !char.IsDigit(c)) &&
                candidate.EndsWith(original.Replace('0', 'O'), StringComparison.OrdinalIgnoreCase),
            Mode.Thin => score >= .7f && score > first.AverageConfidence && s.All(c => c < 128 && !char.IsDigit(c)) &&
                s.Contains('?') && candidate == string.Concat(original.Where(char.IsAsciiLetter)),
            Mode.Enlarge => score >= .85f && score > first.AverageConfidence && s.Count(JapaneseOcr.IsKana) >= 2,
            _ => false
        };
    }

    internal static SKBitmap? Prepare(SKBitmap crop, Mode mode, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var w = crop.Width;
        var h = crop.Height;
        var pixels = crop.Pixels;
        var gray = Array.ConvertAll(pixels, c => (byte)((299 * c.Red + 587 * c.Green + 114 * c.Blue + 500) / 1000));
        if (mode == Mode.RemoveRules)
        {
            // Remove only thin strokes in long horizontal bands on the temporary copy.
            var copy = (byte[])gray.Clone();
            var removed = 0;
            for (int y = 3; y < h - 3; y++)
            {
                var start = y * w;
                int ink = 0;
                for (int i = start; i < start + w; i++) if (gray[i] < 200) ink++;
                if (ink <= .4 * w) continue;
                for (int i = start; i < start + w; i++)
                    if (gray[i] < 200 && gray[i - 3 * w] > 175 && gray[i + 3 * w] > 175)
                    {
                        copy[i] = 255;
                        removed++;
                    }
            }
            if (removed < w / 3) return null;
            gray = copy;
        }
        // Bilinear 2x at pixel centres with a 16 px white margin.
        var stride = 2 * w;
        var scaled = new byte[stride * 2 * h];
        for (int y = 0; y < 2 * h; y++)
        {
            token.ThrowIfCancellationRequested();
            int a = y / 2 * w, b = Math.Clamp(y / 2 + (y % 2 == 0 ? -1 : 1), 0, h - 1) * w;
            for (int x = 0; x < stride; x++)
            {
                int u = x / 2, v = Math.Clamp(u + (x % 2 == 0 ? -1 : 1), 0, w - 1);
                var top = (3 * gray[a + u] + gray[a + v] + 2) / 4;
                var bottom = (3 * gray[b + u] + gray[b + v] + 2) / 4;
                scaled[y * stride + x] = (byte)((3 * top + bottom + 2) / 4);
            }
        }
        var output = new SKColor[(stride + 32) * (2 * h + 32)];
        Array.Fill(output, SKColors.White);
        for (int y = 0; y < 2 * h; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = 0; x < stride; x++)
            {
                var value = scaled[y * stride + x];
                if (mode is Mode.Thin or Mode.Thicken)
                    for (int j = Math.Max(y - 1, 0); j <= Math.Min(y + 1, 2 * h - 1); j++)
                        for (int i = Math.Max(x - 1, 0); i <= Math.Min(x + 1, stride - 1); i++)
                            value = mode == Mode.Thin ? Math.Max(value, scaled[j * stride + i]) : Math.Min(value, scaled[j * stride + i]);
                output[(y + 16) * (stride + 32) + x + 16] = new SKColor(value, value, value);
            }
        }
        return new SKBitmap(stride + 32, 2 * h + 32) { Pixels = output };
    }
}

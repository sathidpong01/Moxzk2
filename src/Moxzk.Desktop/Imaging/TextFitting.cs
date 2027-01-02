using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

public static class TextFitting
{
    public const int MinimumAutomaticFontSize = 12;

    internal static TextObject CenterInSafeFrame(TextObject lettering, TextLayout layout)
    {
        // Drawing starts at the top. Keep the lower edge available for manual edits.
        var available = lettering.Height - layout.Height - DrawingOffset(lettering, layout).Y;
        var shift = Math.Max(0, available / 2);
        var centered = lettering with { Y = lettering.Y + shift, Height = lettering.Height - shift };
        return Overflows(centered, layout) ? lettering : centered;
    }

    internal static Rect? UnderlineBounds(ShapedTextRun shaped)
    {
        if (shaped.Properties.TextDecorations?.Any(d => d.Location == TextDecorationLocation.Underline) != true ||
            shaped.GlyphRun.GlyphInfos.Count == 0) return null;
        var glyphs = shaped.GlyphRun;
        var metrics = shaped.TextMetrics;
        return new Rect(glyphs.BaselineOrigin.X,
            glyphs.BaselineOrigin.Y + metrics.UnderlinePosition - metrics.UnderlineThickness / 2,
            glyphs.Bounds.Width, metrics.UnderlineThickness);
    }

    private static Rect InkBounds(TextLayout layout)
    {
        Rect? bounds = null;
        var y = 0.0;
        foreach (var line in layout.TextLines)
        {
            var shift = PageDrawing.LineBaselineShift(layout, line);
            if (line.Extent > 0)
            {
                var left = line.Start + line.OverhangLeading;
                var right = line.Start + line.WidthIncludingTrailingWhitespace - line.OverhangTrailing;
                var bottom = y + shift + line.Height + line.OverhangAfter;
                var ink = new Rect(left, bottom - line.Extent, Math.Max(0, right - left), line.Extent);
                bounds = bounds?.Union(ink) ?? ink;
            }
            // TextLine ink metrics exclude decorations; fitting must also contain native underline strokes.
            var x = line.Start;
            foreach (var run in line.TextRuns.OfType<DrawableTextRun>())
            {
                if (run is ShapedTextRun shaped && UnderlineBounds(shaped) is { } underline)
                {
                    var stroke = underline.Translate(new Vector(x, y + shift + line.Baseline - shaped.Baseline));
                    bounds = bounds?.Union(stroke) ?? stroke;
                }
                x += run.Size.Width;
            }
            y += line.Height;
        }
        return bounds ?? default;
    }

    public static Vector DrawingOffset(TextObject text, TextLayout layout)
    {
        var ink = InkBounds(layout);
        var x = ink.Left < 0 ? -ink.Left : ink.Right > text.Width ? text.Width - ink.Right : 0;
        return new(x, Math.Max(0, -ink.Top));
    }

    internal static bool Overflows(TextObject text, TextLayout layout)
    {
        if (string.IsNullOrWhiteSpace(text.Text)) return false;
        var ink = InkBounds(layout);
        return Math.Max(layout.Height, ink.Bottom) + Math.Max(0, -ink.Top) > text.Height + .001 ||
            layout.Width > text.Width + .001 || ink.Width > text.Width + .001 || layout.TextLines.Any(line => line.HasOverflowed);
    }

    public static bool Overflows(TextObject text)
    {
        using var layout = PageDrawing.CreateTextLayout(text);
        return Overflows(text, layout);
    }

    internal static Rect PageInkBounds(TextObject text, TextLayout layout)
    {
        var offset = DrawingOffset(text, layout) + new Vector(text.X, text.Y);
        return InkBounds(layout).Translate(offset).Inflate(text.OutlineWidth).TransformToAABB(text.Rotation());
    }

    internal static bool Overflows(PageDocument page, TextObject text, TextLayout layout, BalloonSafeArea? safe = null)
    {
        if (Overflows(text, layout)) return true;
        if (text.Angle.GetValueOrDefault() == 0 || string.IsNullOrWhiteSpace(text.Text)) return false;
        var region = page.Regions.FirstOrDefault(r => r.TextId == text.Id);
        // Include overhangs, tone marks and underline before transforming into page coordinates.
        var ink = PageInkBounds(text, layout);
        if (ink.Left < 0 || ink.Top < 0 || ink.Right > page.PixelWidth || ink.Bottom > page.PixelHeight) return true;
        if (region?.Balloon is { } box && !box.Contains(ink.Left, ink.Top, ink.Right, ink.Bottom)) return true;
        if (safe == null) return false;
        var half = safe.WidthAt(ink.Top, ink.Bottom) / 2;
        return ink.Left < safe.CenterX - half || ink.Right > safe.CenterX + half;
    }

    internal static bool Overflows(PageDocument page, TextObject text)
    {
        using var layout = PageDrawing.CreateTextLayout(text);
        return Overflows(page, text, layout);
    }

    internal static double? FontSizeToFit(PageDocument page, TextObject text, CancellationToken token = default)
    {
        if (text.Angle.GetValueOrDefault() == 0) return FontSizeToFit(text);
        BalloonSafeArea? safe = null;
        if (page.Regions.FirstOrDefault(r => r.TextId == text.Id) is { Kind: TextRegionKind.Balloon, Balloon: not null } region)
        {
            using var source = SkiaBuffers.DecodeBitmap(page.Artwork);
            if (source == null || (safe = BalloonSafeArea.Analyze(source, page, region, 0, token)) == null) return null;
        }
        return FindSize(text, candidate =>
        {
            token.ThrowIfCancellationRequested();
            using var layout = PageDrawing.CreateTextLayout(candidate);
            return Overflows(page, candidate, layout, safe);
        });
    }

    public static double? FontSizeToFit(TextObject text) => FindSize(text, Overflows);

    private static double? FindSize(TextObject text, Func<TextObject, bool> exceeds)
    {
        if (!exceeds(text)) return text.FontSize;
        var minimum = Math.Min(MinimumAutomaticFontSize, text.FontSize);
        // Font hinting/wrapping can overflow at the minimum while a larger candidate still fits.
        double? fit = exceeds(text with { FontSize = minimum }) ? null : minimum;
        var low = (int)Math.Ceiling(minimum);
        var high = (int)Math.Floor(text.FontSize);
        while (low <= high)
        {
            var size = low + (high - low) / 2;
            if (exceeds(text with { FontSize = size })) high = size - 1;
            else { fit = size; low = size + 1; }
        }
        return fit;
    }

    public static (PageDocument Page, TextObject Text)? FirstOverflow(IEnumerable<PageDocument> pages)
    {
        foreach (var page in pages)
        foreach (var text in page.Texts)
            if (Overflows(page, text)) return (page, text);
        return null;
    }
}

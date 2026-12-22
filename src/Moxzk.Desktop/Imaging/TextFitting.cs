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
            if (line.Extent > 0)
            {
                var left = line.Start + line.OverhangLeading;
                var right = line.Start + line.WidthIncludingTrailingWhitespace - line.OverhangTrailing;
                var bottom = y + line.Height + line.OverhangAfter;
                var ink = new Rect(left, bottom - line.Extent, Math.Max(0, right - left), line.Extent);
                bounds = bounds?.Union(ink) ?? ink;
            }
            // TextLine ink metrics exclude decorations; fitting must also contain native underline strokes.
            var x = line.Start;
            foreach (var run in line.TextRuns.OfType<DrawableTextRun>())
            {
                if (run is ShapedTextRun shaped && UnderlineBounds(shaped) is { } underline)
                {
                    var stroke = underline.Translate(new Vector(x, y + line.Baseline - shaped.Baseline));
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

    public static double? FontSizeToFit(TextObject text)
    {
        if (!Overflows(text)) return text.FontSize;
        var minimum = Math.Min(MinimumAutomaticFontSize, text.FontSize);
        // Font hinting/wrapping can overflow at the minimum while a larger candidate still fits.
        double? fit = Overflows(text with { FontSize = minimum }) ? null : minimum;
        var low = (int)Math.Ceiling(minimum);
        var high = (int)Math.Floor(text.FontSize);
        while (low <= high)
        {
            var size = low + (high - low) / 2;
            if (Overflows(text with { FontSize = size })) high = size - 1;
            else { fit = size; low = size + 1; }
        }
        return fit;
    }

    public static (PageDocument Page, TextObject Text)? FirstOverflow(IEnumerable<PageDocument> pages)
    {
        foreach (var page in pages)
        foreach (var text in page.Texts)
            if (Overflows(text)) return (page, text);
        return null;
    }
}

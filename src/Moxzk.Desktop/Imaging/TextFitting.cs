using Avalonia;
using Avalonia.Media.TextFormatting;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

public static class TextFitting
{
    public const int MinimumAutomaticFontSize = 12;

    private static Rect InkBounds(TextLayout layout)
    {
        Rect? bounds = null;
        var y = 0.0;
        foreach (var line in layout.TextLines)
        {
            if (line.Extent > 0)
            {
                var left = line.Start - line.OverhangLeading;
                var right = line.Start + line.Width - line.OverhangTrailing;
                var bottom = y + line.Height + line.OverhangAfter;
                var ink = new Rect(left, bottom - line.Extent, Math.Max(0, right - left), line.Extent);
                bounds = bounds?.Union(ink) ?? ink;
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
        if (Overflows(text with { FontSize = minimum })) return null;
        var fit = minimum;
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

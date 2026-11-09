using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

internal static class LetteringOutline
{
    private static readonly ConditionalWeakTable<TextLayout, Geometry> Shapes = new();
    private static readonly ConditionalWeakTable<TextLayout, ConcurrentDictionary<double, Geometry>> Outlines = new();

    public static Geometry Expanded(TextObject text, TextLayout layout) => Outlines.GetValue(layout, _ => new())
        .GetOrAdd(text.OutlineWidth, width => Expand(Shape(layout), width));

    public static Geometry Shape(TextLayout layout) => Shapes.GetValue(layout, Build);

    private static Geometry Expand(Geometry shape, double width)
    {
        // A single thick curve stroke can self-intersect around small dots/marks; grow and union solid contours instead.
        for (var grown = 0.0; grown < width;)
        {
            var step = Math.Min(Math.Max(1, grown), width - grown);
            var edge = new Pen(Brushes.Black, step * 2, lineJoin: PenLineJoin.Round);
            shape = new CombinedGeometry(GeometryCombineMode.Union, shape, shape.GetWidenedGeometry(edge));
            grown += step;
        }
        _ = shape.Bounds;
        return shape;
    }

    private static Geometry Build(TextLayout layout)
    {
        var geometry = new GeometryGroup { FillRule = FillRule.NonZero };
        var y = 0.0;
        foreach (var line in layout.TextLines)
        {
            var x = line.Start;
            foreach (var run in line.TextRuns.OfType<DrawableTextRun>())
            {
                if (run is ShapedTextRun shaped && shaped.GlyphRun.GlyphInfos.Count > 0)
                {
                    var glyphs = shaped.GlyphRun;
                    var origin = new Point(x, y + line.Baseline - shaped.Baseline);
                    var advance = 0.0;
                    foreach (var info in glyphs.GlyphInfos)
                    {
                        // Avalonia 12.1.5 BuildGeometry omits glyph offsets; retain Thai mark placement explicitly.
                        using var single = new GlyphRun(glyphs.GlyphTypeface, glyphs.FontRenderingEmSize,
                            ReadOnlyMemory<char>.Empty, new ushort[] { info.GlyphIndex },
                            glyphs.BaselineOrigin + new Vector(advance + info.GlyphOffset.X, info.GlyphOffset.Y));
                        var shape = single.BuildGeometry();
                        shape.Transform = new TranslateTransform(origin.X, origin.Y);
                        geometry.Children.Add(shape);
                        advance += info.GlyphAdvance;
                    }
                    if (TextFitting.UnderlineBounds(shaped) is { } underline)
                        geometry.Children.Add(new RectangleGeometry(underline.Translate(new Vector(origin.X, origin.Y))));
                }
                x += run.Size.Width;
            }
            y += line.Height;
        }
        return geometry;
    }
}

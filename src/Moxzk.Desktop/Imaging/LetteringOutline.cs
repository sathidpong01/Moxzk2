using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

internal static class LetteringOutline
{
    private static readonly ConditionalWeakTable<TextLayout, GeometryGroup> Shapes = new();
    private static readonly ConditionalWeakTable<TextLayout, ConcurrentDictionary<double, Geometry>> Outlines = new();

    public static Geometry Expanded(TextObject text, TextLayout layout, CancellationToken cancellationToken = default) =>
        Outlines.GetValue(layout, _ => new()).GetOrAdd(text.OutlineWidth, width =>
        {
            var shape = Shape(layout);
            if (shape.Children.Count <= 1) return Expand(shape, width, cancellationToken);
            var lines = shape.Children.Select(line => Expand(line, width, cancellationToken)).ToArray();
            return Merge(lines, cancellationToken);
        });

    public static GeometryGroup Shape(TextLayout layout) => Shapes.GetValue(layout, Build);

    private static Geometry Merge(ReadOnlySpan<Geometry> parts, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (parts.Length == 1) return parts[0];
        var middle = parts.Length / 2;
        var merged = new CombinedGeometry(GeometryCombineMode.Union, Merge(parts[..middle], cancellationToken), Merge(parts[middle..], cancellationToken));
        // Realize each native path before passing it to the drawing context.
        _ = merged.Bounds;
        return merged;
    }

    private static Geometry Expand(Geometry shape, double width, CancellationToken cancellationToken)
    {
        // A single thick curve stroke can self-intersect around small dots/marks; grow and union solid contours instead.
        for (var grown = 0.0; grown < width;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var step = Math.Min(Math.Max(1, grown), width - grown);
            var edge = new Pen(Brushes.Black, step * 2, lineJoin: PenLineJoin.Round);
            shape = new CombinedGeometry(GeometryCombineMode.Union, shape, shape.GetWidenedGeometry(edge));
            grown += step;
        }
        _ = shape.Bounds;
        return shape;
    }

    private static GeometryGroup Build(TextLayout layout)
    {
        var geometry = new GeometryGroup { FillRule = FillRule.NonZero };
        var y = 0.0;
        foreach (var line in layout.TextLines)
        {
            var lineGeometry = new GeometryGroup { FillRule = FillRule.NonZero };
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
                        lineGeometry.Children.Add(shape);
                        advance += info.GlyphAdvance;
                    }
                    if (TextFitting.UnderlineBounds(shaped) is { } underline)
                        lineGeometry.Children.Add(new RectangleGeometry(underline.Translate(new Vector(origin.X, origin.Y))));
                }
                x += run.Size.Width;
            }
            if (lineGeometry.Children.Count > 0) geometry.Children.Add(lineGeometry);
            y += line.Height;
        }
        return geometry;
    }
}

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using SkiaSharp;

namespace Moxzk.Desktop.Imaging;

internal static class LetteringOutline
{
    private const int ConicQuadPow2 = 2;
    private const byte VerbMove = 0;
    private const byte VerbLine = 1;
    private const byte VerbQuad = 2;
    private const byte VerbCubic = 3;
    private const byte VerbClose = 4;

    internal readonly record struct GlyphSpec(ushort GlyphIndex, float X, float Y);

    internal readonly record struct RunSpec(
        GlyphTypeface GlyphTypeface,
        float EmSize,
        FontSimulations Simulations,
        GlyphSpec[] Glyphs,
        SKRect? Underline);

    internal readonly record struct LineSpec(RunSpec[] Runs);

    internal readonly record struct OutlineSource(LineSpec[] Lines)
    {
        public bool IsEmpty => Lines is null || Lines.Length == 0;
    }

    internal readonly record struct OutlinePathData(FillRule FillRule, byte[] Verbs, SKPoint[] Points)
    {
        public bool IsEmpty => Verbs is null || Verbs.Length == 0;
    }

    internal readonly record struct PreparedOutlineData(OutlinePathData Path, bool CoversPage = false);

    private static readonly ConditionalWeakTable<IPlatformTypeface, Lazy<SKTypeface>> Typefaces = new();
    private static readonly ConditionalWeakTable<TextLayout, OutlineSourceBox> Sources = new();
    private static readonly ConditionalWeakTable<TextLayout, GeometryGroup> Shapes = new();
    private static readonly ConditionalWeakTable<TextLayout, ConcurrentDictionary<double, Geometry?>> Outlines = new();

    private sealed class OutlineSourceBox(OutlineSource source)
    {
        public OutlineSource Source { get; } = source;
    }

    public static OutlineSource CaptureSource(TextLayout layout) =>
        Sources.GetValue(layout, static value => new OutlineSourceBox(BuildSource(value))).Source;

    public static GeometryGroup Shape(TextLayout layout) => Shapes.GetValue(layout, BuildShape);

    public static Geometry? TryExpanded(double width, TextLayout layout, CancellationToken cancellationToken = default)
    {
        if (width <= 0) return null;
        return Outlines.GetValue(layout, _ => new()).GetOrAdd(width, targetWidth =>
        {
            var data = ExpandToPathData(CaptureSource(layout), targetWidth, cancellationToken);
            return data.IsEmpty ? null : ToGeometry(data);
        });
    }

    public static PreparedOutlineData PrepareOutlineData(OutlineSource source, double outlineWidth, Rect page,
        CancellationToken cancellationToken = default)
    {
        if (outlineWidth <= 0 || source.IsEmpty) return default;
        var lines = BuildLinePaths(source, cancellationToken);
        try
        {
            if (lines.Count == 0) return default;
            // Once a circle around any glyph covers the page, avoid expanding geometry at enormous input radii.
            if (outlineWidth >= Math.Max(page.Width, page.Height) / 2 &&
                TryGetAnchor(lines, out var anchor) &&
                CoversPage(page, anchor, outlineWidth))
                return new(default, CoversPage: true);
            if (!HasPositiveBounds(lines)) return default;
            using var merged = ExpandLines(lines, outlineWidth, cancellationToken);
            return new(ExtractPathData(merged));
        }
        finally
        {
            foreach (var path in lines) path.Dispose();
        }
    }

    public static bool CoversPage(Rect page, Point anchor, double outlineWidth) =>
        Point.Distance(new Point(Math.Max(Math.Abs(page.Left - anchor.X), Math.Abs(page.Right - anchor.X)),
            Math.Max(Math.Abs(page.Top - anchor.Y), Math.Abs(page.Bottom - anchor.Y))), default) <= outlineWidth;

    public static StreamGeometry ToGeometry(OutlinePathData data)
    {
        var geometry = new StreamGeometry();
        if (data.IsEmpty) return geometry;
        using var context = geometry.Open();
        context.SetFillRule(data.FillRule);
        var points = data.Points;
        var index = 0;
        var figureOpen = false;
        foreach (var verb in data.Verbs)
        {
            switch (verb)
            {
                case VerbMove:
                    if (figureOpen) context.EndFigure(false);
                    var start = points[index++];
                    context.BeginFigure(new Point(start.X, start.Y), isFilled: true);
                    figureOpen = true;
                    break;
                case VerbLine:
                    var end = points[index++];
                    if (figureOpen) context.LineTo(new Point(end.X, end.Y), true);
                    break;
                case VerbQuad:
                    var q1 = points[index++];
                    var q2 = points[index++];
                    if (figureOpen) context.QuadraticBezierTo(new Point(q1.X, q1.Y), new Point(q2.X, q2.Y), true);
                    break;
                case VerbCubic:
                    var c1 = points[index++];
                    var c2 = points[index++];
                    var c3 = points[index++];
                    if (figureOpen) context.CubicBezierTo(new Point(c1.X, c1.Y), new Point(c2.X, c2.Y), new Point(c3.X, c3.Y), true);
                    break;
                case VerbClose:
                    if (figureOpen)
                    {
                        context.EndFigure(true);
                        figureOpen = false;
                    }
                    break;
            }
        }
        if (figureOpen) context.EndFigure(false);
        return geometry;
    }

    private static OutlinePathData ExpandToPathData(OutlineSource source, double width, CancellationToken cancellationToken)
    {
        if (width <= 0 || source.IsEmpty) return default;
        var lines = BuildLinePaths(source, cancellationToken);
        try
        {
            if (lines.Count == 0 || !HasPositiveBounds(lines)) return default;
            using var merged = ExpandLines(lines, width, cancellationToken);
            return ExtractPathData(merged);
        }
        finally
        {
            foreach (var path in lines) path.Dispose();
        }
    }

    private static GeometryGroup BuildShape(TextLayout layout)
    {
        var group = new GeometryGroup { FillRule = FillRule.NonZero };
        var source = CaptureSource(layout);
        if (source.IsEmpty) return group;
        var lines = BuildLinePaths(source, default);
        try
        {
            foreach (var line in lines)
                group.Children.Add(ToGeometry(ExtractPathData(line)));
        }
        finally
        {
            foreach (var line in lines) line.Dispose();
        }
        return group;
    }

    private static OutlineSource BuildSource(TextLayout layout)
    {
        var lines = new List<LineSpec>();
        var y = 0.0;
        foreach (var line in layout.TextLines)
        {
            var runs = new List<RunSpec>();
            var x = line.Start;
            foreach (var run in line.TextRuns.OfType<DrawableTextRun>())
            {
                if (run is ShapedTextRun shaped && shaped.GlyphRun.GlyphInfos.Count > 0)
                {
                    var glyphs = shaped.GlyphRun;
                    var originX = x;
                    var originY = y + line.Baseline - shaped.Baseline;
                    var baseX = originX + glyphs.BaselineOrigin.X;
                    var baseY = originY + glyphs.BaselineOrigin.Y;
                    var glyphSpecs = new GlyphSpec[glyphs.GlyphInfos.Count];
                    var advance = 0.0;
                    for (var i = 0; i < glyphs.GlyphInfos.Count; i++)
                    {
                        var info = glyphs.GlyphInfos[i];
                        // Retain per-glyph offsets explicitly so Thai vowels and tone marks stay anchored.
                        glyphSpecs[i] = new GlyphSpec(
                            info.GlyphIndex,
                            (float)(baseX + advance + info.GlyphOffset.X),
                            (float)(baseY + info.GlyphOffset.Y));
                        advance += info.GlyphAdvance;
                    }
                    SKRect? underlineRect = null;
                    if (TextFitting.UnderlineBounds(shaped) is { } underline)
                    {
                        var translated = underline.Translate(new Vector(originX, originY));
                        underlineRect = SKRect.Create(
                            (float)translated.X,
                            (float)translated.Y,
                            (float)translated.Width,
                            (float)translated.Height);
                    }
                    runs.Add(new RunSpec(
                        glyphs.GlyphTypeface,
                        (float)glyphs.FontRenderingEmSize,
                        glyphs.GlyphTypeface.FontSimulations,
                        glyphSpecs,
                        underlineRect));
                }
                x += run.Size.Width;
            }
            if (runs.Count > 0) lines.Add(new LineSpec(runs.ToArray()));
            y += line.Height;
        }
        return new OutlineSource(lines.ToArray());
    }

    private static List<SKPath> BuildLinePaths(OutlineSource source, CancellationToken cancellationToken)
    {
        var lines = new List<SKPath>(source.Lines.Length);
        try
        {
            foreach (var line in source.Lines)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var linePath = new SKPath { FillType = SKPathFillType.Winding };
                try
                {
                    foreach (var run in line.Runs)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var typeface = ResolveTypeface(run.GlyphTypeface);
                        using var font = CreateFont(typeface, run.EmSize, run.Simulations);
                        foreach (var glyph in run.Glyphs)
                        {
                            using var glyphPath = font.GetGlyphPath(glyph.GlyphIndex);
                            if (glyphPath is { IsEmpty: false })
                                linePath.AddPath(glyphPath, glyph.X, glyph.Y);
                        }
                        if (run.Underline is { } underline)
                            linePath.AddRect(underline);
                    }
                    if (!linePath.IsEmpty)
                    {
                        lines.Add(linePath);
                        linePath = null;
                    }
                }
                finally
                {
                    linePath?.Dispose();
                }
            }
            return lines;
        }
        catch
        {
            foreach (var path in lines) path.Dispose();
            throw;
        }
    }

    private static SKPath ExpandLines(List<SKPath> lines, double width, CancellationToken cancellationToken)
    {
        if (lines.Count == 1) return Expand(lines[0], width, cancellationToken);
        var expanded = new SKPath?[lines.Count];
        try
        {
            for (var i = 0; i < lines.Count; i++)
                expanded[i] = Expand(lines[i], width, cancellationToken);
            return Merge(expanded!, cancellationToken);
        }
        finally
        {
            foreach (var path in expanded) path?.Dispose();
        }
    }

    private static SKPath Merge(ReadOnlySpan<SKPath> parts, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (parts.Length == 1) return new SKPath(parts[0]);
        var middle = parts.Length / 2;
        using var left = Merge(parts[..middle], cancellationToken);
        using var right = Merge(parts[middle..], cancellationToken);
        var merged = left.Op(right, SKPathOp.Union);
        if (merged is not null) return merged;
        var fallback = new SKPath(left);
        fallback.AddPath(right);
        return fallback;
    }

    private static SKPath Expand(SKPath source, double width, CancellationToken cancellationToken)
    {
        var current = new SKPath(source);
        try
        {
            using var paint = new SKPaint
            {
                IsStroke = true,
                StrokeCap = SKStrokeCap.Butt,
                StrokeJoin = SKStrokeJoin.Round,
                StrokeMiter = 10f,
            };
            // A single thick curve stroke can self-intersect around small dots/marks; grow and union solid contours instead.
            for (var grown = 0.0; grown < width;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var step = Math.Min(Math.Max(1, grown), width - grown);
                paint.StrokeWidth = (float)(step * 2);
                using var widened = new SKPath();
                paint.GetFillPath(current, widened);
                var next = current.Op(widened, SKPathOp.Union);
                if (next is not null)
                {
                    current.Dispose();
                    current = next;
                }
                else
                {
                    current.AddPath(widened);
                }
                grown += step;
            }
            return current;
        }
        catch
        {
            current.Dispose();
            throw;
        }
    }

    private static bool TryGetAnchor(List<SKPath> lines, out Point anchor)
    {
        foreach (var line in lines)
        {
            using var measure = new SKPathMeasure(line, false);
            if (measure.GetPosition(0, out var point))
            {
                anchor = new Point(point.X, point.Y);
                return true;
            }
        }
        anchor = default;
        return false;
    }

    private static bool HasPositiveBounds(List<SKPath> lines)
    {
        var hasRect = false;
        SKRect union = default;
        foreach (var line in lines)
        {
            var bounds = line.ComputeTightBounds();
            if (bounds.IsEmpty) continue;
            union = hasRect ? SKRect.Union(union, bounds) : bounds;
            hasRect = true;
        }
        return hasRect && union.Width > 0 && union.Height > 0;
    }

    private static OutlinePathData ExtractPathData(SKPath path)
    {
        if (path.IsEmpty) return default;
        var verbs = new List<byte>(Math.Max(16, path.VerbCount));
        var points = new List<SKPoint>(Math.Max(16, path.PointCount));
        Span<SKPoint> buffer = stackalloc SKPoint[4];
        SKPoint[]? conicQuads = null;
        using var iterator = path.CreateRawIterator();
        while (true)
        {
            var verb = iterator.Next(buffer);
            if (verb == SKPathVerb.Done) break;
            switch (verb)
            {
                case SKPathVerb.Move:
                    verbs.Add(VerbMove);
                    points.Add(buffer[0]);
                    break;
                case SKPathVerb.Line:
                    verbs.Add(VerbLine);
                    points.Add(buffer[1]);
                    break;
                case SKPathVerb.Quad:
                    verbs.Add(VerbQuad);
                    points.Add(buffer[1]);
                    points.Add(buffer[2]);
                    break;
                case SKPathVerb.Conic:
                    conicQuads ??= new SKPoint[1 + (2 << ConicQuadPow2)];
                    var quadCount = SKPath.ConvertConicToQuads(buffer[0], buffer[1], buffer[2],
                        iterator.ConicWeight(), conicQuads, ConicQuadPow2);
                    for (var i = 0; i < quadCount; i++)
                    {
                        verbs.Add(VerbQuad);
                        points.Add(conicQuads[2 * i + 1]);
                        points.Add(conicQuads[2 * i + 2]);
                    }
                    break;
                case SKPathVerb.Cubic:
                    verbs.Add(VerbCubic);
                    points.Add(buffer[1]);
                    points.Add(buffer[2]);
                    points.Add(buffer[3]);
                    break;
                case SKPathVerb.Close:
                    verbs.Add(VerbClose);
                    break;
            }
        }
        if (verbs.Count == 0) return default;
        var fillRule = path.FillType is SKPathFillType.EvenOdd or SKPathFillType.InverseEvenOdd
            ? FillRule.EvenOdd
            : FillRule.NonZero;
        return new OutlinePathData(fillRule, verbs.ToArray(), points.ToArray());
    }

    private static SKFont CreateFont(SKTypeface typeface, float emSize, FontSimulations simulations) =>
        new(typeface, emSize, scaleX: 1f, skewX: (simulations & FontSimulations.Oblique) != 0 ? -0.3f : 0f)
        {
            LinearMetrics = true,
            Embolden = (simulations & FontSimulations.Bold) != 0,
            Hinting = SKFontHinting.None,
        };

    private static SKTypeface ResolveTypeface(GlyphTypeface glyphTypeface)
    {
        var platform = glyphTypeface.PlatformTypeface;
        return Typefaces.GetValue(platform, _ => new Lazy<SKTypeface>(() => LoadTypeface(glyphTypeface))).Value;
    }

    private static SKTypeface LoadTypeface(GlyphTypeface glyphTypeface)
    {
        var platform = glyphTypeface.PlatformTypeface;
        var slant = ToSkSlant(platform.Style);
        var weight = (int)platform.Weight;
        var width = (int)platform.Stretch;

        var matched = SKTypeface.FromFamilyName(platform.FamilyName, weight, width, slant);
        if (matched is not null &&
            string.Equals(matched.FamilyName, platform.FamilyName, StringComparison.OrdinalIgnoreCase) &&
            matched.FontWeight == weight &&
            matched.FontWidth == width &&
            matched.FontSlant == slant &&
            matched.GlyphCount == glyphTypeface.GlyphCount)
            return matched;

        if (platform.TryGetStream(out var stream))
        {
            using (stream)
            using (var data = SKData.Create(stream))
            {
                if (data is not null &&
                    MatchTypefaceFromData(data, platform.FamilyName, weight, width, slant, glyphTypeface.GlyphCount) is { } fromData)
                {
                    matched?.Dispose();
                    return fromData;
                }
            }
        }

        return matched ?? SKTypeface.Default;
    }

    private static SKTypeface? MatchTypefaceFromData(SKData data, string familyName, int weight, int width,
        SKFontStyleSlant slant, int glyphCount)
    {
        SKTypeface? best = null;
        var bestScore = int.MinValue;
        for (var index = 0; ; index++)
        {
            var candidate = SKTypeface.FromData(data, index);
            if (candidate is null) break;
            var score = 0;
            if (candidate.GlyphCount == glyphCount) score += 8;
            if (string.Equals(candidate.FamilyName, familyName, StringComparison.OrdinalIgnoreCase)) score += 4;
            if (candidate.FontWeight == weight) score += 2;
            if (candidate.FontSlant == slant) score += 2;
            if (candidate.FontWidth == width) score += 1;
            if (score > bestScore)
            {
                best?.Dispose();
                best = candidate;
                bestScore = score;
                if (score == 17) break;
            }
            else
            {
                candidate.Dispose();
            }
        }
        return best;
    }

    private static SKFontStyleSlant ToSkSlant(FontStyle style) => style switch
    {
        FontStyle.Italic => SKFontStyleSlant.Italic,
        FontStyle.Oblique => SKFontStyleSlant.Oblique,
        _ => SKFontStyleSlant.Upright,
    };
}

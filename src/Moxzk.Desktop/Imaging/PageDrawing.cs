using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

internal static class PageDrawing
{
    internal readonly record struct PreparedOutline(Geometry[]? Geometries, bool CoversPage = false)
    {
        public Geometry? Geometry => Geometries is { Length: > 0 } ? Geometries[0] : null;
    }

    public static TextLayout CreateTextLayout(TextObject text) => CreateTextLayout(text, out _);

    public static TextLayout CreateTextLayout(TextObject text, out int[] insertedBreaks, IBrush? foreground = null)
    {
        var value = ThaiLineBreaking.ForLayout(text, out insertedBreaks, out var hasDictionaryBreaks);
        return CreateNativeLayout(text, value, hasDictionaryBreaks ? TextWrapping.WrapWithOverflow : TextWrapping.Wrap, foreground);
    }

    private sealed class PrimaryBaselineBox(double value)
    {
        public double Value { get; } = value;
    }

    private static readonly ConditionalWeakTable<TextLayout, PrimaryBaselineBox> PrimaryBaselines = new();

    internal static double ComputePrimaryBaseline(Typeface typeface, double fontSize, double lineHeight)
    {
        var metrics = new TextMetrics(typeface.GlyphTypeface, fontSize);
        return lineHeight > metrics.LineHeight
            ? metrics.Baseline + (lineHeight - metrics.LineHeight) / 2.0
            : -metrics.Ascent;
    }

    internal static double LineBaselineShift(TextLayout layout, TextLine line) =>
        PrimaryBaselines.TryGetValue(layout, out var box) ? box.Value - line.Baseline : 0.0;

    internal static void DrawLayout(DrawingContext context, TextLayout layout, Point origin)
    {
        var y = origin.Y;
        foreach (var line in layout.TextLines)
        {
            line.Draw(context, new Point(origin.X, y + LineBaselineShift(layout, line)));
            y += line.Height;
        }
    }

    internal static TextLayout CreateNativeLayout(TextObject text, string value, TextWrapping wrapping = TextWrapping.Wrap,
        IBrush? foreground = null)
    {
        var typeface = new Typeface(text.FontFamily, style: text.Italic ? FontStyle.Italic : FontStyle.Normal,
            weight: text.Bold ? FontWeight.Bold : FontWeight.Normal);
        var lineHeight = text.FontSize * text.LineSpacing / 100;
        var layout = new TextLayout(value, typeface, text.FontSize,
            foreground ?? new ImmutableSolidColorBrush(Color.FromUInt32(text.Color)),
            textAlignment: (TextAlignment)text.Alignment, textWrapping: wrapping,
            // Native decorations have thread affinity; each layout owns its underline.
            textDecorations: text.Underline ? new TextDecorationCollection { new() { Location = TextDecorationLocation.Underline } } : null,
            maxWidth: wrapping == TextWrapping.NoWrap ? double.PositiveInfinity : text.Width, lineHeight: lineHeight);
        PrimaryBaselines.AddOrUpdate(layout, new PrimaryBaselineBox(ComputePrimaryBaseline(typeface, text.FontSize, lineHeight)));
        return layout;
    }

    internal static PreparedOutline PrepareOutline(TextObject text, TextLayout layout, Rect page, CancellationToken token = default)
    {
        if (text.OutlineWidth <= 0) return default;
        // Once a circle around any glyph covers the page, avoid expanding geometry at enormous input radii.
        if (text.OutlineWidth >= Math.Max(page.Width, page.Height) / 2)
        {
            var shape = LetteringOutline.Shape(layout);
            if (shape.TryGetPointAtDistance(0, out var anchor) &&
                LetteringOutline.CoversPage(page, anchor, text.OutlineWidth))
                return new(null, CoversPage: true);
            if (shape.Bounds is not { Width: > 0, Height: > 0 }) return default;
        }
        return LetteringOutline.TryExpanded(text.OutlineWidth, layout, token) is { Length: > 0 } geometries
            ? new(geometries) : default;
    }

    internal static PreparedOutline MaterializeOutline(LetteringOutline.PreparedOutlineData data)
    {
        if (data.CoversPage) return new(null, CoversPage: true);
        if (data.IsEmpty) return default;
        var geometries = new Geometry[data.Paths.Length];
        for (var i = 0; i < data.Paths.Length; i++)
            geometries[i] = LetteringOutline.ToGeometry(data.Paths[i]);
        return new(geometries);
    }

    internal static void DrawText(DrawingContext context, TextObject text, TextLayout layout, Point origin,
        Rect pageBounds, Func<TextObject, TextLayout, Rect, PreparedOutline>? prepareOutline = null,
        Func<TextObject, IBrush>? outlineBrush = null)
    {
        if (text.OutlineWidth > 0 && !string.IsNullOrWhiteSpace(text.Text))
        {
            var page = pageBounds.Translate(new Vector(-origin.X, -origin.Y));
            var outline = prepareOutline is null ? PrepareOutline(text, layout, page) : prepareOutline(text, layout, page);
            if (outline.CoversPage) context.FillRectangle(outlineBrush?.Invoke(text) ?? new ImmutableSolidColorBrush(Color.FromUInt32(text.OutlineColor)), pageBounds);
            else if (outline.Geometries is { Length: > 0 } geometries)
            {
                var brush = outlineBrush?.Invoke(text) ?? new ImmutableSolidColorBrush(Color.FromUInt32(text.OutlineColor));
                using var transform = context.PushTransform(Matrix.CreateTranslation(origin));
                // Paint layers sequentially (painter's union) so separate fallback paths never XOR each other.
                foreach (var geometry in geometries)
                    context.DrawGeometry(brush, null, geometry);
            }
        }
        // Draw owns the page clip, shared by the stroke and all overflowing lines.
        DrawLayout(context, layout, origin);
    }

    public static void Draw(DrawingContext context, PageDocument page, Bitmap artwork,
        Func<TextObject, TextLayout> layout, PatchDrawing patches, Rect? visibleArea = null, bool showPaint = true, PaintStroke? stroke = null,
        Func<TextObject, TextObject>? previewColor = null, Func<TextObject, TextLayout, Rect, PreparedOutline>? prepareOutline = null, bool showPatches = true,
        Func<TextObject, IBrush>? outlineBrush = null)
    {
        var pageBounds = new Rect(0, 0, page.PixelWidth, page.PixelHeight);
        context.FillRectangle(Brushes.White, pageBounds);
        context.DrawImage(artwork, new Rect(artwork.Size), pageBounds);
        patches.Draw(context, page, showPaint, stroke, showPatches);
        using (context.PushClip(pageBounds))
            foreach (var original in page.Texts)
            {
                var bounds = new Rect(original.X, original.Y, original.Width, original.Height);
                if (visibleArea is { } visible && !visible.Intersects(original.RotatedBounds().Inflate(original.OutlineWidth + 1))) continue;
                var text = previewColor?.Invoke(original) ?? original;
                var shaped = layout(text);
                using var rotation = context.PushTransform(text.Rotation());
                var clip = text.Angle.GetValueOrDefault() == 0 ? pageBounds : pageBounds.TransformToAABB(text.Rotation(true));
                DrawText(context, text, shaped, bounds.TopLeft + TextFitting.DrawingOffset(text, shaped), clip, prepareOutline, outlineBrush);
            }
    }
}

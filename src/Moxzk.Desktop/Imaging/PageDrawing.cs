using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

internal static class PageDrawing
{
    public static TextLayout CreateTextLayout(TextObject text) => CreateTextLayout(text, out _);

    public static TextLayout CreateTextLayout(TextObject text, out int[] insertedBreaks, IBrush? foreground = null)
    {
        var value = ThaiLineBreaking.ForLayout(text, out insertedBreaks, out var hasDictionaryBreaks);
        return CreateNativeLayout(text, value, hasDictionaryBreaks ? TextWrapping.WrapWithOverflow : TextWrapping.Wrap, foreground);
    }

    internal static TextLayout CreateNativeLayout(TextObject text, string value, TextWrapping wrapping = TextWrapping.Wrap,
        IBrush? foreground = null) => new(value,
        new Typeface(text.FontFamily, style: text.Italic ? FontStyle.Italic : FontStyle.Normal,
            weight: text.Bold ? FontWeight.Bold : FontWeight.Normal),
        text.FontSize, foreground ?? new SolidColorBrush(Color.FromUInt32(text.Color)),
        textAlignment: (TextAlignment)text.Alignment, textWrapping: wrapping,
        // Native decorations have thread affinity; each layout owns its underline.
        textDecorations: text.Underline ? new TextDecorationCollection { new() { Location = TextDecorationLocation.Underline } } : null,
        maxWidth: wrapping == TextWrapping.NoWrap ? double.PositiveInfinity : text.Width, lineHeight: text.FontSize * text.LineSpacing / 100);

    internal static void DrawText(DrawingContext context, TextObject text, TextLayout layout, Point origin,
        Rect pageBounds, Rect? fillClip = null)
    {
        using (context.PushTransform(Matrix.CreateTranslation(origin)))
        {
            if (text.OutlineWidth > 0 && !string.IsNullOrWhiteSpace(text.Text))
            {
                var brush = new SolidColorBrush(Color.FromUInt32(text.OutlineColor));
                var page = pageBounds.Translate(new Vector(-origin.X, -origin.Y));
                var shape = LetteringOutline.Shape(layout);
                // Once a circle around any glyph covers the page, avoid expanding geometry at enormous input radii.
                if (shape.TryGetPointAtDistance(0, out var anchor) &&
                    new[] { page.TopLeft, page.TopRight, page.BottomLeft, page.BottomRight }.All(p => Point.Distance(p, anchor) <= text.OutlineWidth))
                    context.FillRectangle(brush, page);
                else if (shape.Bounds.Width > 0 && shape.Bounds.Height > 0)
                    context.DrawGeometry(brush, null, LetteringOutline.Expanded(text, layout));
            }
        }
        if (fillClip is { } clip)
        { using (context.PushClip(clip)) layout.Draw(context, origin); }
        else layout.Draw(context, origin);
    }

    public static void Draw(DrawingContext context, PageDocument page, Bitmap artwork,
        Func<TextObject, TextLayout> layout, PatchDrawing patches, Rect? visibleArea = null, bool showPaint = true, PaintStroke? stroke = null,
        Func<TextObject, TextObject>? previewColor = null)
    {
        var pageBounds = new Rect(0, 0, page.PixelWidth, page.PixelHeight);
        context.FillRectangle(Brushes.White, pageBounds);
        context.DrawImage(artwork, new Rect(artwork.Size), pageBounds);
        patches.Draw(context, page, showPaint, stroke);
        using (context.PushClip(pageBounds))
            foreach (var original in page.Texts)
            {
                var bounds = new Rect(original.X, original.Y, original.Width, original.Height);
                if (visibleArea is { } visible && !visible.Intersects(bounds.Inflate(original.OutlineWidth + 1))) continue;
                var text = previewColor?.Invoke(original) ?? original;
                var shaped = layout(text);
                DrawText(context, text, shaped, bounds.TopLeft + TextFitting.DrawingOffset(text, shaped), pageBounds, bounds);
            }
    }
}

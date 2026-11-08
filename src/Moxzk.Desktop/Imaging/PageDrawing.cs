using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

internal static class PageDrawing
{
    public static TextLayout CreateTextLayout(TextObject text) => new(text.Text,
        new Typeface(text.FontFamily, style: text.Italic ? FontStyle.Italic : FontStyle.Normal,
            weight: text.Bold ? FontWeight.Bold : FontWeight.Normal),
        text.FontSize, new SolidColorBrush(Color.FromUInt32(text.Color)),
        textAlignment: (TextAlignment)text.Alignment, textWrapping: TextWrapping.Wrap,
        textDecorations: text.Underline ? TextDecorations.Underline : null,
        maxWidth: text.Width, lineHeight: text.FontSize * text.LineSpacing / 100);

    public static void Draw(DrawingContext context, PageDocument page, Bitmap artwork,
        Func<TextObject, TextLayout> layout, PatchDrawing patches, Rect? visibleArea = null)
    {
        var pageBounds = new Rect(0, 0, page.PixelWidth, page.PixelHeight);
        context.FillRectangle(Brushes.White, pageBounds);
        context.DrawImage(artwork, new Rect(artwork.Size), pageBounds);
        patches.Draw(context, page);
        using (context.PushClip(pageBounds))
            foreach (var text in page.Texts)
            {
                var bounds = new Rect(text.X, text.Y, text.Width, text.Height);
                if (visibleArea is { } visible && !visible.Intersects(bounds)) continue;
                var shaped = layout(text);
                using (context.PushClip(bounds)) shaped.Draw(context, bounds.TopLeft + TextFitting.DrawingOffset(text, shaped));
            }
    }
}

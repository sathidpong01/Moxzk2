using Moxzk.Desktop.Editing;
using SkiaSharp;

namespace Moxzk.Desktop.Imaging;

internal static class AutomaticLettering
{
    private const uint Black = 0xFF000000, White = 0xFFFFFFFF;

    internal static Task<Dictionary<Guid, LetteringAppearance>> PrepareAsync(PageDocument page,
        IReadOnlyList<TranslatedFrame> translations, CancellationToken token,
        string fontFamily = TextObject.DefaultFontFamily, string[]? protectedWords = null, bool autoSize = true) => Task.Run(() =>
    {
        var styles = new Dictionary<Guid, LetteringAppearance>();
        var targets = translations.Join(page.Regions.Where(r => r.TextId is null), t => t.Id, r => r.Id, (t, r) => (t, r)).ToArray();
        if (targets.Length == 0) return styles;

        using var artwork = SKBitmap.Decode(page.Artwork.ToArray());
        if (artwork is null) return styles;
        // Sample contrast on the cleaned page but derive boundaries from original pixels.
        using var original = !page.Patches.IsEmpty && targets.Any(t => t.r.Balloon is not null)
            ? artwork.Copy() : null;
        if (!page.Patches.IsEmpty)
        {
            using var canvas = new SKCanvas(artwork);
            foreach (var patch in page.Patches)
            {
                token.ThrowIfCancellationRequested();
                using var bitmap = SKBitmap.Decode(patch.Image.ToArray());
                if (bitmap is not null) canvas.DrawBitmap(bitmap, patch.X, patch.Y);
            }
        }
        string? stamp = null;
        foreach (var (translation, region) in targets)
        {
            token.ThrowIfCancellationRequested();
            var kind = translation.Kind ?? region.Kind;
            var style = Sample(artwork, region, kind);
            if (!kind.IsOutsideBalloon() &&
                BalloonSafeArea.Analyze(original ?? artwork, page, region, style.OutlineWidth, token) is { } area)
            {
                var frame = area.Frame;
                if (autoSize && translation.Text.Any(c => c is >= 'ก' and <= '๛'))
                {
                    var initial = style.Apply(new TextObject(Guid.Empty, region.X, region.Y, region.Width, region.Height,
                        Text: translation.Text, FontFamily: fontFamily));
                    var placed = Arrange(page, region, initial, area, protectedWords ?? [], token);
                    if (placed is not null)
                    {
                        frame = new(placed.X, placed.Y, placed.Width, placed.Height);
                        style = style with { AutomaticSize = placed.FontSize, Wrap = placed.Wrap };
                    }
                }
                if (frame is not null)
                    style = style with { Frame = frame, GeometryStamp = stamp ??= PageTranslation.GeometryStamp(page) };
            }
            styles[region.Id] = style;
        }
        return styles;
    }, token);

    internal static bool CanArrange(SourceRegion region, TextObject text) =>
        region is { Kind: TextRegionKind.Balloon, Balloon: not null } && region.TextId == text.Id &&
        text.Alignment == ParagraphAlignment.Center && text.Text.Length is > 0 and <= 512 &&
        !text.Text.Contains('\n') && !text.Text.Contains('\r') && text.Text.Any(c => c is >= 'ก' and <= '๛');

    private static TextObject? Arrange(PageDocument page, SourceRegion region, TextObject text,
        BalloonSafeArea area, string[] protectedWords, CancellationToken token)
    {
        var frame = area.Frame ?? new BalloonBounds(region.X, region.Y, region.Width, region.Height);
        // Re-running the command starts at the same page scale, never 150% of the last result.
        var initial = text with { X = frame.X, Y = frame.Y, Width = frame.Width, Height = frame.Height,
            FontSize = TextObject.InitialFontSize(page.PixelWidth), Wrap = null };
        return ThaiBalloonLayout.Arrange(area, initial, protectedWords, token);
    }

    internal static Task<Dictionary<Guid, BalloonPlacement>> ReflowAsync(PageDocument page,
        IReadOnlyList<TextObject> targets, string[] protectedWords, CancellationToken token) => Task.Run(() =>
    {
        var results = new Dictionary<Guid, BalloonPlacement>();
        var pairs = page.Regions.Join(targets, r => r.TextId, t => (Guid?)t.Id, (r, t) => (r, t))
            .Where(p => CanArrange(p.r, p.t)).ToArray();
        if (pairs.Length == 0) return results;
        using var image = SKBitmap.Decode(page.Artwork.ToArray());
        if (image is null) return results;
        foreach (var (region, text) in pairs)
        {
            token.ThrowIfCancellationRequested();
            var area = BalloonSafeArea.Analyze(image, page, region, text.OutlineWidth, token);
            if (area is null || Arrange(page, region, text, area, protectedWords, token) is not { } placed) continue;
            results.Add(text.Id, new(new(placed.X, placed.Y, placed.Width, placed.Height), placed.FontSize, placed.Wrap));
        }
        return results;
    }, token);

    private static LetteringAppearance Sample(SKBitmap image, SourceRegion region, TextRegionKind kind)
    {
        const int contrastThreshold = 118;
        var pad = Math.Clamp(Math.Min(region.Width, region.Height) / 8, 2, 12);
        var left = region.X - pad;
        var top = region.Y - pad;
        var right = region.X + region.Width + pad;
        var bottom = region.Y + region.Height + pad;
        // When the detector found a balloon, stay on its background instead of
        // interpreting nearby artwork or the lettering itself as the substrate.
        var useBalloonMargin = !kind.IsOutsideBalloon() && region.Balloon is { } balloon &&
            balloon.Contains(left, top, right, bottom);
        var samples = new List<int>(1024);
        for (var row = 0; row < 32; row++)
        for (var column = 0; column < 32; column++)
        {
            var x = (int)(left + (column + .5) * (right - left) / 32);
            var y = (int)(top + (row + .5) * (bottom - top) / 32);
            if (x < 0 || x >= image.Width || y < 0 || y >= image.Height) continue;
            var inside = x >= region.X && x < region.X + region.Width && y >= region.Y && y < region.Y + region.Height;
            if (useBalloonMargin == inside) continue;
            var color = image.GetPixel(x, y);
            samples.Add(((2126 * color.Red + 7152 * color.Green + 722 * color.Blue) / 10000 * color.Alpha + 255 * (255 - color.Alpha)) / 255);
        }
        samples.Sort();
        var brightness = samples.Count == 0 ? 255 : samples[samples.Count / 2];
        var mixed = samples.Count > 0 && samples[samples.Count / 5] < contrastThreshold &&
            samples[samples.Count * 4 / 5] > contrastThreshold;
        var outside = kind.IsOutsideBalloon();
        // Black ink with a white keyline stays legible across detailed artwork.
        var lightInk = brightness < contrastThreshold && (!outside || !mixed);
        var outline = outside || mixed ? Math.Clamp(Math.Min(region.Width, region.Height) * .045, 1, 4) : 0;
        return new(lightInk ? White : Black, kind == TextRegionKind.SoundEffect, outline, lightInk ? Black : White);
    }
}

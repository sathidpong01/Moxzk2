using Moxzk.Desktop.Editing;
using SkiaSharp;

namespace Moxzk.Desktop.Imaging;

internal static class AutomaticLettering
{
    private const uint Black = 0xFF000000, White = 0xFFFFFFFF;

    internal static Task<Dictionary<Guid, LetteringAppearance>> PrepareAsync(PageDocument page,
        IReadOnlyList<TranslatedFrame> translations, CancellationToken token) => Task.Run(() =>
    {
        var styles = new Dictionary<Guid, LetteringAppearance>();
        var targets = translations.Join(page.Regions.Where(r => r.TextId is null), t => t.Id, r => r.Id, (t, r) => (t, r)).ToArray();
        if (targets.Length == 0) return styles;

        using var artwork = SKBitmap.Decode(page.Artwork.ToArray());
        if (artwork is null) return styles;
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
        foreach (var (translation, region) in targets)
        {
            token.ThrowIfCancellationRequested();
            styles[region.Id] = Sample(artwork, region, translation.Kind ?? region.Kind);
        }
        return styles;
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

using Avalonia;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

internal static class McpLettering
{
    internal static string[] ProtectedWords(TranslationReference reference, MemoryUpdate? memory) =>
        reference.Terms.Concat(memory?.Terms ?? []).Select(t => t.Translation)
            .Concat(reference.Owner.Glossary.Split('\n').Select(line =>
                line.Split(["→", "=>", "=", ":", "：", "\t"], StringSplitOptions.None)[^1].Trim()))
            .Append("เหรอ").Where(w => w.Length is >= 2 and <= 48 && w.Any(c => c is >= 'ก' and <= '๛'))
            .Distinct(StringComparer.Ordinal).ToArray();

    internal static TextObject Place(PageDocument page, SourceRegion region, TextObject text,
        TextRegionKind kind, string[] words, CancellationToken token)
    {
        var area = new Rect(region.X, region.Y, region.Width, region.Height);
        var normal = TextObject.InitialFontSize(page.PixelWidth);
        var effect = kind == TextRegionKind.SoundEffect;
        var emphasis = kind == TextRegionKind.FreeText && text.Text.Length <= 24 &&
            Math.Min(area.Width, area.Height) >= normal * 3 && Math.Max(area.Width, area.Height) >= normal * 6;
        if (effect || emphasis)
        {
            area = area.Deflate(Math.Min(16, Math.Min(area.Width, area.Height) * .04));
            var slanted = region.TextShape is { } q && Math.Abs(q.B.Y - q.A.Y) > Math.Abs(q.B.X - q.A.X) * .15;
            text = text with { Bold = true, Italic = effect && slanted,
                FontSize = Math.Clamp(Math.Min(area.Width, area.Height) * .75, normal, normal * 4) };
        }
        if (kind == TextRegionKind.Balloon)
        {
            var pad = Math.Min(6, Math.Min(area.Width, area.Height) * .04);
            area = area.Deflate(pad);
            foreach (var other in page.Regions)
            {
                if (other.Id == region.Id || other.Kind != TextRegionKind.Balloon) continue;
                var box = new Rect(other.X, other.Y, other.Width, other.Height);
                var shared = area.Intersect(box);
                if (shared.Width <= 0 || shared.Height <= 0) continue;
                // Split the shared strip between neighbouring balloons, leaving room for outlines.
                var gap = Math.Max(2, text.OutlineWidth + 1);
                if (shared.Height <= shared.Width || Math.Abs(area.Center.Y - box.Center.Y) > Math.Abs(area.Center.X - box.Center.X))
                {
                    var cut = shared.Height / 2 + gap;
                    if (cut < area.Height * .4)
                        area = new Rect(area.X, area.Y + (box.Center.Y < area.Center.Y ? cut : 0), area.Width, area.Height - cut);
                }
                else
                {
                    var cut = shared.Width / 2 + gap;
                    if (cut < area.Width * .4)
                        area = new Rect(area.X + (box.Center.X < area.Center.X ? cut : 0), area.Y, area.Width - cut, area.Height);
                }
            }
        }
        text = text with { X = area.X, Y = area.Y, Width = area.Width, Height = area.Height };
        var size = TextFitting.FontSizeToFit(text) ?? TextFitting.MinimumAutomaticFontSize;
        text = text with { FontSize = size };
        var names = words.Where(w => text.Text.Contains(w, StringComparison.Ordinal)).ToArray();
        if (names.Length > 0 && text.Text.Length <= 1024)
        {
            // Never insert characters into the accepted translation or alter explicit line breaks.
            var floor = Math.Max(TextFitting.MinimumAutomaticFontSize, Math.Ceiling(size * .76));
            for (var next = size; next >= floor; next--)
            {
                token.ThrowIfCancellationRequested();
                var candidate = text with { FontSize = next };
                var lines = ThaiLineBreaking.ForLayout(candidate);
                if (names.All(w => Count(lines, w) == Count(text.Text, w)) && !TextFitting.Overflows(candidate))
                {
                    text = candidate;
                    break;
                }
            }
        }

        using var layout = PageDrawing.CreateTextLayout(text);
        if (TextFitting.Overflows(text, layout)) return text;
        var ink = LetteringOutline.Shape(layout).Bounds.Translate(TextFitting.DrawingOffset(text, layout));
        var height = Math.Max(layout.Height, ink.Bottom);
        var top = Math.Clamp(area.Center.Y - ink.Center.Y, area.Y, Math.Max(area.Y, area.Bottom - height));
        return text with { Y = top, Height = Math.Min(area.Bottom - top, Math.Ceiling(height + .5)) };
    }

    private static int Count(string value, string word)
    {
        int count = 0, offset = 0;
        while ((offset = value.IndexOf(word, offset, StringComparison.Ordinal)) >= 0)
        {
            count++;
            offset += word.Length;
        }
        return count;
    }

    internal static object[] Collisions(PageDocument page, CancellationToken token)
    {
        var bounds = new List<(Guid Id, Rect Box)>();
        var conflicts = new List<object>();
        foreach (var text in page.Texts)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(text.Text)) continue;
            using var layout = PageDrawing.CreateTextLayout(text);
            var offset = TextFitting.DrawingOffset(text, layout);
            var box = LetteringOutline.Shape(layout).Bounds.Translate(new Vector(text.X, text.Y) + offset)
                .Inflate(text.OutlineWidth + 2);
            foreach (var other in bounds)
                if (box.Intersects(other.Box))
                    conflicts.Add(new { textId = text.Id, otherTextId = other.Id });
            bounds.Add((text.Id, box));
        }
        return conflicts.ToArray();
    }
}

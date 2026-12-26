using Avalonia;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

internal static class McpLettering
{
    internal static bool KeepEllipsis(string source, string translation)
    {
        static bool Ellipsis(string s) => s.All(c => char.IsWhiteSpace(c) || c is '.' or '．' or '…' or '⋯' or '︙') &&
            (s.Any(c => c is '…' or '⋯' or '︙') || s.Count(c => c is '.' or '．') >= 3);
        return Ellipsis(source) && Ellipsis(translation);
    }

    private static readonly string[] Endings = ["นี่นา", "คนนึง", "คนหนึ่ง", "ใช่ไหม", "หรือไง", "นั่นแหละ"];
    // Standard Thai-transliterated attached honorific suffixes (longest first).
    private static readonly string[] AttachedHonorifics = ["เซนเซย์", "เซนเซ", "เซ็นไป", "เซ็มไป", "ซามะ", "โดโนะ", "คุง", "จัง", "ซัง"];

    internal static string[] ExpandProtectedTerms(string text, string[] words)
    {
        if (words.Length == 0 || text.Length == 0) return words;
        List<string>? extra = null;
        foreach (var word in words)
        {
            if (word.Length < 2) continue;
            for (var start = text.IndexOf(word, StringComparison.Ordinal); start >= 0;
                start = text.IndexOf(word, start + 1, StringComparison.Ordinal))
            {
                var after = start + word.Length;
                foreach (var suffix in AttachedHonorifics)
                {
                    if (after + suffix.Length <= text.Length &&
                        text.AsSpan(after, suffix.Length).SequenceEqual(suffix))
                    {
                        var combined = word + suffix;
                        if (!(extra ??= []).Contains(combined, StringComparer.Ordinal))
                            extra.Add(combined);
                        break;
                    }
                }
            }
        }
        return extra is null ? words : [.. words, .. extra];
    }

    private static bool Orphan(string line) =>
        line.TrimEnd('!', '?', '…', '.', '~', 'ๆ') is "นา" or "นึง" or "นะ" or "สิ" or "ล่ะ" or "ครับ" or "ค่ะ" or "คะ" or "เหรอ";

    internal static bool SplitsTerm(TextObject text, string[] words)
    {
        var flat = text.Text.Replace("\r", "").Replace("\n", "");
        var expanded = ExpandProtectedTerms(flat, words);
        var terms = expanded.Where(w => w.Length > 1 && flat.Contains(w, StringComparison.Ordinal)).ToArray();
        if (terms.Length == 0) return false;
        var parts = RenderedLines(text);
        return terms.Any(w => Count(flat, w) > parts.Sum(line => Count(line, w)));
    }

    internal static bool Awkward(TextObject text)
    {
        if (!text.Text.Any(c => c is >= 'ก' and <= '๛')) return false;
        var parts = RenderedLines(text);
        return parts.Length > 1 && (Orphan(parts[^1]) ||
            Endings.Any(w => Count(text.Text, w) > parts.Sum(line => Count(line, w))));
    }

    private static string[] RenderedLines(TextObject text)
    {
        var value = ThaiLineBreaking.ForLayout(text, out _, out var dictionary);
        using var actual = PageDrawing.CreateNativeLayout(text, value, dictionary
            ? Avalonia.Media.TextWrapping.WrapWithOverflow : Avalonia.Media.TextWrapping.Wrap);
        return actual.TextLines.Select(line => value.Substring(line.FirstTextSourceIndex,
            Math.Min(line.Length, value.Length - line.FirstTextSourceIndex)).Replace("\u200b", "").Trim()).ToArray();
    }

    internal static string[] ProtectedWords(TranslationReference reference, MemoryUpdate? memory) =>
        reference.Terms.Concat(memory?.Terms ?? []).Select(t => t.Translation)
            .Concat(reference.Owner.Glossary.Split('\n').Select(line =>
                line.Split(["→", "=>", "=", ":", "：", "\t"], StringSplitOptions.None)[^1].Trim()))
            .Concat(["เหรอ", "หรือเปล่า", "สมเหตุสมผล", "ตัวต่อตัว", "ไปเก็บ", "ไม้ถูพื้น", "ไม่เป็นไร", "คุณหนู", "ค่าคุ้มครอง", "เสียเวลา", "ชะมัด"]).Where(w => w.Length is >= 2 and <= 48 && w.Any(c => c is >= 'ก' and <= '๛'))
            .Distinct(StringComparer.Ordinal).ToArray();

    internal static Rect AvoidNeighborBalloons(PageDocument page, SourceRegion region, Rect area, double outlineWidth)
    {
        var myGap = Math.Max(2, outlineWidth + 2);
        foreach (var other in page.Regions)
        {
            if (other.Id == region.Id || other.Kind is not (TextRegionKind.Balloon or TextRegionKind.Aside)) continue;
            // Preserve existing Balloon-vs-Balloon spacing; account for both outlines (+1px strict clearance) when an Aside is involved.
            double gap;
            if (region.Kind == TextRegionKind.Balloon && other.Kind == TextRegionKind.Balloon)
            {
                gap = myGap;
            }
            else
            {
                var otherOutline = other.TextId is { } tid && page.Texts.FirstOrDefault(t => t.Id == tid) is { } ot
                    ? ot.OutlineWidth
                    : other.Kind == TextRegionKind.Aside ? Math.Max(outlineWidth, 4) : 0;
                gap = myGap + Math.Max(2, otherOutline + 2) + 1;
            }
            var box = new Rect(other.X, other.Y, other.Width, other.Height).Inflate(gap);
            var shared = area.Intersect(box);
            if (shared.Width <= 0 || shared.Height <= 0) continue;
            // Split the shared strip between neighbouring regions, leaving room for outlines.
            if (shared.Height <= shared.Width || Math.Abs(area.Center.Y - box.Center.Y) > Math.Abs(area.Center.X - box.Center.X))
            {
                var cut = shared.Height / 2;
                if (cut < area.Height * .4)
                    area = new Rect(area.X, area.Y + (box.Center.Y < area.Center.Y ? cut : 0), area.Width, area.Height - cut);
            }
            else
            {
                var cut = shared.Width / 2;
                if (cut < area.Width * .4)
                    area = new Rect(area.X + (box.Center.X < area.Center.X ? cut : 0), area.Y, area.Width - cut, area.Height);
            }
        }
        return area;
    }

    internal static TextObject Place(PageDocument page, SourceRegion region, TextObject text,
        TextRegionKind kind, string[] words, CancellationToken token, BalloonBounds? safeFrame = null)
    {
        var area = safeFrame is { } f ? new Rect(f.X, f.Y, f.Width, f.Height) :
            new Rect(region.X, region.Y, region.Width, region.Height);
        var normal = TextObject.InitialFontSize(page.PixelWidth);
        var effect = kind == TextRegionKind.SoundEffect;
        var emphasis = kind is TextRegionKind.FreeText or TextRegionKind.Aside && text.Text.Length <= 24 &&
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
            bool exclamation = text.Text.Length <= 12 && text.Text.EndsWith('!');
            if (exclamation) text = text with { Bold = true };
            if (safeFrame is null)
                area = area.Deflate(Math.Min(6, Math.Min(area.Width, area.Height) * (exclamation ? .025 : .04)));
            // Reclaim a little verified balloon space before reducing the type size.
            if (safeFrame is null && region.Balloon is { } balloon && balloon.IsInside(page) &&
                balloon.Contains(region.X, region.Y, region.X + region.Width, region.Y + region.Height) &&
                (TextFitting.FontSizeToFit(text with { Width = area.Width, Height = area.Height }) ?? 0) <
                    Mcp.McpWorkspaceBridge.ReadableMinimumFontSize(page.PixelWidth))
            {
                var dx = Math.Min(region.Width * .18, Math.Min(area.X - balloon.X, balloon.X + balloon.Width - area.Right) * .55);
                var dy = Math.Min(region.Height * .12, Math.Min(area.Y - balloon.Y, balloon.Y + balloon.Height - area.Bottom) * .55);
                var wider = area.Inflate(new Thickness(dx, dy));
                if (!page.Regions.Any(r => r.Id != region.Id && wider.Intersects(new Rect(r.X, r.Y, r.Width, r.Height))))
                    area = wider;
            }
            area = AvoidNeighborBalloons(page, region, area, text.OutlineWidth);
        }
        else if (kind == TextRegionKind.Aside && safeFrame is null)
        {
            area = AvoidNeighborBalloons(page, region, area, text.OutlineWidth);
        }
        text = text with { X = area.X, Y = area.Y, Width = area.Width, Height = area.Height };
        var size = TextFitting.FontSizeToFit(text) ?? TextFitting.MinimumAutomaticFontSize;
        text = text with { FontSize = size };
        var names = ExpandProtectedTerms(text.Text, words).Concat(Endings).Distinct().Where(w => text.Text.Contains(w, StringComparison.Ordinal)).ToArray();
        if (names.Length > 0 && text.Text.Length <= 1024)
        {
            // Only new MCP lettering passes here. Preserve any deliberate line breaks.
            var grouped = GroupTerms(text.Text, names);
            var floor = Math.Max(TextFitting.MinimumAutomaticFontSize, Math.Ceiling(size * .62));
            var best = int.MaxValue;
            var original = text;
            string[] variants = grouped == original.Text ? [original.Text] : [original.Text, grouped];
            for (var next = size; next >= floor && best > 0; next--)
            foreach (var value in variants)
            {
                token.ThrowIfCancellationRequested();
                var candidate = original with { Text = value, FontSize = next };
                var lines = ThaiLineBreaking.ForLayout(candidate, out _, out var dictionary);
                using var actual = PageDrawing.CreateNativeLayout(candidate, lines, dictionary
                    ? Avalonia.Media.TextWrapping.WrapWithOverflow : Avalonia.Media.TextWrapping.Wrap);
                if (TextFitting.Overflows(candidate, actual)) continue;
                // Native wrapping can add more breaks after Thai segmentation.
                var parts = actual.TextLines.Select(line => lines.Substring(line.FirstTextSourceIndex,
                    Math.Min(line.Length, lines.Length - line.FirstTextSourceIndex))).ToArray();
                var split = names.Sum(w => Count(original.Text, w) - parts.Sum(line => Count(line.Replace("\u200b", ""), w)));
                if (split >= best) continue;
                best = split;
                text = candidate;
                if (best == 0) break;
            }
        }

        if (kind is TextRegionKind.Balloon or TextRegionKind.Aside && text.Text.Length <= 512 &&
            !text.Text.Contains('\n') && text.Text.Any(c => c is >= 'ก' and <= '๛'))
            text = Balance(text, names, token);
        using var layout = PageDrawing.CreateTextLayout(text);
        if (TextFitting.Overflows(text, layout)) return text;
        var offset = TextFitting.DrawingOffset(text, layout);
        var ink = LetteringOutline.Shape(layout).Bounds.Translate(offset);
        var height = Math.Max(layout.Height + offset.Y, ink.Bottom);
        var top = Math.Clamp(area.Center.Y - ink.Center.Y, area.Y, Math.Max(area.Y, area.Bottom - height));
        return text with { Y = top, Height = area.Bottom - top };
    }

    // Compare actual Avalonia lines. Adjust the box, never insert hard returns into editable text.
    private static TextObject Balance(TextObject original, string[] names, CancellationToken token)
    {
        var best = original;
        var score = double.PositiveInfinity;
        int maxLines = int.MaxValue;
        foreach (var scale in new[] { 1.0, .96, .92, .88 })
        foreach (var width in new[] { 1.0, .94, .88, .82 })
        {
            token.ThrowIfCancellationRequested();
            var candidate = original with
            {
                FontSize = scale == 1 ? original.FontSize : Math.Clamp(Math.Floor(original.FontSize * scale),
                    Math.Min(original.FontSize, TextFitting.MinimumAutomaticFontSize), original.FontSize),
                Width = original.Width * width, X = original.X + original.Width * (1 - width) / 2
            };
            var value = ThaiLineBreaking.ForLayout(candidate, out _, out var dictionary);
            if (!dictionary) return original;
            using var layout = PageDrawing.CreateNativeLayout(candidate, value, Avalonia.Media.TextWrapping.WrapWithOverflow);
            var lines = layout.TextLines;
            if (lines.Count > maxLines || TextFitting.Overflows(candidate, layout)) continue;
            if (lines.Count <= 1 && scale == 1) return candidate;
            maxLines = Math.Min(maxLines, lines.Count);
            var parts = lines.Select(l => value.Substring(l.FirstTextSourceIndex,
                Math.Min(l.Length, value.Length - l.FirstTextSourceIndex)).Replace("\u200b", "").Trim()).ToArray();
            if (names.Any(w => parts.Sum(p => Count(p, w)) < Count(original.Text.Replace("\u200b", ""), w))) continue;
            var average = lines.Average(l => l.Width);
            var cost = lines.Sum(l => Math.Pow((l.Width - average) / original.Width, 2)) +
                (Orphan(parts[^1]) ? 2 : 0) + (1 - scale) * 2 + (1 - width) * .2;
            if (cost >= score) continue;
            best = candidate;
            score = cost;
            if (score < .05 || width == .82 && score < .16) return best;
        }
        if (Awkward(best))
        {
            var raw = original.Text.Replace("\u200b", "");
            var start = Math.Floor(original.FontSize * .88) - 1;
            var floor = Math.Max(TextFitting.MinimumAutomaticFontSize, Math.Ceiling(original.FontSize * .5));
            for (var size = start; size >= floor; size--)
            {
                token.ThrowIfCancellationRequested();
                var candidate = original with { FontSize = size };
                var value = ThaiLineBreaking.ForLayout(candidate, out _, out var dictionary);
                if (!dictionary) break;
                using var layout = PageDrawing.CreateNativeLayout(candidate, value, Avalonia.Media.TextWrapping.WrapWithOverflow);
                if (TextFitting.Overflows(candidate, layout)) continue;
                var parts = layout.TextLines.Select(l => value.Substring(l.FirstTextSourceIndex,
                    Math.Min(l.Length, value.Length - l.FirstTextSourceIndex)).Replace("\u200b", "").Trim()).ToArray();
                if (names.Any(w => parts.Sum(p => Count(p, w)) < Count(raw, w))) continue;
                if (parts.Length <= 1 || !Orphan(parts[^1])) return candidate;
            }
        }
        return best;
    }

    internal static void Harmonize(PageDocument page, List<PreparedTranslation> batch, string[] words, CancellationToken token)
    {
        var normal = batch.Where(t => t.Appearance is null && t.NewLettering is { Bold: false, Text.Length: > 5 } &&
            page.Regions.Any(r => r.Id == t.Target.RegionId && r.Kind == TextRegionKind.Balloon)).ToArray();
        if (normal.Length < 3) return;
        var median = normal.Select(t => t.NewLettering!.FontSize).Order().ElementAt(normal.Length / 2);
        var ceiling = Math.Max(Mcp.McpWorkspaceBridge.ReadableMinimumFontSize(page.PixelWidth), Math.Ceiling(median * 1.18));
        foreach (var entry in normal)
        {
            var text = entry.NewLettering!;
            if (text.FontSize <= ceiling) continue;
            var region = page.Regions.First(r => r.Id == entry.Target.RegionId);
            var next = Place(page, region, text with { FontSize = ceiling }, region.Kind, words, token);
            if (next.FontSize >= median && !TextFitting.Overflows(next))
                batch[batch.IndexOf(entry)] = entry with { NewLettering = next, InitialFontSize = next.FontSize, Text = next.Text };
        }
    }

    private static string GroupTerms(string value, string[] names)
    {
        var cuts = new SortedSet<int>();
        var boundaries = System.Globalization.StringInfo.ParseCombiningCharacters(value).ToHashSet();
        boundaries.Add(value.Length);
        var protectedSpans = new List<(int Start, int End)>();
        foreach (var word in names.OrderByDescending(w => w.Length))
        {
            if (string.IsNullOrEmpty(word) || word.Contains('\n')) continue;
            for (int offset = 0; offset < value.Length;)
            {
                var start = value.IndexOf(word, offset, StringComparison.Ordinal);
                if (start < 0) break;
                var end = offset = start + word.Length;
                if (!boundaries.Contains(start) || !boundaries.Contains(end) ||
                    protectedSpans.Any(span => start < span.End && end > span.Start)) continue;
                protectedSpans.Add((start, end));
                if (start > 0 && value[start - 1] != '\n') cuts.Add(start);
                if (end < value.Length && value[end] is >= 'ก' and <= 'ฮ') cuts.Add(end);
            }
        }
        foreach (var cut in cuts.Reverse())
            value = value[cut - 1] == ' ' ? value[..(cut - 1)] + "\n" + value[cut..] : value.Insert(cut, "\n");
        return value;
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

    internal sealed record Conflict(Guid TextId, Guid OtherTextId);

    internal static Conflict[] Collisions(PageDocument page, CancellationToken token)
    {
        var bounds = new List<(Guid Id, Rect Box)>();
        var conflicts = new List<Conflict>();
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
                    conflicts.Add(new(text.Id, other.Id));
            bounds.Add((text.Id, box));
        }
        return conflicts.ToArray();
    }
}

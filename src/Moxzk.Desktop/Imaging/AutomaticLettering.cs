using Moxzk.Desktop.Editing;
using SkiaSharp;

namespace Moxzk.Desktop.Imaging;

internal static class AutomaticLettering
{
    private const uint Black = 0xFF000000, White = 0xFFFFFFFF;

    // Apply only to a new Thai line with an unambiguous, shallow baseline.
    // More extreme angles and multi-line estimates remain manual suggestions.
    internal static TextObject InitialAngle(PageDocument page, SourceRegion region, TextObject text)
    {
        if (region.TextId != null || text.Angle.HasValue || region.Width < 2 * region.Height ||
            region.TextShape is not { } line || !line.IsInside(region) ||
            Detection.LineAngle.Suggest(region) is not { } angle || Math.Abs(angle) > 10 ||
            !text.Text.Any(c => c is >= 'ก' and <= '๛')) return text;
        static double Slope(TextPoint a, TextPoint b) => Math.Atan2(b.Y - a.Y, b.X - a.X) * 180 / Math.PI;
        if (Math.Abs(Slope(line.A, line.B) - Slope(line.D, line.C)) > 1) return text;
        var candidate = text with { Angle = angle };
        using var layout = PageDrawing.CreateTextLayout(candidate);
        if (TextFitting.Overflows(page, candidate, layout)) return text;
        var bounds = TextFitting.PageInkBounds(candidate, layout);
        if (page.Regions.Any(r => r.Id != region.Id && bounds.Intersects(new(r.X, r.Y, r.Width, r.Height))) ||
            page.Texts.Any(t => bounds.Intersects(new Avalonia.Rect(t.X, t.Y, t.Width, t.Height).TransformToAABB(t.Rotation()))))
            return text;
        return candidate;
    }

    internal static Task<Dictionary<Guid, LetteringAppearance>> PrepareAsync(PageDocument page,
        IReadOnlyList<TranslatedFrame> translations, CancellationToken token,
        string fontFamily = TextObject.DefaultFontFamily, string[]? protectedWords = null, bool autoSize = true,
        DialogueContext context = default) => Task.Run(() =>
    {
        var styles = new Dictionary<Guid, LetteringAppearance>();
        var targets = translations.Join(page.Regions.Where(r => r.TextId is null), t => t.Id, r => r.Id, (t, r) => (t, r)).ToArray();
        if (targets.Length == 0) return styles;

        SkiaBuffers.RecordDecode();
        using var artwork = SKBitmap.Decode(page.Artwork.Span);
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
                SkiaBuffers.RecordDecode();
                using var bitmap = SKBitmap.Decode(patch.Image.Span);
                if (bitmap is not null) canvas.DrawBitmap(bitmap, patch.X, patch.Y);
            }
        }
        string? stamp = null;
        Dictionary<Guid, Emphasis>? evidence = null;
        var dialogue = new List<Dialogue>();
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
                    TextObject? placed = null;
                    if (translation.Speech is { Delivery: "shout" or "scream", Confidence: "high", Intensity: >= 4 })
                    {
                        evidence ??= SourceEmphasis.Analyze(context, page, original ?? artwork, token);
                        if (SourceEmphasis.ShouldBold(evidence.GetValueOrDefault(region.Id), translation.Speech))
                            placed = Arrange(page, region, initial with { Bold = true }, area, protectedWords ?? [], token);
                    }
                    placed ??= Arrange(page, region, initial, area, protectedWords ?? [], token);
                    if (placed is not null)
                    {
                        if (kind == TextRegionKind.Balloon) dialogue.Add(new(region, placed, area.UsableArea, translation.Speech));
                        frame = new(placed.X, placed.Y, placed.Width, placed.Height);
                        style = style with { AutomaticSize = placed.FontSize, Wrap = placed.Wrap, Bold = placed.Bold };
                    }
                }
                if (frame is not null)
                    style = style with { Frame = frame, GeometryStamp = stamp ??= PageTranslation.GeometryStamp(page) };
            }
            styles[region.Id] = style;
        }
        var scale = dialogue.Count == 0 ? null : MeasureProject(context, protectedWords ?? [], token);
        if (scale != null)
            foreach (var item in dialogue)
                styles[item.Region.Id] = styles[item.Region.Id] with { Dialogue = scale };
        foreach (var (region, next) in Refine(original ?? artwork, page, dialogue, protectedWords ?? [], token, scale, context, evidence))
            styles[region.Id] = styles[region.Id] with
            {
                Frame = new(next.X, next.Y, next.Width, next.Height), AutomaticSize = next.FontSize, Wrap = next.Wrap
            };
        return styles;
    }, token);

    internal static bool CanArrange(SourceRegion region, TextObject text) =>
        region is { Kind: TextRegionKind.Balloon, Balloon: not null } && region.TextId == text.Id &&
        text.Alignment == ParagraphAlignment.Center && text.Text.Length is > 0 and <= 512 &&
        !text.Text.Contains('\n') && !text.Text.Contains('\r') && text.Text.Any(c => c is >= 'ก' and <= '๛');

    private static TextObject? Arrange(PageDocument page, SourceRegion region, TextObject text,
        BalloonSafeArea area, string[] protectedWords, CancellationToken token, int? preferredSize = null)
    {
        var frame = area.Frame ?? new BalloonBounds(region.X, region.Y, region.Width, region.Height);
        // Re-running the command starts at the same page scale, never 150% of the last result.
        var initial = text with { X = frame.X, Y = frame.Y, Width = frame.Width, Height = frame.Height,
            FontSize = TextObject.InitialFontSize(page.PixelWidth), Wrap = null };
        return ThaiBalloonLayout.Arrange(area, initial, protectedWords, token, preferredSize);
    }

    private readonly record struct Dialogue(SourceRegion Region, TextObject Placed, double Area, SpeechCue? Speech);

    private static IEnumerable<(SourceRegion Region, TextObject Placed)> Refine(SKBitmap image, PageDocument page,
        List<Dialogue> dialogue, string[] words, CancellationToken token, DialogueScale? project, DialogueContext context,
        Dictionary<Guid, Emphasis>? evidence = null)
    {
        if (dialogue.Count == 0) yield break;
        var normal = BalanceDialogue(image, page, dialogue, words, token, project).ToDictionary(p => p.Region.Id, p => p.Placed);
        var emphasis = evidence ?? SourceEmphasis.Analyze(context, page, image, token);
        foreach (var (region, placed, _, speech) in dialogue)
        {
            var current = normal.GetValueOrDefault(region.Id, placed);
            var visual = emphasis.GetValueOrDefault(region.Id);
            var factor = SourceEmphasis.Combine(visual, speech);
            if ((!current.Bold || SourceEmphasis.ShouldBold(visual, speech)) && factor != 1)
            {
                var floor = Math.Min(current.FontSize, Mcp.McpWorkspaceBridge.ReadableMinimumFontSize(page.PixelWidth));
                var target = (int)Math.Clamp(Math.Round(current.FontSize * factor), floor, 999);
                var area = BalloonSafeArea.Analyze(image, page, region, current.OutlineWidth, token);
                if (area != null)
                {
                    // Retry halfway toward the known-safe layout before giving up on the emphasis.
                    foreach (var size in new[] { target, (int)Math.Round((target + current.FontSize) / 2) }.Distinct())
                    {
                        if (size == current.FontSize || Arrange(page, region, current, area, words, token, size) is not { } next ||
                            McpLettering.Awkward(next)) continue;
                        current = next;
                        break;
                    }
                }
            }
            yield return (region, current);
        }
    }

    private static IEnumerable<(SourceRegion Region, TextObject Placed)> BalanceDialogue(SKBitmap image,
        PageDocument page, List<Dialogue> dialogue, string[] words, CancellationToken token, DialogueScale? project)
    {
        foreach (var group in dialogue.Where(p => DialogueScale.IsDialogue(p.Placed))
                 .GroupBy(p => p.Placed.FontFamily))
        {
            var sparse = group.Count() < 3;
            if (sparse && project == null) continue;
            var median = DialogueScale.Median(group.Select(p => p.Placed.FontSize));
            var basis = project?.PageSize(page.PixelWidth, median) ?? median;
            var averageArea = group.Average(p => p.Area);
            var minimum = Mcp.McpWorkspaceBridge.ReadableMinimumFontSize(page.PixelWidth);
            foreach (var (region, placed, usableArea, _) in group)
            {
                token.ThrowIfCancellationRequested();
                // Font size is a length. Doubling both balloon dimensions quadruples its area.
                var relative = sparse && region.Balloon is { } box
                    ? Math.Sqrt(box.Width * box.Height) / (project!.Balloon * page.PixelWidth)
                    : Math.Sqrt(usableArea / averageArea);
                var scale = project == null ? Math.Clamp(relative, .9, 1.5) : Math.Clamp(relative, .85, 1.3);
                var target = (int)Math.Clamp(Math.Round(basis * scale), minimum, 999);
                if (placed.FontSize == target || (project == null && placed.FontSize < target && scale <= 1)) continue;
                // Rebuild only the affected masks instead of retaining a flood-fill buffer per balloon.
                var area = BalloonSafeArea.Analyze(image, page, region, placed.OutlineWidth, token);
                if (area is not null && Arrange(page, region, placed, area, words, token, target) is { } next &&
                    !McpLettering.Awkward(next))
                    yield return (region, next);
            }
        }
    }

    // Scan geometry without loading artwork. Sample at most nine translated pages, one bitmap at a time.
    internal static DialogueScale? MeasureProject(DialogueContext context, string[] words, CancellationToken token)
    {
        if (context.Saved != null || context.Pages.IsDefaultOrEmpty || context.Pages.Length < 2) return context.Saved;
        var balloons = new List<double>();
        var candidates = new List<PageDocument>();
        foreach (var page in context.Pages)
        {
            token.ThrowIfCancellationRequested();
            if (page.Regions.IsEmpty) continue;
            var texts = page.Texts.ToDictionary(t => t.Id);
            var lengths = new List<double>();
            var count = 0;
            foreach (var region in page.Regions)
            {
                if (region.Kind != TextRegionKind.Balloon || region.Balloon is not { } box || !box.IsInside(page)) continue;
                var length = Math.Sqrt(box.Width * box.Height) / page.PixelWidth;
                if (length is < .04 or > .6) continue;
                if (region.TextId is { } id && texts.TryGetValue(id, out var text))
                {
                    if (!CanArrange(region, text) || !DialogueScale.IsDialogue(text)) continue;
                    count++;
                }
                lengths.Add(length);
            }
            if (lengths.Count > 0) balloons.Add(DialogueScale.Median(lengths));
            if (count >= 2) candidates.Add(page);
        }
        if (balloons.Count < 2) return null;
        var typical = DialogueScale.Median(balloons);
        var sizes = new List<double>();
        var samples = Math.Min(9, candidates.Count);
        for (var i = 0; samples >= 2 && i < samples; i++)
        {
            token.ThrowIfCancellationRequested();
            var page = candidates[i * (candidates.Count - 1) / (samples - 1)];
            try
            {
                var local = ArrangePage(page, page.Texts, words, token, null);
                var values = page.Texts.Where(t => local.ContainsKey(t.Id) && DialogueScale.IsDialogue(t))
                    .Select(t => local[t.Id].FontSize / page.PixelWidth).Where(s => s is >= .012 and <= .05).ToArray();
                if (values.Length >= 2) sizes.Add(DialogueScale.Median(values));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException)
            {
                // An unreadable sample must not block lettering on another page.
            }
        }
        var font = sizes.Count >= 2 ? DialogueScale.Median(sizes) : Math.Clamp(typical / 6, .025, .04);
        return new(font, typical);
    }

    internal static Task<Dictionary<Guid, BalloonPlacement>> ReflowAsync(PageDocument page,
        IReadOnlyList<TextObject> targets, StoryContext story, string language, DialogueContext context,
        CancellationToken token) => Task.Run(() =>
    {
        var reference = PageTranslation.Reference(context.Pages, story, page.Id, language, forLayout: true);
        var words = McpLettering.ProtectedWords(reference, null);
        return ArrangePage(page, targets, words, token, MeasureProject(context, words, token), context);
    }, token);

    internal static Task<Dictionary<Guid, BalloonPlacement>> ReflowAsync(PageDocument page,
        IReadOnlyList<TextObject> targets, string[] protectedWords, CancellationToken token,
        DialogueContext context = default) => Task.Run(() => ArrangePage(page, targets, protectedWords, token,
            MeasureProject(context, protectedWords, token), context), token);

    internal static Dictionary<Guid, BalloonPlacement> ArrangePage(PageDocument page, IReadOnlyList<TextObject> targets,
        string[] protectedWords, CancellationToken token, DialogueScale? scale, DialogueContext context = default)
    {
        var results = new Dictionary<Guid, BalloonPlacement>();
        var pairs = page.Regions.Join(targets, r => r.TextId, t => (Guid?)t.Id, (r, t) => (r, t))
            .Where(p => p.t.Angle.GetValueOrDefault() == 0 && CanArrange(p.r, p.t)).ToArray();
        if (pairs.Length == 0) return results;
        // A deliberate line repeated in another balloon is useful local segmentation evidence.
        protectedWords = protectedWords.Concat(page.Texts.Where(t => t.Text.Contains('\n'))
            .SelectMany(t => t.Text.Split('\n', StringSplitOptions.TrimEntries))
            .Where(line => line.Length is >= 2 and <= 48 && pairs.Any(p => p.t.Text.Contains(line, StringComparison.Ordinal))))
            .Distinct(StringComparer.Ordinal).ToArray();
        SkiaBuffers.RecordDecode();
        using var image = SKBitmap.Decode(page.Artwork.Span);
        if (image is null) return results;
        var dialogue = new List<Dialogue>();
        foreach (var (region, text) in pairs)
        {
            token.ThrowIfCancellationRequested();
            var area = BalloonSafeArea.Analyze(image, page, region, text.OutlineWidth, token);
            if (area is null) continue;
            if (Arrange(page, region, text, area, protectedWords, token) is not { } placed)
            {
                // If the contour is inconclusive, keep the existing frame and only repair broken terms.
                if (!McpLettering.SplitsTerm(text, protectedWords)) continue;
                var floor = Math.Max(Mcp.McpWorkspaceBridge.ReadableMinimumFontSize(page.PixelWidth), text.FontSize * .78);
                for (var size = Math.Floor(text.FontSize); size >= floor && size > text.FontSize - 16; size--)
                {
                    token.ThrowIfCancellationRequested();
                    var candidate = text with { FontSize = size, Wrap = null };
                    if (McpLettering.SplitsTerm(candidate, protectedWords) || TextFitting.Overflows(candidate)) continue;
                    var placement = new BalloonPlacement(new(text.X, text.Y, text.Width, text.Height), size, null);
                    if (placement.Valid(page, text)) results.Add(text.Id, placement);
                    break;
                }
                continue;
            }
            results.Add(text.Id, new(new(placed.X, placed.Y, placed.Width, placed.Height), placed.FontSize, placed.Wrap));
            dialogue.Add(new(region, placed, area.UsableArea, region.Speech?.Current(region, text)));
        }
        foreach (var (_, next) in Refine(image, page, dialogue, protectedWords, token, scale, context))
            results[next.Id] = new(new(next.X, next.Y, next.Width, next.Height), next.FontSize, next.Wrap);
        if (scale != null)
            foreach (var item in dialogue)
                results[item.Placed.Id] = results[item.Placed.Id] with { Dialogue = scale };
        return results;
    }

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
        var bgra = SkiaBuffers.BgraSpan(image);
        var rowBytes = image.RowBytes;
        Span<int> samples = stackalloc int[1024];
        var count = 0;
        for (var row = 0; row < 32; row++)
        for (var column = 0; column < 32; column++)
        {
            var x = (int)(left + (column + .5) * (right - left) / 32);
            var y = (int)(top + (row + .5) * (bottom - top) / 32);
            if (x < 0 || x >= image.Width || y < 0 || y >= image.Height) continue;
            var inside = x >= region.X && x < region.X + region.Width && y >= region.Y && y < region.Y + region.Height;
            if (useBalloonMargin == inside) continue;
            var color = SkiaBuffers.ReadPixel(image, bgra, rowBytes, x, y);
            samples[count++] = ((2126 * color.Red + 7152 * color.Green + 722 * color.Blue) / 10000 * color.Alpha + 255 * (255 - color.Alpha)) / 255;
        }
        var used = samples[..count];
        used.Sort();
        var brightness = count == 0 ? 255 : used[count / 2];
        var mixed = count > 0 && used[count / 5] < contrastThreshold &&
            used[count * 4 / 5] > contrastThreshold;
        var outside = kind.IsOutsideBalloon();
        // Black ink with a white keyline stays legible across detailed artwork.
        var lightInk = brightness < contrastThreshold && (!outside || !mixed);
        var outline = outside || mixed ? Math.Clamp(Math.Min(region.Width, region.Height) * .045, 1, 4) : 0;
        return new(lightInk ? White : Black, kind == TextRegionKind.SoundEffect, outline, lightInk ? Black : White);
    }
}

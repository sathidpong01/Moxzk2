using System.Text.Json;
using System.Text.RegularExpressions;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using SkiaSharp;

namespace Moxzk.Desktop.Mcp;

public sealed partial class McpWorkspaceBridge
{
    private static bool SuspiciousSource(string source) => SuspiciousSourceRegex().IsMatch(source);

    [GeneratedRegex(@"[\u3400-\u9fff](?:n(?=[!！?？。…\s""”]|$)|[：:](?=[!！?？。…\s""”\u3400-\u9fff]|$))", RegexOptions.CultureInvariant)]
    private static partial Regex SuspiciousSourceRegex();

    private static bool NeedsImage(SourceRegion r) =>
        r.Kind != TextRegionKind.BackgroundText && (string.IsNullOrWhiteSpace(r.Source) ||
            r.TextId == null && (SuspiciousSource(r.Source) || r.Kind.IsOutsideBalloon()));

    private static Guid[] TranslationWithoutClean(PageDocument page) =>
        page.Regions.Where(r => MainWindow.HasReplacement(page, r) && !LocalClean.HasMatchingPatch(page, r))
            .Select(r => r.Id).ToArray();

    private static Guid[] CleanWithoutTranslation(PageDocument page) =>
        page.Regions.Where(r => !MainWindow.HasReplacement(page, r) && LocalClean.HasMatchingPatch(page, r))
            .Select(r => r.Id).ToArray();

    internal static bool SameDialogueArea(SourceRegion a, SourceRegion b)
    {
        var width = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
        var height = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
        return width > 0 && height > 0 && width * height >= .60 * Math.Min(a.Width * a.Height, b.Width * b.Height);
    }

    private static SourceRegion? DuplicateCandidate(PageDocument page, SourceRegion r) =>
        r.Kind is TextRegionKind.Balloon or TextRegionKind.Aside or TextRegionKind.FreeText
            ? page.Regions.FirstOrDefault(other => other.Id != r.Id && other.Kind == r.Kind && SameDialogueArea(r, other))
            : null;

    internal static object[]? VisualReview(PageDocument page)
    {
        var items = page.Regions.Select(r => (r, duplicate: r.TextId == null ? DuplicateCandidate(page, r) : null))
            .Where(pair => NeedsImage(pair.r) || pair.duplicate != null).Select(pair =>
        {
            var r = pair.r;
            return (object)new
            {
                regionId = r.Id,
                possibleDuplicateOf = pair.duplicate?.Id,
                reason = pair.duplicate != null ? "checkDuplicate" : string.IsNullOrWhiteSpace(r.Source) ? "unread" :
                    ArtworkFit.NarrowColumn(r) ? "checkColumns" : SuspiciousSource(r.Source) ? "possiblePunctuation" : "outsideBalloon",
                kind = r.Kind.ToString(),
                overlapsDialogue = r.Kind.IsOutsideBalloon() && page.Regions.Any(b => b.Kind == TextRegionKind.Balloon &&
                    b.X < r.X + r.Width && b.X + b.Width > r.X && b.Y < r.Y + r.Height && b.Y + b.Height > r.Y),
                needsVisualOcr = true,
                existingPatch = LocalClean.HasMatchingPatch(page, r)
            };
        }).ToArray();
        return items.Length == 0 ? null : items;
    }

    // One numbered sheet keeps handwritten effects and their immediate surroundings together.
    private static McpWireResponse ReviewSheet(PageDocument page, SKBitmap source, List<SourceRegion> regions,
        bool overlay, int maxWidth, long budget, CancellationToken token)
    {
        const int cell = 320;
        var cols = Math.Min(3, regions.Count);
        using var sheet = new SKBitmap(cols * cell, ((regions.Count + cols - 1) / cols) * cell);
        using var canvas = new SKCanvas(sheet);
        canvas.Clear(new SKColor(38, 41, 46));
        using var label = new SKPaint { Color = SKColors.White, IsAntialias = true };
        using var font = new SKFont(SKTypeface.Default, 21);
        using var image = SKImage.FromBitmap(source);
        for (int i = 0; i < regions.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var r = regions[i];
            var left = i % cols * cell;
            var top = i / cols * cell;
            var pad = ArtworkFit.NarrowColumn(r) ? Math.Clamp(r.Width, 20, 96) : 20;
            var bounds = new SKRect((float)Math.Max(0, r.X - pad), (float)Math.Max(0, r.Y - 20),
                (float)Math.Min(source.Width, r.X + r.Width + pad), (float)Math.Min(source.Height, r.Y + r.Height + 20));
            var scale = Math.Min((cell - 8) / bounds.Width, (cell - 36) / bounds.Height);
            var w = bounds.Width * scale;
            var h = bounds.Height * scale;
            canvas.DrawText($"#{i + 1}", left + 8, top + 23, SKTextAlign.Left, font, label);
            canvas.DrawImage(image, bounds, SKRect.Create(left + (cell - w) / 2, top + 30 + (cell - 34 - h) / 2, w, h),
                new SKSamplingOptions(SKFilterMode.Linear));
        }
        canvas.Flush();
        var (bytes, width, height) = EncodeImageWithinBudget(sheet, maxWidth, budget, SKEncodedImageFormat.Png, 100, token);
        if (bytes == null) return McpWireResponse.Failure("ภาพรวมกรอบใหญ่เกินไป · ลดจำนวนกรอบ");
        var meta = JsonSerializer.Serialize(new
        {
            pageId = page.Id, includeOverlay = overlay, renderedWidth = width, renderedHeight = height,
            tiles = regions.Select((r, i) => new { number = i + 1, regionId = r.Id, r.X, r.Y, r.Width, r.Height, expectedSource = r.Source })
        }, McpProtocol.PayloadJson);
        return McpWireResponse.SuccessBlocks(new McpContentBlock("image", Data: Convert.ToBase64String(bytes), MimeType: "image/png"),
            new McpContentBlock("text", Text: meta));
    }
}

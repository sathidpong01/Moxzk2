using System.Runtime.CompilerServices;
using Avalonia;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using SkiaSharp;

namespace Moxzk.Desktop.Imaging;

internal static class ArtworkFit
{
    // Editing a record creates a new instance. Never reposition manual or reopened lettering.
    private static readonly ConditionalWeakTable<TextObject, object> Generated = new();
    internal static void Track(TextObject text) => Generated.GetOrCreateValue(text);
    internal static bool CanMove(TextObject text) => text.Angle.GetValueOrDefault() == 0 && Generated.TryGetValue(text, out _);

    internal sealed record Finding(Guid RegionId, Guid TextId, string Type, string Suggestion)
    {
        public string Severity => Type switch
        {
            "overflow" or "textCollision" or "translationWithoutClean" or "damagedBackground" => "high",
            "complexBackground" or "smallRelativeFont" => "info",
            _ => "warning"
        };
        public string Category => Type switch
        {
            "damagedBackground" or "possibleResidualInk" or "complexBackground" => "image",
            "translationWithoutClean" or "incompleteTextBounds" => "completeness",
            _ => "layout"
        };
    }
    internal sealed record Result(List<Finding> Issues, Dictionary<Guid, int> Shifts)
    {
        internal int CheckedRegions { get; set; }
        internal Dictionary<Guid, double> ReducedSizes { get; } = [];
    }

    internal static SKBitmap Composite(PageDocument page, CancellationToken token)
    {
        using var original = DecodeOriginal(page, token);
        return Composite(page, original, token);
    }

    internal static SKBitmap DecodeOriginal(PageDocument page, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        SkiaBuffers.RecordDecode();
        return SKBitmap.Decode(page.Artwork.Span) ?? throw new InvalidDataException("เปิดภาพไม่ได้");
    }

    internal static SKBitmap Composite(PageDocument page, SKBitmap original, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var bitmap = new SKBitmap(page.PixelWidth, page.PixelHeight);
        try
        {
            using var canvas = new SKCanvas(bitmap);
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(original, 0, 0);
            foreach (var patch in page.Patches) Draw(patch.Image, patch.X, patch.Y);
            foreach (var tile in page.Paint) Draw(tile.Image, tile.X, tile.Y);
            void Draw(ReadOnlyMemory<byte> bytes, int x, int y)
            {
                token.ThrowIfCancellationRequested();
                SkiaBuffers.RecordDecode();
                using var image = SKBitmap.Decode(bytes.Span) ?? throw new InvalidDataException("เปิดชั้นแก้ภาพไม่ได้");
                canvas.DrawBitmap(image, x, y);
            }
            return bitmap;
        }
        catch { bitmap.Dispose(); throw; }
    }

    private static Rect[] Lines(TextObject text)
    {
        using var layout = PageDrawing.CreateTextLayout(text);
        var offset = TextFitting.DrawingOffset(text, layout) + new Vector(text.X, text.Y);
        return LetteringOutline.Shape(layout).Children.Select(g => g.Bounds.Translate(offset).TransformToAABB(text.Rotation()))
            .Where(b => b.Width > 0 && b.Height > 0).ToArray();
    }

    internal static bool NarrowColumn(SourceRegion r) =>
        r.Kind.IsOutsideBalloon() && r.Height > r.Width * 2 && r.Width >= 8 &&
        r.Source.Count(c => c is >= 'ぁ' and <= 'ヿ' or >= '一' and <= '鿿') * r.Width > r.Height * 3;

    private static bool AdjacentInk(SKBitmap image, SourceRegion r, CancellationToken token)
    {
        var bgra = SkiaBuffers.BgraSpan(image);
        var rowBytes = image.RowBytes;
        int top = Math.Max(0, (int)r.Y), bottom = Math.Min(image.Height, (int)(r.Y + r.Height));
        if (bottom <= top) return false;
        // Use the narrow column's width as a local scale, leaving one extra scan row at either end.
        int margin = Math.Clamp((int)Math.Round(r.Width / 15), 2, 12);
        int spanTop = top - margin;
        int spanBottom = bottom + margin;
        int searchTop = Math.Max(0, spanTop - 1);
        int searchBottom = Math.Min(image.Height, spanBottom + 2);
        int limit = (int)Math.Min(96, r.Width);
        foreach (int side in new[] { -1, 1 })
        {
            int bandLeft = side < 0 ? Math.Max(0, (int)r.X - limit) : (int)(r.X + r.Width) + 1;
            int bandRight = side < 0 ? (int)r.X : Math.Min(image.Width, (int)(r.X + r.Width) + limit + 1);
            int width = bandRight - bandLeft;
            int height = searchBottom - searchTop;
            if (width <= 0 || height <= 0) continue;

            var state = new byte[width * height]; // 0 = light, 1 = dark unvisited, 2 = kept, 3 = excluded
            for (int y = 0; y < height; y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = 0; x < width; x++)
                    if (ResidualInk.Dark(SkiaBuffers.ReadPixel(image, bgra, rowBytes, bandLeft + x, searchTop + y)))
                        state[y * width + x] = 1;
            }

            var queue = new List<int>();
            for (int seed = 0; seed < state.Length; seed++)
            {
                if (state[seed] != 1) continue;
                queue.Clear();
                state[seed] = 2;
                queue.Add(seed);
                int minY = int.MaxValue, maxY = int.MinValue;
                for (int idx = 0; idx < queue.Count; idx++)
                {
                    if ((idx & 255) == 0) token.ThrowIfCancellationRequested();
                    int pos = queue[idx];
                    int x = pos % width;
                    int y = pos / width;
                    int imgY = searchTop + y;
                    if (imgY < minY) minY = imgY;
                    if (imgY > maxY) maxY = imgY;
                    for (int ny = Math.Max(0, y - 1); ny <= Math.Min(height - 1, y + 1); ny++)
                    for (int nx = Math.Max(0, x - 1); nx <= Math.Min(width - 1, x + 1); nx++)
                    {
                        int n = ny * width + nx;
                        if (state[n] != 1) continue;
                        state[n] = 2;
                        queue.Add(n);
                    }
                }
                // Ignore continuous contours (hair, panel borders) extending outside the padded column.
                if (minY < spanTop || maxY > spanBottom || (minY == 0 && maxY == image.Height - 1))
                    foreach (var pos in queue) state[pos] = 3;
            }

            int columns = 0;
            for (int x = 0; x < width; x++)
            {
                int count = 0, bands = 0;
                for (int imgY = top; imgY < bottom; imgY++)
                    if (state[(imgY - searchTop) * width + x] == 2)
                    {
                        count++;
                        bands |= 1 << ((imgY - top) * 3 / (bottom - top));
                    }
                if (bands == 7 && count > r.Height * .18 && count < r.Height * .85 && ++columns >= Math.Max(2, Math.Round(margin * .75))) return true;
            }
        }
        return false;
    }

    internal static Result Inspect(PageDocument page, SKBitmap clean, bool adjust, CancellationToken token, SKBitmap? original = null)
    {
        var result = new Result([], []);
        using var decoded = original is null && !adjust && !page.Patches.IsEmpty ? SKBitmap.Decode(page.Artwork.Span) : null;
        original ??= decoded;
        var cleanBgra = SkiaBuffers.BgraSpan(clean);
        var cleanRow = clean.RowBytes;
        var boxes = new Dictionary<Guid, Rect>();
        foreach (var t in page.Texts)
            boxes[t.Id] = t.RotatedBounds().Inflate(t.OutlineWidth + 1);
        var dialogue = page.Regions.Where(r => r.Kind == TextRegionKind.Balloon).Select(r => r.TextId).ToHashSet();
        var sizes = page.Texts.Where(t => dialogue.Contains(t.Id)).Select(t => t.FontSize).Order().ToArray();
        foreach (var r in page.Regions)
        {
            token.ThrowIfCancellationRequested();
            if (r.Kind == TextRegionKind.BackgroundText || r.TextId is not { } id ||
                page.Texts.FirstOrDefault(t => t.Id == id) is not { } text) continue;
            result.CheckedRegions++;
            void Warn(string type, string suggestion) => result.Issues.Add(new(r.Id, id, type, suggestion));
            if (text.FontSize < Mcp.McpWorkspaceBridge.ReadableMinimumFontSize(page.PixelWidth) - .001)
                Warn("smallFont", "shorten");
            else if (r.Kind == TextRegionKind.Balloon && sizes.Length >= 3 && text.FontSize < sizes[sizes.Length / 2] * .65)
                Warn("smallRelativeFont", "checkEmphasis");
            if (TextFitting.Overflows(page, text)) Warn("overflow", "shorten");
            if (!adjust && McpLettering.Awkward(text)) Warn("awkwardLineBreak", "reflow");
            if (NarrowColumn(r) && AdjacentInk(clean, r, token)) Warn("incompleteTextBounds", "checkColumns");
            if (!LocalClean.HasMatchingPatch(page, r))
            {
                Warn("translationWithoutClean", "inspectOriginal");
                continue;
            }
            if (r.Width * r.Height > 1024 * 1024) { Warn("largeRegion", "inspect"); continue; }
            var lines = Lines(text);
            if (lines.Length == 0) continue;
            var margin = Math.Clamp(text.FontSize * .08 + text.OutlineWidth, 2, 12);
            var ink = new List<Point>();
            int white = 0, total = 0;
            var inspect = new Rect(r.X, r.Y, r.Width, r.Height);
            if (CanMove(text) && r.Kind is TextRegionKind.Balloon or TextRegionKind.Aside)
                inspect = inspect.Union(new Rect(text.X, text.Y, text.Width, text.Height));
            for (int y = (int)inspect.Y; y < Math.Min(clean.Height, inspect.Bottom); y++)
            {
                token.ThrowIfCancellationRequested();
                for (int x = (int)inspect.X; x < Math.Min(clean.Width, inspect.Right); x++)
                {
                    var pixel = SkiaBuffers.ReadPixel(clean, cleanBgra, cleanRow, x, y);
                    total++;
                    if (ResidualInk.White(pixel)) white++;
                    if (ink.Count < 4001 && ResidualInk.Dark(pixel)) ink.Add(new Point(x, y));
                }
            }
            var complex = white < total * .75 || ink.Count > 4000;
            // A lost outline can make a damaged crop look deceptively blank.
            if (!adjust && original != null && (complex || r.Kind is TextRegionKind.Aside or TextRegionKind.FreeText) &&
                ResidualInk.Damaged(original, clean, r, 0, 0, token))
                Warn("damagedBackground", "repair");
            if (complex)
            {
                Warn("complexBackground", "inspect");
                continue;
            }
            if (ink.Count == 0) continue;
            // Ignore panel edges and contours continuing outside the region.
            var search = new SKRectI(Math.Max(0, (int)r.X - 4), Math.Max(0, (int)r.Y - 4),
                Math.Min(clean.Width, (int)(r.X + r.Width) + 4), Math.Min(clean.Height, (int)(r.Y + r.Height) + 4));
            var parts = DetachedTextTail.ReadComponents(clean, null, search, token);
            // Nearby fragments of an edge-crossing contour are often hair, a sign or a panel.
            var contours = parts.Where(c => c.Bounds.Width + c.Bounds.Height >= 9 &&
                (c.Bounds.Left <= r.X || c.Bounds.Right >= r.X + r.Width ||
                 c.Bounds.Top <= r.Y || c.Bounds.Bottom >= r.Y + r.Height)).Select(c => c.Bounds).ToArray();
            if (parts.Any(c =>
                c.Pixels.Count >= 5 && !contours.Any(b => b.Left - 4 < c.Bounds.Right && b.Right + 4 > c.Bounds.Left &&
                    b.Top - 4 < c.Bounds.Bottom && b.Bottom + 4 > c.Bounds.Top) && c.Bounds.Top > search.Top && c.Bounds.Left > search.Left &&
                c.Bounds.Right < search.Right && c.Bounds.Bottom < search.Bottom &&
                c.Bounds.MidX >= r.X && c.Bounds.MidX < r.X + r.Width && c.Bounds.MidY >= r.Y && c.Bounds.MidY < r.Y + r.Height))
                Warn("possibleResidualInk", "inspectClean");
            bool Hits(int dy) => lines.Any(line =>
            {
                var bounds = line.Translate(new Vector(0, dy)).Inflate(margin);
                return ink.Any(p => bounds.Contains(p));
            });
            if (!Hits(0)) continue;
            if (adjust && CanMove(text) && r.Kind is TextRegionKind.Balloon or TextRegionKind.Aside && !TextFitting.Overflows(text))
            {
                var english = r.Kind == TextRegionKind.Balloon && r.Source.Count(char.IsAsciiLetter) >= 3 && text.Text.Length <= 512 &&
                    !result.Issues.Any(i => i.RegionId == r.Id && i.Type == "possibleResidualInk");
                var floor = Math.Max(Mcp.McpWorkspaceBridge.ReadableMinimumFontSize(page.PixelWidth), Math.Ceiling(text.FontSize * (r.Height < 4 * text.FontSize ? .70 : .80)));
                for (int attempt = 0; attempt <= (english ? 3 : 0); attempt++)
                {
                    token.ThrowIfCancellationRequested();
                    var candidate = text;
                    if (attempt > 0)
                    {
                        var size = Math.Floor(text.FontSize - (text.FontSize - floor) * attempt / 3);
                        if (size >= text.FontSize || size < floor) break;
                        candidate = text with { FontSize = size };
                        if (McpLettering.Awkward(candidate) && !McpLettering.Awkward(text)) continue;
                        lines = Lines(candidate);
                        if (lines.Length == 0) continue;
                    }
                    var limit = english ? Math.Min(r.Height * .5, 160) : Math.Min(r.Height * .3, text.FontSize * 2);
                    for (int distance = attempt == 0 ? 2 : 0; distance <= limit; distance += 2)
                    {
                        foreach (var dy in new[] { -distance, distance })
                        {
                            var moved = candidate with { Y = text.Y + dy, Height = text.Height - dy };
                            if (moved.Y < r.Y + margin || moved.Height <= 0 ||
                                lines.Any(b => b.Bottom + dy > r.Y + r.Height - margin) ||
                                Hits(dy) || TextFitting.Overflows(moved)) continue;
                            var bounds = lines.Aggregate((a, b) => a.Union(b)).Translate(new Vector(0, dy)).Inflate(margin);
                            if (boxes.Any(pair => pair.Key != id && pair.Value.Intersects(bounds))) continue;
                            result.Shifts[id] = dy;
                            if (attempt > 0) result.ReducedSizes[id] = candidate.FontSize;
                            boxes[id] = bounds;
                            break;
                        }
                        if (result.Shifts.ContainsKey(id)) break;
                    }
                    if (result.Shifts.ContainsKey(id)) break;
                }
            }
            if (!result.Shifts.ContainsKey(id)) Warn("artworkCollision", "reposition");
        }
        return result;
    }
}

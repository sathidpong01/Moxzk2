using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Desktop.Imaging;

public sealed class GoogleImageBudgetException() : TranslationException("ภาพหนึ่งกรอบเกินขนาดคำขอ · ลดพื้นที่กรอบหรือเพิ่มงบภาพ");

public sealed record GoogleImagePart(Guid? RegionId, byte[] Png, bool Overview = false, string MimeType = "image/png");
public sealed record GoogleVisualInput(ImmutableArray<GoogleImagePart> Parts, string Stamp, int MaximumMiB = 8, string PageLayout = "")
{
    public ImmutableArray<SourceRegion> LayoutRegions { get; init; } = [];
    public int LayoutPageWidth { get; init; }
    public int LayoutPageHeight { get; init; }

    public object Input(string text, IReadOnlyDictionary<Guid, string>? idMap = null)
    {
        var input = new List<object> { new { type = "text", text } };
        var layout = PageLayout;
        if (idMap is not null && !LayoutRegions.IsDefaultOrEmpty && LayoutPageWidth > 0 && LayoutPageHeight > 0)
        {
            layout = JsonSerializer.Serialize(LayoutRegions.Select(r => new
            {
                id = idMap.TryGetValue(r.Id, out var shortId) ? shortId : r.Id.ToString(),
                x = Math.Round(r.X / LayoutPageWidth, 4),
                y = Math.Round(r.Y / LayoutPageHeight, 4),
                w = Math.Round(r.Width / LayoutPageWidth, 4),
                h = Math.Round(r.Height / LayoutPageHeight, 4)
            }));
        }
        if (layout.Length != 0)
            input.Add(new { type = "text", text = "Text block positions on the following full page (normalized from top left), keyed by dialogue id: " + layout });
        foreach (var part in Parts)
        {
            var label = part.Overview
                ? "Original page overview, context only."
                : "Original crop for region id " + (part.RegionId is { } rid && idMap is not null && idMap.TryGetValue(rid, out var shortId) ? shortId : part.RegionId?.ToString());
            input.Add(new { type = "text", text = label });
            input.Add(new { type = "image", mime_type = part.MimeType, data = Convert.ToBase64String(part.Png) });
        }
        return input;
    }
}

public static class GoogleImageInput
{
    public const int TranslationPageMaxDimension = 1024;
    public const int TranslationPageJpegQuality = 82;

    internal static Task<GoogleVisualInput> PreparePageAsync(PageDocument page, IReadOnlyList<SourceRegion> regions,
        int maximumMiB, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        var layout = JsonSerializer.Serialize(regions.Select(r => new
        {
            id = r.Id, x = Math.Round(r.X / page.PixelWidth, 4), y = Math.Round(r.Y / page.PixelHeight, 4),
            w = Math.Round(r.Width / page.PixelWidth, 4), h = Math.Round(r.Height / page.PixelHeight, 4)
        }));
        var budget = maximumMiB * 1024L * 1024 - 256 * 1024 - Encoding.UTF8.GetByteCount(layout);
        var stamp = Stamp(page, regions, overview: true);

        using var source = SKBitmap.Decode(page.Artwork.ToArray()) ?? throw new TranslationException("อ่านภาพต้นฉบับไม่ได้");
        var maxSide = Math.Max(source.Width, source.Height);
        var initialScale = maxSide > TranslationPageMaxDimension ? (double)TranslationPageMaxDimension / maxSide : 1.0;

        for (var scale = initialScale; scale >= initialScale * 0.25; scale *= 0.8)
        {
            token.ThrowIfCancellationRequested();
            var targetWidth = Math.Max(1, (int)Math.Round(source.Width * scale));
            var targetHeight = Math.Max(1, (int)Math.Round(source.Height * scale));
            SKBitmap? resized = null;
            try
            {
                var bitmapToEncode = source;
                if (targetWidth != source.Width || targetHeight != source.Height)
                {
                    resized = source.Resize(new SKImageInfo(targetWidth, targetHeight), new SKSamplingOptions(SKFilterMode.Linear));
                    if (resized is null) continue;
                    bitmapToEncode = resized;
                }
                using var encoded = bitmapToEncode.Encode(SKEncodedImageFormat.Jpeg, TranslationPageJpegQuality);
                token.ThrowIfCancellationRequested();
                if (encoded is not null && 4L * ((encoded.Size + 2) / 3) + 256 <= budget)
                {
                    return new GoogleVisualInput([new(null, encoded.ToArray(), true, "image/jpeg")], stamp, maximumMiB, layout)
                    {
                        LayoutRegions = [.. regions],
                        LayoutPageWidth = page.PixelWidth,
                        LayoutPageHeight = page.PixelHeight
                    };
                }
            }
            finally { resized?.Dispose(); }
        }
        throw new TranslationException("ภาพเต็มหน้าเกินขนาดคำขอ · เพิ่มขนาดคำขอหรือปิดแนบภาพตอนแปล");
    }, token);

    public static async Task<IReadOnlyList<(SourceRegion[] Regions, GoogleVisualInput Visual)>> GroupsAsync(PageDocument page,
        IReadOnlyList<SourceRegion> regions, bool overview, int crops, int maximumMiB, CancellationToken token)
    {
        var result = new List<(SourceRegion[], GoogleVisualInput)>();
        async Task Prepare(SourceRegion[] group)
        {
            try { result.Add((group, await PrepareAsync(page, group, overview, maximumMiB, token))); }
            catch (GoogleImageBudgetException) when (group.Length > 1)
            { await Prepare(group[..(group.Length / 2)]); await Prepare(group[(group.Length / 2)..]); }
        }
        foreach (var group in regions.Chunk(crops)) await Prepare(group);
        return result;
    }
    public static string Stamp(PageDocument page, IEnumerable<SourceRegion> regions, bool overview) => PageTranslation.Hash(new
    { page.Id, artwork = Convert.ToHexString(SHA256.HashData(page.Artwork.Span)), overview,
        crops = regions.Select(r => new { r.Id, r.X, r.Y, r.Width, r.Height }).ToArray() });

    public static Task<GoogleVisualInput> PrepareAsync(PageDocument page, IReadOnlyList<SourceRegion> regions, bool overview,
        int maximumMiB, CancellationToken token = default) => Task.Run(() =>
    {
        if (regions.Count is < 1 or > 64 || maximumMiB is < 1 or > 16 || page.Artwork.IsEmpty ||
            page.Artwork.Length > 64 * 1024 * 1024 || (long)page.PixelWidth * page.PixelHeight > 32_000_000)
            throw new TranslationException("ภาพหรือจำนวนกรอบเกินขนาด · เลือกชุดเล็กลง");
        token.ThrowIfCancellationRequested();
        using var source = SKBitmap.Decode(page.Artwork.ToArray()) ?? throw new TranslationException("อ่านภาพต้นฉบับไม่ได้");
        if (source.Width != page.PixelWidth || source.Height != page.PixelHeight) throw new TranslationException("ขนาดภาพต้นฉบับไม่ตรงกับหน้า");
        var parts = ImmutableArray.CreateBuilder<GoogleImagePart>();
        foreach (var region in regions)
        {
            token.ThrowIfCancellationRequested();
            if (!double.IsFinite(region.X + region.Y + region.Width + region.Height) || region.X < 0 || region.Y < 0 ||
                region.Width < 1 || region.Height < 1 || region.X + region.Width > source.Width + .001 || region.Y + region.Height > source.Height + .001)
                throw new TranslationException("กรอบสำหรับภาพ AI ต้องอยู่ภายในหน้าต้นฉบับ");
            var box = new SKRectI(Math.Max(0, (int)Math.Floor(region.X) - 8), Math.Max(0, (int)Math.Floor(region.Y) - 8),
                Math.Min(source.Width, (int)Math.Ceiling(region.X + region.Width) + 8), Math.Min(source.Height, (int)Math.Ceiling(region.Y + region.Height) + 8));
            using var crop = new SKBitmap();
            if (!source.ExtractSubset(crop, box)) throw new TranslationException("ตัดภาพกรอบไม่สำเร็จ");
            using var png = crop.Encode(SKEncodedImageFormat.Png, 100);
            parts.Add(new(region.Id, png.ToArray()));
        }
        if (overview)
        {
            var scale = Math.Min(1, 1600.0 / Math.Max(source.Width, source.Height));
            using var small = source.Resize(new SKImageInfo(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale))), new SKSamplingOptions(SKFilterMode.Linear));
            if (small is null) throw new TranslationException("เตรียมภาพรวมไม่สำเร็จ");
            using var png = small.Encode(SKEncodedImageFormat.Png, 100);
            parts.Add(new(null, png.ToArray(), true));
        }
        if (parts.Sum(p => (long)p.Png.Length * 4 / 3 + 128) > maximumMiB * 1024L * 1024 - 65536)
            throw new GoogleImageBudgetException();
        token.ThrowIfCancellationRequested();
        return new GoogleVisualInput(parts.ToImmutable(), Stamp(page, regions, overview), maximumMiB);
    }, token);
}

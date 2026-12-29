using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using SkiaSharp;

namespace Moxzk.Desktop.Persistence;

public sealed record ProjectContent(ImmutableArray<PageDocument> Pages, StoryContext Story)
{
    public WorkflowRecipe? Workflow { get; init; }
    public DialogueScale? Dialogue { get; init; }
}

public static class ProjectFile
{
    public const string PrimaryExtension = ".mzk";
    public const string LegacyExtension = ".moxzk";

    public static bool IsSupportedExtension(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(PrimaryExtension, StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(LegacyExtension, StringComparison.OrdinalIgnoreCase);
    }
    private sealed record StoredPage(Guid Id, string Name, int PixelWidth, int PixelHeight, ImmutableArray<TextObject> Texts,
        ImmutableArray<SourceRegion>? Regions = null, ImmutableArray<StoredPatch>? Patches = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ImmutableArray<StoredPaint>? Paint = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ImmutableDictionary<Guid, string>? TranslationSources = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PageEvidence? Evidence = null);
    private sealed record StoredPatch(Guid Id, int X, int Y, int Width, int Height);
    private sealed record StoredPaint(int X, int Y);
    private sealed record Manifest(string Format, int Version, ImmutableArray<StoredPage> Pages, StoryContext? Story = null, WorkflowRecipe? Workflow = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DialogueScale? Dialogue = null);
    private const int MaxManifestBytes = 16 * 1024 * 1024;
    private const int MaxImageBytes = 64 * 1024 * 1024;
    private const long MaxArtworkBytes = 512L * 1024 * 1024;
    private const int MaxArchiveEntries = 262144;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { info =>
        {
            if (info.Type != typeof(TextObject)) return;
            // Accept the display-only number from the previous prototype without storing or writing it.
            var legacyNumber = info.CreateJsonPropertyInfo(typeof(int), "layerNumber");
            legacyNumber.Set = static (_, _) => { };
            info.Properties.Add(legacyNumber);
        } } },
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 32
    };

    public static Task SaveAsync(string path, ProjectSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        if (!IsSupportedExtension(path))
            throw new ArgumentException("โปรเจกต์ต้องใช้นามสกุล .mzk หรือ .moxzk", nameof(path));
        return Task.Run(async () =>
        {
            var pages = snapshot.Pages;
            snapshot.Story.Validate();
            snapshot.Workflow?.Validate();
            await ValidateAsync(pages, cancellationToken, decodePixels: false).ConfigureAwait(false);
            pages = [.. pages.Select(WithoutStaleSpeech)];
            if (snapshot.Story.Memories.Any(m => !pages.Any(p => p.Id == m.PageId))) throw new InvalidDataException("บริบทสะสมอ้างถึงหน้าที่ไม่มีอยู่");
            var hasBible = snapshot.Story.Bible is { IsEmpty: false };
            var hasWrap = pages.Any(p => p.Texts.Any(t => t.Wrap is not null));
            if (snapshot.Dialogue is { Valid: false }) throw new InvalidDataException("ขนาดบทพูดของโปรเจกต์ไม่ถูกต้อง");
            var version = pages.Any(p => p.HasEvidence) ? 15 : hasBible ? 14 :
                pages.Any(p => p.Regions.Any(r => r.Speech != null)) ? 13 :
                snapshot.Dialogue != null ? 12 : hasWrap ? 11 : pages.Any(p => !p.Paint.IsEmpty) ? 10 : 9;
            var manifestStory = hasBible
                ? snapshot.Story
                : (snapshot.Story.Bible is null ? snapshot.Story : snapshot.Story with { Bible = null });
            var manifest = new Manifest("moxzk", version, pages.Select(p => new StoredPage(p.Id, p.Name, p.PixelWidth, p.PixelHeight, p.Texts, p.Regions,
                p.Patches.Select(v => new StoredPatch(v.Id, v.X, v.Y, v.Width, v.Height)).ToImmutableArray(),
                version >= 10 ? p.Paint.Select(v => new StoredPaint(v.X, v.Y)).ToImmutableArray() : null,
                p.TranslationSources.IsEmpty ? null : p.TranslationSources, p.Evidence.HasData ? p.Evidence : null)).ToImmutableArray(), manifestStory, snapshot.Workflow, snapshot.Dialogue);
            var json = JsonSerializer.SerializeToUtf8Bytes(manifest, JsonOptions);
            if (json.Length > MaxManifestBytes) throw new InvalidDataException("ข้อมูลข้อความในโปรเจกต์ใหญ่เกิน 16 MB");
            await AtomicFile.WriteAsync(path, async (stream, token) =>
            {
                using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
                await using (var entry = archive.CreateEntry("project.json", CompressionLevel.Optimal).Open())
                    await entry.WriteAsync(json, token).ConfigureAwait(false);
                foreach (var page in pages)
                {
                    token.ThrowIfCancellationRequested();
                    await using (var entry = archive.CreateEntry(ArtworkName(page.Id), CompressionLevel.NoCompression).Open())
                        await entry.WriteAsync(page.Artwork, token).ConfigureAwait(false);
                    foreach (var patch in page.Patches)
                    {
                        token.ThrowIfCancellationRequested();
                        await using var image = archive.CreateEntry(PatchName(patch.Id), CompressionLevel.NoCompression).Open();
                        await image.WriteAsync(patch.Image, token).ConfigureAwait(false);
                    }
                    foreach (var tile in page.Paint)
                    {
                        token.ThrowIfCancellationRequested();
                        await using var image = archive.CreateEntry(PaintName(page.Id, tile.X, tile.Y), CompressionLevel.NoCompression).Open();
                        await image.WriteAsync(tile.Image, token).ConfigureAwait(false);
                    }
                }
            }, cancellationToken).ConfigureAwait(false);
        }, cancellationToken);
    }

    public static Task<ProjectContent> LoadAsync(string path, CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous);
        using var archive = new ZipArchive(input, ZipArchiveMode.Read);
        if (archive.Entries.Count is < 1 or > MaxArchiveEntries || archive.Entries.Select(e => e.FullName).Distinct(StringComparer.Ordinal).Count() != archive.Entries.Count)
            throw new InvalidDataException("จำนวนไฟล์ในโปรเจกต์ไม่ถูกต้องหรือมีชื่อซ้ำ");
        var manifestEntry = archive.GetEntry("project.json") ?? throw new InvalidDataException("ไม่พบ project.json");
        var json = await ReadEntryAsync(manifestEntry, MaxManifestBytes, cancellationToken).ConfigureAwait(false);
        Manifest manifest;
        bool jsonHasBible = false;
        try
        {
            using (var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 32 }))
            {
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("story", out var storyEl) &&
                    storyEl.ValueKind == JsonValueKind.Object &&
                    storyEl.TryGetProperty("bible", out _))
                    jsonHasBible = true;
            }
            manifest = JsonSerializer.Deserialize<Manifest>(json, JsonOptions) ?? throw new JsonException("Empty manifest");
        }
        catch (JsonException ex) { throw new InvalidDataException("ข้อมูลโปรเจกต์ไม่ถูกต้อง", ex); }
        if (manifest.Format != "moxzk" || manifest.Version is < 1 or > 15 ||
            manifest.Version == 12 && manifest.Dialogue == null || manifest.Version < 12 && manifest.Dialogue != null ||
            manifest.Dialogue is { Valid: false })
            throw new InvalidDataException("ไม่รองรับรูปแบบหรือเวอร์ชันโปรเจกต์นี้");
        if (manifest.Version >= 5 && manifest.Story is null || manifest.Version < 5 && manifest.Story is not null)
            throw new InvalidDataException("บริบทเรื่องไม่ตรงกับเวอร์ชันโปรเจกต์");
        if (manifest.Version < 14 && jsonHasBible)
            throw new InvalidDataException("ข้อมูล StoryBible ไม่ตรงกับเวอร์ชันโปรเจกต์");
        var story = manifest.Story ?? new();
        story.Validate();
        if (manifest.Version == 14 && (story.Bible is null || story.Bible.IsEmpty))
            throw new InvalidDataException("โปรเจกต์เวอร์ชัน 14 ต้องมีข้อมูล StoryBible ที่ไม่ว่าง");
        if (manifest.Pages.IsDefault || manifest.Pages.Length > EditorDocument.MaxPages || manifest.Pages.Any(p =>
                p is null || p.Patches is { } patches && (patches.IsDefault || patches.Length > 128) ||
                p.Paint is { IsDefault: true } || (manifest.Version >= 10) != (p.Paint is not null)) ||
            archive.Entries.Count != manifest.Pages.Length + 1L + manifest.Pages.Sum(p => (long)(p.Patches?.Length ?? 0) + (p.Paint?.Length ?? 0)))
            throw new InvalidDataException("รายการหน้าไม่ตรงกับไฟล์ภาพในโปรเจกต์");
        if (manifest.Version < 15 && manifest.Pages.Any(p => p.TranslationSources != null || p.Evidence != null || !p.Texts.IsDefault && p.Texts.Any(t => t?.Angle != null) || p.Regions?.Any(r => r?.LineAngle != null) == true) ||
            manifest.Version == 15 && !manifest.Pages.Any(p => p.TranslationSources is { IsEmpty: false } || p.Evidence != null || !p.Texts.IsDefault && p.Texts.Any(t => t?.Angle != null) || p.Regions?.Any(r => r?.LineAngle != null) == true))
            throw new InvalidDataException("ข้อมูลต้นฉบับที่ใช้แปลไม่ตรงกับเวอร์ชันโปรเจกต์");
        var result = ImmutableArray.CreateBuilder<PageDocument>(manifest.Pages.Length);
        long total = 0;
        foreach (var page in manifest.Pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (page is null) throw new InvalidDataException("ข้อมูลหน้าว่าง");
            if (manifest.Version < 11 && !page.Texts.IsDefault && page.Texts.Any(t => t?.Wrap is not null))
                throw new InvalidDataException("ข้อมูลการจัดบรรทัดไม่ตรงกับเวอร์ชันโปรเจกต์");
            var entry = archive.GetEntry(ArtworkName(page.Id)) ?? throw new InvalidDataException($"ไม่พบภาพของหน้า {page.Name}");
            total += entry.Length;
            if (total > MaxArtworkBytes) throw new InvalidDataException("ภาพรวมในโปรเจกต์ใหญ่เกิน 512 MB");
            var artwork = await ReadEntryAsync(entry, MaxImageBytes, cancellationToken).ConfigureAwait(false);
            if (manifest.Version >= 2 && page.Regions is null || manifest.Version == 1 && page.Regions is not null ||
                manifest.Version >= 3 && page.Patches is null || manifest.Version < 3 && page.Patches is not null)
                throw new InvalidDataException("รายการกรอบต้นฉบับไม่ตรงกับเวอร์ชันโปรเจกต์");
            var patches = ImmutableArray.CreateBuilder<CleanPatch>();
            foreach (var patch in page.Patches ?? [])
            {
                if (patch is null) throw new InvalidDataException("ข้อมูลชั้นแก้ภาพว่าง");
                var image = archive.GetEntry(PatchName(patch.Id)) ?? throw new InvalidDataException("ไม่พบภาพของชั้นแก้ภาพ");
                total += image.Length;
                if (total > MaxArtworkBytes) throw new InvalidDataException("ภาพรวมในโปรเจกต์ใหญ่เกิน 512 MB");
                patches.Add(new(patch.Id, patch.X, patch.Y, patch.Width, patch.Height, await ReadEntryAsync(image, 4 * 1024 * 1024, cancellationToken).ConfigureAwait(false)));
            }
            var paint = ImmutableArray.CreateBuilder<PaintTile>();
            foreach (var tile in page.Paint ?? [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (tile is null) throw new InvalidDataException("ข้อมูลชั้นสีว่าง");
                var image = archive.GetEntry(PaintName(page.Id, tile.X, tile.Y)) ?? throw new InvalidDataException("ไม่พบภาพของชั้นสี");
                total += image.Length;
                if (total > MaxArtworkBytes) throw new InvalidDataException("ภาพรวมในโปรเจกต์ใหญ่เกิน 512 MB");
                paint.Add(new(tile.X, tile.Y, await ReadEntryAsync(image, 1024 * 1024, cancellationToken).ConfigureAwait(false)));
            }
            result.Add(new(page.Id, page.Name, artwork, page.PixelWidth, page.PixelHeight, page.Texts)
                { Regions = page.Regions ?? [], Patches = patches.ToImmutable(), Paint = paint.ToImmutable(),
                    Evidence = page.Evidence ?? PageEvidence.Empty, TranslationSources = page.TranslationSources ?? ImmutableDictionary<Guid, string>.Empty });
        }
        var pages = result.MoveToImmutable();
        await ValidateAsync(pages, cancellationToken, decodePixels: true).ConfigureAwait(false);
        if (pages.Any(p => p.Regions.Any(r => r.Speech != null) &&
            (manifest.Version < 13 || !ReferenceEquals(p, WithoutStaleSpeech(p)))))
            throw new InvalidDataException("ข้อมูลน้ำเสียงไม่ตรงกับข้อความหรือเวอร์ชันโปรเจกต์");
        if (story.Memories.Any(m => !pages.Any(p => p.Id == m.PageId))) throw new InvalidDataException("บริบทสะสมอ้างถึงหน้าที่ไม่มีอยู่");
        if (manifest.Version < 9 && manifest.Workflow is not null) throw new InvalidDataException("รูปแบบโปรเจกต์ไม่รองรับงานอัตโนมัติ");
        manifest.Workflow?.Validate();
        return new ProjectContent(pages, story) { Workflow = manifest.Workflow, Dialogue = manifest.Dialogue };
    }, cancellationToken);

    private static string ArtworkName(Guid id) => $"artwork/{id:N}.image";
    private static string PatchName(Guid id) => $"patches/{id:N}.png";
    private static string PaintName(Guid page, int x, int y) =>
        FormattableString.Invariant($"paint/{page:N}/{x}-{y}.png");

    private static async Task<byte[]> ReadEntryAsync(ZipArchiveEntry entry, int maximum, CancellationToken cancellationToken)
    {
        if (entry.Length < 1 || entry.Length > maximum) throw new InvalidDataException($"ขนาดไฟล์ไม่ถูกต้อง: {entry.FullName}");
        await using var stream = entry.Open();
        var bytes = new byte[(int)entry.Length];
        var offset = 0;
        while (offset < bytes.Length)
        {
            var count = await stream.ReadAsync(bytes.AsMemory(offset), cancellationToken).ConfigureAwait(false);
            if (count == 0) throw new InvalidDataException($"ไฟล์ในโปรเจกต์ไม่ครบ: {entry.FullName}");
            offset += count;
        }
        // Probe EOF even at the declared length so the ZIP reader also verifies integrity.
        if (stream.ReadByte() != -1) throw new InvalidDataException($"ไฟล์ในโปรเจกต์ใหญ่เกินที่กำหนด: {entry.FullName}");
        return bytes;
    }

    private static PageDocument WithoutStaleSpeech(PageDocument page)
    {
        if (!page.Regions.Any(r => r.Speech != null)) return page;
        var texts = page.Texts.ToDictionary(t => t.Id);
        ImmutableArray<SourceRegion>.Builder? regions = null;
        for (var i = 0; i < page.Regions.Length; i++)
        {
            var r = page.Regions[i];
            if (r.Speech == null || r.TextId is { } id && texts.TryGetValue(id, out var t) &&
                r.Speech.Current(r, t) != null) continue;
            (regions ??= page.Regions.ToBuilder())[i] = r with { Speech = null };
        }
        return regions == null ? page : page with { Regions = regions.ToImmutable() };
    }

    private static void CheckData([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool valid, string message)
    {
        if (!valid) throw new InvalidDataException(message);
    }

    private static Task ValidateAsync(ImmutableArray<PageDocument> pages, CancellationToken cancellationToken, bool decodePixels)
    {
        CheckData(!pages.IsDefault && pages.Length <= EditorDocument.MaxPages, "โปรเจกต์รองรับไม่เกิน 1,000 หน้า");
        var pageIds = new HashSet<Guid>();
        var objectIds = new HashSet<Guid>();
        long total = 0;
        long characters = 0;
        long entries = 1 + pages.Length;
        foreach (var page in pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CheckData(page is not null && page.Id != Guid.Empty && pageIds.Add(page.Id) && !string.IsNullOrWhiteSpace(page.Name) && page.Name.Length <= 1024 &&
                page.PixelWidth > 0 && page.PixelHeight > 0 && (long)page.PixelWidth * page.PixelHeight <= 32_000_000 &&
                page.Artwork.Length is >= 1 and <= MaxImageBytes && !page.Texts.IsDefault && page.Texts.Length <= EditorDocument.MaxTexts &&
                !page.Regions.IsDefault && page.Regions.Length <= EditorDocument.MaxRegions && !page.Patches.IsDefault && page.Patches.Length <= 128 && !page.Paint.IsDefault,
                "ข้อมูลหน้า ภาพ หรือรหัสหน้าไม่ถูกต้อง");
            entries += (long)page.Patches.Length + page.Paint.Length;
            CheckData(entries <= MaxArchiveEntries, "จำนวนไฟล์ในโปรเจกต์เกินที่กำหนด");
            total += page.Artwork.Length;
            CheckData(total <= MaxArtworkBytes, "ภาพรวมในโปรเจกต์ใหญ่เกิน 512 MB");
            foreach (var patch in page.Patches)
            {
                CheckData(patch is not null && patch.Id != Guid.Empty && objectIds.Add(patch.Id) && patch.X >= 0 && patch.Y >= 0 &&
                    patch.Width is >= 1 and <= 1024 && patch.Height is >= 1 and <= 1024 &&
                    patch.X + (long)patch.Width <= page.PixelWidth && patch.Y + (long)patch.Height <= page.PixelHeight &&
                    patch.Image.Length is >= 1 and <= 4 * 1024 * 1024, "ข้อมูลชั้นแก้ภาพไม่ถูกต้อง");
                total += patch.Image.Length;
                CheckData(total <= MaxArtworkBytes, "ภาพรวมในโปรเจกต์ใหญ่เกิน 512 MB");
            }
            var positions = new HashSet<(int, int)>();
            foreach (var tile in page.Paint)
            {
                CheckData(tile is not null && tile.X >= 0 && tile.Y >= 0 && tile.X < page.PixelWidth && tile.Y < page.PixelHeight &&
                    tile.X % PaintTile.Edge == 0 && tile.Y % PaintTile.Edge == 0 && positions.Add((tile.X, tile.Y)) &&
                    tile.Image.Length is >= 1 and <= 1024 * 1024, "ข้อมูลชั้นสีไม่ถูกต้อง");
                total += tile.Image.Length;
                CheckData(total <= MaxArtworkBytes, "ภาพรวมในโปรเจกต์ใหญ่เกิน 512 MB");
            }
            CheckData(page.Evidence.Valid(page), "ข้อมูลสถานะกรอบไม่ถูกต้อง");
            CheckData(page.TranslationSources.Count <= page.Texts.Length &&
                page.TranslationSources.All(pair => pair.Value is { Length: 64 } && pair.Value.All(char.IsAsciiHexDigitUpper) &&
                    page.Texts.Any(t => t?.Id == pair.Key && !string.IsNullOrWhiteSpace(t.Text))),
                "ข้อมูลต้นฉบับที่ใช้แปลไม่ถูกต้อง");
            foreach (var text in page.Texts)
            {
                CheckData(text is not null && text.Id != Guid.Empty && objectIds.Add(text.Id) && text.Source is not null && text.Text is not null &&
                    (text.Angle is null or >= -180 and < 180) && (text.Wrap is null || text.Wrap.Valid()) &&
                    text.Source.Length <= 1_000_000 && text.Text.Length <= 1_000_000 && !string.IsNullOrWhiteSpace(text.FontFamily) && text.FontFamily.Length <= 512 &&
                    double.IsFinite(text.X) && double.IsFinite(text.Y) && double.IsFinite(text.Width) && double.IsFinite(text.Height) &&
                    double.IsFinite(text.FontSize) && double.IsFinite(text.LineSpacing) && text.X >= 0 && text.Y >= 0 && text.Width > 0 && text.Height > 0 &&
                    text.X + text.Width <= page.PixelWidth + .001 && text.Y + text.Height <= page.PixelHeight + .001 &&
                    text.FontSize is >= 1 and <= 999 && text.LineSpacing is >= 50 and <= 300 && Enum.IsDefined(text.Alignment) &&
                    double.IsFinite(text.OutlineWidth) && text.OutlineWidth >= 0 && text.OutlineWidth <= TextObject.MaximumOutlineWidth,
                    "ข้อมูลข้อความหรือรูปแบบตัวอักษรไม่ถูกต้อง");
                characters += text.Source.Length + text.Text.Length + text.FontFamily.Length;
                CheckData(characters <= MaxManifestBytes, "ข้อความรวมในโปรเจกต์ใหญ่เกินที่กำหนด");
            }
            var links = new HashSet<Guid>();
            foreach (var region in page.Regions)
            {
                CheckData(region is not null && region.Id != Guid.Empty && objectIds.Add(region.Id) && region.Source is not null && region.Source.Length <= 1_000_000 &&
                    double.IsFinite(region.X) && double.IsFinite(region.Y) && double.IsFinite(region.Width) && double.IsFinite(region.Height) &&
                    region.X >= 0 && region.Y >= 0 && region.Width >= 1 && region.Height >= 1 &&
                    region.X + region.Width <= page.PixelWidth + .001 && region.Y + region.Height <= page.PixelHeight + .001 &&
                    Enum.IsDefined(region.Kind) && (region.Balloon is null || region.Balloon.IsInside(page)) &&
                    (region.LineAngle is null || region.Kind == TextRegionKind.FreeText && region.LineAngle is >= -45 and <= 45) &&
                    (region.TextShape is null || (region.Kind.IsOutsideBalloon() && region.TextShape.IsInside(region))) &&
                    (region.TextId is not { } textId || (links.Add(textId) && page.Texts.Any(t => t.Id == textId && t.Source == ""))),
                    "ข้อมูลกรอบต้นฉบับหรือการเชื่อมข้อความไม่ถูกต้อง");
                characters += region.Source.Length;
                CheckData(characters <= MaxManifestBytes, "ข้อความรวมในโปรเจกต์ใหญ่เกินที่กำหนด");
            }
        }

        if (entries == 1 + pages.Length) return Task.CompletedTask;

        // Check aggregate limits and identities before allocating native pixel buffers.
        var options = new ParallelOptions
        {
            CancellationToken = cancellationToken,
            MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 1, 1, 4)
        };
        return Parallel.ForAsync(0, pages.Length, options, (index, token) =>
        {
            var page = pages[index];
            foreach (var patch in page.Patches)
            {
                token.ThrowIfCancellationRequested();
                VerifyLayerImage(patch.Image, patch.Width, patch.Height, decodePixels,
                    "ภาพชั้นแก้ภาพไม่ตรงกับข้อมูล", "อ่านภาพชั้นแก้ภาพไม่ได้");
            }
            foreach (var tile in page.Paint)
            {
                token.ThrowIfCancellationRequested();
                VerifyLayerImage(tile.Image, PaintTile.Extent(tile.X, page.PixelWidth), PaintTile.Extent(tile.Y, page.PixelHeight), decodePixels,
                    "ขนาดภาพชั้นสีไม่ถูกต้อง", "อ่านชั้นสีไม่ได้");
            }
            return ValueTask.CompletedTask;
        });
    }

    private static void VerifyLayerImage(ReadOnlyMemory<byte> image, int expectedWidth, int expectedHeight,
        bool decodePixels, string headerError, string decodeError)
    {
        using var codec = SkiaBuffers.CreateCodec(image, out var stream);
        using (stream)
        {
            CheckData(codec is not null && codec.EncodedFormat == SKEncodedImageFormat.Png &&
                codec.Info.Width == expectedWidth && codec.Info.Height == expectedHeight, headerError);
            if (!decodePixels) return;
            using var decoded = SKBitmap.Decode(codec);
            CheckData(decoded is not null, decodeError);
        }
    }
}

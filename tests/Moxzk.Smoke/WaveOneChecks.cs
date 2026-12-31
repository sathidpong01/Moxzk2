using System.Collections.Immutable;
using Avalonia.Media.Imaging;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Processing;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class WaveOneChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Run(bool includeChapter = false)
    {
        var directory = Directory.CreateTempSubdirectory("moxzk-wave1-");
        try
        {
            Orientation(Path.Combine(directory.FullName, "orientation.mzk"));
            Console.WriteLine("Wave 1 orientation passed");
            History();
            Console.WriteLine("Wave 1 history passed");
            UiPump.Wait(CacheAsync(directory.FullName));
            Console.WriteLine("Wave 1 cache passed");
            if (includeChapter) Chapter(Path.Combine(directory.FullName, "chapter.mzk"));
        }
        finally { directory.Delete(true); }
    }

    private static void Chapter(string path)
    {
        var pages = new List<PageDocument>();
        foreach (var file in HardTestFixtures.Chapter())
        {
            using var input = File.OpenRead(file);
            using var page = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(file), input));
            Check(page.Document.Artwork.Span.SequenceEqual(File.ReadAllBytes(file)), "PNG changed during import");
            pages.Add(page.Document);
        }
        UiPump.Wait(ProjectFile.SaveAsync(path, new ProjectSnapshot(Guid.NewGuid(), 1, [.. pages])));
        var loaded = UiPump.Wait(ProjectFile.LoadAsync(path)).Pages;
        var staged = new ImportedPage?[loaded.Length];
        try
        {
            UiPump.Wait(ImageImport.DecodeProjectAsync(loaded, staged, default));
            Check(loaded.Length == HardTestFixtures.PageCount && staged[^1] is null &&
                loaded.Select((p, i) => p.Id == pages[i].Id && p.Name == pages[i].Name &&
                    p.Artwork.Span.SequenceEqual(pages[i].Artwork.Span)).All(ok => ok), "Lazy chapter roundtrip changed artwork/order");
            using var distant = UiPump.Wait(ImageImport.DecodeThumbnailAsync(loaded[^1]));
            Check(Math.Max(distant.PixelSize.Width, distant.PixelSize.Height) == 320, "Distant thumbnail size");
            Console.WriteLine($"Wave 1 chapter passed: {loaded.Length} pages");
        }
        finally { foreach (var page in staged) page?.Dispose(); }
    }

    private static async Task CacheAsync(string directory)
    {
        var root = Path.Combine(directory, "workflows");
        var path = Path.Combine(directory, "unsaved-project.mzk");
        using var cache = new WorkflowCache(root, path);
        var pageId = Guid.NewGuid();
        var region = new SourceRegion(Guid.NewGuid(), 0, 0, 10, 10);
        var run = WorkflowRun.Create(Guid.NewGuid(), [pageId], new(), WorkflowRecipe.ReadOnly);
        var hashes = new List<string>();
        for (byte i = 0; i < 7; i++) hashes.Add(await cache.PutAsync([i]));
        run.Artwork[pageId] = hashes[0];
        var payload = new WorkflowPayload
        {
            Clean = [new(region, 0, 0, 10, 10, hashes[1], hashes[2], hashes[3], hashes[4], Guid.NewGuid())],
            Readings = [new(new(run.DocumentId, pageId, region.Id, 0, 0, 10, 10, ""), "ok", "readable", "en", hashes[5])]
        };
        var job = run.Jobs.Single();
        var draft = job.DraftHash = await cache.SavePayloadAsync(payload);
        await cache.SaveAsync(run);
        var abandoned = await cache.PutAsync([10, 11]);
        job.DraftHash = "";
        job.Draft = payload with { Readings = [payload.Readings[0] with { PreviewHash = hashes[6] }] };
        var folder = Directory.GetDirectories(root).Single();
        var orphan = Path.Combine(folder, abandoned + ".blob");
        using (var other = new WorkflowCache(root, path))
        {
            Check(other.OpenSession()!.Id == run.Id, "Session could not reopen");
            await cache.PruneUnusedBlobsAsync(run);
            Check(File.Exists(orphan), "Pruned another window's active cache");
        }
        await cache.PruneUnusedBlobsAsync(run);
        Check(!File.Exists(orphan) && cache.BlobBytes == cache.Read(draft).Length + 7 &&
            hashes.All(h => cache.Read(h).Length == 1), "Lost nested/active blobs or stale byte counter");
        await cache.PruneUnusedBlobsAsync(null);
        Check(cache.BlobBytes == cache.Read(draft).Length + 6 && cache.ReadPayload(draft).Clean.Length == 1,
            "Persisted roots lost without an in-memory run");
        await cache.PutAsync([10, 11]);
        Check(cache.BlobBytes == cache.Read(draft).Length + 8, "Incorrect space after reusing cache");
        File.WriteAllBytes(Path.Combine(folder, draft + ".blob"), [1]);
        try { await cache.PruneUnusedBlobsAsync(null); throw new InvalidOperationException("Corrupt reference ignored"); }
        catch (InvalidDataException) { }
        Check(File.Exists(orphan), "Deleted blobs before verifying all roots");

        var id = Guid.NewGuid();
        var temp = Path.Combine(root, $"unsaved-{id:N}");
        using (var live = new WorkflowCache(root, id))
        {
            await live.PutAsync([20]);
            Directory.SetLastWriteTimeUtc(temp, DateTime.UtcNow.AddDays(-10));
            await WorkflowCache.SweepUnsavedAsync(root);
            Check(Directory.Exists(temp), "Removed a live unsaved cache");
        }
        await WorkflowCache.SweepUnsavedAsync(root);
        Check(!Directory.Exists(temp) && File.Exists(orphan), "Stale cache sweep removed the wrong project");
    }

    private static void History()
    {
        var a = new Guid("00000001-0000-0000-0000-000000000000");
        var b = new Guid("00000000-0001-0000-0000-000000000000");
        var sources = ImmutableDictionary<Guid, string>.Empty.Add(a, "a").Add(b, "b");
        var reversed = sources.Clear().Add(b, "b").Add(a, "a");
        Check(!sources.SequenceEqual(reversed), "Test requires different enumeration orders");
        var patch = new CleanPatch(Guid.NewGuid(), 0, 0, 10, 10, new byte[] { 8, 9 });
        var page = new PageDocument(Guid.NewGuid(), "test", new byte[] { 1 }, 512, 256, [])
        {
            TranslationSources = sources, Patches = [patch], Paint = [new(0, 0, new byte[] { 1, 2 })]
        };
        var doc = new EditorDocument();
        doc.LoadProject([page]);
        var saved = doc.CaptureSnapshot();
        doc.MarkSaved(saved with { Pages = [page with { TranslationSources = reversed }] });
        Check(!doc.IsDirty, "Equivalent dictionaries depend on insertion order");
        doc.MarkSaved(saved with { Pages = [page with { TranslationSources = reversed.SetItem(a, "new") }] });
        Check(doc.IsDirty, "Changed source was ignored");
        doc.MarkSaved(saved);
        void Paint(byte value, int x = 0) => Check(doc.TryApplyPaint(doc.DocumentId, doc.SelectedPage!,
            [new(x, 0, new byte[] { 1, value })], false), "Paint rejected");
        void Clean(byte value) => Check(doc.TryRestoreClean(doc.DocumentId, doc.Revision, doc.SelectedPage!,
            [patch with { Image = new byte[] { 8, value } }]), "Clean rejected");
        Paint(3); Check(doc.IsDirty, "Paint bytes ignored");
        Paint(2, 256); Check(doc.IsDirty, "Paint origin ignored");
        Paint(2); Check(!doc.IsDirty, "Restored paint still dirty");
        Clean(4); Check(doc.IsDirty, "Clean bytes ignored");
        Clean(9); Check(!doc.IsDirty, "Restored Clean still dirty");

        doc = new EditorDocument(8);
        doc.LoadProject([page]);
        Paint(3); Clean(4); Paint(5);
        var view = doc.CaptureEditHistory();
        Check(view.Position == 2 && view.NewestFirst.Length == 2 && doc.TryNavigateEditHistory(view, 0) &&
            doc.SelectedPage!.Paint[0].Image.Span[1] == 3 && !doc.CanUndo && doc.CanRedo, "Undo budget lost retained baseline");
        Check(doc.TryNavigateEditHistory(doc.CaptureEditHistory(), 2) && doc.SelectedPage!.Paint[0].Image.Span[1] == 5 &&
            doc.SelectedPage.Patches[0].Image.Span[1] == 4, "Redo after trimming failed");
        doc.Undo(); Paint(7);
        Check(!doc.CanRedo && doc.CaptureEditHistory().Position == 2, "New branch miscounted history bytes");
    }

    // One little-endian TIFF directory containing only the orientation tag.
    private static byte[] Tagged(byte[] encoded, bool webp, byte origin)
    {
        byte[] tiff = [73, 73, 42, 0, 8, 0, 0, 0, 1, 0, 18, 1, 3, 0, 1, 0, 0, 0, origin, 0, 0, 0, 0, 0, 0, 0];
        if (!webp) return [255, 216, 255, 225, 0, 34, .. "Exif"u8, 0, 0, .. tiff, .. encoded.AsSpan(2)];
        // VP8X canvas stores width-1 and height-1 in 24 bits.
        byte[] file = [.. encoded.AsSpan(0, 12), .. "VP8X"u8, 10, 0, 0, 0, 8, 0, 0, 0, 127, 1, 0, 191, 0, 0,
            .. encoded.AsSpan(12), .. "EXIF"u8, 26, 0, 0, 0, .. tiff];
        BitConverter.TryWriteBytes(file.AsSpan(4), file.Length - 8);
        return file;
    }

    private static void Orientation(string path)
    {
        using var source = new SKBitmap(384, 192);
        SKColor[] colors = [SKColors.Red, SKColors.Green, SKColors.Blue, SKColors.Yellow];
        using (var canvas = new SKCanvas(source))
        using (var paint = new SKPaint())
            for (var i = 0; i < 4; i++)
            {
                paint.Color = colors[i];
                canvas.DrawRect(i is 1 or 2 ? 192 : 0, i >= 2 ? 96 : 0, 192, 96, paint);
            }
        string[] corners = ["0123", "1032", "2301", "3210", "0321", "3012", "2103", "1230"];
        void Pixels(SKBitmap bitmap, int origin)
        {
            Check(origin < 5 ? bitmap.Width == 2 * bitmap.Height : bitmap.Height == 2 * bitmap.Width, $"Wrong size for {origin}");
            for (int i = 0; i < 4; i++)
            {
                var pixel = bitmap.GetPixel(bitmap.Width * (i is 1 or 2 ? 3 : 1) / 4, bitmap.Height * (i >= 2 ? 3 : 1) / 4);
                var expected = colors[corners[origin - 1][i] - '0'];
                Check(Math.Abs(pixel.Red - expected.Red) + Math.Abs(pixel.Green - expected.Green) +
                    Math.Abs(pixel.Blue - expected.Blue) < 30, $"Orientation {origin}, corner {i}: {pixel} vs {expected}");
            }
        }
        void Display(Bitmap bitmap, int origin)
        {
            using var bytes = new MemoryStream();
            bitmap.Save(bytes, PngBitmapEncoderOptions.Default);
            using var decoded = SKBitmap.Decode(bytes.ToArray());
            Pixels(decoded, origin);
        }
        foreach (var webp in new[] { false, true })
        {
            using var encoded = source.Encode(webp ? SKEncodedImageFormat.Webp : SKEncodedImageFormat.Jpeg, 93);
            for (byte origin = 1; origin <= 8; origin++)
            {
                var raw = Tagged(encoded.ToArray(), webp, origin);
                using var stream = new MemoryStream(raw);
                using var imported = UiPump.Wait(ImageImport.ReadAsync(webp ? "image.webp" : "image.jpg", stream));
                var page = imported.Document;
                Check(page.PixelWidth == (origin < 5 ? 384 : 192) && page.PixelHeight == (origin < 5 ? 192 : 384),
                    $"WebP={webp}, EXIF {origin} imported with wrong dimensions");
                if (origin == 1) Check(raw.AsSpan().SequenceEqual(page.Artwork.Span), "Ordinary import re-encoded");
                Display(imported.Image, origin);
                Display(imported.Thumbnail, origin);
                var legacy = page with { Id = Guid.NewGuid(), Artwork = raw, PixelWidth = 384, PixelHeight = 192 };
                UiPump.Wait(ProjectFile.SaveAsync(path, new ProjectSnapshot(Guid.NewGuid(), 1, [page, legacy])));
                var saved = UiPump.Wait(ProjectFile.LoadAsync(path));
                foreach (var item in saved.Pages)
                {
                    var expected = item.Id == page.Id ? origin : 1;
                    using var reopened = UiPump.Wait(ImageImport.DecodeAsync(item));
                    using var thumb = UiPump.Wait(ImageImport.DecodeThumbnailAsync(item));
                    using var export = PageExport.Render(item, reopened.Image);
                    using var crop = SkiaBuffers.CropPageWithPatches(item, 0, 0, item.PixelWidth, item.PixelHeight, default);
                    using var sampler = new PageColorSampler(item);
                    var x = item.PixelWidth / 4;
                    var y = item.PixelHeight / 4;
                    Check(sampler.Sample(new(x, y), false, false) == (uint)crop.GetPixel(x, y), "Sampler and crop disagree");
                    Display(reopened.Image, expected);
                    Display(thumb, expected);
                    Display(export, expected);
                    Pixels(crop, expected);
                }
            }
        }
    }
}

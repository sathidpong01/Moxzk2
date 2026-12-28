using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class OutlineStudy
{
    internal static void Run(string folder, bool englishControl = false)
    {
        if (!File.Exists(LocalClean.ModelPath) || !File.Exists(LocalDetection.ModelPath))
            throw new InvalidOperationException("Install Detect and LaMa locally before running the study.");
        OutlineMaskChecks.Run();
        Directory.CreateDirectory(folder);
        using var log = new StreamWriter(Path.Combine(folder, "counts.csv")) { AutoFlush = true };
        log.WriteLine("id,old,extra4,adaptive,oldRefined,extra4Refined,adaptiveRefined,addedInk4,addedInkAdaptive,review");
        var files = englishControl ? HardTestFixtures.Chapter().ToArray() :
            Enumerable.Range(1, 78).Select(n => $"tests/fixtures/Image Japan/{n:00}_{n}.webp").ToArray();
        for (int n = 1; n <= files.Length; n++)
        {
            var file = files[n - 1];
            var data = File.ReadAllBytes(file);
            using var image = SKBitmap.Decode(data);
            var page = new PageDocument(Guid.NewGuid(), Path.GetFileName(file), data, image.Width, image.Height, []);
            var detected = UiPump.Wait(LocalDetection.DetectAsync(page));
            page = page with { Regions = [.. detected.Select(b => b.ToSourceRegion())] };
            foreach (var (region, i) in page.Regions.Select((r, i) => (r, i + 1)))
            {
                if (region.Kind != TextRegionKind.FreeText) continue;
                var tiles = LocalClean.GetTileBounds(page, region);
                foreach (var (tile, j) in tiles.Select((t, j) => (t, j + 1)))
                {
                    var r = LocalClean.ClampRegionToBounds(region, tile.InferX, tile.InferY,
                        tile.InferX + tile.InferWidth, tile.InferY + tile.InferHeight);
                    if (r is null) continue;
                    using var crop = SkiaBuffers.CropPageWithPatches(page, tile.InferX, tile.InferY,
                        tile.InferX + tile.InferWidth, tile.InferY + tile.InferHeight, default);
                    using var png = crop.Encode(SKEncodedImageFormat.Png, 100);
                    var area = new CleanArea(tile.InferX, tile.InferY, tile.InferWidth, tile.InferHeight, png.ToArray());
                    var id = tiles.Length == 1 ? $"{n}-{i}" : $"{n}-{i}-tile{j}";
                    Compare(folder, log, englishControl ? "en" + id : id, page, r, area, crop, tile);
                }
            }
            Console.WriteLine($"{n} {page.Regions.Length} {page.Regions.Count(r => r.Kind == TextRegionKind.FreeText)}");
        }
    }

    private static void Compare(string folder, TextWriter log, string id, PageDocument page, SourceRegion r,
        CleanArea area, SKBitmap image, LocalClean.CleanTileBounds tile)
    {
        var old = UiPump.Wait(CleanMaskSuggestion.CreateLocalAsync(area, r, default, image));
        var mask = old.ToArray();
        var extra = OutlineMaskChecks.GrowFour(old, area.Width, area.Height);
        bool review = FreeTextOutline.Extend(image, area, r, page, mask, default);
        var before = old.ToArray();
        var refined = mask.ToArray();
        var wide = extra.ToArray();
        foreach (var m in new[] { before, refined, wide }) ResidualInk.Refine(image, area, r, page, m, default);

        // Count output pixels once. Inference tiles overlap by design.
        int Count(byte[] a, bool ink = false)
        {
            int count = 0;
            for (int y = tile.Y - area.Y; y < tile.Y - area.Y + tile.Height; y++)
            for (int x = tile.X - area.X; x < tile.X - area.X + tile.Width; x++)
            {
                var i = y * area.Width + x;
                if (a[i] == 0) continue;
                if (ink)
                {
                    if (before[i] != 0) continue;
                    var c = image.GetPixel(x, y);
                    if ((c.Red + 2 * c.Green + c.Blue) / 4 >= 120) continue;
                }
                count++;
            }
            return count;
        }
        log.WriteLine($"{id},{Count(old)},{Count(extra)},{Count(mask)},{Count(before)},{Count(wide)},{Count(refined)},{Count(wide, true)},{Count(refined, true)},{review}");
        if (mask.SequenceEqual(old) && !review && id is not ("2-1" or "32-10" or "52-8" or "75-1-tile1" or "en10-1")) return;
        var path = Path.Combine(folder, id);
        File.WriteAllBytes(path + "-source.png", area.Image);
        using var overlay = image.Copy();
        for (int i = 0; i < mask.Length; i++)
            if (mask[i] != old[i]) overlay.SetPixel(i % image.Width, i / image.Width, SKColors.Red);
        using var encoded = overlay.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path + "-added.png", encoded.ToArray());
        if (Count(before) == 0) return;
        byte[] Render(byte[] m) => UiPump.Wait(LocalClean.GenerateForDetectedTextAsync(area, r, m, default)).Preview;
        var original = Render(before);
        File.WriteAllBytes(path + "-old.png", original);
        File.WriteAllBytes(path + "-wide.png", Render(wide));
        File.WriteAllBytes(path + "-adaptive.png", refined.SequenceEqual(before) ? original : Render(refined));
        if (id == "50-5")
        {
            var (suggestion, _) = UiPump.Wait(CleanMaskSuggestion.ForPageAsync(page, area, r, default));
            if (!suggestion.SequenceEqual(mask)) throw new InvalidOperationException("Manual mask mismatch");
            var automatic = UiPump.Wait(LocalClean.CleanRegionAutoAsync(page, r)).Single();
            File.WriteAllBytes(path + "-auto.png", automatic.Preview);
            File.WriteAllBytes(path + "-batch.png", UiPump.Wait(LocalClean.GenerateAsync(area, suggestion)).Preview);
        }
    }
}

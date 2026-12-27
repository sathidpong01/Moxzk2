using System.Diagnostics;
using System.Text.Json;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static partial class OneOcrStudy
{
    static void ProcessPage(string dir, PageDocument page, Avalonia.Media.Imaging.Bitmap bitmap)
    {
        var folder = Directory.CreateDirectory("artifacts/comic-translate/0/" + Path.GetFileName(dir)).FullName;
        var output = folder + "/summary.json";
        if (File.Exists(output)) return;
        var regions = ReadRegions(dir);
        var texts = new List<TextObject>();
        for (var i = 0; i < regions.Length; i++)
        {
            var r = regions[i];
            if (r.Kind == TextRegionKind.BackgroundText || string.IsNullOrWhiteSpace(r.Source)) continue;
            var t = new TextObject(Guid.NewGuid(), r.X, r.Y, r.Width, r.Height, Text: "คำแปลจำลอง",
                OutlineWidth: r.Kind.IsOutsideBalloon() ? 2 : 0);
            texts.Add(t with { FontSize = TextFitting.FontSizeToFit(t) ?? TextFitting.MinimumAutomaticFontSize });
            regions[i] = r with { TextId = t.Id };
        }
        page = page with { Regions = [.. regions], Texts = [.. texts] };
        using var overlay = new SKBitmap(page.PixelWidth, page.PixelHeight);
        overlay.Erase(SKColors.Transparent);
        var patches = new List<CleanPatch>();
        var steps = new List<object>();
        var timer = new Stopwatch();
        foreach (var r in regions.Where(r => LocalClean.NeedsClean(page, r)))
        {
            timer.Restart();
            if (LocalClean.GetTileBounds(page, r).Length > 1)
            {
                // Tiled workflow owns mask generation. Show the actual patch coverage.
                try
                {
                    var tiles = LocalClean.CleanRegionAutoAsync(page, r, includePreview: false).GetAwaiter().GetResult();
                    var elapsed = timer.Elapsed.TotalMilliseconds;
                    foreach (var tile in tiles)
                    {
                        var patch = tile.Patch;
                        patches.Add(patch);
                        using var pixelsInTile = SkiaBuffers.DecodeBitmap(patch.Image) ?? throw new InvalidDataException();
                        for (var y = 0; y < patch.Height; y++)
                            for (var x = 0; x < patch.Width; x++)
                                if (pixelsInTile.GetPixel(x, y).Alpha > 0)
                                    overlay.SetPixel(patch.X + x, patch.Y + y, new SKColor(255, 40, 86, 180));
                    }
                    steps.Add(new { r.Id, maskMs = 0, backend = tiles.Length == 0 ? "empty" : "Tiled",
                        cleanMs = elapsed, parts = tiles.Select(t => t.Backend.ToString()) });
                }
                catch (CleanException ex)
                {
                    steps.Add(new { r.Id, maskMs = 0, backend = "blocked", cleanMs = timer.Elapsed.TotalMilliseconds, ex.Message });
                }
                continue;
            }
            var area = UiPump.Wait(LocalClean.PrepareAsync(page, r));
            using var pixels = SkiaBuffers.DecodeBitmap(area.Image);
            var mask = UiPump.Wait(CleanMaskSuggestion.CreateLocalAsync(area, r, default, pixels));
            if (pixels != null) ResidualInk.Refine(pixels, area, r, page, mask, default);
            var maskMs = timer.Elapsed.TotalMilliseconds;
            for (int j = 0; j < mask.Length; j++)
                if (mask[j] != 0) overlay.SetPixel(area.X + j % area.Width, area.Y + j / area.Width, new SKColor(255, 40, 86, 180));
            timer.Restart();
            var backend = "empty";
            if (mask.Any(v => v != 0))
            {
                var result = UiPump.Wait(LocalClean.GenerateForDetectedTextAsync(area, r, mask, default, includePreview: false, predecodedSource: pixels));
                backend = result.Backend.ToString();
                patches.Add(result.Patch);
            }
            steps.Add(new { r.Id, maskMs, backend, cleanMs = timer.Elapsed.TotalMilliseconds });
        }
        page = page with { Patches = [.. patches] };
        Save(overlay, folder + "/mask.png");
        using var clean = ArtworkFit.Composite(page, default);
        Save(clean, folder + "/clean.png");
        timer.Restart();
        var layouts = UiPump.Wait(AutomaticLettering.ReflowAsync(page, page.Texts, [], default));
        page = page with { Texts = [.. page.Texts.Select(t => layouts.TryGetValue(t.Id, out var l) ? l.Apply(t) : t)] };
        var fitMs = timer.Elapsed.TotalMilliseconds;
        var overflow = page.Texts.Count(t => TextFitting.Overflows(t));
        using var preview = PageExport.Render(page, bitmap);
        preview.Save(folder + "/fit.png", Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        if (overflow == 0) UiPump.Wait(PageExport.PngAsync(folder + "/export.png", page, bitmap));
        UiPump.Wait(ProjectFile.SaveAsync(folder + "/copy.moxzk", new(Guid.NewGuid(), 0, [page])));
        using var process = Process.GetCurrentProcess();
        File.WriteAllText(output, JsonSerializer.Serialize(new { steps, fitMs, overflow, peakMiB = process.PeakWorkingSet64 / 1048576 }));
    }
}

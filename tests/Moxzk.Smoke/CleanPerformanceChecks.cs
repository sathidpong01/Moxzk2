using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class CleanPerformanceChecks
{
    public static void Run(string directory)
    {
        if (!File.Exists(LocalClean.ModelPath)) throw new InvalidOperationException("Provision the pinned LaMa model before timing.");
        Directory.CreateDirectory(directory);
        var samples = new List<object>();
        var fixtures = Path.Combine(Directory.GetCurrentDirectory(), "tests", "fixtures", "school-festival");
        foreach (var file in Directory.GetFiles(fixtures, "0*.png").Order(StringComparer.Ordinal))
        {
            var artwork = File.ReadAllBytes(file);
            using var bitmap = SKBitmap.Decode(artwork);
            // Fixed source-pixel workloads across builds; not recognition/cleanup ground truth.
            var region = new SourceRegion(Guid.NewGuid(), Math.Floor(bitmap.Width * .65), Math.Floor(bitmap.Height * .15), 160, 160);
            var page = new PageDocument(Guid.NewGuid(), Path.GetFileName(file), artwork, bitmap.Width, bitmap.Height, []) { Regions = [region] };
            for (var repeat = 0; repeat < 4; repeat++)
            {
                var clock = Stopwatch.StartNew();
                var area = UiPump.Wait(LocalClean.PrepareAsync(page, region));
                var prepare = clock.Elapsed.TotalMilliseconds; clock.Restart();
                var suggested = UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region));
                var suggest = clock.Elapsed.TotalMilliseconds;
                // Identical rectangular mask isolates inference from detector output changes.
                var mask = new byte[area.Width * area.Height];
                for (var y = (int)region.Y - area.Y + 35; y < (int)region.Y - area.Y + 125; y++)
                    Array.Fill(mask, (byte)255, y * area.Width + (int)region.X - area.X + 25, 110);
                clock.Restart();
                var result = UiPump.Wait(LocalClean.GenerateAsync(area, mask));
                var generate = clock.Elapsed.TotalMilliseconds;
                var prefix = Path.Combine(directory, Path.GetFileNameWithoutExtension(file));
                if (repeat == 0)
                {
                    File.WriteAllBytes(prefix + "-patch.png", result.Patch.Image.ToArray());
                    File.WriteAllBytes(prefix + "-preview.png", result.Preview);
                    File.WriteAllBytes(prefix + "-mask.bin", suggested);
                }
                samples.Add(new { file = page.Name, sha256 = Convert.ToHexString(SHA256.HashData(artwork)), repeat,
                    processFirst = samples.Count == 0, region = new { region.X, region.Y, region.Width, region.Height },
                    area = new { area.Width, area.Height }, maskPixels = mask.Count(v => v != 0), suggestedPixels = suggested.Count(v => v != 0),
                    prepareMs = prepare, suggestMs = suggest, generateMs = generate,
                    patchHash = Convert.ToHexString(SHA256.HashData(result.Patch.Image.Span)),
                    suggestionHash = Convert.ToHexString(SHA256.HashData(suggested)) });
                Console.WriteLine($"{page.Name} repeat={repeat}: crop={prepare:F1} ms, mask={suggest:F1} ms, preview={generate:F1} ms");
            }
        }
        var report = new { machine = Environment.MachineName, processors = Environment.ProcessorCount, os = Environment.OSVersion.VersionString,
            framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription, modelHash = LocalClean.ModelHash, threads = 4,
            note = "First process operation and three repeats per identical crop/mask; other fixture first runs reuse process resources. No network, document acceptance or accuracy score.", samples };
        File.WriteAllText(Path.Combine(directory, "timings.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }
}

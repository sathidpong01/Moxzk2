using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Processing.Gpu;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class CleanPerformanceChecks
{
    private sealed record CleanSample(SourceRegion Region, CleanArea Area, byte[] Mask, CleanInferenceCrop? Crop);

    public static void AdaptiveChapter(string directory, bool gpu)
    {
        if (!File.Exists(LocalDetection.ModelPath) || !File.Exists(LocalClean.ModelPath))
            throw new InvalidOperationException("The pinned Detect and LaMa models must already be installed.");
        Directory.CreateDirectory(directory);
        GpuAcceleration.SetPreference(gpu);
        try
        {
            if (gpu)
            {
                UiPump.Wait(GpuAcceleration.RefreshAsync());
                if (!GpuAcceleration.Status.Ready) throw new InvalidOperationException(GpuAcceleration.Status.Message + " " + GpuAcceleration.Diagnostic);
            }
            var results = new List<object>();
            var exclusions = new List<object>();
            var warmed = false;
            var chapterClock = Stopwatch.StartNew();
            foreach (var (file, index) in HardTestFixtures.Chapter().Select((file, index) => (file, index)))
            {
                var artwork = File.ReadAllBytes(file);
                using var bitmap = SKBitmap.Decode(artwork);
                var page = new PageDocument(Guid.NewGuid(), Path.GetFileName(file), artwork, bitmap.Width, bitmap.Height, []);
                CleanSample? compact = null, full = null, flat = null;
                foreach (var box in UiPump.Wait(LocalDetection.DetectAsync(page)).Where(box => box.Kind != TextRegionKind.BackgroundText))
                {
                    var region = box.ToSourceRegion();
                    if (region.Width + 192 > 1024 || region.Height + 192 > 1024) continue;
                    var area = UiPump.Wait(LocalClean.PrepareAsync(page, region));
                    var mask = UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region, useGpu: false));
                    if (!mask.Any(value => value != 0)) continue;
                    var crop = CleanInferenceCrop.TryCreate(area, region, mask, default);
                    if (FlatBalloonFill.TryCreate(area, region, mask, default) is not null) flat ??= new(region, area, mask, null);
                    else if (crop is null) full ??= new(region, area, mask, null);
                    else compact ??= new(region, area, mask, crop);
                    if (compact is not null && full is not null && flat is not null) break;
                }
                var samples = new[] { compact, full ?? flat }.OfType<CleanSample>().ToArray();
                if (samples.Length == 0) { exclusions.Add(new { page = index + 1, reason = "No detected region with a usable Clean mask" }); continue; }
                for (var sampleIndex = 0; sampleIndex < samples.Length; sampleIndex++)
                {
                    var (region, area, mask, crop) = samples[sampleIndex];
                    if (!warmed)
                    {
                        UiPump.Wait(LocalClean.GenerateForDetectedTextAsync(area, region, mask, default, adaptContext: false));
                        warmed = true;
                    }
                    (CleanResult Result, double Milliseconds) Measure(bool adaptive)
                    {
                        var clock = Stopwatch.StartNew();
                        var result = UiPump.Wait(LocalClean.GenerateForDetectedTextAsync(area, region, mask, default, adaptContext: adaptive));
                        return (result, clock.Elapsed.TotalMilliseconds);
                    }
                    var adaptiveFirst = (index + sampleIndex) % 2 == 0;
                    var first = Measure(adaptiveFirst);
                    var second = Measure(!adaptiveFirst);
                    var baseline = adaptiveFirst ? second : first;
                    var adaptive = adaptiveFirst ? first : second;
                    var name = $"{index + 1:D2}-{sampleIndex + 1}";
                    var comparison = Compare(area, mask, baseline.Result, adaptive.Result);
                    File.WriteAllBytes(Path.Combine(directory, name + "-before.png"), baseline.Result.Preview);
                    File.WriteAllBytes(Path.Combine(directory, name + "-after.png"), adaptive.Result.Preview);
                    results.Add(new { page = index + 1, sample = sampleIndex + 1, kind = region.Kind.ToString(),
                        sourceRegion = new { region.X, region.Y, region.Width, region.Height },
                        beforeBackend = baseline.Result.Backend.ToString(), afterBackend = adaptive.Result.Backend.ToString(),
                        baselineMs = baseline.Milliseconds, adaptiveMs = adaptive.Milliseconds,
                        baselineWidth = area.Width, baselineHeight = area.Height,
                        adaptiveWidth = crop?.Area.Width ?? area.Width, adaptiveHeight = crop?.Area.Height ?? area.Height,
                        comparison });
                    Console.WriteLine($"{name} {region.Kind}: {area.Width}x{area.Height} -> {crop?.Area.Width ?? area.Width}x{crop?.Area.Height ?? area.Height}; " +
                        $"{baseline.Milliseconds:N0} -> {adaptive.Milliseconds:N0} ms ({adaptive.Result.Backend})");
                }
            }
            var report = new { backend = gpu ? GpuAcceleration.Status.Adapter?.Name : "CPU", model = LocalClean.ModelHash,
                pages = HardTestFixtures.PageCount, totalSeconds = chapterClock.Elapsed.TotalSeconds, exclusions, results };
            File.WriteAllText(Path.Combine(directory, "comparison.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally { GpuAcceleration.SetPreference(false); }
    }

    private static object Compare(CleanArea area, byte[] mask, CleanResult baseline, CleanResult adaptive)
    {
        using var original = SKBitmap.Decode(area.Image);
        using var before = SKBitmap.Decode(baseline.Patch.Image.ToArray());
        using var after = SKBitmap.Decode(adaptive.Patch.Image.ToArray());
        using var preview = SKBitmap.Decode(adaptive.Preview);
        if (adaptive.Patch.X != area.X || adaptive.Patch.Y != area.Y || adaptive.Patch.Width != area.Width || adaptive.Patch.Height != area.Height)
            throw new InvalidOperationException("Adaptive Clean moved the original patch coordinates.");
        var originalPixels = original.Pixels;
        var beforePixels = before.Pixels;
        var afterPixels = after.Pixels;
        var previewPixels = preview.Pixels;
        int changed = 0, large = 0, count = 0;
        long sum = 0;
        for (var i = 0; i < mask.Length; i++)
        {
            if (mask[i] == 0)
            {
                if (afterPixels[i].Alpha != 0 || previewPixels[i] != originalPixels[i])
                    throw new InvalidOperationException("Adaptive Clean changed pixels outside the original mask.");
                continue;
            }
            if (afterPixels[i].Alpha != 255) throw new InvalidOperationException("Adaptive Clean dropped part of the original mask.");
            var a = afterPixels[i]; var b = beforePixels[i];
            var delta = Math.Max(Math.Abs(a.Red - b.Red), Math.Max(Math.Abs(a.Green - b.Green), Math.Abs(a.Blue - b.Blue)));
            if (delta > 0) changed++;
            if (delta >= 32) large++;
            sum += delta;
            count++;
        }
        return new { maskPixels = count, changedPixels = changed, largeDifferencePixels = large, meanChannelDifference = sum / (double)count };
    }

    public static void Run(string directory)
    {
        if (!File.Exists(LocalClean.ModelPath)) throw new InvalidOperationException("Provision the pinned LaMa model before timing.");
        Directory.CreateDirectory(directory);
        var samples = new List<object>();
        foreach (var file in HardTestFixtures.Sample())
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

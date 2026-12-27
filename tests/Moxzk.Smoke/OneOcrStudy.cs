using System.Diagnostics;
using System.Text.Json;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Processing;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static partial class OneOcrStudy
{
    static string Root => Environment.GetEnvironmentVariable("MOXZK_STUDY_OUTPUT") ?? "artifacts/comic-translate/oneocr";
    static void Save(SKBitmap image, string file)
    {
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(file, encoded.ToArray());
    }

    internal static void TraceWorker(string trace)
    {
        string? previous = null;
        OneOcrNative.TestObserver = (crop, lines, result) =>
        {
            var prefix = File.ReadAllText(trace);
            var call = previous == prefix ? prefix + "-retry" : prefix;
            previous = prefix;
            Save(crop, call + ".png");
            File.WriteAllText(call + ".json", JsonSerializer.Serialize(new { lines, result }));
        };
    }

    internal static void Run(string mode)
    {
        if (mode is not ("read" or "baseline" or "trial" or "replay" or "accept")) throw new ArgumentException(mode);
        Directory.CreateDirectory(Root);
        var trace = Path.GetFullPath(Root + "/" + mode + "-active.txt");
        if (mode is "read" or "trial") Environment.SetEnvironmentVariable("MOXZK_SMOKE_ONEOCR_TRACE", trace);
        try
        {
            foreach (var (lang, name, ext) in new[] { ("en", "English", "*.png"), ("ja", "Japan", "*.webp") })
                foreach (var file in Directory.GetFiles("tests/fixtures/Image " + name, ext)
                    .OrderBy(f => int.Parse(Path.GetFileNameWithoutExtension(f).Split('_')[0])))
                {
                    var num = int.Parse(Path.GetFileNameWithoutExtension(file).Split('_')[0]);
                    var dir = Directory.CreateDirectory($"{Root}/{lang}{num:00}").FullName;
                    var path = dir + "/page.json";
                    if (mode == "replay") { Replay(dir, lang == "ja"); continue; }
                    if (mode == "trial" && (!Truth.Pages.ContainsKey(Path.GetFileName(dir)) || File.Exists(dir + "/trial.json"))) continue;
                    if (mode == "read" && File.Exists(path)) continue;
                    using var stream = File.OpenRead(file);
                    using var image = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(file), stream));
                    var page = image.Document;
                    Console.WriteLine($"{mode} {file}");
                    if (mode == "accept") CheckAcceptance(dir, page);
                    else if (mode == "trial") Trial(dir, page, trace);
                    else if (mode == "baseline") ProcessPage(dir, page, image.Image);
                    else ReadPage(file, dir, page, trace);
                }
        }
        finally
        {
            OneOcr.Stop();
            if (mode is "read" or "trial")
            {
                Environment.SetEnvironmentVariable("MOXZK_SMOKE_ONEOCR_TRACE", null);
                File.Delete(trace);
            }
        }
    }

    static void CheckAcceptance(string dir, PageDocument page)
    {
        using var data = JsonDocument.Parse(File.ReadAllBytes(dir + "/page.json"));
        var reads = data.RootElement.GetProperty("reads");
        var regions = ReadRegions(dir);
        var doc = new EditorDocument();
        doc.LoadProject([page with { Regions = [.. regions] }]);
        int accepted = 0;
        for (int i = 0; i < regions.Length; i++)
        {
            var alternative = reads[i].GetProperty("ColumnAlternative").GetString() ??
                (reads[i].TryGetProperty("RetryAlternative", out var retry) ? retry.GetString() : null);
            if (alternative is null) continue;
            doc.SelectRegion(regions[i].Id);
            var target = doc.CaptureOcrTarget()!;
            if (target.Source != regions[i].Source || !doc.TryApplyOcr(target, alternative) ||
                doc.SelectedRegion != (regions[i] with { Source = alternative }))
                throw new InvalidDataException("Wrong column target: " + dir);
            accepted++;
        }
        var updated = doc.SelectedPage!;
        var frames = PageTranslation.Frames(doc.DocumentId, updated);
        for (var i = 0; i < accepted; i++) doc.Undo();
        if (!doc.SelectedPage!.Regions.SequenceEqual(regions)) throw new InvalidDataException("Undo failed: " + dir);
        File.WriteAllText(dir + "/accepted.json", JsonSerializer.Serialize(new
        {
            accepted, regions = updated.Regions, packet = frames.Select(f => new { f.Id, f.Source })
        }));
    }

    static void ReadPage(string file, string dir, PageDocument page, string trace)
    {
        var timer = Stopwatch.StartNew();
        var regions = UiPump.Wait(LocalDetection.DetectAsync(page)).Select(b => b.ToSourceRegion()).ToArray();
        var detectMs = timer.Elapsed.TotalMilliseconds;
        var reads = new List<object>();
        for (int i = 0; i < regions.Length; i++)
        {
            var r = regions[i];
            var prefix = $"{dir}/{i}";
            File.WriteAllText(trace, prefix);
            timer.Restart();
            var result = UiPump.Wait(LocalOcr.ReadLocalAsync(page, r, ReadingEngine.OneOcr, true, default, includePreview: false));
            var elapsedMs = timer.Elapsed.TotalMilliseconds;
            if (!File.Exists(prefix + ".json")) throw new InvalidDataException(prefix);
            regions[i] = r with { Source = result.Text };
            reads.Add(new { elapsedMs, result.ReviewCandidate, result.Status, result.ColumnAlternative,
                result.RetryAlternative, retryMode = result.RetryMode?.ToString() });
        }
        page = page with { Regions = [.. regions] };
        var frames = PageTranslation.Frames(Guid.NewGuid(), page);
        File.WriteAllText(dir + "/page.json", JsonSerializer.Serialize(new
        {
            file,
            page.PixelWidth,
            page.PixelHeight,
            detectMs,
            regions,
            reads,
            packet = frames.Select(f => new { f.Id, f.Source, f.Translate }),
            chinese = AutoOcrModels.ChineseInstalled
        }));
    }

    internal static void CheckReplay()
    {
        var column = Arrange([new("左", 0, 0, 28, 104), new("右", 82, 8, 31, 185), new("中", 42, 4, 28, 182)], true, 120, 200);
        var horizontal = Arrange([new("B", 4, 24, 80, 15), new("A", 11, 2, 63, 15)], false, 100, 50);
        var ruby = Arrange([new("ん", 60, 0, 10, 12), new("本文", 12, 0, 32, 90), new("字", 0, 0, 32, 80)], true, 80, 100);
        if (column.ordered != "右\n中\n左" || horizontal.joined != "A B" || ruby.small.Single() != "ん" ||
            !ruby.ordered.Contains("ん") || ruby.filtered.Contains("ん") || Arrange([], false, 40, 40).ordered != "")
            throw new InvalidDataException("OneOCR line replay failed");
        var good = new SourceRegion(Guid.NewGuid(), 0, 0, 20, 20);
        using var bitmap = new SKBitmap(40, 40);
        using var image = SKImage.FromBitmap(bitmap);
        var results = new List<Guid>();
        foreach (var r in new[] { good with { Id = Guid.NewGuid(), X = -1 }, good })
        {
            try
            {
                using var crop = LocalOcr.SliceCrop(image, 40, 40, r, out _, out _);
                results.Add(r.Id);
            }
            catch (OcrException) when (r.Id != good.Id) { }
        }
        if (results.Single() != good.Id) throw new InvalidDataException("Invalid crop shifted the next region.");
        Console.WriteLine("PASS: OneOCR replay, small lines, empty result and invalid region isolation.");
    }
}

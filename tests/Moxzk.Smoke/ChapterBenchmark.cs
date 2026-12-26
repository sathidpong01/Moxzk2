using System.Collections.Immutable;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Mcp;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;
using SkiaSharp;
using System.IO.Compression;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;

namespace Moxzk.Smoke;

internal static class ChapterBenchmark
{
    public static void Reader(string file)
    {
        using var stream = File.OpenRead(file);
        using var image = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(file), stream));
        var page = image.Document;
        var regions = UiPump.Wait(LocalDetection.DetectAsync(page)).Select(r =>
            new SourceRegion(Guid.NewGuid(), r.X, r.Y, r.Width, r.Height) { Kind = r.Kind }).ToArray();
        if (regions.Length == 0) throw new InvalidDataException("No OCR targets.");
        using var process = Process.GetCurrentProcess();
        Console.WriteLine($"OCR {regions.Length} targets: round, elapsed ms, CPU ms, peak MiB, result SHA256");
        for (int round = 0; round < 6; round++)
        {
            var cpu = process.TotalProcessorTime;
            var timer = Stopwatch.StartNew();
            var result = regions.Select(r => UiPump.Wait(LocalOcr.ReadLocalAsync(page, r, ReadingEngine.Local, true, default)))
                .Select(r => new { r.Text, r.Script, r.Status, r.Language, r.ReviewCandidate }).ToArray();
            process.Refresh();
            Console.WriteLine($"{round} {timer.ElapsedMilliseconds} {(process.TotalProcessorTime - cpu).TotalMilliseconds:0} " +
                $"{process.PeakWorkingSet64 / 1048576} {PageTranslation.Hash(result)}");
        }
    }

    public static void Project(string copy, string root, string mode)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        Console.WriteLine($"{mode} {folder}");
        SkiaBuffers.ResetDecodeCount();
        using var process = Process.GetCurrentProcess();
        var watch = Stopwatch.StartNew();
        void Mark(string name)
        {
            process.Refresh();
            Console.WriteLine($"{name} {watch.ElapsedMilliseconds} ms decodes {SkiaBuffers.DecodeCount} peak {process.PeakWorkingSet64 / 1048576} MiB");
            SkiaBuffers.ResetDecodeCount();
            watch.Restart();
        }
        var project = UiPump.Wait(ProjectFile.LoadAsync(copy));
        var pages = project.Pages;
        Mark($"Load {pages.Length} pages {pages.Sum(p => p.Texts.Length)} texts");
        switch (mode)
        {
            case "review":
                for (int round = 0; round < 6; round++)
                {
                    int fitted = 0;
                    foreach (var page in pages)
                    {
                        // Keep the per-page benchmark independent of the saved project-wide scale.
                        var reference = PageTranslation.Reference(pages, project.Story, page.Id, "th", forLayout: true);
                        fitted += UiPump.Wait(AutomaticLettering.ReflowAsync(page, page.Texts,
                            McpLettering.ProtectedWords(reference, null), default)).Count;
                    }
                    Mark($"Fit {round} targets {fitted}");
                    using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    for (var pi = 0; pi < pages.Length; pi++)
                    {
                        var page = pages[pi];
                        var (reply, _) = UiPump.Wait(Task.Run(() => McpWorkspaceBridge.ReviewRenderedAsync(page, 8000000, default)));
                        if (!reply.Ok) throw new InvalidDataException(reply.Error);
                        if (round == 0 && (pi == 6 || pi == 14))
                        {
                            using var metaDoc = JsonDocument.Parse(reply.Content!.Single(b => b.Type == "text").Text!);
                            var r = metaDoc.RootElement;
                            Console.WriteLine($"  QA Page {pi + 1}: status={r.GetProperty("status").GetString()} collisions={r.GetProperty("collidingFrames").GetArrayLength()} counts={r.GetProperty("categoryCounts").GetRawText()}");
                        }
                        foreach (var block in reply.Content!)
                            digest.AppendData(block.Data is { } data ? Convert.FromBase64String(data) :
                                System.Text.Encoding.UTF8.GetBytes(block.Text!));
                    }
                    Mark($"QA {round} {Convert.ToHexString(digest.GetHashAndReset())}");
                }
                break;
            case "layout":
                var fittedPages = pages.ToBuilder();
                for (int i = 0; i < pages.Length; i++)
                {
                    var page = pages[i];
                    var placements = UiPump.Wait(AutomaticLettering.ReflowAsync(page, page.Texts, project.Story,
                        "th", new(pages, project.Dialogue), default));
                    var next = page with { Texts = [.. page.Texts.Select(t => placements.TryGetValue(t.Id, out var layout)
                        ? layout.Apply(t) : t)] };
                    fittedPages[i] = next;
                    Console.WriteLine($"Page {i+1} fitted {placements.Count} " +
                        $"overflow {next.Texts.Count(t => TextFitting.Overflows(t))} collisions {McpLettering.Collisions(next, default).Length}");
                    var terms = project.Story.Memories.SelectMany(m => m.Terms).Select(t => t.Translation).Distinct().ToArray();
                    Console.WriteLine($"Split terms on page {i+1}: {next.Texts.Count(t => McpLettering.SplitsTerm(t, terms))}");
                }
                Mark("Reflow and inspect");
                UiPump.Wait(PageExport.ZipAsync(Path.Combine(folder, "reflow.zip"), fittedPages.ToImmutable()));
                Mark("Export");
                break;
            case "saved":
                for (int i = 0; i < pages.Length; i++)
                {
                    var page = pages[i];
                    File.WriteAllBytes(Path.Combine(folder, $"{i+1}-original"), page.Artwork.ToArray());
                    using var clean = ArtworkFit.Composite(page, default);
                    using var png = clean.Encode(SKEncodedImageFormat.Png, 100);
                    File.WriteAllBytes(Path.Combine(folder, $"{i+1}-clean.png"), png.ToArray());
                }
                Mark("Saved layers");
                UiPump.Wait(PageExport.ZipAsync(Path.Combine(folder, "final.zip"), pages));
                Mark("Export");
                break;
            case "outside":
                foreach (var page in pages)
                {
                    var original = page with { Patches = [] };
                    var regions = page.Regions.Where(r => r.TextId != null && r.Kind is TextRegionKind.Aside or TextRegionKind.FreeText).ToArray();
                    if (regions.Length == 0) continue;
                    var index = pages.IndexOf(page) + 1;
                    using var source = ArtworkFit.DecodeOriginal(page, default);
                    using var saved = ArtworkFit.Composite(page, source, default);
                    var findings = ArtworkFit.Inspect(page, saved, false, default, source).Issues;
                    Console.WriteLine($"Page {index} damagedBackground warnings {findings.Count(f => f.Type == "damagedBackground")}");
                    var results = new List<CleanPatch>();
                    foreach (var region in regions)
                    {
                        var area = UiPump.Wait(LocalClean.PrepareAsync(original, region));
                        var mask = UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region, default, useGpu: false));
                        using var areaBitmap = SkiaBuffers.DecodeBitmap(area.Image);
                        if (areaBitmap is not null) ResidualInk.Refine(areaBitmap, area, region, original, mask, default);
                        if (!mask.Any(v => v != 0)) continue;
                        var result = UiPump.Wait(LocalClean.GenerateForDetectedTextAsync(area, region, mask, default, includePreview: false, predecodedSource: areaBitmap));
                        results.Add(result.Patch);
                    }
                    using var rebuilt = ArtworkFit.Composite(original with { Patches = [.. results] }, source, default);
                    using var data = rebuilt.Encode(SKEncodedImageFormat.Png, 100);
                    File.WriteAllBytes(Path.Combine(folder, $"{index}-outside.png"), data.ToArray());
                    Console.WriteLine($"Page {index} patches {results.Count}/{regions.Length} damage saved " +
                        $"{regions.Count(r => ResidualInk.Damaged(source, saved, r, 0, 0, default))} new " +
                        $"{regions.Count(r => ResidualInk.Damaged(source, rebuilt, r, 0, 0, default))}");
                }
                Mark("Rebuild outside lettering backgrounds");
                break;
            case "clean-pages":
                int totalFlat = 0, totalLama = 0;
                foreach (var index in new[] { 1, 2, 7, 14, 15 })
                {
                    if (index > pages.Length) continue;
                    var page = pages[index - 1];
                    var original = page with { Patches = [] };
                    using var source = ArtworkFit.DecodeOriginal(page, default);
                    using var saved = ArtworkFit.Composite(page, source, default);
                    var patches = new List<CleanPatch>();
                    var pFlat = 0; var pLama = 0; var pDamaged = 0;
                    foreach (var region in original.Regions.Where(r => r.TextId != null && r.Kind != TextRegionKind.BackgroundText))
                    {
                        var area = UiPump.Wait(LocalClean.PrepareAsync(original, region));
                        var mask = UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region, default, useGpu: false));
                        using var areaBitmap = SkiaBuffers.DecodeBitmap(area.Image);
                        if (areaBitmap is not null) ResidualInk.Refine(areaBitmap, area, region, original, mask, default);
                        if (!mask.Any(v => v != 0)) continue;
                        var result = UiPump.Wait(LocalClean.GenerateForDetectedTextAsync(area, region, mask, default, includePreview: false, predecodedSource: areaBitmap));
                        if (result.Backend == CleanBackend.FlatFill) pFlat++; else pLama++;
                        if (result.Backend != CleanBackend.FlatFill && areaBitmap is not null &&
                            ResidualInk.Damaged(area, region, result, default, areaBitmap))
                        {
                            pDamaged++;
                            Console.WriteLine($"  Page {index} region {region.Kind} ({(int)region.X},{(int)region.Y}) flagged damagedBackground (kept original)");
                            continue;
                        }
                        patches.Add(result.Patch);
                    }
                    totalFlat += pFlat; totalLama += pLama;
                    using var rebuilt = ArtworkFit.Composite(original with { Patches = [.. patches] }, source, default);
                    using var sheet = new SKBitmap(source.Width * 3, source.Height);
                    using (var canvas = new SKCanvas(sheet))
                    {
                        canvas.DrawBitmap(source, 0, 0);
                        canvas.DrawBitmap(saved, source.Width, 0);
                        canvas.DrawBitmap(rebuilt, source.Width * 2, 0);
                    }
                    using var data = sheet.Encode(SKEncodedImageFormat.Png, 100);
                    File.WriteAllBytes(Path.Combine(folder, $"page{index}-3way.png"), data.ToArray());
                    Console.WriteLine($"Page {index}: flat={pFlat} lama={pLama} flagged={pDamaged}");
                }
                Mark($"Clean pages total flat={totalFlat} lama={totalLama}");
                break;
            case "detect":
            case "local":
                int boxes = 0, read = 0, cleaned = 0;
                foreach (var page in pages) boxes += UiPump.Wait(LocalDetection.DetectAsync(page with { Regions = [], Texts = [], Patches = [], Paint = [] })).Length;
                Mark($"Detect {boxes}");
                if (mode == "detect") break;
                foreach (var page in pages)
                    foreach (var region in page.Regions)
                        if (UiPump.Wait(LocalOcr.ReadLocalAsync(page, region, ReadingEngine.Local, true, default, false)).Text.Length > 0) read++;
                Mark($"OCR nonempty {read}");
                foreach (var page in pages)
                {
                    var original = page with { Patches = [] };
                    foreach (var region in original.Regions.Where(r => r.TextId != null))
                    {
                        var area = UiPump.Wait(LocalClean.PrepareAsync(original, region));
                        var mask = UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region, default, useGpu: false));
                        if (!mask.Any(b => b != 0)) continue;
                        var result = UiPump.Wait(LocalClean.GenerateForDetectedTextAsync(area, region, mask, default));
                        File.WriteAllBytes(Path.Combine(folder, $"{++cleaned}.png"), result.Patch.Image.ToArray());
                    }
                }
                Mark($"Clean independent patches {cleaned}");
                break;
            default: throw new ArgumentException("Expected saved, layout, review, outside, detect or local.");
        }
    }

    public static void Run(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        SkiaBuffers.ResetDecodeCount();
        var timer = Stopwatch.StartNew();
        void Mark(string stage)
        {
            Console.WriteLine($"{stage}: {timer.ElapsedMilliseconds} ms (decodes {SkiaBuffers.DecodeCount})");
            SkiaBuffers.ResetDecodeCount();
            timer.Restart();
        }
        var pages = new List<PageDocument>();
        foreach (var file in HardTestFixtures.Chapter())
        {
            using var stream = File.OpenRead(file);
            using var image = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(file), stream));
            pages.Add(image.Document);
        }
        Mark("Import 31");
        for (var i = 0; i < pages.Count; i++)
        {
            var text = new TextObject(Guid.NewGuid(), 20, 20, 360, 160, Text: "ลองจัดข้อความภาษาไทยในกรอบคำพูด", OutlineWidth: 2);
            pages[i] = pages[i] with { Texts = [text with { FontSize = TextFitting.FontSizeToFit(text) ?? 24 }] };
        }
        Mark("Fit 31 synthetic captions");
        var project = Path.Combine(folder, "chapter.moxzk");
        UiPump.Wait(ProjectFile.SaveAsync(project, new(Guid.NewGuid(), 0, [.. pages])));
        Mark("Save");
        var loaded = UiPump.Wait(ProjectFile.LoadAsync(project)).Pages;
        if (!loaded.Select(p => p.Id).SequenceEqual(pages.Select(p => p.Id))) throw new InvalidDataException();
        Mark("Open");
        foreach (var page in loaded)
        {
            using var image = UiPump.Wait(ImageImport.DecodeAsync(page));
        }
        Mark("Decode 31 sequentially");
        var zip = Path.Combine(folder, "chapter.zip");
        UiPump.Wait(PageExport.ZipAsync(zip, loaded));
        using var archive = ZipFile.OpenRead(zip);
        if (archive.Entries.Count != HardTestFixtures.PageCount) throw new InvalidDataException();
        Mark("Render and ZIP 31");
        using var first = UiPump.Wait(ImageImport.DecodeAsync(loaded[0]));
        var png = Path.Combine(folder, "first.png");
        timer.Restart();
        UiPump.Wait(PageExport.PngAsync(png, loaded[0], first.Image));
        Mark("PNG first page");
        using var entry = archive.Entries.First().Open();
        using var encoded = new MemoryStream();
        entry.CopyTo(encoded);
        if (!encoded.ToArray().SequenceEqual(File.ReadAllBytes(png))) throw new InvalidDataException("PNG and ZIP disagree.");
        Console.WriteLine($"Peak working set {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MiB");
    }

    public static void RunReal(string root, int maxPages = 31)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        SkiaBuffers.ResetDecodeCount();
        using var process = Process.GetCurrentProcess();
        var timer = Stopwatch.StartNew();
        void Mark(string stage)
        {
            process.Refresh();
            Console.WriteLine($"{stage}: {timer.ElapsedMilliseconds} ms (decodes {SkiaBuffers.DecodeCount}, peak {process.PeakWorkingSet64 / 1048576} MiB)");
            SkiaBuffers.ResetDecodeCount();
            timer.Restart();
        }
        var samples = new System.Collections.Concurrent.ConcurrentQueue<(string Name, double Ms)>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Moxzk.Ocr" or "Moxzk.Clean",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = a => samples.Enqueue(($"{a.Source.Name}/{a.OperationName} {a.GetTagItem("bucket")}".TrimEnd(), a.Duration.TotalMilliseconds))
        };
        ActivitySource.AddActivityListener(listener);
        var hashes = new List<string>();
        var files = HardTestFixtures.Chapter().Take(maxPages).ToArray();
        var pages = new List<PageDocument>(files.Length);
        foreach (var file in files)
        {
            using var stream = File.OpenRead(file);
            using var image = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(file), stream));
            pages.Add(image.Document);
        }
        Mark($"Import {pages.Count}");
        var detectedTotal = 0;
        for (var i = 0; i < pages.Count; i++)
        {
            var boxes = UiPump.Wait(LocalDetection.DetectAsync(pages[i]));
            var regions = boxes.Select(b => b.ToSourceRegion()).ToArray();
            detectedTotal += regions.Length;
            pages[i] = pages[i] with { Regions = [.. regions] };
        }
        Mark($"Detect {pages.Count} ({detectedTotal} regions)");
        var ocrNonEmpty = 0;
        var ocrTotal = 0;
        for (var i = 0; i < pages.Count; i++)
        {
            var regions = pages[i].Regions.ToBuilder();
            for (var r = 0; r < regions.Count; r++)
            {
                ocrTotal++;
                var result = UiPump.Wait(LocalOcr.ReadLocalAsync(pages[i], regions[r], ReadingEngine.Local, true, default, includePreview: false));
                hashes.Add($"ocr {i} {r} {PageTranslation.Hash(new { result.Text, result.Script, result.Language, result.Status, result.ReviewCandidate })}");
                if (!string.IsNullOrWhiteSpace(result.Text)) ocrNonEmpty++;
                regions[r] = regions[r] with { Source = result.Text };
            }
            pages[i] = pages[i] with { Regions = regions.ToImmutable() };
        }
        Mark($"OCR {ocrNonEmpty}/{ocrTotal}");
        // Offline mock translations for Fit/Clean/QA pipeline measurement (no Live Google API).
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            var regions = page.Regions.ToBuilder();
            var texts = new List<TextObject>();
            for (var r = 0; r < regions.Count; r++)
            {
                if (regions[r].Kind == TextRegionKind.BackgroundText || string.IsNullOrWhiteSpace(regions[r].Source)) continue;
                var text = new TextObject(Guid.NewGuid(), regions[r].X, regions[r].Y, regions[r].Width, regions[r].Height,
                    Text: "คำแปลจำลอง", OutlineWidth: regions[r].Kind.IsOutsideBalloon() ? 2 : 0);
                text = text with { FontSize = TextFitting.FontSizeToFit(text) ?? TextFitting.MinimumAutomaticFontSize };
                texts.Add(text);
                regions[r] = regions[r] with { TextId = text.Id };
            }
            pages[i] = page with { Regions = regions.ToImmutable(), Texts = [.. texts] };
        }
        Mark("Mock captions");
        int flat = 0, lama = 0, skipped = 0;
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            var patches = new List<CleanPatch>();
            foreach (var region in page.Regions.Where(r => LocalClean.NeedsClean(page, r)))
            {
                var area = UiPump.Wait(LocalClean.PrepareAsync(page, region));
                using var areaBitmap = SkiaBuffers.DecodeBitmap(area.Image);
                byte[] mask;
                using (LocalClean.Trace.StartActivity("mask"))
                    mask = UiPump.Wait(CleanMaskSuggestion.CreateLocalAsync(area, region, default, areaBitmap));
                if (areaBitmap is not null) ResidualInk.Refine(areaBitmap, area, region, page, mask, default);
                hashes.Add($"mask {i} {area.X} {area.Y} {area.Width} {area.Height} {Convert.ToHexString(SHA256.HashData(mask))}");
                if (!mask.Any(v => v != 0)) { skipped++; continue; }
                var result = UiPump.Wait(LocalClean.GenerateForDetectedTextAsync(area, region, mask, default, includePreview: false, predecodedSource: areaBitmap));
                if (result.Backend == CleanBackend.FlatFill) flat++; else lama++;
                patches.Add(result.Patch);
            }
            pages[i] = page with { Patches = [.. patches] };
        }
        Mark($"Clean {flat + lama} (flat {flat}, lama {lama}, skipped {skipped})");
        int fitted = 0;
        for (var i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            var layouts = UiPump.Wait(AutomaticLettering.ReflowAsync(page, page.Texts, [], default));
            fitted += layouts.Count;
            pages[i] = page with { Texts = [.. page.Texts.Select(t => layouts.TryGetValue(t.Id, out var l) ? l.Apply(t) : t)] };
        }
        Mark($"Fit {fitted}");
        int warnings = 0;
        for (var i = 0; i < pages.Count; i++)
        {
            using var original = ArtworkFit.DecodeOriginal(pages[i], default);
            using var clean = ArtworkFit.Composite(pages[i], original, default);
            var issues = ArtworkFit.Inspect(pages[i], clean, false, default, original).Issues;
            warnings += issues.Count;
            var regionIds = pages[i].Regions.Select(r => r.Id).ToList();
            var textIds = pages[i].Texts.Select(t => t.Id).ToList();
            foreach (var issue in issues)
                hashes.Add($"qa {i} {regionIds.IndexOf(issue.RegionId)} {textIds.IndexOf(issue.TextId)} {issue.Type}");
        }
        Mark($"QA {warnings} issues");
        var project = Path.Combine(folder, "chapter-real.moxzk");
        UiPump.Wait(ProjectFile.SaveAsync(project, new(Guid.NewGuid(), 0, [.. pages])));
        Mark("Save");
        var loaded = UiPump.Wait(ProjectFile.LoadAsync(project)).Pages;
        Mark("Load");
        var overflow = loaded.Count(p => TextFitting.FirstOverflow([p]) is not null);
        if (overflow == 0)
        {
            UiPump.Wait(PageExport.ZipAsync(Path.Combine(folder, "chapter-real.zip"), loaded));
            Mark($"Export {loaded.Length}");
        }
        else
        {
            Mark($"Export skipped ({overflow} pages have overflowing synthetic captions)");
        }
        Console.WriteLine($"Peak working set {process.PeakWorkingSet64 / 1048576} MiB");
        File.WriteAllLines(Path.Combine(folder, "quality.txt"), hashes);
        foreach (var group in samples.GroupBy(s => s.Name).OrderBy(g => g.Key))
            Console.WriteLine(FormattableString.Invariant($"{group.Key} calls={group.Count()} ms={group.Sum(s => s.Ms):F1}"));
    }

    private sealed class MockGoogleHandler(Func<HttpRequestMessage, int, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public readonly List<string> Bodies = [];
        private int _calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.Content is not null) Bodies.Add(await request.Content.ReadAsStringAsync(token));
            return reply(request, ++_calls);
        }
    }

    public static void Phase6Offline(string copy)
    {
        static void Assert(bool ok, string msg) { if (!ok) throw new InvalidOperationException(msg); }
        var project = UiPump.Wait(ProjectFile.LoadAsync(copy));
        var totalPayload = 0;
        var checkedPages = 0;
        foreach (var index in new[] { 1, 4, 8, 11, 12 })
        {
            if (index > project.Pages.Length) continue;
            var page = project.Pages[index - 1];
            var target = PageTranslation.Capture(Guid.NewGuid(), project.Pages, page.Id, replaceExisting: true);
            var reference = PageTranslation.Reference(project.Pages, project.Story, page.Id, "th");
            var handler = new MockGoogleHandler((_, _) =>
            {
                var ids = target.Frames.Where(f => f.Translate).Select((f, i) => new
                {
                    id = (i + 1).ToString(),
                    text = string.IsNullOrEmpty(f.Text) ? "ทดสอบ" : f.Text
                }).ToArray();
                var inner = JsonSerializer.Serialize(new { translations = ids });
                var body = JsonSerializer.Serialize(new
                {
                    status = "completed",
                    steps = new[] { new { type = "model_output", content = new[] { new { type = "text", text = inner } } } },
                    usage = new { total_input_tokens = 123, total_output_tokens = 45, total_tokens = 168 }
                });
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            });
            using var http = new HttpClient(handler);
            var client = new GoogleApiClient(http);
            var reply = UiPump.Wait(client.TranslateAsync("offline-test-key", "gemini-3.5-flash", target.Frames, "th",
                reference, collectMemory: false, "default", default));
            Assert(reply.Usage == new TranslationUsage(123, 45, 168), "Usage metadata was not parsed.");
            Assert(reply.Translations.Length == target.Frames.Count(f => f.Translate), $"Page {index} translation count mismatch.");
            if (index == 12)
                Assert(reply.Translations.Any(t => t.Text.Contains("ฉัน / ผม", StringComparison.Ordinal)), "Page 12 pronoun option was lost.");
            var sent = handler.Bodies.Single();
            var bytes = Encoding.UTF8.GetByteCount(sent);
            totalPayload += bytes;
            checkedPages++;
            using var doc = JsonDocument.Parse(sent);
            var sys = doc.RootElement.GetProperty("system_instruction").GetString()!;
            var input = doc.RootElement.GetProperty("input").GetString()!;
            var hasFreeText = target.Frames.Any(f => f.Translate && f.Kind == TextRegionKind.FreeText);
            Assert(hasFreeText == sys.Contains("If outsideBalloon is present", StringComparison.Ordinal),
                $"Page {index} outsideBalloon instruction mismatch.");
            if (string.IsNullOrWhiteSpace(reference.Owner.Notes) && string.IsNullOrWhiteSpace(reference.Owner.Glossary))
                Assert(!sys.Contains("Owner reference JSON:", StringComparison.Ordinal), $"Page {index} leaked empty owner reference.");
            if (string.IsNullOrWhiteSpace(reference.Summary) && reference.Terms.IsDefaultOrEmpty && string.IsNullOrWhiteSpace(reference.NeighboringDialogue))
                Assert(!input.Contains("\"automatic\"", StringComparison.Ordinal), $"Page {index} leaked empty automatic object.");
            Console.WriteLine($"Page {index}: payload {bytes} bytes, frames {target.Frames.Length}, freeText {hasFreeText}, usage parsed");
        }
        // Verify omitted usage stays null, duplicate ID rejected, and 503 retries once.
        var single = ImmutableArray.Create(new DialogueFrame(Guid.NewGuid(), "Hello", "", true, new(Guid.Empty, Guid.Empty, null, "Hello", "")));
        var emptyRef = new TranslationReference(new StoryContext(), "", [], "", "");
        var retryHandler = new MockGoogleHandler((_, call) =>
        {
            if (call == 1) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            var inner = JsonSerializer.Serialize(new { translations = new[] { new { id = "1", text = "สวัสดี" } } });
            var body = JsonSerializer.Serialize(new { status = "completed", steps = new[] { new { type = "model_output", content = new[] { new { type = "text", text = inner } } } } });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        });
        using (var http = new HttpClient(retryHandler))
        {
            var r = UiPump.Wait(new GoogleApiClient(http).TranslateAsync("offline-test-key", "gemini-3.5-flash", single, "th", emptyRef, false, "default", default));
            Assert(r.Usage is null && retryHandler.Bodies.Count == 2 && r.Translations[0].Text == "สวัสดี", "503 retry or omitted usage handling failed.");
        }
        var dupHandler = new MockGoogleHandler((_, _) =>
        {
            var inner = JsonSerializer.Serialize(new { translations = new[] { new { id = "1", text = "ก" }, new { id = "1", text = "ข" } } });
            var body = JsonSerializer.Serialize(new { status = "completed", steps = new[] { new { type = "model_output", content = new[] { new { type = "text", text = inner } } } } });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        });
        using (var http = new HttpClient(dupHandler))
        {
            var threw = false;
            try { UiPump.Wait(new GoogleApiClient(http).TranslateAsync("offline-test-key", "gemini-3.5-flash", single, "th", emptyRef, false, "default", default)); }
            catch (TranslationException) { threw = true; }
            Assert(threw, "Duplicate ID response was not rejected.");
        }
        Console.WriteLine($"PASS: Phase 6 offline ({checkedPages} pages, total payload {totalPayload} bytes, usage parsing, 503 retry, duplicate-ID rejection). Live Google tokens NOT measured.");
    }
}

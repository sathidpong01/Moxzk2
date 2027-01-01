using System.Diagnostics;
using System.Text.Json;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class CleanPhase1Checks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Run(string artifactsDir)
    {
        Directory.CreateDirectory(artifactsDir);
        var tempDir = Path.Combine(Path.GetTempPath(), "moxzk-clean-phase1-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            VerifyAsideFlatFill();
            VerifyWideRegionAutoTiling(tempDir);
            VerifyCrossingInkAndPanelLineProtection();
            VerifyChapterCoverageAudit(tempDir, artifactsDir);
            Console.WriteLine("PASS: Clean Phase 1 checks completed.");
        }
        finally
        {
            try
            {
                if (Path.GetDirectoryName(Path.GetFullPath(tempDir)) == Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) &&
                    Path.GetFileName(tempDir).StartsWith("moxzk-clean-phase1-", StringComparison.Ordinal))
                    Directory.Delete(tempDir, true);
            }
            catch { }
        }
    }

    private static void VerifyAsideFlatFill()
    {
        using var bmp = new SKBitmap(360, 280);
        using (var canvas = new SKCanvas(bmp))
        using (var black = new SKPaint { Color = SKColors.Black })
        {
            canvas.Clear(SKColors.White);
            canvas.DrawRect(130, 100, 90, 60, black);
        }
        using var png = bmp.Encode(SKEncodedImageFormat.Png, 100);
        var aside = new SourceRegion(Guid.NewGuid(), 116, 86, 118, 88, "aside text")
        {
            Kind = TextRegionKind.Aside
        };
        var freeText = aside with { Id = Guid.NewGuid(), Kind = TextRegionKind.FreeText };
        var sfx = aside with { Id = Guid.NewGuid(), Kind = TextRegionKind.SoundEffect };
        var balloon = aside with { Id = Guid.NewGuid(), Kind = TextRegionKind.Balloon, Balloon = new(100, 70, 150, 120) };
        var page = new PageDocument(Guid.NewGuid(), "aside-flat.png", png.ToArray(), 360, 280, [])
        {
            Regions = [aside, freeText, sfx, balloon]
        };
        var area = UiPump.Wait(LocalClean.PrepareAsync(page, aside));
        var mask = new byte[area.Width * area.Height];
        for (var y = 100 - area.Y; y < 160 - area.Y; y++)
            Array.Fill(mask, (byte)255, y * area.Width + (130 - area.X), 90);

        // Outside-balloon regions must NEVER receive flat solid color rectangles.
        Check(FlatBalloonFill.TryCreate(area, aside, mask, default, includePreview: false) is null,
            "Outside-balloon Aside must not use FlatBalloonFill.");
        Check(FlatBalloonFill.TryCreate(area, freeText, mask, default, includePreview: false) is null,
            "Outside-balloon FreeText must not use FlatBalloonFill.");
        Check(FlatBalloonFill.TryCreate(area, sfx, mask, default, includePreview: false) is null,
            "Outside-balloon SoundEffect must not use FlatBalloonFill.");

        // Balloons with valid BalloonBounds keep the fast flat-fill path.
        Check(FlatBalloonFill.TryCreate(area, balloon, mask, default, includePreview: false) is not null,
            "White-background Balloon with BalloonBounds was not flat-filled.");

        // Unknown/Balloon without BalloonBounds must still be rejected.
        Check(FlatBalloonFill.TryCreate(area, aside with { Kind = TextRegionKind.Balloon }, mask, default, includePreview: false) is null,
            "Balloon without BalloonBounds should still be rejected by FlatBalloonFill.");

        // Screentone/halftone Balloon must be rejected.
        using var tone = new SKBitmap(360, 280);
        using (var canvas = new SKCanvas(tone))
        using (var dot = new SKPaint { Color = SKColors.Gray })
        using (var black = new SKPaint { Color = SKColors.Black })
        {
            canvas.Clear(SKColors.White);
            for (var y = 0; y < 280; y += 6)
            for (var x = 0; x < 360; x += 6)
                canvas.DrawRect(x, y, 2, 2, dot);
            canvas.DrawRect(130, 100, 90, 60, black);
        }
        using var tonePng = tone.Encode(SKEncodedImageFormat.Png, 100);
        Check(FlatBalloonFill.TryCreate(area with { Image = tonePng.ToArray() }, balloon, mask, default, includePreview: false) is null,
            "Screentone Balloon was incorrectly flat-filled.");

        Console.WriteLine("PASS: Outside-balloon FlatFill disabled; Balloon FlatFill fast path preserved.");
    }

    private static void VerifyWideRegionAutoTiling(string tempDir)
    {
        const int pageW = 1920, pageH = 480;
        using var bmp = new SKBitmap(pageW, pageH);
        using (var canvas = new SKCanvas(bmp))
        using (var black = new SKPaint { Color = SKColors.Black })
        {
            canvas.Clear(SKColors.White);
            // Draw two horizontal bars mimicking a wide >1024px caption.
            canvas.DrawRect(160, 180, 1440, 28, black);
            canvas.DrawRect(160, 224, 1440, 28, black);
        }
        using var png = bmp.Encode(SKEncodedImageFormat.Png, 100);
        var textId = Guid.NewGuid();
        var region = new SourceRegion(Guid.NewGuid(), 140, 165, 1480, 102, "wide caption", textId)
        {
            Kind = TextRegionKind.Balloon,
            Balloon = new BalloonBounds(120, 145, 1520, 142)
        };
        var text = new TextObject(textId, 140, 165, 1480, 102, "", "คำบรรยายยาว");
        var page = new PageDocument(Guid.NewGuid(), "wide-caption.png", png.ToArray(), pageW, pageH, [text])
        {
            Regions = [region]
        };

        var tiles = LocalClean.GetTileBounds(page, region);
        Check(tiles.Length >= 2, $"Expected >=2 tiles for wide region, got {tiles.Length}.");
        for (var i = 0; i < tiles.Length; i++)
        {
            var a = tiles[i];
            Check(a.Width is >= 1 and <= 1024 && a.Height is >= 1 and <= 1024, "Output tile exceeded 1024px.");
            Check(a.InferWidth is >= 1 and <= 1024 && a.InferHeight is >= 1 and <= 1024, "Inference tile exceeded 1024px.");
            for (var j = i + 1; j < tiles.Length; j++)
            {
                var b = tiles[j];
                var overlapX = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
                var overlapY = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
                Check(overlapX <= 0 || overlapY <= 0, $"Tiles {i} and {j} overlap!");
            }
        }

        // Build crop-sized mask matching CropBounds.
        var cx = Math.Max(0, (int)Math.Floor(region.X) - 96);
        var cy = Math.Max(0, (int)Math.Floor(region.Y) - 96);
        var cr = Math.Min(pageW, (int)Math.Ceiling(region.X + region.Width) + 96);
        var cb = Math.Min(pageH, (int)Math.Ceiling(region.Y + region.Height) + 96);
        var cw = cr - cx; var ch = cb - cy;
        var mask = new byte[cw * ch];
        for (var y = 178 - cy; y < 254 - cy; y++)
            Array.Fill(mask, (byte)255, y * cw + (158 - cx), 1444);

        Check(LocalClean.NeedsClean(page, region), "Wide region should initially need cleaning.");
        var results = UiPump.Wait(LocalClean.CleanRegionAutoAsync(page, region, mask, default, includePreview: true, predecodedSource: bmp));
        Check(results.Length == tiles.Length, $"Expected {tiles.Length} patches, got {results.Length}.");
        foreach (var r in results)
        {
            Check(r.Patch.Width <= 1024 && r.Patch.Height <= 1024, "Emitted patch exceeded 1024px.");
            Check(r.Backend == CleanBackend.FlatFill, $"Expected FlatFill for white wide Balloon tile, got {r.Backend}.");
        }

        var patchedPage = page with { Patches = [.. results.Select(r => r.Patch)] };
        Check(LocalClean.HasMatchingPatch(patchedPage, region) && !LocalClean.NeedsClean(patchedPage, region),
            "HasMatchingPatch/NeedsClean did not recognize the complete disjoint tile set.");
        var missingOne = page with { Patches = [results[0].Patch] };
        Check(!LocalClean.HasMatchingPatch(missingOne, region) && !LocalClean.NeedsClean(missingOne, region) && FrameWork.CleanState(missingOne, region) == WorkState.Review,
            "Partial tile set was falsely accepted as matching.");

        // Validate .moxzk save/reload against strict v9-v13 rules.
        var doc = new EditorDocument();
        doc.LoadProject([page]);
        var targets = results.Select(r => (new CleanTarget(doc.DocumentId, doc.Pages[0], region), r.Patch)).ToArray();
        Check(doc.TryApplyCleanBatch(targets), "EditorDocument rejected valid disjoint tile patches.");
        var moxzkPath = Path.Combine(tempDir, "wide-tiled.moxzk");
        UiPump.Wait(ProjectFile.SaveAsync(moxzkPath, doc.CaptureSnapshot()));
        var loaded = UiPump.Wait(ProjectFile.LoadAsync(moxzkPath));
        Check(loaded.Pages[0].Patches.Length == results.Length &&
              LocalClean.HasMatchingPatch(loaded.Pages[0], region),
            "Reloaded .moxzk did not retain valid disjoint tile set.");

        Console.WriteLine($"PASS: Wide >1024px Auto-Tiling ({cw}x{ch} -> {results.Length} disjoint <=1024 patches) + .moxzk save/reload.");
    }

    private static void VerifyCrossingInkAndPanelLineProtection()
    {
        using var before = new SKBitmap(320, 320);
        using var after = new SKBitmap(320, 320);
        using (var bc = new SKCanvas(before))
        using (var ac = new SKCanvas(after))
        using (var black = new SKPaint { Color = SKColors.Black })
        using (var grey = new SKPaint { Color = new SKColor(170, 170, 170) })
        {
            bc.Clear(SKColors.White);
            ac.Clear(SKColors.White);
            // Grey shading sheet crossing well outside the region bounds must NOT trigger mask hole-punching or false damage.
            bc.DrawRect(20, 110, 280, 80, grey);
            ac.DrawRect(20, 110, 280, 80, grey);
            bc.DrawRect(180, 150, 90, 3, black);
        }
        var caption = new SourceRegion(Guid.NewGuid(), 60, 60, 180, 200) { Kind = TextRegionKind.Aside };
        var page = new PageDocument(Guid.NewGuid(), "crossing.png", ReadOnlyMemory<byte>.Empty, 320, 320, []) { Regions = [caption] };
        var area = new CleanArea(0, 0, 320, 320, []);
        var mask = new byte[320 * 320];
        for (var y = 140; y < 165; y++)
            Array.Fill(mask, (byte)255, y * 320 + 175, 65);
        ResidualInk.Refine(before, area, caption, page, mask, default);
        // Text mask pixels sitting over grey shading or touching a crossing line must remain intact.
        Check(mask[151 * 320 + 200] == 255 && mask[148 * 320 + 200] == 255 && mask[154 * 320 + 200] == 255,
            "ResidualInk.Refine punched holes in the text mask on grey shading or a crossing line.");
        Check(!ResidualInk.Damaged(before, after, caption, 0, 0, default),
            "ResidualInk.Damaged falsely rejected cleaned grey shading or crossing line.");

        Console.WriteLine("PASS: Crossing-line hole-punching removed; text mask preserved over grey shading and lines.");
    }

    internal static string? ResolveChapterFixture()
    {
        var path = Environment.GetEnvironmentVariable("MOXZK_PHASE1_MZK");
        if (string.IsNullOrWhiteSpace(path)) return null;
        return File.Exists(path) ? Path.GetFullPath(path)
            : throw new FileNotFoundException("MOXZK_PHASE1_MZK points to a missing fixture.", path);
    }

    private static void VerifyChapterCoverageAudit(string tempDir, string artifactsDir)
    {
        var sourceFixture = ResolveChapterFixture();
        if (sourceFixture is null)
        {
            Console.WriteLine("SKIP: set MOXZK_PHASE1_MZK to include a local project in the offline coverage audit.");
            return;
        }
        var copyPath = Path.Combine(tempDir, "chapter-copy.mzk");
        File.Copy(sourceFixture, copyPath, overwrite: true);
        var loaded = UiPump.Wait(ProjectFile.LoadAsync(copyPath));
        var hasLama = File.Exists(LocalClean.ModelPath);
        var fullLama = Environment.GetEnvironmentVariable("MOXZK_PHASE1_FULL_LAMA") == "1";

        var sw = Stopwatch.StartNew();
        int totalTranslated = 0;
        int alreadyPatched = 0;
        int newlyCleaned = 0;
        int skippedNoMask = 0;
        int skippedDamaged = 0;
        int skippedError = 0;
        int flatCount = 0;
        int lamaCount = 0;
        int tiledCount = 0;
        var details = new List<object>();

        for (var pi = 0; pi < loaded.Pages.Length; pi++)
        {
            var page = loaded.Pages[pi];
            var basePage = page with { Patches = [] };
            var translated = page.Regions.Where(r => r.Kind != TextRegionKind.BackgroundText && LocalClean.HasReplacement(page, r)).ToArray();
            if (translated.Length == 0) continue;
            using var pageBitmap = SkiaBuffers.DecodeBitmap(page.Artwork) ?? throw new InvalidOperationException($"Failed to decode page {pi + 1}");

            foreach (var region in translated)
            {
                totalTranslated++;
                var hadPatch = LocalClean.HasMatchingPatch(page, region);
                var tiles = LocalClean.GetTileBounds(basePage, region);
                var isWide = tiles.Length > 1;
                if (hadPatch && !fullLama)
                {
                    alreadyPatched++;
                    // Re-check FlatFill eligibility on existing single-patch regions using the original patch alpha as mask
                    // so we measure true FlatFill share without burning minutes of CPU LaMa on unchanged patches.
                    var t = tiles[0];
                    var existing = page.Patches.FirstOrDefault(p => p.X == t.X && p.Y == t.Y && p.Width == t.Width && p.Height == t.Height);
                    if (existing is not null && (region.Balloon is not null || region.Kind is TextRegionKind.Aside or TextRegionKind.FreeText))
                    {
                        using var patchBmp = SkiaBuffers.DecodeBitmap(existing.Image);
                        if (patchBmp is not null)
                        {
                            var pBgra = SkiaBuffers.BgraSpan(patchBmp);
                            var pRow = patchBmp.RowBytes;
                            var mask = new byte[existing.Width * existing.Height];
                            var hasAny = false;
                            for (var y = 0; y < existing.Height; y++)
                            for (var x = 0; x < existing.Width; x++)
                                if (pBgra[y * pRow + (x << 2) + 3] > 0) { mask[y * existing.Width + x] = 255; hasAny = true; }
                            if (hasAny)
                            {
                                using var cropBmp = new SKBitmap(existing.Width, existing.Height);
                                using (var c = new SKCanvas(cropBmp))
                                {
                                    c.Clear(SKColors.White);
                                    c.DrawBitmap(pageBitmap, new SKRect(existing.X, existing.Y, existing.X + existing.Width, existing.Y + existing.Height),
                                        new SKRect(0, 0, existing.Width, existing.Height));
                                }
                                using var cropPng = cropBmp.Encode(SKEncodedImageFormat.Png, 100);
                                var area = new CleanArea(existing.X, existing.Y, existing.Width, existing.Height, cropPng.ToArray());
                                if (FlatBalloonFill.TryCreate(area, region, mask, default, includePreview: false, cropBmp) is not null)
                                    flatCount++;
                                else
                                    lamaCount++;
                                continue;
                            }
                        }
                    }
                    lamaCount++;
                    continue;
                }

                // Execute real CleanRegionAutoAsync on every previously-unpatched region (or all when fullLama).
                try
                {
                    if (isWide) tiledCount++;
                    if (!hasLama)
                    {
                        // Check FlatFill-only when LaMa model isn't provisioned.
                        var results = UiPump.Wait(LocalClean.CleanRegionAutoAsync(basePage, region, default, adaptContext: true, includePreview: false, refineMask: true, predecodedSource: pageBitmap));
                        if (results.Length == 0) { skippedNoMask++; continue; }
                        flatCount += results.All(r => r.Backend == CleanBackend.FlatFill) ? 1 : 0;
                        newlyCleaned++;
                        continue;
                    }
                    var cleaned = UiPump.Wait(LocalClean.CleanRegionAutoAsync(basePage, region, default, adaptContext: true, includePreview: false, refineMask: true, predecodedSource: pageBitmap));
                    if (cleaned.Length == 0)
                    {
                        skippedNoMask++;
                        details.Add(new { page = pi + 1, name = page.Name, region = region.Id, kind = region.Kind.ToString(), status = "noMask", width = region.Width, height = region.Height });
                        continue;
                    }
                    var anyDamaged = false;
                    foreach (var r in cleaned)
                    {
                        Check(r.Patch.Width <= 1024 && r.Patch.Height <= 1024, $"Patch exceeded 1024px on P{pi + 1}");
                        if (r.Backend == CleanBackend.FlatFill) continue;
                        using var srcSlice = new SKBitmap(r.Patch.Width, r.Patch.Height);
                        using (var c = new SKCanvas(srcSlice))
                        {
                            c.Clear(SKColors.White);
                            c.DrawBitmap(pageBitmap, new SKRect(r.Patch.X, r.Patch.Y, r.Patch.X + r.Patch.Width, r.Patch.Y + r.Patch.Height),
                                new SKRect(0, 0, r.Patch.Width, r.Patch.Height));
                        }
                        using var patchBmp = SkiaBuffers.DecodeBitmap(r.Patch.Image)!;
                        using var after = LocalClean.Composite(srcSlice, patchBmp);
                        if (ResidualInk.Damaged(srcSlice, after, region, r.Patch.X, r.Patch.Y, default))
                            anyDamaged = true;
                    }
                    if (anyDamaged)
                    {
                        skippedDamaged++;
                        details.Add(new { page = pi + 1, name = page.Name, region = region.Id, kind = region.Kind.ToString(), status = "damaged", width = region.Width, height = region.Height, tiles = cleaned.Length });
                        continue;
                    }
                    var patchedCheck = basePage with { Patches = [.. cleaned.Select(r => r.Patch)] };
                    Check(LocalClean.HasMatchingPatch(patchedCheck, region), $"HasMatchingPatch failed for cleaned P{pi + 1} ({cleaned.Length} tiles).");
                    if (cleaned.All(r => r.Backend == CleanBackend.FlatFill)) flatCount++;
                    else lamaCount++;
                    newlyCleaned++;
                    details.Add(new
                    {
                        page = pi + 1,
                        name = page.Name,
                        region = region.Id,
                        kind = region.Kind.ToString(),
                        status = "cleaned",
                        width = Math.Round(region.Width),
                        height = Math.Round(region.Height),
                        tiles = cleaned.Length,
                        backends = cleaned.Select(r => r.Backend.ToString()).ToArray()
                    });
                }
                catch (Exception ex)
                {
                    skippedError++;
                    details.Add(new { page = pi + 1, name = page.Name, region = region.Id, kind = region.Kind.ToString(), status = "error", error = ex.Message });
                }
            }
        }
        sw.Stop();
        var covered = alreadyPatched + newlyCleaned;
        var flatPct = covered > 0 ? flatCount * 100.0 / covered : 0;
        var report = new
        {
            totalTranslated,
            alreadyPatched,
            newlyCleaned,
            covered,
            skippedNoMask,
            skippedDamaged,
            skippedError,
            tiledCount,
            flatCount,
            lamaCount,
            flatPercent = Math.Round(flatPct, 2),
            elapsedMs = Math.Round(sw.Elapsed.TotalMilliseconds, 1),
            details
        };
        File.WriteAllText(Path.Combine(artifactsDir, "clean-phase1-audit.json"),
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"AUDIT: {covered}/{totalTranslated} covered (already={alreadyPatched}, new={newlyCleaned}, tiled={tiledCount}, noMask={skippedNoMask}, damaged={skippedDamaged}, errors={skippedError}), FlatFill={flatCount}/{covered} ({flatPct:F1}%), elapsed={sw.Elapsed.TotalMilliseconds:F0} ms");
        foreach (var d in details)
            Console.WriteLine("  " + JsonSerializer.Serialize(d));
        Check(skippedError == 0, $"Coverage audit hit {skippedError} errors.");
    }
}

using Moxzk.Desktop.Detection;
using System.Text.Json;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class CleanResidueChecks
{
    internal static void Japanese(string folder)
    {
        Controls();
        Directory.CreateDirectory(folder);
        var errors = new List<string>();
        foreach (var (n, index) in new[] { (49,1), (49,5), (32,10), (52,8), (53,6), (54,5), (2,1), (50,5) })
        {
            string id = $"{n}-{index}", name = $"{n:00}_{n}.webp";
            using var input = File.OpenRead(Path.Combine("tests/fixtures/Image Japan", name));
            using var imported = UiPump.Wait(ImageImport.ReadAsync(name, input));
            var detected = UiPump.Wait(LocalDetection.DetectAsync(imported.Document));
            var page = imported.Document with { Regions = [.. detected.Select(b => b.ToSourceRegion())] };
            var r = page.Regions[index - 1];
            var area = UiPump.Wait(LocalClean.PrepareAsync(page, r));
            var (mask, outline) = UiPump.Wait(CleanMaskSuggestion.ForPageAsync(page, area, r, default, false));
            var result = UiPump.Wait(LocalClean.CleanRegionAutoAsync(page, r)).Single();
            File.WriteAllBytes(Path.Combine(folder, id + "-before.png"), area.Image);
            File.WriteAllBytes(Path.Combine(folder, id + "-after.png"), result.Preview);
            File.WriteAllBytes(Path.Combine(folder, id + ".mask"), mask);
            Console.WriteLine($"{id} {r.X-area.X},{r.Y-area.Y} {r.Width}x{r.Height} outline={outline} residue={result.Residue}");
            if (result.Residue != (n is not (2 or 50))) errors.Add(id);
        }
        if (errors.Count > 0) throw new Exception("Unexpected residue classification: " + string.Join(", ", errors));
        Console.WriteLine("PASS Japanese residue, six positives and two clean controls.");
    }

    internal static void Run(string folder)
    {
        Controls();
        int empty = 0, crossing = 0, neighbor = 0, hits = 0, missed = 0, controls = 0;
        var rows = File.ReadLines(Path.Combine(folder, "final/counts.csv")).Skip(1).Select(s => s.Split(','));
        foreach (var row in rows.Where(a => a[6] == "0" && !a[0].Contains("tile") ||
                     a[0] is "49-1" or "32-10" or "52-8" or "54-5" or "50-5" or "2-1" or "53-6" or "49-5"))
        {
            string id = row[0], file = Path.Combine(folder, "ja", id);
            var parts = id.Split('-');
            var regions = JsonSerializer.Deserialize<SourceRegion[]>(File.ReadAllBytes(Path.Combine(folder, "ja", parts[0] + ".json")))!;
            var r = regions[int.Parse(parts[1]) - 1];
            var data = File.ReadAllBytes(file + ".png");
            using var image = SkiaBuffers.DecodeBitmap(data)!;
            var area = new CleanArea(Math.Max(0, (int)r.X - 96), Math.Max(0, (int)r.Y - 96), image.Width, image.Height, data);
            var page = new PageDocument(Guid.NewGuid(), id, default, 4096, 4096, []) { Regions = [.. regions] };
            var raw = File.ReadAllBytes(file + ".mask");
            FreeTextOutline.Extend(image, area, r, page, raw, default);
            var mask = raw.ToArray();
            ResidualInk.Refine(image, area, r, page, mask, default);
            if (mask.Count(b => b != 0) != int.Parse(row[6])) throw new Exception("Mask mismatch " + id);
            if (!mask.Any(b => b != 0))
            {
                var alone = raw.ToArray();
                ResidualInk.Refine(image, area, r, page with { Regions = [r] }, alone, default);
                if (!raw.Any(b => b != 0)) { empty++; Console.WriteLine($"{id} empty"); }
                else if (alone.Any(b => b != 0)) { neighbor++; Console.WriteLine($"{id} neighbor"); }
                else { crossing++; Console.WriteLine($"{id} crossing"); }
                continue;
            }
            using var output = SkiaBuffers.DecodeBitmap(File.ReadAllBytes(Path.Combine(folder, "final", id + "-adaptive.png")))!;
            var remains = CleanResidue.Remains(area, r, raw, image, output, default);
            var damaged = ResidualInk.Damaged(image, output, r, area.X, area.Y, default);
            Console.WriteLine($"{id} remains={remains} damaged={damaged}");
            if (damaged) throw new Exception("Review the Japanese reference image " + id);
            if (id is "2-1" or "50-5")
            {
                if (remains) throw new Exception("False positive " + id);
                controls++;
            }
            else if (remains) hits++;
            else
            {
                missed++;
                throw new Exception("Unexpected miss " + id);
            }
        }
        if ((empty, crossing, neighbor) != (2, 23, 4) || controls != 2 || hits + missed != 6)
            throw new Exception("Incomplete Japanese audit or changed masking behavior");
        Console.WriteLine($"PASS Japanese audit. Hits {hits}, misses {missed}, clean {controls}, empty {empty + crossing + neighbor}");
    }

    internal static void Controls()
    {
        var area = new CleanArea(0, 0, 160, 160, []);
        var r = new SourceRegion(Guid.NewGuid(), 20, 20, 120, 120);
        using var image = new SKBitmap(160, 160);
        using var canvas = new SKCanvas(image);
        using var white = new SKPaint { Color = SKColors.White };
        canvas.Clear(SKColors.Black);
        for (int i = 0; i < 160; i += 8)
        for (int j = 0; j < 160; j += 8)
            canvas.DrawRect(i, j, 3, 3, white);
        for (int i = 0; i < 160; i++) canvas.DrawRect(i, i, 4, 4, white);
        var mask = Enumerable.Repeat((byte)255, 160 * 160).ToArray();
        if (CleanResidue.Remains(area, r, mask, image, image, default)) throw new Exception("Panel or tone flagged");
        var free = r with { Kind = TextRegionKind.FreeText };
        var partial = new byte[mask.Length];
        for (var y = 55; y < 75; y++) Array.Fill(partial, (byte)255, y * 160 + 60, 10);
        canvas.Clear(SKColors.Gray);
        canvas.DrawRect(72, 42, 11, 50, white);
        using var black = new SKPaint { Color = SKColors.Black };
        canvas.DrawRect(75, 45, 5, 44, black);
        if (!CleanResidue.Remains(area, free, partial, image, image, default) ||
            CleanResidue.Remains(area, r, partial, image, image, default) ||
            CleanResidue.Remains(area, free, new byte[mask.Length], image, image, default))
            throw new Exception("Partial outline or empty mask scope");
        canvas.Clear(SKColors.Gray);
        canvas.DrawRect(75, 45, 5, 44, black);
        if (CleanResidue.Remains(area, free, partial, image, image, default))
            throw new Exception("Unoutlined artwork beside mask");
        canvas.Clear(SKColors.Black);
        canvas.DrawRect(45, 45, 5, 44, white);
        canvas.DrawRect(45, 84, 40, 5, white);
        using var clean = new SKBitmap(160, 160);
        clean.Erase(SKColors.Black);
        if (!CleanResidue.Remains(area, r, mask, image, image, default) ||
            CleanResidue.Remains(area, r, mask, image, clean, default) ||
            CleanResidue.Remains(area, r, new byte[mask.Length], image, image, default))
            throw new Exception("White stroke or mask ownership");
        var patch = new CleanPatch(Guid.NewGuid(), 0, 0, 160, 160, new byte[] { 1 });
        var page = new PageDocument(Guid.NewGuid(), "test", default, 160, 160, []) { Regions = [r], Patches = [patch] };
        var run = new WorkflowRun();
        run.UpdateResidue(page, r, true);
        run.Notes[0] = run.Notes[0] with { Reviewed = true };
        run.UpdateResidue(page, r, true);
        if (!run.Notes.Single().Reviewed) throw new Exception("Retry reopened accepted note");
        var restored = page with { Patches = [patch with { Image = new byte[] { 2 } }] };
        if (run.Notes.Single().CleanStamp == WorkflowRun.CleanRevision(restored, r)) throw new Exception("Stale revision");
        run.UpdateResidue(restored, r, true);
        if (run.Notes.Single().Reviewed) throw new Exception("Restore retained acceptance");
    }
}

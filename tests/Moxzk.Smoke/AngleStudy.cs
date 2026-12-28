using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class AngleStudy
{
    internal static void Run(string folder)
    {
        Directory.CreateDirectory(folder);
        using var log = new StreamWriter(Path.Combine(folder, "angles.csv")) { AutoFlush = true };
        log.WriteLine("id,kind,x,y,width,height,angle,automatic");
        var pages = Enumerable.Range(1, 78).Select(n => ($"ja{n}", $"tests/fixtures/Image Japan/{n:00}_{n}.webp"))
            .Concat(HardTestFixtures.Chapter().Select((file, i) => ($"en{i+1}", file)));
        foreach (var (name, file) in pages)
        {
            using var input = File.OpenRead(file);
            using var imported = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(file), input));
            var boxes = UiPump.Wait(LocalDetection.DetectAsync(imported.Document));
            var page = imported.Document with { Regions = [.. boxes.Select(b => b.ToSourceRegion())] };
            int index = 0;
            foreach (var region in page.Regions)
            {
                string id = $"{name}-{++index}";
                var angle = LineAngle.Suggest(region);
                var sample = new TextObject(Guid.Empty, region.X, region.Y, region.Width, region.Height, Text: "ทดสอบ", FontSize: 26);
                var placed = AutomaticLettering.InitialAngle(page, region, sample);
                if (placed.Angle.HasValue && (angle != placed.Angle || TextFitting.Overflows(page, placed)))
                    throw new Exception("Unsafe placement " + id);
                log.WriteLine(FormattableString.Invariant($"{id},{region.Kind},{region.X},{region.Y},{region.Width},{region.Height},{angle},{placed.Angle}"));
                if (angle == null) continue;
                if (region.Kind != TextRegionKind.FreeText || region.Height > region.Width)
                    throw new Exception("Unsafe angle " + id);
                using var crop = SkiaBuffers.CropPageWithPatches(page, (int)region.X, (int)region.Y,
                    (int)(region.X + region.Width), (int)(region.Y + region.Height), default);
                using var png = crop.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.Combine(folder, id + ".png"), png.ToArray());
            }
            Console.WriteLine($"{name} {index}");
        }
    }
}

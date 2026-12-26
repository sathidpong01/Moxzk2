using System.Diagnostics;
using System.IO.Compression;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;

namespace Moxzk.Smoke;

internal static class ChapterBenchmark
{
    public static void Run(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        var timer = Stopwatch.StartNew();
        void Mark(string stage)
        {
            Console.WriteLine($"{stage}: {timer.ElapsedMilliseconds} ms");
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
}

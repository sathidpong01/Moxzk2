using Avalonia;
using Avalonia.Media.Imaging;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static partial class PaintChecks
{
    internal static void RestoreChecks(string folder, bool manga)
    {
        Directory.CreateDirectory(folder);
        const uint ink = 0xff333344;
        var page = new PageDocument(Guid.NewGuid(), "restore.png", FlatPng(120, 80, ink), 120, 80, [])
        {
            Patches = [new(Guid.NewGuid(), 0, 0, 70, 60, FlatPng(70, 60, 0xffff0000)),
                new(Guid.NewGuid(), 40, 0, 80, 60, FlatPng(80, 60, 0xff00ff00))]
        };
        var doc = new EditorDocument();
        doc.LoadProject([page]);
        page = doc.SelectedPage!;
        PaintStroke Stroke(PageDocument p, bool all, double size = 12, double opacity = 1) =>
            new(doc.DocumentId, p, 0, size, 1, opacity, false, all ? PaintTool.RestoreAll : PaintTool.Restore);
        static byte Alpha(CleanPatch patch, int x, int y)
        {
            using var bitmap = SKBitmap.Decode(patch.Image.Span);
            return bitmap.GetPixel(x - patch.X, y - patch.Y).Alpha;
        }
        using (var stroke = Stroke(page, false))
        {
            stroke.Add(new(50, 30));
            stroke.Add(new(3, 30));
            var result = stroke.CompleteRestore();
            Check(result[0] == page.Patches[0] && Alpha(result[1], 50, 30) == 0, "Layer lock failed");
        }
        using (var stroke = Stroke(page, false))
        {
            stroke.Add(new(0, 79));
            stroke.Add(new(115, 10));
            var result = stroke.CompleteRestore();
            Check(result[1] == page.Patches[1] && result[0] != page.Patches[0], "First contact after blank failed");
        }
        using (var stroke = Stroke(page, true, opacity: .5))
        {
            stroke.Add(new(0, 30));
            stroke.Add(new(119, 30));
            stroke.Add(new(0, 30));
            var result = stroke.CompleteRestore();
            Check(result.All(p => Alpha(p, 52, 30) is 127 or 128 && Alpha(p, 52, 12) == 255) &&
                Alpha(result[0], 0, 30) < 255 && Alpha(result[1], 119, 30) < 255, "Coverage, edge or tile failure");
            Check(doc.TryRestoreClean(doc.DocumentId, doc.Revision, page, result), "Failed restore");
            doc.Undo();
            Check(doc.SelectedPage == page, "Undo failed");
            doc.Redo();
            Check(doc.SelectedPage!.Patches == result, "Redo failed");
            doc.Undo();
            Check(!doc.TryRestoreClean(doc.DocumentId, 0, page, result), "Stale restore applied");
        }
        using (var stroke = Stroke(page, true))
        {
            stroke.Add(new(15, 72));
            Check(stroke.CompleteRestore() == page.Patches, "Empty stroke edited page");
        }
        using (var soft = new PaintStroke(doc.DocumentId, page, 0, 16, .4, .8, false, PaintTool.RestoreAll))
        {
            soft.Add(new(52, 28));
            var patch = soft.CompleteRestore()[0];
            Check(Alpha(patch, 52, 28) < Alpha(patch, 60, 28) && Alpha(patch, 60, 28) < 255, "Lost soft edge");
        }
        var wideRegion = new SourceRegion(Guid.NewGuid(), 0, 0, 1800, 80) { Kind = TextRegionKind.Balloon };
        var wide = new PageDocument(Guid.NewGuid(), "wide.png", FlatPng(1800, 80, ink), 1800, 80, []) { Regions = [wideRegion] };
        var bounds = LocalClean.GetTileBounds(wide, wideRegion);
        wide = wide with
        {
            Patches = [.. bounds.Select(t => new CleanPatch(Guid.NewGuid(), t.X, t.Y, t.Width, t.Height,
                FlatPng(t.Width, t.Height, 0xffffffff)))]
        };
        using (var sweep = Stroke(wide, true, 200))
        {
            sweep.Add(new(0, 40));
            sweep.Add(new(1799, 40));
            var cleared = wide with { Patches = sweep.CompleteRestore() };
            Check(bounds.Length > 1 && LocalClean.HasMatchingPatch(cleared, wideRegion) &&
                cleared.Patches.All(p => Alpha(p, p.X, 40) == 0 && Alpha(p, p.X + p.Width - 1, 40) == 0),
                "Restoring tiled Clean left seams or removed evidence");
        }
        if (!manga) return;
        foreach (var (name, x, y, a, b) in new[] { ("en01", 990, 1490, 9, 10), ("en05", 615, 1023, 7, 9) })
        {
            var source = UiPump.Wait(ProjectFile.LoadAsync($"artifacts/comic-translate/0/{name}/copy.moxzk")).Pages.Single();
            doc.LoadProject([source]);
            var p = doc.SelectedPage!;
            void Save(PageDocument target, string suffix)
            {
                using var composite = ArtworkFit.Composite(target, default);
                using var data = composite.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.Combine(folder, name + suffix + ".png"), data.ToArray());
            }
            Save(p, "-before");
            Save(p with { Patches = [] }, "-original");
            foreach (var all in new[] { false, true })
            {
                using var stroke = Stroke(p, all, 60);
                stroke.Add(new Point(x, y));
                var patches = stroke.CompleteRestore();
                Check(p.Patches.Zip(patches).Count(pair => pair.First != pair.Second) == (all ? 2 : 1), name + " wrong patch count");
                Check(doc.TryRestoreClean(doc.DocumentId, doc.Revision, p, patches), "Real restore failed");
                var updated = doc.SelectedPage!;
                Check(updated.Texts == p.Texts && updated.Paint == p.Paint && updated.Regions == p.Regions, "Changed layers");
                Save(updated, all ? "-all" : "-top");
                doc.Undo();
                Check(doc.SelectedPage == p, "Real Undo failed");
            }
            using var full = Stroke(p, true, 512);
            full.Add(new(x, y));
            Check(doc.TryRestoreClean(doc.DocumentId, doc.Revision, p, full.CompleteRestore()), "Full restore failed");
            var file = Path.Combine(folder, name + ".moxzk");
            UiPump.Wait(ProjectFile.SaveAsync(file, doc.CaptureSnapshot()));
            var reopened = UiPump.Wait(ProjectFile.LoadAsync(file)).Pages.Single();
            foreach (int index in new[] { a, b })
                Check(LocalClean.HasMatchingPatch(reopened, reopened.Regions[index]) && !LocalClean.NeedsClean(reopened, reopened.Regions[index]), "Repeated Clean " + name);
            Check(reopened.Patches.Zip(doc.SelectedPage!.Patches).All(pair => pair.First.Image.Span.SequenceEqual(pair.Second.Image.Span)), "Changed PNG");
            var recovery = RecoverySession.Create(Path.Combine(folder, "recovery"), name + ".moxzk");
            try
            {
                UiPump.Wait(recovery.SaveAsync(doc.CaptureSnapshot()));
                var recovered = UiPump.Wait(ProjectFile.LoadAsync(recovery.CheckpointPath)).Pages.Single();
                using var first = ArtworkFit.Composite(recovered, default);
                using var second = ArtworkFit.Composite(reopened, default);
                Check(first.GetPixelSpan().SequenceEqual(second.GetPixelSpan()), "Recovery changed pixels");
                using var art = new Bitmap(new MemoryStream(p.Artwork.ToArray()));
                using var expected = PageExport.Render(doc.SelectedPage!, art);
                using var actual = PageExport.Render(recovered, art);
                using var expectedBytes = new MemoryStream();
                using var actualBytes = new MemoryStream();
                expected.Save(expectedBytes, PngBitmapEncoderOptions.Default);
                actual.Save(actualBytes, PngBitmapEncoderOptions.Default);
                Check(expectedBytes.ToArray().SequenceEqual(actualBytes.ToArray()), "Export changed after recovery");
                SKBitmap Crop(PageDocument target) => SkiaBuffers.CropPage(target, x-30, y-30, x+30, y+30,
                    "size", "decode", message => new InvalidDataException(message));
                using var raw = Crop(p);
                using var after = Crop(recovered);
                Check(raw.GetPixelSpan().SequenceEqual(after.GetPixelSpan()), "OCR source changed");
            }
            finally { UiPump.Wait(recovery.DiscardAsync()); }
            Console.WriteLine("PASS restore " + name);
        }
    }
}

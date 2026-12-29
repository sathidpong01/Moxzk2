using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Processing;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class FrameIntegrityChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    public static void Run(PageDocument page)
    {
        var doc = new EditorDocument();
        var region = new SourceRegion(Guid.NewGuid(), 20, 20, 100, 100) { Kind = TextRegionKind.FreeText };
        var path = Path.Combine(Path.GetTempPath(), $"moxzk-frame-{Guid.NewGuid():N}.mzk");
        void Read(double? angle = null)
        {
            doc.LoadProject([page with { Regions = [region with { LineAngle = angle }] }]);
            doc.SelectRegion(region.Id);
            Check(doc.TryApplyOcr(doc.CaptureOcrTarget()!, "TEST"), "OCR fixture failed.");
        }
        PageDocument Reopen()
        {
            UiPump.Wait(ProjectFile.SaveAsync(path, doc.CaptureSnapshot()));
            return UiPump.Wait(ProjectFile.LoadAsync(path)).Pages.Single();
        }
        PageTranslationTarget Capture() => PageTranslation.Capture(doc.DocumentId, doc.Pages, page.Id);
        bool Apply(PageTranslationTarget target, TextRegionKind kind) => doc.TryApplyPageTranslation(target,
            [new(target.Frames.Single().Target, "คำแปล", 16, Kind: kind, PreserveArtwork: kind == TextRegionKind.BackgroundText)],
            PageTranslation.Reference(doc.Pages, doc.Story, page.Id, "th"), "th", null, false);

        try
        {
            foreach (var kind in new[] { TextRegionKind.Aside, TextRegionKind.SoundEffect, TextRegionKind.BackgroundText })
            {
                Read(7);
                Check(Apply(Capture(), kind), "Classification failed.");
                var saved = Reopen();
                Check(saved.Regions.Single().Kind == kind && saved.Regions[0].LineAngle == null &&
                    saved.Texts.IsEmpty == (kind == TextRegionKind.BackgroundText), "Invalid classified region.");
                doc.Undo();
                Check(doc.SelectedRegion?.LineAngle == 7, "Undo lost original line angle.");
            }

            Read(7);
            var pending = Capture();
            Check(doc.TryRemoveSourceRegion(doc.DocumentId, page.Id, region.Id, "TEST", out _, true) &&
                !Apply(pending, TextRegionKind.Aside) && Reopen().Regions.Single() is
                    { Kind: TextRegionKind.BackgroundText, LineAngle: null, TextId: null }, "Late reply overwrote preserved artwork.");
            doc.Undo();
            using var pixels = new SKBitmap(8, 8);
            pixels.Erase(SKColors.White);
            using var png = pixels.Encode(SKEncodedImageFormat.Png, 100);
            Check(doc.TryApplyClean(doc.CaptureCleanTarget()!, new(Guid.NewGuid(), 20, 20, 8, 8, png.ToArray())), "Clean fixture failed.");
            Check(doc.TryRemoveSourceRegion(doc.DocumentId, page.Id, region.Id, "TEST", out _), "MCP removal failed.");
            var removed = Reopen();
            Check(removed.Regions.IsEmpty && removed.Evidence.Read.IsEmpty && removed.Evidence.Clean.IsEmpty &&
                removed.Patches.Length == 1, "MCP removal left orphan evidence or deleted accepted artwork.");
            doc.Undo();
            Check(doc.SelectedPage!.Evidence.Clean.ContainsKey(region.Id) && Reopen().Evidence.Read.ContainsKey(region.Id),
                "Undo lost OCR or Clean evidence.");

            foreach (var batch in new[] { false, true })
            {
                Read();
                var target = Capture();
                var dialogue = PageTranslation.DialogueStamp(doc.SelectedPage!);
                doc.UpdateRegion(doc.SelectedRegion! with { X = 180 });
                Check(!Apply(target, TextRegionKind.Aside) && !Capture().Frames.Single().Translate &&
                    PageTranslation.DialogueStamp(doc.SelectedPage!) == dialogue, "Moved crop reused old translation or lost memory.");
                var ocr = doc.CaptureOcrTarget()!;
                bool Accept() => batch ? doc.TryApplyOcrBatch([(ocr, "TEST")]) : doc.TryApplyOcr(ocr, "TEST");
                Check(Accept() && Capture().Frames.Single().Translate, "Identical OCR did not confirm the new bounds.");
                var revision = doc.Revision;
                Check(Accept() && doc.Revision == revision, "Repeated OCR added an empty Undo step.");
                doc.Undo();
                Check(!Capture().Frames.Single().Translate, "Undo did not restore pending crop review.");
                doc.Redo();
                Check(Apply(Capture(), TextRegionKind.Aside) && Reopen().Texts.Single().X == 180, "Fresh translation failed.");
            }

            Fit(page);
            Limits(doc, page, region);
            Check(Reopen().Regions.Length == EditorDocument.MaxRegions, "A full page could not be saved.");
            Console.WriteLine("PASS: classification, MCP deletion, identical OCR, stale translations, overflow, manual Fit and document limits.");
        }
        finally { File.Delete(path); }
    }

    private static void Fit(PageDocument page)
    {
        var tiny = new TextObject(Guid.NewGuid(), 10, 10, 12, 12, "source", "ยาวเกินกรอบ", FontSize: 30);
        var blocked = page with { Texts = [tiny] };
        var run = new WorkflowRun { SingleStep = true, CompletedPages = [page.Id] };
        Check(FrameWork.FitState(blocked, tiny) == WorkState.Review && run.ReadyPageIds([blocked]).Count == 0 &&
            TextFitting.FirstOverflow([blocked]) != null, "Overflow was marked ready.");
        var a = tiny with { Width = 300, Height = 120 };
        var b = a with { Id = Guid.NewGuid(), X = 350 };
        var doc = new EditorDocument();
        doc.LoadProject([page with { Texts = [a, b] }]);
        Check(run.ReadyPageIds(doc.Pages).Contains(page.Id), "Corrected page was still blocked.");
        doc.SelectText(a.Id);
        a = a with { X = 15 };
        doc.UpdateText(a);
        Check(doc.TryApplyWorkflowFit(page.Id, [a, b], new Dictionary<Guid, double> { [b.Id] = 18 }) &&
            doc.SelectedPage!.Evidence.Fit[a.Id].Manual && !doc.SelectedPage.Evidence.Fit[b.Id].Manual,
            "Fitting B removed A's manual placement.");
        doc.UpdateText(a with { Text = "คำแปลใหม่" });
        Check(!FrameWork.CanFit(doc.SelectedPage!, doc.SelectedText!), "Automatic Fit regained a manually placed frame.");
    }

    private static void Limits(EditorDocument doc, PageDocument page, SourceRegion region)
    {
        doc.LoadProject([]);
        doc.AddPages(Enumerable.Range(0, EditorDocument.MaxPages).Select(_ => page with { Id = Guid.NewGuid() }));
        var revision = doc.Revision;
        doc.AddPages([page]);
        Check(doc.Pages.Length == EditorDocument.MaxPages && doc.Revision == revision, "Page limit failed.");
        doc.LoadProject([page with
        {
            Regions = [.. Enumerable.Range(1, EditorDocument.MaxRegions - 1).Select(_ => region with { Id = Guid.NewGuid() })],
            Texts = [.. Enumerable.Range(1, EditorDocument.MaxTexts - 1).Select(_ => new TextObject(Guid.NewGuid(), 10, 10, 90, 90))]
        }]);
        Check(doc.AddText(5, 5) && doc.AddRegion(10, 10, 100, 100), "Last available slot rejected.");
        doc.UpdateSource("TEST");
        revision = doc.Revision;
        Check(!doc.AddText(5, 5) && !doc.AddRegion(10, 10, 100, 100) &&
            !doc.TryAddDetectedRegions(new(doc.DocumentId, doc.SelectedPage!), [region]) &&
            !doc.TryApplyTranslation(doc.CaptureTranslationTarget()!, "คำแปล") && doc.Revision == revision,
            "Over-limit edit mutated the document.");
    }
}

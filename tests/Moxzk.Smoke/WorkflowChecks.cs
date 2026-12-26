using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class WorkflowChecks
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private sealed class Handler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = await request.Content!.ReadAsStringAsync(token); Bodies.Add(body);
            return CloudFixture.Reply(body, _ => "คำแปลที่ตรวจแล้ว");
        }
    }
    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!; Check(button.IsEffectivelyEnabled, "Disabled workflow action: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
    }
    private static void Frame(MainWindow window, string? directory, string name)
    {
        if (directory is null) return;
        Directory.CreateDirectory(directory); Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
    }
    public static void Run(string? artifacts)
    {
        if (!File.Exists(LocalDetection.ModelPath) || (Environment.GetEnvironmentVariable("MOXZK_PROCESSING_TEST_IMAGE") ?? Environment.GetEnvironmentVariable("MOXZK_TRANSLATION_TEST_IMAGE")) is not { Length: > 0 } image)
        { Console.WriteLine("SKIP: guided workflow needs installed detector and MOXZK_TRANSLATION_TEST_IMAGE."); return; }
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-workflow-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var store = new TranslationSettingsStore(directory);
        UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th"), "isolated-workflow-secret"));
        UiPump.Wait(store.SaveApplicationAsync(store.LoadApplication() with { Workflow = new() { Reader = Moxzk.Desktop.Processing.ReadingEngine.Local } }, null));
        using var handler = new Handler(); using var http = new HttpClient(handler); var cloud = new GoogleApiClient(http);
        MainWindow? window = null;
        void Finish()
        {
            if (window is null) return;
            window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); Dispatcher.UIThread.RunJobs();
        }
        MainWindow Open(params PageDocument[] pages)
        {
            Finish(); handler.Bodies.Clear();
            window = new MainWindow(store, cloud) { Width = 1100, Height = 650 }; window.Show();
            window.AddImages(pages.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToArray());
            window.Document.MarkSaved(window.Document.CaptureSnapshot()); return window;
        }
        void Page(Guid id)
        {
            var picker = window!.FindControl<ComboBox>("DetectionBatchPages")!;
            picker.SelectedItem = picker.Items.OfType<BatchPageEntry>().Single(p => p.Id == id); Dispatcher.UIThread.RunJobs();
        }
        PageDocument Blank(int width, int height)
        {
            using var bitmap = new SKBitmap(width, height); bitmap.Erase(SKColors.White);
            using var bytes = bitmap.Encode(SKEncodedImageFormat.Png, 100); using var stream = bytes.AsStream();
            using var page = UiPump.Wait(ImageImport.ReadAsync("blank.png", stream)); return page.Document;
        }
        try
        {
            using var input = File.OpenRead(image); using var imported = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(image), input));
            var original = imported.Document;
            var box = UiPump.Wait(LocalDetection.DetectAsync(original)).First();
            var manual = new TextObject(Guid.NewGuid(), 20, 20, 500, 100, Text: "คำแปลที่แก้เอง", Bold: true);
            var a = original with { Name = "same.webp", Texts = [manual], Regions = [new(Guid.NewGuid(), box.X, box.Y, box.Width, box.Height, "KEEP MANUAL", manual.Id)] };
            var b = original with { Id = Guid.NewGuid(), Name = "same.webp" };
            window = Open(a, b); var doc = window.Document;
            window.OpenSingleOperationSetup(); window.FindControl<ComboBox>("BatchOperationInput")!.SelectedIndex = 5;
            Click(window, "BatchAllPagesButton"); Frame(window, artifacts, "workflow-setup");
            var start = window.FindControl<Button>("BatchStartButton")!; Check(start.Focus(), "Workflow start cannot receive keyboard focus.");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            var inserted = original with { Id = Guid.NewGuid(), Name = "inserted.webp" };
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(inserted))], b.Id);
            doc.MovePage(b.Id, 0);
            UiPump.Until(() => window.FindControl<Border>("DetectionPrompt")!.IsVisible);
            Check(!window.FindControl<Button>("DetectionContinueButton")!.IsEnabled && handler.Bodies.Count == 0, "Workflow bypassed unaccepted detection.");
            foreach (var id in new[] { a.Id, b.Id })
            {
                Page(id); Check(window.FindControl<ListBox>("DetectionResults")!.ItemCount > 0, "Workflow fixture has no new candidates.");
                Click(window, "DetectionAllButton"); Click(window, "DetectionApplyButton");
            }
            Check(window.FindControl<Button>("DetectionContinueButton")!.IsEnabled && doc.Pages.Single(p => p.Id == inserted.Id).Regions.IsEmpty,
                "Accepted pages did not enable OCR or insertion joined the workflow.");
            Frame(window, artifacts, "workflow-detection");
            Click(window, "DetectionCancelButton");
            Check(window.FindControl<StackPanel>("WorkflowTools")!.IsVisible, "Closing review discarded the workflow.");
            var end = window.FindControl<Button>("WorkflowEndButton")!;
            UiPump.Reveal(end);
            Check(end.TranslatePoint(new Point(end.Bounds.Width, 0), window) is { } edge && edge.X <= window.ClientSize.Width,
                "Workflow toolbar clips at minimum width.");
            Click(window, "ReportButton"); Click(window, "DetectionContinueButton");
            UiPump.Until(() => window.FindControl<Border>("OcrPrompt")!.IsVisible);
            Check(handler.Bodies.Count == 0 && !window.FindControl<Button>("OcrContinueButton")!.IsEnabled,
                "OCR proposals were sent to translation before acceptance.");
            Check(window.FindControl<Button>("ApplyAllOcrButton")!.IsEnabled, "No real OCR suggestions were available on the owner page.");
            Frame(window, artifacts, "workflow-ocr"); Click(window, "ApplyAllOcrButton");
            var beforeTranslation = doc.CaptureSnapshot();
            Check(window.FindControl<Button>("OcrContinueButton")!.IsEnabled, "Accepted OCR did not enable translation.");
            Click(window, "OcrContinueButton");
            UiPump.Until(() => !window.FindControl<StackPanel>("WorkflowTools")!.IsVisible && !window.FindControl<Button>("CancelProcessingButton")!.IsEnabled);
            Check(handler.Bodies.Count == 2 && doc.Pages.Single(p => p.Id == a.Id).Texts.Single(t => t.Id == manual.Id) == manual &&
                doc.Pages.Single(p => p.Id == inserted.Id) == inserted && doc.Pages.Where(p => p.Id != inserted.Id).All(p => p.Texts.Any(t => t.Text == "คำแปลที่ตรวจแล้ว")),
                "Workflow changed scope, manual lettering or failed to translate accepted source.");
            Check(handler.Bodies.SelectMany(CloudFixture.Frames).Any(f => f.GetProperty("source").GetString() == "KEEP MANUAL" && !f.GetProperty("translate").GetBoolean()),
                "Workflow requested replacement of pre-existing manual output.");
            var afterTranslation = doc.CaptureSnapshot(); var calls = handler.Bodies.Count;
            doc.Undo(); doc.Undo(); Check(doc.Pages == beforeTranslation.Pages && doc.Story == beforeTranslation.Story, "Page translation Undo removed accepted OCR/detection or lost atomic context.");
            doc.Redo(); doc.Redo(); Check(doc.Pages == afterTranslation.Pages && handler.Bodies.Count == calls, "Workflow redo requested AI again.");
            var path = Path.Combine(directory, "workflow.moxzk"); UiPump.Wait(window.SaveProjectToAsync(path));
            var loaded = UiPump.Wait(ProjectFile.LoadAsync(path));
            Check(loaded.Pages.SelectMany(p => p.Regions).SequenceEqual(doc.Pages.SelectMany(p => p.Regions)) &&
                loaded.Pages.SelectMany(p => p.Texts).SequenceEqual(doc.Pages.SelectMany(p => p.Texts)), "Workflow source/links/lettering did not survive reopening.");
            Frame(window, artifacts, "workflow-complete");

            var crowded = original with { Regions = [.. Enumerable.Range(0, 257).Select(_ => new SourceRegion(Guid.NewGuid(), 0, 0, original.PixelWidth, original.PixelHeight))] };
            window = Open(crowded); doc = window.Document;
            UiPump.Wait(window.StartPageWorkflowAsync(new HashSet<Guid> { crowded.Id }));
            if (window.FindControl<Button>("DetectionNoneButton")!.IsEnabled) Click(window, "DetectionNoneButton");
            var reading = window.ContinuePageWorkflowAsync(); Click(window, "CancelProcessingButton"); UiPump.Wait(reading);
            Check(window.FindControl<ListBox>("OcrBatchResults")!.ItemCount == 256 && !window.FindControl<Button>("OcrContinueButton")!.IsEnabled,
                "Stopped OCR bypassed the first bounded batch.");
            Click(window, "CancelOcrReviewButton");
            foreach (var target in doc.CaptureUnreadTargets(new HashSet<Guid> { crowded.Id }).Take(256))
                Check(doc.TryApplyOcr(target, "Confirmed manually"), "Manual source could not replace a stopped OCR target.");
            Check(window.FindControl<Button>("WorkflowNextButton")!.IsEnabled, "Manual acceptance did not release stale OCR targets.");
            UiPump.Wait(window.ContinuePageWorkflowAsync());
            Check(window.FindControl<ListBox>("OcrBatchResults")!.ItemCount == 1 && doc.Pages[0].Regions.Count(r => r.Source.Length > 0) == 256 && handler.Bodies.Count == 0,
                "OCR continuation repeated the first batch, silently accepted a draft or skipped the remaining region.");
            Frame(window, artifacts, "workflow-ocr-continuation");
            Click(window, "CancelOcrReviewButton"); Click(window, "WorkflowEndButton");
            Check(doc.Pages[0].Regions.Count(r => r.Source.Length > 0) == 256, "Ending bounded OCR discarded manual acceptance.");

            var ready = original with { Regions = [new(Guid.NewGuid(), box.X, box.Y, box.Width, box.Height, "READY TO TRANSLATE")] };
            store.DeleteKey(); window = Open(ready); doc = window.Document;
            UiPump.Wait(window.StartPageWorkflowAsync(new HashSet<Guid> { ready.Id }));
            Click(window, "DetectionNoneButton"); UiPump.Wait(window.ContinuePageWorkflowAsync());
            Check(window.FindControl<Border>("TranslationPrompt")!.IsVisible && window.FindControl<StackPanel>("WorkflowTools")!.IsVisible && handler.Bodies.Count == 0,
                "Missing credentials discarded continuation or sent a request.");
            Click(window, "CancelCloudSettingsButton");
            UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th"), "isolated-workflow-secret"));
            UiPump.Wait(window.ContinuePageWorkflowAsync());
            Check(handler.Bodies.Count == 1 && doc.Pages[0].Texts.Length == 1 && !window.FindControl<StackPanel>("WorkflowTools")!.IsVisible,
                "Configuring a key could not resume directly at translation.");

            var unsupported = Blank(100, 600) with { Regions = [new(Guid.NewGuid(), 0, 0, 50, 50, "EXCLUDED PAGE")] };
            window = Open(ready, unsupported); doc = window.Document;
            UiPump.Wait(window.StartPageWorkflowAsync(new HashSet<Guid> { ready.Id, unsupported.Id }));
            Page(ready.Id); Click(window, "DetectionNoneButton"); UiPump.Wait(window.ContinuePageWorkflowAsync());
            Check(handler.Bodies.Count == 1 && !CloudFixture.Frames(handler.Bodies[0]).Any(f => f.GetProperty("source").GetString() == "EXCLUDED PAGE") &&
                doc.Pages[1] == unsupported, "Failed detection leaked its page into later stages or blocked a reviewed valid page.");
            var empty = Blank(600, 800); window = Open(empty); doc = window.Document;
            UiPump.Wait(window.StartPageWorkflowAsync(new HashSet<Guid> { empty.Id })); UiPump.Wait(window.ContinuePageWorkflowAsync());
            Check(!window.FindControl<StackPanel>("WorkflowTools")!.IsVisible && doc.Pages[0] == empty && handler.Bodies.Count == 0,
                "An empty reviewed page sent a cloud request or could not finish the workflow.");

            window = Open(a); doc = window.Document;
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            UiPump.Wait(window.StartPageWorkflowAsync(new HashSet<Guid> { a.Id }, cancelled.Token));
            Check(!window.FindControl<Button>("DetectionContinueButton")!.IsEnabled && doc.Pages[0] == a, "Stopped detection advanced the workflow or changed artwork.");
            Click(window, "DetectionCancelButton"); Click(window, "RetryButton");
            UiPump.Until(() => window.FindControl<Border>("DetectionPrompt")!.IsVisible);
            Click(window, "DetectionNoneButton");
            Check(window.FindControl<Button>("DetectionContinueButton")!.IsEnabled, "Explicitly declining candidates did not allow existing accepted source.");
            Click(window, "DetectionCancelButton"); Click(window, "WorkflowEndButton");
            Check(!window.FindControl<StackPanel>("WorkflowTools")!.IsVisible && doc.Pages[0] == a, "Ending a workflow erased accepted work.");
            UiPump.Wait(window.StartPageWorkflowAsync(new HashSet<Guid> { a.Id })); Click(window, "DetectionCancelButton");
            doc.RemovePage(a.Id); doc.Undo();
            Check(!window.FindControl<StackPanel>("WorkflowTools")!.IsVisible, "Removing/undoing a page revived a prior continuation.");
            UiPump.Wait(window.StartPageWorkflowAsync(new HashSet<Guid> { a.Id })); Click(window, "DetectionCancelButton");
            doc.MarkSaved(doc.CaptureSnapshot()); Click(window, "NewProjectButton");
            UiPump.Until(() => doc.Pages.IsEmpty);
            Check(!window.FindControl<StackPanel>("WorkflowTools")!.IsVisible && handler.Bodies.Count == 0, "A new document retained workflow targets.");
            Console.WriteLine("PASS: guided Detect/review/OCR/accept/Translate, real local stages with controlled cloud, native continuation gates, fixed page IDs, manual preservation, pause/Stop/retry/end, removal/Undo/lifetime, history, save/reopen and compact UI.");
        }
        finally
        {
            Finish(); store.DeleteKey();
            var parent = Path.GetDirectoryName(Path.GetFullPath(directory));
            if (parent != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) || !Path.GetFileName(directory).StartsWith("moxzk-workflow-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe workflow fixture cleanup.");
            Directory.Delete(directory, true);
        }
    }

    public static void Phase1ImpactMatrix()
    {
        static PageDocument BlankPage(string name, int w = 400, int h = 400)
        {
            using var bmp = new SKBitmap(w, h); bmp.Erase(SKColors.White);
            using var png = bmp.Encode(SKEncodedImageFormat.Png, 100);
            using var stream = png.AsStream();
            using var imported = UiPump.Wait(ImageImport.ReadAsync(name, stream));
            return imported.Document;
        }
        // Single-step recipe consolidation parity.
        var full = WorkflowRecipe.FullAutomatic with { Reader = ReadingEngine.Google };
        foreach (var step in Enum.GetValues<WorkflowStep>())
        {
            var ui = full.ForSingleStep(step);
            var mcp = full.ForSingleStep(step, forceLocalReader: true) with { Translate = StepPolicy.Skip };
            Check(ui.Policy(step) == StepPolicy.Automatic && Enum.GetValues<WorkflowStep>().Where(s => s != step).All(s => ui.Policy(s) == StepPolicy.Skip),
                $"ForSingleStep failed for {step}");
            Check(mcp.Reader == ReadingEngine.Local && mcp.Translate == StepPolicy.Skip,
                $"MCP ForSingleStep did not keep local reader/no-translate for {step}");
        }

        // 1. Font/size edit preserves OCR, translation, artwork.
        var p1 = BlankPage("p1.png");
        var p2 = BlankPage("p2.png");
        var text1 = new TextObject(Guid.NewGuid(), 20, 20, 180, 100, Text: "บรรทัดแรก\nบรรทัดสอง", FontSize: 24);
        var r1 = new SourceRegion(Guid.NewGuid(), 20, 20, 180, 100, "Hello", text1.Id) { Kind = TextRegionKind.Balloon };
        var r2 = new SourceRegion(Guid.NewGuid(), 220, 20, 120, 100, "World", null) { Kind = TextRegionKind.Balloon };
        p1 = p1 with { Regions = [r1, r2], Texts = [text1] };
        var doc = new EditorDocument();
        doc.LoadProject([p1, p2], initialPage: p1.Id);
        doc.SelectText(text1.Id);
        var stampBefore = PageTranslation.SourceStamp(doc.Pages[0]);
        doc.UpdateText(doc.SelectedText! with { FontSize = 20 });
        var afterFont = doc.Pages[0];
        Check(afterFont.Regions == p1.Regions && afterFont.Artwork.Span.SequenceEqual(p1.Artwork.Span) &&
            afterFont.Texts[0].Text == text1.Text && afterFont.Texts[0].FontSize == 20,
            "Font edit did not preserve OCR, translation, and artwork.");
        Check(PageTranslation.SourceStamp(afterFont) == stampBefore, "Font edit unexpectedly invalidated translation source stamp.");

        // 2. Manual reposition preserves coordinates and is not marked generated-movable.
        doc.UpdateText(doc.SelectedText! with { X = 60, Y = 80 });
        var moved = doc.Pages[0].Texts[0];
        Check(moved.X == 60 && moved.Y == 80 && !ArtworkFit.CanMove(moved), "Manual move lost coordinates or allowed auto-reposition.");

        // 3. Translation edit preserves manual line breaks and updates source stamp.
        doc.UpdateText(doc.SelectedText! with { Text = "ใหม่หนึ่ง\nใหม่สอง" });
        Check(doc.Pages[0].Texts[0].Text == "ใหม่หนึ่ง\nใหม่สอง" && PageTranslation.SourceStamp(doc.Pages[0]) != stampBefore,
            "Translation edit lost manual break or failed to update stamp.");

        // 4. Glossary edit invalidates owner stamp without overwriting accepted translation.
        var refBefore = PageTranslation.Reference(doc.Pages, doc.Story, p2.Id, "th");
        doc.UpdateStory(doc.Story with { Glossary = "Hero → ผู้กล้า" });
        var refAfter = PageTranslation.Reference(doc.Pages, doc.Story, p2.Id, "th");
        Check(refAfter.OwnerStamp != refBefore.OwnerStamp && doc.Pages[0].Texts[0].Text == "ใหม่หนึ่ง\nใหม่สอง",
            "Glossary edit failed to invalidate stamp or altered accepted translation.");

        // 5. Clean patch on region 1 preserves region 2 and original artwork.
        var artBefore = doc.Pages[0].Artwork.ToArray();
        using var patchBmp = new SKBitmap(40, 40); patchBmp.Erase(SKColors.White);
        using var patchPng = patchBmp.Encode(SKEncodedImageFormat.Png, 100);
        var cleanTarget = new CleanTarget(doc.DocumentId, doc.Pages[0], doc.Pages[0].Regions[0]);
        Check(doc.TryApplyClean(cleanTarget, new CleanPatch(Guid.NewGuid(), 20, 20, 40, 40, patchPng.ToArray())),
            "Clean patch failed to apply.");
        Check(doc.Pages[0].Regions[1] == r2 && doc.Pages[0].Artwork.Span.SequenceEqual(artBefore),
            "Clean patch altered another region or original artwork.");

        // 6. Page reorder preserves PageId-bound work and invalidates predecessor-dependent target.
        var targetP2 = PageTranslation.Capture(doc.DocumentId, doc.Pages, p2.Id);
        doc.MovePage(p2.Id, 0);
        Check(doc.Pages[0].Id == p2.Id && doc.Pages[1].Id == p1.Id && doc.Pages[1].Texts[0].Text == "ใหม่หนึ่ง\nใหม่สอง",
            "Reorder lost PageId-bound work.");
        Check(!doc.IsCurrentPageTranslation(targetP2, accumulate: true),
            "Reorder did not invalidate predecessor-dependent translation target.");

        // 7 & 8. Stale result rejected after page removal or new document lifetime; reopen restores locally.
        var dir = Path.Combine(Path.GetTempPath(), "moxzk-p1-matrix-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "matrix.mzk");
            UiPump.Wait(ProjectFile.SaveAsync(path, doc.CaptureSnapshot()));
            var loaded = UiPump.Wait(ProjectFile.LoadAsync(path));
            Check(loaded.Pages.Length == 2 && loaded.Pages.SelectMany(p => p.Texts).Any(t => t.Text == "ใหม่หนึ่ง\nใหม่สอง"),
                "Reopening saved project did not restore locally.");
        }
        finally { Directory.Delete(dir, true); }
        var staleOcr = new OcrTarget(doc.DocumentId, p1.Id, r2.Id, r2.X, r2.Y, r2.Width, r2.Height, r2.Source);
        doc.RemovePage(p1.Id);
        Check(!doc.IsCurrentOcrTarget(staleOcr), "Removed page still accepted a stale OCR target.");
        doc.Undo();
        var reimported = BlankPage("p1-new.png") with { Regions = [r2] };
        doc.LoadProject([p2, reimported], doc.Story, initialPage: p2.Id);
        Check(!doc.IsCurrentOcrTarget(staleOcr), "New document lifetime accepted a stale OCR target from prior document.");
        Console.WriteLine("PASS: Phase 1 impact matrix (recipe consolidation, font/move/text/glossary/clean/reorder/save-reopen/stale target).");
    }
}

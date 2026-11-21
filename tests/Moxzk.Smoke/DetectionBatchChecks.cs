using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class DetectionBatchChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
    private sealed class NoCloud : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => throw new InvalidOperationException("Detection contacted cloud translation.");
    }
    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!;
        Check(button.IsEffectivelyEnabled, "Disabled detection batch action: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
    }
    public static void Run(string? artifacts)
    {
        if (!File.Exists(LocalDetection.ModelPath) || (Environment.GetEnvironmentVariable("MOXZK_PROCESSING_TEST_IMAGE") ?? Environment.GetEnvironmentVariable("MOXZK_TRANSLATION_TEST_IMAGE")) is not { Length: > 0 } image)
        { Console.WriteLine("SKIP: detection queue needs installed pinned detector and MOXZK_TRANSLATION_TEST_IMAGE."); return; }
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-detection-batch-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            using var input = File.OpenRead(image);
            using var imported = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(image), input));
            var original = imported.Document;
            var boxes = UiPump.Wait(LocalDetection.DetectAsync(original));
            Check(boxes.Length > 2, "Queue fixture must contain several real detected crops.");
            var box = boxes[0];
            var existing = new SourceRegion(Guid.NewGuid(), box.X, box.Y, box.Width, box.Height, "keep accepted source");
            var lettering = new TextObject(Guid.NewGuid(), 20, 20, 500, 100, Text: "keep lettering");
            var a = original with { Name = "same.webp", Regions = [existing], Texts = [lettering] };
            var b = original with { Id = Guid.NewGuid(), Name = "same.webp" };
            var unselected = b with { Id = Guid.NewGuid() };
            using var http = new HttpClient(new NoCloud()); var store = new TranslationSettingsStore(directory);
            MainWindow Open(params PageDocument[] pages)
            {
                var w = new MainWindow(store, new GoogleApiClient(http)); w.Show();
                w.AddImages(pages.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToArray());
                w.Document.MarkSaved(w.Document.CaptureSnapshot()); return w;
            }
            void Finish(MainWindow w)
            { if (w.FindControl<Border>("DetectionPrompt")!.IsVisible) Click(w, "DetectionCancelButton"); w.Document.MarkSaved(w.Document.CaptureSnapshot()); w.Close(); }
            void Page(MainWindow w, Guid id)
            {
                var picker = w.FindControl<ComboBox>("DetectionBatchPages")!;
                picker.SelectedItem = picker.Items.OfType<BatchPageEntry>().Single(i => i.Id == id);
            }
            var window = Open(a, b, unselected); var doc = window.Document;
            doc.SelectPage(a.Id); window.OpenSingleOperationSetup();
            window.FindControl<ComboBox>("BatchOperationInput")!.SelectedIndex = 3;
            var selected = window.FindControl<ListBox>("BatchPageList")!;
            selected.SelectedItems!.Add(selected.Items.OfType<BatchPageEntry>().Single(p => p.Id == b.Id));
            Check(window.FindControl<Button>("BatchStartButton")!.Content!.ToString()!.Contains("ตรวจจับ", StringComparison.Ordinal), "Detection operation unavailable in page setup.");
            Click(window, "BatchStartButton");
            var inserted = b with { Id = Guid.NewGuid() };
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(inserted))], a.Id); doc.MovePage(b.Id, 0); doc.SelectPage(unselected.Id);
            UiPump.Until(() => window.FindControl<Border>("DetectionPrompt")!.IsVisible);
            Check(window.FindControl<ComboBox>("DetectionBatchPages")!.Items.Count == 2 && doc.Pages.All(p => p.Regions.Length <= 1) && doc.SelectedPageId == unselected.Id, "Queue auto-applied, included inserted pages or stole selection.");
            Page(window, a.Id);
            var list = window.FindControl<ListBox>("DetectionResults")!;
            var choices = list.Items.OfType<DetectionChoice>().ToArray();
            Check(choices.Length == boxes.Length - 1, "Existing regions duplicated in multi-page detection.");
            Click(window, "DetectionNoneButton"); Check(!window.FindControl<Button>("DetectionApplyButton")!.IsEnabled, "Empty inclusion can be accepted.");
            Click(window, "DetectionAllButton"); list.SelectedIndex = 0; var moved = list.SelectedItem; Click(window, "DetectionDownButton");
            choices = list.Items.OfType<DetectionChoice>().ToArray(); Check(ReferenceEquals(choices[1], moved), "Queue reading-order edit failed.");
            Page(window, b.Id); Page(window, a.Id); Click(window, "DetectionCancelButton");
            UiPump.Wait(window.DetectPagesAsync(new HashSet<Guid>())); Click(window, "ReportButton"); Page(window, a.Id);
            Check(list.Items.OfType<DetectionChoice>().SequenceEqual(choices), "Closing or switching pages lost reviewed order.");
            window.Width = 1100; window.Height = 650; Dispatcher.UIThread.RunJobs();
            if (artifacts is not null)
            { Directory.CreateDirectory(artifacts); using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(artifacts, "detection-batch-compact.png"), PngBitmapEncoderOptions.Default); }
            foreach (var name in new[] { "DetectionBatchPages", "DetectionResults", "DetectionApplyButton", "DetectionBatchRetryButton" })
            {
                var control = window.FindControl<Control>(name)!; var end = control.TranslatePoint(new Point(control.Bounds.Width, control.Bounds.Height), window)!.Value;
                Check(control.Bounds.Width > 0 && end.X <= window.ClientSize.Width && end.Y <= window.ClientSize.Height, "Compact queue control clipped: " + name);
            }
            Click(window, "DetectionApplyButton");
            var acceptedA = doc.Pages.Single(p => p.Id == a.Id);
            Check(acceptedA.Regions.Length == boxes.Length && acceptedA.Regions[0] == existing && acceptedA.Texts.Single() == lettering && !window.FindControl<Button>("DetectionApplyButton")!.IsEnabled, "Accept page lost old work or allowed duplicate acceptance.");
            Page(window, b.Id); Click(window, "DetectionApplyButton"); var acceptedB = doc.Pages.Single(p => p.Id == b.Id);
            Check(acceptedB.Regions.Length == boxes.Length && doc.Pages.Single(p => p.Id == unselected.Id).Regions.IsEmpty && doc.Pages.Single(p => p.Id == inserted.Id).Regions.IsEmpty, "Results followed page positions or selection instead of captured IDs.");
            Click(window, "DetectionCancelButton"); doc.Undo(); Check(doc.Pages.Single(p => p.Id == b.Id).Regions.IsEmpty && doc.Pages.Single(p => p.Id == a.Id) == acceptedA, "Accepting two pages did not leave independent Undo steps."); doc.Redo();
            var project = Path.Combine(directory, "detected.moxzk"); UiPump.Wait(window.SaveProjectToAsync(project));
            Check(UiPump.Wait(ProjectFile.LoadAsync(project)).Pages.Single(p => p.Id == b.Id).Regions.SequenceEqual(acceptedB.Regions), "Queued detection did not persist.");
            Finish(window);

            window = Open(a, b); doc = window.Document;
            var task = window.DetectPagesAsync(new HashSet<Guid> { a.Id, b.Id }); Click(window, "CancelProcessingButton"); UiPump.Wait(task);
            Check(doc.Pages[0].Regions.Length == 1 && doc.Pages[1].Regions.IsEmpty, "Stop accepted partial detections.");
            Click(window, "DetectionBatchRetryButton"); UiPump.Until(() => window.FindControl<Border>("DetectionPrompt")!.IsVisible);
            Check(window.FindControl<ComboBox>("DetectionBatchPages")!.Items.OfType<BatchPageEntry>().All(i => i.Label.Contains("รอตรวจ", StringComparison.Ordinal)), "Stopped queue did not resume.");
            Click(window, "DetectionCancelButton"); doc.RemovePage(a.Id); doc.Undo(); Click(window, "ReportButton"); Page(window, a.Id);
            Check(!window.FindControl<Button>("DetectionApplyButton")!.IsEnabled, "Undo removal revived stale detection.");
            Page(window, b.Id); Click(window, "DetectionApplyButton"); Finish(window);

            window = Open(a, b); doc = window.Document;
            task = window.DetectPagesAsync(new HashSet<Guid> { a.Id, b.Id }); doc.RemovePage(a.Id); doc.Undo(); UiPump.Wait(task);
            Page(window, a.Id); Check(!window.FindControl<Button>("DetectionApplyButton")!.IsEnabled, "Removed in-flight page revived through Undo.");
            Page(window, b.Id); Check(window.FindControl<Button>("DetectionApplyButton")!.IsEnabled, "One invalid target stopped detection on an unchanged page."); Finish(window);

            window = Open(a, b); doc = window.Document;
            task = window.DetectPagesAsync(new HashSet<Guid> { a.Id, b.Id });
            window.FindControl<CheckBox>("AccumulateContext")!.IsChecked = !doc.Story.Accumulate;
            doc.SelectPage(a.Id); doc.SelectRegion(existing.Id); doc.UpdateSource("manual source during detection"); UiPump.Wait(task);
            Page(window, a.Id); Click(window, "DetectionApplyButton");
            Check(doc.Pages[0].Regions[0].Source == "manual source during detection", "Harmless source editing was overwritten or invalidated detection.");
            Click(window, "DetectionCancelButton"); doc.SelectPage(b.Id); doc.AddRegion(5, 5, 20, 20); doc.Undo(); Click(window, "ReportButton"); Page(window, b.Id);
            Check(!window.FindControl<Button>("DetectionApplyButton")!.IsEnabled, "Geometry changes revived reviewed detection through Undo."); Finish(window);

            window = Open(a, b); doc = window.Document;
            task = window.DetectPagesAsync(new HashSet<Guid> { a.Id, b.Id }); doc.LoadProject([b]); UiPump.Wait(task);
            Check(!window.FindControl<Border>("DetectionPrompt")!.IsVisible && !window.FindControl<Button>("ReportButton")!.IsEnabled && doc.Pages.Single().Regions.IsEmpty, "Old detection escaped into a replacement document."); Finish(window);

            using var empty = new SKBitmap(600, 400); empty.Erase(SKColors.White); using var emptyEncoded = empty.Encode(SKEncodedImageFormat.Png, 100);
            var emptyPage = new PageDocument(Guid.NewGuid(), "empty.png", emptyEncoded.ToArray(), 600, 400, []);
            window = Open(emptyPage); doc = window.Document; UiPump.Wait(window.DetectPagesAsync(new HashSet<Guid> { emptyPage.Id }));
            Check(window.FindControl<ListBox>("DetectionResults")!.ItemCount == 0 && !window.FindControl<Button>("DetectionApplyButton")!.IsEnabled && !doc.IsDirty, "Zero-result page changed content or allowed acceptance."); Finish(window);

            using var blank = new SKBitmap(120, 1200); blank.Erase(SKColors.White); using var encoded = blank.Encode(SKEncodedImageFormat.Png, 100);
            var longPage = new PageDocument(Guid.NewGuid(), "long.png", encoded.ToArray(), 120, 1200, []);
            window = Open(longPage, b); doc = window.Document; UiPump.Wait(window.DetectPagesAsync(new HashSet<Guid> { longPage.Id, b.Id }));
            Page(window, longPage.Id); Check(window.FindControl<TextBlock>("DetectionStatus")!.Text!.Contains("ภาพยาว", StringComparison.Ordinal), "Failed page has no meaningful error.");
            Page(window, b.Id); Check(window.FindControl<Button>("DetectionApplyButton")!.IsEnabled, "Failed page stopped unrelated detection."); Finish(window);
            Console.WriteLine("PASS: real multi-page detection, selection/order retention, compact review, Stop/retry, stale Undo lifetime, page insertion/reorder, independent acceptance/history and persistence.");
        }
        finally
        {
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)) throw new InvalidOperationException("Unsafe queue test cleanup.");
            Directory.Delete(directory, true);
        }
    }
}

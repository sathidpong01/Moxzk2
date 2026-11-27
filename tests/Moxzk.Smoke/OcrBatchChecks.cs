using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;
using SkiaSharp;
using Moxzk.Desktop.Ocr;

namespace Moxzk.Smoke;

internal static class OcrBatchChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private sealed class NoCloud : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => throw new InvalidOperationException("OCR started a cloud request.");
    }
    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!; Check(button.IsEffectivelyEnabled, "Disabled OCR batch action: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
    }
    private static void Frame(MainWindow window, string? artifacts, string name)
    {
        if (artifacts is null) return; Directory.CreateDirectory(artifacts); Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(artifacts, name + ".png"), PngBitmapEncoderOptions.Default);
    }
    private static string Normalize(string source) => string.Join(" ", source.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    private static void Finish(MainWindow window)
    {
        if (window.FindControl<Border>("OcrPrompt")!.IsVisible) Click(window, "CancelOcrReviewButton");
        window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close();
    }

    public static void Run(string? artifacts)
    {
        if (!AutoOcrModels.ClassifierInstalled) { Console.WriteLine("SKIP: local auto OCR batch needs optional script models; run --auto-ocr-install first."); return; }
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-ocr-batch-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            using var bitmap = new SKBitmap(600, 400);
            using (var canvas = new SKCanvas(bitmap))
            using (var font = new SKFont(SKTypeface.FromFamilyName("Arial"), 48))
            using (var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true })
            { canvas.Clear(SKColors.White); canvas.DrawText("ARE YOU AWAKE?", 40, 100, font, paint); }
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            var region = new SourceRegion(Guid.NewGuid(), 20, 40, 550, 100);
            var lettering = new TextObject(Guid.NewGuid(), 20, 240, 500, 100, Text: "คำแปลที่แก้เอง", FontSize: 24, Bold: true);
            var accepted = region with { Id = Guid.NewGuid(), Source = "accepted manual source", TextId = lettering.Id };
            var a = new PageDocument(Guid.NewGuid(), "same.png", encoded.ToArray(), 600, 400, [lettering]) { Regions = [region, region with { Id = Guid.NewGuid(), Y = 250 }, accepted] };
            var b = a with { Id = Guid.NewGuid(), Texts = [], Regions = [region with { Id = Guid.NewGuid() }] };
            var c = b with { Id = Guid.NewGuid(), Regions = [region with { Id = Guid.NewGuid() }] };
            using var http = new HttpClient(new NoCloud()); var store = new TranslationSettingsStore(directory);
            UiPump.Wait(store.SaveApplicationAsync(new Moxzk.Desktop.Settings.AppPreferences { Workflow = new() { Reader = Moxzk.Desktop.Processing.ReadingEngine.Local } }, null));
            MainWindow Open(params PageDocument[] pages)
            {
                var window = new MainWindow(store, new GoogleApiClient(http)); window.Show();
                window.AddImages(pages.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToArray());
                window.Document.MarkSaved(window.Document.CaptureSnapshot()); return window;
            }
            var window = Open(a, b, c); var doc = window.Document;
            Check(doc.CaptureUnreadTargets(new HashSet<Guid> { a.Id, b.Id }).Length == 3, "Unread OCR planning replaced accepted source or included unselected pages.");
            window.OpenSingleOperationSetup(); window.FindControl<ComboBox>("BatchOperationInput")!.SelectedIndex = 1;
            var pages = window.FindControl<ListBox>("BatchPageList")!;
            pages.SelectedItems!.Add(pages.Items.OfType<BatchPageEntry>().Single(p => p.Id == b.Id));
            Check(window.FindControl<Button>("BatchStartButton")!.Content!.ToString()!.Contains("อ่านต้นฉบับ", StringComparison.Ordinal), "Batch operation did not switch to local OCR.");
            Frame(window, artifacts, "ocr-batch-config"); Click(window, "BatchStartButton");
            var inserted = c with { Id = Guid.NewGuid(), Regions = [] };
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(inserted))], a.Id); doc.MovePage(b.Id, 0); doc.SelectPage(c.Id);
            UiPump.Until(() => window.FindControl<Border>("OcrPrompt")!.IsVisible);
            var results = window.FindControl<ListBox>("OcrBatchResults")!;
            Check(results.Items.Count == 3 && results.Items.OfType<OcrBatchRow>().Count(r => r.Label.Contains("รอตรวจ", StringComparison.Ordinal)) == 2 &&
                results.Items.OfType<OcrBatchRow>().Count(r => r.Label.Contains("ไม่สำเร็จ", StringComparison.Ordinal)) == 1 && doc.SelectedPageId == c.Id,
                "Multi-region OCR lost successes/failures, changed selection or processed inserted/unselected pages.");
            Check(doc.Pages.Single(p => p.Id == a.Id).Regions[0].Source == "" && doc.Pages.Single(p => p.Id == b.Id).Regions[0].Source == "", "Reading OCR applied unreviewed source.");
            var revision = doc.Revision;
            results.SelectedIndex = 0; var editor = window.FindControl<TextBox>("OcrReviewText")!;
            Check(Normalize(editor.Text!) == "ARE YOU AWAKE?", "Batch review did not show recognized text.");
            editor.Text = "Reviewed draft";
            Check(doc.Revision == revision, "Editing a suggestion dirtied project content.");
            results.SelectedIndex = 2; results.SelectedIndex = 0;
            Check(editor.Text == "Reviewed draft", "Switching OCR rows immediately lost typed review edits.");
            Click(window, "CancelOcrReviewButton"); Click(window, "ReportButton");
            Check(editor.Text == "Reviewed draft", "Closing/reopening OCR review lost edited suggestions.");
            results.SelectedIndex = 2; Click(window, "ApplyOcrButton");
            Check(Normalize(doc.Pages.Single(p => p.Id == b.Id).Regions[0].Source) == "ARE YOU AWAKE?" && doc.Pages.Single(p => p.Id == a.Id).Regions[0].Source == "", "Accept one followed page order or applied all suggestions.");
            results.SelectedIndex = 0; Click(window, "ApplyAllOcrButton");
            Check(doc.Pages.Single(p => p.Id == a.Id).Regions[0].Source == "Reviewed draft" && doc.Pages.Single(p => p.Id == a.Id).Regions[2] == accepted &&
                doc.Pages.Single(p => p.Id == a.Id).Texts.Single() == lettering && doc.Pages.Single(p => p.Id == c.Id).Regions[0].Source == "",
                "Accept all lost reviewed text, existing accepted source/lettering or target scope.");
            Frame(window, artifacts, "ocr-batch-reviewed");
            Click(window, "CancelOcrReviewButton"); doc.Undo(); Check(doc.Pages.Single(p => p.Id == a.Id).Regions[0].Source == "" && doc.Pages.Single(p => p.Id == b.Id).Regions[0].Source.Length > 0, "OCR acceptance did not have independent history.");
            doc.Redo();
            var path = Path.Combine(directory, "ocr.moxzk"); UiPump.Wait(window.SaveProjectToAsync(path));
            var loaded = UiPump.Wait(ProjectFile.LoadAsync(path)).Pages;
            Check(loaded.Single(p => p.Id == a.Id).Regions[0].Source == "Reviewed draft" && loaded.Single(p => p.Id == a.Id).Texts.Single() == lettering, "Accepted OCR did not persist independently of lettering.");
            Click(window, "ReportButton"); window.Width = 1100; window.Height = 650; Dispatcher.UIThread.RunJobs(); Frame(window, artifacts, "ocr-batch-compact");
            foreach (var name in new[] { "CancelOcrReviewButton", "ApplyAllOcrButton", "ApplyOcrButton" })
            {
                var button = window.FindControl<Button>(name)!; var edge = button.TranslatePoint(new Point(button.Bounds.Width, button.Bounds.Height), window)!.Value;
                Check(edge.X <= window.ClientSize.Width && edge.Y <= window.ClientSize.Height, "OCR batch review actions overflow the compact window.");
            }
            Finish(window);

            var cleanA = a with { Regions = [region] };
            window = Open(cleanA, b); doc = window.Document;
            var ids = new HashSet<Guid> { a.Id, b.Id };
            var task = window.ReadPagesAsync(ids); Click(window, "CancelProcessingButton"); UiPump.Wait(task);
            Check(!doc.IsDirty && window.FindControl<ListBox>("OcrBatchResults")!.Items.Count == 2, "Stop applied partial OCR or lost its report.");
            Click(window, "RetryOcrBatchButton"); UiPump.Until(() => window.FindControl<Border>("OcrPrompt")!.IsVisible);
            Click(window, "ApplyAllOcrButton"); Check(doc.Pages.All(p => Normalize(p.Regions[0].Source) == "ARE YOU AWAKE?"), "Retry of stopped OCR did not retain/recover valid suggestions."); Finish(window);

            window = Open(cleanA, b); doc = window.Document;
            task = window.ReadPagesAsync(ids); Click(window, "CancelProcessingButton"); UiPump.Wait(task);
            Click(window, "CancelOcrReviewButton"); doc.RemovePage(a.Id); doc.Undo(); Click(window, "RetryButton");
            UiPump.Until(() => window.FindControl<Border>("OcrPrompt")!.IsVisible); Click(window, "ApplyAllOcrButton");
            Check(doc.Pages[0].Regions[0].Source == "" && Normalize(doc.Pages[1].Regions[0].Source) == "ARE YOU AWAKE?", "Retry revived stopped work removed while the review was closed."); Finish(window);

            window = Open(cleanA, b); doc = window.Document;
            task = window.ReadPagesAsync(ids); doc.RemovePage(a.Id); doc.Undo(); UiPump.Wait(task);
            Click(window, "ApplyAllOcrButton");
            Check(doc.Pages[0].Regions[0].Source == "" && Normalize(doc.Pages[1].Regions[0].Source) == "ARE YOU AWAKE?", "Undo removal revived an invalid OCR request or cancelled other pages."); Finish(window);

            window = Open(cleanA, b); doc = window.Document;
            task = window.ReadPagesAsync(ids); doc.SelectPage(b.Id); doc.SelectRegion(b.Regions[0].Id); doc.UpdateSource("manual while queued"); UiPump.Wait(task);
            Click(window, "ApplyAllOcrButton"); Check(doc.Pages[1].Regions[0].Source == "manual while queued", "Batch OCR replaced source edited during processing."); Finish(window);

            window = Open(cleanA, b); doc = window.Document;
            task = window.ReadPagesAsync(ids); doc.SelectPage(b.Id); doc.SelectRegion(b.Regions[0].Id); doc.UpdateRegion(b.Regions[0] with { Width = 540 }); UiPump.Wait(task);
            Click(window, "ApplyAllOcrButton"); Check(doc.Pages[1].Regions[0].Source == "", "Changed crop geometry accepted a queued suggestion."); Finish(window);

            var many = cleanA with { Regions = Enumerable.Range(0, 257).Select(_ => region with { Id = Guid.NewGuid() }).ToImmutableArray() };
            window = Open(many); doc = window.Document;
            task = window.ReadPagesAsync(new HashSet<Guid> { many.Id }); Click(window, "CancelProcessingButton"); UiPump.Wait(task);
            Check(window.FindControl<ListBox>("OcrBatchResults")!.Items.Count == 256 && !doc.IsDirty, "OCR preview batch was not bounded to 256 frames or modified source on Stop."); Finish(window);

            window = Open(cleanA); doc = window.Document;
            path = Path.Combine(directory, "baseline.moxzk"); UiPump.Wait(window.SaveProjectToAsync(path));
            task = window.ReadPagesAsync(new HashSet<Guid> { a.Id }); UiPump.Wait(window.OpenProjectFromAsync(path)); UiPump.Wait(task);
            Check(!window.FindControl<Border>("OcrPrompt")!.IsVisible && !window.FindControl<Button>("ReportButton")!.IsEnabled && !doc.IsDirty && doc.Pages[0].Regions[0].Source == "", "OCR results leaked across project replacement."); Finish(window);
            Console.WriteLine("PASS: real multi-region/page OCR, selection/partial failure, draft review/reopen, accept one/all, independent lettering/history/persistence, Stop/retry, stale/manual/removed targets, replacement and compact review.");
        }
        finally
        {
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) ||
                !Path.GetFileName(directory).StartsWith("moxzk-ocr-batch-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe OCR batch cleanup.");
            Directory.Delete(directory, true);
        }
    }
}

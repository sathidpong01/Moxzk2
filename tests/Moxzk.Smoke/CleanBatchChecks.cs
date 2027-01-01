using System.Collections.Immutable;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class CleanBatchChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!; Check(button.IsEffectivelyEnabled, "Disabled Clean batch action: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
    }
    private sealed class NoCloud : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => throw new InvalidOperationException("Clean queue sent a cloud request.");
    }
    private static void Frame(MainWindow window, string? directory, string name)
    {
        if (directory is null) return; Directory.CreateDirectory(directory); Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    public static void Run(string? artifacts)
    {
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-clean-batch-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            using var bitmap = new SKBitmap(1200, 900);
            using (var canvas = new SKCanvas(bitmap))
            using (var font = new SKFont(SKTypeface.FromFamilyName("Arial"), 44))
            using (var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true })
            { canvas.Clear(SKColors.White); canvas.DrawText("FIRST LINE", 110, 160, font, paint); canvas.DrawText("SECOND LINE", 110, 410, font, paint); }
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            var lettering = new TextObject(Guid.NewGuid(), 100, 650, 400, 100, Text: "คำแปลเดิม", FontSize: 24, Bold: true);
            var a = new PageDocument(Guid.NewGuid(), "same.png", png.ToArray(), 1200, 900, [lettering])
            { Regions = [new(Guid.NewGuid(), 90, 100, 350, 90, "first source", lettering.Id), new(Guid.NewGuid(), 90, 350, 350, 90, "second source"), new(Guid.NewGuid(), 90, 100, 350, 90), new(Guid.NewGuid(), 0, 0, 1200, 900)] };
            var b = a with { Id = Guid.NewGuid(), Texts = [], Regions = [a.Regions[0] with { Id = Guid.NewGuid(), TextId = null }] };
            var c = b with { Id = Guid.NewGuid(), Regions = [] };
            AtomicModel(a, b);
            using var http = new HttpClient(new NoCloud()); var store = new TranslationSettingsStore(directory);
            var window = new MainWindow(store, new GoogleApiClient(http)); window.Show();
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(a)), UiPump.Wait(ImageImport.DecodeAsync(b)), UiPump.Wait(ImageImport.DecodeAsync(c))]);
            var doc = window.Document; doc.MarkSaved(doc.CaptureSnapshot());
            var prompt = window.FindControl<Border>("CleanPrompt")!;
            var list = window.FindControl<ListBox>("CleanBatchResults")!;
            var mask = window.FindControl<CleanMaskCanvas>("CleanMask")!;
            void WaitReview()
            {
                var timer = Stopwatch.StartNew();
                while (!prompt.IsVisible || !list.IsEnabled)
                {
                    Dispatcher.UIThread.RunJobs();
                    if (timer.Elapsed > TimeSpan.FromMinutes(3)) throw new TimeoutException("Clean queue did not return to review: " + window.FindControl<TextBlock>("TranslationStatus")!.Text);
                    Thread.Sleep(1);
                }
            }
            void Include(int index, bool value)
            {
                Dispatcher.UIThread.RunJobs();
                var checkbox = list.GetVisualDescendants().OfType<CheckBox>().Single(v => v.DataContext is CleanBatchRow row && row.Index == index);
                checkbox.IsChecked = value; checkbox.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
            }
            window.OpenSingleOperationSetup(); window.FindControl<ComboBox>("BatchOperationInput")!.SelectedIndex = 2;
            var pages = window.FindControl<ListBox>("BatchPageList")!;
            pages.SelectedItems!.Add(pages.Items.OfType<BatchPageEntry>().Single(p => p.Id == b.Id));
            Check(window.FindControl<TextBlock>("BatchSummary")!.Text!.Contains("32", StringComparison.Ordinal), "Clean scope/bound not shown before Start.");
            Frame(window, artifacts, "clean-batch-config"); Click(window, "BatchStartButton");
            var inserted = c with { Id = Guid.NewGuid() }; window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(inserted))], a.Id); doc.MovePage(b.Id, 0); doc.SelectPage(c.Id); doc.MarkSaved(doc.CaptureSnapshot());
            WaitReview();
            Check(list.ItemCount == 5 && list.Items.OfType<CleanBatchRow>().Count(r => r.Label.Contains("ไม่สำเร็จ", StringComparison.Ordinal)) == 1 && !doc.IsDirty && doc.SelectedPageId == c.Id, "Preparation scope/partial failure changed work or navigation.");
            var firstMask = mask.CaptureMask(); Check(firstMask.Any(v => v != 0), "First Clean draft has no suggested mask.");
            list.SelectedIndex = 1; Click(window, "CleanClearButton"); list.SelectedIndex = 0;
            Check(mask.CaptureMask().SequenceEqual(firstMask), "Switching rows overwrote the other draft.");
            Click(window, "CleanCancelButton"); Click(window, "ReportButton"); list.SelectedIndex = 1;
            Check(!mask.HasMask, "Closing/reopening Clean report lost the cleared draft."); list.SelectedIndex = 0;
            Click(window, "CleanGenerateBatchButton"); WaitReview();
            Check(window.FindControl<TextBlock>("CleanStatus")!.Text!.Contains("ซ้อน", StringComparison.Ordinal) && !doc.IsDirty, "Overlapping masks were silently generated/applied.");
            list.SelectedIndex = 1; UiPump.Wait(window.SuggestCleanMaskAsync()); list.SelectedIndex = 0;
            Include(2, false);
            window.Width = 1100; window.Height = 650; Dispatcher.UIThread.RunJobs(); Frame(window, artifacts, "clean-batch-masks-compact");
            foreach (var name in new[] { "CleanGenerateBatchButton", "CleanApplyBatchButton", "CleanSuggestMaskButton", "CleanBatchResults", "CleanMask" })
            {
                var control = window.FindControl<Control>(name)!; var origin = control.TranslatePoint(default, window)!.Value;
                Check(origin.X >= 0 && origin.Y >= 0 && origin.X + control.Bounds.Width <= window.Bounds.Width && origin.Y + control.Bounds.Height <= window.Bounds.Height && control.Bounds.Width > 0, "Compact Clean queue clipped: " + name);
            }
            if (Environment.GetEnvironmentVariable("MOXZK_CLEAN_TEST_MODEL") == "1")
            {
                Click(window, "CleanGenerateBatchButton"); Click(window, "CancelProcessingButton"); WaitReview();
                Check(!doc.IsDirty && list.Items.OfType<CleanBatchRow>().All(r => !r.Label.Contains("ใช้ผลแล้ว", StringComparison.Ordinal)), "Stopping Clean queue applied content.");
                Click(window, "CleanGenerateBatchButton"); doc.SelectPage(c.Id); WaitReview();
                Check(list.Items.OfType<CleanBatchRow>().Count(r => r.Label.Contains("ตัวอย่างพร้อม", StringComparison.Ordinal)) == 3 && !doc.IsDirty, "Selected queue did not keep previews separate from artwork.");
                list.SelectedIndex = 1; Click(window, "CleanClearButton");
                Check(list.Items.OfType<CleanBatchRow>().Count(r => r.Label.Contains("ตัวอย่างพร้อม", StringComparison.Ordinal)) == 2, "Editing one mask invalidated unrelated previews.");
                UiPump.Wait(window.SuggestCleanMaskAsync()); UiPump.Wait(window.GenerateCleanAsync());
                Check(list.Items.OfType<CleanBatchRow>().Count(r => r.Label.Contains("ตัวอย่างพร้อม", StringComparison.Ordinal)) == 3, "Single-region regeneration did not update the queue draft."); list.SelectedIndex = 0;
                Frame(window, artifacts, "clean-batch-previews-compact");
                Click(window, "CleanApplyBatchButton"); UiPump.Until(() => !prompt.IsVisible);
                Check(doc.Pages.Single(p => p.Id == a.Id).Patches.Length == 2 && doc.Pages.Single(p => p.Id == b.Id).Patches.Length == 1 && doc.SelectedPageId == c.Id &&
                    doc.Pages.Single(p => p.Id == a.Id).Texts[0] == lettering && doc.Pages.Single(p => p.Id == a.Id).Regions.SequenceEqual(a.Regions), "Atomic Clean changed scope, source/style or navigation.");
                var accepted = doc.Pages; doc.Undo(); Check(doc.Pages.All(p => p.Patches.IsEmpty) && !doc.IsDirty, "Clean queue was not one atomic Undo.");
                doc.Redo(); Check(doc.Pages.SequenceEqual(accepted), "Clean queue Redo changed patch identity/order.");
                var save = Path.Combine(directory, "batch.moxzk"); UiPump.Wait(window.SaveProjectToAsync(save));
                var loaded = UiPump.Wait(ProjectFile.LoadAsync(save)).Pages; Check(loaded.Single(p => p.Id == a.Id).Patches.Length == 2 && loaded.Single(p => p.Id == b.Id).Patches.Length == 1, "Clean batch patches did not persist.");
                if (artifacts is not null)
                {
                    using var artworkA = UiPump.Wait(ImageImport.DecodeAsync(a));
                    UiPump.Wait(PageExport.PngAsync(Path.Combine(artifacts, "clean-batch-page.png"), loaded.Single(p => p.Id == a.Id), artworkA.Image));
                }
            }
            if (prompt.IsVisible) Click(window, "CleanCancelButton");
            var pending = window.PrepareCleanPagesAsync(new HashSet<Guid> { b.Id }); Click(window, "CancelProcessingButton"); UiPump.Wait(pending); WaitReview();
            Click(window, "CleanCancelButton"); doc.RemovePage(b.Id); doc.Undo(); Click(window, "ReportButton");
            Check(list.Items.OfType<CleanBatchRow>().All(r => r.Label.Contains("ข้าม", StringComparison.Ordinal)) && !window.FindControl<Button>("CleanGenerateBatchButton")!.IsEnabled, "Undo revived stale Clean work in a closed report."); Click(window, "CleanCancelButton");
            if (!TextSegmenter.IsInstalled)
            {
                var model = Path.Combine(AppContext.BaseDirectory, "models", "v5", RapidOcrNet.RapidOcr.DefaultDetModelPath); var missing = model + ".clean-batch-check";
                File.Move(model, missing);
                try { UiPump.Wait(window.PrepareCleanPagesAsync(new HashSet<Guid> { b.Id })); WaitReview(); Check(list.Items.OfType<CleanBatchRow>().All(r => r.Label.Contains("ไม่สำเร็จ", StringComparison.Ordinal)), "Missing detector did not retain a retryable report."); }
                finally { File.Move(missing, model); }
                Click(window, "CleanRetryBatchButton"); WaitReview(); Check(list.Items.OfType<CleanBatchRow>().All(r => !r.Label.Contains("ไม่สำเร็จ", StringComparison.Ordinal)), "Retry did not prepare failed Clean drafts."); Click(window, "CleanCancelButton");
            }
            UiPump.Wait(window.PrepareCleanPagesAsync(new HashSet<Guid> { b.Id })); WaitReview(); doc.LoadProject([a, b, c]);
            Check(!prompt.IsVisible && !window.FindControl<Button>("ReportButton")!.IsEnabled, "Replacement while reviewing retained stale Clean controls.");
            pending = window.PrepareCleanPagesAsync(new HashSet<Guid> { b.Id }); doc.LoadProject([c]); UiPump.Wait(pending);
            Check(!prompt.IsVisible && !doc.IsDirty && !window.FindControl<Button>("ReportButton")!.IsEnabled, "Replacement project received old Clean drafts.");
            var many = b with { Id = Guid.NewGuid(), Patches = [], Regions = Enumerable.Range(0, 33).Select(_ => b.Regions[0] with { Id = Guid.NewGuid() }).ToImmutableArray() };
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(many))]); doc.MarkSaved(doc.CaptureSnapshot());
            pending = window.PrepareCleanPagesAsync(new HashSet<Guid> { many.Id }); Click(window, "CancelProcessingButton"); UiPump.Wait(pending); WaitReview();
            Check(list.ItemCount == 32 && !doc.IsDirty, "Clean preparation exceeded the visible 32-region bound."); Click(window, "CleanCancelButton");
            doc.MarkSaved(doc.CaptureSnapshot()); window.Close();
            Console.WriteLine("PASS: reviewed multi-region Clean, mask retention/scope/overlap, Stop/retry, stale removal/Undo/replacement, bounded queue, compact UI, atomic apply/history and persistence/export.");
        }
        finally
        {
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) || !Path.GetFileName(directory).StartsWith("moxzk-clean-batch-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe Clean batch cleanup.");
            Directory.Delete(directory, true);
        }
    }

    private static void AtomicModel(PageDocument a, PageDocument b)
    {
        using var bitmap = new SKBitmap(20, 20); bitmap.Erase(SKColors.White); using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var patch = new CleanPatch(Guid.NewGuid(), 100, 120, 20, 20, png.ToArray());
        var doc = new EditorDocument(); doc.LoadProject([a, b]);
        var ta = new CleanTarget(doc.DocumentId, a, a.Regions[0]); var tb = new CleanTarget(doc.DocumentId, b, b.Regions[0]);
        Check(!doc.TryApplyCleanBatch([(ta, patch), (tb, patch)]) && !doc.IsDirty && !doc.CanUndo, "Duplicate batch patch partially applied.");
        Check(!doc.TryApplyCleanBatch([(ta, patch), (tb, patch with { Id = Guid.NewGuid(), Width = 1200 })]) && !doc.CanUndo, "Invalid later patch partially applied earlier results.");
        Check(doc.TryApplyCleanBatch([(ta, patch), (ta, patch with { Id = Guid.NewGuid(), Y = 370 }), (tb, patch with { Id = Guid.NewGuid() })]) && doc.Pages[0].Patches.Length == 2 && doc.Pages[1].Patches.Length == 1, "Atomic multi-page/multi-region Clean failed.");
        doc.Undo(); Check(doc.Pages.All(p => p.Patches.IsEmpty) && !doc.IsDirty, "Atomic model Undo failed."); doc.Redo(); Check(doc.Pages[0].Patches.Length == 2 && doc.Pages[1].Patches.Length == 1, "Atomic model Redo failed.");
    }
}

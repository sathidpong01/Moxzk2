using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;

namespace Moxzk.Smoke;

internal static class BatchChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private static HttpResponseMessage Reply(string source) => new(HttpStatusCode.OK)
    { Content = new StringContent(JsonSerializer.Serialize(new { done = true, message = new { role = "assistant", content = "แปล:" + source } })) };
    private sealed class Handler : HttpMessageHandler
    {
        public List<string> Sent { get; } = [];
        public Func<string, Task<HttpResponseMessage>> Next { get; set; } = source => Task.FromResult(Reply(source));
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Check(json.RootElement.GetProperty("model").GetString() == "batch-test", "Batch changed its captured model.");
            var source = json.RootElement.GetProperty("messages")[1].GetProperty("content").GetString()!;
            Sent.Add(source); return await Next(source);
        }
    }

    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!;
        Check(button.IsEffectivelyEnabled, "Disabled batch action: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
    }
    private static void Finish(MainWindow window)
    { window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); }

    public static void Run(ImportedPage fixture, string? artifacts)
    {
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-batch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var store = new TranslationSettingsStore(directory);
        try
        {
            UiPump.Wait(store.SaveAsync(new("batch-test", "th"), "isolated-batch-secret"));
            using var handler = new Handler(); using var http = new HttpClient(handler);
            var cloud = new OllamaCloudClient(http);
            var blank = new TextObject(Guid.NewGuid(), 300, 50, 240, 120, Text: "", FontSize: 24);
            var manual = new TextObject(Guid.NewGuid(), 40, 220, 240, 120, Text: "คำแปลที่แก้เอง", FontSize: 28);
            var standalone = new TextObject(Guid.NewGuid(), 40, 400, 240, 120, Source: "FOUR", Text: "");
            var a = fixture.Document with { Id = Guid.NewGuid(), Name = "same.png", Texts = [blank, manual, standalone], Regions =
                [new(Guid.NewGuid(), 40, 50, 220, 120, "ONE"), new(Guid.NewGuid(), 300, 50, 240, 120, "EMPTY", blank.Id),
                 new(Guid.NewGuid(), 40, 220, 240, 120, "KEEP", manual.Id), new(Guid.NewGuid(), 300, 220, 240, 120)] };
            var b = fixture.Document with { Id = Guid.NewGuid(), Name = "same.png", Texts = [], Regions = [new(Guid.NewGuid(), 40, 50, 220, 120, "TWO")] };
            var c = fixture.Document with { Id = Guid.NewGuid(), Name = "same.png", Texts = [], Regions = [new(Guid.NewGuid(), 40, 50, 220, 120, "UNSELECTED")] };
            var ids = new HashSet<Guid> { a.Id, b.Id };
            MainWindow Open()
            {
                handler.Sent.Clear(); handler.Next = source => Task.FromResult(Reply(source));
                var window = new MainWindow(store, cloud); window.Show();
                window.AddImages(new[] { a, b, c }.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToArray());
                window.Document.MarkSaved(window.Document.CaptureSnapshot()); return window;
            }
            var window = Open(); var doc = window.Document;
            var plan = doc.CaptureUntranslatedTargets(ids);
            Check(plan.Select(t => t.Source).SequenceEqual(new[] { "ONE", "EMPTY", "FOUR", "TWO" }) && !doc.IsDirty,
                "Planning included nonblank translations, unselected pages, empty source or duplicate lettering.");
            var held = new TaskCompletionSource<HttpResponseMessage>();
            handler.Next = source => source == "ONE" ? held.Task : Task.FromResult(Reply(source));
            Click(window, "RunAllButton");
            var list = window.FindControl<ListBox>("BatchPageList")!;
            Check(list.SelectedItems!.Count == 1 && window.FindControl<Button>("BatchStartButton")!.IsEnabled && !window.FindControl<Grid>("WorkspaceSurface")!.IsEnabled,
                "Batch configuration lost default page, readiness or modal isolation.");
            Click(window, "BatchAllPagesButton"); Check(list.SelectedItems.Count == 3, "Select all pages failed.");
            Click(window, "BatchCurrentPageButton"); Check(list.SelectedItems.Count == 1, "Select current page failed.");
            list.SelectedItems.Add(list.Items.OfType<BatchPageEntry>().Single(p => p.Id == b.Id));
            Frame(window, artifacts, "batch-config");
            window.Width = 1100; window.Height = 650; Dispatcher.UIThread.RunJobs(); Frame(window, artifacts, "batch-config-compact");
            var prompt = window.FindControl<Border>("BatchPrompt")!;
            var start = window.FindControl<Button>("BatchStartButton")!;
            var point = start.TranslatePoint(new Point(start.Bounds.Width, start.Bounds.Height), window)!.Value;
            Check(point.X <= window.ClientSize.Width && point.Y <= window.ClientSize.Height, "Batch buttons overflow the minimum window.");
            Click(window, "BatchStartButton");
            UiPump.Until(() => handler.Sent.Count == 1);
            Check(!prompt.IsVisible && window.FindControl<Button>("CancelProcessingButton")!.IsEnabled, "Batch start locked navigation or hid Stop.");
            Click(window, "ReportButton"); Frame(window, artifacts, "batch-progress");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null); window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            Check(!prompt.IsVisible && window.FindControl<Button>("CancelProcessingButton")!.IsEnabled, "Escape stopped a running queue instead of closing its report.");
            doc.MovePage(b.Id, 0);
            var inserted = fixture.Document with { Id = Guid.NewGuid(), Texts = [], Regions = [] };
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(inserted))], a.Id);
            doc.SelectPage(a.Id); doc.SelectText(blank.Id); doc.UpdateText(doc.SelectedText! with { FontSize = 37, X = 310 });
            doc.SelectPage(c.Id);
            held.SetResult(Reply("ONE")); FinishQueue(window);
            Check(handler.Sent.SequenceEqual(new[] { "ONE", "EMPTY", "FOUR", "TWO" }) && doc.SelectedPageId == c.Id, "Batch changed scope/order or followed selection after insertion/reorder.");
            var page = doc.Pages.Single(p => p.Id == a.Id);
            Check(page.Texts.First(t => t.Id == manual.Id) == manual && page.Texts.First(t => t.Id == blank.Id) is { Text: "แปล:EMPTY", FontSize: 37, X: 310 } &&
                doc.Pages.Single(p => p.Id == c.Id).Texts.IsEmpty && doc.Pages.Single(p => p.Id == inserted.Id).Texts.IsEmpty, "Batch replaced manual output/style or processed unselected/new pages.");
            Click(window, "ReportButton"); Frame(window, artifacts, "batch-report");
            Check(window.FindControl<ListBox>("BatchReportList")!.Items.Count == 4 && window.FindControl<TextBlock>("BatchSummary")!.Text!.Contains("สำเร็จ 4"), "Report lost per-frame results.");
            Click(window, "BatchCloseButton");
            var path = Path.Combine(directory, "completed.moxzk"); UiPump.Wait(window.SaveProjectToAsync(path));
            var loaded = UiPump.Wait(ProjectFile.LoadAsync(path));
            Check(loaded.Select(p => p.Id).SequenceEqual(doc.Pages.Select(p => p.Id)) && loaded.Single(p => p.Id == b.Id).Texts.Single().Text == "แปล:TWO", "Batch output did not roundtrip at its original page.");
            using (var artwork = UiPump.Wait(ImageImport.DecodeAsync(loaded.Single(p => p.Id == a.Id))))
                UiPump.Wait(PageExport.PngAsync(Path.Combine(directory, "batch.png"), artwork.Document, artwork.Image));
            var calls = handler.Sent.Count;
            for (var i = 0; i < 4; i++) doc.Undo();
            Check(doc.Pages.Single(p => p.Id == a.Id).Texts.First(t => t.Id == blank.Id).Text == "" && doc.Pages.Single(p => p.Id == b.Id).Texts.IsEmpty, "Batch output was not separately undoable.");
            for (var i = 0; i < 4; i++) doc.Redo();
            Check(handler.Sent.Count == calls && !window.FindControl<Button>("RetryButton")!.IsEnabled, "Undo/Redo repeated requests or requeued completed work.");
            Finish(window);

            window = Open(); doc = window.Document;
            handler.Next = source => Task.FromResult(source == "EMPTY" ? new HttpResponseMessage(HttpStatusCode.TooManyRequests) : Reply(source));
            UiPump.Wait(window.TranslatePagesAsync(ids));
            Check(handler.Sent.SequenceEqual(new[] { "ONE", "EMPTY" }) && window.FindControl<Button>("RetryButton")!.IsEnabled, "Service failure kept sending remaining requests or hid retry.");
            handler.Next = source => Task.FromResult(Reply(source)); UiPump.Wait(window.RetryBatchAsync());
            Check(handler.Sent.SequenceEqual(new[] { "ONE", "EMPTY", "EMPTY", "FOUR", "TWO" }), "Retry repeated a successful request or lost unfinished frames.");
            Finish(window);

            window = Open(); doc = window.Document;
            held = new(); handler.Next = source => source == "EMPTY" ? held.Task : Task.FromResult(Reply(source));
            var task = window.TranslatePagesAsync(ids); UiPump.Until(() => handler.Sent.Count == 2);
            Click(window, "CancelProcessingButton"); held.SetResult(Reply("late cancellation")); UiPump.Wait(task);
            Check(doc.Pages.Single(p => p.Id == a.Id).Texts.First(t => t.Id == blank.Id).Text == "" && handler.Sent.Count == 2, "Stop applied a late reply or started waiting work.");
            handler.Next = source => Task.FromResult(Reply(source)); UiPump.Wait(window.RetryBatchAsync());
            Check(handler.Sent.Count == 5 && handler.Sent.Count(s => s == "ONE") == 1, "Retry after Stop repeated completed work."); Finish(window);

            window = Open(); doc = window.Document;
            held = new(); handler.Next = source => source == "ONE" ? held.Task : Task.FromResult(Reply(source));
            task = window.TranslatePagesAsync(ids);
            doc.SelectRegion(a.Regions[0].Id); doc.TryApplyTranslation(doc.CaptureTranslationTarget()!, "manual while queued");
            doc.SelectRegion(a.Regions[1].Id); doc.UpdateSource("edited source before request");
            held.SetResult(Reply("stale")); UiPump.Wait(task);
            Check(handler.Sent.SequenceEqual(new[] { "ONE", "FOUR", "TWO" }) && doc.Pages.Single(p => p.Id == a.Id).Texts.Any(t => t.Text == "manual while queued"),
                "Queue overwrote manual lettering or sent a stale waiting source."); Finish(window);

            window = Open(); doc = window.Document;
            held = new(); handler.Next = source => source == "ONE" ? held.Task : Task.FromResult(Reply(source));
            task = window.TranslatePagesAsync(ids); doc.RemovePage(a.Id); doc.Undo();
            held.SetResult(Reply("removed then restored")); UiPump.Wait(task);
            Check(handler.Sent.SequenceEqual(new[] { "ONE", "TWO" }) && doc.Pages.Single(p => p.Id == a.Id) == a && doc.Pages.Single(p => p.Id == b.Id).Texts.Single().Text == "แปล:TWO",
                "Removal/Undo revived page requests or cancelled unrelated pages."); Finish(window);

            window = Open(); doc = window.Document;
            held = new(); handler.Next = source => source == "ONE" ? held.Task : Task.FromResult(Reply(source));
            task = window.TranslatePagesAsync(new HashSet<Guid> { a.Id });
            var canvas = window.FindControl<PageCanvas>("Canvas")!;
            canvas.RegionMode = true; doc.SelectRegion(a.Regions[0].Id); Dispatcher.UIThread.RunJobs();
            var grab = canvas.TranslatePoint(canvas.PageToScreen(new Point(90, 90)), window)!.Value;
            window.MouseDown(grab, MouseButton.Left); window.MouseMove(grab + new Vector(16, 12), RawInputModifiers.LeftMouseButton);
            Check(canvas.IsEditingSelection, "Batch gesture check did not capture a real crop drag.");
            held.SetResult(Reply("ONE"));
            using (var delay = new CancellationTokenSource(TimeSpan.FromMilliseconds(60))) Dispatcher.UIThread.MainLoop(delay.Token);
            Check(!task.IsCompleted && doc.SelectedPage!.Texts.Length == a.Texts.Length, "Batch output interrupted a captured edit gesture.");
            var moved = doc.SelectedRegion!;
            window.MouseUp(grab + new Vector(16, 12), MouseButton.Left); UiPump.Wait(task);
            Check(doc.SelectedPage!.Texts.First(t => t.Id == doc.SelectedPage.Regions[0].TextId).X == moved.X, "Batch result lost current crop placement after a gesture.");
            Finish(window);

            window = Open(); doc = window.Document;
            held = new(); handler.Next = source => source == "ONE" ? held.Task : Task.FromResult(Reply(source));
            task = window.TranslatePagesAsync(ids); var oldId = doc.DocumentId;
            path = Path.Combine(directory, "before-output.moxzk"); UiPump.Wait(window.SaveProjectToAsync(path));
            Check(!doc.IsDirty, "Save during a queue did not capture completed content.");
            held.SetResult(Reply("ONE")); UiPump.Wait(task);
            Check(doc.IsDirty && UiPump.Wait(ProjectFile.LoadAsync(path)).Single(p => p.Id == b.Id).Texts.IsEmpty, "Later queue output cleared saved-content ownership.");
            UiPump.Wait(window.SaveProjectToAsync(path));
            // Start from the blank snapshot again, then replace it while the first reply is held.
            doc.MarkSaved(doc.CaptureSnapshot()); UiPump.Wait(ProjectFile.SaveAsync(path, [a, b, c])); UiPump.Wait(window.OpenProjectFromAsync(path));
            held = new(); task = window.TranslatePagesAsync(ids); UiPump.Wait(window.OpenProjectFromAsync(path));
            held.SetResult(Reply("old document")); UiPump.Wait(task);
            Check(doc.DocumentId != oldId && !doc.IsDirty && doc.Pages[0].Id == a.Id && doc.Pages[0].Texts.SequenceEqual(a.Texts) && !window.FindControl<Button>("ReportButton")!.IsEnabled, "Late queue result/report escaped into a reopened document."); Finish(window);

            store.DeleteKey();
            window = Open(); var sentBefore = handler.Sent.Count;
            UiPump.Wait(window.TranslatePagesAsync(ids));
            Check(window.FindControl<Border>("TranslationPrompt")!.IsVisible && handler.Sent.Count == sentBefore, "Missing credentials sent a batch request.");
            Click(window, "CancelCloudSettingsButton"); Finish(window);
            Console.WriteLine("PASS: chosen-page translation queue, safe planning, modal/report/compact UI, identity after insert/reorder, style/manual edits, partial failure/retry, cancellation/late replies, removal/Undo, history, save/export and replacement.");
        }
        finally
        {
            store.DeleteKey();
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) ||
                !Path.GetFileName(directory).StartsWith("moxzk-batch-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe batch cleanup.");
            Directory.Delete(directory, true);
        }
    }

    private static void FinishQueue(MainWindow window) => UiPump.Until(() => !window.FindControl<Button>("CancelProcessingButton")!.IsEnabled);
    private static void Frame(MainWindow window, string? directory, string name)
    {
        if (directory is null) return;
        Directory.CreateDirectory(directory); Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
    }
}

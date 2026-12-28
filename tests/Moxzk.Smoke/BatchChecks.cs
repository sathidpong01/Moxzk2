using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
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
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;

namespace Moxzk.Smoke;

internal static class BatchChecks
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private sealed class Handler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public Func<int, string, Task<HttpResponseMessage>> Next { get; set; } = (_, body) => Task.FromResult(Reply(body));
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = await request.Content!.ReadAsStringAsync(token);
            using var json = JsonDocument.Parse(body);
            Check(json.RootElement.GetProperty("model").GetString() == "gemini-4-hydrogen", "Queue changed its captured model.");
            Check(json.RootElement.GetProperty("generation_config").GetProperty("thinking_level").GetString() == "high", "Queue or retry lost its captured thinking level.");
            var requested = CloudFixture.Frames(body).Where(f => f.GetProperty("translate").GetBoolean()).Select(f => f.GetProperty("id").GetString()).ToHashSet();
            var schema = json.RootElement.GetProperty("response_format").GetProperty("schema").GetProperty("properties");
            var translations = schema.GetProperty("translations");
            var fields = translations.GetProperty("items").GetProperty("properties");
            Check(fields.TryGetProperty("delivery", out _) && fields.TryGetProperty("emotion", out _) &&
                fields.TryGetProperty("confidence", out _) && fields.GetProperty("intensity").GetProperty("type").GetString() == "integer",
                "Missing Google speech schema.");
            var idSchema = translations.GetProperty("items").GetProperty("properties").GetProperty("id");
            Check(requested.Count > 0 && !translations.TryGetProperty("minItems", out _) && !translations.TryGetProperty("maxItems", out _) &&
                idSchema.GetProperty("type").GetString() == "string" && !idSchema.TryGetProperty("enum", out _) &&
                schema.TryGetProperty("memory", out _) == CloudFixture.Owner(body).Accumulate, "Page schema uses complex ID/count rules or ignores the captured memory switch.");
            Bodies.Add(body); return await Next(Bodies.Count, body);
        }
    }
    private static HttpResponseMessage Reply(string body) => CloudFixture.Reply(body, source => "แปล:" + source,
        "Robin is speaking; keep the established names.", CloudFixture.Frames(body).Any(f => f.GetProperty("source").GetString()!.Contains("Robin", StringComparison.Ordinal)) ? "Robin" : null);
    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!; Check(button.IsEffectivelyEnabled, "Disabled queue action: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
    }
    private static void Finish(MainWindow window)
    { window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); Dispatcher.UIThread.RunJobs(); }
    private static void Toggle(MainWindow window)
    {
        var control = window.FindControl<CheckBox>("AccumulateContext")!;
        Dispatcher.UIThread.RunJobs();
        var point = control.TranslatePoint(new Point(12, control.Bounds.Height / 2), window)!.Value;
        Check(point.Y >= 0 && point.Y < window.Bounds.Height, "Memory switch is outside the initial pane viewport.");
        window.MouseMove(new(4, 4)); window.MouseMove(point); Dispatcher.UIThread.RunJobs();
        window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Dispatcher.UIThread.RunJobs();
    }
    private static string SystemMessage(string body)
    { using var json = JsonDocument.Parse(body); return json.RootElement.GetProperty("system_instruction").GetString()!; }
    private static void Frame(MainWindow window, string? directory, string name)
    {
        if (directory is null) return;
        Directory.CreateDirectory(directory); Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
    }
    private static void CheckPageScaling()
    {
        foreach (var (width, height) in new[] { (800, 1200), (1600, 2400), (800, 10000), (800, 20480),
                     (800, 20481), (800, 30000), (30000, 800) })
        {
            using var original = new SkiaSharp.SKBitmap(width, height, SkiaSharp.SKColorType.Gray8, SkiaSharp.SKAlphaType.Opaque);
            original.Erase(SkiaSharp.SKColors.White);
            using var png = original.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            var page = new PageDocument(Guid.NewGuid(), "long.png", png.ToArray(), width, height, []);
            var visual = UiPump.Wait(GoogleImageInput.PreparePageAsync(page, [], 1, default));
            var part = visual.Parts.Single();
            using var jpeg = SkiaSharp.SKBitmap.Decode(part.Png);
            Check(part.MimeType == "image/jpeg" && Math.Max(jpeg.Width, jpeg.Height) == 1024 &&
                  Math.Abs(jpeg.Width * height - jpeg.Height * width) <= Math.Max(width, height) &&
                  page.Artwork.Span.SequenceEqual(png.AsSpan()), $"Page scaling changed aspect or source at {width}x{height}.");
            if (height != 20481) continue;
            try
            {
                GoogleImageInput.PreparePageAsync(page, [], 0, default).GetAwaiter().GetResult();
                throw new InvalidOperationException("Zero request budget accepted.");
            }
            catch (TranslationException) { }
            try
            {
                GoogleImageInput.PreparePageAsync(page, [], 1, new CancellationToken(true)).GetAwaiter().GetResult();
                throw new InvalidOperationException("Cancelled page encoding accepted.");
            }
            catch (OperationCanceledException) { }
        }
    }

    public static void Run(ImportedPage fixture, string? artifacts)
    {
        CheckPageScaling();
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-page-translation-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var store = new TranslationSettingsStore(directory);
        UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th", "high"), "isolated-page-secret"));
        using var handler = new Handler(); using var http = new HttpClient(handler); var cloud = new GoogleApiClient(http);
        var blank = new TextObject(Guid.NewGuid(), 300, 50, 240, 120, Text: "", FontSize: 24);
        var manual = blank with { Id = Guid.NewGuid(), X = 40, Y = 250, Text = "คำแปลที่แก้เอง" };
        var standalone = blank with { Id = Guid.NewGuid(), X = 40, Y = 450, Source = "FOUR", Text = "" };
        var a = fixture.Document with { Id = Guid.NewGuid(), Name = "same.png", Texts = [blank, manual, standalone], Regions =
            [new(Guid.NewGuid(), 40, 50, 220, 120, "Robin ONE"), new(Guid.NewGuid(), 300, 50, 240, 120, "EMPTY", blank.Id),
             new(Guid.NewGuid(), 40, 250, 240, 120, "KEEP", manual.Id)] };
        var b = fixture.Document with { Id = Guid.NewGuid(), Name = "same.png", Texts = [], Regions = [new(Guid.NewGuid(), 40, 50, 400, 150, "Robin TWO")] };
        var c = b with { Id = Guid.NewGuid(), Regions = [new(Guid.NewGuid(), 40, 50, 400, 150, "UNSELECTED")] };
        var ids = new HashSet<Guid> { a.Id, b.Id }; MainWindow? window = null;
        MainWindow Open(params PageDocument[] pages)
        {
            if (window is not null) Finish(window);
            handler.Bodies.Clear(); handler.Next = (_, body) => Task.FromResult(Reply(body));
            window = new MainWindow(store, cloud) { Width = 1100, Height = 650 }; window.Show();
            window.AddImages((pages.Length == 0 ? [a, b, c] : pages).Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToArray());
            window.Document.MarkSaved(window.Document.CaptureSnapshot()); return window;
        }
        try
        {
            window = Open(); var doc = window.Document;
            Protocol(cloud, handler, doc, a);
            handler.Bodies.Clear();
            var held = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            handler.Next = (index, body) => index == 1 ? held.Task : Task.FromResult(Reply(body));
            window.OpenSingleOperationSetup(); var list = window.FindControl<ListBox>("BatchPageList")!;
            Check(list.SelectedItems!.Count == 1, "Page selection lost its default.");
            Click(window, "BatchAllPagesButton"); Check(list.SelectedItems.Count == 3, "Select all failed.");
            Click(window, "BatchCurrentPageButton"); list.SelectedItems.Add(list.Items.OfType<BatchPageEntry>().Single(p => p.Id == b.Id));
            Frame(window, artifacts, "page-translation-config"); Click(window, "BatchStartButton"); UiPump.Until(() => handler.Bodies.Count == 1);
            Check(CloudFixture.Frames(handler.Bodies[0]).Length == 4 && CloudFixture.Frames(handler.Bodies[0]).Count(f => f.GetProperty("translate").GetBoolean()) == 3,
                "Page request omitted reference dialogue, duplicated linked source or changed writable scope.");
            Click(window, "ReportButton"); window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            Check(!window.FindControl<Border>("BatchPrompt")!.IsVisible && window.FindControl<Button>("CancelProcessingButton")!.IsEnabled, "Report Escape cancelled translation.");
            doc.SelectText(blank.Id); doc.UpdateText(doc.SelectedText! with { X = 310, FontSize = 37 }); doc.SelectPage(c.Id);
            held.SetResult(Reply(handler.Bodies[0])); UiPump.Until(() => !window.FindControl<Button>("CancelProcessingButton")!.IsEnabled);
            Check(handler.Bodies.Count == 2 && doc.SelectedPageId == c.Id, "Queue did not use one request per page or redirected selection.");
            Check(CloudFixture.Automatic(handler.Bodies[1])?.GetProperty("summary").GetString()!.Contains("Robin is speaking", StringComparison.Ordinal) == true,
                "Next page did not receive committed story memory in input.automatic.");
            Check(SystemMessage(handler.Bodies[0]) == SystemMessage(handler.Bodies[1]),
                "system_instruction changed between pages, breaking Gemini implicit prompt caching.");
            var completed = doc.Pages.Single(p => p.Id == a.Id);
            Check(completed.Texts.First(t => t.Id == blank.Id) is { Text: "แปล:EMPTY", FontSize: 37, X: 310 } &&
                completed.Texts.First(t => t.Id == manual.Id) == manual && doc.Pages.Single(p => p.Id == c.Id).Texts.IsEmpty && doc.Story.Memories.Length == 2,
                "Page publication lost manual styles/output, changed scope or omitted memory.");
            var options = window.FindControl<Button>("GuidedOptions")!;
            options.Flyout!.ShowAt(options); Dispatcher.UIThread.RunJobs();
            var review = ((StackPanel)((Flyout)options.Flyout).Content!).Children.OfType<Button>().Single(button => button.Name == "GuidedReport");
            Check(review.Focus(), "Latest-queue review cannot receive keyboard focus.");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Check(window.FindControl<Border>("BatchPrompt")!.IsVisible && window.FindControl<ListBox>("BatchReportList")!.ItemCount == 2, "Keyboard review did not reopen the page report.");
            Frame(window, artifacts, "page-translation-report"); Click(window, "BatchCloseButton");
            var path = Path.Combine(directory, "pages.moxzk"); UiPump.Wait(window.SaveProjectToAsync(path));
            var saved = UiPump.Wait(ProjectFile.LoadAsync(path)); Check(PageTranslation.Hash(saved.Story.Memories) == PageTranslation.Hash(doc.Story.Memories), "Page memory did not persist.");
            Check(PageTranslation.Reference(saved.Pages, saved.Story, c.Id, "th").Summary.Length > 0,
                "Reopened automatic records were not compatible with their stored page data.");
            StoredMemory(path, directory, window);
            using (var archive = ZipFile.OpenRead(path)) using (var reader = new StreamReader(archive.GetEntry("project.json")!.Open()))
                Check(JsonNode.Parse(reader.ReadToEnd())!["version"]!.GetValue<int>() == 15, "Translated pages did not save source stamps.");
            using (var image = UiPump.Wait(ImageImport.DecodeAsync(completed))) UiPump.Wait(PageExport.PngAsync(Path.Combine(directory, "page.png"), completed, image.Image));
            var calls = handler.Bodies.Count; doc.Undo(); Check(doc.Story.Memories.Length == 1 && doc.Pages.Single(p => p.Id == b.Id).Texts.IsEmpty, "Page/memory Undo was not atomic.");
            doc.Undo(); Check(doc.Story.Memories.IsEmpty && doc.Pages.Single(p => p.Id == a.Id).Texts.Length == 3 && doc.Pages.Single(p => p.Id == a.Id).Texts.First(t => t.Id == blank.Id).Text == "", "Second page Undo did not restore prior content.");
            doc.Redo(); doc.Redo(); Check(handler.Bodies.Count == calls && !doc.IsDirty, "Redo called AI or did not return to saved content.");
            var memorySeed = doc.Story; var pageSeed = doc.Pages;
            var gapReference = PageTranslation.Reference([pageSeed[0], b, c], memorySeed, c.Id, "th");
            Check(gapReference.Summary.Length > 0 && gapReference.NeighboringDialogue.Contains("Robin TWO", StringComparison.Ordinal),
                "A gap after valid memory omitted the intervening accepted dialogue.");
            Click(window, "StoryTab"); Frame(window, artifacts, "automatic-memory-compact");

            window = Open(); doc = window.Document;
            held = new(TaskCreationOptions.RunContinuationsAsynchronously); handler.Next = (i, body) => i == 2 ? held.Task : Task.FromResult(Reply(body));
            var task = window.TranslatePagesAsync(ids); UiPump.Until(() => handler.Bodies.Count == 2);
            Click(window, "CancelProcessingButton"); held.SetResult(Reply(handler.Bodies[1])); UiPump.Wait(task);
            Check(doc.Story.Memories.Length == 1 && doc.Pages.Single(p => p.Id == b.Id).Texts.IsEmpty, "Stop published the active page or erased completed memory.");
            Click(window, "AppSettingsButton");
            var thinking = window.FindControl<ComboBox>("CloudThinkingInput")!;
            thinking.SelectedItem = thinking.Items.Cast<object>().Single(item => item.ToString()!.Equals("ต่ำ", StringComparison.Ordinal));
            Click(window, "SaveCloudSettingsButton"); UiPump.Until(() => !window.FindControl<Border>("TranslationPrompt")!.IsVisible);
            Check(store.Load().ThinkingLevel == "low", "The between-runs thinking change was not saved.");
            var retryBody = handler.Bodies[1]; handler.Next = (_, body) => Task.FromResult(Reply(body)); UiPump.Wait(window.RetryBatchAsync());
            Check(handler.Bodies.Count == 3 && handler.Bodies[2] == retryBody && doc.Story.Memories.Length == 2, "Retry repeated completed work or changed effective inputs.");
            UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th", "high"), null));

            window = Open(); doc = window.Document;
            handler.Next = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)); UiPump.Wait(window.TranslatePagesAsync(ids));
            Check(ToastChecks.Host(window).History[0].Details is { } details && details.Contains("HTTP 429") && details.Contains(a.Name),
                "Batch notification omitted the failed page or Google status.");
            Check(handler.Bodies.Count == 1 && doc.Story.Memories.IsEmpty && doc.Pages.Single(p => p.Id == a.Id).Texts.Length == 3, "Failed page partially applied or continued sending requests.");
            handler.Next = (_, body) => Task.FromResult(Reply(body)); UiPump.Wait(window.RetryBatchAsync()); Check(handler.Bodies.Count == 3, "Failed-page retry did not resume correctly.");

            window = Open(); doc = window.Document;
            held = new(TaskCreationOptions.RunContinuationsAsynchronously); handler.Next = (i, body) => i == 2 ? held.Task : Task.FromResult(Reply(body));
            task = window.TranslatePagesAsync(ids); UiPump.Until(() => handler.Bodies.Count == 2);
            var whileRunning = Path.Combine(directory, "while-running.moxzk"); UiPump.Wait(window.SaveProjectToAsync(whileRunning));
            doc.UpdateStory(doc.Story with { Notes = "edited while translating" });
            held.SetResult(Reply(handler.Bodies[1])); UiPump.Wait(task);
            Check(doc.IsDirty && doc.Story.Notes == "edited while translating" && UiPump.Wait(ProjectFile.LoadAsync(whileRunning)).Story.Memories.Length == 1,
                "Late page memory overwrote owner edits or cleared saved-snapshot ownership.");
            doc.Undo(); Check(doc.Story.Notes == "edited while translating" && doc.Story.Memories.Length == 1, "Page Undo also erased later owner guidance.");

            foreach (var change in new[] { "source", "manual-output", "reorder", "insert", "insert-middle", "remove-undo", "toggle" })
            {
                window = Open(); doc = window.Document; held = new(TaskCreationOptions.RunContinuationsAsynchronously); handler.Next = (_, _) => held.Task;
                task = window.TranslatePagesAsync(ids); UiPump.Until(() => handler.Bodies.Count == 1);
                if (change == "source") { doc.SelectRegion(a.Regions[2].Id); doc.UpdateSource("changed reference dialogue"); }
                else if (change == "manual-output") { doc.SelectRegion(a.Regions[0].Id); doc.TryApplyTranslation(doc.CaptureTranslationTarget()!, "manual wins"); }
                else if (change == "reorder") doc.MovePage(b.Id, 0);
                else if (change == "insert") window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(c with { Id = Guid.NewGuid() }))], a.Id);
                else if (change == "insert-middle") window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(c with { Id = Guid.NewGuid() }))], b.Id);
                else if (change == "remove-undo") { doc.RemovePage(a.Id); doc.Undo(); }
                else { Click(window, "StoryTab"); Toggle(window); }
                held.SetResult(Reply(handler.Bodies[0])); UiPump.Wait(task);
                if (change == "insert-middle")
                    Check(handler.Bodies.Count == 1 && doc.Story.Memories.Length == 1 && doc.Pages.Single(p => p.Id == a.Id).Texts.Any(t => t.Text == "แปล:Robin ONE") &&
                        doc.Pages.Single(p => p.Id == b.Id).Texts.IsEmpty && !window.FindControl<Button>("RetryButton")!.IsEnabled,
                        "Middle insertion redirected the current page or silently continued an incompatible suffix.");
                else Check(handler.Bodies.Count == 1 && doc.Story.Memories.IsEmpty && !doc.Pages.SelectMany(p => p.Texts).Any(t => t.Text.StartsWith("แปล:", StringComparison.Ordinal)), "Late page/context applied after " + change);
                if (change == "manual-output") Check(doc.Pages.Single(p => p.Id == a.Id).Texts.Any(t => t.Text == "manual wins"), "Stale handling erased a manual translation.");
                if (change == "toggle")
                {
                    Check(!doc.Story.Accumulate && !window.FindControl<Button>("RetryButton")!.IsEnabled, "Turning memory off failed or allowed old-mode retry.");
                    doc.Undo(); Check(doc.Story.Accumulate, "Memory toggle was not undoable."); doc.Redo(); Check(!doc.Story.Accumulate, "Memory toggle redo failed.");
                }
            }

            window = Open(); doc = window.Document;
            doc.LoadProject([pageSeed[0], b, c], memorySeed with { Accumulate = false, Notes = "USER GUIDANCE" });
            var retained = doc.Story.Memories; UiPump.Wait(window.TranslatePagesAsync(new HashSet<Guid> { b.Id }));
            Check(handler.Bodies.Count == 1 && CloudFixture.Automatic(handler.Bodies[0]) is null &&
                SystemMessage(handler.Bodies[0]).Contains("USER GUIDANCE", StringComparison.Ordinal) && doc.Story.Memories == retained,
                "Disabled memory read or mutated automatic records, or stopped using owner notes.");
            var offPath = Path.Combine(directory, "memory-off.moxzk"); UiPump.Wait(window.SaveProjectToAsync(offPath)); UiPump.Wait(window.OpenProjectFromAsync(offPath));
            Check(!doc.Story.Accumulate && doc.Story.Memories.Length == retained.Length, "Memory switch/data did not survive reopening.");
            Click(window, "StoryTab");
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " "); window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " "); Dispatcher.UIThread.RunJobs();
            Check(doc.Story.Accumulate && doc.Story.Memories.Length == retained.Length, "Reenabling erased retained memory.");
            Check(window.FindControl<Button>("CorrectMemoryButton") is null, "Automatic context must not require or expose a confirmation/promotion action.");
            Click(window, "RemoveMemoryButton"); Check(doc.Story.Memories.Length == retained.Length - 1, "Memory deletion failed."); doc.Undo();

            window = Open(); doc = window.Document;
            var many = a with { Texts = [], Regions = [.. Enumerable.Range(0, 65).Select(i => new SourceRegion(Guid.NewGuid(), 40, 50, 400, 150, "Robin " + i))] };
            doc.LoadProject([many, b]); handler.Bodies.Clear(); held = new(TaskCreationOptions.RunContinuationsAsynchronously);
            handler.Next = (i, body) => i == 2 ? held.Task : Task.FromResult(Reply(body));
            task = window.TranslatePagesAsync(new HashSet<Guid> { many.Id }); UiPump.Until(() => handler.Bodies.Count == 2);
            Check(CloudFixture.Frames(handler.Bodies[1]).Any(f => !f.GetProperty("translate").GetBoolean()), "Large-page chunks omitted available neighboring dialogue.");
            Check(doc.Pages[0].Texts.IsEmpty && doc.Story.Memories.IsEmpty, "Chunked page published before all chunks completed.");
            Click(window, "CancelProcessingButton"); held.SetResult(Reply(handler.Bodies[1])); UiPump.Wait(task);
            handler.Next = (_, body) => Task.FromResult(Reply(body)); UiPump.Wait(window.RetryBatchAsync());
            Check(handler.Bodies.Count == 3 && doc.Pages[0].Texts.Length == 65 && doc.Story.Memories.Length == 1, "Chunk retry lost staged results or repeated completed chunks.");
            doc.Undo(); Check(doc.Pages[0].Texts.IsEmpty && doc.Story.Memories.IsEmpty, "Chunked page was not one Undo."); doc.Redo();
            var reference = PageTranslation.Reference(doc.Pages, doc.Story, b.Id, "th"); Check(reference.Summary.Length > 0, "Committed chunk summary is incompatible.");
            doc.SelectPage(many.Id); doc.SelectRegion(many.Regions[0].Id); doc.UpdateSource("changed original");
            Check(PageTranslation.Reference(doc.Pages, doc.Story, b.Id, "th").Summary.Length == 0, "Changed source retained stale automatic memory.");
            doc.Undo(); Check(PageTranslation.Reference(doc.Pages, doc.Story, b.Id, "th").Summary.Length > 0, "Undo did not restore compatible memory.");

            var textOnlySettings = store.LoadApplication();
            UiPump.Wait(store.SaveApplicationAsync(textOnlySettings with { Workflow = textOnlySettings.Workflow with { Images = ImageInputMode.Page } }, null));
            window = Open(b); doc = window.Document;
            held = new(TaskCreationOptions.RunContinuationsAsynchronously); handler.Next = (_, _) => held.Task;
            task = window.TranslatePagesAsync(new HashSet<Guid> { b.Id }); UiPump.Until(() => handler.Bodies.Count == 1);
            var moved = doc.Pages[0].Regions[0] with { X = 52 };
            doc.SelectRegion(moved.Id); doc.UpdateRegion(moved); doc.EndEdit();
            held.SetResult(Reply(handler.Bodies[0])); UiPump.Wait(task);
            Check(doc.Pages[0].Regions[0] == moved && doc.Pages[0].Texts.IsEmpty &&
                !window.FindControl<Button>("RetryButton")!.IsEnabled, "The queue reused page-image context captured before a region moved.");
            UiPump.Wait(store.SaveApplicationAsync(textOnlySettings, null));
            Console.WriteLine("PASS: page-sized cloud contracts, exact ID validation, atomic page/context history, rolling memory, read-only reference frames, Stop/retry/chunks, stale order/manual edits, switch on/off retention, corrections, persistence/export and compact controls.");

            UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th", "high"), "isolated-page-secret"));
            var styled = manual with { Bold = true, Italic = true, Underline = true, OutlineWidth = 3, FontSize = 32 };
            var noSource = manual with { Id = Guid.NewGuid(), Text = "เจ้าของวางเอง ไม่มีต้นฉบับ" };
            var replacePage = a with { Texts = a.Texts.Replace(manual, styled).Add(noSource),
                Regions = a.Regions.Add(new(Guid.NewGuid(), 10, 10, 30, 30, "")) };
            var nextText = blank with { Id = Guid.NewGuid(), Text = "คำแปลหน้าอื่นที่แก้เอง" };
            var replaceNext = b with { Texts = [nextText], Regions = [b.Regions[0] with { TextId = nextText.Id }] };
            window = Open(replacePage, replaceNext, c); doc = window.Document;
            var beforeReplace = doc.CaptureSnapshot();
            window.OpenSingleOperationSetup();
            var operation = window.FindControl<ComboBox>("BatchOperationInput")!;
            operation.SelectedIndex = 4;
            Check(window.FindControl<TextBlock>("BatchDescription")!.Text!.Contains("คำแปลเดิม 1 กรอบ", StringComparison.Ordinal) &&
                window.FindControl<Button>("BatchStartButton")!.Content!.ToString()!.Contains("ทับคำแปลเดิม", StringComparison.Ordinal), "Retranslation did not show the manual-output replacement scope.");
            Frame(window, artifacts, "retranslation-setup-compact");
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Check(handler.Bodies.Count == 0 && doc.Pages == beforeReplace.Pages, "Cancelling retranslation setup changed the project or sent a request.");
            window.OpenSingleOperationSetup(); held = new(TaskCreationOptions.RunContinuationsAsynchronously); handler.Next = (_, _) => held.Task;
            var start = window.FindControl<Button>("BatchStartButton")!; Check(start.Focus(), "Retranslation start is not keyboard reachable.");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            UiPump.Until(() => handler.Bodies.Count == 1);
            var requestedFrames = CloudFixture.Frames(handler.Bodies[0]);
            Check(requestedFrames.Length == 4 && requestedFrames.All(f => f.GetProperty("translate").GetBoolean()) && doc.Pages == beforeReplace.Pages,
                "Retranslation skipped existing output, included empty source or cleared lettering before a complete reply.");
            doc.SelectPage(c.Id); held.SetResult(Reply(handler.Bodies[0]));
            UiPump.Until(() => !window.FindControl<Button>("CancelProcessingButton")!.IsEnabled);
            var replaced = doc.Pages[0];
            Check(replaced.Texts.Single(t => t.Id == manual.Id) == styled with { Text = "แปล:KEEP" } && replaced.Texts.Single(t => t.Id == noSource.Id) == noSource &&
                replaced.Texts.Single(t => t.Id == standalone.Id).Text == "แปล:FOUR" && replaced.Texts.Length == replacePage.Texts.Length + 1 &&
                doc.Pages[1] == replaceNext && doc.Pages[2] == c && doc.SelectedPageId == c.Id, "Retranslation lost styles, source-less lettering, page scope or missing output creation.");
            var afterReplace = doc.CaptureSnapshot(); calls = handler.Bodies.Count;
            doc.Undo(); Check(doc.Pages == beforeReplace.Pages && doc.Story == beforeReplace.Story, "Retranslation and memory did not undo together as one page edit.");
            doc.Redo(); Check(doc.Pages == afterReplace.Pages && doc.Story == afterReplace.Story && handler.Bodies.Count == calls, "Retranslation redo called AI or changed the restored page.");
            var replacedPath = Path.Combine(directory, "retranslated.moxzk"); UiPump.Wait(window.SaveProjectToAsync(replacedPath));
            var reopened = UiPump.Wait(ProjectFile.LoadAsync(replacedPath));
            Check(reopened.Pages[0].Texts.SequenceEqual(replaced.Texts) && reopened.Pages[0].Regions.SequenceEqual(replaced.Regions) &&
                PageTranslation.Hash(reopened.Story) == PageTranslation.Hash(doc.Story), "Retranslation did not preserve lettering, links or memory through save/reopen.");
            doc.SelectPage(a.Id); window.OpenSingleOperationSetup(); operation.SelectedIndex = 0;
            Check(!start.IsEnabled, "Normal translation must stay disabled when the page is already translated.");
            operation.SelectedIndex = 4; Check(start.IsEnabled, "Retranslation is unavailable on a fully translated page.");
            Click(window, "BatchCloseButton");
            handler.Next = (_, body) => Task.FromResult(CloudFixture.Reply(body, source => "ใหม่:" + source, "Updated page context"));
            UiPump.Wait(window.TranslatePagesAsync(new HashSet<Guid> { a.Id }, replaceExisting: true));
            Check(handler.Bodies.Count == calls + 1 && doc.Pages[0].Texts.Single(t => t.Id == manual.Id) == styled with { Text = "ใหม่:KEEP" }, "A fully translated page was not sent again with its style intact.");
            Click(window, "ReportButton"); Check(window.FindControl<TextBlock>("BatchTitle")!.Text!.Contains("แปลใหม่", StringComparison.Ordinal), "Latest report lost the retranslation scope.");
            Frame(window, artifacts, "retranslation-report-compact"); Click(window, "BatchCloseButton");

            window = Open(replacePage, replaceNext, c); doc = window.Document;
            held = new(TaskCreationOptions.RunContinuationsAsynchronously); handler.Next = (i, body) => i == 2 ? held.Task : Task.FromResult(Reply(body));
            task = window.TranslatePagesAsync(ids, replaceExisting: true); UiPump.Until(() => handler.Bodies.Count == 2);
            var finishedPage = doc.Pages[0]; retryBody = handler.Bodies[1];
            Click(window, "CancelProcessingButton"); held.SetResult(Reply(retryBody)); UiPump.Wait(task);
            Check(doc.Pages[0] == finishedPage && doc.Pages[1] == replaceNext, "Stop overwrote the unfinished page or discarded the completed replacement.");
            window.OpenSingleOperationSetup(); window.FindControl<ComboBox>("BatchOperationInput")!.SelectedIndex = 0; Click(window, "BatchCloseButton");
            handler.Next = (_, body) => Task.FromResult(Reply(body)); UiPump.Wait(window.RetryBatchAsync());
            Check(handler.Bodies.Count == 3 && handler.Bodies[2] == retryBody && doc.Pages[0] == finishedPage && doc.Pages[1].Texts[0] == nextText with { Text = "แปล:Robin TWO" },
                "Retry changed its captured replacement scope, repeated completed pages or lost the unfinished page's style.");
            doc.Undo(); Check(doc.Pages[0] == finishedPage && doc.Pages[1] == replaceNext, "Second-page replacement was not a separate Undo.");
            doc.Redo(); Check(handler.Bodies.Count == 3, "Second-page redo requested translation again.");
            Click(window, "ReportButton");
            Check(window.FindControl<TextBlock>("BatchDescription")!.Text!.Contains("แทนคำแปลเดิม", StringComparison.Ordinal), "Report described the picker mode instead of the captured retranslation run.");
            Click(window, "BatchCloseButton");

            window = Open(replacePage, replaceNext, c); doc = window.Document;
            held = new(TaskCreationOptions.RunContinuationsAsynchronously); handler.Next = (_, _) => held.Task;
            task = window.TranslatePagesAsync(new HashSet<Guid> { a.Id }, replaceExisting: true); UiPump.Until(() => handler.Bodies.Count == 1);
            doc.SelectText(manual.Id); doc.UpdateText(styled with { Text = "แก้เองระหว่างรอ" });
            var editedDuringRun = doc.CaptureSnapshot(); held.SetResult(Reply(handler.Bodies[0])); UiPump.Wait(task);
            Check(doc.Pages == editedDuringRun.Pages && doc.Story == editedDuringRun.Story && !window.FindControl<Button>("RetryButton")!.IsEnabled,
                "An old retranslation overwrote a newer manual edit or could retry its stale target.");
            window = Open(replacePage, replaceNext, c); doc = window.Document;
            handler.Next = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
            UiPump.Wait(window.TranslatePagesAsync(ids, replaceExisting: true));
            Check(doc.Pages[0] == replacePage && doc.Pages[1] == replaceNext && doc.Story.Memories.IsEmpty, "Failed retranslation erased existing output or published partial memory.");
            var manyExisting = many with { Regions = [], Texts = [.. Enumerable.Range(0, 65).Select(i => blank with { Id = Guid.NewGuid(), Source = "Robin " + i, Text = "owner " + i })] };
            window = Open(manyExisting); doc = window.Document;
            held = new(TaskCreationOptions.RunContinuationsAsynchronously); handler.Next = (i, body) => i == 2 ? held.Task : Task.FromResult(Reply(body));
            task = window.TranslatePagesAsync(new HashSet<Guid> { manyExisting.Id }, replaceExisting: true); UiPump.Until(() => handler.Bodies.Count == 2);
            Check(doc.Pages[0] == manyExisting && doc.Story.Memories.IsEmpty, "A staged retranslation chunk overwrote part of the existing page.");
            Click(window, "CancelProcessingButton"); held.SetResult(Reply(handler.Bodies[1])); UiPump.Wait(task);
            handler.Next = (_, body) => Task.FromResult(Reply(body)); UiPump.Wait(window.RetryBatchAsync());
            Check(handler.Bodies.Count == 3 && doc.Pages[0].Texts.All(t => t.Text == "แปล:" + t.Source) &&
                doc.Pages[0].Texts.Zip(manyExisting.Texts).All(pair => pair.First with { Text = pair.Second.Text } == pair.Second), "Chunk retry repeated completed requests or changed existing lettering properties.");
            doc.Undo(); Check(doc.Pages[0] == manyExisting && doc.Story.Memories.IsEmpty, "Chunked replacement and memory were not a single page Undo.");
            var noSourcePage = c with { Regions = [], Texts = [noSource] };
            window = Open(noSourcePage); doc = window.Document;
            UiPump.Wait(window.TranslatePagesAsync(new HashSet<Guid> { noSourcePage.Id }, replaceExisting: true));
            Check(handler.Bodies.Count == 0 && doc.Pages[0] == noSourcePage && !doc.IsDirty, "A source-less page was sent or mutated by retranslation.");
            Console.WriteLine("PASS: explicit selected-page retranslation, manual-output replacement with exact styles, empty-source exclusion, keyboard/cancel/setup scope, completed-page Stop/retry, stale edits, atomic per-page history, latest reports and save/reopen.");
        }
        finally
        {
            if (window is not null) Finish(window); store.DeleteKey();
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) || !Path.GetFileName(directory).StartsWith("moxzk-page-translation-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe fixture cleanup.");
            Directory.Delete(directory, true);
        }
    }

    private static void StoredMemory(string source, string directory, MainWindow window)
    {
        var before = window.Document.CaptureSnapshot();
        foreach (var mode in new[] { "v5", "hash", "page", "duplicate", "summary", "null", "flag" })
        {
            var path = Path.Combine(directory, "memory-" + mode + ".moxzk"); File.Copy(source, path);
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
            {
                var entry = archive.GetEntry("project.json")!;
                JsonNode root; using (var reader = new StreamReader(entry.Open())) root = JsonNode.Parse(reader.ReadToEnd())!;
                if (mode == "v5")
                {
                    foreach (var page in root["pages"]!.AsArray())
                    {
                        page!.AsObject().Remove("translationSources");
                        page.AsObject().Remove("evidence");
                        page.AsObject().Remove("paint");
                    }
                    root["version"] = 5; root["story"]!.AsObject().Remove("memories"); root["story"]!.AsObject().Remove("accumulate"); }
                else if (mode == "hash") root["story"]!["memories"]![0]!["sourceStamp"] = "invalid";
                else if (mode == "page") root["story"]!["memories"]![0]!["pageId"] = Guid.NewGuid();
                else if (mode == "duplicate") root["story"]!["memories"]!.AsArray().Add(root["story"]!["memories"]![0]!.DeepClone());
                else if (mode == "summary") root["story"]!["memories"]![0]!["summary"] = new string('x', 2001);
                else if (mode == "null") root["story"]!["memories"] = null;
                else root["story"]!["accumulate"] = "false";
                entry.Delete(); using var writer = new StreamWriter(archive.CreateEntry("project.json").Open()); writer.Write(root.ToJsonString());
            }
            if (mode == "v5")
            {
                var old = UiPump.Wait(ProjectFile.LoadAsync(path));
                Check(old.Story.Memories.IsEmpty && old.Story.Accumulate && old.Pages.Select(p => p.Id).SequenceEqual(before.Pages.Select(p => p.Id)), "Format-5 compatibility lost pages or supplied automatic memory.");
            }
            else
            {
                try { UiPump.Wait(window.OpenProjectFromAsync(path)); throw new InvalidOperationException("Malformed automatic memory opened: " + mode); }
                catch (InvalidDataException) { }
                Check(window.Document.DocumentId == before.DocumentId && window.Document.Pages == before.Pages && window.Document.Story == before.Story,
                    "Malformed automatic memory replaced current work.");
            }
        }
    }

    private static void Protocol(GoogleApiClient cloud, Handler handler, EditorDocument doc, PageDocument page)
    {
        var target = PageTranslation.Capture(doc.DocumentId, doc.Pages, page.Id);
        var reference = PageTranslation.Reference(doc.Pages, doc.Story, page.Id, "th");
        foreach (var mode in new[] { "missing", "duplicate", "extra", "blank", "markdown" })
        {
            handler.Next = async (_, body) =>
            {
                using var response = Reply(body); using var outer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                var inner = JsonNode.Parse(CloudFixture.Output(outer.RootElement))!;
                var list = inner["translations"]!.AsArray();
                if (mode == "missing") list.RemoveAt(0);
                else if (mode == "duplicate") list.Add(list[0]!.DeepClone());
                else if (mode == "extra") list[0]!["id"] = Guid.NewGuid();
                else if (mode == "blank") list[0]!["text"] = " ";
                return CloudFixture.Raw(mode == "markdown" ? "```json\n" + inner.ToJsonString() + "\n```" : inner.ToJsonString());
            };
            try { UiPump.Wait(cloud.TranslateAsync("isolated-page-secret", "gemini-4-hydrogen", target.Frames, "th", reference, true, "high", default)); throw new InvalidOperationException("Invalid page reply accepted: " + mode); }
            catch (TranslationException) { }
        }
        handler.Next = async (_, body) =>
        {
            using var response = Reply(body); using var outer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return CloudFixture.Raw(CloudFixture.Output(outer.RootElement) + "`");
        };
        try { UiPump.Wait(cloud.TranslateAsync("isolated-page-secret", "gemini-4-hydrogen", target.Frames, "th", reference, true, "high", default)); throw new InvalidOperationException("Structured output with a trailing Markdown marker was accepted."); }
        catch (TranslationException) { }
        handler.Next = async (_, body) =>
        {
            using var response = Reply(body); using var outer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var validJson = CloudFixture.Output(outer.RootElement);
            var prefix = validJson[..validJson.IndexOf(",\"memory\":", StringComparison.Ordinal)];
            return CloudFixture.Raw(prefix + ",\"memory\":{\"summary\":\"page facts\"},{\"terms\":[]}}");
        };
        var brokenMemory = UiPump.Wait(cloud.TranslateAsync("isolated-page-secret", "gemini-4-hydrogen", target.Frames, "th", reference, true, "high", default));
        Check(brokenMemory.Translations.Length == 3 && brokenMemory.Memory is null && brokenMemory.Warning.Length > 0,
            "Malformed optional memory discarded the complete validated translations.");
        handler.Next = async (_, body) =>
        {
            using var response = Reply(body); using var outer = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var inner = JsonNode.Parse(CloudFixture.Output(outer.RootElement))!;
            var list = inner["translations"]!.AsArray(); var reversed = list.Reverse().Select(n => n!.DeepClone()).ToArray(); list.Clear(); foreach (var item in reversed) list.Add(item);
            list[0]!["delivery"] = "shout"; list[0]!["confidence"] = "high"; list[0]!["intensity"] = 4;
            list[1]!["delivery"] = "shout"; list[1]!["confidence"] = "wrong"; list[1]!["intensity"] = 8;
            list[2]!["intensity"] = "high";
            inner["memory"] = new JsonObject { ["summary"] = "broken" }; return CloudFixture.Raw(inner.ToJsonString());
        };
        var valid = UiPump.Wait(cloud.TranslateAsync("isolated-page-secret", "gemini-4-hydrogen", target.Frames, "th", reference, true, "high", default));
        Check(valid.Translations.Count(t => t.Speech != null) == 1 && valid.Translations.Any(t =>
            t.Speech is { Emotion: "unknown", Delivery: "shout", Intensity: 4 }), "Bad delivery discarded good text or affected other IDs.");
        Check(valid.Translations.Length == 3 && valid.Memory is null && valid.Warning.Length > 0 && doc.Story.Memories.IsEmpty, "Memory validation rejected good translations or mutated state.");
        var prepared = valid.Translations.Select(t => new PreparedTranslation(target.Frames.First(f => f.Id == t.Id).Target, t.Text, null)).ToArray();
        Check(doc.TryApplyPageTranslation(target, prepared, reference, "th", null, true), "Reordered IDs did not apply correctly.");
        Check(doc.Story.Memories.Length == 1 && doc.Story.Memories[0].Summary.Contains("Robin ONE", StringComparison.Ordinal),
            "A valid translation with omitted AI memory did not retain source dialogue for automatic context.");
        doc.Undo();
        handler.Next = (_, body) => Task.FromResult(Reply(body));
    }
}

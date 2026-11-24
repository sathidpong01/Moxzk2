using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Ocr;

namespace Moxzk.Smoke;

internal static class ReadingRegressionChecks
{
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Wait(Task task)
    {
        var timer = Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            if (timer.Elapsed > TimeSpan.FromMinutes(3)) throw new TimeoutException("Reading regression exceeded three minutes.");
            Thread.Sleep(1);
        }
        task.GetAwaiter().GetResult(); Dispatcher.UIThread.RunJobs();
    }
    private sealed class NoCloud : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        { Calls++; throw new InvalidOperationException("Read review must not start translation."); }
    }
    public static void Run(string directory)
    {
        Recovery(Path.Combine(directory, "recovery-checks"));
        Directory.CreateDirectory(directory);
        var store = new TranslationSettingsStore(Path.Combine(directory, "isolated-settings"));
        var recipe = new WorkflowRecipe { Detect = StepPolicy.Skip, Reader = ReadingEngine.Local, Read = StepPolicy.Review, Clean = StepPolicy.Skip, Fit = StepPolicy.Skip };
        Wait(store.SaveApplicationAsync(new AppPreferences { Google = new("gemini-3.8-flash", "th", "low"), Workflow = recipe }, "isolated-reading-regression"));
        using var handler = new NoCloud(); using var http = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(directory, "recovery")) { Width = 1440, Height = 900 };
        window.Show();
        try
        {
            var path = Path.GetFullPath("tests/fixtures/school-festival/02-medium-tones.png");
            using var image = File.OpenRead(path);
            var imported = ImageImport.ReadAsync(Path.GetFileName(path), image); Wait(imported); window.AddImages([imported.Result]);
            var page = window.Document.SelectedPage!;
            var detection = LocalDetection.DetectAsync(page, default); Wait(detection);
            var regions = detection.Result.Select(b => new SourceRegion(Guid.NewGuid(), b.X, b.Y, b.Width, b.Height)).ToArray();
            Check(regions.Length > 3, "Fixture did not produce the expected mixed dialogue candidates.");
            Check(window.Document.TryAddDetectedRegions(new(window.Document.DocumentId, page), [.. regions]), "Could not stage actual detector regions.");
            window.Document.MarkSaved(window.Document.CaptureSnapshot());
            Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, recipe, inWorkspace: true));
            var job = window.AutomationRun!.Jobs.Single(j => j.Step == WorkflowStep.Read);
            var draft = job.DraftHash.Length == 0 ? null : window.AutomationDraftCache!.ReadPayload(job.DraftHash);
            Console.WriteLine($"Actual medium page: {regions.Length} detector regions; Read={job.State}; cached readings={draft?.Readings.Length ?? 0}; {job.Error}");
            Check(job.State == WorkflowJobState.Review, "One unreadable crop failed the entire page instead of opening review.");
            Check(draft is { Complete: true } && draft.Readings.Length == regions.Length, "Unreadable crop prevented later regions from being read.");
            Check(draft!.Readings.Any(r => r.Status != "readable") && draft.Readings.Any(r => r.Status == "readable"), "Fixture did not cover mixed confident/uncertain recognition.");
            Check(window.AutomationRun.Jobs.Single(j => j.Step == WorkflowStep.Translate).State == WorkflowJobState.Waiting && handler.Calls == 0, "Reading problems skipped or started the next stage.");
            Check(window.Document.SelectedPage!.Regions.All(r => r.Source.Length == 0), "Unreviewed local recognition became accepted source.");
            using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(directory, "local-reading-review.png"), PngBitmapEncoderOptions.Default);
            File.WriteAllText(Path.Combine(directory, "local-result.json"), JsonSerializer.Serialize(new { regions = regions.Length, readable = draft.Readings.Count(r => r.Status == "readable"), empty = draft.Readings.Count(r => r.Status == "empty"), cloudCalls = handler.Calls }));
            Console.WriteLine("PASS: actual medium fixture preserves all local readings, reviews empty crops and holds translation.");
        }
        finally { store.DeleteKey(); window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); UiPump.Until(() => !window.IsVisible); }
    }

    private sealed class Reader : HttpMessageHandler
    {
        public readonly List<Guid> Ids = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var input = json.RootElement.GetProperty("input");
            using var source = JsonDocument.Parse(input[0].GetProperty("text").GetString()!);
            Check(source.RootElement.TryGetProperty("regions", out var regions), "Recovery unexpectedly started translation.");
            var ids = regions.EnumerateArray().Select(r => Guid.Parse(r.GetProperty("id").GetString()!)).ToArray(); Ids.AddRange(ids);
            return CloudFixture.Raw(JsonSerializer.Serialize(new { readings = ids.Select(id => new { id, text = "文化祭の準備", status = "readable", language = "ja" }) }));
        }
    }
    public static void Recovery(string directory)
    {
        Directory.CreateDirectory(directory);
        Check(new WorkflowRecipe().Reader == ReadingEngine.Local, "New runs did not default to automatic local multilingual reading.");
        Check(JsonSerializer.Deserialize<WorkflowRecipe>("{\"Reader\":0}")!.Reader == ReadingEngine.Local, "Saved explicit local preference was lost.");
        var pageId = Guid.NewGuid(); var otherId = Guid.NewGuid();
        var retry = new WorkflowRun { Jobs = [
            new() { PageId = pageId, Step = WorkflowStep.Read, State = WorkflowJobState.Failed },
            new() { PageId = pageId, Step = WorkflowStep.Translate, State = WorkflowJobState.Skipped, Error = WorkflowRun.NoInputError },
            new() { PageId = pageId, Step = WorkflowStep.Clean, State = WorkflowJobState.Skipped, Error = "Owner declined" },
            new() { PageId = otherId, Step = WorkflowStep.Translate, State = WorkflowJobState.Skipped, Error = WorkflowRun.NoInputError }] };
        retry.RetryFailed();
        Check(retry.Jobs[0].State == WorkflowJobState.Waiting && retry.Jobs[1].State == WorkflowJobState.Waiting && retry.Jobs[2].State == WorkflowJobState.Skipped && retry.Jobs[3].State == WorkflowJobState.Skipped, "Retry changed unrelated or owner-skipped work.");
        var store = new TranslationSettingsStore(Path.Combine(directory, "settings"));
        var recipe = new WorkflowRecipe { Detect = StepPolicy.Skip, Reader = ReadingEngine.Local, Read = StepPolicy.Review, Clean = StepPolicy.Skip, Fit = StepPolicy.Skip };
        Wait(store.SaveApplicationAsync(new AppPreferences { Google = new("gemini-3.8-flash", "th", "low"), Workflow = recipe }, "isolated-recovery-key"));
        using var handler = new Reader(); using var http = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(directory, "recovery")) { Width = 1100, Height = 650 }; window.Show();
        try
        {
            using var image = File.OpenRead("tests/fixtures/school-festival/02-medium-tones.png");
            var import = ImageImport.ReadAsync("mixed.png", image); Wait(import); window.AddImages([import.Result]);
            var page = window.Document.SelectedPage!;
            var regions = new[] { new SourceRegion(Guid.NewGuid(), 100, 100, 100, 100), new SourceRegion(Guid.NewGuid(), 300, 100, 100, 100), new SourceRegion(Guid.NewGuid(), 500, 100, 100, 100) };
            Check(window.Document.TryAddDetectedRegions(new(window.Document.DocumentId, page), [.. regions]), "Cannot stage recovery regions.");
            var manual = regions[2];
            Check(window.Document.TryApplyOcr(new(window.Document.DocumentId, page.Id, manual.Id, manual.X, manual.Y, manual.Width, manual.Height, ""), "Existing owner source"), "Cannot stage accepted owner source.");
            window.AutomationPrepareOverride = async (job, current, token) =>
            {
                if (job.Step != WorkflowStep.Read || window.AutomationRun!.Recipe.Reader != ReadingEngine.Local) return await window.PrepareAutomationStepAsync(job, current, token);
                return new() { Readings = current.Regions.Where(r => r.Source.Length == 0).Select(r => new WorkflowReadDraft(new(window.Document.DocumentId, current.Id, r.Id, r.X, r.Y, r.Width, r.Height, r.Source), "", "empty", "", "")).ToArray() };
            };
            Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, recipe, compare: true, inWorkspace: true));
            UiPump.Until(() => window.GetVisualDescendants().OfType<TextBox>().Any(t => t.Name == "WorkflowReadText"));
            window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "WorkflowReadText").Text = "Owner corrected source";
            Dispatcher.UIThread.RunJobs();
            store.DeleteKey();
            try { Wait(window.ReadRemainingWithGoogleAsync()); throw new InvalidOperationException("Missing Google key accepted."); } catch (TranslationException) { }
            Check(handler.Ids.Count == 0 && window.Document.SelectedPage!.Regions[0].Source.Length == 0, "Preflight changed the source or sent images.");
            Wait(store.SaveApplicationAsync(store.LoadApplication(), "isolated-recovery-key"));
            Wait(window.ReadRemainingWithGoogleAsync());
            Check(handler.Ids.SequenceEqual(new[] { regions[1].Id }), "Google re-read owner source, used stale scope, or repeated detection.");
            var currentPage = window.Document.SelectedPage!;
            Check(currentPage.Regions[0].Source == "Owner corrected source" && currentPage.Regions[2].Source == "Existing owner source" && currentPage.Regions[1].Source.Length == 0, "Reader switch lost owner edits or accepted an unreviewed Google result.");
            Check(currentPage.Regions.Zip(regions).All(p => p.First.X == p.Second.X && p.First.Width == p.Second.Width) && window.AutomationRun!.Recipe.Reader == ReadingEngine.Google && window.AutomationRun.Jobs.All(j => j.Step != WorkflowStep.Detect), "Reader switch changed geometry or recipe.");
            using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(directory, "google-recovery-compact.png"), PngBitmapEncoderOptions.Default);
            window.AutomationPrepareOverride = (_, _, _) => throw new OcrException("Reader unavailable");
            Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, recipe, inWorkspace: true));
            Check(window.AutomationRun!.Jobs.Single(j => j.Step == WorkflowStep.Read).State == WorkflowJobState.Failed && window.AutomationRun.Jobs.Single(j => j.Step == WorkflowStep.Translate).State == WorkflowJobState.Waiting, "Fatal reader failure skipped subsequent stages.");
            Console.WriteLine("PASS: reader choice persistence, retry recovery, Google switch preflight, owner edits, unchanged regions and fatal read barrier.");
        }
        finally { store.DeleteKey(); window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); UiPump.Until(() => !window.IsVisible); }
    }

    public static void Live(string directory)
    {
        Directory.CreateDirectory(directory);
        var owner = new TranslationSettingsStore(); var preferences = owner.LoadApplication();
        var key = owner.ReadKey() ?? throw new InvalidOperationException("Local Google test key is missing.");
        var recipe = new WorkflowRecipe { Reader = ReadingEngine.Google, Detect = StepPolicy.Skip, Read = StepPolicy.Review, Translate = StepPolicy.Skip, Clean = StepPolicy.Skip, Fit = StepPolicy.Skip };
        var store = new TranslationSettingsStore(Path.Combine(directory, "settings"));
        Wait(store.SaveApplicationAsync(preferences with { Workflow = recipe, GpuEnabled = false }, key));
        using var http = new HttpClient(); var window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(directory, "recovery")) { Width = 1440, Height = 900 }; window.Show();
        try
        {
            using var annotation = JsonDocument.Parse(File.ReadAllText("tests/fixtures/school-festival/READING_ANNOTATIONS.json"));
            using var image = File.OpenRead("tests/fixtures/school-festival/01-easy-balloons.png");
            var imported = ImageImport.ReadAsync("01-easy-balloons.png", image); Wait(imported); window.AddImages([imported.Result]);
            var page = window.Document.SelectedPage!;
            var regions = annotation.RootElement.GetProperty("regions").EnumerateArray().Select(r => new SourceRegion(r.GetProperty("id").GetGuid(), r.GetProperty("x").GetDouble(), r.GetProperty("y").GetDouble(), r.GetProperty("width").GetDouble(), r.GetProperty("height").GetDouble())).ToArray();
            Check(window.Document.TryAddDetectedRegions(new(window.Document.DocumentId, page), [.. regions]), "Cannot stage annotated multilingual crops.");
            var timer = Stopwatch.StartNew(); Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, recipe, inWorkspace: true));
            var job = window.AutomationRun!.Jobs.Single(); Check(job.State == WorkflowJobState.Review, "Live reading failed: " + job.Error);
            var draft = window.AutomationDraftCache!.ReadPayload(job.DraftHash);
            Check(draft.Readings.Length == 3 && draft.Readings.All(r => r.Status == "readable" && r.Text.Length > 0), "Live multilingual readings are incomplete.");
            Check(window.Document.SelectedPage!.Regions.All(r => r.Source.Length == 0), "Live reading bypassed review.");
            var rows = draft.Readings.Select(r => new { id = r.Target.RegionId, r.Text, r.Language, r.Status });
            File.WriteAllText(Path.Combine(directory, "google-result.json"), JsonSerializer.Serialize(new { model = preferences.EffectiveReadingModel, elapsedSeconds = timer.Elapsed.TotalSeconds, readings = rows, translateJobs = 0 }));
            using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(directory, "google-multilingual-review.png"), PngBitmapEncoderOptions.Default);
            Console.WriteLine($"PASS: live Google {preferences.EffectiveReadingModel} returned three EN/ZH/JA crop readings for review in {timer.Elapsed.TotalSeconds:N1}s; no translation.");
        }
        finally { store.DeleteKey(); window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); UiPump.Until(() => !window.IsVisible); }
    }
}

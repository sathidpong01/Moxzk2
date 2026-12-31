using System.Collections.Immutable;
using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Views;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class AutomationChecks
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static byte[] Png(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height); bitmap.Erase(SKColors.White);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100); return png.ToArray();
    }
    private sealed class Handler : HttpMessageHandler
    {
        public int Reads, Translations, Images;
        public string LastTranslation = "";
        public bool Unclear, Invalid;
        public int OmitMemoryAt;
        public TaskCompletionSource? Hold;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = await request.Content!.ReadAsStringAsync(token);
            using var json = JsonDocument.Parse(body); var root = json.RootElement;
            Check(!root.GetProperty("store").GetBoolean() && !root.GetProperty("stream").GetBoolean(), "Cloud request retained data or streamed.");
            var input = root.GetProperty("input");
            if (input.ValueKind == JsonValueKind.Array) Images += input.EnumerateArray().Count(p => p.GetProperty("type").GetString() == "image");
            var prompt = input.ValueKind == JsonValueKind.String ? input.GetString()! : input[0].GetProperty("text").GetString()!;
            using var source = JsonDocument.Parse(prompt);
            if (source.RootElement.TryGetProperty("pages", out var batch))
            {
                Check(!root.GetProperty("system_instruction").GetString()!.Contains("Include optional storyBible") &&
                    !root.GetProperty("response_format").GetProperty("schema").GetProperty("properties").TryGetProperty("storyBible", out _),
                    "A non-accumulating translation batch requested StoryBible changes.");
                Translations++;
                return CloudFixture.Raw(JsonSerializer.Serialize(new
                {
                    pages = batch.EnumerateArray().Reverse().Select(p => new
                    {
                        pageId = p.GetProperty("pageId").GetString(),
                        translations = p.GetProperty("frames").EnumerateArray().Where(f => f.GetProperty("translate").GetBoolean())
                            .Select(f => new { id = f.GetProperty("id").GetString(), text = "ชุด " + p.GetProperty("pageNumber").GetInt32() })
                    })
                }));
            }
            if (source.RootElement.TryGetProperty("candidates", out var candidates))
                return CloudFixture.Raw(JsonSerializer.Serialize(new { candidate_ids = candidates.EnumerateArray().Take(1).Select(c => Invalid ? Guid.NewGuid().ToString() : c.GetProperty("id").GetString()), unlocated = new[] { "Small lettering near the lower edge; draw a region manually." } }));
            if (source.RootElement.TryGetProperty("regions", out var regions))
            {
                Reads++; if (Hold is not null) await Hold.Task.WaitAsync(token);
                return CloudFixture.Raw(JsonSerializer.Serialize(new { readings = regions.EnumerateArray().Select(r => new {
                    id = Invalid ? Guid.NewGuid().ToString() : r.GetProperty("id").GetString(), text = "HELLO", status = Unclear ? "unclear" : "readable", language = "en" }) }));
            }
            LastTranslation = body;
            Translations++; if (Hold is not null) await Hold.Task.WaitAsync(token);
            if (Translations == OmitMemoryAt)
                return CloudFixture.Raw(JsonSerializer.Serialize(new { translations = CloudFixture.Frames(body).Where(f => f.GetProperty("translate").GetBoolean()).Select(f => new { id = f.GetProperty("id").GetString(), text = "สวัสดี" }) }));
            return CloudFixture.Reply(body, _ => "สวัสดี");
        }
    }
    private static void Click(Control surface, string name)
    {
        var button = surface.FindControl<Button>(name)!;
        Check(button.IsEffectivelyEnabled, "Disabled automation action: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
    }
    private static void Frame(Window surface, string? directory, string name)
    {
        if (directory is null) return; Directory.CreateDirectory(directory); Dispatcher.UIThread.RunJobs();
        using var frame = surface.CaptureRenderedFrame()!; frame.Save(Path.Combine(directory, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        CloneLayoutChecks.SaveGeometry(surface, directory, name);
    }
    public static void Run(string? artifacts)
    {
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-automation-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var store = new TranslationSettingsStore(directory); var preferences = new AppPreferences { Google = new("gemini-3.8-flash", "th", "low"), Workflow = WorkflowRecipe.ReadOnly with { Reader = ReadingEngine.Google } };
        UiPump.Wait(store.SaveApplicationAsync(preferences, "isolated-automation-secret"));
        using var handler = new Handler(); using var http = new HttpClient(handler); var cloud = new GoogleApiClient(http);
        MainWindow? window = null;
        MainWindow Open(PageDocument page)
        {
            if (window is not null) { window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); UiPump.Until(() => !window.IsVisible); }
            window = new MainWindow(store, cloud) { Width = 1100, Height = 740 }; window.Show();
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]); window.Document.MarkSaved(window.Document.CaptureSnapshot()); return window;
        }
        try
        {
            using var stream = new MemoryStream(Png(1000, 750)); using var imported = UiPump.Wait(ImageImport.ReadAsync("automation.png", stream));
            var page = imported.Document with { Regions = [.. Enumerable.Range(0, 300).Select(i => new SourceRegion(Guid.NewGuid(), i % 20 * 50, i / 20 * 50, 40, 40))] };
            var recipe = WorkflowRecipe.ReadOnly with { Reader = ReadingEngine.Google, Read = StepPolicy.Automatic };
            window = Open(page);
            Click(window, "RunAllButton"); Frame(window.AutomationSurface, artifacts, "automation-setup");
            Check(window.AutomationSurface.FindControl<ComboBox>("ReadPolicy")!.ItemCount == 3, "Missing workflow policies.");
            window.AutomationSurface.Hide();
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, recipe));
            Check(window.Document.Pages[0].Regions.All(r => r.Source == "HELLO") && handler.Reads == 75 && handler.Translations == 0,
                "Read-only Google run truncated 300 targets or called Translate.");
            Check(window.AutomationRun!.Complete && window.AutomationRun.Jobs.Single().State == WorkflowJobState.Applied, "Automatic Read did not finish.");
            window.Document.Undo(); Check(window.Document.Pages[0].Regions.All(r => r.Source.Length == 0), "Read batch was not one Undo per page.");
            window.Document.Redo(); Check(window.Document.Pages[0].Regions.All(r => r.Source == "HELLO"), "Read redo lost sources.");
            var readCount = handler.Reads; UiPump.Wait(window.ContinueAutomationAsync()); Check(handler.Reads == readCount, "Continue repeated completed work.");
            window.AutomationSurface.FindControl<CheckBox>("NeedsAttentionInput")!.IsChecked = true;
            UiPump.Until(() => window.AutomationSurface.FindControl<ListBox>("JobsInput")!.ItemCount == 0);
            window.AutomationSurface.FindControl<CheckBox>("NeedsAttentionInput")!.IsChecked = false;
            UiPump.Until(() => window.AutomationSurface.FindControl<ListBox>("JobsInput")!.ItemCount == 1);

            // A review run persists its editable draft and never starts network work on Open.
            var workflows = Path.Combine(directory, "workflows");
            var discarded = Path.Combine(workflows, $"unsaved-{window.Document.DocumentId:N}");
            Check(Directory.Exists(discarded), "Unsaved run missing its own cache");
            page = page with { Regions = [page.Regions[0]] }; window = Open(page);
            Check(!Directory.Exists(discarded), "Closing unsaved project leaked its cache");
            var projectPath = Path.Combine(directory, "resume.moxzk");
            var custom = recipe with { Read = StepPolicy.Review, ReadOverview = true };
            window.Document.UpdateWorkflow(custom);
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, custom));
            Check(window.AutomationRun!.Jobs.Single().State == WorkflowJobState.Review && window.Document.Pages[0].Regions[0].Source.Length == 0,
                "Read Review silently accepted source.");
            Frame(window.AutomationSurface, artifacts, "automation-read-review");
            window.AutomationSurface.ReviewBody.Children.OfType<TextBox>().Single().Text = "OWNER CORRECTION";
            // Saving also flushes drafts and moves the cache to the saved project identity.
            var temporary = Path.Combine(workflows, $"unsaved-{window.Document.DocumentId:N}");
            Check(File.Exists(Path.Combine(temporary, "run.json")), "Missing unsaved review draft");
            // Block only the destination checkpoint. A retry must still be able to
            // migrate the full edited draft from the original unsaved cache.
            using (var destination = new WorkflowCache(workflows, projectPath))
                UiPump.Wait(destination.PutAsync([17]));
            var blockedCheckpoint = Path.Combine(Directory.GetDirectories(workflows).Single(p => p != temporary), "run.json");
            Directory.CreateDirectory(blockedCheckpoint);
            UiPump.Wait(window.SaveProjectToAsync(projectPath));
            Check(File.Exists(Path.Combine(temporary, "run.json")) && File.Exists(Path.Combine(temporary, "save.pending")) &&
                window.AutomationDraftCache!.Unsaved,
                "Failed migration discarded the only review copy");
            Directory.Delete(blockedCheckpoint);
            UiPump.Wait(window.SaveProjectToAsync(projectPath)); readCount = handler.Reads;
            Check(!Directory.Exists(temporary), "Saved review left its temporary cache behind");
            UiPump.Wait(window.OpenProjectFromAsync(projectPath));
            Check(window.Document.Workflow == custom && handler.Reads == readCount && window.AutomationRun?.Jobs.Single().State == WorkflowJobState.Review,
                "Project recipe/draft did not survive Open, or Open sent a request.");
            Click(window, "ReportButton"); var review = window.AutomationSurface;
            Click(review, "AcceptDraftButton"); UiPump.Until(() => window.AutomationRun!.Jobs[0].State == WorkflowJobState.Applied);
            Check(window.Document.Pages[0].Regions[0].Source == "OWNER CORRECTION", "Reopened edited draft was not accepted.");
            window.Document.Undo(); Check(window.Document.Pages[0].Regions[0].Source.Length == 0, "Reopened source acceptance could not Undo.");

            // Nonempty text from the former cloud status still applies without a confidence note.
            handler.Unclear = true; window = Open(page);
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, recipe));
            Check(window.AutomationRun!.Complete && window.Document.Pages[0].Regions[0].Source == "HELLO" &&
                !window.AutomationRun.Notes.Any(n => n.RegionId == page.Regions[0].Id), "Legacy confidence status interrupted the run or produced a review note.");
            handler.Unclear = false; handler.Invalid = true; window = Open(page);
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, recipe));
            Check(window.AutomationRun!.Jobs[0].State == WorkflowJobState.Failed && window.AutomationRun.Notes.Any() && window.Document.Pages[0].Regions[0].Source.Length == 0, "Invalid response IDs were accepted or not reported for final review.");
            handler.Invalid = false; window.AutomationRun.RetryFailed(); UiPump.Wait(window.ContinueAutomationAsync());
            Check(window.Document.Pages[0].Regions[0].Source == "HELLO", "Explicit Retry failed to continue.");

            // Cancel a held request; late results cannot reach a changed source.
            window = Open(page); handler.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var pending = window.StartAutomationAsync(new HashSet<Guid> { page.Id }, recipe);
            UiPump.Until(() => window.AutomationRun?.Jobs[0].State == WorkflowJobState.Running);
            Click(window, "AppSettingsButton");
            UiPump.Until(() => window.SettingsSurface.FindControl<TextBlock>("WorkflowSize")!.Text != "กำลังคำนวณ…");
            Check(!window.SettingsSurface.FindControl<Button>("ClearWorkflowCache")!.IsEnabled &&
                !window.SettingsSurface.FindControl<Button>("DeleteGpu")!.IsEnabled, "A running workflow enabled cleanup.");
            Click(window, "CancelCloudSettingsButton");
            window.Document.SelectRegion(page.Regions[0].Id); window.Document.UpdateSource("MANUAL"); handler.Hold.SetResult();
            UiPump.Wait(pending); handler.Hold = null;
            Check(window.Document.Pages[0].Regions[0].Source == "MANUAL", "Late Google response overwrote a manual edit.");

            // Stage barriers run every Detect page before Read and capture later inputs.
            var ids = new[] { Guid.NewGuid(), Guid.NewGuid() }; var run = WorkflowRun.Create(Guid.NewGuid(), ids, preferences, new WorkflowRecipe());
            var visited = new List<WorkflowStep>();
            UiPump.Wait(WorkflowRunner.AdvanceAsync(run, (job, _) => { visited.Add(job.Step); job.State = WorkflowJobState.Review; return Task.FromResult(true); }, () => Task.CompletedTask, default));
            Check(visited.SequenceEqual(new[] { WorkflowStep.Detect, WorkflowStep.Detect }) && run.Next() is null, "Stage barrier bypassed Detect review.");
            foreach (var job in run.Jobs.Where(j => j.Step == WorkflowStep.Detect)) job.State = WorkflowJobState.Applied;
            Check(run.Next()?.Step == WorkflowStep.Read, "Stage barrier did not release Read.");
            var pagewise = WorkflowRun.Create(Guid.NewGuid(), ids, preferences, new WorkflowRecipe { Traversal = WorkflowTraversal.ByPage });
            pagewise.Jobs[0].State = WorkflowJobState.Review; Check(pagewise.Next() is null, "Page-wise traversal skipped review.");

            // Clean accepts more than the legacy 32-target cap and owns one page Undo.
            page = imported.Document with { Regions = [.. Enumerable.Range(0, 34).Select(i => new SourceRegion(Guid.NewGuid(), i % 20 * 50, i / 20 * 50, 40, 40))] };
            window = Open(page);
            window.AutomationPrepareOverride = async (job, current, token) =>
            {
                Check(job.Step == WorkflowStep.Clean, "Clean-only called another stage.");
                var cache = window.AutomationDraftCache!; var image = await cache.PutAsync(Png(40, 40), token); var mask = await cache.PutAsync(Enumerable.Repeat((byte)255, 1600).ToArray(), token);
                return new() { Clean = current.Regions.Select(r => new WorkflowCleanDraft(r, (int)r.X, (int)r.Y, 40, 40, image, mask, image, image, Guid.NewGuid())).ToArray() };
            };
            var cleanRecipe = WorkflowRecipe.DetectOnly with { Detect = StepPolicy.Skip, Clean = StepPolicy.Automatic };
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, cleanRecipe));
            Check(window.Document.Pages[0].Patches.Length == 34, "Clean workflow retained the 32-target queue cap.");
            window.Document.Undo(); Check(window.Document.Pages[0].Patches.IsEmpty, "Workflow Clean did not Undo atomically per page.");
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, cleanRecipe with { Clean = StepPolicy.Review }));
            Check(window.Document.Pages[0].Patches.IsEmpty, "Clean Review accepted its preview automatically.");
            Frame(window.AutomationSurface, artifacts, "automation-clean-review");
            Click(window.AutomationSurface, "AcceptDraftButton"); UiPump.Until(() => window.Document.Pages[0].Patches.Length == 34);
            window.Document.Undo(); Check(window.Document.Pages[0].Patches.IsEmpty, "Reviewed Clean acceptance lost page Undo.");
            window.AutomationPrepareOverride = null;

            page = imported.Document with { Texts = [new(Guid.NewGuid(), 20, 20, 150, 60, Text: "HELLO", FontSize: 100)] };
            window = Open(page);
            var fitRecipe = WorkflowRecipe.DetectOnly with { Detect = StepPolicy.Skip, Fit = StepPolicy.Review };
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, fitRecipe));
            Check(window.Document.Pages[0].Texts[0].FontSize == 100 && window.AutomationRun!.Jobs[0].State == WorkflowJobState.Review, "Fit Review changed lettering before acceptance.");
            Frame(window.AutomationSurface, artifacts, "automation-fit-review");
            Click(window.AutomationSurface, "AcceptDraftButton"); UiPump.Until(() => window.Document.Pages[0].Texts[0].FontSize < 100);
            window.Document.Undo(); Check(window.Document.Pages[0].Texts[0].FontSize == 100, "Fit acceptance lost Undo.");

            // Exercise the complete page-wise runner with controlled local processors;
            // Translate protocol, document commands, fitting and persistence remain real.
            page = imported.Document; window = Open(page);
            var second = page with { Id = Guid.NewGuid(), Name = "second.png" };
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(second))]);
            var order = new List<(Guid, WorkflowStep)>();
            window.AutomationPrepareOverride = async (job, current, token) =>
            {
                order.Add((current.Id, job.Step));
                var cache = window.AutomationDraftCache!;
                if (job.Step == WorkflowStep.Detect)
                    return new() { Boxes = [new(20, 20, 200, 100, 1)], Included = [true], Regions = [new(Guid.NewGuid(), 20, 20, 200, 100)] };
                var region = current.Regions.Single();
                var preview = await cache.PutAsync(Png(200, 100), token);
                if (job.Step == WorkflowStep.Read)
                    return new() { Readings = [new(new(window.Document.DocumentId, current.Id, region.Id, region.X, region.Y, region.Width, region.Height, region.Source), "HELLO", "readable", "en", preview)] };
                if (job.Step == WorkflowStep.Clean)
                {
                    var maskHash = await cache.PutAsync(Enumerable.Repeat((byte)255, 20000).ToArray(), token);
                    return new() { Clean = [new(region, 20, 20, 200, 100, preview, maskHash, preview, preview, Guid.NewGuid())] };
                }
                return await window.PrepareAutomationStepAsync(job, current, token);
            };
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id, second.Id }, WorkflowRecipe.FullAutomatic with { Traversal = WorkflowTraversal.ByPage }));
            Check(order.SequenceEqual(new[] { page.Id, second.Id }.SelectMany(id => Enum.GetValues<WorkflowStep>().Select(step => (id, step)))) &&
                window.Document.Pages.All(p => p.Regions.Single().Source == "HELLO" && p.Texts.Single().Text == "สวัสดี" && p.Patches.Length == 1) && window.AutomationRun!.Complete,
                "Full automatic pipeline stopped for review, omitted a stage or lost page ownership.");
            var fullProject = Path.Combine(directory, "full-auto.moxzk"); UiPump.Wait(window.SaveProjectToAsync(fullProject));
            var restored = UiPump.Wait(ProjectFile.LoadAsync(fullProject)); Check(restored.Pages.All(p => p.Patches.Length == 1 && p.Texts.Length == 1), "Full automatic accepted work did not persist.");

            // Detect-only processes the whole scope, then stops. Owner geometry is
            // captured by the following Read step rather than by the original run.
            page = imported.Document; window = Open(page);
            window.AutomationPrepareOverride = (job, current, token) => Task.FromResult<WorkflowPayload?>(new() { Boxes = [new(10, 10, 100, 80, 1)], Included = [true], Regions = [new(Guid.NewGuid(), 10, 10, 100, 80)] });
            var beforeRead = handler.Reads; var beforeTranslate = handler.Translations;
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, WorkflowRecipe.DetectOnly));
            Check(handler.Reads == beforeRead && handler.Translations == beforeTranslate && window.Document.Pages[0].Regions.IsEmpty, "Detect-only invoked cloud work or accepted without review.");
            Click(window.AutomationSurface, "AcceptDraftButton"); UiPump.Until(() => window.Document.Pages[0].Regions.Length == 1);
            var moved = window.Document.Pages[0].Regions[0] with { X = 180, Width = 160 }; window.Document.SelectRegion(moved.Id); window.Document.UpdateRegion(moved); window.Document.EndEdit();
            window.AutomationPrepareOverride = null;
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, recipe with { Read = StepPolicy.Review }));
            var draft = window.AutomationDraftCache!.ReadPayload(window.AutomationRun!.Jobs[0].DraftHash);
            Check(draft.Readings[0].Target.X == 180 && draft.Readings[0].Target.Width == 160, "Read reused geometry captured before owner corrections.");

            // Recipe is a document edit, independent of application preferences.
            var previousRecipe = window.Document.Workflow; window.Document.UpdateWorkflow(custom);
            window.Document.Undo(); Check(window.Document.Workflow == previousRecipe, "Recipe Undo failed.");
            window.Document.Redo(); Check(window.Document.Workflow == custom, "Recipe Redo failed.");

            page = imported.Document with { Regions = [.. Enumerable.Range(0, 65).Select(i => new SourceRegion(Guid.NewGuid(), i % 20 * 50, i / 20 * 50, 40, 40, "SOURCE " + i))] };
            window = Open(page); handler.OmitMemoryAt = handler.Translations + 1;
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, WorkflowRecipe.TranslateOnly with { Fit = StepPolicy.Skip }));
            Check(window.Document.Pages[0].Texts.Length == 65 && window.Document.Story.Memories.Single().Summary.StartsWith("อ้างอิงต้นฉบับ", StringComparison.Ordinal),
                "A missing chunk summary was accepted as complete page memory.");
            handler.OmitMemoryAt = 0;

            var independent = Enumerable.Range(1, 3).Select(i => imported.Document with
            {
                Id = Guid.NewGuid(), Regions = [new(Guid.NewGuid(), 180, 10, 160, 80, "Source " + i)]
            }).ToArray();
            window = Open(independent[0]);
            window.Document.LoadProject([.. independent], new StoryContext { Accumulate = false });
            var beforeBatch = handler.Translations;
            UiPump.Wait(window.StartAutomationAsync(independent.Select(p => p.Id).ToHashSet(),
                WorkflowRecipe.TranslateOnly with { Fit = StepPolicy.Skip, Images = ImageInputMode.None }));
            Check(handler.Translations == beforeBatch + 1 &&
                window.Document.Pages.Select(p => p.Texts.Single().Text).SequenceEqual(["ชุด 1", "ชุด 2", "ชุด 3"]),
                "Independent text pages must share one request and map reversed replies by page ID.");
            window.Document.Undo();
            Check(window.Document.Pages[2].Texts.IsEmpty && !window.Document.Pages[1].Texts.IsEmpty, "Batch Undo must be per page.");

            // Independent translation image control preserves accepted source.
            page = imported.Document with { Regions = [new(Guid.NewGuid(), 180, 10, 160, 80, "Accepted source")] }; window = Open(page);
            var translate = WorkflowRecipe.TranslateOnly with { Images = ImageInputMode.Page, Fit = StepPolicy.Skip };
            var imagesBefore = handler.Images; UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, translate));
            Check(window.Document.Pages[0].Regions[0].Source == "Accepted source" && window.Document.Pages[0].Texts[0].Text == "สวัสดี" && handler.Images == imagesBefore + 1,
                "Full-page translation changed accepted source or sent the wrong number of images.");
            using (var request = JsonDocument.Parse(handler.LastTranslation))
            {
                var parts = request.RootElement.GetProperty("input").EnumerateArray().ToArray();
                var image = parts.Single(p => p.GetProperty("type").GetString() == "image");
                var shortId = CloudFixture.Frames(handler.LastTranslation).Single().GetProperty("id").GetString()!;
                using var decoded = SkiaSharp.SKBitmap.Decode(image.GetProperty("data").GetBytesFromBase64());
                Check(image.GetProperty("mime_type").GetString() == "image/jpeg" &&
                    decoded is not null && Math.Max(decoded.Width, decoded.Height) <= GoogleImageInput.TranslationPageMaxDimension &&
                    parts.Any(p => p.TryGetProperty("text", out var text) && text.GetString()!.StartsWith("Text block positions", StringComparison.Ordinal)
                        && text.GetString()!.Contains($"\"id\":\"{shortId}\"", StringComparison.Ordinal)),
                    "Translation did not send compressed full-page JPEG (<=1024px) and matching short-id block position.");
            }
            window = Open(page);
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, translate with { Images = ImageInputMode.Crops }));
            using (var request = JsonDocument.Parse(handler.LastTranslation))
                Check(request.RootElement.GetProperty("input").ValueKind == JsonValueKind.String,
                    "An old crops-only preference enabled a full-page upload.");

            var originalVisual = UiPump.Wait(GoogleImageInput.PrepareAsync(page, page.Regions, false, 8));
            var composedPage = page with { Patches = [new(Guid.NewGuid(), 0, 0, 40, 40, Png(40, 40))], Texts = [new(Guid.NewGuid(), 0, 0, 100, 100, Text: "OVERLAY")] };
            var afterVisual = UiPump.Wait(GoogleImageInput.PrepareAsync(composedPage, page.Regions, false, 8));
            Check(originalVisual.Parts[0].Png.SequenceEqual(afterVisual.Parts[0].Png), "Google image preparation consumed Clean/lettering instead of original artwork.");
            var coverage = UiPump.Wait(cloud.CheckCoverageAsync("isolated-automation-secret", preferences.EffectiveReadingModel, page, page.Regions.ToArray(), originalVisual, "low", TimeSpan.FromSeconds(30), default));
            Check(coverage.CandidateIds.SequenceEqual(page.Regions.Select(r => r.Id)) && coverage.Unlocated.Length == 1, "Coverage suggestions lost stable candidate IDs or manual-region notes.");
            handler.Invalid = true;
            try { UiPump.Wait(cloud.CheckCoverageAsync("isolated-automation-secret", preferences.EffectiveReadingModel, page, page.Regions.ToArray(), originalVisual, "low", TimeSpan.FromSeconds(30), default)); throw new InvalidOperationException("Invented coverage ID accepted."); }
            catch (TranslationException) { }
            handler.Invalid = false;

            // A damaged cache cannot replace accepted document content.
            using var cacheProbe = new WorkflowCache(Path.Combine(directory, "cache-probe"), projectPath);
            var hash = UiPump.Wait(cacheProbe.PutAsync(new byte[] { 1, 2, 3 }));
            var blob = Directory.EnumerateFiles(Path.Combine(directory, "cache-probe"), hash + ".blob", SearchOption.AllDirectories).Single();
            File.WriteAllBytes(blob, [9, 8, 7]);
            try { cacheProbe.Read(hash); throw new InvalidOperationException("Corrupted draft blob accepted."); }
            catch (InvalidDataException) { }

            Click(window, "AppSettingsButton");
            var settingsWindow = window.SettingsSurface;
            settingsWindow.Width = settingsWindow.MinWidth;
            settingsWindow.Height = settingsWindow.MinHeight;
            Dispatcher.UIThread.RunJobs();
            Frame(settingsWindow, artifacts, "settings-google");
            var categories = settingsWindow.FindControl<ListBox>("Categories")!;
            var saveSettings = window.FindControl<Button>("SaveCloudSettingsButton")!;
            void CheckSettingsBounds(Control control)
            {
                settingsWindow.UpdateLayout();
                var bottom = control.TranslatePoint(new Point(0, control.Bounds.Height), settingsWindow);
                Check(control.IsEffectivelyVisible && bottom is { } point && point.Y <= saveSettings.TranslatePoint(default, settingsWindow)!.Value.Y,
                    $"Settings control does not fit above the footer: {control.Name}.");
            }
            categories.SelectedIndex = Moxzk.Desktop.Views.SettingsWindow.McpCategoryIndex;
            CheckSettingsBounds(settingsWindow.FindControl<Control>("CopyMcpConfigButton")!);
            Frame(settingsWindow, artifacts, "settings-mcp");
            var lastControls = new[] { "RequestTimeout", "TranslationImagesInput", "InstallAutoOcr", "GpuDriver", "OpenStorage" };
            for (var index = 0; index < lastControls.Length; index++)
            {
                var categoryIndex = Moxzk.Desktop.Views.SettingsWindow.WorkflowCategoryIndex + index;
                categories.SelectedIndex = categoryIndex;
                CheckSettingsBounds(settingsWindow.FindControl<Control>(lastControls[index])!);
                Frame(settingsWindow, artifacts, "settings-" + categoryIndex);
            }
            categories.SelectedIndex = Moxzk.Desktop.Views.SettingsWindow.ImagesCategoryIndex;
            var advancedImages = settingsWindow.FindControl<Button>("ImagesAdvanced")!;
            settingsWindow.UpdateLayout();
            var imagesBounds = advancedImages.Bounds;
            Click(settingsWindow, "ImagesAdvanced");
            CheckSettingsBounds(settingsWindow.FindControl<Button>("TestImageButton")!);
            Check(advancedImages.Bounds == imagesBounds, "The Image settings Advanced button changed size.");
            Click(settingsWindow, "ImagesAdvanced");
            CheckSettingsBounds(settingsWindow.FindControl<ComboBox>("TranslationImagesInput")!);
            window.SettingsSurface.FindControl<NumericUpDown>("RequestTimeout")!.Value = 450;
            Click(window, "CancelCloudSettingsButton"); Check(store.LoadApplication().RequestTimeoutSeconds == 300, "Settings Cancel saved draft values.");
            Click(window, "AppSettingsButton"); window.SettingsSurface.FindControl<NumericUpDown>("RequestTimeout")!.Value = 450;
            var readingThinking = window.SettingsSurface.FindControl<ComboBox>("ReadingThinkingInput")!;
            var readingChoice = readingThinking.Items.OfType<ThinkingChoice>().Single(choice => choice.Level == "medium");
            Check(readingChoice.ToString() == "ปานกลาง", "The reading model exposed a raw thinking code in Settings.");
            readingThinking.SelectedItem = readingChoice;
            window.SettingsSurface.FindControl<ToggleSwitch>("ReadOverviewInput")!.IsChecked = true;
            window.SettingsSurface.FindControl<ComboBox>("TranslationImagesInput")!.SelectedIndex = 0;
            Click(window, "SaveCloudSettingsButton"); UiPump.Until(() => !window.SettingsSurface.IsVisible);
            Check(store.LoadApplication().RequestTimeoutSeconds == 450 && store.LoadApplication().Workflow.ReadOverview && store.LoadApplication().Workflow.Images == ImageInputMode.None &&
                store.LoadApplication().ReadingThinking == "medium" &&
                !File.ReadAllText(store.SettingsPath).Contains("isolated-automation-secret"), "Settings Save failed, coupled Read/Translate images or persisted key in JSON.");
            Check(WorkflowWindow.DisplayMessage("งานเดิมยังอยู่ / Existing work retained") == "งานเดิมยังอยู่" &&
                WorkflowWindow.DisplayMessage(WorkflowRun.NoInputError) == "ไม่มีข้อมูลให้ทำขั้นนี้ หรือขั้นนี้เสร็จแล้ว" &&
                WorkflowWindow.ReadingStatus("empty") == "ไม่พบข้อความ" &&
                WorkflowWindow.ReadingLanguage("Latin · Auto") == "อักษรละติน · ตรวจอัตโนมัติ",
                "Workflow reports exposed bilingual copy or internal status labels.");
            Console.WriteLine("PASS: configurable automation, 300 Google Read targets, full five-stage page-wise pipeline, corrected Detect geometry, strict/coverage IDs, review/auto, late response, 34 Clean targets, page Undo, recipe/cache reopen/corruption, original image translation and Settings Save/Cancel.");
        }
        finally
        {
            if (window is not null) { window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); UiPump.Until(() => !window.IsVisible); }
            store.DeleteKey(); Directory.Delete(directory, true);
        }
    }

    public static void HardTestSample(string directory)
    {
        var files = HardTestFixtures.Sample();
        Check(files.All(File.Exists) && File.Exists(Moxzk.Desktop.Detection.LocalDetection.ModelPath), "Hard-test fixtures or detector model missing.");
        var settings = Path.Combine(directory, "isolated-settings"); Directory.CreateDirectory(settings);
        using var handler = new Handler(); using var http = new HttpClient(handler);
        var window = new MainWindow(new TranslationSettingsStore(settings), new GoogleApiClient(http)); window.Show();
        try
        {
            foreach (var file in files)
            { using var stream = File.OpenRead(file); window.AddImages([UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(file), stream))]); }
            UiPump.Wait(window.StartAutomationAsync(window.Document.Pages.Select(p => p.Id).ToHashSet(), WorkflowRecipe.DetectOnly));
            var run = window.AutomationRun!;
            Check(run.Jobs.Count == 4 && run.Jobs.All(j => j.State is WorkflowJobState.Review or WorkflowJobState.Skipped) &&
                handler.Reads == 0 && handler.Translations == 0 && window.Document.Pages.All(p => p.Regions.IsEmpty && p.Texts.IsEmpty && p.Patches.IsEmpty),
                "Real chapter detection crossed the review boundary or touched accepted content.");
            Frame(window.AutomationSurface, directory, "hard-test-detect-review");
            foreach (var job in run.Jobs) Console.WriteLine($"Hard test · {window.Document.Pages.Single(p => p.Id == job.PageId).Name}: {job.State}, {job.DraftHash.Length switch { 0 => 0, _ => window.AutomationDraftCache!.ReadPayload(job.DraftHash).Boxes.Length }} detector candidates (not a precision/recall score).");
            var project = Path.Combine(directory, "chapter.moxzk"); UiPump.Wait(window.SaveProjectToAsync(project)); UiPump.Wait(window.OpenProjectFromAsync(project));
            Check(window.AutomationRun?.Jobs.Count == 4 && handler.Reads == 0 && handler.Translations == 0, "Four-page Detect drafts did not reopen without cloud work.");
            Console.WriteLine("PASS: four real hard-test sample pages detected to local drafts; zero OCR/Translate/Clean, no acceptance, cached chapter reopened without requests.");
        }
        finally { window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); UiPump.Until(() => !window.IsVisible); }
    }
}

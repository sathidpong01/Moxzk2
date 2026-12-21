using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Mcp;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Views;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static partial class McpChecks
{
    private static void VerifyAssistantBoundaries(string directory, string? artifacts)
    {
        int checks = 0;
        void Expect(bool value, string name)
        {
            Check(value, $"Assistant boundary: {name}");
            checks++;
        }
        var page = CreateFixturePage("target.png", new SourceRegion(Guid.NewGuid(), 50, 60, 200, 100, "Hello"));
        var other = CreateFixturePage("other.png");
        var doc = Guid.NewGuid();
        foreach (var policy in Enum.GetValues<StepPolicy>())
        {
            var recipe = new WorkflowRecipe { Detect = policy, Read = policy, Translate = policy, Clean = policy, Fit = policy, Reader = ReadingEngine.Google };
            var plan = new AssistantRunPlan(doc, recipe, [other]);
            foreach (var step in Enum.GetValues<WorkflowStep>())
                Expect(plan.Allows(other, step) == (policy == StepPolicy.Automatic ||
                    step == WorkflowStep.Translate && policy == StepPolicy.Review), $"{policy} {step}");
            var local = AssistantRunPlan.LocalPrep(recipe);
            Expect(local.Reader == ReadingEngine.Local && recipe.Reader == ReadingEngine.Google, $"local only {policy}");
            Expect(local.Detect == policy && local.Read == policy, $"prep policy {policy}");
            Expect(local is { Translate: StepPolicy.Skip, Clean: StepPolicy.Skip, Fit: StepPolicy.Skip }, $"prep scope {policy}");
        }
        var current = new AssistantRunPlan(doc, new(), [page]);
        Expect(!current.Current(other), "outside");
        Expect(!current.Current(page with { Id = Guid.NewGuid() }), "same-name reimport");
        Expect(!current.Current(page with { Texts = [new(Guid.NewGuid(), 0, 0, 50, 50)] }), "manual edit");
        Expect(!current.Allows(page, WorkflowStep.Clean), "unfinished translation");
        Expect(!current.Allows(page, WorkflowStep.Fit), "unfinished fit");
        current.Advance(page, WorkflowStep.Read);
        Expect(!current.Allows(page, WorkflowStep.Read), "no repeated OCR");
        Expect(current.Allows(page, WorkflowStep.Translate), "translation remains");
        Expect(current.Id != new AssistantRunPlan(doc, new(), [page]).Id, "separate run identity");

        var work = Path.Combine(directory, "fake CLI");
        Directory.CreateDirectory(work);
        Directory.CreateDirectory(AssistantCliLauncher.TempDirectory);
        foreach (var exit in new[] { 0, 1 })
        {
            var run = new AssistantRunPlan(doc, new(), [page]);
            var session = new AssistantSession(run, false);
            var state = AssistantSession.StatePath(run.Id);
            var fake = Path.Combine(work, "fake.ps1");
            var calls = Path.Combine(work, run.Id + ".txt");
            File.WriteAllText(fake, $"Add-Content -LiteralPath (Join-Path $PSScriptRoot '{run.Id}.txt') -Value $env:MOXZK_ASSISTANT_RUN\nexit {exit}");
            var files = AssistantCliLauncher.WriteLaunchFiles(new("ทดสอบ", fake, work, "test", "medium", false, "test", run.Id), work);
            try
            {
                Expect(session.Poll(), "waiting for shell");
                File.WriteAllText(state, Environment.ProcessId.ToString());
                Expect(session.Poll(), "shell active");
                using var process = Process.Start(new ProcessStartInfo("powershell.exe")
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    ArgumentList = { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", files.ScriptPath }
                })!;
                Expect(process.WaitForExit(15000), "mock CLI exited");
                Expect(File.ReadAllLines(calls).SequenceEqual([run.Id.ToString()]), "run id, exactly one call");
                Expect(!session.Poll() && session.Failed == (exit != 0), $"CLI result {exit}");
                Expect(!File.Exists(files.PromptPath), "prompt removed");
            }
            finally { File.Delete(state); }
        }

        // Terminal closed via X after shell started (PID exited without writing done/failed): ClosedByUser, not Failed.
        {
            var closedRun = new AssistantRunPlan(doc, new(), [page]);
            var closedSession = new AssistantSession(closedRun, false) { Connected = true };
            var closedState = AssistantSession.StatePath(closedRun.Id);
            try
            {
                using var shortProc = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0")
                {
                    UseShellExecute = false, CreateNoWindow = true
                })!;
                shortProc.WaitForExit(5000);
                File.WriteAllText(closedState, shortProc.Id.ToString());
                Expect(!closedSession.Poll() && !closedSession.Failed && closedSession.ClosedByUser, "terminal closed by user");
            }
            finally { if (File.Exists(closedState)) File.Delete(closedState); }
        }

        var store = new TranslationSettingsStore(Path.Combine(directory, "scope-settings"));
        UiPump.Wait(store.SaveApplicationAsync(new AppPreferences { McpEnabled = true, GoogleApiEnabled = false }, null));
        using var http = new HttpClient(new NoCloudHandler());
        var window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(directory, "scope-recovery"));
        window.Show();
        try
        {
            var recipe = new WorkflowRecipe { Detect = StepPolicy.Skip, Read = StepPolicy.Skip, Translate = StepPolicy.Review,
                Clean = StepPolicy.Skip, Fit = StepPolicy.Skip, Reader = ReadingEngine.Google };
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page)), UiPump.Wait(ImageImport.DecodeAsync(other))]);
            window.Document.UpdateWorkflow(recipe);
            var primary = window.FindControl<Button>("GuidedPrimary")!;
            foreach (var (width, height) in new[] { (1920, 1080), (1100, 650) })
            {
                window.Width = width;
                window.Height = height;
                Dispatcher.UIThread.RunJobs();
                Expect(primary.IsEffectivelyVisible && primary.Bounds.Width > 0 && primary.Content is "เริ่มแปลด้วยผู้ช่วย 1 หน้า", $"primary {width}");
                SaveWindowFrame(window, artifacts, $"assistant-{width}");
            }
            var prompt = window.BuildFallbackAntigravityPrompt();
            Expect(prompt.Contains(page.Id.ToString()) && !prompt.Contains(other.Id.ToString()), "pending page only");
            foreach (var word in new[] { "detect", "ocr", "clean", "fit" })
                Expect(!prompt.Contains("run_local_step " + word), $"prompt skips {word}");
            window.LocateAssistantCliOverride = () => "mock";
            var delay = new TaskCompletionSource<(bool, string, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken preparation = default;
            window.PrepareAssistantEnvOverride = token => { preparation = token; return delay.Task; };
            int launches = 0;
            window.LaunchAssistantOverride = _ => { launches++; return Process.GetCurrentProcess(); };
            Click(primary);
            Expect(preparation.CanBeCanceled, "preparation cancellable");
            window.Document.LoadProject([page, other], workflow: recipe);
            Expect(preparation.IsCancellationRequested, "project change cancels");
            delay.SetResult((true, "", null));
            UiPump.Until(() => primary.IsEnabled);
            Expect(launches == 0, "stale launch blocked");
            window.PrepareAssistantEnvOverride = _ => Task.FromResult<(bool, string, string?)>((true, "", null));
            Click(primary);
            UiPump.Until(() => window.HasActiveAssistantSession);
            var id = window.AssistantPlan!.Id;
            var documentId = window.Document.DocumentId;
            using var proxy = new McpStdioClient(Environment.GetEnvironmentVariable("MOXZK_MCP_REGISTRY_DIR")!, assistantRun: id);
            proxy.Request("initialize", new JsonObject { ["protocolVersion"] = "2024-11-05", ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "assistant-test", ["version"] = "1.0" } });
            proxy.Notify("notifications/initialized");
            var overview = proxy.CallTool("get_project_overview", new JsonObject { ["documentId"] = documentId.ToString() });
            Expect(!overview.IsError && overview.Json!["pages"]!.AsArray().Count == 1, "scoped proxy handshake " + overview.Text);
            McpWireResponse Send(string action, object args, Guid? run) =>
                UiPump.Wait(window.ActiveMcpBridge!.HandleAsync(new(action, JsonSerializer.SerializeToElement(args), run)));
            Expect(!Send(McpActions.GetProjectOverview, new { documentId }, Guid.NewGuid()).Ok, "obsolete session");
            Expect(!Send(McpActions.GetProjectOverview, new { documentId }, null).Ok, "unbound session");
            Expect(!Send(McpActions.GetPageTranslationPacket, new { documentId, pageId = other.Id }, id).Ok, "out of scope packet");
            Expect(!Send(McpActions.GetPageTranslationPacket, new { documentId, pageIndex = 2 }, id).Ok, "out of scope index");
            Expect(!Send(McpActions.RunLocalStep, new { documentId, scope = "all", step = "detect" }, id).Ok, "no all scope");
            Expect(!Send(McpActions.RunLocalStep, new { documentId, pageIds = new[] { page.Id }, step = "ocr" }, id).Ok, "no skipped OCR");
            Expect(!Send(McpActions.GetPageTranslationPacket, new { documentId, pageId = page.Id, replaceExisting = true }, id).Ok, "no overwrite");
            var reply = Send(McpActions.ApplyPageTranslation, new
            {
                documentId, pageId = page.Id, sourceStamp = PageTranslation.SourceStamp(page),
                translations = new[] { new { id = page.Regions[0].Id, text = "สวัสดี" } }
            }, id);
            Expect(reply.Ok, "stage draft " + reply.Error);
            Expect(window.Document.Pages[0].Texts.IsEmpty, "no automatic apply");
            Expect(window.AutomationRun?.Jobs.Single().State == WorkflowJobState.Review, "review on Canvas");
            UiPump.Until(() => primary.IsEnabled);
            Click(primary);
            UiPump.Until(() => !window.Document.Pages[0].Texts.IsEmpty);
            Expect(window.Document.Pages[0].Texts.Single().Text == "สวัสดี", "confirm draft");
            UiPump.Until(() => window.AutomationRun!.Complete);
            window.Document.Undo();
            Expect(window.Document.Pages[0].Texts.IsEmpty, "undo");
            ClickMenuItem(window.FindControl<MenuItem>("AssistantDisconnectItem")!);
            Expect(!window.HasActiveAssistantSession, "disconnect");
            Expect(!Send(McpActions.GetProjectOverview, new { documentId }, id).Ok, "retired run");
            window.Document.UpdateWorkflow(recipe with { Read = StepPolicy.Automatic, Detect = StepPolicy.Automatic });
            var googleToggle = window.FindControl<ToggleButton>("GoogleApiToggleButton")!;
            googleToggle.IsChecked = true;
            Click(googleToggle);
            UiPump.Until(() => window.IsGoogleApiEnabled);
            var previous = window.AutomationRun;
            window.AutomationPrepareOverride = (_, _, _) => Task.FromResult<WorkflowPayload?>(null);
            var prepItem = window.FindControl<MenuItem>("AssistantPrepLocalItem")!;
            UiPump.Until(() => prepItem.IsEnabled);
            ClickMenuItem(prepItem);
            UiPump.Until(() => window.AutomationRun != previous && window.AutomationRun is { Complete: true });
            Expect(window.AutomationRun!.Recipe.Reader == ReadingEngine.Local, "menu forces local OCR even with API enabled");
            Expect(window.AutomationRun.Pages.SequenceEqual([other.Id]), "prep skips completed sources");
            Expect(window.Document.Workflow!.Reader == ReadingEngine.Google, "preserve configured reader");
            Expect(!window.SettingsSurface.IsVisible && launches == 1, "no key prompt or CLI during preparation");

            // Regression: delete_region + preserve_artwork advance AssistantRunPlan so subsequent apply_page_translation succeeds,
            // and HasPendingAssistantWork respects Skip policies for Detect/Read.
            var dupRegion = new SourceRegion(Guid.NewGuid(), 10, 10, 80, 40, "DUP") { Kind = TextRegionKind.FreeText };
            var sfxRegion = new SourceRegion(Guid.NewGuid(), 10, 80, 80, 40, "SFX") { Kind = TextRegionKind.FreeText };
            var mainRegion = new SourceRegion(Guid.NewGuid(), 120, 120, 200, 100, "Hello") { Kind = TextRegionKind.Balloon };
            var cleanPage = CreateFixturePage("delete-advance.png", dupRegion, sfxRegion, mainRegion);
            var emptySkippedPage = CreateFixturePage("empty-skip.png");
            var autoRecipe = new WorkflowRecipe { Detect = StepPolicy.Automatic, Read = StepPolicy.Automatic, Translate = StepPolicy.Automatic, Clean = StepPolicy.Skip, Fit = StepPolicy.Skip };
            window.Document.LoadProject([cleanPage, emptySkippedPage], workflow: autoRecipe);
            googleToggle.IsChecked = false;
            Click(googleToggle);
            UiPump.Until(() => !window.IsGoogleApiEnabled);
            UiPump.Until(() => primary.IsEnabled);
            Click(primary);
            UiPump.Until(() => window.HasActiveAssistantSession);
            var delRunId = window.AssistantPlan!.Id;
            var delDocId = window.Document.DocumentId;
            var delRes = Send(McpActions.DeleteRegion, new { documentId = delDocId, pageId = cleanPage.Id, regionId = dupRegion.Id, expectedSource = "DUP" }, delRunId);
            Expect(delRes.Ok, "delete_region succeeds " + delRes.Error);
            var presRes = Send(McpActions.PreserveArtwork, new { documentId = delDocId, pageId = cleanPage.Id, regionId = sfxRegion.Id, expectedSource = "SFX" }, delRunId);
            Expect(presRes.Ok, "preserve_artwork succeeds after delete_region " + presRes.Error);
            var afterDelPage = window.Document.Pages.Single(p => p.Id == cleanPage.Id);
            var applyAfterDel = Send(McpActions.ApplyPageTranslation, new
            {
                documentId = delDocId, pageId = cleanPage.Id, sourceStamp = PageTranslation.SourceStamp(afterDelPage),
                translations = new[] { new { id = mainRegion.Id, text = "หวัดดี" } }
            }, delRunId);
            Expect(applyAfterDel.Ok, "apply_page_translation succeeds after delete_region/preserve_artwork " + applyAfterDel.Error);

            var skipDetectPlan = new AssistantRunPlan(delDocId,
                autoRecipe with { Detect = StepPolicy.Skip, Read = StepPolicy.Skip },
                [afterDelPage, emptySkippedPage]);
            Expect(!window.HasPendingAssistantWork(skipDetectPlan), "HasPendingAssistantWork respects Detect=Skip and Read=Skip");

            ClickMenuItem(window.FindControl<MenuItem>("AssistantDisconnectItem")!);
            Expect(!window.HasActiveAssistantSession, "disconnect after delete regression");
            Console.WriteLine($"PASS: {checks} assistant boundary checks.");
        }
        finally
        {
            window.Document.MarkSaved(window.Document.CaptureSnapshot());
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}

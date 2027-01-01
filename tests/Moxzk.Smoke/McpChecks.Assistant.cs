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
using Moxzk.Desktop.Controls;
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
    public static void RunAssistantInProcess(string artifacts)
    {
        Directory.CreateDirectory(artifacts);
        using (var registry = new McpWindowRegistry())
        {
            using var cancel = new CancellationTokenSource();
            var previous = registry.PublishAsync(Guid.NewGuid(), "first", null, 1, cancel.Token);
            cancel.Cancel();
            var latest = Guid.NewGuid();
            UiPump.Wait(Task.WhenAll(previous, registry.PublishAsync(latest, "latest", null, 2)));
            var record = Directory.GetFiles(McpProtocol.RegistryDirectory, $"*-{registry.WindowId}.json").Single();
            Check(File.ReadAllText(record).Contains(latest.ToString()), "Cancelled publish suppressed later snapshot");
        }
        CheckMcpLayoutAndClean(artifacts);
        VerifyAssistantBoundaries(Directory.CreateDirectory(Path.Combine(artifacts, Guid.NewGuid().ToString("N"))).FullName,
            artifacts, testProxy: false);
        Console.WriteLine("PASS: in-process assistant scope, recovery, edit protection, Polish and review progress.");
    }

    private static void VerifyAssistantBoundaries(string directory, string? artifacts, bool testProxy = true)
    {
        int checks = 0;
        void Expect(bool value, string name)
        {
            Check(value, $"Assistant boundary: {name}");
            checks++;
        }
        var page = CreateFixturePage("target.png", new SourceRegion(Guid.NewGuid(), 50, 60, 200, 100, "Hello"),
            new SourceRegion(Guid.NewGuid(), 50, 180, 200, 100, "Bye"));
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
                    ArgumentList = { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", files.ScriptPath }
                })!;
                // Allow the same cold-start window as AssistantSession on a busy Windows runner.
                if (!process.WaitForExit(TimeSpan.FromSeconds(45)))
                {
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit();
                    throw new TimeoutException($"Mock CLI (exit {exit}) exceeded 45s. Called: {File.Exists(calls)}, prompt removed: {!File.Exists(files.PromptPath)}.");
                }
                Expect(process.ExitCode == 0, $"launcher PowerShell exit code {process.ExitCode}");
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
            var assistantMenuBtn = window.FindControl<Button>("GuidedAssistantMenuButton")!;
            var guidedOptionsBtn = window.FindControl<Button>("GuidedOptions")!;
            var canvasZone = window.FindControl<Border>("CanvasZone")!;
            var undoGroup = window.FindControl<Border>("UndoGroup")!;
            var docIdentity = window.FindControl<TextBlock>("DocumentIdentity")!;
            var mcpTitleToggle = window.FindControl<ToggleButton>("McpToggleButton")!;
            var googleTitleToggle = window.FindControl<ToggleButton>("GoogleApiToggleButton")!;
            var appSettingsBtn = window.FindControl<Button>("AppSettingsButton")!;
            var closeWinBtn = window.FindControl<Button>("CloseWindowButton")!;
            var savedIdentity = docIdentity.Text;
            docIdentity.Text = "ตอนที่ 128 การเดินทางของนักพากย์และผู้ช่วยแปลมังงะฉบับสมบูรณ์ชื่อไฟล์ยาวมากเพื่อทดสอบการตัดคำ";
            foreach (var (width, height) in new[] { (1920, 1080), (1100, 650), (1000, 560) })
            {
                window.Width = width;
                window.Height = height;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Expect(primary.IsEffectivelyVisible && primary.Bounds.Width > 0 && primary.Content is "แปลด้วยผู้ช่วย 1 หน้า", $"primary {width}");
                foreach (var toolbarCtrl in new Control[] { primary, assistantMenuBtn, guidedOptionsBtn })
                {
                    var pos = toolbarCtrl.TranslatePoint(default, canvasZone);
                    Expect(toolbarCtrl.IsEffectivelyVisible &&
                           toolbarCtrl.Bounds.Width > 0 &&
                           pos is { } p &&
                           p.X >= -0.5 &&
                           p.X + toolbarCtrl.Bounds.Width <= canvasZone.Bounds.Width + 0.5 &&
                           p.Y >= -0.5 &&
                           p.Y + toolbarCtrl.Bounds.Height <= canvasZone.Bounds.Height + 0.5,
                        $"toolbar control '{toolbarCtrl.Name}' fits inside CanvasZone at {width}x{height} (pos={pos}, w={toolbarCtrl.Bounds.Width}, zoneW={canvasZone.Bounds.Width})");
                }
                var titleBarLeft = window.FindControl<StackPanel>("TitleBarLeft")!;
                var titleBarRight = window.FindControl<StackPanel>("TitleBarRight")!;
                var leftEnd = titleBarLeft.TranslatePoint(new Point(titleBarLeft.Bounds.Width, 0), window);
                var docLeft = docIdentity.TranslatePoint(default, window);
                var docRight = docIdentity.TranslatePoint(new Point(docIdentity.Bounds.Width, 0), window);
                var rightStart = titleBarRight.TranslatePoint(default, window);
                var closeRight = closeWinBtn.TranslatePoint(new Point(closeWinBtn.Bounds.Width, 0), window);
                Expect(undoGroup.Bounds.Width > 0 &&
                       docIdentity.Bounds.Width > 0 &&
                       mcpTitleToggle.Bounds.Width > 0 &&
                       googleTitleToggle.Bounds.Width > 0 &&
                       appSettingsBtn.Bounds.Width > 0 &&
                       closeWinBtn.Bounds.Width > 0 &&
                       leftEnd is { } le && docLeft is { } dl && docRight is { } dr && rightStart is { } rs &&
                       le.X <= dl.X + 0.5 && dr.X <= rs.X + 0.5 &&
                       closeRight is { } cr && cr.X <= window.ClientSize.Width + 0.5,
                    $"title bar controls non-overlapping and within window at {width}x{height}");
                SaveWindowFrame(window, artifacts, $"assistant-{width}");
            }
            docIdentity.Text = savedIdentity;

            // WorkflowWindow MinWidth x MinHeight check for 'กลับไปขั้นตอน' toggle button non-clipping.
            var wfWin = new WorkflowWindow { Width = 850, Height = 560 };
            try
            {
                wfWin.ShowSetup([new(page.Id, "หน้า 1 · target.png")], new HashSet<Guid> { page.Id }, recipe, choosingPages: false, replace: false, compare: false);
                wfWin.Show();
                Dispatcher.UIThread.RunJobs();
                var editProcBtn = wfWin.FindControl<Button>("EditProcessingOptions")!;
                Click(editProcBtn);
                wfWin.UpdateLayout();
                var procPos = editProcBtn.TranslatePoint(default, wfWin);
                Expect(Equals(editProcBtn.Content, "กลับไปขั้นตอน") &&
                       editProcBtn.Bounds.Width >= 126 &&
                       procPos is { } pp &&
                       pp.X + editProcBtn.Bounds.Width <= wfWin.ClientSize.Width + 0.5,
                    $"WorkflowWindow EditProcessingOptions fits at 850x560 (content='{editProcBtn.Content}', w={editProcBtn.Bounds.Width})");
            }
            finally
            {
                wfWin.Destroy();
                Dispatcher.UIThread.RunJobs();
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
            if (testProxy)
            {
                using var proxy = new McpStdioClient(Environment.GetEnvironmentVariable("MOXZK_MCP_REGISTRY_DIR")!, assistantRun: id);
                proxy.Request("initialize", new JsonObject { ["protocolVersion"] = "2024-11-05", ["capabilities"] = new JsonObject(),
                    ["clientInfo"] = new JsonObject { ["name"] = "assistant-test", ["version"] = "1.0" } });
                proxy.Notify("notifications/initialized");
                var overview = proxy.CallTool("get_project_overview", new JsonObject { ["documentId"] = documentId.ToString() });
                Expect(!overview.IsError && overview.Json!["pages"]!.AsArray().Count == 1, "scoped proxy handshake " + overview.Text + $" host={window.IsMcpHostRunning} registry={Directory.GetFiles(McpProtocol.RegistryDirectory, "*.json").Length}");
            }
            McpWireResponse Send(string action, object args, Guid? run) =>
                UiPump.Wait(window.ActiveMcpBridge!.HandleAsync(new(action, JsonSerializer.SerializeToElement(args), run)));
            Expect(!Send(McpActions.GetProjectOverview, new { documentId }, Guid.NewGuid()).Ok, "obsolete session");
            Expect(!Send(McpActions.GetProjectOverview, new { documentId }, null).Ok, "unbound session");
            Expect(!Send(McpActions.GetPageTranslationPacket, new { documentId, pageId = other.Id }, id).Ok, "out of scope packet");
            Expect(!Send(McpActions.GetPageTranslationPacket, new { documentId, pageIndex = 2 }, id).Ok, "out of scope index");
            Expect(!Send(McpActions.RunLocalStep, new { documentId, scope = "all", step = "detect" }, id).Ok, "no all scope");
            Expect(!Send(McpActions.RunLocalStep, new { documentId, pageIds = new[] { page.Id }, step = "ocr" }, id).Ok, "no skipped OCR");
            Expect(!Send(McpActions.GetPageTranslationPacket, new { documentId, pageId = page.Id, replaceExisting = true }, id).Ok, "no overwrite");
            var partialReply = Send(McpActions.ApplyPageTranslation, new
            {
                documentId, pageId = page.Id, sourceStamp = PageTranslation.SourceStamp(page),
                translations = new[] { new { id = page.Regions[0].Id, text = "สวัสดี" } }
            }, id);
            Expect(!partialReply.Ok && window.AssistantPlan!.ReviewRun is null, "incomplete review leaves page open for retry");
            var reply = Send(McpActions.ApplyPageTranslation, new
            {
                documentId, pageId = page.Id, sourceStamp = PageTranslation.SourceStamp(page),
                translations = new[] { new { id = page.Regions[0].Id, text = "สวัสดี" }, new { id = page.Regions[1].Id, text = "ลาก่อน" } }
            }, id);
            Expect(reply.Ok, "stage draft " + reply.Error);
            Expect(window.Document.Pages[0].Texts.IsEmpty, "no automatic apply");
            Expect(window.AutomationRun?.Jobs.Single().State == WorkflowJobState.Review, "review on Canvas");
            UiPump.Until(() => primary.IsEnabled);
            Click(primary);
            UiPump.Until(() => !window.Document.Pages[0].Texts.IsEmpty);
            Expect(window.Document.Pages[0].Texts.Select(t => t.Text).Order().SequenceEqual(new[] { "สวัสดี", "ลาก่อน" }.Order()), "confirm complete draft");
            UiPump.Until(() => window.AutomationRun!.Complete);
            window.Document.Undo();
            Expect(window.Document.Pages[0].Texts.IsEmpty, "undo");
            var disconnectBeforePrep = window.FindControl<MenuItem>("AssistantDisconnectItem")!;
            UiPump.Until(() => disconnectBeforePrep.IsEnabled);
            void ConfirmDisconnect(MenuItem item)
            {
                // A completed job can still be flushing its checkpoint after the previous dialog closes.
                UiPump.Until(() => item.IsEnabled && !window.FindControl<Border>("ClosePrompt")!.IsVisible);
                ClickMenuItem(item);
                UiPump.Until(() => window.FindControl<Button>("DiscardButton")!.IsEffectivelyVisible);
                Click(window.FindControl<Button>("DiscardButton")!);
                UiPump.Until(() => !window.HasActiveAssistantSession);
            }
            ClickMenuItem(disconnectBeforePrep);
            Click(window.FindControl<Button>("KeepEditingButton")!);
            UiPump.Until(() => !window.FindControl<Button>("DiscardButton")!.IsEffectivelyVisible);
            Expect(window.HasActiveAssistantSession, "cancelled disconnect retained assistant");
            ConfirmDisconnect(disconnectBeforePrep);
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

            var detectArgs = new { documentId = delDocId, pageIds = new[] { emptySkippedPage.Id }, step = "detect" };
            Expect(window.HasPendingAssistantWork(window.AssistantPlan!), "unscanned page needs detection");
            var detected = Send(McpActions.RunLocalStep, detectArgs, delRunId);
            Expect(detected.Ok, "detect empty page " + detected.Error);
            Expect(!window.HasPendingAssistantWork(window.AssistantPlan!), "successful empty detection completes page");
            Expect(!Send(McpActions.RunLocalStep, detectArgs, delRunId).Ok, "no repeat detection for empty result");

            var disconnectAfterDelete = window.FindControl<MenuItem>("AssistantDisconnectItem")!;
            UiPump.Until(() => disconnectAfterDelete.IsEnabled);
            ConfirmDisconnect(disconnectAfterDelete);
            Expect(!window.HasActiveAssistantSession, "disconnect after delete regression");
            Expect(window.CaptureAssistantPlan() is null, "empty result stays complete after disconnect");
            var reimport = emptySkippedPage with { Id = Guid.NewGuid() };
            window.Document.LoadProject([reimport], workflow: autoRecipe);
            Expect(window.CaptureAssistantPlan() is not null, "reimport needs fresh detection");
            UiPump.Until(() => primary.IsEnabled);
            Click(primary);
            UiPump.Until(() => window.HasActiveAssistantSession);
            var retryArgs = new { documentId = window.Document.DocumentId, pageIds = new[] { reimport.Id }, step = "detect" };
            var retryPlan = window.AssistantPlan!;
            window.AutomationPrepareOverride = (_, _, _) => throw new IOException("test detection failure");
            Send(McpActions.RunLocalStep, retryArgs, retryPlan.Id);
            Expect(window.AutomationRun?.Jobs.Single().State == WorkflowJobState.Failed && window.HasPendingAssistantWork(retryPlan),
                "failed detection remains pending");
            window.AutomationPrepareOverride = (_, _, _) => Task.FromResult<WorkflowPayload?>(null);
            UiPump.Until(() => primary.IsEnabled);
            Click(primary);
            UiPump.Until(() => window.AutomationRun is { Complete: true } && primary.IsEnabled);
            Expect(!window.HasPendingAssistantWork(retryPlan), "retry can finish with no boxes");
            var disconnect = window.FindControl<MenuItem>("AssistantDisconnectItem")!;
            UiPump.Until(() => disconnect.IsEnabled && primary.IsEnabled);
            ConfirmDisconnect(disconnect);
            Expect(primary.Content is "ส่งออกภาพ", "image-only project can export without repeating detection");

            // 1. Large 250-page chapter prompt remains bounded (< 4000 chars) with sequential numbering and overflow pointer.
            var manyPageIds = Enumerable.Range(0, 250).Select(_ => Guid.NewGuid()).ToArray();
            var largePrompt = window.BuildAntigravityPrompt("ทั้งเรื่อง (250 หน้า)", manyPageIds, autoRecipe);
            var fullAuto = autoRecipe with { Clean = StepPolicy.Automatic, Fit = StepPolicy.Automatic };
            var chapterPrompt = window.BuildAntigravityPrompt("ทั้งเรื่อง", manyPageIds[..76], fullAuto);
            Expect(chapterPrompt.Contains("อนุมัติครบ 76 หน้าแล้ว") &&
                   chapterPrompt.Contains("ให้เริ่มชุดถัดไปทันที") &&
                   chapterPrompt.Contains("ให้ครบ 76 หน้า") &&
                   chapterPrompt.IndexOf("ให้เริ่มชุดถัดไปทันที", StringComparison.Ordinal) < chapterPrompt.IndexOf("focus_canvas_target", StringComparison.Ordinal),
                "Full Auto continues past batch QA before final focus");
            var reviewPrompt = window.BuildAntigravityPrompt("ทั้งเรื่อง", manyPageIds[..76], fullAuto with { Translate = StepPolicy.Review });
            Expect(reviewPrompt.Contains("pendingReview") && !reviewPrompt.Contains("อนุมัติครบ"), "Review keeps the Canvas gate");
            Expect(largePrompt.Length < 4000 &&
                   largePrompt.Contains("และอีก 230 หน้า", StringComparison.Ordinal) &&
                   largePrompt.Contains("1. ", StringComparison.Ordinal) &&
                   largePrompt.Contains("2. ", StringComparison.Ordinal) &&
                   largePrompt.Contains("3. ", StringComparison.Ordinal) &&
                   largePrompt.Contains("4. ", StringComparison.Ordinal) &&
                   largePrompt.Contains("5. ", StringComparison.Ordinal) &&
                   largePrompt.Contains("6. ", StringComparison.Ordinal),
                $"large 250-page prompt stayed compact and sequentially numbered (len={largePrompt.Length})");

            // 2. Page whose regions are all BackgroundText (preserve_artwork) resolves to 'ส่งออกภาพ' instead of re-detecting.
            var preservedOnlyPage = CreateFixturePage("preserved-only.png",
                new SourceRegion(Guid.NewGuid(), 40, 40, 120, 60, "BOOM") { Kind = TextRegionKind.BackgroundText });
            window.Document.LoadProject([preservedOnlyPage], workflow: autoRecipe);
            Dispatcher.UIThread.RunJobs();
            Expect(window.CaptureAssistantPlan() is null && Equals(primary.Content, "ส่งออกภาพ"),
                $"preserve_artwork-only page should be export-ready, got '{primary.Content}'");

            // 3. Detect=Review + Read=Automatic allows source text edits (update_source_text & text-only apply_visual_review) while blocking region geometry/delete/preserve.
            var blankReadRegion = new SourceRegion(Guid.NewGuid(), 60, 60, 220, 100, "") { Kind = TextRegionKind.Balloon };
            var fixedGeomRegion = new SourceRegion(Guid.NewGuid(), 60, 200, 180, 90, "SFX") { Kind = TextRegionKind.FreeText };
            var reviewDetectPage = CreateFixturePage("review-detect.png", blankReadRegion, fixedGeomRegion);
            var reviewDetectRecipe = autoRecipe with { Detect = StepPolicy.Review, Read = StepPolicy.Automatic, Translate = StepPolicy.Automatic };
            window.Document.LoadProject([reviewDetectPage], workflow: reviewDetectRecipe);
            UiPump.Until(() => primary.IsEnabled);
            Click(primary);
            UiPump.Until(() => window.HasActiveAssistantSession);
            var revRunId = window.AssistantPlan!.Id;
            var revDocId = window.Document.DocumentId;
            var updTextOk = Send(McpActions.UpdateSourceText, new
            {
                documentId = revDocId, pageId = reviewDetectPage.Id, regionId = blankReadRegion.Id,
                expectedSource = "", newSource = "OCR Read"
            }, revRunId);
            Expect(updTextOk.Ok, "Detect=Review + Read=Automatic allows update_source_text " + updTextOk.Error);
            var revPacket = Send(McpActions.GetPageTranslationPacket, new { documentId = revDocId, pageId = reviewDetectPage.Id }, revRunId);
            var revStamp = JsonNode.Parse(revPacket.Content![0].Text!)!["packetStamp"]!.GetValue<string>();
            var textOnlyVisual = Send(McpActions.ApplyVisualReview, new
            {
                documentId = revDocId,
                pages = new[]
                {
                    new
                    {
                        pageId = reviewDetectPage.Id,
                        packetStamp = revStamp,
                        items = new[] { new { regionId = blankReadRegion.Id, expectedSource = "OCR Read", newSource = "OCR Fixed" } }
                    }
                }
            }, revRunId);
            var textOnlyApplied = JsonNode.Parse(textOnlyVisual.Content![0].Text!)!["pages"]![0]!["applied"]!.GetValue<bool>();
            Expect(textOnlyVisual.Ok && textOnlyApplied, "Detect=Review + Read=Automatic allows text-only apply_visual_review");
            var revPacket2 = Send(McpActions.GetPageTranslationPacket, new { documentId = revDocId, pageId = reviewDetectPage.Id }, revRunId);
            var revStamp2 = JsonNode.Parse(revPacket2.Content![0].Text!)!["packetStamp"]!.GetValue<string>();
            var blockedDelete = Send(McpActions.DeleteRegion, new
            {
                documentId = revDocId, pageId = reviewDetectPage.Id, regionId = fixedGeomRegion.Id, expectedSource = "SFX"
            }, revRunId);
            var blockedPreserve = Send(McpActions.PreserveArtwork, new
            {
                documentId = revDocId, pageId = reviewDetectPage.Id, regionId = fixedGeomRegion.Id, expectedSource = "SFX"
            }, revRunId);
            var blockedGeomVisual = Send(McpActions.ApplyVisualReview, new
            {
                documentId = revDocId,
                pages = new[]
                {
                    new
                    {
                        pageId = reviewDetectPage.Id,
                        packetStamp = revStamp2,
                        items = new[] { new { regionId = fixedGeomRegion.Id, expectedSource = "SFX", deleteRegion = true } }
                    }
                }
            }, revRunId);
            var geomApplied = JsonNode.Parse(blockedGeomVisual.Content![0].Text!)!["pages"]![0]!["applied"]!.GetValue<bool>();
            Expect(!blockedDelete.Ok && !blockedPreserve.Ok && !geomApplied,
                "Detect=Review blocks delete_region, preserve_artwork, and geometry/delete apply_visual_review");
            ConfirmDisconnect(disconnect);
            Expect(!window.HasActiveAssistantSession, "disconnect after Detect=Review check");

            // 4. run_local_step 'fit' no-op (Skipped + NoInputError) advances AssistantRunPlan, GuidedStatus reflects completion while connected,
            //    and non-zero interactive CLI exit after completion reports completion instead of failure.
            var spaciousRegion = new SourceRegion(Guid.NewGuid(), 60, 60, 320, 180, "Hi") { Kind = TextRegionKind.Balloon };
            var fitPage = CreateFixturePage("fit-noop.png", spaciousRegion);
            var fitRecipe = new WorkflowRecipe
            {
                Detect = StepPolicy.Skip, Read = StepPolicy.Skip, Translate = StepPolicy.Automatic,
                Clean = StepPolicy.Skip, Fit = StepPolicy.Automatic
            };
            window.Document.LoadProject([fitPage], workflow: fitRecipe);
            UiPump.Until(() => primary.IsEnabled);
            var fitStatePath = "";
            window.LaunchAssistantOverride = opts =>
            {
                fitStatePath = AssistantSession.StatePath(opts.RunId!.Value);
                File.WriteAllText(fitStatePath, Environment.ProcessId.ToString());
                return Process.GetCurrentProcess();
            };
            Click(primary);
            UiPump.Until(() => window.HasActiveAssistantSession);
            var fitRunId = window.AssistantPlan!.Id;
            var fitDocId = window.Document.DocumentId;
            var fitApply = Send(McpActions.ApplyPageTranslation, new
            {
                documentId = fitDocId, pageId = fitPage.Id, backgroundCleanFit = false, sourceStamp = PageTranslation.SourceStamp(fitPage),
                translations = new[] { new { id = spaciousRegion.Id, text = "ดี" } }
            }, fitRunId);
            Expect(fitApply.Ok, "apply translation before fit " + fitApply.Error);
            var guidedStatus = window.FindControl<TextBlock>("GuidedStatus")!;
            Dispatcher.UIThread.RunJobs();
            Expect(guidedStatus.Text == "ผู้ช่วยแปลครบแล้ว",
                $"Connected session with zero pending work should show 'ผู้ช่วยแปลครบแล้ว', got '{guidedStatus.Text}'");
            var firstFit = Send(McpActions.RunLocalStep, new { documentId = fitDocId, pageIds = new[] { fitPage.Id }, step = "fit" }, fitRunId);
            Expect(firstFit.Ok && window.AutomationRun?.Jobs.Single().State == WorkflowJobState.Skipped,
                "first no-op fit succeeds with Skipped state " + firstFit.Error);
            var secondFit = Send(McpActions.RunLocalStep, new { documentId = fitDocId, pageIds = new[] { fitPage.Id }, step = "fit" }, fitRunId);
            Expect(!secondFit.Ok, "no-op Skipped fit advances plan and blocks duplicate repeat");

            // Simulate user exiting interactive agy -i via Ctrl+C (state='failed') after all pages are already translated.
            File.WriteAllText(fitStatePath, "failed");
            UiPump.Until(() => !window.HasActiveAssistantSession);
            Dispatcher.UIThread.RunJobs();
            var latestToast = ToastChecks.Host(window).History[0];
            Expect(Equals(primary.Content, "ส่งออกภาพ") &&
                   latestToast.Kind == ToastKind.Information &&
                   latestToast.Title == "ผู้ช่วยแปลเสร็จแล้ว",
                $"Ctrl+C after completed interactive session must notify completion, got {latestToast.Kind}: '{latestToast.Title}'");

            // A partial translation must not block independent pages or consume the deferred step.
            var punctuation = spaciousRegion with { Id = Guid.NewGuid(), Source = "\"", Y = 260 };
            var partialPage = CreateFixturePage("partial.png", spaciousRegion, punctuation);
            var readyRegion = spaciousRegion with { Id = Guid.NewGuid() };
            var readyPage = CreateFixturePage("ready.png", readyRegion);
            window.Document.LoadProject([partialPage, readyPage], workflow: fitRecipe with { Clean = StepPolicy.Automatic });
            UiPump.Until(() => primary.IsEnabled);
            Click(primary);
            UiPump.Until(() => window.HasActiveAssistantSession);
            var batchRun = window.AssistantPlan!.Id;
            var batchDoc = window.Document.DocumentId;
            JsonNode ApplyFrame(PageDocument target, Guid frameId, string value)
            {
                var result = Send(McpActions.ApplyPageTranslation, new
                {
                    documentId = batchDoc, pageId = target.Id, backgroundCleanFit = frameId == spaciousRegion.Id, sourceStamp = PageTranslation.SourceStamp(target),
                    translations = new[] { new { id = frameId, text = value } }
                }, batchRun);
                Expect(result.Ok, "partial translation " + result.Error);
                return JsonNode.Parse(result.Content![0].Text!)!;
            }
            JsonNode LocalBatch(string step, params Guid[] pageIds)
            {
                var result = Send(McpActions.RunLocalStep, new { documentId = batchDoc, pageIds, step }, batchRun);
                Expect(result.Ok, "local batch " + step + " " + result.Error);
                return JsonNode.Parse(result.Content![0].Text!)!;
            }
            var partialResult = ApplyFrame(partialPage, spaciousRegion.Id, "ดี");
            Expect(!partialResult["pipelineQueued"]!.GetValue<bool>() && window.PipelineStatus(partialPage.Id) is null, "partial translation cannot queue Clean/Fit");
            var partialReview = Send(McpActions.ReviewRenderedPages, new
            {
                documentId = batchDoc, pageIds = new[] { partialPage.Id }
            }, batchRun);
            Expect(partialReview.Ok && partialReview.Content!.Count == 1 &&
                JsonNode.Parse(partialReview.Content[0].Text!)!["status"]!.GetValue<string>() == "pendingTranslation",
                "incomplete translation is not ready for rendered review");
            Expect(partialResult["pendingFrameIds"]![0]!.GetValue<Guid>() == punctuation.Id, "report omitted punctuation");
            ApplyFrame(readyPage, readyRegion.Id, "ดี");
            var beforeDeferred = window.AutomationRun;
            var deferred = LocalBatch("clean", partialPage.Id);
            Expect(deferred["processedPageIds"]!.AsArray().Count == 0 && window.AutomationRun == beforeDeferred,
                "all deferred leaves automation untouched");
            foreach (var step in new[] { "clean", "fit" })
            {
                var mixed = LocalBatch(step, partialPage.Id, readyPage.Id);
                Expect(mixed["processedPageIds"]!.AsArray().Single()!.GetValue<Guid>() == readyPage.Id &&
                    mixed["deferredPages"]![0]!["pendingFrameIds"]![0]!.GetValue<Guid>() == punctuation.Id,
                    "only ready page runs " + step);
            }
            ApplyFrame(window.Document.Pages[0], punctuation.Id, "……");
            Expect(LocalBatch("clean", partialPage.Id)["processedPageIds"]![0]!.GetValue<Guid>() == partialPage.Id,
                "deferred clean remains available after translation");
            File.WriteAllText(fitStatePath, "done");
            UiPump.Until(() => !window.HasActiveAssistantSession);

            // Reopening a partially finished chapter must preserve completed pages and recover missed Clean.
            var savedText = new TextObject(Guid.NewGuid(), 60, 60, 320, 180, Text: "ดี มาก");
            var linked = spaciousRegion with { TextId = savedText.Id };
            var decoration = punctuation with { Source = "" };
            var finished = CreateFixturePage("finished.png", linked, decoration) with
            {
                Texts = [savedText],
                Patches = [new CleanPatch(Guid.NewGuid(), 0, 0, 476, 336, ReadOnlyMemory<byte>.Empty)]
            };
            var cleanOnly = readyPage with { Regions = [readyRegion with { TextId = savedText.Id }], Texts = [savedText] };
            var remaining = CreateFixturePage("remaining.png", punctuation);
            var memory = new PageMemory(finished.Id, PageTranslation.DialogueStamp(finished), new string('A', 64),
                new string('B', 64), "done", []);
            var savedStory = new StoryContext { Memories = [memory] };
            var rewrapped = finished with { Texts = [savedText with { Text = "ดี\nมาก" }] };
            Expect(!AssistantRunPlan.NeedsRead(rewrapped, savedStory, fullAuto) &&
                !AssistantRunPlan.NeedsRead(finished, savedStory, fullAuto) &&
                AssistantRunPlan.NeedsRead(finished with { Regions = [linked with { Source = "changed" }, decoration] }, savedStory, fullAuto) &&
                AssistantRunPlan.NeedsRead(finished, savedStory, fullAuto with { Read = StepPolicy.Review }),
                "only matching saved context skips blank OCR in automatic runs");
            window.Document.LoadProject([remaining, finished, cleanOnly], savedStory, workflow: fullAuto);
            UiPump.Until(() => primary.IsEnabled);
            var resumePrompt = window.BuildFallbackAntigravityPrompt();
            Expect(resumePrompt.Contains("resumeAt") && !resumePrompt.Contains(finished.Id.ToString()) &&
                resumePrompt.Contains(cleanOnly.Id.ToString()), "resume scope excludes completed page with blank decoration");
            Click(primary);
            UiPump.Until(() => window.HasActiveAssistantSession);
            var resumed = window.AssistantPlan!;
            var resumeOverview = Send(McpActions.GetProjectOverview, new { documentId = window.Document.DocumentId }, resumed.Id);
            var resumePages = JsonNode.Parse(resumeOverview.Content![0].Text!)!["pages"]!.AsArray();
            Expect(resumePages.Count == 2 && resumePages[0]!["resumeAt"]!.GetValue<string>() == "translate" &&
                resumePages[1]!["resumeAt"]!.GetValue<string>() == "clean" &&
                !resumed.Allows(cleanOnly, WorkflowStep.Translate) && resumed.Allows(cleanOnly, WorkflowStep.Clean),
                "scoped overview routes moved pages directly to missing stages without translation permission");
            var startedFit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.McpPipeline.WorkOverride = async (item, ct) =>
            {
                startedFit.TrySetResult();
                await releaseFit.Task.WaitAsync(ct);
                return new MainWindow.McpPipelineWorkResult([], [savedText], new Dictionary<Guid, double> { [savedText.Id] = 17 });
            };
            window.EnqueueMcpPipelinePage(window.Document.DocumentId, cleanOnly, [savedText.Id], false, true, resumed);
            UiPump.Until(() => startedFit.Task.IsCompleted);
            var waiting = Send(McpActions.ReviewRenderedPages, new
            {
                documentId = window.Document.DocumentId, pageIds = new[] { cleanOnly.Id }
            }, resumed.Id);
            Expect(waiting.Ok && waiting.Content!.Count == 1 && waiting.Content[0].Type == "text" &&
                JsonNode.Parse(waiting.Content[0].Text!)!["status"]!.GetValue<string>() == "pending",
                "pending Fit must not expose a pre-Fit image");
            File.WriteAllText(fitStatePath, "done");
            UiPump.Until(() => !window.MatchAssistant(resumed.Id));
            Expect(window.HasActiveAssistantSession && window.McpPipeline.PendingCount == 1,
                "CLI exit revokes tool access while preserving local work");
            releaseFit.SetResult();
            UiPump.Until(() => !window.HasActiveAssistantSession);
            Expect(window.Document.Pages.Single(p => p.Id == cleanOnly.Id).Texts[0].FontSize == 17 &&
                window.McpPipeline.PendingCount == 0, "local Fit commits after CLI exit");
            window.McpPipeline.WorkOverride = null;

            // Scoped adjust_lettering boundaries:
            // 1) Allowed ONCE on a frame created by apply_pages_translation in the current Automatic run.
            // 2) Blocked on pre-existing owner TextObject on the same page.
            // 3) Blocked on a second adjust_lettering call on the same page.
            // 4) Blocked after a manual user edit on the page.
            // 5) Blocked when Translate == StepPolicy.Review.
            static bool RepairApplied(McpWireResponse r) =>
                r.Ok && JsonNode.Parse(r.Content![0].Text!)!["pages"]![0]!["applied"]!.GetValue<bool>();

            var existingOwnerText = new TextObject(Guid.NewGuid(), 20, 20, 120, 60, Text: "เดิม");
            var repairRegion = new SourceRegion(Guid.NewGuid(), 60, 120, 220, 140, "Hello") { Kind = TextRegionKind.Balloon };
            var repairPage = CreateFixturePage("repair-scope.png", repairRegion) with { Texts = [existingOwnerText] };
            var repairRecipe = new WorkflowRecipe
            {
                Detect = StepPolicy.Skip, Read = StepPolicy.Skip, Translate = StepPolicy.Automatic,
                Clean = StepPolicy.Skip, Fit = StepPolicy.Automatic
            };
            window.Document.LoadProject([repairPage], workflow: repairRecipe);
            UiPump.Until(() => primary.IsEnabled);
            var repairStatePath = "";
            window.LaunchAssistantOverride = opts =>
            {
                repairStatePath = AssistantSession.StatePath(opts.RunId!.Value);
                File.WriteAllText(repairStatePath, Environment.ProcessId.ToString());
                return Process.GetCurrentProcess();
            };
            Click(primary);
            UiPump.Until(() => window.HasActiveAssistantSession);
            var repairRunId = window.AssistantPlan!.Id;
            var repairDocId = window.Document.DocumentId;
            var currentRepairPage = window.Document.Pages.First(p => p.Id == repairPage.Id);
            var repairApply = Send(McpActions.ApplyPageTranslation, new
            {
                documentId = repairDocId, pageId = repairPage.Id, sourceStamp = PageTranslation.SourceStamp(currentRepairPage),
                translations = new[] { new { id = repairRegion.Id, text = "สวัสดี" } }
            }, repairRunId);
            Expect(repairApply.Ok, "apply translation for repair test " + repairApply.Error);
            var newTextId = window.Document.Pages.First(p => p.Id == repairPage.Id).Texts.First(t => t.Id != existingOwnerText.Id).Id;

            var ownerAttempt = Send(McpActions.AdjustLettering, new
            {
                documentId = repairDocId,
                pages = new[] { new { pageId = repairPage.Id, items = new[] { new { textId = existingOwnerText.Id, dx = 4 } } } }
            }, repairRunId);
            Expect(!RepairApplied(ownerAttempt), "adjust_lettering must block pre-existing owner TextObject");

            var firstRepair = Send(McpActions.AdjustLettering, new
            {
                documentId = repairDocId,
                pages = new[] { new { pageId = repairPage.Id, items = new[] { new { textId = newTextId, dx = 4, outlineWidth = 3 } } } }
            }, repairRunId);
            Expect(RepairApplied(firstRepair), "first adjust_lettering on run-created frame succeeds: " + firstRepair.Content![0].Text);

            var secondRepair = Send(McpActions.AdjustLettering, new
            {
                documentId = repairDocId,
                pages = new[] { new { pageId = repairPage.Id, items = new[] { new { textId = newTextId, dx = 2 } } } }
            }, repairRunId);
            Expect(!RepairApplied(secondRepair), "second adjust_lettering on same page must be blocked (1-pass limit)");
            ConfirmDisconnect(disconnect);

            // Fresh Automatic run where user manually edits page before adjust_lettering -> blocked.
            var manualEditRegion = new SourceRegion(Guid.NewGuid(), 60, 120, 220, 140, "World") { Kind = TextRegionKind.Balloon };
            var manualEditPage = CreateFixturePage("repair-manual.png", manualEditRegion);
            window.Document.LoadProject([manualEditPage], workflow: repairRecipe);
            UiPump.Until(() => primary.IsEnabled);
            var manualStatePath = "";
            window.LaunchAssistantOverride = opts =>
            {
                manualStatePath = AssistantSession.StatePath(opts.RunId!.Value);
                File.WriteAllText(manualStatePath, Environment.ProcessId.ToString());
                return Process.GetCurrentProcess();
            };
            Click(primary);
            UiPump.Until(() => window.HasActiveAssistantSession);
            var manualRunId = window.AssistantPlan!.Id;
            var manualDocId = window.Document.DocumentId;
            var manualPageNow = window.Document.Pages.First(p => p.Id == manualEditPage.Id);
            var manualApply = Send(McpActions.ApplyPageTranslation, new
            {
                documentId = manualDocId, pageId = manualEditPage.Id, sourceStamp = PageTranslation.SourceStamp(manualPageNow),
                translations = new[] { new { id = manualEditRegion.Id, text = "โลก" } }
            }, manualRunId);
            Expect(manualApply.Ok, "apply translation for manual-edit repair test " + manualApply.Error);
            var manualText = window.Document.Pages.First(p => p.Id == manualEditPage.Id).Texts.Single();
            window.Document.SelectPage(manualEditPage.Id);
            window.Document.SelectText(manualText.Id);
            window.Document.UpdateText(manualText with { Text = "โลกของฉัน" });
            var afterManualEdit = Send(McpActions.AdjustLettering, new
            {
                documentId = manualDocId,
                pages = new[] { new { pageId = manualEditPage.Id, items = new[] { new { textId = manualText.Id, dx = 2 } } } }
            }, manualRunId);
            Expect(!RepairApplied(afterManualEdit), "adjust_lettering must block after manual user edit on page");
            ConfirmDisconnect(disconnect);

            // Review-policy run must block adjust_lettering.
            var reviewPlan = new AssistantRunPlan(manualDocId,
                new WorkflowRecipe { Detect = StepPolicy.Skip, Read = StepPolicy.Skip, Translate = StepPolicy.Review, Clean = StepPolicy.Skip, Fit = StepPolicy.Skip },
                [window.Document.Pages.First(p => p.Id == manualEditPage.Id)]);
            reviewPlan.TrackCreatedTexts([manualText.Id]);
            Expect(!reviewPlan.AllowsLetteringRepair(window.Document.Pages.First(p => p.Id == manualEditPage.Id), manualText.Id),
                "Review-policy run must block adjust_lettering");

            if (File.Exists(repairStatePath)) File.Delete(repairStatePath);
            if (File.Exists(manualStatePath)) File.Delete(manualStatePath);

            // 5. AssistantRunMode.Polish on already-translated pages via "ตรวจและจัดหน้าด้วยผู้ช่วย AI" menu option.
            var polishRegion = new SourceRegion(Guid.NewGuid(), 60, 80, 220, 140, "Hello") { Kind = TextRegionKind.Balloon };
            var polishText = new TextObject(Guid.NewGuid(), 60, 80, 220, 140, Text: "ข้อความเดิม");
            polishRegion = polishRegion with { TextId = polishText.Id };
            var untranslatedPage = CreateFixturePage("polish-empty.png");
            var standalone = new TextObject(Guid.NewGuid(), 60, 240, 180, 80, Text: "ข้อความวางเอง");
            var polishPage = CreateFixturePage("polish-existing.png", polishRegion) with { Texts = [polishText, standalone] };
            var polishMenuBtn = window.FindControl<Button>("GuidedSingleStep")!;
            var polishMenu = (MenuFlyout)polishMenuBtn.Flyout!;
            var moreMenu = polishMenu.Items.OfType<MenuItem>().Single(i => i.Name == "GuidedSingleMoreMenu");
            var polishItem = moreMenu.Items.OfType<MenuItem>().Single(i => i.Name == "GuidedSingleAssistantPolish");
            var emptyOnlyPage = CreateFixturePage("no-text.png");
            window.Document.LoadProject([emptyOnlyPage], workflow: repairRecipe);
            Dispatcher.UIThread.RunJobs();
            Expect(!polishItem.IsEnabled, "Polish menu item must be disabled when no translated pages exist");

            window.Document.LoadProject([polishPage, untranslatedPage], workflow: repairRecipe);
            window.Document.SelectPage(polishPage.Id);
            Dispatcher.UIThread.RunJobs();
            Expect(Equals(primary.Content, "ส่งออกภาพ"), "Translated project with zero pending work shows export primary action");
            Expect(polishItem.IsVisible && polishItem.IsEnabled &&
                   polishItem.Header?.ToString()?.Contains("1 หน้า", StringComparison.Ordinal) == true,
                $"Polish menu item should be enabled for 1 translated page, got enabled={polishItem.IsEnabled}, header='{polishItem.Header}'");

            var polishStatePath = "";
            string? capturedPolishPrompt = null;
            window.LaunchAssistantOverride = opts =>
            {
                capturedPolishPrompt = opts.PromptText;
                polishStatePath = AssistantSession.StatePath(opts.RunId!.Value);
                File.WriteAllText(polishStatePath, Environment.ProcessId.ToString());
                return Process.GetCurrentProcess();
            };
            polishItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            UiPump.Until(() => window.HasActiveAssistantSession);
            Dispatcher.UIThread.RunJobs();
            var polishPlan = window.AssistantPlan!;
            Expect(polishPlan.Mode == AssistantRunMode.Polish && polishPlan.PageIds.SequenceEqual([polishPage.Id]),
                "Polish run plan should target only translated pages in scope");
            Expect(capturedPolishPrompt is not null &&
                   capturedPolishPrompt.Contains("review_rendered_pages", StringComparison.Ordinal) &&
                   capturedPolishPrompt.Contains("get_pages_translation_packet", StringComparison.Ordinal) &&
                   capturedPolishPrompt.Contains("existingTranslation", StringComparison.Ordinal) &&
                   capturedPolishPrompt.Contains("adjust_lettering", StringComparison.Ordinal) &&
                   capturedPolishPrompt.Contains("นิยายแปล", StringComparison.Ordinal),
                "Polish prompt must instruct review_rendered_pages, adjust_lettering, and smoothing literal novelese");
            Expect(Equals(primary.Content, "ผู้ช่วยเปิดอยู่") && guidedStatus.Text == "รอผู้ช่วยเชื่อมต่อ…",
                $"Polish active UI state mismatch: primary='{primary.Content}', status='{guidedStatus.Text}'");

            // Non-adjust MCP actions must be blocked during Polish.
            var pDocId = window.Document.DocumentId;
            var polishRunId = polishPlan.Id;
            var blockedStep = Send(McpActions.RunLocalStep, new { documentId = pDocId, pageIds = new[] { polishPage.Id }, step = "fit" }, polishRunId);
            Dispatcher.UIThread.RunJobs();
            Expect(guidedStatus.Text == "ตรวจอัตโนมัติ 0/1 หน้า · ปรับแล้ว 0 หน้า",
                $"Polish connected status mismatch: '{guidedStatus.Text}'");
            var blockedTrans = Send(McpActions.ApplyPageTranslation, new
            {
                documentId = pDocId, pageId = polishPage.Id, sourceStamp = PageTranslation.SourceStamp(polishPage),
                translations = new[] { new { id = polishRegion.Id, text = "ทับ" } }
            }, polishRunId);
            var blockedStory = Send(McpActions.UpdateStoryContext, new { documentId = pDocId, notes = "nope" }, polishRunId);
            Expect(!blockedStep.Ok && !blockedTrans.Ok && !blockedStory.Ok,
                "Polish run must block run_local_step, apply_page_translation, and update_story_context");

            // adjust_lettering succeeds ONCE on pre-existing TextObject, supports Undo, and blocks 2nd pass.
            bool ReviewPolish() => Send(McpActions.ReviewRenderedPages,
                new { documentId = pDocId, pageIds = new[] { polishPage.Id } }, polishRunId).Ok;
            Expect(window.HasPendingAssistantWork(polishPlan), "Connecting is not a review");
            Expect(ReviewPolish() && !window.HasPendingAssistantWork(polishPlan), "Rendered page progress");
            var polishPacket = Send(McpActions.GetPagesTranslationPacket,
                new { documentId = pDocId, pageIds = new[] { polishPage.Id }, compact = true }, polishRunId);
            var packetData = JsonNode.Parse(polishPacket.Content![0].Text!)!;
            var line = packetData["pages"]![0]!["frames"]![0]!;
            var extra = packetData["pages"]![0]!["additionalLettering"]![0]!;
            Expect(extra["existingTranslation"]!.ToString() == standalone.Text &&
                   extra["work"]!["textId"]!.ToString() == standalone.Id.ToString(), "Read standalone lettering without OCR");
            var thaiGuidance = packetData["thaiGuidance"]!.ToString();
            Expect(thaiGuidance.Contains("contemporary spoken Thai", StringComparison.Ordinal) &&
                   thaiGuidance.Contains("my-translation-style", StringComparison.Ordinal) &&
                   !thaiGuidance.Contains("เอาดีๆ", StringComparison.Ordinal) &&
                   !thaiGuidance.Contains("จึ้ง", StringComparison.Ordinal) &&
                   !thaiGuidance.Contains("Use slang sparingly", StringComparison.Ordinal) &&
                   line["existingTranslation"]!.ToString() == polishText.Text &&
                   line["work"]!["textId"]!.ToString() == polishText.Id.ToString(), "Read completed dialogue for polishing");
            var staleWording = Send(McpActions.AdjustLettering, new
            {
                documentId = pDocId,
                pages = new[] { new { pageId = polishPage.Id, items = new[] { new { textId = polishText.Id, expectedText = "ไม่ตรง", text = "หวัดดี" } } } }
            }, polishRunId);
            Expect(!RepairApplied(staleWording), "Reject stale wording without consuming the repair pass");
            var polishApply = Send(McpActions.AdjustLettering, new
            {
                documentId = pDocId,
                pages = new[] { new { pageId = polishPage.Id, items = new[] { new { textId = polishText.Id, expectedText = polishText.Text, text = "หวัดดี", dx = 6, outlineWidth = 3 } } } }
            }, polishRunId);
            Expect(RepairApplied(polishApply), "Polish adjust_lettering on existing TextObject succeeds: " + polishApply.Content![0].Text);
            var polishSecond = Send(McpActions.AdjustLettering, new
            {
                documentId = pDocId,
                pages = new[] { new { pageId = polishPage.Id, items = new[] { new { textId = polishText.Id, dx = 2 } } } }
            }, polishRunId);
            Expect(!RepairApplied(polishSecond), "Polish second adjust_lettering on same page must be blocked");
            Expect(window.Document.Pages.First(p => p.Id == polishPage.Id).Texts.Single(t => t.Id == polishText.Id) is { OutlineWidth: 3, Text: "หวัดดี" },
                "Polish adjustment updated outlineWidth");
            Expect(window.Document.CaptureEditHistory().NewestFirst[0].Action is { Kind: EditKind.AssistantLettering, Count: 1 },
                "History must identify assistant changes");
            SaveWindowFrame(window, artifacts, "polish-progress");
            Expect(window.HasPendingAssistantWork(polishPlan), "Adjusted page must be rendered again");
            Expect(ReviewPolish() && !window.HasPendingAssistantWork(polishPlan), "Review updated lettering");
            window.Document.Undo();
            Expect(window.HasPendingAssistantWork(polishPlan), "Undo invalidates rendered result");
            Expect(window.Document.Pages.First(p => p.Id == polishPage.Id).Texts.SequenceEqual(polishPage.Texts),
                "Polish adjustment Undo restored original TextObject");

            File.WriteAllText(polishStatePath, "done");
            UiPump.Until(() => !window.HasActiveAssistantSession);
            Dispatcher.UIThread.RunJobs();
            Expect(ToastChecks.Host(window).History[0].Title == "ผู้ช่วยยังตรวจไม่ครบ", "Partial Polish completion");
            polishItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            UiPump.Until(() => window.HasActiveAssistantSession);
            polishRunId = window.AssistantPlan!.Id;
            Expect(ReviewPolish(), "Review on retry");
            File.WriteAllText(polishStatePath, "done");
            UiPump.Until(() => !window.HasActiveAssistantSession);
            Dispatcher.UIThread.RunJobs();
            Expect(ToastChecks.Host(window).History[0].Title == "ผู้ช่วยตรวจและจัดหน้าเสร็จแล้ว",
                $"Polish completion toast mismatch: '{ToastChecks.Host(window).History[0].Title}'");
            polishItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            UiPump.Until(() => window.HasActiveAssistantSession);
            polishRunId = window.AssistantPlan!.Id;
            Expect(ReviewPolish(), "Render before user closes assistant");
            File.WriteAllText(polishStatePath, int.MaxValue.ToString());
            UiPump.Until(() => !window.HasActiveAssistantSession);
            Dispatcher.UIThread.RunJobs();
            Expect(ToastChecks.Host(window).History[0].Title == "ปิดผู้ช่วยก่อนจบรอบ", "Closed assistant must not claim completion");
            if (File.Exists(polishStatePath)) File.Delete(polishStatePath);

            // Live external style guide loader for Google API backup path.
            var styleTmpDir = Path.Combine(Path.GetTempPath(), $"moxzk-style-test-{Guid.NewGuid():N}");
            try
            {
                Directory.CreateDirectory(styleTmpDir);
                var missingGuidePath = Path.Combine(styleTmpDir, "missing.md");
                var fallbackInstruction = PageTranslation.ResolveGoogleThaiInstruction(missingGuidePath);
                Expect(fallbackInstruction == PageTranslation.ThaiLetteringInstruction &&
                       !fallbackInstruction.Contains("จึ้ง", StringComparison.Ordinal),
                    "Missing style guide must fall back to clean baseline instruction");

                var tempGuidePath = Path.Combine(styleTmpDir, "COMPACT_STYLE_GUIDE.md");
                File.WriteAllText(tempGuidePath, "CustomRule: ลดหางเสียง\nLine2", Encoding.UTF8);
                var loadedV1 = PageTranslation.ResolveGoogleThaiInstruction(tempGuidePath);
                Expect(loadedV1.Contains("CustomRule: ลดหางเสียง", StringComparison.Ordinal) &&
                       loadedV1.StartsWith(PageTranslation.ThaiLetteringInstruction, StringComparison.Ordinal),
                    "Existing style guide must append to Google Thai instruction");

                File.WriteAllText(tempGuidePath, "CustomRuleV2: ภาษาพูดล้วน", Encoding.UTF8);
                File.SetLastWriteTimeUtc(tempGuidePath, DateTime.UtcNow.AddSeconds(5));
                var loadedV2 = PageTranslation.ResolveGoogleThaiInstruction(tempGuidePath);
                Expect(loadedV2.Contains("CustomRuleV2: ภาษาพูดล้วน", StringComparison.Ordinal) &&
                       !loadedV2.Contains("CustomRule: ลดหางเสียง", StringComparison.Ordinal),
                    "Updated style guide must reload without rebuilding");

                var oversizedGuide = string.Join("\n", Enumerable.Repeat("กฎภาษาพูดธรรมชาติสำหรับทดสอบการตัดบรรทัดให้พอดีเพดาน", 700));
                Expect(oversizedGuide.Length > PageTranslation.MaxExternalStyleGuideCharacters, "Oversized guide fixture");
                File.WriteAllText(tempGuidePath, oversizedGuide, Encoding.UTF8);
                File.SetLastWriteTimeUtc(tempGuidePath, DateTime.UtcNow.AddSeconds(10));
                var loadedCapped = PageTranslation.ResolveGoogleThaiInstruction(tempGuidePath);
                var marker = "Personal translation style guide (COMPACT_STYLE_GUIDE.md — apply over generic defaults while project owner notes/glossary retain highest priority):\n";
                var markerIdx = loadedCapped.IndexOf(marker, StringComparison.Ordinal);
                var externalPart = markerIdx >= 0 ? loadedCapped[(markerIdx + marker.Length)..] : "";
                Expect(markerIdx >= 0 &&
                       externalPart.Length > 0 &&
                       externalPart.Length <= PageTranslation.MaxExternalStyleGuideCharacters,
                    $"Oversized style guide must truncate cleanly at line boundary (got {externalPart.Length})");
            }
            finally
            {
                try { if (Directory.Exists(styleTmpDir)) Directory.Delete(styleTmpDir, recursive: true); }
                catch (IOException) { }
            }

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

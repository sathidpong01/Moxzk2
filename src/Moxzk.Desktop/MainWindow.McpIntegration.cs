using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Mcp;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private bool _mcpHostRunning;
    private bool _mcpHostBusy;
    private bool _syncingDualToggles;
    private AssistantSession? _assistantSession;
    private CancellationTokenSource? _assistantPreparation;
    private Guid _preparingDocument;
    private AssistantRunPlan? _installPlan;

    internal AssistantRunPlan? AssistantPlan => _assistantSession?.Plan;
    private bool _launchingAssistant;
    private Control? _assistantInstallPreviousFocus;

    internal Func<Task<(bool Success, string Message)>>? InstallAntigravityMcpOverride { get; set; }
    internal Func<string>? BuildAntigravityPromptOverride { get; set; }
    internal Func<string>? GetMcpConfigJsonOverride { get; set; }
    internal Func<string?>? LocateAssistantCliOverride { get; set; }
    internal Func<CancellationToken, Task<(bool Success, string Message, string? Warning)>>? PrepareAssistantEnvOverride { get; set; }
    internal Func<AssistantLaunchOptions, Process?>? LaunchAssistantOverride { get; set; }
    internal bool PreRunLocalPrepBeforeAssistant { get; set; }
    internal bool UseStatelessWindowedRunner { get; set; } = true;

    internal bool IsMcpEnabled => _applicationPreferences.McpEnabled;
    internal bool IsGoogleApiEnabled => _applicationPreferences.GoogleApiEnabled;
    internal bool McpHostRunning => _mcpHostRunning;
    internal bool McpHostBusy => _mcpHostBusy;
    internal bool IsAssistantInstallPromptVisible => AssistantInstallPrompt.IsVisible;
    internal bool HasActiveAssistantSession => AssistantPlan?.DocumentId == Document.DocumentId;

    partial void OnInitializeMcpHost(bool enabled);
    partial void OnSetMcpHostEnabled(bool enabled);
    partial void OnShutdownMcpHost();

    internal void NotifyMcpHostStateChanged(bool running, bool busy)
    {
        if (_closed) return;
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => NotifyMcpHostStateChanged(running, busy));
            return;
        }
        _mcpHostRunning = running;
        _mcpHostBusy = busy;
        _mcpBusy = busy;
        RefreshDualSystemControls();
        RefreshGuidedWorkflow();
    }

    internal bool HasGoogleTranslationReady()
    {
        if (!IsGoogleApiEnabled || _translationSettingsError is not null || _applicationPreferences.Google.Model.Length == 0)
            return false;
        try { return !string.IsNullOrWhiteSpace(ReadActiveGoogleKey()); }
        catch (Exception ex) when (IsSettingsError(ex)) { return false; }
    }

    private bool UsesMcpTranslationPath => IsMcpEnabled && !HasGoogleTranslationReady();
    private bool IsLocalOnlyMode => !IsMcpEnabled && !IsGoogleApiEnabled;

    private void RefreshDualSystemControls()
    {
        _syncingDualToggles = true;
        try
        {
            McpToggleButton.IsChecked = IsMcpEnabled;
            GoogleApiToggleButton.IsChecked = IsGoogleApiEnabled;
        }
        finally { _syncingDualToggles = false; }

        var mcpBrushKey = !IsMcpEnabled ? "SemiColorText2"
            : _mcpHostBusy ? "SemiColorPrimary"
            : "SemiColorSuccess";
        McpStatusDot.Fill = FindBrush(mcpBrushKey);
        McpStatusDot.Opacity = IsMcpEnabled ? 1.0 : 0.45;
        var mcpStateText = !IsMcpEnabled ? "ปิดอยู่" : _mcpHostBusy ? "กำลังทำงาน" : "เปิดอยู่ (ช่องทางหลัก)";
        ToolTip.SetTip(McpToggleButton, $"ผู้ช่วยแปล (MCP/Antigravity) · {mcpStateText} · คลิกเพื่อสลับเปิด/ปิด");
        AutomationProperties.SetName(McpToggleButton, $"ผู้ช่วยแปล · {mcpStateText}");

        var googleReady = HasGoogleTranslationReady();
        var googleBrushKey = !IsGoogleApiEnabled ? "SemiColorText2"
            : googleReady ? "SemiColorSuccess"
            : "SemiColorWarning";
        GoogleApiStatusDot.Fill = FindBrush(googleBrushKey);
        GoogleApiStatusDot.Opacity = IsGoogleApiEnabled ? 1.0 : 0.45;
        var googleStateText = !IsGoogleApiEnabled ? "ปิดอยู่ (เก็บคีย์เดิมไว้)"
            : googleReady ? "เปิดอยู่ (พร้อมใช้งาน)"
            : "เปิดอยู่ (ยังไม่ได้ตั้งค่าคีย์หรือโมเดล)";
        ToolTip.SetTip(GoogleApiToggleButton, $"คีย์ API (Google Gemini API) · {googleStateText} · คลิกเพื่อสลับเปิด/ปิด");
        AutomationProperties.SetName(GoogleApiToggleButton, $"คีย์ API · Google Gemini API · {googleStateText}");

        GoogleProfileButton.Opacity = IsGoogleApiEnabled ? 1.0 : 0.55;
        _applicationSettingsWindow?.SetMcpStatus(_mcpHostRunning, _mcpHostBusy);
    }

    private IBrush? FindBrush(string key) =>
        this.TryFindResource(key, ActualThemeVariant, out var value) ? value as IBrush : null;

    private async void ToggleMcpClicked(object? sender, RoutedEventArgs e)
    {
        if (_syncingDualToggles || _settingsSaving || _closed) return;
        var enabled = McpToggleButton.IsChecked == true;
        await SaveDualToggleAsync(mcpEnabled: enabled, googleApiEnabled: IsGoogleApiEnabled);
    }

    private async void ToggleGoogleApiClicked(object? sender, RoutedEventArgs e)
    {
        if (_syncingDualToggles || _settingsSaving || _closed) return;
        var enabled = GoogleApiToggleButton.IsChecked == true;
        if (!enabled) CancelRunningGoogleOperations();
        await SaveDualToggleAsync(mcpEnabled: IsMcpEnabled, googleApiEnabled: enabled);
    }

    private void CancelRunningGoogleOperations()
    {
        _translationCancellation?.Cancel();
        _batchCancellation?.Cancel();
        if (_ocrCancellation is not null && GuidedRecipe.Reader == ReadingEngine.Google)
            _ocrCancellation.Cancel();
        if (_automationCancellation is not null && _automationActive is { } active &&
            (active.Step == WorkflowStep.Translate ||
             active.Step == WorkflowStep.Read && _automationRun?.Recipe.Reader == ReadingEngine.Google))
            _automationCancellation.Cancel();
    }

    private async Task SaveDualToggleAsync(bool mcpEnabled, bool googleApiEnabled)
    {
        var previousMcp = _applicationPreferences.McpEnabled;
        var previousGoogle = _applicationPreferences.GoogleApiEnabled;
        if (mcpEnabled == previousMcp && googleApiEnabled == previousGoogle) return;

        var next = _applicationPreferences with { McpEnabled = mcpEnabled, GoogleApiEnabled = googleApiEnabled };
        _settingsSaving = true;
        RefreshTranslationState();
        try
        {
            await _translationStore.SaveApplicationAsync(next, null);
            SetApplicationPreferences(next);
            if (mcpEnabled != previousMcp) OnSetMcpHostEnabled(mcpEnabled);
            RefreshDualSystemControls();
            if (mcpEnabled != previousMcp)
                Notify(ToastActivity.Settings, ToastKind.Information,
                    mcpEnabled ? "เปิดผู้ช่วยแปลแล้ว" : "ปิดผู้ช่วยแปลแล้ว",
                    mcpEnabled ? "พร้อมเปิดผู้ช่วยแปลและส่งผลลงหน้า" : null);
            else
                Notify(ToastActivity.Settings, ToastKind.Information,
                    googleApiEnabled ? "เปิดคีย์ API แล้ว" : "ปิดคีย์ API แล้ว",
                    googleApiEnabled ? null : "คีย์ API ที่บันทึกไว้ยังคงอยู่");
        }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            RefreshDualSystemControls();
            Notify(ToastActivity.Settings, ToastKind.Error, "บันทึกสถานะระบบไม่สำเร็จ", details: SafeSettingsMessage(ex));
        }
        finally
        {
            _settingsSaving = false;
            if (!_closed) { RefreshDualSystemControls(); RefreshTranslationState(); }
        }
    }

    private WorkflowStep? AssistantNextStep(PageDocument page, WorkflowRecipe recipe)
    {
        if (recipe.Detect != StepPolicy.Skip && NeedsDetection(page)) return WorkflowStep.Detect;
        if (AssistantRunPlan.NeedsRead(page, Document.Story, recipe)) return WorkflowStep.Read;
        return PageTranslation.Frames(Document.DocumentId, page).Any(f => f.Translate) ? WorkflowStep.Translate : null;
    }

    internal int CountMcpTranslationPendingPages(IReadOnlyList<Guid> pageIds)
    {
        var count = 0;
        var ids = pageIds.ToHashSet();
        foreach (var page in Document.Pages)
        {
            if (!ids.Contains(page.Id)) continue;
            if (AssistantNextStep(page, GuidedRecipe) is WorkflowStep.Read or WorkflowStep.Translate) count++;
        }
        return count;
    }

    internal AssistantRunPlan? CaptureAssistantPlan()
    {
        var scope = GuidedPages;
        var plan = ResolveGuidedStartPlan(GuidedRecipe, scope, GuidedPendingPages, CountMcpTranslationPendingPages(scope), true);
        if (!plan.LaunchAssistant) return null;
        var pages = Document.Pages.ToDictionary(p => p.Id);
        var targets = plan.Pages.Select(id => pages[id]).ToArray();
        return new(Document.DocumentId, GuidedRecipe, targets)
        {
            StartSteps = targets.ToDictionary(p => p.Id, p => AssistantNextStep(p, GuidedRecipe) ??
                (GuidedRecipe.Clean == StepPolicy.Automatic && p.Regions.Any(r => Cleaning.LocalClean.NeedsClean(p, r))
                    ? WorkflowStep.Clean : WorkflowStep.Fit))
        };
    }

    internal string BuildFallbackAntigravityPrompt()
    {
        if (BuildAntigravityPromptOverride is { } custom) return custom();
        return CaptureAssistantPlan() is { } plan ? AssistantPrompt(plan) : "";
    }

    private string AssistantPrompt(AssistantRunPlan plan, bool isLocalPrepped = false) =>
        plan.Mode == AssistantRunMode.Polish
            ? BuildPolishPrompt($"เฉพาะ {plan.PageIds.Length} หน้าที่ระบุ", plan.PageIds)
            : BuildAntigravityPrompt($"เฉพาะ {plan.PageIds.Length} หน้าที่ระบุ", plan.PageIds, plan.Recipe, isLocalPrepped);

    private PageDocument[] PolishPages(Guid[] scope)
    {
        var ids = scope.ToHashSet();
        return Document.Pages.Where(p => ids.Contains(p.Id) &&
            p.Texts.Any(t => !string.IsNullOrWhiteSpace(t.Text))).ToArray();
    }

    internal AssistantRunPlan? CapturePolishAssistantPlan()
    {
        var pages = PolishPages(GuidedPages);
        if (pages.Length == 0) return null;
        var skipAll = new WorkflowRecipe
        {
            Detect = StepPolicy.Skip, Read = StepPolicy.Skip, Translate = StepPolicy.Skip,
            Clean = StepPolicy.Skip, Fit = StepPolicy.Skip
        };
        return new(Document.DocumentId, skipAll, pages, AssistantRunMode.Polish);
    }

    private async void AssistantPolishClicked(object? sender, RoutedEventArgs e)
    {
        GuidedSingleStep.Flyout?.Hide();
        GuidedAssistantMenuButton.Flyout?.Hide();
        if (!IsMcpEnabled)
        {
            Notify(ToastActivity.Translate, ToastKind.Warning, "ยังไม่ได้เปิดผู้ช่วยแปล (MCP)", "เปิดสวิตช์ผู้ช่วยแปลที่แถบด้านบนก่อน");
            return;
        }
        var plan = CapturePolishAssistantPlan();
        if (plan is null)
        {
            Notify(ToastActivity.Translate, ToastKind.Information, "ยังไม่มีหน้าที่แปลแล้วในขอบเขตนี้");
            return;
        }
        await LaunchAssistantClickedAsync(explicitPlan: plan);
    }

    private async void CopyAntigravityPromptClicked(object? sender, RoutedEventArgs e)
    {
        GuidedAssistantMenuButton.Flyout?.Hide();
        var prompt = BuildFallbackAntigravityPrompt();
        if (string.IsNullOrWhiteSpace(prompt) || Clipboard is not { } clipboard) return;
        if (!await TrySetClipboardTextAsync(clipboard, prompt, ToastActivity.Translate, "คัดลอกคำสั่งแปลไม่สำเร็จ")) return;
        Notify(ToastActivity.Translate, ToastKind.Success, "คัดลอกคำสั่งแปลแล้ว",
            "นำไปวางในแชตผู้ช่วยแปลได้เลย");
    }

    internal bool MatchAssistant(Guid? id)
    {
        if (_assistantSession is not { } session) return id is null;
        if (session.Draining || id != session.Plan.Id || Document.DocumentId != session.Plan.DocumentId) return false;
        if (!session.Connected) { session.Connected = true; RefreshGuidedWorkflow(); }
        return true;
    }

    internal async Task<bool> StageAssistantReviewAsync(AssistantRunPlan plan, PageDocument page, WorkflowPayload payload, CancellationToken token)
    {
        bool Valid() => !_closed && !McpIsBusyOrProcessing && !McpIsUserEditingSelectedPage(page.Id) &&
            AssistantPlan == plan && Document.DocumentId == plan.DocumentId &&
            Document.Pages.Any(p => ReferenceEquals(page, p)) && plan.Allows(page, WorkflowStep.Translate) &&
            (plan.ReviewRun is null ? !GuidedPagesLocked : _automationRun == plan.ReviewRun && !plan.ReviewRun.Ended);
        if (!Valid()) return false;
        await FlushAutomationDraftAsync();
        await _automationCheckpoint;
        if (!Valid() || _automationDraftDirty) return false;
        var cache = plan.ReviewRun is null ? CreateAutomationCache() : _automationCache!;
        string hash;
        try
        {
            hash = await cache.SavePayloadAsync(payload, token);
            token.ThrowIfCancellationRequested();
            if (!Valid())
            {
                if (cache != _automationCache) cache.Dispose();
                return false;
            }
        }
        catch
        {
            if (cache != _automationCache) cache.Dispose();
            throw;
        }
        if (plan.ReviewRun is null)
        {
            var recipe = plan.Recipe with { Detect = StepPolicy.Skip, Read = StepPolicy.Skip, Clean = StepPolicy.Skip, Fit = StepPolicy.Skip };
            var run = WorkflowRun.Create(plan.DocumentId, plan.PageIds, _applicationPreferences, recipe, inWorkspace: true, singleStep: true);
            foreach (var item in run.Jobs) item.State = WorkflowJobState.Skipped;
            foreach (var source in Document.Pages.Where(p => plan.PageIds.Contains(p.Id))) run.Artwork[source.Id] = ArtworkHash(source);
            if (CurrentGuidedRun is { } previous)
            {
                run.CompletedPages.UnionWith(previous.CompletedPages.Where(id => !plan.PageIds.Contains(id)));
                run.Notes.AddRange(previous.Notes.Where(n => !n.Reviewed && !plan.PageIds.Contains(n.PageId)));
            }
            ResetAutomation();
            _automationCache = cache;
            _automationRun = plan.ReviewRun = run;
            _automationLatest = true;
            EnsureAutomationWindow();
            AttachGuidedReview(true);
            _automationWindow!.Hide();
        }
        var job = plan.ReviewRun.Jobs.Single(j => j.PageId == page.Id);
        job.InputStamp = AutomationStamp(job.Step, page);
        job.ArtworkStamp = ArtworkHash(page);
        job.Draft = payload;
        job.DraftHash = hash;
        job.State = WorkflowJobState.Review;
        plan.Advance(page, WorkflowStep.Translate);
        await CheckpointAutomationAsync();
        if (!_closed && _automationRun == plan.ReviewRun) RefreshAutomation();
        return true;
    }

    private async void AssistantDisconnectClicked(object? sender, RoutedEventArgs e)
    {
        GuidedAssistantMenuButton.Flyout?.Hide();
        if (_assistantSession is not { } session ||
            !await ConfirmWorkspaceActionAsync("หยุดผู้ช่วยรอบนี้หรือไม่?",
                "ปิดหน้าต่างผู้ช่วยที่แอปเปิดไว้และยกเลิกคิว Clean/Fit ที่เหลือ งานที่รับไว้แล้วจะยังอยู่", "หยุดผู้ช่วย") ||
            _assistantSession != session) return;
        InvalidateAssistant();
        RefreshGuidedWorkflow();
        var stopped = await _assistantStop;
        if (!_closed)
            Notify(ToastActivity.Translate, stopped ? ToastKind.Information : ToastKind.Warning,
                "ตัดการเชื่อมต่อรอบนี้แล้ว", stopped ? null : "ยืนยันโปรเซสไม่ได้ · หากหน้าต่างผู้ช่วยยังเปิดอยู่ ให้ปิดเอง");
    }

    private Task<bool> _assistantStop = Task.FromResult(true);

    private void InvalidateAssistant()
    {
        _assistantPreparation?.Cancel();
        CancelMcpPipeline();
        if (_assistantSession is { } session)
            _assistantStop = Task.Run(session.Stop);
        _assistantSession = null;
        _installPlan = null;
    }

    internal void RefreshAssistantProgress() => RefreshGuidedWorkflow();

    internal bool HasPendingAssistantWork(AssistantRunPlan plan)
    {
        if (plan.Mode == AssistantRunMode.Polish) return plan.Reviewed(Document.Pages) < plan.PageIds.Length;
        var recipe = plan.Recipe;
        var ids = plan.PageIds.ToHashSet();
        foreach (var page in Document.Pages)
        {
            if (!ids.Contains(page.Id)) continue;
            if (PipelineStatus(page.Id) is not null || AssistantNextStep(page, recipe) is not null ||
                recipe.Clean == StepPolicy.Automatic && page.Regions.Any(r => Cleaning.LocalClean.NeedsClean(page, r))) return true;
            if (plan.StartSteps.TryGetValue(page.Id, out var start) && start >= WorkflowStep.Clean &&
                plan.Allows(page, start)) return true;
        }
        return false;
    }

    private async Task MonitorAssistantAsync(AssistantSession session)
    {
        while (session == _assistantSession && !_closed)
        {
            await Task.Delay(750);
            if (session != _assistantSession || _closed) return;
            if (await Task.Run(session.Poll) || _mcpBusy) continue;
            if (session != _assistantSession || _closed) return;
            // Stop accepting new MCP requests, but retain the plan until local results are committed.
            session.Draining = true;
            RefreshGuidedWorkflow();
            await DrainMcpPipelineAsync();
            if (session != _assistantSession || _closed) return;
            _assistantSession = null;
            try { File.Delete(AssistantSession.StatePath(session.Plan.Id)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            var hasReview = session.Plan.ReviewRun?.Jobs.Any(j => j.State == WorkflowJobState.Review) == true;
            var polish = session.Plan.Mode == AssistantRunMode.Polish;
            var pending = HasPendingAssistantWork(session.Plan);
            var failed = !session.Connected || (polish ? session.Failed : session.Failed && pending && !hasReview);
            var outcome = polish && session.ClosedByUser ? "ปิดผู้ช่วยก่อนจบรอบ" :
                failed ? "ผู้ช่วยหยุดทำงาน · เปิดผู้ช่วยอีกครั้งได้" :
                polish ? pending ? "ผู้ช่วยยังตรวจไม่ครบ" : "ผู้ช่วยตรวจและจัดหน้าเสร็จแล้ว" :
                hasReview ? "มีร่างคำแปลรอตรวจบน Canvas" :
                pending ? "ปิดผู้ช่วยแล้ว · ยังมีงานค้าง" : "ผู้ช่วยแปลเสร็จแล้ว";
            RefreshGuidedWorkflow();
            var flagged = polish ? session.Plan.Flagged(Document.Pages) : 0;
            var details = polish ? $"ตรวจอัตโนมัติ {session.Plan.Reviewed(Document.Pages)}/{session.Plan.PageIds.Length} หน้า · ปรับแล้ว {session.Plan.Adjusted(Document.Pages)} หน้า · ควรตรวจซ้ำ {flagged} หน้า" : "";
            if (!polish && session.Plan.AwaitingReview.Count > 0)
            {
                var remaining = Document.Pages.Select((p, index) => (p.Id, Number: index + 1))
                    .Where(p => session.Plan.AwaitingReview.Contains(p.Id)).Select(p => p.Number).ToArray();
                if (remaining.Length > 0)
                    details = $"ยังไม่ได้ตรวจภาพ {remaining.Length} หน้า · หน้า {string.Join(", ", remaining.Take(12))}" +
                        (remaining.Length > 12 ? " …" : "");
            }
            Notify(ToastActivity.Translate, failed || flagged > 0 || polish && (session.ClosedByUser || pending)
                ? ToastKind.Warning : ToastKind.Information, outcome, details);
        }
    }

    private async Task LaunchAssistantClickedAsync(AssistantRunPlan? install = null, AssistantRunPlan? explicitPlan = null)
    {
        var isPolish = (install ?? explicitPlan)?.Mode == AssistantRunMode.Polish;
        if (_closed || _launchingAssistant || Document.Pages.IsEmpty ||
            (isPolish ? !IsMcpEnabled : !UsesMcpTranslationPath)) return;
        if (HasActiveAssistantSession || _mcpBusy)
        {
            Notify(ToastActivity.Translate, ToastKind.Warning, "ผู้ช่วยกำลังทำงานอยู่", "ตรวจหน้าต่างผู้ช่วยก่อนเริ่มงานใหม่");
            return;
        }
        CommitPendingEdits();
        var plan = install ?? explicitPlan ?? CaptureAssistantPlan();
        if (plan is null || plan.DocumentId != Document.DocumentId) return;
        var cliPath = install is not null ? null : LocateAssistantCliOverride is not null
            ? LocateAssistantCliOverride() : AssistantCliSetup.LocateCliExecutable();
        if (install is null && string.IsNullOrWhiteSpace(cliPath))
        {
            _installPlan = plan;
            ShowAssistantInstallPrompt();
            return;
        }
        if (!IsMcpHostRunning) SetMcpHostEnabled(true);
        using var cancellation = new CancellationTokenSource();
        _assistantPreparation = cancellation;
        _preparingDocument = plan.DocumentId;
        _launchingAssistant = true;
        RefreshGuidedWorkflow();
        try
        {
            var (ok, message, warning) = await PrepareAssistantEnvironmentAsync(cancellation.Token);
            if (cancellation.IsCancellationRequested || _closed || Document.DocumentId != plan.DocumentId) return;
            if (!ok)
            {
                Notify(ToastActivity.Translate, ToastKind.Error, "เตรียมผู้ช่วยแปลไม่สำเร็จ", details: message);
                return;
            }
            var isLocalPrepped = false;
            if (PreRunLocalPrepBeforeAssistant && install is null && plan.Mode == AssistantRunMode.Translate &&
                (plan.Recipe.Detect == StepPolicy.Automatic || plan.Recipe.Read == StepPolicy.Automatic))
            {
                var (prepOk, _, prepError) = await PreRunLocalPrepAsync(plan.PageIds.ToHashSet(), plan.Recipe, cancellation.Token);
                if (!prepOk)
                {
                    Notify(ToastActivity.Translate, ToastKind.Warning, "เตรียมกรอบและอ่านข้อความล่วงหน้าไม่สำเร็จ", details: prepError);
                }
                else
                {
                    isLocalPrepped = true;
                    foreach (var p in Document.Pages.Where(p => plan.PageIds.Contains(p.Id)))
                        plan.Advance(p);
                }
            }
            var modeReady = plan.Mode == AssistantRunMode.Polish ? IsMcpEnabled : UsesMcpTranslationPath;
            var recipeValid = plan.Mode == AssistantRunMode.Polish || GuidedRecipe == plan.Recipe;
            if (!IsMcpHostRunning || !modeReady || _fileOperation || IsProcessing ||
                !recipeValid || Document.Pages.Count(plan.Current) != plan.PageIds.Length)
            {
                Notify(ToastActivity.Translate, ToastKind.Warning, "ข้อมูลเปลี่ยนระหว่างเตรียมผู้ช่วย · กรุณาเริ่มใหม่");
                return;
            }
            IReadOnlyList<string>? windowPrompts = null;
            if (UseStatelessWindowedRunner && plan.Mode == AssistantRunMode.Translate && plan.PageIds.Length > McpProtocol.BatchPages)
                windowPrompts = BuildStatelessWindowPrompts($"เฉพาะ {plan.PageIds.Length} หน้าที่ระบุ", plan.PageIds, plan.Recipe, McpProtocol.BatchPages, isLocalPrepped);
            LaunchAssistantCore(new(AssistantPrompt(plan, isLocalPrepped), cliPath, AssistantCliSetup.WorkspaceDirectory,
                _applicationPreferences.ResolveAssistantModelId(), _applicationPreferences.AssistantEffort,
                install is not null, McpProjectName, plan.Id, windowPrompts), warning, plan);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally
        {
            _assistantPreparation = null;
            _launchingAssistant = false;
            if (!_closed) RefreshGuidedWorkflow();
        }
    }

    private async Task<(bool Success, string Message, string? Warning)> PrepareAssistantEnvironmentAsync(CancellationToken token = default)
    {
        try
        {
            return PrepareAssistantEnvOverride is not null
                ? await PrepareAssistantEnvOverride(token)
                : await AssistantCliSetup.PrepareEnvironmentAsync(token);
        }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            return (false, FileToastDetails(ex), null);
        }
    }

    private void LaunchAssistantCore(AssistantLaunchOptions options, string? prepWarning, AssistantRunPlan plan)
    {
        var polish = plan.Mode == AssistantRunMode.Polish;
        var launchTitle = options.InstallFirst ? "เปิดหน้าต่างติดตั้งผู้ช่วยแปลแล้ว"
            : polish ? "เปิดผู้ช่วยตรวจและจัดหน้าแล้ว" : "เปิดผู้ช่วยแปลแล้ว";
        var failureTitle = polish ? "เปิดผู้ช่วยตรวจและจัดหน้าไม่สำเร็จ" : "เปิดหน้าต่างผู้ช่วยแปลไม่สำเร็จ";
        var session = new AssistantSession(plan, options.InstallFirst);
        Process? process;
        try
        {
            process = LaunchAssistantOverride is not null
                ? LaunchAssistantOverride(options)
                : AssistantCliLauncher.Launch(options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            Notify(ToastActivity.Translate, ToastKind.Error, failureTitle, details: ex.Message);
            return;
        }

        if (process is null)
        {
            Notify(ToastActivity.Translate, ToastKind.Error, failureTitle,
                polish ? "ลองเปิดผู้ช่วยตรวจและจัดหน้าอีกครั้ง" : "ลองคัดลอกคำสั่งแปลจากเมนูย่อยแล้วเปิดในโปรแกรมผู้ช่วยเอง");
            return;
        }

        process.Dispose();
        _assistantSession = session;
        _ = MonitorAssistantAsync(_assistantSession);

        if (!string.IsNullOrWhiteSpace(prepWarning))
        {
            Notify(ToastActivity.Translate, ToastKind.Warning,
                launchTitle,
                prepWarning);
        }
        else
        {
            Notify(ToastActivity.Translate, ToastKind.Information,
                launchTitle,
                options.InstallFirst
                    ? "ทำตามขั้นตอนในหน้าต่างที่เปิดขึ้นเพื่อเริ่มแปลอัตโนมัติ"
                    : plan.Mode == AssistantRunMode.Polish
                    ? "การปรับตำแหน่ง ขนาด ขอบ และคำแปลจะส่งลงหน้าอัตโนมัติ (ย้อนกลับได้ทีละหน้า)"
                    : plan.Recipe.Translate == StepPolicy.Review ? "ตรวจร่างบน Canvas ก่อนยืนยันคำแปล"
                    : "คำแปลจะส่งลงหน้าอัตโนมัติเมื่อเสร็จ");
        }
    }

    private void ShowAssistantInstallPrompt()
    {
        if (AssistantInstallPrompt.IsVisible) return;
        CommitPendingEdits();
        _assistantInstallPreviousFocus = FocusManager?.GetFocusedElement() as Control;
        AssistantInstallCopyCommandButton.Content = "คัดลอกคำสั่งติดตั้ง";
        AssistantInstallPrompt.IsVisible = true;
        WorkspaceSurface.IsEnabled = false;
        RefreshGuidedWorkflow();
        AssistantInstallConfirmButton.Focus();
    }

    internal void DismissAssistantInstallPrompt()
    {
        if (!AssistantInstallPrompt.IsVisible) return;
        AssistantInstallPrompt.IsVisible = false;
        _installPlan = null;
        WorkspaceSurface.IsEnabled = true;
        if (_assistantInstallPreviousFocus?.Focus() != true) Canvas.Focus();
        _assistantInstallPreviousFocus = null;
        RefreshGuidedWorkflow();
    }

    private void HandleAssistantInstallKeyDown(object? sender, KeyEventArgs e)
    {
        if (!AssistantInstallPrompt.IsVisible) return;
        if (e.Key == Key.Escape)
        {
            DismissAssistantInstallPrompt();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None || e.Key is Key.F1 or Key.F3 or Key.F6 or Key.F11)
            e.Handled = true;
    }

    private void AssistantInstallCancelClicked(object? sender, RoutedEventArgs e) =>
        DismissAssistantInstallPrompt();

    private async void AssistantInstallCopyCommandClicked(object? sender, RoutedEventArgs e)
    {
        if (Clipboard is { } clipboard &&
            !await TrySetClipboardTextAsync(clipboard, AssistantCliSetup.InstallCommand, ToastActivity.Translate, "คัดลอกคำสั่งติดตั้งไม่สำเร็จ"))
            return;
        AssistantInstallCopyCommandButton.Content = "คัดลอกคำสั่งแล้ว";
        Notify(ToastActivity.Translate, ToastKind.Success, "คัดลอกคำสั่งติดตั้งแล้ว",
            "เปิด PowerShell แล้ววางคำสั่งเพื่อติดตั้งผู้ช่วยแปล");
    }

    private async void AssistantInstallConfirmClicked(object? sender, RoutedEventArgs e)
    {
        var plan = _installPlan;
        DismissAssistantInstallPrompt();
        if (plan is not null) await LaunchAssistantClickedAsync(plan);
    }

    private async Task InstallAntigravityMcpFromUiAsync()
    {
        if (_settingsCancellation is not null || _settingsSaving) return;
        try
        {
            if (InstallAntigravityMcpOverride is { } custom)
            {
                var (ok, message) = await custom();
                NotifySettings(ToastActivity.Settings, ok ? ToastKind.Success : ToastKind.Error,
                    ok ? "ติดตั้งตัวเชื่อมผู้ช่วยแปลแล้ว" : "ติดตั้งตัวเชื่อมผู้ช่วยแปลไม่สำเร็จ", details: message);
                return;
            }

            var (prepOk, prepMessage, prepWarning) = await PrepareAssistantEnvironmentAsync();
            var details = string.IsNullOrWhiteSpace(prepWarning) ? prepMessage : $"{prepMessage}\n{prepWarning}";
            NotifySettings(ToastActivity.Settings,
                !prepOk ? ToastKind.Error : string.IsNullOrWhiteSpace(prepWarning) ? ToastKind.Success : ToastKind.Warning,
                prepOk ? "ติดตั้งตัวเชื่อมผู้ช่วยแปลแล้ว" : "ติดตั้งตัวเชื่อมผู้ช่วยแปลไม่สำเร็จ",
                string.IsNullOrWhiteSpace(prepWarning) ? null : prepWarning,
                details: details);
        }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            NotifySettings(ToastActivity.Settings, ToastKind.Error, "ติดตั้งตัวเชื่อมผู้ช่วยแปลไม่สำเร็จ", details: FileToastDetails(ex));
        }
    }

    private async Task CopyMcpConfigAsync()
    {
        var json = GetMcpConfigJsonOverride?.Invoke() ?? GetAntigravityMcpConfigJson();
        var clipboard = _applicationSettingsWindow?.Clipboard ?? Clipboard;
        if (clipboard is not null &&
            !await TrySetClipboardTextAsync(clipboard, json, ToastActivity.Settings, "คัดลอกค่าตั้งต้นขั้นสูงไม่สำเร็จ", settingsToast: true))
            return;
        NotifySettings(ToastActivity.Settings, ToastKind.Success, "คัดลอกค่าตั้งต้นขั้นสูงแล้ว",
            "วางใน ~/.gemini/config/mcp_config.json เมื่อต้องตั้งค่าเอง");
    }

    private async Task<bool> TrySetClipboardTextAsync(IClipboard clipboard, string text, ToastActivity activity, string errorTitle, bool settingsToast = false)
    {
        try
        {
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch (Exception ex)
        {
            Trace.WriteLine($"Clipboard write failed: {ex}");
            if (settingsToast)
                NotifySettings(activity, ToastKind.Error, errorTitle, "คลิปบอร์ดไม่พร้อมใช้งาน · กรุณาลองอีกครั้ง");
            else
                Notify(activity, ToastKind.Error, errorTitle, "คลิปบอร์ดไม่พร้อมใช้งาน · กรุณาลองอีกครั้ง");
            return false;
        }
    }
}

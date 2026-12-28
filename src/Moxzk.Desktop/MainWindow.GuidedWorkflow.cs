using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Mcp;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Views;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private bool _guidedReady, _guidedSync, _guidedSetup, _guidedAttached, _guidedApplying, _guidedReplace, _guidedCompare;
    private WorkflowRecipe? _guidedRecipe;
    private readonly HashSet<Guid> _guidedPages = [];
    private readonly ConditionalWeakTable<PageDocument, object> _emptyDetections = new();
    internal bool NeedsDetection(PageDocument page) => page.Regions.IsEmpty && !page.Evidence.Detected && !_emptyDetections.TryGetValue(page, out _);
    private bool IsResolvedWithoutTexts(PageDocument page) =>
        page.Regions.IsEmpty && page.Evidence.Detected || _emptyDetections.TryGetValue(page, out _) ||
        !page.Regions.IsEmpty && page.Regions.All(r => r.Kind == TextRegionKind.BackgroundText);
    private WorkflowJob? _guidedQueuedReview;
    private Task _guidedReviewWork = Task.CompletedTask;
    private bool _guidedCommandRunning;
    private bool _guidedPreparingWork;
    private double _guidedPrimaryBaseMinWidth;
    private int _guidedPrimarySamplePages;
    private Guid _guidedDocumentId;
    private GuidedAction _guidedAction;
    private WorkflowStep? _guidedAnnouncedStage;

    private enum GuidedAction { None, Pause, StopManual, Continue, RevealReview, Settings, Followup, Export, LaunchAssistant, Start }

    private readonly record struct GuidedStartPlan(
        Guid[] Pages,
        WorkflowRecipe Recipe,
        string Label,
        bool LaunchAssistant,
        bool ReadyToExport,
        Guid[] PrepPages,
        WorkflowRecipe PrepRecipe,
        int AssistantPendingCount);

    private WorkflowRecipe GuidedRecipe => Document.Workflow ?? _guidedRecipe ?? _applicationPreferences.Workflow;
    private WorkflowRun? CurrentGuidedRun => _automationRun is { InWorkspace: true } run && run.DocumentId == Document.DocumentId ? run : null;
    private bool GuidedPagesLocked => CurrentGuidedRun is { Ended: false, Complete: false };
    private Guid[] GuidedPages => GuidedScope.SelectedIndex switch
    {
        1 => Document.SelectedPageId is { } id ? [id] : [],
        2 => Document.Pages.Where(p => _guidedPages.Contains(p.Id)).Select(p => p.Id).ToArray(),
        _ => Document.Pages.Select(p => p.Id).ToArray()
    };
    private Guid[] GuidedPendingPages
    {
        get
        {
            var scope = GuidedPages.ToHashSet();
            if (_guidedReplace || _guidedCompare) return GuidedPages;
            var run = CurrentGuidedRun;
            return Document.Pages.Where(p => scope.Contains(p.Id) &&
                (run == null || !run.CompletedPages.Contains(p.Id) || run.InvalidPages.Contains(p.Id) ||
                    p.HasEvidence && FrameWork.ForPage(p, GuidedRecipe).Any(f => f.Translate == WorkState.Pending ||
                        f.Clean == WorkState.Pending || f.Fit == WorkState.Pending)) &&
                (GuidedRecipe.Detect != StepPolicy.Skip && NeedsDetection(p) ||
                    FrameWork.ForPage(p, GuidedRecipe).Any(f => f.Pending))).Select(p => p.Id).ToArray();
        }
    }

    private void ToggleFrameWorkClicked(object? sender, RoutedEventArgs e)
    {
        Canvas.ShowFrameWork = ShowFrameWork.IsChecked == true;
        Canvas.InvalidateVisual();
    }

    private void ReviewFrameWorkClicked(object? sender, RoutedEventArgs e)
    {
        GuidedOptions.Flyout?.Hide();
        var scope = GuidedPages.ToHashSet();
        var items = Document.Pages.Where(p => scope.Contains(p.Id)).SelectMany(p =>
            FrameWork.ForPage(p, GuidedRecipe).Where(f => f.Review).Select(f => (Page: p, Frame: f))).ToArray();
        if (items.Length == 0) return;
        int i = Array.FindIndex(items, pair => pair.Page.Id == Document.SelectedPageId &&
            pair.Frame.Id == (Document.SourceOfSelection?.Id ?? Document.SelectedTextId));
        var (page, frame) = items[(i + 1) % items.Length];
        CommitPendingEdits();
        Document.SelectPage(page.Id);
        if (page.Regions.FirstOrDefault(r => r.Id == frame.Id) is { } region)
        {
            Canvas.RegionMode = true;
            Document.SelectRegion(frame.Id);
            Canvas.Reveal(new(region.X, region.Y, region.Width, region.Height), true);
        }
        else
        {
            Canvas.RegionMode = false;
            Document.SelectText(frame.Id);
            if (Document.SelectedText is { } t) Canvas.Reveal(new(t.X, t.Y, t.Width, t.Height), true);
        }
        SetInspectorDocked(true);
        ShowProperties();
    }

    private void InitializeGuidedWorkflow()
    {
        TranslationStatus.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty && !string.IsNullOrWhiteSpace(TranslationStatus.Text))
                GuidedStatus.Text = TranslationStatus.Text;
        };
        ReportButton.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsEnabledProperty) RefreshGuidedReport();
        };
        GuidedReader.ItemsSource = ReadingEngineChoice.All;
        _guidedReady = true;
        Document.Changed += RefreshGuidedWorkflow;
        Canvas.EditGestureEnded += RefreshGuidedWorkflow;
    }

    private void AttachGuidedReview(bool attach)
    {
        if (_guidedAttached == attach) return;
        var window = EnsureAutomationWindow();
        if (attach) GuidedReviewHost.Content = window.TakeReviewBody();
        else { GuidedReviewHost.Content = null; window.ReturnReviewBody(); }
        _guidedAttached = attach;
    }

    private void RefreshGuidedWorkflow()
    {
        if (!_guidedReady || _closed || _guidedSync || _guidedApplying || Document.IsRestoringIntermediateHistory) return;
        _guidedSync = true;
        try
        {
            if (_guidedDocumentId != Document.DocumentId)
            {
                _guidedDocumentId = Document.DocumentId; _guidedRecipe = null; _guidedPages.Clear();
                _emptyDetections.Clear();
                _guidedReplace = _guidedCompare = false; _guidedQueuedReview = null; _focusedGuidedNote = null;
                GuidedScope.SelectedIndex = 0;
            }
            var run = CurrentGuidedRun;
            var active = run is { Ended: false, Complete: false };
            var busy = IsProcessing;
            GuidedToolbarSurface.IsVisible = _beforeFocus is null || busy || active || _guidedPreparingWork || _importing || _fileOperation;
            var runningAutomation = run is not null && _automationCancellation is not null;
            var postReview = HasFinishedNotes(run, busy) ? AvailableGuidedNotes(run!).ToArray() : [];
            var focusNote = ActiveGuidedNote(postReview);
            var failed = run?.Jobs.Count(j => j.State == WorkflowJobState.Failed) ?? 0;
            var presentPages = Document.Pages.Select(p => p.Id).ToHashSet();
            var remainingPages = run?.Jobs.Where(j => presentPages.Contains(j.PageId) && (j.WorkspaceReview ||
                j.State is WorkflowJobState.Waiting or WorkflowJobState.Running or WorkflowJobState.Review or WorkflowJobState.Failed))
                .Select(j => j.PageId).ToHashSet() ?? [];
            var remaining = remainingPages.Count;
            var ready = run is { SingleStep: true, CompletedPages.Count: > 0 } or { SingleStep: false, Recipe.Translate: not StepPolicy.Skip }
                ? run.ReadyPageIds(Document.Pages) : null;
            var outputIssue = ready is null ? null : postReview.FirstOrDefault(n => !ready.Contains(n.PageId));
            var reviewPages = ready is null ? 0 : postReview.Where(n => !ready.Contains(n.PageId) && !remainingPages.Contains(n.PageId))
                .Select(n => n.PageId).Distinct().Count();
            var review = active ? run!.Jobs.FirstOrDefault(j => j.WorkspaceReview || j.State == WorkflowJobState.Review) : null;
            var selected = review is null ? null : run!.Jobs.FirstOrDefault(j => j.PageId == Document.SelectedPageId && j.Step == review.Step && (j.WorkspaceReview || j.State == WorkflowJobState.Review));
            var blocked = _guidedCommandRunning || _fileOperation || _importing || _settingsSaving || ClosePrompt.IsVisible || AssistantInstallPrompt.IsVisible || TranslationPrompt.IsVisible || BatchPrompt.IsVisible || Canvas.IsEditingSelection;
            GuidedCustomize.IsEnabled = !busy && !active && !blocked;
            if (active) RunAllButton.IsEnabled = false;
            GuidedScope.IsEnabled = !active && !busy && !blocked && !Document.Pages.IsEmpty;
            GuidedSelectedPages.IsVisible = _guidedPages.Count > 0;
            var scopedPages = GuidedPages;
            var polishCount = PolishPages(scopedPages).Length;
            RefreshSingleStepCommands(active, busy, blocked, scopedPages.Length, polishCount);
            RefreshGuidedReport();
            GuidedOptions.IsVisible = !Document.Pages.IsEmpty;
            GuidedOptions.IsEnabled = !busy && !blocked;
            GuidedReader.IsEnabled = !active && !busy && !blocked;
            GuidedReader.SelectedItem = ReadingEngineChoice.For(GuidedRecipe.Reader);
            GuidedDetectStop.IsChecked = GuidedRecipe.Detect == StepPolicy.Review;
            GuidedDetectStop.IsEnabled = !active && !busy && !blocked && GuidedRecipe.Detect != StepPolicy.Skip;
            GuidedGoogleRead.IsVisible = active && !busy && run!.Recipe.Reader != ReadingEngine.Google &&
                run.Jobs.Any(j => j.Step == WorkflowStep.Read && j.State is WorkflowJobState.Failed or WorkflowJobState.Review);
            GuidedGoogleRead.IsEnabled = IsGoogleApiEnabled && !blocked;
            ToolTip.SetTip(GuidedGoogleRead, IsGoogleApiEnabled ? null : "ปิด Google Gemini API อยู่ · เปิดใช้ที่แถบด้านบนหรือในการตั้งค่าก่อน");
            GuidedEnd.IsVisible = active && !busy;
            GuidedRetry.IsVisible = run is { Ended: false } && review is not null && !busy && failed > 0;
            var selectedScope = scopedPages.ToHashSet();
            var pageWork = Document.Pages.Where(p => selectedScope.Contains(p.Id)).ToArray();
            var work = pageWork.SelectMany(p => FrameWork.ForPage(p, GuidedRecipe)).ToArray();
            var reviews = work.Count(f => f.Review);
            ReviewFrameWork.IsVisible = reviews > 0;
            ReviewFrameWork.Content = $"ตรวจกรอบถัดไป ({reviews})";
            ReviewFrameWork.IsEnabled = !busy && !blocked;
            Canvas.FrameRecipe = GuidedRecipe;
            var pendingPages = GuidedPendingPages;
            var mcpPendingCount = !Document.Pages.IsEmpty && IsMcpEnabled ? CountMcpTranslationPendingPages(scopedPages) : 0;
            var dualLocalPath = UsesMcpTranslationPath || IsLocalOnlyMode;
            var plan = ResolveGuidedStartPlan(GuidedRecipe, scopedPages, pendingPages, mcpPendingCount, dualLocalPath, polishCount > 0);
            var startPages = plan.Pages;
            var startRecipe = plan.Recipe;
            var startButtonLabel = !dualLocalPath && pageWork.Any(p => p.HasEvidence && startPages.Contains(p.Id)) && !_guidedReplace && !_guidedCompare
                ? $"ทำงานต่อ {plan.Pages.Length} หน้า" : plan.Label;
            var launchAssistant = plan.LaunchAssistant || HasActiveAssistantSession && AssistantPlan?.Mode == AssistantRunMode.Polish;
            var mcpReadyToExport = plan.ReadyToExport;
            var pageCount = startPages.Length;
            var followup = !dualLocalPath && run is { Complete: true, Ended: false } && GuidedFollowup(run) && scopedPages.All(run.Pages.Contains);
            var completed = !active && !launchAssistant && (mcpReadyToExport || pageCount == 0 || followup);
            // Keep previous concerns accessible without blocking work on newly imported pages.
            var blockingReview = run != null && startPages.Any(id => !run.Pages.Contains(id))
                ? null : BlockingGuidedReview(run, ready, postReview);
            var prerequisite = !active && !busy && blockingReview is null && (followup || pageCount > 0)
                ? GuidedPrerequisite(followup ? GuidedFollowupRecipe(run!) : startRecipe) : "";
            var canPause = runningAutomation && !_automationCancellation!.IsCancellationRequested;
            var canCancelManual = busy && !runningAutomation && CancelProcessingButton.IsEnabled;
            var hasStartWork = launchAssistant || pageCount > 0 && Enum.GetValues<WorkflowStep>().Any(s => startRecipe.Policy(s) != StepPolicy.Skip);
            GuidedPrimary.IsVisible = _guidedPreparingWork || runningAutomation || canCancelManual || !busy && !Document.Pages.IsEmpty &&
                (active || completed || blockingReview is not null || hasStartWork);
            _guidedAction = SelectGuidedAction(runningAutomation, canCancelManual, active,
                blockingReview is not null, prerequisite.Length != 0, followup, completed, launchAssistant);
            GuidedPrimary.IsEnabled = !_guidedPreparingWork &&
                (runningAutomation ? canPause : canCancelManual || GuidedPrimary.IsVisible && !blocked && (active || _guidedAction == GuidedAction.LaunchAssistant || BatchAvailable));
            GuidedPrimary.Content = _guidedAction switch
            {
                GuidedAction.Pause => canPause ? "พักงาน" : "กำลังพักงาน…",
                GuidedAction.StopManual => "หยุดงาน",
                GuidedAction.Continue when review is not null => ReviewContinuationLabel(run!.Jobs.FirstOrDefault(job => job.State == WorkflowJobState.Waiting)?.Step),
                GuidedAction.Continue when remaining > 0 => $"ทำต่อ {remaining} หน้า",
                GuidedAction.Continue => "ทำงานต่อ",
                GuidedAction.RevealReview => "ตรวจหน้าที่เหลือ",
                GuidedAction.Settings => "ตั้งค่า Google",
                GuidedAction.Followup => "อ่านและแปลต่อ",
                GuidedAction.Export => "ส่งออกภาพ",
                GuidedAction.LaunchAssistant when HasActiveAssistantSession => "ผู้ช่วยเปิดอยู่",
                GuidedAction.LaunchAssistant => startButtonLabel,
                GuidedAction.Start => startButtonLabel,
                _ => "กำลังเตรียม…"
            };
            var showAssistantMenu = (_guidedAction == GuidedAction.LaunchAssistant || HasActiveAssistantSession) && GuidedPrimary.IsVisible;
            GuidedAssistantMenuButton.IsVisible = showAssistantMenu;
            GuidedAssistantMenuButton.IsEnabled = showAssistantMenu && !blocked;
            GuidedPrimary.Classes.Set("split-primary", showAssistantMenu);
            ApplyGuidedPrimarySlotWidth();
            AssistantDisconnectItem.IsVisible = HasActiveAssistantSession;
            AssistantDisconnectItem.IsEnabled = !_mcpBusy && !busy;
            AssistantPrepLocalItem.IsEnabled = !HasActiveAssistantSession && plan.PrepPages.Length > 0 && !blocked && BatchAvailable;
            AssistantPolishItem.IsVisible = polishCount > 0;
            AssistantPolishItem.IsEnabled = !HasActiveAssistantSession && IsMcpEnabled && polishCount > 0 && !blocked && !_mcpBusy && !_launchingAssistant;
            AssistantCopyPromptItem.IsEnabled = !HasActiveAssistantSession && !Document.Pages.IsEmpty && !blocked;
            AssistantOpenSettingsItem.IsEnabled = !blocked;
            CopyAntigravityPromptButton.IsVisible = false;
            SetWorkspaceSurfaceVisible(GuidedReviewPanel, focusNote is not null || active && review is not null && !busy, offsetX: 6);
            GuidedReviewTitle.Text = focusNote is not null ? "ตรวจจุดที่เลือก" : review is null ? "" : "ตรวจผล · " + WorkflowWindow.Step(review.Step);
            GuidedReviewHint.Text = review?.Step == WorkflowStep.Detect
                ? "ลากกรอบเพื่อย้ายหรือปรับขนาด"
                : review?.Step == WorkflowStep.Read && run!.Recipe.Reader != ReadingEngine.Google
                ? "แก้ข้อความ ข้ามกรอบ หรืออ่านต่อด้วย Google"
                : "เลือกหน้าแล้วตรวจผลด้านล่าง";
            GuidedAddRegion.IsVisible = GuidedDeleteRegion.IsVisible = review?.Step == WorkflowStep.Detect;
            GuidedDeleteRegion.IsEnabled = Document.SelectedRegionId is not null;
            GuidedReviewPage.Content = focusNote is not null ? "ยืนยันจุดนี้" : "ยืนยันหน้านี้";
            GuidedReviewPage.IsEnabled = (focusNote is not null || selected is not null) && !blocked;
            RefreshGuidedNotes(postReview, focusNote, blocked);
            var showDraft = active && review?.Step != WorkflowStep.Detect && selected is not null && !busy;
            SetWorkspaceSurfaceVisible(GuidedDraftScroll, showDraft, offsetX: 6);
            if (showDraft)
            {
                PropertiesPane.IsVisible = LayersPane.IsVisible = SearchPane.IsVisible = StoryPane.IsVisible = false;
                QueueGuidedReview(selected!);
                if (ReferenceEquals(selected, _automationReviewJob) && selected!.Step == WorkflowStep.Read &&
                    _automationReviewPayload is { } reading && Document.SelectedRegionId is { } regionId &&
                    _automationWindow?.ReviewBody.Children.OfType<ComboBox>().FirstOrDefault() is { } picker)
                {
                    var index = Array.FindIndex(reading.Readings, r => r.Target.RegionId == regionId);
                    if (index >= 0 && picker.SelectedIndex != index) picker.SelectedIndex = index;
                }
            }
            else if (_guidedAttached && !LayersPane.IsVisible && !SearchPane.IsVisible && !StoryPane.IsVisible) PropertiesPane.IsVisible = true;
            if (!showDraft) _guidedQueuedReview = null;
            if (_reviewOpenedInspector && !showDraft && review is null && focusNote is null && !Canvas.GestureActive)
            {
                _reviewOpenedInspector = false;
                RestorePreferredInspector();
            }
            if (active && review?.Step == WorkflowStep.Detect && !busy && !Canvas.RegionMode && !Canvas.IsPanActive) Canvas.RegionMode = true;
            GuidedProgressCount.IsVisible = runningAutomation;
            SetWorkspaceSurfaceVisible(GuidedProgress, runningAutomation);
            var showActivity = _guidedPreparingWork || runningAutomation || canCancelManual;
            UpdateGuidedActivity(showActivity);
            var currentStage = runningAutomation ? _automationActive?.Step : null;
            var announce = !showActivity || currentStage != _guidedAnnouncedStage;
            _guidedAnnouncedStage = currentStage;
            AutomationProperties.SetLiveSetting(GuidedStatus, announce ? AutomationLiveSetting.Polite : AutomationLiveSetting.Off);
            var status = run is null ? TranslationStatus.Text ?? "" : "";
            if (run is not null)
            {
                var waiting = run.Jobs.Where(j => j.WorkspaceReview || j.State == WorkflowJobState.Review)
                    .Select(j => j.PageId).Distinct().Count();
                var failedPages = run.Jobs.Where(j => j.State == WorkflowJobState.Failed && presentPages.Contains(j.PageId))
                    .Select(j => j.PageId).Distinct().Count();
                if (runningAutomation)
                {
                    var finished = run.Jobs.Count(j => j.State is not (WorkflowJobState.Waiting or WorkflowJobState.Running));
                    GuidedProgress.Maximum = run.Jobs.Count;
                    GuidedProgress.Value = finished;
                    GuidedProgressCount.Text = $"ผ่านคิว {finished}/{run.Jobs.Count}";
                }
                var readySummary = ready is { Count: > 0 } ? $"พร้อมส่งออก {ready.Count} หน้า" : "";
                var failedSummary = failedPages > 0 ? $"ไม่สำเร็จ {failedPages} หน้า" : "";
                var reviewSummary = Math.Max(waiting, reviewPages) is > 0 and var pagesToReview
                    ? $"รอตรวจ {pagesToReview} หน้า" : "";
                status = runningAutomation
                    ? _automationActive is { } progress
                        ? $"กำลัง{WorkflowWindow.Step(progress.Step)} · หน้า {Array.IndexOf(run.Pages, progress.PageId) + 1}/{run.Pages.Length}"
                        : "กำลังเตรียมงาน"
                    : review is not null ? JoinGuidedStatus($"ยืนยันผลทั้งชุด · {reviewSummary}", failedSummary)
                    : failedPages > 0 && run.Next() is null ? JoinGuidedStatus(readySummary, failedSummary, reviewSummary)
                    : run is { SingleStep: true, Complete: true } ? SingleStepSummary(run)
                    : outputIssue is not null ? JoinGuidedStatus(readySummary, reviewSummary, $"{postReview.Length} จุดที่ต้องตรวจ")
                    : postReview.Length > 0 ? JoinGuidedStatus(readySummary, $"{postReview.Length} จุดที่ต้องตรวจ")
                    : followup ? JoinGuidedStatus(readySummary, "พร้อมอ่านและแปลต่อ")
                    : run.Complete && pageCount > 0 ? $"พร้อมเริ่มอีก {pageCount} หน้า"
                    : run.Complete ? (readySummary.Length > 0 ? readySummary : "จบรอบแล้ว")
                    : run.Stopped ? JoinGuidedStatus($"พักงาน · เหลือ {remaining} หน้า", failedSummary)
                    : JoinGuidedStatus(readySummary, failedSummary, reviewSummary);
            }
            if (Document.Pages.IsEmpty) status = "";
            else if (_launchingAssistant) status = "กำลังเตรียมผู้ช่วย…";
            else if (_assistantSession is { } assistant && !active && !busy)
                status = assistant.Plan.Mode == AssistantRunMode.Polish
                    ? assistant.Connected ? $"ตรวจอัตโนมัติ {assistant.Plan.Reviewed(Document.Pages)}/{assistant.Plan.PageIds.Length} หน้า · ปรับแล้ว {assistant.Plan.Adjusted(Document.Pages)} หน้า" : assistant.Status
                    : assistant.Connected && !HasPendingAssistantWork(assistant.Plan) ? "ผู้ช่วยแปลครบแล้ว" : assistant.Status;
            else if (_mcpBusy && !runningAutomation) status = "ผู้ช่วยกำลังส่งผล…";
            else if (run is not { SingleStep: true, Complete: true } && prerequisite.Length != 0) status = prerequisite;
            else if (!active && !busy && blockingReview is null && _guidedAction == GuidedAction.LaunchAssistant && plan.AssistantPendingCount > 0)
                status = $"พร้อมแปลด้วยผู้ช่วย {plan.AssistantPendingCount} หน้า";
            else if (run is not { SingleStep: true, Complete: true } && !active && !busy && blockingReview is null && (followup || pageCount > 0))
            {
                var nextRecipe = followup ? GuidedFollowupRecipe(run!) : startRecipe;
                if (nextRecipe is { Translate: not StepPolicy.Skip, Images: ImageInputMode.Page } && !dualLocalPath)
                    status = "รอบนี้จะส่งภาพเต็มหน้าให้ Gemini เพื่อแปล";
                else if (UsesMcpTranslationPath && mcpPendingCount > 0)
                    status = $"พร้อมแปลด้วยผู้ช่วย {mcpPendingCount} หน้า";
                else if (!GuidedPrimary.IsVisible && Document.Pages.Length != 0)
                    status = "เลือกทำขั้นเดียว หรือปรับขั้นตอน";
                else if (run is null && !string.IsNullOrWhiteSpace(TranslationStatus.Text))
                    status = TranslationStatus.Text;
                else if (run is null)
                    status = "";
            }
            if (_guidedPreparingWork) status = "กำลังเตรียมงาน";
            if (runningAutomation && !canPause) status = "กำลังพักงาน";
            GuidedStatus.Classes.Set("Warning", prerequisite.Length != 0 || failed > 0 && !runningAutomation);
            if (run == null && _assistantSession == null && !_launchingAssistant && !busy && !active && !blocked && (reviews > 0 || pageWork.Any(p => p.HasEvidence) && pageCount > 0) &&
                prerequisite.Length == 0 && focusNote == null)
            {
                var disclosure = launchAssistant ? "ผู้ช่วยแปล" :
                    startRecipe.Translate != StepPolicy.Skip && work.Any(f => f.Translate == WorkState.Pending || f.Read == WorkState.Pending)
                    ? startRecipe.Images == ImageInputMode.Page ? "Google · ข้อความและภาพหน้า" : "Google · ข้อความ"
                    : "ในเครื่อง";
                if (startRecipe.Reader == ReadingEngine.Google && startRecipe.Read != StepPolicy.Skip)
                    disclosure = "Google · ภาพอ่านต้นฉบับและข้อความ";
                status = $"ทำได้ {work.Count(f => f.Pending)} กรอบ · ตรวจ {reviews} · {disclosure}";
            }
            GuidedStatus.Text = status;
            var timing = !busy && run is not null
                ? string.Join('\n', new[] { WorkflowTimeLabel(run, separator: ""), WorkflowTimingDetails(run) }.Where(part => part.Length > 0))
                : "";
            ToolTip.SetTip(GuidedStatus, timing.Length > 0 ? $"{status}\n{timing}" : null);
            RefreshGuidedPageLabels(run, postReview, ready);
            RefreshGuidedExportMenu(ready);
            RefreshImportAvailability();
            RefreshPageCommands();
            UpdateGuidedTaskbarCompact();
        }
        finally { _guidedSync = false; }
    }

    private void RefreshGuidedPageLabels(WorkflowRun? run, IReadOnlyList<WorkflowNote> notes, IReadOnlySet<Guid>? ready)
    {
        var entries = PageList.Items.OfType<PageListEntry>().ToArray();
        var labels = new Dictionary<Guid, string>();
        if (run is not null)
        {
            foreach (var id in run.CompletedPages)
                labels[id] = ready is null ? "เสร็จแล้ว" : ready.Contains(id) ? "พร้อมส่งออก" : "ตรวจทาน";
            foreach (var group in run.Jobs.GroupBy(j => j.PageId))
            {
                labels[group.Key] = group.Any(j => j.WorkspaceReview || j.State == WorkflowJobState.Review) ? "รอตรวจ"
                    : group.Any(j => j.State == WorkflowJobState.Failed) ? "ไม่สำเร็จ"
                    : group.Any(j => j.State == WorkflowJobState.Running) ? "กำลังทำ"
                    : group.All(j => j.State is WorkflowJobState.Applied or WorkflowJobState.Skipped)
                        ? ready?.Contains(group.Key) == true ? "พร้อมส่งออก" : ready is null || run.SingleStep ? "เสร็จแล้ว" : "ตรวจทาน"
                        : "";
            }
            foreach (var note in notes)
                if (labels.GetValueOrDefault(note.PageId) is "" or "เสร็จแล้ว" or null) labels[note.PageId] = "ตรวจทาน";
        }
        var updated = entries.Select(entry =>
        {
            var status = labels.GetValueOrDefault(entry.Id, "");
            return entry.Status == status ? entry : entry with { Status = status };
        }).ToArray();
        if (entries.SequenceEqual(updated)) return;
        var refreshing = _refreshing; _refreshing = true;
        try { PageList.ItemsSource = updated; PageList.SelectedItem = updated.FirstOrDefault(p => p.Id == Document.SelectedPageId); }
        finally { _refreshing = refreshing; }
    }

    private void QueueGuidedReview(WorkflowJob job)
    {
        if (ReferenceEquals(_guidedQueuedReview, job)) return;
        _guidedQueuedReview = job;
        var previous = _guidedReviewWork;
        async Task SelectAsync()
        {
            await previous;
            if (_closed || !ReferenceEquals(_guidedQueuedReview, job) || _automationRun is not { } run || job.PageId != Document.SelectedPageId || job.State != WorkflowJobState.Review) return;
            var window = EnsureAutomationWindow();
            window.SelectJob(run.Jobs.IndexOf(job));
            await ShowAutomationReviewAsync(run.Jobs.IndexOf(job));
            if (job.Step == WorkflowStep.Read && _automationReviewPayload is { } payload)
            {
                var reader = ReadingEngineChoice.For(run.Recipe.Reader).Label;
                GuidedReviewHint.Text = $"{reader} · อ่านได้ {payload.Readings.Count(r => r.Status == "readable")} · ต้องตรวจ {payload.Readings.Count(r => r.Status != "readable")} กรอบ";
            }
            else GuidedReviewHint.Text = $"{WorkflowWindow.Step(job.Step)} · {WorkflowWindow.DisplayMessage(job.Error)}";
        }
        _guidedReviewWork = AutomationActionAsync(SelectAsync);
    }

    private async Task PrepareWorkspaceReviewAsync()
    {
        if (_automationRun is not { InWorkspace: true, Ended: false } run) return;
        AttachGuidedReview(true);
        _guidedApplying = true;
        try
        {
            foreach (var job in run.Jobs.Where(j => j.Step == WorkflowStep.Detect && j.State == WorkflowJobState.Review).ToArray())
            {
                // Publish detections as an undoable edit, then keep an explicit,
                // persisted barrier while the owner edits those same live regions.
                if (ApplyAutomationDraft(job, LoadAutomationDraft(job))) job.WorkspaceReview = true;
            }
        }
        finally { _guidedApplying = false; }
        var first = run.Jobs.FirstOrDefault(j => j.WorkspaceReview || j.State == WorkflowJobState.Review);
        if (first is not null)
        {
            _reviewOpenedInspector = true;
            SetInspectorDocked(true);
        }
        if (first is not null && !run.Jobs.Any(j => j.PageId == Document.SelectedPageId && (j.WorkspaceReview || j.State == WorkflowJobState.Review)))
            Document.SelectPage(first.PageId);
        if (first?.Step == WorkflowStep.Detect)
        {
            Canvas.RegionMode = true;
            if (Document.SelectedPage?.Regions.FirstOrDefault() is { } region)
            {
                Document.SelectRegion(region.Id);
                ShowCanvasReviewCue(new(region.X, region.Y, region.Width, region.Height));
            }
        }
        else if (run.Complete && run.Recipe.Translate != StepPolicy.Skip)
        {
            Canvas.RegionMode = false;
            if (Document.SelectedText is null && Document.SelectedPage?.Texts.FirstOrDefault() is { } lettering) Document.SelectText(lettering.Id);
        }
        await CheckpointAutomationAsync(); RefreshGuidedWorkflow();
        await _guidedReviewWork;
    }

    private static bool GuidedFollowup(WorkflowRun run) => !run.SingleStep && run.Recipe.Translate == StepPolicy.Skip &&
        (run.Recipe.Detect != StepPolicy.Skip || run.Recipe.Read != StepPolicy.Skip);

    private static WorkflowRecipe GuidedFollowupRecipe(WorkflowRun run) => run.Recipe with
    {
        Detect = StepPolicy.Skip, Read = run.Recipe.Read == StepPolicy.Skip ? StepPolicy.Automatic : StepPolicy.Skip,
        Translate = StepPolicy.Automatic, Clean = StepPolicy.Automatic, Fit = StepPolicy.Automatic
    };

    private WorkflowNote? BlockingGuidedReview(WorkflowRun? run, IReadOnlySet<Guid>? ready, IEnumerable<WorkflowNote> notes)
    {
        if (run is not { SingleStep: false, Complete: true, Ended: false } || ready is null) return null;
        var scoped = GuidedPages.ToHashSet();
        var pending = notes.Where(note => scoped.Contains(note.PageId) && !ready.Contains(note.PageId)).ToArray();
        return pending.FirstOrDefault(note => run.Jobs.Any(job => job.PageId == note.PageId && job.Step == note.Step && job.Error == note.Message))
            ?? pending.FirstOrDefault();
    }

    private GuidedStartPlan ResolveGuidedStartPlan(
        WorkflowRecipe recipe, Guid[] scopedPages, Guid[] pendingPages, int mcpPendingCount, bool dualLocalPath, bool? translated = null)
    {
        if (!dualLocalPath || recipe.Translate == StepPolicy.Skip)
        {
            var first = Enum.GetValues<WorkflowStep>().FirstOrDefault(s => recipe.Policy(s) != StepPolicy.Skip);
            var startLabel = first == WorkflowStep.Detect && recipe.Translate != StepPolicy.Skip ? "เริ่มงาน" : WorkflowWindow.Step(first);
            return new(pendingPages, recipe, $"{startLabel} {pendingPages.Length} หน้า", false, false, [], recipe, 0);
        }

        var pagesById = Document.Pages.ToDictionary(p => p.Id);
        var hasLettering = translated ?? (PolishPages(scopedPages).Length > 0);
        var prepRecipe = recipe with { Translate = StepPolicy.Skip, Clean = StepPolicy.Skip, Fit = StepPolicy.Skip };
        var hasPrepStage = prepRecipe.Detect != StepPolicy.Skip || prepRecipe.Read != StepPolicy.Skip;
        var prepPages = hasPrepStage
            ? scopedPages.Where(id => pagesById.GetValueOrDefault(id) is { } page &&
                (prepRecipe.Detect != StepPolicy.Skip && NeedsDetection(page) ||
                 prepRecipe.Read != StepPolicy.Skip && page.Regions.Any(r => FrameWork.NeedsRead(page, r) && !(IsMcpEnabled && _automationRun?.Notes.Any(note =>
                        note.PageId == id && note.RegionId == r.Id && note.Step == WorkflowStep.Read) == true)))).ToArray()
            : [];

        var finishRecipe = recipe with { Detect = StepPolicy.Skip, Read = StepPolicy.Skip, Translate = StepPolicy.Skip };
        var hasFinishStage = finishRecipe.Clean != StepPolicy.Skip || finishRecipe.Fit != StepPolicy.Skip;
        var finishPages = hasFinishStage
            ? scopedPages.Where(id => pagesById.GetValueOrDefault(id) is { } page &&
                page.Texts.Any(t => !string.IsNullOrWhiteSpace(t.Text)) &&
                (finishRecipe.Clean != StepPolicy.Skip && page.Regions.Any(r => Cleaning.LocalClean.NeedsClean(page, r)) ||
                 finishRecipe.Fit != StepPolicy.Skip && FrameWork.ForPage(page, recipe).Any(f => f.Fit == WorkState.Pending))).ToArray()
            : [];

        if (UsesMcpTranslationPath)
        {
            if (!IsGoogleApiEnabled) prepRecipe = AssistantRunPlan.LocalPrep(recipe);
            var prepSet = prepPages.ToHashSet();
            var reviewPrepPages = (recipe.Detect == StepPolicy.Review || recipe.Read == StepPolicy.Review)
                ? scopedPages.Where(id => prepSet.Contains(id) &&
                    pagesById.GetValueOrDefault(id) is { } page &&
                    (recipe.Read == StepPolicy.Review || recipe.Detect == StepPolicy.Review && NeedsDetection(page))).ToArray()
                : [];
            if (reviewPrepPages.Length > 0)
                return new(reviewPrepPages, prepRecipe, $"เตรียมตรวจ {reviewPrepPages.Length} หน้า", false, false, prepPages, prepRecipe, 0);

            var assistantPages = scopedPages.Where(id =>
            {
                var page = pagesById.GetValueOrDefault(id);
                return page is not null && AssistantNextStep(page, recipe) is not null;
            }).ToArray();

            if (assistantPages.Length > 0)
            {
                var translationCount = assistantPages.Length;
                if (recipe.Translate == StepPolicy.Automatic && recipe.Clean != StepPolicy.Review &&
                    recipe.Fit != StepPolicy.Review && finishPages.Length > 0)
                {
                    var remaining = assistantPages.Concat(finishPages).ToHashSet();
                    assistantPages = scopedPages.Where(remaining.Contains).ToArray();
                }
                var label = translationCount != assistantPages.Length
                    ? $"ผู้ช่วยทำต่อ {assistantPages.Length} หน้า"
                    : hasLettering ? $"ผู้ช่วยแปลต่อ {assistantPages.Length} หน้า"
                    : $"แปลด้วยผู้ช่วย {assistantPages.Length} หน้า";
                var localPrep = AssistantRunPlan.LocalPrep(recipe);
                return new(assistantPages, localPrep, label, true, false, prepPages, localPrep, translationCount);
            }

            if (finishPages.Length > 0)
            {
                var label = finishRecipe.Clean != StepPolicy.Skip && finishRecipe.Fit != StepPolicy.Skip
                    ? $"ลบและจัดข้อความ {finishPages.Length} หน้า"
                    : $"{WorkflowWindow.Step(finishRecipe.Clean != StepPolicy.Skip ? WorkflowStep.Clean : WorkflowStep.Fit)} {finishPages.Length} หน้า";
                return new(finishPages, finishRecipe, label, false, false, [], prepRecipe, 0);
            }

            var allResolvedWithoutTexts = scopedPages.Length > 0 && scopedPages.All(id =>
                pagesById.GetValueOrDefault(id) is { } page && IsResolvedWithoutTexts(page));
            if (allResolvedWithoutTexts || hasLettering && (mcpPendingCount == 0 || recipe.Read == StepPolicy.Skip))
                return new([], finishRecipe, "ส่งออกภาพ", false, true, [], prepRecipe, 0);

            var fallbackRecipe = recipe with { Translate = StepPolicy.Skip };
            var fallbackFirst = Enum.GetValues<WorkflowStep>().FirstOrDefault(s => fallbackRecipe.Policy(s) != StepPolicy.Skip);
            return new(pendingPages, fallbackRecipe, $"{WorkflowWindow.Step(fallbackFirst)} {pendingPages.Length} หน้า", false, false, prepPages, prepRecipe, 0);
        }

        if (prepPages.Length > 0)
        {
            var first = prepRecipe.Detect != StepPolicy.Skip ? WorkflowStep.Detect : WorkflowStep.Read;
            var label = first == WorkflowStep.Detect ? "เริ่มงาน" : WorkflowWindow.Step(first);
            return new(prepPages, prepRecipe, $"{label} {prepPages.Length} หน้า", false, false, prepPages, prepRecipe, 0);
        }

        if (finishPages.Length > 0)
        {
            var label = finishRecipe.Clean != StepPolicy.Skip && finishRecipe.Fit != StepPolicy.Skip
                ? $"ลบและจัดข้อความ {finishPages.Length} หน้า"
                : $"{WorkflowWindow.Step(finishRecipe.Clean != StepPolicy.Skip ? WorkflowStep.Clean : WorkflowStep.Fit)} {finishPages.Length} หน้า";
            return new(finishPages, finishRecipe, label, false, false, [], prepRecipe, 0);
        }

        var allLocalResolved = scopedPages.Length > 0 && scopedPages.All(id =>
            pagesById.GetValueOrDefault(id) is { } page && IsResolvedWithoutTexts(page));
        if (allLocalResolved || hasLettering && mcpPendingCount == 0)
            return new([], finishRecipe, "ส่งออกภาพ", false, true, [], prepRecipe, 0);

        var localOnlyRecipe = recipe with { Translate = StepPolicy.Skip };
        var localFirst = Enum.GetValues<WorkflowStep>().FirstOrDefault(s => localOnlyRecipe.Policy(s) != StepPolicy.Skip);
        return new(pendingPages, localOnlyRecipe, $"{WorkflowWindow.Step(localFirst)} {pendingPages.Length} หน้า", false, false, prepPages, prepRecipe, 0);
    }

    private string GuidedPrerequisite(WorkflowRecipe recipe, bool explicitGoogleTranslate = false)
    {
        try { return AutomationPrerequisite(recipe, ActiveGoogleProfileId, explicitGoogleTranslate); }
        catch (Exception ex) when (IsSettingsError(ex)) { return "ตรวจการตั้งค่า Google ก่อนเริ่มงาน"; }
    }

    internal async Task ContinueGuidedWorkflowAsync()
    {
        if (IsProcessing || _automationRun is not { InWorkspace: true, Ended: false } run) return;
        CommitPendingEdits(); await _guidedReviewWork; await FlushAutomationDraftAsync();
        var pending = run.Jobs.FirstOrDefault(j => j.WorkspaceReview || j.State == WorkflowJobState.Review);
        if (pending is null && run.Jobs.Any(j => j.State == WorkflowJobState.Failed)) run.RetryFailed();
        if (pending is not null)
        {
            foreach (var job in run.Jobs.Where(j => j.Step == pending.Step && j.State == WorkflowJobState.Review).ToArray())
            {
                EnsureAutomationWindow().SelectJob(run.Jobs.IndexOf(job));
                await ShowAutomationReviewAsync(run.Jobs.IndexOf(job));
                await AcceptAutomationReviewAsync();
                if (job.State != WorkflowJobState.Applied)
                {
                    Document.SelectPage(job.PageId);
                    Notify(ActivityForStep(job.Step), Controls.ToastKind.Warning, "ใช้ผลหน้านี้ไม่ได้",
                        details: string.IsNullOrWhiteSpace(job.Error) ? "เปิดผลหน้านี้แล้วลองยืนยันอีกครั้ง" : WorkflowWindow.DisplayMessage(job.Error));
                    return;
                }
            }
            foreach (var job in run.Jobs.Where(j => j.Step == pending.Step && j.WorkspaceReview)) job.WorkspaceReview = false;
            await CheckpointAutomationAsync();
        }
        _guidedQueuedReview = null;
        await ContinueAutomationAsync();
    }

    private async Task GuidedCommandAsync(Func<Task> action)
    {
        if (_guidedCommandRunning) return;
        _guidedCommandRunning = true; RefreshGuidedWorkflow();
        try { await AutomationActionAsync(action); }
        finally { _guidedCommandRunning = false; RefreshGuidedWorkflow(); }
    }

    private GuidedAction SelectGuidedAction(bool running, bool canStop, bool active, bool hasBlockingReview,
        bool needsSettings, bool hasFollowup, bool completed, bool launchAssistant)
    {
        if (running) return GuidedAction.Pause;
        if (_guidedPreparingWork) return GuidedAction.None;
        if (canStop) return GuidedAction.StopManual;
        if (active) return GuidedAction.Continue;
        if (hasBlockingReview) return GuidedAction.RevealReview;
        if (needsSettings) return GuidedAction.Settings;
        if (hasFollowup) return GuidedAction.Followup;
        if (completed) return GuidedAction.Export;
        if (launchAssistant) return GuidedAction.LaunchAssistant;
        return GuidedAction.Start;
    }

    private int GuidedPrimarySamplePages =>
        Document.Pages.Length switch
        {
            >= 1000 => 9999,
            >= 100 => 999,
            >= 10 => 99,
            _ => 9
        };

    internal double MeasureGuidedPrimaryWidth(string? caption)
    {
        if (string.IsNullOrEmpty(caption)) return 0;
        var typeface = new Typeface(GuidedPrimary.FontFamily, GuidedPrimary.FontStyle, GuidedPrimary.FontWeight, GuidedPrimary.FontStretch);
        var width = new FormattedText(caption, CultureInfo.CurrentCulture, GuidedPrimary.FlowDirection,
            typeface, GuidedPrimary.FontSize, null).Width;
        return Math.Ceiling(width + GuidedPrimary.Padding.Left + GuidedPrimary.Padding.Right +
            GuidedPrimary.BorderThickness.Left + GuidedPrimary.BorderThickness.Right);
    }

    private void UpdateGuidedPrimaryWidth()
    {
        var sample = GuidedPrimarySamplePages;
        _guidedPrimarySamplePages = sample;
        var captions = Enum.GetValues<WorkflowStep>().SelectMany(step => new[]
        {
            ReviewContinuationLabel(step),
            $"{WorkflowWindow.Step(step)} {sample} หน้า"
        }).Concat([$"แปลด้วยผู้ช่วย {sample} หน้า", $"ผู้ช่วยแปลต่อ {sample} หน้า", $"ลบและจัดข้อความ {sample} หน้า", $"เตรียมตรวจ {sample} หน้า"]);
        _guidedPrimaryBaseMinWidth = captions.Max(MeasureGuidedPrimaryWidth);
        ApplyGuidedPrimarySlotWidth();
    }

    private void ApplyGuidedPrimarySlotWidth()
    {
        if (_guidedPrimaryBaseMinWidth <= 0 || _guidedPrimarySamplePages != GuidedPrimarySamplePages)
        {
            UpdateGuidedPrimaryWidth();
            return;
        }
        var splitExtra = GuidedAssistantMenuButton.IsVisible
            ? GuidedAssistantMenuButton.Width + GuidedAssistantMenuButton.Margin.Left
            : 0;
        GuidedPrimary.MinWidth = Math.Max(0, _guidedPrimaryBaseMinWidth - splitExtra);
        UpdateGuidedTaskbarCompact();
    }

    private static string ReviewContinuationLabel(WorkflowStep? nextStep) =>
        nextStep switch
        {
            WorkflowStep.Detect => "ยืนยันแล้วตรวจกรอบต่อ",
            WorkflowStep.Read => "ยืนยันแล้วอ่านต่อ",
            WorkflowStep.Translate => "ยืนยันแล้วแปลต่อ",
            WorkflowStep.Clean => "ยืนยันแล้วลบข้อความต่อ",
            WorkflowStep.Fit => "ยืนยันแล้วจัดข้อความต่อ",
            _ => "ยืนยันผล"
        };

    private static string JoinGuidedStatus(params ReadOnlySpan<string> parts)
    {
        var count = 0;
        var length = 0;
        foreach (var part in parts)
        {
            if (part.Length == 0) continue;
            if (count++ > 0) length += 3;
            length += part.Length;
        }
        if (count == 0) return "";
        if (count == 1)
        {
            foreach (var part in parts)
                if (part.Length > 0) return part;
        }
        var builder = new StringBuilder(length);
        var appended = false;
        foreach (var part in parts)
        {
            if (part.Length == 0) continue;
            if (appended) builder.Append(" · ");
            builder.Append(part);
            appended = true;
        }
        return builder.ToString();
    }

    private async void GuidedPrimaryClicked(object? sender, RoutedEventArgs e)
    {
        if (!GuidedPrimary.IsEffectivelyVisible || !GuidedPrimary.IsEffectivelyEnabled) return;
        var action = _guidedAction;
        if (action == GuidedAction.Pause)
        {
            _automationCancellation?.Cancel();
            RefreshGuidedWorkflow();
            return;
        }
        if (action == GuidedAction.StopManual) { CancelTranslationClicked(sender, e); return; }
        await GuidedCommandAsync(async () =>
        {
            var run = CurrentGuidedRun;
            switch (action)
            {
                case GuidedAction.Continue:
                    await ContinueGuidedWorkflowAsync(); break;
                case GuidedAction.RevealReview:
                    if (run is not null &&
                        BlockingGuidedReview(run, run.ReadyPageIds(Document.Pages), AvailableGuidedNotes(run)) is { } issue)
                        RevealGuidedNote(issue);
                    break;
                case GuidedAction.Settings:
                    TranslationSettingsClicked(null, e); break;
                case GuidedAction.Export:
                    ExportButton.Flyout?.ShowAt(GuidedPrimary); break;
                case GuidedAction.Followup when run is not null:
                    await StartGuidedPagesAsync(run.Pages.ToHashSet(), GuidedFollowupRecipe(run), e); break;
                case GuidedAction.LaunchAssistant:
                    await LaunchAssistantClickedAsync(); break;
                case GuidedAction.Start:
                    var dualLocalPath = UsesMcpTranslationPath || IsLocalOnlyMode;
                    var scopedPages = GuidedPages;
                    var mcpPending = IsMcpEnabled ? CountMcpTranslationPendingPages(scopedPages) : 0;
                    var plan = ResolveGuidedStartPlan(GuidedRecipe, scopedPages, GuidedPendingPages, mcpPending, dualLocalPath);
                    await StartGuidedPagesAsync(plan.Pages.ToHashSet(), plan.Recipe, e, _guidedReplace, _guidedCompare);
                    break;
            }
        });
    }

    private async void AssistantPrepLocalClicked(object? sender, RoutedEventArgs e)
    {
        GuidedAssistantMenuButton.Flyout?.Hide();
        if (IsProcessing || Document.Pages.IsEmpty) return;
        await GuidedCommandAsync(async () =>
        {
            var scopedPages = GuidedPages;
            var mcpPending = IsMcpEnabled ? CountMcpTranslationPendingPages(scopedPages) : 0;
            var plan = ResolveGuidedStartPlan(GuidedRecipe, scopedPages, GuidedPendingPages, mcpPending, UsesMcpTranslationPath || IsLocalOnlyMode);
            if (plan.PrepPages.Length == 0) return;
            await StartGuidedPagesAsync(plan.PrepPages.ToHashSet(), plan.PrepRecipe, e);
        });
    }

    private void AssistantOpenSettingsClicked(object? sender, RoutedEventArgs e)
    {
        GuidedAssistantMenuButton.Flyout?.Hide();
        TranslationSettingsClicked(AppSettingsButton, e);
        if (_applicationSettingsWindow is { IsVisible: true } settings)
        {
            settings.Categories.SelectedIndex = SettingsWindow.McpCategoryIndex;
            settings.Categories.Focus();
        }
    }

    private async Task StartGuidedPagesAsync(HashSet<Guid> pages, WorkflowRecipe recipe, RoutedEventArgs e,
        bool replace = false, bool compare = false)
    {
        if (pages.Count == 0) return;
        if (GuidedPrerequisite(recipe).Length != 0) { TranslationSettingsClicked(null, e); return; }
        try { await StartAutomationAsync(pages, recipe, replace, compare, inWorkspace: true); }
        catch (Exception ex) when (IsSettingsError(ex) || ex is Translation.TranslationException)
        {
            Notify(Controls.ToastActivity.Workflow, Controls.ToastKind.Error, "เริ่มงานไม่สำเร็จ",
                details: ex is Translation.TranslationException or InvalidDataException ? ex.Message : FileToastDetails(ex));
        }
    }

    private void GuidedCustomizeClicked(object? sender, RoutedEventArgs e)
    {
        GuidedOptions.Flyout?.Hide();
        OpenGuidedSetup(choosingPages: false);
    }

    private void OpenGuidedSetup(bool choosingPages)
    {
        if (IsProcessing || _automationRun is { InWorkspace: true, Ended: false, Complete: false }) return;
        _guidedSetup = true;
        var window = EnsureAutomationWindow(); window.ConfigureForWorkspace();
        var selected = choosingPages && GuidedScope.SelectedIndex != 2 ? new HashSet<Guid>() : GuidedPages.ToHashSet();
        window.ShowSetup(Document.Pages.Select((p, i) => new WorkflowPageChoice(p.Id, $"{i + 1} · {p.Name}")),
            selected, GuidedRecipe, choosingPages, _guidedReplace, _guidedCompare);
        ShowAutomationWindow();
    }
    private void GuidedScopeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_guidedReady || _guidedSync) return;
        if (GuidedScope.SelectedIndex == 3)
        {
            // Keep the previous scope active until the user applies a page selection.
            var previous = e.RemovedItems.Count > 0 ? GuidedScope.Items.IndexOf(e.RemovedItems[0]) : 0;
            _guidedSync = true;
            GuidedScope.SelectedIndex = Math.Max(0, previous);
            _guidedSync = false;
            OpenGuidedSetup(choosingPages: true);
            return;
        }
        PrepareGuidedNewRun();
        RefreshGuidedWorkflow();
    }
    private void GuidedDetectStopChanged(object? sender, RoutedEventArgs e)
    {
        if (!_guidedReady || _guidedSync) return;
        PrepareGuidedNewRun();
        var recipe = GuidedRecipe with { Detect = GuidedDetectStop.IsChecked == true ? StepPolicy.Review : StepPolicy.Automatic };
        _guidedRecipe = recipe; Document.UpdateWorkflow(recipe); RefreshGuidedWorkflow();
    }
    private void GuidedReaderChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_guidedReady || _guidedSync || GuidedReader.SelectedItem is not ReadingEngineChoice choice) return;
        PrepareGuidedNewRun();
        _guidedRecipe = GuidedRecipe with { Reader = choice.Engine };
        Document.UpdateWorkflow(_guidedRecipe); RefreshGuidedWorkflow();
    }
    internal async Task ReadRemainingWithGoogleAsync()
    {
        if (IsProcessing || _automationRun is not { InWorkspace: true, Ended: false } run || run.Recipe.Reader == ReadingEngine.Google) return;
        if (!IsGoogleApiEnabled)
            throw new Translation.TranslationException("ปิด Google Gemini API อยู่ · เปิดใช้ที่แถบด้านบนหรือในการตั้งค่าก่อน");
        CommitPendingEdits(); await _guidedReviewWork; await FlushAutomationDraftAsync();
        if (string.IsNullOrWhiteSpace(ReadActiveGoogleKey()) || _applicationPreferences.EffectiveReadingModel.Length == 0)
            throw new Translation.TranslationException("ตั้ง Google API key และโมเดลอ่านภาพในการตั้งค่าก่อน");
        // Only owner-edited drafts are accepted here. Unconfirmed local guesses
        // are read again by Google; accepted/manual document sources stay intact.
        var edited = run.Jobs.Where(j => j.Step == WorkflowStep.Read && j.State == WorkflowJobState.Review)
            .Select(j => (Job: j, Payload: LoadAutomationDraft(j))).ToArray();
        if (edited.SelectMany(v => v.Payload.Readings).Any(r => r.Edited && !r.Applied && !r.Skipped && !Document.IsCurrentOcrTarget(r.Target with { DocumentId = Document.DocumentId })))
            throw new InvalidDataException("กรอบที่แก้ร่างเปลี่ยนแล้ว · ตรวจร่างก่อนอ่านต่อ");
        _guidedApplying = _applyingAutomation = true;
        try
        {
            foreach (var (job, payload) in edited)
            {
                var rows = payload.Readings.ToArray();
                var owned = rows.Where(r => r.Edited && !r.Applied && !r.Skipped && !string.IsNullOrWhiteSpace(r.Text)).ToArray();
                if (owned.Length == 0) continue;
                if (!Document.TryApplyOcrBatch(owned.Select(r => (r.Target with { DocumentId = Document.DocumentId }, r.Text)).ToArray()))
                    throw new InvalidDataException("เก็บต้นฉบับที่แก้ไม่สำเร็จ · ยังไม่ได้ส่งภาพ");
                var ids = owned.Select(r => r.Target.RegionId).ToHashSet();
                var updated = payload with { Readings = [.. rows.Select(r => ids.Contains(r.Target.RegionId) ? r with { Applied = true } : r)] };
                await SaveAutomationDraftAsync(job, updated);
                if (ReferenceEquals(job, _automationReviewJob)) _automationReviewPayload = updated;
            }
        }
        finally { _guidedApplying = _applyingAutomation = false; }
        var recipe = run.Recipe with { Reader = ReadingEngine.Google, Detect = StepPolicy.Skip };
        Document.UpdateWorkflow(GuidedRecipe with { Reader = ReadingEngine.Google });
        await StartAutomationAsync(run.Pages.ToHashSet(), recipe, run.ReplaceTranslations, compare: false, inWorkspace: true);
    }
    private async void GuidedGoogleReadClicked(object? sender, RoutedEventArgs e)
    {
        GuidedOptions.Flyout?.Hide();
        await GuidedCommandAsync(ReadRemainingWithGoogleAsync);
    }
    private void PrepareGuidedNewRun()
    {
        if (_automationRun is { InWorkspace: true, Complete: true, Ended: false } run)
        { run.Ended = true; _ = AutomationActionAsync(CheckpointAutomationAsync); }
    }
    private async void GuidedRetryClicked(object? sender, RoutedEventArgs e)
    {
        GuidedOptions.Flyout?.Hide();
        await GuidedCommandAsync(async () => { _automationRun?.RetryFailed(); await ContinueAutomationAsync(); });
    }
    private async void GuidedReviewPageClicked(object? sender, RoutedEventArgs e) => await GuidedCommandAsync(async () =>
    {
        if (_automationRun is not { InWorkspace: true } run || IsProcessing) return;
        if (HasFinishedNotes(run, false)) { await ConfirmGuidedNoteAsync(); return; }
        CommitPendingEdits(); await _guidedReviewWork;
        var job = run.Jobs.FirstOrDefault(j => j.PageId == Document.SelectedPageId && (j.WorkspaceReview || j.State == WorkflowJobState.Review));
        if (job is null) return;
        if (job.WorkspaceReview) job.WorkspaceReview = false;
        else
        {
            EnsureAutomationWindow().SelectJob(run.Jobs.IndexOf(job)); await ShowAutomationReviewAsync(run.Jobs.IndexOf(job));
            await AcceptAutomationReviewAsync(); if (job.State != WorkflowJobState.Applied) return;
        }
        await CheckpointAutomationAsync();
        var next = run.Jobs.FirstOrDefault(j => j.WorkspaceReview || j.State == WorkflowJobState.Review);
        if (next is not null)
        {
            Document.SelectPage(next.PageId);
            Canvas.Focus();
        }
        _guidedQueuedReview = null; RefreshGuidedWorkflow();
        if (run.Complete || HasFinishedNotes(run, false)) NotifyWorkflowResult(run, false);
    });
}

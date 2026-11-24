using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Views;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private bool _guidedReady, _guidedSync, _guidedSetup, _guidedAttached, _guidedApplying, _guidedReplace, _guidedCompare;
    private WorkflowRecipe? _guidedRecipe;
    private readonly HashSet<Guid> _guidedPages = [];
    private WorkflowJob? _guidedQueuedReview;
    private Task _guidedReviewWork = Task.CompletedTask;
    private bool _guidedCommandRunning;
    private Guid _guidedDocumentId;

    private WorkflowRecipe GuidedRecipe => Document.Workflow ?? _guidedRecipe ?? _applicationPreferences.Workflow;
    private Guid[] GuidedPages => GuidedScope.SelectedIndex switch
    {
        1 => Document.SelectedPageId is { } id ? [id] : [],
        2 => Document.Pages.Where(p => _guidedPages.Contains(p.Id)).Select(p => p.Id).ToArray(),
        _ => Document.Pages.Select(p => p.Id).ToArray()
    };

    private void InitializeGuidedWorkflow()
    {
        // Keep existing commands available next to the editing task, while the main
        // toolbar expresses the user's next action instead of the processing engine.
        InspectorControls.Children.Remove(SourceTextControls);
        InspectorControls.Children.Insert(0, SourceTextControls);
        InspectorControls.Children.Remove(TextStyleDivider);
        InspectorControls.Children.Insert(1, TextStyleDivider);
        foreach (var toolbar in new[] { PipelineToolbar, BatchToolbar })
        {
            if (toolbar.Parent is Panel parent) parent.Children.Remove(toolbar);
            toolbar.Orientation = Orientation.Vertical;
            GuidedAdvancedCommands.Children.Add(toolbar);
        }
        if (ModelPicker.Parent is Panel models) models.Children.Remove(ModelPicker);
        GuidedAdvancedCommands.Children.Add(new TextBlock { Text = "โมเดลแปล / Translation model", Classes = { "meta" } });
        GuidedAdvancedCommands.Children.Add(ModelPicker);
        foreach (var (button, label) in new[] {
            (DetectButton, "ตรวจกรอบหน้านี้ / Detect this page"), (OcrButton, "อ่านกรอบที่เลือก / Read selection"),
            (TranslateButton, "แปลกรอบที่เลือก / Translate selection"), (CleanButton, "ลบข้อความที่เลือก / Clean selection"),
            (RunAllButton, "ปรับขั้นตอน / Customize steps"), (CancelProcessingButton, "หยุดงาน / Stop"),
            (RetryButton, "ลองงานที่ไม่สำเร็จ / Retry"), (ReportButton, "ตรวจงานที่ค้าง / Review pending work") })
        {
            button.Classes.Remove("icon"); button.Content = label; button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Width = double.NaN;
        }
        TranslationStatus.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty && !string.IsNullOrWhiteSpace(TranslationStatus.Text))
                GuidedStatus.Text = TranslationStatus.Text;
        };
        _guidedReady = true;
        TypographyExpander.PropertyChanged += (_, e) =>
        {
            if (e.Property == Expander.IsExpandedProperty)
                FloatingToolbar.IsVisible = TypographyExpander.IsExpanded && Document.SelectedText is not null && Document.SelectedRegionId is null;
        };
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

    private static string GuidedStep(WorkflowStep step) => step switch
    {
        WorkflowStep.Detect => "ค้นหากรอบ / Detect", WorkflowStep.Read => "อ่านต้นฉบับ / Read",
        WorkflowStep.Translate => "แปลภาษา / Translate", WorkflowStep.Clean => "ลบข้อความเดิม / Clean", _ => "จัดข้อความ / Fit"
    };

    private void RefreshGuidedWorkflow()
    {
        if (!_guidedReady || _closed || _guidedSync || _guidedApplying) return;
        _guidedSync = true;
        try
        {
            if (_guidedDocumentId != Document.DocumentId)
            {
                _guidedDocumentId = Document.DocumentId; _guidedRecipe = null; _guidedPages.Clear();
                _guidedReplace = _guidedCompare = false; _guidedQueuedReview = null; GuidedScope.SelectedIndex = 0;
            }
            var run = _automationLatest && _automationRun is { InWorkspace: true } current && current.DocumentId == Document.DocumentId ? current : null;
            var active = run is { Ended: false, Complete: false };
            var busy = IsProcessing;
            var postReview = HasFinishedNotes(run, busy);
            var failed = run?.Jobs.Count(j => j.State == WorkflowJobState.Failed) ?? 0;
            var review = active ? run!.Jobs.FirstOrDefault(j => j.WorkspaceReview || j.State == WorkflowJobState.Review) : null;
            var selected = review is null ? null : run!.Jobs.FirstOrDefault(j => j.PageId == Document.SelectedPageId && j.Step == review.Step && (j.WorkspaceReview || j.State == WorkflowJobState.Review));
            var blocked = _guidedCommandRunning || _fileOperation || _importing || _settingsSaving || ClosePrompt.IsVisible || TranslationPrompt.IsVisible || BatchPrompt.IsVisible || Canvas.IsEditingSelection;
            GuidedSetupControls.IsVisible = !active;
            GuidedRunContext.IsVisible = active;
            GuidedRunContext.Text = review is not null ? $"รอตรวจ · {GuidedStep(review.Step)} · {run!.Pages.Length} หน้า"
                : busy && run is not null && _automationActive is { } job ? $"{GuidedStep(job.Step)} · {Array.IndexOf(run.Pages, job.PageId) + 1}/{run.Pages.Length} หน้า"
                : failed > 0 ? "มีงานไม่สำเร็จ / Processing failed" : "พักงานไว้ / Paused · ทำต่อจากผลเดิม";
            GuidedCustomize.IsEnabled = !busy && !active && !blocked;
            if (active) RunAllButton.IsEnabled = false;
            GuidedScope.IsEnabled = !active && !busy;
            GuidedReader.IsEnabled = !active && !busy && !blocked;
            GuidedReader.SelectedIndex = (int)GuidedRecipe.Reader;
            GuidedDetectStop.IsChecked = GuidedRecipe.Detect == StepPolicy.Review;
            GuidedGoogleRead.IsVisible = active && !busy && run!.Recipe.Reader == ReadingEngine.Local &&
                run.Jobs.Any(j => j.Step == WorkflowStep.Read && j.State is WorkflowJobState.Failed or WorkflowJobState.Review);
            GuidedGoogleRead.IsEnabled = !blocked;
            GuidedPause.IsVisible = active && busy;
            GuidedEnd.IsVisible = active && !busy;
            GuidedRetry.IsVisible = run is { Ended: false } && review is not null && !busy && failed > 0;
            var first = Enum.GetValues<WorkflowStep>().FirstOrDefault(s => GuidedRecipe.Policy(s) != StepPolicy.Skip);
            var completed = run is { Complete: true, Ended: false };
            var pageCount = GuidedPages.Length;
            GuidedPrimary.IsVisible = !busy && !Document.Pages.IsEmpty &&
                (active || completed || (pageCount > 0 && GuidedRecipe.Policy(first) != StepPolicy.Skip));
            GuidedPrimary.IsEnabled = GuidedPrimary.IsVisible && !blocked && (active || BatchAvailable);
            GuidedPrimary.Content = active && review?.Step == WorkflowStep.Detect && run!.Recipe.Translate != StepPolicy.Skip ? "ใช้กรอบนี้ แปลต่อ / Continue"
                : active && review is not null && !run!.Jobs.Any(j => j.State == WorkflowJobState.Waiting) ? "ยืนยันผล / Confirm"
                : active && review is not null ? "ยืนยันแล้วไปต่อ / Accept & continue"
                : active && failed > 0 ? "ลองงานที่ไม่สำเร็จ / Retry"
                : active ? "ทำงานต่อ / Continue"
                : completed ? GuidedFollowup(run!) ? "อ่านและแปลต่อ / Translate next" : "ส่งออกภาพ / Export"
                : $"{(first == WorkflowStep.Detect ? "ตรวจกรอบ" : GuidedStep(first).Split(" /")[0])} {pageCount} หน้า / Start";
            GuidedReviewPanel.IsVisible = postReview || active && review is not null && !busy;
            GuidedReviewTitle.Text = postReview ? "ตรวจทานหลังทำเสร็จ / Review results" : review is null ? "" : "ตรวจผล · " + GuidedStep(review.Step);
            GuidedReviewHint.Text = review?.Step == WorkflowStep.Detect
                ? $"ลากกรอบบนภาพเพื่อย้ายหรือปรับขนาด · ตรวจได้ทั้ง {run!.Pages.Length} หน้า ก่อนกดไปต่อ / Edit regions directly on the page."
                : review?.Step == WorkflowStep.Read && run!.Recipe.Reader == ReadingEngine.Local
                ? "อ่านในเครื่องแบบเลือกภาษาอัตโนมัติ · แก้ข้อความ ข้ามกรอบ หรืออ่านต่อด้วย Google / Local Auto OCR."
                : "เลือกหน้าจากด้านซ้าย แก้ผลด้านล่าง แล้วกดยืนยันเพื่อทำต่อ / Review on this workspace.";
            GuidedAddRegion.IsVisible = GuidedDeleteRegion.IsVisible = review?.Step == WorkflowStep.Detect;
            GuidedDeleteRegion.IsEnabled = Document.SelectedRegionId is not null;
            GuidedReviewPage.Content = postReview ? "ตรวจแล้ว · ถัดไป / Reviewed · Next" : "หน้านี้เรียบร้อย →";
            GuidedReviewPage.IsEnabled = (postReview || selected is not null) && !blocked;
            RefreshGuidedNotes(run, postReview);
            var showDraft = active && review?.Step != WorkflowStep.Detect && selected is not null && !busy;
            GuidedDraftScroll.IsVisible = showDraft;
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
            if (active && review?.Step == WorkflowStep.Detect && !busy && !Canvas.RegionMode && !Canvas.IsPanActive) Canvas.RegionMode = true;
            if (run is not null)
            {
                var waiting = run.Jobs.Count(j => j.WorkspaceReview || j.State == WorkflowJobState.Review);
                GuidedStatus.Text = busy && _automationActive is { } progress
                    ? $"{GuidedStep(progress.Step)} · หน้า {Array.IndexOf(run.Pages, progress.PageId) + 1}/{run.Pages.Length} · พักงานได้"
                    : postReview ? $"ทำงานครบแล้ว · ตรวจทาน {run.Notes.Count(n => !n.Reviewed)} จุดท้ายงาน / Processing finished; review results"
                    : run.Complete ? "ทำครบแล้ว · ตรวจทานบนภาพหรือด้านขวา แล้วส่งออก / Review or export"
                    : failed > 0 && review is null ? run.Jobs.First(j => j.State == WorkflowJobState.Failed).Error + " · ลองใหม่ หรือเปิด Settings"
                    : $"รอตรวจ {waiting} หน้า · ไม่สำเร็จ {failed} งาน · งานที่แก้ไว้จะถูกใช้ต่อ / Manual edits are preserved";
            }
            RefreshGuidedPageLabels(run);
        }
        finally { _guidedSync = false; }
    }

    private void RefreshGuidedPageLabels(WorkflowRun? run)
    {
        var entries = PageList.Items.OfType<PageListEntry>().ToArray();
        var labels = new Dictionary<Guid, string>();
        if (run is not null)
            foreach (var group in run.Jobs.GroupBy(j => j.PageId))
            {
                labels[group.Key] = group.Any(j => j.WorkspaceReview || j.State == WorkflowJobState.Review) ? "รอตรวจ / Review"
                    : group.Any(j => j.State == WorkflowJobState.Failed) ? "ไม่สำเร็จ / Failed"
                    : group.Any(j => j.State == WorkflowJobState.Running) ? "กำลังทำ / Working"
                    : HasFinishedNotes(run, IsProcessing) && run.Notes.Any(n => n.PageId == group.Key && !n.Reviewed) ? "ตรวจทาน / Review"
                    : group.All(j => j.State is WorkflowJobState.Applied or WorkflowJobState.Skipped) ? "เสร็จแล้ว / Done" : "";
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
                GuidedReviewHint.Text = $"{(run.Recipe.Reader == ReadingEngine.Local ? "ในเครื่อง: ตรวจภาษาเอง / Local Auto" : "Google อ่านภาพ / Image reading")} · อ่านได้ {payload.Readings.Count(r => r.Status == "readable")} · ต้องตรวจ {payload.Readings.Count(r => r.Status != "readable")} กรอบ";
            else GuidedReviewHint.Text = $"{GuidedStep(job.Step)} · {job.Error}";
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
        if (first is not null && !run.Jobs.Any(j => j.PageId == Document.SelectedPageId && (j.WorkspaceReview || j.State == WorkflowJobState.Review)))
            Document.SelectPage(first.PageId);
        if (first?.Step == WorkflowStep.Detect)
        {
            Canvas.RegionMode = true;
            if (Document.SelectedPage?.Regions.FirstOrDefault() is { } region) Document.SelectRegion(region.Id);
        }
        else if (run.Complete && run.Recipe.Translate != StepPolicy.Skip)
        {
            Canvas.RegionMode = false;
            if (Document.SelectedText is null && Document.SelectedPage?.Texts.FirstOrDefault() is { } lettering) Document.SelectText(lettering.Id);
        }
        await CheckpointAutomationAsync(); RefreshGuidedWorkflow();
        if (HasFinishedNotes(run, IsProcessing)) RevealGuidedNote();
        await _guidedReviewWork;
    }

    private static bool GuidedFollowup(WorkflowRun run) => run.Recipe.Translate == StepPolicy.Skip &&
        (run.Recipe.Detect != StepPolicy.Skip || run.Recipe.Read != StepPolicy.Skip);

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
                { GuidedReviewHint.Text = "ยังใช้ผลหน้านี้ไม่ได้ · ตรวจข้อความหรือสร้างตัวอย่างใหม่ / Review this page before continuing."; RefreshGuidedWorkflow(); return; }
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

    private async void GuidedPrimaryClicked(object? sender, RoutedEventArgs e)
    {
        if (!GuidedPrimary.IsVisible || !GuidedPrimary.IsEnabled) return;
        await GuidedCommandAsync(async () =>
        {
            if (_automationLatest && _automationRun is { InWorkspace: true, Ended: false } run)
            {
                if (!run.Complete) { await ContinueGuidedWorkflowAsync(); return; }
                if (!GuidedFollowup(run)) { ExportButton.Flyout?.ShowAt(GuidedPrimary); return; }
                var recipe = run.Recipe with { Detect = StepPolicy.Skip, Read = run.Recipe.Read == StepPolicy.Skip ? StepPolicy.Automatic : StepPolicy.Skip,
                    Translate = StepPolicy.Automatic, Clean = StepPolicy.Automatic, Fit = StepPolicy.Automatic };
                await StartAutomationAsync(run.Pages.ToHashSet(), recipe, inWorkspace: true); return;
            }
            try { await StartAutomationAsync(GuidedPages.ToHashSet(), GuidedRecipe, _guidedReplace, _guidedCompare, inWorkspace: true); }
            catch (Exception ex) when (IsSettingsError(ex) || ex is Translation.TranslationException)
            { Notify(Controls.ToastKind.Error, "เริ่ม Workflow ไม่สำเร็จ / Could not start workflow",
                details: ex is Translation.TranslationException ? ex.Message : FileToastDetails(ex)); }
        });
    }

    private void GuidedCustomizeClicked(object? sender, RoutedEventArgs e)
    {
        if (IsProcessing || _automationRun is { InWorkspace: true, Ended: false, Complete: false }) return;
        _guidedSetup = true;
        var window = EnsureAutomationWindow(); window.ConfigureForWorkspace();
        window.ShowSetup(Document.Pages.Select((p, i) => new WorkflowPageChoice(p.Id, $"{i + 1} · {p.Name}")), Document.SelectedPageId, GuidedRecipe);
        window.SelectPages(GuidedPages); ShowAutomationWindow();
    }
    private void GuidedScopeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_guidedReady || _guidedSync) return;
        PrepareGuidedNewRun();
        if (GuidedScope.SelectedIndex == 2 && _guidedPages.Count == 0) GuidedCustomizeClicked(sender, new RoutedEventArgs());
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
        if (!_guidedReady || _guidedSync || GuidedReader.SelectedIndex < 0) return;
        PrepareGuidedNewRun();
        _guidedRecipe = GuidedRecipe with { Reader = (ReadingEngine)GuidedReader.SelectedIndex };
        Document.UpdateWorkflow(_guidedRecipe); RefreshGuidedWorkflow();
    }
    internal async Task ReadRemainingWithGoogleAsync()
    {
        if (IsProcessing || _automationRun is not { InWorkspace: true, Ended: false } run || run.Recipe.Reader != ReadingEngine.Local) return;
        CommitPendingEdits(); await _guidedReviewWork; await FlushAutomationDraftAsync();
        if (string.IsNullOrWhiteSpace(_translationStore.ReadKey()) || _applicationPreferences.EffectiveReadingModel.Length == 0)
            throw new Translation.TranslationException("ตั้ง Google key และโมเดลอ่านภาพใน Settings ก่อน / Configure Google image reading first.");
        // Only owner-edited drafts are accepted here. Unconfirmed local guesses
        // are read again by Google; accepted/manual document sources stay intact.
        var edited = run.Jobs.Where(j => j.Step == WorkflowStep.Read && j.State == WorkflowJobState.Review)
            .Select(j => (Job: j, Payload: LoadAutomationDraft(j))).ToArray();
        if (edited.SelectMany(v => v.Payload.Readings).Any(r => r.Edited && !r.Applied && !r.Skipped && !Document.IsCurrentOcrTarget(r.Target with { DocumentId = Document.DocumentId })))
            throw new InvalidDataException("กรอบที่แก้ร่างเปลี่ยนแล้ว · ตรวจร่างก่อนอ่านต่อ / Edited draft no longer matches its region.");
        _guidedApplying = _applyingAutomation = true;
        try
        {
            foreach (var (job, payload) in edited)
            {
                var rows = payload.Readings.ToArray();
                var owned = rows.Where(r => r.Edited && !r.Applied && !r.Skipped && !string.IsNullOrWhiteSpace(r.Text)).ToArray();
                if (owned.Length == 0) continue;
                if (!Document.TryApplyOcrBatch(owned.Select(r => (r.Target with { DocumentId = Document.DocumentId }, r.Text)).ToArray()))
                    throw new InvalidDataException("เก็บต้นฉบับที่แก้ไม่สำเร็จ · ยังไม่ได้ส่งภาพ / Could not preserve source edits.");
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
    private async void GuidedGoogleReadClicked(object? sender, RoutedEventArgs e) => await GuidedCommandAsync(ReadRemainingWithGoogleAsync);
    private void PrepareGuidedNewRun()
    {
        if (_automationRun is { InWorkspace: true, Complete: true, Ended: false } run)
        { run.Ended = true; _ = AutomationActionAsync(CheckpointAutomationAsync); }
    }
    private async void GuidedRetryClicked(object? sender, RoutedEventArgs e) => await GuidedCommandAsync(async () =>
    { _automationRun?.RetryFailed(); await ContinueAutomationAsync(); });
    private async void GuidedReviewPageClicked(object? sender, RoutedEventArgs e) => await GuidedCommandAsync(async () =>
    {
        if (_automationRun is not { InWorkspace: true } run || IsProcessing) return;
        if (HasFinishedNotes(run, false)) { await MarkGuidedNoteReviewedAsync(); return; }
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
        if (next is not null) Document.SelectPage(next.PageId);
        _guidedQueuedReview = null; RefreshGuidedWorkflow();
        if (run.Complete || HasFinishedNotes(run, false)) NotifyWorkflowResult(run, false);
    });
}

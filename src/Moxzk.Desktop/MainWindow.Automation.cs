using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Views;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private WorkflowRun? _automationRun;
    private WorkflowCache? _automationCache;
    private WorkflowWindow? _automationWindow;
    private CancellationTokenSource? _automationCancellation;
    private WorkflowJob? _automationActive;
    private bool _automationLatest;
    private bool _applyingAutomation;
    private Task _automationCheckpoint = Task.CompletedTask;
    private Task _automationWork = Task.CompletedTask;
    private bool _automationCacheNeedsMove;
    private readonly HashSet<Guid> _removedAutomationPages = [];
    internal WorkflowRun? AutomationRun => _automationRun;
    internal WorkflowCache? AutomationDraftCache => _automationCache;
    internal Func<WorkflowJob, PageDocument, CancellationToken, Task<WorkflowPayload?>>? AutomationPrepareOverride { get; set; }
    internal WorkflowWindow AutomationSurface => EnsureAutomationWindow();

    private WorkflowWindow EnsureAutomationWindow()
    {
        if (_automationWindow is not null) return _automationWindow;
        var window = _automationWindow = new WorkflowWindow();
        window.WorkflowToasts.AttachHistory(window.WorkflowToastHistory);
        window.WorkflowToasts.Suspend(true);
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsVisibleProperty) return;
            window.WorkflowToasts.Suspend(!window.IsVisible);
            RefreshToastVisibility();
        };
        window.HintChanged += text => { if (_automationRun?.InWorkspace == true) GuidedReviewHint.Text = text; };
        window.SingleOperationRequested += () => { window.Hide(); OpenSingleOperationSetup(); };
        window.StartRequested += async () =>
        {
            try
            {
                if (_guidedSetup)
                {
                    var recipe = window.Recipe; recipe.Validate(requireWork: true);
                    if (window.SelectedPages.Length == 0) return;
                    _guidedRecipe = recipe; _guidedPages.Clear(); _guidedPages.UnionWith(window.SelectedPages);
                    _guidedReplace = window.ReplaceTranslations; _guidedCompare = window.CompareSource;
                    _guidedSync = true;
                    GuidedScope.SelectedIndex = _guidedPages.SetEquals(Document.Pages.Select(p => p.Id)) ? 0
                        : _guidedPages.Count == 1 && _guidedPages.Contains(Document.SelectedPageId ?? Guid.Empty) ? 1 : 2;
                    _guidedSync = false;
                    Document.UpdateWorkflow(recipe);
                    if (_automationRun is { Complete: true } previous) { previous.Ended = true; await CheckpointAutomationAsync(); }
                    window.Hide(); RefreshGuidedWorkflow(); return;
                }
                if (window.RememberRecipe) Document.UpdateWorkflow(window.Recipe);
                await StartAutomationAsync(window.SelectedPages.ToHashSet(), window.Recipe, window.ReplaceTranslations, window.CompareSource);
            }
            catch (Exception ex) when (IsSettingsError(ex) || ex is TranslationException) { window.SetPreflight(ex.Message, true); }
        };
        window.Changed += UpdateAutomationPreflight;
        window.ContinueRequested += async () => await AutomationActionAsync(ContinueAutomationAsync);
        window.RetryRequested += async () => await AutomationActionAsync(async () => { _automationRun?.RetryFailed(); await ContinueAutomationAsync(); });
        window.StopRequested += () => _automationCancellation?.Cancel();
        window.EndRequested += async () => await AutomationActionAsync(async () => { if (_automationRun is { } run) { run.Ended = true; await CheckpointAutomationAsync(); RefreshAutomation(); } });
        window.ReviewRequested += async index => await AutomationActionAsync(() => ShowAutomationReviewAsync(index));
        window.AcceptRequested += async () => await AutomationActionAsync(AcceptAutomationReviewAsync);
        window.CoverageRequested += async () => await AutomationActionAsync(CheckAutomationCoverageAsync);
        window.ReportFilterChanged += async () => await AutomationActionAsync(async () =>
        {
            await FlushAutomationDraftAsync(); RefreshAutomation();
            if (window.SelectedJobIndex >= 0) await ShowAutomationReviewAsync(window.SelectedJobIndex);
            else { window.ReviewBody.Children.Clear(); window.Hint("ไม่มีงานที่ค้าง / No pending jobs"); window.SetReviewAvailable(false); }
        });
        window.SkipRequested += async () => await AutomationActionAsync(async () =>
        {
            if (_automationRun is { } run && window.SelectedJobIndex is var n && n >= 0 && n < run.Jobs.Count)
            { run.Jobs[n].State = WorkflowJobState.Skipped; run.Jobs[n].Error = "เจ้าของไม่ใช้ผล / Declined"; await CheckpointAutomationAsync(); RefreshAutomation(); }
        });
        Closed += (_, _) => window.Destroy();
        return window;
    }
    public void ShowAutomationSetup()
    {
        if (IsProcessing || !BatchAvailable || Document.Pages.IsEmpty) return;
        GuidedCustomizeClicked(null, new RoutedEventArgs());
    }
    private void ShowAutomationWindow()
    {
        var window = EnsureAutomationWindow();
        window.Width = Math.Min(1040, Math.Max(850, Width - 40)); window.Height = Math.Min(740, Math.Max(560, Height - 40));
        if (!window.IsVisible) window.Show(this); else window.Activate();
    }
    private void UpdateAutomationPreflight()
    {
        if (_automationWindow is not { } window) return;
        try
        {
            var recipe = window.Recipe; recipe.Validate(requireWork: true);
            var pages = Document.Pages.Where(p => window.SelectedPages.Contains(p.Id)).ToArray();
            if (pages.Length == 0) { window.SetPreflight("เลือกอย่างน้อยหนึ่งหน้า / Select pages", false); return; }
            var cloud = recipe.Read != StepPolicy.Skip && recipe.Reader == ReadingEngine.Google || recipe.Translate != StepPolicy.Skip;
            var settings = _applicationPreferences;
            var missing = cloud && string.IsNullOrWhiteSpace(_translationStore.ReadKey()) ? " · ยังไม่มี Google key" : "";
            if (recipe.Translate != StepPolicy.Skip && settings.Google.Model.Length == 0) missing += " · เลือกโมเดลแปลใน Settings";
            if (recipe.Read != StepPolicy.Skip && recipe.Reader == ReadingEngine.Google && settings.EffectiveReadingModel.Length == 0) missing += " · เลือกโมเดลอ่านใน Settings";
            var count = pages.Sum(p => p.Regions.Length);
            var storedMiB = Document.Pages.Sum(p => p.Artwork.Length + p.Patches.Sum(v => (long)v.Image.Length)) / 1048576.0;
            var replacing = window.ReplaceTranslations ? Document.CaptureTranslationTargets(pages.Select(p => p.Id).ToHashSet(), true).Count(t => !string.IsNullOrWhiteSpace(t.Text)) : 0;
            window.SetPreflight($"{pages.Length} หน้า · {count} กรอบเดิม · {(cloud ? "ส่งงานที่เลือกไป Google" : "ทำงานในเครื่อง ไม่ส่ง Google")}\n" +
                $"{(recipe.Traversal == WorkflowTraversal.ByStage ? "ทำทั้งเรื่องทีละขั้น" : "ทำจบทีละหน้า")} · ทับคำแปลเดิม {replacing} กรอบ{missing}\n" +
                $"ภาพและ patches {storedMiB:0.0}/512 MiB · สูงสุด 1,000 หน้า · 128 patches/หน้า · ภาพ AI ตามงบ Settings", _guidedSetup || missing.Length == 0);
        }
        catch (Exception ex) when (IsSettingsError(ex)) { window.SetPreflight(ex.Message, false); }
    }
    public async Task StartAutomationAsync(IReadOnlySet<Guid> pageIds, WorkflowRecipe recipe, bool replace = false, bool compare = false, bool inWorkspace = false)
    {
        if (IsProcessing || !BatchAvailable) return;
        CommitPendingEdits(); recipe.Validate(requireWork: true);
        var pages = Document.Pages.Where(p => pageIds.Contains(p.Id)).ToArray();
        if (pages.Length == 0) throw new InvalidDataException("เลือกอย่างน้อยหนึ่งหน้า / Select at least one page.");
        var settings = _applicationPreferences;
        if ((recipe.Translate != StepPolicy.Skip || recipe.Read != StepPolicy.Skip && recipe.Reader == ReadingEngine.Google) && string.IsNullOrWhiteSpace(_translationStore.ReadKey()))
            throw new TranslationException("ตั้ง Google key ใน Settings ก่อนเริ่มขั้นที่ใช้ Google");
        if (recipe.Translate != StepPolicy.Skip && settings.Google.Model.Length == 0 || recipe.Read != StepPolicy.Skip && recipe.Reader == ReadingEngine.Google && settings.EffectiveReadingModel.Length == 0)
            throw new TranslationException("เลือกโมเดลที่ Settings ก่อนเริ่มขั้น Google");
        await FlushAutomationDraftAsync();
        if (_automationDraftDirty) throw new InvalidDataException("เก็บร่างเดิมไม่สำเร็จ · ตรวจ/รับงานเดิมก่อนเริ่ม run ใหม่ / Save the pending draft first.");
        await _automationCheckpoint;
        ResetAutomation();
        _pageWorkflow = null; _removedAutomationPages.Clear(); _automationLatest = true;
        _automationRun = WorkflowRun.Create(Document.DocumentId, pages.Select(p => p.Id).ToArray(), settings, recipe, replace, compare, inWorkspace);
        foreach (var page in pages) _automationRun.Artwork[page.Id] = ArtworkHash(page);
        _automationCache = CreateAutomationCache();
        EnsureAutomationWindow();
        if (inWorkspace) { AttachGuidedReview(true); _automationWindow!.Hide(); }
        else ShowAutomationWindow();
        await ContinueAutomationAsync();
    }
    private WorkflowCache CreateAutomationCache() => new(Path.Combine(_translationStore.DirectoryPath, "workflows"),
        _projectPath ?? Path.Combine(_translationStore.DirectoryPath, "unsaved-" + Document.DocumentId + ".moxzk"));

    private void ResetAutomation()
    {
        if (_guidedAttached) AttachGuidedReview(false);
        _guidedQueuedReview = null;
        _automationCancellation?.Cancel(); _automationDraftTimer.Stop(); _automationReviewVersion++;
        _automationRun = null; _automationCache = null; _automationLatest = false;
        _automationCacheNeedsMove = false;
        _automationReviewJob = null; _automationReviewPayload = null; _automationDraftDirty = false;
        ClearAutomationReview(); _removedAutomationPages.Clear(); _automationWindow?.Hide();
    }
    private void TrackAutomationPages()
    {
        if (_automationRun is not { } run || run.DocumentId != Document.DocumentId) return;
        foreach (var id in run.Pages.Where(id => !Document.Pages.Any(p => p.Id == id)))
        { _removedAutomationPages.Add(id); run.InvalidPages.Add(id); }
    }
    private async Task MoveAutomationCacheAsync()
    {
        if (_automationRun is null || _automationCache is not { } previous) return;
        if (_automationCancellation is not null) { _automationCacheNeedsMove = true; return; }
        await FlushAutomationDraftAsync(); await _automationCheckpoint;
        if (_automationDraftDirty) throw new InvalidDataException("เก็บร่าง workflow ไม่สำเร็จ / Draft save failed.");
        var destination = CreateAutomationCache();
        await previous.CopyToAsync(destination);
        _automationCache = destination; _automationCacheNeedsMove = false; await CheckpointAutomationAsync();
    }
    private async Task RestoreAutomationAsync()
    {
        try
        {
            var cache = CreateAutomationCache(); var run = await Task.Run(cache.Load);
            if (run is null || run.Ended || run.Complete && run.Notes.All(n => n.Reviewed)) return;
            run.DocumentId = Document.DocumentId; _automationRun = run; _automationCache = cache; _automationLatest = true;
            _removedAutomationPages.UnionWith(run.InvalidPages);
            RefreshAutomationStaleResults(); RefreshAutomation();
            if (run.InWorkspace) { AttachGuidedReview(true); await PrepareWorkspaceReviewAsync(); }
            TranslationStatus.Text = run.Complete ? "เปิดงานเสร็จแล้ว · ตรวจทานจุดที่เหลือได้ / Final review restored; no requests sent" : "พบ workflow ที่ค้าง · เปิดรายงานเพื่อตรวจหรือทำต่อ / Pending workflow restored · no requests sent";
        }
        catch (Exception ex) when (IsSettingsError(ex) || ex is ArgumentException)
        { TranslationStatus.Text = "เปิดงานแล้ว · ร่าง workflow อ่านไม่ได้ · เริ่ม workflow ใหม่ได้ / Draft unavailable"; }
    }

    private async Task CheckpointAutomationAsync()
    {
        if (_automationCache is not { } cache || _automationRun is not { } run) return;
        _automationCheckpoint = cache.SaveAsync(run);
        await _automationCheckpoint;
    }
    public Task ContinueAutomationAsync()
    {
        if (!_automationWork.IsCompleted) return _automationWork;
        return _automationWork = ContinueAutomationCoreAsync();
    }
    private async Task ContinueAutomationCoreAsync()
    {
        if (IsProcessing || _automationRun is not { } run || run.Ended || run.DocumentId != Document.DocumentId) return;
        await FlushAutomationDraftAsync();
        RefreshAutomationStaleResults();
        using var cancellation = new CancellationTokenSource(); _automationCancellation = cancellation;
        var obsolete = false;
        void Invalidate()
        {
            if (_applyingAutomation) return;
            if (run.DocumentId != Document.DocumentId) { cancellation.Cancel(); return; }
            foreach (var page in run.Pages.Where(id => !Document.Pages.Any(p => p.Id == id))) _removedAutomationPages.Add(page);
            if (_automationActive is { } job && (_removedAutomationPages.Contains(job.PageId) ||
                Document.Pages.FirstOrDefault(p => p.Id == job.PageId) is not { } current || AutomationStamp(job.Step, current) != job.InputStamp))
            {
                obsolete = true;
                cancellation.Cancel();
            }
        }
        Document.Changed += Invalidate;
        RefreshTranslationState(); RefreshAutomation();
        try { await WorkflowRunner.AdvanceAsync(run, ExecuteAutomationJobAsync, CheckpointAutomationAsync, cancellation.Token); }
        catch (OperationCanceledException) { run.Stopped = true; }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            run.Stopped = true;
            if (run.DocumentId == Document.DocumentId)
                NotifyWorkflow(run, Controls.ToastKind.Error, "เก็บร่าง Workflow ไม่สำเร็จ / Workflow draft could not be saved",
                    "งานในเอกสารยังอยู่", FileToastDetails(ex));
        }
        finally
        {
            Document.Changed -= Invalidate; _automationActive = null; _automationCancellation = null;
            if (!_closed)
            {
                if (_automationCacheNeedsMove) await MoveAutomationCacheAsync();
                if (run.InWorkspace) await PrepareWorkspaceReviewAsync();
                await CheckpointAutomationAsync(); RefreshTranslationState(); RefreshAutomation();
                if (obsolete && ReferenceEquals(_automationRun, run) && run.DocumentId == Document.DocumentId)
                    NotifyWorkflow(run, Controls.ToastKind.Warning, "ไม่ได้ใช้ผล Workflow / Workflow result not applied",
                        "หน้าแก้ไขหรือถูกนำออกระหว่างทำงาน", lifetime: TimeSpan.FromSeconds(7));
                else NotifyWorkflowResult(run, cancellation.IsCancellationRequested);
                if (!run.InWorkspace && _automationWindow is { } window && window.SelectedJobIndex >= 0) await ShowAutomationReviewAsync(window.SelectedJobIndex);
            }
        }
    }
    private void RefreshAutomation()
    {
        if (!_automationLatest || _automationRun is not { } run || run.DocumentId != Document.DocumentId) return;
        _automationWindow?.ShowReport(run, Document.Pages.ToDictionary(p => p.Id, p => p.Name), _automationCancellation is not null);
        if (_automationCancellation is null && !run.Ended) ReportButton.IsEnabled = true;
        RetryButton.IsEnabled = _automationCancellation is null && !run.Ended && run.Jobs.Any(j => j.State == WorkflowJobState.Failed);
        WorkflowTools.IsVisible = !run.Ended && !run.Complete;
        WorkflowNextButton.IsEnabled = _automationCancellation is null;
        Avalonia.Automation.AutomationProperties.SetName(WorkflowNextButton, "ต่อ workflow / Continue workflow");
        ToolTip.SetTip(WorkflowNextButton, "ตรวจผลที่ค้างหรือทำขั้นถัดไป / Review pending results or continue workflow");
        TranslationStatus.Text = $"Workflow · ใช้ผล {run.Jobs.Count(j => j.State == WorkflowJobState.Applied)} · รอตรวจ {run.Jobs.Count(j => j.State == WorkflowJobState.Review)} · ไม่สำเร็จ {run.Jobs.Count(j => j.State == WorkflowJobState.Failed)}";
        RefreshGuidedWorkflow();
    }
    private static string ArtworkHash(PageDocument page) => Convert.ToHexString(SHA256.HashData(page.Artwork.Span));
    private string AutomationStamp(WorkflowStep step, PageDocument page) => step switch
    {
        WorkflowStep.Detect => PageTranslation.Hash(new { image = ArtworkHash(page), regions = page.Regions.Select(r => new { r.Id, r.X, r.Y, r.Width, r.Height }) }),
        WorkflowStep.Read => PageTranslation.Hash(new { image = ArtworkHash(page), regions = page.Regions.Select(r => new { r.Id, r.X, r.Y, r.Width, r.Height, r.Source }) }),
        WorkflowStep.Translate => PageTranslation.Hash(new { source = PageTranslation.SourceStamp(page), Document.Story.Notes, Document.Story.Glossary, Document.Story.Accumulate,
            images = _automationRun?.Recipe.Images is { } mode && mode != ImageInputMode.None ? GoogleImageInput.Stamp(page, TranslationVisualRegions(page, PageTranslation.Frames(Document.DocumentId, page, replaceExisting: _automationRun.ReplaceTranslations)), mode == ImageInputMode.CropsAndPage) : "",
            prefix = PageTranslation.Reference(Document.Pages, Document.Story, page.Id, _automationRun?.Settings.Google.Language ?? "th").PrefixStamp }),
        WorkflowStep.Clean => PageTranslation.Hash(new { image = ArtworkHash(page), regions = page.Regions.Select(r => new { r.Id, r.X, r.Y, r.Width, r.Height }), patches = page.Patches.Select(p => new { p.Id, p.X, p.Y, p.Width, p.Height, hash = Convert.ToHexString(SHA256.HashData(p.Image.Span)) }) }),
        _ => PageTranslation.Hash(page.Texts)
    };
    private async Task AutomationActionAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) when (IsSettingsError(ex) || ex is TranslationException or ArgumentException)
        { _automationWindow?.Hint("ทำงานกับร่างไม่สำเร็จ · งานในโปรเจกต์ยังอยู่ / Workflow draft unavailable"); GuidedStatus.Text = ex.Message; }
    }
    private WorkflowPayload LoadAutomationDraft(WorkflowJob job) => job.Draft ??= _automationCache!.ReadPayload(job.DraftHash);
    private async Task SaveAutomationDraftAsync(WorkflowJob job, WorkflowPayload payload, CancellationToken token = default)
    {
        job.Draft = payload; var hash = await _automationCache!.SavePayloadAsync(payload, token);
        if (ReferenceEquals(job.Draft, payload)) job.DraftHash = hash;
    }
    private void RefreshAutomationStaleResults()
    {
        if (_automationRun is not { } run) return;
        foreach (var job in run.Jobs.Where(j => j.State is WorkflowJobState.Waiting or WorkflowJobState.Review))
        {
            var page = Document.Pages.FirstOrDefault(p => p.Id == job.PageId);
            if (page is null || _removedAutomationPages.Contains(job.PageId) || run.Artwork.GetValueOrDefault(job.PageId) != ArtworkHash(page))
            { job.State = WorkflowJobState.Skipped; job.Error = "หน้าต้นทางถูกลบหรือเปลี่ยน / Original page changed"; }
            else if (job.State == WorkflowJobState.Review && job.Step != WorkflowStep.Read && AutomationStamp(job.Step, page) != job.InputStamp)
            { job.State = WorkflowJobState.Skipped; job.Error = "Input เปลี่ยน · เก็บงานที่แก้ / Inputs changed"; }
        }
    }
    private async Task<bool> ExecuteAutomationJobAsync(WorkflowJob job, CancellationToken token)
    {
        var run = _automationRun!; _automationActive = job; RefreshAutomation();
        var page = Document.Pages.FirstOrDefault(p => p.Id == job.PageId);
        if (page is null || _removedAutomationPages.Contains(job.PageId)) { job.State = WorkflowJobState.Skipped; return true; }
        var stamp = AutomationStamp(job.Step, page);
        if (job.InputStamp != stamp && job.DraftHash.Length > 0) { job.DraftHash = ""; job.Draft = null; }
        job.InputStamp = stamp; job.ArtworkStamp = ArtworkHash(page);
        try
        {
            var cached = job.DraftHash.Length > 0 ? LoadAutomationDraft(job) : null;
            var payload = cached is { Complete: true } ? cached : await (AutomationPrepareOverride?.Invoke(job, page, token) ?? PrepareAutomationStepAsync(job, page, token));
            token.ThrowIfCancellationRequested();
            if (_closed || run != _automationRun || run.DocumentId != Document.DocumentId ||
                Document.Pages.FirstOrDefault(p => p.Id == job.PageId) is not { } current || AutomationStamp(job.Step, current) != stamp)
            { job.State = WorkflowJobState.Skipped; job.Error = "Input เปลี่ยนระหว่างทำงาน / Inputs changed"; return true; }
            if (payload is null) { job.State = WorkflowJobState.Skipped; job.Error = job.Error.Length > 0 ? job.Error : WorkflowRun.NoInputError; return true; }
            await SaveAutomationDraftAsync(job, payload, token);
            job.State = WorkflowJobState.Review;
            if (run.Recipe.Policy(job.Step) == StepPolicy.Automatic)
            {
                if (job.Step == WorkflowStep.Read)
                    foreach (var row in payload.Readings)
                    {
                        if (row.Status != "readable") run.Note(page.Id, row.Target.RegionId, job.Step,
                            string.IsNullOrWhiteSpace(row.Text) ? "อ่านไม่ได้ · ต้นฉบับยังว่าง / No source read" : "อ่านไม่มั่นใจ · ตรวจต้นฉบับ / Check uncertain source");
                        if (run.CompareSource && !string.IsNullOrWhiteSpace(row.Target.Source) && !string.IsNullOrWhiteSpace(row.Text) && row.Text.Trim() != row.Target.Source.Trim())
                            run.Note(page.Id, row.Target.RegionId, job.Step, "มีต้นฉบับเดิม · เทียบข้อความที่อ่านใหม่ / Compare existing source", row.Text, row.Target);
                    }
                if (job.Step == WorkflowStep.Detect && payload.Regions.Length == 0)
                    run.Note(page.Id, null, job.Step, "ไม่พบกรอบ · ตรวจหน้านี้ / No regions detected");
                if (job.Step == WorkflowStep.Clean && !await Task.Run(() => WorkflowMasksDisjoint(payload.Clean.Where(c => c.Included).ToArray(), token), token))
                {
                    job.State = WorkflowJobState.Skipped; job.Error = "mask ซ้อนกัน · เก็บภาพเดิมไว้ตรวจท้ายงาน / Overlapping masks; original retained";
                    run.Note(page.Id, null, job.Step, job.Error);
                }
                else ApplyAutomationDraft(job, payload);
                if (job.State == WorkflowJobState.Review)
                {
                    job.State = WorkflowJobState.Failed;
                    if (job.Error.Length == 0) job.Error = "ใช้ผลอัตโนมัติไม่ได้ · ตรวจท้ายงาน / Could not apply automatically";
                    run.Note(page.Id, null, job.Step, job.Error);
                }
                if (job.State == WorkflowJobState.Skipped && job.Error.Length > 0) run.Note(page.Id, null, job.Step, job.Error);
            }
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is TranslationException or Ocr.OcrException or Cleaning.CleanException or Detection.DetectionException || IsSettingsError(ex) || ex is HttpRequestException)
        {
            job.State = WorkflowJobState.Failed; job.Error = ex is TranslationException or Ocr.OcrException or Cleaning.CleanException or Detection.DetectionException ? ex.Message : "ประมวลผลไม่สำเร็จ · งานเดิมยังอยู่ / Processing failed";
            if (run.Recipe.Policy(job.Step) == StepPolicy.Automatic)
            { run.Note(page.Id, null, job.Step, job.Error); return true; }
            return job.Step is not (WorkflowStep.Translate or WorkflowStep.Read);
        }
        finally { _automationActive = null; if (job != _automationReviewJob) job.Draft = null; RefreshAutomation(); }
    }
}

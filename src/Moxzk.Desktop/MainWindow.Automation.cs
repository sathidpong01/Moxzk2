using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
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
                    var selectedPages = window.SelectedPages.ToHashSet();
                    selectedPages.IntersectWith(Document.Pages.Select(p => p.Id));
                    if (selectedPages.Count == 0) { window.SetPreflight("เลือกอย่างน้อยหนึ่งหน้า", false); return; }
                    if (!window.ChoosingPages)
                    {
                        var recipe = window.Recipe; recipe.Validate(requireWork: true);
                        _guidedRecipe = recipe;
                        _guidedReplace = window.ReplaceTranslations; _guidedCompare = window.CompareSource;
                        Document.UpdateWorkflow(recipe);
                    }
                    _guidedPages.Clear(); _guidedPages.UnionWith(selectedPages);
                    _guidedSync = true;
                    GuidedScope.SelectedIndex = _guidedPages.SetEquals(Document.Pages.Select(p => p.Id)) ? 0
                        : _guidedPages.Count == 1 && _guidedPages.Contains(Document.SelectedPageId ?? Guid.Empty) ? 1 : 2;
                    _guidedSync = false;
                    if (!window.ChoosingPages && _automationRun is { Complete: true } previous) { previous.Ended = true; await CheckpointAutomationAsync(); }
                    window.Hide(); RefreshGuidedWorkflow(); return;
                }
                if (window.RememberRecipe) Document.UpdateWorkflow(window.Recipe);
                await StartAutomationAsync(window.SelectedPages.ToHashSet(), window.Recipe, window.ReplaceTranslations, window.CompareSource);
            }
            catch (Exception ex) when (IsSettingsError(ex) || ex is TranslationException) { window.SetPreflight(ex is TranslationException or InvalidDataException ? ex.Message : FileToastDetails(ex), true); }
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
            else { window.ReviewBody.Children.Clear(); window.Hint("ไม่มีงานที่ค้าง"); window.SetReviewAvailable(false); }
        });
        window.SkipRequested += async () => await AutomationActionAsync(async () =>
        {
            if (_automationRun is { } run && window.SelectedJobIndex is var n && n >= 0 && n < run.Jobs.Count)
            { run.Jobs[n].State = WorkflowJobState.Skipped; run.Jobs[n].Error = "เจ้าของไม่ใช้ผล"; await CheckpointAutomationAsync(); RefreshAutomation(); }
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
        if (window.IsSettingUp)
        {
            window.MinWidth = 510;
            window.MinHeight = 470;
            window.MaxHeight = Math.Min(740, Math.Max(480, Height - 40));
            window.Width = 680;
            window.SizeToContent = SizeToContent.Manual;
            window.Height = 470;
        }
        else
        {
            window.SizeToContent = SizeToContent.Manual;
            window.MaxHeight = double.PositiveInfinity;
            window.MinWidth = 850;
            window.MinHeight = 560;
            window.Width = Math.Min(1040, Math.Max(850, Width - 40));
            window.Height = Math.Min(740, Math.Max(560, Height - 40));
        }
        if (!window.IsVisible) window.Show(this); else window.Activate();
    }
    private void UpdateAutomationPreflight()
    {
        if (_automationWindow is not { } window) return;
        try
        {
            var selectedPages = window.SelectedPages.ToHashSet();
            if (window.ChoosingPages)
            {
                window.SetPreflight("", Document.Pages.Any(p => selectedPages.Contains(p.Id)));
                return;
            }
            var recipe = window.Recipe;
            if (Enum.GetValues<WorkflowStep>().All(step => recipe.Policy(step) == StepPolicy.Skip))
            {
                window.SetPreflight("เลือกอย่างน้อยหนึ่งขั้นตอน", false);
                return;
            }
            recipe.Validate(requireWork: true);
            if (!Document.Pages.Any(p => selectedPages.Contains(p.Id)))
            {
                window.SetPreflight("เลือกอย่างน้อยหนึ่งหน้า", false);
                return;
            }
            var cloudRead = recipe.Read != StepPolicy.Skip && recipe.Reader == ReadingEngine.Google;
            var cloudTranslate = recipe.Translate != StepPolicy.Skip && !UsesMcpTranslationPath && !IsLocalOnlyMode;
            var google = (cloudRead, cloudTranslate) switch
            {
                (true, true) => "ใช้ Google อ่านภาพและแปลข้อความ",
                (true, false) => "ใช้ Google อ่านข้อความจากภาพ",
                (false, true) => recipe.Images == ImageInputMode.Page ? "แนบภาพเต็มหน้าให้ Gemini ตอนแปล" : "ใช้ Google แปลข้อความ",
                _ => recipe.Translate != StepPolicy.Skip && IsMcpEnabled ? "แปลผ่าน MCP (Antigravity) · รอบนี้ทำขั้นในเครื่อง" : ""
            };
            var notice = AutomationPrerequisite(recipe, ActiveGoogleProfileId);
            var replacing = window.ReplaceTranslations
                ? Document.CaptureTranslationTargets(selectedPages, true).Count(t => !string.IsNullOrWhiteSpace(t.Text)) : 0;
            window.SetPreflight(notice, _guidedSetup || notice.Length == 0, google, replacing);
        }
        catch (Exception ex) when (IsSettingsError(ex)) { window.SetPreflight(ex is InvalidDataException ? ex.Message : FileToastDetails(ex), false); }
    }

    private string AutomationPrerequisite(WorkflowRecipe recipe, Guid profile, bool explicitGoogleTranslate = false)
    {
        var readWithGoogle = recipe is { Read: not StepPolicy.Skip, Reader: ReadingEngine.Google };
        var translate = recipe.Translate != StepPolicy.Skip;
        var requiresGoogleTranslate = translate && (explicitGoogleTranslate || (!IsMcpEnabled && IsGoogleApiEnabled));

        if (readWithGoogle && !IsGoogleApiEnabled)
            return "ปิด Google Gemini API อยู่ · เปิดใช้หรือเปลี่ยนวิธีอ่านเป็นในเครื่อง";
        if (requiresGoogleTranslate && !IsGoogleApiEnabled)
            return "ปิด Google Gemini API อยู่ · เปิดใช้ที่แถบด้านบนหรือในการตั้งค่าก่อน";
        if (!readWithGoogle && !requiresGoogleTranslate) return "";

        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(_translationStore.ReadKey(profile))) missing.Add("Google API key");
        if (requiresGoogleTranslate && _applicationPreferences.Google.Model.Length == 0) missing.Add("โมเดลแปล");
        if (readWithGoogle && _applicationPreferences.EffectiveReadingModel.Length == 0) missing.Add("โมเดลอ่านภาพ");
        return missing.Count == 0 ? "" : $"ยังไม่มี {string.Join(" และ ", missing)}";
    }

    public async Task StartAutomationAsync(IReadOnlySet<Guid> pageIds, WorkflowRecipe recipe, bool replace = false, bool compare = false,
        bool inWorkspace = false, bool singleStep = false, bool mcpStep = false, bool missingCleanOnly = false)
    {
        if (IsProcessing || _guidedPreparingWork || !BatchAvailable) return;
        CommitPendingEdits(); recipe.Validate(requireWork: true);
        var pages = Document.Pages.Where(p => pageIds.Contains(p.Id)).ToArray();
        if (pages.Length == 0) throw new InvalidDataException("เลือกอย่างน้อยหนึ่งหน้า");
        var settings = _applicationPreferences;
        var credentialProfile = _translationStore.EffectiveProfileId(settings.ActiveGoogleProfileId);
        var prerequisite = AutomationPrerequisite(recipe, credentialProfile, explicitGoogleTranslate: singleStep && recipe.Translate != StepPolicy.Skip);
        if (prerequisite.Length != 0) throw new TranslationException(prerequisite);
        var documentId = Document.DocumentId;
        if (inWorkspace)
        {
            _guidedPreparingWork = true;
            RefreshGuidedWorkflow();
        }
        try
        {
            await FlushAutomationDraftAsync();
            if (_automationDraftDirty) throw new InvalidDataException("เก็บร่างเดิมไม่สำเร็จ · ตรวจ/รับงานเดิมก่อนเริ่มงานใหม่");
            await _automationCheckpoint;
            if (_closed || Document.DocumentId != documentId) return;
            var previous = _automationRun;
            ResetAutomation();
            _pageWorkflow = null; _removedAutomationPages.Clear(); _automationLatest = true;
            _automationRun = WorkflowRun.Create(documentId, pages.Select(p => p.Id).ToArray(), settings, recipe,
                replace, compare, inWorkspace, credentialProfile, singleStep, mcpStep, missingCleanOnly);
            if (previous?.DocumentId == documentId)
            {
                _automationRun.CompletedPages.UnionWith(Document.Pages.Where(p => previous.CompletedPages.Contains(p.Id)).Select(p => p.Id));
                _automationRun.Notes.AddRange(previous.Notes.Where(n => !n.Reviewed && _automationRun.CompletedPages.Contains(n.PageId) && !_automationRun.Pages.Contains(n.PageId)));
            }
            foreach (var page in pages) _automationRun.Artwork[page.Id] = ArtworkHash(page);
            _automationCache = CreateAutomationCache();
            EnsureAutomationWindow();
            if (inWorkspace)
            {
                AttachGuidedReview(true); _automationWindow!.Hide();
                if (singleStep && recipe.Detect == StepPolicy.Automatic) Canvas.RegionMode = true;
            }
            else
            {
                RefreshAutomation();
                ShowAutomationWindow();
            }
            await ContinueAutomationAsync();
        }
        finally
        {
            if (inWorkspace && _guidedPreparingWork)
            {
                _guidedPreparingWork = false;
                if (!_closed) RefreshGuidedWorkflow();
            }
        }
    }
    private WorkflowCache CreateAutomationCache()
    {
        var root = Path.Combine(_translationStore.DirectoryPath, "workflows");
        return _projectPath is null ? new(root, Document.DocumentId) : new(root, _projectPath);
    }

    private static async Task CleanAutomationCacheAsync(WorkflowCache cache, WorkflowRun? run)
    {
        try
        {
            if (run is null) await cache.DeleteDirectoryAsync();
            else await cache.PruneUnusedBlobsAsync(run);
        }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            // A locked or unreadable draft must not block closing or another checkpoint.
            System.Diagnostics.Debug.WriteLine($"Workflow cache cleanup skipped: {ex.GetType().Name}");
        }
    }

    private async Task DiscardUnsavedCacheAsync()
    {
        // If a previous Save failed to move the drafts, their only copy is still here.
        if (_projectPath is null && _automationCache is { Unsaved: true } cache)
            await CleanAutomationCacheAsync(cache, null);
    }

    private void ResetAutomation()
    {
        if (_guidedAttached) AttachGuidedReview(false);
        _guidedQueuedReview = null;
        _automationCancellation?.Cancel(); _automationDraftTimer.Stop(); _automationReviewVersion++;
        _automationCache?.Dispose();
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
        if (_automationRun is not { } run || _automationCache is not { } previous) return;
        if (_automationCancellation is not null) { _automationCacheNeedsMove = true; return; }
        await FlushAutomationDraftAsync(); await _automationCheckpoint;
        if (_automationDraftDirty) throw new InvalidDataException("เก็บร่างงานอัตโนมัติไม่สำเร็จ");
        var destination = CreateAutomationCache();
        await CheckpointAutomationAsync();
        await previous.ProtectMoveAsync();
        await previous.PruneUnusedBlobsAsync(run);
        if (previous.SameDirectory(destination)) { _automationCacheNeedsMove = false; return; }
        try
        {
            await destination.PruneUnusedBlobsAsync(null);
            await previous.CopyToAsync(destination);
            await destination.SaveAsync(run);
        }
        catch { destination.Dispose(); throw; }
        _automationCache = destination;
        _automationCacheNeedsMove = false;
        if (previous.Unsaved) await CleanAutomationCacheAsync(previous, null);
        previous.Dispose();
    }
    private async Task RestoreAutomationAsync()
    {
        try
        {
            var cache = CreateAutomationCache();
            WorkflowRun? run;
            try { run = await Task.Run(cache.OpenSession); }
            catch { cache.Dispose(); throw; }
            if (run is null || !run.InWorkspace && (run.Ended || run.Complete && run.Notes.All(n => n.Reviewed)))
            { cache.Dispose(); return; }
            run.DocumentId = Document.DocumentId; _automationRun = run; _automationCache = cache; _automationLatest = true;
            QueuePreviouslyOverlappingClean(run);
            RecordCompletedGuidedPages(run);
            _removedAutomationPages.UnionWith(run.InvalidPages);
            RefreshAutomationStaleResults(); RefreshAutomation();
            if (run.InWorkspace) { AttachGuidedReview(true); await PrepareWorkspaceReviewAsync(); }
            TranslationStatus.Text = run.Complete ? "เปิดงานเสร็จแล้ว · ตรวจทานจุดที่เหลือได้" : "พบงานอัตโนมัติที่ค้าง · เปิดรายงานเพื่อตรวจหรือทำต่อ · ยังไม่ได้ส่งคำขอ";
        }
        catch (Exception ex) when (IsSettingsError(ex) || ex is ArgumentException)
        { TranslationStatus.Text = "เปิดงานแล้ว · ร่างงานอัตโนมัติอ่านไม่ได้ · เริ่มงานอัตโนมัติใหม่ได้"; }
    }

    private void QueuePreviouslyOverlappingClean(WorkflowRun run)
    {
        const string previousOverlap = "มาสก์ซ้อนกัน · เก็บภาพเดิมไว้ตรวจท้ายงาน";
        if (!run.InWorkspace || run.Ended && !run.Complete) return;
        foreach (var job in run.Jobs.Where(j => j is { Step: WorkflowStep.Clean, State: WorkflowJobState.Skipped, Error: previousOverlap, DraftHash.Length: > 0 }))
        {
            if (run.InvalidPages.Contains(job.PageId) || Document.Pages.FirstOrDefault(p => p.Id == job.PageId) is not { } page ||
                AutomationStamp(WorkflowStep.Clean, page) != job.InputStamp) continue;
            run.Notes.RemoveAll(n => n.PageId == job.PageId && n.Step == WorkflowStep.Clean && n.Message == previousOverlap);
            run.CompletedPages.Remove(job.PageId);
            job.State = WorkflowJobState.Waiting;
            job.Error = "";
            run.Ended = false;
        }
    }

    private async Task CheckpointAutomationAsync()
    {
        if (_automationCache is not { } cache || _automationRun is not { } run) return;
        RecordCompletedGuidedPages(run);
        _automationCheckpoint = cache.SaveAsync(run);
        await _automationCheckpoint;
    }
    private static void RecordCompletedGuidedPages(WorkflowRun run)
    {
        if (run.InWorkspace && !run.SingleStep && run.Recipe.Translate != StepPolicy.Skip &&
            (run.Ended || !run.Jobs.Any(j => j.State is WorkflowJobState.Waiting or WorkflowJobState.Running)))
            run.CompletedPages.UnionWith(run.Jobs.GroupBy(j => j.PageId).Where(group => !run.InvalidPages.Contains(group.Key) &&
                group.All(run.CanExportStep)).Select(group => group.Key));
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
        if (run.Next() is not null) _announcedWorkflowCompletion = null;
        using var cancellation = new CancellationTokenSource(); _automationCancellation = cancellation;
        if (run.InWorkspace) _guidedPreparingWork = false;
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
        try
        {
            // Publish the new roots before reclaiming the last run's space. No job
            // has started writing its own preview, mask or patch blobs yet.
            await CheckpointAutomationAsync();
            await CleanAutomationCacheAsync(_automationCache!, run);
            await WorkflowRunner.AdvanceAsync(run, ExecuteAutomationJobAsync, CheckpointAutomationAsync, cancellation.Token);
        }
        catch (OperationCanceledException) { run.Stopped = true; }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            run.Stopped = true;
            if (run.DocumentId == Document.DocumentId)
                NotifyWorkflow(run, Controls.ToastKind.Error, "เก็บร่างงานอัตโนมัติไม่สำเร็จ",
                    "งานในเอกสารยังอยู่", FileToastDetails(ex), activity: Controls.ToastActivity.WorkflowDraft);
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
                    NotifyWorkflow(run, Controls.ToastKind.Warning, "ไม่ได้ใช้ผลงานอัตโนมัติ",
                        "หน้าแก้ไขหรือถูกนำออกระหว่างทำงาน", lifetime: TimeSpan.FromSeconds(7));
                else NotifyWorkflowResult(run, cancellation.IsCancellationRequested);
                if (!run.InWorkspace && ReferenceEquals(_automationRun, run) && _automationWindow is { } window)
                {
                    var selected = window.SelectedJobIndex;
                    if (selected < 0 || selected >= run.Jobs.Count || run.Jobs[selected].State != WorkflowJobState.Review)
                    {
                        var pending = run.Jobs.FindIndex(j => j.State == WorkflowJobState.Review);
                        if (pending >= 0) window.SelectJob(pending);
                    }
                    if (window.SelectedJobIndex >= 0) await ShowAutomationReviewAsync(window.SelectedJobIndex);
                }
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
        Avalonia.Automation.AutomationProperties.SetName(WorkflowNextButton, "ทำงานต่อ");
        ToolTip.SetTip(WorkflowNextButton, "ตรวจผลที่ค้างหรือทำขั้นถัดไป");
        TranslationStatus.Text = $"งานอัตโนมัติ · ใช้ผล {run.Jobs.Count(j => j.State == WorkflowJobState.Applied)} · รอตรวจ {run.Jobs.Count(j => j.State == WorkflowJobState.Review)} · ไม่สำเร็จ {run.Jobs.Count(j => j.State == WorkflowJobState.Failed)}";
        RefreshGuidedWorkflow();
    }
    private static readonly ConditionalWeakTable<byte[], string> ArtworkHashes = new();
    private static string ArtworkHash(PageDocument page)
    {
        if (MemoryMarshal.TryGetArray(page.Artwork, out var segment) && segment.Array is { } array &&
            segment.Offset == 0 && segment.Count == array.Length)
            return ArtworkHashes.GetValue(array, static bytes => Convert.ToHexString(SHA256.HashData(bytes)));
        return Convert.ToHexString(SHA256.HashData(page.Artwork.Span));
    }
    private string AutomationStamp(WorkflowStep step, PageDocument page) => step switch
    {
        WorkflowStep.Detect => PageTranslation.Hash(new { image = ArtworkHash(page), regions = page.Regions.Select(r => new { r.Id, r.X, r.Y, r.Width, r.Height }) }),
        WorkflowStep.Read => PageTranslation.Hash(new { image = ArtworkHash(page), regions = page.Regions.Select(r => new { r.Id, r.X, r.Y, r.Width, r.Height, r.Source }) }),
        WorkflowStep.Translate => PageTranslation.Hash(new { source = PageTranslation.SourceStamp(page), Document.Story.Notes, Document.Story.Glossary, Document.Story.Accumulate,
            images = _automationRun?.Recipe.Images is { } mode && mode != ImageInputMode.None ? GoogleImageInput.Stamp(page, TranslationVisualRegions(page, PageTranslation.Frames(Document.DocumentId, page, replaceExisting: _automationRun.ReplaceTranslations)), mode == ImageInputMode.Page) : "",
            prefix = PageTranslation.Reference(Document.Pages, Document.Story, page.Id, _automationRun?.Settings.Google.Language ?? "th").PrefixStamp }),
        WorkflowStep.Clean when _automationRun?.MissingCleanOnly == true => PageTranslation.Hash(new
        {
            image = ArtworkHash(page), page.Regions, lettering = page.Texts.Select(t => new { t.Id, t.Text }),
            patches = page.Patches.Select(p => new { p.Id, hash = FrameWork.Part(p) }),
            paint = page.Paint.Select(t => new { t.X, t.Y, hash = Convert.ToHexString(SHA256.HashData(t.Image.Span)) })
        }),
        WorkflowStep.Clean => PageTranslation.Hash(new { image = ArtworkHash(page), regions = page.Regions.Select(r => new { r.Id, r.X, r.Y, r.Width, r.Height, r.Kind, r.TextId, r.Source }), lettering = page.Texts.Select(t => new { t.Id, t.Text }), patches = page.Patches.Select(p => new { p.Id, p.X, p.Y, p.Width, p.Height, hash = Convert.ToHexString(SHA256.HashData(p.Image.Span)) }) }),
        _ => PageTranslation.Hash(page.Texts)
    };
    private async Task AutomationActionAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) when (IsSettingsError(ex) || ex is TranslationException or ArgumentException)
        { _automationWindow?.Hint("ทำงานกับร่างไม่สำเร็จ · งานในโปรเจกต์ยังอยู่"); GuidedStatus.Text = ex is TranslationException or InvalidDataException ? ex.Message : FileToastDetails(ex); }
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
            { job.State = WorkflowJobState.Skipped; job.Error = "หน้าต้นทางถูกลบหรือเปลี่ยน"; }
            else if (job.State == WorkflowJobState.Review && job.Step != WorkflowStep.Read && AutomationStamp(job.Step, page) != job.InputStamp)
            { job.State = WorkflowJobState.Skipped; job.Error = "ข้อมูลต้นทางเปลี่ยน · เก็บงานที่แก้"; }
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
            { job.State = WorkflowJobState.Skipped; job.Error = "ข้อมูลต้นทางเปลี่ยนระหว่างทำงาน"; return true; }
            if (payload is null)
            {
                if (job.Step == WorkflowStep.Detect && current.Regions.IsEmpty && job.Error.Length == 0)
                {
                    _emptyDetections.GetOrCreateValue(current);
                    Document.MarkDetectionComplete(current);
                }
                job.State = WorkflowJobState.Skipped;
                job.Error = job.Error.Length > 0 ? job.Error : WorkflowRun.NoInputError;
                if (job.Step == WorkflowStep.Clean && job.Error != WorkflowRun.NoInputError &&
                    !run.Notes.Any(n => n.PageId == page.Id && n.Step == job.Step && n.Message == job.Error))
                    run.Note(page.Id, null, job.Step, job.Error);
                return true;
            }
            await SaveAutomationDraftAsync(job, payload, token);
            if (run.Recipe.Policy(job.Step) == StepPolicy.Automatic && job.Step is (WorkflowStep.Translate or WorkflowStep.Fit))
                while (Canvas.IsTransformingLettering && Document.SelectedPageId == job.PageId)
                    await WaitForEditGestureAsync(token);
            token.ThrowIfCancellationRequested();
            job.State = WorkflowJobState.Review;
            if (run.Recipe.Policy(job.Step) == StepPolicy.Automatic)
            {
                if (job.Step == WorkflowStep.Read)
                    foreach (var row in payload.Readings)
                    {
                        if (row.Columns is { Retry: true, Original.Length: 0 } retry && row.Text.Length == 0 &&
                            !row.Skipped && !row.Applied && !row.Edited && string.IsNullOrWhiteSpace(row.Target.Source))
                            run.Note(page.Id, row.Target.RegionId, job.Step, "OneOCR อ่านได้หลังปรับภาพ · ตรวจข้อความก่อนใช้",
                                retry.Alternative, row.Target);
                        if (string.IsNullOrWhiteSpace(row.Text) && !run.Notes.Any(n => n.Step == job.Step &&
                            n.PageId == page.Id && n.RegionId == row.Target.RegionId))
                            run.Note(page.Id, row.Target.RegionId, job.Step, "อ่านไม่ได้ · ต้นฉบับยังว่าง");
                        if (run.CompareSource && !string.IsNullOrWhiteSpace(row.Target.Source) && !string.IsNullOrWhiteSpace(row.Text) && row.Text.Trim() != row.Target.Source.Trim())
                            run.Note(page.Id, row.Target.RegionId, job.Step, "มีต้นฉบับเดิม · เทียบข้อความที่อ่านใหม่", row.Text, row.Target);
                    }
                if (job.Step == WorkflowStep.Detect && payload.Regions.Length == 0)
                    run.Note(page.Id, null, job.Step, "ไม่พบกรอบ · ตรวจหน้านี้");
                ApplyAutomationDraft(job, payload);
                if (job.State == WorkflowJobState.Review)
                {
                    job.State = WorkflowJobState.Failed;
                    if (job.Error.Length == 0) job.Error = "ใช้ผลอัตโนมัติไม่ได้ · ตรวจท้ายงาน";
                    run.Note(page.Id, null, job.Step, job.Error);
                }
                if (job.State == WorkflowJobState.Skipped && job.Error.Length > 0) run.Note(page.Id, null, job.Step, job.Error);
            }
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is TranslationException or Ocr.OcrException or Cleaning.CleanException or Detection.DetectionException || IsSettingsError(ex) || ex is HttpRequestException)
        {
            job.State = WorkflowJobState.Failed;
            job.Error = ex switch
            {
                TranslationException or Ocr.OcrException or Cleaning.CleanException or Detection.DetectionException => ex.Message,
                HttpRequestException => "เชื่อมต่อบริการไม่ได้ · ตรวจเครือข่ายแล้วลองใหม่",
                System.ComponentModel.Win32Exception => SafeSettingsMessage(ex),
                _ => FileToastDetails(ex)
            };
            if (run.Recipe.Policy(job.Step) == StepPolicy.Automatic)
            { run.Note(page.Id, null, job.Step, job.Error); return true; }
            return job.Step is not (WorkflowStep.Translate or WorkflowStep.Read);
        }
        finally { _automationActive = null; if (job != _automationReviewJob) job.Draft = null; RefreshAutomation(); }
    }
}

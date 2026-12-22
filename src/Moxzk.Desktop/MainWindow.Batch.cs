using Avalonia.Controls;
using Avalonia.Interactivity;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Translation;

using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop;

public sealed record BatchPageEntry(Guid Id, string Label);

public sealed partial class MainWindow
{
    private enum BatchState { Waiting, Running, Applied, Failed, Skipped, Cancelled }
    private sealed class BatchItem(PageTranslationTarget target, string label)
    {
        public PageTranslationTarget Target { get; } = target;
        public string Label { get; } = label;
        public BatchState State { get; set; }
        public string Error { get; set; } = "";
        public TranslationReference? Reference { get; set; }
        public string? VisualStamp { get; set; }
        public List<TranslatedFrame> Staged { get; } = [];
        public int NextChunk { get; set; }
        public MemoryUpdate? Memory { get; set; }
        public bool MemoryComplete { get; set; } = true;
    }
    private sealed record BatchRun(Guid DocumentId, List<BatchItem> Items, StoryContext Story, TranslationPreferences Preferences, bool ReplaceExisting)
    {
        public bool Invalidated { get; set; }
        public Settings.AppPreferences Application { get; init; } = new();
    }
    private BatchRun? _batchRun;
    private CancellationTokenSource? _batchCancellation;
    private Control? _batchPreviousFocus;
    private bool _batchReportMode;
    private enum BatchOperation { Translation, Ocr, Clean, Detection }
    private BatchOperation _latestBatchOperation;
    private bool OcrBatchSelected => BatchOperationInput.SelectedIndex == 1;
    private bool DetectionBatchSelected => BatchOperationInput.SelectedIndex == 3;
    private bool RetranslateBatchSelected => BatchOperationInput.SelectedIndex == 4;

    private bool BatchAvailable => !_closed && !_fileOperation && !_importing && !_settingsSaving &&
        _detectionTarget is null && _cleanTarget is null && _reviewOcrTarget is null && !CleanPrompt.IsVisible && !OcrPrompt.IsVisible && !ClosePrompt.IsVisible && !TranslationPrompt.IsVisible;
    private static bool Retryable(BatchItem item) => item.State is BatchState.Waiting or BatchState.Failed or BatchState.Cancelled;

    private void RefreshBatchState()
    {
        RunAllButton.IsEnabled = BatchAvailable && !IsProcessing && !Document.Pages.IsEmpty;
        var run = _batchRun;
        var current = run is not null && run.DocumentId == Document.DocumentId;
        ReportButton.IsEnabled = BatchAvailable && current;
        RetryButton.IsEnabled = BatchAvailable && current && !IsProcessing && !run!.Invalidated && run.Story.Accumulate == Document.Story.Accumulate && run.Items.Any(Retryable);
        if (_latestBatchOperation == BatchOperation.Ocr)
        {
            ReportButton.IsEnabled = BatchAvailable && !IsProcessing && _ocrBatch is { Count: > 0 } && _ocrBatch[0].Target.DocumentId == Document.DocumentId;
            RetryButton.IsEnabled = ReportButton.IsEnabled && _ocrBatch!.Any(item => item.State is OcrBatchState.Waiting or OcrBatchState.Failed);
        }
        if (_latestBatchOperation == BatchOperation.Clean)
        {
            ReportButton.IsEnabled = BatchAvailable && !IsProcessing && _cleanBatch is { Count: > 0 } && _cleanBatch[0].Target.DocumentId == Document.DocumentId;
            RetryButton.IsEnabled = ReportButton.IsEnabled && !_cleanBatchFinished && _cleanBatch!.Any(i => i.State is CleanBatchState.Waiting or CleanBatchState.Failed);
        }
        if (_latestBatchOperation == BatchOperation.Detection)
        {
            ReportButton.IsEnabled = BatchAvailable && !IsProcessing && _detectionBatch is { Count: > 0 } && _detectionBatch[0].Target.DocumentId == Document.DocumentId;
            RetryButton.IsEnabled = ReportButton.IsEnabled && _detectionBatch!.Any(i => i.State is DetectionBatchState.Waiting or DetectionBatchState.Failed);
        }
        var reportLabel = !ReportButton.IsEnabled ? "ตรวจผลคิวล่าสุด" : _latestBatchOperation switch { BatchOperation.Detection => "ตรวจผลคิวตรวจกรอบล่าสุด", BatchOperation.Ocr => "ตรวจผลคิวอ่านต้นฉบับล่าสุด", BatchOperation.Clean => "ตรวจผลคิวลบข้อความล่าสุด", _ when run?.ReplaceExisting == true => "ตรวจผลคิวแปลใหม่ล่าสุด", _ => "ตรวจผลคิวแปลล่าสุด" };
        ToolTip.SetTip(ReportButton, reportLabel); Avalonia.Automation.AutomationProperties.SetName(ReportButton, reportLabel);
        var retryLabel = _latestBatchOperation switch { BatchOperation.Detection => "ตรวจจับหน้าที่ยังไม่เสร็จ", BatchOperation.Ocr => "อ่านกรอบที่ยังอ่านไม่สำเร็จหรือยังไม่ได้อ่าน", BatchOperation.Clean => "เตรียมกรอบลบข้อความที่ยังไม่เสร็จ", _ when run?.ReplaceExisting == true => "แปลใหม่เฉพาะหน้าที่ยังไม่เสร็จ", _ => "ลองงานแปลที่ยังไม่เสร็จ" };
        ToolTip.SetTip(RetryButton, retryLabel); Avalonia.Automation.AutomationProperties.SetName(RetryButton, retryLabel);
        BatchRetryButton.IsEnabled = RetryButton.IsEnabled;
        BatchStopButton.IsVisible = _batchCancellation is not null;
        if (!BatchPrompt.IsVisible) return;
        if (_batchReportMode && current)
        {
            BatchDescription.Text = run!.ReplaceExisting
                ? "คิวนี้แปลใหม่และแทนคำแปลเดิมรวมที่แก้เอง · เก็บตำแหน่งและรูปแบบ · รับผลและเลิกทำครั้งละหน้า"
                : "คิวนี้แปลเฉพาะกรอบที่ยังไม่มีคำแปลตอนเริ่มคิว · เก็บคำแปลเดิม · รับผลและเลิกทำครั้งละหน้า";
            BatchSummary.Text = Summary(run!) + (run!.Story.Accumulate ? "\nบริบทสะสมเปิด · ใช้บริบทจากหน้าที่เสร็จแล้วต่อหน้าถัดไป" : "\nบริบทสะสมปิด · ไม่อ่านหรือเพิ่มข้อมูลอัตโนมัติ");
            BatchReportList.ItemsSource = run!.Items.Select(item => $"{item.Label} · {StateLabel(item.State)}" + (item.Error.Length > 0 ? $"\n{item.Error}" : "")).ToArray();
        }
        else if (!_batchReportMode)
        {
            var selected = BatchPageList.SelectedItems!.OfType<BatchPageEntry>().Select(p => p.Id).ToHashSet();
            var count = DetectionBatchSelected || WorkflowBatchSelected ? selected.Count : CleanBatchSelected ? Document.Pages.Where(p => selected.Contains(p.Id)).Sum(p => p.Regions.Length) : OcrBatchSelected ? Document.CaptureUnreadTargets(selected).Length : Document.CaptureTranslationTargets(selected, RetranslateBatchSelected).Length;
            BatchSummary.Text = OcrBatchSelected ? $"เลือก {selected.Count} หน้า · ต้นฉบับว่าง {count} กรอบ · อ่านสูงสุด {MaximumOcrBatch} กรอบแรกต่อคิว\nอ่านต้นฉบับในเครื่องแบบเลือกภาษาอัตโนมัติ · ตรวจผลก่อนใช้ · ไม่ส่งภาพหรือสั่งแปลอัตโนมัติ"
                : $"เลือก {selected.Count} หน้า · {count} กรอบ{(RetranslateBatchSelected ? "ที่มีต้นฉบับ" : "ที่มีต้นฉบับและยังไม่มีคำแปล")}\nโมเดล: {(_translationPreferences.Model.Length == 0 ? "ยังไม่ได้ตั้งค่า" : _translationPreferences.Model)} · ภาษา: {LanguageChoices.First(l => l.Code == _translationPreferences.Language).Label}";
            BatchStartButton.Content = OcrBatchSelected ? "เริ่มอ่านต้นฉบับ" : "เริ่มแปล";
            if (!OcrBatchSelected && !CleanBatchSelected)
                BatchSummary.Text += Document.Story.Accumulate ? "\nบริบทสะสมเปิด · ใช้ผลและเลิกทำครั้งละหน้า" : "\nบริบทสะสมปิด · ใช้เฉพาะข้อมูลในหน้าและบริบทที่กรอกเอง";
            BatchDescription.Text = OcrBatchSelected ? "อ่านเฉพาะกรอบที่ต้นฉบับว่าง · เก็บต้นฉบับและคำแปลเดิม · ตรวจผลก่อนใช้เป็นต้นฉบับ" : "แปลเฉพาะต้นฉบับที่มีแล้วและยังไม่มีคำแปล · เก็บคำแปลเดิมไว้ · ส่งต้นฉบับพร้อมบริบทเรื่องและคลังศัพท์ไป Google Gemini API";
            if (OcrBatchSelected && _ocrBatch?.Any(i => i.State == OcrBatchState.Review) == true)
            { BatchDescription.Text += " · เริ่มใหม่จะแทนผลการอ่านต้นฉบับที่ยังไม่ได้ใช้จากคิวเดิม"; BatchStartButton.Content = "เริ่มอ่านต้นฉบับใหม่"; }
            if (RetranslateBatchSelected)
            {
                var overwritten = Document.CaptureTranslationTargets(selected, replaceExisting: true).Count(t => !string.IsNullOrWhiteSpace(t.Text));
                BatchDescription.Text = $"แปลใหม่ทุกกรอบที่มีต้นฉบับในหน้าที่เลือก · จะแทนคำแปลเดิม {overwritten} กรอบ รวมที่แก้ด้วยมือ · เก็บตำแหน่งและรูปแบบ · เลิกทำแยกทีละหน้าได้";
                BatchStartButton.Content = "แปลใหม่และทับคำแปลเดิม";
            }
            if (CleanBatchSelected)
            {
                BatchSummary.Text = $"เลือก {selected.Count} หน้า · {count} กรอบ · เตรียมสูงสุด {MaximumCleanBatch} กรอบแรก\nพื้นที่ร่างสูงสุด 64 MiB · ตรวจมาสก์ก่อนสั่งสร้างตัวอย่าง · ยังไม่เปลี่ยนภาพ";
                BatchDescription.Text = "เตรียมมาสก์จากกรอบเดิม · ตรวจแก้และเลือกกรอบ → สร้างตัวอย่างทั้งคิว → ยืนยันผลพร้อมกัน · เริ่มใหม่จะแทนที่ร่างของคิวเดิม";
                BatchStartButton.Content = "เตรียมมาสก์หลายกรอบ";
            }
            if (DetectionBatchSelected)
            {
                BatchSummary.Text = $"เลือก {selected.Count} หน้า · ตรวจจับในเครื่อง · สูงสุด 256 กรอบใหม่ต่อหน้า\nตรวจผลและลำดับทีละหน้า · ยังไม่อ่านต้นฉบับ แปล หรือลบข้อความบนภาพ";
                BatchDescription.Text = "ตรวจจับจากภาพต้นฉบับ · ไม่เพิ่มกรอบซ้ำงานเดิม · เริ่มใหม่แทนที่ผลตรวจจับที่ยังไม่รับจากคิวเดิม";
                BatchStartButton.Content = File.Exists(Detection.LocalDetection.ModelPath) ? "เริ่มตรวจจับ" : "ดาวน์โหลดโมเดล 11 MB และตรวจจับ";
            }
            if (WorkflowBatchSelected)
            {
                BatchSummary.Text = $"เลือก {selected.Count} หน้า · ตรวจจับ → ตรวจกรอบ → อ่านต้นฉบับ → ยืนยันต้นฉบับ → แปล\nอ่านครั้งละไม่เกิน 256 กรอบ แล้วไปต่อชุดที่เหลือได้ · ใช้การตั้งค่า Google ตอนเริ่มแปล";
                BatchDescription.Text = "ใช้หน้าตรวจเดิมและปุ่มต่อขั้น · แปลเฉพาะต้นฉบับที่รับแล้วและยังไม่มีคำแปล · ข้ามขั้นลบข้อความบนภาพ · เริ่มงานใหม่แทนร่างผลตรวจกรอบและอ่านต้นฉบับเดิม";
                BatchStartButton.Content = File.Exists(Detection.LocalDetection.ModelPath) ? "เริ่มตรวจกรอบ" : "ดาวน์โหลดโมเดล 11 MB และเริ่มงาน";
            }
            BatchStartButton.IsEnabled = count > 0 && BatchAvailable && !IsProcessing;
        }
    }

    private static string StateLabel(BatchState state) => state switch
    {
        BatchState.Waiting => "ยังไม่ทำ", BatchState.Running => "กำลังแปล", BatchState.Applied => "ใช้คำแปลแล้ว",
        BatchState.Failed => "ไม่สำเร็จ", BatchState.Skipped => "ข้าม · ข้อมูลเปลี่ยน/หน้าออกจากโปรเจกต์", _ => "หยุดแล้ว"
    };
    private static string Summary(BatchRun run) => $"{(run.ReplaceExisting ? "คิวแปลใหม่ · ทับคำแปลเดิม" : "คิว")} {run.Items.Count} หน้า · {run.Items.Sum(i => i.Target.Frames.Count(f => f.Translate))} กรอบ\n" +
        $"สำเร็จ {run.Items.Count(i => i.State == BatchState.Applied)} หน้า · ไม่สำเร็จ {run.Items.Count(i => i.State == BatchState.Failed)} · ข้าม {run.Items.Count(i => i.State == BatchState.Skipped)} · ยังไม่เสร็จ {run.Items.Count(Retryable)}";

    private void OpenBatchClicked(object? sender, RoutedEventArgs e)
    { ShowAutomationSetup(); }

    internal void OpenSingleOperationSetup()
    {
        if (!RunAllButton.IsEnabled || BatchPrompt.IsVisible) return;
        CommitPendingEdits();
        _batchReportMode = false;
        PopulateBatchPages();
        BatchPageList.SelectedItem = BatchPageList.Items.OfType<BatchPageEntry>().FirstOrDefault(p => p.Id == Document.SelectedPageId);
        ShowBatchPrompt();
    }

    private void ShowBatchPrompt()
    {
        CommitPendingEdits();
        _batchPreviousFocus = FocusManager?.GetFocusedElement() as Control;
        BatchConfigPanel.IsVisible = BatchStartButton.IsVisible = !_batchReportMode;
        BatchReportList.IsVisible = BatchRetryButton.IsVisible = _batchReportMode;
        BatchTitle.Text = _batchReportMode ? (_batchRun?.ReplaceExisting == true ? "ผลการแปลใหม่ · ทับคำแปลเดิม" : "ผลการแปลหลายกรอบ") : "เลือกหน้าและการทำงาน";
        BatchPrompt.IsVisible = true;
        WorkspaceSurface.IsEnabled = false;
        RefreshBatchState();
        BatchCloseButton.Focus();
    }

    private void CloseBatchClicked(object? sender, RoutedEventArgs e)
    {
        BatchPrompt.IsVisible = false;
        WorkspaceSurface.IsEnabled = true;
        if (_batchPreviousFocus?.Focus() != true) Canvas.Focus();
        RefreshTranslationState();
    }
    private void BatchSelectionChanged(object? sender, SelectionChangedEventArgs e) => RefreshBatchState();
    private void PopulateBatchPages() => BatchPageList.ItemsSource = Document.Pages.Select((page, index) => new BatchPageEntry(page.Id,
        $"{index + 1}. {page.Name} · {((DetectionBatchSelected || CleanBatchSelected || WorkflowBatchSelected) ? page.Regions.Length : OcrBatchSelected ? Document.CaptureUnreadTargets(new HashSet<Guid> { page.Id }).Length : Document.CaptureTranslationTargets(new HashSet<Guid> { page.Id }, RetranslateBatchSelected).Length)} กรอบ")).ToArray();
    private void BatchOperationChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (BatchPageList is null || !BatchPrompt.IsVisible || _batchReportMode) return;
        var selected = BatchPageList.SelectedItems!.OfType<BatchPageEntry>().Select(p => p.Id).ToHashSet();
        PopulateBatchPages();
        foreach (var item in BatchPageList.Items.OfType<BatchPageEntry>().Where(p => selected.Contains(p.Id))) BatchPageList.SelectedItems!.Add(item);
        RefreshBatchState();
    }
    private void SelectAllBatchPagesClicked(object? sender, RoutedEventArgs e) => BatchPageList.SelectAll();
    private void SelectCurrentBatchPageClicked(object? sender, RoutedEventArgs e)
    {
        BatchPageList.UnselectAll();
        BatchPageList.SelectedItem = BatchPageList.Items.OfType<BatchPageEntry>().FirstOrDefault(p => p.Id == Document.SelectedPageId);
    }
    private async void ShowBatchReportClicked(object? sender, RoutedEventArgs e)
    {
        if (_automationLatest && _automationRun is { } automation && automation.DocumentId == Document.DocumentId)
        {
            if (automation.InWorkspace)
            {
                if (automation.Jobs.FirstOrDefault(j => j.WorkspaceReview || j.State == WorkflowJobState.Review) is { } pending) Document.SelectPage(pending.PageId);
                RefreshGuidedWorkflow(); return;
            }
            RefreshAutomation(); ShowAutomationWindow(); await AutomationActionAsync(() => ShowAutomationReviewAsync(_automationWindow!.SelectedJobIndex)); return;
        }
        if (!ReportButton.IsEnabled || BatchPrompt.IsVisible) return;
        if (_latestBatchOperation == BatchOperation.Detection) { _pendingDetectionBatchReview = true; RefreshDetectionState(); return; }
        if (_latestBatchOperation == BatchOperation.Ocr) { _pendingOcrBatchReview = true; RefreshOcrBatchState(); return; }
        if (_latestBatchOperation == BatchOperation.Clean) { _pendingCleanBatchReview = true; RefreshCleanBatchState(); return; }
        _batchReportMode = true; ShowBatchPrompt();
    }
    private async void StartBatchClicked(object? sender, RoutedEventArgs e)
    {
        _automationLatest = false;
        if (!BatchStartButton.IsEnabled) return;
        var ids = BatchPageList.SelectedItems!.OfType<BatchPageEntry>().Select(p => p.Id).ToHashSet();
        CloseBatchClicked(null, e);
        _pageWorkflow = null; RefreshWorkflowState();
        if (WorkflowBatchSelected) await StartPageWorkflowAsync(ids);
        else if (DetectionBatchSelected) await DetectPagesAsync(ids);
        else if (CleanBatchSelected) await PrepareCleanPagesAsync(ids);
        else if (OcrBatchSelected) await ReadPagesAsync(ids);
        else await TranslatePagesAsync(ids, replaceExisting: RetranslateBatchSelected);
    }
    private async void RetryBatchClicked(object? sender, RoutedEventArgs e)
    {
        if (!RetryButton.IsEnabled) return;
        if (_automationLatest && _automationRun is { } automation)
        { automation.RetryFailed(); await AutomationActionAsync(ContinueAutomationAsync); return; }
        if (BatchPrompt.IsVisible) CloseBatchClicked(null, e);
        if (_latestBatchOperation == BatchOperation.Detection) await RunDetectionBatchAsync();
        else if (_latestBatchOperation == BatchOperation.Clean) await RunCleanBatchAsync(false);
        else if (_latestBatchOperation == BatchOperation.Ocr) await RunOcrBatchAsync();
        else await RetryBatchAsync();
    }

    public Task TranslatePagesAsync(IReadOnlySet<Guid> pageIds, CancellationToken token = default, bool replaceExisting = false)
    {
        if (!BatchAvailable || IsProcessing || BatchPrompt.IsVisible) return Task.CompletedTask;
        CommitPendingEdits();
        var items = Document.Pages.Where(p => pageIds.Contains(p.Id)).Select(page =>
            new BatchItem(PageTranslation.Capture(Document.DocumentId, Document.Pages, page.Id, replaceExisting: replaceExisting),
                $"หน้า {Document.Pages.IndexOf(page) + 1} ตอนเริ่มคิว · {page.Name}"))
            .Where(item => item.Target.Frames.Any(f => f.Translate)).ToList();
        if (items.Count == 0)
        {
            Notify(Controls.ToastActivity.Translate, Controls.ToastKind.Information, "ไม่มีกรอบพร้อมแปล",
                replaceExisting ? "ยังไม่มีต้นฉบับในหน้าที่เลือก" : "ไม่มีต้นฉบับที่ยังไม่ได้แปลในหน้าที่เลือก");
            return Task.CompletedTask;
        }
        return RunBatchAsync(new BatchRun(Document.DocumentId, items, Document.Story, _translationPreferences, replaceExisting) { Application = _applicationPreferences }, token);
    }

    public Task RetryBatchAsync(CancellationToken token = default) => !BatchAvailable || IsProcessing || BatchPrompt.IsVisible || _batchRun is not { } run || run.Invalidated || run.DocumentId != Document.DocumentId
        ? Task.CompletedTask : RunBatchAsync(run, token);

    private async Task RunBatchAsync(BatchRun run, CancellationToken token)
    {
        if (run.Story.Accumulate != Document.Story.Accumulate) { TranslationStatus.Text = "โหมดบริบทเปลี่ยน · เริ่มคิวใหม่สำหรับงานที่เหลือ"; return; }
        string? key;
        try { key = ReadActiveGoogleKey(); }
        catch (Exception ex) when (IsSettingsError(ex)) { ShowTranslationError(SafeSettingsMessage(ex)); return; }
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(_translationPreferences.Model) || _translationSettingsError is not null)
        { TranslationSettingsClicked(null, new RoutedEventArgs()); return; }
        var preferences = run.Preferences;
        _latestBatchOperation = BatchOperation.Translation;
        _batchRun = run;
        foreach (var item in run.Items.Where(Retryable)) { item.State = BatchState.Waiting; item.Error = ""; }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _batchCancellation = cancellation;
        BatchItem? active = null;
        bool IsCurrent(BatchItem item) => Document.IsCurrentPageTranslation(item.Target, run.Story.Accumulate) &&
            (item.VisualStamp is null || Document.Pages.FirstOrDefault(p => p.Id == item.Target.PageId) is { } page &&
                Imaging.GoogleImageInput.Stamp(page, TranslationVisualRegions(page, item.Target.Frames), overview: true) == item.VisualStamp);
        void TargetsChanged()
        {
            if (run.DocumentId != Document.DocumentId || run.Story.Accumulate != Document.Story.Accumulate) { run.Invalidated = true; cancellation.Cancel(); return; }
            if (active is not null && !IsCurrent(active))
            { run.Invalidated = true; active.State = BatchState.Skipped; active.Error = "ข้อมูลหรือลำดับหน้าเปลี่ยน · เริ่มคิวใหม่สำหรับงานที่เหลือ"; cancellation.Cancel(); }
        }
        Document.Changed += TargetsChanged;
        ImportProgress.IsVisible = true;
        RefreshTranslationState();
        try
        {
            foreach (var item in run.Items.Where(i => i.State == BatchState.Waiting))
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (!IsCurrent(item))
                { run.Invalidated = true; item.State = BatchState.Skipped; item.Error = "ข้อมูลหรือลำดับหน้าเปลี่ยน · เริ่มคิวใหม่สำหรับงานที่เหลือ"; break; }
                active = item; item.State = BatchState.Running;
                var reference = PageTranslation.Reference(Document.Pages, run.Story with { Memories = Document.Story.Memories }, item.Target.PageId, preferences.Language);
                if (item.Reference is { } previous && (previous.PrefixStamp != reference.PrefixStamp || previous.OwnerStamp != reference.OwnerStamp))
                { run.Invalidated = true; item.State = BatchState.Skipped; item.Error = "บริบทเปลี่ยน · เริ่มคิวใหม่สำหรับงานที่เหลือ"; break; }
                item.Reference = reference;
                try
                {
                    var page = Document.Pages.First(p => p.Id == item.Target.PageId);
                    var chunks = PageTranslation.Chunks(item.Target.Frames);
                    Imaging.GoogleVisualInput? visual = null;
                    if (run.Application.Workflow.Images == ImageInputMode.Page)
                    {
                        var regions = TranslationVisualRegions(page, item.Target.Frames);
                        item.VisualStamp ??= Imaging.GoogleImageInput.Stamp(page, regions, overview: true);
                        visual = await Imaging.GoogleImageInput.PreparePageAsync(page, regions, run.Application.ImageRequestMiB, cancellation.Token);
                    }
                    for (; item.NextChunk < chunks.Length; item.NextChunk++)
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        TranslationStatus.Text = $"กำลังแปล {run.Items.IndexOf(item) + 1}/{run.Items.Count} หน้า · {item.Label} · ชุด {item.NextChunk + 1}/{chunks.Length} · หยุดได้";
                        RefreshBatchState();
                        var effective = item.Memory is { } draft ? reference with { Summary = PageTranslation.Summaries([reference.Summary, draft.Summary]), Terms = draft.Terms } : reference;
                        var result = await _cloud.TranslateAsync(key, preferences.Model, chunks[item.NextChunk], preferences.Language, effective, run.Story.Accumulate, preferences.ThinkingLevel, cancellation.Token,
                            visual, TimeSpan.FromSeconds(run.Application.RequestTimeoutSeconds));
                        cancellation.Token.ThrowIfCancellationRequested();
                        if (item.Staged.Sum(f => (long)f.Text.Length) + result.Translations.Sum(f => (long)f.Text.Length) > PageTranslation.PageOutputCharacters) throw new TranslationException("ผลแปลหนึ่งหน้าใหญ่เกินกำหนด · ยังไม่ได้ใช้ผลหน้านี้");
                        item.Staged.AddRange(result.Translations);
                        if (result.Memory is not null) item.Memory = result.Memory with
                        {
                            Summary = PageTranslation.Summaries([item.Memory?.Summary ?? "", result.Memory.Summary], 2000)
                        };
                        else if (run.Story.Accumulate) item.MemoryComplete = false;
                        if (result.Warning.Length > 0) item.Error = result.Warning;
                    }
                    var reply = new PageTranslationReply([.. item.Staged], item.MemoryComplete ? item.Memory : null, item.Error);
                    var appearances = await Imaging.AutomaticLettering.PrepareAsync(page, reply.Translations, cancellation.Token,
                        run.Application.DefaultFontFamily, Imaging.McpLettering.ProtectedWords(reference, reply.Memory), context: Document.DialogueContext);
                    while (Canvas.IsEditingSelection) await WaitForEditGestureAsync(cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (_closed || run.DocumentId != Document.DocumentId) return;
                    active = null;
                    item.State = ApplyPageTranslation(item.Target, reply, reference, preferences.Language, true, run.Application.DefaultFontFamily,
                        out var overflows, appearances: appearances) ? BatchState.Applied : BatchState.Skipped;
                    if (item.State == BatchState.Skipped) { run.Invalidated = true; item.Error = "ข้อมูลหรือบริบทเปลี่ยน · เริ่มคิวใหม่สำหรับงานที่เหลือ"; break; }
                    if (overflows) item.Error += " · ข้อความยังล้นกรอบ · ปรับก่อนส่งออก";
                }
                catch (OperationCanceledException)
                { if (item.State != BatchState.Skipped) item.State = BatchState.Cancelled; throw; }
                catch (Exception ex) when (ex is TranslationException or InvalidDataException)
                { item.State = BatchState.Failed; item.Error = ex.Message; break; }
                finally { active = null; }
                RefreshBatchState();
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            Document.Changed -= TargetsChanged;
            _batchCancellation = null;
            if (!_closed)
            {
                ImportProgress.IsVisible = _fileOperation || _importing;
                if (_batchRun == run && run.DocumentId == Document.DocumentId)
                {
                    TranslationStatus.Text = Summary(run) + " · เปิดรายงานเพื่อดูหรือลองงานที่เหลือ";
                    NotifyBatchResult(Controls.ToastActivity.Translate,
                        run.Items.Any(i => i.State == BatchState.Failed) ? "คิวแปลมีหน้าที่ไม่สำเร็จ" : "คิวแปลเสร็จแล้ว",
                        $"ใช้คำแปล {run.Items.Count(i => i.State == BatchState.Applied)} จาก {run.Items.Count} หน้า",
                        cancellation.IsCancellationRequested,
                        run.Items.Any(i => i.State is BatchState.Failed or BatchState.Skipped or BatchState.Waiting),
                        run.Items.Select(i => (i.Label, i.Error)));
                }
                RefreshTranslationState();
            }
        }
    }
}

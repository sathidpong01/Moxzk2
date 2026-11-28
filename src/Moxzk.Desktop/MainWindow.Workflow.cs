using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private enum WorkflowPhase { Detection, Ocr, Translation }
    private sealed class PageWorkflow(Guid documentId, HashSet<Guid> pages)
    {
        public Guid DocumentId { get; } = documentId;
        public HashSet<Guid> Pages { get; } = pages;
        public WorkflowPhase Phase { get; set; }
        public List<DetectionBatchItem>? Detection { get; set; }
        public List<OcrBatchItem>? Ocr { get; set; }
        public HashSet<Guid> QueuedRegions { get; } = [];
    }
    private PageWorkflow? _pageWorkflow;
    private bool WorkflowBatchSelected => BatchOperationInput.SelectedIndex == 5;
    private static bool DetectionReviewed(DetectionBatchItem item) => item.State == DetectionBatchState.Applied ||
        item.State == DetectionBatchState.Review && item.Choices?.Any(c => c.Included) == false;

    public async Task StartPageWorkflowAsync(IReadOnlySet<Guid> pageIds, CancellationToken token = default)
    {
        if (!BatchAvailable || IsProcessing || BatchPrompt.IsVisible) return;
        CommitPendingEdits();
        var pages = Document.Pages.Where(p => pageIds.Contains(p.Id)).Select(p => p.Id).ToHashSet();
        if (pages.Count == 0) return;
        var flow = new PageWorkflow(Document.DocumentId, pages);
        _pageWorkflow = flow;
        _ocrBatch = null; _pendingOcrBatchReview = false;
        var detection = DetectPagesAsync(pages, token);
        if (_pageWorkflow == flow) flow.Detection = _detectionBatch;
        RefreshWorkflowState();
        await detection;
        if (!_closed) RefreshWorkflowState();
    }

    private void RefreshWorkflowState()
    {
        var flow = _pageWorkflow;
        if (flow is not null && (_closed || flow.DocumentId != Document.DocumentId ||
            flow.Pages.Any(id => !Document.Pages.Any(p => p.Id == id)) ||
            flow.Detection is not null && (!ReferenceEquals(flow.Detection, _detectionBatch) || flow.Phase == WorkflowPhase.Detection && _latestBatchOperation != BatchOperation.Detection) ||
            flow.Ocr is not null && (!ReferenceEquals(flow.Ocr, _ocrBatch) || flow.Phase == WorkflowPhase.Ocr && _latestBatchOperation != BatchOperation.Ocr)))
            _pageWorkflow = flow = null;
        WorkflowTools.IsVisible = flow is not null;
        DetectionContinueButton.IsVisible = flow is { Phase: WorkflowPhase.Detection, Detection: not null } && _reviewingDetectionBatch;
        OcrContinueButton.IsVisible = flow is { Ocr: not null } && _reviewingOcrBatch;
        if (flow is null) return;
        var available = !IsProcessing && !_fileOperation && !_importing && !_settingsSaving && !Canvas.IsEditingSelection &&
            !ClosePrompt.IsVisible && !TranslationPrompt.IsVisible && !BatchPrompt.IsVisible && !CleanPrompt.IsVisible &&
            (!DetectionPrompt.IsVisible || DetectionContinueButton.IsVisible) && (!OcrPrompt.IsVisible || OcrContinueButton.IsVisible);
        var nextIsOcr = false;
        var moreOcr = false;
        var detail = $"ใช้ต้นฉบับที่ยืนยันแล้วใน {flow.Pages.Count} หน้า · เก็บคำแปลเดิม";
        if (flow.Phase == WorkflowPhase.Detection)
        {
            var run = flow.Detection;
            var accepted = run?.Where(DetectionReviewed).Select(i => i.Target.Page.Id).ToHashSet() ?? [];
            available &= run is not null && accepted.Count > 0 && !run.Any(i => i.State is DetectionBatchState.Waiting or DetectionBatchState.Running ||
                i.State == DetectionBatchState.Review && i.Choices?.Any(c => c.Included) != false);
            nextIsOcr = Document.CaptureUnreadTargets(accepted).Length > 0;
            detail = $"ตรวจทุกหน้า: รับกรอบที่ใช้ หรือเอาเครื่องหมายเลือกออกทั้งหมด · ไปต่อ {accepted.Count}/{flow.Pages.Count} หน้า · ข้ามหน้าที่ล้มเหลว/ข้อมูลเปลี่ยน";
        }
        else
        {
            available &= flow.Phase == WorkflowPhase.Translation || flow.Ocr is not null;
            available &= flow.Ocr?.Any(i => i.State is OcrBatchState.Waiting or OcrBatchState.Reading ||
                i.State == OcrBatchState.Review && !string.IsNullOrWhiteSpace(i.Draft)) != true;
            if (Document.CaptureUnreadTargets(flow.Pages).Any(t => !flow.QueuedRegions.Contains(t.RegionId)))
            {
                nextIsOcr = moreOcr = true;
                detail = "อ่านกรอบที่ยังไม่เข้าคิว ชุดละไม่เกิน 256 กรอบ · ใช้ผลที่ต้องการ หรือลบร่างเพื่อข้าม · งานที่ล้มเหลวข้ามได้";
            }
            else detail += " · ใช้ผลการอ่านต้นฉบับที่ต้องการ หรือลบร่างเพื่อข้าม · งานที่ล้มเหลวข้ามได้";
        }
        WorkflowNextButton.IsEnabled = DetectionContinueButton.IsEnabled = OcrContinueButton.IsEnabled = available;
        WorkflowEndButton.IsEnabled = !IsProcessing;
        var next = moreOcr ? "อ่านต้นฉบับชุดถัดไป" : nextIsOcr ? "อ่านต้นฉบับต่อ" : "แปลต่อ";
        DetectionContinueButton.Content = nextIsOcr ? "อ่านต้นฉบับต่อ" : "แปลต่อ";
        OcrContinueButton.Content = moreOcr ? "อ่านต้นฉบับชุดถัดไป" : "แปลต่อ";
        ToolTip.SetTip(WorkflowNextButton, next + "\n" + detail);
        AutomationProperties.SetName(WorkflowNextButton, next + " · " + detail);
        ToolTip.SetTip(DetectionContinueButton, detail); ToolTip.SetTip(OcrContinueButton, detail);
    }

    private void EndWorkflowClicked(object? sender, RoutedEventArgs e)
    {
        if (sender == GuidedEnd) GuidedOptions.Flyout?.Hide();
        if (_automationRun is { } run && (_automationLatest || sender == GuidedEnd && run == CurrentGuidedRun))
        {
            if (!IsProcessing) { run.Ended = true; RefreshAutomation(); RefreshGuidedWorkflow(); _ = AutomationActionAsync(CheckpointAutomationAsync); }
            return;
        }
        if (IsProcessing) return;
        _pageWorkflow = null; RefreshWorkflowState();
        TranslationStatus.Text = "จบงานแล้ว · เก็บกรอบ ต้นฉบับ และคำแปลที่รับไว้ · ร่างเดิมยังเปิดจากรายงานได้";
    }

    private async void ContinueWorkflowClicked(object? sender, RoutedEventArgs e)
    {
        if (_automationLatest && _automationRun is not null)
        { if (_automationRun.InWorkspace) { await AutomationActionAsync(ContinueGuidedWorkflowAsync); return; }
            if (_automationRun.Next() is null) { RefreshAutomation(); ShowAutomationWindow(); }
            else await AutomationActionAsync(ContinueAutomationAsync);
            return;
        }
        await ContinuePageWorkflowAsync();
    }

    public async Task ContinuePageWorkflowAsync()
    {
        RefreshWorkflowState();
        if (_pageWorkflow is not { } flow || !WorkflowNextButton.IsEnabled) return;
        if (flow.Phase == WorkflowPhase.Detection)
        {
            flow.Pages.IntersectWith(flow.Detection!.Where(DetectionReviewed).Select(i => i.Target.Page.Id));
            CancelDetection();
        }
        else HideOcrReview();
        if (_pageWorkflow != flow) return;
        if (Document.CaptureUnreadTargets(flow.Pages).Any(t => !flow.QueuedRegions.Contains(t.RegionId)))
        {
            flow.Phase = WorkflowPhase.Ocr; flow.Ocr = null;
            var reading = ReadPagesAsync(flow.Pages, flow.QueuedRegions);
            if (_pageWorkflow == flow)
            {
                flow.Ocr = _ocrBatch;
                if (flow.Ocr is { } run) flow.QueuedRegions.UnionWith(run.Select(i => i.Target.RegionId));
            }
            RefreshWorkflowState();
            await reading;
        }
        else
        {
            flow.Phase = WorkflowPhase.Translation;
            if (Document.CaptureTranslationTargets(flow.Pages).IsEmpty)
            {
                _pageWorkflow = null;
                TranslationStatus.Text = "จบงานแล้ว · ไม่มีต้นฉบับที่ยืนยันแล้วและยังไม่มีคำแปลในหน้าที่เลือก";
            }
            else
            {
                var previous = _batchRun;
                await TranslatePagesAsync(flow.Pages);
                if (_pageWorkflow == flow && _batchRun != previous) _pageWorkflow = null;
            }
        }
        if (!_closed) RefreshWorkflowState();
    }
}

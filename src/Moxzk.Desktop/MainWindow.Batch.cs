using Avalonia.Controls;
using Avalonia.Interactivity;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Translation;

namespace Moxzk.Desktop;

public sealed record BatchPageEntry(Guid Id, string Label);

public sealed partial class MainWindow
{
    private enum BatchState { Waiting, Running, Applied, Failed, Skipped, Cancelled }
    private sealed class BatchItem(TranslationTarget target, string label)
    {
        public TranslationTarget Target { get; } = target;
        public string Label { get; } = label;
        public BatchState State { get; set; }
        public string Error { get; set; } = "";
    }
    private sealed record BatchRun(Guid DocumentId, List<BatchItem> Items);
    private BatchRun? _batchRun;
    private CancellationTokenSource? _batchCancellation;
    private Control? _batchPreviousFocus;
    private bool _batchReportMode;
    private enum BatchOperation { Translation, Ocr, Clean }
    private BatchOperation _latestBatchOperation;
    private bool OcrBatchSelected => BatchOperationInput.SelectedIndex == 1;

    private bool BatchAvailable => !_closed && !_fileOperation && !_importing && !_settingsSaving &&
        _detectionTarget is null && _cleanTarget is null && _reviewOcrTarget is null && !CleanPrompt.IsVisible && !OcrPrompt.IsVisible && !ClosePrompt.IsVisible && !TranslationPrompt.IsVisible;
    private static bool Retryable(BatchItem item) => item.State is BatchState.Waiting or BatchState.Failed or BatchState.Cancelled;

    private void RefreshBatchState()
    {
        RunAllButton.IsEnabled = BatchAvailable && !IsProcessing && !Document.Pages.IsEmpty;
        var run = _batchRun;
        var current = run is not null && run.DocumentId == Document.DocumentId;
        ReportButton.IsEnabled = BatchAvailable && current;
        RetryButton.IsEnabled = BatchAvailable && current && !IsProcessing && run!.Items.Any(Retryable);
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
        var reportLabel = _latestBatchOperation switch { BatchOperation.Ocr => "ผล OCR หลายกรอบ / Review OCR suggestions", BatchOperation.Clean => "ตรวจ mask และตัวอย่าง Clean หลายกรอบ / Review Clean queue", _ => "ผลการแปลหลายกรอบ / Translation queue report" };
        ToolTip.SetTip(ReportButton, reportLabel); Avalonia.Automation.AutomationProperties.SetName(ReportButton, reportLabel);
        var retryLabel = _latestBatchOperation switch { BatchOperation.Ocr => "อ่านกรอบ OCR ที่ยังไม่สำเร็จหรือยังไม่ทำ / Retry unfinished OCR", BatchOperation.Clean => "เตรียมกรอบ Clean ที่ยังไม่เสร็จ / Retry Clean preparation", _ => "ลองงานแปลที่ยังไม่เสร็จ / Retry unfinished translations" };
        ToolTip.SetTip(RetryButton, retryLabel); Avalonia.Automation.AutomationProperties.SetName(RetryButton, retryLabel);
        BatchRetryButton.IsEnabled = RetryButton.IsEnabled;
        BatchStopButton.IsVisible = _batchCancellation is not null;
        if (!BatchPrompt.IsVisible) return;
        if (_batchReportMode && current)
        {
            BatchSummary.Text = Summary(run!);
            BatchReportList.ItemsSource = run!.Items.Select(item => $"{item.Label} · {StateLabel(item.State)}" + (item.Error.Length > 0 ? $"\n{item.Error}" : "")).ToArray();
        }
        else if (!_batchReportMode)
        {
            var selected = BatchPageList.SelectedItems!.OfType<BatchPageEntry>().Select(p => p.Id).ToHashSet();
            var count = CleanBatchSelected ? Document.Pages.Where(p => selected.Contains(p.Id)).Sum(p => p.Regions.Length) : OcrBatchSelected ? Document.CaptureUnreadTargets(selected).Length : Document.CaptureUntranslatedTargets(selected).Length;
            BatchSummary.Text = OcrBatchSelected ? $"เลือก {selected.Count} หน้า · ต้นฉบับว่าง {count} กรอบ · อ่านสูงสุด {MaximumOcrBatch} กรอบแรกต่อคิว\nOCR English/Latin ในเครื่อง · ตรวจผลก่อนใช้ · ไม่ส่งภาพหรือสั่งแปลอัตโนมัติ"
                : $"เลือก {selected.Count} หน้า · มี {count} กรอบที่มีต้นฉบับและยังไม่มีคำแปล\nโมเดล: {(_translationPreferences.Model.Length == 0 ? "ยังไม่ได้ตั้งค่า" : _translationPreferences.Model)} · ภาษา: {LanguageChoices.First(l => l.Code == _translationPreferences.Language).Label}";
            BatchStartButton.Content = OcrBatchSelected ? "เริ่ม OCR" : "เริ่มแปล";
            BatchDescription.Text = OcrBatchSelected ? "อ่านเฉพาะกรอบที่ต้นฉบับว่าง · เก็บต้นฉบับและคำแปลเดิม · ตรวจผลก่อนใช้เป็นต้นฉบับ" : "แปลเฉพาะต้นฉบับที่มีแล้วและยังไม่มีคำแปล · เก็บคำแปลเดิมไว้ · ส่งเฉพาะข้อความไป Ollama Cloud";
            if (OcrBatchSelected && _ocrBatch?.Any(i => i.State == OcrBatchState.Review) == true)
            { BatchDescription.Text += " · เริ่มใหม่จะแทนผล OCR ที่ยังไม่ได้ใช้จากคิวเดิม"; BatchStartButton.Content = "เริ่ม OCR ใหม่"; }
            if (CleanBatchSelected)
            {
                BatchSummary.Text = $"เลือก {selected.Count} หน้า · {count} กรอบ · เตรียมสูงสุด {MaximumCleanBatch} กรอบแรก\nพื้นที่ร่างสูงสุด 64 MiB · ตรวจ mask ก่อนสั่งสร้างตัวอย่าง · ยังไม่เปลี่ยนภาพ";
                BatchDescription.Text = "เตรียม mask จากกรอบเดิม · ตรวจแก้และเลือกกรอบ → สร้างตัวอย่างทั้งคิว → ยืนยันผลพร้อมกัน · เริ่มใหม่แทนที่ร่าง Clean คิวเดิม";
                BatchStartButton.Content = "เตรียม mask หลายกรอบ";
            }
            BatchStartButton.IsEnabled = count > 0 && BatchAvailable && !IsProcessing;
        }
    }

    private static string StateLabel(BatchState state) => state switch
    {
        BatchState.Waiting => "ยังไม่ทำ", BatchState.Running => "กำลังแปล", BatchState.Applied => "ใช้คำแปลแล้ว",
        BatchState.Failed => "ไม่สำเร็จ", BatchState.Skipped => "ข้าม · ข้อมูลเปลี่ยน/หน้าออกจากโปรเจกต์", _ => "หยุดแล้ว"
    };
    private static string Summary(BatchRun run) => $"คิว {run.Items.Select(i => i.Target.PageId).Distinct().Count()} หน้า · {run.Items.Count} กรอบ\n" +
        $"สำเร็จ {run.Items.Count(i => i.State == BatchState.Applied)} · ไม่สำเร็จ {run.Items.Count(i => i.State == BatchState.Failed)} · ข้าม {run.Items.Count(i => i.State == BatchState.Skipped)} · ยังไม่เสร็จ {run.Items.Count(Retryable)}";

    private void OpenBatchClicked(object? sender, RoutedEventArgs e)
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
        BatchTitle.Text = _batchReportMode ? "ผลการแปลหลายกรอบ" : "เลือกหน้าและการทำงาน";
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
        $"{index + 1}. {page.Name} · {(CleanBatchSelected ? page.Regions.Length : OcrBatchSelected ? Document.CaptureUnreadTargets(new HashSet<Guid> { page.Id }).Length : Document.CaptureUntranslatedTargets(new HashSet<Guid> { page.Id }).Length)} กรอบ")).ToArray();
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
    private void ShowBatchReportClicked(object? sender, RoutedEventArgs e)
    {
        if (!ReportButton.IsEnabled || BatchPrompt.IsVisible) return;
        if (_latestBatchOperation == BatchOperation.Ocr) { _pendingOcrBatchReview = true; RefreshOcrBatchState(); return; }
        if (_latestBatchOperation == BatchOperation.Clean) { _pendingCleanBatchReview = true; RefreshCleanBatchState(); return; }
        _batchReportMode = true; ShowBatchPrompt();
    }
    private async void StartBatchClicked(object? sender, RoutedEventArgs e)
    {
        if (!BatchStartButton.IsEnabled) return;
        var ids = BatchPageList.SelectedItems!.OfType<BatchPageEntry>().Select(p => p.Id).ToHashSet();
        CloseBatchClicked(null, e);
        if (CleanBatchSelected) await PrepareCleanPagesAsync(ids);
        else if (OcrBatchSelected) await ReadPagesAsync(ids);
        else await TranslatePagesAsync(ids);
    }
    private async void RetryBatchClicked(object? sender, RoutedEventArgs e)
    {
        if (!RetryButton.IsEnabled) return;
        if (BatchPrompt.IsVisible) CloseBatchClicked(null, e);
        if (_latestBatchOperation == BatchOperation.Clean) await RunCleanBatchAsync(false);
        else if (_latestBatchOperation == BatchOperation.Ocr) await RunOcrBatchAsync();
        else await RetryBatchAsync();
    }

    public Task TranslatePagesAsync(IReadOnlySet<Guid> pageIds, CancellationToken token = default)
    {
        if (!BatchAvailable || IsProcessing || BatchPrompt.IsVisible) return Task.CompletedTask;
        CommitPendingEdits();
        var items = Document.CaptureUntranslatedTargets(pageIds).Select(target =>
        {
            var page = Document.Pages.First(p => p.Id == target.PageId);
            var frame = target.RegionId is { } regionId ? page.Regions.IndexOf(page.Regions.First(r => r.Id == regionId)) : page.Texts.IndexOf(page.Texts.First(t => t.Id == target.TextId));
            return new BatchItem(target, $"หน้า {Document.Pages.IndexOf(page) + 1} ตอนเริ่มคิว · {page.Name} · {(target.RegionId is null ? "ข้อความ" : "ต้นฉบับ")} {frame + 1}");
        }).ToList();
        if (items.Count == 0) { TranslationStatus.Text = "ไม่มีกรอบที่มีต้นฉบับและยังไม่มีคำแปลในหน้าที่เลือก"; return Task.CompletedTask; }
        return RunBatchAsync(new(Document.DocumentId, items), token);
    }

    public Task RetryBatchAsync(CancellationToken token = default) => !BatchAvailable || IsProcessing || BatchPrompt.IsVisible || _batchRun is not { } run || run.DocumentId != Document.DocumentId
        ? Task.CompletedTask : RunBatchAsync(run, token);

    private async Task RunBatchAsync(BatchRun run, CancellationToken token)
    {
        string? key;
        try { key = _translationStore.ReadKey(); }
        catch (Exception ex) when (IsSettingsError(ex)) { ShowTranslationError(SafeSettingsMessage(ex)); return; }
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(_translationPreferences.Model) || _translationSettingsError is not null)
        { TranslationSettingsClicked(null, new RoutedEventArgs()); return; }
        var preferences = _translationPreferences;
        _latestBatchOperation = BatchOperation.Translation;
        _batchRun = run;
        foreach (var item in run.Items.Where(Retryable)) { item.State = BatchState.Waiting; item.Error = ""; }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _batchCancellation = cancellation;
        CancellationTokenSource? request = null;
        BatchItem? active = null;
        void TargetsChanged()
        {
            if (run.DocumentId != Document.DocumentId) { cancellation.Cancel(); return; }
            foreach (var item in run.Items.Where(i => i.State is BatchState.Waiting or BatchState.Running))
                if (!Document.Pages.Any(p => p.Id == item.Target.PageId))
                { item.State = BatchState.Skipped; if (item == active) request?.Cancel(); }
        }
        Document.Changed += TargetsChanged;
        ImportProgress.IsVisible = true;
        RefreshTranslationState();
        try
        {
            foreach (var item in run.Items.Where(i => i.State == BatchState.Waiting))
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (!Document.IsCurrentTranslationTarget(item.Target)) { item.State = BatchState.Skipped; continue; }
                active = item;
                using var itemCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                request = itemCancellation; item.State = BatchState.Running;
                TranslationStatus.Text = $"กำลังแปล {run.Items.IndexOf(item) + 1}/{run.Items.Count} · {item.Label} · หยุดได้";
                RefreshBatchState();
                try
                {
                    var result = await _cloud.TranslateAsync(key, preferences.Model, item.Target.Source, preferences.Language, itemCancellation.Token);
                    while (Canvas.IsEditingSelection) await WaitForEditGestureAsync(itemCancellation.Token);
                    itemCancellation.Token.ThrowIfCancellationRequested();
                    if (_closed || run.DocumentId != Document.DocumentId) return;
                    item.State = ApplyTranslation(item.Target, result, out var overflows) ? BatchState.Applied : BatchState.Skipped;
                    if (item.State == BatchState.Applied && overflows) item.Error = "ข้อความยังล้นกรอบ · ขยายกรอบคำแปลหรือปรับขนาดอักษรก่อนส่งออก";
                }
                catch (OperationCanceledException)
                { if (item.State != BatchState.Skipped) item.State = BatchState.Cancelled; cancellation.Token.ThrowIfCancellationRequested(); }
                catch (TranslationException ex)
                { item.State = BatchState.Failed; item.Error = ex.Message; break; }
                finally { request = null; active = null; }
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
                if (_batchRun == run && run.DocumentId == Document.DocumentId) TranslationStatus.Text = Summary(run) + " · เปิดรายงานเพื่อดูหรือลองงานที่เหลือ";
                RefreshTranslationState();
            }
        }
    }
}

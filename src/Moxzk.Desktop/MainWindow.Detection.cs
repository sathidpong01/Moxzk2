using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop;

public sealed class DetectionChoice(DetectedRegion box)
{
    public DetectedRegion Box { get; } = box;
    public bool Included { get; set; } = true;
    public int Number { get; set; }
    public string Label => $"{Number} · {Box.Confidence:P0} · {Box.Width:0} × {Box.Height:0} px";
}

public sealed partial class MainWindow
{
    private DetectionTarget? _detectionTarget;
    private CancellationTokenSource? _detectionCancellation;
    private List<DetectionChoice>? _detectionChoices;
    private bool _detectionInvalidated, _pendingDetectionReview;
    private Control? _detectionPreviousFocus;

    private bool DetectionAvailable => BatchAvailable && !IsProcessing && !BatchPrompt.IsVisible && _detectionTarget is null && Document.SelectedPage is not null;
    private void RefreshDetectionState()
    {
        RefreshDetectionBatchState();
        DetectButton.IsEnabled = DetectionAvailable;
        if (_detectionTarget is not { } target) return;
        if (target.DocumentId != Document.DocumentId) { CancelDetection(); return; }
        if ((!_reviewingDetectionBatch || CurrentDetectionBatchItem?.State == DetectionBatchState.Review) && !Document.IsCurrentDetectionTarget(target)) { _detectionInvalidated = true; _detectionCancellation?.Cancel(); }
        if (_pendingDetectionReview && !IsProcessing && !_fileOperation && !_importing && !HasBlockingModal() && !Canvas.IsEditingSelection && !_closed)
        {
            _pendingDetectionReview = false;
            if (_detectionInvalidated) { CancelDetection(); ClearProcessingToastStatus(); NotifyObsolete(Controls.ToastActivity.Detect, "ไม่ได้ใช้ผลตรวจจับ", "หน้าหรือกรอบเปลี่ยนไปแล้ว"); return; }
            ShowDetection();
        }
        var selectedCount = _detectionChoices?.Count(c => c.Included) ?? 0;
        var available = EditorDocument.MaxRegions - target.Page.Regions.Length;
        DetectionApplyButton.IsEnabled = (!_reviewingDetectionBatch || CurrentDetectionBatchItem?.State == DetectionBatchState.Review) && _detectionCancellation is null && !_detectionInvalidated && selectedCount > 0 && selectedCount <= available;
        DetectionStartButton.IsVisible = !_reviewingDetectionBatch && _detectionChoices is null;
        DetectionStartButton.IsEnabled = _detectionCancellation is null && !_detectionInvalidated;
        DetectionStartButton.Content = File.Exists(LocalDetection.ModelPath) ? "ตรวจจับหน้านี้" : "ดาวน์โหลดโมเดล 11 MB และตรวจจับ";
        DetectionInstallButton.IsEnabled = !_reviewingDetectionBatch && _detectionCancellation is null && !_detectionInvalidated;
        DetectionResults.IsEnabled = !_reviewingDetectionBatch || CurrentDetectionBatchItem?.State == DetectionBatchState.Review;
        DetectionAllButton.IsEnabled = DetectionNoneButton.IsEnabled = DetectionResults.IsEnabled && _detectionChoices is { Count: > 0 };
        DetectionUpButton.IsEnabled = DetectionResults.IsEnabled && DetectionResults.SelectedIndex > 0;
        DetectionDownButton.IsEnabled = DetectionResults.IsEnabled && _detectionChoices is { } choices && DetectionResults.SelectedIndex >= 0 && DetectionResults.SelectedIndex < choices.Count - 1;
        if (_detectionInvalidated) DetectionStatus.Text = "หน้าหรือกรอบเปลี่ยนไปแล้ว · ยกเลิกแล้วตรวจจับใหม่ งานเดิมยังอยู่";
        RefreshWorkflowState();
    }

    private void DetectClicked(object? sender, RoutedEventArgs e)
    {
        if (!DetectionAvailable) return;
        CommitPendingEdits();
        DetectionBatchPages.IsVisible = DetectionBatchRetryButton.IsVisible = false;
        DetectionCancelButton.Content = "ยกเลิก";
        _detectionTarget = new(Document.DocumentId, Document.SelectedPage!);
        _detectionInvalidated = false; _detectionChoices = null;
        _detectionPreviousFocus = FocusManager?.GetFocusedElement() as Control;
        DetectionImage.SetPage(_detectionTarget.Page);
        DetectionResults.ItemsSource = null;
        DetectionStatus.Text = "ตรวจจับเฉพาะข้อความบนภาพต้นฉบับในเครื่อง · ไม่อ่านต้นฉบับ หรือแปลอัตโนมัติ · ภาพยาวรองรับสัดส่วนไม่เกิน 3.5:1";
        ShowDetection();
    }

    private void ShowDetection()
    {
        CommitPendingEdits();
        DetectionPageLabel.Text = $"{_detectionTarget!.Page.Name} · กรอบทองคืองานเดิม · กรอบน้ำเงินคือผลที่เลือกเพิ่ม";
        DetectionPrompt.IsVisible = true; WorkspaceSurface.IsEnabled = false;
        UpdateDetectionPreview();
        if (_detectionChoices is null) DetectionStartButton.Focus(); else DetectionResults.Focus();
    }

    private async void DetectionStartClicked(object? sender, RoutedEventArgs e) => await DetectCurrentPageAsync();
    public async Task DetectCurrentPageAsync(CancellationToken token = default)
    {
        if (IsProcessing || _detectionTarget is not { } target || _detectionInvalidated || _detectionChoices is not null) return;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        request.CancelAfter(TimeSpan.FromMinutes(5));
        _detectionCancellation = cancellation;
        DetectionPrompt.IsVisible = false; WorkspaceSurface.IsEnabled = true;
        ImportProgress.IsVisible = true;
        TranslationStatus.Text = File.Exists(LocalDetection.ModelPath) ? "กำลังตรวจจับกรอบต้นฉบับในเครื่อง · หยุดได้" : "กำลังดาวน์โหลดโมเดลตรวจจับ 11 MB · หยุดได้";
        RefreshTranslationState();
        try
        {
            await LocalDetection.EnsureModelAsync(request.Token);
            var results = await LocalDetection.DetectAsync(target.Page, request.Token);
            request.Token.ThrowIfCancellationRequested();
            if (_closed || _detectionTarget != target || _detectionInvalidated || !Document.IsCurrentDetectionTarget(target)) return;
            _detectionChoices = results.Select(r => new DetectionChoice(r)).ToList();
            RefreshDetectionChoices();
            DetectionStatus.Text = results.IsEmpty ? "ไม่พบกรอบใหม่ · อาจตรวจไม่พบหรือซ้ำกรอบเดิม · กลับไปลากกรอบเองได้ งานเดิมยังอยู่" : "เลือกกรอบที่จะเพิ่ม · เลือกรายการแล้วใช้ลูกศรจัดลำดับการอ่าน · ตรวจลำดับก่อนยืนยัน";
            _pendingDetectionReview = true;
            TranslationStatus.Text = $"ตรวจจับพบ {results.Length} กรอบใหม่ · ตรวจผลก่อนเพิ่มลงหน้า";
        }
        catch (OperationCanceledException)
        {
            if (!_closed && target.DocumentId == Document.DocumentId)
            {
                ClearProcessingToastStatus();
                if (_detectionInvalidated) NotifyObsolete(Controls.ToastActivity.Detect, "ไม่ได้ใช้ผลตรวจจับ", "หน้าหรือกรอบเปลี่ยนไปแล้ว");
                else if (!cancellation.IsCancellationRequested && request.IsCancellationRequested)
                    Notify(Controls.ToastActivity.Detect, Controls.ToastKind.Error, "ตรวจจับเกินเวลา", target.Page.Name, "เกิน 5 นาที · ตรวจการดาวน์โหลดโมเดลแล้วลองใหม่");
                else Notify(Controls.ToastActivity.Detect, Controls.ToastKind.Stopped, "หยุดตรวจจับแล้ว");
            }
        }
        catch (Exception ex) when (ex is DetectionException or IOException or UnauthorizedAccessException or HttpRequestException)
        {
            if (!_closed && target.DocumentId == Document.DocumentId)
            {
                ClearProcessingToastStatus();
                Notify(Controls.ToastActivity.Detect, Controls.ToastKind.Error, "ตรวจจับไม่สำเร็จ", target.Page.Name,
                    ex is DetectionException ? ex.Message : ex is HttpRequestException ? "ดาวน์โหลดโมเดลตรวจจับไม่สำเร็จ · ตรวจการเชื่อมต่อ" : FileToastDetails(ex));
            }
        }
        finally
        {
            _detectionCancellation = null;
            if (!_pendingDetectionReview && _detectionTarget == target) CancelDetection();
            if (!_closed) { ImportProgress.IsVisible = _fileOperation || _importing; RefreshTranslationState(); }
        }
    }

    private async void DetectionInstallClicked(object? sender, RoutedEventArgs e)
    {
        if (_detectionCancellation is not null || _detectionTarget is not { } target) return;
        using var cancellation = new CancellationTokenSource(); _detectionCancellation = cancellation; RefreshTranslationState();
        try
        {
            var files = await PauseToastsForPickerAsync(() => StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = "ติดตั้งโมเดลตรวจจับจากไฟล์", AllowMultiple = false, FileTypeFilter = [new FilePickerFileType("โมเดลตรวจกรอบ ONNX") { Patterns = ["*.onnx"] }] }));
            cancellation.Token.ThrowIfCancellationRequested();
            if (files.Count == 0) return;
            using var file = files[0]; await using var input = await file.OpenReadAsync();
            await LocalDetection.InstallModelAsync(input, cancellation.Token);
            if (!_closed && _detectionTarget == target) DetectionStatus.Text = "โมเดลพร้อมแล้ว · กดตรวจจับหน้านี้ได้";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is DetectionException or IOException or UnauthorizedAccessException or NotSupportedException)
        { if (!_closed && _detectionTarget == target) DetectionStatus.Text = ex is DetectionException ? ex.Message : "ติดตั้งโมเดลไม่สำเร็จ · งานเดิมยังอยู่ · เลือกไฟล์แล้วลองใหม่ได้"; }
        finally { _detectionCancellation = null; if (!_closed) RefreshTranslationState(); }
    }

    private void RefreshDetectionChoices()
    {
        var selected = DetectionResults.SelectedItem;
        if (_detectionChoices is { } choices)
            for (var i = 0; i < choices.Count; i++) choices[i].Number = i + 1;
        DetectionResults.ItemsSource = null; DetectionResults.ItemsSource = _detectionChoices;
        DetectionResults.SelectedItem = selected;
        UpdateDetectionPreview();
    }
    private void UpdateDetectionPreview()
    {
        DetectionImage.SetCandidates(_detectionChoices?.Select(c => (c.Box, c.Included)).ToArray() ?? [], DetectionResults.SelectedIndex);
        var count = _detectionChoices?.Count(c => c.Included) ?? 0;
        var available = EditorDocument.MaxRegions - (_detectionTarget?.Page.Regions.Length ?? 0);
        DetectionCount.Text = count > available
            ? $"เลือกไว้ {count} กรอบ · หน้านี้เพิ่มได้อีก {available} กรอบ กรุณาลดจำนวนที่เลือก"
            : $"เลือก {count}/{_detectionChoices?.Count ?? 0} กรอบใหม่ · สูงสุด {LocalDetection.MaximumCandidates} กรอบ · เพิ่มต่อท้ายกรอบเดิมตามลำดับนี้";
        RefreshDetectionState();
    }
    private void DetectionSelectionChanged(object? sender, SelectionChangedEventArgs e) => UpdateDetectionPreview();
    private void DetectionIncludedClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is CheckBox { DataContext: DetectionChoice choice } box) choice.Included = box.IsChecked == true;
        UpdateDetectionPreview();
    }
    private void DetectionAllClicked(object? sender, RoutedEventArgs e) => SelectDetectionChoices(true);
    private void DetectionNoneClicked(object? sender, RoutedEventArgs e) => SelectDetectionChoices(false);
    private void SelectDetectionChoices(bool included)
    { if (_detectionChoices is { } choices) foreach (var c in choices) c.Included = included; RefreshDetectionChoices(); }
    private void MoveDetectionClicked(object? sender, RoutedEventArgs e)
    {
        if (_detectionChoices is not { } choices || DetectionResults.SelectedItem is not DetectionChoice selected) return;
        var index = choices.IndexOf(selected); var next = index + (sender == DetectionUpButton ? -1 : 1);
        if (next < 0 || next >= choices.Count) return;
        choices.RemoveAt(index); choices.Insert(next, selected); RefreshDetectionChoices();
    }
    private void DetectionApplyClicked(object? sender, RoutedEventArgs e)
    {
        if (!DetectionApplyButton.IsEnabled || _detectionTarget is not { } target || _detectionChoices is not { } choices) return;
        var regions = choices.Where(c => c.Included).Select(c => c.Box.ToSourceRegion()).ToImmutableArray();
        var batchItem = CurrentDetectionBatchItem;
        if (batchItem is not null) batchItem.State = DetectionBatchState.Applied;
        if (!Document.TryAddDetectedRegions(target, regions)) { if (batchItem is not null) batchItem.State = DetectionBatchState.Skipped; _detectionInvalidated = true; RefreshDetectionState(); return; }
        if (batchItem is not null)
        {
            ShowDetectionBatchItem(); RefreshDetectionBatchRows();
            TranslationStatus.Text = $"เพิ่ม {regions.Length} กรอบใน {target.Page.Name} แล้ว · เลิกทำครั้งละหน้า · เลือกหน้าถัดไปเพื่อตรวจต่อ";
            return;
        }
        CancelDetection();
        ClearProcessingToastStatus();
        Notify(Controls.ToastActivity.Detect, Controls.ToastKind.Success, $"เพิ่มกรอบต้นฉบับ {regions.Length} กรอบแล้ว", "Ctrl+Z เพื่อเลิกทำ");
    }
    private void DetectionCancelClicked(object? sender, RoutedEventArgs e)
    { var batch = _reviewingDetectionBatch; CancelDetection(); TranslationStatus.Text = batch ? "เก็บผลตรวจจับไว้แล้ว · เปิดรายงานกลับมาตรวจต่อได้" : "ยกเลิกผลตรวจจับ · งานเดิมยังอยู่"; }
    private void CancelDetection()
    {
        _detectionBatchCancellation?.Cancel();
        _detectionCancellation?.Cancel();
        _reviewingDetectionBatch = false;
        var visible = DetectionPrompt.IsVisible;
        _detectionTarget = null; _detectionChoices = null; _pendingDetectionReview = false;
        DetectionPrompt.IsVisible = false; DetectionImage.Dispose(); DetectionResults.ItemsSource = null;
        WorkspaceSurface.IsEnabled = !OcrPrompt.IsVisible && !TranslationPrompt.IsVisible && !BatchPrompt.IsVisible && !CleanPrompt.IsVisible;
        if (visible && !_closed && _detectionPreviousFocus?.Focus() != true) Canvas.Focus();
        _detectionPreviousFocus = null;
        if (!_closed) RefreshTranslationState();
    }
}

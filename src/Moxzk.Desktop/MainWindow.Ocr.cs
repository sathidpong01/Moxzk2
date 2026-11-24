using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Ocr;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private CancellationTokenSource? _ocrCancellation;
    private OcrTarget? _reviewOcrTarget;
    private OcrSuggestion? _pendingOcrSuggestion;
    private Bitmap? _ocrPreview;
    private Control? _ocrPreviousFocus;
    private bool IsProcessing => _automationCancellation is not null || _translationCancellation is not null || _ocrCancellation is not null || _cleanCancellation is not null || _batchCancellation is not null || _ocrBatchCancellation is not null || _detectionCancellation is not null || _cleanBatchCancellation is not null || _fitCancellation is not null || _detectionBatchCancellation is not null;

    private void RefreshOcrState()
    {
        OcrButton.IsEnabled = !IsProcessing && _detectionTarget is null && _cleanTarget is null && _reviewOcrTarget is null && !_settingsSaving && !_fileOperation && !_importing &&
            !ClosePrompt.IsVisible && !TranslationPrompt.IsVisible && Document.CaptureOcrTarget() is not null;
        ApplyOcrButton.IsEnabled = _reviewOcrTarget is { } target && Document.IsCurrentOcrTarget(target) &&
            !string.IsNullOrWhiteSpace(OcrReviewText.Text) && OcrReviewText.Text.Length <= 20_000;
        if (OcrPrompt.IsVisible && _reviewOcrTarget is { } review && !Document.IsCurrentOcrTarget(review))
            OcrReviewStatus.Text = "กรอบหรือต้นฉบับเปลี่ยนไปแล้ว · ยกเลิกแล้วอ่านใหม่ งานที่แก้ไว้ยังอยู่";
        TryShowOcrReview();
        RefreshOcrBatchState();
        RefreshWorkflowState();
    }

    private async void OcrClicked(object? sender, RoutedEventArgs e) => await ReadSelectedAsync();

    public async Task ReadSelectedAsync(CancellationToken cancellationToken = default)
    {
        if (IsProcessing || _detectionTarget is not null || _cleanTarget is not null || _reviewOcrTarget is not null || _settingsSaving || _fileOperation || _importing || _closed ||
            ClosePrompt.IsVisible || TranslationPrompt.IsVisible || BatchPrompt.IsVisible || OcrPrompt.IsVisible) return;
        CommitPendingEdits();
        var target = Document.CaptureOcrTarget();
        if (target is null || Document.SelectedPage is not { } page || Document.SourceOfSelection is not { } region)
        { TranslationStatus.Text = "เลือกกรอบต้นฉบับก่อนอ่าน OCR · R เพื่อลากกรอบ"; return; }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var settings = _applicationPreferences;
        cancellation.CancelAfter(TimeSpan.FromSeconds(settings.Workflow.Reader == Processing.ReadingEngine.Google ? settings.RequestTimeoutSeconds : 120));
        _ocrCancellation = cancellation;
        void CancelRemovedPage() { if (!Document.Pages.Any(p => p.Id == target.PageId)) cancellation.Cancel(); }
        Document.Changed += CancelRemovedPage;
        ImportProgress.IsVisible = true;
        TranslationStatus.Text = settings.Workflow.Reader == Processing.ReadingEngine.Google ? "กำลังอ่านภาพต้นฉบับด้วย Google · ยกเลิกได้ / Reading selected crop" : "กำลังอ่านในเครื่องแบบเลือกภาษาอัตโนมัติ · ครั้งแรกอาจดาวน์โหลดโมเดล · ยกเลิกได้ / Reading with Local Auto";
        RefreshTranslationState();
        try
        {
            var suggestion = await ReadRegionAsync(page, region, settings, cancellation.Token);
            if (Canvas.IsEditingSelection) await WaitForEditGestureAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (_closed || target.DocumentId != Document.DocumentId) return;
            if (!Document.IsCurrentOcrTarget(target))
            { ClearProcessingToastStatus(); NotifyObsolete("ไม่ได้ใช้ผล OCR / Reading not applied", "กรอบหรือต้นฉบับเปลี่ยนไปแล้ว"); return; }
            _reviewOcrTarget = target;
            _pendingOcrSuggestion = suggestion;
            TranslationStatus.Text = "อ่าน OCR แล้ว · ตรวจและยืนยันข้อความก่อนใช้เป็นต้นฉบับ";
        }
        catch (OperationCanceledException)
        {
            if (!_closed && target.DocumentId == Document.DocumentId)
            {
                ClearProcessingToastStatus();
                if (Document.IsCurrentOcrTarget(target)) Notify(Controls.ToastKind.Stopped, "หยุดอ่าน OCR แล้ว / Reading stopped");
                else NotifyObsolete("ไม่ได้ใช้ผล OCR / Reading not applied", "กรอบหรือต้นฉบับเปลี่ยนไปแล้ว");
            }
        }
        catch (Exception ex) when (ex is OcrException or Translation.TranslationException)
        {
            if (!_closed && target.DocumentId == Document.DocumentId)
            {
                ClearProcessingToastStatus();
                Notify(Controls.ToastKind.Error, "อ่าน OCR ไม่สำเร็จ / Reading failed", "งานเดิมยังอยู่",
                    ex is Translation.TranslationException ? ex.Message : "ตรวจโมเดลหรือการเชื่อมต่อ แล้วลองอ่านอีกครั้ง");
            }
        }
        finally
        {
            Document.Changed -= CancelRemovedPage;
            _ocrCancellation = null;
            if (!_closed) { ImportProgress.IsVisible = _fileOperation || _importing; RefreshTranslationState(); }
        }
    }

    private void TryShowOcrReview()
    {
        if (_closed || _pendingOcrSuggestion is not { } suggestion || _reviewOcrTarget is not { } target || IsProcessing ||
            _fileOperation || _importing || ClosePrompt.IsVisible || TranslationPrompt.IsVisible || BatchPrompt.IsVisible || OcrPrompt.IsVisible) return;
        if (!Document.IsCurrentOcrTarget(target)) { HideOcrReview(); ClearProcessingToastStatus(); NotifyObsolete("ไม่ได้ใช้ผล OCR / Reading not applied", "กรอบหรือต้นฉบับเปลี่ยนไปแล้ว"); return; }
        _pendingOcrSuggestion = null;
        _ocrPreviousFocus = FocusManager?.GetFocusedElement() as Control;
        using var input = new MemoryStream(suggestion.Preview, writable: false);
        _ocrPreview = new Bitmap(input);
        OcrPreviewImage.Source = _ocrPreview;
        OcrPageLabel.Text = $"{Document.Pages.First(p => p.Id == target.PageId).Name} · X {target.X:0} / Y {target.Y:0} · {target.Width:0} × {target.Height:0} px";
        OcrPreviousSource.Text = target.Source;
        OcrReviewStatus.Text = "แก้ข้อความที่อ่านผิดได้ · ยืนยันเพื่อใช้เป็นต้นฉบับ · คำแปลเดิมยังอยู่จนกว่าจะสั่งแปลใหม่";
        OcrPrompt.IsVisible = true;
        WorkspaceSurface.IsEnabled = false;
        OcrReviewText.Text = suggestion.Text;
        OcrReviewText.Focus();
        OcrReviewText.SelectAll();
    }

    private void OcrReviewTextChanged(object? sender, TextChangedEventArgs e) { UpdateOcrBatchDraft(); RefreshOcrState(); }

    private void ApplyOcrClicked(object? sender, RoutedEventArgs e)
    {
        if (CurrentOcrBatchItem is { } item)
        {
            UpdateOcrBatchDraft(); AcceptOcrBatchItem(item); RefreshOcrBatchRows(); ShowOcrBatchItem();
            if (_ocrBatch is { } run) TranslationStatus.Text = OcrBatchSummary(run);
            return;
        }
        if (_reviewOcrTarget is not { } target) return;
        if (!Document.TryApplyOcr(target, OcrReviewText.Text?.Trim() ?? ""))
        { OcrReviewStatus.Text = "ใช้ผล OCR ไม่ได้ · กรอบหรือต้นฉบับเปลี่ยนไป หรือข้อความว่าง · ยกเลิกแล้วอ่านใหม่"; return; }
        HideOcrReview();
        ClearProcessingToastStatus();
        Notify(Controls.ToastKind.Success, "ใช้ต้นฉบับจาก OCR แล้ว / Reading applied", "Ctrl+Z เพื่อเลิกทำ");
    }

    private void CancelOcrReviewClicked(object? sender, RoutedEventArgs e)
    {
        var batch = _reviewingOcrBatch ? _ocrBatch : null;
        HideOcrReview();
        if (batch is not null) TranslationStatus.Text = OcrBatchSummary(batch) + " · เปิดรายงานเพื่อตรวจต่อได้";
        else { ClearProcessingToastStatus(); Notify(Controls.ToastKind.Stopped, "ยกเลิกผล OCR แล้ว / Reading discarded"); }
    }

    private void HideOcrReview()
    {
        var visible = OcrPrompt.IsVisible;
        UpdateOcrBatchDraft(); _displayedOcrBatchItem = null;
        _reviewingOcrBatch = _pendingOcrBatchReview = false;
        OcrBatchPanel.IsVisible = ApplyAllOcrButton.IsVisible = false;
        OcrReviewPanel.Width = 650; OcrReviewColumns.ColumnDefinitions[0].Width = new GridLength(0); OcrReviewColumns.ColumnDefinitions[1].Width = new GridLength(0);
        CancelOcrReviewButton.Content = "ยกเลิก"; OcrReviewText.IsReadOnly = false;
        _reviewOcrTarget = null;
        _pendingOcrSuggestion = null;
        OcrPrompt.IsVisible = false;
        OcrPreviewImage.Source = null;
        _ocrPreview?.Dispose();
        _ocrPreview = null;
        OcrReviewText.Text = "";
        OcrPreviousSource.Text = "";
        WorkspaceSurface.IsEnabled = !TranslationPrompt.IsVisible && !BatchPrompt.IsVisible;
        if (visible && !_closed && _ocrPreviousFocus?.Focus() != true) Canvas.Focus();
        _ocrPreviousFocus = null;
        if (!_closed) RefreshTranslationState();
    }

    private void CancelOcr()
    { _ocrCancellation?.Cancel(); _ocrBatchCancellation?.Cancel(); if (_reviewOcrTarget is not null || _reviewingOcrBatch) HideOcrReview(); }
}

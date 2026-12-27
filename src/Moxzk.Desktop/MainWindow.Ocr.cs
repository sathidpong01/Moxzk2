using Avalonia.Controls;
using Avalonia.Input;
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
    private OcrSuggestion? _shownOcrSuggestion;
    private Bitmap? _ocrPreview;
    private Control? _ocrPreviousFocus;
    private bool IsProcessing => _automationCancellation is not null || _translationCancellation is not null || _ocrCancellation is not null || _cleanCancellation is not null || _batchCancellation is not null || _ocrBatchCancellation is not null || _detectionCancellation is not null || _cleanBatchCancellation is not null || _fitCancellation is not null || _detectionBatchCancellation is not null;

    private void RefreshOcrState()
    {
        ReadSourceButton.IsVisible = Document.CaptureOcrTarget() is not null;
        OcrButton.IsEnabled = ReadSourceButton.IsEnabled = CanReadSource && ReadSourceButton.IsVisible;
        var current = _reviewOcrTarget is { } target && Document.IsCurrentOcrTarget(target);
        ApplyOcrButton.IsEnabled = current &&
            !string.IsNullOrWhiteSpace(OcrReviewText.Text) && OcrReviewText.Text.Length <= 20_000;
        RefreshColumnChoice(OcrColumnsButton, OcrReviewText, _shownOcrSuggestion?.Text,
            _shownOcrSuggestion?.Alternative, current, _shownOcrSuggestion?.RetryAlternative != null);
        if (OcrPrompt.IsVisible && _reviewOcrTarget is { } review && !Document.IsCurrentOcrTarget(review))
            OcrReviewStatus.Text = "กรอบหรือต้นฉบับเปลี่ยนไปแล้ว · ยกเลิกแล้วอ่านใหม่ งานที่แก้ไว้ยังอยู่";
        TryShowOcrReview();
        RefreshOcrBatchState();
        RefreshWorkflowState();
    }

    private bool CanReadSource => !IsProcessing && _detectionTarget is null && _cleanTarget is null && _reviewOcrTarget is null &&
        !_settingsSaving && !_fileOperation && !_importing && !_closed && !HasBlockingModal();

    private void CanvasOcrRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (!CanReadSource || Canvas.IsEditingSelection)
        { e.Handled = true; return; }
        if (e.TryGetPosition(Canvas, out var point))
        {
            if (Canvas.SourceAt(point) is { } region) Document.SelectRegion(region.Id);
            else if (Canvas.LetteringAt(point) is { } text && (text.Source.Length > 0 ||
                Document.SelectedPage?.Regions.Any(r => r.TextId == text.Id) == true)) Document.SelectText(text.Id);
            else { e.Handled = true; return; }
        }
        CanvasReflowItem.IsVisible = ReflowButton.IsVisible && ReflowButton.IsEnabled;
        if (!OcrButton.IsEnabled && !TranslateButton.IsEnabled && !CleanButton.IsEnabled && !CanvasReflowItem.IsVisible)
        { e.Handled = true; return; }
        CanvasReadItem.IsVisible = OcrButton.IsEnabled;
        CanvasCleanItem.IsVisible = CleanButton.IsEnabled;
        CanvasTranslateItem.IsEnabled = TranslateButton.IsEnabled;
    }

    private async void OcrClicked(object? sender, RoutedEventArgs e) => await ReadSelectedAsync();

    public async Task ReadSelectedAsync(CancellationToken cancellationToken = default)
    {
        if (!CanReadSource) return;
        CommitPendingEdits();
        var target = Document.CaptureOcrTarget();
        if (target is null || Document.SelectedPage is not { } page || Document.SourceOfSelection is not { } region)
        { TranslationStatus.Text = "เลือกกรอบต้นฉบับก่อนอ่านต้นฉบับ · R เพื่อลากกรอบ"; return; }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var settings = _applicationPreferences with { Workflow = GuidedRecipe };
        var seconds = settings.Workflow.Reader == Processing.ReadingEngine.Google ? settings.RequestTimeoutSeconds : 120;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        request.CancelAfter(TimeSpan.FromSeconds(seconds));
        _ocrCancellation = cancellation;
        void CancelRemovedPage() { if (!Document.Pages.Any(p => p.Id == target.PageId)) cancellation.Cancel(); }
        Document.Changed += CancelRemovedPage;
        ImportProgress.IsVisible = true;
        TranslationStatus.Text = settings.Workflow.Reader switch
        {
            Processing.ReadingEngine.Google => "กำลังอ่านภาพต้นฉบับด้วย Google · ยกเลิกได้",
            Processing.ReadingEngine.OneOcr => "กำลังอ่านในเครื่องด้วย Windows OneOCR · ยกเลิกได้",
            Processing.ReadingEngine.Local => "กำลังอ่านในเครื่องแบบเลือกภาษาอัตโนมัติ · ครั้งแรกอาจดาวน์โหลดโมเดล · ยกเลิกได้",
            _ => $"กำลังอ่าน{Views.ReadingEngineChoice.For(settings.Workflow.Reader).Label}ในเครื่อง · ยกเลิกได้"
        };
        RefreshTranslationState();
        try
        {
            var suggestion = await ReadRegionAsync(page, region, settings, request.Token, showEmpty: true);
            request.Token.ThrowIfCancellationRequested();
            if (Canvas.IsEditingSelection) await WaitForEditGestureAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (_closed || target.DocumentId != Document.DocumentId) return;
            if (!Document.IsCurrentOcrTarget(target))
            { ClearProcessingToastStatus(); NotifyObsolete(Controls.ToastActivity.Read, "ไม่ได้ใช้ผลการอ่านต้นฉบับ", "กรอบหรือต้นฉบับเปลี่ยนไปแล้ว"); return; }
            _reviewOcrTarget = target;
            _pendingOcrSuggestion = suggestion;
            TranslationStatus.Text = "อ่านต้นฉบับแล้ว · ตรวจและยืนยันข้อความก่อนใช้เป็นต้นฉบับ";
        }
        catch (OperationCanceledException)
        {
            if (!_closed && target.DocumentId == Document.DocumentId)
            {
                ClearProcessingToastStatus();
                if (Document.IsCurrentOcrTarget(target) && !cancellation.IsCancellationRequested && request.IsCancellationRequested)
                    Notify(Controls.ToastActivity.Read, Controls.ToastKind.Error, "อ่านต้นฉบับเกินเวลา", page.Name, $"เกิน {seconds} วินาที · ลองลดขนาดกรอบแล้วอ่านใหม่");
                else if (Document.IsCurrentOcrTarget(target)) Notify(Controls.ToastActivity.Read, Controls.ToastKind.Stopped, "หยุดอ่านต้นฉบับแล้ว");
                else NotifyObsolete(Controls.ToastActivity.Read, "ไม่ได้ใช้ผลการอ่านต้นฉบับ", "กรอบหรือต้นฉบับเปลี่ยนไปแล้ว");
            }
        }
        catch (Exception ex) when (ex is OcrException or Translation.TranslationException || IsSettingsError(ex))
        {
            if (!_closed && target.DocumentId == Document.DocumentId)
            {
                ClearProcessingToastStatus();
                Notify(Controls.ToastActivity.Read, Controls.ToastKind.Error, "อ่านต้นฉบับไม่สำเร็จ", $"{page.Name} · X {target.X:0} / Y {target.Y:0}",
                    ex is OcrException or Translation.TranslationException ? ex.Message : SafeSettingsMessage(ex));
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
        if (!Document.IsCurrentOcrTarget(target)) { HideOcrReview(); ClearProcessingToastStatus(); NotifyObsolete(Controls.ToastActivity.Read, "ไม่ได้ใช้ผลการอ่านต้นฉบับ", "กรอบหรือต้นฉบับเปลี่ยนไปแล้ว"); return; }
        _pendingOcrSuggestion = null;
        _ocrPreviousFocus = FocusManager?.GetFocusedElement() as Control;
        using var input = new MemoryStream(suggestion.Preview, writable: false);
        _ocrPreview = new Bitmap(input);
        OcrPreviewImage.Source = _ocrPreview;
        OcrPageLabel.Text = $"{Document.Pages.First(p => p.Id == target.PageId).Name} · X {target.X:0} / Y {target.Y:0} · {target.Width:0} × {target.Height:0} px";
        OcrPreviousSource.Text = target.Source;
        OcrReviewStatus.Text = suggestion.RetryAlternative != null
            ? "OneOCR มีผลอ่านซ้ำ · เทียบกับภาพต้นฉบับก่อนยืนยัน"
            : string.IsNullOrWhiteSpace(suggestion.Text)
            ? "ยังอ่านกรอบนี้ไม่ได้ · พิมพ์ตามภาพก่อนลบข้อความแล้วกดใช้เป็นต้นฉบับ"
            : "แก้ข้อความที่อ่านผิดได้ · ยืนยันเพื่อใช้เป็นต้นฉบับ · คำแปลเดิมยังอยู่จนกว่าจะสั่งแปลใหม่";
        OcrPrompt.IsVisible = true;
        WorkspaceSurface.IsEnabled = false;
        OcrReviewText.Text = suggestion.Text;
        _shownOcrSuggestion = suggestion;
        RefreshColumnChoice(OcrColumnsButton, OcrReviewText, suggestion.Text, suggestion.Alternative, true, suggestion.RetryAlternative != null);
        OcrReviewText.Focus();
        OcrReviewText.SelectAll();
    }

    private void OcrReviewTextChanged(object? sender, TextChangedEventArgs e) { UpdateOcrBatchDraft(); RefreshOcrState(); }

    private static void RefreshColumnChoice(Button button, TextBox editor, string? original, string? alternative, bool current, bool retry)
    {
        button.IsVisible = original is not null && alternative is not null && !editor.IsReadOnly;
        if (!button.IsVisible) { ToolTip.SetTip(button, null); return; }
        var expanded = editor.Text == alternative;
        button.Content = expanded ? "กลับไปใช้ผลอ่านเดิม" : retry ? "ดูผลอ่านซ้ำจากภาพปรับแล้ว" : "ดูผลจัดคอลัมน์";
        button.IsEnabled = current && (expanded || (editor.Text ?? "") == original);
        ToolTip.SetTip(button, button.IsEnabled ? expanded ? original : alternative : "เก็บข้อความที่แก้ไว้");
    }

    private static void SwitchColumnDraft(TextBox editor, string original, string alternative)
    {
        if (editor.IsReadOnly) return;
        if ((editor.Text ?? "") == original) editor.Text = alternative;
        else if (editor.Text == alternative) editor.Text = original;
        else return;
        editor.SelectionStart = editor.SelectionEnd = editor.CaretIndex = 0;
    }

    private void ToggleOcrColumns(object? sender, RoutedEventArgs e)
    {
        if (_reviewOcrTarget is not { } target || !Document.IsCurrentOcrTarget(target) ||
            _shownOcrSuggestion is not { Alternative: { } alternative } suggestion) return;
        SwitchColumnDraft(OcrReviewText, suggestion.Text, alternative);
        UpdateOcrBatchDraft();
        RefreshOcrState();
    }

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
        { OcrReviewStatus.Text = "ใช้ผลการอ่านต้นฉบับ ไม่ได้ · กรอบหรือต้นฉบับเปลี่ยนไป หรือข้อความว่าง · ยกเลิกแล้วอ่านใหม่"; return; }
        HideOcrReview();
        ClearProcessingToastStatus();
        Notify(Controls.ToastActivity.Read, Controls.ToastKind.Success, "ใช้ต้นฉบับที่อ่านได้แล้ว", "Ctrl+Z เพื่อเลิกทำ");
    }

    private void CancelOcrReviewClicked(object? sender, RoutedEventArgs e)
    {
        var batch = _reviewingOcrBatch ? _ocrBatch : null;
        HideOcrReview();
        if (batch is not null) TranslationStatus.Text = OcrBatchSummary(batch) + " · เปิดรายงานเพื่อตรวจต่อได้";
        else { ClearProcessingToastStatus(); Notify(Controls.ToastActivity.Read, Controls.ToastKind.Stopped, "ยกเลิกผลการอ่านต้นฉบับแล้ว"); }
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
        _shownOcrSuggestion = null;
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

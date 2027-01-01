using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private CancellationTokenSource? _cleanCancellation;
    private CleanTarget? _cleanTarget;
    private CleanArea? _cleanArea;
    private CleanResult? _cleanResult;
    private Bitmap? _cleanPreview;
    private Control? _cleanPreviousFocus;
    private int _cleanResultRevision;

    private void RefreshCleanState()
    {
        CleanButton.IsEnabled = !IsProcessing && _detectionTarget is null && _cleanTarget is null && _reviewOcrTarget is null && !_settingsSaving && !_fileOperation && !_importing &&
            !HasBlockingModal() && Document.CaptureCleanTarget() is not null;
        CleanGenerateButton.IsEnabled = CleanDraftEditable && _cleanCancellation is null && _cleanArea is not null && CleanMask.HasMask && _cleanTarget is { } target && Document.IsCurrentCleanTarget(target);
        CleanSuggestMaskButton.IsEnabled = CleanDraftEditable && _cleanCancellation is null && _cleanArea is not null && _cleanTarget is { } maskTarget && Document.IsCurrentCleanTarget(maskTarget);
        CleanGenerateButton.Content = File.Exists(LocalClean.ModelPath) ? "สร้างตัวอย่าง" : "ดาวน์โหลดโมเดล 206 MB และสร้างตัวอย่าง";
        CleanApplyButton.IsEnabled = _cleanCancellation is null && _cleanResult is not null && _cleanResultRevision == CleanMask.Revision &&
            _cleanTarget is { } current && Document.IsCurrentCleanTarget(current);
        CleanStopButton.IsVisible = _cleanCancellation is not null || _cleanBatchCancellation is not null;
        CleanInstallButton.IsEnabled = _cleanCancellation is null && _cleanBatchCancellation is null && _cleanTarget is not null;
        CleanUndoButton.IsEnabled = CleanDraftEditable && CleanMask.CanUndo;
        CleanRedoButton.IsEnabled = CleanDraftEditable && CleanMask.CanRedo;
        CleanEraserButton.IsEnabled = CleanClearButton.IsEnabled = CleanDraftEditable && _cleanArea is not null;
        CleanProgress.IsVisible = _cleanCancellation is not null || _cleanBatchCancellation is not null;
        CleanCompareButton.IsEnabled = _cleanResult is not null;
        if (CleanPrompt.IsVisible && _cleanTarget is { } old && !Document.IsCurrentCleanTarget(old))
            CleanStatus.Text = "ภาพหรือกรอบเปลี่ยนไปแล้ว · ยกเลิกแล้วเปิดเครื่องมือลบข้อความ ใหม่ งานเดิมยังอยู่";
        if (!_reviewingCleanBatch && _cleanArea is not null && _cleanTarget is { } pending && !CleanPrompt.IsVisible && !IsProcessing && !_fileOperation && !_importing && !ClosePrompt.IsVisible && !TranslationPrompt.IsVisible)
        {
            if (!Document.IsCurrentCleanTarget(pending)) { HideClean(); return; }
            _cleanPreviousFocus = FocusManager?.GetFocusedElement() as Control;
            CleanMask.SetArea(_cleanArea);
            CleanPageLabel.Text = $"{pending.Page.Name} · พื้นที่ {_cleanArea.Width} × {_cleanArea.Height} px · ภาพเดิมและชั้นแก้ภาพที่ยืนยันแล้ว";
            CleanStatus.Text = "ใช้ปุ่มเตรียมมาสก์ข้อความ หรือระบายเอง · คลิกขวาลบส่วนที่เกิน · ตรวจพื้นที่สีแดงก่อนสร้างตัวอย่าง";
            CleanPreviewImage.Source = CleanMask.Original;
            CleanPrompt.IsVisible = true; WorkspaceSurface.IsEnabled = false; CleanMask.Focus();
        }
        RefreshCleanBatchState();
    }

    private async void CleanClicked(object? sender, RoutedEventArgs e) => await OpenCleanAsync();
    public async Task OpenCleanAsync(CancellationToken token = default)
    {
        if (IsProcessing || _detectionTarget is not null || _cleanTarget is not null || _reviewOcrTarget is not null || _settingsSaving || _fileOperation || _importing || _closed || HasBlockingModal()) return;
        CommitPendingEdits();
        if (Document.CaptureCleanTarget() is not { } target) return;
        _cleanTarget = target;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        void CancelRemovedPage() { if (!Document.Pages.Any(p => p.Id == target.Page.Id)) cancellation.Cancel(); }
        Document.Changed += CancelRemovedPage;
        _cleanCancellation = cancellation; ImportProgress.IsVisible = true; RefreshTranslationState();
        try
        {
            var area = await LocalClean.PrepareAsync(target.Page, target.Region, cancellation.Token);
            if (Canvas.IsEditingSelection) await WaitForEditGestureAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!_closed && Document.IsCurrentCleanTarget(target)) _cleanArea = area;
            else HideClean();
        }
        catch (OperationCanceledException) { HideClean(); }
        catch (Exception ex) when (ex is CleanException or IOException or UnauthorizedAccessException)
        {
            HideClean();
            if (!_closed)
            {
                ClearProcessingToastStatus();
                Notify(Controls.ToastActivity.Clean, Controls.ToastKind.Error, "เปิดเครื่องมือลบข้อความไม่สำเร็จ", target.Page.Name,
                    ex is CleanException ? ex.Message : FileToastDetails(ex));
            }
        }
        finally { Document.Changed -= CancelRemovedPage; _cleanCancellation = null; if (!_closed) { ImportProgress.IsVisible = _fileOperation || _importing; RefreshTranslationState(); } }
    }

    private async void CleanGenerateClicked(object? sender, RoutedEventArgs e) => await GenerateCleanAsync();
    private async void CleanSuggestMaskClicked(object? sender, RoutedEventArgs e) => await SuggestCleanMaskAsync();
    public async Task SuggestCleanMaskAsync(CancellationToken token = default)
    {
        if (!CleanDraftEditable || _cleanCancellation is not null || _cleanTarget is not { } target || _cleanArea is not { } area || !Document.IsCurrentCleanTarget(target)) return;
        var revision = CleanMask.Revision;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancellation.CancelAfter(TimeSpan.FromMinutes(2)); _cleanCancellation = cancellation;
        var invalidated = false;
        void TargetChanged()
        { if (!Document.IsCurrentCleanTarget(target)) { invalidated = true; cancellation.Cancel(); } }
        Document.Changed += TargetChanged;
        CleanStatus.Text = "กำลังเตรียมมาสก์ข้อความในเครื่อง · หยุดได้ · ยังไม่สร้างภาพหลังลบข้อความ";
        RefreshTranslationState();
        try
        {
            var (suggestion, review) = await CleanMaskSuggestion.ForPageAsync(target.Page, area, target.Region, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (_closed || _cleanTarget != target || invalidated || !Document.IsCurrentCleanTarget(target) || CleanMask.Revision != revision) return;
            var changed = CleanMask.AddMask(suggestion);
            CleanStatus.Text = review ? FreeTextOutline.CheckMessage : changed ? "เติมมาสก์ข้อความแล้ว · เก็บส่วนที่ระบายไว้ · ตรวจสีแดงและลบส่วนเกินก่อนสร้างตัวอย่าง"
                : "ไม่มีพื้นที่ข้อความใหม่ให้เติม · มาสก์เดิมยังอยู่ · ระบายเพิ่มเองหรือปรับกรอบแล้วลองใหม่ได้";
        }
        catch (OperationCanceledException)
        { if (!_closed && _cleanTarget == target) CleanStatus.Text = "หยุดเตรียมมาสก์แล้ว · มาสก์และงานเดิมยังอยู่ · ลองใหม่ได้"; }
        catch (CleanException ex)
        { if (!_closed && _cleanTarget == target) CleanStatus.Text = ex.Message; }
        finally
        { Document.Changed -= TargetChanged; _cleanCancellation = null; SaveCleanBatchDraft(); if (!_closed) RefreshTranslationState(); }
    }
    private async void CleanInstallClicked(object? sender, RoutedEventArgs e)
    {
        if (_cleanCancellation is not null || _cleanTarget is not { } target) return;
        using var cancellation = new CancellationTokenSource(); _cleanCancellation = cancellation; RefreshTranslationState();
        try
        {
            var files = await PauseToastsForPickerAsync(() => StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            { Title = "ติดตั้งโมเดล LaMa จากไฟล์", AllowMultiple = false, FileTypeFilter = [new FilePickerFileType("LaMa ONNX") { Patterns = ["*.onnx"] }] }));
            cancellation.Token.ThrowIfCancellationRequested();
            if (files.Count == 0) return;
            using var file = files[0]; await using var input = await file.OpenReadAsync();
            CleanStatus.Text = "กำลังติดตั้งและตรวจสอบโมเดล · ยกเลิกได้";
            await LocalClean.InstallModelAsync(input, null, cancellation.Token);
            if (!_closed && _cleanTarget == target) CleanStatus.Text = "โมเดลพร้อมแล้ว · ระบายมาสก์แล้วสร้างตัวอย่างได้";
        }
        catch (OperationCanceledException) { if (!_closed && _cleanTarget == target) CleanStatus.Text = "ยกเลิกติดตั้งโมเดลแล้ว · งานเดิมยังอยู่"; }
        catch (Exception ex) when (ex is CleanException or IOException or UnauthorizedAccessException or NotSupportedException)
        { if (!_closed && _cleanTarget == target) CleanStatus.Text = "ติดตั้งโมเดลไม่สำเร็จ · เลือก lama-manga-dynamic.onnx รุ่นที่รองรับแล้วลองใหม่ งานเดิมยังอยู่"; }
        finally { _cleanCancellation = null; SaveCleanBatchDraft(); if (!_closed) RefreshTranslationState(); }
    }
    public async Task GenerateCleanAsync(CancellationToken token = default)
    {
        if (!CleanDraftEditable || _cleanCancellation is not null || _cleanTarget is not { } target || _cleanArea is not { } area || !CleanMask.HasMask || !Document.IsCurrentCleanTarget(target)) return;
        ClearCleanResult();
        var mask = CleanMask.CaptureMask(); var revision = CleanMask.Revision;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancellation.CancelAfter(TimeSpan.FromMinutes(15)); _cleanCancellation = cancellation;
        CleanStatus.Text = File.Exists(LocalClean.ModelPath) ? "กำลังสร้างตัวอย่างในเครื่อง · ยกเลิกได้" : "กำลังดาวน์โหลดโมเดล · 206 MB · ยกเลิกได้";
        RefreshTranslationState();
        try
        {
            var progress = new Progress<double>(value =>
            { if (!_closed && _cleanTarget == target && !cancellation.IsCancellationRequested) CleanStatus.Text = $"ดาวน์โหลดโมเดล · {value:P0} · ยกเลิกได้"; });
            await LocalClean.EnsureModelAsync(progress, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!_closed && _cleanTarget == target) CleanStatus.Text = "กำลังสร้างตัวอย่างในเครื่อง · ยกเลิกได้";
            var result = await LocalClean.GenerateAsync(area, mask, cancellation.Token,
                includePreview: true, predecodedSource: null,
                softFeather: !target.Region.IsBalloonTarget());
            var residue = await Task.Run(() => CleanResidue.Check(area, target.Region, mask, result, cancellation.Token), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (_closed || _cleanTarget != target || !Document.IsCurrentCleanTarget(target) || CleanMask.Revision != revision) return;
            _cleanResult = result; _cleanResultRevision = revision;
            using var input = new MemoryStream(result.Preview, false);
            _cleanPreview = new Bitmap(input); CleanPreviewImage.Source = _cleanPreview;
            CleanCompareButton.IsChecked = false;
            CleanStatus.Text = residue ? CleanResidue.Message + " · ปรับมาสก์แล้วสร้างตัวอย่างใหม่ได้" : "ตัวอย่างพร้อมแล้ว · ตรวจขอบและลายภาพก่อนใช้ผล · ภาพในโปรเจกต์ยังไม่เปลี่ยน";
        }
        catch (OperationCanceledException)
        { if (!_closed && _cleanTarget == target) CleanStatus.Text = "หยุดสร้างตัวอย่างแล้ว · มาสก์และงานเดิมยังอยู่ · ลองใหม่ได้"; }
        catch (Exception ex) when (ex is CleanException or IOException or UnauthorizedAccessException or HttpRequestException)
        { if (!_closed && _cleanTarget == target) CleanStatus.Text = ex is CleanException ? ex.Message : "ดาวน์โหลดหรือสร้างตัวอย่างไม่สำเร็จ · ตรวจอินเทอร์เน็ต/พื้นที่ว่างแล้วลองใหม่ งานเดิมยังอยู่"; }
        finally { _cleanCancellation = null; SaveCleanBatchDraft(); if (!_closed) RefreshTranslationState(); }
    }

    private void CleanMaskChanged()
    {
        if (_refreshingCleanBatch) return;
        _cleanCancellation?.Cancel(); ClearCleanResult();
        SaveCleanBatchDraft();
        if (CleanPrompt.IsVisible) CleanStatus.Text = "มาสก์เปลี่ยนแล้ว · สร้างตัวอย่างใหม่ก่อนใช้ผล";
        RefreshTranslationState();
    }
    private void ClearCleanResult()
    {
        _cleanResult = null; CleanPreviewImage.Source = CleanMask.Original;
        _cleanPreview?.Dispose(); _cleanPreview = null; CleanCompareButton.IsChecked = false;
    }
    private void CleanBrushChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    { if (CleanMask is not null) CleanMask.BrushSize = (double)(e.NewValue ?? 24); }
    private void CleanEraserClicked(object? sender, RoutedEventArgs e) => CleanMask.Erase = CleanEraserButton.IsChecked == true;
    private void CleanUndoClicked(object? sender, RoutedEventArgs e) => CleanMask.Undo();
    private void CleanRedoClicked(object? sender, RoutedEventArgs e) => CleanMask.Redo();
    private void CleanClearClicked(object? sender, RoutedEventArgs e) => CleanMask.ClearMask();
    private void CleanCompareClicked(object? sender, RoutedEventArgs e) => CleanPreviewImage.Source = CleanCompareButton.IsChecked == true ? CleanMask.Original : _cleanPreview ?? CleanMask.Original;
    private void CleanStopClicked(object? sender, RoutedEventArgs e) { _cleanCancellation?.Cancel(); _cleanBatchCancellation?.Cancel(); }
    private void CleanCancelClicked(object? sender, RoutedEventArgs e)
    {
        if (_reviewingCleanBatch) { _cleanCancellation?.Cancel(); _cleanBatchCancellation?.Cancel(); HideClean(); TranslationStatus.Text = "เก็บร่างลบข้อความ แล้ว · เปิดรายงานเพื่อตรวจต่อได้"; }
        else { _cleanCancellation?.Cancel(); HideClean(); ClearProcessingToastStatus(); Notify(Controls.ToastActivity.Clean, Controls.ToastKind.Stopped, "ยกเลิกการลบข้อความบนภาพแล้ว"); }
    }
    private void CleanApplyClicked(object? sender, RoutedEventArgs e)
    {
        if (_reviewingCleanBatch) return;
        if (_cleanCancellation is not null || _cleanResult is not { } result || _cleanTarget is not { } target || _cleanResultRevision != CleanMask.Revision) return;
        if (!Document.TryApplyClean(target, result.Patch)) { CleanStatus.Text = "ใช้ผลไม่ได้ · ภาพเปลี่ยนไปหรือมีชั้นแก้ภาพครบ 128 ชั้นแล้ว · ยกเลิกแล้วตรวจหน้านี้"; return; }
        HideClean();
        ClearProcessingToastStatus();
        Notify(Controls.ToastActivity.Clean, Controls.ToastKind.Success, "ใช้ผลการลบข้อความ แล้ว", "Ctrl+Z เพื่อเลิกทำ");
    }
    private void HideClean()
    {
        var visible = CleanPrompt.IsVisible;
        SaveCleanBatchDraft(); _displayedCleanBatchItem = null; _reviewingCleanBatch = _pendingCleanBatchReview = false;
        CleanReviewColumns.ColumnDefinitions[0].Width = new GridLength(0); CleanReviewColumns.ColumnDefinitions[1].Width = new GridLength(0);
        CleanBatchPanel.IsVisible = CleanGenerateBatchButton.IsVisible = CleanApplyBatchButton.IsVisible = false; CleanApplyButton.IsVisible = true;
        CleanCancelButton.Content = "ยกเลิก"; CleanMask.IsEnabled = true;
        _cleanTarget = null; _cleanArea = null; ClearCleanResult();
        CleanPreviewImage.Source = null; CleanMask.Dispose(); CleanPrompt.IsVisible = false;
        WorkspaceSurface.IsEnabled = !TranslationPrompt.IsVisible && !OcrPrompt.IsVisible;
        if (visible && !_closed && _cleanPreviousFocus?.Focus() != true) Canvas.Focus();
        _cleanPreviousFocus = null;
        if (!_closed) RefreshTranslationState();
    }
    private void CancelClean() { _cleanCancellation?.Cancel(); _cleanBatchCancellation?.Cancel(); HideClean(); _cleanBatch = null; _cleanBatchFinished = false; }
}

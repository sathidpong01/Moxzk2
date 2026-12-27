using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Ocr;

namespace Moxzk.Desktop;

public sealed record OcrBatchRow(int Index, string Label);

public sealed partial class MainWindow
{
    private const int MaximumOcrBatch = 256;
    private enum OcrBatchState { Waiting, Reading, Review, Applied, Failed, Skipped }
    private sealed class OcrBatchItem(OcrTarget target, PageDocument page, SourceRegion region, string label)
    {
        public OcrTarget Target { get; } = target;
        public PageDocument Page { get; } = page;
        public SourceRegion Region { get; } = region;
        public string Label { get; } = label;
        public OcrBatchState State { get; set; }
        public OcrSuggestion? Suggestion { get; set; }
        public string Draft { get; set; } = "";
        public string Error { get; set; } = "";
    }
    private List<OcrBatchItem>? _ocrBatch;
    private Settings.AppPreferences _ocrBatchSettings = new();
    private CancellationTokenSource? _ocrBatchCancellation;
    private OcrBatchItem? _displayedOcrBatchItem;
    private bool _pendingOcrBatchReview, _reviewingOcrBatch, _refreshingOcrBatch;
    private static string OcrBatchSummary(List<OcrBatchItem> run) => $"ใช้ผลการอ่านแล้ว {run.Count(i => i.State == OcrBatchState.Applied)} · รอตรวจ {run.Count(i => i.State == OcrBatchState.Review)} · ไม่สำเร็จ {run.Count(i => i.State == OcrBatchState.Failed)} · ยังไม่ทำ {run.Count(i => i.State == OcrBatchState.Waiting)}";

    public Task ReadPagesAsync(IReadOnlySet<Guid> pageIds, IReadOnlySet<Guid>? excludedRegions = null)
    {
        if (!BatchAvailable || IsProcessing || BatchPrompt.IsVisible) return Task.CompletedTask;
        CommitPendingEdits();
        var items = Document.CaptureUnreadTargets(pageIds).Where(target => excludedRegions?.Contains(target.RegionId) != true).Take(MaximumOcrBatch).Select(target =>
        {
            var page = Document.Pages.First(p => p.Id == target.PageId);
            var region = page.Regions.First(r => r.Id == target.RegionId);
            return new OcrBatchItem(target, page, region, $"หน้า {Document.Pages.IndexOf(page) + 1} ตอนเริ่มคิว · {page.Name} · ต้นฉบับ {page.Regions.IndexOf(region) + 1}");
        }).ToList();
        if (items.Count == 0) { Notify(Controls.ToastActivity.Read, Controls.ToastKind.Information, "ไม่มีกรอบพร้อมอ่าน", "ไม่มีกรอบที่ต้นฉบับว่างในหน้าที่เลือก"); return Task.CompletedTask; }
        _ocrBatch = items;
        _ocrBatchSettings = _applicationPreferences with { Workflow = GuidedRecipe };
        return RunOcrBatchAsync();
    }

    private async Task RunOcrBatchAsync()
    {
        if (!BatchAvailable || IsProcessing || _ocrBatch is not { Count: > 0 } run) return;
        _latestBatchOperation = BatchOperation.Ocr;
        foreach (var item in run.Where(i => i.State == OcrBatchState.Failed)) { item.State = OcrBatchState.Waiting; item.Error = ""; }
        using var cancellation = new CancellationTokenSource();
        _ocrBatchCancellation = cancellation;
        CancellationTokenSource? current = null; OcrBatchItem? active = null;
        void InvalidateTargets()
        {
            if (run[0].Target.DocumentId != Document.DocumentId) { cancellation.Cancel(); return; }
            foreach (var item in run.Where(i => i.State is OcrBatchState.Waiting or OcrBatchState.Reading or OcrBatchState.Review))
                if (!Document.IsCurrentOcrTarget(item.Target))
                { item.State = OcrBatchState.Skipped; if (item == active) current?.Cancel(); }
        }
        Document.Changed += InvalidateTargets;
        ImportProgress.IsVisible = true; RefreshTranslationState();
        try
        {
            foreach (var item in run.Where(i => i.State == OcrBatchState.Waiting))
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (!Document.IsCurrentOcrTarget(item.Target)) { item.State = OcrBatchState.Skipped; continue; }
                using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                request.CancelAfter(TimeSpan.FromSeconds(_ocrBatchSettings.Workflow.Reader == Processing.ReadingEngine.Google ? _ocrBatchSettings.RequestTimeoutSeconds : 120)); current = request; active = item; item.State = OcrBatchState.Reading;
                TranslationStatus.Text = $"กำลังอ่านต้นฉบับ {run.IndexOf(item) + 1}/{run.Count} · {item.Label} · หยุดได้";
                try
                {
                    var oneOcr = _ocrBatchSettings.Workflow.Reader == Processing.ReadingEngine.OneOcr;
                    var suggestion = await ReadRegionAsync(item.Page, item.Region, _ocrBatchSettings, request.Token, showEmpty: oneOcr);
                    if (oneOcr && suggestion.Text.Length == 0 && suggestion.RetryAlternative is null)
                        throw new OcrException("ยังอ่านข้อความในกรอบนี้ไม่ได้ · ปรับกรอบหรือเปลี่ยนตัวอ่าน");
                    request.Token.ThrowIfCancellationRequested();
                    if (_closed || _ocrBatch != run || item.Target.DocumentId != Document.DocumentId) return;
                    if (!Document.IsCurrentOcrTarget(item.Target) || item.State == OcrBatchState.Skipped) { item.State = OcrBatchState.Skipped; continue; }
                    item.Suggestion = suggestion; item.Draft = suggestion.Text; item.State = OcrBatchState.Review;
                }
                catch (OperationCanceledException)
                {
                    if (item.State != OcrBatchState.Skipped)
                    {
                        item.State = cancellation.IsCancellationRequested ? OcrBatchState.Waiting : OcrBatchState.Failed;
                        item.Error = cancellation.IsCancellationRequested ? "" : "อ่านต้นฉบับเกินเวลา · ลองลดขนาดกรอบแล้วอ่านใหม่";
                    }
                    cancellation.Token.ThrowIfCancellationRequested();
                }
                catch (Exception ex) when (ex is OcrException or Translation.TranslationException || IsSettingsError(ex))
                {
                    if (item.State != OcrBatchState.Skipped) { item.State = OcrBatchState.Failed; item.Error = ex is OcrException or Translation.TranslationException ? ex.Message : SafeSettingsMessage(ex); }
                    if (_ocrBatchSettings.Workflow.Reader == Processing.ReadingEngine.Google || ex is OneOcrSetupException) break;
                }
                finally { current = null; active = null; }
            }
        }
        catch (OperationCanceledException) { }
        finally
        {
            Document.Changed -= InvalidateTargets; _ocrBatchCancellation = null;
            if (!_closed)
            {
                ImportProgress.IsVisible = _fileOperation || _importing;
                if (_ocrBatch == run && run[0].Target.DocumentId == Document.DocumentId)
                {
                    TranslationStatus.Text = OcrBatchSummary(run) + " · เปิดรายงานเพื่อตรวจผล";
                    NotifyBatchResult(Controls.ToastActivity.Read, "คิวอ่านต้นฉบับเสร็จแล้ว", $"ผลอ่าน {run.Count} กรอบ",
                        cancellation.IsCancellationRequested, run.Any(i => i.State is OcrBatchState.Review or OcrBatchState.Failed),
                        run.Select(i => (i.Label, i.Error)));
                    _pendingOcrBatchReview = true;
                }
                RefreshTranslationState();
            }
        }
    }

    private void RefreshOcrBatchState()
    {
        if (_refreshingOcrBatch || _ocrBatch is not { Count: > 0 } run) return;
        if (run[0].Target.DocumentId != Document.DocumentId)
        { _ocrBatch = null; _pendingOcrBatchReview = false; if (_reviewingOcrBatch) HideOcrReview(); return; }
        foreach (var item in run.Where(i => i.State is OcrBatchState.Waiting or OcrBatchState.Failed or OcrBatchState.Review))
            if (!Document.IsCurrentOcrTarget(item.Target)) item.State = OcrBatchState.Skipped;
        ApplyAllOcrButton.IsEnabled = run.Any(i => i.State == OcrBatchState.Review && !string.IsNullOrWhiteSpace(i.Draft) && i.Draft.Length <= 20000);
        RetryOcrBatchButton.IsEnabled = !IsProcessing && run.Any(i => i.State is OcrBatchState.Waiting or OcrBatchState.Failed);
        if (_pendingOcrBatchReview && !IsProcessing && !_fileOperation && !_importing && !ClosePrompt.IsVisible && !TranslationPrompt.IsVisible &&
            !BatchPrompt.IsVisible && !OcrPrompt.IsVisible && !Canvas.IsEditingSelection && !_closed)
        {
            _pendingOcrBatchReview = false; _reviewingOcrBatch = true;
            CommitPendingEdits(); _ocrPreviousFocus = FocusManager?.GetFocusedElement() as Control;
            OcrReviewPanel.Width = 960; OcrReviewColumns.ColumnDefinitions[0].Width = new GridLength(240); OcrReviewColumns.ColumnDefinitions[1].Width = new GridLength(16);
            OcrBatchPanel.IsVisible = ApplyAllOcrButton.IsVisible = true;
            CancelOcrReviewButton.Content = "กลับไปแก้งาน";
            OcrPrompt.IsVisible = true; WorkspaceSurface.IsEnabled = false;
            RefreshOcrBatchRows(); OcrBatchResults.SelectedIndex = Math.Max(0, run.FindIndex(i => i.State == OcrBatchState.Review));
            ShowOcrBatchItem(); OcrReviewText.Focus();
        }
        if (_reviewingOcrBatch) RefreshOcrBatchRows();
    }

    private void RefreshOcrBatchRows()
    {
        if (_ocrBatch is not { } run) return;
        var rows = run.Select((item, index) => new OcrBatchRow(index, $"{item.Label}\n{item.State switch
        { OcrBatchState.Waiting => "ยังไม่ทำ", OcrBatchState.Reading => "กำลังอ่าน",
          OcrBatchState.Review when item.Suggestion?.RetryAlternative is not null => "รอตรวจ · มีผลอ่านซ้ำ",
          OcrBatchState.Review when item.Suggestion?.ColumnAlternative is not null => "รอตรวจ · ตรวจคอลัมน์",
          OcrBatchState.Review => "รอตรวจ", OcrBatchState.Applied => "ใช้ต้นฉบับแล้ว", OcrBatchState.Failed => "ไม่สำเร็จ", _ => "ข้าม · ข้อมูลเปลี่ยน" }}")).ToArray();
        if (OcrBatchResults.Items.OfType<OcrBatchRow>().SequenceEqual(rows)) return;
        var selected = OcrBatchResults.SelectedIndex;
        _refreshingOcrBatch = true;
        OcrBatchResults.ItemsSource = rows; OcrBatchResults.SelectedIndex = Math.Clamp(selected, 0, rows.Length - 1);
        _refreshingOcrBatch = false;
    }

    private OcrBatchItem? CurrentOcrBatchItem => _reviewingOcrBatch && OcrBatchResults.SelectedItem is OcrBatchRow row && _ocrBatch is { } run ? run[row.Index] : null;
    private void OcrBatchSelectionChanged(object? sender, SelectionChangedEventArgs e) { if (!_refreshingOcrBatch) ShowOcrBatchItem(); }
    private void ShowOcrBatchItem()
    {
        if (CurrentOcrBatchItem is not { } item) return;
        UpdateOcrBatchDraft();
        _refreshingOcrBatch = true;
        _displayedOcrBatchItem = item;
        _shownOcrSuggestion = item.Suggestion;
        _ocrPreview?.Dispose(); _ocrPreview = null;
        if (item.Suggestion is { } result) { using var bytes = new MemoryStream(result.Preview); _ocrPreview = new Bitmap(bytes); }
        OcrPreviewImage.Source = _ocrPreview;
        _reviewOcrTarget = item.State == OcrBatchState.Review ? item.Target : null;
        OcrPageLabel.Text = item.Label;
        OcrPreviousSource.Text = Document.Pages.FirstOrDefault(p => p.Id == item.Target.PageId)?.Regions.FirstOrDefault(r => r.Id == item.Target.RegionId)?.Source ?? item.Target.Source;
        OcrReviewText.Text = item.Draft; OcrReviewText.IsReadOnly = item.State != OcrBatchState.Review;
        OcrReviewStatus.Text = item.Error.Length > 0 ? item.Error : item.State switch
        {
            OcrBatchState.Review => "ตรวจแก้ผลก่อนใช้เป็นต้นฉบับ · คำแปลเดิมยังอยู่ · ไม่สั่งแปลอัตโนมัติ",
            OcrBatchState.Applied => "ใช้ผลนี้เป็นต้นฉบับแล้ว · เลิกทำได้ในพื้นที่ทำงาน",
            OcrBatchState.Skipped => "กรอบหรือต้นฉบับเปลี่ยนไปแล้ว · เก็บงานที่แก้ไว้ · เลือกหน้าแล้วเริ่มอ่านต้นฉบับใหม่ได้",
            _ => "ยังไม่ได้อ่านกรอบนี้ · กดอ่านงานที่เหลือเพื่อลองอีกครั้ง"
        };
        _refreshingOcrBatch = false; RefreshOcrState();
    }

    private void UpdateOcrBatchDraft()
    {
        if (_reviewingOcrBatch && !_refreshingOcrBatch && _displayedOcrBatchItem is { State: OcrBatchState.Review } item) item.Draft = OcrReviewText.Text ?? "";
    }
    private void AcceptOcrBatchItem(OcrBatchItem item)
    {
        if (item.State != OcrBatchState.Review || string.IsNullOrWhiteSpace(item.Draft) || item.Draft.Length > 20000) return;
        item.State = OcrBatchState.Applied;
        if (!Document.TryApplyOcr(item.Target, item.Draft.Trim())) item.State = OcrBatchState.Skipped;
    }
    private void ApplyAllOcrClicked(object? sender, RoutedEventArgs e)
    {
        if (!_reviewingOcrBatch || _ocrBatch is not { } run) return;
        UpdateOcrBatchDraft(); foreach (var item in run) AcceptOcrBatchItem(item);
        RefreshOcrBatchRows(); ShowOcrBatchItem(); RefreshOcrBatchState();
        TranslationStatus.Text = OcrBatchSummary(run);
    }
    private async void RetryOcrBatchClicked(object? sender, RoutedEventArgs e)
    { if (!RetryOcrBatchButton.IsEnabled) return; HideOcrReview(); await RunOcrBatchAsync(); }
}

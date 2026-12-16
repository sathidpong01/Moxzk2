using Avalonia.Controls;
using Avalonia.Interactivity;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private enum DetectionBatchState { Waiting, Running, Review, Applied, Failed, Skipped }
    private sealed class DetectionBatchItem(DetectionTarget target, string label)
    {
        public DetectionTarget Target { get; } = target;
        public string Label { get; } = label;
        public DetectionBatchState State { get; set; }
        public List<DetectionChoice>? Choices { get; set; }
        public string Error { get; set; } = "";
    }
    private List<DetectionBatchItem>? _detectionBatch;
    private CancellationTokenSource? _detectionBatchCancellation;
    private bool _pendingDetectionBatchReview, _reviewingDetectionBatch, _refreshingDetectionBatch;
    private DetectionBatchItem? CurrentDetectionBatchItem => _reviewingDetectionBatch && DetectionBatchPages.SelectedItem is BatchPageEntry row
        ? _detectionBatch?.FirstOrDefault(i => i.Target.Page.Id == row.Id) : null;

    public Task DetectPagesAsync(IReadOnlySet<Guid> pageIds, CancellationToken token = default)
    {
        if (!BatchAvailable || IsProcessing || BatchPrompt.IsVisible) return Task.CompletedTask;
        CommitPendingEdits();
        var items = Document.Pages.Where(p => pageIds.Contains(p.Id)).Select(p =>
            new DetectionBatchItem(new(Document.DocumentId, p), $"หน้า {Document.Pages.IndexOf(p) + 1} ตอนเริ่มคิว · {p.Name}")).ToList();
        if (items.Count == 0) return Task.CompletedTask;
        _detectionBatch = items;
        return RunDetectionBatchAsync(token);
    }

    private async Task RunDetectionBatchAsync(CancellationToken token = default)
    {
        if (!BatchAvailable || IsProcessing || _detectionBatch is not { Count: > 0 } run) return;
        _pendingDetectionBatchReview = false;
        _latestBatchOperation = BatchOperation.Detection;
        foreach (var item in run.Where(i => i.State == DetectionBatchState.Failed)) { item.State = DetectionBatchState.Waiting; item.Error = ""; }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _detectionBatchCancellation = cancellation;
        CancellationTokenSource? current = null; DetectionBatchItem? active = null;
        void Invalidate()
        {
            if (run[0].Target.DocumentId != Document.DocumentId) { cancellation.Cancel(); return; }
            foreach (var item in run.Where(i => i.State is not (DetectionBatchState.Applied or DetectionBatchState.Skipped)))
                if (!Document.IsCurrentDetectionTarget(item.Target))
                { item.State = DetectionBatchState.Skipped; }
            if (active?.State == DetectionBatchState.Skipped) current?.Cancel();
        }
        Document.Changed += Invalidate;
        ImportProgress.IsVisible = true;
        TranslationStatus.Text = File.Exists(LocalDetection.ModelPath) ? "กำลังเริ่มคิวตรวจจับ · หยุดได้" : "กำลังดาวน์โหลดโมเดลตรวจจับ 11 MB · หยุดได้";
        RefreshTranslationState();
        try
        {
            // A new queue explicitly opts into the same pinned local model download as single-page detection.
            using (var download = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token))
            { download.CancelAfter(TimeSpan.FromMinutes(5)); await LocalDetection.EnsureModelAsync(download.Token); }
            foreach (var item in run.Where(i => i.State == DetectionBatchState.Waiting))
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (!Document.IsCurrentDetectionTarget(item.Target)) { item.State = DetectionBatchState.Skipped; continue; }
                using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                request.CancelAfter(TimeSpan.FromMinutes(5)); current = request; active = item; item.State = DetectionBatchState.Running;
                TranslationStatus.Text = $"กำลังตรวจจับ {run.IndexOf(item) + 1}/{run.Count} หน้า · {item.Label} · หยุดได้";
                try
                {
                    var results = await LocalDetection.DetectAsync(item.Target.Page, request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    if (_closed || _detectionBatch != run || item.Target.DocumentId != Document.DocumentId) return;
                    if (item.State == DetectionBatchState.Skipped || !Document.IsCurrentDetectionTarget(item.Target)) { item.State = DetectionBatchState.Skipped; continue; }
                    item.Choices = results.Select(r => new DetectionChoice(r)).ToList(); item.State = DetectionBatchState.Review;
                }
                catch (OperationCanceledException)
                {
                    if (item.State != DetectionBatchState.Skipped)
                    { item.State = cancellation.IsCancellationRequested ? DetectionBatchState.Waiting : DetectionBatchState.Failed; item.Error = cancellation.IsCancellationRequested ? "" : "ตรวจจับเกินเวลา · ลองใหม่ได้"; }
                    cancellation.Token.ThrowIfCancellationRequested();
                }
                catch (DetectionException ex)
                { if (item.State != DetectionBatchState.Skipped) { item.State = DetectionBatchState.Failed; item.Error = ex.Message; } }
                finally { current = null; active = null; }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is DetectionException or IOException or UnauthorizedAccessException or HttpRequestException)
        {
            foreach (var item in run.Where(i => i.State == DetectionBatchState.Waiting))
            { item.State = DetectionBatchState.Failed; item.Error = ex is DetectionException ? ex.Message : "ดาวน์โหลดโมเดลไม่สำเร็จ · ตรวจการเชื่อมต่อแล้วลองใหม่"; }
        }
        finally
        {
            Document.Changed -= Invalidate; _detectionBatchCancellation = null;
            if (!_closed)
            {
                ImportProgress.IsVisible = _fileOperation || _importing;
                if (_detectionBatch == run && run[0].Target.DocumentId == Document.DocumentId)
                {
                    TranslationStatus.Text = $"ตรวจจับ {run.Count} หน้า · รอตรวจ {run.Count(i => i.State == DetectionBatchState.Review)} · ไม่สำเร็จ {run.Count(i => i.State == DetectionBatchState.Failed)} · ข้าม {run.Count(i => i.State == DetectionBatchState.Skipped)} · ยังไม่ทำ {run.Count(i => i.State == DetectionBatchState.Waiting)}";
                    NotifyBatchResult(Controls.ToastActivity.Detect, "คิวตรวจจับเสร็จแล้ว", $"ผลตรวจจับ {run.Count} หน้า",
                        cancellation.IsCancellationRequested, run.Any(i => i.State is DetectionBatchState.Review or DetectionBatchState.Failed),
                        run.Select(i => (i.Label, i.Error)));
                    _pendingDetectionBatchReview = true;
                }
                RefreshTranslationState();
            }
        }
    }

    private void RefreshDetectionBatchState()
    {
        if (_refreshingDetectionBatch || _detectionBatch is not { Count: > 0 } run) return;
        _refreshingDetectionBatch = true;
        try
        {
            if (run[0].Target.DocumentId != Document.DocumentId)
            { _detectionBatch = null; _pendingDetectionBatchReview = false; if (_reviewingDetectionBatch) CancelDetection(); return; }
            foreach (var item in run.Where(i => i.State is not (DetectionBatchState.Applied or DetectionBatchState.Skipped)))
                if (!Document.IsCurrentDetectionTarget(item.Target)) item.State = DetectionBatchState.Skipped;
            DetectionBatchRetryButton.IsEnabled = !IsProcessing && run.Any(i => i.State is DetectionBatchState.Waiting or DetectionBatchState.Failed);
            if (_pendingDetectionBatchReview && !IsProcessing && BatchAvailable && !BatchPrompt.IsVisible && !Canvas.IsEditingSelection)
            {
                _pendingDetectionBatchReview = false; _reviewingDetectionBatch = true;
                _detectionPreviousFocus = FocusManager?.GetFocusedElement() as Control;
                DetectionBatchPages.IsVisible = DetectionBatchRetryButton.IsVisible = true;
                DetectionCancelButton.Content = "กลับไปแก้งาน";
                RefreshDetectionBatchRows();
                var first = run.FirstOrDefault(i => i.State == DetectionBatchState.Review) ?? run[0];
                DetectionBatchPages.SelectedItem = DetectionBatchPages.Items.OfType<BatchPageEntry>().First(i => i.Id == first.Target.Page.Id);
                ShowDetectionBatchItem();
            }
            else if (_reviewingDetectionBatch) RefreshDetectionBatchRows();
        }
        finally { _refreshingDetectionBatch = false; }
    }

    private void RefreshDetectionBatchRows()
    {
        if (_detectionBatch is not { } run) return;
        var rows = run.Select(i => new BatchPageEntry(i.Target.Page.Id, $"{i.Label} · {i.State switch
        {
            DetectionBatchState.Waiting => "ยังไม่ทำ", DetectionBatchState.Running => "กำลังตรวจจับ", DetectionBatchState.Review => $"รอตรวจ {i.Choices!.Count} กรอบ",
            DetectionBatchState.Applied => "เพิ่มกรอบแล้ว", DetectionBatchState.Failed => "ไม่สำเร็จ", _ => "ข้าม · ข้อมูลเปลี่ยน"
        }}")).ToArray();
        if (DetectionBatchPages.Items.OfType<BatchPageEntry>().SequenceEqual(rows)) return;
        var selected = (DetectionBatchPages.SelectedItem as BatchPageEntry)?.Id;
        var refreshing = _refreshingDetectionBatch; _refreshingDetectionBatch = true;
        DetectionBatchPages.ItemsSource = rows;
        DetectionBatchPages.SelectedItem = rows.FirstOrDefault(r => r.Id == selected);
        _refreshingDetectionBatch = refreshing;
    }

    private void DetectionBatchPageChanged(object? sender, SelectionChangedEventArgs e)
    { if (!_refreshingDetectionBatch && _reviewingDetectionBatch) ShowDetectionBatchItem(); }

    private void ShowDetectionBatchItem()
    {
        if (CurrentDetectionBatchItem is not { } item) return;
        _detectionTarget = item.Target; _detectionChoices = item.Choices; _detectionInvalidated = item.State == DetectionBatchState.Skipped;
        DetectionImage.SetPage(Document.Pages.FirstOrDefault(p => p.Id == item.Target.Page.Id) ?? item.Target.Page);
        RefreshDetectionChoices(); ShowDetection();
        DetectionPageLabel.Text = item.Label + " · กรอบทองคืองานเดิม · เลือกหน้าอื่นในรายการเพื่อตรวจต่อ";
        DetectionStatus.Text = item.Error.Length > 0 ? item.Error : item.State switch
        {
            DetectionBatchState.Review => item.Choices!.Count == 0 ? "ไม่พบกรอบใหม่ · เลือกหน้าอื่นหรือลากกรอบเองได้" : "เลือกกรอบและจัดลำดับก่อนรับผล · เลิกทำครั้งละหน้า",
            DetectionBatchState.Applied => "เพิ่มกรอบหน้านี้แล้ว · เลิกทำหรือทำซ้ำในพื้นที่ทำงาน · ผลคิวนี้ไม่ถูกนำมาใช้ซ้ำ",
            DetectionBatchState.Skipped => "หน้าหรือกรอบเปลี่ยน · เก็บงานที่แก้เอง · เลือกหน้าแล้วเริ่มคิวใหม่",
            _ => "ยังไม่มีผลหน้านี้ · กดลองตรวจจับงานที่เหลือ"
        };
    }

    private async void RetryDetectionBatchClicked(object? sender, RoutedEventArgs e)
    { if (!DetectionBatchRetryButton.IsEnabled) return; CancelDetection(); await RunDetectionBatchAsync(); }
}

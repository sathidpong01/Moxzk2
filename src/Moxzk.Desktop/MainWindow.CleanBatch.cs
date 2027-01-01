using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop;

public sealed record CleanBatchRow(int Index, string Label, bool Included, bool CanInclude);

public sealed partial class MainWindow
{
    private const int MaximumCleanBatch = 32;
    private const long MaximumCleanDraftBytes = 64L * 1024 * 1024;
    private enum CleanBatchState { Waiting, Mask, Ready, Failed, Skipped, Applied, Dismissed }
    private sealed class CleanBatchItem(CleanTarget target, string label)
    {
        public CleanTarget Target { get; } = target;
        public string Label { get; } = label;
        public CleanBatchState State { get; set; }
        public bool Included { get; set; } = true;
        public CleanArea? Area { get; set; }
        public byte[]? Mask { get; set; }
        public CleanResult? Result { get; set; }
        public string Error { get; set; } = "";
        public bool ReviewOutline { get; set; }
    }
    private List<CleanBatchItem>? _cleanBatch;
    private CancellationTokenSource? _cleanBatchCancellation;
    private CleanBatchItem? _displayedCleanBatchItem;
    private bool _reviewingCleanBatch, _pendingCleanBatchReview, _refreshingCleanBatch, _cleanBatchFinished;
    private bool CleanBatchSelected => BatchOperationInput.SelectedIndex == 2;
    private bool CleanDraftEditable => !_reviewingCleanBatch || !_cleanBatchFinished && _cleanBatchCancellation is null && (_displayedCleanBatchItem?.State is CleanBatchState.Mask or CleanBatchState.Ready);
    private static long DraftBytes(CleanBatchItem i) => (long)(i.Area?.Image.Length ?? 0) + (i.Mask?.Length ?? 0) + (i.Result?.Patch.Image.Length ?? 0) + (i.Result?.Preview.Length ?? 0);
    private static string CleanBatchSummary(List<CleanBatchItem> run) => $"ลบข้อความบนภาพ · รอตรวจมาสก์ {run.Count(i => i.State == CleanBatchState.Mask)} · ตัวอย่างพร้อม {run.Count(i => i.State == CleanBatchState.Ready)} · ใช้แล้ว {run.Count(i => i.State == CleanBatchState.Applied)} · ยังไม่ทำ/ไม่สำเร็จ {run.Count(i => i.State is CleanBatchState.Waiting or CleanBatchState.Failed)}";

    public Task PrepareCleanPagesAsync(IReadOnlySet<Guid> pageIds)
    {
        if (!BatchAvailable || IsProcessing || BatchPrompt.IsVisible) return Task.CompletedTask;
        CommitPendingEdits();
        var items = Document.Pages.Where(p => pageIds.Contains(p.Id)).SelectMany(page => page.Regions.Select(region =>
            new CleanBatchItem(new(Document.DocumentId, page, region), $"หน้า {Document.Pages.IndexOf(page) + 1} ตอนเริ่มคิว · {page.Name} · กรอบ {page.Regions.IndexOf(region) + 1}"))).Take(MaximumCleanBatch).ToList();
        if (items.Count == 0) { Notify(Controls.ToastActivity.Clean, Controls.ToastKind.Information, "ไม่มีกรอบสำหรับลบข้อความบนภาพ"); return Task.CompletedTask; }
        _cleanBatch = items; _cleanBatchFinished = false;
        return RunCleanBatchAsync(false);
    }

    private async Task RunCleanBatchAsync(bool generate)
    {
        if (!BatchAvailable || IsProcessing || _cleanBatchFinished || _cleanBatch is not { Count: > 0 } run) return;
        _latestBatchOperation = BatchOperation.Clean;
        using var cancellation = new CancellationTokenSource(); _cleanBatchCancellation = cancellation;
        CancellationTokenSource? active = null; CleanBatchItem? current = null;
        var setupFailed = false;
        void TargetsChanged()
        {
            if (run[0].Target.DocumentId != Document.DocumentId) { cancellation.Cancel(); return; }
            foreach (var item in run.Where(i => i.State is not (CleanBatchState.Applied or CleanBatchState.Skipped or CleanBatchState.Dismissed)))
                if (!Document.IsCurrentCleanTarget(item.Target)) { item.State = CleanBatchState.Skipped; item.Result = null; if (item == current) active?.Cancel(); }
        }
        Document.Changed += TargetsChanged;
        TranslationStatus.Text = generate ? "กำลังตรวจมาสก์และเตรียมสร้างตัวอย่างภาพหลังลบข้อความ · หยุดได้" : "กำลังเตรียมมาสก์สำหรับหลายกรอบ · หยุดได้";
        ImportProgress.IsVisible = true; RefreshTranslationState();
        try
        {
            if (generate)
            {
                var masks = run.Where(i => i.Included && (i.State is CleanBatchState.Mask or CleanBatchState.Ready) && i.Mask?.Any(v => v != 0) == true).ToArray();
                if (!await Task.Run(() => MasksDisjoint(masks, cancellation.Token), cancellation.Token))
                { foreach (var i in masks) i.Error = "มาสก์ที่เลือกซ้อนกัน · แก้มาสก์หรือไม่เลือกกรอบที่ซ้ำก่อนสร้างตัวอย่าง"; return; }
            }
            if (generate)
            {
                if (!File.Exists(LocalClean.ModelPath)) TranslationStatus.Text = "กำลังดาวน์โหลดโมเดลลบข้อความ 206 MB · หยุดได้";
                var progress = new Progress<double>(value =>
                { if (!_closed && _cleanBatch == run && !cancellation.IsCancellationRequested) TranslationStatus.Text = $"ดาวน์โหลดโมเดลลบข้อความ · {value:P0} · หยุดได้"; });
                await LocalClean.EnsureModelAsync(progress, cancellation.Token);
            }
            foreach (var item in run)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (generate ? !item.Included || item.State != CleanBatchState.Mask || item.Mask?.Any(v => v != 0) != true : item.State is not (CleanBatchState.Waiting or CleanBatchState.Failed)) continue;
                if (!Document.IsCurrentCleanTarget(item.Target)) { item.State = CleanBatchState.Skipped; continue; }
                using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
                request.CancelAfter(TimeSpan.FromMinutes(generate ? 15 : 2)); active = request; current = item;
                TranslationStatus.Text = $"{(generate ? "สร้างตัวอย่าง Clean" : "เตรียม mask Clean")} {run.IndexOf(item) + 1}/{run.Count} · {item.Label} · หยุดได้";
                try
                {
                    var area = item.Area ?? await LocalClean.PrepareAsync(item.Target.Page, item.Target.Region, request.Token);
                    var mask = item.Mask;
                    var review = item.ReviewOutline;
                    if (mask is null)
                        (mask, review) = await CleanMaskSuggestion.ForPageAsync(item.Target.Page, area, item.Target.Region, request.Token);
                    var result = generate ? await LocalClean.GenerateAsync(area, mask, request.Token,
                        includePreview: true, predecodedSource: null,
                        softFeather: !item.Target.Region.IsBalloonTarget()) : null;
                    if (result != null)
                        result = result with { Residue = await Task.Run(() => CleanResidue.Check(area, item.Target.Region, mask, result, request.Token), request.Token) };
                    request.Token.ThrowIfCancellationRequested();
                    if (_closed || _cleanBatch != run || item.State == CleanBatchState.Skipped || !Document.IsCurrentCleanTarget(item.Target)) continue;
                    var bytes = run.Sum(DraftBytes) - DraftBytes(item) + area.Image.Length + mask.Length + (result?.Patch.Image.Length ?? 0) + (result?.Preview.Length ?? 0);
                    if (bytes > MaximumCleanDraftBytes) throw new CleanException("คิวใช้พื้นที่ร่างครบ 64 MiB · เริ่มคิวใหม่โดยเลือกหน้าน้อยลงได้ งานเดิมยังอยู่");
                    item.Area = area; item.Mask = mask; item.Result = result; item.State = generate ? CleanBatchState.Ready : CleanBatchState.Mask;
                    item.ReviewOutline = review;
                    item.Error = mask.Any(v => v != 0) ? "" : "ไม่พบมาสก์ข้อความ · ระบายเองได้ หรือไม่เลือกกรอบนี้";
                }
                catch (OperationCanceledException)
                { cancellation.Token.ThrowIfCancellationRequested(); if (item.State != CleanBatchState.Skipped) item.Error = "ใช้เวลานานเกินไป · ลองใหม่ได้"; }
                catch (CleanException ex)
                { if (item.State != CleanBatchState.Skipped) { item.State = item.Area is null ? CleanBatchState.Failed : CleanBatchState.Mask; item.Error = ex.Message; } }
                finally { active = null; current = null; }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is CleanException or IOException or UnauthorizedAccessException or HttpRequestException)
        {
            setupFailed = true;
            if (!_closed && ReferenceEquals(_cleanBatch, run))
                Notify(Controls.ToastActivity.Clean, Controls.ToastKind.Error, "โหลดโมเดลลบข้อความไม่สำเร็จ", "ร่างงานยังอยู่",
                    ex is CleanException ? ex.Message : ex is HttpRequestException ? "ดาวน์โหลดโมเดลไม่สำเร็จ · ตรวจการเชื่อมต่อ" : FileToastDetails(ex));
        }
        finally
        {
            Document.Changed -= TargetsChanged; _cleanBatchCancellation = null;
            if (!_closed)
            {
                ImportProgress.IsVisible = _fileOperation || _importing;
                if (_cleanBatch == run && run[0].Target.DocumentId == Document.DocumentId)
                {
                    TranslationStatus.Text = CleanBatchSummary(run) + " · เปิดรายงานเพื่อตรวจต่อ";
                    if (!setupFailed)
                        NotifyBatchResult(Controls.ToastActivity.Clean, "เตรียมคิวลบข้อความเสร็จแล้ว", $"คิวลบข้อความ {run.Count} กรอบ",
                            cancellation.IsCancellationRequested,
                            run.Any(i => i.State is CleanBatchState.Mask or CleanBatchState.Ready or CleanBatchState.Failed),
                            run.Select(i => (i.Label, i.Error)));
                    _pendingCleanBatchReview = true;
                }
                RefreshTranslationState();
            }
        }
    }

    private static bool MasksDisjoint(IReadOnlyList<CleanBatchItem> items, CancellationToken token)
    {
        for (var i = 0; i < items.Count; i++)
        for (var j = i + 1; j < items.Count; j++)
        {
            var a = items[i]; var b = items[j];
            if (a.Target.Page.Id != b.Target.Page.Id || a.Area is not { } aa || b.Area is not { } ba || a.Mask is null || b.Mask is null) continue;
            var left = Math.Max(aa.X, ba.X); var top = Math.Max(aa.Y, ba.Y);
            var right = Math.Min(aa.X + aa.Width, ba.X + ba.Width); var bottom = Math.Min(aa.Y + aa.Height, ba.Y + ba.Height);
            for (var y = top; y < bottom; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = left; x < right; x++)
                    if (a.Mask[(y - aa.Y) * aa.Width + x - aa.X] != 0 && b.Mask[(y - ba.Y) * ba.Width + x - ba.X] != 0) return false;
            }
        }
        return true;
    }

    private void RefreshCleanBatchState()
    {
        if (_refreshingCleanBatch || _cleanBatch is not { Count: > 0 } run) return;
        if (run[0].Target.DocumentId != Document.DocumentId) { _cleanBatch = null; _pendingCleanBatchReview = false; if (_reviewingCleanBatch) HideClean(); return; }
        foreach (var item in run.Where(i => i.State is not (CleanBatchState.Applied or CleanBatchState.Skipped or CleanBatchState.Dismissed)))
            if (!Document.IsCurrentCleanTarget(item.Target)) { item.State = CleanBatchState.Skipped; item.Result = null; }
        if (_pendingCleanBatchReview && !IsProcessing && !_fileOperation && !_importing && !ClosePrompt.IsVisible && !TranslationPrompt.IsVisible &&
            !OcrPrompt.IsVisible && !BatchPrompt.IsVisible && !CleanPrompt.IsVisible && _cleanTarget is null && _detectionTarget is null && !Canvas.IsEditingSelection && !_closed)
        {
            _pendingCleanBatchReview = false; _reviewingCleanBatch = true;
            CommitPendingEdits(); _cleanPreviousFocus = FocusManager?.GetFocusedElement() as Control;
            CleanReviewColumns.ColumnDefinitions[0].Width = new GridLength(210); CleanReviewColumns.ColumnDefinitions[1].Width = new GridLength(12);
            CleanBatchPanel.IsVisible = CleanGenerateBatchButton.IsVisible = CleanApplyBatchButton.IsVisible = true; CleanApplyButton.IsVisible = false;
            CleanCancelButton.Content = "กลับไปแก้งาน";
            CleanPrompt.IsVisible = true; WorkspaceSurface.IsEnabled = false;
            RefreshCleanBatchRows(); CleanBatchResults.SelectedIndex = Math.Max(0, run.FindIndex(i => i.State is CleanBatchState.Mask or CleanBatchState.Ready)); ShowCleanBatchItem();
        }
        CleanBatchResults.IsEnabled = !IsProcessing;
        CleanGenerateBatchButton.Content = File.Exists(LocalClean.ModelPath) ? "สร้างตัวอย่างที่เลือกทั้งคิว" : "ดาวน์โหลด 206 MB และสร้างทั้งคิว";
        CleanGenerateBatchButton.IsEnabled = !_cleanBatchFinished && !IsProcessing && run.Any(i => i.Included && i.State == CleanBatchState.Mask && i.Mask?.Any(v => v != 0) == true);
        CleanApplyBatchButton.IsEnabled = !_cleanBatchFinished && !IsProcessing && run.Any(i => i.Included && i.State == CleanBatchState.Ready);
        CleanRetryBatchButton.IsEnabled = !_cleanBatchFinished && !IsProcessing && run.Any(i => i.State is CleanBatchState.Waiting or CleanBatchState.Failed);
        CleanMask.IsEnabled = CleanDraftEditable && _cleanBatchCancellation is null;
        if (_reviewingCleanBatch) RefreshCleanBatchRows();
    }

    private void RefreshCleanBatchRows()
    {
        if (_cleanBatch is not { } run) return;
        var rows = run.Select((i, index) => new CleanBatchRow(index, i.Label + "\n" + (i.State switch
        { CleanBatchState.Waiting => "ยังไม่เตรียม", CleanBatchState.Mask => "ตรวจมาสก์ / ยังไม่มีตัวอย่าง", CleanBatchState.Ready => "ตัวอย่างพร้อม", CleanBatchState.Failed => "เตรียมไม่สำเร็จ", CleanBatchState.Applied => "ใช้ผลแล้ว", CleanBatchState.Dismissed => "ไม่ได้ใช้ในคิวนี้", _ => "ข้าม · ข้อมูลเปลี่ยน" }), i.Included, !_cleanBatchFinished && i.State is not CleanBatchState.Skipped)).ToArray();
        if (CleanBatchResults.Items.OfType<CleanBatchRow>().SequenceEqual(rows)) return;
        var index = CleanBatchResults.SelectedIndex; _refreshingCleanBatch = true;
        CleanBatchResults.ItemsSource = rows; CleanBatchResults.SelectedIndex = Math.Clamp(index, 0, rows.Length - 1); _refreshingCleanBatch = false;
    }
    private CleanBatchItem? CurrentCleanBatchItem => _reviewingCleanBatch && _cleanBatch is { } run && CleanBatchResults.SelectedItem is CleanBatchRow row ? run[row.Index] : null;
    private void CleanBatchSelectionChanged(object? sender, SelectionChangedEventArgs e) { if (!_refreshingCleanBatch) ShowCleanBatchItem(); }
    private void SaveCleanBatchDraft()
    {
        if (!_reviewingCleanBatch || _refreshingCleanBatch || _cleanBatch is not { } run || _displayedCleanBatchItem is not { State: CleanBatchState.Mask or CleanBatchState.Ready } item || _cleanArea is null) return;
        var mask = CleanMask.CaptureMask(); var result = _cleanResultRevision == CleanMask.Revision ? _cleanResult : null;
        if (run.Sum(DraftBytes) - DraftBytes(item) + _cleanArea.Image.Length + mask.Length + (result?.Patch.Image.Length ?? 0) + (result?.Preview.Length ?? 0) > MaximumCleanDraftBytes)
        { result = null; ClearCleanResult(); CleanStatus.Text = "พื้นที่ร่างครบ 64 MiB · เก็บมาสก์ไว้แล้ว เลือกหน้าน้อยลงในคิวใหม่ได้"; }
        item.Mask = mask; item.Result = result; item.State = result is null ? CleanBatchState.Mask : CleanBatchState.Ready;
    }
    private void ShowCleanBatchItem()
    {
        if (CurrentCleanBatchItem is not { } item) return;
        SaveCleanBatchDraft(); _refreshingCleanBatch = true; _displayedCleanBatchItem = item;
        ClearCleanResult(); CleanMask.Dispose(); _cleanTarget = null; _cleanArea = null;
        if (item.Area is { } area && item.Mask is { } mask)
        {
            _cleanTarget = item.State is CleanBatchState.Mask or CleanBatchState.Ready ? item.Target : null;
            _cleanArea = area; CleanMask.SetArea(area); CleanMask.AddMask(mask, recordHistory: false);
            _cleanResult = item.Result; _cleanResultRevision = CleanMask.Revision;
            if (item.Result is { } result) { using var input = new MemoryStream(result.Preview); _cleanPreview = new Bitmap(input); }
        }
        CleanPreviewImage.Source = _cleanPreview ?? CleanMask.Original; CleanPageLabel.Text = item.Label;
        CleanStatus.Text = item.Error.Length > 0 ? item.Error : item.Result?.Residue == true ? CleanResidue.Message : item.ReviewOutline ? FreeTextOutline.CheckMessage : _cleanBatchFinished ? "คิวนี้จบแล้ว · ใช้ผลที่เลือกและเลิกทำได้ในครั้งเดียว · เริ่มคิวใหม่ได้จากปุ่มประมวลผล" : "ตรวจมาสก์และตัวอย่างเฉพาะกรอบนี้ · เช็กช่องเพื่อรวมผล · ยืนยันใช้ผลที่พร้อมแล้วจบคิวและเลิกทำได้ในครั้งเดียว";
        _refreshingCleanBatch = false; RefreshCleanState();
    }
    private void CleanBatchIncludedClicked(object? sender, RoutedEventArgs e)
    {
        if (_cleanBatchFinished || sender is not CheckBox { DataContext: CleanBatchRow row } box || _cleanBatch is not { } run) return;
        run[row.Index].Included = box.IsChecked == true; RefreshCleanBatchState();
    }
    private async void GenerateCleanBatchClicked(object? sender, RoutedEventArgs e)
    { SaveCleanBatchDraft(); HideClean(); await RunCleanBatchAsync(true); }
    private async void RetryCleanBatchClicked(object? sender, RoutedEventArgs e)
    { SaveCleanBatchDraft(); HideClean(); await RunCleanBatchAsync(false); }
    private async void ApplyCleanBatchClicked(object? sender, RoutedEventArgs e)
    {
        if (!CleanApplyBatchButton.IsEnabled || _cleanBatch is not { } run) return;
        SaveCleanBatchDraft();
        var selected = run.Where(i => i.Included && i.State == CleanBatchState.Ready && i.Result is not null).ToArray();
        var patches = selected.Select(i => (i.Target, i.Result!.Patch)).ToArray();
        using var cancellation = new CancellationTokenSource(); _cleanBatchCancellation = cancellation; RefreshTranslationState();
        try
        {
            if (!await Task.Run(() => MasksDisjoint(selected, cancellation.Token), cancellation.Token))
            { CleanStatus.Text = "มาสก์ที่เลือกซ้อนกัน · แก้มาสก์หรือไม่เลือกกรอบที่ซ้ำก่อนยืนยัน"; return; }
            cancellation.Token.ThrowIfCancellationRequested();
            if (_closed || !_reviewingCleanBatch || _cleanBatch != run || selected.Any(i => i.State != CleanBatchState.Ready)) return;
            foreach (var item in selected) item.State = CleanBatchState.Applied;
            if (!Document.TryApplyCleanBatch(patches))
            { foreach (var item in selected) item.State = Document.IsCurrentCleanTarget(item.Target) ? CleanBatchState.Ready : CleanBatchState.Skipped; CleanStatus.Text = "ยังไม่ใช้ผล · ภาพเปลี่ยนไปหรือชั้นแก้ภาพเต็มแล้ว · เอาหน้าที่ชั้นเต็มออกจากชุดได้ งานเดิมยังอยู่"; return; }
            _cleanBatchFinished = true;
            foreach (var item in run.Where(i => i.State != CleanBatchState.Applied)) item.State = CleanBatchState.Dismissed;
            HideClean();
            ClearProcessingToastStatus();
            Notify(Controls.ToastActivity.Clean, Controls.ToastKind.Success, $"ใช้ผลการลบข้อความ {selected.Length} กรอบแล้ว", "Ctrl+Z เลิกทำทั้งชุด");
        }
        catch (OperationCanceledException) { }
        finally { _cleanBatchCancellation = null; if (!_closed) RefreshTranslationState(); }
    }
}

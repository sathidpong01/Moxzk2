using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private bool CanManagePages => !_fileOperation && !_importing && !_closed && WorkspaceSurface.IsEnabled && !ClosePrompt.IsVisible;

    private void PageThumbnailViewportChanged(object? sender, SizeChangedEventArgs e)
    {
        if (!e.HeightChanged || e.NewSize.Height <= 0) return;

        // Leave one line for page identity and status, plus row padding.
        const int rowOverhead = 40;
        var maxHeight = Math.Clamp(Math.Floor(e.NewSize.Height / 4) - rowOverhead, 72, 152);
        var resources = PageDropSurface.Resources;
        if (!Equals(resources["PageThumbnailHeight"], maxHeight))
            resources["PageThumbnailHeight"] = maxHeight;
    }

    private bool CanChangePages => CanManagePages && !GuidedPagesLocked;
    private bool CanReplaceArtwork => !GuidedPagesLocked && !IsProcessing && !_mcpBusy && !Canvas.GestureActive;

    private HashSet<Guid> SelectedPageIds() =>
        PageList.SelectedItems?.OfType<PageListEntry>().Select(row => row.Id).ToHashSet() ?? [];

    private void SetPageRows(PageListEntry[] rows)
    {
        var selected = SelectedPageIds();
        PageList.ItemsSource = rows;
        if (Document.SelectedPageId is not { } current) return;
        if (!selected.Contains(current)) selected = [current];
        PageList.SelectedItems = rows.Where(row => selected.Contains(row.Id)).ToList();
    }

    private void RefreshPageCommands()
    {
        var ids = SelectedPageIds();
        PageCount.Text = ids.Count > 1 ? $"เลือก {ids.Count}/{Document.Pages.Length}" : $"{Document.Pages.Length} หน้า";
        var enabled = CanChangePages && ids.Count > 0 && !Document.Pages.IsEmpty;
        RemovePageButton.IsEnabled = enabled;
        InsertPagesButton.IsEnabled = enabled;
        ReplaceArtworkButton.IsEnabled = enabled && ids.Count == 1 && CanReplaceArtwork;
        MovePageUpButton.IsEnabled = enabled && !ids.Contains(Document.Pages[0].Id);
        MovePageDownButton.IsEnabled = enabled && !ids.Contains(Document.Pages[^1].Id);
        if (!CanChangePages) ClearPageDrop();
    }

    private void MovePageClicked(object? sender, RoutedEventArgs e)
    {
        if (!CanChangePages) return;
        var ids = SelectedPageIds();
        CommitPendingEdits();
        Document.ShiftPages(ids, sender == MovePageUpButton ? -1 : 1);
        FocusCurrentPage();
    }

    private void FocusCurrentPage()
    {
        if (PageList.Items.OfType<PageListEntry>().FirstOrDefault(row => row.Id == Document.SelectedPageId) is { } current)
            PageList.ScrollIntoView(current);
        PageList.Focus();
    }

    private void RemovePageClicked(object? sender, RoutedEventArgs e)
    {
        if (!CanChangePages) return;
        var ids = SelectedPageIds();
        if (ids.Count == 0) return;
        CommitPendingEdits();
        Document.RemovePages(ids);
        StatusText.Text = $"นำออก {ids.Count} หน้า · ไม่ลบไฟล์ต้นฉบับ · Ctrl+Z เพื่อคืนหน้า";
        PageList.Focus();
    }

    private void PageListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Up) MovePageClicked(MovePageUpButton, e);
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Down) MovePageClicked(MovePageDownButton, e);
        else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Delete) RemovePageClicked(null, e);
        else return;
        e.Handled = true;
    }

    private async void ReplaceArtworkClicked(object? sender, RoutedEventArgs e)
    {
        if (!CanChangePages || !CanReplaceArtwork || SelectedPageIds().Count != 1) return;
        CommitPendingEdits();
        if (Document.SelectedPage is not { } original) return;
        await RunFileOperationAsync(Controls.ToastActivity.Import, async token =>
        {
            var files = await PauseToastsForPickerAsync(() => StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "เปลี่ยนภาพต้นฉบับของหน้านี้",
                FileTypeFilter = [new FilePickerFileType("ไฟล์ภาพ") { Patterns = ImageImport.Extensions.Select(ext => "*" + ext).ToArray() }]
            }));
            if (files.Count == 0) return;
            using var file = files[0];
            await ReplaceArtworkAsync(original, file, token);
        }, "เปลี่ยนภาพต้นฉบับไม่สำเร็จ");
    }

    internal async Task<bool> ReplaceArtworkAsync(PageDocument original, IStorageFile file, CancellationToken token = default)
    {
        var lifetime = Document.DocumentId;
        var revision = Document.Revision;
        bool Current() => !_closed && CanReplaceArtwork && Document.DocumentId == lifetime && Document.Revision == revision &&
            ReferenceEquals(Document.SelectedPage, original);
        if (!Current()) return false;
        await using var stream = await file.OpenReadAsync();
        using var image = await ImageImport.ReadAsync(file.Name, stream, token);
        if (!Current()) return false;
        var replacement = image.Document;
        var reset = original.PixelWidth != replacement.PixelWidth || original.PixelHeight != replacement.PixelHeight;
        var layers = !original.Patches.IsEmpty || !original.Paint.IsEmpty;
        if (reset || layers)
        {
            var warning = reset
                ? $"ขนาดภาพต่างกัน ({original.PixelWidth}×{original.PixelHeight} → {replacement.PixelWidth}×{replacement.PixelHeight}) จะใช้หน้าใหม่แทนหน้าเดิม โดยนำกรอบ คำแปล Clean และรอยแปรงเดิมออกทั้งหมด"
                : "กรอบ คำแปล ชั้น Clean และรอยแปรงเดิมจะอยู่ตำแหน่งเดิม อาจบังรายละเอียดในภาพใหม่";
            if (!await ConfirmWorkspaceActionAsync($"เปลี่ยน {original.Name} เป็น {replacement.Name}?",
                warning + " · Ctrl+Z เพื่อคืนหน้าเดิม", reset ? "แทนที่ด้วยหน้าใหม่" : "เปลี่ยนภาพและเก็บชั้นเดิม")) return false;
        }
        token.ThrowIfCancellationRequested();
        if (!Current() || !Document.ReplaceArtwork(original, replacement, reset)) return false;
        StatusText.Text = "เปลี่ยนภาพต้นฉบับแล้ว · Ctrl+Z เพื่อคืนหน้าเดิม";
        return true;
    }
}

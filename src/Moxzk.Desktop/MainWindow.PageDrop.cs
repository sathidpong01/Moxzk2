using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private static readonly DataFormat<string> PageDragFormat = DataFormat.CreateStringApplicationFormat("Moxzk.Page");
    private static readonly StringComparer PageFileOrder = StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase);
    private readonly DispatcherTimer _pageDropScroll = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private (Point Position, Guid[] PageIds, Guid DocumentId, PointerPressedEventArgs Trigger)? _pageDragStart;
    private Point _pageDropPosition;

    private void InitializePageDrop()
    {
        CanvasWorkspace.AddHandler(DragDrop.DragOverEvent, PageDragOver);
        CanvasWorkspace.AddHandler(DragDrop.DragEnterEvent, PageDragOver);
        CanvasWorkspace.AddHandler(DragDrop.DropEvent, PageDropped);
        CanvasWorkspace.AddHandler(DragDrop.DragLeaveEvent, (_, _) => ClearPageDrop());
        PageDropSurface.AddHandler(DragDrop.DragOverEvent, PageDragOver);
        PageDropSurface.AddHandler(DragDrop.DragEnterEvent, PageDragOver);
        PageDropSurface.AddHandler(DragDrop.DropEvent, PageDropped);
        PageDropSurface.AddHandler(DragDrop.DragLeaveEvent, (_, _) =>
        {
            ClearPageDrop();
            if (IsPagePreviewOpen) _pagePreviewCloseDelay.Start();
        });
        PageList.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!CanChangePages || !e.GetCurrentPoint(PageList).Properties.IsLeftButtonPressed) return;
            var origin = e.Source as Control;
            var item = origin as ListBoxItem ?? origin?.GetVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
            if (item?.DataContext is not PageListEntry page) return;
            var selected = SelectedPageIds();
            _pageDragStart = (e.GetPosition(PageList), selected.Contains(page.Id) ? [.. selected] : [page.Id], Document.DocumentId, e);
        }, RoutingStrategies.Tunnel);
        PageList.AddHandler(PointerReleasedEvent, (_, _) => _pageDragStart = null, RoutingStrategies.Tunnel);
        PageList.PointerMoved += StartPageDrag;
        _pageDropScroll.Tick += (_, _) =>
        {
            if (!CanChangePages || !PageDropMarker.IsVisible) { ClearPageDrop(); return; }
            var scroll = PageList.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
            if (_pageDropPosition.Y < 28) scroll?.LineUp();
            else if (_pageDropPosition.Y > PageDropSurface.Bounds.Height - 28) scroll?.LineDown();
            PageList.UpdateLayout();
            ShowPageDrop(_pageDropPosition);
        };
    }

    private async void StartPageDrag(object? sender, PointerEventArgs e)
    {
        if (_pageDragStart is not { } start || !e.GetCurrentPoint(PageList).Properties.IsLeftButtonPressed ||
            Math.Pow(e.GetPosition(PageList).X - start.Position.X, 2) + Math.Pow(e.GetPosition(PageList).Y - start.Position.Y, 2) < 36 || !CanChangePages) return;
        _pageDragStart = null;
        CommitPendingEdits();
        using var transfer = new DataTransfer();
        var item = new DataTransferItem();
        item.Set(PageDragFormat, $"{start.DocumentId:N}:" + string.Join(',', start.PageIds.Select(id => id.ToString("N"))));
        transfer.Add(item);
        try { await DragDrop.DoDragDropAsync(start.Trigger, transfer, DragDropEffects.Move); }
        catch (Exception ex) { Trace.WriteLine($"Page drag failed: {ex}"); }
        finally { ClearPageDrop(); }
    }

    private HashSet<Guid>? DraggedPages(IDataTransfer data)
    {
        var parts = data.TryGetValue(PageDragFormat)?.Split(':');
        if (parts is not [var document, var pages] || !Guid.TryParseExact(document, "N", out var docId) ||
            docId != Document.DocumentId || pages.Length > 33 * Document.Pages.Length) return null;
        var ids = new HashSet<Guid>();
        foreach (var value in pages.Split(','))
            if (!Guid.TryParseExact(value, "N", out var id) || !ids.Add(id)) return null;
        return ids.IsSubsetOf(Document.Pages.Select(p => p.Id)) ? ids : null;
    }

    private static bool IsProject(IStorageItem item) => item is IStorageFile && ProjectFile.IsSupportedExtension(item.Name);

    private static bool CanDrop(IStorageItem[] items) => items.Any(IsProject)
        ? items.Length == 1 && items[0].TryGetLocalPath() is not null
        : items.Any(item => item is IStorageFolder || IsPageImage(item));

    private static bool IsPageImage(IStorageItem item) => item is IStorageFile &&
        ImageImport.Extensions.Contains(Path.GetExtension(item.Name), StringComparer.OrdinalIgnoreCase);

    private (Guid? Before, double Y) PageDropLocation(Point position)
    {
        var after = 0;
        var y = 0.0;
        foreach (var item in PageList.GetRealizedContainers().OrderBy(PageList.IndexFromContainer))
        {
            var top = item.TranslatePoint(new Point(), PageDropSurface)!.Value.Y;
            if (top + item.Bounds.Height <= 0 || top >= PageDropSurface.Bounds.Height) continue;
            var index = PageList.IndexFromContainer(item);
            if (position.Y < top + item.Bounds.Height / 2) return (Document.Pages[index].Id, Math.Max(0, top));
            after = index + 1; y = top + item.Bounds.Height;
        }
        return (after < Document.Pages.Length ? Document.Pages[after].Id : null, Math.Clamp(y, 0, Math.Max(0, PageDropSurface.Bounds.Height - 3)));
    }

    private void ShowPageDrop(Point position)
    {
        _pageDropPosition = position;
        PageDropMarker.Margin = new Thickness(2, PageDropLocation(position).Y, 2, 0);
        PageDropMarker.IsVisible = true;
    }

    private void ClearPageDrop()
    {
        CanvasDropIndicator.IsVisible = PageDropMarker.IsVisible = false;
        _pageDropScroll.Stop();
    }

    private void PageDragOver(object? sender, DragEventArgs e)
    {
        var canvas = sender == CanvasWorkspace;
        var items = e.DataTransfer.TryGetFiles()?.ToArray() ?? [];
        var desired = !canvas && DraggedPages(e.DataTransfer) is not null ? DragDropEffects.Move
            : CanDrop(items) ? DragDropEffects.Copy : DragDropEffects.None;
        e.DragEffects = CanChangePages ? e.DragEffects & desired : DragDropEffects.None;
        e.Handled = true;
        if (e.DragEffects == DragDropEffects.None) { ClearPageDrop(); return; }
        if (canvas || items.Any(IsProject))
        {
            PageDropMarker.IsVisible = false;
            _pageDropScroll.Stop();
            CanvasDropHint.Text = items.Any(IsProject) ? "วางเพื่อเปิดโปรเจกต์" : "วางเพื่อเพิ่มภาพต่อท้าย";
            CanvasDropIndicator.IsVisible = true;
            return;
        }
        CanvasDropIndicator.IsVisible = false;
        ShowPageDrop(e.GetPosition(PageDropSurface));
        _pageDropScroll.Start();
    }

    private async void PageDropped(object? sender, DragEventArgs e)
    {
        var allowed = e.DragEffects;
        ClearPageDrop();
        e.Handled = true;
        e.DragEffects = DragDropEffects.None;
        if (!CanChangePages) return;
        var canvas = sender == CanvasWorkspace;
        var before = canvas ? null : PageDropLocation(e.GetPosition(PageDropSurface)).Before;
        if (DraggedPages(e.DataTransfer) is { } ids)
        {
            if (canvas || !allowed.HasFlag(DragDropEffects.Move)) return;
            e.DragEffects = DragDropEffects.Move;
            CommitPendingEdits();
            if (!ids.Contains(Document.SelectedPageId ?? Guid.Empty)) Document.SelectPage(ids.First());
            Document.MovePagesBefore(ids, before);
            PageList.SelectedItems = PageList.Items.OfType<PageListEntry>().Where(p => ids.Contains(p.Id)).ToList();
            FocusCurrentPage();
            return;
        }
        var items = e.DataTransfer.TryGetFiles()?.ToArray() ?? [];
        if (!allowed.HasFlag(DragDropEffects.Copy) || !CanDrop(items)) return;
        e.DragEffects = DragDropEffects.Copy;
        if (items is [IStorageFile project] && IsProject(project))
        {
            await OpenLocalProjectAsync(project.TryGetLocalPath()!);
            return;
        }
        await ImportItemsAsync(items, before);
    }

    private async Task ImportItemsAsync(IReadOnlyList<IStorageItem> items, Guid? before)
    {
        if (!CanChangePages) return;
        var lifetime = Document.DocumentId;
        SetImportBusy(true);
        try
        {
            CommitPendingEdits();
            var files = items.OfType<IStorageFile>().Where(IsPageImage).ToList();
            using var scan = new CancellationTokenSource();
            _importCancellation = scan;
            foreach (var folder in items.OfType<IStorageFolder>())
            {
                StatusText.Text = $"กำลังอ่านโฟลเดอร์ {folder.Name}… · Esc เพื่อยกเลิก";
                await foreach (var child in folder.GetItemsAsync().WithCancellation(scan.Token))
                {
                    scan.Token.ThrowIfCancellationRequested();
                    if (child is IStorageFile file && IsPageImage(file)) files.Add(file);
                    if (files.Count > Editing.EditorDocument.MaxPages) break;
                }
            }
            scan.Token.ThrowIfCancellationRequested();
            if (_closed || Document.DocumentId != lifetime || GuidedPagesLocked) return;
            if (files.Count == 0) { StatusText.Text = "ไม่พบไฟล์ภาพที่รองรับในโฟลเดอร์"; return; }
            await ImportFilesAsync(files, before);
        }
        catch (OperationCanceledException) { StatusText.Text = "ยกเลิกนำเข้าแล้ว · ยังไม่ได้เพิ่มหน้า"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            StatusText.Text = "";
            Notify(ImportActivity(before), Controls.ToastKind.Error, "นำเข้าภาพไม่สำเร็จ", details: FileToastDetails(ex));
        }
        finally { _importCancellation = null; SetImportBusy(false); }
    }

    internal string[] PendingImages { get; init; } = [];

    internal async Task ImportStartupImagesAsync(string[] paths)
    {
        var lifetime = Document.DocumentId;
        var revision = Document.Revision;
        var items = new List<IStorageItem>();
        foreach (var path in paths)
        {
            try
            {
                if (await StorageProvider.TryGetFileFromPathAsync(Path.GetFullPath(path)) is { } file) items.Add(file);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
            { Trace.WriteLine(ex.Message); }
        }
        if (_closed || Document.DocumentId != lifetime || Document.Revision != revision) return;
        if (items.Count != paths.Length)
            Notify(Controls.ToastActivity.Import, Controls.ToastKind.Warning, $"เปิดไฟล์ไม่ได้ {paths.Length - items.Count} ไฟล์");
        if (items.Count > 0) await ImportItemsAsync(items, null);
    }
}

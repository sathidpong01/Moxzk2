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

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private static readonly DataFormat<string> PageDragFormat = DataFormat.CreateStringApplicationFormat("Moxzk.Page");
    private static readonly StringComparer PageFileOrder = StringComparer.Create(CultureInfo.InvariantCulture, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase);
    private readonly DispatcherTimer _pageDropScroll = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private (Point Position, Guid PageId, Guid DocumentId, PointerPressedEventArgs Trigger)? _pageDragStart;
    private Point _pageDropPosition;

    private void InitializePageDrop()
    {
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
            if (!CanManagePages || !e.GetCurrentPoint(PageList).Properties.IsLeftButtonPressed) return;
            var origin = e.Source as Control;
            var item = origin as ListBoxItem ?? origin?.GetVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
            if (item?.DataContext is PageListEntry page) _pageDragStart = (e.GetPosition(PageList), page.Id, Document.DocumentId, e);
        }, RoutingStrategies.Tunnel);
        PageList.AddHandler(PointerReleasedEvent, (_, _) => _pageDragStart = null, RoutingStrategies.Tunnel);
        PageList.PointerMoved += StartPageDrag;
        _pageDropScroll.Tick += (_, _) =>
        {
            if (!CanManagePages || !PageDropMarker.IsVisible) { ClearPageDrop(); return; }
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
            Math.Pow(e.GetPosition(PageList).X - start.Position.X, 2) + Math.Pow(e.GetPosition(PageList).Y - start.Position.Y, 2) < 36 || !CanManagePages) return;
        _pageDragStart = null;
        CommitPendingEdits();
        using var transfer = new DataTransfer();
        var item = new DataTransferItem(); item.Set(PageDragFormat, $"{start.DocumentId:N}:{start.PageId:N}"); transfer.Add(item);
        try { await DragDrop.DoDragDropAsync(start.Trigger, transfer, DragDropEffects.Move); }
        catch (Exception ex) { Trace.WriteLine($"Page drag failed: {ex}"); }
        finally { ClearPageDrop(); }
    }

    private Guid? DraggedPage(IDataTransfer data)
    {
        var parts = data.TryGetValue(PageDragFormat)?.Split(':');
        return parts is [var document, var page] && Guid.TryParseExact(document, "N", out var docId) && docId == Document.DocumentId &&
            Guid.TryParseExact(page, "N", out var id) && Document.Pages.Any(p => p.Id == id) ? id : null;
    }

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

    private void ClearPageDrop() { PageDropMarker.IsVisible = false; _pageDropScroll.Stop(); }

    private void PageDragOver(object? sender, DragEventArgs e)
    {
        var desired = DraggedPage(e.DataTransfer) is not null ? DragDropEffects.Move
            : !GuidedPagesLocked && e.DataTransfer.TryGetFiles()?.Any(IsPageImage) == true ? DragDropEffects.Copy : DragDropEffects.None;
        e.DragEffects = CanManagePages ? e.DragEffects & desired : DragDropEffects.None;
        e.Handled = true;
        if (e.DragEffects == DragDropEffects.None) { ClearPageDrop(); return; }
        ShowPageDrop(e.GetPosition(PageDropSurface)); _pageDropScroll.Start();
    }

    private async void PageDropped(object? sender, DragEventArgs e)
    {
        var before = PageDropLocation(e.GetPosition(PageDropSurface)).Before;
        ClearPageDrop(); e.Handled = true;
        if (!CanManagePages) { e.DragEffects = DragDropEffects.None; return; }
        if (DraggedPage(e.DataTransfer) is { } id)
        {
            if ((e.DragEffects & DragDropEffects.Move) == 0) { e.DragEffects = DragDropEffects.None; return; }
            e.DragEffects = DragDropEffects.Move;
            if (before == id) return;
            CommitPendingEdits();
            var old = Document.Pages.IndexOf(Document.Pages.First(p => p.Id == id));
            var index = before is null ? Document.Pages.Length : Document.Pages.IndexOf(Document.Pages.First(p => p.Id == before));
            Document.MovePage(id, index - (old < index ? 1 : 0));
            Document.SelectPage(id); PageList.ScrollIntoView(PageList.SelectedItem!); PageList.Focus();
            return;
        }
        var files = e.DataTransfer.TryGetFiles()?.Where(IsPageImage).Cast<IStorageFile>().OrderBy(f => f.Name, PageFileOrder).ToArray() ?? [];
        if (GuidedPagesLocked || files.Length == 0 || (e.DragEffects & DragDropEffects.Copy) == 0) { e.DragEffects = DragDropEffects.None; return; }
        e.DragEffects = DragDropEffects.Copy;
        SetImportBusy(true);
        try { CommitPendingEdits(); await ImportFilesAsync(files, before); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            StatusText.Text = "";
            Notify(ImportActivity(before), Controls.ToastKind.Error, "นำเข้าภาพไม่สำเร็จ", details: FileToastDetails(ex));
        }
        finally { SetImportBusy(false); }
    }
}

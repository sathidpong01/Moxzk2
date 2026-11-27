using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private bool CanManagePages => !_fileOperation && !_importing && !_closed && WorkspaceSurface.IsEnabled && !ClosePrompt.IsVisible;

    private void PageThumbnailViewportChanged(object? sender, SizeChangedEventArgs e)
    {
        if (!e.HeightChanged || e.NewSize.Height <= 0) return;

        // Leave room for the page number, filename, and padding in each row.
        const int rowOverhead = 65;
        var maxHeight = Math.Clamp(Math.Floor(e.NewSize.Height / 4) - rowOverhead, 96, 176);
        var resources = PageDropSurface.Resources;
        if (!Equals(resources["PageThumbnailHeight"], maxHeight))
            resources["PageThumbnailHeight"] = maxHeight;
    }

    private void RefreshPageCommands()
    {
        var index = Document.SelectedPage is { } page ? Document.Pages.IndexOf(page) : -1;
        RemovePageButton.IsEnabled = CanManagePages && index >= 0;
        InsertPagesButton.IsEnabled = RemovePageButton.IsEnabled && !GuidedPagesLocked;
        MovePageUpButton.IsEnabled = CanManagePages && index > 0;
        MovePageDownButton.IsEnabled = CanManagePages && index >= 0 && index < Document.Pages.Length - 1;
    }

    private void MovePageClicked(object? sender, RoutedEventArgs e)
    {
        if (!CanManagePages || Document.SelectedPage is not { } page) return;
        CommitPendingEdits();
        Document.MovePage(page.Id, Document.Pages.IndexOf(page) + (sender == MovePageUpButton ? -1 : 1));
        PageList.ScrollIntoView(PageList.SelectedItem!);
        PageList.Focus();
    }

    private void RemovePageClicked(object? sender, RoutedEventArgs e)
    {
        if (!CanManagePages || Document.SelectedPageId is not { } id) return;
        CommitPendingEdits();
        Document.RemovePage(id);
        StatusText.Text = "นำหน้าออกจากโปรเจกต์แล้ว · ไม่ลบไฟล์ต้นฉบับ · Ctrl+Z เพื่อคืนหน้า";
        PageList.Focus();
    }

    private void PageListKeyDown(object? sender, KeyEventArgs e)
    {
        if (!CanManagePages) return;
        if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Up) MovePageClicked(MovePageUpButton, e);
        else if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Down) MovePageClicked(MovePageDownButton, e);
        else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Delete) RemovePageClicked(null, e);
        else return;
        e.Handled = true;
    }
}

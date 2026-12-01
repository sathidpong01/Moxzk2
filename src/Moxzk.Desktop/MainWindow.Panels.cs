using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private readonly DispatcherTimer _pagePreviewCloseDelay = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private (GridLength Width, double MinWidth) _pagesDockSize, _inspectorDockSize;
    private bool IsPagePreviewOpen => PagesDockToggle.IsChecked != true && PagesPanel.IsVisible;

    private void InitializeWorkspacePanels()
    {
        _pagePreviewCloseDelay.Tick += (_, _) =>
        {
            _pagePreviewCloseDelay.Stop();
            if (!PagesPanel.IsPointerOver && !PagesDockToggle.IsPointerOver && !PageDropMarker.IsVisible)
                ClosePagePreview();
        };
        AddHandler(PointerPressedEvent, DismissPagePreviewOnOutsidePress, RoutingStrategies.Tunnel);
        Deactivated += (_, _) => ClosePagePreview(restoreFocus: false);
        WorkspaceSurface.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsEnabledProperty && !WorkspaceSurface.IsEnabled)
                ClosePagePreview(restoreFocus: false);
        };
    }

    private void PagesDockClicked(object? sender, RoutedEventArgs e)
    {
        var docked = PagesDockToggle.IsChecked == true;
        _pagePreviewCloseDelay.Stop();
        if (docked)
        {
            Grid.SetColumn(PagesPanel, 0);
            PagesPanel.Classes.Set("floating", false);
            PagesPanel.ClearValue(WidthProperty);
        }
        else
        {
            PagesPanel.Width = Math.Clamp(PagesPanel.Bounds.Width, 200, 300);
            Grid.SetColumn(PagesPanel, Grid.GetColumn(CanvasZone));
            PagesPanel.Classes.Set("floating", true);
        }

        SetDockedColumn(WorkspaceColumns.ColumnDefinitions[0], docked, ref _pagesDockSize);
        PageSplitter.IsVisible = docked;
        SetWorkspaceSurfaceVisible(PagesPanel, docked);
        ToolTip.SetTip(PagesDockToggle, docked ? "ซ่อนรายการหน้า"
            : "ชี้เพื่อดูรายการหน้า · คลิกเพื่อตรึง");
    }

    private void InspectorDockClicked(object? sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        SetInspectorDocked(InspectorDockToggle.IsChecked == true);
    }

    private void SetInspectorDocked(bool docked, Control? focusOnReveal = null)
    {
        if (InspectorPanel.IsVisible == docked) return;

        SetDockedColumn(WorkspaceColumns.ColumnDefinitions[Grid.GetColumn(InspectorPanel)], docked, ref _inspectorDockSize);
        InspectorSplitter.IsVisible = docked;
        SetWorkspaceSurfaceVisible(InspectorPanel, docked, offsetX: 6);
        InspectorDockToggle.IsChecked = docked;
        ToolTip.SetTip(InspectorDockToggle, docked ? "ซ่อนแผงเครื่องมือขวา" : "แสดงแผงเครื่องมือขวา");
        if (docked) focusOnReveal?.Focus();
    }

    private static void SetDockedColumn(ColumnDefinition column, bool docked, ref (GridLength Width, double MinWidth) savedSize)
    {
        if (docked)
        {
            column.MinWidth = savedSize.MinWidth;
            column.Width = savedSize.Width;
        }
        else
        {
            savedSize = (column.Width, column.MinWidth);
            column.MinWidth = 0;
            column.Width = new GridLength(0);
        }
    }

    private void PagesDockPointerEntered(object? sender, PointerEventArgs e)
    {
        _pagePreviewCloseDelay.Stop();
        if (e.Pointer.Type == PointerType.Mouse && PagesDockToggle.IsChecked != true && CanManagePages &&
            !Canvas.IsEditingSelection && !e.GetCurrentPoint(PagesDockToggle).Properties.IsLeftButtonPressed)
            SetWorkspaceSurfaceVisible(PagesPanel, true, offsetX: -6);
    }

    private void PagesPreviewPointerEntered(object? sender, PointerEventArgs e) => _pagePreviewCloseDelay.Stop();

    private void PagesPreviewPointerExited(object? sender, PointerEventArgs e)
    {
        if (IsPagePreviewOpen) _pagePreviewCloseDelay.Start();
    }

    private void DismissPagePreviewOnOutsidePress(object? sender, PointerPressedEventArgs e)
    {
        if (IsPagePreviewOpen && !new Rect(PagesPanel.Bounds.Size).Contains(e.GetPosition(PagesPanel)) &&
            !new Rect(PagesDockToggle.Bounds.Size).Contains(e.GetPosition(PagesDockToggle)))
            ClosePagePreview(restoreFocus: false);
    }

    private bool ClosePagePreview(bool restoreFocus = true)
    {
        _pagePreviewCloseDelay.Stop();
        if (!IsPagePreviewOpen) return false;

        if (restoreFocus && PagesPanel.IsKeyboardFocusWithin) PagesDockToggle.Focus();
        PagesPanel.IsVisible = false;
        return true;
    }
}

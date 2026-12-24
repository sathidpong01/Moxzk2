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
        GuidedPrimary.PropertyChanged += (_, change) =>
        {
            if (change.Property == Button.FontSizeProperty || change.Property == Button.FontFamilyProperty ||
                change.Property == Button.FontWeightProperty || change.Property == Button.PaddingProperty)
                UpdateGuidedPrimaryWidth();
        };
        Deactivated += (_, _) => ClosePagePreview(restoreFocus: false);
        WorkspaceSurface.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsEnabledProperty && !WorkspaceSurface.IsEnabled)
                ClosePagePreview(restoreFocus: false);
        };
    }

    private void WindowTitleBarSizeChanged(object? sender, SizeChangedEventArgs e) => UpdateTitleIdentityBounds();

    private void UpdateTitleIdentityBounds()
    {
        var total = WindowTitleBar.Bounds.Width;
        if (total <= 0) return;
        var leftSafe = TitleBarLeft.Bounds.Right + 10;
        var rightSafe = TitleBarRight.Bounds.Width + 10;
        var sym = Math.Max(leftSafe, rightSafe);
        Thickness margin;
        if (total - 2 * sym >= 140)
        {
            margin = new Thickness(sym, 0, sym, 0);
        }
        else
        {
            var avail = Math.Max(0, total - leftSafe - rightSafe);
            var target = Math.Min(220, avail);
            var right = Math.Max(rightSafe, (total - target) / 2);
            var left = Math.Max(leftSafe, total - right - target);
            margin = new Thickness(left, 0, right, 0);
        }
        if (TitleIdentityHost.Margin != margin)
            TitleIdentityHost.Margin = margin;
    }

    private void GuidedTaskbarSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || e.NewSize.Width <= 0) return;
        UpdateGuidedTaskbarCompact(e.NewSize.Width);
    }

    private void UpdateGuidedTaskbarCompact(double? widthOverride = null)
    {
        var available = widthOverride ?? GuidedTaskbar.Bounds.Width;
        if (available <= 0) return;
        if (_guidedPrimaryBaseMinWidth <= 0) UpdateGuidedPrimaryWidth();
        var spacing = GuidedTaskbar.ColumnSpacing * Math.Max(0, GuidedTaskbar.ColumnDefinitions.Count - 1);
        var required = UnconstrainedWidth(GuidedScope) + spacing;
        if (GuidedSingleStep.IsVisible)
            required += UnconstrainedWidth(GuidedSingleStep);
        if (GuidedPrimary.IsVisible)
        {
            var slotWidth = Math.Max(GuidedPrimary.MinWidth, MeasureGuidedPrimaryWidth(GuidedPrimary.Content as string));
            if (GuidedAssistantMenuButton.IsVisible)
                slotWidth += GuidedAssistantMenuButton.Width + GuidedAssistantMenuButton.Margin.Left;
            required += slotWidth;
        }
        if (GuidedOptions.IsVisible)
            required += UnconstrainedWidth(GuidedOptions);
        GuidedTaskbar.Classes.Set("compact", available + 0.5 < required);
    }

    private static double UnconstrainedWidth(Control control)
    {
        if (control.DesiredSize.Width > 0) return control.DesiredSize.Width;
        control.Measure(Size.Infinity);
        return control.DesiredSize.Width;
    }

    private void WorkspaceColumnsSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged) UpdateDockLimits();
    }

    private void UpdateDockLimits()
    {
        const double pagesMax = 300;
        const double inspectorMax = 480;
        var columns = WorkspaceColumns.ColumnDefinitions;
        var pages = columns[0];
        var inspector = columns[4];
        var room = WorkspaceColumns.Bounds.Width - columns[2].MinWidth - PageSplitter.Width - InspectorSplitter.Width;
        if (PagesDockToggle.IsChecked != true || InspectorDockToggle.IsChecked != true ||
            room >= pagesMax + inspectorMax || WorkspaceColumns.Bounds.Width <= 0)
        {
            pages.MaxWidth = pagesMax;
            inspector.MaxWidth = inspectorMax;
            return;
        }

        var extra = Math.Max(0, room - pages.MinWidth - inspector.MinWidth);
        pages.MaxWidth = Math.Min(pagesMax, pages.MinWidth + extra / 2);
        inspector.MaxWidth = Math.Clamp(room - pages.MaxWidth, inspector.MinWidth, inspectorMax);
    }

    private bool FocusWorkspaceRegion(bool reverse)
    {
        if (Canvas.IsEditingSelection || InspectorPanel.IsKeyboardFocusWithin && !InspectorPanel.IsEffectivelyEnabled)
            return false;

        (bool Focused, Control Target)[] regions =
        [
            (PagesPanel.IsKeyboardFocusWithin || PagesDockToggle.IsKeyboardFocusWithin,
                !PagesPanel.IsEffectivelyVisible ? PagesDockToggle : Document.Pages.IsEmpty ? AddPagesButton : PageList),
            (GuidedToolbarSurface.IsKeyboardFocusWithin && !InspectorShortcuts.IsKeyboardFocusWithin,
                GuidedPrimary.IsEffectivelyVisible && GuidedPrimary.IsEffectivelyEnabled ? GuidedPrimary :
                    GuidedScope.IsEffectivelyEnabled ? GuidedScope : GuidedOptions),
            (CanvasWorkspace.IsKeyboardFocusWithin, EmptyCanvas.IsVisible ? EmptyImportButton : Canvas),
            (InspectorPanel.IsKeyboardFocusWithin || InspectorDockToggle.IsKeyboardFocusWithin || InspectorShortcuts.IsKeyboardFocusWithin,
                !InspectorPanel.IsEffectivelyVisible ? InspectorDockToggle :
                    GuidedReviewPage.IsEffectivelyVisible && GuidedReviewPage.IsEffectivelyEnabled ? GuidedReviewPage : PropertiesTab)
        ];
        var current = Array.FindIndex(regions, region => region.Focused);
        var direction = reverse ? -1 : 1;
        if (current < 0 && reverse) current = 0;
        for (var step = 1; step <= regions.Length; step++)
        {
            var target = regions[(current + direction * step + regions.Length) % regions.Length].Target;
            if (target.IsEffectivelyVisible && target.IsEffectivelyEnabled && target.Focus(NavigationMethod.Tab))
                return true;
        }
        return false;
    }

    private void PagesDockClicked(object? sender, RoutedEventArgs e)
    {
        var docked = PagesDockToggle.IsChecked == true;
        ExitFocusMode();
        _workspace.Pages = docked;
        ScheduleWorkspaceSave();
        SetPagesDocked(docked);
    }

    private void SetPagesDocked(bool docked)
    {
        _pagePreviewCloseDelay.Stop();
        if (!docked && PagesPanel.Bounds.Width >= 160) _workspace.LeftWidth = PagesPanel.Bounds.Width;
        PagesDockToggle.IsChecked = docked;
        if (docked)
        {
            Grid.SetColumn(PagesPanel, 0);
            PagesPanel.Classes.Set("floating", false);
            PagesPanel.ClearValue(WidthProperty);
        }
        else
        {
            PagesPanel.Width = Math.Clamp(PagesPanel.Bounds.Width > 0 ? PagesPanel.Bounds.Width : _workspace.LeftWidth, 200, 300);
            Grid.SetColumn(PagesPanel, Grid.GetColumn(CanvasZone));
            PagesPanel.Classes.Set("floating", true);
        }
        ApplyShellTransparency(Views.Win32WindowEffects.IsTranslucent(this));

        SetDockedColumn(WorkspaceColumns.ColumnDefinitions[0], docked, ref _pagesDockSize);
        PageSplitter.IsVisible = docked;
        SetWorkspaceSurfaceVisible(PagesPanel, docked);
        UpdateDockLimits();
        ToolTip.SetTip(PagesDockToggle, docked ? "ซ่อนรายการหน้า"
            : "ชี้เพื่อดูรายการหน้า · คลิกเพื่อตรึง");
    }

    private void InspectorDockClicked(object? sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        var requested = InspectorDockToggle.IsChecked == true;
        ExitFocusMode();
        _reviewOpenedInspector = false;
        _editingInInspector = null;
        _workspace.Inspector = requested;
        ScheduleWorkspaceSave();
        SetInspectorDocked(_workspace.Inspector);
    }

    private void SetInspectorDocked(bool docked, Control? focusOnReveal = null)
    {
        if (docked) ExitFocusMode();
        if (InspectorPanel.IsVisible == docked)
        {
            InspectorDockToggle.IsChecked = docked;
            return;
        }

        if (!docked && InspectorPanel.Bounds.Width >= 348) _workspace.RightWidth = InspectorPanel.Bounds.Width;
        SetDockedColumn(WorkspaceColumns.ColumnDefinitions[Grid.GetColumn(InspectorPanel)], docked, ref _inspectorDockSize);
        InspectorSplitter.IsVisible = docked;
        SetWorkspaceSurfaceVisible(InspectorPanel, docked, offsetX: 6);
        InspectorDockToggle.IsChecked = docked;
        UpdateDockLimits();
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

    private void PagesDockPointerMoved(object? sender, PointerEventArgs e)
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

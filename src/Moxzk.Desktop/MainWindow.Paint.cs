using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private bool _paintReady;
    private bool _syncingPaintSettings;

    private void InitializePaintControls()
    {
        WorkspaceMotion.SetChevron(BrushChevron, false);
        _paintReady = true;
        Canvas.ViewChanged += RefreshPaintControls;
        Canvas.PaintColorPicked += SetBrushColor;
        Canvas.RestoreMessage += message => Notify(Controls.ToastActivity.Clean, Controls.ToastKind.Information, message);
        UpdatePaintSettings();
    }

    private void RefreshPaintControls()
    {
        PaintControls.IsEnabled = Document.SelectedPage is not null;
        PaintBrushButton.IsChecked = Canvas.PaintMode == PaintTool.Brush;
        PaintEraserButton.IsChecked = Canvas.PaintMode == PaintTool.Eraser;
        RestoreCleanButton.IsEnabled = Document.SelectedPage is { Patches.IsEmpty: false };
        RestoreCleanButton.IsChecked = RestoreAllLayers.IsVisible = Canvas.PaintMode is PaintTool.Restore or PaintTool.RestoreAll;
        RestoreAllLayers.IsChecked = Canvas.PaintMode == PaintTool.RestoreAll;
        BrushPanel.IsVisible = PaintControls.IsEnabled && Canvas.PaintMode is
            PaintTool.Brush or PaintTool.Eraser or PaintTool.Restore or PaintTool.RestoreAll;
        if (!BrushPanel.IsVisible && BrushOptions.IsChecked == true)
        {
            BrushOptions.IsChecked = false;
            WorkspaceMotion.SetChevron(BrushChevron, false);
        }
        RefreshBrushSummary();
        var canCompare = Document.SelectedPage is { Paint.IsEmpty: false };
        var comparing = Canvas.ComparingPaint;
        PaintCompareButton.IsEnabled = canCompare;
        PaintCompareButton.IsChecked = comparing;
        PaintCompareIcon.Data = (Geometry)this.FindResource(comparing ? "IconEyeOff" : "IconEye")!;
        var comparisonName = comparing ? "ดูภาพหลังทาสี" : "ดูภาพก่อนทาสี";
        AutomationProperties.SetName(PaintCompareButton, comparisonName);
        ToolTip.SetTip(PaintCompareButton, canCompare ? comparisonName : "ดูภาพก่อนทาสี · ใช้ได้เมื่อหน้านี้มีรอยทา");
        var hasArtworkEdits = Document.SelectedPage is { } activePage && (!activePage.Patches.IsEmpty || !activePage.Paint.IsEmpty);
        var comparingOriginal = hasArtworkEdits && Canvas.CompareOriginal;
        CompareOriginalButton.IsVisible = hasArtworkEdits;
        CompareOriginalButton.IsChecked = comparingOriginal;
        GuidedCompareClean.Content = comparingOriginal ? "ดูผลลบ" : "ดูต้นฉบับ";
        CompareOriginalIcon.Data = (Geometry)this.FindResource(comparingOriginal ? "IconEyeOff" : "IconEye")!;
        var originalName = comparingOriginal ? "ดูภาพหลังลบข้อความและทาสี" : "ดูภาพต้นฉบับก่อนลบข้อความและทาสี";
        AutomationProperties.SetName(CompareOriginalButton, originalName);
        ToolTip.SetTip(CompareOriginalButton, originalName);
    }

    private void RefreshBrushSummary()
    {
        if (!BrushPanel.IsVisible) return;
        var (label, icon) = Canvas.PaintMode switch
        {
            PaintTool.Brush => ("ทาสี", "IconPaintBrush"),
            PaintTool.Eraser => ("ยางลบ", "IconClean"),
            PaintTool.RestoreAll => ("คืนทุกชั้น Clean", "IconRestoreClean"),
            _ => ("คืนชั้นแรก Clean", "IconRestoreClean")
        };
        BrushModeIcon.Data = (Geometry)this.FindResource(icon)!;
        BrushSummary.Text = $"{label}  {Canvas.PaintSize:0.##} px";
    }

    private void BrushOptionsClicked(object? sender, RoutedEventArgs e)
    {
        WorkspaceMotion.SetChevron(BrushChevron, BrushOptions.IsChecked == true);
        Canvas.Focus();
    }

    private void PositionBrushPanel()
    {
        BrushPanel.HorizontalAlignment = _workspace.BrushOnRight ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        MoveBrushIcon.RenderTransform = new RotateTransform(_workspace.BrushOnRight ? 180 : 0);
    }

    private void MoveBrushPanelClicked(object? sender, RoutedEventArgs e)
    {
        _workspace.BrushOnRight = !_workspace.BrushOnRight;
        PositionBrushPanel();
        ScheduleWorkspaceSave();
        Canvas.Focus();
    }

    private void RestoreCleanClicked(object? sender, RoutedEventArgs e)
    {
        Canvas.SetPaintTool(RestoreCleanButton.IsChecked != true ? PaintTool.None :
            RestoreAllLayers.IsChecked == true ? PaintTool.RestoreAll : PaintTool.Restore);
        Canvas.Focus();
    }

    private void PaintToolClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { Tag: string tag } button || !Enum.TryParse<PaintTool>(tag, out var tool)) return;
        Canvas.SetPaintTool(button.IsChecked == true ? tool : PaintTool.None);
        Canvas.Focus();
    }

    private void PaintCompareClicked(object? sender, RoutedEventArgs e)
    {
        Canvas.SetPaintComparison(PaintCompareButton.IsChecked == true);
        Canvas.Focus();
    }

    private void SetBrushColor(uint value)
    {
        Canvas.PaintColor = value;
        SetSwatch(PaintColorButton, value);
        ColorPicker.Remember(value);
        Canvas.InvalidateVisual();
    }

    private bool StepBrushSize(bool increase)
    {
        if (Canvas.PaintMode is not (PaintTool.Brush or PaintTool.Eraser or PaintTool.Restore or PaintTool.RestoreAll)) return false;
        var size = (decimal)Canvas.PaintSize;
        var step = Math.Max(1, Math.Round(size / 10));
        PaintSizeInput.Value = Math.Clamp(size + (increase ? step : -step), 1, 512);
        return true;
    }

    private void PaintSettingsChanged(object? sender, NumericUpDownValueChangedEventArgs e) => UpdatePaintSettings();

    private void UpdatePaintSettings()
    {
        if (!_paintReady) return;
        _syncingPaintSettings = true;
        try
        {
            if (PaintSizeInput.Value is { } size)
                Canvas.PaintSize = PaintSizeSlider.Value = (double)size;
            if (PaintHardnessInput.Value is { } hardness)
                Canvas.PaintHardness = (PaintHardnessSlider.Value = (double)hardness) / 100;
            if (PaintOpacityInput.Value is { } opacity)
                Canvas.PaintOpacity = (PaintOpacitySlider.Value = (double)opacity) / 100;
        }
        finally { _syncingPaintSettings = false; }
        RefreshBrushSummary();
        Canvas.InvalidateVisual();
    }
}

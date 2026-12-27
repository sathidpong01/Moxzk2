using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Media;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private bool _paintReady;
    private bool _syncingPaintSettings;

    private void InitializePaintControls()
    {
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
        CompareOriginalIcon.Data = (Geometry)this.FindResource(comparingOriginal ? "IconEyeOff" : "IconEye")!;
        var originalName = comparingOriginal ? "ดูภาพหลังลบข้อความและทาสี" : "ดูภาพต้นฉบับก่อนลบข้อความและทาสี";
        AutomationProperties.SetName(CompareOriginalButton, originalName);
        ToolTip.SetTip(CompareOriginalButton, originalName);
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
        Canvas.InvalidateVisual();
    }
}

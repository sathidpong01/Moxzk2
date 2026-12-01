using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private readonly List<uint> _recentPaintColors = [];
    private bool _paintReady;
    private bool _syncPaintColor;
    private bool _pendingPaintRgb;

    private void InitializePaintControls()
    {
        _paintReady = true;
        SetPaintColor(Canvas.PaintColor, remember: false);
        Canvas.ViewChanged += RefreshPaintControls;
        Canvas.PaintColorPicked += color => SetPaintColor(color, remember: true);
        foreach (var input in new[] { PaintRed, PaintGreen, PaintBlue })
            input.AddHandler(LostFocusEvent, (_, _) => RememberPendingPaintRgb(), RoutingStrategies.Bubble);
    }

    private void RefreshPaintControls()
    {
        PaintControls.IsEnabled = Document.SelectedPage is not null;
        PaintBrushButton.IsChecked = Canvas.PaintMode == PaintTool.Brush;
        PaintEyedropperButton.IsChecked = Canvas.PaintMode == PaintTool.Eyedropper;
        PaintEraserButton.IsChecked = Canvas.PaintMode == PaintTool.Eraser;
        var canCompare = Document.SelectedPage is { Paint.IsEmpty: false };
        var comparing = Canvas.ComparingPaint;
        PaintCompareButton.IsEnabled = canCompare;
        PaintCompareButton.IsChecked = comparing;
        PaintCompareIcon.Data = (Geometry)this.FindResource(comparing ? "IconEyeOff" : "IconEye")!;
        var comparisonName = comparing ? "ดูภาพหลังทาสี" : "ดูภาพก่อนทาสี";
        AutomationProperties.SetName(PaintCompareButton, comparisonName);
        ToolTip.SetTip(PaintCompareButton, canCompare ? comparisonName : "ดูภาพก่อนทาสี · ใช้ได้เมื่อหน้านี้มีรอยทา");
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

    private void PaintPresetClicked(object? sender, RoutedEventArgs e) => SetPaintColor(
        ReferenceEquals(sender, PaintBlackButton) ? 0xFF000000 : 0xFFFFFFFF, remember: false);

    private void PaintHexLostFocus(object? sender, FocusChangedEventArgs e) => CommitPaintHex();

    private void PaintHexKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        if (e.Key == Key.Enter) CommitPaintHex();
        else SetPaintColor(Canvas.PaintColor, remember: false);
        Canvas.Focus();
        e.Handled = true;
    }

    private void CommitPaintHex()
    {
        var hex = PaintHexInput.Text?.Trim().TrimStart('#');
        if (hex?.Length == 6 && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            SetPaintColor(0xFF000000 | rgb, remember: rgb != (Canvas.PaintColor & 0xFFFFFF));
        else SetPaintColor(Canvas.PaintColor, remember: false);
    }

    private void PaintRgbChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (!_paintReady || _syncPaintColor ||
            PaintRed.Value is not { } red || PaintGreen.Value is not { } green || PaintBlue.Value is not { } blue) return;
        var color = 0xFF000000 | (uint)red << 16 | (uint)green << 8 | (uint)blue;
        _pendingPaintRgb |= color != Canvas.PaintColor;
        SetPaintColor(color, remember: false);
    }

    private void RememberPendingPaintRgb()
    {
        if (!_pendingPaintRgb) return;
        _pendingPaintRgb = false;
        RememberPaintColor(Canvas.PaintColor);
    }

    private void SetPaintColor(uint value, bool remember)
    {
        _syncPaintColor = true;
        try
        {
            var tint = Color.FromUInt32(value);
            Canvas.PaintColor = value;
            PaintColorSwatch.Background = new SolidColorBrush(tint);
            PaintHexInput.Text = $"#{value & 0xFFFFFF:X6}";
            PaintRed.Value = tint.R;
            PaintGreen.Value = tint.G;
            PaintBlue.Value = tint.B;
            PaintBlackButton.Classes.Set("active", value == 0xFF000000);
            PaintWhiteButton.Classes.Set("active", value == 0xFFFFFFFF);
            Canvas.InvalidateVisual();
        }
        finally { _syncPaintColor = false; }
        if (remember) RememberPaintColor(value);
    }

    private void RememberPaintColor(uint value)
    {
        if (value is 0xFF000000 or 0xFFFFFFFF) return;
        _recentPaintColors.Remove(value);
        _recentPaintColors.Insert(0, value);
        if (_recentPaintColors.Count > 5) _recentPaintColors.RemoveAt(5);
        PaintRecentRow.IsVisible = true;
        PaintRecentColors.Children.Clear();
        foreach (var color in _recentPaintColors)
        {
            var hex = $"#{color & 0xFFFFFF:X6}";
            var button = new Button
            {
                Classes = { "icon" },
                Content = new Border
                {
                    Width = 16, Height = 16, CornerRadius = new CornerRadius(3),
                    Background = new SolidColorBrush(Color.FromUInt32(color)),
                    BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1),
                }
            };
            ToolTip.SetTip(button, hex);
            AutomationProperties.SetName(button, $"สีล่าสุด {hex}");
            button.Click += (_, _) => SetPaintColor(color, remember: false);
            PaintRecentColors.Children.Add(button);
        }
    }

    private void PaintSettingsChanged(object? sender, NumericUpDownValueChangedEventArgs e) => UpdatePaintSettings();

    private void PaintSamplingChanged(object? sender, RoutedEventArgs e) => UpdatePaintSettings();

    private void UpdatePaintSettings()
    {
        if (!_paintReady) return;
        if (PaintSizeInput.Value is { } size) Canvas.PaintSize = (double)size;
        if (PaintHardnessInput.Value is { } hardness) Canvas.PaintHardness = (double)hardness / 100;
        if (PaintOpacityInput.Value is { } opacity) Canvas.PaintOpacity = (double)opacity / 100;
        Canvas.AveragePaintSample = PaintAverageCheck.IsChecked == true;
        Canvas.InvalidateVisual();
    }
}

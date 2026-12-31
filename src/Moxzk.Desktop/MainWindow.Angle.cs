using Avalonia.Input;
using Avalonia.Interactivity;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private TextObject? _angleStart;
    private bool _syncAngle;

    private void InitializeAngleControls()
    {
        Canvas.RotationPreviewChanged += SyncAngle;
        AngleSlider.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(AngleSlider).Properties.IsLeftButtonPressed) return;
            Document.EndEdit();
            _angleStart = Document.SelectedText;
        }, RoutingStrategies.Tunnel);
        AngleSlider.AddHandler(PointerReleasedEvent, (_, _) =>
        {
            var preview = Canvas.AnglePreview;
            var original = _angleStart;
            CancelAnglePreview();
            if (preview != null && original == Document.SelectedText) Document.UpdateText(preview);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        GeometryButton.Flyout!.Closed += (_, _) => CancelAnglePreview();
        AngleSlider.ValueChanged += (_, e) => ChangeAngle(Math.Round(e.NewValue, 1));
        AngleInput.ValueChanged += (_, e) => { if (e.NewValue is { } value) ChangeAngle((double)value); };
    }

    private void SyncAngle(TextObject? text)
    {
        if (_angleStart != null && _angleStart != text) CancelAnglePreview();
        if (_angleStart != null) return;
        var suggestion = Detection.LineAngle.Suggest(Document.SourceOfSelection);
        DetectedAngleButton.IsVisible = suggestion != null;
        DetectedAngleButton.Content = $"ใช้มุมที่ตรวจพบ {suggestion:0.#}°";
        _syncAngle = true;
        AngleInput.Value = (decimal)(text?.Angle ?? 0);
        AngleSlider.Value = text?.Angle ?? 0;
        _syncAngle = false;
    }

    private void ChangeAngle(double degrees)
    {
        if (_syncAngle || _refreshing || Document.HasMultipleTexts || Document.SelectedRegion != null ||
            Document.SelectedText is not { } text || !double.IsFinite(degrees)) return;
        var rotated = text with { Angle = LetteringAngle.Normalize(degrees) };
        if (_angleStart == null)
        {
            Document.BeginEdit();
            Document.UpdateText(rotated);
            return;
        }
        Canvas.AnglePreview = rotated;
        _syncAngle = true;
        AngleInput.Value = (decimal)degrees;
        _syncAngle = false;
        Canvas.InvalidateVisual();
    }

    private void CancelAnglePreview()
    {
        _angleStart = null;
        Canvas.AnglePreview = null;
        Canvas.InvalidateVisual();
        SyncAngle(Document.SelectedText);
    }

    private void DetectedAngleClicked(object? sender, RoutedEventArgs e)
    {
        Document.EndEdit();
        if (Document.SelectedText is not { } text || Document.SelectedPage is not { } page ||
            Detection.LineAngle.Suggest(Document.SourceOfSelection) is not { } angle) return;
        var candidate = text with { Angle = angle };
        if (TextFitting.FontSizeToFit(page, candidate) is not { } size)
        {
            StatusText.Text = "มุมนี้ทำให้ข้อความล้น · ขยายกรอบหรือย้ายให้ห่างจากขอบหน้า";
            return;
        }
        Document.UpdateText(candidate with { FontSize = size });
    }

    private void ResetAngleClicked(object? sender, RoutedEventArgs e)
    {
        Document.EndEdit();
        if (Document.SelectedText is { } text) Document.UpdateText(text with { Angle = 0 });
    }
}

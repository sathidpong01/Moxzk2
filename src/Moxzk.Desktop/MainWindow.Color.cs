using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private enum ColorTarget { Brush, Fill, Outline }

    private sealed record ColorSelection(Guid DocumentId, Guid PageId, HashSet<Guid> Ids, uint[] Colors)
    {
        public bool Matches(ColorSelection current) => DocumentId == current.DocumentId && PageId == current.PageId &&
            Ids.SetEquals(current.Ids) && Colors.AsSpan().SequenceEqual(current.Colors);
    }

    private readonly Dictionary<Button, (SolidColorBrush Brush, TextBlock Mixed, string Name)> _colorButtons = [];
    private Button? _colorAnchor;
    private ColorTarget _colorTarget;
    private ColorSelection? _colorSelection;
    private uint? _pendingColor;
    private bool _samplingFromPopup;
    private bool _committingColor;

    private void InitializeColorPicker()
    {
        AddColorButton(PaintColorButton, null, "สีแปรง");
        AddColorButton(TextColorButton, "IconOutline", "สีตัวอักษร", filledIcon: true);
        AddColorButton(FloatingTextColorButton, "IconOutline", "สีตัวอักษร", filledIcon: true);
        AddColorButton(OutlineColorButton, "IconOutline", "สีเส้นขอบ");
        AddColorButton(FloatingOutlineColorButton, "IconOutline", "สีเส้นขอบ");

        ColorPicker.PreviewChanged += PreviewColor;
        ColorPicker.CommitRequested += CommitColor;
        ColorPicker.CancelRequested += EscapeColorPicker;
        ColorPicker.SamplingRequested += StartPopupSampling;
        ColorPicker.AverageSampleChanged += enabled => Canvas.AveragePaintSample = enabled;
        SharedColorPopup.Opened += (_, _) => ColorPicker.FocusPicker();
        SharedColorPopup.Closed += (_, _) =>
        {
            if (_samplingFromPopup || _colorAnchor is not { } anchor) return;
            CommitColor();
            CancelColorPicker();
            if (anchor.IsVisible) anchor.Focus();
        };
        SetSwatch(PaintColorButton, Canvas.PaintColor);
    }

    private void AddColorButton(Button button, string? iconKey, string name, bool filledIcon = false)
    {
        button.Width = double.NaN;
        var brush = new SolidColorBrush();
        var mixed = new TextBlock
        {
            Text = "–", FontSize = 12, IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 4,
            Children =
            {
                new Border { Classes = { "color-swatch" }, Background = brush, Child = mixed },
                new EditorIcon { Data = (Geometry)this.FindResource("IconChevronDown")!, Width = 12, Height = 12 }
            }
        };
        if (filledIcon)
            content.Children.Insert(0, new TextBlock { Text = "A", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        else if (iconKey is not null)
            content.Children.Insert(0, new EditorIcon { Data = (Geometry)this.FindResource(iconKey)!, Width = 16, Height = 16 });
        button.Content = content;
        _colorButtons.Add(button, (brush, mixed, name));
    }

    private void SetSwatch(Button button, uint? value, bool mixed = false, bool preview = false)
    {
        if (!_colorButtons.TryGetValue(button, out var view)) return;
        var color = value is { } tint ? Color.FromUInt32(tint) : Colors.Transparent;
        if (view.Brush.Color != color) view.Brush.Color = color;
        view.Mixed.IsVisible = mixed;
        if (preview) return;
        var label = mixed ? $"{view.Name} · หลายค่า" : view.Name;
        AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, value is { } rgb ? $"{label} · #{rgb & 0xFFFFFF:X6}" : label);
    }

    private void RefreshTypographyColors(TextObject[] texts)
    {
        Update(ColorTarget.Fill, TextColorButton, FloatingTextColorButton);
        Update(ColorTarget.Outline, OutlineColorButton, FloatingOutlineColorButton);
        return;

        void Update(ColorTarget target, Button inspector, Button floating)
        {
            var selected = texts.FirstOrDefault();
            uint? color = selected is null ? null : ReadColor(target, selected);
            var mixed = color is { } first && texts.Any(text => ReadColor(target, text) != first);
            if (_colorAnchor is not null && _colorTarget == target && _pendingColor is { } rgb && color is { } original)
            {
                color = TypographyChange.WithRgb(original, rgb);
                mixed = false;
            }
            SetSwatch(inspector, mixed ? null : color, mixed);
            SetSwatch(floating, mixed ? null : color, mixed);
        }
    }

    private static uint ReadColor(ColorTarget target, TextObject text) =>
        target == ColorTarget.Outline ? text.OutlineColor : text.Color;

    private ColorSelection? CaptureColorSelection(ColorTarget target)
    {
        if (Document.SelectedPageId is not { } pageId) return null;
        if (target == ColorTarget.Brush) return new(Document.DocumentId, pageId, [], [Canvas.PaintColor]);
        var texts = Document.SelectedTexts.OrderBy(text => text.Id).ToArray();
        return texts.Length == 0 ? null : new(Document.DocumentId, pageId, texts.Select(text => text.Id).ToHashSet(),
            texts.Select(text => ReadColor(target, text)).ToArray());
    }

    private bool ColorSelectionMatches() => _colorSelection is { } saved &&
        CaptureColorSelection(_colorTarget) is { } current && saved.Matches(current);

    private void ColorPickerClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } anchor || !Enum.TryParse<ColorTarget>(tag, out var target)) return;
        var wasOpen = _colorAnchor == anchor && SharedColorPopup.IsOpen;
        FinishColorPicker();
        if (wasOpen || CaptureColorSelection(target) is not { } selection) return;
        Document.EndEdit();
        _colorTarget = target;
        _colorSelection = selection;
        _colorAnchor = anchor;
        var color = target == ColorTarget.Brush ? Canvas.PaintColor : ReadColor(target, Document.SelectedText!);
        ColorPicker.SetColor(color, selection.Colors.Any(value => value != color));
        ColorPicker.SetAverage(Canvas.AveragePaintSample);
        ColorPicker.ShowBrushSample(target == ColorTarget.Brush);
        SharedColorPopup.PlacementTarget = anchor;
        SharedColorPopup.OverlayInputPassThroughElement = target == ColorTarget.Brush ? anchor : anchor.Parent as IInputElement;
        SharedColorPopup.IsOpen = true;
    }

    private void PreviewColor(uint? color)
    {
        if (_colorAnchor is null || _committingColor || _samplingFromPopup || _pendingColor == color) return;
        _pendingColor = color;
        if (_colorTarget == ColorTarget.Brush)
        {
            Canvas.PaintColorPreview = color;
            Canvas.InvalidateVisual();
            SetSwatch(PaintColorButton, color ?? Canvas.PaintColor, preview: color is not null);
        }
        else
        {
            Canvas.SetLetteringColorPreview(color is null ? null : _colorSelection?.Ids, color.GetValueOrDefault(),
                _colorTarget == ColorTarget.Outline);
            if (color is { } rgb && _colorSelection is { } selection)
            {
                var fill = _colorTarget == ColorTarget.Fill;
                var chosen = TypographyChange.WithRgb(selection.Colors[0], rgb);
                SetSwatch(fill ? TextColorButton : OutlineColorButton, chosen, preview: true);
                SetSwatch(fill ? FloatingTextColorButton : FloatingOutlineColorButton, chosen, preview: true);
            }
            else RefreshTypographyColors(Document.SelectedTexts.ToArray());
        }
    }

    private void CommitColor()
    {
        if (_committingColor || _pendingColor is not { } color) return;
        if (!ColorSelectionMatches())
        {
            CancelColorPicker();
            return;
        }
        _committingColor = true;
        try
        {
            ClearColorPreview();
            if (_colorTarget == ColorTarget.Brush)
            {
                if (Canvas.PaintColor != color) SetBrushColor(color);
            }
            else
            {
                Document.EndEdit();
                var change = _colorTarget == ColorTarget.Fill
                    ? new TypographyChange(Color: color, PreserveColorAlpha: true)
                    : new TypographyChange(OutlineColor: color, PreserveColorAlpha: true);
                if (Document.UpdateTypography(change) != 0) ColorPicker.Remember(color);
            }
            _colorSelection = CaptureColorSelection(_colorTarget);
            RefreshTypographyColors(Document.SelectedTexts.ToArray());
        }
        finally { _committingColor = false; }
    }

    private void ClearColorPreview()
    {
        _pendingColor = null;
        Canvas.SetLetteringColorPreview(null);
        if (Canvas.PaintColorPreview is null) return;
        Canvas.PaintColorPreview = null;
        Canvas.InvalidateVisual();
        SetSwatch(PaintColorButton, Canvas.PaintColor);
    }

    private void ValidateColorPicker()
    {
        if (_colorAnchor is not null && !_committingColor && !ColorSelectionMatches()) CancelColorPicker();
    }

    private void FinishColorPicker()
    {
        CommitColor();
        CancelColorPicker();
    }

    private void EscapeColorPicker()
    {
        var anchor = _colorAnchor;
        CancelColorPicker();
        if (anchor is { IsVisible: true }) anchor.Focus();
    }

    private void CancelColorPicker()
    {
        if (_colorAnchor is null) return;
        _colorAnchor = null;
        _colorSelection = null;
        _samplingFromPopup = false;
        ClearColorPreview();
        ColorPicker.ResetGesture();
        Canvas.SetPopupColorSampling(null);
        SharedColorPopup.IsOpen = false;
        SharedColorPopup.PlacementTarget = null;
        SharedColorPopup.OverlayInputPassThroughElement = null;
        RefreshTypographyColors(Document.SelectedTexts.ToArray());
    }

    private void StartPopupSampling()
    {
        CommitColor();
        if (_colorAnchor is not { } anchor) return;
        _samplingFromPopup = true;
        SharedColorPopup.IsOpen = false;
        Canvas.SetPopupColorSampling(picked =>
        {
            if (_colorAnchor != anchor || !ColorSelectionMatches())
            {
                CancelColorPicker();
                return;
            }
            _samplingFromPopup = false;
            if (picked is { } color)
            {
                ColorPicker.SetColor(color);
                PreviewColor(color);
                CommitColor();
            }
            if (_colorAnchor is not null) SharedColorPopup.IsOpen = true;
        });
    }
}

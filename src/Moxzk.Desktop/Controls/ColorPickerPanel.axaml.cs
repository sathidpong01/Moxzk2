using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace Moxzk.Desktop.Controls;

public sealed partial class ColorPickerPanel : UserControl
{
    private readonly List<uint> _recent = [];
    private readonly SolidColorBrush _brushSample = new();
    private IPointer? _pointer;
    private bool _syncing;
    private uint _color;

    internal event Action<uint?>? PreviewChanged;
    internal event Action? CommitRequested;
    internal event Action? CancelRequested;
    internal event Action? SamplingRequested;
    internal event Action<bool>? AverageSampleChanged;

    public ColorPickerPanel()
    {
        InitializeComponent();
        BrushSample.Background = _brushSample;
        Spectrum.TemplateApplied += (_, e) =>
        {
            // Keep the editable HEX as the color readout while the native selector has focus.
            if (e.NameScope.Find<Panel>("PART_SelectionEllipsePanel") is { } marker)
                ToolTip.AddToolTipOpeningHandler(marker, (_, opening) => opening.Cancel = true);
        };
        Spectrum.PropertyChanged += (_, change) =>
        {
            if (change.Property == ColorSpectrum.HsvColorProperty) UpdateFromSpectrum(Spectrum.HsvColor, Spectrum);
        };
        Hue.PropertyChanged += (_, change) =>
        {
            if (change.Property == ColorSlider.HsvColorProperty) UpdateFromSpectrum(Hue.HsvColor, Hue);
        };
        foreach (var control in new Control[] { Spectrum, Hue, Red, Green, Blue })
        {
            control.AddHandler(PointerPressedEvent, BeginPointerEdit, RoutingStrategies.Tunnel);
            control.AddHandler(PointerReleasedEvent, EndPointerEdit, RoutingStrategies.Bubble, handledEventsToo: true);
            control.AddHandler(PointerCaptureLostEvent, CaptureLost, RoutingStrategies.Direct, handledEventsToo: true);
        }
        foreach (var channel in new[] { Red, Green, Blue })
            channel.AddHandler(LostFocusEvent, (_, _) => CommitKeyboardEdit(), RoutingStrategies.Bubble);
        AddHandler(KeyDownEvent, HandleKey, RoutingStrategies.Tunnel);
        RebuildPalette();
    }

    internal void SetColor(uint value, bool mixed = false)
    {
        var color = Color.FromUInt32(value | 0xFF000000);
        SetInputs(new HsvColor(color), color);
        HexInput.PlaceholderText = mixed ? "หลายค่า" : "#RRGGBB";
        if (mixed) WithoutEvents(() => HexInput.Text = "");
    }

    internal void SetAverage(bool value) => WithoutEvents(() => AverageSample.IsChecked = value);
    internal void ShowBrushSample(bool show) => BrushSample.IsVisible = show;
    internal void ResetGesture() => _pointer = null;
    internal void FocusPicker() => HexInput.Focus();

    internal void Remember(uint value)
    {
        value |= 0xFF000000;
        if (value is 0xFF000000 or 0xFFFFFFFF || _recent.Count != 0 && _recent[0] == value) return;
        _recent.Remove(value);
        _recent.Insert(0, value);
        if (_recent.Count > 5) _recent.RemoveAt(5);
        var restorePaletteFocus = Palette.IsKeyboardFocusWithin;
        RebuildPalette();
        if (restorePaletteFocus) Palette.Children[2].Focus();
    }

    private void RebuildPalette()
    {
        Palette.Children.Clear();
        AddSwatch(0xFF000000, "สีดำ");
        AddSwatch(0xFFFFFFFF, "สีขาว");
        foreach (var recent in _recent) AddSwatch(recent, $"สีล่าสุด {FormatHex(recent)}");
    }

    private void AddSwatch(uint value, string name)
    {
        var button = new Button
        {
            Classes = { "icon" },
            Content = new Border { Classes = { "color-swatch" }, Background = new SolidColorBrush(Color.FromUInt32(value)) }
        };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        button.Click += (_, _) =>
        {
            SetColor(value);
            PreviewChanged?.Invoke(_color);
            CommitRequested?.Invoke();
        };
        Palette.Children.Add(button);
    }

    private void UpdateFromSpectrum(HsvColor hsv, Control sender)
    {
        if (_syncing) return;
        SetInputs(hsv, hsv.ToRgb(), sender);
        PreviewChanged?.Invoke(_color);
        if (_pointer is null) CommitRequested?.Invoke();
    }

    private void SetInputs(HsvColor hsv, Color color, Control? source = null)
    {
        _color = color.ToUInt32();
        if (_brushSample.Color != color) _brushSample.Color = color;
        WithoutEvents(() =>
        {
            if (source != Spectrum) Spectrum.HsvColor = hsv;
            if (source != Hue) Hue.HsvColor = hsv;
            if (source != HexInput) HexInput.Text = FormatHex(_color);
            if (source != Red) Red.Value = color.R;
            if (source != Green) Green.Value = color.G;
            if (source != Blue) Blue.Value = color.B;
        });
    }

    private static string FormatHex(uint color) => $"#{color & 0xFFFFFF:X6}";

    private void HexChanging(object? sender, TextChangingEventArgs e)
    {
        if (_syncing) return;
        var text = HexInput.Text?.Trim().TrimStart('#');
        if (text?.Length != 6 || !uint.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            PreviewChanged?.Invoke(null);
            return;
        }
        var color = Color.FromUInt32(rgb | 0xFF000000);
        SetInputs(new HsvColor(color), color, HexInput);
        PreviewChanged?.Invoke(_color);
    }

    private void HexLostFocus(object? sender, FocusChangedEventArgs e) => CommitKeyboardEdit();

    private void CommitKeyboardEdit()
    {
        if (_pointer is null) CommitRequested?.Invoke();
    }

    private void RgbChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_syncing || Red.Value is not { } red || Green.Value is not { } green || Blue.Value is not { } blue) return;
        var color = Color.FromRgb((byte)red, (byte)green, (byte)blue);
        SetInputs(new HsvColor(color), color, sender as Control);
        PreviewChanged?.Invoke(_color);
        if (_pointer is null && sender is Control { IsKeyboardFocusWithin: false }) CommitRequested?.Invoke();
    }

    private void PickClicked(object? sender, RoutedEventArgs e) => SamplingRequested?.Invoke();
    private void AverageChanged(object? sender, RoutedEventArgs e)
    {
        if (!_syncing) AverageSampleChanged?.Invoke(AverageSample.IsChecked == true);
    }

    private void BeginPointerEdit(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        CommitRequested?.Invoke();
        _pointer = e.Pointer;
    }

    private void EndPointerEdit(object? sender, PointerReleasedEventArgs e)
    {
        if (_pointer != e.Pointer) return;
        _pointer = null;
        CommitRequested?.Invoke();
    }

    private void CaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_pointer != e.Pointer) return;
            _pointer = null;
            CancelRequested?.Invoke();
        });
    }

    private void HandleKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            CancelRequested?.Invoke();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && HexInput.IsKeyboardFocusWithin)
        {
            CommitRequested?.Invoke();
            e.Handled = true;
        }
    }

    private void WithoutEvents(Action update)
    {
        _syncing = true;
        try { update(); }
        finally { _syncing = false; }
    }
}

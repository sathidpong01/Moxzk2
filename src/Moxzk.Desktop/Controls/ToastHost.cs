using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Moxzk.Desktop.Controls;

internal enum ToastKind { Success, Information, Stopped, Warning, Error }

internal sealed record ToastMessage(ToastKind Kind, string Title, string? Summary = null, string? Details = null,
    TimeSpan? Lifetime = null);

public sealed class ToastHost : StackPanel
{
    private const int HistoryLimit = 32;
    private const int VisibleLimit = 2;
    private readonly List<ToastMessage> _history = [];
    private readonly List<ToastMessage> _pending = [];
    private readonly DispatcherTimer _timer;
    private bool _suspended;
    private long _lastTick;

    public bool Compact { get; set; }

    public ToastHost()
    {
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Bottom;
        MaxWidth = 560;
        Spacing = 8;
        IsVisible = false;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += (_, _) => Tick();
        DetachedFromVisualTree += (_, _) => _timer.Stop();
        AttachedToVisualTree += (_, _) => Fill();
    }

    internal IReadOnlyList<ToastMessage> History => _history;

    internal void Publish(ToastMessage message)
    {
        if (message.Kind is ToastKind.Warning or ToastKind.Error &&
            (_pending.Contains(message) || Children.OfType<ToastCard>().Any(card => card.Message == message)))
            return;
        _history.Insert(0, message);
        if (_history.Count > HistoryLimit) _history.RemoveAt(HistoryLimit);
        _pending.Add(message);
        if (_pending.Count > HistoryLimit)
        {
            var ordinary = _pending.FindIndex(m => m.Kind is not (ToastKind.Warning or ToastKind.Error));
            _pending.RemoveAt(ordinary >= 0 ? ordinary : 0);
        }
        Fill();
    }

    internal void Suspend(bool suspended)
    {
        if (_suspended == suspended) return;
        _suspended = suspended;
        Fill();
    }

    internal void ClearVisible()
    {
        _pending.Clear();
        Children.Clear();
        Fill();
    }

    private void Fill()
    {
        if (!_suspended)
        {
            while (_pending.Count > 0 && Children.Count < (Compact ? 1 : VisibleLimit))
            {
                var urgent = _pending.FindIndex(m => m.Kind is ToastKind.Warning or ToastKind.Error);
                var index = Math.Max(urgent, 0);
                var card = new ToastCard(_pending[index], Compact);
                _pending.RemoveAt(index);
                card.CloseButton.Click += (_, _) => BeginClose(card);
                if (!Compact)
                    card.DetailsButton.Click += (_, _) =>
                    {
                        if (!card.Expanded)
                            foreach (var other in Children.OfType<ToastCard>()) other.Expanded = false;
                        card.Expanded = !card.Expanded;
                    };
                Children.Add(card);
                card.Enter();
            }
        }
        IsVisible = !_suspended && Children.Count > 0;
        if (IsVisible && !_timer.IsEnabled) { _lastTick = Stopwatch.GetTimestamp(); _timer.Start(); }
        else if (!IsVisible) _timer.Stop();
    }

    private void Tick()
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(_lastTick, now);
        _lastTick = now;
        foreach (var card in Children.OfType<ToastCard>().ToArray())
        {
            if (card.ClosingAt is { } closing)
            {
                if (Stopwatch.GetElapsedTime(closing, now) >= ToastCard.ExitDuration) Children.Remove(card);
                continue;
            }
            if (card.Remaining <= TimeSpan.Zero || card.IsPointerOver || card.IsKeyboardFocusWithin || card.Expanded || card.DetailsButton.Flyout?.IsOpen == true) continue;
            card.Remaining -= elapsed;
            if (card.Remaining <= TimeSpan.Zero) BeginClose(card);
        }
        Fill();
    }

    private void BeginClose(ToastCard card)
    {
        if (card.ClosingAt is not null) return;
        if (ClientAreaAnimation.Enabled) card.Exit();
        else { Children.Remove(card); Fill(); }
    }

    internal void AttachHistory(Button button)
    {
        var rows = new StackPanel { Spacing = 8, MaxWidth = 450 };
        var flyout = new Flyout
        {
            Placement = PlacementMode.TopEdgeAlignedRight,
            Content = new ScrollViewer { Content = rows, MaxHeight = 360, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled }
        };
        button.Flyout = flyout;
        flyout.Opening += (_, _) =>
        {
            rows.Children.Clear();
            if (_history.Count == 0)
                rows.Children.Add(new TextBlock { Text = "ยังไม่มีการแจ้งเตือน" });
            foreach (var message in _history)
            {
                var card = new ToastCard(message);
                card.CloseButton.IsVisible = false;
                card.DetailsButton.Click += (_, _) =>
                {
                    if (!card.Expanded)
                        foreach (var other in rows.Children.OfType<ToastCard>()) other.Expanded = false;
                    card.Expanded = !card.Expanded;
                };
                rows.Children.Add(card);
            }
        };
    }
}

internal sealed class ToastCard : Border
{
    internal static readonly TimeSpan ExitDuration = TimeSpan.FromMilliseconds(100);
    private readonly TranslateTransform _offset = new();
    private readonly ScrollViewer _details;
    private readonly TextBlock _title;
    private readonly int _enterMilliseconds;
    private readonly int _rise;

    internal ToastMessage Message { get; }
    internal Button DetailsButton { get; }
    internal Button CloseButton { get; }
    internal TimeSpan Remaining { get; set; }
    internal long? ClosingAt { get; private set; }
    internal bool Expanded
    {
        get => _details.IsVisible;
        set
        {
            _details.IsVisible = value && DetailsButton.IsVisible;
            AutomationProperties.SetName(DetailsButton, _details.IsVisible
                ? "ซ่อนรายละเอียด" : "ดูรายละเอียด");
        }
    }

    internal ToastCard(ToastMessage message, bool compact = false)
    {
        Message = message;
        var (fill, ink, iconKey, enter, rise, seconds) = message.Kind switch
        {
            ToastKind.Success => (0xff087447u, 0xfff3fff8u, "IconToastSuccess", 160, 6, 4),
            ToastKind.Information => (0xff1556c0u, 0xfff4f8ffu, "IconToastInfo", 140, 0, 5),
            ToastKind.Stopped => (0xff49556au, 0xfff3f6fdu, "IconToastStop", 140, 0, 4),
            ToastKind.Warning => (0xffffc247u, 0xff2b1a00u, "IconToastWarning", 180, 4, 0),
            _ => (0xffba233cu, 0xfffff5f6u, "IconToastError", 120, 0, 0)
        };
        _enterMilliseconds = enter;
        _rise = compact ? 0 : rise;
        Remaining = message.Lifetime ?? TimeSpan.FromSeconds(compact && seconds == 0 ? 10 : seconds);
        var background = new SolidColorBrush(Color.FromUInt32(fill));
        var foreground = new SolidColorBrush(Color.FromUInt32(ink));
        Background = background;
        CornerRadius = new CornerRadius(compact ? 5 : 9);
        Padding = compact ? new Thickness(10, 4) : new Thickness(14);
        if (compact) BoxShadow = BoxShadows.Parse("0 4 12 0 #66000000");
        HorizontalAlignment = HorizontalAlignment.Right;
        RenderTransform = _offset;

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto,Auto") };
        var glyph = Icon(iconKey, foreground);
        glyph.Margin = compact ? new Thickness(0, 0, 6, 0) : new Thickness(0, 3, 10, 0);
        if (compact) glyph.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(glyph);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _title = new TextBlock { Text = message.Title, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold, Foreground = foreground };
        if (compact)
        {
            _title.TextWrapping = TextWrapping.NoWrap;
            _title.TextTrimming = TextTrimming.CharacterEllipsis;
            ToolTip.SetTip(_title, string.IsNullOrWhiteSpace(message.Summary) ? message.Title : $"{message.Title}\n{message.Summary}");
        }
        AutomationProperties.SetLiveSetting(_title, message.Kind == ToastKind.Error ? AutomationLiveSetting.Assertive : AutomationLiveSetting.Polite);
        text.Children.Add(_title);
        if (!compact && !string.IsNullOrWhiteSpace(message.Summary))
            text.Children.Add(new TextBlock { Text = message.Summary, TextWrapping = TextWrapping.Wrap, Foreground = foreground });
        Grid.SetColumn(text, 1);
        header.Children.Add(text);
        DetailsButton = new Button
        {
            Content = "ดูรายละเอียด", IsVisible = !string.IsNullOrWhiteSpace(message.Details), Margin = new Thickness(10, 0, 0, 0),
            Background = foreground, Foreground = background, Padding = new Thickness(9, 4),
            VerticalAlignment = VerticalAlignment.Top, Classes = { "toastAction" }
        };
        Grid.SetColumn(DetailsButton, 2);
        header.Children.Add(DetailsButton);
        CloseButton = new Button
        {
            Content = Icon("IconClose", foreground), Background = Brushes.Transparent, Foreground = foreground,
            Width = 28, Height = 28, Padding = new Thickness(4), Margin = new Thickness(6, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Top, Classes = { "toastClose" }
        };
        AutomationProperties.SetName(CloseButton, "ปิดการแจ้งเตือน");
        ToolTip.SetTip(CloseButton, AutomationProperties.GetName(CloseButton));
        Grid.SetColumn(CloseButton, 3);
        header.Children.Add(CloseButton);
        _details = new ScrollViewer
        {
            Margin = new Thickness(28, 8, 0, 0), MaxHeight = 112,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new SelectableTextBlock { Text = message.Details, TextWrapping = TextWrapping.Wrap, Foreground = foreground }
        };
        Expanded = false;
        if (compact)
        {
            DetailsButton.Height = DetailsButton.MinHeight = CloseButton.Height = CloseButton.MinHeight = 24;
            DetailsButton.Padding = new Thickness(7, 1);
            CloseButton.Width = 24;
            if (DetailsButton.IsVisible)
                DetailsButton.Flyout = new Flyout
                {
                    Placement = PlacementMode.BottomEdgeAlignedRight,
                    Content = new ScrollViewer
                    {
                        MaxWidth = 440, MaxHeight = 220,
                        Content = new SelectableTextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(message.Summary) ? message.Details : $"{message.Summary}\n\n{message.Details}",
                            TextWrapping = TextWrapping.Wrap
                        }
                    }
                };
        }
        Child = compact ? header : new ToastLayout { Children = { header, _details } };
    }

    private static EditorIcon Icon(string key, IBrush foreground) => new()
    {
        Data = (Geometry?)Application.Current?.FindResource(key), Foreground = foreground,
        Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Top
    };

    internal void Enter()
    {
        if (!ClientAreaAnimation.Enabled) return;
        Opacity = 0;
        _offset.Y = _rise;
        Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(_enterMilliseconds) }];
        _offset.Transitions = [new DoubleTransition
        {
            Property = TranslateTransform.YProperty, Duration = TimeSpan.FromMilliseconds(_enterMilliseconds), Easing = new CubicEaseOut()
        }];
        DispatcherTimer.RunOnce(() =>
        {
            if (Parent is not ToastHost || ClosingAt is not null) return;
            Opacity = 1;
            _offset.Y = 0;
        }, TimeSpan.FromMilliseconds(16));
    }

    internal void Exit()
    {
        ClosingAt = Stopwatch.GetTimestamp();
        IsHitTestVisible = false;
        Transitions = [new DoubleTransition { Property = OpacityProperty, Duration = ExitDuration }];
        Opacity = 0;
    }

    // Detail text takes its width from the measured header and only contributes height.
    private sealed class ToastLayout : Panel
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            var header = Children[0];
            var detail = Children[1];
            header.Measure(availableSize);
            var width = Math.Min(header.DesiredSize.Width, availableSize.Width);
            detail.Measure(new Size(width, Math.Max(0, availableSize.Height - header.DesiredSize.Height)));
            return new Size(width, header.DesiredSize.Height + detail.DesiredSize.Height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            var headerHeight = Math.Min(Children[0].DesiredSize.Height, finalSize.Height);
            Children[0].Arrange(new Rect(0, 0, finalSize.Width, headerHeight));
            Children[1].Arrange(new Rect(0, headerHeight, finalSize.Width, finalSize.Height - headerHeight));
            return finalSize;
        }
    }
}

internal static class ClientAreaAnimation
{
    private const uint GetClientAreaAnimation = 0x1042;
    internal static bool Enabled => OperatingSystem.IsWindows() &&
        SystemParametersInfo(GetClientAreaAnimation, 0, out var enabled, 0) && enabled != 0;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, out int result, uint flags);
}

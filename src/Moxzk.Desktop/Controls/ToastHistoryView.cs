using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Moxzk.Desktop.Controls;

internal sealed class ToastHistoryView : Grid
{
    private readonly StackPanel _rows = new() { Spacing = 8 };
    private readonly ScrollViewer _scroll = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private readonly Button _back = new()
    {
        Content = "‹ กลับไปที่การแจ้งเตือน",
        HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new Thickness(0, 0, 0, 6),
        Classes = { "Small" },
        IsVisible = false
    };
    private ToastCard? _returnTo;
    private Vector _historyOffset;

    internal ToastHistoryView()
    {
        RowDefinitions = new("Auto,*");
        AutomationProperties.SetName(this, "ประวัติแจ้งเตือน");
        AutomationProperties.SetName(_back, "กลับไปที่การแจ้งเตือน");
        _back.Click += (_, _) => ReturnToHistory();
        AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.Key != Key.Escape || _returnTo is null) return;
            ReturnToHistory();
            args.Handled = true;
        }, RoutingStrategies.Tunnel);
        SetRow(_scroll, 1);
        Children.Add(_back);
        Children.Add(_scroll);
    }

    internal void Open(IReadOnlyList<ToastMessage> messages, Size? available)
    {
        Width = Math.Clamp((available?.Width ?? 400) - 40, 180, 360);
        MaxHeight = Math.Clamp((available?.Height ?? 440) - 72, 140, 360);
        _back.IsVisible = false;
        _returnTo = null;
        _rows.Children.Clear();
        if (messages.Count == 0)
            _rows.Children.Add(new TextBlock { Text = "ยังไม่มีการแจ้งเตือน", Classes = { "Tertiary" } });
        foreach (var message in messages)
        {
            var row = new ToastCard(message, history: true);
            row.DetailsButton.Click += (_, _) => ShowDetails(row);
            _rows.Children.Add(row);
        }
        _scroll.Content = _rows;
        _scroll.ScrollToHome();
    }

    private void ShowDetails(ToastCard row)
    {
        _historyOffset = _scroll.Offset;
        _returnTo = row;
        _back.IsVisible = true;
        _scroll.Content = new StackPanel
        {
            Spacing = 8,
            Margin = new Thickness(8, 4, 8, 8),
            Children =
            {
                new TextBlock { Text = row.Message.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap },
                new SelectableTextBlock { Text = ToastCard.DetailText(row.Message), TextWrapping = TextWrapping.Wrap }
            }
        };
        _scroll.ScrollToHome();
        _back.Focus();
    }

    private void ReturnToHistory()
    {
        if (_returnTo is not { } row) return;
        _returnTo = null;
        _back.IsVisible = false;
        _scroll.Content = _rows;
        var offset = _historyOffset;
        Dispatcher.UIThread.Post(() =>
        {
            if (_returnTo is not null || TopLevel.GetTopLevel(this) is null || !_rows.Children.Contains(row)) return;
            _scroll.Offset = offset;
            row.DetailsButton.Focus();
        }, DispatcherPriority.Loaded);
    }
}

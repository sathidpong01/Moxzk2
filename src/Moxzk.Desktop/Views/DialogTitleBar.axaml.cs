using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Moxzk.Desktop.Views;

public sealed partial class DialogTitleBar : UserControl
{
    private Window? _window;

    public DialogTitleBar()
    {
        InitializeComponent();
        AttachedToVisualTree += (_, _) =>
        {
            _window = TopLevel.GetTopLevel(this) as Window;
            if (_window is null) return;
            _window.PropertyChanged += WindowPropertyChanged;
            RefreshMaximize();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            if (_window is not null) _window.PropertyChanged -= WindowPropertyChanged;
            _window = null;
        };
    }

    private void WindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty) RefreshMaximize();
    }

    private void RefreshMaximize()
    {
        var maximized = _window?.WindowState == WindowState.Maximized;
        var label = maximized ? "คืนขนาดหน้าต่าง" : "ขยายหน้าต่าง";
        var icon = maximized ? "IconWindowRestore" : "IconWindowMaximize";
        MaximizeDialogIcon.Data = (Geometry?)Application.Current?.FindResource(icon);
        ToolTip.SetTip(MaximizeDialog, label);
        AutomationProperties.SetName(MaximizeDialog, label);
    }

    private void MinimizeClicked(object? sender, RoutedEventArgs e)
    {
        if (_window is not null) _window.WindowState = WindowState.Minimized;
    }

    private void MaximizeClicked(object? sender, RoutedEventArgs e)
    {
        if (_window is not null)
            _window.WindowState = _window.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void CloseClicked(object? sender, RoutedEventArgs e) => _window?.Close();
}

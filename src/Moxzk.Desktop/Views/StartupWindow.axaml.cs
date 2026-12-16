using Avalonia.Controls;

namespace Moxzk.Desktop.Views;

public sealed partial class StartupWindow : Window
{
    public StartupWindow() => InitializeComponent();

    internal StartupWindow(string? path) : this()
    {
        if (path is not null) StartupMessage.Text = $"กำลังเปิด {Path.GetFileName(path)}…";
    }
}

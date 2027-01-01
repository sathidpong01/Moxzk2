using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Moxzk.Desktop.Views;

public sealed partial class DialogTitleBar : UserControl
{
    public DialogTitleBar() => InitializeComponent();

    private void CloseClicked(object? sender, RoutedEventArgs e) =>
        (TopLevel.GetTopLevel(this) as Window)?.Close();
}

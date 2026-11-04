using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace Moxzk.Desktop.Controls;

public sealed class EditorIcon : TemplatedControl
{
    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<EditorIcon, Geometry?>(nameof(Data));

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }
}

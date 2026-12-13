using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Moxzk.Desktop.Controls;

internal static class WorkspaceMotion
{
    private static readonly TimeSpan Hover = TimeSpan.FromMilliseconds(90);
    private static readonly TimeSpan Content = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan Panel = TimeSpan.FromMilliseconds(150);

    public static void PrepareButtons(Control root)
    {
        if (!ClientAreaAnimation.Enabled) return;
        foreach (var button in root.GetVisualDescendants().OfType<Button>())
        {
            if (button.Transitions is not null || button.Classes.Contains("window-caption")) continue;
            if (!button.Classes.Contains("icon") && !button.Classes.Contains("inspector-section") &&
                !button.Classes.Contains("start-action")) continue;
            button.Transitions = [new BrushTransition { Property = Button.BackgroundProperty, Duration = Hover }];
        }
    }

    // The host keeps its final layout and keyboard target throughout the transition.
    public static void Reveal(Control surface, double offsetX = 0, double offsetY = 0)
    {
        if (!surface.IsEffectivelyVisible || TopLevel.GetTopLevel(surface) is null) return;
        surface.Transitions = null;
        surface.Opacity = 1;
        if (!ClientAreaAnimation.Enabled)
        {
            if (surface.RenderTransform is TranslateTransform) surface.RenderTransform = null;
            return;
        }

        var slide = offsetX != 0 || offsetY != 0;
        var duration = slide ? Panel : Content;
        var easing = new CubicEaseOut();
        if (slide)
        {
            var translation = new TranslateTransform(offsetX, offsetY);
            surface.RenderTransform = translation;
            translation.Transitions =
            [
                new DoubleTransition { Property = TranslateTransform.XProperty, Duration = duration, Easing = easing },
                new DoubleTransition { Property = TranslateTransform.YProperty, Duration = duration, Easing = easing }
            ];
            translation.X = translation.Y = 0;
        }
        surface.Opacity = slide ? 0.76 : 0.84;
        surface.Transitions = [new DoubleTransition { Property = Visual.OpacityProperty, Duration = duration, Easing = easing }];
        surface.Opacity = 1;
    }

    public static void WatchContent(params Control[] surfaces)
    {
        foreach (var surface in surfaces)
            surface.PropertyChanged += (_, change) =>
            {
                if (change.Property == Visual.IsVisibleProperty && surface.IsVisible) Reveal(surface);
            };
    }

    public static void SetChevron(Control icon, bool expanded)
    {
        var angle = expanded ? 0 : -90;
        if (icon.RenderTransform is not RotateTransform rotation)
        {
            icon.RenderTransform = new RotateTransform(angle);
            return;
        }
        rotation.Transitions = ClientAreaAnimation.Enabled
            ? [new DoubleTransition { Property = RotateTransform.AngleProperty, Duration = Content, Easing = new CubicEaseOut() }]
            : null;
        rotation.Angle = angle;
    }
}

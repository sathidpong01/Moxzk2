using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;

namespace Moxzk.Desktop;

public sealed partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        UseSemiWorkspaceBrushes();
        ActualThemeVariantChanged += (_, _) => UseSemiWorkspaceBrushes();
    }

    private void UseSemiWorkspaceBrushes()
    {
        var variant = ActualThemeVariant;
        foreach (var (workspaceKey, semiKey) in new (string, string)[]
        {
            ("WorkspaceBrush", "SemiColorBackground0"),
            ("WorkbenchShellBrush", "SemiColorBackground1"),
            ("WorkbenchSeamBrush", "SemiColorBorder"),
            ("PanelBrush", "SemiColorBackground2"),
            ("DividerBrush", "SemiColorBorder"),
            ("TextPrimaryBrush", "SemiColorText0"),
            ("TextSecondaryBrush", "SemiColorText2"),
            ("AccentBrush", "SemiColorPrimary"),
            ("AccentSoftBrush", "SemiColorPrimaryLight"),
            ("WarningBrush", "SemiColorWarning"),
        })
        {
            if (!Styles.TryGetResource(semiKey, variant, out var brush) || brush is not IBrush)
                throw new InvalidOperationException($"Semi {variant} is missing {semiKey}.");
            Resources[workspaceKey] = brush;
        }
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow(Persistence.RecoverySession.DefaultRoot,
                Path.Combine(Path.GetDirectoryName(Persistence.RecoverySession.DefaultRoot)!, "workspace.json"));
            desktop.Exit += (_, _) =>
            {
                Ocr.LocalOcr.ReleaseResources();
                Detection.LocalDetection.ReleaseResources();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}

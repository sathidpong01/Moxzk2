using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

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
            _ = Task.Run(() => Persistence.WorkflowCache.SweepUnsavedAsync(
                Path.Combine(Path.GetDirectoryName(Persistence.RecoverySession.DefaultRoot)!, "workflows")));
            var path = StartupProject(desktop.Args);
            var splash = new Views.StartupWindow(path);
            desktop.MainWindow = splash;
            splash.Opened += (_, _) => splash.RequestAnimationFrame(_ =>
                Dispatcher.UIThread.Post(() =>
                {
                    if (!splash.IsVisible) return;
                    var pending = path is null ? null : MainWindow.StartupOpen.Start(path);
                    var window = new MainWindow(Persistence.RecoverySession.DefaultRoot,
                        Path.Combine(Path.GetDirectoryName(Persistence.RecoverySession.DefaultRoot)!, "workspace.json"))
                        { PendingOpen = pending, PendingImages = StartupImages(desktop.Args) };
                    desktop.MainWindow = window;
                    window.Show();
                    splash.Close();
                }, DispatcherPriority.Background));
        }

        base.OnFrameworkInitializationCompleted();
    }

    internal static string[] StartupImages(string[]? args) =>
        args is { Length: > 0 } && args.All(path => !path.StartsWith('-') &&
            Imaging.ImageImport.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
            ? args : [];

    internal static string? StartupProject(string[]? args) =>
        args is [var path] && !path.StartsWith('-') && Persistence.ProjectFile.IsSupportedExtension(path)
            ? path : null;
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;

AppBuilder.Configure<App>()
    .UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();

var window = new MainWindow();
window.Show();
Dispatcher.UIThread.RunJobs();

foreach (var name in new[] { "PipelineToolbar", "PagesPanel", "CanvasWorkspace", "InspectorPanel" })
    if (window.FindControl<Control>(name) is null)
        throw new InvalidOperationException($"Missing workspace region: {name}");

if (window.FindControl<TextBox>("SourceText")?.IsEffectivelyEnabled != false ||
    window.FindControl<TextBox>("TranslationText")?.IsEffectivelyEnabled != false)
    throw new InvalidOperationException("Unimplemented document editing must remain disabled.");

using var frame = window.CaptureRenderedFrame()
    ?? throw new InvalidOperationException("The workspace did not render.");
if (frame.PixelSize.Width < 1000 || frame.PixelSize.Height < 650)
    throw new InvalidOperationException("Unexpected workspace render size.");

if (args.Length == 1)
{
    var output = Path.GetFullPath(args[0]);
    Directory.CreateDirectory(Path.GetDirectoryName(output)!);
    frame.Save(output, PngBitmapEncoderOptions.Default);
}

window.Close();
Console.WriteLine($"PASS: workspace XAML, disabled editing, and rendered frame {frame.PixelSize}.");

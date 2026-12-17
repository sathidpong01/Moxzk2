using System.Runtime.ExceptionServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Translation;

namespace Moxzk.Smoke;

internal static class CloneLayoutChecks
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly string[] Categories = ["mcp", "google", "workflow", "images", "models", "gpu", "recovery"];
    private sealed record ContentBounds(double X, double Y, double Width, double Height);
    private sealed record Anchor(string Id, string Type, string? Label, bool Enabled, bool Focusable, ContentBounds Bounds);

    public static void RunNative(string directory)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Requires an interactive Windows desktop.");
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext());
                Run(directory, "win32");
            }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    public static void Run(string directory, string backend)
    {
        Directory.CreateDirectory(directory);
        using var http = new HttpClient(new NoCloud());
        var store = new TranslationSettingsStore(Path.Combine(directory, "isolated-settings"));
        var window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(directory, "isolated-recovery"))
        { Width = 1440, Height = 900, ShowActivated = false, ShowInTaskbar = false };
        window.SettingsSurface.ShowActivated = false;
        window.AutomationSurface.ShowActivated = false;
        window.Show();
        try
        {
            if (backend == "win32" && window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: not 0 })
                throw new InvalidOperationException("The baseline window did not get a native HWND.");
            void Frame(Window surface, string name)
            {
                Settle(surface);
                SaveGeometry(surface, directory, name, backend);
                var scale = surface.RenderScaling;
                using var bitmap = new RenderTargetBitmap(new PixelSize(
                    (int)Math.Ceiling(surface.ClientSize.Width * scale), (int)Math.Ceiling(surface.ClientSize.Height * scale)), new Vector(96 * scale, 96 * scale));
                bitmap.Render(surface);
                bitmap.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
            }
            Frame(window, "empty-standard");
            Resize(window, 1100, 650);
            Frame(window, "empty-compact");
            foreach (var path in HardTestFixtures.Sample())
            {
                using var input = File.OpenRead(path);
                window.AddImages([UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(path), input))]);
            }
            Settle(window);
            var primary = Control<Button>(window, "GuidedPrimary");
            if (primary.Content is "ตั้งค่า Google")
                throw new InvalidOperationException($"Default MCP-primary workspace should not block on Google preflight, got {primary.Content}.");
            Control<Avalonia.Controls.Primitives.ToggleButton>(window, "McpToggleButton").IsChecked = false;
            Click(window, "McpToggleButton");
            UiPump.Until(() => !window.IsMcpEnabled);
            Settle(window);
            if (primary.Content is not "ตั้งค่า Google")
                throw new InvalidOperationException($"Expected Google preflight when MCP is disabled, got {primary.Content}.");
            Frame(window, "prerequisite-compact");
            Resize(window, 1440, 900);
            Frame(window, "prerequisite-standard");

            window.Document.AddRegion(100, 110, 250, 160);
            window.Document.UpdateSource("Please wait.");
            Frame(window, "source-selected");
            window.Document.AddText(460, 120);
            var first = window.Document.SelectedText!;
            window.Document.UpdateText(first with { Text = "สักสองหรือสามเดือนก่อนมั้ง?", Width = 240, Height = 130 });
            Frame(window, "lettering-selected");
            Click(window, "LayersTab");
            Frame(window, "layers");
            Click(window, "SearchTab");
            Frame(window, "search");

            Click(window, "AppSettingsButton");
            var settings = window.SettingsSurface;
            var categories = Control<ListBox>(settings, "Categories");
            if (categories.Items.Count != Categories.Length)
                throw new InvalidOperationException("The Settings category inventory changed.");
            for (var index = 0; index < Categories.Length; index++)
            {
                categories.SelectedIndex = index;
                Frame(settings, "settings-" + Categories[index]);
            }
            Click(settings, "ImagesAdvanced", () => categories.SelectedIndex = Moxzk.Desktop.Views.SettingsWindow.ImagesCategoryIndex);
            Frame(settings, "settings-images-advanced");
            Click(window, "CancelCloudSettingsButton");

            Click(window, "GuidedCustomize");
            var setup = window.AutomationSurface;
            Frame(setup, "workflow-stages");
            Click(setup, "EditProcessingOptions");
            Frame(setup, "workflow-advanced");
            Click(setup, "EditPageSelection");
            Frame(setup, "workflow-pages");
            Click(setup, "CloseButton");
        }
        finally
        {
            window.Document.MarkSaved(window.Document.CaptureSnapshot());
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
        Console.WriteLine($"PASS: {backend} clone layout reference rendered from the Avalonia workspace and dialogs.");
    }

    public static void SaveGeometry(Window window, string directory, string name, string backend = "headless")
    {
        var anchors = new List<Anchor>();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var control in window.GetVisualDescendants().OfType<Control>())
        {
            if (control.Name is not { Length: > 0 } id || id.StartsWith("PART_", StringComparison.Ordinal)
                || !control.IsEffectivelyVisible || control.Bounds.Width <= 0 || control.Bounds.Height <= 0
                || control.TranslatePoint(default, window) is not { } point)
                continue;
            counts.TryGetValue(id, out var count);
            counts[id] = count + 1;
            var label = AutomationProperties.GetName(control) ?? (control is Button { Content: string caption } ? caption : null);
            anchors.Add(new(count == 0 ? id : $"{id}#{count + 1}", control.GetType().Name, label,
                control.IsEffectivelyEnabled, control.Focusable, new(point.X, point.Y, control.Bounds.Width, control.Bounds.Height)));
        }
        if (anchors.Count == 0)
            throw new InvalidOperationException($"No layout anchors in {name}.");
        var view = new { name, backend, root = window.GetType().Name, dpi = 96 * window.RenderScaling,
            clientWidth = window.ClientSize.Width, clientHeight = window.ClientSize.Height, anchors };
        File.WriteAllText(Path.Combine(directory, name + ".layout.json"), JsonSerializer.Serialize(view, Json));
    }

    private static void Resize(Window window, double width, double height)
    { window.Width = width; window.Height = height; Settle(window); }

    private static void Settle(Window window)
    { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }

    private static T Control<T>(Window root, string name) where T : Control =>
        root.FindControl<T>(name) ?? throw new InvalidOperationException($"Missing baseline control {name}.");

    private static void Click(Window window, string name, Action? before = null)
    {
        before?.Invoke();
        Settle(window);
        var button = Control<Button>(window, name);
        if (!button.IsEffectivelyEnabled) throw new InvalidOperationException($"Disabled baseline control {name}.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Settle(window);
    }

    private sealed class NoCloud : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The clone layout baseline must not contact Google.");
    }
}

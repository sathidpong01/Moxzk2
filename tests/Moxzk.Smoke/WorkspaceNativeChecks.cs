using System.Runtime.ExceptionServices;
using System.Diagnostics;
using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Translation;

namespace Moxzk.Smoke;

internal static class WorkspaceNativeChecks
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);

    public static void Run(string folder, bool restore)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        ExceptionDispatchInfo? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                SynchronizationContext.SetSynchronizationContext(new AvaloniaSynchronizationContext());
                Verify(folder, restore);
            }
            catch (Exception ex) { error = ExceptionDispatchInfo.Capture(ex); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        error?.Throw();
    }

    private static void Verify(string folder, bool restore)
    {
        Directory.CreateDirectory(folder);
        if (restore) AppContext.SetSwitch("Moxzk.ReduceMotion", true);
        var file = Path.Combine(folder, "workspace.json");
        var project = Path.Combine(folder, "chapter.moxzk");
        if (!restore && (File.Exists(file) || File.Exists(project) || File.Exists(Path.Combine(folder, "chapter.zip")))) throw new IOException("Use a fresh test folder.");
        using var http = new HttpClient(new NoCloud());
        var window = new MainWindow(new TranslationSettingsStore(Path.Combine(folder, "settings")), new GoogleApiClient(http), null, file)
            { ShowActivated = false, ShowInTaskbar = false };
        var settings = window.SettingsSurface;
        settings.ShowActivated = false;
        window.Show();
        void Settle()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
        void Click(string name)
        {
            var button = window.FindControl<Button>(name)!;
            if (!button.IsEffectivelyEnabled || !button.IsEffectivelyVisible) throw new InvalidOperationException(name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle();
        }
        void Frame(string name, Window surface)
        {
            Settle();
            var size = surface.ClientSize;
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)size.Width, (int)size.Height));
            bitmap.Render(surface);
            bitmap.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        Settle();
        var canvas = window.FindControl<PageCanvas>("Canvas")!;
        var categories = settings.FindControl<ListBox>("Categories")!;
        if (!restore)
        {
            Frame("empty", window);
            window.Width = 1920;
            window.Height = 1080;
            Settle();
            Frame("wide", window);
            Click("AppSettingsButton");
            categories.SelectedIndex = Moxzk.Desktop.Views.SettingsWindow.WorkflowCategoryIndex;
            Frame("settings-wide", settings);
            settings.Close();
            Settle();
            window.Width = 1100;
            window.Height = 650;
            Settle();
            foreach (var path in HardTestFixtures.Chapter())
            {
                using var input = File.OpenRead(path);
                var imported = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(path), input));
                window.AddImages([imported]);
            }
            if (!UiPump.Wait(window.SaveProjectToAsync(project))) throw new InvalidOperationException("Save failed.");
            var zip = Path.Combine(folder, "chapter.zip");
            UiPump.Wait(PageExport.ZipAsync(zip, window.Document.Pages));
            using (var archive = ZipFile.OpenRead(zip))
            {
                if (!archive.Entries.Select(entry => entry.FullName).SequenceEqual(
                        Enumerable.Range(1, HardTestFixtures.PageCount).Select(i => $"{i:D4}-{i}.png")))
                    throw new InvalidOperationException("Chapter export order changed.");
            }
            window.Document.SelectPage(window.Document.Pages[19].Id);
            UiPump.Until(() => window.ImagesIdle && canvas.IsHitTestVisible);
            Settle();
            canvas.ZoomAt(new Rect(canvas.Bounds.Size).Center, 1 / canvas.Scale);
            var columns = window.FindControl<Grid>("WorkspaceColumns")!.ColumnDefinitions;
            columns[0].Width = new GridLength(190);
            columns[4].Width = new GridLength(375);
            Settle();
            canvas.ZoomAt(new Rect(canvas.Bounds.Size).Center, 1 / canvas.Scale);
            // Include routed command handling and layout. The compositor presents frames independently.
            var times = new List<double>();
            for (var i = 0; i < 24; i++)
            {
                var start = Stopwatch.GetTimestamp();
                Click(i % 2 == 0 ? "LayersTab" : "PropertiesTab");
                if (i >= 4) times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            times.Sort();
            Console.WriteLine($"Inspector dispatch + layout, n={times.Count}, median={(times[9]+times[10])/2:F2} ms, p95={times[18]:F2} ms.");
            for (var i = 0; i < 10; i++)
            {
                Click("FocusModeButton");
                Click("ExitFocusButton");
            }
            if (!window.FindControl<Control>("PropertiesPane")!.IsEffectivelyVisible ||
                !window.FindControl<Control>("PagesPanel")!.IsEffectivelyVisible ||
                window.Document.IsDirty || Math.Abs(canvas.Scale - 1) > 0.001)
                throw new InvalidOperationException("Rapid focus changes lost panel or zoom state.");
            var layers = window.FindControl<Grid>("LayersPane")!;
            var samples = new List<double>();
            void TrackFade(object? sender, AvaloniaPropertyChangedEventArgs change)
            {
                if (change.Property == Visual.OpacityProperty) samples.Add(layers.Opacity);
            }
            layers.PropertyChanged += TrackFade;
            Click("LayersTab");
            using (var wait = new CancellationTokenSource(TimeSpan.FromMilliseconds(400)))
                Dispatcher.UIThread.MainLoop(wait.Token);
            layers.PropertyChanged -= TrackFade;
            if (!layers.IsEffectivelyVisible || layers.Opacity != 1)
                throw new InvalidOperationException("Inspector did not settle at full opacity.");
            Console.WriteLine($"Inspector fade: {samples.Distinct().Count(value => value > 0.84 && value < 1)} intermediate opacity values, final {layers.Opacity}.");
            Frame("layers", window);
            Click("AppSettingsButton");
            categories.SelectedIndex = Moxzk.Desktop.Views.SettingsWindow.WorkflowCategoryIndex;
            Frame("settings", settings);
            settings.Close();
            Settle();
            Click("FocusModeButton");
            Frame("focus", window);
            var handle = window.TryGetPlatformHandle()!.Handle;
            void KeyPress(int vk)
            {
                SendMessage(handle, 0x100, vk, 1);
                SendMessage(handle, 0x101, vk, 1);
                Settle();
            }
            void MouseClick(string name)
            {
                var control = window.FindControl<Control>(name)!;
                var center = control.TranslatePoint(new Rect(control.Bounds.Size).Center, window)!.Value;
                // Layout can finish before the compositor publishes the expanded panel for input.
                bool Ready() => window.InputHitTest(center) is Visual hit && (hit == control || control.IsVisualAncestorOf(hit));
                for (var attempt = 0; attempt < 50 && !Ready(); attempt++)
                {
                    using var wait = new CancellationTokenSource(TimeSpan.FromMilliseconds(20));
                    Dispatcher.UIThread.MainLoop(wait.Token);
                }
                if (!Ready()) throw new InvalidOperationException($"Button not hittable: {name}");
                var point = center * window.RenderScaling;
                var xy = (int)point.X | ((int)point.Y << 16);
                // Dispatch move, press and release separately so Avalonia updates hit testing between messages.
                SendMessage(handle, 0x200, 0, xy);
                Settle();
                SendMessage(handle, 0x201, 1, xy);
                Settle();
                SendMessage(handle, 0x202, 0, xy);
                Settle();
            }
            canvas.Focus();
            KeyPress(0x42); // B
            if (canvas.PaintMode != PaintTool.Brush) throw new InvalidOperationException("B");
            Frame("brush-collapsed", window);
            MouseClick("BrushOptions");
            if (!window.FindControl<Button>("MoveBrushPanel")!.IsEffectivelyVisible) throw new InvalidOperationException("BrushOptions");
            MouseClick("MoveBrushPanel");
            if (window.Document.IsDirty || window.FindControl<Border>("BrushPanel")!.HorizontalAlignment != Avalonia.Layout.HorizontalAlignment.Right)
                throw new InvalidOperationException("Moving the panel must leave the chapter unchanged.");
            KeyPress(0x7A); // F11
            if (!window.FindControl<Control>("InspectorPanel")!.IsVisible) throw new InvalidOperationException("F11 off");
            KeyPress(0x7A); // F11
            KeyPress(0x45); // E
            if (canvas.PaintMode != PaintTool.Eraser) throw new InvalidOperationException("E");
            KeyPress(0x42); // B
            Console.WriteLine($"Win32 input passed at {window.RenderScaling * 100}% on {window.Screens.All.Count} screen(s)");
            Frame("brush-focus", window);
            if (window.FindControl<Control>("CommandRail")!.IsVisible || window.FindControl<Control>("InspectorPanel")!.IsVisible)
                throw new InvalidOperationException("Focus mode did not free the canvas.");
        }
        else
        {
            if (!UiPump.Wait(window.OpenProjectFromAsync(project))) throw new InvalidOperationException("Open failed.");
            UiPump.Until(() => window.ImagesIdle && canvas.IsHitTestVisible);
            Frame("restored", window);
            if (window.FindControl<Border>("BrushPanel")!.HorizontalAlignment != Avalonia.Layout.HorizontalAlignment.Right)
                throw new InvalidOperationException("Brush panel side was not restored.");
            if (window.Document.Pages.Length != 31 || window.Document.SelectedPage?.Name != "20.png" ||
                Math.Abs(canvas.Scale - 1) > 0.001 || !window.FindControl<Grid>("LayersPane")!.IsEffectivelyVisible ||
                Math.Abs(window.FindControl<Control>("PagesPanel")!.Bounds.Width - 190) > 1 ||
                Math.Abs(window.FindControl<Control>("InspectorPanel")!.Bounds.Width - 375) > 1 ||
                window.Document.IsDirty || Math.Abs(window.ClientSize.Width - 1100) > 2)
                throw new InvalidOperationException($"Restore failed: {window.Document.SelectedPage?.Name}, {canvas.Scale}, {window.ClientSize}");
            Click("PropertiesTab");
            if (window.FindControl<Control>("PropertiesPane")!.Opacity != 1 ||
                window.FindControl<Control>("PropertiesPane")!.Transitions is not null)
                throw new InvalidOperationException("Reduced motion must reveal content immediately.");
            Click("AppSettingsButton");
            if (categories.SelectedIndex != Moxzk.Desktop.Views.SettingsWindow.WorkflowCategoryIndex) throw new InvalidOperationException("Settings category was not restored.");
            settings.Close();
            Settle();
        }
        window.Close();
        UiPump.Until(() => !window.IsVisible);
        Settle();
        if (window.IsVisible) throw new InvalidOperationException("Workspace did not close.");
        Console.WriteLine($"PASS: native Windows workspace (restore={restore}), 31 pages.");
    }

    private sealed class NoCloud : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Unexpected network request.");
    }
}

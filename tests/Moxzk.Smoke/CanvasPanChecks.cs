using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Smoke;

internal static class CanvasPanChecks
{
    internal static void HardTestSample(string artifacts)
    {
        PageDocument Read(int number)
        {
            var path = HardTestFixtures.Page(number);
            using var stream = File.OpenRead(path);
            using var image = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(path), stream));
            return image.Document;
        }
        Run(Read(10), Read(31), artifacts);
    }

    internal static void Run(PageDocument first, PageDocument second, string? artifacts = null)
    {
        var window = new MainWindow { Width = 1440, Height = 900 };
        window.Show();
        try
        {
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(first)), UiPump.Wait(ImageImport.DecodeAsync(second))]);
            var doc = window.Document;
            doc.SelectPage(first.Id);
            doc.MarkSaved(doc.CaptureSnapshot());
            var revision = doc.Revision;
            var canUndo = doc.CanUndo;
            var canvas = window.FindControl<PageCanvas>("Canvas")!;
            Dispatcher.UIThread.RunJobs();

            Point Origin() => canvas.PageToScreen(default);
            Point End() => canvas.PageToScreen(new Point(first.PixelWidth, first.PixelHeight));
            Point Center() => new(canvas.Bounds.Width / 2, canvas.Bounds.Height / 2);
            Point At(Point point) => canvas.TranslatePoint(point, window)!.Value;
            void Wheel(double delta) => window.MouseWheel(At(Center()), new Vector(delta, delta));

            canvas.FitPage();
            var fitted = Origin();
            Wheel(100);
            Check(Near(Origin().X, fitted.X + 32) && Near(Origin().Y, fitted.Y + 32), "Wheel lost the fitted page toward the lower right.");
            Wheel(-100);
            Check(Near(Origin().X, fitted.X - 32) && Near(Origin().Y, fitted.Y - 32), "Wheel lost the fitted page toward the upper left.");

            canvas.FitPage();
            canvas.ZoomAt(Center(), 4);
            var zoom = canvas.Scale;
            Wheel(1000);
            Check(Near(Origin().X, 32) && Near(Origin().Y, 32), "Zoomed page cannot reach its top and left edges.");
            Wheel(-1000);
            var zoomBarTop = window.FindControl<Border>("ZoomBar")!.TranslatePoint(default, canvas)!.Value.Y;
            Check(Near(End().X, canvas.Bounds.Width - 32) && Near(End().Y, canvas.Bounds.Height - 56)
                && End().Y <= zoomBarTop,
                "Zoomed page cannot reach its bottom and right edges.");

            var edge = Origin();
            canvas.PanMode = true;
            var grab = Center();
            var far = grab - new Vector(195, 195);
            window.MouseDown(At(grab), MouseButton.Left);
            window.MouseMove(At(far), RawInputModifiers.LeftMouseButton);
            Check(Origin() == edge, "Hand drag passed the page edge.");
            var reverse = far + new Vector(15, 12);
            window.MouseMove(At(reverse), RawInputModifiers.LeftMouseButton);
            window.MouseUp(At(reverse), MouseButton.Left);
            canvas.PanMode = false;
            Check(Near(Origin().X, edge.X + 15) && Near(Origin().Y, edge.Y + 12),
                "Reversing a constrained drag did not move the page immediately.");

            canvas.RegionMode = true;
            canvas.Focus();
            var beforeSpace = Origin();
            window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            Check(canvas.IsPanActive && canvas.RegionMode, "Holding Space did not temporarily activate pan during region editing.");
            var moved = grab + new Vector(30, 24);
            window.MouseDown(At(grab), MouseButton.Left);
            window.MouseMove(At(moved), RawInputModifiers.LeftMouseButton);
            window.MouseUp(At(moved), MouseButton.Left);
            window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
            Check(Origin() == beforeSpace + new Vector(30, 24) && !canvas.IsPanActive && canvas.RegionMode,
                "Space drag did not pan the page or restore the previous tool.");
            canvas.RegionMode = false;

            Wheel(-1000);
            if (artifacts is not null)
            {
                Directory.CreateDirectory(artifacts);
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Canvas window did not render.");
                frame.Save(Path.Combine(artifacts, "canvas-pan-bottom-edge.png"), PngBitmapEncoderOptions.Default);
            }
            doc.SelectPage(second.Id);
            window.Width = 1100;
            window.Height = 650;
            Dispatcher.UIThread.RunJobs();
            doc.SelectPage(first.Id);
            Check(Near(canvas.Scale, zoom) && Origin().X <= 32 && Origin().Y <= 32 &&
                End().X >= canvas.Bounds.Width - 32.01 && End().Y >= canvas.Bounds.Height - 56.01,
                "Restoring a zoomed page after a resize lost its scale or exceeded the pan limits.");

            canvas.Reveal(new Rect(first.PixelWidth - 30, first.PixelHeight - 30, 30, 30));
            Check(new Rect(canvas.Bounds.Size).Contains(canvas.PageToScreen(new Point(first.PixelWidth - 15, first.PixelHeight - 15))),
                "Reveal did not reach an edge target.");
            var anchor = new Point(12, 12);
            canvas.ZoomAt(anchor, 0.01);
            Check(new Rect(canvas.Bounds.Size).Contains(Origin()) && new Rect(canvas.Bounds.Size).Contains(End()),
                "Zooming out at the edge hid the page.");

            var zoomBar = window.FindControl<Border>("ZoomBar")!;
            double ZoomOpacity() => zoomBar.GetBaseValue(Visual.OpacityProperty).GetValueOrDefault();
            void PumpFor(int milliseconds)
            {
                using var wait = new CancellationTokenSource(milliseconds);
                Dispatcher.UIThread.MainLoop(wait.Token);
            }
            void WaitForDimZoomBar()
            {
                using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var observe = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(25) };
                observe.Tick += (_, _) => { if (ZoomOpacity() < 0.56) wait.Cancel(); };
                observe.Start();
                try { Dispatcher.UIThread.MainLoop(wait.Token); }
                finally { observe.Stop(); }
                Check(ZoomOpacity() < 0.56, "Zoom bar stayed clear after viewport activity stopped.");
            }
            canvas.FitPage();
            WaitForDimZoomBar();
            window.MouseMove(At(Center()));
            canvas.PanMode = true;
            canvas.PanMode = false;
            Check(ZoomOpacity() < 0.56, "Pointer motion or tool changes alone activated the zoom bar.");
            Wheel(1);
            Check(ZoomOpacity() == 1, "Panning did not show the zoom bar immediately.");
            PumpFor(950);
            canvas.ZoomAt(Center(), 1.2);
            PumpFor(750);
            Check(ZoomOpacity() == 1, "Zooming did not reset the idle interval after panning.");
            WaitForDimZoomBar();
            var zoomIn = window.FindControl<Button>("ZoomInButton")!;
            Check(zoomIn.Focus(NavigationMethod.Tab) && ZoomOpacity() == 1,
                "Keyboard focus did not reveal the zoom buttons.");
            canvas.Focus();
            WaitForDimZoomBar();
            var zoomButtonPoint = zoomIn.TranslatePoint(new Point(zoomIn.Bounds.Width / 2, zoomIn.Bounds.Height / 2), window)!.Value;
            window.MouseMove(zoomButtonPoint);
            Check(ZoomOpacity() == 1, "Hovering did not restore the zoom bar.");
            window.MouseDown(zoomButtonPoint, MouseButton.Left);
            window.MouseUp(zoomButtonPoint, MouseButton.Left);
            window.MouseMove(At(Center()));
            WaitForDimZoomBar();
            Check(doc.Revision == revision && !doc.IsDirty && doc.CanUndo == canUndo, "Viewport changes edited the document.");
        }
        finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
        Console.WriteLine("PASS: wheel, hand and Space pan, edge reveal, page restore, zoom-bar activity and idle fade, and unchanged document.");
    }

    private static bool Near(double a, double b) => Math.Abs(a - b) < 0.01;
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}

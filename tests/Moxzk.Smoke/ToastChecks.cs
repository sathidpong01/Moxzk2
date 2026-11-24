using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;

namespace Moxzk.Smoke;

internal static class ToastChecks
{
    internal static ToastHost Host(MainWindow window) => window.FindControl<ToastHost>("WorkspaceToasts")!;

    internal static void Run(string? artifacts)
    {
        var host = new ToastHost { Margin = new Thickness(16) };
        var window = new Window { Width = 800, Height = 520, Content = new Grid { Children = { host } } };
        window.Show();
        try
        {
            var shortMessage = new ToastMessage(ToastKind.Success, "บันทึกแล้ว / Saved");
            var longName = new string('W', 340) + ".moxzk";
            var longMessage = new ToastMessage(ToastKind.Warning, "นำเข้าได้ 8 จาก 10 ไฟล์ / Import result",
                longName, string.Join('\n', Enumerable.Repeat("page-09.png และ page-10.png เปิดอ่านไม่ได้", 12)));
            var error = new ToastMessage(ToastKind.Error, "บันทึกโปรเจกต์ไม่สำเร็จ / Could not save project",
                "งานปัจจุบันยังเปิดอยู่", "เลือกโฟลเดอร์ที่เขียนไฟล์ได้");

            host.Publish(shortMessage);
            host.Publish(longMessage);
            host.Publish(longMessage);
            host.Publish(new(ToastKind.Information, "ไม่มีงาน / Nothing to process"));
            host.Publish(error);
            Layout();
            Check(host.Children.Count == 2 && host.History.Count == 4, "Toast queue did not cap visible cards or merge a duplicate.");
            var shortCard = (ToastCard)host.Children[0];
            var longCard = (ToastCard)host.Children[1];
            Check(shortCard.Bounds.Width < 290 && shortCard.Bounds.Width < longCard.Bounds.Width
                && longCard.Bounds.Width <= 560 && !shortCard.DetailsButton.IsVisible, "Toast widths did not follow their headers.");
            var before = longCard.Bounds;
            var actionBefore = longCard.DetailsButton.Bounds;
            Check(actionBefore.Right <= longCard.CloseButton.Bounds.Left, "Toast detail button did not sit before Close.");
            Click(longCard.DetailsButton);
            Layout();
            Check(longCard.Expanded && longCard.Bounds.Width == before.Width && longCard.Bounds.Height > before.Height
                && longCard.DetailsButton.Bounds == actionBefore, "Opening Toast details shifted the header or resized its width.");
            Click(longCard.DetailsButton);
            Layout();
            Check(!longCard.Expanded && longCard.Bounds.Height == before.Height, "Closing details did not restore the compact height.");

            Click(shortCard.CloseButton);
            UiPump.Until(() => host.Children.OfType<ToastCard>().Any(card => card.Message == error));
            var errorCard = host.Children.OfType<ToastCard>().Single(card => card.Message == error);
            Click(longCard.DetailsButton);
            Click(errorCard.DetailsButton);
            Layout();
            Check(errorCard.Expanded && !longCard.Expanded, "Multiple Toast details opened simultaneously.");
            if (artifacts is not null)
            {
                Directory.CreateDirectory(artifacts);
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Toast window did not render.");
                frame.Save(Path.Combine(artifacts, "toast-details.png"), PngBitmapEncoderOptions.Default);
            }

            host.Suspend(true);
            Layout();
            Check(!host.IsVisible, "A modal decision must hide Toasts.");
            host.Suspend(false);
            Layout();
            Check(host.IsVisible, "Toasts did not return after a modal decision.");
            window.Width = 330;
            Layout();
            Check(longCard.Bounds.Width <= 298 && longCard.Bounds.Height > before.Height,
                "A long unbroken filename did not wrap within a narrower host.");
            host.ClearVisible();
            Check(host.Children.Count == 0 && host.History.Contains(error), "Closing Toasts discarded their history.");
        }
        finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
        Console.WriteLine("PASS: Toast width, long filename wrapping, detail placement, queue priority, duplicate suppression, modal pause and history.");
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Layout() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}

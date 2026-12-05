using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Processing;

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
            var shortMessage = new ToastMessage(ToastKind.Success, ToastActivity.SaveProject, "บันทึกแล้ว");
            var longName = new string('W', 340) + ".moxzk";
            var longMessage = new ToastMessage(ToastKind.Warning, ToastActivity.Import, "นำเข้าได้ 8 จาก 10 ไฟล์",
                longName, string.Join('\n', Enumerable.Repeat("page-09.png และ page-10.png เปิดอ่านไม่ได้", 12)));
            var error = new ToastMessage(ToastKind.Error, ToastActivity.SaveProject, "บันทึกโปรเจกต์ไม่สำเร็จ",
                "งานปัจจุบันยังเปิดอยู่", "เลือกโฟลเดอร์ที่เขียนไฟล์ได้");

            host.Publish(shortMessage);
            host.Publish(longMessage);
            host.Publish(longMessage);
            host.Publish(new(ToastKind.Information, ToastActivity.Workflow, "ไม่มีงาน"));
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
            WaitForTransition(() => host.Children.OfType<ToastCard>().Any(card => card.Message == error),
                "Closing a Toast did not make room for the queued notification.");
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
        CheckHistory(artifacts);
        Console.WriteLine("PASS: Toast queue and placement, unique activity icons and outcome colors, aligned history rows, single-scroll details, restored focus and position, and inclusive workflow timings.");
    }

    private static void CheckHistory(string? artifacts)
    {
        var icons = Enum.GetValues<ToastActivity>()
            .Select(activity => HistoryGlyph(new ToastCard(new(ToastKind.Success, activity, "ทดสอบ"), history: true)).Data)
            .ToArray();
        Check(icons.All(icon => icon is not null) && icons.Distinct().Count() == icons.Length, "An activity has a missing or shared history icon.");
        var run = new WorkflowRun
        {
            ProcessingTime = TimeSpan.FromSeconds(103),
            Jobs =
            [
                new() { Step = WorkflowStep.Read, Timing = new() { Elapsed = TimeSpan.FromSeconds(9) } },
                new() { Step = WorkflowStep.Translate, Timing = new() { Elapsed = TimeSpan.FromSeconds(44), Google = TimeSpan.FromSeconds(35) } },
                new() { Step = WorkflowStep.Clean, Timing = new() { Elapsed = TimeSpan.FromSeconds(50), Mask = TimeSpan.FromSeconds(9) } }
            ]
        };
        var timing = MainWindow.WorkflowTimingDetails(run);
        Check(timing.StartsWith("เวลารายขั้น\n") && timing.Contains("\n\nเวลาย่อยที่รวมในเวลารายขั้นและเวลารวม\n") &&
              timing.Contains("รอ Google รวมช่วงลองใหม่ 35 วินาที") && timing.Contains("เตรียมมาสก์ 9 วินาที") &&
              MainWindow.WorkflowTimeLabel(run).Contains("1 นาที 43 วินาที"), "Timing did not distinguish elapsed time from included substeps.");

        var host = new ToastHost();
        var anchor = new Button
        {
            Content = "เปิดประวัติ", HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom
        };
        var window = new Window { Width = 330, Height = 480, Content = new Grid { Children = { anchor } } };
        host.AttachHistory(anchor);
        host.Suspend(true);
        var flyout = (Flyout)anchor.Flyout!;
        var view = (ToastHistoryView)flyout.Content!;
        window.Show();
        try
        {
            flyout.ShowAt(anchor); Layout();
            Check(view.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "ยังไม่มีการแจ้งเตือน"), "Missing empty history.");
            flyout.Hide();
            for (var i = 0; i < 8; i++) host.Publish(new(ToastKind.Success, ToastActivity.Import, $"นำเข้าภาพ {i + 1} หน้าแล้ว"));
            host.Publish(new(ToastKind.Success, ToastActivity.Clean, "ใช้ผลการลบข้อความแล้ว"));
            host.Publish(new(ToastKind.Success, ToastActivity.Read, "ใช้ต้นฉบับที่อ่านได้แล้ว"));
            host.Publish(new(ToastKind.Success, ToastActivity.Translate, "แปลเสร็จแล้ว"));
            host.Publish(new(ToastKind.Error, ToastActivity.Translate, "แปลไม่สำเร็จ"));
            const string lastDetail = "จบรายงานขั้นตอน";
            host.Publish(new(ToastKind.Success, ToastActivity.Workflow, "ทำงานครบ 7 หน้าแล้ว", "1 นาที 43 วินาที",
                timing + "\n" + string.Join('\n', Enumerable.Repeat("ขั้นตอนประมวลผลรายหน้าและผลที่บันทึก", 18)) + "\n" + lastDetail));
            host.Publish(new(ToastKind.Success, ToastActivity.Settings, "บันทึกการตั้งค่าแล้ว"));
            host.Publish(new(ToastKind.Success, ToastActivity.Import, "นำเข้าภาพ 7 หน้าแล้ว"));
            flyout.ShowAt(anchor); Layout();

            var scroll = view.Children.OfType<ScrollViewer>().Single();
            var rows = ((StackPanel)scroll.Content!).Children.Cast<ToastCard>().ToArray();
            var first = rows[0];
            var report = rows[2];
            var failedTranslation = HistoryGlyph(rows[3]);
            var acceptedTranslation = HistoryGlyph(rows[4]);
            Check(ReferenceEquals(HistoryGlyph(first).Data, view.FindResource("IconImport")) &&
                  ReferenceEquals(failedTranslation.Data, view.FindResource("IconTranslate")) &&
                  ReferenceEquals(failedTranslation.Data, acceptedTranslation.Data) &&
                  failedTranslation.Foreground is ISolidColorBrush failed && acceptedTranslation.Foreground is ISolidColorBrush accepted &&
                  failed.Color != accepted.Color, "History did not keep the operation icon and distinguish outcomes by color.");
            Check(rows.Length == 15 && rows.All(row => row.Bounds.Left == first.Bounds.Left && row.Bounds.Width == first.Bounds.Width) &&
                  first.Bounds.Width > 0 && first.Bounds.Width <= 290 &&
                  report.Bounds.Height > first.Bounds.Height && report.Bounds.Height < 80,
                "History rows did not share a compact width with content-driven height.");
            Check(view.GetVisualDescendants().OfType<ScrollViewer>().Count() == 1 &&
                  !view.GetVisualDescendants().OfType<SelectableTextBlock>().Any(), "History preview exposed full report or nested scrolling.");
            SaveFrame("toast-history.png");

            scroll.Offset = new Vector(0, 36);
            Layout();
            var historyOffset = scroll.Offset;
            Check(historyOffset.Y > 0, "History did not scroll.");
            Click(report.DetailsButton); Layout();
            var body = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
            var back = view.Children.OfType<Button>().Single();
            Check(view.GetVisualDescendants().OfType<ScrollViewer>().Count() == 1 && body.Text!.EndsWith(lastDetail) &&
                  scroll.Offset.Y == 0 && scroll.Extent.Height > scroll.Viewport.Height && back.IsFocused,
                "Long detail did not open in the same, keyboard-accessible scroll area.");
            SaveFrame("toast-history-details.png");
            scroll.ScrollToEnd(); Layout();
            Check(Math.Abs(scroll.Offset.Y - (scroll.Extent.Height - scroll.Viewport.Height)) < 1, "Cannot scroll to the end of the report.");
            Click(back); Layout();
            Check(ReferenceEquals(report.Parent, scroll.Content) && scroll.Offset == historyOffset && report.DetailsButton.IsFocused,
                "Returning from details lost the notification or scroll position.");
            Click(report.DetailsButton); Layout();
            var root = TopLevel.GetTopLevel(back)!;
            root.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            root.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null); Layout();
            Check(flyout.IsOpen && !back.IsVisible && report.DetailsButton.IsFocused, "Escape did not return to the history.");
        }
        finally { window.Close(); Layout(); }

        void SaveFrame(string name)
        {
            if (artifacts is null) return;
            using var frame = TopLevel.GetTopLevel(view)!.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(artifacts, name), PngBitmapEncoderOptions.Default);
        }
    }

    internal static void WaitForTransition(Func<bool> completed, string failure)
    {
        if (completed()) return;

        // The exit animation relies on a dispatcher timer to free the slot in the queue.
        var frame = new DispatcherFrame();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var stopFrame = timeout.Token.Register(() => frame.Continue = false);
        using var poll = DispatcherTimer.Run(() =>
        {
            if (!completed()) return true;
            frame.Continue = false;
            return false;
        }, TimeSpan.FromMilliseconds(20));
        Dispatcher.UIThread.PushFrame(frame);
        Check(completed(), failure);
    }

    private static EditorIcon HistoryGlyph(ToastCard row) =>
        ((Grid)((Border)row.Child!).Child!).Children.OfType<EditorIcon>().Single();

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Layout() { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}

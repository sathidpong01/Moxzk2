using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Smoke;

internal static class ProjectMemoryChecks
{
    public static void Run(string path)
    {
        var directory = Directory.CreateTempSubdirectory("moxzk-measure-");
        var window = new MainWindow(null, Path.Combine(directory.FullName, "settings.json"));
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            using var process = Process.GetCurrentProcess();
            const int mib = 1024 * 1024;
            long PrivateBytes() { process.Refresh(); return process.PrivateMemorySize64; }
            var baseline = PrivateBytes();
            for (var i = 0; i < 2; i++)
            {
                var timer = Stopwatch.StartNew();
                var peak = PrivateBytes();
                var opening = window.OpenProjectFromAsync(path);
                UiPump.Until(() =>
                {
                    peak = Math.Max(peak, PrivateBytes());
                    return opening.IsCompleted;
                });
                if (!UiPump.Wait(opening)) throw new InvalidOperationException("Open cancelled");
                var elapsed = timer.ElapsedMilliseconds;
                UiPump.Until(() => window.ImagesIdle);
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing project frame");
                var rendered = timer.ElapsedMilliseconds;
                UiPump.Wait(Task.Delay(TimeSpan.FromSeconds(10)));
                var steady = PrivateBytes();
                Console.WriteLine($"pages={window.Document.Pages.Length} open={elapsed}ms idleFrame={rendered}ms peakDelta={(peak-baseline)/mib}MiB steadyDelta={(steady-baseline)/mib}MiB workingSet={process.WorkingSet64/mib}MiB heap={GC.GetTotalMemory(false)/mib}MiB cached={window.CachedArtworkBytes/mib}MiB");
            }
            var pages = window.Document.Pages;
            if (pages.Length < 2) return;
            var canvas = window.FindControl<PageCanvas>("Canvas")!;
            var samples = new List<double>();
            for (var i = 0; i < 100; i++)
            {
                var timer = Stopwatch.StartNew();
                window.Document.SelectPage(pages[(i + 1) % pages.Length].Id);
                UiPump.Until(() => canvas.IsHitTestVisible);
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing page frame");
                samples.Add(timer.Elapsed.TotalMilliseconds);
                UiPump.Until(() => window.ImagesIdle);
                if (window.CachedArtworkBytes > PageImages.Budget) throw new InvalidOperationException("Cache over budget");
            }
            samples.Sort();
            Console.WriteLine($"100 switches p95={samples[94]:F1}ms endDelta={(PrivateBytes()-baseline)/mib}MiB cached={window.CachedArtworkBytes/mib}MiB");
        }
        finally
        {
            window.Close();
            UiPump.Until(() => !window.IsVisible);
            directory.Delete(true);
        }
    }
}

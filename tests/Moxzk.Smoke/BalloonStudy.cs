using System.Diagnostics;
using System.Security.Cryptography;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using SkiaSharp;
using static Moxzk.Desktop.Cleaning.DetachedTextTail;

namespace Moxzk.Smoke;

internal static class BalloonStudy
{
    // One scope per immutable crop, tied to a single page, region, scale and revision.
    private sealed class Scope(SKBitmap source, bool enabled, int limit = 16 * 1024 * 1024, Action? afterScan = null)
    {
        private readonly Dictionary<SKRectI, (SKRectI Bounds, int[] Pixels)[]> _entries = [];
        internal int Calls, Hits, Bytes;
        internal List<InkComponent> Read(SKBitmap image, byte[]? mask, SKRectI rect, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Calls++;
            if (!enabled || !ReferenceEquals(source, image)) return ScanComponents(image, mask, rect, token);
            if (_entries.TryGetValue(rect, out var cached))
            {
                Hits++;
                // Only geometry is reusable. Mask coverage may have changed between stages.
                return cached.Select(c => new InkComponent(c.Bounds, [.. c.Pixels],
                    mask == null ? 0 : c.Pixels.Count(i => mask[(rect.Top + i / rect.Width) * image.Width + rect.Left + i % rect.Width] != 0))).ToList();
            }
            var result = ScanComponents(image, mask, rect, token);
            afterScan?.Invoke();
            token.ThrowIfCancellationRequested();
            int bytes = 128 + result.Sum(c => 64 + c.Pixels.Count * 4);
            if (Bytes + bytes <= limit)
            {
                _entries[rect] = result.Select(c => (c.Bounds, c.Pixels.ToArray())).ToArray();
                Bytes += bytes;
            }
            return result;
        }
    }

    internal static void Run(string folder)
    {
        Measure(folder, "tests/fixtures/Image Japan/32_32.webp", 2);
        Measure(Path.Combine(folder, "ja17"), "tests/fixtures/Image Japan/17_17.webp", 0);
        Measure(Path.Combine(folder, "en1"), HardTestFixtures.Page(1), 3);
    }

    private static void Measure(string folder, string file, int index)
    {
        Directory.CreateDirectory(folder);
        using var input = File.OpenRead(file);
        using var imported = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(file), input));
        var region = UiPump.Wait(LocalDetection.DetectAsync(imported.Document))[index].ToSourceRegion() with { Source = "こんにちは" };
        if (region.Kind != TextRegionKind.Balloon) throw new Exception("Expected balloon " + file);
        var page = imported.Document with { Regions = [region] };
        var area = UiPump.Wait(LocalClean.PrepareAsync(page, region));
        using var source = SkiaBuffers.DecodeBitmap(area.Image)!;
        using var other = source.Copy();
        var rect = new SKRectI(0, 0, 40, 40);
        var probe = new Scope(source, true);
        probe.Read(source, null, rect, default);
        probe.Read(other, null, rect, default);
        probe.Read(source, null, new(1, 1, 41, 41), default);
        var small = new Scope(source, true, 1);
        small.Read(source, null, rect, default);
        if (probe.Hits != 0 || small.Bytes != 0) throw new Exception("Leaked geometry");
        try { probe.Read(source, null, rect, new(true)); throw new Exception("Ignored cancellation"); }
        catch (OperationCanceledException) { }
        // Simulate closing one page before publication while a separate page finishes.
        using var closed = new CancellationTokenSource();
        using var scanned = new ManualResetEventSlim();
        var closing = new Scope(source, true, afterScan: () =>
        {
            scanned.Set();
            if (!closed.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(10))) throw new TimeoutException();
        });
        var pending = Task.Run(() => closing.Read(source, null, rect, closed.Token), closed.Token);
        try
        {
            if (!scanned.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            var independent = new Scope(other, true);
            independent.Read(other, null, rect, default);
            independent.Read(other, null, rect, default);
            if (independent.Hits != 1) throw new Exception("Other page interrupted");
        }
        finally { closed.Cancel(); }
        try { pending.GetAwaiter().GetResult(); throw new Exception("Published after close"); }
        catch (OperationCanceledException) when (pending.IsCanceled) { }
        if (closing.Bytes != 0) throw new Exception("Cached cancelled scan");
        using var log = new StreamWriter(Path.Combine(folder, "balloon.csv")) { AutoFlush = true };
        log.WriteLine("round,enabled,backend,maskMs,cleanMs,fitMs,reviewMs,maskCalls,cleanCalls,fitCalls,reviewCalls,hits,bytes,workingSet,output");
        string? baseline = null;
        for (int round = 0; round <= 4; round++)
        foreach (var enabled in new[] { round % 2 != 0, round % 2 == 0 })
        {
            var scope = new Scope(source, enabled);
            Study.Value = scope.Read;
            try
            {
                var watch = Stopwatch.StartNew();
                double Lap() { var ms = watch.Elapsed.TotalMilliseconds; watch.Restart(); return ms; }
                var (mask, _) = UiPump.Wait(CleanMaskSuggestion.ForPageAsync(page, area, region, default, false, source));
                var maskMs = Lap();
                var first = scope.Calls;
                var expected = mask.ToArray();
                ResidualInk.Refine(source, area, region, page, mask, default);
                if (!mask.Any(v => v != 0)) throw new Exception("No balloon mask");
                var result = UiPump.Wait(LocalClean.GenerateForDetectedTextAsync(area, region, mask, default, predecodedSource: source));
                result = ResidualInk.RepairDialogue(area, region, page, result, default, source);
                var cleanMs = Lap();
                var second = scope.Calls;
                var fit = UiPump.Wait(AutomaticLettering.PrepareAsync(page, [new(region.Id, "สวัสดี")], default));
                var fitMs = Lap();
                var third = scope.Calls;
                var review = ResidualInk.Inspect(area, region, result, default, source, true, expected);
                var reviewMs = Lap();
                var output = PageTranslation.Hash(new { Mask = SHA256.HashData(mask), Png = SHA256.HashData(result.Preview),
                    review.Damaged, review.Residue, Fit = fit });
                if (output != (baseline ??= output)) throw new Exception("Cached output differs");
                using var process = Process.GetCurrentProcess();
                log.WriteLine(FormattableString.Invariant($"{round},{enabled},{result.Backend},{maskMs:F3},{cleanMs:F3},{fitMs:F3},{reviewMs:F3},{first},{second-first},{third-second},{scope.Calls-third},{scope.Hits},{scope.Bytes},{process.WorkingSet64},{output}"));
            }
            finally { Study.Value = null; }
        }
        Console.WriteLine("PASS balloon timing, mask/preview/Fit/review parity, geometry and cancellation");
    }
}

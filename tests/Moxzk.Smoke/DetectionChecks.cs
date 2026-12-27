using System.Collections.Immutable;
using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class DetectionChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private static void Reject<T>(Action action) where T : Exception
    { try { action(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!;
        Check(button.IsEffectivelyEnabled, "Disabled detection button: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
    }
    private static void Frame(MainWindow window, string? artifacts, string name)
    {
        if (artifacts is null) return;
        Directory.CreateDirectory(artifacts); Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(artifacts, name + ".png"), PngBitmapEncoderOptions.Default);
    }
    private sealed class NoCloud : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => throw new InvalidOperationException("Detection sent a cloud request.");
    }

    public static void Run(string? artifacts)
    {
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-detection-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            using var bitmap = new SKBitmap(600, 400); bitmap.Erase(SKColors.White);
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            var page = new PageDocument(Guid.NewGuid(), "same.png", png.ToArray(), 600, 400, [])
            { Regions = [new(Guid.NewGuid(), 20, 20, 100, 50, "original source")] };
            Model(page);
            Check(LocalDetection.Overlaps(new(0, 0, 100, 100, 1), new(10, 10, 20, 20, 1)) &&
                !LocalDetection.Overlaps(new(0, 0, 100, 100, 1), new(110, 110, 20, 20, 1)), "Duplicate filtering broke containment or disjoint boxes.");
            DetachedDeduplication();
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            Reject<OperationCanceledException>(() => UiPump.Wait(LocalDetection.DetectAsync(page, cancelled.Token)));
            Reject<DetectionException>(() => UiPump.Wait(LocalDetection.DetectAsync(page with { Artwork = Array.Empty<byte>() })));
            Reject<DetectionException>(() => UiPump.Wait(LocalDetection.DetectAsync(page with { PixelHeight = 6000 })));
            if (Environment.GetEnvironmentVariable("MOXZK_DETECTION_TEST_MODEL") is { Length: > 0 } model)
            { using var input = File.OpenRead(model); UiPump.Wait(LocalDetection.InstallModelAsync(input)); }
            if (!File.Exists(LocalDetection.ModelPath))
            { Console.WriteLine("SKIP: real detector/window checks need the pinned model installed or MOXZK_DETECTION_TEST_MODEL."); return; }
            var before = File.ReadAllBytes(LocalDetection.ModelPath);
            Reject<DetectionException>(() => UiPump.Wait(LocalDetection.InstallModelAsync(new MemoryStream([1, 2, 3]))));
            Check(File.ReadAllBytes(LocalDetection.ModelPath).SequenceEqual(before), "Rejected installation replaced the working detector.");
            var none = UiPump.Wait(LocalDetection.DetectAsync(page));
            Check(none.IsEmpty, "The detector invented regions on a blank image.");
            ChineseFixtureDetection();
            JapaneseFixtureDetection();
            Reject<DetectionException>(() => UiPump.Wait(LocalDetection.DetectAsync(page with { Artwork = new byte[] { 1, 2, 3 } })));
            Reject<DetectionException>(() => UiPump.Wait(LocalDetection.DetectAsync(page with { PixelWidth = 601 })));
            if ((Environment.GetEnvironmentVariable("MOXZK_PROCESSING_TEST_IMAGE") ?? Environment.GetEnvironmentVariable("MOXZK_TRANSLATION_TEST_IMAGE")) is not { Length: > 0 } ownerImage)
            { Console.WriteLine("SKIP: owner-page detection needs MOXZK_TRANSLATION_TEST_IMAGE."); return; }
            using var inputImage = File.OpenRead(ownerImage);
            using var owner = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(ownerImage), inputImage));
            var regions = UiPump.Wait(LocalDetection.DetectAsync(owner.Document));
            Check(regions.Length >= 3 && regions.Length <= 20 && regions.All(r => r.Width >= 2 && r.Height >= 2 && r.X + r.Width <= owner.Document.PixelWidth && r.Y + r.Height <= owner.Document.PixelHeight), "Real detector did not produce several bounded dialogue crops on the supplied page.");
            Console.WriteLine($"PASS: actual pinned detector found {regions.Length} text candidates on the supplied page.");
            Window(owner.Document, regions, directory, artifacts);
            Console.WriteLine("PASS: reviewed detection, local model validation, candidate selection/order, duplicate exclusion, navigation/insertion, cancellation/stale lifetime, history, project and PNG export.");
        }
        finally
        {
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) || !Path.GetFileName(directory).StartsWith("moxzk-detection-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe detection check cleanup.");
            Directory.Delete(directory, true);
        }
    }

    private static void DetachedDeduplication()
    {
        static TextQuadrilateral Quad(double x, double y, double w, double h) =>
            new(new(x, y), new(x + w, y), new(x + w, y + h), new(x, y + h));

        // Outer polygon enclosing a tight detector FreeText box (IoU < 0.5) must be deduplicated
        // without bloating or replacing the cleaner inner box.
        var tight = new DetectedRegion(1034, 942, 140, 167, .87f) { Kind = TextRegionKind.FreeText };
        var bloated = new DetectedRegion(986, 899, 224, 244, .65f)
        {
            Kind = TextRegionKind.FreeText, TextShape = Quad(986, 899, 224, 244)
        };
        var kept = new List<DetectedRegion> { tight };
        LocalDetection.MergeDetachedCandidate(kept, [], [], bloated);
        Check(kept.Count == 1 && kept[0] == tight, "Nested outer FreeText polygon duplicated or bloated a tighter detector box.");

        // Closely matching polygon (IoU >= 0.5) upgrades a TextShape-less FreeText box while preserving confidence.
        var detectorBox = new DetectedRegion(1113, 807, 242, 653, .65f) { Kind = TextRegionKind.FreeText };
        var matchingPoly = new DetectedRegion(1082, 777, 295, 681, .65f)
        {
            Kind = TextRegionKind.FreeText, TextShape = Quad(1082, 777, 295, 681)
        };
        var upgraded = new List<DetectedRegion> { detectorBox };
        LocalDetection.MergeDetachedCandidate(upgraded, [], [], matchingPoly);
        Check(upgraded.Count == 1 && upgraded[0].TextShape is not null && upgraded[0].Confidence == .65f,
            "Closely matching FreeText polygon failed to attach TextShape cleanly.");

        // Nested detached polygons in either arrival order (inner-then-outer or outer-then-inner) deduplicate to one box.
        var innerPoly = new DetectedRegion(402, 0, 21, 165, .65f) { Kind = TextRegionKind.FreeText, TextShape = Quad(402, 0, 21, 165) };
        var outerPoly = new DetectedRegion(400, 0, 46, 166, .65f) { Kind = TextRegionKind.FreeText, TextShape = Quad(400, 0, 46, 166) };
        var innerFirst = new List<DetectedRegion> { innerPoly };
        LocalDetection.MergeDetachedCandidate(innerFirst, [], [], outerPoly);
        Check(innerFirst.Count == 1, "Outer FreeText polygon was not suppressed over an already-kept inner polygon.");
        var outerFirst = new List<DetectedRegion> { outerPoly };
        LocalDetection.MergeDetachedCandidate(outerFirst, [], [], innerPoly);
        Check(outerFirst.Count == 1, "Inner FreeText polygon was not suppressed inside an already-kept outer polygon.");

        // Candidate enclosing an existing accepted region or balloon must be suppressed, while disjoint FreeText stays.
        var accepted = new SourceRegion(Guid.NewGuid(), 1034, 942, 140, 167);
        var againstAccepted = new List<DetectedRegion>();
        LocalDetection.MergeDetachedCandidate(againstAccepted, [accepted], [], bloated);
        Check(againstAccepted.Count == 0, "Detached polygon duplicated an existing accepted region it enclosed.");

        var balloon = new BalloonBounds(100, 100, 120, 200);
        var aroundBalloon = new DetectedRegion(80, 80, 200, 240, .65f) { Kind = TextRegionKind.FreeText, TextShape = Quad(80, 80, 200, 240) };
        var separate = new DetectedRegion(400, 100, 120, 180, .65f) { Kind = TextRegionKind.FreeText, TextShape = Quad(400, 100, 120, 180) };
        var mixed = new List<DetectedRegion>();
        LocalDetection.MergeDetachedCandidate(mixed, [], [balloon], aroundBalloon);
        LocalDetection.MergeDetachedCandidate(mixed, [], [balloon], separate);
        Check(mixed.Count == 1 && mixed[0] == separate, "Balloon containment check suppressed a disjoint FreeText or kept a balloon duplicate.");

        // Multi-column vertical FreeText box must not be shrunk to a single-column polygon even when
        // one column alone has IoU >= 0.5 with the full detector box (05_5.webp / 24_24.webp regression).
        var multiColDetector = new DetectedRegion(759, 1661, 147, 384, .881f) { Kind = TextRegionKind.FreeText };
        var leftColPoly = new DetectedRegion(764, 1648, 79, 232, .65f) { Kind = TextRegionKind.FreeText, TextShape = Quad(764, 1648, 79, 232) };
        var rightColPoly = new DetectedRegion(819, 1653, 77, 392, .65f) { Kind = TextRegionKind.FreeText, TextShape = Quad(819, 1653, 77, 392) };
        var leftFirst = new List<DetectedRegion> { multiColDetector };
        LocalDetection.MergeDetachedCandidates(leftFirst, [], [], [leftColPoly, rightColPoly]);
        Check(leftFirst.Count == 1 && leftFirst[0] == multiColDetector,
            "Multi-column vertical FreeText box was shrunk by a single-column polygon (left-first).");
        var rightFirst = new List<DetectedRegion> { multiColDetector };
        LocalDetection.MergeDetachedCandidates(rightFirst, [], [], [rightColPoly, leftColPoly]);
        Check(rightFirst.Count == 1 && rightFirst[0] == multiColDetector,
            "Multi-column vertical FreeText box was shrunk by a single-column polygon (right-first).");

        // Multi-line horizontal FreeText box must likewise be preserved whole.
        var multiLineDetector = new DetectedRegion(220, 592, 365, 136, .355f) { Kind = TextRegionKind.FreeText };
        var topLinePoly = new DetectedRegion(215, 596, 113, 66, .65f) { Kind = TextRegionKind.FreeText, TextShape = Quad(215, 596, 113, 66) };
        var bottomLinePoly = new DetectedRegion(238, 654, 362, 73, .65f) { Kind = TextRegionKind.FreeText, TextShape = Quad(238, 654, 362, 73) };
        var multiLineKept = new List<DetectedRegion> { multiLineDetector };
        LocalDetection.MergeDetachedCandidates(multiLineKept, [], [], [topLinePoly, bottomLinePoly]);
        Check(multiLineKept.Count == 1 && multiLineKept[0] == multiLineDetector,
            "Multi-line horizontal FreeText box was shrunk by a single-line polygon.");

        // Disjoint sibling column outside the detector box is still kept.
        var disjointCol = new DetectedRegion(680, 1660, 58, 198, .65f) { Kind = TextRegionKind.FreeText, TextShape = Quad(680, 1660, 58, 198) };
        var withDisjoint = new List<DetectedRegion> { rightColPoly };
        LocalDetection.MergeDetachedCandidates(withDisjoint, [], [], [disjointCol]);
        Check(withDisjoint.Count == 2 && withDisjoint[1] == disjointCol,
            "Disjoint vertical column was not kept alongside an existing FreeText region.");

        // A polygon suppressed by a balloon must not prevent another valid single-polygon upgrade.
        var singleWithBalloon = new List<DetectedRegion> { detectorBox };
        var balloonBound = new BalloonBounds(1050, 750, 100, 100);
        var suppressedByBalloon = new DetectedRegion(1060, 760, 80, 80, .65f) { Kind = TextRegionKind.FreeText, TextShape = Quad(1060, 760, 80, 80) };
        LocalDetection.MergeDetachedCandidates(singleWithBalloon, [], [balloonBound], [suppressedByBalloon, matchingPoly]);
        Check(singleWithBalloon.Count == 1 && singleWithBalloon[0].TextShape is not null,
            "Balloon-suppressed polygon blocked a valid single-polygon TextShape upgrade.");

        // A candidate overlapping two initial detector boxes counts against both.
        var boxA = new DetectedRegion(100, 100, 100, 200, .8f) { Kind = TextRegionKind.FreeText };
        var boxB = new DetectedRegion(190, 100, 100, 200, .8f) { Kind = TextRegionKind.FreeText };
        var bridge = new DetectedRegion(120, 120, 150, 60, .65f) { Kind = TextRegionKind.FreeText, TextShape = Quad(120, 120, 150, 60) };
        var onlyB = new DetectedRegion(195, 105, 95, 190, .65f) { Kind = TextRegionKind.FreeText, TextShape = Quad(195, 105, 95, 190) };
        var twoBoxes = new List<DetectedRegion> { boxA, boxB };
        LocalDetection.MergeDetachedCandidates(twoBoxes, [], [], [bridge, onlyB]);
        Check(twoBoxes.Count == 2 && twoBoxes[0] == boxA && twoBoxes[1] == boxB,
            "Shared overlapping candidate failed to guard the second detector box from shrinking.");
    }

    private static void JapaneseFixtureDetection()
    {
        var mzkPath = Path.Combine("tests", "27-12-69-2.mzk");
        if (!File.Exists(mzkPath)) return;

        static double Coverage(IReadOnlyList<DetectedRegion> regions, double x, double y, double w, double h)
        {
            var area = w * h;
            return regions.Max(r =>
            {
                var ix = Math.Max(0, Math.Min(r.X + r.Width, x + w) - Math.Max(r.X, x));
                var iy = Math.Max(0, Math.Min(r.Y + r.Height, y + h) - Math.Max(r.Y, y));
                return area > 0 ? ix * iy / area : 0;
            });
        }

        using var zip = ZipFile.OpenRead(mzkPath);
        static byte[] ReadEntry(ZipArchive archive, string entryName)
        {
            var entry = archive.GetEntry(entryName) ?? throw new InvalidOperationException("Missing archive entry: " + entryName);
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }

        // Page 4 (05_5.webp): two parallel vertical columns (あの時のあのコ… and 元気かな).
        var page4Bytes = ReadEntry(zip, "artwork/a9cf5132f9484315aa879a85379b9110.image");
        using (var bmp4 = SKBitmap.Decode(page4Bytes))
        {
            var doc4 = new PageDocument(Guid.NewGuid(), "05_5.webp", page4Bytes, bmp4.Width, bmp4.Height, []);
            var regions4 = UiPump.Wait(LocalDetection.DetectAsync(doc4));
            var freeText4 = regions4.Where(r => r.Kind == TextRegionKind.FreeText && r.Balloon is null).ToArray();
            var rightCov = Coverage(freeText4, 819, 1653, 77, 392);
            var leftCov = Coverage(freeText4, 784, 1682, 47, 182);
            Check(freeText4.Length == 1 && rightCov >= .95 && leftCov >= .95,
                $"Expected both vertical columns on 05_5.webp covered by one FreeText box (count={freeText4.Length}, right={rightCov:F2}, left={leftCov:F2}).");
        }

        // Page 24 (24_24.webp): two parallel vertical columns (村野君がいるもの).
        var page24Bytes = ReadEntry(zip, "artwork/2ffa27f306a34651b924df1c4943550f.image");
        using (var bmp24 = SKBitmap.Decode(page24Bytes))
        {
            var doc24 = new PageDocument(Guid.NewGuid(), "24_24.webp", page24Bytes, bmp24.Width, bmp24.Height, []);
            var regions24 = UiPump.Wait(LocalDetection.DetectAsync(doc24));
            var freeText24 = regions24.Where(r => r.Kind == TextRegionKind.FreeText && r.Balloon is null).ToArray();
            var leftCov = Coverage(freeText24, 278, 1787, 72, 203);
            var rightCov = Coverage(freeText24, 329, 1781, 81, 210);
            Check(leftCov >= .90 && rightCov >= .90,
                $"Expected both vertical columns on 24_24.webp covered (left={leftCov:F2}, right={rightCov:F2}).");
        }
        Console.WriteLine("PASS: Japanese multi-column vertical FreeText preserved on 05_5.webp and 24_24.webp.");
    }

    private static void ChineseFixtureDetection()
    {
        var page10 = Path.Combine("tests", "fixtures", "Image Chinese", "12_11.webp");
        if (File.Exists(page10))
        {
            var bytes = File.ReadAllBytes(page10);
            using var bmp = SKBitmap.Decode(bytes);
            var doc = new PageDocument(Guid.NewGuid(), "12_11.webp", bytes, bmp.Width, bmp.Height, []);
            var regions = UiPump.Wait(LocalDetection.DetectAsync(doc));
            var cluster = new DetectedRegion(986, 899, 224, 244, 1);
            var overlappingCluster = regions.Where(r => LocalDetection.Overlaps(r, cluster)).ToArray();
            Check(overlappingCluster.Length == 1,
                $"Expected 1 deduplicated FreeText box for page 10 vertical text cluster, got {overlappingCluster.Length}.");
        }

        var page4 = Path.Combine("tests", "fixtures", "Image Chinese", "06_5.webp");
        if (File.Exists(page4))
        {
            var bytes = File.ReadAllBytes(page4);
            using var bmp = SKBitmap.Decode(bytes);
            var doc = new PageDocument(Guid.NewGuid(), "06_5.webp", bytes, bmp.Width, bmp.Height, []);
            var regions = UiPump.Wait(LocalDetection.DetectAsync(doc));
            var balloons = regions.Count(r => r.Kind == TextRegionKind.Balloon);
            var freeTexts = regions.Count(r => r.Kind == TextRegionKind.FreeText);
            Check(balloons >= 7 && freeTexts <= 5,
                $"Expected speedline FreeText suppression on page 4 while preserving balloons (balloons={balloons}, freeText={freeTexts}).");
        }
    }

    private static void Model(PageDocument page)
    {
        var doc = new EditorDocument(); doc.LoadProject([page]);
        var target = new DetectionTarget(doc.DocumentId, page);
        var region = new SourceRegion(Guid.NewGuid(), 150, 60, 100, 60);
        Check(!doc.TryAddDetectedRegions(target, []) && !doc.TryAddDetectedRegions(target, [region with { X = double.NaN }]) &&
            !doc.TryAddDetectedRegions(target, [region with { Width = 900 }]) && !doc.TryAddDetectedRegions(target, [region with { Source = "bad" }]) &&
            !doc.TryAddDetectedRegions(target, [region, region]) && !doc.CanUndo, "Invalid detector results mutated history.");
        doc.SelectRegion(page.Regions[0].Id); doc.UpdateSource("manual correction");
        doc.AddText(200, 200); doc.UpdateText(doc.SelectedText! with { Text = "คำแปลเดิม", FontSize = 24, Bold = true });
        var lettering = doc.SelectedText!;
        Check(doc.IsCurrentDetectionTarget(target), "Accepted-source correction invalidated unrelated detection geometry.");
        var other = page with { Id = Guid.NewGuid(), Regions = [] }; doc.AddPages([other], page.Id); doc.MovePage(other.Id, 1); doc.SelectPage(other.Id);
        var first = doc.Pages.First(p => p.Id == page.Id);
        Check(doc.TryAddDetectedRegions(target, [region]) && doc.SelectedPageId == other.Id && doc.Pages[0].Regions[0].Source == "manual correction" && doc.Pages[0].Regions[^1] == region && doc.Pages[0].Texts[0] == lettering, "Detection redirected, replaced old work or stole selection.");
        doc.Undo(); Check(doc.Pages[0] == first, "Detection was not one Undo step.");
        doc.Redo(); Check(doc.Pages[0].Regions[^1] == region, "Detection redo lost candidate identity.");
        Check(!doc.TryAddDetectedRegions(target, [region with { Id = Guid.NewGuid() }]), "Changed region geometry accepted old detection.");
        doc.LoadProject([page]); Check(!doc.TryAddDetectedRegions(target, [region]), "Old document detection entered a replacement project.");
    }

    private static void Window(PageDocument page, ImmutableArray<DetectedRegion> detected, string directory, string? artifacts)
    {
        var existing = detected[0];
        page = page with { Regions = [new(Guid.NewGuid(), existing.X, existing.Y, existing.Width, existing.Height, "accepted source")] };
        var other = page with { Id = Guid.NewGuid(), Regions = [] };
        using var http = new HttpClient(new NoCloud()); var store = new TranslationSettingsStore(directory);
        var window = new MainWindow(store, new GoogleApiClient(http)); window.Show();
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page)), UiPump.Wait(ImageImport.DecodeAsync(other))]);
        var doc = window.Document; doc.SelectPage(page.Id); doc.MarkSaved(doc.CaptureSnapshot());
        Click(window, "DetectButton");
        Check(!doc.IsDirty && !window.FindControl<Button>("DetectionApplyButton")!.IsEnabled, "Opening detection edited content or enabled empty acceptance.");
        Frame(window, artifacts, "detection-config");
        var task = window.DetectCurrentPageAsync();
        Check(!window.FindControl<Border>("DetectionPrompt")!.IsVisible && window.FindControl<Control>("WorkspaceSurface")!.IsEnabled, "Detection blocked navigation.");
        var inserted = other with { Id = Guid.NewGuid() };
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(inserted))], page.Id); doc.MovePage(page.Id, 2); doc.SelectPage(other.Id);
        doc.MarkSaved(doc.CaptureSnapshot());
        UiPump.Wait(task);
        var prompt = window.FindControl<Border>("DetectionPrompt")!;
        Check(prompt.IsVisible && !doc.IsDirty && doc.SelectedPageId == other.Id, "Detection suggestions mutated content or redirected navigation.");
        var list = window.FindControl<ListBox>("DetectionResults")!;
        var choices = list.Items.OfType<DetectionChoice>().ToArray();
        Check(choices.Length == detected.Length - 1 && choices.All(c => !LocalDetection.Overlaps(c.Box, existing)), "Detection duplicated an existing accepted source region.");
        Frame(window, artifacts, "detection-review");
        var preview = window.FindControl<DetectionPreview>("DetectionImage")!;
        byte[] PreviewPixels()
        {
            using var frame = new RenderTargetBitmap(new PixelSize((int)preview.Bounds.Width, (int)preview.Bounds.Height)); frame.Render(preview);
            using var bytes = new MemoryStream(); frame.Save(bytes, PngBitmapEncoderOptions.Default); return bytes.ToArray();
        }
        var originalPreview = PreviewPixels();
        var anchor = preview.TranslatePoint(new Point(preview.Bounds.Width / 2, preview.Bounds.Height / 2), window)!.Value;
        window.MouseWheel(anchor, new Vector(0, 4)); Dispatcher.UIThread.RunJobs();
        Check(!PreviewPixels().SequenceEqual(originalPreview), "Pointer-wheel zoom did not change the actual review image.");
        window.MouseDown(anchor, MouseButton.Right); window.MouseMove(anchor + new Vector(40, 20), RawInputModifiers.RightMouseButton); window.MouseUp(anchor + new Vector(40, 20), MouseButton.Right);
        preview.Focus(); window.KeyPress(Key.D0, RawInputModifiers.Control, PhysicalKey.None, null); window.KeyRelease(Key.D0, RawInputModifiers.Control, PhysicalKey.None, null);
        Check(PreviewPixels().SequenceEqual(originalPreview), "Keyboard fit did not restore the zoomed/panned preview.");
        Click(window, "DetectionNoneButton"); Check(!window.FindControl<Button>("DetectionApplyButton")!.IsEnabled && list.Items.OfType<DetectionChoice>().All(c => !c.Included), "Deselect-all did not gate acceptance.");
        Click(window, "DetectionAllButton");
        list.SelectedIndex = 0; var moved = (DetectionChoice)list.SelectedItem!; Click(window, "DetectionDownButton");
        Check(ReferenceEquals(list.Items[1], moved), "Reading order did not follow the move action.");
        var excluded = list.Items.OfType<DetectionChoice>().Last();
        list.ScrollIntoView(excluded);
        Dispatcher.UIThread.RunJobs();
        var checkbox = list.GetVisualDescendants().OfType<CheckBox>().First(c => ReferenceEquals(c.DataContext, excluded));
        checkbox.IsChecked = false; checkbox.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(!excluded.Included, "Native checkbox did not exclude a detected crop.");
        choices = list.Items.OfType<DetectionChoice>().Where(c => c.Included).ToArray();
        window.Width = 1100; window.Height = 650; Dispatcher.UIThread.RunJobs(); Frame(window, artifacts, "detection-compact");
        foreach (var name in new[] { "DetectionCancelButton", "DetectionApplyButton", "DetectionResults", "DetectionImage" })
        {
            var control = window.FindControl<Control>(name)!; var origin = control.TranslatePoint(default, window)!.Value;
            Check(origin.Y >= 0 && origin.Y + control.Bounds.Height <= window.Bounds.Height && control.Bounds.Width > 0, "Compact detection control clipped: " + name);
        }
        var path = Path.Combine(directory, "detected.moxzk"); Click(window, "DetectionApplyButton");
        var accepted = doc.Pages.Single(p => p.Id == page.Id);
        Check(!prompt.IsVisible && accepted.Regions.Length == choices.Length + 1 && accepted.Regions[0] == page.Regions[0] &&
            accepted.Regions.Skip(1).Select(r => (r.X, r.Y, r.Width, r.Height)).SequenceEqual(choices.Select(c => (c.Box.X, c.Box.Y, c.Box.Width, c.Box.Height))) && doc.SelectedPageId == other.Id, "Acceptance lost selection, checked scope or chosen order.");
        doc.Undo(); Check(doc.Pages.Single(p => p.Id == page.Id).Regions.SequenceEqual(page.Regions), "Detection undo removed older page work.");
        doc.Redo(); Check(doc.Pages.Single(p => p.Id == page.Id).Regions.SequenceEqual(accepted.Regions), "Detection redo changed frame identities.");
        UiPump.Wait(window.SaveProjectToAsync(path)); var stored = UiPump.Wait(ProjectFile.LoadAsync(path)).Pages;
        Check(stored.Single(p => p.Id == page.Id).Regions.SequenceEqual(accepted.Regions), "Accepted detection did not survive save/open.");
        using (var image = UiPump.Wait(ImageImport.DecodeAsync(accepted)))
        {
            var output = Path.Combine(directory, "detected.png"); UiPump.Wait(PageExport.PngAsync(output, accepted, image.Image));
            var baseline = Path.Combine(directory, "original.png"); UiPump.Wait(PageExport.PngAsync(baseline, accepted with { Regions = [] }, image.Image));
            Check(File.ReadAllBytes(output).SequenceEqual(File.ReadAllBytes(baseline)), "Detection overlays entered PNG export.");
        }
        UiPump.Wait(window.ReadPagesAsync(new HashSet<Guid> { page.Id }));
        Check(window.FindControl<Border>("OcrPrompt")!.IsVisible, "Detected regions did not enter the existing reviewed OCR flow.");
        Click(window, "ApplyAllOcrButton"); Click(window, "CancelOcrReviewButton");
        var read = doc.Pages.Single(p => p.Id == page.Id).Regions;
        var first = HardTestFixtures.Page(1);
        // The older owner-provided fixture and the numbered chapter use different dialogue.
        string[] expected = File.Exists(first) && page.Artwork.Span.SequenceEqual(File.ReadAllBytes(first))
            ? ["CHAIRMAN", "WORKED UP", "NO JOKE"] : ["AWAKE"];
        Check(read.Skip(1).Any(r => expected.Any(phrase => r.Source.Replace('\n', ' ').Contains(phrase, StringComparison.OrdinalIgnoreCase))) &&
            read[0].Source == "accepted source", "Real OCR on detected crops failed or replaced accepted source.");
        UiPump.Wait(window.SaveProjectToAsync(path));
        doc.SelectPage(other.Id); Click(window, "DetectButton");
        using (var cancellation = new CancellationTokenSource())
        { var pending = window.DetectCurrentPageAsync(cancellation.Token); cancellation.Cancel(); UiPump.Wait(pending); }
        Check(!prompt.IsVisible && !doc.IsDirty && window.FindControl<Button>("DetectButton")!.IsEnabled, "Cancelled detection left a modal/dirty state.");
        Click(window, "DetectButton"); var removedTask = window.DetectCurrentPageAsync(); doc.RemovePage(other.Id); doc.Undo(); UiPump.Wait(removedTask);
        Check(!prompt.IsVisible, "Removing and restoring a page revived cancelled detection.");
        doc.SelectPage(page.Id); Click(window, "DetectButton"); UiPump.Wait(window.DetectCurrentPageAsync());
        doc.SelectRegion(doc.SelectedPage!.Regions[0].Id); var old = doc.SelectedRegion!; doc.UpdateRegion(old with { X = Math.Max(0, old.X - 1) }); doc.Undo();
        Check(!window.FindControl<Button>("DetectionApplyButton")!.IsEnabled, "Undo revived invalidated preview geometry."); Click(window, "DetectionCancelButton");
        doc.SelectPage(other.Id); Click(window, "DetectButton"); var replacement = window.DetectCurrentPageAsync(); doc.LoadProject([other]); UiPump.Wait(replacement);
        Check(!prompt.IsVisible && !doc.IsDirty, "Replacement project received pending detection.");
        Click(window, "DetectButton");
        var cancelPan = preview.TranslatePoint(new Point(preview.Bounds.Width / 2, preview.Bounds.Height / 2), window)!.Value;
        IPointer? panPointer = null;
        preview.AddHandler(InputElement.PointerPressedEvent, (_, e) => panPointer = e.Pointer, handledEventsToo: true);
        window.MouseDown(cancelPan, MouseButton.Right);
        Check(panPointer?.Captured == preview, "Right-button panning did not capture the preview pointer.");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null); window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
        Check(panPointer is { Captured: null }, "Escape did not release the preview pointer while the pan button was held.");
        window.MouseUp(cancelPan, MouseButton.Right);
        Check(!prompt.IsVisible && window.FindControl<Control>("WorkspaceSurface")!.IsEnabled && !doc.IsDirty,
            "Escape failed to cancel detection review without editing the page.");

        // The next pointer click must reach the visible workflow entry, even after a cancelled pan.
        var singleStep = window.FindControl<Button>("GuidedSingleStep")!;
        ClickVisible(singleStep);
        var flyout = (MenuFlyout)singleStep.Flyout!;
        Check(flyout.IsOpen, "The next pointer click did not open the visible single-step menu.");
        var detect = flyout.Items.OfType<MenuItem>().Single(item => item.Name == "GuidedSingleDetect");
        ClickVisible(detect);
        UiPump.Until(() => doc.SelectedPage?.Regions.Length == detected.Length);
        Check(!flyout.IsOpen && doc.SelectedPageId == other.Id && doc.SelectedPage!.Regions.All(region => region.Source.Length == 0),
            "Detect from the workspace menu did not apply real candidates to the expected page.");
        doc.Undo();
        Check(doc.SelectedPage!.Regions.IsEmpty && !doc.IsDirty, "Undo did not restore the page after Detect from the workspace menu.");
        doc.MarkSaved(doc.CaptureSnapshot()); window.Close();
        UiPump.Until(() => !window.IsVisible);

        static void ClickVisible(Control control)
        {
            var root = TopLevel.GetTopLevel(control) ?? throw new InvalidOperationException($"{control.Name} has no visual root.");
            root.UpdateLayout();
            Check(control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.Bounds is { Width: > 0, Height: > 0 },
                $"{control.Name} is not a visible and enabled workspace action.");
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
            root.MouseDown(point, MouseButton.Left);
            root.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
    }
}

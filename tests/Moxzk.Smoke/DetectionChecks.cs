using System.Collections.Immutable;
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
        Check(doc.Pages.Single(p => p.Id == page.Id).Regions.Any(r => r.Source.Contains("AWAKE", StringComparison.OrdinalIgnoreCase)) &&
            doc.Pages.Single(p => p.Id == page.Id).Regions[0].Source == "accepted source", "Real OCR on detected crops failed or replaced accepted source.");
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

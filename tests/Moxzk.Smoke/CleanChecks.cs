using System.Collections.Immutable;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Moxzk.Desktop;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class CleanChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private static void Reject<T>(Action action) where T : Exception
    { try { action(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }

    public static void Run(string? artifacts)
    {
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-clean-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var source = new SKBitmap(360, 280);
            using (var canvas = new SKCanvas(source))
            using (var paint = new SKPaint { Color = SKColors.Black })
            { canvas.Clear(SKColors.White); canvas.DrawRect(140, 110, 70, 40, paint); }
            using var png = source.Encode(SKEncodedImageFormat.Png, 100);
            var page = new PageDocument(Guid.NewGuid(), "Clean fixture.png", png.ToArray(), 360, 280, [])
            { Regions = [new(Guid.NewGuid(), 130, 100, 100, 70, "accepted source")] };
            var area = UiPump.Wait(LocalClean.PrepareAsync(page, page.Regions[0]));
            FlatFill(page, area, directory);
            Reject<CleanException>(() => UiPump.Wait(LocalClean.PrepareAsync(page, page.Regions[0] with { X = double.NaN })));
            Reject<CleanException>(() => UiPump.Wait(LocalClean.PrepareAsync(page with { PixelWidth = 361 }, page.Regions[0])));
            Reject<CleanException>(() => UiPump.Wait(LocalClean.GenerateAsync(area, new byte[area.Width * area.Height])));
            using (var ct = new CancellationTokenSource())
            { ct.Cancel(); Reject<OperationCanceledException>(() => UiPump.Wait(LocalClean.GenerateAsync(area, [], ct.Token))); }

            // All installations run pixel/history/format checks; native inference is opt-in when models are provisioned.
            var pixels = new SKBitmap(area.Width, area.Height);
            pixels.Erase(SKColors.Transparent);
            for (var y = 100 - area.Y; y < 160 - area.Y; y++)
            for (var x = 130 - area.X; x < 220 - area.X; x++) pixels.SetPixel(x, y, SKColors.White);
            using (pixels)
            using (var encoded = pixels.Encode(SKEncodedImageFormat.Png, 100))
            {
                var patch = new CleanPatch(Guid.NewGuid(), area.X, area.Y, area.Width, area.Height, encoded.ToArray());
                Model(page, patch);
                Files(page, patch, directory);
            }
            if (Environment.GetEnvironmentVariable("MOXZK_CLEAN_TEST_MODEL") == "1") Window(page, directory, artifacts);
            else Console.WriteLine("SKIP: native Clean inference/window checks; set MOXZK_CLEAN_TEST_MODEL=1 after provisioning the pinned model.");
            OwnerPage(directory, artifacts);
            Console.WriteLine("PASS: Clean target/history, independent original artwork, patch composition, v1/v2/v3 compatibility, strict patch archives and PNG/ZIP export.");
        }
        finally
        {
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) ||
                !Path.GetFileName(directory).StartsWith("moxzk-clean-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe Clean cleanup.");
            Directory.Delete(directory, true);
        }
    }

    private static void FlatFill(PageDocument page, CleanArea area, string directory)
    {
        var region = page.Regions[0] with { Balloon = new(100, 75, 140, 110) };
        var mask = new byte[area.Width * area.Height];
        for (var y = 110 - area.Y; y < 150 - area.Y; y++)
            Array.Fill(mask, (byte)255, y * area.Width + 140 - area.X, 70);
        var filled = FlatBalloonFill.TryCreate(area, region, mask, default);
        Check(filled is not null, "Flat balloon was routed to LaMa.");
        var automatic = UiPump.Wait(LocalClean.GenerateForDetectedTextAsync(area, region, mask, default));
        Check(automatic.Patch.Image.Span.SequenceEqual(filled!.Patch.Image.Span), "Automatic Clean did not apply the flat patch.");
        using var patch = SKBitmap.Decode(filled!.Patch.Image.ToArray());
        var sampleX = 170 - area.X; var sampleY = 130 - area.Y;
        Check(patch.GetPixel(sampleX, sampleY) == SKColors.White && patch.GetPixel(sampleX, 100 - area.Y).Alpha == 0,
            "Flat fill changed pixels outside its mask or did not match the background.");
        Check(FlatBalloonFill.TryCreate(area, page.Regions[0], mask, default) is null &&
            FlatBalloonFill.TryCreate(area, region with { Balloon = new(139, 110, 72, 42) }, mask, default) is null,
            "Flat fill accepted an unknown balloon or a mask touching the balloon bounds.");

        var balloon = region with { Kind = TextRegionKind.Balloon };
        var crop = CleanInferenceCrop.TryCreate(area, balloon, mask, default);
        Check(crop is not null && crop.Area.Width < area.Width && crop.Area.Height < area.Height,
            "The interior balloon did not get a smaller inference crop.");
        var offsetX = crop!.Area.X - area.X;
        var offsetY = crop.Area.Y - area.Y;
        for (var y = 0; y < crop.Area.Height; y++)
            Check(crop.Mask.AsSpan(y * crop.Area.Width, crop.Area.Width).SequenceEqual(
                mask.AsSpan((offsetY + y) * area.Width + offsetX, crop.Area.Width)), "The inference crop shifted its source mask.");
        Check(crop.Mask.Count(p => p != 0) == mask.Count(p => p != 0) &&
            CleanInferenceCrop.TryCreate(area, balloon with { Balloon = new(139, 110, 72, 42) }, mask, default) is null &&
            CleanInferenceCrop.TryCreate(area, balloon with { Kind = TextRegionKind.SoundEffect }, mask, default) is null,
            "An edge mask or sound effect lost context, or cropping clipped the mask.");

        using var textured = SKBitmap.Decode(area.Image);
        for (var x = 130 - area.X; x < 220 - area.X; x++)
            for (var y = 105 - area.Y; y < 110 - area.Y; y++)
                textured.SetPixel(x, y, SKColors.Gray);
        using var texturedPng = textured.Encode(SKEncodedImageFormat.Png, 100);
        Check(FlatBalloonFill.TryCreate(area with { Image = texturedPng.ToArray() }, region, mask, default) is null,
            "Flat fill accepted texture touching the text mask.");
        Check(CleanInferenceCrop.TryCreate(area with { Image = texturedPng.ToArray() }, balloon, mask, default) is null,
            "Adaptive inference discarded context for artwork touching the mask.");
        for (var y = 0; y < textured.Height; y++)
            for (var x = 0; x < textured.Width; x++)
            {
                var shade = (byte)(255 - 48 * x / textured.Width);
                textured.SetPixel(x, y, new SKColor(shade, shade, shade));
            }
        using var gradientPng = textured.Encode(SKEncodedImageFormat.Png, 100);
        Check(FlatBalloonFill.TryCreate(area with { Image = gradientPng.ToArray() }, region, mask, default) is null,
            "Flat fill accepted a gradient through its text crop.");

        var doc = new EditorDocument();
        doc.LoadProject([page with { Regions = [region] }]);
        var path = Path.Combine(directory, "balloon-clean.moxzk");
        UiPump.Wait(ProjectFile.SaveAsync(path, doc.CaptureSnapshot()));
        Check(UiPump.Wait(ProjectFile.LoadAsync(path)).Pages[0].Regions[0].Balloon == region.Balloon,
            "Save/reopen lost detected balloon geometry.");
        doc.SelectRegion(region.Id);
        doc.UpdateRegion(region with { X = 5 });
        Check(doc.SelectedRegion!.Balloon is null, "A frame moved out of its balloon kept stale geometry.");
        doc.Undo();
        Check(doc.SelectedRegion!.Balloon == region.Balloon, "Undo did not restore balloon geometry.");
        Console.WriteLine("PASS: flat-balloon mask containment, texture fallback, persistence and geometry Undo.");
    }

    public static void FlatFillHardTest(string artifacts)
    {
        Directory.CreateDirectory(artifacts);
        var filled = 0; var fallback = 0; var verifiedFallback = false;
        foreach (var path in HardTestFixtures.Sample())
        {
            using var stream = File.OpenRead(path);
            using var image = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(path), stream));
            var page = image.Document;
            var boxes = UiPump.Wait(LocalDetection.DetectAsync(page));
            var pageFilled = 0;
            foreach (var box in boxes.Where(b => b.Balloon is not null && b.Width <= 700 && b.Height <= 700))
            {
                var region = box.ToSourceRegion();
                var area = UiPump.Wait(LocalClean.PrepareAsync(page, region));
                var mask = UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region, useGpu: false));
                if (!mask.Any(v => v != 0)) continue;
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var fast = FlatBalloonFill.TryCreate(area, region, mask, default);
                if (fast is null)
                {
                    fallback++;
                    if (!verifiedFallback && File.Exists(LocalClean.ModelPath))
                    {
                        var neural = UiPump.Wait(LocalClean.GenerateForDetectedTextAsync(area, region, mask, default));
                        Check(neural.Patch.Width == area.Width && neural.Patch.Height == area.Height, "LaMa fallback changed the crop resolution.");
                        File.WriteAllBytes(Path.Combine(artifacts, "lama-fallback.png"), neural.Preview);
                        verifiedFallback = true;
                    }
                    continue;
                }
                filled++;
                if (++pageFilled <= 2)
                {
                    var sample = Path.GetFileNameWithoutExtension(path) + "-" + pageFilled;
                    Console.WriteLine($"{sample}: eligible balloon filled in {timer.Elapsed.TotalMilliseconds:F1} ms without LaMa.");
                    File.WriteAllBytes(Path.Combine(artifacts, sample + "-before.png"), area.Image);
                    File.WriteAllBytes(Path.Combine(artifacts, sample + "-fill.png"), fast.Preview);
                }
            }
            Console.WriteLine($"{page.Name}: {pageFilled} flat fills, {boxes.Count(b => b.Balloon is not null)} detected balloon text frames, {boxes.Length} text frames.");
        }
        Check(filled > 0 && fallback > 0, "The hard-test sample did not exercise both flat fill and LaMa routing.");
        Console.WriteLine($"PASS: {filled} fast fills and {fallback} LaMa candidates; native fallback exercised={verifiedFallback}.");
    }

    private static void Model(PageDocument page, CleanPatch patch)
    {
        var doc = new EditorDocument();
        doc.LoadProject([page, page with { Id = Guid.NewGuid(), Regions = [] }]); doc.SelectRegion(page.Regions[0].Id);
        var target = doc.CaptureCleanTarget()!;
        var original = page.Artwork.ToArray();
        Check(!doc.TryApplyClean(target, patch with { X = -1 }) && !doc.IsDirty, "Invalid patch changed state.");
        Check(!doc.TryApplyClean(target, patch with { Id = page.Regions[0].Id }) && !doc.IsDirty, "Patch identity collided with a source region.");
        doc.UpdateRegion(page.Regions[0] with { X = 120 });
        Check(!doc.TryApplyClean(target, patch), "Moved crop accepted an old Clean result.");
        doc.Undo(); doc.SelectRegion(page.Regions[0].Id);
        doc.UpdateSource("new source unrelated to pixels");
        doc.TryApplyTranslation(doc.CaptureTranslationTarget()!, "คำแปลเดิม");
        var text = doc.SelectedText!;
        doc.MarkSaved(doc.CaptureSnapshot());
        doc.SelectPage(doc.Pages[1].Id);
        Check(doc.TryApplyClean(target, patch) && doc.SelectedPageId == doc.Pages[1].Id && doc.Pages[0].Texts[0] == text, "Clean redirected selection or destroyed lettering.");
        Check(doc.Pages[0].Artwork.Span.SequenceEqual(original) && doc.IsDirty, "Clean replaced original artwork or stayed clean.");
        Check(!doc.TryApplyClean(target, patch with { Id = Guid.NewGuid() }), "Concurrent patch edit accepted an obsolete preview.");
        doc.Undo(); Check(!doc.IsDirty && doc.SelectedPage!.Patches.IsEmpty, "Clean was not one undo step.");
        doc.Redo(); Check(doc.SelectedPage!.Patches[0] == patch, "Clean redo lost the patch.");
        target = doc.CaptureCleanTarget()!;
        doc.LoadProject([page]); Check(!doc.TryApplyClean(target, patch), "Clean crossed document lifetime.");
    }

    private static void Files(PageDocument page, CleanPatch patch, string directory)
    {
        var cleaned = page with { Patches = [patch] };
        var path = Path.Combine(directory, "clean.moxzk");
        UiPump.Wait(ProjectFile.SaveAsync(path, new(Guid.NewGuid(), 0, [cleaned])));
        var loaded = UiPump.Wait(ProjectFile.LoadAsync(path)).Pages[0];
        Check(loaded.Artwork.Span.SequenceEqual(page.Artwork.Span) && loaded.Patches.Length == 1 && loaded.Patches[0].Image.Span.SequenceEqual(patch.Image.Span), "Project lost original/patch bytes.");
        using var artwork = UiPump.Wait(ImageImport.DecodeAsync(page));
        using var before = PageExport.Render(page, artwork.Image);
        using var after = PageExport.Render(loaded, artwork.Image);
        using var beforePng = new MemoryStream(); before.Save(beforePng, PngBitmapEncoderOptions.Default);
        using var afterPng = new MemoryStream(); after.Save(afterPng, PngBitmapEncoderOptions.Default);
        using var a = SKBitmap.Decode(beforePng.ToArray()); using var b = SKBitmap.Decode(afterPng.ToArray());
        using var mask = SKBitmap.Decode(patch.Image.ToArray());
        var changed = 0;
        for (var y = 0; y < page.PixelHeight; y++)
        for (var x = 0; x < page.PixelWidth; x++)
        {
            var covered = x >= patch.X && y >= patch.Y && x < patch.X + patch.Width && y < patch.Y + patch.Height && mask.GetPixel(x - patch.X, y - patch.Y).Alpha != 0;
            if (!covered) Check(a.GetPixel(x, y) == b.GetPixel(x, y), "Unmasked pixels changed in export.");
            if (a.GetPixel(x, y) != b.GetPixel(x, y)) changed++;
        }
        Check(changed > 0 && b.GetPixel(160, 125).Red == 255, "Clean did not appear in export.");
        UiPump.Wait(PageExport.ZipAsync(Path.Combine(directory, "clean.zip"), [loaded], new Dictionary<Guid, Bitmap> { [page.Id] = artwork.Image }));
        using (var zip = ZipFile.OpenRead(Path.Combine(directory, "clean.zip")))
        using (var input = zip.Entries[0].Open())
        using (var output = new MemoryStream()) { input.CopyTo(output); Check(output.ToArray().SequenceEqual(afterPng.ToArray()), "ZIP export diverged from PNG."); }

        // Build a genuine v2 archive: older projects contain no patch metadata or entries.
        var plain = Path.Combine(directory, "plain.moxzk"); UiPump.Wait(ProjectFile.SaveAsync(plain, new(Guid.NewGuid(), 0, [page])));
        var v2 = Variant(plain, "v2", root => { root["version"] = 2; root.AsObject().Remove("story"); root["pages"]![0]!.AsObject().Remove("patches"); });
        var old = UiPump.Wait(ProjectFile.LoadAsync(v2)).Pages[0];
        Check(old.Patches.IsEmpty && old.Regions.SequenceEqual(page.Regions) && old.Artwork.Span.SequenceEqual(page.Artwork.Span), "V2 migration lost content.");
        foreach (var corrupt in new[] {
            Variant(path, "outside", root => root["pages"]![0]!["patches"]![0]!["x"] = -1),
            Variant(path, "dimensions", root => root["pages"]![0]!["patches"]![0]!["width"] = 1),
            Variant(path, "duplicate", root => { var items=root["pages"]![0]!["patches"]!.AsArray(); items.Add(items[0]!.DeepClone()); }),
            Variant(path, "missing", _ => {}, omitPatch: true), Variant(path, "corrupt", _ => {}, breakPatch: true) })
            Reject<InvalidDataException>(() => UiPump.Wait(ProjectFile.LoadAsync(corrupt)));
        var saved = File.ReadAllBytes(path);
        Reject<InvalidDataException>(() => UiPump.Wait(ProjectFile.SaveAsync(path, new(Guid.NewGuid(), 0, [cleaned with { Patches = [patch with { Width = 1 }] }]))));
        Check(saved.SequenceEqual(File.ReadAllBytes(path)), "Invalid Clean save damaged prior file.");

        string Variant(string original, string name, Action<JsonNode> edit, bool omitPatch = false, bool breakPatch = false)
        {
            var destination = Path.Combine(directory, name + ".moxzk");
            using var source = ZipFile.OpenRead(original); using var target = ZipFile.Open(destination, ZipArchiveMode.Create);
            foreach (var entry in source.Entries)
            {
                if (omitPatch && entry.FullName.StartsWith("patches/")) continue;
                using var input = entry.Open(); using var output = target.CreateEntry(entry.FullName).Open();
                if (entry.FullName == "project.json")
                { using var reader = new StreamReader(input); var root = JsonNode.Parse(reader.ReadToEnd())!; edit(root); using var writer = new StreamWriter(output); writer.Write(root.ToJsonString()); }
                else if (breakPatch && entry.FullName.StartsWith("patches/")) output.Write([1, 2, 3]);
                else input.CopyTo(output);
            }
            return destination;
        }
    }

    private static void Window(PageDocument page, string directory, string? artifacts)
    {
        Check(File.Exists(LocalClean.ModelPath), "Provision the pinned model before enabling native Clean checks.");
        using var http = new HttpClient();
        var window = new MainWindow(new TranslationSettingsStore(directory), new GoogleApiClient(http)); window.Show();
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
        var document = window.Document; document.SelectRegion(page.Regions[0].Id); document.MarkSaved(document.CaptureSnapshot());
        var mask = window.FindControl<CleanMaskCanvas>("CleanMask")!;
        var prompt = window.FindControl<Border>("CleanPrompt")!;
        void Click(string name) => window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Press(Key key) { window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null); window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null); }
        void Paint()
        {
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            var center = mask.ImageToScreen(new Point(170 - 34, 130 - 4));
            var at = mask.TranslatePoint(center, window)!.Value;
            window.MouseDown(at, MouseButton.Left); window.MouseMove(at + new Vector(20, 0)); window.MouseUp(at + new Vector(20, 0), MouseButton.Left);
        }
        UiPump.Wait(window.OpenCleanAsync());
        Check(prompt.IsVisible && !document.IsDirty && !window.FindControl<Button>("CleanGenerateButton")!.IsEnabled, "Opening Clean changed work or enabled empty-mask inference.");
        mask.Focus(); Press(Key.Space); Check(mask.HasMask, "Keyboard mask painting failed."); Press(Key.Delete); Check(!mask.HasMask, "Keyboard mask erasing failed.");
        Paint(); Check(mask.HasMask, "Pointer mask painting failed.");
        var pending = window.GenerateCleanAsync(); Click("CleanStopButton"); UiPump.Wait(pending);
        Check(prompt.IsVisible && mask.HasMask && !document.IsDirty && !window.FindControl<Button>("CleanApplyButton")!.IsEnabled, "Cancel inference lost mask or published output.");
        UiPump.Wait(window.GenerateCleanAsync());
        Check(window.FindControl<Button>("CleanApplyButton")!.IsEnabled && !document.IsDirty, "Native preview changed document before acceptance.");
        var preview = window.FindControl<Image>("CleanPreviewImage")!;
        window.FindControl<ToggleButton>("CleanCompareButton")!.IsChecked = true;
        window.FindControl<ToggleButton>("CleanCompareButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(ReferenceEquals(preview.Source, mask.Original), "Before comparison did not show original crop.");
        window.FindControl<ToggleButton>("CleanCompareButton")!.IsChecked = false;
        window.FindControl<ToggleButton>("CleanCompareButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        SaveFrame(window, artifacts, "clean-preview");
        window.Width = 1100; window.Height = 650; Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var apply = window.FindControl<Button>("CleanApplyButton")!;
        var position = apply.TranslatePoint(default, window)!.Value;
        Check(position.Y >= 0 && position.Y + apply.Bounds.Height <= window.Bounds.Height && mask.Bounds.Height > 80, "Compact Clean UI clipped controls or canvas.");
        SaveFrame(window, artifacts, "clean-preview-compact");
        mask.Undo();
        Check(!apply.IsEnabled && !document.IsDirty, "Mask Undo retained obsolete preview or edited the document.");
        mask.Redo();
        Check(!apply.IsEnabled && mask.HasMask, "Mask Redo reused an obsolete preview.");
        Paint(); Check(!apply.IsEnabled, "Edited mask retained obsolete preview.");
        pending = window.GenerateCleanAsync(); Paint(); UiPump.Wait(pending);
        Check(!apply.IsEnabled && !document.IsDirty, "Mask edit during inference accepted old output.");
        UiPump.Wait(window.GenerateCleanAsync());
        Click("CleanApplyButton");
        Check(!prompt.IsVisible && document.SelectedPage!.Patches.Length == 1 && document.IsDirty, "Accept did not create a Clean edit.");
        document.Undo(); Check(document.SelectedPage!.Patches.IsEmpty && !document.IsDirty, "Clean Undo lost saved-state boundary.");
        document.Redo();
        var path = Path.Combine(directory, "window-clean.moxzk");
        UiPump.Wait(window.SaveProjectToAsync(path)); UiPump.Wait(window.OpenProjectFromAsync(path));
        document.SelectRegion(page.Regions[0].Id);
        Check(document.SelectedPage!.Patches.Length == 1, "Window reopen lost Clean.");
        SaveFrame(window, artifacts, "clean-applied");
        UiPump.Wait(window.OpenCleanAsync()); mask.Focus(); Press(Key.Space);
        pending = window.GenerateCleanAsync(); Press(Key.Escape); UiPump.Wait(pending);
        Check(!prompt.IsVisible && !document.IsDirty && document.SelectedPage.Patches.Length == 1, "Escape or late result changed accepted work.");
        UiPump.Wait(window.OpenCleanAsync()); mask.Focus(); Press(Key.Space);
        pending = window.GenerateCleanAsync(); UiPump.Wait(window.OpenProjectFromAsync(path)); UiPump.Wait(pending);
        Check(!prompt.IsVisible && !document.IsDirty, "Old Clean result escaped project replacement.");
        document.SelectRegion(page.Regions[0].Id); UiPump.Wait(window.OpenCleanAsync());
        mask.Focus(); Press(Key.Space); UiPump.Wait(window.GenerateCleanAsync());
        document.UpdateRegion(document.SelectedRegion! with { X = 120 });
        Check(!apply.IsEnabled, "External crop edit left stale Clean acceptable.");
        Click("CleanCancelButton"); document.Undo();
        UiPump.Wait(window.OpenCleanAsync()); window.Close(); Check(window.IsVisible && !prompt.IsVisible, "Closing preview closed the document.");
        document.MarkSaved(document.CaptureSnapshot()); window.Close();
        Console.WriteLine("PASS: native Clean preview, pointer/keyboard mask, compare, invalidation, cancellation, apply/Undo/Redo, save/reopen, lifetime and compact UI.");
    }

    private static void OwnerPage(string directory, string? artifacts)
    {
        var path = Environment.GetEnvironmentVariable("MOXZK_TRANSLATION_TEST_IMAGE");
        if (string.IsNullOrEmpty(path) || Environment.GetEnvironmentVariable("MOXZK_CLEAN_TEST_MODEL") != "1") return;
        using var input = File.OpenRead(path); using var imported = UiPump.Wait(ImageImport.ReadAsync("Owner Clean.webp", input));
        var page = imported.Document with { Regions = [new(Guid.NewGuid(), 700, 230, 230, 240)] };
        var area = UiPump.Wait(LocalClean.PrepareAsync(page, page.Regions[0]));
        using var http = new HttpClient();
        var window = new MainWindow(new TranslationSettingsStore(directory), new GoogleApiClient(http)); window.Show();
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
        window.Document.SelectRegion(page.Regions[0].Id);
        UiPump.Wait(window.OpenCleanAsync());
        var editor = window.FindControl<CleanMaskCanvas>("CleanMask")!;
        window.FindControl<NumericUpDown>("CleanBrushSize")!.Value = 48;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        for (var y = 116; y <= 316; y += 40)
        {
            var from = editor.TranslatePoint(editor.ImageToScreen(new Point(116, y)), window)!.Value;
            var to = editor.TranslatePoint(editor.ImageToScreen(new Point(306, y)), window)!.Value;
            window.MouseDown(from, MouseButton.Left); window.MouseMove(to); window.MouseUp(to, MouseButton.Left);
        }
        UiPump.Wait(window.GenerateCleanAsync());
        Check(window.FindControl<Button>("CleanApplyButton")!.IsEnabled, "Owner Clean UI failed to produce a preview.");
        using var preview = new MemoryStream();
        ((Bitmap)window.FindControl<Image>("CleanPreviewImage")!.Source!).Save(preview, PngBitmapEncoderOptions.Default);
        SaveFrame(window, artifacts, "clean-owner-preview");
        using var cleaned = SKBitmap.Decode(preview.ToArray());
        using var original = SKBitmap.Decode(area.Image);
        var darkBefore = 0; var darkAfter = 0;
        for (var y = 230 - area.Y; y < 470 - area.Y; y++) for (var x = 700 - area.X; x < 930 - area.X; x++)
        { if (original.GetPixel(x, y).Red < 100) darkBefore++; if (cleaned.GetPixel(x, y).Red < 100) darkAfter++; }
        Check(darkBefore > 100 && darkAfter < darkBefore / 10, "Owner dialogue was not removed by real inference.");
        window.FindControl<Button>("CleanApplyButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var doc = window.Document;
        Check(doc.SelectedPage!.Patches.Length == 1, "Owner patch could not apply.");
        Check(string.Join(" ", UiPump.Wait(LocalOcr.ReadAsync(doc.SelectedPage!, page.Regions[0])).Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)) == "ARE YOU AWAKE ?", "Clean changed OCR's original image.");
        var save = Path.Combine(directory, "owner-clean.moxzk"); UiPump.Wait(ProjectFile.SaveAsync(save, doc.CaptureSnapshot()));
        var loaded = UiPump.Wait(ProjectFile.LoadAsync(save)).Pages[0];
        if (artifacts is not null)
        {
            Directory.CreateDirectory(artifacts); File.WriteAllBytes(Path.Combine(artifacts, "clean-owner-crop.png"), preview.ToArray());
            File.Copy(save, Path.Combine(artifacts, "clean-owner.moxzk"), true);
            UiPump.Wait(PageExport.PngAsync(Path.Combine(artifacts, "clean-owner.png"), loaded, imported.Image));
        }
        doc.MarkSaved(doc.CaptureSnapshot()); window.Close();
        Console.WriteLine("PASS: owner WebP real LaMa cleanup, unchanged original OCR, patch project roundtrip and export.");
    }

    private static void SaveFrame(MainWindow window, string? directory, string name)
    {
        if (directory is null) return;
        Directory.CreateDirectory(directory); Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
    }
}

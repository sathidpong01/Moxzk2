using Moxzk.Desktop.Processing.Gpu;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.Automation.Peers;
using Moxzk.Desktop;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;
using RapidOcr = RapidOcrNet.RapidOcr;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class CleanMaskChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private static void Reject<T>(Action action) where T : Exception
    { try { action(); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
    private sealed class NoCloud : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => throw new InvalidOperationException("Mask assistance sent a cloud request.");
    }
    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!; Check(button.IsEffectivelyEnabled, "Disabled mask action: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
    }
    private static void Frame(MainWindow window, string? directory, string name)
    {
        if (directory is null) return; Directory.CreateDirectory(directory); Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
    }

    private static PageDocument DialogueFixture()
    {
        using var image = new SKBitmap(800, 600);
        using (var canvas = new SKCanvas(image))
        using (var font = new SKFont(SKTypeface.FromFamilyName("Arial"), 44))
        using (var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true })
        {
            canvas.Clear(SKColors.White); canvas.DrawText("ARE YOU AWAKE?", 140, 165, font, paint);
            canvas.DrawText("KEEP THIS TEXT", 140, 280, font, paint);
            paint.IsStroke = true; paint.StrokeWidth = 3; canvas.DrawRect(110, 90, 500, 120, paint);
        }
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return new PageDocument(Guid.NewGuid(), "Mask fixture.png", png.ToArray(), 800, 600, [])
        { Regions = [new(Guid.NewGuid(), 120, 100, 480, 100, "accepted source")] };
    }

    private static void CheckDialogueMask(CleanArea area, SourceRegion region, byte[] mask)
    {
        Check(mask.Length == area.Width * area.Height, "Wrong dialogue mask dimensions.");
        using var crop = SkiaBuffers.DecodeBitmap(area.Image) ?? throw new InvalidOperationException("Invalid dialogue crop.");
        var ink = 0;
        for (var y = 0; y < area.Height; y++)
        for (var x = 0; x < area.Width; x++)
        {
            var value = mask[y * area.Width + x];
            if (area.X + x < region.X || area.X + x >= region.X + region.Width ||
                area.Y + y < region.Y || area.Y + y >= region.Y + region.Height)
                Check(value == 0, "Suggested mask leaked outside the selected source region.");
            else if (crop.GetPixel(x, y).Red == 0)
            {
                ink++;
                Check(value == 255, "Dialogue mask missed black lettering.");
            }
        }
        Check(ink > 0, "Dialogue fixture contains no ink.");
    }

    internal static void CheckGpuDialogue()
    {
        var page = DialogueFixture();
        var region = page.Regions[0];
        var area = UiPump.Wait(LocalClean.PrepareAsync(page, region));
        var mask = UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region));
        Check(GpuAcceleration.LastUsedGpu, "Dialogue mask fell back to CPU: " + GpuAcceleration.Status.Message);
        CheckDialogueMask(area, region, mask);
        var repeated = UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region));
        Check(GpuAcceleration.LastUsedGpu && mask.AsSpan().SequenceEqual(repeated), "Repeated GPU dialogue mask changed or fell back.");
        Console.WriteLine("PASS: GPU dialogue ink, clipping and repeatability.");
    }

    public static void Run(string? artifacts)
    {
        Check(ResidualInk.IsPaperSpeck(SKColors.Black, SKColors.White, SKColors.White), "Black halftone missed.");
        Check(!ResidualInk.IsPaperSpeck(SKColors.Cyan, SKColors.White, SKColors.White), "Coloured art counted as black ink.");
        Check(!ResidualInk.IsPaperSpeck(SKColors.Black, SKColors.Gray, SKColors.Gray), "Dark background counted as paper.");
        OutlineMaskChecks.Run();
        CleanResidueChecks.Controls();
        CleanResourceChecks.Run();
        RestoreDetachedTextTail();
        VerifyContourFlatFill();
        VerifyCleanCompositorFeathering();
        VerifyAdaptiveHaloAntiLeak();
        VerifyOutsideInferenceWindowSlicing();
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-clean-mask-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var page = DialogueFixture();
            var region = page.Regions[0]; var area = UiPump.Wait(LocalClean.PrepareAsync(page, region));
            // The predecoded crop is consumed only by the local detector. Keep the backend fixed.
            var suggestion = UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region, useGpu: false));
            using var wrongSize = new SKBitmap(area.Width + 1, area.Height);
using (var decoded = SkiaBuffers.DecodeBitmap(area.Image) ?? throw new InvalidOperationException("Invalid mask fixture."))
            {
                var reused = UiPump.Wait(CleanMaskSuggestion.CreateLocalAsync(area, region, default, decoded));
                Check(suggestion.AsSpan().SequenceEqual(reused), "Reusing the crop changed mask pixels.");
                Check(decoded.Width == area.Width && decoded.Height == area.Height, "Mask disposed its caller's crop.");
                Reject<CleanException>(() => UiPump.Wait(CleanMaskSuggestion.CreateLocalAsync(area, region, default, wrongSize)));
                Reject<OperationCanceledException>(() => UiPump.Wait(CleanMaskSuggestion.CreateLocalAsync(area, region, new CancellationToken(true), decoded)));
            }
            CheckDialogueMask(area, region, suggestion);
using (var editor = new CleanMaskCanvas())
            {
                editor.SetArea(area); var manual = new byte[suggestion.Length]; manual[5 * area.Width + 5] = 255;
                editor.AddMask(manual); var revision = editor.Revision;
                Check(editor.AddMask(suggestion) && editor.CaptureMask()[5 * area.Width + 5] == 255 && editor.Revision == revision + 1, "Suggested mask erased manual work or lost revision ownership.");
                var merged = editor.CaptureMask(); revision = editor.Revision;
                Check(!editor.AddMask(suggestion) && editor.Revision == revision && editor.CaptureMask().SequenceEqual(merged), "Repeated mask suggestion changed an identical draft.");
                Reject<ArgumentException>(() => editor.AddMask([255])); Check(editor.CaptureMask().SequenceEqual(merged), "Invalid mask changed the draft.");
            }
            using (var blank = new SKBitmap(area.Width, area.Height))
            {
                blank.Erase(SKColors.White); using var bytes = blank.Encode(SKEncodedImageFormat.Png, 100);
                Check(UiPump.Wait(CleanMaskSuggestion.CreateAsync(area with { Image = bytes.ToArray() }, region)).All(v => v == 0), "Blank crop invented a mask.");
            }
            using (var cancelled = new CancellationTokenSource())
            { cancelled.Cancel(); Reject<OperationCanceledException>(() => UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region, cancelled.Token))); }
            Reject<CleanException>(() => UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region with { X = double.NaN })));
            Reject<CleanException>(() => UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region with { X = 0 })));
            Reject<CleanException>(() => UiPump.Wait(CleanMaskSuggestion.CreateAsync(area with { Width = 1025 }, region)));
            Reject<CleanException>(() => UiPump.Wait(CleanMaskSuggestion.CreateAsync(area with { Image = [1, 2, 3] }, region)));
            Reject<CleanException>(() => UiPump.Wait(CleanMaskSuggestion.CreateAsync(area with { Width = area.Width + 1 }, region)));
            Window(page, directory, artifacts);
            OwnerPage(directory, artifacts);
            Console.WriteLine("PASS: real text-mask suggestions, selected-crop clipping, manual union/idempotence, no-result/error/Stop/stale paths, edit/preview ownership and compact helper controls.");
        }
        finally
        {
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) || !Path.GetFileName(directory).StartsWith("moxzk-clean-mask-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe mask-check cleanup.");
            Directory.Delete(directory, true);
        }
    }

    private static void RestoreDetachedTextTail()
    {
        using var image = new SKBitmap(100, 150);
        using var canvas = new SKCanvas(image);
        using var paint = new SKPaint { Color = SKColors.Black };
        canvas.Clear(SKColors.White);
        canvas.DrawRect(new SKRect(68, 35, 70, 145), paint);
        canvas.DrawRect(new SKRect(31, 61, 33, 123), paint);
        paint.Color = new SKColor(178, 178, 178);
        canvas.DrawRect(new SKRect(48, 63, 51, 100), paint);
        canvas.DrawRect(new SKRect(39, 11, 45, 14), paint);
        var area = new CleanArea(0, 0, image.Width, image.Height, []);
        var region = new SourceRegion(Guid.NewGuid(), 26, 12, 46, 64)
        {
            Kind = TextRegionKind.FreeText,
            TextShape = new(new(26, 12), new(72, 12), new(72, 76), new(26, 76))
        };
        var mask = new byte[area.Width * area.Height];
        for (var y = 12; y < 76; y++) Array.Fill(mask, (byte)255, y * area.Width + 28, 43);
        var initial = mask.ToArray();
        DetachedTextTail.Extend(image, area, region, mask, default);
        Check(mask.SequenceEqual(initial), "An isolated art line without punctuation extended outside the mask.");

        for (var y = 107; y <= 125; y += 9)
            canvas.DrawRect(new SKRect(49, y, 52, y + 2), paint);
        canvas.Flush();
        DetachedTextTail.Extend(image, area, region with { Kind = TextRegionKind.Balloon }, mask, default);
        Check(mask.SequenceEqual(initial), "Balloon masking received the detached-effect extension.");
        DetachedTextTail.Extend(image, area, region, mask, default);
        Check(mask[90 * area.Width + 49] == 255 && mask[125 * area.Width + 50] == 255 &&
            mask[11 * area.Width + 42] == 255, "A clipped stroke, cap or punctuation was not recovered.");
        Check(mask[90 * area.Width + 69] == 0 && mask[90 * area.Width + 32] == 0 &&
            mask[104 * area.Width + 50] == 0, "Tail masking reached nearby lines or filled the gap before the dots.");
        var restored = mask.ToArray();
        DetachedTextTail.Extend(image, area, region, mask, default);
        Check(mask.SequenceEqual(restored), "Repeating the same effect mask changed its pixels.");

        using var bImage = new SKBitmap(160, 200);
        using var bCanvas = new SKCanvas(bImage);
        using var bPaint = new SKPaint { Color = SKColors.Black };
        bCanvas.Clear(SKColors.White);
        // Border contour touching search inset edge (must stay unmasked)
        bCanvas.DrawRect(new SKRect(10, 40, 26, 44), bPaint);
        // Existing masked glyph + isolated interior ellipsis dots
        bCanvas.DrawRect(new SKRect(70, 120, 90, 145), bPaint);
        for (var y = 60; y <= 100; y += 10)
            bCanvas.DrawRect(new SKRect(78, y, 83, y + 5), bPaint);
        bCanvas.Flush();
        var bArea = new CleanArea(0, 0, bImage.Width, bImage.Height, []);
        var bRegion = new SourceRegion(Guid.NewGuid(), 20, 30, 120, 140)
            { Kind = TextRegionKind.Balloon, Balloon = new(10, 20, 140, 160) };
        var bMask = new byte[bArea.Width * bArea.Height];
        for (var y = 120; y < 145; y++) Array.Fill(bMask, (byte)255, y * bArea.Width + 70, 20);
        DetachedTextTail.ExtendBalloonInterior(bImage, bArea, bRegion, bMask, default);
        Check(bMask[62 * bArea.Width + 80] == 255 && bMask[102 * bArea.Width + 80] == 255,
            "Isolated interior ellipsis dots inside a white balloon were not masked.");
        Check(bMask[42 * bArea.Width + 18] == 0,
            "A contour touching the balloon search border was masked.");
    }

    private static void Window(PageDocument page, string directory, string? artifacts)
    {
        using var http = new HttpClient(new NoCloud());
        var window = new MainWindow(new TranslationSettingsStore(directory), new GoogleApiClient(http)); window.Show();
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
        var doc = window.Document; doc.SelectRegion(page.Regions[0].Id); doc.MarkSaved(doc.CaptureSnapshot());
        UiPump.Wait(window.OpenCleanAsync());
        var editor = window.FindControl<CleanMaskCanvas>("CleanMask")!; var prompt = window.FindControl<Border>("CleanPrompt")!;
        var suggest = window.FindControl<Button>("CleanSuggestMaskButton")!;
        Check(suggest.IsEnabled && ToolTip.GetTip(suggest) is not null && ControlAutomationPeer.CreatePeerForElement(suggest)!.GetName().Contains("มาสก์", StringComparison.Ordinal), "Mask helper lacks readiness or an accessible action name.");
        Check(!editor.HasMask && !doc.IsDirty, "Opening Clean silently prepared or accepted a mask.");
        editor.Focus(); window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.None, null); window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.None, null);
        var manual = editor.CaptureMask(); var initialRevision = editor.Revision;
        Click(window, "CleanSuggestMaskButton");
        UiPump.Until(() => suggest.IsEnabled);
        var merged = editor.CaptureMask();
        Check(merged.Where((v, i) => manual[i] != 0).All(v => v == 255) && editor.Revision == initialRevision + 1 && !doc.IsDirty, "UI suggestion replaced manual strokes or edited project content.");
        Frame(window, artifacts, "mask-assist-suggested");
        var verifyScreenPoint = default(Point);
        {
            var area = UiPump.Wait(LocalClean.PrepareAsync(page, page.Regions[0]));
            using var sourceBytes = new MemoryStream(area.Image, false);
            using var sourceBitmap = SKBitmap.Decode(sourceBytes);
            var sampleX = -1;
            var sampleY = -1;
            var cx = area.Width / 2.0;
            var cy = area.Height / 2.0;
            for (var y = 6; y < area.Height - 6 && sampleX < 0; y++)
            for (var x = 6; x < area.Width - 6; x++)
            {
                if (Math.Abs(x - cx) <= 18 && Math.Abs(y - cy) <= 18) continue;
                var interior = true;
                for (var dy = -3; dy <= 3 && interior; dy++)
                for (var dx = -3; dx <= 3 && interior; dx++)
                {
                    if (merged[(y + dy) * area.Width + (x + dx)] == 0) { interior = false; break; }
                    var px = sourceBitmap.GetPixel(x + dx, y + dy);
                    if (px.Red <= 240 || px.Green <= 240 || px.Blue <= 240) interior = false;
                }
                if (interior) { sampleX = x; sampleY = y; break; }
            }
            if (sampleX < 0)
            {
                // Tight pixel segmentation wraps closely around glyph strokes; allow a single masked white dilation pixel.
                for (var y = 6; y < area.Height - 6 && sampleX < 0; y++)
                for (var x = 6; x < area.Width - 6; x++)
                {
                    if (Math.Abs(x - cx) <= 18 && Math.Abs(y - cy) <= 18) continue;
                    if (merged[y * area.Width + x] == 0) continue;
                    var px = sourceBitmap.GetPixel(x, y);
                    if (px.Red > 240 && px.Green > 240 && px.Blue > 240)
                    {
                        sampleX = x; sampleY = y; break;
                    }
                }
            }
            Check(sampleX >= 0, "Could not locate a masked white pixel to verify overlay color.");
            verifyScreenPoint = editor.TranslatePoint(editor.ImageToScreen(new Point(sampleX + 0.5, sampleY + 0.5)), window)!.Value;
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame()!;
            using var frameStream = new MemoryStream();
            frame.Save(frameStream, PngBitmapEncoderOptions.Default);
            using var rendered = SKBitmap.Decode(frameStream.ToArray());
            var maskedPixel = rendered.GetPixel((int)verifyScreenPoint.X, (int)verifyScreenPoint.Y);
            Check(maskedPixel.Red > maskedPixel.Blue + 40 && maskedPixel.Red > maskedPixel.Green + 40,
                $"Mask overlay pixel had unexpected BGRA/RGBA color: {maskedPixel}.");
        }
        var revision = editor.Revision;
        UiPump.Wait(window.SuggestCleanMaskAsync()); Check(editor.Revision == revision, "Identical suggestion invalidated the draft.");
        var pending = window.SuggestCleanMaskAsync(); Click(window, "CleanStopButton"); UiPump.Wait(pending);
        Check(editor.CaptureMask().SequenceEqual(merged) && prompt.IsVisible && !doc.IsDirty, "Stopping suggestion lost the draft.");
        pending = window.SuggestCleanMaskAsync(); Click(window, "CleanClearButton"); UiPump.Wait(pending);
        Check(!editor.HasMask && !window.FindControl<Button>("CleanGenerateButton")!.IsEnabled, "A late suggestion repainted an edited mask.");
        {
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame()!;
            using var frameStream = new MemoryStream();
            frame.Save(frameStream, PngBitmapEncoderOptions.Default);
            using var rendered = SKBitmap.Decode(frameStream.ToArray());
            var clearedPixel = rendered.GetPixel((int)verifyScreenPoint.X, (int)verifyScreenPoint.Y);
            Check(clearedPixel.Red > 240 && clearedPixel.Green > 240 && clearedPixel.Blue > 240,
                $"Cleared mask overlay pixel retained tint: {clearedPixel}.");
        }
        pending = window.SuggestCleanMaskAsync(); doc.UpdateRegion(doc.SelectedRegion! with { X = 121 }); doc.Undo(); UiPump.Wait(pending);
        Check(!editor.HasMask, "Undo revived an invalidated mask request.");
        if (!TextSegmenter.IsInstalled)
        {
            var model = Path.Combine(AppContext.BaseDirectory, "models", "v5", RapidOcr.DefaultDetModelPath); var missing = model + ".mask-check";
            File.Move(model, missing);
            try { UiPump.Wait(window.SuggestCleanMaskAsync()); Check(!editor.HasMask && window.FindControl<TextBlock>("CleanStatus")!.Text!.Contains("models/v5", StringComparison.Ordinal), "Missing detector did not retain a usable manual editor."); }
            finally { File.Move(missing, model); }
        }
        UiPump.Wait(window.SuggestCleanMaskAsync());
        if (Environment.GetEnvironmentVariable("MOXZK_CLEAN_TEST_MODEL") == "1")
        {
            UiPump.Wait(window.GenerateCleanAsync()); Check(window.FindControl<Button>("CleanApplyButton")!.IsEnabled, "Suggested mask did not enter real LaMa preview.");
            var oldPreview = window.FindControl<Image>("CleanPreviewImage")!.Source;
            UiPump.Wait(window.SuggestCleanMaskAsync());
            Check(ReferenceEquals(oldPreview, window.FindControl<Image>("CleanPreviewImage")!.Source) && window.FindControl<Button>("CleanApplyButton")!.IsEnabled, "No new mask pixels invalidated an otherwise compatible preview.");
            editor.Focus(); window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.None, null); window.KeyRelease(Key.Delete, RawInputModifiers.None, PhysicalKey.None, null);
            Check(!window.FindControl<Button>("CleanApplyButton")!.IsEnabled, "Erasing a suggested mask retained an obsolete Clean preview.");
        }
        window.Width = 1100; window.Height = 650; Dispatcher.UIThread.RunJobs(); Frame(window, artifacts, "mask-assist-compact");
        foreach (var name in new[] { "CleanSuggestMaskButton", "CleanInstallButton", "CleanGenerateButton", "CleanApplyButton", "CleanMask" })
        {
            var control = window.FindControl<Control>(name)!; var at = control.TranslatePoint(default, window)!.Value;
            Check(at.X >= 0 && at.Y >= 0 && at.X + control.Bounds.Width <= window.Bounds.Width && at.Y + control.Bounds.Height <= window.Bounds.Height, "Compact helper clipped: " + name);
        }
        pending = window.SuggestCleanMaskAsync(); Click(window, "CleanCancelButton"); UiPump.Wait(pending);
        Check(!prompt.IsVisible && !doc.IsDirty, "Cancel accepted a pending mask.");
        UiPump.Wait(window.OpenCleanAsync()); pending = window.SuggestCleanMaskAsync(); doc.LoadProject([page]); UiPump.Wait(pending);
        Check(!doc.IsDirty && !window.FindControl<Button>("CleanApplyButton")!.IsEnabled, "Old suggestion entered a new document.");
        Click(window, "CleanCancelButton"); doc.MarkSaved(doc.CaptureSnapshot()); window.Close();
    }

    internal static void JapaneseResidue(string folder)
    {
        Directory.CreateDirectory(folder);
        using var http = new HttpClient(new NoCloud());
        var window = new MainWindow(new TranslationSettingsStore(folder), new GoogleApiClient(http),
            Path.Combine(folder, "recovery")) { Width = 1440, Height = 900 };
        window.Show();
        var doc = window.Document;
        void Add(int n, int index)
        {
            using var input = File.OpenRead($"tests/fixtures/Image Japan/{n}_{n}.webp");
            using var imported = UiPump.Wait(ImageImport.ReadAsync($"{n}_{n}.webp", input));
            var region = UiPump.Wait(LocalDetection.DetectAsync(imported.Document))[index].ToSourceRegion();
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(imported.Document with { Regions = [region] }))]);
        }
        Add(32, 9);
        Add(50, 4);
        UiPump.Wait(window.StartAutomationAsync(doc.Pages.Select(p => p.Id).ToHashSet(),
            WorkflowRecipe.FullAutomatic.ForSingleStep(WorkflowStep.Clean), inWorkspace: true, singleStep: true));
        var run = window.AutomationRun!;
        var page = doc.Pages.First();
        var r = page.Regions.Single();
        Console.WriteLine(string.Join(" | ", run.Notes.Select(n => n.Message)));
        Check(run.Notes.Single().RegionId == r.Id && run.Notes.Single().CleanStamp != null &&
            doc.Pages.All(p => p.Patches.Length == 1) && run.Jobs.All(run.CanExportStep), "Clean missed residue or blocked next page");
        run.UpdateResidue(page, r, true);
        var picker = (ListBox)((Flyout)window.FindControl<Button>("GuidedOpenNotes")!.Flyout!).Content!;
        var canvas = window.FindControl<PageCanvas>("Canvas")!;
        var scale = canvas.Scale;
        picker.SelectedIndex = 0;
        UiPump.Until(() => doc.SelectedRegionId == r.Id && canvas.Scale > scale);
        Frame(window, folder, "review");
        Click(window, "GuidedCompareClean");
        Check(canvas.CompareOriginal, "Compare");
        Frame(window, folder, "original");
        Click(window, "GuidedEditMask");
        UiPump.Until(() => window.FindControl<Button>("CleanSuggestMaskButton")!.IsEnabled);
        Click(window, "CleanCancelButton");
        Check(!canvas.CompareOriginal, "Comparison remained active");
        Click(window, "GuidedRestoreClean");
        Check(canvas.PaintMode == PaintTool.Restore, "Restore");
        canvas.SetPaintTool(PaintTool.None);
        doc.Undo();
        Check(doc.Pages.Last().Patches.IsEmpty && picker.ItemCount == 1, "Unrelated page lost note");
        doc.Undo();
        Check(doc.Pages.First().Patches.IsEmpty && picker.ItemCount == 0, "Stale Clean note");
        doc.Redo();
        doc.Redo();
        Check(picker.ItemCount == 1, "Missing Clean note");
        picker.SelectedIndex = 0;
        Click(window, "GuidedReviewPage");
        UiPump.Until(() => run.Notes.Single().Reviewed);
        run.UpdateResidue(page, r, true);
        Check(run.Notes.Single().Reviewed, "Duplicate retry");
        UiPump.Until(() => window.FindControl<Button>("GuidedPrimary")!.IsEnabled);
        Add(26, 7);
        Add(54, 4);
        UiPump.Wait(window.StartAutomationAsync(doc.Pages.Skip(2).Select(p => p.Id).ToHashSet(),
            WorkflowRecipe.FullAutomatic.ForSingleStep(WorkflowStep.Clean), inWorkspace: true, singleStep: true));
        run = window.AutomationRun!;
        Console.WriteLine(string.Join(" | ", run.Notes.Select(n => n.Message)));
        Check(doc.Pages[2].Patches.IsEmpty && doc.Pages[3].Patches.Length == 1 &&
            run.Notes.Single(n => n.PageId == doc.Pages[2].Id).Message == CleanResidue.Protected &&
            run.Notes.Single(n => n.PageId == doc.Pages[3].Id).Message == CleanResidue.Message, "Empty or clipped glyph");
        picker.SelectedIndex = 0;
        Frame(window, folder, "empty");
        picker.SelectedIndex = 1;
        Frame(window, folder, "fringe");
        doc.MarkSaved(doc.CaptureSnapshot());
        window.Close();
        Console.WriteLine("PASS Japanese residue, zoom, compare, mask, restore, undo, redo, acceptance and retry");
    }

    internal static void JapaneseOutline(string folder)
    {
        Directory.CreateDirectory(folder);
        using var input = File.OpenRead("tests/fixtures/Image Japan/50_50.webp");
        using var imported = UiPump.Wait(ImageImport.ReadAsync("50_50.webp", input));
        var region = UiPump.Wait(LocalDetection.DetectAsync(imported.Document))[4].ToSourceRegion();
        Check(region.Kind == TextRegionKind.FreeText && region.X == 197 && region.Y == 1024, "Japanese fixture changed");
        var page = imported.Document with { Regions = [region] };
        var area = UiPump.Wait(LocalClean.PrepareAsync(page, region));
        var baseline = UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region, useGpu: false));
        using var http = new HttpClient(new NoCloud());
        var window = new MainWindow(new TranslationSettingsStore(folder), new GoogleApiClient(http));
        window.Show();
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
        var doc = window.Document;
        doc.SelectRegion(region.Id);
        doc.MarkSaved(doc.CaptureSnapshot());
        UiPump.Wait(window.OpenCleanAsync());
        UiPump.Wait(window.SuggestCleanMaskAsync());
        var editor = window.FindControl<CleanMaskCanvas>("CleanMask")!;
        var mask = editor.CaptureMask();
        Check(mask.Count(v => v != 0) > baseline.Count(v => v != 0) && !doc.IsDirty, "Missing Japanese outline");
        UiPump.Wait(window.GenerateCleanAsync());
        Frame(window, folder, "single");
        Click(window, "CleanApplyButton");
        var patch = doc.SelectedPage!.Patches.Single();
        doc.Undo();
        Check(doc.SelectedPage!.Patches.IsEmpty && !doc.IsDirty, "Single Clean undo");
        UiPump.Wait(window.PrepareCleanPagesAsync(new HashSet<Guid> { page.Id }));
        Check(editor.CaptureMask().SequenceEqual(mask), "Japanese single/batch masks differ");
        Click(window, "CleanGenerateBatchButton");
        UiPump.Until(() => window.FindControl<Button>("CleanApplyBatchButton")!.IsEnabled &&
            window.FindControl<ListBox>("CleanBatchResults")!.IsEnabled);
        Frame(window, folder, "batch");
        Click(window, "CleanApplyBatchButton");
        UiPump.Until(() => !window.FindControl<Border>("CleanPrompt")!.IsVisible);
        Check(doc.SelectedPage!.Patches.Single().Image.Span.SequenceEqual(patch.Image.Span), "Single/batch patch mismatch");
        doc.Undo();
        Check(doc.SelectedPage!.Patches.IsEmpty && !doc.IsDirty, "Batch undo");
        doc.Redo();
        Check(doc.SelectedPage!.Patches.Length == 1 && doc.SelectedPage.Artwork.Equals(page.Artwork), "Batch redo");
        doc.MarkSaved(doc.CaptureSnapshot());
        window.Close();
        Console.WriteLine("PASS Japanese 50-5 single/batch mask, LaMa, patch identity and undo/redo");
    }

    private static void OwnerPage(string directory, string? artifacts)
    {
        var path = Environment.GetEnvironmentVariable("MOXZK_TRANSLATION_TEST_IMAGE");
        if (string.IsNullOrEmpty(path) || Environment.GetEnvironmentVariable("MOXZK_CLEAN_TEST_MODEL") != "1") return;
        using var input = File.OpenRead(path); using var imported = UiPump.Wait(ImageImport.ReadAsync("Owner mask.webp", input));
        var lettering = new TextObject(Guid.NewGuid(), 700, 230, 230, 240, Text: "ตื่นอยู่ไหม?", FontSize: 40);
        var region = new SourceRegion(Guid.NewGuid(), 700, 230, 230, 240, "accepted dialogue", lettering.Id);
        var page = imported.Document with { Regions = [region], Texts = [lettering] };
        using var http = new HttpClient(new NoCloud()); var window = new MainWindow(new TranslationSettingsStore(directory), new GoogleApiClient(http)); window.Show();
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]); var doc = window.Document;
        doc.SelectRegion(region.Id); doc.MarkSaved(doc.CaptureSnapshot()); UiPump.Wait(window.OpenCleanAsync());
        UiPump.Wait(window.SuggestCleanMaskAsync()); var mask = window.FindControl<CleanMaskCanvas>("CleanMask")!.CaptureMask();
        Check(mask.Any(v => v != 0) && !doc.IsDirty, "Owner-page helper failed to suggest a temporary mask.");
        Frame(window, artifacts, "mask-assist-owner-mask"); UiPump.Wait(window.GenerateCleanAsync());
        Check(window.FindControl<Button>("CleanApplyButton")!.IsEnabled, "Owner suggested mask failed to generate a Clean preview.");
        var area = UiPump.Wait(LocalClean.PrepareAsync(page, region));
        using var before = SKBitmap.Decode(area.Image);
        using var previewBytes = new MemoryStream(); ((Bitmap)window.FindControl<Image>("CleanPreviewImage")!.Source!).Save(previewBytes, PngBitmapEncoderOptions.Default);
        using var after = SKBitmap.Decode(previewBytes.ToArray());
        var darkBefore = 0; var darkAfter = 0;
        for (var y = 230 - area.Y; y < 470 - area.Y; y++)
        for (var x = 700 - area.X; x < 930 - area.X; x++)
        { if (before.GetPixel(x, y).Red < 100) darkBefore++; if (after.GetPixel(x, y).Red < 100) darkAfter++; }
        Check(darkBefore > 100 && darkAfter < darkBefore / 10, "Proposed owner-page mask left the original dialogue uncleared.");
        Frame(window, artifacts, "mask-assist-owner-preview");
        Click(window, "CleanApplyButton");
        Check(doc.SelectedPage!.Patches.Length == 1 && doc.SelectedPage.Artwork.Equals(page.Artwork) && doc.SelectedRegion == region && doc.SelectedText == lettering, "Mask-assisted Clean changed source, lettering or original artwork.");
        doc.Undo(); Check(doc.SelectedPage!.Patches.IsEmpty && !doc.IsDirty, "Assisted Clean did not undo as one patch."); doc.Redo();
        var save = Path.Combine(directory, "assisted.moxzk"); UiPump.Wait(window.SaveProjectToAsync(save)); UiPump.Wait(window.OpenProjectFromAsync(save));
        var loaded = doc.SelectedPage!; Check(loaded.Patches.Length == 1 && loaded.Regions[0] == region && loaded.Texts[0] == lettering, "Assisted Clean failed project roundtrip.");
        if (artifacts is not null)
        { File.WriteAllBytes(Path.Combine(artifacts, "mask-assist-owner-crop.png"), previewBytes.ToArray()); UiPump.Wait(PageExport.PngAsync(Path.Combine(artifacts, "mask-assist-owner-export.png"), loaded, imported.Image)); }
        doc.MarkSaved(doc.CaptureSnapshot()); window.Close();
        Console.WriteLine("PASS: supplied owner page suggested mask → real LaMa cleanup without manual painting, retained source/lettering, patch Undo/Redo, save/open and PNG export.");
    }

    private static void VerifyContourFlatFill()
    {
        // Curved/double balloon: pure white contour ring around mask fills even if balloon box corner clips black.
        using var bmp = new SKBitmap(200, 200);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            using var black = new SKPaint { Color = SKColors.Black };
            // Put black corner outside the rounded text mask inside the rectangular support area.
            canvas.DrawRect(40, 40, 14, 14, black);
            // Draw text inside mask bounds.
            canvas.DrawRect(70, 70, 40, 40, black);
        }
        using var png = bmp.Encode(SKEncodedImageFormat.Png, 100);
        var area = new CleanArea(0, 0, 200, 200, png.ToArray());
        var region = new SourceRegion(Guid.NewGuid(), 42, 42, 100, 100)
        {
            Kind = TextRegionKind.Balloon,
            Balloon = new BalloonBounds(38, 38, 120, 120)
        };
        var mask = new byte[200 * 200];
        for (var y = 66; y < 114; y++)
            for (var x = 66; x < 114; x++)
                mask[y * 200 + x] = 255;
        Check(FlatBalloonFill.TryCreate(area, region, mask, default, includePreview: false) is not null,
            "Contour-ring FlatBalloonFill rejected a pure-white curved/double balloon.");

        // Border-crossing mask (dark ink directly at d=1) must be rejected.
        using var borderBmp = bmp.Copy();
        using (var canvas = new SKCanvas(borderBmp))
        {
            using var black = new SKPaint { Color = SKColors.Black };
            canvas.DrawRect(64, 65, 52, 2, black);
        }
        using var borderPng = borderBmp.Encode(SKEncodedImageFormat.Png, 100);
        Check(FlatBalloonFill.TryCreate(area with { Image = borderPng.ToArray() }, region, mask, default, includePreview: false) is null,
            "FlatBalloonFill accepted a mask directly touching dark ink at d=1.");

        // Screentone/halftone interior must be rejected.
        using var toneBmp = new SKBitmap(200, 200);
        using (var canvas = new SKCanvas(toneBmp))
        {
            canvas.Clear(SKColors.White);
            using var dot = new SKPaint { Color = SKColors.Gray };
            for (var y = 0; y < 200; y += 4)
                for (var x = 0; x < 200; x += 4)
                    canvas.DrawRect(x, y, 2, 2, dot);
        }
        using var tonePng = toneBmp.Encode(SKEncodedImageFormat.Png, 100);
        Check(FlatBalloonFill.TryCreate(area with { Image = tonePng.ToArray() }, region, mask, default, includePreview: false) is null,
            "FlatBalloonFill accepted a screentone/textured background.");
    }

    private static void VerifyCleanCompositorFeathering()
    {
        const int w = 24, h = 24;
        var mask = new byte[w * h];
        for (var y = 6; y < 18; y++)
            for (var x = 6; x < 18; x++)
                mask[y * w + x] = 255;

        var tensor = new Microsoft.ML.OnnxRuntime.Tensors.DenseTensor<float>(new[] { 1, 3, h, w });
        var plane = w * h;
        tensor.Buffer.Span[..plane].Fill(0.5f);         // R = ~128
        tensor.Buffer.Span.Slice(plane, plane).Fill(0.5f); // G = ~128
        tensor.Buffer.Span.Slice(plane * 2, plane).Fill(0.5f); // B = ~128

        using var soft = CleanCompositor.BuildPatchBitmap(w, h, mask, tensor, w, softFeather: true, v => (byte)Math.Clamp(v * 255f, 0, 255));
        Check(soft.GetPixel(0, 0).Alpha == 0 && soft.GetPixel(5, 10).Alpha == 0, "Soft feather leaked outside mask.");
        Check(soft.GetPixel(6, 10).Alpha == 115, "Soft feather edge distance 1 alpha mismatch.");
        Check(soft.GetPixel(7, 10).Alpha == 204, "Soft feather edge distance 2 alpha mismatch.");
        Check(soft.GetPixel(8, 10).Alpha == 255 && soft.GetPixel(12, 12).Alpha == 255, "Soft feather interior alpha should be 255.");

        // Compositing a premultiplied patch matching the uniform background must stay flat with zero halo.
        using var bg = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        bg.Erase(new SKColor(128, 128, 128, 255));
        using var comp = LocalClean.Composite(bg, soft);
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var c = comp.GetPixel(x, y);
            Check(Math.Abs(c.Red - 128) <= 2 && Math.Abs(c.Green - 128) <= 2 && Math.Abs(c.Blue - 128) <= 2,
                $"Premultiplied feather seam halo at ({x},{y}): {c}");
        }
        Console.WriteLine("PASS: CleanCompositor soft-feathered alpha premultiplication and zero-seam invariant.");
    }

    private static void VerifyAdaptiveHaloAntiLeak()
    {
        const int w = 120, h = 100;
        using var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        bmp.Erase(new SKColor(80, 80, 80, 255)); // Dark grey background
        using (var canvas = new SKCanvas(bmp))
        {
            using var white = new SKPaint { Color = SKColors.White };
            using var black = new SKPaint { Color = SKColors.Black };
            // White outline around black glyph on dark grey background (left side)
            canvas.DrawRect(24, 34, 24, 32, white);
            canvas.DrawRect(29, 39, 14, 22, black);
            // Open white paper region on right side touching an edge
            canvas.DrawRect(72, 0, 48, h, white);
            canvas.DrawRect(74, 42, 8, 16, black);
        }
        var area = new CleanArea(0, 0, w, h, []);
        var region = new SourceRegion(Guid.NewGuid(), 20, 25, 80, 50) { Kind = TextRegionKind.Aside };
        var core = new byte[w * h];
        for (var y = 39; y < 61; y++)
            for (var x = 29; x < 43; x++)
                core[y * w + x] = 255;
        for (var y = 42; y < 58; y++)
            for (var x = 74; x < 82; x++)
                core[y * w + x] = 255;

        var expanded = AdaptiveCleanMask.ExpandWhiteHaloAndBacking(bmp, area, region, core, maxHaloDist: 8, maxBackingDist: 6, default);
        Check(expanded[48 * w + 25] == 255 && expanded[48 * w + 46] == 255, "Bounded white halo around glyph on dark art was missed.");
        Check(expanded[50 * w + 105] == 0, "White halo expansion leaked across open white paper.");
        Console.WriteLine("PASS: AdaptiveCleanMask bounded white halo capture and open-paper anti-leak.");
    }

    private static void VerifyOutsideInferenceWindowSlicing()
    {
        var page = new PageDocument(Guid.NewGuid(), "window.png", ReadOnlyMemory<byte>.Empty, 800, 800, []);
        var outside = new SourceRegion(Guid.NewGuid(), 300, 300, 120, 80) { Kind = TextRegionKind.FreeText };
        var balloon = outside with { Kind = TextRegionKind.Balloon, Balloon = new(260, 260, 200, 160) };

        var outTile = LocalClean.GetTileBounds(page, outside)[0];
        var (ix0, iy0, ix1, iy1) = LocalClean.ComputeInferenceBounds(page, outside, outTile);
        Check(outTile.X == 204 && outTile.Y == 204 && outTile.Width == 312 && outTile.Height == 272, "CropBounds output tile changed unexpectedly.");
        Check(ix0 == 140 && iy0 == 140 && ix1 == 580 && iy1 == 540, "Outside-balloon inference window did not expand to 160px context.");

        var balTile = LocalClean.GetTileBounds(page, balloon)[0];
        var (bx0, by0, bx1, by1) = LocalClean.ComputeInferenceBounds(page, balloon, balTile);
        Check(bx0 == balTile.InferX && by0 == balTile.InferY && bx1 == balTile.InferX + balTile.InferWidth && by1 == balTile.InferY + balTile.InferHeight,
            "Balloon inference window should remain at 96px context.");

        using var dummyPatch = new SKBitmap(ix1 - ix0, iy1 - iy0, SKColorType.Bgra8888, SKAlphaType.Premul);
        dummyPatch.Erase(SKColors.Transparent);
        using var dummyPng = dummyPatch.Encode(SKEncodedImageFormat.Png, 100);
        var wideResult = new CleanResult(new CleanPatch(Guid.NewGuid(), ix0, iy0, ix1 - ix0, iy1 - iy0, dummyPng.ToArray()), []);
        var sliced = LocalClean.CropResultToTile(wideResult, new CleanArea(ix0, iy0, ix1 - ix0, iy1 - iy0, []), outTile, includePreview: false, predecodedInferSource: null);
        Check(sliced.Patch.X == outTile.X && sliced.Patch.Y == outTile.Y && sliced.Patch.Width == outTile.Width && sliced.Patch.Height == outTile.Height,
            "Sliced patch did not match exact CropBounds.");
        var patchedPage = page with { Regions = [outside], Patches = [sliced.Patch] };
        Check(LocalClean.HasMatchingPatch(patchedPage, outside), "HasMatchingPatch did not recognize sliced outside-balloon patch.");
        Console.WriteLine("PASS: 160px outside-balloon inference window slicing and HasMatchingPatch compatibility.");
    }
}

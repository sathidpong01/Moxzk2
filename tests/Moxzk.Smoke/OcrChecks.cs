using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class OcrChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    public static void Run(string? artifacts)
    {
        if (!AutoOcrModels.ClassifierInstalled) { Console.WriteLine("SKIP: local auto OCR needs its optional script models; run --auto-ocr-install first."); return; }
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-ocr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            using var bitmap = new SKBitmap(600, 400);
            using (var canvas = new SKCanvas(bitmap))
            using (var font = new SKFont(SKTypeface.FromFamilyName("Arial"), 48))
            using (var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true })
            {
                canvas.Clear(SKColors.White);
                canvas.DrawText("ARE YOU AWAKE?", 40, 100, font, paint);
            }
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            var page = new PageDocument(Guid.NewGuid(), "OCR fixture.png", encoded.ToArray(), 600, 400, []);
            var region = new SourceRegion(Guid.NewGuid(), 20, 40, 550, 100);
            var result = UiPump.Wait(LocalOcr.ReadAsync(page, region));
            Check(Normalize(result.Text) == "ARE YOU AWAKE?" && result.Preview.Length > 0, "Real local OCR did not read the generated dialogue.");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Reject<OperationCanceledException>(() => UiPump.Wait(LocalOcr.ReadAsync(page, region, cancelled.Token)));
            Reject<OcrException>(() => UiPump.Wait(LocalOcr.ReadAsync(page, region with { X = double.NaN })));
            Reject<OcrException>(() => UiPump.Wait(LocalOcr.ReadAsync(page, region with { X = 590 })));
            Reject<OcrException>(() => UiPump.Wait(LocalOcr.ReadAsync(page with { Artwork = new byte[] { 1, 2, 3 } }, region)));
            Reject<OcrException>(() => UiPump.Wait(LocalOcr.ReadAsync(page with { PixelWidth = 601 }, region)));
            Reject<OcrException>(() => UiPump.Wait(LocalOcr.ReadAsync(page, region with { Y = 250 })));
            Reject<OcrException>(() => UiPump.Wait(LocalOcr.ReadAsync(page, region with { Width = 1, Height = 1 })));
            var model = Path.Combine(AppContext.BaseDirectory, "models", "v5", "latin_PP-OCRv5_rec_mobile_infer.onnx");
            var missing = model + ".ocr-check";
            File.Move(model, missing);
            try { Reject<OcrException>(() => UiPump.Wait(LocalOcr.ReadAsync(page, region))); }
            finally { File.Move(missing, model); }
            Model(page, region);
            Window(page, region, directory, artifacts);
            ChapterDialogue();
            VerticalAndOutsideFiltering();
            OwnerPage(directory, artifacts);
            Console.WriteLine("PASS: real local Latin OCR, crop validation, review/edit/accept/cancel, stale source/crops, navigation, history, save/reopen and document lifetime.");
        }
        finally
        {
            new TranslationSettingsStore(directory).DeleteKey();
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) ||
                !Path.GetFileName(directory).StartsWith("moxzk-ocr-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unsafe OCR check cleanup path.");
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string Normalize(string value) => string.Join(" ", value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static void ChapterDialogue()
    {
        var shortPage = HardTestFixtures.Page(1);
        var tiltedPage = HardTestFixtures.Page(2);
        if (!File.Exists(shortPage) || !File.Exists(tiltedPage)) return;
        using var shortInput = File.OpenRead(shortPage);
        using var shortImage = UiPump.Wait(ImageImport.ReadAsync("1.png", shortInput));
        var shortRegion = new SourceRegion(Guid.NewGuid(), 83, 1871, 82, 43) { Kind = TextRegionKind.Balloon };
        var shortRead = UiPump.Wait(LocalOcr.ReadDraftAsync(shortImage.Document, shortRegion));
        Check(shortRead.Text == "HAH?", "Local Auto omitted a short utterance that the Latin recognizer could read.");
        var blank = UiPump.Wait(LocalOcr.ReadDraftAsync(shortImage.Document, shortRegion with { X = 30, Y = 30 }));
        Check(blank.Text.Length == 0, "Short-utterance recovery produced dialogue on a blank crop.");

        using var tiltedInput = File.OpenRead(tiltedPage);
        using var tiltedImage = UiPump.Wait(ImageImport.ReadAsync("2.png", tiltedInput));
        var tilted = new SourceRegion(Guid.NewGuid(), 66, 1250, 173, 182);
        var read = UiPump.Wait(LocalOcr.ReadDraftAsync(tiltedImage.Document, tilted));
        var words = string.Concat(read.Text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
        Check(words.Contains("youveheardof", StringComparison.Ordinal) && words.Contains("ougas", StringComparison.Ordinal) &&
            words.Contains("before", StringComparison.Ordinal) && words.Contains("right", StringComparison.Ordinal),
            "Automatic reading did not recover the angled chapter dialogue.");
    }

    private static void VerticalAndOutsideFiltering()
    {
        // Deterministic multi-column vertical projection (upright & tilted near-square block).
        using var uprightColumns = new SKBitmap(180, 190);
        using (var canvas = new SKCanvas(uprightColumns))
        using (var paint = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 3 })
        {
            canvas.Clear(SKColors.White);
            foreach (var colX in new[] { 20, 75, 130 })
                for (var row = 0; row < 4; row++)
                    canvas.DrawRect(colX, 16 + row * 40, 26, 28, paint);
        }
        var foundUpright = ChineseVerticalOcr.FindColumnsForBitmap(uprightColumns);
        Check(foundUpright.Count == 3 && foundUpright[0].Left < foundUpright[1].Left && foundUpright[1].Left < foundUpright[2].Left,
            $"Vertical column detector did not find 3 ordered columns (got {foundUpright.Count}).");

        // Rotate the 3-column block by -15 degrees so upright X-projection merges columns,
        // then confirm deskewing by +15 degrees recovers all 3 vertical columns cleanly.
        using var tilted = ChineseVerticalOcr.RotateOnWhite(uprightColumns, -15f);
        using var deskewed = ChineseVerticalOcr.RotateOnWhite(tilted, 15f);
        var foundDeskewed = ChineseVerticalOcr.FindColumnsForBitmap(deskewed);
        Check(foundDeskewed.Count == 3, $"Deskewed vertical column detection expected 3 columns, got {foundDeskewed.Count}.");

        // Dark-background check for FreeText inversion guard.
        using var whiteBg = new SKBitmap(60, 60); whiteBg.Erase(SKColors.White);
        using var darkBg = new SKBitmap(60, 60); darkBg.Erase(SKColors.Black);
        Check(!LocalOcr.IsDarkBackground(whiteBg) && LocalOcr.IsDarkBackground(darkBg),
            "Background polarity guard failed on pure white or pure black FreeText crops.");

        // Garbage & script filtering on FreeText outputs.
        var arabic = new ScriptGuess("Arabic", "arabic");
        var thai = new ScriptGuess("Thai", "th");
        var latin = new ScriptGuess("Latin", "latin");
        var common = new ScriptGuess("Common", "ch");
        var han = new ScriptGuess("HanT_vert", "ch");
        Check(!LocalOcr.IsUsableOutsideText("…", common, .95f) &&
            !LocalOcr.IsUsableOutsideText("3", common, .98f) &&
            !LocalOcr.IsUsableOutsideText("T", common, .95f) &&
            !LocalOcr.IsUsableOutsideText("7\"", latin, .90f) &&
            !LocalOcr.IsUsableOutsideText("ت", arabic, .95f) &&
            !LocalOcr.IsUsableOutsideText("ا\n****", arabic, .85f) &&
            !LocalOcr.IsUsableOutsideText("本大", han, .63f) &&
            !LocalOcr.IsUsableOutsideText("h Te", latin, .50f, .72f) &&
            !LocalOcr.IsUsableOutsideText("老", common, .85f),
            "FreeText garbage filter accepted low-confidence, single-glyph, or stray Arabic/punctuation noise.");
        Check(LocalOcr.IsUsableOutsideText("مرحبا بالعالم", arabic, .95f) &&
            LocalOcr.IsUsableOutsideText("พื้นที่", thai, .95f) &&
            LocalOcr.IsUsableOutsideText("วิ่ง!", thai, .92f) &&
            LocalOcr.IsUsableOutsideText("好可爱", common, .95f) &&
            LocalOcr.IsUsableOutsideText("05", common, .92f) &&
            LocalOcr.IsUsableOutsideText("ash", latin, .52f, .73f) &&
            LocalOcr.IsUsableOutsideText("KABUKICHO", latin, .92f),
            "FreeText garbage filter rejected valid Arabic, Thai, Chinese, or English text.");

        // OneOCR FreeText SFX noise suppression vs valid outside-balloon text.
        var und = new ScriptGuess("", null);
        Check(!LocalOcr.IsUsableOutsideText("大", und, .99f, .99f, oneOcr: true) &&
            !LocalOcr.IsUsableOutsideText("约", und, .982f, .982f, oneOcr: true) &&
            !LocalOcr.IsUsableOutsideText("ت", und, .95f, .95f, oneOcr: true) &&
            !LocalOcr.IsUsableOutsideText("7\"", und, .75f, .75f, oneOcr: true) &&
            !LocalOcr.IsUsableOutsideText("二4\nA", und, .615f, .853f, oneOcr: true) &&
            !LocalOcr.IsUsableOutsideText("二4\nA", und, .85f, .90f, oneOcr: true) &&
            !LocalOcr.IsUsableOutsideText("DD", und, .90f, .90f, oneOcr: true) &&
            !LocalOcr.IsUsableOutsideText("1ファ", und, .90f, .90f, oneOcr: true),
            "OneOCR FreeText filter accepted single-glyph, low-confidence, repeated-ASCII, or mixed-script SFX noise.");
        foreach (var command in new[] { "行け", "待て", "来い", "見ろ", "行け！", "ドン" })
        {
            Check(LocalOcr.IsUsableOutsideText(command, und, .99f, .99f, oneOcr: true) &&
                !LocalOcr.IsUsableOutsideText(command, und, .40f, .50f, oneOcr: true),
                $"Japanese outside text confidence filter failed for {command}.");
        }
        Check(LocalOcr.IsReviewCandidate("  abcdefghijkl  ", .95f) &&
            !LocalOcr.IsReviewCandidate("   ", .95f) &&
            !LocalOcr.IsReviewCandidate("abcdefghijklm", .95f),
            "OneOCR ReviewCandidate trimming/length check failed.");
        Check(LocalOcr.IsUsableOutsideText("好可爱", und, .85f, .99f, oneOcr: true) &&
            LocalOcr.IsUsableOutsideText("话说回来现在流行单挑吗", und, .89f, .99f, oneOcr: true) &&
            LocalOcr.IsUsableOutsideText("スタスタスタスタ", und, .96f, .99f, oneOcr: true) &&
            LocalOcr.IsUsableOutsideText("KABUKICHO", und, .92f, .98f, oneOcr: true) &&
            LocalOcr.IsUsableOutsideText("05", und, .92f, .95f, oneOcr: true),
            "OneOCR FreeText filter rejected valid Chinese, Japanese, English, or numeric text.");

        // Real-model verification of page 10 tilted 3-column vertical Chinese FreeText (both Auto and OneOCR).
        var page10 = Path.Combine("tests", "fixtures", "Image Chinese", "12_11.webp");
        if (File.Exists(page10) && AutoOcrModels.ChineseInstalled)
        {
            var bytes = File.ReadAllBytes(page10);
            using var bitmap = SKBitmap.Decode(bytes);
            var doc = new PageDocument(Guid.NewGuid(), "12_11.webp", bytes, bitmap.Width, bitmap.Height, []);
            var region = new SourceRegion(Guid.NewGuid(), 1034, 942, 140, 167) { Kind = TextRegionKind.FreeText };
            var read = UiPump.Wait(LocalOcr.ReadDraftAsync(doc, region));
            var letters = string.Concat(read.Text.Where(char.IsLetterOrDigit));
            Check(read.Status == "readable" && letters == "话说回来现在流行单挑吗",
                $"Tilted 3-column vertical Chinese FreeText misordered or misread: '{read.Text}'.");
            if (OperatingSystem.IsWindows())
            {
                var oneRead = UiPump.Wait(LocalOcr.ReadLocalAsync(doc, region, Moxzk.Desktop.Processing.ReadingEngine.OneOcr, allowEmpty: true, default));
                var oneLetters = string.Concat(oneRead.Text.Where(char.IsLetterOrDigit));
                Check(oneRead.Status == "readable" && oneLetters == "话说回来现在流行单挑吗",
                    $"OneOCR tilted 3-column vertical Chinese FreeText misordered or misread: '{oneRead.Text}'.");
            }
        }
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }

    private static void Model(PageDocument page, SourceRegion region)
    {
        var document = new EditorDocument();
        document.LoadProject([page with { Regions = [region] }, page with { Id = Guid.NewGuid() }]);
        document.SelectRegion(region.Id);
        var target = document.CaptureOcrTarget()!;
        var revision = document.Revision;
        Check(!document.TryApplyOcr(target, " ") && !document.TryApplyOcr(target, new string('x', 20_001)) && document.Revision == revision, "Invalid OCR changed history.");
        document.UpdateRegion(region with { X = 30 });
        Check(!document.TryApplyOcr(target, "stale"), "A changed crop accepted OCR.");
        document.Undo(); document.SelectRegion(region.Id);
        document.UpdateSource("manual correction");
        Check(!document.TryApplyOcr(target, "stale"), "OCR replaced manually edited source.");
        target = document.CaptureOcrTarget()!;
        Check(document.TryApplyTranslation(document.CaptureTranslationTarget()!, "คำแปลเดิม"), "Fixture lettering failed.");
        document.SelectText(document.SelectedText!.Id);
        document.UpdateText(document.SelectedText! with { X = 30, FontSize = 50, Bold = true });
        var lettering = document.SelectedText!;
        document.MarkSaved(document.CaptureSnapshot());
        var other = document.Pages[1].Id;
        document.SelectPage(other);
        Check(document.TryApplyOcr(target, "recognized"), "Lettering creation/formatting or navigation invalidated source OCR.");
        Check(document.SelectedPageId == other && document.Pages[0].Texts[0] == lettering && document.IsDirty, "OCR redirected selection or altered output/style.");
        document.Undo();
        Check(document.SelectedSource == "manual correction" && !document.IsDirty, "OCR was not one independent undo edit.");
        document.Redo();
        Check(document.SelectedSource == "recognized" && document.SelectedText == lettering, "OCR redo lost output.");
        target = document.CaptureOcrTarget()!;
        revision = document.Revision;
        Check(document.TryApplyOcr(target, "recognized") && document.Revision == revision, "Identical source added history.");
        document.SelectRegion(region.Id); document.DeleteSelection();
        Check(!document.TryApplyOcr(target, "stale"), "Deleted crop accepted OCR.");
        document.LoadProject([page with { Regions = [region] }]);
        Check(!document.TryApplyOcr(target, "stale"), "OCR escaped its document lifetime.");
    }

    private static void Window(PageDocument page, SourceRegion region, string directory, string? artifacts)
    {
        using var http = new HttpClient();
        var store = new TranslationSettingsStore(directory);
        UiPump.Wait(store.SaveApplicationAsync(new Moxzk.Desktop.Settings.AppPreferences { Workflow = new() { Reader = Moxzk.Desktop.Processing.ReadingEngine.Local } }, null));
        var window = new MainWindow(store, new GoogleApiClient(http));
        window.Show();
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page)), UiPump.Wait(ImageImport.DecodeAsync(page with { Id = Guid.NewGuid(), Name = "Other page.png" }))]);
        var document = window.Document;
        document.AddRegion(region.X, region.Y, region.Width, region.Height);
        document.UpdateSource("accepted source");
        region = document.SelectedRegion!;
        document.MarkSaved(document.CaptureSnapshot());
        var prompt = window.FindControl<Border>("OcrPrompt")!;
        var review = window.FindControl<TextBox>("OcrReviewText")!;
        void Click(string name) => window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var pending = window.ReadSelectedAsync();
        Check(window.FindControl<Button>("CancelProcessingButton")!.IsEnabled && !window.FindControl<Button>("OcrButton")!.IsEnabled, "OCR busy/cancel state was not immediate.");
        document.SelectPage(document.Pages[1].Id);
        UiPump.Wait(pending);
        Check(prompt.IsVisible && !document.IsDirty && document.Pages[0].Regions[0].Source == "accepted source" && document.Pages[0].Texts.IsEmpty, "Reading OCR edited source/output before acceptance.");
        Check(window.FindControl<TextBlock>("OcrPageLabel")!.Text!.Contains(page.Name) && Normalize(review.Text!) == "ARE YOU AWAKE?", "Review lost original page or recognition.");
        Check(window.FindControl<Image>("OcrPreviewImage")!.Source is not null && !window.FindControl<Control>("WorkspaceSurface")!.IsEnabled, "Review did not isolate focus and show crop.");
        SaveReview(window, artifacts, "ocr-review");
        window.Width = 1100; window.Height = 650;
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        var apply = window.FindControl<Button>("ApplyOcrButton")!;
        var position = apply.TranslatePoint(default, window)!.Value;
        Check(position.Y >= 0 && position.Y + apply.Bounds.Height <= window.Bounds.Height, "OCR confirmation clipped in compact window.");
        SaveReview(window, artifacts, "ocr-review-compact");
        review.Text = " "; Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Check(!apply.IsEnabled, "Empty OCR review could be accepted.");
        review.Text = "ARE YOU AWAKE? (reviewed)";
        Click("ApplyOcrButton");
        Check(!prompt.IsVisible && document.Pages[0].Regions[0].Source.EndsWith("(reviewed)") && document.SelectedPageId == document.Pages[1].Id && document.IsDirty, "Review acceptance lost edits or redirected selection.");
        document.Undo(); Check(!document.IsDirty, "Review acceptance was not one history step.");
        document.SelectPage(page.Id); document.SelectRegion(region.Id);
        UiPump.Wait(window.ReadSelectedAsync());
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Check(!prompt.IsVisible && !document.IsDirty, "Escape changed source or failed to dismiss OCR.");

        using (var cleaned = new SKBitmap(550, 100))
        {
            cleaned.Erase(SKColors.White);
            using var cleanedPng = cleaned.Encode(SKEncodedImageFormat.Png, 100);
            Check(document.TryApplyClean(document.CaptureCleanTarget()!, new(Guid.NewGuid(), 20, 40, 550, 100, cleanedPng.ToArray())),
                "Could not cover the original lettering in the Clean fixture.");
        }
        var canvas = window.FindControl<PageCanvas>("Canvas")!;
        window.UpdateLayout();
        document.SelectText(null);
        var point = canvas.TranslatePoint(canvas.PageToScreen(new Point(200, 80)), window)!.Value;
        window.MouseDown(point, MouseButton.Right);
        window.MouseUp(point, MouseButton.Right);
        var menu = canvas.ContextMenu!;
        Check(menu.IsOpen && document.SelectedRegionId == region.Id && window.FindControl<Button>("ReadSourceButton")!.IsVisible,
            "Right-click did not select the original frame and offer OCR.");
        ((MenuItem)menu.Items[0]!).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Close();
        UiPump.Until(() => prompt.IsVisible);
        Check(Normalize(review.Text!) == "ARE YOU AWAKE?" && document.SelectedPage!.Patches.Length == 1,
            "OCR read the cleaned pixels or changed the Clean patch.");
        SaveReview(window, artifacts, "ocr-before-clean-preview");
        Click("CancelOcrReviewButton");
        document.Undo();

        document.AddRegion(20, 250, 200, 80);
        Click("ReadSourceButton");
        UiPump.Until(() => prompt.IsVisible);
        Check(string.IsNullOrWhiteSpace(review.Text) && !apply.IsEnabled &&
            window.FindControl<Image>("OcrPreviewImage")!.Source is not null,
            "An empty OCR result hid its original preview or could overwrite the source.");
        Click("CancelOcrReviewButton");
        document.Undo(); document.SelectRegion(region.Id);

        pending = window.ReadSelectedAsync(); document.UpdateSource("edited during OCR"); UiPump.Wait(pending);
        Check(!prompt.IsVisible && document.SelectedSource == "edited during OCR", "OCR overwrote a newer source edit.");
        pending = window.ReadSelectedAsync(); document.UpdateRegion(document.SelectedRegion! with { X = 25 }); UiPump.Wait(pending);
        Check(!prompt.IsVisible, "A moved crop showed an obsolete review.");
        using (var cancellation = new CancellationTokenSource())
        { pending = window.ReadSelectedAsync(cancellation.Token); cancellation.Cancel(); UiPump.Wait(pending); }
        Check(!prompt.IsVisible, "Cancelled OCR showed a late review.");
        var project = Path.Combine(directory, "ocr.moxzk");
        pending = window.ReadSelectedAsync();
        UiPump.Wait(window.SaveProjectToAsync(project));
        UiPump.Wait(pending);
        Check(prompt.IsVisible && !document.IsDirty, "Save during OCR lost review or changed dirty state.");
        review.Text = "accepted after save"; Click("ApplyOcrButton");
        Check(document.IsDirty, "Later accepted OCR was incorrectly marked saved.");
        document.Undo();
        pending = window.ReadSelectedAsync();
        UiPump.Wait(window.OpenProjectFromAsync(project)); UiPump.Wait(pending);
        Check(!prompt.IsVisible && document.SelectedPage!.Regions[0].Source == "edited during OCR", "Old OCR escaped project replacement.");
        document.SelectRegion(region.Id); document.UpdateSource("unsaved");
        pending = window.ReadSelectedAsync(); window.Close();
        UiPump.Until(() => window.FindControl<Border>("ClosePrompt")!.IsVisible);
        UiPump.Wait(pending);
        Check(!prompt.IsVisible, "OCR covered an unsaved-work decision.");
        Click("KeepEditingButton"); UiPump.Until(() => prompt.IsVisible);
        window.Close();
        Check(window.IsVisible && !prompt.IsVisible, "Closing OCR review closed the document.");
        document.MarkSaved(document.CaptureSnapshot());
        pending = window.ReadSelectedAsync(); window.Close(); UiPump.Wait(pending);
        Check(!window.IsVisible && !prompt.IsVisible, "OCR published after window close.");
    }

    private static void OwnerPage(string directory, string? artifacts)
    {
        var path = Environment.GetEnvironmentVariable("MOXZK_TRANSLATION_TEST_IMAGE");
        if (string.IsNullOrWhiteSpace(path)) return;
        using var input = File.OpenRead(path);
        using var page = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(path), input));
        var store = new TranslationSettingsStore(directory);
        UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th"), "isolated-ocr-test"));
        using var handler = new TranslationHandler();
        using var http = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(http));
        window.Show(); window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page.Document))]);
        window.Document.AddRegion(700, 230, 230, 240);
        UiPump.Wait(window.ReadSelectedAsync());
        Check(window.FindControl<Border>("OcrPrompt")!.IsVisible && Normalize(window.FindControl<TextBox>("OcrReviewText")!.Text!) == "ARE YOU AWAKE ?", "Owner crop OCR did not preserve expected dialogue and punctuation.");
        SaveReview(window, artifacts, "ocr-owner-review");
        window.FindControl<Button>("ApplyOcrButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var accepted = window.Document.SelectedSource;
        UiPump.Wait(window.TranslateSelectedAsync());
        Check(handler.Source == accepted && window.Document.SelectedText?.Text == "ตื่นอยู่หรือเปล่า?", "Translation did not consume accepted real OCR.");
        var project = Path.Combine(directory, "owner-ocr.moxzk");
        UiPump.Wait(window.SaveProjectToAsync(project)); UiPump.Wait(window.OpenProjectFromAsync(project));
        Check(Normalize(window.Document.SelectedPage!.Regions[0].Source) == "ARE YOU AWAKE ?" && window.Document.SelectedPage.Texts[0].Text == "ตื่นอยู่หรือเปล่า?" &&
            window.Document.SelectedPage.Artwork.Span.SequenceEqual(page.Document.Artwork.Span), "OCR-to-translation roundtrip lost accepted source/output or original artwork.");
        if (artifacts is not null) File.Copy(project, Path.Combine(artifacts, "ocr-owner.moxzk"), true);
        using var artwork = UiPump.Wait(ImageImport.DecodeAsync(window.Document.SelectedPage));
        UiPump.Wait(PageExport.PngAsync(Path.Combine(artifacts ?? directory, "ocr-owner.png"), window.Document.SelectedPage, artwork.Image));
        window.Close();
    }

    private sealed class TranslationHandler : HttpMessageHandler
    {
        public string? Source { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Source = CloudFixture.Frames(body).Single(f => f.GetProperty("translate").GetBoolean()).GetProperty("source").GetString();
            return CloudFixture.Reply(body, _ => "ตื่นอยู่หรือเปล่า?");
        }
    }

    private static void SaveReview(MainWindow window, string? directory, string name)
    {
        if (directory is null) return;
        Directory.CreateDirectory(directory);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing OCR review frame.");
        frame.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
    }
}

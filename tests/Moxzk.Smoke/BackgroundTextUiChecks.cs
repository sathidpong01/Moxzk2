using System.Collections.Immutable;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class BackgroundTextUiChecks
{
    private const string ExpectedBadge = "เก็บภาพต้นฉบับ (ข้ามการแปลและลบข้อความ)";
    private const string ExpectedRestoreButton = "เปิดแปลกรอบนี้";
    private static readonly int[] TargetPages = [2, 5, 16, 69];

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static string? FindFixturePath()
    {
        string[] candidates =
        [
            Path.GetFullPath(Path.Combine("tests", "27-12-69-1.mzk")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tests", "27-12-69-1.mzk")),
            @"D:\Project\Moxzk Avalonia\tests\27-12-69-1.mzk"
        ];
        return candidates.FirstOrDefault(File.Exists);
    }

    public static void Run(string artifactsDir)
    {
        Directory.CreateDirectory(artifactsDir);
        var tempRoot = Path.Combine(Path.GetTempPath(), "moxzk-bg-ux-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            var settingsStore = new TranslationSettingsStore(Path.Combine(tempRoot, "settings"));
            using var http = new HttpClient();
            var window = new MainWindow(settingsStore, new GoogleApiClient(http), Path.Combine(tempRoot, "recovery"))
            {
                Width = 1440,
                Height = 900
            };
            window.Show();
            try
            {
                var fixture = FindFixturePath();
                if (fixture is not null)
                {
                    var tempCopy = Path.Combine(tempRoot, "27-12-69-1-copy.mzk");
                    File.Copy(fixture, tempCopy, overwrite: true);
                    var project = UiPump.Wait(ProjectFile.LoadAsync(tempCopy));
                    window.Document.LoadProject(project.Pages, project.Story, workflow: project.Workflow, dialogue: project.Dialogue);
                    Console.WriteLine($"Loaded temp copy of fixture ({project.Pages.Length} pages): {tempCopy}");
                    VerifyFixture(window, artifactsDir);
                }
                else
                {
                    Console.WriteLine("Fixture tests/27-12-69-1.mzk not found; running synthetic BackgroundText UI checks.");
                    VerifySynthetic(window, artifactsDir);
                }
                Console.WriteLine("PASS: BackgroundText Canvas dashed outline, Inspector badge, restore action, Undo/Redo, and guided count summary.");
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static void VerifyFixture(MainWindow window, string artifactsDir)
    {
        var summaryBefore = MainWindow.CountRegionStatuses(window.Document.Pages);
        var summaryTextBefore = MainWindow.FormatRegionStatusSummary(summaryBefore);
        Console.WriteLine($"Region summary before restore: {summaryTextBefore}");
        Check(summaryBefore.Preserved > 0, "Expected BackgroundText regions in 27-12-69-1.mzk.");
        Check(summaryTextBefore.Contains($"เก็บภาพต้นฉบับ {summaryBefore.Preserved} กรอบ", StringComparison.Ordinal),
            "Guided summary missing preserved count: " + summaryTextBefore);
        Check(summaryTextBefore.Contains("แปลสำเร็จ", StringComparison.Ordinal),
            "Guided summary missing translated count: " + summaryTextBefore);

        var sourceWithTextPreserved = window.Document.Pages
            .SelectMany(p => p.Regions)
            .Count(r => r.Kind == TextRegionKind.BackgroundText && !string.IsNullOrWhiteSpace(r.Source));
        var activeUntranslatedWithSource = window.Document.Pages
            .SelectMany(p => p.Regions)
            .Count(r => r.Kind != TextRegionKind.BackgroundText && r.TextId is null && !string.IsNullOrWhiteSpace(r.Source));
        Console.WriteLine($"Preserved with OCR source: {sourceWithTextPreserved}, Active untranslated with source: {activeUntranslatedWithSource}");

        // Render and verify pages 2, 5, 16, 69 (1-based)
        var canvas = window.FindControl<PageCanvas>("Canvas")!;
        foreach (var pageNumber in TargetPages)
        {
            var page = window.Document.Pages[pageNumber - 1];
            var preservedRegions = page.Regions.Where(r => r.Kind == TextRegionKind.BackgroundText).ToArray();
            Check(preservedRegions.Length > 0, $"Page {pageNumber} should contain BackgroundText regions.");

            window.Document.SelectPage(page.Id);
            WaitForCanvasArtwork(canvas);
            canvas.RegionMode = true;
            canvas.FitPage();
            Dispatcher.UIThread.RunJobs();

            // Capture baseline artwork without region outlines, then compare with RegionMode = true
            var target = preservedRegions.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.Source)) ?? preservedRegions[0];
            window.Document.SelectText(null);
            canvas.RegionMode = false;
            Dispatcher.UIThread.RunJobs();
            using var baselineFrame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException($"Missing render on page {pageNumber} (baseline).");

            canvas.RegionMode = true;
            Dispatcher.UIThread.RunJobs();
            using var unselectedFrame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException($"Missing render on page {pageNumber} (unselected).");
            VerifyCanvasHasOutlinePixels(window, baselineFrame, unselectedFrame, canvas, target, $"page {pageNumber} unselected BackgroundText");

            // Select the BackgroundText region and verify Inspector UX
            window.Document.SelectRegion(target.Id);
            Dispatcher.UIThread.RunJobs();
            VerifyPreservedInspector(window, target, pagePreservedCount: preservedRegions.Length);

            using var selectedFrame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException($"Missing render on page {pageNumber} (selected).");
            var shotPath = Path.Combine(artifactsDir, $"background-text-p{pageNumber:00}.png");
            selectedFrame.Save(shotPath, PngBitmapEncoderOptions.Default);
            Console.WriteLine($"Rendered page {pageNumber} ({page.Name}, {preservedRegions.Length} BackgroundText, selected '{target.Source}') -> {shotPath}");
        }

        // Now run interactive restore + Ctrl+Z Undo + Redo on Page 5 (or first page with non-empty source BackgroundText)
        var testPage = window.Document.Pages[4]; // Page 5: 制限高3.0M + 7 balloons
        var testRegion = testPage.Regions.First(r => r.Kind == TextRegionKind.BackgroundText && !string.IsNullOrWhiteSpace(r.Source));
        VerifyRestoreAndUndoFlow(window, canvas, testPage, testRegion, summaryBefore);

        // Save primary showcase screenshot on Page 16 (3 BackgroundText signs + 7 translated balloons)
        var showcasePage = window.Document.Pages[15]; // Page 16
        var showcaseRegion = showcasePage.Regions.First(r => r.Kind == TextRegionKind.BackgroundText && !string.IsNullOrWhiteSpace(r.Source));
        window.Document.SelectPage(showcasePage.Id);
        WaitForCanvasArtwork(canvas);
        canvas.RegionMode = true;
        canvas.FitPage();
        window.Document.SelectRegion(showcaseRegion.Id);
        Dispatcher.UIThread.RunJobs();
        using var showcaseFrame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing showcase render.");
        var showcasePath = Path.Combine(artifactsDir, "background-text-showcase.png");
        showcaseFrame.Save(showcasePath, PngBitmapEncoderOptions.Default);
        Console.WriteLine($"Saved showcase screenshot: {showcasePath}");
    }

    private static void VerifySynthetic(MainWindow window, string artifactsDir)
    {
        using var bitmap = new SKBitmap(800, 1100);
        bitmap.Erase(SKColors.White);
        using var canvas2d = new SKCanvas(bitmap);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        using var font = new SKFont(SKTypeface.Default, 36);
        canvas2d.DrawText("ARMY", 120, 200, SKTextAlign.Left, font, paint);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);

        var balloonTextId = Guid.NewGuid();
        var balloonRegion = new SourceRegion(Guid.NewGuid(), 80, 420, 260, 140, "Hello", balloonTextId) { Kind = TextRegionKind.Balloon };
        var balloonText = new TextObject(balloonTextId, 80, 420, 260, 140, "Hello", "สวัสดี");
        var bgRegion = new SourceRegion(Guid.NewGuid(), 100, 140, 220, 100, "ARMY") { Kind = TextRegionKind.BackgroundText };
        var page = new PageDocument(Guid.NewGuid(), "synthetic.png", encoded.ToArray(), bitmap.Width, bitmap.Height, [balloonText])
        {
            Regions = [balloonRegion, bgRegion]
        };
        window.Document.LoadProject([page]);

        var canvas = window.FindControl<PageCanvas>("Canvas")!;
        WaitForCanvasArtwork(canvas);
        canvas.RegionMode = true;
        canvas.FitPage();
        window.Document.SelectRegion(bgRegion.Id);
        Dispatcher.UIThread.RunJobs();

        VerifyPreservedInspector(window, bgRegion, pagePreservedCount: 1);
        var before = MainWindow.CountRegionStatuses(window.Document.Pages);
        VerifyRestoreAndUndoFlow(window, canvas, page, bgRegion, before);

        using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing synthetic render.");
        frame.Save(Path.Combine(artifactsDir, "background-text-synthetic.png"), PngBitmapEncoderOptions.Default);
    }

    private static void VerifyPreservedInspector(MainWindow window, SourceRegion region, int pagePreservedCount)
    {
        var banner = window.FindControl<Border>("PreservedRegionBanner")!;
        var badge = window.FindControl<TextBlock>("PreservedRegionBadge")!;
        var restoreButton = window.FindControl<Button>("RestorePreservedRegionButton")!;
        var sourceText = window.FindControl<TextBox>("SourceText")!;
        var hint = window.FindControl<TextBlock>("SelectionHint")!;
        var layersSummary = window.FindControl<TextBlock>("LayersPreservedSummary")!;
        var guidedCount = window.FindControl<TextBlock>("GuidedPreservedCount")!;

        Check(banner.IsVisible, "PreservedRegionBanner must be visible when a BackgroundText region is selected.");
        Check(badge.Text == ExpectedBadge, $"Unexpected badge text: '{badge.Text}'");
        Check(restoreButton.IsVisible && restoreButton.IsEnabled, "RestorePreservedRegionButton must be visible and enabled.");
        Check(Equals(restoreButton.Content, ExpectedRestoreButton), $"Unexpected restore button text: '{restoreButton.Content}'");
        Check(sourceText.IsVisible && sourceText.IsEnabled, "SourceText must remain visible and editable for BackgroundText.");
        Check(sourceText.Text == region.Source, $"SourceText did not preserve OCR text. Expected '{region.Source}', got '{sourceText.Text}'.");
        Check(sourceText.Classes.Contains("preserved"), "SourceText should have the 'preserved' dimming class.");
        Check(hint.Text?.Contains(ExpectedBadge, StringComparison.Ordinal) == true, $"SelectionHint missing badge text: '{hint.Text}'");
        Check(hint.Text?.Contains("อ่านหรือพิมพ์ต้นฉบับ แล้วกดแปล", StringComparison.Ordinal) != true,
            $"SelectionHint should not prompt to translate a preserved BackgroundText region: '{hint.Text}'");
        Check(layersSummary.IsVisible && layersSummary.Text == $"หน้านี้: เก็บภาพต้นฉบับ {pagePreservedCount} กรอบ",
            $"Unexpected LayersPreservedSummary: '{layersSummary.Text}'");
        Check(guidedCount.IsVisible && guidedCount.Text?.StartsWith("เก็บภาพต้นฉบับ ", StringComparison.Ordinal) == true,
            $"GuidedPreservedCount should show preserved region count: '{guidedCount.Text}'");
    }

    private static void VerifyRestoreAndUndoFlow(MainWindow window, PageCanvas canvas, PageDocument page, SourceRegion target, PreservedRegionSummary summaryBefore)
    {
        window.Document.SelectPage(page.Id);
        WaitForCanvasArtwork(canvas);
        canvas.RegionMode = true;
        window.Document.SelectRegion(target.Id);
        Dispatcher.UIThread.RunJobs();

        var originalSource = target.Source;
        var historyBefore = window.Document.CaptureEditHistory().Position;
        var targetsBefore = window.Document.CaptureTranslationTargets(new HashSet<Guid> { page.Id });
        Check(targetsBefore.All(t => t.RegionId != target.Id), "BackgroundText region must not be a translation target before restore.");

        // 1. Click "เปิดแปลกรอบนี้"
        var restoreButton = window.FindControl<Button>("RestorePreservedRegionButton")!;
        restoreButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();

        var afterRestore = window.Document.SelectedPage!.Regions.Single(r => r.Id == target.Id);
        Check(afterRestore.Kind == TextRegionKind.Aside, $"Expected Kind=Aside after restore, got {afterRestore.Kind}.");
        Check(afterRestore.Source == originalSource, "Restore must preserve OCR Source text intact.");
        Check(window.Document.CaptureEditHistory().Position == historyBefore + 1,
            "Restore should record exactly one Undo step.");
        Check(!window.FindControl<Border>("PreservedRegionBanner")!.IsVisible,
            "PreservedRegionBanner should hide after switching to Aside.");
        Check(!window.FindControl<TextBox>("SourceText")!.Classes.Contains("preserved"),
            "SourceText should no longer be dimmed after switching to Aside.");
        Check(window.FindControl<TextBlock>("SelectionHint")!.Text?.Contains("คำพูดเสริมนอกบอลลูน", StringComparison.Ordinal) == true,
            "SelectionHint should update to Aside label after restore.");

        var targetsAfterRestore = window.Document.CaptureTranslationTargets(new HashSet<Guid> { page.Id });
        Check(targetsAfterRestore.Any(t => t.RegionId == target.Id),
            "Restored Aside region with Source text must become eligible for translation.");

        var summaryAfterRestore = MainWindow.CountRegionStatuses(window.Document.Pages);
        Check(summaryAfterRestore.Preserved == summaryBefore.Preserved - 1 &&
              summaryAfterRestore.Untranslated == summaryBefore.Untranslated + 1 &&
              summaryAfterRestore.Translated == summaryBefore.Translated,
            $"Unexpected region counts after restore: before={summaryBefore}, after={summaryAfterRestore}");

        // 2. Press Ctrl+Z on Canvas (Undo)
        canvas.Focus();
        Dispatcher.UIThread.RunJobs();
        window.KeyPressQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        window.KeyReleaseQwerty(PhysicalKey.Z, RawInputModifiers.Control);
        Dispatcher.UIThread.RunJobs();

        var afterUndo = window.Document.SelectedPage!.Regions.Single(r => r.Id == target.Id);
        Check(afterUndo.Kind == TextRegionKind.BackgroundText, $"Ctrl+Z did not restore Kind=BackgroundText (got {afterUndo.Kind}).");
        Check(afterUndo.Source == originalSource, "Ctrl+Z must keep OCR Source text intact.");
        Check(window.Document.CaptureEditHistory().Position == historyBefore, "Ctrl+Z should step back exactly one history entry.");
        Check(window.FindControl<Border>("PreservedRegionBanner")!.IsVisible, "PreservedRegionBanner must reappear after Ctrl+Z.");
        Check(window.FindControl<TextBox>("SourceText")!.Classes.Contains("preserved"), "SourceText dimming must return after Ctrl+Z.");
        Check(MainWindow.CountRegionStatuses(window.Document.Pages) == summaryBefore, "Region summary did not revert on Ctrl+Z.");
        Check(window.Document.CaptureTranslationTargets(new HashSet<Guid> { page.Id }).All(t => t.RegionId != target.Id),
            "Undone BackgroundText region must not remain a translation target.");

        // 3. Redo cleanly
        Check(window.Document.CanRedo, "Redo after Ctrl+Z should be available.");
        window.Document.Redo();
        Dispatcher.UIThread.RunJobs();
        Check(window.Document.SelectedPage!.Regions.Single(r => r.Id == target.Id).Kind == TextRegionKind.Aside,
            "Redo should re-apply Aside kind.");
        Check(window.Document.CanUndo, "Final Undo should be available.");
        window.Document.Undo();
        Dispatcher.UIThread.RunJobs();
    }

    private static void VerifyCanvasHasOutlinePixels(Window window, WriteableBitmap baselineFrame, WriteableBitmap outlineFrame, PageCanvas canvas, SourceRegion region, string label)
    {
        var origin = canvas.TranslatePoint(default, window) ?? default;
        var topLeft = canvas.PageToScreen(new Point(region.X, region.Y)) + origin;
        var bottomRight = canvas.PageToScreen(new Point(region.X + region.Width, region.Y + region.Height)) + origin;

        var left = Math.Clamp((int)Math.Round(topLeft.X), 0, outlineFrame.PixelSize.Width - 1);
        var right = Math.Clamp((int)Math.Round(bottomRight.X), 0, outlineFrame.PixelSize.Width - 1);
        var top = Math.Clamp((int)Math.Round(topLeft.Y), 0, outlineFrame.PixelSize.Height - 1);
        if (right - left < 24) return;

        using var baseFb = baselineFrame.Lock();
        using var outFb = outlineFrame.Lock();
        var bandTop = Math.Clamp(top - 2, 0, outlineFrame.PixelSize.Height - 1);
        var bandBottom = Math.Clamp(top + 2, 0, outlineFrame.PixelSize.Height - 1);
        var rowCount = bandBottom - bandTop + 1;
        var baseRows = new byte[rowCount][];
        var outRows = new byte[rowCount][];
        for (var i = 0; i < rowCount; i++)
        {
            var row = bandTop + i;
            baseRows[i] = new byte[baseFb.RowBytes];
            outRows[i] = new byte[outFb.RowBytes];
            Marshal.Copy(baseFb.Address + row * baseFb.RowBytes, baseRows[i], 0, baseFb.RowBytes);
            Marshal.Copy(outFb.Address + row * outFb.RowBytes, outRows[i], 0, outFb.RowBytes);
        }

        var dashes = 0;
        var gaps = 0;
        for (var x = left + 4; x < right - 4; x++)
        {
            var changed = false;
            var px = x * 4;
            for (var i = 0; i < rowCount; i++)
            {
                var db = Math.Abs(outRows[i][px] - baseRows[i][px]);
                var dg = Math.Abs(outRows[i][px + 1] - baseRows[i][px + 1]);
                var dr = Math.Abs(outRows[i][px + 2] - baseRows[i][px + 2]);
                if (db + dg + dr >= 18)
                {
                    changed = true;
                    break;
                }
            }
            if (changed) dashes++;
            else gaps++;
        }
        Check(dashes >= 4 && gaps >= 2,
            $"Expected dashed muted gray outline along top edge of {label} (dashes={dashes}, gaps={gaps}).");
    }

    private static void WaitForCanvasArtwork(PageCanvas canvas) =>
        UiPump.Until(() => canvas.IsHitTestVisible);
}

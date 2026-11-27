using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class LetteringChecks
{
    private const string Thai = "กว่าจะพาคุณมาถึงที่นี่ได้ ลำบากเอาเรื่องเหมือนกันนะ";
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private static void RejectOverflow(Action action)
    { try { action(); } catch (InvalidOperationException ex) when (ex.Message.Contains("ล้นกรอบ", StringComparison.Ordinal)) { return; } throw new InvalidOperationException("Clipped export was accepted."); }
    private static byte[] Png(Bitmap bitmap)
    { using var data = new MemoryStream(); bitmap.Save(data, PngBitmapEncoderOptions.Default); return data.ToArray(); }
    private sealed class Handler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            return CloudFixture.AdaptAsync(request, CloudFixture.TextReply(Thai));
        }
    }

    public static void Run(string? artifacts)
    {
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-lettering-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var store = new TranslationSettingsStore(directory);
        try
        {
            using var source = new SKBitmap(720, 900); source.Erase(SKColors.White);
            using var image = source.Encode(SKEncodedImageFormat.Png, 100);
            var region = new SourceRegion(Guid.NewGuid(), 40, 50, 160, 110, "accepted source");
            var page = new PageDocument(Guid.NewGuid(), "Thai.png", image.ToArray(), 720, 900, []) { Regions = [region] };
            var original = new TextObject(Guid.NewGuid(), 40, 50, 160, 110, Text: Thai, FontSize: 64);
            Check(TextFitting.Overflows(original), "Thai clipping regression fixture does not overflow.");
            var font = TextFitting.FontSizeToFit(original);
            Check(font is >= 12 and < 64 && !TextFitting.Overflows(original with { FontSize = font.Value }), "Long Thai output was not fitted to its frame.");
            Check(TextFitting.Overflows(original with { FontSize = font!.Value + 1 }), "Fit left an unnecessarily small font.");
            Check(TextFitting.FontSizeToFit(original with { Width = 5, Height = 5 }) is null, "Fit silently shrank unreadable text below the automatic minimum.");
            var small = original with { Text = "น้ำ", FontSize = 9, Width = 160, Height = 110 };
            Check(TextFitting.FontSizeToFit(small) == 9 && TextFitting.FontSizeToFit(small with { Text = "" }) == 9 &&
                !TextFitting.Overflows(small with { Text = "\n\n\n", Height = 1 }), "Fit enlarged existing small text or treated blank content as clipped lettering.");
            var model = new EditorDocument(); model.LoadProject([page]); model.SelectRegion(region.Id);
            try { model.TryApplyTranslation(model.CaptureTranslationTarget()!, Thai, double.NaN); throw new InvalidOperationException("Invalid prepared font accepted."); }
            catch (ArgumentOutOfRangeException) { }
            Check(!model.IsDirty, "Invalid prepared font created a history edit.");
            using var artwork = UiPump.Wait(ImageImport.DecodeAsync(page));
            foreach (var alignment in Enum.GetValues<ParagraphAlignment>())
            foreach (var bold in new[] { false, true })
            foreach (var spacing in new[] { 50.0, 120, 180 })
            foreach (var phrase in new[] { Thai, "ตื่นอยู่ไหม?", "น้ำ กิ๊ง ผู้ใหญ่\nแล้วตื่นมาที่นี่ได้ยังไง?!", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789" })
            {
                var candidate = original with { Text = phrase, Bold = bold, Italic = alignment != ParagraphAlignment.Left,
                    Underline = spacing != 120, Alignment = alignment, LineSpacing = spacing,
                    OutlineWidth = spacing == 120 ? 0 : 2.5, OutlineColor = 0xFF993333 };
                var size = TextFitting.FontSizeToFit(candidate);
                Check(size is not null, $"Representative Thai/Latin text could not fit: {alignment}, bold={bold}, italic={candidate.Italic}, underline={candidate.Underline}, spacing={spacing}: {phrase}");
                var fitted = candidate with { FontSize = size!.Value };
                var fittedPage = page with { Texts = [fitted] };
                using var clipped = PageExport.Render(fittedPage, artwork.Image);
                using var complete = Unclipped(fittedPage, artwork.Image);
                if (!Png(clipped).SequenceEqual(Png(complete)))
                {
                    if (artifacts is not null) { Directory.CreateDirectory(artifacts); clipped.Save(Path.Combine(artifacts, "fit-clipped.png"), PngBitmapEncoderOptions.Default); complete.Save(Path.Combine(artifacts, "fit-unclipped.png"), PngBitmapEncoderOptions.Default); }
                    using var measured = FullText.Layout(fitted);
                    using var before = SKBitmap.Decode(Png(complete)); using var after = SKBitmap.Decode(Png(clipped));
                    var changes = new List<(int X, int Y)>();
                    for (var y = 0; y < before.Height; y++) for (var x = 0; x < before.Width; x++) if (before.GetPixel(x, y) != after.GetPixel(x, y)) changes.Add((x, y));
                    throw new InvalidOperationException($"Fitted {alignment}/{bold} size={size} glyphs clipped at {changes.Min(p => p.X)},{changes.Min(p => p.Y)}..{changes.Max(p => p.X)},{changes.Max(p => p.Y)}; width={measured.Width}, height={measured.Height}, extent={measured.Extent}, leading={measured.OverhangLeading}, trailing={measured.OverhangTrailing}, after={measured.OverhangAfter}: {phrase}");
                }
            }
            var fittedText = original with { FontSize = font.Value };
            var good = page with { Texts = [fittedText] };
            var bad = page with { Id = Guid.NewGuid(), Texts = [original], Regions = [] };
            var png = Path.Combine(directory, "preserve.png"); var zip = Path.Combine(directory, "preserve.zip");
            File.WriteAllBytes(png, [1, 2, 3]); File.WriteAllBytes(zip, [4, 5, 6]);
            RejectOverflow(() => UiPump.Wait(PageExport.PngAsync(png, bad, artwork.Image)));
            RejectOverflow(() => UiPump.Wait(PageExport.ZipAsync(zip, [good, bad], new Dictionary<Guid, Bitmap> { [good.Id] = artwork.Image, [bad.Id] = artwork.Image })));
            Check(File.ReadAllBytes(png).SequenceEqual(new byte[] { 1, 2, 3 }) && File.ReadAllBytes(zip).SequenceEqual(new byte[] { 4, 5, 6 }) && Directory.GetFiles(directory, "*.tmp").Length == 0,
                "Overflow rejection replaced an existing export or left a temporary file.");
            UiPump.Wait(PageExport.PngAsync(png, good, artwork.Image));
            UiPump.Wait(PageExport.ZipAsync(zip, [good], new Dictionary<Guid, Bitmap> { [good.Id] = artwork.Image }));
            using (var archive = ZipFile.OpenRead(zip))
            using (var input = archive.Entries.Single().Open())
            using (var data = new MemoryStream())
            { input.CopyTo(data); Check(data.ToArray().SequenceEqual(File.ReadAllBytes(png)), "Fitted PNG/ZIP pixels disagree."); }
            var project = Path.Combine(directory, "font.moxzk"); UiPump.Wait(ProjectFile.SaveAsync(project, new(Guid.NewGuid(), 0, [good])));
            Check(UiPump.Wait(ProjectFile.LoadAsync(project)).Pages[0].Texts.Single() == fittedText, "Fitted typography did not survive project roundtrip.");

            UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th"), "isolated-fit-secret"));
            using var handler = new Handler(); using var http = new HttpClient(handler);
            var window = new MainWindow(store, new GoogleApiClient(http)); window.Show();
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
            window.Document.SelectRegion(region.Id); var crop = window.Document.SelectedRegion!;
            UiPump.Wait(window.TranslateSelectedAsync());
            var translated = window.Document.SelectedText!;
            Check(!TextFitting.Overflows(translated) && translated.FontSize < TextObject.InitialFontSize(page.PixelWidth) && window.Document.SourceOfSelection == crop with { TextId = translated.Id },
                "Selected translation was not fitted or changed its OCR crop.");
            window.Document.Undo(); Check(window.Document.SelectedPage!.Texts.IsEmpty, "Auto-fit and translation were separate Undo steps.");
            window.Document.Redo(); Check(window.Document.SelectedText == translated, "Redo changed fitted geometry/font.");
            var calls = handler.Calls;
            window.Document.SelectText(translated.Id); window.Document.UpdateText(translated with { FontSize = 64 });
            UiPump.Wait(window.TranslateSelectedAsync());
            Check(window.Document.SelectedText!.FontSize == 64, "Retranslation silently changed user typography.");
            window.Document.MarkSaved(window.Document.CaptureSnapshot());
            window.FindControl<MenuItem>("ExportCurrentMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Dispatcher.UIThread.RunJobs();
            Check(ToastChecks.Host(window).History[0].Title.Contains("ยังส่งออกไม่ได้") && window.Document.SelectedTextId == translated.Id && !window.Document.IsDirty,
                "Export did not reveal overflow before opening the native picker, or changed saved content.");
            Frame(window, artifacts, "lettering-overflow");
            Click(window, "FitTextButton");
            Check(!window.FindControl<PageCanvas>("Canvas")!.SelectedTextOverflows && window.Document.SelectedRegionId is null && window.Document.SourceOfSelection == crop with { TextId = translated.Id },
                "Manual Fit did not resolve overflow independently of source crop.");
            var fittedAgain = window.Document.SelectedText!;
            window.Document.Undo(); Check(window.Document.SelectedText!.FontSize == 64, "Fit was not one Undo step.");
            window.Document.Redo(); Check(window.Document.SelectedText == fittedAgain && handler.Calls == calls + 1, "Fit Undo/Redo sent a translation request.");
            var second = page with { Id = Guid.NewGuid(), Regions = [region with { Id = Guid.NewGuid() }] };
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(second))]);
            UiPump.Wait(window.TranslatePagesAsync(new HashSet<Guid> { second.Id }));
            Check(window.Document.SelectedPage!.Texts.Length == 1 && !TextFitting.Overflows(window.Document.SelectedPage.Texts[0]), "Batch translation bypassed initial text fitting.");
            window.Document.SelectPage(page.Id);
            var tiny = fittedAgain with { Width = 5, Height = 5 };
            window.Document.SelectText(tiny.Id); window.Document.UpdateText(tiny);
            Click(window, "FitTextButton"); Check(window.Document.SelectedText == tiny, "A failed Fit changed user geometry/type size.");
            window.Document.Undo(); window.Document.SelectPage(second.Id);
            window.Document.SelectText(window.Document.SelectedPage!.Texts[0].Id);
            window.Document.UpdateText(window.Document.SelectedText! with { FontSize = 64 });
            window.Document.SelectPage(page.Id);
            window.FindControl<MenuItem>("ExportAllMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Dispatcher.UIThread.RunJobs();
            Check(window.Document.SelectedPageId == second.Id && window.FindControl<PageCanvas>("Canvas")!.SelectedTextOverflows, "All-page export did not find off-page overflow.");
            Click(window, "FitTextButton"); ToastChecks.Host(window).ClearVisible(); Frame(window, artifacts, "lettering-fitted");
            window.Width = 1100; window.Height = 650; Dispatcher.UIThread.RunJobs(); window.FindControl<PageCanvas>("Canvas")!.FitPage(); Frame(window, artifacts, "lettering-fitted-compact");
            foreach (var name in new[] { "FitTextButton", "FloatingFitTextButton" })
            {
                var button = window.FindControl<Button>(name)!;
                Check(ToolTip.GetTip(button) is not null && !string.IsNullOrWhiteSpace(ControlAutomationPeer.CreatePeerForElement(button)?.GetName()), "Fit command lacks an accessible name.");
            }
            var impossible = page with { Id = Guid.NewGuid(), Regions = [region with { Id = Guid.NewGuid(), Width = 5, Height = 5 }] };
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(impossible))]);
            UiPump.Wait(window.TranslatePagesAsync(new HashSet<Guid> { impossible.Id }));
            Check(window.Document.SelectedText is null && window.Document.SelectedPage!.Texts.Single() is { FontSize: 12, Text: Thai } &&
                TextFitting.Overflows(window.Document.SelectedPage.Texts.Single()) && !window.FindControl<Button>("RetryButton")!.IsEnabled,
                "An impossibly small crop lost translated content, went below the automatic floor, or incorrectly queued an API retry.");
            Click(window, "ReportButton");
            Check(window.FindControl<ListBox>("BatchReportList")!.Items.OfType<string>().Single().Contains("ข้อความยังล้นกรอบ", StringComparison.Ordinal), "Queue report hid an unresolved layout warning.");
            Click(window, "BatchCloseButton");
            window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close();
            WarningVisibility(page, artifacts);
            Console.WriteLine("PASS: Thai/Latin actual glyph parity after fit, minimum size, selected/batch initial fitting, explicit Fit and Undo, retained source/manual style, project roundtrip, overflow-safe PNG/ZIP and export scope navigation.");
        }
        finally
        {
            store.DeleteKey();
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) ||
                !Path.GetFileName(directory).StartsWith("moxzk-lettering-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe lettering cleanup.");
            Directory.Delete(directory, true);
        }
    }

    private static void WarningVisibility(PageDocument page, string? artifacts)
    {
        var good = new TextObject(Guid.NewGuid(), 40, 100, 160, 110, Text: "พอดี", FontSize: 18);
        var bad = new TextObject(Guid.NewGuid(), 300, 300, 160, 110, Text: Thai, FontSize: 64);
        var crop = new SourceRegion(Guid.NewGuid(), 300, 300, 160, 110, "accepted source", bad.Id);
        page = page with { Texts = [good, bad], Regions = [crop] };
        var window = new MainWindow(); window.Show();
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
        var doc = window.Document; var canvas = window.FindControl<PageCanvas>("Canvas")!;
        doc.MarkSaved(doc.CaptureSnapshot()); var revision = doc.Revision;
        int RedPixels()
        {
            Dispatcher.UIThread.RunJobs(); using var frame = window.CaptureRenderedFrame()!;
            using var pixels = SKBitmap.Decode(Png(frame));
            var a = canvas.TranslatePoint(canvas.PageToScreen(new Point(bad.X, bad.Y)), window)!.Value;
            var b = canvas.TranslatePoint(canvas.PageToScreen(new Point(bad.X + bad.Width, bad.Y + bad.Height)), window)!.Value;
            var count = 0;
            for (var y = Math.Max(0, (int)a.Y - 3); y <= Math.Min(pixels.Height - 1, (int)Math.Ceiling(b.Y) + 3); y++)
            for (var x = Math.Max(0, (int)a.X - 3); x <= Math.Min(pixels.Width - 1, (int)Math.Ceiling(b.X) + 3); x++)
            { var color = pixels.GetPixel(x, y); if (color.Red > 220 && color.Green < 120 && color.Blue < 80) count++; }
            return count;
        }
        doc.SelectText(good.Id);
        Check(RedPixels() > 20, "An overflowing unselected frame has no warning while editing another text.");
        doc.SelectText(null); Check(RedPixels() > 20, "Deselecting hid the overflow warning.");
        Frame(window, artifacts, "lettering-overflow-unselected");
        doc.SelectRegion(crop.Id); Check(RedPixels() > 20, "Selecting a linked source crop hid the lettering warning.");
        Check(doc.Revision == revision && !doc.IsDirty, "Persistent warnings or selection changed document content.");
        doc.SelectText(good.Id);
        window.FindControl<MenuItem>("ExportCurrentMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Dispatcher.UIThread.RunJobs();
        var message = ToastChecks.Host(window).History[0].Summary!;
        Check(message.Contains("กรอบคำแปลลำดับที่ 2", StringComparison.Ordinal) && !message.Contains("2 กรอบ", StringComparison.Ordinal) &&
            doc.SelectedTextId == bad.Id && TextFitting.FirstOverflow([doc.SelectedPage!])?.Text.Id == bad.Id,
            "Export confused the second text's ordinal with the number of overflowing frames.");
        Check(doc.SelectedPage!.Texts.Count(TextFitting.Overflows) == 1, "The ordinal regression fixture has more than one overflowing frame.");
        Click(window, "FitTextButton"); doc.SelectText(good.Id);
        Check(RedPixels() == 0, "Fitting an unselected warning did not remove it.");
        doc.Undo(); doc.SelectText(null); Check(RedPixels() > 20, "Undo did not restore the persistent warning.");
        doc.Redo(); doc.SelectText(null); Check(RedPixels() == 0, "Redo did not clear the warning.");
        using (var artwork = UiPump.Wait(ImageImport.DecodeAsync(doc.SelectedPage!)))
        using (var exported = PageExport.Render(artwork.Document, artwork.Image))
        using (var pixels = SKBitmap.Decode(Png(exported)))
        {
            var red = false;
            for (var y = 0; y < pixels.Height && !red; y++) for (var x = 0; x < pixels.Width; x++)
            { var color = pixels.GetPixel(x, y); if (color.Red > 220 && color.Green < 120 && color.Blue < 80) { red = true; break; } }
            Check(!red, "Editor overflow overlays leaked into the page renderer.");
        }
        doc.MarkSaved(doc.CaptureSnapshot()); window.Close();
        Console.WriteLine("PASS: persistent unselected/source-linked overflow warnings, fit/Undo/Redo updates, unchanged document state, export ordinal wording and overlay exclusion.");
    }

    private sealed class FullText(PageDocument page, Bitmap artwork) : Control
    {
        public static TextLayout Layout(TextObject text) => new(ThaiLineBreaking.ForLayout(text), new Typeface(text.FontFamily,
            style: text.Italic ? FontStyle.Italic : FontStyle.Normal, weight: text.Bold ? FontWeight.Bold : FontWeight.Normal), text.FontSize,
            new SolidColorBrush(Color.FromUInt32(text.Color)), textAlignment: (TextAlignment)text.Alignment, textWrapping: TextWrapping.Wrap,
            textDecorations: text.Underline ? TextDecorations.Underline : null,
            maxWidth: text.Width, lineHeight: text.FontSize * text.LineSpacing / 100);
        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
            context.DrawImage(artwork, new Rect(artwork.Size), new Rect(0, 0, page.PixelWidth, page.PixelHeight));
            foreach (var text in page.Texts)
            {
                using var layout = Layout(text);
                PageDrawing.DrawText(context, text, layout, new Point(text.X, text.Y) + TextFitting.DrawingOffset(text, layout), new Rect(Bounds.Size));
            }
        }
    }
    private static RenderTargetBitmap Unclipped(PageDocument page, Bitmap artwork)
    {
        var control = new FullText(page, artwork) { Width = page.PixelWidth, Height = page.PixelHeight };
        control.Measure(new Size(page.PixelWidth, page.PixelHeight)); control.Arrange(new Rect(0, 0, page.PixelWidth, page.PixelHeight));
        var bitmap = new RenderTargetBitmap(new PixelSize(page.PixelWidth, page.PixelHeight)); bitmap.Render(control); return bitmap;
    }
    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!; Check(button.IsEffectivelyEnabled, "Disabled fit action: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
        if (name is "FitTextButton" or "FloatingFitTextButton") UiPump.Until(() => button.IsEnabled);
    }
    private static void Frame(MainWindow window, string? directory, string name)
    {
        if (directory is null) return; Directory.CreateDirectory(directory); Dispatcher.UIThread.RunJobs();
        using var image = window.CaptureRenderedFrame()!; image.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
    }
}

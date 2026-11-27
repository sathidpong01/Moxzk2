using System.IO.Compression;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class OutlineChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }

    public static void Run(string artifacts)
    {
        Directory.CreateDirectory(artifacts);
        CheckStrokeCoverage(artifacts);
        using var blank = new SKBitmap(720, 900); blank.Erase(SKColors.DarkSlateGray);
        using var encoded = blank.Encode(SKEncodedImageFormat.Png, 100);
        var text = new TextObject(Guid.NewGuid(), 60, 70, 570, 260, Text: "น้ำ กิ๊ง ผู้ใหญ่\nHello, italic!", FontSize: 56,
            Bold: true, Italic: true, Underline: true, Color: 0xFFFFFFFF, OutlineColor: 0xFF000000);
        var page = new PageDocument(Guid.NewGuid(), "outline.png", encoded.ToArray(), 720, 900, [text]);
        var window = new MainWindow { Width = 1100, Height = 650 };
        window.Show(); window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
        var doc = window.Document; doc.SelectText(text.Id); Dispatcher.UIThread.RunJobs();
        try
        {
            void Click(Button button)
            {
                UiPump.Reveal(button); Dispatcher.UIThread.RunJobs();
                var root = TopLevel.GetTopLevel(button)!;
                var p = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), root)!.Value;
                root.MouseMove(p); root.MouseDown(p, MouseButton.Left); root.MouseUp(p, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }
            var button = window.FindControl<Button>("OutlineButton")!;
            Check(button.IsEffectivelyEnabled && new ButtonAutomationPeer(button).GetName().Contains("เส้นขอบตัวอักษร"), "Outline is disabled/inaccessible.");
            Click(button);
            var width = window.FindControl<NumericUpDown>("OutlineWidthInput")!;
            var popup = TopLevel.GetTopLevel(width)!;
            Check(button.Flyout!.IsOpen && width.Value == 0 && width.Bounds.Width > 0, "Outline popover did not open at zero.");
            Check(width.GetVisualDescendants().OfType<TextBox>().Single().Focus(), "Cannot focus outline width editor.");
            popup.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.None, null);
            popup.KeyRelease(Key.Up, RawInputModifiers.None, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs();
            Check(doc.SelectedText!.OutlineWidth == .5 && button.Classes.Contains("active"), $"Keyboard width edit did not preview: {doc.SelectedText?.OutlineWidth}, input={width.Value}.");
            width.Value = 3; Dispatcher.UIThread.RunJobs();
            using (var frame = popup.CaptureRenderedFrame()!) frame.Save(Path.Combine(artifacts, "outline-popover.png"), PngBitmapEncoderOptions.Default);
            popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            popup.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs();
            Check(!button.Flyout.IsOpen && doc.SelectedText!.OutlineWidth == 3, "Escape reverted live outline edits.");
            doc.Undo(); Check(doc.SelectedText == text && !button.Classes.Contains("active"), "Width edit was not one Undo step.");
            doc.Redo(); Check(doc.SelectedText!.OutlineWidth == 3, "Width edit did not Redo.");
            Click(button); Click(window.FindControl<Button>("WhiteOutlineButton")!); button.Flyout.Hide();
            Check(doc.SelectedText.OutlineColor == 0xFFFFFFFF, "Outline color pointer command failed.");
            doc.Undo(); Check(doc.SelectedText.OutlineColor == 0xFF000000 && doc.SelectedText.OutlineWidth == 3, "Outline color Undo changed width.");
            doc.Redo(); doc.Undo();
            var styled = doc.SelectedText;
            foreach (var invalid in new[] { -1.0, double.MaxValue, double.NaN, double.PositiveInfinity })
            {
                try { doc.UpdateText(styled with { OutlineWidth = invalid }); throw new InvalidOperationException("Invalid outline accepted."); }
                catch (ArgumentOutOfRangeException) { }
            }
            Check(doc.SelectedText == styled, "Invalid outline mutated the document.");
            Check(!TextFitting.Overflows(styled), "Normal outlined text overflows.");
            using var artwork = new Bitmap(new MemoryStream(page.Artwork.ToArray()));
            using (var render = PageExport.Render(doc.SelectedPage!, artwork)) render.Save(Path.Combine(artifacts, "outline-render.png"), PngBitmapEncoderOptions.Default);
            var project = Path.Combine(artifacts, "outline.moxzk");
            UiPump.Wait(ProjectFile.SaveAsync(project, doc.CaptureSnapshot()));
            var loaded = UiPump.Wait(ProjectFile.LoadAsync(project));
            Check(loaded.Pages[0].Texts.Single() == styled, "Outline save/open changed typography.");
            var png = Path.Combine(artifacts, "outline.png"); var zip = Path.Combine(artifacts, "outline.zip");
            UiPump.Wait(PageExport.PngAsync(png, loaded.Pages[0], artwork));
            UiPump.Wait(PageExport.ZipAsync(zip, loaded.Pages, new Dictionary<Guid, Bitmap> { [page.Id] = artwork }));
            using (var archive = ZipFile.OpenRead(zip))
            using (var entry = archive.Entries.Single().Open())
            using (var bytes = new MemoryStream())
            {
                entry.CopyTo(bytes);
                Check(bytes.ToArray().SequenceEqual(File.ReadAllBytes(png)) && File.ReadAllBytes(png).SequenceEqual(File.ReadAllBytes(Path.Combine(artifacts, "outline-render.png"))),
                    "Outline page/PNG/ZIP drawing differs.");
            }
            var tight = text with { Text = "น้ำ", FontSize = 56, Width = 160, Height = 1 };
            while (TextFitting.Overflows(tight)) tight = tight with { Height = tight.Height + 1 };
            Check(!TextFitting.Overflows(tight with { OutlineWidth = 64 }), "An exterior outline incorrectly caused text overflow.");
            var fit = TextFitting.FontSizeToFit(tight with { OutlineWidth = 6 });
            Check(fit == tight.FontSize, "Fitting shrank text to contain its exterior outline.");
            foreach (var phrase in new[] { "น้ำ กิ๊ง ผู้ใหญ่", "ปู่ ย่ำ กุ้ง เกี๊ยว", "fjy AV 0123" })
            foreach (var italic in new[] { false, true })
            {
                var sample = text with { Text = phrase, Italic = italic, Underline = false };
                using var native = DrawSample(sample, false);
                using var geometry = DrawSample(sample, true);
                Check(NearbyInk(native, geometry) && NearbyInk(geometry, native), "Outline geometry moved shaped glyphs: " + phrase);
            }
            Click(button); width.Value = 0; button.Flyout.Hide();
            Check(doc.SelectedText!.OutlineWidth == 0 && !button.Classes.Contains("active"), "Zero did not disable outline.");
            doc.Undo(); Check(doc.SelectedText == styled, "Disabling outline lost the previous style.");
            using (var frame = window.CaptureRenderedFrame()!) frame.Save(Path.Combine(artifacts, "outline-workspace.png"), PngBitmapEncoderOptions.Default);
            doc.SelectText(null); Check(!button.IsEffectivelyEnabled && !button.Flyout.IsOpen, "Empty selection retained outline editor.");
            Console.WriteLine("PASS: outlined Thai/Latin glyph placement, compact pointer/keyboard live editing, history, validation, fitting, v8 save/open and identical page/PNG/ZIP.");
        }
        finally { doc.MarkSaved(doc.CaptureSnapshot()); window.Close(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void CheckStrokeCoverage(string artifacts)
    {
        var ownerFont = FontManager.Current.SystemFonts.FirstOrDefault(f => f.Name.Contains("Kha Ki", StringComparison.OrdinalIgnoreCase))?.Name;
        if (ownerFont is null) Console.WriteLine("SKIP: MN Kha Ki reproduction requires the owner's installed font; Segoe UI stroke coverage still runs.");
        foreach (var family in ownerFont is null ? new[] { "Segoe UI" } : new[] { "Segoe UI", ownerFont })
        foreach (var width in new[] { 12, 20 })
        foreach (var phrase in new[] { "i", "ทดสอบเส้นขอบภาษาไทย\nใช้ฟ้อน MN khaki\nสระไทยอย่างก๊ัก" })
        {
            var text = new TextObject(Guid.NewGuid(), 0, 0, 580, 260, Text: phrase, FontFamily: family,
                FontSize: 64, OutlineWidth: width, Color: 0xFFFFFFFF, OutlineColor: 0xFF000000);
            CheckStrokeCoverage(text, artifacts, $"{family}-{width}-{(phrase == "i" ? "minimal" : "owner")}");
        }
        Console.WriteLine("PASS: thin glyph/dot and owner Thai/Latin text at 12/20 px, solid outline coverage and bounded outer radius; owner font=" + (ownerFont ?? "unavailable"));
    }

    private static void CheckStrokeCoverage(TextObject text, string artifacts, string name)
    {
        using var native = DrawSample(text, false);
        using var outlined = DrawSample(text, false, true);
        using (var data = outlined.Encode(SKEncodedImageFormat.Png, 100)) File.WriteAllBytes(Path.Combine(artifacts, name + ".png"), data.ToArray());
        var nearFill = new bool[native.Width * native.Height];
        var insideStroke = new bool[nearFill.Length];
        var allowedStroke = new bool[nearFill.Length];
        var radius = (int)text.OutlineWidth + 2;
        for (var y = 0; y < native.Height; y++) for (var x = 0; x < native.Width; x++)
        {
            if (native.GetPixel(x, y).Red > 180) continue;
            for (var dy = -radius; dy <= radius; dy++) for (var dx = -radius; dx <= radius; dx++)
            {
                var nx = x + dx; var ny = y + dy;
                if (nx < 0 || nx >= native.Width || ny < 0 || ny >= native.Height) continue;
                var distance = dx * dx + dy * dy;
                if (distance <= 8) nearFill[ny * native.Width + nx] = true;
                if (distance <= Math.Pow(text.OutlineWidth - 2, 2)) insideStroke[ny * native.Width + nx] = true;
                if (distance <= radius * radius) allowedStroke[ny * native.Width + nx] = true;
            }
        }
        var gaps = 0;
        var outside = 0;
        for (var y = 0; y < native.Height; y++) for (var x = 0; x < native.Width; x++)
        {
            if (insideStroke[y * native.Width + x] && !nearFill[y * native.Width + x] && outlined.GetPixel(x, y).Red > 180) gaps++;
            if (!allowedStroke[y * native.Width + x] && outlined.GetPixel(x, y).Red < 100) outside++;
        }
        Check(gaps == 0 && outside == 0, $"{name} outline contains {gaps} white gaps and {outside} pixels beyond its outer radius.");
    }

    private sealed class Sample(TextObject text, bool geometry, bool outline) : Control
    {
        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
            using var layout = PageDrawing.CreateTextLayout(text with { Color = 0xFF000000 });
            using (context.PushTransform(Matrix.CreateTranslation(30, 30)))
                if (outline)
                {
                    using var filled = PageDrawing.CreateTextLayout(text);
                    PageDrawing.DrawText(context, text, filled, default, new Rect(-30, -30, Bounds.Width, Bounds.Height));
                }
                else if (geometry) context.DrawGeometry(Brushes.Black, null, LetteringOutline.Shape(layout));
                else layout.Draw(context, default);
        }
    }
    private static SKBitmap DrawSample(TextObject text, bool geometry, bool outline = false)
    {
        var control = new Sample(text, geometry, outline) { Width = 650, Height = 300 };
        control.Measure(new Size(650, 300)); control.Arrange(new Rect(0, 0, 650, 300));
        using var bitmap = new RenderTargetBitmap(new PixelSize(650, 300)); bitmap.Render(control);
        using var stream = new MemoryStream(); bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        return SKBitmap.Decode(stream.ToArray());
    }
    private static bool NearbyInk(SKBitmap source, SKBitmap target)
    {
        for (var y = 2; y < source.Height - 2; y++) for (var x = 2; x < source.Width - 2; x++)
        {
            if (source.GetPixel(x, y).Red > 100) continue;
            var found = false;
            for (var dy = -2; dy <= 2 && !found; dy++) for (var dx = -2; dx <= 2; dx++)
                if (target.GetPixel(x + dx, y + dy).Red < 150) { found = true; break; }
            if (!found) return false;
        }
        return true;
    }
}

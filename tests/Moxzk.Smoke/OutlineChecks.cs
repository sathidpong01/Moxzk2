using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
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
        CheckHollowOutlineSweep(artifacts);
        CheckBackgroundOutlines(artifacts);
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
            var width = window.FindControl<NumericUpDown>("OutlineWidthInput")!; UiPump.Reveal(width); window.UpdateLayout();
            var popup = TopLevel.GetTopLevel(width)!;
            Check(width.IsEffectivelyEnabled && width.Value == 0 && width.Bounds.Width > 0, "Inline outline is unavailable at zero.");
            Check(width.GetVisualDescendants().OfType<TextBox>().Single().Focus(), "Cannot focus outline width editor.");
            popup.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.None, null);
            popup.KeyRelease(Key.Up, RawInputModifiers.None, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs();
            Check(doc.SelectedText!.OutlineWidth == .5, $"Keyboard width edit did not preview: {doc.SelectedText?.OutlineWidth}, input={width.Value}.");
            width.Value = 3; Dispatcher.UIThread.RunJobs();
            using (var frame = popup.CaptureRenderedFrame()!) frame.Save(Path.Combine(artifacts, "outline-inspector.png"), PngBitmapEncoderOptions.Default);
            window.FindControl<Moxzk.Desktop.Controls.PageCanvas>("Canvas")!.Focus(); Dispatcher.UIThread.RunJobs();
            Check(doc.SelectedText!.OutlineWidth == 3, "Moving focus reverted live outline edits.");
            doc.Undo(); Check(doc.SelectedText == text, "Width edit was not one Undo step.");
            doc.Redo(); Check(doc.SelectedText!.OutlineWidth == 3, "Width edit did not Redo.");
            Click(window.FindControl<Button>("OutlineColorButton")!);
            var palette = window.FindControl<ColorPickerPanel>("ColorPicker")!.FindControl<WrapPanel>("Palette")!;
            Click((Button)palette.Children[1]);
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
            width.Value = 0; doc.EndEdit();
            Check(doc.SelectedText!.OutlineWidth == 0, "Zero did not disable outline.");
            doc.Undo(); Check(doc.SelectedText == styled, "Disabling outline lost the previous style.");
            using (var frame = window.CaptureRenderedFrame()!) frame.Save(Path.Combine(artifacts, "outline-workspace.png"), PngBitmapEncoderOptions.Default);
            doc.SelectText(null); Check(width.IsVisible && !width.IsEffectivelyEnabled, "Empty selection hid the outline fields or left them active.");
            Console.WriteLine("PASS: outlined Thai/Latin glyph placement, compact pointer/keyboard live editing, history, validation, fitting, v8 save/open and identical page/PNG/ZIP.");
        }
        finally { doc.MarkSaved(doc.CaptureSnapshot()); window.Close(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void CheckBackgroundOutlines(string artifacts)
    {
        var longText = new TextObject(Guid.NewGuid(), 40, 40, 620, 220,
            Text: "น้ำ กิ๊ง ผู้ใหญ่ ทดสอบเส้นขอบข้อความยาว\nHello, bold italic underline!",
            FontSize: 40, Bold: true, Italic: true, Underline: true, OutlineWidth: 6,
            Color: 0xFFFFFFFF, OutlineColor: 0xFF000000);
        var denseItems = new List<TextObject> { longText };
        for (var i = 0; i < 6; i++)
        {
            denseItems.Add(new TextObject(Guid.NewGuid(), 40, 270 + i * 90, 620, 80,
                Text: $"กรอบข้อความหนาแน่นลำดับที่ {i + 1} ปู่ ย่ำ กุ้ง เกี๊ยว",
                FontSize: 28, Bold: i % 2 == 0, Italic: i % 2 == 1, Underline: i == 0, OutlineWidth: 4,
                Color: 0xFFFFFFFF, OutlineColor: 0xFF000000));
        }

        // Verify off-thread SkiaSharp expansion + UI-thread StreamGeometry materialization matches synchronous rendering byte-for-byte.
        using (var layout = PageDrawing.CreateTextLayout(longText))
        {
            var pageBounds = new Rect(0, 0, 720, 900);
            var source = LetteringOutline.CaptureSource(layout);
            var bgData = UiPump.Wait(Task.Run(() => LetteringOutline.PrepareOutlineData(source, longText.OutlineWidth, pageBounds)));
            var bgOutline = PageDrawing.MaterializeOutline(bgData);
            Check(bgOutline.Geometry is not null && !bgOutline.CoversPage, "Background outline did not materialize geometry.");

            byte[] RenderWith(PageDrawing.PreparedOutline outline)
            {
                var control = new CustomOutlineSample(longText, layout, outline) { Width = 700, Height = 300 };
                control.Measure(new Size(700, 300));
                control.Arrange(new Rect(0, 0, 700, 300));
                using var bitmap = new RenderTargetBitmap(new PixelSize(700, 300));
                bitmap.Render(control);
                using var stream = new MemoryStream();
                bitmap.Save(stream, PngBitmapEncoderOptions.Default);
                return stream.ToArray();
            }

            var syncBytes = RenderWith(PageDrawing.PrepareOutline(longText, layout, pageBounds));
            var asyncBytes = RenderWith(bgOutline);
            Check(syncBytes.SequenceEqual(asyncBytes), "Background-prepared outline pixels differ from synchronous outline.");

            var hugeWidth = 2000.0;
            var hugeSync = PageDrawing.PrepareOutline(longText with { OutlineWidth = hugeWidth }, layout, pageBounds);
            var hugeAsyncData = UiPump.Wait(Task.Run(() => LetteringOutline.PrepareOutlineData(source, hugeWidth, pageBounds)));
            var hugeAsync = PageDrawing.MaterializeOutline(hugeAsyncData);
            Check(hugeSync.CoversPage && hugeAsync.CoversPage && hugeAsync.Geometry is null,
                "CoversPage detection differed between synchronous and background outline preparation.");
        }

        using var blank = new SKBitmap(720, 900);
        blank.Erase(SKColors.DarkSlateGray);
        using var encoded = blank.Encode(SKEncodedImageFormat.Png, 100);
        var page = new PageDocument(Guid.NewGuid(), "dense-outline.png", encoded.ToArray(), 720, 900, [.. denseItems]);
        var window = new MainWindow { Width = 1100, Height = 650 };
        window.Show();
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
        var doc = window.Document;
        Dispatcher.UIThread.RunJobs();
        try
        {
            var canvas = window.FindControl<Moxzk.Desktop.Controls.PageCanvas>("Canvas")!;
            using (var _ = window.CaptureRenderedFrame()) { }
            Check(canvas.BackgroundOutlineCount >= denseItems.Count,
                $"Expected background outline queue for dense page, saw {canvas.BackgroundOutlineCount}.");

            // Exercise mid-flight cancellation while background outlines are queued/running.
            doc.SelectText(longText.Id);
            doc.UpdateText(longText with { OutlineWidth = 8 });
            Dispatcher.UIThread.RunJobs();
            using (var _ = window.CaptureRenderedFrame()) { }

            UiPump.WaitForTransition(() => !canvas.HasPendingOutlines, "Background lettering outlines did not finish.");
            Dispatcher.UIThread.RunJobs();
            Check(!canvas.HasFailedOutlines, "One or more background lettering outlines failed.");
            using (var frame = window.CaptureRenderedFrame()!)
                frame.Save(Path.Combine(artifacts, "outline-background.png"), PngBitmapEncoderOptions.Default);
            Console.WriteLine("PASS: background SkiaSharp outline preparation, cancellation, CoversPage, and byte-identical UI materialization.");
        }
        finally
        {
            doc.MarkSaved(doc.CaptureSnapshot());
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private sealed class CustomOutlineSample(TextObject text, Avalonia.Media.TextFormatting.TextLayout layout,
        PageDrawing.PreparedOutline outline) : Control
    {
        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
            PageDrawing.DrawText(context, text, layout, new Point(30, 30), new Rect(Bounds.Size),
                prepareOutline: (_, _, _) => outline);
        }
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

    private static void CheckHollowOutlineSweep(string artifacts)
    {
        var ownerFont = FontManager.Current.SystemFonts.FirstOrDefault(f => f.Name.Contains("Kha Ki", StringComparison.OrdinalIgnoreCase))?.Name;
        var families = ownerFont is null ? new[] { "Segoe UI" } : new[] { ownerFont, "Segoe UI" };
        var failures = new List<string>();
        foreach (var family in families)
        {
            foreach (var fraction in new[] { .1, .24, .25, 1.1, 2.2, 4.1 })
            {
                var sample = new TextObject(Guid.NewGuid(), 0, 0, 400, 120, Text: "ป้าย ABC", FontFamily: family, OutlineWidth: fraction);
                using var layout = PageDrawing.CreateTextLayout(sample);
                Check(LetteringOutline.TryExpanded(fraction, layout) is { Length: > 0 }, $"Missing outline at {fraction} px");
            }
            for (var w = 1.0; w <= 12.001; w += 0.5)
            {
                var width = Math.Round(w, 1);
                var text = new TextObject(Guid.NewGuid(), 0, 0, 209.76, 547.24,
                    Text: "แค่เป่ายิ้งฉุบเองเหรอ", FontFamily: family, FontSize: 87,
                    Bold: true, Alignment: ParagraphAlignment.Center, OutlineWidth: width,
                    Color: 0xFF000000, OutlineColor: 0xFFFFFFFF);
                // Render outline-only as black on white so any hollow ring/gap inside the stroke shows up as white pixels.
                using var fill = RenderCanvas(text with { OutlineWidth = 0, Color = 0xFF000000 }, 280, 620, Brushes.White);
                using var outlined = RenderCanvas(text with { Color = 0xFF000000, OutlineColor = 0xFF000000 }, 280, 620, Brushes.White);
                var nearFill = new bool[fill.Width * fill.Height];
                var insideStroke = new bool[nearFill.Length];
                var outerRadius = Math.Max(0.5, width - 1.0);
                var outerSq = outerRadius * outerRadius;
                var checkR = (int)Math.Ceiling(outerRadius);
                for (var y = 0; y < fill.Height; y++)
                for (var x = 0; x < fill.Width; x++)
                {
                    if (fill.GetPixel(x, y).Red > 180) continue;
                    nearFill[y * fill.Width + x] = true;
                    for (var dy = -checkR; dy <= checkR; dy++)
                    for (var dx = -checkR; dx <= checkR; dx++)
                    {
                        var nx = x + dx; var ny = y + dy;
                        if (nx < 0 || nx >= fill.Width || ny < 0 || ny >= fill.Height) continue;
                        if (dx * dx + dy * dy <= outerSq) insideStroke[ny * fill.Width + nx] = true;
                    }
                }
                var gaps = 0;
                var samples = new List<string>();
                for (var y = 0; y < fill.Height; y++)
                for (var x = 0; x < fill.Width; x++)
                {
                    var i = y * fill.Width + x;
                    if (insideStroke[i] && !nearFill[i] && outlined.GetPixel(x, y).Red > 180)
                    {
                        gaps++;
                        if (samples.Count < 15) samples.Add($"({x},{y})");
                    }
                }
                if (gaps > 0)
                {
                    failures.Add($"{family} width={width}: gaps={gaps} [{string.Join(",", samples)}]");
                    if (failures.Count <= 6)
                    {
                        using var saved = RenderCanvas(text with { Color = 0xFF000000, OutlineColor = 0xFFFFFFFF }, 280, 620, Brushes.DarkSlateGray);
                        using var data = saved.Encode(SKEncodedImageFormat.Png, 100);
                        File.WriteAllBytes(Path.Combine(artifacts, $"hollow-{family}-{width}.png"), data.ToArray());
                    }
                }
            }
        }
        Check(failures.Count == 0, "Hollow outline gaps detected: " + string.Join("; ", failures));
        Console.WriteLine("PASS: hollow outline sweep 1.0..12.0 px on bold Thai text, families=" + string.Join(",", families));
    }

    private static SKBitmap RenderCanvas(TextObject text, int width, int height, IBrush background)
    {
        var control = new RawSample(text, background) { Width = width, Height = height };
        control.Measure(new Size(width, height)); control.Arrange(new Rect(0, 0, width, height));
        using var bitmap = new RenderTargetBitmap(new PixelSize(width, height)); bitmap.Render(control);
        using var stream = new MemoryStream(); bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        return SKBitmap.Decode(stream.ToArray());
    }

    private sealed class RawSample(TextObject text, IBrush background) : Control
    {
        public override void Render(DrawingContext context)
        {
            context.FillRectangle(background, new Rect(Bounds.Size));
            using var layout = PageDrawing.CreateTextLayout(text);
            PageDrawing.DrawText(context, text, layout, new Point(35, 35), new Rect(Bounds.Size));
        }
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
                else PageDrawing.DrawLayout(context, layout, default);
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

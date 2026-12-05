using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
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

internal static class ColorPickerChecks
{
    internal static void Run(string artifacts, bool measureManga = false)
    {
        Directory.CreateDirectory(artifacts);
        using var bitmap = new SKBitmap(640, 480);
        bitmap.Erase(new SKColor(223, 195, 159));
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var art = encoded.ToArray();
        var first = new TextObject(Guid.NewGuid(), 80, 90, 330, 125, Text: "น้ำ กิ๊ง", FontSize: 64, Bold: true, Underline: true, OutlineWidth: 4);
        var second = first with { Id = Guid.NewGuid(), Y = 255, Color = 0xA0476D93, OutlineWidth = 0 };
        var unselected = first with { Id = Guid.NewGuid(), X = 450, Y = 320, Width = 170, Text = "อื่น" };
        var page = new PageDocument(Guid.NewGuid(), "same.png", art, 640, 480, [first, second, unselected]);
        var other = page with { Id = Guid.NewGuid(), Texts = [] };
        var window = new MainWindow { Width = 1100, Height = 650 };
        window.Show();
        try
        {
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page)), UiPump.Wait(ImageImport.DecodeAsync(other))]);
            var doc = window.Document;
            doc.SelectPage(page.Id);
            doc.SelectTexts([first.Id, second.Id]);
            var canvas = window.FindControl<PageCanvas>("Canvas")!;
            var popup = window.FindControl<Popup>("SharedColorPopup")!;
            var picker = window.FindControl<ColorPickerPanel>("ColorPicker")!;
            var hex = picker.FindControl<TextBox>("HexInput")!;
            var spectrum = picker.FindControl<ColorSpectrum>("Spectrum")!;
            var fill = window.FindControl<Button>("TextColorButton")!;
            var outline = window.FindControl<Button>("OutlineColorButton")!;
            var floatingOutline = window.FindControl<Button>("FloatingOutlineColorButton")!;
            var eye = picker.FindControl<Button>("PickColorButton")!;

            void Settle() { window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
            Point Center(Control control) =>
                control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
            void Click(Control control)
            {
                UiPump.Reveal(control);
                Settle();
                ClickAt(Center(control));
            }
            void ClickAt(Point point)
            {
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left);
                Settle();
            }
            void KeyDown(Key key)
            {
                window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
                window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
                Settle();
            }
            void Frame(string name)
            {
                using var frame = window.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(artifacts, name), PngBitmapEncoderOptions.Default);
            }
            bool HasPixel(string name, uint color)
            {
                using var frame = SKBitmap.Decode(Path.Combine(artifacts, name));
                var topLeft = canvas.TranslatePoint(canvas.PageToScreen(new(first.X, first.Y)), window)!.Value;
                var bottomRight = canvas.TranslatePoint(canvas.PageToScreen(new(first.X + first.Width, first.Y + first.Height)), window)!.Value;
                for (var y = Math.Max(0, (int)topLeft.Y); y < Math.Min(frame.Height, (int)bottomRight.Y); y++)
                    for (var x = Math.Max(0, (int)topLeft.X); x < Math.Min(frame.Width, (int)bottomRight.X); x++)
                        if ((uint)frame.GetPixel(x, y) == color) return true;
                return false;
            }

            Click(fill);
            Check(popup.IsOpen && hex.PlaceholderText == "หลายค่า" && hex.Text == "", "Mixed color did not open as mixed.");
            Check(fill.Content is StackPanel fillContent && fillContent.Bounds.Width >= fillContent.DesiredSize.Width &&
                  fillContent.Children.All(child => child.Bounds.Right <= fillContent.Bounds.Width),
                "The Inspector color swatch clipped its icon, color or arrow.");
            var revision = doc.Revision;
            hex.Text = "#2AE6B1";
            Settle();
            Frame("color-fill-preview.png");
            Check(doc.Revision == revision && doc.SelectedPage!.Texts.SequenceEqual(page.Texts), "HEX preview mutated the document.");
            Check(HasPixel("color-fill-preview.png", 0xFF2AE6B1), "HEX preview did not recolor the Thai fill on Canvas.");
            hex.Text = "#2AE";
            Settle();
            Frame("color-invalid-preview.png");
            Check(!HasPixel("color-invalid-preview.png", 0xFF2AE6B1), "Incomplete HEX kept a stale preview.");
            hex.Text = "#2AE6B1";
            KeyDown(Key.Enter);
            Check(doc.Revision == revision + 1 && doc.SelectedPage!.Texts[0].Color == 0xFF2AE6B1 &&
                  doc.SelectedPage.Texts[1].Color == 0xA02AE6B1 && doc.SelectedPage.Texts[2] == unselected,
                "Group fill changed the wrong properties, alpha or frames.");
            KeyDown(Key.Escape);
            Check(!popup.IsOpen && fill.IsFocused, "Escape did not close the popup and restore its opening control.");
            doc.Undo();
            Check(doc.SelectedPage!.Texts.SequenceEqual(page.Texts), "One Undo did not restore all original fill colors.");
            doc.Redo();
            Check(doc.SelectedPage.Texts[1].Color == 0xA02AE6B1, "Redo did not restore the chosen fill.");

            Click(fill);
            revision = doc.Revision;
            var start = spectrum.TranslatePoint(new Point(spectrum.Bounds.Width / 3, spectrum.Bounds.Height / 3), window)!.Value;
            var end = start + new Vector(24, 19);
            window.MouseMove(start); window.MouseDown(start, MouseButton.Left);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton); Settle();
            Check(doc.Revision == revision, "Spectrum drag committed before pointer release.");
            var marker = spectrum.GetVisualDescendants().OfType<Panel>().Single(p => p.Name == "PART_SelectionEllipsePanel");
            Check(!ToolTip.GetIsOpen(marker), "The stock color-name tooltip covered the live color spectrum.");
            window.MouseUp(end, MouseButton.Left); Settle();
            Check(doc.Revision == revision + 1, "Spectrum drag did not commit exactly once.");
            KeyDown(Key.Escape);
            doc.Undo();
            Check(doc.SelectedPage.Texts[1].Color == 0xA02AE6B1, "One Undo did not undo the whole spectrum drag.");

            doc.SelectText(first.Id);
            Settle();
            Click(floatingOutline);
            Check(popup.IsOpen, "Floating toolbar did not open the shared popup.");
            Check(floatingOutline.Content is StackPanel outlineContent &&
                  outlineContent.Children.All(child => child.Bounds.Right <= outlineContent.Bounds.Width),
                "The floating color swatch clipped its icon, color or arrow.");
            Click(eye);
            Check(!popup.IsOpen, "Eyedropper did not uncover Canvas.");
            var sample = canvas.TranslatePoint(canvas.PageToScreen(new(30, 30)), window)!.Value;
            ClickAt(sample);
            UiPump.Until(() => popup.IsOpen && doc.SelectedText!.OutlineColor == 0xFFDFC39F);
            Check(doc.SelectedTextId == first.Id && doc.SelectedText!.OutlineWidth == first.OutlineWidth &&
                  doc.SelectedPage.Paint.IsEmpty, "Eyedropper changed selection, width, or painted a mark.");
            KeyDown(Key.Escape);

            using var artwork = new Bitmap(new MemoryStream(art));
            var project = Path.Combine(artifacts, "color-picker.moxzk");
            UiPump.Wait(window.SaveProjectToAsync(project));
            var reopened = UiPump.Wait(ProjectFile.LoadAsync(project)).Pages.Single(p => p.Id == page.Id);
            Check(reopened.Texts.SequenceEqual(doc.SelectedPage.Texts), "Save/reopen lost a chosen color.");
            using (var image = PageExport.Render(reopened, artwork))
                image.Save(Path.Combine(artifacts, "color-export.png"), PngBitmapEncoderOptions.Default);

            Click(fill);
            Click(eye);
            KeyDown(Key.Escape);
            Check(popup.IsOpen && doc.SelectedText!.Color == 0xFF2AE6B1, "Escape from sampling changed the selected color.");
            Click(eye);
            doc.SelectPage(other.Id);
            doc.SelectPage(page.Id);
            doc.SelectText(first.Id);
            Settle();
            Check(!popup.IsOpen && doc.SelectedText!.Color == 0xFF2AE6B1,
                "Returning to the same page revived an earlier sampling session.");
            Click(fill);
            Click(outline);
            Check(popup.IsOpen && popup.PlacementTarget == outline && hex.Text == "#DFC39F",
                "Clicking another swatch did not switch the shared popup in one click.");
            KeyDown(Key.Escape);

            if (measureManga)
            {
                var path = HardTestFixtures.Page(10);
                using var input = File.OpenRead(path);
                var manga = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(path), input));
                window.AddImages([manga]);
                doc.SelectPage(manga.Document.Id);
                for (var row = 0; row < 4; row++)
                    for (var column = 0; column < 4; column++)
                        doc.AddText(90 + column * 270, 120 + row * 300);
                doc.SelectTexts(doc.SelectedPage!.Texts.Select(text => text.Id));
                Click(fill);
                var origin = Center(spectrum);
                window.MouseMove(origin); window.MouseDown(origin, MouseButton.Left);
                var times = new double[32];
                for (var i = 0; i < times.Length + 6; i++)
                {
                    var time = Stopwatch.GetTimestamp();
                    window.MouseMove(origin + new Vector(-55 + i * 3, -30 + i * 2), RawInputModifiers.LeftMouseButton);
                    using var frame = window.CaptureRenderedFrame()!;
                    if (i >= 6) times[i - 6] = Stopwatch.GetElapsedTime(time).TotalMilliseconds;
                }
                window.MouseUp(origin, MouseButton.Left); Settle();
                Frame("color-manga-workspace.png");
                KeyDown(Key.Escape);
                Array.Sort(times);
                Console.WriteLine($"Color drag in headless Canvas on manga page 10, 16 selected frames, including frame capture: p50 {times[15]:F2} ms, p95 {times[30]:F2} ms.");
            }
        }
        finally { window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); Dispatcher.UIThread.RunJobs(); }

        ScopedColorProperties(page);
        Console.WriteLine("PASS: real shared color popup, live Thai Canvas pixels, HEX, drag, group Undo/Redo, floating anchor, eyedropper focus and page ownership, save/export, 96 scoped color cases.");
    }

    private static void ScopedColorProperties(PageDocument page)
    {
        var random = new Random(13791);
        for (var trial = 0; trial < 96; trial++)
        {
            var doc = new EditorDocument();
            var selected = page.Texts.Where((_, index) => ((trial % 7 + 1) & (1 << index)) != 0).Select(text => text.Id).ToHashSet();
            var outline = trial % 2 == 0;
            var rgb = (uint)random.Next(0x1000000);
            var original = page with
            {
                Texts = [.. page.Texts.Select(text => text with
                {
                    Color = ((uint)random.Next(256) << 24) | (uint)random.Next(0x1000000),
                    OutlineColor = ((uint)random.Next(256) << 24) | (uint)random.Next(0x1000000)
                })]
            };
            var independent = original with { Id = Guid.NewGuid() };
            doc.LoadProject([original, independent]);
            doc.SelectTexts(selected);
            var expected = original.Texts.Select(text => !selected.Contains(text.Id) ? text : outline
                ? text with { OutlineColor = (text.OutlineColor & 0xFF000000) | rgb }
                : text with { Color = (text.Color & 0xFF000000) | rgb }).ToArray();
            var change = outline ? new TypographyChange(OutlineColor: rgb, PreserveColorAlpha: true) :
                new TypographyChange(Color: rgb, PreserveColorAlpha: true);
            var changes = original.Texts.Where((text, i) => text != expected[i]).Count();
            Check(doc.UpdateTypography(change) == changes && doc.SelectedPage!.Texts.SequenceEqual(expected) &&
                doc.Pages[1] == independent, $"Color escaped its field, frame set or page in case {trial}.");
            var revision = doc.Revision;
            Check(doc.UpdateTypography(change) == 0 && doc.Revision == revision, $"Identical color created history in case {trial}.");
            doc.Undo();
            Check(doc.Pages[0] == original && !doc.CanUndo, $"A single Undo did not restore the original page in case {trial}.");
            doc.Redo();
            Check(doc.SelectedPage!.Texts.SequenceEqual(expected) && doc.Pages[1] == independent, $"Redo changed scope in case {trial}.");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

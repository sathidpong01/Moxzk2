using System.IO.Compression;
using Avalonia;
using Avalonia.Automation;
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

internal static partial class PaintChecks
{
    internal static void Run(string artifacts, bool captureManga = false)
    {
        RestoreChecks(artifacts, false);
        Directory.CreateDirectory(artifacts);
        const uint ink = 0xFF2EA15E, paper = 0xFFF3F3F3, clean = 0xFFDED5C8;
        var page = new PageDocument(Guid.NewGuid(), "paint-source.png", FlatPng(480, 420, paper), 480, 420,
            [new(Guid.NewGuid(), 40, 32, 180, 65, Text: "เก็บรอยภาพ")])
        {
            Patches = [new(Guid.NewGuid(), 232, 120, 70, 65, FlatPng(70, 65, clean))]
        };
        var other = new PageDocument(Guid.NewGuid(), "other.png", page.Artwork, page.PixelWidth, page.PixelHeight, []);
        var window = new MainWindow { Width = 1420, Height = 960 };
        window.Show();
        try
        {
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page)), UiPump.Wait(ImageImport.DecodeAsync(other))]);
            var doc = window.Document;
            doc.SelectPage(page.Id);
            doc.SelectText(null);
            var canvas = window.FindControl<PageCanvas>("Canvas")!;
            var paintControls = window.FindControl<StackPanel>("PaintControls")!;
            var typography = window.FindControl<StackPanel>("TypographyControls")!;
            var colorButton = window.FindControl<Button>("PaintColorButton")!;
            var picker = window.FindControl<ColorPickerPanel>("ColorPicker")!;
            var hex = picker.FindControl<TextBox>("HexInput")!;
            var brush = window.FindControl<ToggleButton>("PaintBrushButton")!;
            var eraser = window.FindControl<ToggleButton>("PaintEraserButton")!;
            var compare = window.FindControl<ToggleButton>("PaintCompareButton")!;
            UiPump.Reveal(colorButton); window.UpdateLayout(); Settle();
            Check(paintControls.IsEffectivelyEnabled && typography.IsEffectivelyVisible && !typography.IsEffectivelyEnabled,
                "Paint controls depend on lettering, or typography disappeared when idle.");
            Check(paintControls.TranslatePoint(default, window)!.Value.Y > typography.TranslatePoint(default, window)!.Value.Y,
                "Paint is not below typography.");
            var icons = new[] { brush, eraser, compare }.Select(button =>
            {
                Check(button.IsEffectivelyVisible && button.Content is EditorIcon { Data: not null } &&
                    ToolTip.GetTip(button) is string { Length: > 0 } && AutomationProperties.GetName(button) is { Length: > 0 },
                    "Paint command is missing its visible icon, tooltip or accessible name.");
                return ((EditorIcon)button.Content!).Data;
            }).ToArray();
            Check(icons.Distinct().Count() == 3 && !compare.IsEnabled && ToolTip.GetShowOnDisabled(compare),
                "Paint commands need distinct icons and a tooltip for unavailable comparison.");
            var original = doc.SelectedPage!;

            void Press(Key key)
            {
                window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
                window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
                Settle();
            }
            Point At(double x, double y) => canvas.TranslatePoint(canvas.PageToScreen(new Point(x, y)), window)!.Value;
            uint CapturePixel(Point position, string filename)
            {
                var path = Path.Combine(artifacts, filename);
                using var frame = window.CaptureRenderedFrame()!;
                frame.Save(path, PngBitmapEncoderOptions.Default);
                using var bitmap = SKBitmap.Decode(path);
                return (uint)bitmap.GetPixel((int)position.X, (int)position.Y);
            }
            void Tap(double x, double y, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                var position = At(x, y);
                window.MouseMove(position, modifiers);
                window.MouseDown(position, MouseButton.Left, modifiers);
                window.MouseUp(position, MouseButton.Left, modifiers);
                Settle();
            }
            void Drag(double x1, double y1, double x2, double y2)
            {
                var start = At(x1, y1);
                var end = At(x2, y2);
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                Settle();
                Check(doc.SelectedPage!.Paint == original.Paint && canvas.IsEditingSelection, "Pointer motion committed a partial stroke.");
                Check(CapturePixel(At(254, 143), "paint-draft.png") == ink, "The in-flight brush stroke did not render on Canvas.");
                window.MouseUp(end, MouseButton.Left);
                Settle();
            }
            uint? Sample(double x, double y, bool layer = true)
            {
                using var sampler = new PageColorSampler(doc.SelectedPage!);
                return sampler.Sample(new Point(x, y), average: false, includePaint: layer);
            }
            void Click(Control control)
            {
                UiPump.Reveal(control); window.UpdateLayout(); Settle();
                var p = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
                window.MouseMove(p); window.MouseDown(p, MouseButton.Left); window.MouseUp(p, MouseButton.Left); Settle();
            }

            var restore = window.FindControl<ToggleButton>("RestoreCleanButton")!;
            var all = window.FindControl<CheckBox>("RestoreAllLayers")!;
            var panel = window.FindControl<Border>("BrushPanel")!;
            var options = window.FindControl<ToggleButton>("BrushOptions")!;
            var quickAll = window.FindControl<CheckBox>("QuickAllLayers")!;
            var history = doc.CaptureEditHistory();
            canvas.Focus(); Press(Key.B);
            Click(options);
            Check(options.IsChecked == true && !quickAll.IsVisible, "Brush settings did not open");
            Press(Key.F11);
            Check(!window.FindControl<Control>("InspectorPanel")!.IsVisible && panel.IsEffectivelyVisible, "F11 hid brush");
            foreach (var key in new[] { "Size", "Hardness", "Opacity" })
            {
                var input = window.FindControl<NumericUpDown>("Paint" + key + "Input")!;
                var quick = window.FindControl<NumericUpDown>("Quick" + key + "Input")!;
                var slider = window.FindControl<Slider>("Quick" + key + "Slider")!;
                var initial = input.Value;
                slider.Value = 48;
                Check(quick.Value == 48 && input.Value == 48, "Quick slider " + key);
                quick.Value = 33;
                Check(input.Value == 33 && slider.Value == 33, "Quick input " + key);
                input.Value = initial;
                Check(quick.Value == initial && slider.Value == (double)initial!, "Inspector " + key);
            }
            var sizeBox = window.FindControl<NumericUpDown>("QuickSizeInput")!.GetVisualDescendants().OfType<TextBox>().Single();
            sizeBox.Focus(); sizeBox.SelectAll(); window.KeyTextInput("37"); Press(Key.Enter);
            Check(canvas.PaintSize == 37 && canvas.IsFocused && options.IsChecked == false, "Quick size commit");
            Press(Key.E);
            Check(canvas.PaintMode == PaintTool.Eraser && panel.IsVisible, "Quick eraser");
            Click(options);
            Click(window.FindControl<ToggleButton>("QuickRestore")!);
            Click(quickAll);
            Check(canvas.PaintMode == PaintTool.RestoreAll && all.IsChecked == true, "Quick restore all");
            Click(quickAll);
            using (var frame = window.CaptureRenderedFrame()!)
                frame.Save(Path.Combine(artifacts, "brush-restore.png"), PngBitmapEncoderOptions.Default);
            foreach (var tool in new[] { PaintTool.Brush, PaintTool.Eraser, PaintTool.Restore })
            {
                var toggle = panel.GetVisualDescendants().OfType<ToggleButton>().Single(b => Equals(b.Tag, tool.ToString()));
                Click(toggle);
                Check(canvas.PaintMode == tool && toggle.IsChecked == true, "Panel tool " + tool);
            }
            window.FindControl<NumericUpDown>("QuickSizeInput")!.Value = 24;
            Press(Key.Escape);
            Check(options.IsChecked == false && canvas.PaintMode == PaintTool.Restore, "Escape did not preserve tool");
            Press(Key.F11);
            Check(doc.CaptureEditHistory().Position == history.Position && history.Revision == doc.Revision, "Brush options created history");
            Check(canvas.PaintMode == PaintTool.Restore && all.IsVisible, "Missing restore mode");
            Click(all);
            Check(canvas.PaintMode == PaintTool.RestoreAll, "Missing all layers");
            var restorePoint = At(255, 143);
            window.MouseDown(restorePoint, MouseButton.Left);
            Settle();
            Check(CapturePixel(restorePoint, "restore-preview.png") == paper && doc.SelectedPage == original, "Restore preview");
            Press(Key.Escape);
            window.MouseUp(restorePoint, MouseButton.Left);
            Check(doc.SelectedPage == original, "Escape committed restore");
            Click(restore);
            foreach (double zoom in new[] { .8, 1.6 })
            {
                canvas.ZoomAt(canvas.PageToScreen(new(255, 143)), zoom);
                Tap(255, 143);
                UiPump.Until(() => doc.SelectedPage != original);
                Check(Sample(255, 143) == paper && Sample(280, 143) == clean, "Zoom restore");
                doc.Undo();
                Check(doc.SelectedPage == original, "Restore undo");
            }
            canvas.FitPage();
            Press(Key.Escape);
            foreach (var (name, suffix, value, readCanvas) in new (string, string, int, Func<double>)[]
            {
                ("PaintSize", "px", 31, () => canvas.PaintSize),
                ("PaintHardness", "%", 65, () => canvas.PaintHardness * 100),
                ("PaintOpacity", "%", 75, () => canvas.PaintOpacity * 100)
            })
            {
                var input = window.FindControl<NumericUpDown>(name + "Input")!;
                var slider = window.FindControl<Slider>(name + "Slider")!;
                UiPump.Reveal(input); window.UpdateLayout(); Settle();
                var box = input.GetVisualDescendants().OfType<TextBox>().Single();
                var up = input.GetVisualDescendants().OfType<RepeatButton>().Single(button => button.Name == "PART_IncreaseButton");
                var position = up.TranslatePoint(default, box);
                Check(Equals(box.InnerRightContent, suffix) && position is { X: >= 0 } && position.Value.X + up.Bounds.Width <= box.Bounds.Width + 1,
                    name + " unit or stepper is outside the numeric field.");
                var before = input.Value;
                slider.Value = value;
                Check(input.Value == value && Math.Abs(readCanvas() - value) < .001, name + " slider did not update Paint.");
                Click(up);
                Check(input.Value == value + 1 && slider.Value == value + 1 && Math.Abs(readCanvas() - value - 1) < .001,
                    name + " inline arrow did not update the slider or Paint.");
                input.Value = before;
            }
            Check(colorButton.Content is StackPanel brushColor && brushColor.Children.Count == 2,
                "The brush color launcher also shows a duplicate tool icon.");

            Click(colorButton);
            hex.Focus(); hex.SelectAll(); window.KeyTextInput("#2EA15E"); Press(Key.Enter);
            Check(canvas.PaintColor == ink && picker.FindControl<NumericUpDown>("Green")!.Value == 161 &&
                picker.FindControl<WrapPanel>("Palette")!.Children.Count == 3, "Shared HEX/RGB/recent color did not sync.");
            Press(Key.Escape);
            Click(brush);
            Check(canvas.PaintMode == PaintTool.Brush && brush.IsChecked == true, "Inspector brush icon did not activate the tool.");
            Drag(222, 142, 284, 142);
            var painted = doc.SelectedPage!;
            Check(painted.Paint.Length == 2 && Sample(255, 142) == ink && Sample(256, 142) == ink &&
                Sample(255, 142, false) == clean && Sample(205, 142) == paper,
                $"Paint crossed a tile with a gap or changed underlying pixels: tiles={painted.Paint.Length}, seam={Sample(255, 142):X8}/{Sample(256, 142):X8}, clean={Sample(255, 142, false):X8}, paper={Sample(205, 142):X8}.");
            Check(painted.Artwork.Equals(original.Artwork) && painted.Texts == original.Texts && painted.Patches == original.Patches,
                "Brush changed underlying page content.");

            doc.Undo();
            Check(doc.SelectedPage == original, "One Undo did not restore the exact pre-stroke page.");
            doc.Redo();
            Check(doc.SelectedPage == painted, "One Redo did not restore the complete stroke.");

            Check(CapturePixel(At(254, 143), "paint-after.png") == ink, "Accepted Paint did not render on Canvas.");
            Click(compare);
            Check(canvas.ComparingPaint && compare.IsChecked == true && compare.Content is EditorIcon { Data: var compareIcon } &&
                compareIcon != icons[2] && ToolTip.GetTip(compare) as string == "ดูภาพหลังทาสี" &&
                AutomationProperties.GetName(compare) == "ดูภาพหลังทาสี", "Compare did not switch icon and description with its preview.");
            Check(CapturePixel(At(254, 143), "paint-before.png") == clean, "Compare did not reveal accepted Clean on Canvas.");
            canvas.Focus(); Press(Key.I); Tap(260, 142);
            UiPump.Until(() => canvas.PaintColor == clean);
            Check(canvas.PaintColor == clean && doc.SelectedPage == painted, "Eyedropper did not sample accepted Clean in compare mode.");
            Click(compare); Tap(260, 142);
            Check(canvas.PaintColor == ink && compare.IsChecked == false && compare.Content is EditorIcon { Data: var visibleIcon } &&
                visibleIcon == icons[2] && ToolTip.GetTip(compare) as string == "ดูภาพก่อนทาสี",
                "Eyedropper did not sample accepted Paint or Compare did not restore its visible icon.");
            var compareOriginal = window.FindControl<ToggleButton>("CompareOriginalButton")!;
            Check(compareOriginal.IsEffectivelyVisible && compareOriginal.IsChecked == false &&
                ToolTip.GetTip(compareOriginal) as string == "ดูภาพต้นฉบับก่อนลบข้อความและทาสี",
                "CompareOriginalButton should be visible and unchecked when edits exist.");
            Click(compareOriginal);
            Check(canvas.CompareOriginal && compareOriginal.IsChecked == true &&
                ToolTip.GetTip(compareOriginal) as string == "ดูภาพหลังลบข้อความและทาสี" &&
                AutomationProperties.GetName(compareOriginal) == "ดูภาพหลังลบข้อความและทาสี",
                "CompareOriginalButton did not update tooltip and accessible state when active.");
            Check(CapturePixel(At(254, 143), "paint-original.png") == paper,
                "CompareOriginal did not hide both Paint and Clean patches on Canvas.");
            canvas.Focus(); Press(Key.I); Tap(260, 142);
            UiPump.Until(() => canvas.PaintColor == paper);
            Check(canvas.PaintColor == paper, "Eyedropper did not sample original artwork while CompareOriginal was active.");
            Press(Key.B);
            Check(!canvas.CompareOriginal && compareOriginal.IsChecked == false &&
                CapturePixel(At(254, 143), "paint-original-restored.png") == ink,
                "Activating Brush did not exit CompareOriginal and restore visible edits.");
            Click(colorButton);
            Click(picker.FindControl<ToggleButton>("ColorDetails")!);
            Click(picker.FindControl<CheckBox>("AverageSample")!);
            Press(Key.Escape);
            canvas.Focus(); Press(Key.B); Tap(232, 178, RawInputModifiers.Alt);
            Check(canvas.PaintMode == PaintTool.Brush && canvas.PaintColor != clean && canvas.PaintColor != paper &&
                doc.SelectedPage == painted, "Alt/3×3 sampling did not preserve the brush and document.");

            canvas.Focus(); Press(Key.E);
            Tap(260, 142);
            Check(Sample(260, 142) == clean && Sample(230, 142) == ink, "Eraser did not reveal accepted Clean locally.");
            doc.Undo();
            var revision = doc.Revision;
            Tap(330, 210);
            Check(doc.Revision == revision && doc.SelectedPage == painted, "Empty eraser created history.");

            Press(Key.B);
            var draft = At(160, 160);
            window.MouseDown(draft, MouseButton.Left);
            doc.SelectPage(other.Id);
            window.MouseUp(draft, MouseButton.Left);
            Check(doc.SelectedPage!.Paint.IsEmpty, "Changing page applied an unfinished stroke to the next page.");
            doc.SelectPage(page.Id);
            Check(doc.SelectedPage == painted, "Changing page committed an unfinished stroke to the original.");
            canvas.Focus(); Press(Key.Escape);
            Check(canvas.PaintMode == PaintTool.None, "Escape did not return to selection.");

            var project = Path.Combine(artifacts, "paint.moxzk");
            UiPump.Wait(ProjectFile.SaveAsync(project, doc.CaptureSnapshot()));
            var loaded = UiPump.Wait(ProjectFile.LoadAsync(project));
            var restored = loaded.Pages.Single(p => p.Id == page.Id);
            using var restoredSampler = new PageColorSampler(restored);
            Check(loaded.Pages.Single(p => p.Id == other.Id).Paint.IsEmpty &&
                restoredSampler.Sample(new Point(256, 142), false, true) == ink, "Save/open lost Paint or put it on the wrong page.");
            using var artwork = new Bitmap(new MemoryStream(page.Artwork.ToArray()));
            var png = Path.Combine(artifacts, "paint-export.png");
            var zip = Path.Combine(artifacts, "paint.zip");
            UiPump.Wait(PageExport.PngAsync(png, restored, artwork));
            UiPump.Wait(PageExport.ZipAsync(zip, [restored], new Dictionary<Guid, Bitmap> { [restored.Id] = artwork }));
            using var packed = ZipFile.OpenRead(zip);
            using var zipImage = packed.Entries.Single().Open();
            using var exported = SKBitmap.Decode(png);
            using var zipped = SKBitmap.Decode(zipImage);
            Check((uint)exported.GetPixel(256, 142) == ink && zipped.GetPixel(256, 142) == exported.GetPixel(256, 142),
                "Paint did not match in the PNG and ZIP exports.");

            Click(restore);
            window.FindControl<NumericUpDown>("PaintSizeInput")!.Value = 36;
            Tap(255, 143);
            UiPump.Until(() => doc.SelectedPage!.Patches != painted.Patches);
            Check(doc.SelectedPage!.Paint == painted.Paint && Sample(255, 143) == ink && Sample(255, 143, false) == paper &&
                doc.SelectedPage.Texts == painted.Texts, "Restore touched Paint or lettering");
            doc.Undo();
            Press(Key.Escape);
            CheckSoftStroke(original);
            if (captureManga)
            {
                var path = HardTestFixtures.Page(10);
                using var input = File.OpenRead(path);
                var manga = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(path), input));
                window.AddImages([manga]);
                doc.SelectPage(manga.Document.Id);
                doc.AddText(manga.Document.PixelWidth / 3.0, manga.Document.PixelHeight / 3.0);
                UiPump.Reveal(window.FindControl<NumericUpDown>("PaintOpacityInput")!);
                window.UpdateLayout(); Settle();
                using (var frame = window.CaptureRenderedFrame()!)
                    frame.Save(Path.Combine(artifacts, "paint-workspace-manga.png"), PngBitmapEncoderOptions.Default);
                Click(colorButton);
                using (var frame = window.CaptureRenderedFrame()!)
                    frame.Save(Path.Combine(artifacts, "paint-color-popup-manga.png"), PngBitmapEncoderOptions.Default);
                Press(Key.Escape);
            }
            if (captureManga)
            {
                canvas.Focus(); Press(Key.B); Click(options);
                using (var frame = window.CaptureRenderedFrame()!)
                    frame.Save(Path.Combine(artifacts, "brush-manga.png"), PngBitmapEncoderOptions.Default);
                foreach (var scale in new[] { 1.0, 1.5 })
                foreach (var width in new[] { 1100, 1920 })
                {
                    window.SetRenderScaling(scale);
                    window.Width = width;
                    window.Height = width == 1100 ? 650 : 1080;
                    window.UpdateLayout(); Settle();
                    var previousSide = panel.HorizontalAlignment;
                    Click(window.FindControl<Button>("MoveBrushPanel")!);
                    Check(panel.HorizontalAlignment != previousSide, "Brush panel did not move");
                    var bounds = panel.Bounds;
                    Check(panel.IsEffectivelyVisible && bounds.Left >= 0 && bounds.Right <= canvas.Bounds.Width &&
                        bounds.Bottom < window.FindControl<Border>("ZoomBar")!.Bounds.Top &&
                        window.RenderScaling == scale, $"Brush bounds {bounds} at {width}/{scale}");
                    using var frame = window.CaptureRenderedFrame()!;
                    frame.Save(Path.Combine(artifacts, $"brush-{width}-{scale * 100}.png"), PngBitmapEncoderOptions.Default);
                }
            }
            Console.WriteLine("PASS: visible Paint and typography, shared color, Canvas brush/eyedropper/eraser, before/after, tile continuity, undo, page isolation, save/open and PNG/ZIP.");
        }
        finally { window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); Settle(); }
    }

    private static void CheckSoftStroke(PageDocument page)
    {
        using var stroke = new PaintStroke(Guid.NewGuid(), page, 0xFF000000, 30, .2, .5, false);
        stroke.Add(new Point(100, 120));
        stroke.Add(new Point(125, 120));
        stroke.Add(new Point(100, 120));
        var layer = page with { Paint = stroke.Complete() };
        using var tile = SKBitmap.Decode(layer.Paint.Single().Image.ToArray());
        var center = tile.GetPixel(112, 120).Alpha;
        var edge = tile.GetPixel(112, 134).Alpha;
        Check(center is > 96 and <= 128 && edge > 0 && edge < center, "Opacity stacked within one stroke or softness did not feather.");
    }

    private static byte[] FlatPng(int width, int height, uint color)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(new SKColor(color));
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static void Settle() => Dispatcher.UIThread.RunJobs();

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}

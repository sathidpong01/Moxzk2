using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class FontControlsChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }

    public static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        using var original = new SKBitmap(720, 900); original.Erase(SKColors.White);
        using var encoded = original.Encode(SKEncodedImageFormat.Png, 100);
        var text = new TextObject(Guid.NewGuid(), 150, 180, 300, 200, Text: "น้ำไทย\nFont", FontSize: 40,
            Alignment: ParagraphAlignment.Left, OutlineColor: 0xFF000000);
        var page = new PageDocument(Guid.NewGuid(), "font.png", encoded.ToArray(), 720, 900, [text]);
        using var artwork = new Bitmap(new MemoryStream(page.Artwork.ToArray()));
        foreach (var width in new[] { 1.0, 21, 64, 128, TextObject.MaximumOutlineWidth })
        {
            var outlined = text with { OutlineWidth = width };
            using var baseline = PageDrawing.CreateTextLayout(text);
            using var layout = PageDrawing.CreateTextLayout(outlined);
            Check(baseline.Width == layout.Width && baseline.Height == layout.Height &&
                baseline.TextLines.Select(l => l.Length).SequenceEqual(layout.TextLines.Select(l => l.Length)) &&
                TextFitting.DrawingOffset(text, baseline) == TextFitting.DrawingOffset(outlined, layout),
                "Changing outline moved or rewrapped the native text.");
            Check(!TextFitting.Overflows(outlined) && TextFitting.FontSizeToFit(outlined) == text.FontSize,
                "Exterior outline caused overflow or shrank the font.");
            using var bitmap = PageExport.Render(page with { Texts = [outlined] }, artwork);
            using var bytes = new MemoryStream(); bitmap.Save(bytes, PngBitmapEncoderOptions.Default);
            using var pixels = SKBitmap.Decode(bytes.ToArray());
            if (width >= 64)
            {
                var exterior = 0;
                for (var y = 180; y < 250; y++) for (var x = 100; x < 140; x++)
                    if (pixels.GetPixel(x, y).Red < 100) exterior++;
                Check(exterior > 0, "Outline was clipped to the lettering frame.");
            }
            if (width == TextObject.MaximumOutlineWidth)
                Check(pixels.GetPixel(0, 0) == SKColors.Black && pixels.GetPixel(719, 899) == SKColors.Black,
                    "A page-covering outline failed at the supported numeric maximum.");
            if (width == 64) bitmap.Save(Path.Combine(directory, "outline-outside-frame.png"), PngBitmapEncoderOptions.Default);
        }
        Check(TextFitting.Overflows(text with { Height = 1, OutlineWidth = 64 }), "Actual fill overflow was no longer detected.");
        var window = new MainWindow { Width = 1100, Height = 650 };
        window.Show(); window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
        var doc = window.Document; doc.SelectText(text.Id); Dispatcher.UIThread.RunJobs();
        try
        {
            void PressKey(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPress(key, modifiers, PhysicalKey.None, null);
                window.KeyRelease(key, modifiers, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs();
            }
            void Click(Control control)
            {
                UiPump.Reveal(control); Dispatcher.UIThread.RunJobs();
                var root = TopLevel.GetTopLevel(control)!;
                var p = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
                root.MouseMove(p); root.MouseDown(p, MouseButton.Left); root.MouseUp(p, MouseButton.Left); Dispatcher.UIThread.RunJobs();
            }
            window.FindControl<Expander>("TypographyExpander")!.IsExpanded = true; Dispatcher.UIThread.RunJobs();
            var fonts = window.FindControl<AutoCompleteBox>("FontFamilyInput")!;
            var editor = fonts.GetVisualDescendants().OfType<TextBox>().Single();
            editor.Focus(); editor.SelectAll();
            var revision = doc.Revision;
            window.KeyTextInput("s"); Dispatcher.UIThread.RunJobs();
            window.KeyTextInput("e"); Dispatcher.UIThread.RunJobs();
            window.KeyTextInput("g"); Dispatcher.UIThread.RunJobs();
            Check(editor.Text == "seg" && doc.Revision == revision, "Font query reset after the first character or edited the document.");
            using (var preview = window.CaptureRenderedFrame()!) preview.Save(Path.Combine(directory, "font-search.png"), PngBitmapEncoderOptions.Default);
            PressKey(Key.Back); Check(editor.Text == "se", "Font query Backspace did not work.");
            PressKey(Key.Z, RawInputModifiers.Control); Check(doc.Revision == revision && editor.Text == "seg", "Query Undo edited the document.");
            editor.SelectAll(); PressKey(Key.Back); window.KeyTextInput("Arial"); Dispatcher.UIThread.RunJobs();
            PressKey(Key.Down); PressKey(Key.Enter);
            Check(doc.SelectedText!.FontFamily.Contains("Arial", StringComparison.OrdinalIgnoreCase), "Keyboard font search did not apply a result.");
            fonts.IsDropDownOpen = false; window.FindControl<TextBox>("TranslationText")!.Focus(); Dispatcher.UIThread.RunJobs();
            var chosen = doc.SelectedText.FontFamily;
            doc.Undo(); Check(doc.SelectedText.FontFamily == text.FontFamily, "Font selection did not Undo.");
            doc.Redo(); Check(doc.SelectedText.FontFamily == chosen, "Font selection did not Redo.");
            UiPump.Reveal(fonts); Dispatcher.UIThread.RunJobs(); editor.Focus(); editor.SelectAll();
            revision = doc.Revision; window.KeyTextInput("no matching font query"); Dispatcher.UIThread.RunJobs();
            window.FindControl<TextBox>("TranslationText")!.Focus(); Dispatcher.UIThread.RunJobs();
            Check(doc.Revision == revision && fonts.Text == chosen, "Leaving an unmatched font query edited the document or retained a misleading font name.");
            editor.Focus(); editor.SelectAll(); window.KeyTextInput("seg"); Dispatcher.UIThread.RunJobs();
            Check(fonts.IsDropDownOpen, "Font query results did not open.");
            Check(UiPump.Wait(window.SaveProjectToAsync(Path.Combine(directory, "font-query-save.moxzk"))) &&
                !fonts.IsDropDownOpen && doc.SelectedText.FontFamily == chosen, "Saving retained the font popup or applied its unfinished query.");
            var size = window.FindControl<NumericUpDown>("FontSizeInput")!;
            UiPump.Reveal(size); Dispatcher.UIThread.RunJobs();
            Check(size.ShowButtonSpinner, "Font size stepper buttons are hidden.");
            var input = size.GetVisualDescendants().OfType<TextBox>().Single(); Check(input.Focus(), "Cannot focus font size input.");
            Check(input.Bounds.Width >= 48, "Font size spinners crowded out the numeric text.");
            var point = input.TranslatePoint(new Point(input.Bounds.Width / 2, input.Bounds.Height / 2), window)!.Value;
            var before = doc.SelectedText.FontSize;
            PressKey(Key.Up); Check(doc.SelectedText.FontSize == before + 1, "Font size Up key stopped working.");
            PressKey(Key.Down); Check(doc.SelectedText.FontSize == before, "Font size Down key stopped working.");
            window.MouseWheel(point, new Vector(0, 1)); Dispatcher.UIThread.RunJobs();
            Check(doc.SelectedText.FontSize == before + 1, $"Focused wheel did not increase the font size: before={before}, after={doc.SelectedText.FontSize}, inputFocus={input.IsFocused}, allowSpin={size.AllowSpin}, location={point}.");
            window.MouseWheel(point, new Vector(0, -1)); Dispatcher.UIThread.RunJobs();
            Check(doc.SelectedText.FontSize == before, "Focused wheel did not decrease the font size.");
            var spinners = size.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
            Check(spinners.Length == 2, "Both font size spin buttons are not visible.");
            Click(spinners[0]); Check(doc.SelectedText.FontSize != before, "Pointer stepper did not change font size.");
            Click(spinners[1]); Check(doc.SelectedText.FontSize == before, "Opposite font size stepper did not reverse the change.");
            window.MouseMove(point); Dispatcher.UIThread.RunJobs();
            using (var preview = window.CaptureRenderedFrame()!) preview.Save(Path.Combine(directory, "font-size-stepper.png"), PngBitmapEncoderOptions.Default);
            var up = spinners[0].TranslatePoint(new Point(spinners[0].Bounds.Width / 2, spinners[0].Bounds.Height / 2), window)!.Value;
            window.MouseMove(up); Dispatcher.UIThread.RunJobs();
            using (var preview = window.CaptureRenderedFrame()!) preview.Save(Path.Combine(directory, "font-size-stepper-hover.png"), PngBitmapEncoderOptions.Default);
            window.MouseDown(up, MouseButton.Left); Dispatcher.UIThread.RunJobs();
            using (var preview = window.CaptureRenderedFrame()!) preview.Save(Path.Combine(directory, "font-size-stepper-pressed.png"), PngBitmapEncoderOptions.Default);
            window.MouseUp(up, MouseButton.Left); Click(spinners[1]);
            window.FindControl<TextBox>("TranslationText")!.Focus(); Dispatcher.UIThread.RunJobs();
            before = doc.SelectedText.FontSize;
            window.MouseWheel(point, new Vector(0, 1)); Dispatcher.UIThread.RunJobs();
            Check(doc.SelectedText.FontSize == before, "Hovering over an unfocused size field changed font size.");
            doc.EndEdit(); doc.UpdateText(doc.SelectedText with { OutlineWidth = 128 });
            var outlineWidth = window.FindControl<NumericUpDown>("OutlineWidthInput")!;
            Check(outlineWidth.Maximum > 128 && outlineWidth.Value == 128, "Outline control still caps width at 20.");
            CheckSliders(window, directory, Click);
            var project = Path.Combine(directory, "outside.moxzk"); UiPump.Wait(ProjectFile.SaveAsync(project, doc.CaptureSnapshot()));
            var loaded = UiPump.Wait(ProjectFile.LoadAsync(project));
            Check(loaded.Pages[0].Texts.Single() == doc.SelectedText, "Large outline/font typography did not roundtrip.");
            var png = Path.Combine(directory, "outside.png"); var zip = Path.Combine(directory, "outside.zip");
            UiPump.Wait(PageExport.PngAsync(png, loaded.Pages[0], artwork));
            UiPump.Wait(PageExport.ZipAsync(zip, loaded.Pages, new Dictionary<Guid, Bitmap> { [page.Id] = artwork }));
            using (var archive = ZipFile.OpenRead(zip))
            using (var entry = archive.Entries.Single().Open())
            using (var bytes = new MemoryStream())
            { entry.CopyTo(bytes); Check(bytes.ToArray().SequenceEqual(File.ReadAllBytes(png)), "Exterior outline PNG/ZIP differ."); }
            doc.UpdateText(doc.SelectedText with { OutlineWidth = TextObject.MaximumOutlineWidth });
            Check(outlineWidth.Value == (decimal)TextObject.MaximumOutlineWidth, "Maximum outline cannot be displayed in the numeric editor.");
            UiPump.Wait(ProjectFile.SaveAsync(Path.Combine(directory, "maximum.moxzk"), doc.CaptureSnapshot()));
            Check(UiPump.Wait(ProjectFile.LoadAsync(Path.Combine(directory, "maximum.moxzk"))).Pages[0].Texts.Single().OutlineWidth == TextObject.MaximumOutlineWidth,
                "The numeric maximum did not survive save/open.");
            doc.Undo();
            using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(directory, "font-controls.png"), PngBitmapEncoderOptions.Default);
            Console.WriteLine("PASS: outline-independent text placement/wrapping/fitting, exterior/page-clipped strokes, widths above 20 and numeric maximum, editable font search/history, native spinner/focused wheel, project/PNG/ZIP.");
        }
        finally { doc.MarkSaved(doc.CaptureSnapshot()); window.Close(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void CheckSliders(MainWindow window, string directory, Action<Control> click)
    {
        var doc = window.Document;
        foreach (var outline in new[] { true, false })
        {
            var name = outline ? "OutlineWidth" : "LineSpacing";
            var button = window.FindControl<Button>(outline ? "OutlineButton" : "SpacingButton")!;
            var input = window.FindControl<NumericUpDown>(name + "Input")!;
            var slider = window.FindControl<Slider>(name + "Slider")!;
            double Read() => outline ? doc.SelectedText!.OutlineWidth : doc.SelectedText!.LineSpacing;
            void Synced() => Check(input.Value == (decimal)Read() && slider.Value == Read(), name + " slider/input/document drifted.");
            void Close()
            {
                var root = TopLevel.GetTopLevel(slider)!;
                root.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
                root.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs();
                Check(!button.Flyout!.IsOpen, "Escape did not close " + name);
            }
            doc.EndEdit(); var original = doc.SelectedText!;
            click(button); Check(button.Flyout!.IsOpen && input.ShowButtonSpinner, "Missing styled popup stepper: " + name);
            Synced();
            input.Value = outline ? 12.5m : 155.5m; Synced();
            var steps = input.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
            Check(steps.Length == 2, "Missing native spin buttons: " + name);
            click(steps[0]); Synced(); click(steps[1]); Synced();
            slider.Focus(); var popup = TopLevel.GetTopLevel(slider)!;
            var value = Read();
            popup.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.None, null);
            popup.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs();
            Check(Read() == value + slider.SmallChange, "Slider keyboard step did not apply: " + name); Synced();
            if (outline)
            {
                input.Value = 256.25m; Synced(); var range = slider.Maximum;
                Check(range >= 256.25, "Outline slider clamped a typed large value.");
                slider.Value = 64.25; Synced();
                Check(slider.Maximum == range, "Outline range shifted while adjusting its slider.");
            }
            var revision = doc.Revision; value = Read(); slider.Value = value + .004; Synced();
            Check(doc.Revision == revision, "Slider rounding created a spurious edit.");
            input.Value = null; Check(Read() == value && slider.Value == value, "Empty numeric draft erased accepted typography.");
            input.Value = (decimal)value; Synced();
            using (var frame = popup.CaptureRenderedFrame()!) frame.Save(Path.Combine(directory, name + "-slider.png"), PngBitmapEncoderOptions.Default);
            Close(); var accepted = doc.SelectedText!;
            doc.Undo(); Check(doc.SelectedText == original, "Popup edits were not one Undo step: " + name); Synced();
            doc.Redo(); Check(doc.SelectedText == accepted, "Popup edits did not Redo: " + name); Synced();
            click(button); var beforeDrag = doc.SelectedText!;
            var thumb = slider.GetVisualDescendants().OfType<Thumb>().Single();
            popup = TopLevel.GetTopLevel(slider)!;
            var start = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), popup)!.Value;
            var end = start + new Vector(30, 0);
            popup.MouseDown(start, MouseButton.Left); popup.MouseMove(end, RawInputModifiers.LeftMouseButton);
            popup.MouseUp(end, MouseButton.Left); Dispatcher.UIThread.RunJobs();
            Check(doc.SelectedText != beforeDrag, "Pointer slider drag did not edit " + name); Synced();
            Close(); accepted = doc.SelectedText!;
            doc.Undo(); Check(doc.SelectedText == beforeDrag, "Slider drag did not Undo atomically: " + name); Synced();
            doc.Redo(); Check(doc.SelectedText == accepted, "Slider drag did not Redo: " + name); Synced();
        }
        Console.WriteLine("PASS: shared outline/spacing steppers, horizontal slider pointer/keyboard/input sync, expandable outline range, rounded no-op, empty drafts and grouped Undo/Redo.");
    }
}

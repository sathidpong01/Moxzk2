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
using Moxzk.Desktop.Controls;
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
            var fonts = window.FindControl<FontPicker>("FontFamilyInput")!;
            var editor = fonts.GetVisualDescendants().OfType<TextBox>().Single();
            Click(editor);
            Check(editor.SelectedText == text.FontFamily, "The first pointer click did not select the existing font name.");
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
            CheckFloatingToolbar(window, directory, key => PressKey(key));
            Console.WriteLine("PASS: outline-independent text placement/wrapping/fitting, exterior/page-clipped strokes, widths above 20 and numeric maximum, editable font search/history, native spinner/focused wheel, project/PNG/ZIP.");
        }
        finally { doc.MarkSaved(doc.CaptureSnapshot()); window.Close(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void CheckFloatingToolbar(MainWindow window, string directory, Action<Key> press)
    {
        var doc = window.Document;
        var canvas = window.FindControl<PageCanvas>("Canvas")!;
        var toolbar = window.FindControl<Border>("FloatingToolbar")!;
        var font = window.FindControl<FontPicker>("FloatingFontFamilyInput")!;
        var size = window.FindControl<NumericUpDown>("FloatingFontSizeInput")!;
        var inspectorFont = window.FindControl<AutoCompleteBox>("FontFamilyInput")!;
        var inspectorSize = window.FindControl<NumericUpDown>("FontSizeInput")!;
        var first = doc.SelectedText! with { OutlineWidth = 0 };
        doc.UpdateText(first);
        doc.AddText(2, 0);
        var second = first with { Id = doc.SelectedText!.Id, X = 2, Y = 0, Width = 240, Height = 90, Text = "กรอบริมจอ" };
        doc.UpdateText(second);

        Rect ToolbarOnCanvas()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Check(toolbar.IsVisible, "The floating toolbar should be available while the Inspector is open.");
            var origin = toolbar.TranslatePoint(default, canvas)!.Value;
            var bounds = new Rect(origin, toolbar.Bounds.Size);
            Check(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= canvas.Bounds.Width + 1 &&
                bounds.Bottom <= canvas.Bounds.Height + 1, "The floating toolbar escaped the Canvas.");
            return bounds;
        }
        void Capture(string name)
        {
            using var preview = window.CaptureRenderedFrame()!;
            preview.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
        }

        doc.SelectText(first.Id);
        canvas.FitPage();
        var firstTools = ToolbarOnCanvas();
        var firstBounds = canvas.SelectedLetteringOnScreen()!.Value;
        Check(firstTools.Bottom < firstBounds.Top, $"The toolbar {firstTools} was not above a frame with room overhead {firstBounds}.");
        Capture("floating-toolbar-above");
        var dragStart = canvas.TranslatePoint(firstBounds.Center, window)!.Value;
        var dragEnd = dragStart + new Vector(15, 30);
        window.MouseDown(dragStart, MouseButton.Left);
        window.MouseMove(dragEnd, RawInputModifiers.LeftMouseButton);
        var movingTools = ToolbarOnCanvas();
        Check(Math.Abs(movingTools.Top - firstTools.Top - 30) <= 1,
            "The floating toolbar did not follow pointer movement before mouse release.");
        window.MouseUp(dragEnd, MouseButton.Left);
        doc.Undo();

        doc.SelectText(second.Id);
        var secondTools = ToolbarOnCanvas();
        var secondBounds = canvas.SelectedLetteringOnScreen()!.Value;
        Check(secondTools.Top > secondBounds.Bottom, "The frame at the top must put its toolbar underneath.");
        Capture("floating-toolbar-below");
        canvas.ZoomAt(new Point(canvas.Bounds.Width * 0.45, 0), 1.7);
        Check(canvas.SelectedLetteringOnScreen() is { Left: < 0, Right: > 0 },
            "The test must put the selected frame partly beyond the left edge.");
        _ = ToolbarOnCanvas();
        Capture("floating-toolbar-partial-frame");

        var fontEditor = font.GetVisualDescendants().OfType<TextBox>().Single();
        void Click(Control control)
        {
            var root = TopLevel.GetTopLevel(control)!;
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
            root.MouseMove(point); root.MouseDown(point, MouseButton.Left); root.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        Click(fontEditor);
        Check(fontEditor.SelectedText == second.FontFamily, "The floating font field did not select all on entry.");
        window.KeyTextInput("Tahoma");
        Dispatcher.UIThread.RunJobs();
        press(Key.Down); press(Key.Enter);
        Check(doc.SelectedText is { Id: var id, FontFamily: "Tahoma" } && id == second.Id && inspectorFont.Text == "Tahoma",
            "Choosing a floating font did not edit the selected frame and synchronize the Inspector.");
        var arrow = (Button)font.InnerRightContent!;
        Click(arrow);
        Check(font.IsDropDownOpen && font.Text == "Tahoma", "The arrow did not open the font list while retaining the current value.");
        var popup = font.GetVisualDescendants().OfType<Popup>().Single();
        var list = ((Control)popup.Child!).GetVisualDescendants().OfType<SelectingItemsControl>().Single();
        Check(list.Items.Count == font.ItemsSource!.Cast<string>().Count(), "The arrow left the list filtered by the current font.");
        Capture("floating-font-list");
        var firstFont = list.Items[0] as string;
        Click((Control)list.ContainerFromIndex(0)!);
        Check(!font.IsDropDownOpen && doc.SelectedText?.FontFamily == firstFont && inspectorFont.Text == firstFont,
            "Clicking a font in the full list did not apply it and synchronize the Inspector.");
        doc.Undo();
        Check(doc.SelectedText?.FontFamily == "Tahoma", "A font picked with the arrow did not Undo.");
        press(Key.F4);
        Check(font.IsDropDownOpen && list.Items.Count == font.ItemsSource!.Cast<string>().Count(),
            "F4 did not open the full list from the focused editor.");
        press(Key.Escape);
        Check(!font.IsDropDownOpen, "Escape did not close the font list.");
        var sizeEditor = size.GetVisualDescendants().OfType<TextBox>().Single();
        Check(sizeEditor.Focus(), "Cannot focus the floating font size.");
        press(Key.Up);
        Check(doc.SelectedText!.FontSize == second.FontSize + 1 && inspectorSize.Value == (decimal)doc.SelectedText.FontSize,
            "The floating size control did not use the selected frame and shared typography state.");
        canvas.Focus();
        Dispatcher.UIThread.RunJobs();
        doc.Undo();
        Check(doc.SelectedText!.FontSize == second.FontSize, "Floating font-size typing did not Undo.");
        doc.Undo();
        Check(doc.SelectedText!.FontFamily == second.FontFamily && doc.SelectedPage!.Texts.Single(text => text.Id == first.Id) == first,
            "Floating font changes affected another frame or lost fallback history.");
        Check(fontEditor.Focus(), "Cannot reopen the floating font search.");
        fontEditor.SelectAll();
        window.KeyTextInput("seg");
        Dispatcher.UIThread.RunJobs();
        Check(font.IsDropDownOpen, "The floating font lookup could not show results.");
        doc.SelectText(first.Id);
        Check(!font.IsDropDownOpen && font.Text == first.FontFamily,
            "Changing frames retained the previous font query or dropdown.");
        canvas.RegionMode = true;
        Check(!toolbar.IsVisible, "The floating toolbar covered the source-region drawing surface.");
        canvas.RegionMode = false;
        _ = ToolbarOnCanvas();
        doc.SelectText(null);
        Check(!toolbar.IsVisible && !font.IsDropDownOpen, "The toolbar remained open after clearing selection.");
        Console.WriteLine("PASS: floating font and size, shared Inspector and Undo, above/below positioning, selection changes, and clipping at a partially visible frame.");
    }

    private static void CheckSliders(MainWindow window, string directory, Action<Control> click)
    {
        var doc = window.Document;
        foreach (var outline in new[] { true, false })
        {
            var name = outline ? "OutlineWidth" : "LineSpacing";
            var input = window.FindControl<NumericUpDown>(name + "Input")!;
            var slider = window.FindControl<Slider>(name + "Slider")!;
            double Read() => outline ? doc.SelectedText!.OutlineWidth : doc.SelectedText!.LineSpacing;
            void Synced() => Check(input.Value == (decimal)Read() && slider.Value == Read(), name + " slider/input/document drifted.");
            void Commit()
            {
                window.FindControl<PageCanvas>("Canvas")!.Focus();
                Dispatcher.UIThread.RunJobs();
            }
            UiPump.Reveal(input); window.UpdateLayout();
            Check(input.IsEffectivelyVisible && input.ShowButtonSpinner, "Missing inline stepper: " + name);
            var editor = input.GetVisualDescendants().OfType<TextBox>().Single();
            Check(Equals(editor.InnerRightContent, outline ? "px" : "%"), name + " unit is missing from the numeric field.");
            Synced();
            input.Value = outline ? 12.5m : 155.5m; Synced();
            var steps = input.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
            Check(steps.Length == 2, "Missing native spin buttons: " + name);
            Check(steps.All(step => step.TranslatePoint(default, editor) is { X: >= 0 } point &&
                  point.X + step.Bounds.Width <= editor.Bounds.Width + 1),
                name + " step buttons extend beyond the numeric field.");
            click(steps[0]); Synced(); click(steps[1]); Synced();
            slider.Focus(); var popup = TopLevel.GetTopLevel(slider)!;
            var value = Read();
            popup.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.None, null);
            popup.KeyRelease(Key.Right, RawInputModifiers.None, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs();
            Check(Read() == value + slider.SmallChange, "Slider keyboard step did not apply: " + name); Synced();
            doc.EndEdit(); var original = doc.SelectedText!;
            if (outline)
            {
                input.Value = 256.25m; Synced(); var range = slider.Maximum;
                Check(range >= 256.25, "Outline slider clamped a typed large value.");
                slider.Value = 64.25; Synced();
                Check(slider.Maximum == range, "Outline range shifted while adjusting its slider.");
            }
            else slider.Value = 143;
            var revision = doc.Revision; value = Read(); slider.Value = value + .004; Synced();
            Check(doc.Revision == revision, "Slider rounding created a spurious edit.");
            input.Value = null; Check(Read() == value && slider.Value == value, "Empty numeric draft erased accepted typography.");
            input.Value = (decimal)value; Synced();
            using (var frame = popup.CaptureRenderedFrame()!) frame.Save(Path.Combine(directory, name + "-slider.png"), PngBitmapEncoderOptions.Default);
            Commit(); var accepted = doc.SelectedText!;
            doc.Undo(); Check(doc.SelectedText == original, "Inline edits were not one Undo step: " + name); Synced();
            doc.Redo(); Check(doc.SelectedText == accepted, "Inline edits did not Redo: " + name); Synced();
            UiPump.Reveal(slider); window.UpdateLayout(); var beforeDrag = doc.SelectedText!;
            var thumb = slider.GetVisualDescendants().OfType<Thumb>().Single();
            popup = TopLevel.GetTopLevel(slider)!;
            var start = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), popup)!.Value;
            var end = start + new Vector(30, 0);
            popup.MouseDown(start, MouseButton.Left); popup.MouseMove(end, RawInputModifiers.LeftMouseButton);
            popup.MouseUp(end, MouseButton.Left); Dispatcher.UIThread.RunJobs();
            Check(doc.SelectedText != beforeDrag, "Pointer slider drag did not edit " + name); Synced();
            Commit(); accepted = doc.SelectedText!;
            doc.Undo(); Check(doc.SelectedText == beforeDrag, "Slider drag did not Undo atomically: " + name); Synced();
            doc.Redo(); Check(doc.SelectedText == accepted, "Slider drag did not Redo: " + name); Synced();
        }
        Console.WriteLine("PASS: shared outline/spacing steppers, horizontal slider pointer/keyboard/input sync, expandable outline range, rounded no-op, empty drafts and grouped Undo/Redo.");
    }
}

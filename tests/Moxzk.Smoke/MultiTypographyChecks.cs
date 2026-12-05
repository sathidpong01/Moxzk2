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

internal static class MultiTypographyChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }

    public static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        using var image = new SKBitmap(900, 1200); image.Erase(SKColors.White);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        var a = new TextObject(Guid.NewGuid(), 70, 80, 280, 180, Text: "น้ำไทย\nOne", FontSize: 26, Bold: true, OutlineWidth: 2);
        var b = a with { Id = Guid.NewGuid(), X = 480, Text = "สวัสดี\nTwo", FontFamily = "Arial", FontSize = 32,
            Bold = false, LineSpacing = 140, Color = 0xFF334455, OutlineWidth = 4, OutlineColor = 0xFF000000 };
        var c = a with { Id = Guid.NewGuid(), Y = 500, Text = "Three", Source = "Standalone" };
        var page = new PageDocument(Guid.NewGuid(), "01.png", png.ToArray(), 900, 1200, [a, b, c])
        { Regions = [new(Guid.NewGuid(), 60, 70, 290, 200, "One", a.Id)] };
        var second = page with { Id = Guid.NewGuid(), Name = "02.png", Texts = [c with { Id = Guid.NewGuid() }], Regions = [] };
        var doc = new EditorDocument(); doc.LoadProject([page, second]);
        doc.SelectTexts([a.Id, b.Id, b.Id, Guid.NewGuid(), second.Texts[0].Id], b.Id);
        Check(doc.SelectedTexts.Select(t => t.Id).ToHashSet().SetEquals([a.Id, b.Id]) && doc.SelectedTextId == b.Id &&
            !doc.IsDirty && !doc.CanUndo && doc.Revision == 0, "Selection changed content or admitted duplicate/foreign targets.");
        Check(doc.CaptureTranslationTarget() is null && doc.CaptureOcrTarget() is null && doc.CaptureCleanTarget() is null,
            "A multiple selection created a single-frame processing target.");
        doc.UpdateText(b with { Text = "wrong" }); doc.UpdateSource("wrong");
        Check(doc.Pages[0] == page && doc.ApplySelectedTypography(true) == 0, "Single-target commands altered an ambiguous selection.");
        try { doc.UpdateTypography(new(FontSize: 0)); throw new InvalidOperationException("Invalid typography accepted."); }
        catch (ArgumentOutOfRangeException) { }
        Check(doc.Pages[0] == page && doc.Revision == 0, "Rejected typography partially applied.");
        Check(doc.UpdateTypography(new(FontSize: 30)) == 2, "Typography did not edit exactly the selected frames.");
        Check(doc.Pages[0].Texts.SequenceEqual(new[] { a with { FontSize = 30 }, b with { FontSize = 30 }, c }) &&
            doc.Pages[1] == second && doc.Pages[0].Regions == page.Regions && doc.Pages[0].Patches == page.Patches &&
            PageTranslation.SourceStamp(doc.Pages[0]) == PageTranslation.SourceStamp(page), "Typography overwrote other fields or context.");
        doc.Undo(); Check(doc.Pages[0] == page && !doc.CanUndo && !doc.IsDirty && doc.HasMultipleTexts, "Group edit did not Undo atomically with selection.");
        doc.Redo(); var revision = doc.Revision;
        Check(doc.UpdateTypography(new(FontSize: 30)) == 0 && doc.Revision == revision, "No-op created history.");
        doc.BeginEdit(); doc.UpdateTypography(new(OutlineWidth: 10)); doc.UpdateTypography(new(OutlineWidth: 12)); doc.EndEdit();
        doc.Undo(); Check(doc.SelectedTexts.Select(t => t.OutlineWidth).SequenceEqual(new[] { 2.0, 4 }), "Live group edit Undo lost individual values.");
        doc.Redo(); Check(doc.SelectedTexts.All(t => t.OutlineWidth == 12), "Live group edit did not Redo.");
        doc.SelectPage(second.Id); Check(!doc.HasMultipleTexts && !doc.SelectedTexts.Any(), "Selection leaked across pages.");
        doc.LoadProject([page, second]); Check(!doc.HasMultipleTexts, "Selection leaked across documents.");
        doc.SelectText(a.Id); var pendingTranslation = doc.CaptureTranslationTarget()!; var pendingOcr = doc.CaptureOcrTarget()!;
        doc.SelectTexts([a.Id, b.Id]); doc.UpdateTypography(new(FontSize: 30));
        Check(doc.IsCurrentTranslationTarget(pendingTranslation) && doc.IsCurrentOcrTarget(pendingOcr) &&
            doc.TryApplyTranslation(pendingTranslation, "Pending result") && doc.HasMultipleTexts &&
            doc.SelectedTexts.All(t => t.FontSize == 30) && doc.Pages[0].Texts[1].Text == b.Text,
            "An existing processing target was redirected by group selection or lost manual typography.");
        doc.Undo(); doc.Undo(); Check(doc.Pages[0] == page && doc.HasMultipleTexts, "Pending-result and group-typography history were not separate.");

        var window = new MainWindow { Width = 1100, Height = 650 };
        try
        {
            window.Show(); window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page)), UiPump.Wait(ImageImport.DecodeAsync(second))]);
            doc = window.Document; doc.SelectPage(page.Id); Dispatcher.UIThread.RunJobs();
            var canvas = window.FindControl<PageCanvas>("Canvas")!;
            CheckMarquee(window, canvas, page, second, directory);
            void Click(Control control, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                UiPump.Reveal(control); Dispatcher.UIThread.RunJobs();
                var root = TopLevel.GetTopLevel(control)!;
                var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), root)!.Value;
                root.MouseMove(point); root.MouseDown(point, MouseButton.Left, modifiers); root.MouseUp(point, MouseButton.Left, modifiers);
                Dispatcher.UIThread.RunJobs();
            }
            void Press(TopLevel root, Key key, RawInputModifiers modifiers = RawInputModifiers.None)
            { root.KeyPress(key, modifiers, PhysicalKey.None, null); root.KeyRelease(key, modifiers, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs(); }
            void CanvasClick(TextObject text, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                var point = canvas.PageToScreen(new Point(text.X + text.Width / 2, text.Y + text.Height / 2));
                point = canvas.TranslatePoint(point, window)!.Value;
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left, modifiers); window.MouseUp(point, MouseButton.Left, modifiers);
                Dispatcher.UIThread.RunJobs();
            }
            CanvasClick(a); revision = doc.Revision;
            CanvasClick(b, RawInputModifiers.Control);
            Check(doc.HasMultipleTexts && doc.SelectedTexts.Count() == 2 && doc.Revision == revision, "Ctrl+click failed or edited content.");
            CanvasClick(b, RawInputModifiers.Control); Check(!doc.HasMultipleTexts && doc.SelectedTextId == a.Id, "Ctrl+click failed to remove a frame.");
            CanvasClick(b, RawInputModifiers.Control);
            Check(window.FindControl<TextBlock>("SelectedObjectName")!.Text!.Contains("2") &&
                window.FindControl<NumericUpDown>("FontSizeInput")!.Value is null && window.FindControl<ToggleButton>("BoldButton")!.IsChecked is null,
                "Mixed size/bold and count were not presented.");
            var fonts = window.FindControl<AutoCompleteBox>("FontFamilyInput")!;
            UiPump.Reveal(fonts);
            Check(fonts.Text == "" && fonts.PlaceholderText!.Contains("หลายค่า"), "Mixed fonts displayed one frame's family.");
            foreach (var name in new[] { "TranslationText", "SourceText", "GeometryButton", "ApplyAllButton", "TranslateButton", "OcrButton", "CleanButton" })
                Check(!window.FindControl<Control>(name)!.IsEnabled, "Single-frame action remained enabled: " + name);
            window.FindControl<Button>("PropertiesTab")!.Focus(); Dispatcher.UIThread.RunJobs();
            using (var frame = window.CaptureRenderedFrame()!) frame.Save(Path.Combine(directory, "mixed-selection.png"), PngBitmapEncoderOptions.Default);
            Click(window.FindControl<ToggleButton>("BoldButton")!);
            Check(doc.SelectedTexts.All(t => t.Bold) && doc.Pages[0].Texts[2] == c, "Mixed bold toggled frames independently.");
            doc.Undo(); Check(doc.SelectedTexts.Select(t => t.Bold).SequenceEqual(new[] { true, false }), "Bold Undo lost mixed originals.");
            Click(window.FindControl<ToggleButton>("FloatingItalicButton")!);
            Check(doc.SelectedTexts.All(t => t.Italic) && !doc.Pages[0].Texts[2].Italic, "Floating toolbar did not target the group.");
            doc.Undo();
            Click(window.FindControl<ToggleButton>("UnderlineButton")!);
            Check(doc.SelectedTexts.All(t => t.Underline) && !doc.Pages[0].Texts[2].Underline, "Underline missed part of the group."); doc.Undo();
            Click(window.FindControl<ToggleButton>("Align2")!);
            Check(doc.SelectedTexts.All(t => t.Alignment == ParagraphAlignment.Right), "Alignment missed part of the group."); doc.Undo();
            var palette = window.FindControl<ColorPickerPanel>("ColorPicker")!.FindControl<WrapPanel>("Palette")!;
            Click(window.FindControl<Button>("TextColorButton")!);
            Click(palette.Children[1]);
            Check(doc.SelectedTexts.All(t => t.Color == 0xFFFFFFFF) && doc.Pages[0].Texts[2] == c, "Color missed or exceeded the group."); doc.Undo();
            Click(window.FindControl<Button>("OutlineColorButton")!);
            Click(palette.Children[0]);
            Check(doc.SelectedTexts.All(t => t.OutlineColor == 0xFF000000) && doc.Pages[0].Texts[0].OutlineWidth == 2 && doc.Pages[0].Texts[1].OutlineWidth == 4,
                "Outline color overwrote the mixed width."); doc.Undo();
            var editor = fonts.GetVisualDescendants().OfType<TextBox>().Single();
            UiPump.Reveal(fonts); Dispatcher.UIThread.RunJobs(); editor.Focus(); editor.SelectAll();
            window.KeyTextInput("Arial"); Dispatcher.UIThread.RunJobs(); Press(window, Key.Down); Press(window, Key.Enter);
            Check(doc.SelectedTexts.All(t => t.FontFamily == "Arial") && doc.Pages[0].Texts[0].FontSize == a.FontSize &&
                doc.Pages[0].Texts[1].FontSize == b.FontSize, "Font search overwrote unedited mixed fields.");
            fonts.IsDropDownOpen = false; doc.Undo();
            var size = window.FindControl<NumericUpDown>("FontSizeInput")!;
            size.Value = 29; size.Value = 30; doc.EndEdit();
            Check(doc.SelectedTexts.All(t => t.FontSize == 30), "Numeric edits failed to target both frames.");
            doc.Undo(); Check(doc.SelectedTexts.Select(t => t.FontSize).SequenceEqual(new[] { 26.0, 32 }), "Grouped numeric Undo failed.");
            foreach (var (isOutline, sliderName, inputName, value) in new[]
            {
                (true, "OutlineWidthSlider", "OutlineWidthInput", 7.5),
                (false, "LineSpacingSlider", "LineSpacingInput", 150.0)
            })
            {
                Check(window.FindControl<NumericUpDown>(inputName)!.Value is null, "Inline formatting hid mixed values: " + inputName);
                var slider = window.FindControl<Slider>(sliderName)!; UiPump.Reveal(slider); window.UpdateLayout();
                var popup = TopLevel.GetTopLevel(slider)!;
                using (var frame = popup.CaptureRenderedFrame()!) frame.Save(Path.Combine(directory, sliderName + "-mixed.png"), PngBitmapEncoderOptions.Default);
                var track = slider.GetVisualDescendants().OfType<Thumb>().Single();
                var start = track.TranslatePoint(new Point(track.Bounds.Width / 2, track.Bounds.Height / 2), popup)!.Value;
                popup.MouseMove(start); popup.MouseDown(start, MouseButton.Left); popup.MouseMove(start + new Vector(18, 0)); popup.MouseUp(start + new Vector(18, 0), MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                Check(doc.SelectedTexts.Select(t => isOutline ? t.OutlineWidth : t.LineSpacing).Distinct().Count() == 1,
                    "Native slider drag left the selection mixed.");
                slider.Value = value; slider.Value = value + 1;
                Check(window.FindControl<NumericUpDown>(inputName)!.Value == (decimal)(value + 1), "Group slider lost numeric sync.");
                canvas.Focus(); Dispatcher.UIThread.RunJobs();
                Check(doc.SelectedTexts.All(t => isOutline ? t.OutlineWidth == value + 1 : t.LineSpacing == value + 1), "Slider missed a selected frame.");
                doc.Undo(); Check(doc.Pages[0] == page && doc.HasMultipleTexts, "Slider Undo did not restore exact mixed page.");
                doc.Redo(); Check(doc.SelectedTexts.All(t => isOutline ? t.OutlineWidth == value + 1 : t.LineSpacing == value + 1), "Group slider Redo failed."); doc.Undo();
            }
            canvas.Focus(); Press(window, Key.A, RawInputModifiers.Control);
            Check(doc.SelectedTexts.Count() == 3, "Canvas Ctrl+A did not select all lettering.");
            Press(window, Key.Escape); Check(!doc.SelectedTexts.Any(), "Escape did not clear selection.");
            doc.SelectText(a.Id); editor.Focus(); editor.SelectAll(); window.KeyTextInput("seg"); Dispatcher.UIThread.RunJobs();
            Press(window, Key.A, RawInputModifiers.Control);
            Check(!doc.HasMultipleTexts, "Font query Ctrl+A selected page lettering.");
            fonts.IsDropDownOpen = false;
            Click(window.FindControl<Button>("LayersTab")!);
            var layers = window.FindControl<ListBox>("ObjectPicker")!;
            Control Row(Guid id) => layers.GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.DataContext is TextListEntry entry && entry.Id == id);
            Click(Row(c.Id)); Click(Row(a.Id), RawInputModifiers.Control);
            Check(doc.SelectedTexts.Select(t => t.Id).ToHashSet().SetEquals([a.Id, c.Id]) && layers.SelectedItems!.Count == 2, "Native layer Ctrl+click failed.");
            Click(Row(c.Id)); Click(Row(a.Id), RawInputModifiers.Shift);
            Check(doc.SelectedTexts.Count() == 3 && layers.SelectedItems!.Count == 3, "Native layer Shift range failed.");
            layers.Focus(); Press(window, Key.A, RawInputModifiers.Control);
            Check(doc.SelectedTexts.Count() == 3 && doc.SelectedRegionId is null && layers.SelectedItems!.Count == 3, "Layers Ctrl+A included source regions.");
            Click(Row(page.Regions[0].Id), RawInputModifiers.Control);
            Check(!doc.HasMultipleTexts && doc.SelectedRegionId == page.Regions[0].Id && layers.SelectedItems!.Count == 1,
                "Source regions were mixed into a lettering selection.");
            Click(Row(b.Id), RawInputModifiers.Control);
            Check(doc.SelectedRegionId is null && doc.SelectedTextId == b.Id && layers.SelectedItems!.Count == 1, "Lettering did not clear source-only selection.");
            doc.SelectTexts([a.Id, b.Id]); Click(window.FindControl<Button>("PropertiesTab")!);
            Check(doc.HasMultipleTexts, "Opening Properties collapsed a group.");
            doc.UpdateTypography(new(FontSize: 24, LineSpacing: 125, Bold: true, Italic: true, Underline: true,
                Alignment: ParagraphAlignment.Left, Color: 0xFF000000, OutlineWidth: 1, OutlineColor: 0xFFFFFFFF));
            var project = Path.Combine(directory, "multi.moxzk");
            Check(UiPump.Wait(window.SaveProjectToAsync(project)), "Group project save failed.");
            var loaded = UiPump.Wait(ProjectFile.LoadAsync(project));
            Check(loaded.Pages[0].Texts.SequenceEqual(doc.Pages[0].Texts) && loaded.Pages[0].Regions.SequenceEqual(page.Regions) && loaded.Pages[1].Texts.SequenceEqual(second.Texts), "Save/open lost group edits or modified another page.");
            using var artwork = new Bitmap(new MemoryStream(page.Artwork.ToArray()));
            var pngPath = Path.Combine(directory, "multi.png"); var zipPath = Path.Combine(directory, "multi.zip");
            UiPump.Wait(PageExport.PngAsync(pngPath, doc.Pages[0], artwork));
            UiPump.Wait(PageExport.ZipAsync(zipPath, [doc.Pages[0]], new Dictionary<Guid, Bitmap> { [page.Id] = artwork }));
            using (var zip = ZipFile.OpenRead(zipPath)) using (var entry = zip.Entries[0].Open()) using (var bytes = new MemoryStream())
            { entry.CopyTo(bytes); Check(bytes.ToArray().SequenceEqual(File.ReadAllBytes(pngPath)), "Group PNG and ZIP disagreed."); }
            doc.SelectPage(second.Id); Check(!doc.HasMultipleTexts && layers.SelectedItems!.Count == 0, "Changing page retained group selection.");
            doc.SelectPage(page.Id); CanvasClick(b);
            Check(!doc.HasMultipleTexts && doc.SelectedTextId == b.Id && window.FindControl<TextBox>("TranslationText")!.IsEnabled,
                "Ordinary selection did not restore single-frame editing.");
            doc.SelectTexts([a.Id, b.Id]); CanvasClick(b);
            Check(!doc.HasMultipleTexts && doc.SelectedTextId == b.Id, "Plain click on a selected frame did not return to individual editing.");
            var translationEditor = window.FindControl<TextBox>("TranslationText")!; translationEditor.Focus(); Press(window, Key.A, RawInputModifiers.Control);
            Check(!doc.HasMultipleTexts && translationEditor.SelectionEnd - translationEditor.SelectionStart == b.Text.Length,
                "Text-editor Ctrl+A selected page objects instead of text.");
        }
        finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
        Console.WriteLine("PASS: multi-lettering Ctrl/canvas/list selection, mixed typography and font search, exact field-only edits, synchronized sliders, atomic history, scoped keys/actions and project/PNG/ZIP.");
    }

    private static void CheckMarquee(MainWindow window, PageCanvas canvas, PageDocument page, PageDocument other, string directory)
    {
        var doc = window.Document; var a = page.Texts[0]; var b = page.Texts[1]; var c = page.Texts[2];
        Point At(double x, double y) => canvas.TranslatePoint(canvas.PageToScreen(new Point(x, y)), window)!.Value;
        void Start(double x, double y, RawInputModifiers modifiers = RawInputModifiers.None)
        { var p = At(x, y); window.MouseMove(p); window.MouseDown(p, MouseButton.Left, modifiers); Dispatcher.UIThread.RunJobs(); }
        void Move(double x, double y, RawInputModifiers modifiers = RawInputModifiers.None)
        { window.MouseMove(At(x, y), modifiers); Dispatcher.UIThread.RunJobs(); }
        void Release(double x, double y, RawInputModifiers modifiers = RawInputModifiers.None)
        { window.MouseUp(At(x, y), MouseButton.Left, modifiers); Dispatcher.UIThread.RunJobs(); }
        void Selected(params Guid[] ids) => Check(doc.SelectedTexts.Select(t => t.Id).ToHashSet().SetEquals(ids), "Marquee selected unexpected lettering.");
        var snapshot = doc.CaptureSnapshot(); var revision = doc.Revision; var undo = doc.CanUndo;
        Start(40, 30); Move(800, 300);
        Check(canvas.IsEditingSelection && doc.SelectedTextId is null && doc.Pages == snapshot.Pages, "Marquee preview changed document or published early.");
        using (var frame = window.CaptureRenderedFrame()!) frame.Save(Path.Combine(directory, "marquee-preview.png"), PngBitmapEncoderOptions.Default);
        Release(800, 300); Selected(a.Id, b.Id);
        Check(!canvas.IsEditingSelection && doc.Revision == revision && doc.CanUndo == undo && doc.Pages == snapshot.Pages,
            "Marquee left a gesture/history edit or changed content.");
        Start(800, 300); Move(40, 30); Release(40, 30); Selected(a.Id, b.Id);
        doc.SelectText(c.Id); Start(40, 30, RawInputModifiers.Control); Move(800, 300, RawInputModifiers.Control); Release(800, 300, RawInputModifiers.Control);
        Selected(a.Id, b.Id, c.Id);
        Check(ReferenceEquals(window.InputHitTest(At(850, 410)), canvas), "Empty drag fixture did not target the Canvas.");
        Start(850, 410); Move(860, 420); Release(860, 420); Selected();
        // A partial overlap is enough; dragging need not contain the full lettering frame.
        Start(40, 100); Move(80, 140); Release(80, 140); Selected(a.Id);
        Start(-30, 20); Move(370, 300); Release(370, 300); Selected(a.Id);
        Check(ReferenceEquals(window.InputHitTest(At(850, 760)), canvas), "Empty click fixture did not target the Canvas.");
        Start(850, 760); Release(850, 760); Selected();
        doc.SelectText(c.Id);
        // Click exposed artwork below the floating tools and the selected frame.
        Check(ReferenceEquals(window.InputHitTest(At(850, 760)), canvas), "Marquee fixture did not target the Canvas.");
        Start(850, 760, RawInputModifiers.Control); Release(850, 760, RawInputModifiers.Control); Selected(c.Id);
        Start(40, 30); Move(800, 300);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null); window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
        Release(800, 300); Selected(c.Id); Check(!canvas.IsEditingSelection, "Escape did not cancel marquee.");
        Start(40, 30); Move(800, 300); canvas.EndInteraction(); Release(800, 300); Selected(c.Id);
        Start(40, 30); Move(800, 300); canvas.AddMode = true; canvas.AddMode = false; Release(800, 300); Selected(c.Id);
        Start(40, 30); Move(800, 300); doc.SelectPage(other.Id); Release(800, 300);
        Check(!doc.SelectedTexts.Any() && !canvas.IsEditingSelection, "Page switch published a marquee into another page.");
        doc.SelectPage(page.Id); canvas.FitPage(); canvas.ZoomAt(new Point(canvas.Bounds.Width / 2, canvas.Bounds.Height / 2), 1.2);
        Start(40, 30); Move(800, 300); Release(800, 300); Selected(a.Id, b.Id);
        canvas.FitPage();
        var beforePan = canvas.PageToScreen(new Point(0, 0));
        canvas.PanMode = true; Start(400, 400); Move(450, 430); Release(450, 430); canvas.PanMode = false;
        Check(canvas.PageToScreen(new Point()) != beforePan, "Marquee replaced hand-tool panning."); Selected(a.Id, b.Id);
        canvas.FitPage();
        Check(doc.Pages == snapshot.Pages && doc.Revision == revision && doc.CanUndo == undo, "Selection/pan checks changed saved content/history.");
        doc.SelectText(null);
        Console.WriteLine("PASS: live drag marquee, reverse/partial/empty/Control-add selection, Escape/capture/page cancellation, zoom/pan coordinates and unchanged content/history.");
    }
}

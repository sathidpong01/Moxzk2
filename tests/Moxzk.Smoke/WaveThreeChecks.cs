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
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class WaveThreeChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }

    private static PageDocument Page(int width, int height)
    {
        using var image = new SKBitmap(width, height);
        image.Erase(SKColors.White);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return new(Guid.NewGuid(), $"{width}.png", png.ToArray(), width, height, []);
    }

    private static void Overflow(PageDocument page, TextObject text, string directory)
    {
        var tight = text with { Text = "H\nH", Height = 16, FontSize = 50, Color = 0xFF000000, OutlineWidth = 4, OutlineColor = 0xFFFF0000 };
        Check(TextFitting.Overflows(tight), "Overflow fixture fits.");
        using var bitmap = new Bitmap(new MemoryStream(page.Artwork.ToArray()));
        using var rendered = PageExport.Render(page with { Texts = [tight], Regions = [] }, bitmap);
        var path = Path.Combine(directory, "overflow.png");
        rendered.Save(path, PngBitmapEncoderOptions.Default);
        using var pixels = SKBitmap.Decode(path);
        var fills = 0;
        var outlines = 0;
        for (var y = (int)(tight.Y + tight.Height + 40); y < tight.Y + 130; y++)
        for (var x = (int)tight.X; x < tight.X + tight.Width; x++)
        {
            var color = pixels.GetPixel(x, y);
            if (color.Green > 30 || color.Blue > 30) continue;
            if (color.Red < 30) fills++;
            if (color.Red > 220) outlines++;
        }
        Check(outlines > 50 && fills > 50, $"Missing fill or outline beyond the frame ({fills}, {outlines}).");
    }

    public static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var a = new TextObject(Guid.NewGuid(), 230, 310, 240, 150, Text: "ทดสอบ", FontSize: 34,
            OutlineWidth: 2, Bold: true, Italic: true, LineSpacing: 135, Color: 0xFF123456);
        var b = new TextObject(Guid.NewGuid(), 500, 500, 200, 150, Text: "สอง") { Angle = -15 };
        var c = b with { Id = Guid.NewGuid(), X = 70, Text = "สาม" };
        var r = new SourceRegion(Guid.NewGuid(), 220, 300, 260, 180, "original", a.Id);
        var s = new SourceRegion(Guid.NewGuid(), 500, 500, 200, 150, "next");
        var page = Page(700, 800) with { Texts = [a,b,c], Regions = [r,s] };
        page = page.Accept(a.Id, "before editing");
        var small = Page(180, 120);
        Overflow(page, a, directory);
        var window = new MainWindow { Width = 1280, Height = 820 };
        var doc = window.Document;
        T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
        void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.Control)
        {
            window.KeyPress(key, modifiers, PhysicalKey.None, null);
            window.KeyRelease(key, modifiers, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
        }
        void Click(string name)
        {
            var button = Find<Button>(name);
            Check(button.IsEffectivelyEnabled, name + " was disabled.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        void Capture(string name)
        {
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        try
        {
            window.Show();
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page)), UiPump.Wait(ImageImport.DecodeAsync(small))]);
            var canvas = Find<PageCanvas>("Canvas");
            doc.SelectPage(page.Id);
            doc.SelectText(a.Id);
            Dispatcher.UIThread.RunJobs();
            canvas.FitPage();
            canvas.Focus();
            Point Screen(Point point) => canvas.TranslatePoint(point, window)!.Value;
            Point At(double x, double y) => Screen(canvas.PageToScreen(new Point(x,y)));
            void Rotate(double angle, bool snap = false, bool cancel = false)
            {
                var revision = doc.Revision;
                var center = At(a.X + a.Width / 2, a.Y + a.Height / 2);
                var radius = a.Height * canvas.Scale / 2 + 24;
                var start = center - new Vector(0, radius);
                var radians = angle * Math.PI / 180;
                var end = center + new Vector(Math.Sin(radians), -Math.Cos(radians)) * radius;
                var keys = snap ? RawInputModifiers.Shift : RawInputModifiers.None;
                window.MouseMove(start);
                window.MouseDown(start, MouseButton.Left);
                window.MouseMove(end, RawInputModifiers.LeftMouseButton | keys);
                Dispatcher.UIThread.RunJobs();
                var expected = snap ? Math.Round(angle / 15) * 15 : angle;
                var preview = Find<Slider>("AngleSlider").Value;
                Check(canvas.IsTransformingLettering && doc.Revision == revision && Math.Abs(preview - expected) < .5 &&
                    Find<NumericUpDown>("AngleInput").Value == (decimal)preview, $"Bad rotation preview {preview} for {angle}.");
                if (cancel) Press(Key.Escape, RawInputModifiers.None);
                window.MouseUp(end, MouseButton.Left, keys);
                Dispatcher.UIThread.RunJobs();
                if (cancel)
                    Check(doc.Revision == revision && doc.SelectedText == a && Find<Slider>("AngleSlider").Value == 0, "Esc committed rotation.");
                else
                {
                    Check(doc.SelectedText == a with { Angle = preview } && doc.Revision == revision + 1, "Rotation changed geometry or history.");
                    doc.Undo(); Check(doc.SelectedText == a, "Rotation was not one Undo.");
                    doc.Redo(); Check(doc.SelectedText?.Angle == preview, "Rotation Redo failed.");
                    doc.Undo();
                }
            }
            Capture("rotation-handle");
            Rotate(37);
            Rotate(-38, snap: true);
            Rotate(63, cancel: true);

            canvas.Focus();
            var rev = doc.Revision;
            Press(Key.C);
            Check(doc.Revision == rev, "Copy mutated the document.");
            Press(Key.D);
            Check(doc.SelectedText is { } copy && copy.Id != a.Id && copy.Source == r.Source && doc.SelectedTranslationChanged && copy.X == a.X + 12 &&
                doc.SelectedPage!.Regions.SequenceEqual(page.Regions), "Linked duplicate lost source or damaged link.");
            Press(Key.Z); Check(doc.SelectedPage == page, "Undo duplicate failed.");
            Press(Key.Y); Check(doc.SelectedPage!.Texts.Length == 4, "Redo duplicate failed.");
            Press(Key.Z);
            doc.SelectTexts([b.Id,c.Id]);
            canvas.Focus(); Press(Key.X);
            Check(doc.SelectedPage!.Texts.SequenceEqual([a]), "Group cut failed.");
            doc.Undo(); Check(doc.SelectedPage == page && doc.HasMultipleTexts, "Group cut Undo failed.");
            doc.Redo(); Check(doc.SelectedPage!.Texts.Length == 1, "Group cut Redo failed.");
            doc.Undo(); canvas.Focus(); Press(Key.V);
            Check(doc.SelectedTexts.Count() == 2 && doc.SelectedTexts.First().X == 500 && doc.SelectedTexts.Last().X == 82, "Same-page paste failed to clamp.");
            doc.Undo();
            doc.SelectPage(small.Id); canvas.Focus(); Press(Key.V);
            var pasted = doc.SelectedPage!;
            Check(pasted.Texts.Length == 2 && pasted.Texts.All(t => t.X == 0 && t.Y == 0 && t.Width == 180 && t.Height == 120),
                "Cross-page paste escaped smaller artwork.");
            doc.Undo(); Check(doc.SelectedPage == small, "Cross-page Undo failed.");
            doc.Redo(); Check(doc.SelectedPage == pasted && doc.HasMultipleTexts, "Cross-page Redo failed.");
            doc.SelectPage(page.Id);
            doc.SelectText(a.Id);
            var style = Find<Button>("ApplyAllButton");
            UiPump.Reveal(style);
            style.Flyout!.ShowAt(style);
            Dispatcher.UIThread.RunJobs();
            Check(Find<Button>("CopyStyleButton").IsEffectivelyVisible, "Style menu did not open.");
            Click("CopyStyleButton");
            doc.SelectTexts([b.Id,c.Id]);
            Check(Find<Button>("ApplyAllButton").IsEnabled && !Find<Button>("ApplyStylePageButton").IsEnabled, "Group style scope unsafe.");
            style.Flyout.ShowAt(style);
            Dispatcher.UIThread.RunJobs();
            Check(Find<Button>("PasteStyleButton").IsEffectivelyVisible, "Paste style unavailable for group.");
            Click("PasteStyleButton");
            Check(doc.SelectedTexts.SequenceEqual(new[] { b,c }.Select(TypographyChange.From(a).Apply)) &&
                doc.SelectedPage!.Texts[0] == a && doc.Pages[1] == pasted, "Paste style overwrote geometry, text or another page.");
            doc.Undo(); Check(doc.SelectedPage == page, "Paste style Undo failed.");
            doc.Redo(); Check(doc.SelectedTexts.All(t => t.Bold), "Paste style Redo failed.");
            doc.Undo();
            doc.SelectText(b.Id);
            UiPump.Reveal(Find<TextBox>("TranslationText"));
            Check(Find<TextBox>("TranslationText").Focus(), "Editor could not take focus.");
            Press(Key.D); Check(doc.SelectedPage == page, "Frame shortcuts intercepted text editing.");

            canvas.RegionMode = true;
            doc.SelectRegion(r.Id);
            canvas.Focus(); canvas.FitPage(); Dispatcher.UIThread.RunJobs();
            var regionPoint = At(550,550);
            window.MouseDown(regionPoint, MouseButton.Left, RawInputModifiers.Control);
            window.MouseUp(regionPoint, MouseButton.Left, RawInputModifiers.Control);
            Dispatcher.UIThread.RunJobs();
            Check(doc.SelectedRegions.Count() == 2 && doc.CaptureCleanTarget() is null, "Region group activated single-target command.");
            Press(Key.D);
            Check(doc.SelectedPage!.Regions.Length == 4 && doc.SelectedRegions.All(x => x.TextId == null), "Region duplicate reused links.");
            doc.Undo(); Check(doc.SelectedPage == page, "Region duplicate Undo failed.");
            doc.SelectRegions([r.Id,s.Id]);
            Click("LayersTab");
            var list = Find<ListBox>("ObjectPicker");
            Check(list.SelectedItems!.Count == 2 && list.Focus(), "Layer region selection was not synchronized.");
            Press(Key.X);
            Check(doc.SelectedPage!.Regions.IsEmpty && doc.SelectedPage.Texts[0].Source == r.Source, "Cut removed linked lettering.");
            doc.Undo(); Check(doc.SelectedPage == page && doc.HasRegionGroup, "Undo did not restore source group.");
            doc.SelectPage(small.Id); canvas.Focus(); Press(Key.V);
            Check(doc.SelectedRegions.Count() == 2 && doc.SelectedRegions.All(x => x.TextId == null && x.Width == 180 && x.Height == 120),
                "Source paste failed.");
            doc.Undo(); Check(doc.SelectedPage == pasted, "Source paste Undo failed.");
            doc.Redo();
            var project = Path.Combine(directory, "clipboard.mzk");
            UiPump.Wait(ProjectFile.SaveAsync(project, doc.CaptureSnapshot()));
            Check(UiPump.Wait(ProjectFile.LoadAsync(project)).Pages[1].Regions.Length == 2, "Copied frames failed to reopen.");

            doc.SelectPage(page.Id); canvas.Focus();
            Press(Key.D1);
            Check(canvas.Scale == 1, "Ctrl+1 failed.");
            var anchor = new Point(canvas.Bounds.Width/2, canvas.Bounds.Height/2);
            var before = canvas.ScreenToPage(anchor);
            Press(Key.Add);
            Check(canvas.Scale > 1 && ((Vector)(canvas.ScreenToPage(anchor) - before)).Length < .01, "Zoom moved center.");
            Press(Key.Subtract); Check(Math.Abs(canvas.Scale - 1) < .001, "Keypad zoom out failed.");
            Press(Key.OemPlus); Check(canvas.Scale > 1, "Ctrl++ failed.");
            Press(Key.OemMinus); Check(Math.Abs(canvas.Scale - 1) < .001, "Ctrl+- failed.");
            canvas.FitPage(); Click("ActualSizeButton"); Check(canvas.Scale == 1, "100% button failed.");
            foreach (var tool in new[] { PaintTool.Brush, PaintTool.Eraser, PaintTool.Restore, PaintTool.RestoreAll })
            {
                canvas.SetPaintTool(tool); canvas.Focus();
                var size = canvas.PaintSize;
                Press(Key.OemCloseBrackets, RawInputModifiers.None);
                Check(canvas.PaintSize > size && Find<NumericUpDown>("PaintSizeInput").Value == (decimal)canvas.PaintSize, "Brush did not grow.");
                var grown = canvas.PaintSize;
                Press(Key.OemOpenBrackets, RawInputModifiers.None);
                Check(canvas.PaintSize < grown, "Brush did not shrink.");
            }
            Find<NumericUpDown>("PaintSizeInput").Value = 512;
            Press(Key.OemCloseBrackets, RawInputModifiers.None); Check(canvas.PaintSize == 512, "Brush exceeded maximum.");
            Find<NumericUpDown>("PaintSizeInput").Value = 1;
            Press(Key.OemOpenBrackets, RawInputModifiers.None); Check(canvas.PaintSize == 1, "Brush exceeded minimum.");
            canvas.SetPaintTool(PaintTool.None);
            doc.SelectRegion(r.Id);
            UiPump.Wait(window.OpenCleanAsync());
            var mask = Find<CleanMaskCanvas>("CleanMask");
            Check(mask.IsEffectivelyVisible && mask.Focus(), "Clean prompt did not open.");
            rev = doc.Revision;
            var at = mask.TranslatePoint(new Point(mask.Bounds.Width / 2, mask.Bounds.Height / 2), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseMove(at + new Vector(18, 0), RawInputModifiers.LeftMouseButton);
            window.MouseMove(at + new Vector(35, 0), RawInputModifiers.LeftMouseButton);
            window.MouseUp(at + new Vector(35, 0), MouseButton.Left);
            var stroke = mask.CaptureMask();
            Check(mask.HasMask && mask.CanUndo, "Stroke missing.");
            Press(Key.Z); Check(!mask.HasMask && !mask.CanUndo && mask.CanRedo, "Undo split a stroke.");
            Press(Key.Y); Check(mask.CaptureMask().SequenceEqual(stroke), "Redo did not restore exact pixels.");
            Click("CleanClearButton"); Click("CleanUndoButton"); Check(mask.HasMask, "Clear not undoable.");
            Click("CleanRedoButton"); Check(!mask.HasMask, "Clear not redoable.");
            Press(Key.Space, RawInputModifiers.None);
            Press(Key.Delete, RawInputModifiers.None);
            Press(Key.Z); Check(mask.HasMask, "Keyboard eraser Undo failed.");
            Click("CleanClearButton"); Check(!mask.CanRedo, "Branching did not invalidate Redo.");
            var suggestion = new byte[stroke.Length];
            suggestion[0] = 255;
            Check(mask.AddMask(suggestion) && !mask.AddMask(suggestion), "No-op mask suggestion changed history.");
            Press(Key.Z); Check(!mask.HasMask, "Suggested mask was not one Undo.");
            Press(Key.Y); Check(mask.CaptureMask().SequenceEqual(suggestion), "Suggested mask Redo changed pixels.");
            Capture("clean-mask-history");
            for (var i = 0; i < 36; i++) Press(i % 2 == 0 ? Key.Space : Key.Delete, RawInputModifiers.None);
            var steps = 0;
            while (mask.CanUndo && steps < 40) { mask.Undo(); steps++; }
            Check(steps == 30 && doc.Revision == rev, "Mask history escaped its limit or touched project history.");
            Press(Key.Escape, RawInputModifiers.None);
            Check(!mask.CanUndo && !mask.CanRedo, "Mask history leaked to another crop.");
            doc.LoadProject([page]);
            Check(!doc.PasteFrames(false) && !doc.HasCopiedStyle, "Clipboard leaked across projects.");
            Console.WriteLine("PASS: Wave 3 overflow pixels, frame/region clipboard, style, rotation, zoom, paint and isolated mask history.");
        }
        finally
        {
            doc.MarkSaved(doc.CaptureSnapshot());
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }
}

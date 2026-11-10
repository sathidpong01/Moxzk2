using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class MovementChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    public static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        using var image = new SKBitmap(900, 1200); image.Erase(SKColors.White);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        var a = new TextObject(Guid.NewGuid(), 70, 80, 280, 180, Text: "น้ำไทย One", FontSize: 26, OutlineWidth: 2);
        var b = a with { Id = Guid.NewGuid(), X = 480, Y = 100, Text = "Two", Italic = true, Underline = true };
        var c = a with { Id = Guid.NewGuid(), Y = 500, Text = "Three" };
        var page = new PageDocument(Guid.NewGuid(), "01.png", png.ToArray(), 900, 1200, [a, b, c])
        { Regions = [new(Guid.NewGuid(), 60, 70, 290, 200, "Source", a.Id)] };
        var other = page with { Id = Guid.NewGuid(), Name = "02.png", Texts = [], Regions = [] };
        var doc = new EditorDocument(); doc.LoadProject([page, other]); doc.SelectText(a.Id);
        var translation = doc.CaptureTranslationTarget()!; var ocr = doc.CaptureOcrTarget()!; var clean = doc.CaptureCleanTarget()!;
        doc.SelectTexts([a.Id, b.Id]);
        try { doc.TranslateSelectedTexts(double.NaN, 0); throw new InvalidOperationException("Nonfinite movement accepted."); }
        catch (ArgumentOutOfRangeException) { }
        Check(!doc.IsDirty && !doc.CanUndo, "Rejected movement changed the project.");
        doc.TranslateSelectedTexts(10000, -10000);
        Check(doc.Pages[0].Texts.SequenceEqual(new[] { a with { X = 210, Y = 0 }, b with { X = 620, Y = 20 }, c }) &&
            doc.Pages[0].Regions == page.Regions && doc.Pages[0].Patches == page.Patches && doc.Pages[1] == other &&
            PageTranslation.SourceStamp(page) == PageTranslation.SourceStamp(doc.Pages[0]) &&
            doc.IsCurrentTranslationTarget(translation) && doc.IsCurrentOcrTarget(ocr) && doc.IsCurrentCleanTarget(clean),
            "Group edge clamping lost spacing, styles, source links or processing ownership.");
        var revision = doc.Revision; doc.TranslateSelectedTexts(1000, -1000);
        Check(doc.Revision == revision, "Blocked movement created a history edit.");
        doc.Undo(); Check(doc.Pages[0] == page && !doc.CanUndo && !doc.IsDirty && doc.HasMultipleTexts, "Movement Undo was not atomic.");
        doc.Redo(); Check(doc.Pages[0].Texts[0].X == 210 && doc.HasMultipleTexts, "Movement Redo lost targets.");
        doc.Undo(); doc.SelectRegion(page.Regions[0].Id); doc.TranslateSelectedTexts(5, 5);
        Check(doc.Pages[0] == page, "Source selection moved linked lettering.");

        var window = new MainWindow { Width = 1100, Height = 650 };
        try
        {
            window.Show(); window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page)), UiPump.Wait(ImageImport.DecodeAsync(other))]);
            doc = window.Document; doc.SelectPage(page.Id);
            var canvas = window.FindControl<PageCanvas>("Canvas")!; Dispatcher.UIThread.RunJobs();
            doc.SelectTexts([a.Id, b.Id]);
            Point At(double x, double y) => canvas.TranslatePoint(canvas.PageToScreen(new Point(x, y)), window)!.Value;
            void Start()
            {
                // Separate scripted drags from native double-click-to-edit recognition.
                var reset = At(400, 400); window.MouseDown(reset, MouseButton.Right); window.MouseUp(reset, MouseButton.Right);
                var p = At(200, 150); window.MouseMove(p); window.MouseDown(p, MouseButton.Left); Dispatcher.UIThread.RunJobs();
                Check(canvas.IsEditingSelection && doc.HasMultipleTexts, "Group drag did not start with the original selection.");
            }
            void Move(double x, double y) { window.MouseMove(At(x, y)); Dispatcher.UIThread.RunJobs(); }
            void Release(double x, double y) { window.MouseUp(At(x, y), MouseButton.Left); Dispatcher.UIThread.RunJobs(); }
            void Press(Key key, RawInputModifiers mods = RawInputModifiers.None)
            { window.KeyPress(key, mods, PhysicalKey.None, null); window.KeyRelease(key, mods, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs(); }
            var original = doc.Pages[0]; revision = doc.Revision;
            Start(); Move(230, 190);
            Check(canvas.IsEditingSelection && doc.HasMultipleTexts && doc.Pages[0] == original && doc.Revision == revision,
                "Group preview changed content or collapsed selection.");
            using (var frame = window.CaptureRenderedFrame()!) frame.Save(Path.Combine(directory, "group-move-preview.png"), PngBitmapEncoderOptions.Default);
            Release(230, 190);
            Check(!canvas.IsEditingSelection && doc.HasMultipleTexts && Math.Abs(doc.Pages[0].Texts[0].X - 100) < .001 &&
                Math.Abs(doc.Pages[0].Texts[1].X - 510) < .001 && Math.Abs(doc.Pages[0].Texts[0].Y - 120) < .001,
                "Pointer release failed to move the whole group in source coordinates.");
            var moved = doc.Pages[0]; doc.Undo(); Check(doc.Pages[0] == original && doc.HasMultipleTexts, "Pointer move needs multiple Undos.");
            doc.Redo(); Check(doc.Pages[0] == moved && doc.HasMultipleTexts, "Pointer Redo failed."); doc.Undo();
            Start(); Move(230, 190); window.MouseDown(At(230, 190), MouseButton.Right, RawInputModifiers.LeftMouseButton);
            window.MouseMove(At(250, 200), RawInputModifiers.LeftMouseButton | RawInputModifiers.RightMouseButton);
            window.MouseUp(At(250, 200), MouseButton.Right, RawInputModifiers.LeftMouseButton); Release(250, 200);
            Check(Math.Abs(doc.Pages[0].Texts[0].X - a.X - 50) < .001 && Math.Abs(doc.Pages[0].Texts[1].Y - b.Y - 50) < .001,
                "A secondary mouse button interrupted or rebased the left-button group drag."); doc.Undo();
            Start(); Move(230, 190); Press(Key.Escape); Release(230, 190);
            Check(doc.Pages[0] == original && doc.HasMultipleTexts && !canvas.IsEditingSelection, "Escape committed/collapsed a group move.");
            Start(); Move(230, 190); canvas.EndInteraction(); Release(230, 190);
            Check(doc.Pages[0] == original && doc.HasMultipleTexts, "Capture cancellation published a preview.");
            Start(); Move(230, 190); canvas.PanMode = true; canvas.PanMode = false; Release(230, 190);
            Check(doc.Pages[0] == original && doc.HasMultipleTexts, "Mode change committed the preview.");
            Start(); Move(230, 190); doc.SelectPage(other.Id); Release(230, 190);
            Check(doc.Pages[0] == original && doc.SelectedPageId == other.Id && !canvas.IsEditingSelection, "Move leaked to another page.");
            doc.SelectPage(page.Id); doc.SelectTexts([a.Id, b.Id]);
            Start(); Move(230, 190); doc.UpdateTypography(new(Bold: true)); Release(230, 190);
            Check(!canvas.IsEditingSelection && doc.SelectedTexts.All(t => t.Bold && t.Y == (t.Id == a.Id ? a.Y : b.Y)),
                "A changed page accepted the old preview or lost the intervening edit."); doc.Undo();
            Start(); Move(1000, -1000); Move(200, 150); Release(200, 150);
            Check(doc.Pages[0] == original && doc.HasMultipleTexts, "Returning to the start left positional drift or collapsed the dragged group.");
            doc.SelectTexts([a.Id, b.Id]); canvas.ZoomAt(canvas.PageToScreen(new Point(200, 150)), 1.3);
            Start(); Move(225, 180); Release(225, 180);
            Check(Math.Abs(doc.Pages[0].Texts[1].X - b.X - 25) < .001 && Math.Abs(doc.Pages[0].Texts[0].Y - a.Y - 30) < .001,
                "Zoomed movement used screen instead of source pixels."); doc.Undo(); canvas.FitPage();
            canvas.Focus(); Press(Key.Right); Press(Key.Down, RawInputModifiers.Shift);
            Check(doc.SelectedTexts.All(t => t.X == (t.Id == a.Id ? a.X : b.X) + 1 && t.Y == (t.Id == a.Id ? a.Y : b.Y) + 10),
                "Canvas arrows failed to move the group by 1/10 pixels.");
            doc.Undo(); doc.Undo(); Check(doc.Pages[0] == original && doc.HasMultipleTexts, "Nudge Undo lost original geometry/selection.");
            window.FindControl<ListBox>("PageList")!.Focus(); Press(Key.Right);
            Check(doc.Pages[0] == original, "Page-list key moved lettering.");
            doc.SelectText(a.Id); var editor = window.FindControl<TextBox>("TranslationText")!; editor.Focus(); Press(Key.Left);
            Check(doc.Pages[0] == original, "Text-editor caret key moved lettering.");
            canvas.Focus(); Press(Key.Right); Check(doc.SelectedText!.X == a.X + 1, "Single lettering nudge failed."); doc.Undo();
            doc.SelectTexts([a.Id, b.Id]); Start(); Release(200, 150);
            Check(!doc.HasMultipleTexts && doc.SelectedTextId == a.Id && doc.Pages[0] == original, "Click without dragging did not restore single-frame editing.");
            doc.SelectTexts([a.Id, b.Id]); doc.TranslateSelectedTexts(20, 30);
            var path = Path.Combine(directory, "moved.moxzk"); Check(UiPump.Wait(window.SaveProjectToAsync(path)), "Moved project save failed.");
            var loaded = UiPump.Wait(ProjectFile.LoadAsync(path));
            Check(loaded.Pages[0].Texts.SequenceEqual(doc.Pages[0].Texts) && loaded.Pages[0].Regions.SequenceEqual(page.Regions), "Move save/open changed geometry or crop links.");
            using var artwork = new Bitmap(new MemoryStream(page.Artwork.ToArray()));
            UiPump.Wait(PageExport.PngAsync(Path.Combine(directory, "moved.png"), doc.Pages[0], artwork));
        }
        finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
        Console.WriteLine("PASS: group move preview/commit/cancel, stable page/selection ownership, shared edge clamping, zoomed pointer/keyboard movement, atomic Undo/Redo and project/export.");
    }
}

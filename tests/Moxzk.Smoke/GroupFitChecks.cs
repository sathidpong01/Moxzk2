using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class GroupFitChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    public static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        using var image = new SKBitmap(900, 1200); image.Erase(SKColors.White);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        var a = new TextObject(Guid.NewGuid(), 60, 80, 160, 110,
            Text: "กว่าจะพาคุณมาถึงที่นี่ได้ ลำบากเอาเรื่องเหมือนกันนะ", FontSize: 64, OutlineWidth: 2);
        var b = a with { Id = Guid.NewGuid(), X = 350, Width = 180, Height = 70, Text = "Quite a struggle getting you all the way here.",
            FontFamily = "Arial", FontSize = 48, Bold = true, Italic = true, Underline = true, OutlineWidth = 3 };
        var small = a with { Id = Guid.NewGuid(), Y = 300, FontSize = 9, Text = "น้ำ" };
        var tiny = a with { Id = Guid.NewGuid(), X = 600, Y = 300, Width = 5, Height = 5 };
        var unselected = a with { Id = Guid.NewGuid(), Y = 600, Text = "Unselected", FontSize = 20 };
        var page = new PageDocument(Guid.NewGuid(), "group-fit.png", png.ToArray(), 900, 1200, [a, b, small, tiny, unselected])
        { Regions = [new(Guid.NewGuid(), 50, 70, 180, 140, "Original source", a.Id)] };
        var other = page with { Id = Guid.NewGuid(), Name = "other.png", Texts = [], Regions = [] };
        var doc = new EditorDocument(); doc.LoadProject([page, other]); doc.SelectTexts([a.Id, b.Id]);
        try { doc.UpdateSelectedFontSizes(new Dictionary<Guid, double> { [a.Id] = 20, [b.Id] = double.NaN }); throw new InvalidOperationException("Invalid fit accepted."); }
        catch (ArgumentOutOfRangeException) { }
        try { doc.UpdateSelectedFontSizes(new Dictionary<Guid, double> { [unselected.Id] = 15 }); throw new InvalidOperationException("Unselected fit accepted."); }
        catch (ArgumentException) { }
        Check(doc.Pages[0] == page && doc.Revision == 0 && !doc.CanUndo, "Rejected prepared sizes partially changed the page.");
        var window = new MainWindow { Width = 1100, Height = 650 };
        try
        {
            window.Show(); window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page)), UiPump.Wait(ImageImport.DecodeAsync(other))]);
            doc = window.Document; doc.SelectPage(page.Id); doc.SelectText(a.Id);
            var translation = doc.CaptureTranslationTarget()!; var ocr = doc.CaptureOcrTarget()!; var clean = doc.CaptureCleanTarget()!;
            doc.SelectTexts([a.Id, b.Id, small.Id, tiny.Id]); doc.MarkSaved(doc.CaptureSnapshot());
            var original = doc.Pages[0]; var revision = doc.Revision;
            void ClickFit(string name, bool keyboard = false)
            {
                var button = window.FindControl<Button>(name)!;
                UiPump.Reveal(button);
                Check(button.IsEffectivelyEnabled && ToolTip.GetTip(button)!.ToString()!.Contains("selected"), "Group Fit control is unavailable or mislabeled.");
                button.Focus();
                if (keyboard) { window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.None, null); window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.None, null); }
                else
                {
                    var p = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
                    window.MouseMove(p); window.MouseDown(p, MouseButton.Left); window.MouseUp(p, MouseButton.Left);
                }
                Dispatcher.UIThread.RunJobs(); UiPump.Until(() => button.IsEnabled);
            }
            ClickFit("FitTextButton");
            var fitted = doc.Pages[0];
            Check(!TextFitting.Overflows(fitted.Texts[0]) && !TextFitting.Overflows(fitted.Texts[1]) &&
                fitted.Texts[0].FontSize is >= 12 and < 64 && fitted.Texts[1].FontSize is >= 12 and < 48 &&
                fitted.Texts[0].FontSize != fitted.Texts[1].FontSize,
                $"Group Fit did not calculate independent readable sizes: {fitted.Texts[0].FontSize}/{fitted.Texts[1].FontSize}; {window.FindControl<TextBlock>("StatusText")!.Text}; {window.FindControl<TextBlock>("ImportErrors")!.Text}");
            Check(fitted.Texts.SequenceEqual(new[] { a with { FontSize = fitted.Texts[0].FontSize }, b with { FontSize = fitted.Texts[1].FontSize }, small, tiny, unselected }) &&
                fitted.Regions == page.Regions && fitted.Patches == page.Patches && doc.Pages[1] == other &&
                doc.IsCurrentTranslationTarget(translation) && doc.IsCurrentOcrTarget(ocr) && doc.IsCurrentCleanTarget(clean),
                "Group Fit changed geometry/content/styles/source links or processing targets.");
            Check(doc.SelectedTexts.Count() == 4 && doc.Revision == revision + 1 && window.FindControl<TextBlock>("StatusText")!.Text!.Contains("ยังไม่พอดี 1"),
                "Partial Fit lost selection, atomic revision or unresolved-frame count.");
            using (var frame = window.CaptureRenderedFrame()!) frame.Save(Path.Combine(directory, "partial-group-fit.png"), PngBitmapEncoderOptions.Default);
            doc.Undo(); Check(doc.Pages[0] == original && !doc.IsDirty && doc.SelectedTexts.Count() == 4, "Fit was not one Undo with original individual sizes/selection.");
            doc.Redo(); Check(doc.Pages[0] == fitted && doc.SelectedTexts.Count() == 4, "Fit Redo lost values or selection.");
            revision = doc.Revision; ClickFit("FloatingFitTextButton", true);
            Check(doc.Revision == revision && doc.Pages[0] == fitted, "Repeated partial/no-op Fit created history or changed the failed frame.");
            doc.Undo(); ClickFit("FloatingFitTextButton"); Check(doc.Pages[0].Texts.SequenceEqual(fitted.Texts), "Floating Fit used a different target set.");
            var project = Path.Combine(directory, "group-fit.moxzk"); Check(UiPump.Wait(window.SaveProjectToAsync(project)), "Partial fitted project save failed.");
            var loaded = UiPump.Wait(ProjectFile.LoadAsync(project));
            Check(loaded.Pages[0].Texts.SequenceEqual(fitted.Texts) && loaded.Pages[0].Regions.SequenceEqual(page.Regions), "Save/open lost partial results or unfinished lettering.");
            using var artwork = new Bitmap(new MemoryStream(page.Artwork.ToArray()));
            var output = Path.Combine(directory, "fitted.png"); File.WriteAllBytes(output, [1, 2, 3]);
            try { UiPump.Wait(PageExport.PngAsync(output, doc.Pages[0], artwork)); throw new InvalidOperationException("Unresolved overflow exported."); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("ล้นกรอบ")) { }
            Check(File.ReadAllBytes(output).SequenceEqual(new byte[] { 1, 2, 3 }), "Overflow rejection replaced the export.");
            doc.SelectText(tiny.Id); doc.UpdateText(tiny with { Text = "" });
            UiPump.Wait(PageExport.PngAsync(output, doc.Pages[0], artwork));
            var zipPath = Path.Combine(directory, "fitted.zip");
            UiPump.Wait(PageExport.ZipAsync(zipPath, [doc.Pages[0]], new Dictionary<Guid, Bitmap> { [page.Id] = artwork }));
            using (var zip = ZipFile.OpenRead(zipPath)) using (var entry = zip.Entries[0].Open()) using (var bytes = new MemoryStream())
            { entry.CopyTo(bytes); Check(bytes.ToArray().SequenceEqual(File.ReadAllBytes(output)), "Fitted PNG/ZIP rendering differed."); }

            var many = page with { Texts = [.. Enumerable.Range(0, 256).Select(_ => a with { Id = Guid.NewGuid(), OutlineWidth = 0, Text = a.Text + a.Text })], Regions = [] };
            void Reset() { doc.LoadProject([many, other]); doc.SelectTexts(many.Texts.Select(t => t.Id)); }
            Reset(); var pending = window.FitSelectedAsync();
            Check(!pending.IsCompleted && window.FindControl<Button>("CancelProcessingButton")!.IsEnabled, "Fit did not yield to responsive UI/Stop.");
            window.FindControl<Button>("CancelProcessingButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); UiPump.Wait(pending);
            Check(doc.Pages[0] == many && !doc.CanUndo && !doc.IsDirty, "Stopped Fit published partial results.");
            Reset(); pending = window.FitSelectedAsync(); doc.SelectPage(other.Id); UiPump.Wait(pending);
            Check(doc.Pages[0] == many && doc.SelectedPageId == other.Id && !doc.CanUndo, "Fit leaked across page navigation.");
            Reset(); pending = window.FitSelectedAsync(); doc.UpdateTypography(new(Bold: true)); var edited = doc.Pages[0]; UiPump.Wait(pending);
            Check(doc.Pages[0] == edited && doc.SelectedTexts.All(t => t.FontSize == a.FontSize), "Fit overwrote a newer manual edit.");
            Reset(); pending = window.FitSelectedAsync(); doc.SelectText(many.Texts[0].Id); UiPump.Wait(pending);
            Check(doc.Pages[0] == many && !doc.HasMultipleTexts && !doc.CanUndo, "Fit applied after selection changed.");
            Reset(); pending = window.FitSelectedAsync(); doc.LoadProject([page, other]); UiPump.Wait(pending);
            Check(doc.Pages[0] == page && !doc.CanUndo && !doc.IsDirty, "Fit leaked across document replacement.");
            Reset(); pending = window.FitSelectedAsync(); window.Close(); UiPump.Wait(pending);
            Check(!window.IsVisible && doc.Pages[0] == many && !doc.CanUndo, "Fit survived window shutdown.");
        }
        finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
        Console.WriteLine("PASS: selected-group independent Fit, partial/no-op results, native buttons/keyboard, atomic validation/history, Stop and stale-target cancellation, project and overflow-safe PNG/ZIP.");
    }
}

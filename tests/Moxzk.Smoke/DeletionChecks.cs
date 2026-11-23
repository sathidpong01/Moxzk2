using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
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

internal static class DeletionChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    public static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        using var image = new SKBitmap(900, 1200); image.Erase(SKColors.White);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        using var patchImage = new SKBitmap(20, 20); patchImage.Erase(SKColors.Magenta);
        using var patchPng = patchImage.Encode(SKEncodedImageFormat.Png, 100);
        var a = new TextObject(Guid.NewGuid(), 70, 80, 280, 180, Text: "น้ำไทย One", FontSize: 26, OutlineWidth: 2);
        var b = a with { Id = Guid.NewGuid(), X = 480, Text = "Two", Source = "Standalone", Italic = true, Underline = true };
        var c = a with { Id = Guid.NewGuid(), Y = 500, Text = "Three", Bold = true };
        var page = new PageDocument(Guid.NewGuid(), "01.png", png.ToArray(), 900, 1200, [a, c, b])
        {
            Regions = [new(Guid.NewGuid(), 60, 70, 290, 200, "Source A", a.Id),
                new(Guid.NewGuid(), 60, 490, 290, 200, "Source C", c.Id)],
            Patches = [new(Guid.NewGuid(), 800, 1100, 20, 20, patchPng.ToArray())]
        };
        var other = page with { Id = Guid.NewGuid(), Name = "02.png", Texts = [], Regions = [], Patches = [] };
        var story = new StoryContext("Owner notes", "One → หนึ่ง");
        var doc = new EditorDocument(); doc.LoadProject([page, other], story);
        doc.SelectText(a.Id); var translation = doc.CaptureTranslationTarget()!;
        var ocr = doc.CaptureOcrTarget()!; var clean = doc.CaptureCleanTarget()!;
        doc.SelectText(c.Id); var untouchedTranslation = doc.CaptureTranslationTarget()!;
        doc.SelectTexts([a.Id, b.Id, b.Id, other.Id, Guid.NewGuid()], b.Id);
        doc.DeleteSelection();
        var deleted = doc.Pages[0];
        Check(deleted.Texts.SequenceEqual(new[] { c }) && deleted.Regions[0] == (page.Regions[0] with { TextId = null }) &&
            deleted.Regions[1] == page.Regions[1] && deleted.Patches == page.Patches && deleted.Artwork.Equals(page.Artwork) &&
            doc.Pages[1] == other && doc.Story == story, "Deletion changed unselected content, source, Clean, story or other pages.");
        Check(!doc.HasMultipleTexts && doc.SelectedTextId is null && doc.SelectedRegionId is null && doc.Revision == 1 && doc.IsDirty,
            "Deletion left a stale selection or multiple edits.");
        Check(!doc.TryApplyTranslation(translation, "stale") && doc.IsCurrentTranslationTarget(untouchedTranslation) &&
            doc.IsCurrentOcrTarget(ocr) && doc.IsCurrentCleanTarget(clean), "Deletion resurrected output or invalidated independent processing.");
        var revision = doc.Revision; doc.DeleteSelection();
        Check(doc.Revision == revision, "Empty deletion created history.");
        doc.SelectPage(other.Id); doc.Undo();
        Check(doc.SelectedPageId == page.Id && doc.Pages[0] == page && !doc.CanUndo && !doc.IsDirty &&
            doc.SelectedTexts.Select(t => t.Id).ToHashSet().SetEquals([a.Id, b.Id]) && doc.SelectedTextId == b.Id,
            "Undo did not restore the whole original group, links, order and page.");
        doc.SelectText(null); doc.DeleteText(); Check(doc.CanRedo, "Empty deletion discarded Redo.");
        doc.Redo(); Check(doc.Pages[0] == deleted && !doc.SelectedTexts.Any(), "Redo did not delete the same set.");
        doc.Undo(); doc.SelectText(a.Id); doc.DeleteText();
        Check(doc.Pages[0].Texts.SequenceEqual(new[] { c, b }) && doc.Pages[0].Regions[0].TextId is null, "Single deletion changed scope.");
        doc.Undo(); doc.SelectRegion(page.Regions[0].Id); doc.DeleteSelection();
        Check(doc.Pages[0].Regions.SequenceEqual(new[] { page.Regions[1] }) && doc.Pages[0].Texts[0] == (a with { Source = "Source A" }),
            "Source deletion lost its standalone lettering/source.");

        var window = new MainWindow { Width = 1100, Height = 650 };
        try
        {
            window.Show(); window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page)), UiPump.Wait(ImageImport.DecodeAsync(other))]);
            doc = window.Document;
            void Reset()
            { doc.LoadProject([page, other], story); doc.SelectTexts([a.Id, b.Id], b.Id); Dispatcher.UIThread.RunJobs(); }
            void Press(Key key, RawInputModifiers mods = RawInputModifiers.None)
            { window.KeyPress(key, mods, PhysicalKey.None, null); window.KeyRelease(key, mods, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs(); }
            void Click(Control control)
            {
                UiPump.Reveal(control); Dispatcher.UIThread.RunJobs();
                var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Dispatcher.UIThread.RunJobs();
            }
            void VerifyDeleted()
            {
                Check(doc.Pages[0].Texts.SequenceEqual(deleted.Texts) && doc.Pages[0].Regions.SequenceEqual(deleted.Regions) &&
                    doc.Pages[0].Patches == page.Patches && !doc.SelectedTexts.Any(), "An input path deleted only part of the group or source/Clean.");
                doc.Undo(); Check(doc.Pages[0] == page && doc.HasMultipleTexts && !doc.CanUndo, "Input deletion was not one Undo.");
                doc.Redo(); Check(doc.Pages[0].Texts.SequenceEqual(deleted.Texts) && !doc.SelectedTexts.Any(), "Input deletion did not Redo.");
            }
            foreach (var name in new[] { "DeleteButton", "FloatingDeleteButton" })
            {
                Reset(); var button = window.FindControl<Button>(name)!;
                Check(button.IsEnabled && Avalonia.Automation.AutomationProperties.GetName(button)!.Contains("2"), "Group Delete scope was missing.");
                if (name == "DeleteButton")
                    using (var frame = window.CaptureRenderedFrame()!) frame.Save(Path.Combine(directory, "group-delete-ready.png"), PngBitmapEncoderOptions.Default);
                Click(button); VerifyDeleted();
            }
            Reset(); var canvas = window.FindControl<PageCanvas>("Canvas")!;
            canvas.Focus(); Press(Key.Delete, RawInputModifiers.Control);
            Check(doc.Pages[0] == page, "Modified Delete removed lettering.");
            Press(Key.Delete); VerifyDeleted();
            Reset(); Click(window.FindControl<Button>("LayersTab")!);
            var layers = window.FindControl<ListBox>("ObjectPicker")!; layers.Focus(); Press(Key.Delete); VerifyDeleted();
            Reset(); Click(window.FindControl<Button>("PropertiesTab")!);
            var fonts = window.FindControl<AutoCompleteBox>("FontFamilyInput")!;
            UiPump.Reveal(fonts);
            var query = fonts.GetVisualDescendants().OfType<TextBox>().Single(); query.Focus(); query.SelectAll();
            window.KeyTextInput("Segoe"); Dispatcher.UIThread.RunJobs();
            Check(query.Text == "Segoe", "Font query did not receive native text input.");
            query.SelectAll(); Press(Key.Delete);
            Check(query.Text == "" && doc.Pages[0] == page && doc.HasMultipleTexts, "Font-query Delete removed lettering or failed to edit the query.");
            fonts.IsDropDownOpen = false; doc.SelectText(b.Id);
            var editor = window.FindControl<TextBox>("TranslationText")!; editor.Focus();
            editor.SelectionStart = 0; editor.SelectionEnd = editor.Text!.Length; Press(Key.Delete);
            Check(doc.Pages[0].Texts.Length == 3 && doc.SelectedText!.Text == "", "Text-editor Delete removed an object instead of characters.");
            Reset(); var fit = window.FitSelectedAsync(); doc.DeleteSelection(); UiPump.Wait(fit);
            Check(doc.Pages[0].Texts.SequenceEqual(deleted.Texts), "A pending Fit resurrected group deletion.");
            doc.Undo(); Check(doc.Pages[0] == page && !doc.CanUndo && doc.HasMultipleTexts, "Cancelled Fit added deletion history.");
            Reset(); doc.SelectTexts(doc.SelectedPage!.Texts.Select(t => t.Id)); canvas.Focus(); Press(Key.Delete);
            Check(doc.Pages[0].Texts.IsEmpty && doc.Pages[0].Regions.All(r => r.TextId is null) && !window.FindControl<Button>("DeleteButton")!.IsEnabled,
                "Deleting all lettering lost source regions or left Delete available.");
            doc.Undo(); Check(doc.Pages[0] == page && doc.SelectedTexts.Count() == 3, "Undo of all lettering lost the selection.");
            doc.SelectTexts([a.Id, b.Id]); doc.DeleteSelection();
            var path = Path.Combine(directory, "deleted.moxzk");
            Check(UiPump.Wait(window.SaveProjectToAsync(path)), "Deletion save failed.");
            var loaded = UiPump.Wait(ProjectFile.LoadAsync(path));
            Check(loaded.Pages[0].Texts.SequenceEqual(deleted.Texts) && loaded.Pages[0].Regions.SequenceEqual(deleted.Regions) &&
                loaded.Pages[0].Patches[0].Image.Span.SequenceEqual(page.Patches[0].Image.Span) && loaded.Story == story, "Save/open lost deletion/source/Clean/story.");
            using var artwork = new Bitmap(new MemoryStream(page.Artwork.ToArray()));
            var output = Path.Combine(directory, "deleted.png"); var zipPath = Path.Combine(directory, "deleted.zip");
            UiPump.Wait(PageExport.PngAsync(output, doc.Pages[0], artwork));
            UiPump.Wait(PageExport.ZipAsync(zipPath, [doc.Pages[0]], new Dictionary<Guid, Bitmap> { [page.Id] = artwork }));
            using (var zip = ZipFile.OpenRead(zipPath)) using (var entry = zip.Entries[0].Open()) using (var bytes = new MemoryStream())
            { entry.CopyTo(bytes); Check(bytes.ToArray().SequenceEqual(File.ReadAllBytes(output)), "Deletion PNG/ZIP differed."); }
            using var rendered = SKBitmap.Decode(output);
            Check(rendered.GetPixel(810, 1110) == SKColors.Magenta && rendered.GetPixel(100, 100) == SKColors.White,
                "Export lost Clean or retained deleted lettering.");
            using (var frame = window.CaptureRenderedFrame()!) frame.Save(Path.Combine(directory, "group-deleted.png"), PngBitmapEncoderOptions.Default);
        }
        finally { window.Document.LoadProject([]); window.Close(); Dispatcher.UIThread.RunJobs(); }
        Console.WriteLine("PASS: group lettering deletion through buttons/canvas/Layers, scoped text keys, atomic Undo/Redo, preserved source/Clean, stale Fit and save/PNG/ZIP.");
    }
}

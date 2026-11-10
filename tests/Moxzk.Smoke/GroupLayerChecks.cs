using System.IO.Compression;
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

internal static class GroupLayerChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    public static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        using var image = new SKBitmap(480, 640); image.Erase(SKColors.White);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        var colors = new uint[] { 0xFFFF0000, 0xFF008000, 0xFF0000FF, 0xFF800080, 0xFFFF8000 };
        var texts = colors.Select((color, index) => new TextObject(Guid.NewGuid(), 60, 90, 360, 140, Source: index == 0 ? "" : "Original", Text: "MMMM", FontSize: 64, Color: color)).ToArray();
        var page = new PageDocument(Guid.NewGuid(), "01.png", png.ToArray(), 480, 640, [.. texts])
        { Regions = [new(Guid.NewGuid(), 50, 80, 380, 150, "Accepted source", texts[0].Id)] };
        var other = page with { Id = Guid.NewGuid(), Name = "02.png", Texts = [], Regions = [] };
        var story = new StoryContext("Owner guidance", "Original → ต้นฉบับ");
        var doc = new EditorDocument();
        foreach (var move in Enum.GetValues<LayerMove>())
            for (var mask = 0; mask < 1 << texts.Length; mask++)
            {
                var ids = texts.Where((_, i) => (mask & (1 << i)) != 0).Select(t => t.Id).ToHashSet();
                ids.Add(Guid.NewGuid());
                var next = LetteringLayers.Arrange(page, ids, move);
                var forward = move is LayerMove.Forward or LayerMove.Front;
                var toEdge = move is LayerMove.Front or LayerMove.Back;
                var selected = texts.Where(t => ids.Contains(t.Id)).ToArray();
                var untouched = texts.Where(t => !ids.Contains(t.Id)).ToArray();
                Check(next.Texts.Where(t => ids.Contains(t.Id)).SequenceEqual(selected) &&
                    next.Texts.Where(t => !ids.Contains(t.Id)).SequenceEqual(untouched), "Arrangement lost objects, fields or relative order.");
                var changed = false;
                foreach (var text in selected)
                {
                    var before = texts.TakeWhile(t => t.Id != text.Id).Count(t => !ids.Contains(t.Id));
                    var expected = toEdge ? (forward ? untouched.Length : 0) : Math.Clamp(before + (forward ? 1 : -1), 0, untouched.Length);
                    var after = next.Texts.TakeWhile(t => t.Id != text.Id).Count(t => !ids.Contains(t.Id));
                    Check(after == expected, "A selected frame skipped an unselected layer or changed internal group order.");
                    changed |= before != expected;
                }
                Check((next != page) == changed && LetteringLayers.CanMove(page, ids, forward) == changed,
                    "Command availability and boundary/no-op result disagreed.");
                doc.LoadProject([page, other], story); doc.SelectText(texts[0].Id);
                var translation = doc.CaptureTranslationTarget()!; var ocr = doc.CaptureOcrTarget()!;
                var clean = doc.CaptureCleanTarget()!; var detection = new DetectionTarget(doc.DocumentId, page);
                doc.SelectTexts(ids, selected.FirstOrDefault()?.Id); var primary = doc.SelectedTextId;
                doc.ArrangeSelectedTexts(move);
                Check(doc.Pages[0].Texts.SequenceEqual(next.Texts) && doc.Pages[0].Regions == page.Regions && doc.Pages[0].Patches == page.Patches &&
                    doc.Pages[0].Artwork.Equals(page.Artwork) && doc.Pages[1] == other && doc.Story == story &&
                    PageTranslation.SourceStamp(doc.Pages[0]) == PageTranslation.SourceStamp(page) &&
                    doc.IsCurrentTranslationTarget(translation) && doc.IsCurrentOcrTarget(ocr) && doc.IsCurrentCleanTarget(clean) && doc.IsCurrentDetectionTarget(detection),
                    "Arrangement changed content/context/source/other pages or processing targets.");
                Check(doc.Revision == (changed ? 1 : 0) && doc.CanUndo == changed && doc.IsDirty == changed, "Arrangement history did not match actual change.");
                if (!changed) continue;
                doc.SelectPage(other.Id); doc.Undo();
                Check(doc.Pages[0] == page && !doc.CanUndo && !doc.IsDirty && doc.SelectedPageId == page.Id && doc.SelectedTextId == primary &&
                    doc.SelectedTexts.Select(t => t.Id).ToHashSet().SetEquals(selected.Select(t => t.Id)), "Group Undo lost order, selection, originating page or clean state.");
                doc.SelectText(null); doc.ArrangeSelectedTexts(move); Check(doc.CanRedo, "Empty arrangement discarded Redo.");
                doc.Redo(); Check(doc.Pages[0].Texts.SequenceEqual(next.Texts) && doc.SelectedTextId == primary, "Group Redo lost original targets.");
            }
        doc.LoadProject([page]); doc.SelectRegion(page.Regions[0].Id); doc.ArrangeSelectedTexts(LayerMove.Front);
        Check(doc.Pages[0] == page && !doc.CanUndo, "Source selection arranged its linked lettering.");
        try { LetteringLayers.Arrange(page, new HashSet<Guid> { texts[0].Id }, (LayerMove)100); throw new InvalidOperationException("Invalid layer action accepted."); }
        catch (ArgumentOutOfRangeException) { }

        var window = new MainWindow { Width = 1100, Height = 650 };
        try
        {
            window.Show(); window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page)), UiPump.Wait(ImageImport.DecodeAsync(other))]);
            doc = window.Document;
            void Click(Control control)
            {
                control.BringIntoView(); Dispatcher.UIThread.RunJobs();
                Check(control.IsEffectivelyEnabled && control.IsEffectivelyVisible, "Layer control is unavailable: " + control.Name);
                var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
                window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Dispatcher.UIThread.RunJobs();
            }
            void Press(Key key, RawInputModifiers mods)
            { window.KeyPress(key, mods, PhysicalKey.None, null); window.KeyRelease(key, mods, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs(); }
            var list = window.FindControl<ListBox>("ObjectPicker")!;
            var canvas = window.FindControl<PageCanvas>("Canvas")!;
            void Reset()
            { doc.LoadProject([page, other], story); doc.SelectTexts([texts[0].Id, texts[2].Id], texts[0].Id); Dispatcher.UIThread.RunJobs(); }
            void VerifySelection()
            {
                var ids = new HashSet<Guid> { texts[0].Id, texts[2].Id };
                Check(doc.SelectedTexts.Select(t => t.Id).ToHashSet().SetEquals(ids) && doc.SelectedTextId == texts[0].Id &&
                    list.SelectedItems!.OfType<TextListEntry>().Select(t => t.Id).ToHashSet().SetEquals(ids), "Layer command collapsed the original selection.");
                Check(list.Items.OfType<TextListEntry>().Where(t => !t.IsRegion).Select(t => t.Id).SequenceEqual(doc.Pages[0].Texts.Reverse().Select(t => t.Id)),
                    "Layer rows disagreed with canvas storage order.");
            }
            foreach (var (name, move) in new[] { ("BringForwardButton", LayerMove.Forward), ("SendBackwardButton", LayerMove.Backward),
                ("BringToFrontButton", LayerMove.Front), ("SendToBackButton", LayerMove.Back) })
            {
                Reset(); Click(window.FindControl<Button>("LayersTab")!);
                var button = window.FindControl<Button>(name)!;
                Check(Avalonia.Automation.AutomationProperties.GetName(button)!.Contains("2"), "Layer command did not name group scope.");
                Click(button); VerifySelection();
                var arranged = doc.Pages[0];
                Check(arranged.Texts.SequenceEqual(LetteringLayers.Arrange(page, new HashSet<Guid> { texts[0].Id, texts[2].Id }, move).Texts),
                    "Pointer arrangement used a different scope/action.");
                doc.Undo(); Check(doc.Pages[0] == page && !doc.CanUndo, "Pointer group order was not one Undo."); VerifySelection();
                doc.Redo(); Check(doc.Pages[0] == arranged, "Pointer group order did not Redo."); VerifySelection();
            }
            foreach (var move in Enum.GetValues<LayerMove>())
            {
                Reset(); Click(window.FindControl<Button>("LayersTab")!); list.Focus();
                var forward = move is LayerMove.Forward or LayerMove.Front;
                Press(forward ? Key.Up : Key.Down, RawInputModifiers.Alt | (move is LayerMove.Front or LayerMove.Back ? RawInputModifiers.Shift : RawInputModifiers.None));
                Check(doc.Pages[0].Texts.SequenceEqual(LetteringLayers.Arrange(page, new HashSet<Guid> { texts[0].Id, texts[2].Id }, move).Texts),
                    "Layers shortcut used a different scope/action."); VerifySelection();
            }
            Reset(); Click(window.FindControl<Button>("LayersTab")!); canvas.Focus(); Press(Key.Up, RawInputModifiers.Alt);
            Check(doc.Pages[0] == page, "Layer shortcut leaked into the canvas.");
            Click(window.FindControl<Button>("PropertiesTab")!); doc.SelectText(texts[0].Id);
            window.FindControl<TextBox>("TranslationText")!.Focus(); Press(Key.Up, RawInputModifiers.Alt);
            Check(doc.Pages[0] == page, "Layer shortcut leaked into text input.");
            Reset(); Click(window.FindControl<Button>("LayersTab")!); doc.SelectTexts(page.Texts.Select(t => t.Id));
            Check(new[] { "BringForwardButton", "SendBackwardButton", "BringToFrontButton", "SendToBackButton" }.All(n => !window.FindControl<Button>(n)!.IsEnabled),
                "Selecting all lettering enabled a no-op arrangement.");
            Reset(); Click(window.FindControl<Button>("BringToFrontButton")!); VerifySelection();
            Check(!window.FindControl<Button>("BringForwardButton")!.IsEnabled && !window.FindControl<Button>("BringToFrontButton")!.IsEnabled,
                "Front boundary did not disable forward actions.");
            using (var frame = window.CaptureRenderedFrame()!) frame.Save(Path.Combine(directory, "group-layer-workspace.png"), PngBitmapEncoderOptions.Default);
            var project = Path.Combine(directory, "group-layers.moxzk");
            Check(UiPump.Wait(window.SaveProjectToAsync(project)), "Group layer save failed.");
            var loaded = UiPump.Wait(ProjectFile.LoadAsync(project));
            Check(loaded.Pages[0].Texts.SequenceEqual(doc.Pages[0].Texts) && loaded.Pages[0].Regions.SequenceEqual(page.Regions) && loaded.Story == story,
                "Project roundtrip changed layer order/content.");
            using var artwork = new Bitmap(new MemoryStream(page.Artwork.ToArray()));
            var output = Path.Combine(directory, "group-front.png"); var zipPath = Path.Combine(directory, "group-front.zip");
            UiPump.Wait(PageExport.PngAsync(output, doc.Pages[0], artwork));
            UiPump.Wait(PageExport.ZipAsync(zipPath, [doc.Pages[0]], new Dictionary<Guid, Bitmap> { [page.Id] = artwork }));
            using (var zip = ZipFile.OpenRead(zipPath)) using (var entry = zip.Entries[0].Open()) using (var bytes = new MemoryStream())
            { entry.CopyTo(bytes); Check(bytes.ToArray().SequenceEqual(File.ReadAllBytes(output)), "Group layer PNG/ZIP differed."); }
            using var rendered = SKBitmap.Decode(output);
            Check(Enumerable.Range(90, 140).Any(y => Enumerable.Range(60, 360).Any(x => rendered.GetPixel(x, y) == SKColors.Blue)),
                "Export did not retain the original frontmost selected layer at the front of the group.");
        }
        finally { window.Document.LoadProject([]); window.Close(); Dispatcher.UIThread.RunJobs(); }
        Console.WriteLine("PASS: all five-layer selection subsets/actions, stable internal order, group history, native buttons/scoped shortcuts/list selection, boundaries, source/processing ownership and project/PNG/ZIP.");
    }
}

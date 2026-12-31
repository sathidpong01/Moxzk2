using System.Collections.Immutable;
using System.IO.Compression;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Platform.Storage;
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

internal static partial class PageManagementChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    private static PageDocument Page(int number)
    {
        using var bitmap = new SKBitmap(360, 480);
        bitmap.Erase(new SKColor((byte)(220 + number), 235, 245));
        using var image = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var patch = new SKBitmap(10, 10); patch.Erase(SKColors.White);
        using var patchImage = patch.Encode(SKEncodedImageFormat.Png, 100);
        var first = new TextObject(Guid.NewGuid(), 30, 50, 250, 110, Text: $"คำแปลหน้า {number} · หนึ่ง", FontSize: 24);
        var second = new TextObject(Guid.NewGuid(), 40, 190, 230, 100, Text: $"คำแปลหน้า {number} · สอง", FontSize: 22, Bold: true);
        return new(Guid.NewGuid(), "same-name.png", image.ToArray(), 360, 480, [first, second])
        {
            Regions = [new(Guid.NewGuid(), 30, 50, 250, 110, $"PAGE {number} FIRST", first.Id),
                new(Guid.NewGuid(), 40, 190, 230, 100, $"PAGE {number} SECOND", second.Id)],
            Patches = [new(Guid.NewGuid(), 30, 50, 10, 10, patchImage.ToArray())]
        };
    }

    public static void Run(string? artifacts)
    {
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-pages-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            ImportImageFormats();
            var originals = new[] { Page(1), Page(2), Page(3) };
            WaveTwo(originals, directory, artifacts);
            var inserted = Page(4) with { Texts = [], Regions = [], Patches = [] };
            Model(originals, inserted);
            WorkspaceMemory(originals, directory);
            Window(originals, inserted, directory, artifacts);
            DropFlow(originals, directory, artifacts);
            Console.WriteLine("PASS: common image import, insert/reorder/remove pages, translated-page identity, in-flight targets, Undo/Redo, project roundtrip, ordered ZIP and page controls.");
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void WorkspaceMemory(PageDocument[] originals, string directory)
    {
        var file = Path.Combine(directory, "workspace.json");
        var project = Path.Combine(directory, "reading.moxzk");
        File.WriteAllText(file, "{broken");
        var window = new MainWindow(null, file);
        window.Show();
        void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, PhysicalKey.None, null);
            window.KeyRelease(key, modifiers, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
        }
        void Click(string name)
        {
            Dispatcher.UIThread.RunJobs();
            var button = window.FindControl<Button>(name)!;
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        bool Visible(string name) => window.FindControl<Control>(name)!.IsEffectivelyVisible;
        Check(Visible("EmptyOpenButton") && Visible("EmptyImportButton"), "Missing start actions.");
        window.AddImages(originals.Select(page => UiPump.Wait(ImageImport.DecodeAsync(page))).ToArray());
        Check(UiPump.Wait(window.SaveProjectToAsync(project)), "Could not save workspace fixture.");
        window.Document.SelectPage(originals[1].Id);
        Dispatcher.UIThread.RunJobs();
        var canvas = window.FindControl<PageCanvas>("Canvas")!;
        canvas.ZoomAt(new Point(210, 210), 1.7);
        var scale = canvas.Scale;
        Click("TypographySection");
        Check(!Visible("TypographyControls"), "Section did not collapse.");
        Click("LayersTab");
        Click("PagesDockToggle");
        Check(!Visible("PagesPanel") && Visible("LayersPane"), "Workspace setup failed.");
        Press(Key.F11);
        Check(!Visible("InspectorPanel") && !Visible("PagesPanel"), "F11 did not enter focus mode.");
        Press(Key.F11);
        Check(Visible("LayersPane") && !Visible("PagesPanel"), $"Focus changed layout: layers={Visible("LayersPane")}, pages={Visible("PagesPanel")}, dock={window.FindControl<ToggleButton>("PagesDockToggle")!.IsChecked}, rail={Visible("CommandRail")}.");
        Press(Key.F11);
        Check(!window.Document.IsDirty, "Workspace changes dirtied project.");
        window.Close();
        UiPump.Until(() => !window.IsVisible);
        window = new MainWindow(null, file);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Check(!Visible("PagesPanel") && Visible("LayersPane"), "Closing in focus mode lost the chosen layout.");
        Check(UiPump.Wait(window.OpenProjectFromAsync(project)), "Opening saved workspace failed.");
        Dispatcher.UIThread.RunJobs();
        Check(Visible("LayersPane") && window.Document.SelectedPageId == originals[1].Id &&
            Math.Abs(window.FindControl<PageCanvas>("Canvas")!.Scale - scale) < 0.0001, "Reading view or tab lost.");
        Click("PropertiesTab");
        Check(!Visible("TypographyControls") && Visible("PaintControls"), "Section preference lost.");
        Press(Key.F, RawInputModifiers.Control);
        Click("InspectorDockToggle");
        window.Close();
        UiPump.Until(() => !window.IsVisible);
        window = new MainWindow(null, file);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Check(!Visible("InspectorPanel") && !Visible("PagesPanel"), "Collapsed panels lost.");
        Click("InspectorDockToggle");
        Check(Visible("SearchPane"), "Collapsed inspector forgot search.");
        window.Close();
        UiPump.Until(() => !window.IsVisible);
        Console.WriteLine("PASS: restart, focus, collapsed tabs, sections, corrupt state fallback, project page and zoom.");
    }

    private static void ImportImageFormats()
    {
        using var bitmap = new SKBitmap(8, 8);
        foreach (var (extension, format) in new[] { (".png", SKEncodedImageFormat.Png), (".jpg", SKEncodedImageFormat.Jpeg),
                     (".jpeg", SKEncodedImageFormat.Jpeg), (".jfif", SKEncodedImageFormat.Jpeg), (".webp", SKEncodedImageFormat.Webp) })
        {
            using var encoded = bitmap.Encode(format, 100);
            using var stream = new MemoryStream(encoded.ToArray());
            using var page = UiPump.Wait(ImageImport.ReadAsync("page" + extension, stream));
            Check(ImageImport.Extensions.Contains(extension) && page.Document is { PixelWidth: 8, PixelHeight: 8 },
                "Could not import a supported image format: " + extension);
        }
        var encodedSamples = new[] {
            (".bmp", Convert.FromHexString("424D3A000000000000003600000028000000010000000100000001001800000000000400000000000000000000000000000000000000FFFFFF00")),
            (".gif", Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7"))
        };
        foreach (var (extension, bytes) in encodedSamples)
        {
            using var stream = new MemoryStream(bytes);
            using var page = UiPump.Wait(ImageImport.ReadAsync("page" + extension, stream));
            Check(ImageImport.Extensions.Contains(extension) && page.Document is { PixelWidth: 1, PixelHeight: 1 },
                "Could not import a supported image format: " + extension);
        }
        Check(!ImageImport.Extensions.Contains(".pdf") && !ImageImport.Extensions.Contains(".cbz"), "Image picker advertises non-image documents.");
    }

    private static void Model(PageDocument[] originals, PageDocument inserted)
    {
        var doc = new EditorDocument(); doc.LoadProject([.. originals]);
        doc.SelectPage(originals[1].Id); doc.SelectRegion(originals[1].Regions[0].Id);
        var translation = doc.CaptureTranslationTarget()!;
        var ocr = doc.CaptureOcrTarget()!; var clean = doc.CaptureCleanTarget()!;
        doc.AddPages([inserted], originals[1].Id);
        Check(doc.Pages.Select(p => p.Id).SequenceEqual(new[] { originals[0].Id, inserted.Id, originals[1].Id, originals[2].Id }), "Middle import used a page index/filename as identity.");
        Check(originals.All(p => doc.Pages.Single(v => v.Id == p.Id) == p), "Insertion changed existing lettering, source order, links or Clean patches.");
        doc.MovePage(originals[1].Id, 0);
        Check(doc.IsCurrentOcrTarget(ocr) && doc.IsCurrentCleanTarget(clean), "Moving/inserting pages invalidated independent processing inputs.");
        Check(doc.TryApplyTranslation(translation, "ผลแปลกลับมายังหน้าเดิม") && doc.SelectedPageId == inserted.Id &&
            doc.Pages[0].Id == originals[1].Id && doc.Pages[0].Texts[0].Text == "ผลแปลกลับมายังหน้าเดิม" && doc.Pages[0].Texts[1] == originals[1].Texts[1],
            "A pending translation followed the changed page order or replaced another text.");
        doc.Undo(); doc.Undo(); doc.Undo();
        Check(doc.Pages.SequenceEqual(originals) && !doc.IsDirty, "Undo did not restore all translated pages to saved content.");
        doc.Redo(); doc.Redo(); doc.Redo();
        Check(doc.Pages[0].Id == originals[1].Id && doc.Pages[0].Texts[0].Text == "ผลแปลกลับมายังหน้าเดิม", "Redo changed page/text ownership.");
        doc.Undo();
        doc.SelectPage(originals[1].Id); doc.SelectRegion(ocr.RegionId);
        doc.RemovePage(originals[1].Id);
        Check(doc.SelectedPageId == originals[0].Id && !doc.TryApplyTranslation(translation, "late") && !doc.IsCurrentOcrTarget(ocr) && !doc.IsCurrentCleanTarget(clean),
            "Removed page retained selection or accepted processing results.");
        doc.Undo(); Check(doc.SelectedRegionId == ocr.RegionId && doc.SelectedPage!.Texts.SequenceEqual(originals[1].Texts), "Undo removal lost page/region/lettering selection.");
        doc.Redo();
        var fresh = inserted with { Id = Guid.NewGuid() };
        doc.AddPages([fresh]);
        Check(!doc.TryApplyTranslation(translation, "late") && doc.Pages[^1].Texts.IsEmpty, "Reimporting the same filename inherited an old result.");
        var snapshot = doc.CaptureSnapshot(); doc.MarkSaved(snapshot);
        doc.MovePage(fresh.Id, -1); doc.MovePage(fresh.Id, doc.Pages.Length); doc.MovePage(Guid.NewGuid(), 0); doc.RemovePage(Guid.NewGuid());
        Check(doc.Revision == snapshot.Revision && !doc.IsDirty, "Invalid/no-op page commands changed history.");
        try { doc.AddPages([inserted with { Id = Guid.NewGuid() }], Guid.NewGuid()); throw new InvalidOperationException("Missing insertion anchor accepted."); }
        catch (ArgumentException) { }
        Check(doc.Pages == snapshot.Pages, "Failed insertion modified the project.");
        foreach (var page in doc.Pages) doc.RemovePage(page.Id);
        Check(doc.Pages.IsEmpty && doc.SelectedPageId is null && doc.SelectedTextId is null && doc.SelectedRegionId is null, "Removing the final page retained a stale selection.");
        doc.Undo(); Check(doc.Pages.Length == 1 && doc.SelectedPage is not null, "Undo final removal failed.");
        doc.LoadProject([.. originals]);
        var another = inserted with { Id = Guid.NewGuid() };
        doc.AddPages([inserted, another], originals[1].Id);
        Check(doc.Pages.Select(p => p.Id).SequenceEqual(new[] { originals[0].Id, inserted.Id, another.Id, originals[1].Id, originals[2].Id }), "Multi-image insertion reversed its input order.");
        doc.Undo(); Check(doc.Pages.SequenceEqual(originals) && !doc.IsDirty, "Multi-image insertion was not one Undo step.");
    }

    private static byte[] Render(PageDocument page)
    {
        using var artwork = UiPump.Wait(ImageImport.DecodeAsync(page));
        using var result = PageExport.Render(page, artwork.Image);
        using var png = new MemoryStream(); result.Save(png, PngBitmapEncoderOptions.Default); return png.ToArray();
    }

    private static void DropFlow(PageDocument[] originals, string directory, string? artifacts)
    {
        var window = new MainWindow(); window.Show();
        window.AddImages(originals.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToArray());
        var doc = window.Document; var list = window.FindControl<ListBox>("PageList")!;
        var marker = window.FindControl<Border>("PageDropMarker")!;
        var surface = window.FindControl<Grid>("PageDropSurface")!;
        Point Gap(int index, bool below = false)
        {
            list.ScrollIntoView(list.Items[index]!);
            Dispatcher.UIThread.RunJobs(); var row = list.ContainerFromIndex(index)!;
            return row.TranslatePoint(new Point(20, below ? row.Bounds.Height - 2 : 2), window)!.Value;
        }
        var lastEffect = DragDropEffects.None;
        surface.AddHandler(DragDrop.DragOverEvent, (_, e) => lastEffect = e.DragEffects, handledEventsToo: true);
        surface.AddHandler(DragDrop.DragEnterEvent, (_, e) => lastEffect = e.DragEffects, handledEventsToo: true);
        DragDropEffects Drag(Point at, RawDragEventType type, DataTransfer data, DragDropEffects effect = DragDropEffects.Copy)
        {
            lastEffect = DragDropEffects.None;
            window.DragDrop(at, type, data, effect, RawInputModifiers.None);
            return lastEffect;
        }
        IStorageFile FileItem(string name, byte[] data)
        {
            var path = Path.Combine(directory, name); File.WriteAllBytes(path, data);
            return UiPump.Wait(window.StorageProvider.TryGetFileFromPathAsync(path)) ?? throw new InvalidOperationException("Cannot obtain a local storage file.");
        }
        DataTransfer Files(params IStorageFile[] files)
        { var data = new DataTransfer(); foreach (var file in files) data.Add(DataTransferItem.CreateFile(file)); return data; }
        void Finish() => UiPump.Until(() => window.FindControl<Button>("ImportButton")!.IsEnabled);
        var bytes = originals[0].Artwork.ToArray();
        using var files = Files(FileItem("10.png", bytes), FileItem("2.png", bytes));
        var point = Gap(1);
        Check(Drag(point, RawDragEventType.DragEnter, files) == DragDropEffects.Copy && marker.IsVisible, "File drag did not show an insertion marker/copy effect.");
        Check(doc.Pages.SequenceEqual(originals), "Drag hover modified document content.");
        if (artifacts is not null)
        {
            Dispatcher.UIThread.RunJobs(); using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(artifacts, "page-drop-insertion.png"), PngBitmapEncoderOptions.Default);
        }
        Drag(point, RawDragEventType.Drop, files); Finish();
        Check(!marker.IsVisible && doc.Pages.Select(p => p.Name).SequenceEqual(new[] { "same-name.png", "2.png", "10.png", "same-name.png", "same-name.png" }) &&
            originals.All(p => doc.Pages.Single(v => v.Id == p.Id) == p), "Dropped files were not naturally ordered at the chosen gap, or moved lettering to another page.");
        var droppedPath = Path.Combine(directory, "dropped.moxzk");
        UiPump.Wait(ProjectFile.SaveAsync(droppedPath, doc.CaptureSnapshot()));
        var reopened = UiPump.Wait(ProjectFile.LoadAsync(droppedPath)).Pages;
        Check(reopened.Select(p => p.Id).SequenceEqual(doc.Pages.Select(p => p.Id)) && originals.All(p => reopened.Single(v => v.Id == p.Id).Texts.SequenceEqual(p.Texts)),
            "Saving dropped images lost order or existing translations.");
        doc.Undo(); Check(doc.Pages.SequenceEqual(originals), "File drop was not one Undo step."); doc.Redo(); doc.Undo();
        using var text = new DataTransfer(); text.Add(DataTransferItem.CreateText("not an image"));
        Check(Drag(Gap(1), RawDragEventType.DragEnter, text) == DragDropEffects.None && !marker.IsVisible, "Text drag was accepted as an image/page.");
        using var bad = Files(FileItem("broken.png", [1, 2, 3]), FileItem("ignored.txt", bytes), FileItem("3.png", bytes));
        Drag(Gap(0), RawDragEventType.DragEnter, bad); Drag(Gap(0), RawDragEventType.Drop, bad); Finish();
        Check(doc.Pages.Length == 4 && doc.Pages[0].Name == "3.png" && ToastChecks.Host(window).History[0].Title.Contains("นำเข้าได้ 1 จาก 2 ไฟล์")
            && ToastChecks.Host(window).History[0].Activity == ToastActivity.Insert
            && ToastChecks.Host(window).History[0].Details?.Contains("broken.png") == true, "Mixed corrupt/non-image drop lost successes, activity or failures.");
        doc.Undo();
        using var move = new DataTransfer(); var item = new DataTransferItem();
        item.Set(DataFormat.CreateStringApplicationFormat("Moxzk.Page"), $"{doc.DocumentId:N}:{originals[0].Id:N}"); move.Add(item);
        Drag(Gap(2, true), RawDragEventType.DragEnter, move, DragDropEffects.Move);
        Drag(Gap(2, true), RawDragEventType.Drop, move, DragDropEffects.Move);
        Check(doc.Pages.Select(p => p.Id).SequenceEqual(new[] { originals[1].Id, originals[2].Id, originals[0].Id }) && doc.SelectedPageId == originals[0].Id,
            "Dragging an existing page downward chose a shifted index.");
        doc.Undo(); Check(doc.Pages.SequenceEqual(originals), "Undo page drag lost content/order.");
        using var upward = new DataTransfer(); var upItem = new DataTransferItem();
        upItem.Set(DataFormat.CreateStringApplicationFormat("Moxzk.Page"), $"{doc.DocumentId:N}:{originals[2].Id:N}"); upward.Add(upItem);
        Drag(Gap(0), RawDragEventType.DragEnter, upward, DragDropEffects.Move); Drag(Gap(0), RawDragEventType.Drop, upward, DragDropEffects.Move);
        Check(doc.Pages.Select(p => p.Id).SequenceEqual(new[] { originals[2].Id, originals[0].Id, originals[1].Id }) && originals.All(p => doc.Pages.Single(v => v.Id == p.Id) == p),
            "Dragging an existing page upward changed the destination or its content.");
        var unchanged = doc.Revision;
        Drag(Gap(0), RawDragEventType.DragEnter, upward, DragDropEffects.Move); Drag(Gap(0), RawDragEventType.Drop, upward, DragDropEffects.Move);
        Check(doc.Revision == unchanged, "Dropping a page before itself added a history edit.");
        doc.Undo(); Check(doc.Pages.SequenceEqual(originals), "Upward page drag did not undo independently.");
        using var delayedData = Files(FileItem("4.png", bytes));
        var insertionPoint = Gap(1);
        Drag(insertionPoint, RawDragEventType.DragEnter, delayedData); Drag(insertionPoint, RawDragEventType.Drop, delayedData);
        doc.SelectPage(originals[2].Id);
        Finish();
        Check(doc.Pages[1].Name == "4.png" && doc.Pages[2].Id == originals[1].Id, "Navigation during drop import redirected the captured insertion anchor.");
        doc.Undo();
        var path = Path.Combine(directory, "drop-pages.moxzk"); UiPump.Wait(window.SaveProjectToAsync(path));
        Drag(Gap(1), RawDragEventType.DragEnter, files);
        Drag(Gap(1), RawDragEventType.DragLeave, files);
        Check(!marker.IsVisible && !doc.IsDirty, "Leaving a drop target retained a marker or edited the document.");
        foreach (var page in doc.Pages) doc.RemovePage(page.Id);
        var empty = surface.TranslatePoint(new Point(20, 20), window)!.Value;
        Drag(empty, RawDragEventType.DragEnter, files); Drag(empty, RawDragEventType.Drop, files); Finish();
        Check(doc.Pages.Length == 2 && doc.Pages[0].Name == "2.png", "Empty-project drop failed.");
        Check(File.ReadAllBytes(Path.Combine(directory, "2.png")).SequenceEqual(bytes) && File.ReadAllBytes(Path.Combine(directory, "10.png")).SequenceEqual(bytes), "Dropping images moved/deleted/modified their source files.");
        window.AddImages(Enumerable.Range(0, 20).Select(_ => UiPump.Wait(ImageImport.DecodeAsync(originals[0] with { Id = Guid.NewGuid(), Texts = [], Regions = [], Patches = [] }))).ToArray());
        Dispatcher.UIThread.RunJobs();
        var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First(); scroll.ScrollToHome(); Dispatcher.UIThread.RunJobs();
        var bottom = surface.TranslatePoint(new Point(20, surface.Bounds.Height - 5), window)!.Value;
        Check(Drag(bottom, RawDragEventType.DragEnter, files) == DragDropEffects.Copy && marker.IsVisible, "Edge drag did not start auto-scroll.");
        using (var wait = new CancellationTokenSource(TimeSpan.FromMilliseconds(500))) Dispatcher.UIThread.MainLoop(wait.Token);
        Check(scroll.Offset.Y > 0, $"Edge drag did not scroll: offset={scroll.Offset}, extent={scroll.Extent}, viewport={scroll.Viewport}.");
        Check(marker.IsVisible && marker.Margin.Top >= 0 && marker.Margin.Top < surface.Bounds.Height, "Auto-scroll lost the insertion marker.");
        Drag(bottom, RawDragEventType.DragLeave, files);
        WorkspacePanels(window, list, scroll, artifacts);
        doc.MarkSaved(doc.CaptureSnapshot()); window.Close();
        Console.WriteLine("PASS: routed file/page drag-drop, gap marker, natural multi-file order, partial failures, empty state, auto-scroll, navigation-safe insertion and one-step Undo.");
    }

    private static void WorkspacePanels(MainWindow window, ListBox list, ScrollViewer scroll, string? artifacts)
    {
        var pages = window.FindControl<Border>("PagesPanel")!;
        var canvas = window.FindControl<Border>("CanvasZone")!;
        var inspector = window.FindControl<Border>("InspectorPanel")!;
        var pagesToggle = window.FindControl<ToggleButton>("PagesDockToggle")!;
        var inspectorToggle = window.FindControl<ToggleButton>("InspectorDockToggle")!;
        var shortcuts = window.FindControl<StackPanel>("InspectorShortcuts")!;
        var propertiesTab = window.FindControl<Button>("PropertiesTab")!;
        Point Center(Control control) => control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        void Settle() => Dispatcher.UIThread.RunJobs();
        void Click(Control control)
        {
            var point = Center(control);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Settle();
        }
        void KeyStroke(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, PhysicalKey.None, null);
            window.KeyRelease(key, modifiers, PhysicalKey.None, null);
            Settle();
        }

        var before = canvas.Bounds.Width;
        Check(!shortcuts.IsVisible, "Inspector shortcuts should only be shown while the inspector is collapsed.");
        window.Width = 1100;
        Settle();
        var compactWidth = canvas.Bounds.Width;
        var dockToggleCenter = Center(inspectorToggle);
        var propertiesCenter = Center(propertiesTab);
        Check(Math.Abs(dockToggleCenter.X - propertiesCenter.X) <= 1 &&
            dockToggleCenter.Y + inspectorToggle.Bounds.Height / 2 <= propertiesCenter.Y - propertiesTab.Bounds.Height / 2,
            "The inspector toggle must align above the first tab.");
        if (artifacts is not null)
        {
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(artifacts, "workspace-inspector-docked.png"), PngBitmapEncoderOptions.Default);
        }
        Click(inspectorToggle);
        Check(!inspector.IsVisible && shortcuts.IsVisible && canvas.Bounds.Width > compactWidth,
            "Hiding the inspector must give the space back to the canvas and offer shortcuts.");
        var primary = window.FindControl<Button>("GuidedPrimary")!;
        var primaryRight = primary.TranslatePoint(new Point(primary.Bounds.Width, 0), window)!.Value.X;
        Check(primaryRight <= shortcuts.TranslatePoint(default, window)!.Value.X, "Inspector shortcuts overlap workflow actions.");
        var shortcutsRight = shortcuts.TranslatePoint(new Point(shortcuts.Bounds.Width, 0), window)!.Value.X;
        var toggleLeft = dockToggleCenter.X - inspectorToggle.Bounds.Width / 2;
        Check(inspectorToggle.IsVisible && inspectorToggle.IsEnabled && Center(inspectorToggle) == dockToggleCenter && shortcutsRight <= toggleLeft,
            "The collapsed inspector toggle must stay in place beside its shortcuts.");
        if (artifacts is not null)
        {
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(artifacts, "workspace-inspector-shortcuts.png"), PngBitmapEncoderOptions.Default);
        }
        Click(inspectorToggle);
        Check(inspector.IsVisible && inspectorToggle.IsChecked == true, "The relocated toggle could not reopen the inspector.");
        Click(inspectorToggle);
        foreach (var (shortcut, pane, focus) in new[]
        {
            ("PropertiesShortcut", "PropertiesPane", "PropertiesTab"),
            ("LayersShortcut", "LayersPane", "LayersTab"),
            ("SearchShortcut", "SearchPane", "SearchQuery"),
            ("StoryShortcut", "StoryPane", "AccumulateContext")
        })
        {
            Click(window.FindControl<Button>(shortcut)!);
            Check(inspector.IsVisible && inspectorToggle.IsChecked == true && !shortcuts.IsVisible &&
                window.FindControl<Control>(pane)!.IsVisible && window.FindControl<Control>(focus)!.IsFocused,
                $"{shortcut} did not reveal the matching inspector pane with keyboard focus.");
            Click(inspectorToggle);
        }
        window.Width = 1440;
        Settle();
        Check(!inspector.IsVisible && canvas.Bounds.Width > before, "Hiding the inspector must give the space back to the canvas.");
        KeyStroke(Key.F, RawInputModifiers.Control);
        Check(inspector.IsVisible && inspectorToggle.IsChecked == true && window.FindControl<TextBox>("SearchQuery")!.IsFocused,
            "The search shortcut must reveal its editor when the inspector is hidden.");

        before = canvas.Bounds.Width;
        Click(pagesToggle);
        Check(!pages.IsVisible && canvas.Bounds.Width > before, "Hiding pages must give the space back to the canvas.");
        var widerWidth = canvas.Bounds.Width;
        var outside = canvas.TranslatePoint(new Point(canvas.Bounds.Width - 10, canvas.Bounds.Height / 2), window)!.Value;
        window.MouseMove(outside);
        window.MouseMove(Center(pagesToggle));
        Settle();
        Check(pages.IsVisible && pagesToggle.IsChecked == false && canvas.Bounds.Width == widerWidth,
            "Hover must reveal the page panel without moving the canvas.");
        scroll.ScrollToHome();
        Settle();
        var listPoint = list.TranslatePoint(new Point(20, 40), window)!.Value;
        window.MouseMove(listPoint);
        window.MouseWheel(listPoint, new Vector(0, -3), RawInputModifiers.None);
        UiPump.Until(() => scroll.Offset.Y > 0);
        Check(pages.IsVisible, "The floating page list closed during scrolling.");

        const int targetIndex = 5;
        list.ScrollIntoView(list.Items[targetIndex]!);
        Settle();
        Click(list.ContainerFromIndex(targetIndex)!);
        Check(window.Document.SelectedPageId == window.Document.Pages[targetIndex].Id && pages.IsVisible,
            "Clicking a page in the floating list did not select it.");
        if (artifacts is not null)
        {
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(artifacts, "workspace-floating-pages.png"), PngBitmapEncoderOptions.Default);
        }
        KeyStroke(Key.Escape);
        Check(!pages.IsVisible && pagesToggle.IsFocused, "Escape did not dismiss the floating list and return focus.");
        window.MouseMove(outside);
        window.MouseMove(Center(pagesToggle));
        Settle();
        Check(pages.IsVisible, "Hover did not reopen the dismissed page list.");
        window.MouseMove(outside);
        using (var wait = new CancellationTokenSource(TimeSpan.FromMilliseconds(500))) Dispatcher.UIThread.MainLoop(wait.Token);
        Check(!pages.IsVisible, "The floating page list stayed open after the pointer left it.");
        Click(pagesToggle);
        Check(pages.IsVisible && pagesToggle.IsChecked == true && canvas.Bounds.Width == before,
            "Pinning the page list did not restore its docked layout.");
    }

    private static void Window(PageDocument[] originals, PageDocument inserted, string directory, string? artifacts)
    {
        var expected = originals.ToDictionary(p => p.Id, Render);
        var window = new MainWindow(); window.Show();
        window.AddImages(originals.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToArray());
        var doc = window.Document; var list = window.FindControl<ListBox>("PageList")!;
        var totalLabel = window.FindControl<TextBlock>("PageCount")!;
        var canvas = window.FindControl<PageCanvas>("Canvas")!;
        void Settle() => Dispatcher.UIThread.RunJobs();
        void Click(string name)
        {
            Settle(); var button = window.FindControl<Button>(name)!;
            Check(button.IsEffectivelyEnabled, "Disabled page action: " + name);
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Settle();
        }
        void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        { window.KeyPress(key, modifiers, PhysicalKey.None, null); window.KeyRelease(key, modifiers, PhysicalKey.None, null); Settle(); }
        list.SelectedIndex = 1; doc.SelectText(originals[1].Texts[0].Id);
        var font = window.FindControl<NumericUpDown>("FontSizeInput")!;
        UiPump.Reveal(font);
        var editor = font.GetVisualDescendants().OfType<TextBox>().Single(); editor.Focus(); editor.SelectAll(); window.KeyTextInput("28");
        Click("MovePageUpButton");
        Check(doc.Pages[0].Id == originals[1].Id && doc.SelectedText!.FontSize == 28, "Move lost pending typed typography or the selected text.");
        doc.Undo(); doc.Undo();
        Check(doc.Pages.SequenceEqual(originals), "Page move/typing did not undo independently.");
        list.SelectedIndex = 1;
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(inserted))], originals[1].Id);
        var entries = list.Items.OfType<PageListEntry>().ToArray();
        Check(doc.Pages[1].Id == inserted.Id && doc.SelectedPageId == inserted.Id &&
            entries.Select(p => p.Position).SequenceEqual(new[] { "หน้า 1", "หน้า 2", "หน้า 3", "หน้า 4" }) &&
            totalLabel.Text == "4 หน้า", "Insertion did not refresh selection, page numbers or the total.");
        Check(entries.All(p => p.DisplayName == "same-name" && p.Name == "same-name.png"), "Row labels lost filename metadata or showed the extension.");
        Click("MovePageDownButton"); Check(doc.Pages[2].Id == inserted.Id, "Mouse move-down failed.");
        Check(list.Focus(), "The page list cannot receive keyboard focus.");
        Press(Key.Up, RawInputModifiers.Alt); Check(doc.Pages[1].Id == inserted.Id && doc.SelectedPageId == inserted.Id, $"Keyboard move-up failed: inserted index={doc.Pages.IndexOf(inserted)}, focus={window.FocusManager?.GetFocusedElement()?.GetType().Name}.");
        Press(Key.Down, RawInputModifiers.Alt); Check(doc.Pages[2].Id == inserted.Id, "Keyboard move-down failed.");
        Press(Key.Delete); Check(doc.Pages.Length == 3 && doc.SelectedPageId == originals[2].Id, "Keyboard removal chose the wrong neighboring page.");
        Check(totalLabel.Text == "3 หน้า", "Page removal did not update the total.");
        Press(Key.Z, RawInputModifiers.Control); Check(doc.Pages.Length == 4 && doc.Pages[2].Id == inserted.Id, "Keyboard Undo did not restore the inserted page.");
        Press(Key.Y, RawInputModifiers.Control); Check(doc.Pages.Length == 3, "Keyboard Redo did not remove the page.");
        doc.Undo(); doc.SelectPage(inserted.Id); doc.MovePage(originals[2].Id, 0);
        Check(originals.All(p => doc.Pages.Single(v => v.Id == p.Id) == p), "UI page management changed translated content.");
        var path = Path.Combine(directory, "pages.moxzk"); UiPump.Wait(window.SaveProjectToAsync(path));
        var loaded = UiPump.Wait(ProjectFile.LoadAsync(path)).Pages;
        Check(loaded.Select(p => p.Id).SequenceEqual(doc.Pages.Select(p => p.Id)), "Saved project reordered pages.");
        foreach (var page in loaded.Where(p => expected.ContainsKey(p.Id)))
        {
            var original = originals.Single(p => p.Id == page.Id);
            Check(page.Texts.SequenceEqual(original.Texts) && page.Regions.SequenceEqual(original.Regions) &&
                page.Patches.Select(p => p.Id).SequenceEqual(original.Patches.Select(p => p.Id)) && expected[page.Id].SequenceEqual(Render(page)),
                "Translated page source/text order, links, patch composition or exported pixels changed after middle insertion and roundtrip.");
        }
        var zip = Path.Combine(directory, "pages.zip");
        var artwork = loaded.ToDictionary(p => p.Id, p => UiPump.Wait(ImageImport.DecodeAsync(p)));
        try { UiPump.Wait(PageExport.ZipAsync(zip, loaded, artwork.ToDictionary(p => p.Key, p => p.Value.Image))); }
        finally { foreach (var image in artwork.Values) image.Dispose(); }
        using (var archive = ZipFile.OpenRead(zip))
        for (var i = 0; i < loaded.Length; i++)
        {
            var entry = archive.Entries[i]; using var data = new MemoryStream(); using (var input = entry.Open()) input.CopyTo(data);
            Check(entry.Name == $"{i + 1:D4}-same-name.png" && data.ToArray().SequenceEqual(Render(loaded[i])), "ZIP entry order/name/artwork/lettering was mismatched.");
        }
        UiPump.Wait(window.OpenProjectFromAsync(path));
        Check(doc.Pages.Select(p => p.Id).SequenceEqual(loaded.Select(p => p.Id)) && !doc.IsDirty, "Actual window reopen lost page order.");
        Check(!window.FindControl<Button>("MovePageUpButton")!.IsEnabled, "First page can move above the project.");
        Check(list.Focus(), "Reopened page list cannot receive focus.");
        Press(Key.Up, RawInputModifiers.Alt);
        Check(doc.SelectedPageId == loaded[0].Id && !doc.IsDirty, "Boundary move changed selection or document state.");
        doc.SelectRegion(doc.SelectedPage!.Regions[0].Id);
        var reading = window.ReadSelectedAsync(); var removed = doc.SelectedPageId!.Value;
        doc.RemovePage(removed); doc.Undo(); UiPump.Wait(reading);
        Check(!window.FindControl<Border>("OcrPrompt")!.IsVisible && !doc.IsDirty, "Undo removal revived an OCR suggestion.");
        var preparingClean = window.OpenCleanAsync();
        doc.RemovePage(removed); doc.Undo(); UiPump.Wait(preparingClean);
        Check(!window.FindControl<Border>("CleanPrompt")!.IsVisible && !doc.IsDirty, "Undo removal revived a Clean preparation.");
        Settle();
        foreach (var name in new[] { "InsertPagesButton", "MovePageUpButton", "MovePageDownButton", "RemovePageButton" })
        {
            var button = window.FindControl<Button>(name)!;
            Check(ToolTip.GetTip(button) is not null && !string.IsNullOrWhiteSpace(ControlAutomationPeer.CreatePeerForElement(button)?.GetName()), "Page icon lacks an accessible label.");
        }
        void Frame(string name)
        {
            Settle(); if (artifacts is null) return;
            Directory.CreateDirectory(artifacts); using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(artifacts, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        window.Height = 1040;
        Settle();
        var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        scroll.ScrollToHome();
        Settle();
        var pageViewport = window.FindControl<Grid>("PageDropSurface")!;
        var fourthRow = list.ContainerFromIndex(3);
        Check(fourthRow?.TranslatePoint(new Point(0, fourthRow.Bounds.Height), pageViewport)?.Y <= pageViewport.Bounds.Height + 1,
            "Four portrait pages should fit in the tall workspace.");
        var tallRowHeight = list.ContainerFromIndex(0)!.Bounds.Height;
        Frame("page-management");
        window.Width = 1100; window.Height = 650;
        Frame("page-management-compact");
        Check(list.ContainerFromIndex(0)!.Bounds.Height < tallRowHeight, "Thumbnail rows did not shrink with the viewport.");
        var panel = window.FindControl<Border>("PagesPanel")!;
        foreach (var name in new[] { "InsertPagesButton", "MovePageUpButton", "MovePageDownButton", "RemovePageButton" })
        {
            var button = window.FindControl<Button>(name)!;
            var point = button.TranslatePoint(new Point(button.Bounds.Width, button.Bounds.Height), panel)!.Value;
            Check(point.X <= panel.Bounds.Width && point.Y <= panel.Bounds.Height, "Page controls overflow the compact panel.");
        }
        doc.SelectPage(doc.Pages[^1].Id); Click("RemovePageButton"); doc.Undo();
        Check(!doc.IsDirty, "Undo removal failed to restore saved content.");
        var count = doc.Pages.Length;
        while (!doc.Pages.IsEmpty) Click("RemovePageButton");
        Check(window.FindControl<Control>("EmptyCanvas")!.IsVisible && new[] { "InsertPagesButton", "MovePageUpButton", "MovePageDownButton", "RemovePageButton" }
            .All(name => !window.FindControl<Button>(name)!.IsEnabled), "Removing the final page left active page commands or canvas content.");
        for (var i = 0; i < count; i++) doc.Undo();
        Check(!doc.IsDirty && doc.Pages.Select(p => p.Id).SequenceEqual(loaded.Select(p => p.Id)), "Undo did not restore all removed pages in order.");
        window.Close(); Check(!window.IsVisible, "Clean page-management project did not close.");
    }
}

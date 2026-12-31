using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static partial class PageManagementChecks
{
    private static void WaveTwo(PageDocument[] pages, string directory, string? artifacts)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, "wave2")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, "images")).FullName;
        var workspace = Path.Combine(root, "workspace.json");
        File.WriteAllText(workspace, "{\"Projects\":[],\"Tab\":\"properties\"}");
        var project = Path.Combine(root, "chapter.mzk");
        var legacy = Path.Combine(root, "old.moxzk");
        var bytes = pages[0].Artwork.ToArray();
        var names = new[] { "10.png", "2.png", "1.png" };
        var sorted = new[] { "1.png", "2.png", "10.png" };
        var paths = names.Select(name => Path.Combine(folder, name)).ToArray();
        foreach (var path in paths) File.WriteAllBytes(path, bytes);
        File.WriteAllText(Path.Combine(folder, "readme.txt"), "ignore");
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "sub")).FullName, "3.png"), bytes);
        var window = new MainWindow(null, workspace) { Width = 1100, Height = 650 };
        window.Show();
        T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
        void Click(string name) => Find<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Frame(string name)
        {
            Dispatcher.UIThread.RunJobs();
            if (artifacts is null) return;
            Directory.CreateDirectory(artifacts);
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(artifacts, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, PhysicalKey.None, null);
            window.KeyRelease(key, modifiers, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
        }
        IStorageFile Local(string path) => UiPump.Wait(window.StorageProvider.TryGetFileFromPathAsync(path))!;
        void Drop(params IStorageItem[] items)
        {
            Dispatcher.UIThread.RunJobs();
            var canvas = Find<Grid>("CanvasWorkspace");
            var point = canvas.TranslatePoint(new Rect(canvas.Bounds.Size).Center, window)!.Value;
            using var data = new DataTransfer();
            foreach (var item in items) data.Add(DataTransferItem.CreateFile(item));
            window.DragDrop(point, RawDragEventType.DragEnter, data, DragDropEffects.Copy, RawInputModifiers.None);
            Check(Find<Border>("CanvasDropIndicator").IsVisible, "Canvas did not accept drop");
            if (window.Document.Pages.IsEmpty) Frame("canvas-drop");
            window.DragDrop(point, RawDragEventType.Drop, data, DragDropEffects.Copy, RawInputModifiers.None);
            UiPump.Until(() => Find<Button>("OpenProjectButton").IsEnabled);
            Check(!Find<Border>("CanvasDropIndicator").IsVisible, "Canvas drop indicator stayed visible");
        }
        void Finish()
        {
            window.Document.MarkSaved(window.Document.CaptureSnapshot());
            window.Close();
            UiPump.Until(() => !window.IsVisible);
        }

        var doc = window.Document;
        var files = paths.Select(Local).ToArray();
        UiPump.Wait(window.ImportFilesAsync(files, null));
        Check(doc.Pages.Select(p => p.Name).SequenceEqual(sorted), "Picker order differs from numeric order");
        var anchor = doc.Pages[1].Id;
        UiPump.Wait(window.ImportFilesAsync(files, anchor));
        Check(doc.Pages[4].Id == anchor && doc.Pages.Skip(1).Take(3).Select(p => p.Name).SequenceEqual(sorted), "Insert order/anchor");
        doc.Undo(); doc.Undo();
        Drop(files);
        Check(doc.Pages.Select(p => p.Name).SequenceEqual(sorted), "Empty canvas drop order");
        var toggle = Find<Avalonia.Controls.Primitives.ToggleButton>("PagesDockToggle");
        toggle.IsChecked = false;
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Press(Key.F11);
        Check(!Find<Border>("PagesPanel").IsEffectivelyVisible, "Expected hidden panel");
        Drop(UiPump.Wait(window.StorageProvider.TryGetFolderFromPathAsync(folder))!);
        Check(doc.Pages.Length == 6 && doc.Pages.Skip(3).Select(p => p.Name).SequenceEqual(sorted), "Folder drop recursed, ignored F11 or lost sort");
        Press(Key.F11);
        Check(!Find<Border>("PagesPanel").IsEffectivelyVisible, "Pages panel should stay collapsed after F11");
        Drop(files[0]);
        Check(doc.Pages.Length == 7 && doc.Pages[^1].Name == "10.png", "Active canvas did not append");
        UiPump.Wait(window.SaveProjectToAsync(project));
        UiPump.Wait(ProjectFile.SaveAsync(legacy, new ProjectSnapshot(Guid.NewGuid(), 1, [.. pages])));
        Drop(Local(legacy));
        Check(doc.Pages.Length == 3 && doc.Pages[0].Id == pages[0].Id, "Legacy project drop failed");
        Drop(Local(project));
        Check(doc.Pages.Length == 7 && !doc.IsDirty, "Project drop imported as images");
        Finish();
        File.Delete(legacy);
        window = new MainWindow(null, workspace);
        window.Show();
        Check(Find<Button>("EmptyRecentButton").IsVisible, "Recent projects not restored on restart");
        Click("EmptyRecentButton");
        var menu = Find<Button>("EmptyRecentButton").ContextMenu!;
        UiPump.Until(() => menu.Items.OfType<MenuItem>().Any(m => m.Tag is string));
        var entry = menu.Items.OfType<MenuItem>().Single(m => m.Tag is string);
        Check((string)entry.Tag! == project, "Missing project shown or saved path lost");
        Frame("recent-projects");
        menu.Close();
        entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        UiPump.Until(() => !window.Document.Pages.IsEmpty && Find<Button>("OpenProjectButton").IsEnabled);
        var open = Find<Button>("OpenProjectButton");
        menu = open.ContextMenu!;
        menu.Open(open);
        UiPump.Until(() => menu.Items.Count >= 4);
        var clear = menu.Items.OfType<MenuItem>().Last();
        menu.Close();
        clear.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Finish();
        using (var json = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(workspace)))
            Check(json.RootElement.GetProperty("RecentProjects").GetArrayLength() == 0 &&
                json.RootElement.GetProperty("Projects").GetArrayLength() > 0, "Clear recent did not persist or removed zoom memory");

        Check(App.StartupImages([project]).Length == 0 && App.StartupImages([paths[0], project]).Length == 0 &&
            App.StartupImages(["--gpu-worker", "a.png"]).Length == 0 && App.StartupImages(["FILE.WEBP"]).Length == 1, "Startup args");
        window = new MainWindow { PendingImages = App.StartupImages(paths) };
        window.Show();
        UiPump.Until(() => window.Document.Pages.Length == 3 && Find<Button>("ImportButton").IsEnabled);
        Check(window.Document.Pages.Select(p => p.Name).SequenceEqual(sorted), "Open with order");
        Finish();
        Console.WriteLine("PASS: picker, insert, empty/active/F11 canvas, top-level folder, project drops, recent menu and startup images.");

        using var client = new HttpClient();
        window = new MainWindow(new TranslationSettingsStore(Path.Combine(root, "settings")), new GoogleApiClient(client))
            { Width = 1100, Height = 740 };
        window.Show();
        doc = window.Document;
        var painted = pages[0] with { Paint = [new PaintTile(0, 0, Tile())] };
        static byte[] Tile()
        {
            using var bitmap = new SKBitmap(256, 256);
            bitmap.Erase(SKColors.Transparent);
            bitmap.SetPixel(0, 0, SKColors.Red);
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return encoded.ToArray();
        }
        var originals = new[] { painted, pages[1], pages[2], Page(4) };
        window.AddImages(originals.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToArray());
        doc.MarkSaved(doc.CaptureSnapshot());
        var list = Find<ListBox>("PageList");
        var replacement = Path.Combine(root, "new.png");
        using (var bitmap = new SKBitmap(360, 480))
        {
            bitmap.Erase(SKColors.Orange);
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(replacement, encoded.ToArray());
        }
        doc.SelectRegion(painted.Regions[0].Id);
        var target = doc.CaptureOcrTarget()!;
        var operation = window.ReplaceArtworkAsync(painted, Local(replacement));
        UiPump.Until(() => Find<Border>("ClosePrompt").IsVisible);
        Frame("replace-artwork");
        Click("KeepEditingButton");
        Check(!UiPump.Wait(operation) && !doc.IsDirty, "Cancel changed artwork");
        operation = window.ReplaceArtworkAsync(painted, Local(replacement));
        UiPump.Until(() => Find<Border>("ClosePrompt").IsVisible);
        Click("DiscardButton");
        Check(UiPump.Wait(operation) && doc.SelectedPage is { } changed && changed.Id == painted.Id &&
            changed.Texts == painted.Texts && changed.Regions == painted.Regions && changed.Patches == painted.Patches &&
            changed.Paint == painted.Paint && !doc.IsCurrentOcrTarget(target) && changed.Name == "new.png" &&
            changed.Artwork.Span.SequenceEqual(File.ReadAllBytes(replacement)), "Replacement lost layers, page identity or kept stale OCR");
        void CheckThumbnail(bool orange)
        {
            Dispatcher.UIThread.RunJobs();
            UiPump.Until(() => window.ImagesIdle);
            var source = list.ContainerFromIndex(0)!.GetVisualDescendants().OfType<Image>().Single().Source as Bitmap;
            using var png = new MemoryStream();
            source!.Save(png, PngBitmapEncoderOptions.Default);
            using var image = SKBitmap.Decode(png.ToArray());
            Check((image.GetPixel(12, 12).Blue < 10) == orange, "Thumbnail cache kept old pixels");
        }
        CheckThumbnail(true);
        Frame("replaced");
        doc.Undo(); CheckThumbnail(false);
        Check(!doc.IsDirty && doc.SelectedPage == painted, "Undo did not restore original artwork");
        doc.Redo(); CheckThumbnail(true);
        var replacedPath = Path.Combine(root, "replaced.mzk");
        UiPump.Wait(ProjectFile.SaveAsync(replacedPath, doc.CaptureSnapshot()));
        var restored = UiPump.Wait(ProjectFile.LoadAsync(replacedPath)).Pages[0];
        Check(restored.Artwork.Span.SequenceEqual(File.ReadAllBytes(replacement)) && restored.Patches.Length == 1 &&
            restored.Paint.Length == 1 && restored.Regions.SequenceEqual(painted.Regions), "Replaced page roundtrip");
        doc.Undo();
        using (var small = new SKBitmap(220, 330))
        using (var encoded = small.Encode(SKEncodedImageFormat.Png, 100))
            File.WriteAllBytes(replacement, encoded.ToArray());
        operation = window.ReplaceArtworkAsync(painted, Local(replacement));
        UiPump.Until(() => Find<Border>("ClosePrompt").IsVisible);
        Check(Find<TextBlock>("ClosePromptMessage").Text!.Contains("220×330"), "Missing size warning");
        Click("DiscardButton");
        Check(UiPump.Wait(operation) && doc.SelectedPage!.PixelWidth == 220 && doc.SelectedPage.Patches.IsEmpty &&
            doc.SelectedPage.Texts.IsEmpty, "Size mismatch retained out-of-range layers");
        doc.Undo();
        Check(doc.Pages.SequenceEqual(originals) && !doc.IsDirty, "Undo size mismatch");

        void SelectRow(int index, RawInputModifiers modifiers)
        {
            list.ScrollIntoView(list.Items[index]!);
            Dispatcher.UIThread.RunJobs();
            var row = list.ContainerFromIndex(index)!;
            var point = row.TranslatePoint(new Rect(row.Bounds.Size).Center, window)!.Value;
            window.MouseDown(point, MouseButton.Left, modifiers);
            window.MouseUp(point, MouseButton.Left, modifiers);
            Dispatcher.UIThread.RunJobs();
        }
        SelectRow(1, RawInputModifiers.None);
        SelectRow(2, RawInputModifiers.Control);
        Check(list.SelectedItems!.Count == 2 && !Find<Button>("ReplaceArtworkButton").IsEnabled, "Ctrl multi-select failed");
        Frame("multiple-pages");
        Click("MovePageUpButton");
        Check(doc.Pages.SequenceEqual([pages[1], pages[2], painted, originals[3]]) && list.SelectedItems.Count == 2, "Bulk move");
        doc.Undo(); Check(doc.Pages.SequenceEqual(originals) && !doc.IsDirty, "Bulk move not atomic");
        doc.Redo();
        list.Focus();
        Press(Key.Delete);
        Check(doc.Pages.SequenceEqual([painted, originals[3]]), "Bulk delete");
        doc.Undo();
        Check(doc.Pages.Length == 4, "Undo bulk delete");
        doc.Undo();
        SelectRow(1, RawInputModifiers.None);
        SelectRow(2, RawInputModifiers.Shift);
        Check(list.SelectedItems.Count == 2, "Shift multi-select failed");
        void DragGroup()
        {
            list.ScrollIntoView(list.Items[0]!);
            Dispatcher.UIThread.RunJobs();
            var point = list.ContainerFromIndex(0)!.TranslatePoint(new Point(12, 3), window)!.Value;
            using var data = new DataTransfer();
            var item = new DataTransferItem();
            item.Set(DataFormat.CreateStringApplicationFormat("Moxzk.Page"), $"{doc.DocumentId:N}:{pages[1].Id:N},{pages[2].Id:N}");
            data.Add(item);
            window.DragDrop(point, RawDragEventType.DragEnter, data, DragDropEffects.Move, RawInputModifiers.None);
            window.DragDrop(point, RawDragEventType.Drop, data, DragDropEffects.Move, RawInputModifiers.None);
        }
        DragGroup();
        Check(doc.Pages.SequenceEqual([pages[1], pages[2], painted, originals[3]]), "Drag multi-select failed");
        doc.Undo();
        Check(!doc.IsDirty, "Bulk drag was not one Undo");

        SelectRow(0, RawInputModifiers.None);
        SelectRow(2, RawInputModifiers.Control);
        Press(Key.Down, RawInputModifiers.Alt);
        Check(doc.Pages.SequenceEqual([pages[1], painted, originals[3], pages[2]]) &&
            list.SelectedItems.Count == 2, "Alt+Down lost disjoint selection or changed relative order");
        doc.Undo();
        Check(doc.Pages.SequenceEqual(originals) && !doc.IsDirty, "Undo disjoint move");
        SelectRow(1, RawInputModifiers.None);
        SelectRow(2, RawInputModifiers.Control);
        var pending = new TaskCompletionSource<WorkflowPayload?>(TaskCreationOptions.RunContinuationsAsynchronously);
        window.AutomationPrepareOverride = (_, _, _) => pending.Task;
        var work = window.StartAutomationAsync(new HashSet<Guid> { painted.Id }, WorkflowRecipe.DetectOnly, inWorkspace: true);
        UiPump.Until(() => window.AutomationRun?.Jobs.Single().State == WorkflowJobState.Running);
        var revision = doc.Revision;
        foreach (var name in new[] { "MovePageUpButton", "MovePageDownButton", "RemovePageButton", "ReplaceArtworkButton", "InsertPagesButton" })
        {
            Check(!Find<Button>(name).IsEnabled, "Enabled during guided lock: " + name);
            Click(name);
        }
        list.Focus();
        Press(Key.Up, RawInputModifiers.Alt);
        Press(Key.Down, RawInputModifiers.Alt);
        Press(Key.Delete);
        DragGroup();
        Check(doc.Revision == revision && doc.Pages.SequenceEqual(originals) && !Find<Border>("PageDropMarker").IsVisible,
            "Guided page lock bypassed through buttons/keys/drag");
        pending.SetResult(null);
        UiPump.Wait(work);
        Check(Find<Button>("RemovePageButton").IsEnabled, "Page lock not released");
        Finish();
        Console.WriteLine("PASS: artwork replacement, warnings, thumbnail invalidation, grouped page edits, guided page locking and Undo/Redo.");
    }
}

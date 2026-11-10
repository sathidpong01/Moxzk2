using System.IO.Compression;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation.Peers;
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

internal static class LayerChecks
{
    private static readonly string[] Commands = ["BringToFrontButton", "BringForwardButton", "SendBackwardButton", "SendToBackButton"];
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
    private static void Click(MainWindow window, Control control)
    {
        Dispatcher.UIThread.RunJobs();
        Check(control.IsEffectivelyEnabled, "Disabled layer control: " + control.Name);
        Check(control.IsEffectivelyVisible, "Hidden layer control: " + control.Name);
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseMove(new Point(4, 4)); window.MouseMove(point); Dispatcher.UIThread.RunJobs();
        window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Dispatcher.UIThread.RunJobs();
    }
    private static byte[] Png(Bitmap bitmap)
    { using var data = new MemoryStream(); bitmap.Save(data, PngBitmapEncoderOptions.Default); return data.ToArray(); }
    private static bool HasInk(SKBitmap bitmap, Rect bounds, SKColor color)
    {
        var count = 0;
        for (var y = Math.Max(0, (int)bounds.Top); y < Math.Min(bitmap.Height, (int)bounds.Bottom); y++)
            for (var x = Math.Max(0, (int)bounds.Left); x < Math.Min(bitmap.Width, (int)bounds.Right); x++)
            {
                var pixel = bitmap.GetPixel(x, y);
                if (Math.Abs(pixel.Red - color.Red) < 30 && Math.Abs(pixel.Green - color.Green) < 30 && Math.Abs(pixel.Blue - color.Blue) < 30 && ++count > 30) return true;
            }
        return false;
    }

    public static void Run(string? artifacts)
    {
        using var artwork = new SKBitmap(480, 640); artwork.Erase(SKColors.White);
        using var png = artwork.Encode(SKEncodedImageFormat.Png, 100);
        var red = new TextObject(Guid.NewGuid(), 60, 90, 360, 140, Text: "MMMM", FontSize: 64, Color: 0xFFFF0000);
        var green = red with { Id = Guid.NewGuid(), Color = 0xFF008000, Source = "STANDALONE" };
        var blue = red with { Id = Guid.NewGuid(), Color = 0xFF0000FF };
        using var repair = new SKBitmap(12, 12); repair.Erase(SKColors.Gray);
        using var repairPng = repair.Encode(SKEncodedImageFormat.Png, 100);
        var first = new PageDocument(Guid.NewGuid(), "same.png", png.ToArray(), 480, 640, [red, green, blue])
        {
            Regions = [new(Guid.NewGuid(), 50, 80, 380, 150, "FIRST", red.Id), new(Guid.NewGuid(), 50, 250, 380, 150, "SECOND", blue.Id)],
            Patches = [new(Guid.NewGuid(), 10, 10, 12, 12, repairPng.ToArray())]
        };
        var second = first with { Id = Guid.NewGuid(), Texts = [red with { Id = Guid.NewGuid(), Source = "OTHER" }], Regions = [], Patches = [] };
        var doc = new EditorDocument(); doc.LoadProject([first, second]); doc.SelectText(red.Id);
        var translation = doc.CaptureTranslationTarget()!; var ocr = doc.CaptureOcrTarget()!;
        var clean = doc.CaptureCleanTarget()!; var detection = new DetectionTarget(doc.DocumentId, first);
        var revision = doc.Revision;
        doc.SelectText(Guid.NewGuid()); doc.ArrangeSelectedTexts(LayerMove.Backward); doc.ArrangeSelectedTexts(LayerMove.Back);
        Check(doc.Revision == revision && !doc.CanUndo && !doc.IsDirty, "Invalid/boundary layer movement created history.");
        doc.BeginEdit(); doc.UpdateText(red with { Text = "typed" }); doc.ArrangeSelectedTexts(LayerMove.Front);
        doc.Undo(); Check(doc.SelectedText?.Text == "typed" && doc.Pages[0].Texts[0].Id == red.Id, "Layer Undo consumed pending typing.");
        doc.Undo(); Check(doc.Pages.SequenceEqual(new[] { first, second }) && !doc.IsDirty, "Typing and layer history were not separate.");
        doc.ArrangeSelectedTexts(LayerMove.Forward);
        Check(doc.Pages[0].Texts.Select(t => t.Id).SequenceEqual(new[] { green.Id, red.Id, blue.Id }), "Bring forward skipped a layer.");
        doc.ArrangeSelectedTexts(LayerMove.Front);
        Check(doc.SelectedTextId == red.Id && doc.Pages[0].Texts.SequenceEqual(new[] { green, blue, red }) && doc.Pages[1] == second &&
            doc.Pages[0].Regions == first.Regions && doc.Pages[0].Patches == first.Patches && doc.Pages[0].Artwork.Equals(first.Artwork),
            "Layer movement changed source order, content, identities, geometry, patches, artwork or another page.");
        Check(doc.IsCurrentTranslationTarget(translation) && doc.IsCurrentOcrTarget(ocr) && doc.IsCurrentCleanTarget(clean) && doc.IsCurrentDetectionTarget(detection),
            "Layer arrangement invalidated independent processing inputs.");
        doc.Undo(); Check(doc.Pages[0].Texts[1].Id == red.Id, "Layer Undo did not restore its one-step order.");
        doc.Redo(); Check(doc.Pages[0].Texts[2].Id == red.Id, "Layer Redo failed.");
        Check(doc.TryApplyTranslation(translation, "translated") && doc.Pages[0].Texts[2].Text == "translated" && doc.Pages[0].Texts[2].Color == red.Color,
            "A captured translation was redirected after layer movement.");
        doc.Undo(); doc.RemovePage(first.Id); doc.Undo();
        Check(doc.Pages[0].Texts.Select(t => t.Id).SequenceEqual(new[] { green.Id, blue.Id, red.Id }), "Page removal/Undo lost arranged layers.");

        var directory = Path.Combine(Path.GetTempPath(), "moxzk-layers-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var window = new MainWindow { Width = 1100, Height = 650 };
        try
        {
            var old = first;
            var legacy = Path.Combine(directory, "old-v3.moxzk"); UiPump.Wait(ProjectFile.SaveAsync(legacy, new(Guid.NewGuid(), 0, [old])));
            using (var archive = ZipFile.Open(legacy, ZipArchiveMode.Update))
            {
                var entry = archive.GetEntry("project.json")!;
                JsonNode root; using (var reader = new StreamReader(entry.Open())) root = JsonNode.Parse(reader.ReadToEnd())!;
                root["version"] = 4; root.AsObject().Remove("story");
                for (var i = 0; i < 3; i++) root["pages"]![0]!["texts"]![i]!["layerNumber"] = i + 1;
                entry.Delete();
                using var writer = new StreamWriter(archive.CreateEntry("project.json").Open()); writer.Write(root.ToJsonString());
            }
            var loadedOld = UiPump.Wait(ProjectFile.LoadAsync(legacy)).Pages;
            Check(loadedOld[0].Texts.SequenceEqual(old.Texts), "Opening the numbered v4 prototype changed actual text fields.");
            var oldDoc = new EditorDocument(); oldDoc.LoadProject(loadedOld); oldDoc.SelectText(blue.Id); oldDoc.ArrangeSelectedTexts(LayerMove.Back);
            Check(oldDoc.Pages[0].Texts.Select(t => t.Id).SequenceEqual(new[] { blue.Id, red.Id, green.Id }), "Old v4 text order did not move correctly.");
            oldDoc.Undo(); Check(!oldDoc.IsDirty && oldDoc.Pages[0].Texts.SequenceEqual(old.Texts), "Legacy project arrangement could not Undo cleanly.");
            using (var archive = ZipFile.Open(legacy, ZipArchiveMode.Update))
            {
                var entry = archive.GetEntry("project.json")!;
                JsonNode root; using (var reader = new StreamReader(entry.Open())) root = JsonNode.Parse(reader.ReadToEnd())!;
                root["version"] = 3; root["pages"]![0]!["texts"] = null; entry.Delete();
                using var writer = new StreamWriter(archive.CreateEntry("project.json").Open()); writer.Write(root.ToJsonString());
            }
            try { UiPump.Wait(ProjectFile.LoadAsync(legacy)); throw new InvalidOperationException("Malformed old text collection was accepted."); }
            catch (InvalidDataException) { }
            window.Show(); Dispatcher.UIThread.RunJobs();
            Check(Commands.All(n => !window.FindControl<Button>(n)!.IsEnabled), "Empty workspace enabled layer commands.");
            window.AddImages(new[] { first, second }.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToArray());
            doc = window.Document; doc.MarkSaved(doc.CaptureSnapshot());
            var list = window.FindControl<ListBox>("ObjectPicker")!; var canvas = window.FindControl<PageCanvas>("Canvas")!;
            void Button(string name) => Click(window, window.FindControl<Button>(name)!);
            void Select(Guid id)
            {
                var index = list.Items.OfType<TextListEntry>().ToList().FindIndex(i => i.Id == id);
                list.ScrollIntoView(list.Items[index]!); Dispatcher.UIThread.RunJobs(); Click(window, list.ContainerFromIndex(index)!);
            }
            void Shortcut(Key key, RawInputModifiers modifiers)
            { window.KeyPress(key, modifiers, PhysicalKey.None, null); window.KeyRelease(key, modifiers, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs(); }
            void CanvasInk(SKColor color)
            {
                Dispatcher.UIThread.RunJobs(); using var frame = window.CaptureRenderedFrame()!; using var pixels = SKBitmap.Decode(Png(frame));
                var topLeft = canvas.TranslatePoint(canvas.PageToScreen(new Point(red.X + 12, red.Y + 12)), window)!.Value;
                var bottomRight = canvas.TranslatePoint(canvas.PageToScreen(new Point(red.X + red.Width - 12, red.Y + red.Height - 12)), window)!.Value;
                Check(HasInk(pixels, new(topLeft, bottomRight), color), "Canvas did not draw the expected frontmost lettering color.");
            }
            Button("LayersTab");
            Check(list.Items.OfType<TextListEntry>().Where(i => !i.IsRegion).Select(i => i.Id).SequenceEqual(new[] { blue.Id, green.Id, red.Id }),
                "Layer list did not display frontmost lettering first.");
            string[] Labels() => list.Items.OfType<TextListEntry>().Where(i => !i.IsRegion).Select(i => i.Label).ToArray();
            var named = first with { Texts = [red with { Text = "สวัสดีครับ" }, green with { Text = "ขอบคุณ" }, blue with { Text = "แล้วพบกัน" }] };
            doc.LoadProject([named, second]);
            Check(Labels().SequenceEqual(new[] { "แล้วพบกัน", "ขอบคุณ", "สวัสดีครับ" }), "Layer rows did not show actual lettering content.");
            Select(blue.Id); Button("SendToBackButton");
            Check(Labels().SequenceEqual(new[] { "ขอบคุณ", "สวัสดีครับ", "แล้วพบกัน" }) && list.SelectedIndex == 4 && doc.SelectedTextId == blue.Id,
                "Sending a frame to the back did not move its actual content row to the bottom.");
            var movedPath = Path.Combine(directory, "text3-back.moxzk"); UiPump.Wait(ProjectFile.SaveAsync(movedPath, doc.CaptureSnapshot()));
            Check(UiPump.Wait(ProjectFile.LoadAsync(movedPath)).Pages[0].Texts.Reverse().Select(t => t.Text).SequenceEqual(new[] { "ขอบคุณ", "สวัสดีครับ", "แล้วพบกัน" }),
                "Saving the requested move lost its content row order.");
            if (artifacts is not null)
            {
                Directory.CreateDirectory(artifacts); Dispatcher.UIThread.RunJobs();
                using var movedFrame = window.CaptureRenderedFrame()!; movedFrame.Save(Path.Combine(artifacts, "layers-content-order.png"), PngBitmapEncoderOptions.Default);
            }
            Button("UndoButton"); Check(Labels().SequenceEqual(new[] { "แล้วพบกัน", "ขอบคุณ", "สวัสดีครับ" }), "Undo did not restore content layer rows.");
            Button("RedoButton"); Check(Labels()[^1] == "แล้วพบกัน", "Redo changed the moved row caption.");
            Button("UndoButton");
            var longText = string.Concat(Enumerable.Repeat("ทดสอบข้อความยาว กิ๊ง 👩🏽‍💻\n", 15));
            Select(blue.Id); doc.UpdateText(doc.SelectedText! with { Text = longText });
            var longRow = list.Items.OfType<TextListEntry>().Single(i => i.Id == blue.Id);
            Check(longRow.Label.EndsWith('…') && !longRow.Label.Contains('\n') && longRow.FullText == longText && ((TextListEntry)list.SelectedItem!).Id == blue.Id,
                "Live content changes did not refresh the one-line caption, full tooltip or stable selection.");
            Select(first.Regions[0].Id); Button("PropertiesTab");
            window.FindControl<TextBox>("SourceText")!.Text = "ต้นฉบับใหม่\nบรรทัดสอง";
            Button("LayersTab");
            Check(list.Items.OfType<TextListEntry>().Single(i => i.Id == first.Regions[0].Id).Label == "ต้นฉบับ · ต้นฉบับใหม่ บรรทัดสอง", "Source captions did not refresh from accepted source.");
            Select(blue.Id); Button("PropertiesTab"); window.FindControl<TextBox>("TranslationText")!.Text = ""; Button("LayersTab");
            Check(list.Items.OfType<TextListEntry>().Single(i => i.Id == blue.Id).Label == "ข้อความว่าง", "Blank lettering has no clear fallback caption.");
            doc.Undo(); Select(blue.Id); Dispatcher.UIThread.RunJobs();
            var labelControl = list.ContainerFromIndex(list.SelectedIndex)!.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == longRow.Label);
            Check(labelControl.TextTrimming == Avalonia.Media.TextTrimming.CharacterEllipsis && labelControl.TextWrapping == Avalonia.Media.TextWrapping.NoWrap &&
                labelControl.Bounds.Width < 310, "Long layer captions do not fit the compact row with ellipsis.");
            if (artifacts is not null)
            { using var captionFrame = window.CaptureRenderedFrame()!; captionFrame.Save(Path.Combine(artifacts, "layers-content-ellipsis.png"), PngBitmapEncoderOptions.Default); }
            doc.LoadProject([first, second]);
            Select(first.Regions[0].Id);
            Check(Commands.All(n => !window.FindControl<Button>(n)!.IsEnabled), "Selecting a linked source region enabled lettering arrangement.");
            Select(red.Id); Check(!window.FindControl<Button>("SendToBackButton")!.IsEnabled && window.FindControl<Button>("BringForwardButton")!.IsEnabled, "Backmost command states are wrong.");
            CanvasInk(SKColors.Blue); Button("BringForwardButton");
            Check(doc.SelectedTextId == red.Id && doc.Pages[0].Texts[1].Id == red.Id && ((TextListEntry)list.SelectedItem!).Id == red.Id,
                "One-step arrangement lost object/list selection.");
            Button("BringToFrontButton"); CanvasInk(SKColors.Red);
            Check(!window.FindControl<Button>("BringToFrontButton")!.IsEnabled && window.FindControl<Button>("SendBackwardButton")!.IsEnabled, "Frontmost command states are wrong.");
            canvas.Focus(); var grab = canvas.TranslatePoint(canvas.PageToScreen(new Point(100, 120)), window)!.Value;
            window.MouseDown(grab, MouseButton.Left); window.MouseUp(grab, MouseButton.Left);
            Check(doc.SelectedTextId == red.Id, "Canvas hit testing ignored the new layer order.");
            Button("UndoButton"); CanvasInk(SKColors.Blue); Button("RedoButton"); CanvasInk(SKColors.Red);
            Button("SendBackwardButton"); CanvasInk(SKColors.Blue); Button("SendToBackButton");
            Check(doc.Pages[0].Texts[0].Id == red.Id, "Send to back failed.");
            list.Focus(); Shortcut(Key.Up, RawInputModifiers.Alt | RawInputModifiers.Shift);
            Check(doc.Pages[0].Texts[^1].Id == red.Id, "List-scoped Alt+Shift+Up did not bring to front.");
            Shortcut(Key.Down, RawInputModifiers.Alt); Check(doc.Pages[0].Texts[1].Id == red.Id, "List-scoped Alt+Down did not step backwards.");
            Shortcut(Key.Down, RawInputModifiers.Alt | RawInputModifiers.Shift); Check(doc.Pages[0].Texts[0].Id == red.Id, "List-scoped Alt+Shift+Down did not send to back.");
            Shortcut(Key.Up, RawInputModifiers.Alt); Check(doc.Pages[0].Texts[1].Id == red.Id, "List-scoped Alt+Up did not step forwards.");
            Button("PropertiesTab"); window.FindControl<TextBox>("SourceText")!.Focus();
            var order = doc.Pages[0].Texts; Shortcut(Key.Up, RawInputModifiers.Alt);
            Check(doc.Pages[0].Texts == order && doc.Pages[0].Id == first.Id, "Layer shortcut leaked into text input or page management.");
            canvas.Focus(); Shortcut(Key.Down, RawInputModifiers.Alt); Check(doc.Pages[0].Texts == order, "Layer shortcuts became global canvas shortcuts.");
            Button("LayersTab");
            Check(window.FindControl<Grid>("LayersPane")!.IsVisible, "Layers tab did not reopen after editing source.");
            Button("BringToFrontButton");
            Check(doc.Pages[0].Texts[^1].Id == red.Id, "Final bring-to-front did not arrange lettering.");
            var arranged = doc.CaptureSnapshot();
            Check(arranged.Pages[0].Regions == first.Regions && arranged.Pages[0].Patches == first.Patches && arranged.Pages[1] == second,
                "Window arrangement changed independent content or another page.");
            if (artifacts is not null)
            {
                Directory.CreateDirectory(artifacts); Dispatcher.UIThread.RunJobs();
                foreach (var name in Commands)
                {
                    var button = window.FindControl<Button>(name)!; var point = button.TranslatePoint(default, window)!.Value;
                    Check(ToolTip.GetTip(button) is not null && !string.IsNullOrWhiteSpace(ControlAutomationPeer.CreatePeerForElement(button)?.GetName()), "Layer icon lacks a tooltip or accessible name.");
                    Check(point.X >= 0 && point.Y >= 0 && point.X + button.Bounds.Width <= window.Bounds.Width && point.Y + button.Bounds.Height <= window.Bounds.Height, "Layer toolbar clipped at 1100x650.");
                }
                using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(artifacts, "layers-compact.png"), PngBitmapEncoderOptions.Default);
            }
            var path = Path.Combine(directory, "layers.moxzk"); UiPump.Wait(window.SaveProjectToAsync(path));
            using (var archive = ZipFile.OpenRead(path))
            using (var reader = new StreamReader(archive.GetEntry("project.json")!.Open()))
            { var json = JsonNode.Parse(reader.ReadToEnd())!; Check(json["version"]!.GetValue<int>() == 8 && !json.ToJsonString().Contains("layerNumber", StringComparison.Ordinal), "Saving still writes unused layer numbering metadata."); }
            UiPump.Wait(window.OpenProjectFromAsync(path));
            Check(doc.Pages[0].Texts.SequenceEqual(arranged.Pages[0].Texts) && doc.Pages[0].Regions.SequenceEqual(first.Regions), "Save/open lost arranged layers or source order.");
            Button("LayersTab");
            Check(Labels().SequenceEqual(doc.Pages[0].Texts.Reverse().Select(t => t.Text)), "Save/open lost the actual content captions.");
            using var image = new Bitmap(new MemoryStream(first.Artwork.ToArray()));
            using var rendered = PageExport.Render(doc.Pages[0], image); using var renderedPixels = SKBitmap.Decode(Png(rendered));
            Check(HasInk(renderedPixels, new(60, 90, 360, 140), SKColors.Red) && !HasInk(renderedPixels, new(60, 90, 360, 140), SKColors.Blue), "Page export ignored front-to-back order.");
            var exported = Path.Combine(directory, "layers.png"); UiPump.Wait(PageExport.PngAsync(exported, doc.Pages[0], image));
            Check(File.ReadAllBytes(exported).SequenceEqual(Png(rendered)), "PNG differed from the arranged render.");
            using var otherImage = new Bitmap(new MemoryStream(second.Artwork.ToArray()));
            var zip = Path.Combine(directory, "layers.zip");
            UiPump.Wait(PageExport.ZipAsync(zip, doc.Pages, new Dictionary<Guid, Bitmap> { [first.Id] = image, [second.Id] = otherImage }));
            using (var archive = ZipFile.OpenRead(zip))
            using (var entry = archive.Entries[0].Open())
            using (var data = new MemoryStream())
            { entry.CopyTo(data); Check(data.ToArray().SequenceEqual(Png(rendered)), "ZIP lost arranged lettering order."); }
            Button("LayersTab"); doc.SelectPage(second.Id); doc.SelectText(second.Texts[0].Id);
            Check(Commands.All(n => !window.FindControl<Button>(n)!.IsEnabled), "Single lettering page enabled arrangement.");
            doc.SelectText(null); Check(Commands.All(n => !window.FindControl<Button>(n)!.IsEnabled), "Cleared selection enabled arrangement.");
            Console.WriteLine("PASS: front/back lettering order, pointer/list keyboard scope, selection and boundary states, separate typing/history, unchanged source/processing targets, actual canvas pixels/hit test, project roundtrip, exact PNG/ZIP and compact accessible controls.");
        }
        finally
        {
            window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); Dispatcher.UIThread.RunJobs();
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) ||
                !Path.GetFileName(directory).StartsWith("moxzk-layers-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe layer fixture cleanup.");
            Directory.Delete(directory, true);
        }
    }
}

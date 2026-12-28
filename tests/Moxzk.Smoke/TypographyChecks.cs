using System.IO.Compression;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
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

internal static class TypographyChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }

    public static void Run(string? artifacts)
    {
        using var image = new SKBitmap(900, 1200); image.Erase(SKColors.White);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        var original = encoded.ToArray();
        var source = new TextObject(Guid.NewGuid(), 30, 30, 300, 180, Text: "ต้นแบบ", FontSize: 28,
            LineSpacing: 140, Bold: true, Alignment: ParagraphAlignment.Right, Color: 0xFF123456, Italic: true, Underline: true,
            OutlineWidth: 2.5, OutlineColor: 0xFF000000);
        var target = new TextObject(Guid.NewGuid(), 360, 80, 320, 200, Text: "สวัสดี", FontSize: 20);
        var region = new SourceRegion(Guid.NewGuid(), 365, 85, 290, 170, "Hello", target.Id);
        var first = new PageDocument(Guid.NewGuid(), "01.png", original, 900, 1200, [source, target]) { Regions = [region] };
        var second = new PageDocument(Guid.NewGuid(), "02.png", original, 900, 1200,
            [target with { Id = Guid.NewGuid(), Text = "หน้าถัดไป", Source = "Next page" }]);
        var doc = new EditorDocument(); doc.LoadProject([first, second]);
        Check(doc.ApplySelectedTypography(true) == 0 && !doc.CanUndo, "No selection created a typography edit.");
        doc.SelectText(source.Id);
        var contextBefore = PageTranslation.SourceStamp(first);
        Check(doc.ApplySelectedTypography(false) == 1, "Current-page typography count was wrong.");
        var styled = target with { FontFamily = source.FontFamily, FontSize = source.FontSize, LineSpacing = source.LineSpacing,
            Bold = source.Bold, Italic = source.Italic, Underline = source.Underline, Alignment = source.Alignment, Color = source.Color,
            OutlineWidth = source.OutlineWidth, OutlineColor = source.OutlineColor };
        Check(doc.Pages[0].Texts.SequenceEqual(new[] { source, styled }) && doc.Pages[1] == second &&
            doc.Pages[0].Regions == first.Regions && doc.Pages[0].Patches == first.Patches &&
            doc.Pages[0].Artwork.Equals(first.Artwork) && PageTranslation.SourceStamp(doc.Pages[0]) == contextBefore,
            "Typography changed content, geometry, order, links, artwork or context dependencies.");
        doc.Undo(); Check(!doc.IsDirty && !doc.CanUndo && doc.Pages[0] == first, "Page typography did not Undo in one step.");
        doc.Redo(); var revision = doc.Revision;
        Check(doc.ApplySelectedTypography(false) == 0 && doc.Revision == revision, "Identical typography created history.");
        doc.Undo(); Check(doc.CanRedo && doc.ApplySelectedTypography(false) == 1 && !doc.CanRedo, "New typography did not replace redo history.");
        doc.Undo();
        Check(doc.ApplySelectedTypography(true) == 2 && doc.Pages[1].Texts[0].FontSize == source.FontSize,
            "Project scope did not include the next page.");
        doc.Undo(); Check(!doc.IsDirty && !doc.CanUndo && doc.Pages[1] == second, "Project typography was not atomic.");

        var window = new MainWindow { Width = 1100, Height = 650 };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs();
            var command = window.FindControl<Button>("ApplyAllButton")!;
            Check(!command.IsEnabled, "Empty workspace enabled typography propagation.");
            window.AddImages(new[] { first, second }.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToArray());
            doc = window.Document; doc.SelectText(source.Id); Dispatcher.UIThread.RunJobs();
            Check(command.IsEnabled && new ButtonAutomationPeer(command).GetName().Contains("ใช้รูปแบบข้อความที่เลือก"),
                "Selected lettering did not enable accessible typography action.");
            void Click(Button button)
            {
                UiPump.Reveal(button);
                Dispatcher.UIThread.RunJobs();
                var root = TopLevel.GetTopLevel(button)!;
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), root)!.Value;
                root.MouseMove(point); Dispatcher.UIThread.RunJobs();
                root.MouseDown(point, MouseButton.Left); root.MouseUp(point, MouseButton.Left); Dispatcher.UIThread.RunJobs();
            }
            foreach (var name in new[] { "ItalicButton", "UnderlineButton", "FloatingItalicButton", "FloatingUnderlineButton" })
            {
                var toggle = window.FindControl<ToggleButton>(name)!;
                Check(toggle.IsChecked == true, "Style toggle did not reflect selected lettering: " + name);
                Click(toggle);
                Check(toggle.IsChecked == false && (name.Contains("Italic") ? !doc.SelectedText!.Italic : !doc.SelectedText!.Underline),
                    "Style toggle did not change document text: " + name);
                doc.Undo(); Check(doc.SelectedText == source && toggle.IsChecked == true, "Style toggle was not one Undo step: " + name);
                doc.Redo(); Check(toggle.IsChecked == false, "Style toggle did not Redo: " + name);
                doc.Undo();
            }
            Check(window.FindControl<ToggleButton>("ItalicButton")!.IsChecked == window.FindControl<ToggleButton>("FloatingItalicButton")!.IsChecked &&
                window.FindControl<ToggleButton>("UnderlineButton")!.IsChecked == window.FindControl<ToggleButton>("FloatingUnderlineButton")!.IsChecked,
                "Floating and inspector formatting drifted.");
            Click(command);
            Check(command.Flyout!.IsOpen, "Typography scope popover did not open.");
            var pageButton = window.FindControl<Button>("ApplyStylePageButton")!;
            var popup = TopLevel.GetTopLevel(pageButton)!;
            Check(pageButton.Bounds.Width > 0 && pageButton.Bounds.Bottom <= popup.Bounds.Height,
                "Typography choices did not fit the compact workspace.");
            if (artifacts is not null)
            {
                Directory.CreateDirectory(artifacts);
                using var frame = popup.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(artifacts, "typography-scope.png"), PngBitmapEncoderOptions.Default);
            }
            var beforeDismiss = doc.Revision;
            popup.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            popup.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs();
            Check(!command.Flyout.IsOpen && doc.Revision == beforeDismiss, "Dismissing scope changed the document.");
            Click(command);
            Click(pageButton);
            Check(!command.Flyout.IsOpen && doc.Pages[0].Texts[1] == styled && doc.Pages[1] == second,
                "Pointer current-page scope did not apply exactly once or changed another page.");
            doc.Undo();
            Click(command);
            var all = window.FindControl<Button>("ApplyStyleProjectButton")!; all.Focus();
            popup = TopLevel.GetTopLevel(all)!;
            popup.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null);
            popup.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs();
            Check(doc.Pages[1].Texts[0] is { Bold: true, Italic: true, Underline: true } && doc.Pages[1].Texts[0].Color == source.Color,
                "Keyboard project scope failed.");
            if (artifacts is not null)
            {
                var project = Path.Combine(artifacts, "typography.moxzk");
                UiPump.Wait(ProjectFile.SaveAsync(project, doc.CaptureSnapshot()));
                var loaded = UiPump.Wait(ProjectFile.LoadAsync(project));
                Check(loaded.Pages[0].Texts.SequenceEqual(doc.Pages[0].Texts) && loaded.Pages[1].Texts.SequenceEqual(doc.Pages[1].Texts),
                    "Saving/reopening lost propagated typography.");
                for (var version = 1; version <= 7; version++)
                {
                    var legacy = Path.Combine(artifacts, $"typography-v{version}.moxzk");
                    Rewrite(project, legacy, root =>
                    {
                        root["version"] = version;
                        if (version < 5) root.AsObject().Remove("story");
                        foreach (var page in root["pages"]!.AsArray())
                        {
                            page!.AsObject().Remove("translationSources");
                            page.AsObject().Remove("evidence");
                            page.AsObject().Remove("paint");
                            if (version < 2) page!.AsObject().Remove("regions");
                            if (version < 3) page!.AsObject().Remove("patches");
                            foreach (var text in page!["texts"]!.AsArray())
                            {
                                if (version < 7) { text!.AsObject().Remove("italic"); text.AsObject().Remove("underline"); }
                                text!.AsObject().Remove("outlineWidth"); text.AsObject().Remove("outlineColor");
                            }
                        }
                    });
                    var old = UiPump.Wait(ProjectFile.LoadAsync(legacy));
                    Check(old.Pages.SelectMany(p => p.Texts).All(t => t.OutlineWidth == 0 && t.OutlineColor == 0xFFFFFFFF &&
                            (version == 7 ? t.Italic && t.Underline : !t.Italic && !t.Underline)) &&
                        old.Pages[0].Texts.Select(t => t.Text).SequenceEqual(doc.Pages[0].Texts.Select(t => t.Text)),
                        $"Opening v{version} lost text or misread style defaults.");
                }
                foreach (var field in new[] { "italic", "underline", "outlineWidth", "outlineColor" })
                {
                    var invalid = Path.Combine(artifacts, "invalid-" + field + ".moxzk");
                    Rewrite(project, invalid, root => root["pages"]![0]!["texts"]![0]![field] = "invalid");
                    try { UiPump.Wait(ProjectFile.LoadAsync(invalid)); throw new InvalidOperationException("Invalid style type accepted."); }
                    catch (InvalidDataException) { }
                }
                foreach (var value in new double?[] { -1, double.MaxValue, null })
                {
                    var invalid = Path.Combine(artifacts, "invalid-outline-range.moxzk");
                    Rewrite(project, invalid, root => root["pages"]![0]!["texts"]![0]!["outlineWidth"] = value);
                    try { UiPump.Wait(ProjectFile.LoadAsync(invalid)); throw new InvalidOperationException("Out-of-range/null outline width accepted."); }
                    catch (InvalidDataException) { }
                }
                using var artwork = new Bitmap(new MemoryStream(original));
                using var rendered = PageExport.Render(doc.Pages[0], artwork);
                using var pixels = new MemoryStream(); rendered.Save(pixels, PngBitmapEncoderOptions.Default);
                var export = Path.Combine(artifacts, "typography.png");
                UiPump.Wait(PageExport.PngAsync(export, loaded.Pages[0], artwork));
                Check(File.ReadAllBytes(export).SequenceEqual(pixels.ToArray()), "Saved/exported typography differed from the page render.");
            }
            doc.Undo(); Check(doc.Pages[0] == first && doc.Pages[1] == second, "UI project typography did not Undo together.");
            doc.SelectText(null); Check(!command.IsEnabled, "Cleared selection kept propagation enabled.");
            Console.WriteLine("PASS: page/project typography scopes, exact content/geometry/context preservation, one-step history, no-op, compact pointer/keyboard and accessible popover.");
        }
        finally { doc.MarkSaved(doc.CaptureSnapshot()); window.Close(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void Rewrite(string source, string destination, Action<JsonNode> edit)
    {
        File.Copy(source, destination, overwrite: true);
        using var archive = ZipFile.Open(destination, ZipArchiveMode.Update);
        var entry = archive.GetEntry("project.json")!;
        JsonNode root; using (var reader = new StreamReader(entry.Open())) root = JsonNode.Parse(reader.ReadToEnd())!;
        edit(root); entry.Delete();
        using var writer = new StreamWriter(archive.CreateEntry("project.json").Open()); writer.Write(root.ToJsonString());
    }
}

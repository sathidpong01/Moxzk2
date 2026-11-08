using Avalonia;
using Avalonia.Automation.Peers;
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
            LineSpacing: 140, Bold: true, Alignment: ParagraphAlignment.Right, Color: 0xFF123456);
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
            Bold = source.Bold, Alignment = source.Alignment, Color = source.Color };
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
            Check(command.IsEnabled && new ButtonAutomationPeer(command).GetName().Contains("Apply typography"),
                "Selected lettering did not enable accessible typography action.");
            void Click(Button button)
            {
                button.BringIntoView();
                Dispatcher.UIThread.RunJobs();
                var root = TopLevel.GetTopLevel(button)!;
                var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), root)!.Value;
                root.MouseMove(point); Dispatcher.UIThread.RunJobs();
                root.MouseDown(point, MouseButton.Left); root.MouseUp(point, MouseButton.Left); Dispatcher.UIThread.RunJobs();
            }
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
            Check(doc.Pages[1].Texts[0].Bold && doc.Pages[1].Texts[0].Color == source.Color,
                "Keyboard project scope failed.");
            if (artifacts is not null)
            {
                var project = Path.Combine(artifacts, "typography.moxzk");
                UiPump.Wait(ProjectFile.SaveAsync(project, doc.CaptureSnapshot()));
                var loaded = UiPump.Wait(ProjectFile.LoadAsync(project));
                Check(loaded.Pages[0].Texts.SequenceEqual(doc.Pages[0].Texts) && loaded.Pages[1].Texts.SequenceEqual(doc.Pages[1].Texts),
                    "Saving/reopening lost propagated typography.");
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
}

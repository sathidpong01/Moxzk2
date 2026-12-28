using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class EditHistoryChecks
{
    internal static void Run(string? artifacts)
    {
        using var bitmap = new SKBitmap(360, 480);
        bitmap.Erase(SKColors.Wheat);
        using var image = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var page = new PageDocument(Guid.NewGuid(), "page.png", image.ToArray(), bitmap.Width, bitmap.Height,
            [new(Guid.NewGuid(), 10, 15, 205, 80, Source: "Original", FontSize: 24)]);
        var second = page with { Id = Guid.NewGuid(), Texts = [page.Texts[0] with { Id = Guid.NewGuid() }] };
        Model(page, second);
        Window(page, second, 1100, 650, artifacts);
        if (artifacts is not null) Window(page, second, 1920, 1080, artifacts);
        Console.WriteLine("PASS: edit-history jump and repeated Undo/Redo parity, intermediate target invalidation, branch/reset, grouped labels, mouse/keyboard popup and bounded scrolling.");
        Console.WriteLine("PASS: distinct edit activity icons, compact layout and visible ellipsis for long Thai labels.");
    }

    private static void Model(PageDocument page, PageDocument second)
    {
        EditorDocument Create()
        {
            var model = new EditorDocument();
            model.AddPages([page, second]);
            model.SelectPage(second.Id);
            model.SelectText(second.Texts[0].Id);
            ChangeLettering(model);
            model.UpdateStory(new StoryContext("เจ้าของเรื่อง"));
            model.UpdateWorkflow(WorkflowRecipe.TranslateOnly);
            model.MovePage(second.Id, 0);
            model.RemovePage(page.Id);
            return model;
        }

        var expected = new[] { EditKind.RemovePage, EditKind.MovePage, EditKind.Workflow, EditKind.Story,
            EditKind.TextColor, EditKind.MoveText, EditKind.Translate, EditKind.Import };
        var final = Create().CaptureEditHistory();
        Check(final.NewestFirst.Select(item => item.Action.Kind).SequenceEqual(expected) && final.Position == expected.Length &&
            final.NewestFirst[^1].Action.Count == 2, "The history did not name or group the operations as one edit each.");
        for (var start = 0; start <= expected.Length; start++)
        for (var target = 0; target <= expected.Length; target++)
        {
            var stepwise = Create();
            var direct = Create();
            for (var i = expected.Length; i > start; i--) { stepwise.Undo(); direct.Undo(); }
            for (var i = start; i > target; i--) stepwise.Undo();
            for (var i = start; i < target; i++) stepwise.Redo();
            var (changes, intermediate) = (0, 0);
            direct.Changed += () =>
            {
                changes++;
                if (direct.IsRestoringIntermediateHistory) intermediate++;
            };
            var snapshot = direct.CaptureEditHistory();
            Check(direct.TryNavigateEditHistory(snapshot, target), "Valid jump was rejected.");
            var after = direct.CaptureEditHistory();
            Check(after.Position == target && direct.CanUndo == stepwise.CanUndo && direct.CanRedo == stepwise.CanRedo &&
                direct.SelectedPageId == stepwise.SelectedPageId && direct.SelectedTextId == stepwise.SelectedTextId &&
                direct.SelectedRegionId == stepwise.SelectedRegionId && direct.IsDirty == stepwise.IsDirty &&
                direct.Story == stepwise.Story && direct.Workflow == stepwise.Workflow && direct.Revision == stepwise.Revision &&
                direct.Pages.Length == stepwise.Pages.Length && direct.Pages.Zip(stepwise.Pages).All(pair =>
                    pair.First with { Texts = pair.Second.Texts, TranslationSources = pair.Second.TranslationSources, Evidence = pair.Second.Evidence } == pair.Second &&
                    pair.First.Texts.SequenceEqual(pair.Second.Texts) && pair.First.TranslationSources.SequenceEqual(pair.Second.TranslationSources) &&
                    PageTranslation.Hash(pair.First.Evidence) == PageTranslation.Hash(pair.Second.Evidence)),
                $"Jump {start} → {target} diverged from stepping.");
            Check(changes == Math.Abs(start - target) && intermediate == Math.Max(0, changes - 1),
                "Observers lost intermediate states or received an incorrect final signal.");
        }

        var doc = new EditorDocument();
        doc.LoadProject([page]);
        doc.SelectText(page.Texts[0].Id);
        doc.UpdateSource("temporary");
        doc.UpdateSource("Original");
        var processing = doc.CaptureTranslationTarget()!;
        var invalidated = false;
        doc.Changed += () => invalidated |= !doc.IsCurrentTranslationTarget(processing);
        var oldView = doc.CaptureEditHistory();
        Check(doc.TryNavigateEditHistory(oldView, 0) && doc.IsCurrentTranslationTarget(processing) && invalidated && !doc.IsDirty,
            "A jump over an incompatibility failed to notify an in-flight observer.");
        Check(!doc.TryNavigateEditHistory(oldView, 1), "A stale picker snapshot could navigate a later document state.");
        doc.SelectText(page.Texts[0].Id);
        doc.UpdateSource("new branch");
        var branch = doc.CaptureEditHistory();
        Check(!doc.CanRedo && branch is { Position: 1, NewestFirst.Length: 1 }, "A new edit kept the discarded Redo branch.");
        doc.LoadProject([second]);
        Check(!doc.TryNavigateEditHistory(branch, 0) && doc.CaptureEditHistory().NewestFirst.IsEmpty, "History crossed a project boundary.");
    }

    private static void ChangeLettering(EditorDocument doc)
    {
        Check(doc.TryApplyTranslation(doc.CaptureTranslationTarget()!, "คำแปล"), "Unable to apply the translation fixture.");
        doc.BeginEdit();
        var text = doc.SelectedText!;
        doc.UpdateText(text with { X = text.X + 3 });
        doc.UpdateText(text with { X = text.X + 7 });
        doc.EndEdit();
        doc.UpdateTypography(new(Color: 0xff27be85));
    }

    private static void Window(PageDocument page, PageDocument second, int width, int height, string? artifacts)
    {
        var window = new MainWindow { Width = width, Height = height };
        window.Show();
        try
        {
            var doc = window.Document;
            var history = window.FindControl<Button>("EditHistoryButton")!;
            var undo = window.FindControl<Button>("UndoButton")!;
            var redo = window.FindControl<Button>("RedoButton")!;
            var popup = window.FindControl<Popup>("EditHistoryPopup")!;
            var list = window.FindControl<ListBox>("EditHistoryList")!;
            var descriptions = Enum.GetValues<EditKind>().Select(kind => MainWindow.DescribeEditHistory(new(kind))).ToArray();
            Check(descriptions.Select(item => item.IconKey).Distinct().Count() == descriptions.Length &&
                descriptions.All(item => window.FindResource(item.IconKey) is Geometry { Bounds: { Width: > 0, Height: > 0 } }),
                "An edit activity lacks a distinct drawable icon.");
            Check(!history.IsEnabled && AutomationProperties.GetName(history) == "ประวัติการแก้ไข",
                "The empty workspace offered a jump or lost the accessible history name.");
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page)), UiPump.Wait(ImageImport.DecodeAsync(second))]);
            doc.SelectPage(second.Id);
            doc.SelectText(second.Texts[0].Id);
            ChangeLettering(doc);

            Click(history);
            Check(popup.IsOpen && list.Items.Count == 5 && list.SelectedItem is EditHistoryRow { Title: "เปลี่ยนสีตัวอักษร", IsCurrent: true },
                "Popup did not select the current step.");
            Check(popup.Child!.Bounds.Width == 272 && ((EditHistoryRow)list.Items[3]!).Icon == window.FindResource("IconImport") &&
                ((EditHistoryRow)list.Items[2]!).Icon == window.FindResource("IconTranslate"),
                "The popup was not compact or did not reuse the import and translation icons.");
            var position = doc.Revision;
            KeyPress(Key.Down);
            KeyPress(Key.Down);
            Check(doc.Revision == position && list.SelectedItem is EditHistoryRow { Title: "ใช้คำแปล", Page: "หน้า 2" },
                $"Pressing an arrow changed the document or selected the wrong page. Revision {position} → {doc.Revision}, " +
                $"item {list.SelectedItem}, focus {window.FocusManager?.GetFocusedElement()}, list bounds {list.Bounds}, root {TopLevel.GetTopLevel(list)}");
            KeyPress(Key.Enter);
            Check(!popup.IsOpen && history.IsFocused && doc.SelectedText is { Text: "คำแปล", X: 10 } && redo.IsEnabled,
                "Enter did not jump to the state after presentation of the selected edit.");

            Click(history);
            Check(list.Items[0] is EditHistoryRow { Section: "ทำซ้ำได้", IsRedo: true } &&
                list.SelectedItem is EditHistoryRow { IsCurrent: true, Title: "ใช้คำแปล" }, "Popup lost the current or Redo marker.");
            Check(list.ContainerFromIndex(2)!.GetVisualDescendants().OfType<EditorIcon>()
                .Any(icon => icon.IsVisible && icon.Data == window.FindResource("IconTranslate")),
                "The current row replaced its activity icon with its status marker.");
            if (artifacts is not null)
            {
                Directory.CreateDirectory(artifacts);
                using var frame = window.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(artifacts, $"edit-history-{width}.png"), PngBitmapEncoderOptions.Default);
            }
            KeyPress(Key.Escape);
            Check(!popup.IsOpen && history.IsFocused, "Escape did not close the popup and restore focus.");
            Click(history);
            Click(list.ContainerFromIndex(0)!);
            Check(!popup.IsOpen && doc.SelectedText is { X: 17, Color: 0xff27be85 }, "Click did not redo through the selected edit.");
            Click(undo); Click(redo);
            Check(doc.SelectedText is { X: 17, Color: 0xff27be85 }, "The one-step buttons no longer use the same history.");

            Click(history);
            Click(list.ContainerFromIndex(4)!);
            Check(doc.Pages.IsEmpty && !undo.IsEnabled && redo.IsEnabled && history.IsEnabled,
                "Jumping to the baseline lost the Redo-only entry point.");
            Click(history);
            Check(list.SelectedItem is EditHistoryRow { Position: 0, IsCurrent: true }, "The baseline was not marked as current.");
            KeyPress(Key.Up);
            KeyPress(Key.Up);
            KeyPress(Key.Up);
            KeyPress(Key.Up);
            KeyPress(Key.Enter);
            Check(doc.Pages.Length == 2 && doc.Pages[1].Texts[0] is { X: 17, Color: 0xff27be85 },
                "History could not restore the latest edit from the baseline.");

            Click(history);
            Click(window.FindControl<Control>("DocumentIdentity")!);
            Check(!popup.IsOpen, "Clicking outside did not dismiss the popup.");

            for (var index = 0; index < 24; index++) doc.UpdateStory(new StoryContext($"บริบท {index}"));
            Click(history);
            Check(list.Items.Count == 29 && popup.Child!.Bounds.Height <= 370 &&
                list.GetVisualDescendants().OfType<ScrollViewer>().Any(scroll => scroll.Extent.Height > scroll.Viewport.Height),
                "The long history list does not have a bounded scroll surface.");
            doc.UpdateStory(new StoryContext("เปลี่ยนขณะเมนูเปิด"));
            Check(!popup.IsOpen, "A background edit left an invalid history picker active.");

            Click(history);
            const string longTitle = "แก้ไขข้อความต้นฉบับที่ยาวมากเพื่อทดสอบการตัดท้ายชื่อรายการโดยให้เลขหน้าและตำแหน่งปัจจุบันยังแสดงครบ";
            var current = (EditHistoryRow)list.SelectedItem!;
            list.ItemsSource = new[] { current with { Title = longTitle, Page = "หน้า 1234" } };
            list.SelectedIndex = 0;
            Settle();
            var labels = list.ContainerFromIndex(0)!.GetVisualDescendants().OfType<TextBlock>().ToArray();
            var title = labels.Single(label => label.Text == longTitle);
            Check(popup.Child!.Bounds.Width == 272 && title.TextLayout.TextLines is [{ HasCollapsed: true }] &&
                labels.Single(label => label.Text == "หน้า 1234").TextLayout.TextLines is [{ HasCollapsed: false }] &&
                labels.Single(label => label.Text == "ปัจจุบัน").TextLayout.TextLines is [{ HasCollapsed: false }],
                "A long Thai label did not show ellipsis on one line while retaining the page and current marker.");
            if (artifacts is not null && width == 1100)
            {
                using var frame = window.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(artifacts, "edit-history-ellipsis.png"), PngBitmapEncoderOptions.Default);
            }
            KeyPress(Key.Escape);
        }
        finally { window.Close(); }

        void Click(Control control)
        {
            var at = control.TranslatePoint(control.Bounds.Center - control.Bounds.Position, window)
                ?? throw new InvalidOperationException("Control was not placed in the window.");
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Settle();
        }

        void KeyPress(Key key)
        {
            window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            Settle();
        }

        void Settle() { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void Check(bool condition, string failure)
    { if (!condition) throw new InvalidOperationException(failure); }
}

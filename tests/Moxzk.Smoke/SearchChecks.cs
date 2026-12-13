using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class SearchChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!;
        Check(button.IsEffectivelyEnabled, "Disabled search action: " + name);
        Dispatcher.UIThread.RunJobs();
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Dispatcher.UIThread.RunJobs();
    }
    private sealed class NoCloud : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            throw new InvalidOperationException("Search must not send cloud requests.");
    }
    public static void Run(string? artifacts)
    {
        using var bitmap = new SKBitmap(900, 1200); bitmap.Erase(SKColors.White);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var linked = new TextObject(Guid.NewGuid(), 80, 100, 500, 130, Text: "น้ำ น้ำ", FontSize: 28, Bold: true);
        var standalone = linked with { Id = Guid.NewGuid(), Y = 350, Source = "Hello hello", Text = "สวัสดี น้ำ" };
        var a = new PageDocument(Guid.NewGuid(), "same.png", png.ToArray(), 900, 1200, [linked, standalone])
        { Regions = [new(Guid.NewGuid(), 75, 95, 510, 140, "HELLO hello", linked.Id), new(Guid.NewGuid(), 80, 600, 400, 120, "hello [x] $1")] };
        var b = a with { Id = Guid.NewGuid(), Texts = [linked with { Id = Guid.NewGuid(), Source = "hello", Text = "น้ำ" }], Regions = [] };
        var doc = new EditorDocument(); doc.LoadProject([a, b]);
        var snapshot = doc.CaptureSnapshot();
        var source = TextSearch.Find(snapshot, "hello", SearchField.Source, false);
        Check(source.Frames == 4 && source.Occurrences == 6 && source.Matches.Length == 4, "Linked source was counted twice or standalone source was omitted.");
        Check(TextSearch.Find(snapshot, "hello", SearchField.Source, true).Occurrences == 4, "Case-sensitive literal search failed.");
        Check(TextSearch.Find(snapshot, "[x]", SearchField.Source, false).Occurrences == 1 &&
            TextSearch.Find(snapshot, "", SearchField.Source, false).Frames == 0, "Search treated literals as regex or accepted an empty query.");
        var target = doc.Pages[0].Regions[0]; doc.SelectRegion(target.Id);
        var translation = doc.CaptureTranslationTarget()!;
        var ocr = doc.CaptureOcrTarget()!; var clean = doc.CaptureCleanTarget()!;
        var plan = TextSearch.PrepareReplacement(snapshot, "hello", "$1", SearchField.Source, false);
        Check(plan.Frames == 4 && plan.Occurrences == 6 && doc.TryApplyTextReplacement(plan), "Project source replacement failed.");
        Check(doc.Pages[0].Regions[0].Source == "$1 $1" && doc.Pages[0].Texts[0] == linked &&
            doc.Pages[0].Texts[1] == standalone with { Source = "$1 $1" } &&
            doc.Pages[1].Texts[0].Source == "$1" && doc.Pages[0].Artwork.Equals(a.Artwork) && doc.Pages[0].Patches == a.Patches,
            "Source replacement changed lettering, styles, links or artwork, or expanded replacement syntax.");
        Check(!doc.IsCurrentTranslationTarget(translation) && !doc.IsCurrentOcrTarget(ocr) && doc.IsCurrentCleanTarget(clean),
            "Replacement did not preserve processing input ownership.");
        doc.Undo(); Check(doc.Pages.SequenceEqual(snapshot.Pages) && !doc.IsDirty, "Replace all was not one Undo edit.");
        doc.Redo(); Check(doc.Pages[0].Regions[0].Source == "$1 $1", "Replace all redo failed.");
        doc.Undo();
        var one = TextSearch.PrepareReplacement(snapshot, "hello", "", SearchField.Source, false, source.Matches[0]);
        Check(doc.TryApplyTextReplacement(one) && doc.Pages[0].Regions[0].Source == " " && doc.Pages[1] == b,
            "Empty replacement or selected-frame scope failed."); doc.Undo();
        Check(TextSearch.PrepareReplacement(snapshot, "hello", "hello", SearchField.Source, true).Frames == 0, "No-op replacement created an edit.");
        doc.MovePage(b.Id, 0);
        Check(!doc.TryApplyTextReplacement(plan), "A stale result overwrote reordered pages."); doc.Undo();
        doc.RemovePage(a.Id); Check(!doc.TryApplyTextReplacement(plan), "A stale result overwrote page removal."); doc.Undo();
        doc.LoadProject(snapshot.Pages); Check(!doc.TryApplyTextReplacement(plan), "A replacement escaped its document lifetime.");
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel();
            try { TextSearch.Find(snapshot, "hello", SearchField.Source, false, cancelled.Token); throw new InvalidOperationException("Search ignored cancellation."); }
            catch (OperationCanceledException) { }
        }
        var large = a with { Texts = [linked with { Text = new string('x', 500_001) }], Regions = [] };
        try { TextSearch.PrepareReplacement(new(Guid.NewGuid(), 0, [large]), "x", "xxx", SearchField.Lettering, true); throw new InvalidOperationException("Oversized replacement accepted."); }
        catch (InvalidOperationException ex) when (ex.Message.Contains("ขีดจำกัด", StringComparison.Ordinal)) { }
        var many = a with { Texts = [.. Enumerable.Range(0, 503).Select(_ => linked with { Id = Guid.NewGuid(), Text = "น้ำ" })], Regions = [] };
        var manySnapshot = new ProjectSnapshot(Guid.NewGuid(), 0, [many]);
        var manyResults = TextSearch.Find(manySnapshot, "น้ำ", SearchField.Lettering, false);
        Check(manyResults.Matches.Length == 500 && manyResults.Frames == 503 &&
            TextSearch.PrepareReplacement(manySnapshot, "น้ำ", "ชา", SearchField.Lettering, false).Frames == 503,
            "Display bound silently truncated replace-all scope.");

        var directory = Path.Combine(Path.GetTempPath(), "moxzk-search-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var store = new TranslationSettingsStore(directory);
        using var http = new HttpClient(new NoCloud());
        var window = new MainWindow(store, new GoogleApiClient(http)) { Width = 1100, Height = 650 };
        try
        {
            window.Show(); window.AddImages(new[] { a, b }.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToArray());
            doc = window.Document; doc.MarkSaved(doc.CaptureSnapshot());
            var canvas = window.FindControl<PageCanvas>("Canvas")!;
            var query = window.FindControl<TextBox>("SearchQuery")!;
            var replacement = window.FindControl<TextBox>("SearchReplacement")!;
            var list = window.FindControl<ListBox>("SearchResultsList")!;
            var field = window.FindControl<ComboBox>("SearchFieldInput")!;
            var state = window.FindControl<TextBlock>("SearchStatus")!;
            void Ready(int count) => UiPump.Until(() => list.ItemCount == count && (count == 0 ? !state.Text!.Contains('…') : window.FindControl<Button>("ReplaceAllButton")!.IsEnabled));
            canvas.Focus(); window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.None, null); window.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.None, null);
            Check(query.IsFocused && window.FindControl<Grid>("SearchPane")!.IsVisible && !doc.IsDirty, "Ctrl+F did not open/focus search without an edit.");
            window.KeyTextInput("น้ำ"); Ready(3);
            Check(state.Text!.Contains("4 จุด", StringComparison.Ordinal), "Thai result counts are wrong.");
            list.SelectedIndex = 2; Dispatcher.UIThread.RunJobs();
            Check(doc.SelectedPageId == b.Id && doc.SelectedTextId == b.Texts[0].Id && !doc.IsDirty, "Result selection did not reveal its stable target.");
            var center = canvas.PageToScreen(new Point(b.Texts[0].X + 250, b.Texts[0].Y + 65));
            Check(new Rect(canvas.Bounds.Size).Contains(center), "Search did not reveal its frame within the bounded canvas.");
            window.KeyPress(Key.F3, RawInputModifiers.None, PhysicalKey.None, null); window.KeyRelease(Key.F3, RawInputModifiers.None, PhysicalKey.None, null);
            Check(list.SelectedIndex == 0 && doc.SelectedPageId == a.Id, "F3 did not wrap/navigate results.");
            window.KeyPress(Key.F3, RawInputModifiers.Shift, PhysicalKey.None, null); window.KeyRelease(Key.F3, RawInputModifiers.Shift, PhysicalKey.None, null);
            Check(list.SelectedIndex == 2 && doc.SelectedPageId == b.Id, "Shift+F3 did not navigate backwards.");
            replacement.Focus(); window.KeyTextInput("ชา");
            Check(!doc.IsDirty && replacement.Text == "ชา", "Search inputs leaked into project content.");
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.None, null); window.KeyRelease(Key.Z, RawInputModifiers.Control, PhysicalKey.None, null);
            Check(!doc.IsDirty && doc.Pages.Length == 2, "Undo in a search input undid project work."); replacement.Text = "ชา";
            list.SelectedIndex = 0;
            Click(window, "ReplaceNextButton"); Ready(3);
            Check(doc.Pages[0].Texts[0].Text == "ชา น้ำ" && list.SelectedIndex == 0 &&
                (list.SelectedItem as TextMatch)?.PreviewHit == "น้ำ", "Single replacement did not remain on the next occurrence in the frame.");
            Click(window, "ReplaceNextButton"); Ready(2);
            Check(doc.Pages[0].Texts[0].Text == "ชา ชา" && doc.SelectedTextId == standalone.Id,
                "Single replacement did not advance to the following frame.");
            doc.Undo(); Ready(3); doc.Undo(); Ready(3);
            list.SelectedIndex = 2; Click(window, "ReplaceOneButton"); Ready(2);
            Check(doc.Pages[1].Texts[0].Text == "ชา" && doc.Pages[0].Texts.SequenceEqual(a.Texts), "Selected replacement used current page/filename instead of identity.");
            doc.Undo(); Ready(3); doc.Redo(); Ready(2); doc.Undo(); Ready(3);
            Click(window, "ReplaceAllButton"); Ready(0);
            Check(doc.Pages[0].Texts[0].Text == "ชา ชา" && doc.Pages[0].Texts[1].Text == "สวัสดี ชา" && doc.Pages[1].Texts[0].Text == "ชา", "Replace all missed a page.");
            doc.Undo(); Ready(3); Check(doc.Pages.SequenceEqual(snapshot.Pages), "One Undo did not restore the complete replacement.");
            query.Text = "stale"; query.Text = "น้ำ"; doc.MovePage(b.Id, 0); Ready(3);
            Check(list.Items.OfType<TextMatch>().First().PageId == b.Id, "Results retained old numbering after page reorder.");
            list.SelectedIndex = 0; Check(doc.SelectedPageId == b.Id, "Reordered results redirected to another page.");
            doc.Undo(); Ready(3); field.SelectedIndex = 0; query.Text = "hello"; Ready(4);
            list.SelectedIndex = 0;
            Check(doc.SelectedRegionId == a.Regions[0].Id && canvas.RegionMode, "Source search did not select the gold frame.");
            var matchCase = window.FindControl<CheckBox>("SearchMatchCase")!;
            matchCase.IsChecked = true; Ready(4);
            Check(state.Text!.Contains("4 จุด", StringComparison.Ordinal), "Match case control did not refresh occurrence counts.");
            matchCase.IsChecked = false; Ready(4);
            Check(state.Text!.Contains("6 จุด", StringComparison.Ordinal), "Match case reset did not restore occurrence counts.");
            Click(window, "PropertiesTab"); window.FindControl<TextBox>("SourceText")!.Text = "changed source"; doc.EndEdit();
            Click(window, "SearchTab"); Ready(3);
            Check(!list.Items.OfType<TextMatch>().Any(m => m.ObjectId == a.Regions[0].Id), "Source edits left stale search results.");
            doc.Undo(); Ready(4);
            query.Text = "น้ำ"; field.SelectedIndex = 1; Ready(3);
            if (artifacts is not null)
            {
                Directory.CreateDirectory(artifacts);
                list.SelectedIndex = 0; Dispatcher.UIThread.RunJobs();
                foreach (var name in new[] { "SearchQuery", "SearchReplacement", "ReplaceAllButton", "SearchResultsList" })
                {
                    var control = window.FindControl<Control>(name)!; var point = control.TranslatePoint(default, window)!.Value;
                    Check(point.X >= 0 && point.Y >= 0 && point.X + control.Bounds.Width <= window.Bounds.Width + 1 && point.Y + control.Bounds.Height <= window.Bounds.Height + 1,
                        "Search control clipped at 1100x650: " + name);
                }
                foreach (var button in window.FindControl<Grid>("SearchPane")!.GetVisualDescendants().OfType<Button>().Where(v => v.Classes.Contains("icon")))
                    Check(ToolTip.GetTip(button) is not null && !string.IsNullOrEmpty(ControlAutomationPeer.CreatePeerForElement(button)?.GetName()), "Search icon lacks accessible name.");
                using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(artifacts, "search-compact.png"), PngBitmapEncoderOptions.Default);
            }
            replacement.Text = "ชา"; Click(window, "ReplaceAllButton"); Ready(0);
            var path = Path.Combine(directory, "search.moxzk"); UiPump.Wait(window.SaveProjectToAsync(path));
            var saved = UiPump.Wait(ProjectFile.LoadAsync(path)).Pages;
            Check(saved[0].Texts[0].Text == "ชา ชา" && saved[1].Texts[0].Text == "ชา", "Replacements were lost in save/open.");
            using var artwork = new Bitmap(new MemoryStream(a.Artwork.ToArray()));
            var export = Path.Combine(directory, "search.png"); UiPump.Wait(PageExport.PngAsync(export, saved[0], artwork));
            Check(new FileInfo(export).Length > 0, "Replaced lettering could not export.");
            query.Text = "น้ำ";
            UiPump.Wait(window.OpenProjectFromAsync(path));
            Check(query.Text == "" && replacement.Text == "" && list.ItemCount == 0,
                "Project replacement retained search session results.");
            Check(window.FindControl<Grid>("SearchPane")!.IsEffectivelyVisible,
                "Project replacement discarded the selected Search tab.");
            Console.WriteLine("PASS: literal Thai/English project search, canonical linked source, case/counts, stable reveal/F3, local input Undo, one/all replacement, atomic history, stale/cancelled results, bounded display/full scope, save/export and compact UI.");
        }
        finally
        {
            doc = window.Document; doc.MarkSaved(doc.CaptureSnapshot()); window.Close(); Dispatcher.UIThread.RunJobs();
            Directory.Delete(directory, true);
        }
    }
}

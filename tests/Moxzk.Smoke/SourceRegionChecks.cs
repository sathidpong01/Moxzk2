using System.Collections.Immutable;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;

namespace Moxzk.Smoke;

internal static class SourceRegionChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    public static void Run(ImportedPage fixture, string? artifacts)
    {
        var directory = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "moxzk-regions-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(directory);
        var store = new TranslationSettingsStore(directory);
        try
        {
            Model(fixture.Document);
            Files(fixture, directory);
            UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th"), "isolated-region-test"));
            Window(fixture, store, directory, artifacts);
            OwnerPage(store, directory, artifacts);
            Console.WriteLine("PASS: source regions, independent lettering, links, stale results, history, v1/v2 projects, export exclusion and pointer/keyboard region editing.");
        }
        finally
        {
            store.DeleteKey();
            if (Path.GetDirectoryName(directory) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) ||
                !Path.GetFileName(directory).StartsWith("moxzk-regions-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unsafe source-region check cleanup path.");
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void Model(PageDocument page)
    {
        var document = new EditorDocument();
        document.LoadProject([page]);
        document.AddRegion(100, 100, 200, 250);
        var region = document.SelectedRegion!;
        Check(document.SelectedPage!.Texts.IsEmpty && document.IsDirty, "A region added placeholder lettering.");
        document.UpdateSource("ARE YOU AWAKE?");
        var target = document.CaptureTranslationTarget()!;
        document.UpdateRegion(region with { Source = target.Source, X = 110 });
        Check(!document.TryApplyTranslation(target, "stale"), "Moved source crop accepted an old translation.");
        Check(document.TryApplyTranslation(document.CaptureTranslationTarget()!, "ตื่นแล้วเหรอ?"), "Fresh translation failed after a crop move.");
        var text = document.SelectedText!;
        Check(document.SelectedRegion!.TextId == text.Id && text.X == 110 && text.Source == "", "Translation did not create linked lettering at the current region.");
        document.Undo();
        Check(document.SelectedRegion?.TextId is null && document.SelectedPage!.Texts.IsEmpty, "Undo did not remove both output and link.");
        document.Redo();
        Check(document.SelectedText == text && document.SelectedRegion?.TextId == text.Id, "Redo lost lettering identity or link.");
        document.SelectText(text.Id);
        var crop = document.SourceOfSelection!;
        document.UpdateText(text with { X = 400, Y = 500, Bold = true });
        Check(document.SourceOfSelection == crop && document.SelectedSource == target.Source, "Moving lettering changed its OCR crop or source.");
        document.UpdateSource("new source");
        Check(document.SourceOfSelection!.Source == "new source" && document.SelectedText!.Source == "", "Linked source has competing stored copies.");
        document.UpdateText(document.SelectedText! with { Source = "source via text edit" });
        Check(document.SelectedSource == "source via text edit" && document.SelectedText!.Source == "", "Text editing broke canonical source ownership.");
        document.UpdateSource("new source");
        var snapshot = document.CaptureSnapshot();
        document.MarkSaved(snapshot);
        document.BeginEdit(); document.UpdateSource("temporary"); document.UpdateSource("new source"); document.EndEdit();
        Check(!document.IsDirty, "Returning source content to the saved value stayed dirty.");
        target = document.CaptureTranslationTarget()!;
        document.SelectRegion(crop.Id);
        document.DeleteSelection();
        Check(document.SelectedPage!.Regions.IsEmpty && document.SelectedText is { Source: "new source", Text: "ตื่นแล้วเหรอ?" }, "Deleting a crop lost accepted lettering/source.");
        Check(!document.TryApplyTranslation(target, "stale"), "Deleted crop accepted a pending reply.");
        document.Undo();
        Check(document.SelectedRegion?.TextId == text.Id && document.SelectedText?.Source == "", "Undo did not restore canonical source/link.");
        document.SelectText(text.Id); document.DeleteSelection();
        Check(document.SelectedPage!.Texts.IsEmpty && document.SelectedPage.Regions[0].TextId is null, "Deleting lettering destroyed the crop or left a dangling link.");
        document.SelectRegion(crop.Id);
        target = document.CaptureTranslationTarget()!;
        document.UpdateSource("edited during request");
        Check(!document.TryApplyTranslation(target, "stale"), "Changed region source accepted a reply.");
        target = document.CaptureTranslationTarget()!;
        document.LoadProject([page]);
        Check(!document.TryApplyTranslation(target, "stale") && document.SelectedRegion is null, "Reply escaped its document lifetime.");
        document.AddRegion(30, 40, 150, 180); document.UpdateSource("off-page source");
        target = document.CaptureTranslationTarget()!;
        var other = page with { Id = Guid.NewGuid() };
        document.AddPages([other]);
        Check(document.TryApplyTranslation(target, "off-page output") && document.SelectedPageId == other.Id && document.SelectedText is null,
            "New linked output followed current page/selection.");
        document.SelectPage(page.Id); document.SelectText(document.SelectedPage!.Texts[0].Id);
        target = document.CaptureTranslationTarget()!;
        document.UpdateText(document.SelectedText! with { Text = "manual output" });
        Check(!document.TryApplyTranslation(target, "stale"), "Region translation replaced a manual lettering edit.");
        target = document.CaptureTranslationTarget()!;
        document.DeleteText();
        Check(!document.TryApplyTranslation(target, "stale") && document.SelectedPage.Texts.IsEmpty, "A pending region request resurrected deleted lettering.");
        foreach (var invalid in new[] { (-1d, 0d, 1d, 1d), (0d, 0d, double.NaN, 1d), (0d, 0d, 0d, 1d), (0d, 0d, page.PixelWidth + 1d, 1d) })
        {
            try { document.AddRegion(invalid.Item1, invalid.Item2, invalid.Item3, invalid.Item4); throw new InvalidOperationException("Invalid region accepted."); }
            catch (ArgumentOutOfRangeException) { }
        }
    }

    private static void Files(ImportedPage fixture, string directory)
    {
        var text = new TextObject(Guid.NewGuid(), 10, 20, 200, 160, "old standalone source", "เดิม", Bold: true);
        var page = fixture.Document with { Texts = [text] };
        var legacy = Path.Combine(directory, "v1.moxzk");
        using (var archive = ZipFile.Open(legacy, ZipArchiveMode.Create))
        {
            using (var manifest = archive.CreateEntry("project.json").Open())
                JsonSerializer.Serialize(manifest, new { format = "moxzk", version = 1, pages = new[] {
                    new { page.Id, page.Name, page.PixelWidth, page.PixelHeight, page.Texts } } },
                    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            using var image = archive.CreateEntry($"artwork/{page.Id:N}.image").Open();
            image.Write(page.Artwork.Span);
        }
        var loaded = UiPump.Wait(ProjectFile.LoadAsync(legacy)).Pages[0];
        Check(loaded.Regions.IsEmpty && loaded.Texts.SequenceEqual(page.Texts) && loaded.Artwork.Span.SequenceEqual(page.Artwork.Span), "Opening v1 changed existing content.");
        var output = text with { Id = Guid.NewGuid(), Source = "", X = 400 };
        page = loaded with { Texts = loaded.Texts.Add(output), Regions = [new(Guid.NewGuid(), 80, 90, 140, 200, "ต้นฉบับ", output.Id), new(Guid.NewGuid(), 240, 90, 130, 200)] };
        var path = Path.Combine(directory, "v2.moxzk");
        UiPump.Wait(ProjectFile.SaveAsync(path, new(Guid.NewGuid(), 0, [page])));
        var roundtrip = UiPump.Wait(ProjectFile.LoadAsync(path)).Pages[0];
        Check(roundtrip.Regions.SequenceEqual(page.Regions) && roundtrip.Texts.SequenceEqual(page.Texts) && roundtrip.Artwork.Span.SequenceEqual(page.Artwork.Span), "V2 lost geometry/source/link/standalone text.");
        using (var plain = PageExport.Render(page with { Regions = [] }, fixture.Image))
        using (var regions = PageExport.Render(page, fixture.Image))
            Check(Pixels(plain).SequenceEqual(Pixels(regions)), "Source regions leaked into exported pixels.");
        var badPages = new[] {
            page with { Regions = [page.Regions[0] with { X = -1 }] },
            page with { Regions = [page.Regions[0] with { TextId = Guid.NewGuid() }] },
            page with { Regions = [page.Regions[0], page.Regions[0] with { Id = Guid.NewGuid() }] },
            page with { Regions = [page.Regions[0] with { TextId = text.Id }] },
            page with { Regions = [page.Regions[0] with { Id = output.Id }] },
            page with { Regions = [page.Regions[0], page.Regions[0]] } };
        var saved = File.ReadAllBytes(path);
        foreach (var bad in badPages)
        {
            try { UiPump.Wait(ProjectFile.SaveAsync(path, new(Guid.NewGuid(), 0, [bad]))); throw new InvalidOperationException("Invalid source data saved."); }
            catch (InvalidDataException) { }
            Check(saved.SequenceEqual(File.ReadAllBytes(path)), "Validation failure damaged the existing project.");
        }
        Mutate(path, "missing-regions", p => p.Remove("regions"));
        Mutate(path, "invalid-link", p => p["regions"]![0]!["textId"] = Guid.NewGuid());
        Mutate(path, "invalid-crop", p => p["regions"]![0]!["height"] = 999999);

        void Mutate(string original, string name, Action<JsonObject> mutate)
        {
            var invalid = Path.Combine(directory, name + ".moxzk");
            using (var archive = ZipFile.OpenRead(original))
            using (var reader = new StreamReader(archive.GetEntry("project.json")!.Open()))
            using (var result = ZipFile.Open(invalid, ZipArchiveMode.Create))
            {
                var root = JsonNode.Parse(reader.ReadToEnd())!;
                mutate(root["pages"]![0]!.AsObject());
                using (var writer = new StreamWriter(result.CreateEntry("project.json").Open())) writer.Write(root.ToJsonString());
                foreach (var entry in archive.Entries.Where(e => e.Name != "project.json"))
                { using var input = entry.Open(); using var dest = result.CreateEntry(entry.FullName).Open(); input.CopyTo(dest); }
            }
            try { UiPump.Wait(ProjectFile.LoadAsync(invalid)); throw new InvalidOperationException("Malformed v2 region accepted."); }
            catch (InvalidDataException) { }
        }
    }

    private sealed class Handler : HttpMessageHandler
    {
        public TaskCompletionSource<HttpResponseMessage>? Pending { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            await CloudFixture.AdaptAsync(request, await (Pending?.Task ?? Task.FromResult(Reply())));
        public static HttpResponseMessage Reply() => CloudFixture.TextReply("ตื่นแล้วเหรอ?");
    }

    private static void Window(ImportedPage fixture, TranslationSettingsStore store, string directory, string? artifacts)
    {
        using var handler = new Handler();
        using var http = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(http));
        window.Show();
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(fixture.Document))]);
        var document = window.Document;
        var canvas = window.FindControl<PageCanvas>("Canvas")!;
        Dispatcher.UIThread.RunJobs();
        Point At(double x, double y) => canvas.TranslatePoint(canvas.PageToScreen(new Point(x, y)), window)!.Value;
        void Press(Key key) { window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null); window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null); Dispatcher.UIThread.RunJobs(); }
        void Click(string name) => window.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Drag(Point start, Point end)
        { window.MouseDown(start, MouseButton.Left); window.MouseMove(end, RawInputModifiers.LeftMouseButton); window.MouseUp(end, MouseButton.Left); Dispatcher.UIThread.RunJobs(); }
        Click("SourceRegionTool");
        Drag(At(320, 360), At(100, 100));
        var region = document.SelectedRegion ?? throw new InvalidOperationException("Pointer drag did not select a region.");
        Check(Math.Abs(region.X - 100) < .001 && Math.Abs(region.Y - 100) < .001 &&
            Math.Abs(region.Width - 220) < .001 && Math.Abs(region.Height - 260) < .001 && document.SelectedPage!.Texts.IsEmpty,
            $"Reverse drag did not create an independent crop: {region}.");
        Check(window.FindControl<TextBox>("SourceText")!.IsFocused && !window.FindControl<Control>("TypographyControls")!.IsEffectivelyEnabled,
            "Region creation did not focus source or disabled lettering controls leaked.");
        window.KeyTextInput("ARE YOU AWAKE?");
        Check(document.SelectedSource == "ARE YOU AWAKE?" && window.FindControl<Button>("TranslateButton")!.IsEnabled, "Region source did not enable translation.");
        document.EndEdit();
        UiPump.Wait(window.TranslateSelectedAsync());
        var text = document.SelectedText!;
        Check(text is { Text: "ตื่นแล้วเหรอ?" } && document.SelectedRegion?.TextId == text.Id, "Actual translation command did not create a linked text.");
        var sourceInput = window.FindControl<TextBox>("SourceText")!;
        var outputInput = window.FindControl<TextBox>("TranslationText")!;
        sourceInput.Focus(); sourceInput.SelectAll(); window.KeyTextInput("changed source");
        outputInput.Focus(); outputInput.SelectAll(); window.KeyTextInput("manual output");
        canvas.Focus();
        document.Undo();
        Check(document.SelectedText?.Text == text.Text && document.SelectedSource == "changed source", "Switching from source to output merged typing history.");
        document.Undo();
        Check(document.SelectedText == text && document.SelectedSource == "ARE YOU AWAKE?", "Source typing did not retain its own Undo step.");
        document.Undo(); Check(document.SelectedPage!.Texts.IsEmpty, "Output creation did not undo as one edit.");
        document.Redo();
        Click("SelectTool");
        Drag(At(text.X + 70, text.Y + 70), At(text.X + 170, text.Y + 170));
        Check(document.SelectedText!.X > text.X && document.SourceOfSelection!.X == region.X, "Lettering drag moved source pixels.");
        var movedText = document.SelectedText!;
        Click("SourceRegionTool");
        Drag(At(region.X + 30, region.Y + 30), At(region.X + 50, region.Y + 60));
        var moved = document.SelectedRegion!;
        Check(moved.X > region.X && document.SelectedText == movedText, "Source drag moved lettering.");
        Drag(At(moved.X + moved.Width, moved.Y + moved.Height), At(moved.X + moved.Width + 40, moved.Y + moved.Height + 50));
        Check(document.SelectedRegion!.Width > moved.Width && document.SelectedText == movedText, "Crop resize changed lettering or failed hit testing.");
        var x = window.FindControl<NumericUpDown>("PositionX")!;
        x.Value += 10;
        Check(Math.Abs(document.SelectedRegion.X - moved.X - 10) < .001 && document.SelectedText == movedText, "Inspector geometry edited lettering instead of source.");
        document.EndEdit();
        var beforeReply = document.SelectedRegion;
        handler.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var translating = window.TranslateSelectedAsync();
        var start = At(beforeReply.X + 30, beforeReply.Y + 30);
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + new Vector(15, 10), RawInputModifiers.LeftMouseButton);
        handler.Pending.SetResult(CloudFixture.TextReply("ผลเก่าที่ต้องถูกทิ้ง"));
        UiPump.Wait(translating);
        Check(canvas.IsEditingSelection && document.SelectedText == movedText, "Stale translation interrupted crop movement.");
        window.MouseUp(start + new Vector(15, 10), MouseButton.Left);
        Check(document.SelectedRegion!.X > beforeReply.X && document.SelectedText == movedText,
            "Moving the crop lost its position or accepted the stale translation.");
        handler.Pending = null;
        canvas.Focus(); Press(Key.Escape); Press(Key.R);
        var count = document.SelectedPage!.Regions.Length;
        var draftStart = At(500, 700);
        window.MouseDown(draftStart, MouseButton.Left);
        window.MouseMove(At(600, 800), RawInputModifiers.LeftMouseButton);
        Press(Key.Escape); window.MouseUp(At(600, 800), MouseButton.Left);
        Check(document.SelectedPage.Regions.Length == count, "Escape committed a draft region.");
        canvas.ZoomAt(new Point(canvas.Bounds.Width / 2, canvas.Bounds.Height / 2), 100);
        canvas.Focus(); Press(Key.R);
        var zoomCenter = canvas.ScreenToPage(new Point(canvas.Bounds.Width / 2, canvas.Bounds.Height / 2));
        var tinyStart = At(zoomCenter.X, zoomCenter.Y);
        window.MouseDown(tinyStart, MouseButton.Left);
        Check(canvas.IsEditingSelection, "High-zoom boundary check did not begin a draft.");
        window.MouseMove(tinyStart + new Vector(6, 6), RawInputModifiers.LeftMouseButton);
        window.MouseUp(tinyStart + new Vector(6, 6), MouseButton.Left);
        Check(document.SelectedPage.Regions.Length == count, "A subpixel source region was committed at high zoom.");
        canvas.FitPage();
        canvas.Focus(); Press(Key.R); Press(Key.Enter);
        Check(document.SelectedPage.Regions.Length == count + 1 && document.SelectedText is null, "Keyboard region creation added placeholder text or failed.");
        var newRegion = document.SelectedRegion!;
        window.KeyTextInput("source only");
        Click("LayersTab");
        var picker = window.FindControl<ListBox>("ObjectPicker")!;
        picker.SelectedItem = picker.Items.OfType<TextListEntry>().First(i => !i.IsRegion);
        Check(document.SelectedRegion is null && document.SelectedText?.Id == text.Id && !canvas.RegionMode, "Layers could not select linked lettering.");
        picker.SelectedItem = picker.Items.OfType<TextListEntry>().First(i => i.Id == newRegion.Id);
        Check(document.SelectedRegion?.Id == newRegion.Id && canvas.RegionMode, "Layers could not select source-only regions.");
        Click("PropertiesTab");
        var path = Path.Combine(directory, "window-regions.moxzk");
        UiPump.Wait(window.SaveProjectToAsync(path));
        UiPump.Wait(window.OpenProjectFromAsync(path));
        Check(!document.IsDirty && document.SelectedPage!.Regions.Length == count + 1 && document.SelectedPage.Texts[0] == movedText,
            "Save/reopen lost independently positioned content.");
        document.SelectRegion(document.SelectedPage!.Regions[0].Id); canvas.RegionMode = true;
        if (artifacts is not null)
        {
            Directory.CreateDirectory(artifacts);
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(artifacts, "source-regions.png"), PngBitmapEncoderOptions.Default);
            File.Copy(path, Path.Combine(artifacts, "source-regions.moxzk"), true);
        }
        canvas.Focus(); Press(Key.Delete);
        Check(document.SelectedPage!.Regions.Length == count && document.SelectedText?.Text == "ตื่นแล้วเหรอ?", "Canvas Delete removed lettering along with crop.");
        document.Undo();
        document.LoadProject([fixture.Document with
        {
            Regions = [.. Enumerable.Range(0, EditorDocument.MaxRegions).Select(_ => new SourceRegion(Guid.NewGuid(), 10, 10, 12, 12))]
        }]);
        canvas.RegionMode = true;
        canvas.Focus();
        Drag(At(100, 100), At(320, 360));
        Check(!document.IsDirty && !document.CanUndo && document.SelectedRegion == null &&
            ToastChecks.Host(window).History.Any(t => t.Title == "เพิ่มงานเกินขีดจำกัด"),
            "Drawing over the region limit changed history or failed to explain the limit.");
        window.Close();

        var old = new MainWindow(store, new GoogleApiClient(http));
        old.Show();
        UiPump.Wait(old.OpenProjectFromAsync(Path.Combine(directory, "v1.moxzk")));
        Check(!old.Document.IsDirty && old.Document.SelectedPage!.Regions.IsEmpty && old.Document.SelectedPage.Texts[0].Source == "old standalone source",
            "Opening a v1 file in the editor changed its source.");
        old.Document.AddRegion(400, 500, 160, 180); old.Document.UpdateSource("new region alongside old text");
        var migrated = Path.Combine(directory, "v1-saved-as-v2.moxzk");
        UiPump.Wait(old.SaveProjectToAsync(migrated));
        UiPump.Wait(old.OpenProjectFromAsync(migrated));
        Check(old.Document.SelectedPage is { Regions.Length: 1, Texts.Length: 1 } && old.Document.SelectedPage.Texts[0].Source == "old standalone source",
            "Saving v1 as v2 lost old content or the new crop.");
        old.Close();
    }

    private static void OwnerPage(TranslationSettingsStore store, string directory, string? artifacts)
    {
        var path = Environment.GetEnvironmentVariable("MOXZK_TRANSLATION_TEST_IMAGE");
        if (string.IsNullOrWhiteSpace(path)) return;
        using var handler = new Handler();
        using var http = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(http));
        window.Show();
        using (var input = File.OpenRead(path)) window.AddImages([UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(path), input))]);
        var document = window.Document;
        document.AddRegion(700, 230, 230, 240);
        document.UpdateSource("ARE YOU AWAKE?");
        var crop = document.SelectedRegion!;
        UiPump.Wait(window.TranslateSelectedAsync());
        var output = document.SelectedText!;
        document.SelectText(output.Id);
        document.UpdateText(output with { X = 10, Y = 10, Width = 650, Height = 100, FontSize = 44 });
        Check(document.SourceOfSelection == crop with { TextId = output.Id }, "Lettering placement changed the owner page's crop.");
        var project = Path.Combine(directory, "owner-source-region.moxzk");
        UiPump.Wait(window.SaveProjectToAsync(project));
        UiPump.Wait(window.OpenProjectFromAsync(project));
        document.SelectRegion(crop.Id);
        window.FindControl<PageCanvas>("Canvas")!.RegionMode = true;
        if (artifacts is not null)
        {
            Directory.CreateDirectory(artifacts);
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(artifacts, "source-regions-owner-workspace.png"), PngBitmapEncoderOptions.Default);
            File.Copy(project, Path.Combine(artifacts, "source-regions-owner.moxzk"), true);
            using var artwork = UiPump.Wait(ImageImport.DecodeAsync(document.SelectedPage!));
            UiPump.Wait(PageExport.PngAsync(Path.Combine(artifacts, "source-regions-owner.png"), document.SelectedPage!, artwork.Image));
        }
        window.Close();
    }

    private static byte[] Pixels(Bitmap bitmap)
    {
        var bytes = new byte[bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4];
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try { bitmap.CopyPixels(new PixelRect(bitmap.PixelSize), pinned.AddrOfPinnedObject(), bytes.Length, bitmap.PixelSize.Width * 4); }
        finally { pinned.Free(); }
        return bytes;
    }
}

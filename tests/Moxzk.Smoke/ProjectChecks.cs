using System.Collections.Immutable;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;

namespace Moxzk.Smoke;

internal static class UiPump
{
    public static void Reveal(Control control)
    {
        var ancestors = control.GetLogicalAncestors().ToArray();
        var window = TopLevel.GetTopLevel(control) as MainWindow ?? ancestors.OfType<MainWindow>().FirstOrDefault();
        if (window is not null && ancestors.OfType<ScrollViewer>().Any(c => c.Name == "PropertiesPane" && !c.IsVisible))
            window.FindControl<Button>("PropertiesTab")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        foreach (var expander in ancestors.OfType<Expander>()) expander.IsExpanded = true;
        Dispatcher.UIThread.RunJobs(); control.BringIntoView(); Dispatcher.UIThread.RunJobs();
    }
    public static void Wait(Task task)
    {
        var timer = Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            if (timer.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException("Async UI check exceeded 30 seconds.");
            Thread.Sleep(1);
        }
        task.GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
    }
    public static T Wait<T>(Task<T> task) { Wait((Task)task); return task.GetAwaiter().GetResult(); }

    internal static void WaitForTransition(Func<bool> completed, string failure)
    {
        if (completed()) return;

        // Timer-driven transitions need the dispatcher loop, including on headless CI.
        var frame = new DispatcherFrame();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var stopFrame = timeout.Token.Register(() => frame.Continue = false);
        using var poll = DispatcherTimer.Run(() =>
        {
            if (!completed()) return true;
            frame.Continue = false;
            return false;
        }, TimeSpan.FromMilliseconds(20));
        Dispatcher.UIThread.PushFrame(frame);
        if (!completed()) throw new TimeoutException(failure);
    }

    public static void Until(Func<bool> condition)
    {
        var timer = Stopwatch.StartNew();
        while (!condition())
        {
            Dispatcher.UIThread.RunJobs();
            if (timer.Elapsed > TimeSpan.FromSeconds(30)) throw new TimeoutException("UI state did not arrive.");
            Thread.Sleep(1);
        }
    }
}

internal static class ProjectChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
    private static void RejectWrite(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        throw new InvalidOperationException("Expected the destination lock to reject replacement.");
    }

    public static void Run(ImportedPage first, ImportedPage second, string? artifacts = null)
    {
        var tempParent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar);
        var directory = Path.Combine(tempParent, "moxzk-project-checks-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var originalArtwork = first.Document.Artwork.ToArray();
            var a = first.Document with { Name = "ภาพซ้ำ.png", Texts = [new TextObject(Guid.NewGuid(), 140.5, 180, 260, 160,
                "ต้นฉบับ น้ำ กิ๊ง", "สวัสดีครับ\nHello", "Segoe UI", 36.25, 135, true, ParagraphAlignment.Center, 0xFF27465A)] };
            var b = second.Document with { Name = "ภาพซ้ำ.png", Texts = [new TextObject(Guid.NewGuid(), 20, 30, 180, 130,
                "source", "หน้าแรก", "Moxzk Missing Test Font", 28, 115, false, ParagraphAlignment.Right)] };
            ImmutableArray<PageDocument> pages = [b, a];
            var file = Path.Combine(directory, "งานทดสอบ.moxzk");
            UiPump.Wait(ProjectFile.SaveAsync(file, new(Guid.NewGuid(), 0, pages)));
            var mzkFile = Path.Combine(directory, "งานทดสอบ.mzk");
            UiPump.Wait(ProjectFile.SaveAsync(mzkFile, new(Guid.NewGuid(), 0, pages)));
            var loadedMzk = UiPump.Wait(ProjectFile.LoadAsync(mzkFile)).Pages;
            Check(loadedMzk.Length == 2 && loadedMzk[0].Id == b.Id && loadedMzk[1].Id == a.Id, "Primary .mzk file did not round-trip.");
            Check(App.StartupProject([mzkFile]) == mzkFile && App.StartupProject([file]) == file && App.StartupProject(["foo.zip"]) is null,
                "StartupProject extension filter failed for .mzk / legacy .moxzk.");
            var savedBytes = File.ReadAllBytes(file);
            var emptyFile = Path.Combine(directory, "empty.moxzk");
            UiPump.Wait(ProjectFile.SaveAsync(emptyFile, new(Guid.NewGuid(), 0, [])));
            Check(UiPump.Wait(ProjectFile.LoadAsync(emptyFile)).Pages.IsEmpty, "Empty project did not round-trip.");
            var loaded = UiPump.Wait(ProjectFile.LoadAsync(file)).Pages;
            Check(loaded.Length == 2 && loaded[0].Id == b.Id && loaded[1].Id == a.Id, "Page identity/order did not round-trip.");
            for (var i = 0; i < pages.Length; i++)
                Check(loaded[i].Texts.SequenceEqual(pages[i].Texts) && loaded[i].Artwork.Span.SequenceEqual(pages[i].Artwork.Span) &&
                    loaded[i].Name == pages[i].Name && loaded[i].PixelWidth == pages[i].PixelWidth && loaded[i].PixelHeight == pages[i].PixelHeight,
                    "Project round-trip lost artwork, text, geometry, style or filename.");
            using (var decoded = UiPump.Wait(ImageImport.DecodeAsync(loaded[0])))
                Check(decoded.Document.Id == b.Id && decoded.Document.Texts.SequenceEqual(b.Texts), "Decode replaced stored identities or text.");

            var padded = new byte[a.Artwork.Length + 16];
            a.Artwork.CopyTo(padded.AsMemory(8));
            var staged = new ImportedPage[2];
            try
            {
                UiPump.Wait(ImageImport.DecodeProjectAsync([b, a with { Artwork = padded.AsMemory(8, a.Artwork.Length) }], staged, default));
                Check(staged[0].Document.Id == b.Id && staged[1].Document.Id == a.Id &&
                    Pixels(staged[1].Image).SequenceEqual(Pixels(first.Image)), "Parallel decode changed page order or sliced artwork.");
            }
            finally { foreach (var image in staged) image?.Dispose(); }
            CheckLazyImages(a, b);
            CheckStartup(file, artifacts);

            var model = new EditorDocument();
            model.LoadProject(loaded);
            Check(!model.IsDirty && !model.CanUndo, "Opening a project should establish a clean history baseline.");
            model.SelectText(b.Texts[0].Id);
            var snapshot = model.CaptureSnapshot();
            model.UpdateText(model.SelectedText! with { Text = "newer manual edit" });
            model.MarkSaved(snapshot);
            Check(model.IsDirty, "Completing an older save cleared a newer edit.");
            model.Undo();
            Check(!model.IsDirty, "Undo to the saved content should become clean.");
            model.LoadProject([]);
            Check(!model.MarkSaved(snapshot) && !model.IsDirty, "An old document's save published into a replacement document.");

            using (var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
                RejectWrite(() => UiPump.Wait(ProjectFile.SaveAsync(file, new(Guid.NewGuid(), 0, pages))));
            Check(savedBytes.SequenceEqual(File.ReadAllBytes(file)), "A failed overwrite damaged the previous project.");
            Check(Directory.GetFiles(directory, "*.tmp").Length == 0, "A failed save left a temporary file.");
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                Reject<OperationCanceledException>(() => UiPump.Wait(ProjectFile.SaveAsync(file, new(Guid.NewGuid(), 0, pages), cancelled.Token)));
            }
            Check(savedBytes.SequenceEqual(File.ReadAllBytes(file)), "Cancelled save changed the old file.");
            Reject<ArgumentException>(() => UiPump.Wait(ProjectFile.SaveAsync(Path.Combine(directory, "original.png"), new(Guid.NewGuid(), 0, pages))));
            var future = Variant(file, directory, "future", root => root["version"] = 999);
            Reject<InvalidDataException>(() => UiPump.Wait(ProjectFile.LoadAsync(future)));
            var invalid = Variant(file, directory, "invalid", root => root["pages"]![0]!["texts"]![0]!["width"] = -1);
            Reject<InvalidDataException>(() => UiPump.Wait(ProjectFile.LoadAsync(invalid)));
            var duplicate = Variant(file, directory, "duplicate", _ => { }, duplicate: true);
            Reject<InvalidDataException>(() => UiPump.Wait(ProjectFile.LoadAsync(duplicate)));
            var missing = Variant(file, directory, "missing", _ => { }, omitArtwork: true);
            Reject<InvalidDataException>(() => UiPump.Wait(ProjectFile.LoadAsync(missing)));
            var huge = Path.Combine(directory, "oversized.moxzk");
            using (var archive = ZipFile.Open(huge, ZipArchiveMode.Create))
            using (var entry = archive.CreateEntry("project.json").Open())
            {
                var block = new byte[1024 * 1024];
                for (var i = 0; i < 17; i++) entry.Write(block);
            }
            Reject<InvalidDataException>(() => UiPump.Wait(ProjectFile.LoadAsync(huge)));

            var png = Path.Combine(directory, "page.png");
            UiPump.Wait(PageExport.PngAsync(png, a, first.Image));
            using (var exported = new Bitmap(png))
            using (var expected = PageExport.Render(a, first.Image))
                Check(exported.PixelSize == new PixelSize(a.PixelWidth, a.PixelHeight) && Pixels(exported).SequenceEqual(Pixels(expected)),
                    "PNG encoding lost source-size page pixels.");
            CheckCanvasParity(a, first.Image);
            CheckDeferredOutline(a, b, first.Image);
            var zip = Path.Combine(directory, "pages.zip");
            UiPump.Wait(PageExport.ZipAsync(zip, pages));
            // Fail on the writer side with more snapshots than the bounded encoding window.
            var chapter = Enumerable.Range(1, 8).Select(i => a with { Id = Guid.NewGuid(), Name = $"page-{i}.png" }).ToImmutableArray();
            var brokenNumbers = new Dictionary<Guid, int>(1,
                EqualityComparer<Guid>.Create((x, y) => x == y, _ => throw new IOException("Page number lookup failed.")));
            Reject<IOException>(() => UiPump.Wait(PageExport.ZipAsync(zip, chapter, pageNumbers: brokenNumbers)));
            using (var stop = new CancellationTokenSource())
            {
                var cancelOnWrite = new Dictionary<Guid, int>(1,
                    EqualityComparer<Guid>.Create((x, y) => x == y, id => { stop.Cancel(); return id.GetHashCode(); }));
                Reject<OperationCanceledException>(() => UiPump.Wait(PageExport.ZipAsync(zip, chapter,
                    cancellationToken: stop.Token, pageNumbers: cancelOnWrite)));
            }
            Check(!Directory.EnumerateFiles(directory, ".pages.zip.*.tmp").Any(), "Failed ZIP left a partial archive.");
            var longZip = Path.Combine(directory, "chapter.zip");
            UiPump.Wait(PageExport.ZipAsync(longZip, chapter));
            using (var archive = ZipFile.OpenRead(longZip))
                Check(archive.Entries.Select(e => e.Name).SequenceEqual(chapter.Select((p, i) => $"{i + 1:D4}-{p.Name}")),
                    "ZIP page order changed beyond the encoding window.");
            using (var archive = ZipFile.OpenRead(zip))
            {
                Check(archive.Entries.Select(e => e.Name).SequenceEqual(new[] { "0001-ภาพซ้ำ.png", "0002-ภาพซ้ำ.png" }),
                    "ZIP order, safe unique names or Thai filenames were lost.");
                using var stream = archive.Entries[0].Open();
                using var bytes = new MemoryStream();
                stream.CopyTo(bytes);
                bytes.Position = 0;
                using var exported = new Bitmap(bytes);
                using var expected = PageExport.Render(b, second.Image);
                Check(Pixels(exported).SequenceEqual(Pixels(expected)), "ZIP page rendered the wrong snapshot/order.");
            }
            var webp = Path.Combine(directory, "page.webp");
            UiPump.Wait(PageExport.WebpAsync(webp, a, first.Image));
            using (var exportedWebp = SkiaSharp.SKBitmap.Decode(webp))
                Check(exportedWebp is not null && exportedWebp.Width == a.PixelWidth && exportedWebp.Height == a.PixelHeight,
                    "WebP encoding lost source-size page dimensions.");
            Reject<ArgumentException>(() => UiPump.Wait(PageExport.WebpAsync(Path.Combine(directory, "bad.png"), a, first.Image)));
            var webpZip = Path.Combine(directory, "pages-webp.zip");
            UiPump.Wait(PageExport.ZipAsync(webpZip, pages, format: ExportImageFormat.Webp));
            using (var archive = ZipFile.OpenRead(webpZip))
            {
                Check(archive.Entries.Select(e => e.Name).SequenceEqual(new[] { "0001-ภาพซ้ำ.webp", "0002-ภาพซ้ำ.webp" }),
                    "WebP ZIP order, safe unique names or Thai filenames were lost.");
                using var stream = archive.Entries[0].Open();
                using var bytes = new MemoryStream();
                stream.CopyTo(bytes);
                using var exportedWebp = SkiaSharp.SKBitmap.Decode(bytes.ToArray());
                Check(exportedWebp is not null && exportedWebp.Width == b.PixelWidth && exportedWebp.Height == b.PixelHeight,
                    "WebP ZIP page rendered invalid dimensions.");
            }
            Check(first.Document.Artwork.Span.SequenceEqual(originalArtwork), "Export changed source artwork.");
            CheckWindowFlow(file, loaded, Variant(file, directory, "dimensions", root => root["pages"]![1]!["pixelWidth"] = 901), directory, artifacts);
            if (artifacts is not null)
            {
                Directory.CreateDirectory(artifacts);
                File.Copy(file, Path.Combine(artifacts, "sample-project.moxzk"), overwrite: true);
                File.Copy(png, Path.Combine(artifacts, "sample-page.png"), overwrite: true);
                File.Copy(zip, Path.Combine(artifacts, "sample-pages.zip"), overwrite: true);
            }
            Console.WriteLine("PASS: .moxzk round-trip, dirty snapshots, failed/cancelled save, invalid archives, PNG/ZIP pixel parity and project-window lifecycle.");
        }
        finally
        {
            if (Path.GetDirectoryName(directory) != tempParent || !Path.GetFileName(directory).StartsWith("moxzk-project-checks-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unsafe test cleanup path.");
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string Variant(string source, string directory, string name, Action<JsonObject> change, bool duplicate = false, bool omitArtwork = false)
    {
        var path = Path.Combine(directory, name + ".moxzk");
        using var input = ZipFile.OpenRead(source);
        using var reader = new StreamReader(input.GetEntry("project.json")!.Open());
        var root = JsonNode.Parse(reader.ReadToEnd())!.AsObject();
        change(root);
        using var output = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var writer = new StreamWriter(output.CreateEntry("project.json").Open(), new UTF8Encoding(false))) writer.Write(root.ToJsonString());
        foreach (var entry in input.Entries.Where(e => e.Name != "project.json"))
        {
            if (omitArtwork) continue;
            using (var stream = output.CreateEntry(entry.FullName).Open())
            using (var original = entry.Open()) original.CopyTo(stream);
            if (duplicate) { using var stream = output.CreateEntry(entry.FullName).Open(); using var original = entry.Open(); original.CopyTo(stream); }
        }
        return path;
    }

    private static byte[] Pixels(Bitmap bitmap, PixelRect? area = null)
    {
        var rectangle = area ?? new PixelRect(bitmap.PixelSize);
        var bytes = new byte[rectangle.Width * rectangle.Height * 4];
        var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try { bitmap.CopyPixels(rectangle, pinned.AddrOfPinnedObject(), bytes.Length, rectangle.Width * 4); }
        finally { pinned.Free(); }
        return bytes;
    }

    private static void CheckCanvasParity(PageDocument page, Bitmap artwork)
    {
        var model = new EditorDocument();
        model.LoadProject([page]);
        var canvas = new PageCanvas { Width = page.PixelWidth + 64, Height = page.PixelHeight + 64 };
        canvas.Measure(new Size(canvas.Width, canvas.Height));
        canvas.Arrange(new Rect(0, 0, canvas.Width, canvas.Height));
        canvas.ShowPage(model, artwork);
        using var frame = new RenderTargetBitmap(new PixelSize(page.PixelWidth + 64, page.PixelHeight + 64));
        frame.Render(canvas);
        var crop = new PixelRect(32, 32, page.PixelWidth, page.PixelHeight);
        using var exported = PageExport.Render(page, artwork);
        var expected = Pixels(exported);
        Check(Pixels(frame, crop).SequenceEqual(expected), "Canvas and export do not use identical text/artwork layout.");
        model.SelectText(page.Texts[0].Id);
        using var selected = new RenderTargetBitmap(frame.PixelSize);
        selected.Render(canvas);
        Check(!Pixels(selected, crop).SequenceEqual(expected), "Selection-overlay exclusion check did not exercise an overlay.");
        canvas.ClearLayouts();
    }

    private static void CheckDeferredOutline(PageDocument page, PageDocument other, Bitmap artwork)
    {
        var text = page.Texts[0] with
        {
            Text = "น้ำ กิ๊ง ผู้ใหญ่\nเรื่องราวในวันนั้น",
            FontSize = 20, OutlineWidth = 4, OutlineColor = 0xCC6C1738, Underline = true
        };
        page = page with { Texts = [text] };
        var model = new EditorDocument();
        model.LoadProject([page, other]);
        var canvas = new PageCanvas { Width = page.PixelWidth + 64, Height = page.PixelHeight + 64 };
        canvas.Measure(new Size(canvas.Width, canvas.Height));
        canvas.Arrange(new Rect(0, 0, canvas.Width, canvas.Height));
        var crop = new PixelRect(32, 32, page.PixelWidth, page.PixelHeight);
        byte[] Capture()
        {
            using var frame = new RenderTargetBitmap(new PixelSize(page.PixelWidth + 64, page.PixelHeight + 64));
            frame.Render(canvas);
            return Pixels(frame, crop);
        }

        try
        {
            using var fill = PageExport.Render(page with { Texts = [text with { OutlineWidth = 0 }] }, artwork);
            using var old = PageExport.Render(page, artwork);
            var fillPixels = Pixels(fill);
            Check(!Pixels(old).SequenceEqual(fillPixels), "The dense lettering fixture did not exercise the outline.");
            canvas.ShowPage(model, artwork);
            Check(Capture().SequenceEqual(fillPixels), "The first drawing of dense lettering should be available while its outline is prepared.");

            model.SelectPage(other.Id);
            canvas.ShowPage(model, artwork);
            model.SelectPage(page.Id);
            model.SelectText(text.Id);
            var updated = text with { OutlineWidth = 2 };
            model.UpdateText(updated);
            model.SelectText(null);
            canvas.ShowPage(model, artwork);
            using var exported = PageExport.Render(page with { Texts = [updated] }, artwork);
            var expected = Pixels(exported);
            UiPump.Until(() => Capture().SequenceEqual(expected));
        }
        finally { canvas.ClearLayouts(); }
    }

    private static void CheckStartup(string path, string? artifacts)
    {
        Check(App.StartupProject([]) is null && App.StartupProject(["x.png"]) is null &&
            App.StartupProject([path, path]) is null && App.StartupProject(["หน้า 1.MOXZK"]) == "หน้า 1.MOXZK",
            "Startup argument recognition failed.");
        var splash = new Moxzk.Desktop.Views.StartupWindow(path);
        splash.Show();
        Dispatcher.UIThread.RunJobs();
        Check(splash.FindControl<TextBlock>("StartupMessage")!.Text!.Contains(Path.GetFileName(path)), "Missing startup filename.");
        if (artifacts is not null)
        {
            Directory.CreateDirectory(artifacts);
            using var frame = splash.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing startup frame.");
            frame.Save(Path.Combine(artifacts, "startup.png"), PngBitmapEncoderOptions.Default);
        }
        splash.Close();
        var window = new MainWindow();
        window.Show();
        UiPump.Wait(window.OpenStartupProjectAsync(MainWindow.StartupOpen.Start(path)));
        var id = window.Document.DocumentId;
        Check(window.Document.Pages.Length == 2, "Startup open did not apply the project.");
        var overlay = window.FindControl<Border>("ProjectLoading")!;
        var stop = new CancellationTokenSource();
        var read = new TaskCompletionSource<ProjectContent>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = stop.Token.Register(() => read.TrySetCanceled());
        var opening = window.OpenStartupProjectAsync(new(path, read.Task, stop));
        Check(!overlay.IsVisible, "Overlay flashed before the delay.");
        UiPump.WaitForTransition(() => overlay.IsVisible, "The delayed project loading overlay did not appear.");
        if (artifacts is not null)
        {
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing loading frame.");
            frame.Save(Path.Combine(artifacts, "project-loading.png"), PngBitmapEncoderOptions.Default);
        }
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
        window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
        UiPump.Wait(opening);
        Check(read.Task.IsCanceled && !overlay.IsVisible && window.FindControl<Grid>("WorkspaceSurface")!.IsEnabled &&
            window.Document.DocumentId == id, "Cancellation failed to restore the original workspace.");
        UiPump.Wait(window.OpenStartupProjectAsync(MainWindow.StartupOpen.Start(path + ".missing.moxzk")));
        Check(window.Document.DocumentId == id && !overlay.IsVisible, "Missing startup file replaced the project.");
        window.Close();
    }

    private static void CheckLazyImages(PageDocument a, PageDocument b)
    {
        var pages = Enumerable.Range(0, 10).Select(i => (i % 2 == 0 ? a : b) with { Id = Guid.NewGuid() }).ToArray();
        var slots = new ImportedPage?[pages.Length];
        try
        {
            UiPump.Wait(ImageImport.DecodeProjectAsync(pages, slots, default, 5));
            Check(slots[5] is not null && slots[0] is null && slots[9] is null, "Open retained distant full-size pages.");
            using var cache = new PageImages();
            foreach (var item in slots.OfType<ImportedPage>()) cache.Add(item);
            Array.Clear(slots);
            Bitmap? shown = null;
            Guid? target = null;
            void Select(int index)
            {
                target = pages[index].Id;
                shown = cache.Select(pages, pages[index], id => pages.First(p => p.Id == id), (id, image) =>
                {
                    Check(id == target, "Stale artwork reached the Canvas.");
                    shown = image;
                }, false);
            }
            Select(0); Select(9); Select(1);
            UiPump.Until(() => cache.Idle);
            using var expected = ImageImport.DecodeArtwork(b);
            Check(shown is not null && Pixels(shown).SequenceEqual(Pixels(expected)) && cache.Bytes <= PageImages.Budget,
                "Rapid selection returned wrong pixels or exceeded the image budget.");
            pages[9] = pages[9] with { Artwork = new byte[] { 1, 2, 3 } };
            Reject<InvalidDataException>(() => UiPump.Wait(ImageImport.DecodeProjectAsync(pages, slots, default)));
        }
        finally { foreach (var item in slots) item?.Dispose(); }
    }

    private static void CheckWindowFlow(string source, ImmutableArray<PageDocument> pages, string badDimensions, string directory, string? artifacts)
    {
        var window = new MainWindow();
        window.Show();
        Dispatcher.UIThread.RunJobs();
        Check(UiPump.Wait(window.OpenProjectFromAsync(source)), "Window could not open a valid project.");
        if (artifacts is not null)
        {
            Directory.CreateDirectory(artifacts);
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Loaded project did not render.");
            frame.Save(Path.Combine(artifacts, "project-opened.png"), PngBitmapEncoderOptions.Default);
        }
        var document = window.Document;
        Check(!document.IsDirty && document.Pages.Length == pages.Length, "Open did not establish the correct clean document.");
        document.SelectText(document.SelectedPage!.Texts[0].Id);
        Check(window.FindControl<AutoCompleteBox>("FontFamilyInput")!.SelectedItem?.ToString() == document.SelectedText!.FontFamily,
            "A stored font missing from this machine disappeared from the inspector.");
        document.UpdateText(document.SelectedText! with { Text = "งานแก้ไขใหม่" });
        var local = Path.Combine(directory, "window.moxzk");
        var saving = window.SaveProjectToAsync(local);
        document.UpdateText(document.SelectedText! with { Text = "new edit while saving" });
        Check(UiPump.Wait(saving) && document.IsDirty, "Saving an older snapshot lost the window's new edits.");
        Check(UiPump.Wait(ProjectFile.LoadAsync(local)).Pages[0].Texts[0].Text == "งานแก้ไขใหม่", "Save did not capture a consistent snapshot.");
        var lifetime = document.DocumentId;
        Reject<OperationCanceledException>(() => UiPump.Wait(window.OpenProjectFromAsync(source, new CancellationToken(true))));
        window.NotifyMcpHostStateChanged(true, true);
        var busyOpen = window.OpenProjectFromAsync(badDimensions);
        Check(window.FindControl<Border>("ClosePrompt")!.IsVisible &&
            !window.FindControl<Button>("SaveBeforeContinueButton")!.IsVisible &&
            window.FindControl<TextBlock>("ClosePromptTitle")!.Text!.Contains("ผู้ช่วย"),
            "MCP must be confirmed before the unsaved prompt and decoding.");
        Click("KeepEditingButton");
        Check(!UiPump.Wait(busyOpen) && document.IsDirty, "Cancelling a busy assistant open touched the project.");
        window.NotifyMcpHostStateChanged(false, false);
        var cancelOpen = window.OpenProjectFromAsync(badDimensions);
        Check(window.FindControl<Border>("ClosePrompt")!.IsVisible && !cancelOpen.IsCompleted,
            "Open decoded a malformed project before asking about unsaved edits.");
        Click("KeepEditingButton");
        Check(!UiPump.Wait(cancelOpen) && document.IsDirty, "Cancelled open touched the live project.");
        var failedOpen = window.OpenProjectFromAsync(badDimensions);
        Click("DiscardButton");
        Reject<InvalidDataException>(() => UiPump.Wait(failedOpen));
        Check(document.DocumentId == lifetime && document.SelectedText!.Text == "new edit while saving", "A failed open replaced current work.");

        void Click(string name)
        {
            Dispatcher.UIThread.RunJobs();
            var button = window.FindControl<Button>(name)!;
            var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        var editor = window.FindControl<TextBox>("TranslationText")!;
        editor.Focus();
        window.KeyPress(Key.N, RawInputModifiers.Control, PhysicalKey.None, null);
        window.KeyRelease(Key.N, RawInputModifiers.Control, PhysicalKey.None, null);
        UiPump.Until(() => window.FindControl<Border>("ClosePrompt")!.IsVisible);
        Click("KeepEditingButton");
        UiPump.Until(() => window.FindControl<Button>("NewProjectButton")!.IsEnabled);
        Check(document.DocumentId == lifetime && document.IsDirty && editor.IsFocused, "Cancelling New discarded current edits or lost editing focus.");
        Click("NewProjectButton");
        UiPump.Until(() => window.FindControl<Border>("ClosePrompt")!.IsVisible);
        Click("SaveBeforeContinueButton");
        UiPump.Until(() => document.DocumentId != lifetime);
        Check(document.Pages.IsEmpty && window.FindControl<ListBox>("PageList")!.ItemCount == 0 && !document.IsDirty,
            "Save-before-New did not clear the old page UI safely.");
        var stored = UiPump.Wait(ProjectFile.LoadAsync(local)).Pages;
        Check(stored[0].Texts[0].Text == "new edit while saving", "Save-before-New missed the latest edit.");
        UiPump.Until(() => window.FindControl<Button>("NewProjectButton")!.IsEnabled);
        Check(UiPump.Wait(window.OpenProjectFromAsync(local)), "Reopen after New failed.");
        var beforeDiscard = File.ReadAllBytes(local);
        document.SelectText(document.SelectedPage!.Texts[0].Id);
        document.UpdateText(document.SelectedText! with { Text = "discard this edit" });
        Click("NewProjectButton");
        UiPump.Until(() => window.FindControl<Border>("ClosePrompt")!.IsVisible);
        Click("DiscardButton");
        UiPump.Until(() => window.FindControl<Button>("NewProjectButton")!.IsEnabled);
        Check(document.Pages.IsEmpty && !document.IsDirty && beforeDiscard.SequenceEqual(File.ReadAllBytes(local)),
            "Discard-before-New changed the saved file or left old document content.");
        Check(UiPump.Wait(window.OpenProjectFromAsync(local)), "Open after explicit discard failed.");
        Check(UiPump.Wait(window.OpenProjectFromAsync(local)), "Reopening the same PageIds failed.");
        using (var frame = window.CaptureRenderedFrame()) Check(frame is not null, "Reopen left stale/disposed artwork on the canvas.");
        document.SelectText(document.SelectedPage!.Texts[0].Id);
        document.UpdateText(document.SelectedText! with { Text = "unsaved before failed close" });
        using (var locked = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            window.Close();
            UiPump.Until(() => window.FindControl<Border>("ClosePrompt")!.IsVisible);
            Click("SaveBeforeContinueButton");
            UiPump.Until(() => window.FindControl<Button>("NewProjectButton")!.IsEnabled);
            Check(window.IsVisible && document.IsDirty && ToastChecks.Host(window).History[0].Title.Contains("ไม่สำเร็จ", StringComparison.Ordinal),
                "Failed save-and-close lost work or closed the window.");
        }
        window.Close();
        UiPump.Until(() => window.FindControl<Border>("ClosePrompt")!.IsVisible);
        Click("SaveBeforeContinueButton");
        UiPump.Until(() => !window.IsVisible);
        Check(UiPump.Wait(ProjectFile.LoadAsync(local)).Pages[0].Texts[0].Text == "unsaved before failed close",
            "Successful save-and-close missed the last edit.");
    }
}

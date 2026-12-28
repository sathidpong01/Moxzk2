using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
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
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class StoryChecks
{
    private static void Check(bool value, string message)
    { if (!value) throw new InvalidOperationException(message); }
    private static HttpResponseMessage Reply(string text = "สวัสดี") => CloudFixture.TextReply(text);
    private sealed class Handler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public Func<int, Task<HttpResponseMessage>> Next { get; set; } = _ => Task.FromResult(Reply());
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Check(request.RequestUri!.Host == "generativelanguage.googleapis.com" && request.Headers.GetValues("x-goog-api-key").Single() == "isolated-story-secret", "Story changed cloud/credential routing.");
            Bodies.Add(await request.Content!.ReadAsStringAsync(token));
            return await CloudFixture.AdaptAsync(request, await Next(Bodies.Count));
        }
        public StoryContext Reference(int index)
        {
            return CloudFixture.Owner(Bodies[index]);

        }
    }
    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!;
        UiPump.Reveal(button);
        Check(button.IsEffectivelyEnabled, "Disabled story action: " + name);
        Dispatcher.UIThread.RunJobs();
        var point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
        window.MouseMove(new(4, 4)); window.MouseMove(point); Dispatcher.UIThread.RunJobs();
        window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Dispatcher.UIThread.RunJobs();
    }
    private static void Reject(Action action)
    {
        try { action(); } catch (InvalidDataException) { return; }
        throw new InvalidOperationException("Invalid story data was accepted.");
    }

    public static void Run(string? artifacts)
    {
        using var bitmap = new SKBitmap(900, 1200); bitmap.Erase(SKColors.White);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var a = new PageDocument(Guid.NewGuid(), "same.png", png.ToArray(), 900, 1200, [])
        { Regions = [new(Guid.NewGuid(), 80, 100, 500, 160, "HELLO")] };
        var b = a with { Id = Guid.NewGuid(), Regions = [new(Guid.NewGuid(), 80, 100, 500, 160, "ROBIN")] };
        var old = new StoryContext("โรบินและชิบิเป็นเพื่อนกัน ใช้ภาษาพูด", "Robin → โรบิน\nChibi → ชิบิ") { Accumulate = false };
        var newer = old with { Notes = "โรบินเป็นรุ่นพี่ ใช้ผมกับรุ่นพี่" };
        var doc = new EditorDocument(); doc.LoadProject([a, b], old);
        var saved = doc.CaptureSnapshot();
        doc.SelectPage(b.Id); doc.SelectPage(a.Id); doc.SelectRegion(a.Regions[0].Id);
        var translation = doc.CaptureTranslationTarget()!; var ocr = doc.CaptureOcrTarget()!; var clean = doc.CaptureCleanTarget()!;
        doc.UpdateStory(old); Check(!doc.CanUndo && !doc.IsDirty, "Unchanged context dirtied the project.");
        doc.BeginEdit(); doc.UpdateStory(newer); doc.UpdateStory(newer with { Glossary = "Robin → พี่โรบิน" }); doc.EndEdit();
        Check(doc.CanUndo && doc.IsDirty && doc.Pages == saved.Pages, "Story editing touched pages or did not dirty history.");
        doc.Undo(); Check(doc.Story == old && !doc.IsDirty, "Story typing did not Undo as one edit.");
        doc.Redo(); var current = doc.Story;
        Check(current.Notes == newer.Notes && doc.IsCurrentTranslationTarget(translation) && doc.IsCurrentOcrTarget(ocr) && doc.IsCurrentCleanTarget(clean), "Story changes invalidated independent page processing.");
        doc.RemovePage(b.Id); doc.Undo(); Check(doc.Story == current && doc.Pages.Length == 2, "Page history erased current context.");
        doc.MarkSaved(saved); Check(doc.IsDirty, "Saving an older snapshot cleared newer story edits.");
        Reject(() => doc.UpdateStory(new(new string('x', StoryContext.FieldLimit + 1))));
        Check(doc.Story == current, "Rejected context damaged work.");
        new StoryContext(new string('น', StoryContext.FieldLimit), new string('g', StoryContext.FieldLimit)).Validate();
        doc.LoadProject([]); Check(doc.Story.IsEmpty && !doc.IsDirty && !doc.CanUndo, "New project inherited the previous story.");

        var directory = Path.Combine(Path.GetTempPath(), "moxzk-story-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var store = new TranslationSettingsStore(directory);
        UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th"), "isolated-story-secret"));
        using var handler = new Handler(); using var http = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(http)) { Width = 1100, Height = 650 };
        try
        {
            window.Show(); doc = window.Document;
            doc.LoadProject([], new StoryContext { Accumulate = false });
            Click(window, "StoryTab");
            var notes = window.FindControl<TextBox>("StoryNotes")!; var glossary = window.FindControl<TextBox>("StoryGlossary")!;
            Check(window.FindControl<CheckBox>("AccumulateContext")!.IsFocused && window.FindControl<ScrollViewer>("StoryPane")!.IsVisible, "Story tab did not expose/focus the memory switch.");
            notes.Focus();
            window.KeyTextInput(old.Notes); Dispatcher.UIThread.RunJobs();
            Check(doc.Story.Notes == old.Notes && doc.IsDirty && window.FindControl<Button>("SaveButton")!.IsEnabled, "Story before image import cannot be saved.");
            window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z"); Dispatcher.UIThread.RunJobs();
            Check(doc.Story.IsEmpty && notes.Text == "" && !doc.IsDirty, "Story text input used local Undo instead of document Undo.");
            window.KeyPress(Key.Y, RawInputModifiers.Control, PhysicalKey.Y, "y"); Dispatcher.UIThread.RunJobs();
            Check(doc.Story.Notes == old.Notes && notes.Text == old.Notes, "Story Redo did not refresh the editor.");
            glossary.Focus(); window.KeyTextInput(old.Glossary); Dispatcher.UIThread.RunJobs();
            var emptyPath = Path.Combine(directory, "notes-only.moxzk"); UiPump.Wait(window.SaveProjectToAsync(emptyPath));
            var notesOnly = UiPump.Wait(ProjectFile.LoadAsync(emptyPath));
            Check(notesOnly.Pages.IsEmpty && notesOnly.Story == old && !doc.IsDirty, "Notes-only save lost project context.");
            window.AddImages(new[] { a, b }.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToArray());
            doc.SelectPage(a.Id); doc.SelectRegion(a.Regions[0].Id);
            var held = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            handler.Next = _ => held.Task;
            var selected = window.TranslateSelectedAsync();
            UiPump.Until(() => handler.Bodies.Count == 1);
            Check(handler.Reference(0) == old, "Selected translation omitted project context.");
            using (var request = JsonDocument.Parse(handler.Bodies[0]))
                Check(CloudFixture.Frames(handler.Bodies[0]).Single(f => f.GetProperty("translate").GetBoolean()).GetProperty("source").GetString() == "HELLO" && request.RootElement.GetProperty("input").ValueKind == JsonValueKind.String, "Story altered source or uploaded artwork.");
            Click(window, "StoryTab"); notes.Text = newer.Notes; Dispatcher.UIThread.RunJobs();
            doc.SelectPage(b.Id); held.SetResult(Reply()); UiPump.Wait(selected);
            Check(doc.Story == newer && doc.Pages[0].Texts.Single().Text == "สวัสดี" && doc.SelectedPageId == b.Id, "Late translation overwrote newer context or followed page selection.");
            doc.Undo(); Check(doc.Story == newer && doc.Pages[0].Texts.IsEmpty, "Translation Undo also undid story editing.");
            doc.Undo(); Check(doc.Story == old, "Story edit was not separate from the asynchronous translation.");
            doc.Redo(); Check(doc.Story == newer, "Context Redo failed after translation.");
            doc.EndEdit(); doc.UpdateStory(old);
            handler.Bodies.Clear();
            held = new(TaskCreationOptions.RunContinuationsAsynchronously);
            handler.Next = index => index == 1 ? held.Task : Task.FromResult(Reply());
            var queued = window.TranslatePagesAsync(new HashSet<Guid> { a.Id, b.Id });
            UiPump.Until(() => handler.Bodies.Count == 1);
            notes.Text = newer.Notes; Dispatcher.UIThread.RunJobs();
            held.SetResult(new(HttpStatusCode.TooManyRequests)); UiPump.Wait(queued);
            Check(doc.Story == newer && handler.Reference(0) == old, "Failed queue replaced current context.");
            handler.Next = _ => Task.FromResult(Reply()); UiPump.Wait(window.RetryBatchAsync());
            Check(handler.Bodies.Count == 3 && Enumerable.Range(0, 3).All(i => handler.Reference(i) == old), "Queue retry or later page used newly edited context.");
            doc.SelectPage(a.Id); doc.SelectRegion(a.Regions[0].Id);
            UiPump.Wait(window.TranslateSelectedAsync()); Check(handler.Reference(3) == newer, "New selected request did not capture updated context.");
            Check(doc.Story == newer, "Processing rewrote project context.");
            Click(window, "GuidedOptions");
            var options = (Flyout)window.FindControl<Button>("GuidedOptions")!.Flyout!;
            var report = ((StackPanel)options.Content!).Children.OfType<Button>().Single(button => button.Name == "GuidedReport");
            Check(options.IsOpen && report.IsVisible && report.Focus(), "Latest report was unavailable from workflow options.");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Check(window.FindControl<TextBlock>("BatchSummary")!.Text!.Contains("บริบทสะสมปิด", StringComparison.Ordinal), "Report did not disclose captured context.");
            Click(window, "BatchCloseButton");

            var path = Path.Combine(directory, "story.moxzk"); UiPump.Wait(window.SaveProjectToAsync(path));
            var stored = UiPump.Wait(ProjectFile.LoadAsync(path)); Check(stored.Story == newer && stored.Pages.Select(p => p.Id).SequenceEqual(doc.Pages.Select(p => p.Id)), "Save lost context/page identities.");
            var saving = window.SaveProjectToAsync(path);
            notes.Text = "edit while saving"; Dispatcher.UIThread.RunJobs(); UiPump.Wait(saving);
            Check(doc.IsDirty && UiPump.Wait(ProjectFile.LoadAsync(path)).Story == newer && doc.Story.Notes == "edit while saving", "Save read mutable context or cleared a newer edit.");
            doc.Undo(); Check(doc.Story == newer && !doc.IsDirty, "Undo to saved context did not become clean.");
            using var image = new Bitmap(new MemoryStream(a.Artwork.ToArray()));
            var export = Path.Combine(directory, "story.png"); UiPump.Wait(PageExport.PngAsync(export, stored.Pages[0], image));
            var pixels = File.ReadAllBytes(export); doc.UpdateStory(new("different reference", "Robin → 別名"));
            UiPump.Wait(PageExport.PngAsync(export, doc.Pages[0], image));
            Check(pixels.SequenceEqual(File.ReadAllBytes(export)), "Context leaked into rendered output.");
            doc.MarkSaved(doc.CaptureSnapshot()); UiPump.Wait(window.OpenProjectFromAsync(path));
            Click(window, "StoryTab"); Check(notes.Text == newer.Notes && glossary.Text == newer.Glossary && !doc.IsDirty, "Reopening did not restore clean project context.");

            foreach (var name in new[] { "StoryTab", "StoryNotes", "StoryGlossary" })
            {
                var control = window.FindControl<Control>(name)!;
                Check(!string.IsNullOrWhiteSpace(ControlAutomationPeer.CreatePeerForElement(control)?.GetName()), "Story control lacks an accessible name: " + name);
                var point = control.TranslatePoint(default, window)!.Value;
                Check(control.Bounds.Width > 0 && point.X >= 0 && point.X + control.Bounds.Width <= window.Bounds.Width + 1, "Story editor exceeds compact width.");
            }
            Check(notes.MaxLength == StoryContext.FieldLimit && glossary.MaxLength == StoryContext.FieldLimit, "UI/domain story bounds differ.");
            if (artifacts is not null)
            {
                Directory.CreateDirectory(artifacts);
                using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(artifacts, "story-compact.png"), PngBitmapEncoderOptions.Default);
            }
            Click(window, "LayersTab"); Check(!window.FindControl<ScrollViewer>("StoryPane")!.IsVisible, "Layers overlaps Story.");
            Click(window, "SearchTab"); Check(!window.FindControl<ScrollViewer>("StoryPane")!.IsVisible, "Search overlaps Story.");
            Click(window, "StoryTab"); Check(!window.FindControl<Grid>("SearchPane")!.IsVisible, "Story overlaps Search.");
            Click(window, "PropertiesTab"); Check(!window.FindControl<ScrollViewer>("StoryPane")!.IsVisible, "Properties overlaps Story.");

            var baselineBytes = File.ReadAllBytes(path);
            Reject(() => UiPump.Wait(ProjectFile.SaveAsync(path, doc.CaptureSnapshot() with { Story = new(Glossary: new string('x', StoryContext.FieldLimit + 1)) })));
            Check(baselineBytes.SequenceEqual(File.ReadAllBytes(path)), "Rejected context save damaged the existing project.");
            foreach (var kind in new[] { "missing", "null", "oversize", "unknown" })
            {
                var invalid = Variant(path, directory, kind, root =>
                {
                    if (kind == "missing") root.AsObject().Remove("story");
                    else if (kind == "null") root["story"]!["notes"] = null;
                    else if (kind == "oversize") root["story"]!["glossary"] = new string('x', StoryContext.FieldLimit + 1);
                    else root["story"]!["credentials"] = "never valid";
                });
                Reject(() => UiPump.Wait(ProjectFile.LoadAsync(invalid)));
                Reject(() => UiPump.Wait(window.OpenProjectFromAsync(invalid)));
                Check(doc.Story == newer && !doc.IsDirty, "Malformed project replaced current context.");
            }
            var legacy = Variant(path, directory, "v3", root =>
            {
                root["version"] = 3;
                root.AsObject().Remove("story");
                foreach (var page in root["pages"]!.AsArray())
                {
                    page!.AsObject().Remove("translationSources");
                    page.AsObject().Remove("evidence");
                    page.AsObject().Remove("paint");
                }
            });
            var oldProject = UiPump.Wait(ProjectFile.LoadAsync(legacy));
            Check(oldProject.Story.IsEmpty && oldProject.Pages[0].Texts.SequenceEqual(stored.Pages[0].Texts), "Old project migration lost content or inherited context.");
            UiPump.Wait(window.OpenProjectFromAsync(legacy)); Click(window, "StoryTab");
            Check(doc.Story.IsEmpty && notes.Text == "" && glossary.Text == "", "Opening old project retained the previous context UI.");
            doc.SelectRegion(a.Regions[0].Id); UiPump.Wait(window.TranslateSelectedAsync());
            Check(handler.Reference(handler.Bodies.Count - 1).IsEmpty, "A new project request inherited previous project context.");
            doc.MarkSaved(doc.CaptureSnapshot());
            notes.Text = old.Notes; Dispatcher.UIThread.RunJobs(); Click(window, "NewProjectButton");
            UiPump.Until(() => window.FindControl<Border>("ClosePrompt")!.IsVisible);
            Click(window, "KeepEditingButton"); UiPump.Until(() => !window.FindControl<Border>("ClosePrompt")!.IsVisible);
            Check(doc.Story.Notes == old.Notes && doc.IsDirty, "Cancel discarded unsaved story.");
            Click(window, "NewProjectButton"); UiPump.Until(() => window.FindControl<Border>("ClosePrompt")!.IsVisible);
            Click(window, "DiscardButton"); UiPump.Until(() => doc.Pages.IsEmpty);
            Check(doc.Story.IsEmpty && !doc.IsDirty && !doc.CanUndo, "New project did not clear context/history.");
            Console.WriteLine("PASS: project Story/glossary typing/history, notes-only save, strict v5/legacy reads, malformed input ownership, selected/queued/retried request snapshots, native-control input, compact accessibility, PNG parity and New/Open isolation.");
        }
        finally
        {
            window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); Dispatcher.UIThread.RunJobs();
            store.DeleteKey();
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) ||
                !Path.GetFileName(directory).StartsWith("moxzk-story-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe story fixture cleanup.");
            Directory.Delete(directory, true);
        }
    }

    private static string Variant(string source, string directory, string name, Action<JsonNode> edit)
    {
        var path = Path.Combine(directory, name + ".moxzk"); File.Copy(source, path);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Update);
        var entry = archive.GetEntry("project.json")!;
        JsonNode root; using (var reader = new StreamReader(entry.Open())) root = JsonNode.Parse(reader.ReadToEnd())!;
        edit(root); entry.Delete();
        using var writer = new StreamWriter(archive.CreateEntry("project.json").Open()); writer.Write(root.ToJsonString());
        return path;
    }
}

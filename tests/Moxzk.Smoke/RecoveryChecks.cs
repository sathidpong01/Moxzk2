using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class RecoveryChecks
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private sealed class NoCloud : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            => throw new InvalidOperationException("Recovery contacted a translation service.");
    }
    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!; Check(button.IsEffectivelyEnabled, "Disabled recovery action: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
    }
    internal static async Task HoldLeaseAsync(string root, string id, string file, string marker)
    {
        await using var session = RecoverySession.Claim(root, new(Guid.Parse(id), file, DateTime.UtcNow, 0)) ?? throw new IOException("Cannot claim test lease.");
        await File.WriteAllTextAsync(marker, "ready"); await Task.Delay(Timeout.Infinite);
    }
    public static void Run(string? artifacts)
    {
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-recovery-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var root = Path.Combine(directory, "recovery");
        var sessions = new List<RecoverySession>();
        RecoverySession NewSession(string title) { var session = RecoverySession.Create(root, title); sessions.Add(session); return session; }
        var store = new TranslationSettingsStore(Path.Combine(directory, "settings"));
        using var http = new HttpClient(new NoCloud()); var cloud = new GoogleApiClient(http); MainWindow? window = null;
        void Finish()
        {
            if (window is null) return;
            if (window.FindControl<Border>("RecoveryPrompt")!.IsVisible) Click(window, "RecoveryLaterButton");
            window.Document.MarkSaved(window.Document.CaptureSnapshot()); UiPump.Wait(window.FinishRecoveryAsync());
            window.Close(); Dispatcher.UIThread.RunJobs(); window = null;
        }
        MainWindow Open()
        {
            Finish(); window = new MainWindow(store, cloud, root) { Width = 1100, Height = 650 }; window.Show();
            return window;
        }
        try
        {
            using var bitmap = new SKBitmap(200, 300); bitmap.Erase(SKColors.White);
            using var bytes = bitmap.Encode(SKEncodedImageFormat.Png, 100); using var input = bytes.AsStream();
            using var imported = UiPump.Wait(ImageImport.ReadAsync("chapter.png", input));
            using var mask = new SKBitmap(new SKImageInfo(10, 10, SKColorType.Rgba8888, SKAlphaType.Unpremul)); mask.Erase(SKColors.Transparent); mask.SetPixel(5, 5, SKColors.Black);
            using var patchBytes = mask.Encode(SKEncodedImageFormat.Png, 100);
            var text = new TextObject(Guid.NewGuid(), 20, 90, 150, 100, Source: "", Text: "คำแปลเดิม", FontSize: 18, Bold: true, Italic: true, OutlineWidth: 2);
            var page = imported.Document with { Texts = [text], Regions = [new(Guid.NewGuid(), 10, 10, 100, 50, "ARE YOU AWAKE?", text.Id)],
                Patches = [new(Guid.NewGuid(), 5, 5, 10, 10, patchBytes.ToArray())] };
            var doc = new EditorDocument(); doc.AddPages([page]); doc.UpdateStory(doc.Story with { Notes = "Owner notes", Glossary = "Robin → โรบิน" });
            var reference = PageTranslation.Reference(doc.Pages, doc.Story, page.Id, "th");
            doc.UpdateStory(doc.Story with { Memories = [new(page.Id, PageTranslation.DialogueStamp(page), reference.PrefixStamp, reference.OwnerStamp, "Page memory", [new("Robin", "โรบิน")])] });
            var saved = doc.CaptureSnapshot(); doc.MarkSaved(saved); doc.SelectText(text.Id);
            doc.BeginEdit(); doc.UpdateText(text with { Text = "First draft" }); var middle = doc.CaptureSnapshot(commitEdit: false);
            doc.UpdateText(text with { Text = "Latest draft" }); doc.EndEdit(); doc.Undo();
            Check(doc.Pages == saved.Pages && !doc.IsDirty && middle.Pages[0].Texts[0].Text == "First draft", "Recovery capture ended or split the typing Undo session.");
            doc.Redo(); var snapshot = doc.CaptureSnapshot();
            var session = NewSession("chapter.moxzk"); UiPump.Wait(session.SaveAsync(snapshot));
            var empty = NewSession("empty");
            var emptyPath = Path.GetDirectoryName(empty.CheckpointPath)!;
            RecoverySession.FindAbandoned(root);
            Check(Directory.Exists(emptyPath), "Cleanup removed a live empty session");
            UiPump.Wait(empty.DisposeAsync().AsTask());
            RecoverySession.FindAbandoned(root);
            Check(!Directory.Exists(emptyPath), "Abandoned lock-only session survived cleanup");
            var unexpected = Path.Combine(root, Guid.Empty.ToString("N")); Directory.CreateDirectory(unexpected);
            var unexpectedFile = Path.Combine(unexpected, "retain.moxzk"); File.WriteAllText(unexpectedFile, "not an application session");
            Check(RecoverySession.FindAbandoned(root).Length == 0, "An active recovery session was offered to another window.");
            var checkpointPath = session.CheckpointPath; var checkpointBytes = File.ReadAllBytes(checkpointPath);
            if (OperatingSystem.IsWindows())
            {
                using var locked = new FileStream(checkpointPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                try { UiPump.Wait(session.SaveAsync(middle)); throw new InvalidOperationException("Locked recovery replacement succeeded."); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                Check(File.ReadAllBytes(checkpointPath).SequenceEqual(checkpointBytes), "Failed checkpoint write damaged the previous recovery file.");
            }
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel(); try { UiPump.Wait(session.SaveAsync(middle, cancelled.Token)); throw new InvalidOperationException("Cancelled checkpoint succeeded."); }
                catch (OperationCanceledException) { }
            }
            UiPump.Wait(session.DisposeAsync().AsTask()); var entry = RecoverySession.FindAbandoned(root).Single();
            var recovered = UiPump.Wait(ProjectFile.LoadAsync(checkpointPath));
            Check(recovered.Pages[0].Texts.SequenceEqual(snapshot.Pages[0].Texts) && recovered.Pages[0].Regions.SequenceEqual(page.Regions) &&
                recovered.Pages[0].Patches[0].Image.Span.SequenceEqual(page.Patches[0].Image.Span) && PageTranslation.Hash(recovered.Story) == PageTranslation.Hash(snapshot.Story),
                "Recovery roundtrip lost lettering, source, patches or story memory.");
            var marker = Path.Combine(directory, "child-ready");
            var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(typeof(RecoveryChecks).Assembly.Location);
            foreach (var argument in new[] { "--recovery-lease", root, entry.SessionId.ToString("N"), entry.FileName, marker }) start.ArgumentList.Add(argument);
            using (var child = Process.Start(start) ?? throw new InvalidOperationException("Could not start recovery lease child."))
            {
                try
                {
                    UiPump.Until(() => File.Exists(marker) || child.HasExited); Check(!child.HasExited, "Recovery lease child exited early.");
                    Check(RecoverySession.FindAbandoned(root).Length == 0 && RecoverySession.Claim(root, entry) is null, "Another process could acquire an active checkpoint.");
                    child.Kill(entireProcessTree: true); Check(child.WaitForExit(10000), "Recovery lease child did not exit.");
                }
                finally { if (!child.HasExited) { child.Kill(entireProcessTree: true); child.WaitForExit(); } }
            }
            Check(RecoverySession.FindAbandoned(root).Single() == entry, "A crashed process did not leave its checkpoint discoverable.");
            try { RecoverySession.Claim(root, entry with { FileName = "../outside.moxzk" }); throw new InvalidOperationException("Recovery accepted path traversal."); }
            catch (ArgumentException) { }

            window = Open(); UiPump.Until(() => window.FindControl<Border>("RecoveryPrompt")!.IsVisible);
            if (artifacts is not null)
            {
                Directory.CreateDirectory(artifacts); using var frame = window.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(artifacts, "recovery-startup.png"), PngBitmapEncoderOptions.Default);
            }
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Check(!window.FindControl<Border>("RecoveryPrompt")!.IsVisible && File.Exists(checkpointPath), "Deferring recovery deleted the copy.");
            UiPump.Wait(window.ShowRecoveryListAsync()); Click(window, "RecoveryResumeButton");
            UiPump.Until(() => !window.FindControl<Button>("CancelFileButton")!.IsVisible);
            Check(window.Document.IsDirty && window.Document.Pages[0].Texts[0].Text == "Latest draft" && RecoverySession.FindAbandoned(root).Length == 0,
                "Recovery was marked saved or remained claimable by another window.");
            var output = Path.Combine(directory, "recovered.moxzk"); UiPump.Wait(window.SaveProjectToAsync(output)); UiPump.Wait(window.FinishRecoveryAsync());
            Check(!window.Document.IsDirty && !File.Exists(checkpointPath) && File.Exists(output), "Manual recovery save did not clear only its checkpoint.");
            Finish();

            Check(File.ReadAllText(unexpectedFile) == "not an application session", "Recovery touched an unrecognized directory."); File.Delete(unexpectedFile); Directory.Delete(unexpected);
            window = Open(); window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
            var originalPath = Path.Combine(directory, "original.moxzk"); UiPump.Wait(window.SaveProjectToAsync(originalPath)); var originalBytes = File.ReadAllBytes(originalPath);
            window.Document.SelectText(text.Id); window.Document.UpdateText(text with { Text = "Unsaved owner text" });
            UiPump.Wait(window.CheckpointRecoveryAsync());
            Check(window.Document.IsDirty && File.ReadAllBytes(originalPath).SequenceEqual(originalBytes), "Autosave overwrote the owner's original or cleared dirty state.");
            var ownCheckpoint = Directory.GetFiles(root, "*.mzk", SearchOption.AllDirectories).Single();
            Check(UiPump.Wait(ProjectFile.LoadAsync(ownCheckpoint)).Pages[0].Texts[0].Text == "Unsaved owner text", "Autosave did not write the live document.");
            var canvas = window.FindControl<Moxzk.Desktop.Controls.PageCanvas>("Canvas")!;
            var status = window.FindControl<TextBlock>("StatusText")!;
            var unchangedPages = window.Document.Pages;
            for (var i = 0; i < 3; i++)
            {
                if (i == 0) canvas.AddMode = true;
                if (i == 1) canvas.RegionMode = true;
                if (i == 2) canvas.SetPaintTool(PaintTool.Brush);
                // Isolate a change to Dialogue from the page edits that normally install it.
                var scale = new DialogueScale(.02 + .001 * i, .18);
                typeof(EditorDocument).GetProperty(nameof(EditorDocument.Dialogue))!.SetValue(window.Document, scale);
                status.Text = "คำแนะนำเครื่องมือ";
                UiPump.Wait(window.CheckpointRecoveryAsync());
                Check(status.Text == "คำแนะนำเครื่องมือ" && window.Document.Pages == unchangedPages &&
                    UiPump.Wait(ProjectFile.LoadAsync(ownCheckpoint)).Dialogue == scale, "Recovery missed Dialogue or replaced an active hint.");
                canvas.AddMode = canvas.RegionMode = false;
                canvas.SetPaintTool(PaintTool.None);
            }
            window.Document.UpdateText(text with { Text = "Old document while writing" }); var pending = window.CheckpointRecoveryAsync();
            window.Document.LoadProject([page]); window.Document.SelectText(text.Id); window.Document.UpdateText(text with { Text = "Replacement document" });
            var newer = window.CheckpointRecoveryAsync(); UiPump.Wait(Task.WhenAll(pending, newer));
            UiPump.Until(() => Directory.GetFiles(root, "*.mzk", SearchOption.AllDirectories).Length == 1);
            var latestPath = Directory.GetFiles(root, "*.mzk", SearchOption.AllDirectories).Single();
            Check(UiPump.Wait(ProjectFile.LoadAsync(latestPath)).Pages[0].Texts[0].Text == "Replacement document", "An old document's cleanup deleted the new checkpoint.");
            var stale = NewSession("other.moxzk"); UiPump.Wait(stale.SaveAsync(snapshot)); var stalePath = stale.CheckpointPath; UiPump.Wait(stale.DisposeAsync().AsTask());
            var otherEntry = RecoverySession.FindAbandoned(root).Single(); var beforeCancel = window.Document.CaptureSnapshot();
            var restore = window.RestoreRecoveryAsync(otherEntry); UiPump.Until(() => window.FindControl<Border>("ClosePrompt")!.IsVisible); Click(window, "KeepEditingButton");
            Check(!UiPump.Wait(restore) && window.Document.Pages == beforeCancel.Pages && File.Exists(stalePath), "Cancelled restore lost current work or the abandoned copy.");
            File.WriteAllText(stalePath, "broken recovery");
            var corruptRestore = window.RestoreRecoveryAsync(otherEntry);
            UiPump.Until(() => window.FindControl<Border>("ClosePrompt")!.IsVisible);
            Click(window, "DiscardButton");
            try { UiPump.Wait(corruptRestore); throw new InvalidOperationException("Corrupt recovery loaded."); }
            catch (InvalidDataException) { }
            Check(window.Document.DocumentId == beforeCancel.DocumentId && window.Document.Pages == beforeCancel.Pages && File.Exists(stalePath), "Corrupt recovery replaced current work or was silently deleted.");
            UiPump.Wait(window.ShowRecoveryListAsync()); Click(window, "RecoveryDeleteButton");
            UiPump.Until(() => !window.FindControl<Border>("RecoveryPrompt")!.IsVisible);
            Check(!File.Exists(stalePath) && File.Exists(latestPath) && File.ReadAllBytes(originalPath).SequenceEqual(originalBytes), "Deleting one recovery copy affected live work or the original.");
            Finish();
            var inFlight = NewSession("discard.moxzk"); var writing = inFlight.SaveAsync(snapshot); var discarding = inFlight.DiscardAsync();
            UiPump.Wait(Task.WhenAll(writing, discarding)); Check(!File.Exists(inFlight.CheckpointPath), "Discard raced the active checkpoint writer."); UiPump.Wait(inFlight.DisposeAsync().AsTask());
            var notes = new EditorDocument(); notes.UpdateStory(notes.Story with { Notes = "Notes without pages" });
            var notesSession = NewSession("notes"); UiPump.Wait(notesSession.SaveAsync(notes.CaptureSnapshot()));
            var notesData = UiPump.Wait(ProjectFile.LoadAsync(notesSession.CheckpointPath)); var notesRestored = new EditorDocument(); notesRestored.LoadProject(notesData.Pages, notesData.Story, recovered: true);
            Check(notesRestored.IsDirty && notesRestored.Story.Notes == "Notes without pages", "Notes-only recovery was lost or marked saved.");
            UiPump.Wait(notesSession.DiscardAsync()); UiPump.Wait(notesSession.DisposeAsync().AsTask());
            window = Open(); window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
            var timerSaved = false;
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
            {
                var observe = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                observe.Tick += (_, _) =>
                {
                    if (Directory.GetFiles(root, "*.mzk", SearchOption.AllDirectories).Length == 0 &&
                        Directory.GetFiles(root, "*.moxzk", SearchOption.AllDirectories).Length == 0) return;
                    timerSaved = true; deadline.Cancel();
                };
                observe.Start();
                try { Dispatcher.UIThread.MainLoop(deadline.Token); }
                finally { observe.Stop(); }
            }
            Check(timerSaved, "The real autosave timer did not produce a checkpoint in the Avalonia event loop.");
            Check(window.Document.IsDirty, "Timer autosave marked the project saved.");
            window.Document.SelectText(text.Id); window.Document.UpdateText(text with { Text = "Closing with an active writer" });
            var closingWrite = window.CheckpointRecoveryAsync(); window.Close();
            UiPump.Until(() => window.FindControl<Border>("ClosePrompt")!.IsVisible); Click(window, "DiscardButton");
            UiPump.Until(() => !window.IsVisible); UiPump.Wait(closingWrite); window = null;
            Check(Directory.GetFiles(root, "*.mzk", SearchOption.AllDirectories).Length == 0 &&
                Directory.GetFiles(root, "*.moxzk", SearchOption.AllDirectories).Length == 0, "Discard-and-close left a pending writer's checkpoint behind.");
            var denied = Path.Combine(directory, "not-a-directory"); File.WriteAllText(denied, "retain this file");
            window = new MainWindow(store, cloud, denied); window.Show(); window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
            UiPump.Wait(window.CheckpointRecoveryAsync());
            Check(window.Document.IsDirty && File.ReadAllText(denied) == "retain this file" && window.FindControl<TextBlock>("StatusText")!.Text!.Contains("ไม่สำเร็จ", StringComparison.Ordinal),
                "An autosave storage failure cleared work or failed to report the error.");
            Console.WriteLine("PASS: atomic recovery copies, real cross-process crash leases, preserved originals/typing Undo, restored dirty projects, source/patch/context roundtrip, document/write cleanup races, cancel/corrupt/discard safety, notes-only recovery and compact native controls.");
        }
        finally
        {
            Finish(); store.DeleteKey();
            foreach (var session in sessions) UiPump.Wait(session.DisposeAsync().AsTask());
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) || !Path.GetFileName(directory).StartsWith("moxzk-recovery-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe recovery test cleanup.");
            Directory.Delete(directory, true);
        }
    }
}

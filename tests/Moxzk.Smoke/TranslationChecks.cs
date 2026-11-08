using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;

namespace Moxzk.Smoke;

internal static class TranslationChecks
{
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private static HttpResponseMessage Reply(string json, HttpStatusCode code = HttpStatusCode.OK) => new(code) { Content = new StringContent(json) };
    private static HttpResponseMessage Translated(string text = "ตื่นแล้วเหรอ?") => CloudFixture.TextReply(text);
    private sealed class Handler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Next { get; set; } = (_, _) => Task.FromResult(Translated());
        public int Calls { get; private set; }
        public string? Body { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Check(request.RequestUri?.Host == "ollama.com" && request.RequestUri.Scheme == "https", "Unexpected translation destination.");
            Check(request.Headers.Authorization?.Scheme == "Bearer", "Missing scoped cloud authentication.");
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return await CloudFixture.AdaptAsync(request, await Next(request, cancellationToken));
        }
    }

    public static void Run(ImportedPage fixture, string? artifacts)
    {
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-translation-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var store = new TranslationSettingsStore(directory);
        try
        {
            using var handler = new Handler();
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            var cloud = new OllamaCloudClient(http);
            Contracts(cloud, handler);
            Check(store.ReadKey() is null, "Isolated credential target was not empty.");
            UiPump.Wait(store.SaveAsync(new("test-model", "th"), "smoke-secret"));
            Check(store.Load() == new TranslationPreferences("test-model", "th") && store.ReadKey() == "smoke-secret", "Credential/settings roundtrip failed.");
            Check(!File.ReadAllText(Path.Combine(directory, "translation.json")).Contains("smoke-secret", StringComparison.Ordinal), "Preferences exposed the secret.");
            using (var locked = new FileStream(Path.Combine(directory, "translation.json"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { UiPump.Wait(store.SaveAsync(new("other-model", "en"), "replacement-secret")); throw new InvalidOperationException("Locked settings were replaced."); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            Check(store.ReadKey() == "smoke-secret" && store.Load().Model == "test-model", "Failed settings save did not restore the previous key/preferences.");
            handler.Next = (_, _) => Task.FromResult(Translated());
            WindowFlow(fixture, store, cloud, handler, directory, artifacts);
            RealPage(store, cloud, handler, directory, artifacts);
            store.DeleteKey();
            Check(store.ReadKey() is null, "Forget key failed.");
            Console.WriteLine("PASS: cloud contracts, native credential isolation/rollback, stale/cancelled translation, page/selection ownership, Undo, settings modal and save/export flow.");
        }
        finally
        {
            store.DeleteKey();
            var full = Path.GetFullPath(directory);
            Check(Path.GetDirectoryName(full) == Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar) &&
                Path.GetFileName(full).StartsWith("moxzk-translation-check-", StringComparison.Ordinal), "Unsafe translation fixture cleanup.");
            Directory.Delete(full, recursive: true);
        }
    }

    private static void Contracts(OllamaCloudClient cloud, Handler handler)
    {
        async Task<string> Translate(string key, string model, string source, string language, StoryContext owner, CancellationToken token)
        {
            var id = Guid.NewGuid();
            var frame = new DialogueFrame(id, source, "", true, new(Guid.NewGuid(), Guid.NewGuid(), id, source, ""));
            var result = await cloud.TranslateAsync(key, model, [frame], language, new(owner, "", [], "", ""), false, token);
            return result.Translations.Single().Text;
        }

        handler.Next = (_, _) => Task.FromResult(Reply("{\"models\":[{\"name\":\"z-model\"},{\"name\":\"a-model\"},{\"name\":\"a-model\"}]}"));
        Check(UiPump.Wait(cloud.ListModelsAsync("smoke-secret", default)).SequenceEqual(new[] { "a-model", "z-model" }), "Cloud model discovery failed.");
        handler.Next = (_, _) => Task.FromResult(Translated());
        Check(UiPump.Wait(Translate("smoke-secret", "test-model", "ARE YOU AWAKE?", "th", new(), default)) == "ตื่นแล้วเหรอ?", "Non-streamed translation failed.");
        using (var body = JsonDocument.Parse(handler.Body!))
        {
            Check(body.RootElement.GetProperty("stream").ValueKind == JsonValueKind.False &&
                CloudFixture.Frames(handler.Body!).Single().GetProperty("source").GetString() == "ARE YOU AWAKE?" &&
                !handler.Body!.Contains("images", StringComparison.Ordinal), "Cloud request changed source, streamed output or uploaded artwork.");
        }
        void Reject(Action action)
        {
            try { action(); } catch (TranslationException ex) { Check(!ex.Message.Contains("smoke-secret", StringComparison.Ordinal), "Error exposed a credential."); return; }
            throw new InvalidOperationException("Invalid cloud response/input was accepted.");
        }
        foreach (var code in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.TooManyRequests, HttpStatusCode.PaymentRequired, HttpStatusCode.NotFound, HttpStatusCode.InternalServerError })
        {
            handler.Next = (_, _) => Task.FromResult(Reply("private server body smoke-secret", code));
            Reject(() => UiPump.Wait(Translate("smoke-secret", "test-model", "source", "th", new(), default)));
        }
        foreach (var json in new[] { "[]", "not JSON", "{}", "{\"done\":false}",
            "{\"done\":true,\"message\":{\"role\":\"assistant\",\"content\":\" \"}}",
            "{\"done\":true,\"done_reason\":\"length\",\"message\":{\"role\":\"assistant\",\"content\":\"cut off\"}}",
            new string('x', 1024 * 1024 + 1) })
        {
            handler.Next = (_, _) => Task.FromResult(Reply(json));
            Reject(() => UiPump.Wait(Translate("smoke-secret", "test-model", "source", "th", new(), default)));
        }
        handler.Next = (_, _) => throw new HttpRequestException("private transport detail");
        Reject(() => UiPump.Wait(Translate("smoke-secret", "test-model", "source", "th", new(), default)));
        handler.Next = (_, _) => throw new TaskCanceledException();
        Reject(() => UiPump.Wait(Translate("smoke-secret", "test-model", "source", "th", new(), default)));
        var calls = handler.Calls;
        Reject(() => UiPump.Wait(Translate("", "test-model", "source", "th", new(), default)));
        Reject(() => UiPump.Wait(Translate("smoke-secret", "test-model", new string('x', 20001), "th", new(), default)));
        Check(handler.Calls == calls, "Invalid input reached the network.");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { UiPump.Wait(Translate("smoke-secret", "test-model", "source", "th", new(), cancelled.Token)); throw new InvalidOperationException("Cancellation was ignored."); }
        catch (OperationCanceledException) { }
    }

    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!;
        Check(button.IsEffectivelyEnabled, "Disabled test action: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void WindowFlow(ImportedPage fixture, TranslationSettingsStore store, OllamaCloudClient cloud, Handler handler, string directory, string? artifacts)
    {
        var window = new MainWindow(store, cloud);
        window.Show();
        var first = UiPump.Wait(ImageImport.DecodeAsync(fixture.Document with { Id = Guid.NewGuid() }));
        var second = UiPump.Wait(ImageImport.DecodeAsync(fixture.Document with { Id = Guid.NewGuid() }));
        window.AddImages([first, second]);
        var document = window.Document;
        document.AddText(40, 40);
        document.UpdateText(document.SelectedText! with { Source = "ARE YOU AWAKE?", Text = "manual original" });
        var textId = document.SelectedText!.Id;
        TaskCompletionSource<HttpResponseMessage> Hold()
        {
            var pending = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            handler.Next = (_, _) => pending.Task;
            return pending;
        }
        var response = Hold();
        var translating = window.TranslateSelectedAsync();
        Check(window.FindControl<Button>("CancelProcessingButton")!.IsEnabled, "Translation cancellation was not enabled.");
        document.UpdateText(document.SelectedText! with { Bold = true, X = 60 });
        document.SelectPage(second.Document.Id);
        response.SetResult(Translated());
        UiPump.Wait(translating);
        Check(document.SelectedPageId == second.Document.Id && document.Pages[0].Texts[0] is { Text: "ตื่นแล้วเหรอ?", Bold: true, X: 60 }, "Reply followed selection or lost a concurrent style edit.");
        document.Undo();
        Check(document.SelectedText is { Text: "manual original", Bold: true }, "Undo did not isolate the translation from style edits.");
        var calls = handler.Calls;
        document.Redo();
        Check(document.SelectedText!.Text == "ตื่นแล้วเหรอ?" && calls == handler.Calls, "Redo repeated inference.");

        response = Hold(); translating = window.TranslateSelectedAsync();
        Dispatcher.UIThread.RunJobs();
        var canvas = window.FindControl<PageCanvas>("Canvas")!;
        var beforeDrag = document.SelectedText!;
        var start = canvas.TranslatePoint(canvas.PageToScreen(new Point(beforeDrag.X + 70, beforeDrag.Y + 70)), window)!.Value;
        window.MouseDown(start, MouseButton.Left);
        window.MouseMove(start + new Vector(15, 10), RawInputModifiers.LeftMouseButton);
        Check(canvas.IsEditingSelection, "The active-gesture translation check did not start a drag.");
        response.SetResult(Translated("after drag"));
        UiPump.Until(() => window.FindControl<TextBlock>("TranslationStatus")!.Text!.Contains("รอให้ปล่อย", StringComparison.Ordinal));
        Check(!translating.IsCompleted && document.SelectedText!.Text == beforeDrag.Text, "Reply interrupted an active pointer edit.");
        window.MouseMove(start + new Vector(35, 20), RawInputModifiers.LeftMouseButton);
        var dragged = document.SelectedText!;
        window.MouseUp(start + new Vector(35, 20), MouseButton.Left);
        UiPump.Wait(translating);
        Check(document.SelectedText!.Text == "after drag" && document.SelectedText.X == dragged.X, "Reply lost the completed drag.");
        document.Undo();
        Check(document.SelectedText == dragged, "Translation and drag shared one Undo step.");
        document.Undo();
        Check(document.SelectedText == beforeDrag, "Drag did not remain one Undo step after asynchronous output.");

        response = Hold(); translating = window.TranslateSelectedAsync();
        document.AddText(350, 300);
        var otherId = document.SelectedText!.Id;
        document.UpdateText(document.SelectedText! with { Text = "another object" });
        response.SetResult(Translated("original target")); UiPump.Wait(translating);
        Check(document.SelectedTextId == otherId && document.SelectedText.Text == "another object" &&
            document.SelectedPage!.Texts.First(t => t.Id == textId).Text == "original target", "Reply redirected selection within its original page.");
        document.SelectText(textId);

        foreach (var changeSource in new[] { true, false })
        {
            response = Hold(); translating = window.TranslateSelectedAsync();
            document.BeginEdit();
            document.UpdateText(changeSource ? document.SelectedText! with { Source = "new source" } : document.SelectedText! with { Text = "new manual translation" });
            response.SetResult(Translated("must not replace edits")); UiPump.Wait(translating);
            Check(changeSource ? document.SelectedText!.Source == "new source" : document.SelectedText!.Text == "new manual translation", "Late translation replaced manual work.");
            Check(document.SelectedText!.Text != "must not replace edits", "Stale output was applied.");
        }
        response = Hold(); translating = window.TranslateSelectedAsync();
        var original = document.SelectedText!;
        Click(window, "CancelProcessingButton"); response.SetResult(Translated("cancelled result")); UiPump.Wait(translating);
        Check(document.SelectedText == original, "Late cancelled result changed content.");

        response = Hold(); translating = window.TranslateSelectedAsync();
        document.DeleteText();
        response.SetResult(Translated("deleted target")); UiPump.Wait(translating);
        Check(document.SelectedPage!.Texts.All(t => t.Id != textId), "Reply resurrected a deleted target.");
        document.Undo(); document.SelectText(textId);

        document.UpdateStory(document.Story with { Accumulate = false });
        response = Hold(); translating = window.TranslateSelectedAsync();
        var beforeReorder = document.SelectedText!;
        var insertion = UiPump.Wait(ImageImport.DecodeAsync(fixture.Document with { Id = Guid.NewGuid() }));
        window.AddImages([insertion], first.Document.Id);
        document.MovePage(first.Document.Id, document.Pages.Length - 1);
        response.SetResult(Translated("reply after middle insertion")); UiPump.Wait(translating);
        Check(document.SelectedPageId == insertion.Document.Id && document.Pages[^1].Id == first.Document.Id &&
            document.Pages[^1].Texts.First(t => t.Id == textId).Text == "reply after middle insertion" && document.Pages[0].Texts.IsEmpty,
            "In-flight reply followed a shifted index after insert/reorder.");
        document.Undo(); document.Undo(); document.Undo();
        document.SelectPage(first.Document.Id); document.SelectText(textId);
        Check(document.SelectedText == beforeReorder, "Undo insert/reorder/translation changed existing content.");
        document.UpdateStory(document.Story with { Accumulate = true });

        response = Hold(); translating = window.TranslateSelectedAsync();
        document.RemovePage(first.Document.Id);
        document.Undo();
        response.SetResult(Translated("reply after page was removed")); UiPump.Wait(translating);
        Check(document.SelectedText == beforeReorder, "Undo removal revived a cancelled page request.");

        handler.Next = (_, _) => Task.FromResult(Reply("{}"));
        UiPump.Wait(window.TranslateSelectedAsync());
        Check(document.SelectedText == original && window.FindControl<Border>("ImportReport")!.IsVisible, "Failed translation lost work or hid its error.");
        response = Hold(); translating = window.TranslateSelectedAsync();
        var path = Path.Combine(directory, "during-translation.moxzk");
        UiPump.Wait(window.SaveProjectToAsync(path));
        Check(!document.IsDirty, "Snapshot save during inference failed.");
        response.SetResult(Translated("หลังบันทึก")); UiPump.Wait(translating);
        Check(document.IsDirty && UiPump.Wait(ProjectFile.LoadAsync(path)).Pages[0].Texts[0].Text == original.Text, "Late result cleared saved-content ownership.");
        response = Hold(); translating = window.TranslateSelectedAsync();
        Click(window, "NewProjectButton");
        UiPump.Until(() => window.FindControl<Border>("ClosePrompt")!.IsVisible);
        Click(window, "DiscardButton");
        UiPump.Until(() => document.Pages.IsEmpty);
        response.SetResult(Translated("old document")); UiPump.Wait(translating);
        Check(document.Pages.IsEmpty && !document.IsDirty, "Old document result published after New.");

        Click(window, "TranslationSettingsButton");
        Check(window.FindControl<Border>("TranslationPrompt")!.IsVisible && !window.FindControl<Grid>("WorkspaceSurface")!.IsEnabled, "Settings did not isolate focus/input.");
        Check(string.IsNullOrEmpty(window.FindControl<TextBox>("CloudKeyInput")!.Text), "Settings revealed the stored secret.");
        handler.Next = (_, _) => Task.FromResult(Reply("{\"models\":[{\"name\":\"test-model\"},{\"name\":\"second-model\"}]}"));
        Click(window, "LoadCloudModelsButton");
        UiPump.Until(() => window.FindControl<Button>("LoadCloudModelsButton")!.IsEnabled);
        window.FindControl<ComboBox>("CloudModelInput")!.SelectedItem = "second-model";
        Click(window, "SaveCloudSettingsButton");
        UiPump.Until(() => !window.FindControl<Border>("TranslationPrompt")!.IsVisible);
        Check(store.Load().Model == "second-model" && store.ReadKey() == "smoke-secret" && !document.IsDirty, "Settings changed project content or lost the saved key.");
        Check(window.FindControl<Button>("TranslationSettingsButton")!.IsEnabled, "Settings save left the workspace locked.");
        window.FindControl<ComboBox>("ModelPicker")!.SelectedItem = "test-model";
        UiPump.Until(() => window.FindControl<Button>("TranslationSettingsButton")!.IsEnabled);
        Check(store.Load().Model == "test-model", "Toolbar model choice was not saved.");
        if (artifacts is not null)
        {
            Click(window, "TranslationSettingsButton"); Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(artifacts, "translation-settings.png"), PngBitmapEncoderOptions.Default);
            Click(window, "CancelCloudSettingsButton");
        }
        window.Close();
        store.DeleteKey();
        var unconfigured = new MainWindow(store, cloud);
        unconfigured.Show();
        var fresh = UiPump.Wait(ImageImport.DecodeAsync(fixture.Document with { Id = Guid.NewGuid() }));
        unconfigured.AddImages([fresh]);
        unconfigured.Document.AddText(20, 20);
        unconfigured.Document.UpdateText(unconfigured.Document.SelectedText! with { Source = "ARE YOU AWAKE?" });
        calls = handler.Calls;
        UiPump.Wait(unconfigured.TranslateSelectedAsync());
        Check(unconfigured.FindControl<Border>("TranslationPrompt")!.IsVisible && handler.Calls == calls, "Missing key should open configuration without sending a request.");
        Click(unconfigured, "CancelCloudSettingsButton");
        Check(unconfigured.Document.SelectedText!.Source == "ARE YOU AWAKE?", "Cancelling setup lost source text.");
        unconfigured.Document.MarkSaved(unconfigured.Document.CaptureSnapshot());
        unconfigured.Close();
        UiPump.Wait(store.SaveAsync(store.Load(), "smoke-secret"));
    }

    private static void RealPage(TranslationSettingsStore store, OllamaCloudClient cloud, Handler handler, string directory, string? artifacts)
    {
        var path = Environment.GetEnvironmentVariable("MOXZK_TRANSLATION_TEST_IMAGE");
        if (string.IsNullOrWhiteSpace(path)) return;
        using var input = File.OpenRead(path);
        var image = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(path), input));
        var bytes = image.Document.Artwork.ToArray();
        var window = new MainWindow(store, cloud);
        window.Show(); window.AddImages([image]);
        window.Document.AddText(80, 10);
        window.Document.UpdateText(window.Document.SelectedText! with { Source = "ARE YOU AWAKE?", Text = "", Width = 650, Height = 100, FontSize = 44 });
        handler.Next = (_, _) => Task.FromResult(Translated());
        UiPump.Wait(window.TranslateSelectedAsync());
        Check(window.Document.SelectedText!.Text == "ตื่นแล้วเหรอ?", "Real page did not accept the controlled translation.");
        var project = Path.Combine(artifacts ?? directory, "translation-user-page.moxzk");
        UiPump.Wait(window.SaveProjectToAsync(project));
        var stored = UiPump.Wait(ProjectFile.LoadAsync(project)).Pages;
        Check(stored[0].Artwork.Span.SequenceEqual(bytes) && stored[0].Texts[0].Text == "ตื่นแล้วเหรอ?", "Real page roundtrip altered source artwork or translation.");
        UiPump.Wait(PageExport.PngAsync(Path.Combine(artifacts ?? directory, "translation-user-page.png"), stored[0], image.Image));
        if (artifacts is not null)
        {
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(artifacts, "translation-user-workspace.png"), PngBitmapEncoderOptions.Default);
        }
        window.Close();
        Console.WriteLine("PASS: owner WebP import, controlled English→Thai translation, .moxzk roundtrip and PNG export (not live OCR/inference).");
    }
}

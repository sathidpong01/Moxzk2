using System.Collections.Immutable;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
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
        public string ExpectedKey { get; set; } = "smoke-secret";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            Check(request.RequestUri?.Host == "generativelanguage.googleapis.com" && request.RequestUri.Scheme == "https", "Unexpected translation destination.");
            Check(request.Headers.Authorization is null && request.Headers.GetValues("x-goog-api-key").Single() == ExpectedKey &&
                !request.RequestUri!.Query.Contains(ExpectedKey, StringComparison.Ordinal), "Google used the wrong profile or exposed authentication in the URL.");
            if (request.Method == HttpMethod.Post)
                Check(request.RequestUri!.AbsolutePath == "/v1beta/interactions" && request.Headers.GetValues("Api-Revision").Single() == "2026-05-20", "Google interaction contract changed revision or endpoint.");
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return await CloudFixture.AdaptAsync(request, await Next(request, cancellationToken));
        }
    }

    public static void Run(ImportedPage fixture, string? artifacts)
    {
        DevelopmentKey(artifacts);
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-translation-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var store = new TranslationSettingsStore(directory);
        try
        {
            using var handler = new Handler();
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
            var cloud = new GoogleApiClient(http);
            Contracts(cloud, handler);
            SettingsMigration(store, directory);
            Check(store.ReadKey() is null, "Isolated credential target was not empty.");
            UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th"), "smoke-secret"));
            Check(store.Load() == new TranslationPreferences("gemini-4-hydrogen", "th") && store.ReadKey() == "smoke-secret", "Credential/settings roundtrip failed.");
            var preferencesJson = File.ReadAllText(store.SettingsPath);
            using (var preferenceDocument = JsonDocument.Parse(preferencesJson))
                Check(!preferencesJson.Contains("smoke-secret", StringComparison.Ordinal) && preferenceDocument.RootElement.GetProperty("Google").GetProperty("Model").GetString() == "gemini-4-hydrogen", "Preferences lost service identity or exposed the secret.");
            using (var locked = new FileStream(store.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { UiPump.Wait(store.SaveAsync(new("gemini-3.8-flash", "en"), "replacement-secret")); throw new InvalidOperationException("Locked settings were replaced."); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            Check(store.ReadKey() == "smoke-secret" && store.Load().Model == "gemini-4-hydrogen", "Failed settings save did not restore the previous key/preferences.");
            handler.Next = (_, _) => Task.FromResult(Translated());
            WindowFlow(fixture, store, cloud, handler, directory, artifacts);
            GoogleProfiles(fixture, Path.Combine(directory, "profiles"), artifacts);
            RealPage(store, cloud, handler, directory, artifacts);
            store.DeleteKey();
            Check(store.ReadKey() is null, "Forget key failed.");
            Console.WriteLine("PASS: Google REST/schema/model pagination, native credential migration/isolation/rollback, stale/cancelled translation, page/selection ownership, Undo, settings modal and save/export flow.");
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

    private static void GoogleProfiles(ImportedPage fixture, string directory, string? artifacts)
    {
        const string workKey = "fixture-work-key";
        const string testKey = "fixture-testing-key-for-the-profile-mask";
        const string profileName = "คีย์ free";
        var store = new TranslationSettingsStore(directory);
        UiPump.Wait(store.SaveAsync(new("gemini-3.8-flash"), workKey));
        using var handler = new Handler();
        using var http = new HttpClient(handler);
        var cloud = new GoogleApiClient(http);
        var window = new MainWindow(store, cloud) { Width = 1100, Height = 650 };
        Guid testId = default;
        void Close()
        {
            window.Document.MarkSaved(window.Document.CaptureSnapshot());
            window.Close();
            // The close handler must finish writing the workflow checkpoint before fixture cleanup.
            UiPump.Until(() => !window.IsVisible);
        }
        TextBox KeyInput() => window.FindControl<TextBox>("CloudKeyInput")!;
        bool ShowsMaskedKey(string key) => string.IsNullOrEmpty(KeyInput().Text) &&
            KeyInput().PlaceholderText == new string('●', key.Length);
        ComboBox Profiles() => window.FindControl<ComboBox>("CloudProfileInput")!;
        string? ProfileLinkLabel() => window.FindControl<TextBlock>("GoogleProfileLabel")!.Text;
        void OpenProfileLink()
        {
            var link = window.FindControl<HyperlinkButton>("GoogleProfileButton")!;
            Dispatcher.UIThread.RunJobs();
            var point = link.TranslatePoint(new Point(link.Bounds.Width / 2, link.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Check(window.SettingsSurface.IsVisible, "Clicking the profile link did not open settings.");
        }
        void Test(string key)
        {
            handler.ExpectedKey = key;
            var calls = handler.Calls;
            var button = window.FindControl<Button>("TestTextButton")!;
            Click(window, "TestTextButton");
            UiPump.Until(() => handler.Calls == calls + 1 && button.IsEnabled);
            Check(window.FindControl<TextBlock>("CloudSettingsStatus")!.Text!.StartsWith("แปลข้อความสำเร็จ", StringComparison.Ordinal),
                "Test did not use the selected profile.");
        }
        void Frame(Window surface, string name)
        {
            if (artifacts is null) return;
            Directory.CreateDirectory(artifacts);
            using var frame = surface.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(artifacts, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        try
        {
            window.Show();
            OpenProfileLink();
            Check(ProfileLinkLabel() == "API · ค่าเริ่มต้น" && ShowsMaskedKey(workKey),
                "Existing key was not masked in the default profile.");
            Check(handler.Calls == 0, "Opening API profiles sent a request.");
            Click(window, "AddGoogleProfileButton");
            testId = ((GoogleApiProfile)Profiles().SelectedItem!).Id;
            Check(KeyInput().PlaceholderText == "วาง Google API key", "An unconfigured profile displayed masked dots.");
            var nameInput = window.FindControl<TextBox>("CloudProfileName")!;
            void Rename(string name, Key key)
            {
                nameInput.Text = name;
                nameInput.Focus();
                window.SettingsSurface.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
                window.SettingsSurface.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
                Dispatcher.UIThread.RunJobs();
                Check(window.SettingsSurface.IsVisible && !nameInput.IsVisible &&
                    ((GoogleApiProfile)Profiles().SelectedItem!).Name == profileName, "Rename key failed or closed settings.");
            }
            Rename(profileName, Key.Enter);
            Click(window, "RenameGoogleProfileButton");
            Rename("ยกเลิกชื่อ", Key.Escape);
            KeyInput().Text = testKey;
            Test(testKey);
            Profiles().SelectedIndex = 0;
            Check(ShowsMaskedKey(workKey),
                "An unsaved key crossed profiles.");
            Test(workKey);
            Profiles().SelectedIndex = 1;
            Check(ProfileLinkLabel() == "API · ค่าเริ่มต้น" && KeyInput().Text == testKey && store.ReadKey(testId) is null,
                "Testing selected a work profile or persisted its draft key.");
            handler.ExpectedKey = testKey;
            handler.Next = (_, _) => Task.FromResult(CloudFixture.Models("gemini-3.8-flash"));
            Click(window, "LoadCloudModelsButton");
            UiPump.Until(() => window.FindControl<Button>("LoadCloudModelsButton")!.IsEnabled);
            Click(window, "SaveCloudSettingsButton");
            UiPump.Until(() => !window.SettingsSurface.IsVisible);
            Check(ProfileLinkLabel() == $"API · {profileName}" && store.ReadKey() == testKey && store.ReadKey(Guid.Empty) == workKey,
                "Saving the profile did not isolate and select the right key.");
            var saved = store.LoadApplication();
            var json = File.ReadAllText(store.SettingsPath);
            Check(!json.Contains(workKey, StringComparison.Ordinal) && !json.Contains(testKey, StringComparison.Ordinal),
                "Profile metadata exposed credentials.");
            using (var locked = new FileStream(store.SettingsPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try
                {
                    UiPump.Wait(store.SaveProfilesAsync(saved, new Dictionary<Guid, string> { [testId] = "new-test-key" },
                        deletedKeys: new HashSet<Guid> { Guid.Empty }));
                    throw new InvalidOperationException("Locked profile metadata was replaced.");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            Check(store.ReadKey(Guid.Empty) == workKey && store.ReadKey(testId) == testKey,
                "A failed settings save changed saved profile keys.");
            Close();
            store = new TranslationSettingsStore(directory);
            window = new MainWindow(store, cloud) { Width = 1100, Height = 650 };
            window.Show();
            Frame(window, "active-api-profile");
            OpenProfileLink();
            Check(((GoogleApiProfile)Profiles().SelectedItem!).Id == testId && ProfileLinkLabel() == $"API · {profileName}" &&
                ShowsMaskedKey(testKey), "Reopening lost the saved profile or its key's mask length.");
            Frame(window.SettingsSurface, "google-api-profiles");
            Click(window, "DeleteCloudKeyButton");
            Check(window.FindControl<Border>("CloudKeyDeleteConfirmation")!.IsVisible &&
                window.FindControl<TextBlock>("CloudKeyDeleteQuestion")!.Text!.Contains(profileName, StringComparison.Ordinal) &&
                store.ReadKey(testId) == testKey, "The key was deleted before profile-specific confirmation.");
            Click(window, "CancelCloudKeyDeleteButton");
            Check(store.ReadKey(testId) == testKey, "Cancelling key deletion removed the saved key.");
            Profiles().SelectedIndex = 0;
            Click(window, "DeleteCloudKeyButton");
            Click(window, "ConfirmCloudKeyDeleteButton");
            Check(store.ReadKey(Guid.Empty) == workKey && store.ReadKey(testId) == testKey &&
                window.FindControl<TextBlock>("CloudKeyState")!.Text!.Contains("เมื่อบันทึก"), "Deletion escaped the settings draft.");
            Click(window, "CancelCloudSettingsButton");
            Check(store.ReadKey(Guid.Empty) == workKey && store.LoadApplication().ActiveGoogleProfileId == testId && ProfileLinkLabel() == $"API · {profileName}",
                "Cancelling a profile switch changed the active profile.");
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(fixture.Document with { Id = Guid.NewGuid() }))]);
            window.Document.AddText(20, 20);
            window.Document.UpdateText(window.Document.SelectedText! with { Source = "Hello." });
            handler.ExpectedKey = testKey;
            handler.Next = (_, _) => Task.FromResult(Translated());
            var before = handler.Calls;
            UiPump.Wait(window.TranslateSelectedAsync());
            Check(handler.Calls == before + 1, "Work did not use the persisted active profile.");
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { window.Document.SelectedPageId!.Value },
                WorkflowRecipe.TranslateOnly, replace: true, inWorkspace: true));
            Check(window.AutomationRun is { Complete: true, CredentialProfileId: var runProfile } && runProfile == testId &&
                handler.Calls == before + 2, "Automation did not capture and use the active profile.");
            OpenProfileLink();
            Click(window, "DeleteGoogleProfileButton");
            Check(Profiles().ItemCount == 1 && !window.FindControl<Button>("DeleteGoogleProfileButton")!.IsEnabled &&
                store.ReadKey(testId) == testKey && ShowsMaskedKey(workKey), "Deleting a draft lost a credential or enabled deleting the last profile.");
            Click(window, "CancelCloudSettingsButton");
            OpenProfileLink();
            Check(Profiles().ItemCount == 2 && ShowsMaskedKey(testKey), "Cancel did not restore the removed profile.");
            Click(window, "DeleteGoogleProfileButton");
            Click(window, "SaveCloudSettingsButton");
            UiPump.Until(() => !window.SettingsSurface.IsVisible);
            Check(store.LoadApplication().GoogleProfiles.Length == 1 && store.ReadKey(testId) is null &&
                store.ReadKey() == workKey, "Save did not remove exactly the selected profile and its credential.");
            OpenProfileLink();
            Click(window, "DeleteCloudKeyButton");
            Click(window, "ConfirmCloudKeyDeleteButton");
            Click(window, "SaveCloudSettingsButton");
            UiPump.Until(() => !window.SettingsSurface.IsVisible);
            Check(store.ReadKey() is null && store.LoadApplication().GoogleProfiles.Length == 1, "Key-only removal did not commit on Save.");
            Console.WriteLine("PASS: masked existing key, isolated profile drafts, explicit test and work routing, transactional save, compact profile controls, and active profile after reopen.");
        }
        finally
        {
            Close();
            if (testId != Guid.Empty) store.DeleteKey(testId);
            store.DeleteKey(Guid.Empty);
        }
    }

    public static void DevelopmentKey(string? artifacts)
    {
        const string key = "local-development-contract-key";
        var variable = TranslationSettingsStore.DevelopmentKeyVariable;
        var previous = Environment.GetEnvironmentVariable(variable);
        MainWindow? window = null;
        try
        {
            Environment.SetEnvironmentVariable(variable, "  " + key + "  ");
            var store = new TranslationSettingsStore();
            Check(store.UsesDevelopmentKey && store.ReadKey() == key, "Default settings did not use the process-local development key.");
            var isolated = new TranslationSettingsStore(Path.Combine(Path.GetTempPath(), "moxzk-dev-key-" + Guid.NewGuid().ToString("N")));
            Check(!isolated.UsesDevelopmentKey && isolated.ReadKey() is null, "Development key leaked into an isolated test store.");
            Environment.SetEnvironmentVariable(variable, "invalid\nkey");
            try { store.ReadKey(); throw new InvalidOperationException("Malformed development key was accepted."); }
            catch (InvalidDataException ex) { Check(!ex.Message.Contains("invalid\nkey", StringComparison.Ordinal), "Invalid key was printed in an error."); }
            Environment.SetEnvironmentVariable(variable, key);
            using var handler = new Handler();
            using var http = new HttpClient(handler);
            window = new MainWindow(store, new GoogleApiClient(http)) { Width = 1100, Height = 650 };
            window.Show(); Dispatcher.UIThread.RunJobs();
            Click(window, "AppSettingsButton");
            Check(!window.FindControl<TextBox>("CloudKeyInput")!.IsEnabled &&
                string.IsNullOrEmpty(window.FindControl<TextBox>("CloudKeyInput")!.Text) &&
                window.FindControl<TextBox>("CloudKeyInput")!.PlaceholderText == new string('●', key.Length) &&
                !window.FindControl<Button>("DeleteCloudKeyButton")!.IsEnabled,
                "Development mode exposed the key or offered ineffective credential edits.");
            var state = window.FindControl<TextBlock>("CloudKeyState")!.Text!;
            Check(state.Contains("API key สำหรับทดสอบ", StringComparison.Ordinal) && !state.Contains(key, StringComparison.Ordinal), "Development key source was unclear or exposed.");
            Check(handler.Calls == 0, "Opening development settings sent a cloud request.");
            if (artifacts is not null)
            {
                Directory.CreateDirectory(artifacts);
                using var frame = window.SettingsSurface.CaptureRenderedFrame() ?? throw new InvalidOperationException("No development settings frame.");
                frame.Save(Path.Combine(artifacts, "development-key-settings.png"), PngBitmapEncoderOptions.Default);
            }
            window.Close(); window = null;
            Environment.SetEnvironmentVariable(variable, " ");
            Check(!store.UsesDevelopmentKey, "Blank environment value enabled development mode.");
            Console.WriteLine("PASS: process-only development key, isolated credential stores, invalid-key redaction, clear compact settings and no cloud request.");
        }
        finally { window?.Close(); Environment.SetEnvironmentVariable(variable, previous); }
    }

    private static void SettingsMigration(TranslationSettingsStore store, string directory)
    {
        var path = Path.Combine(directory, "translation.json");
        var legacyTarget = "Moxzk.Avalonia.OllamaCloud." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(directory).ToUpperInvariant())));
        var credentials = typeof(TranslationSettingsStore).Assembly.GetType("Moxzk.Desktop.Translation.WindowsCredentials")!;
        var write = credentials.GetMethod("Set")!; var read = credentials.GetMethod("Get")!;
        write.Invoke(null, [legacyTarget, "isolated-obsolete-key"]);
        try
        {
            File.WriteAllText(path, "{\"Model\":\"gemma4:31b\",\"Language\":\"en\"}");
            Check(store.Load() == new TranslationPreferences("", "en") && store.ReadKey() is null, "Legacy model/key were reused as Google settings.");
            File.WriteAllText(path, "{\"Service\":\"GoogleApi\",\"Model\":\"gemini-4-hydrogen\",\"Language\":\"th\"}");
            Check(store.Load().ThinkingLevel == "low", "Settings without a thinking choice did not adopt the app's Low default.");
            File.WriteAllText(path, "{\"Service\":\"GoogleApi\",\"Model\":\"gemini-5-pro\",\"Language\":\"th\"}");
            Check(store.Load().ThinkingLevel == "default", "A model without documented thinking levels was given an assumed level during migration.");
            UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th", "xhigh"), null));
            Check(store.Load().ThinkingLevel == "xhigh", "The saved thinking level did not survive reopening settings.");
            UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "en"), "isolated-new-key"));
            Check((string?)read.Invoke(null, [legacyTarget]) == "isolated-obsolete-key" && store.ReadKey() == "isolated-new-key", "Google save deleted or overwrote an Ollama credential.");
            store.DeleteKey();
            Check(store.ReadKey() is null && (string?)read.Invoke(null, [legacyTarget]) == "isolated-obsolete-key", "Forgetting the Google key touched the old service key.");
            foreach (var json in new[] { "{\"Service\":\"Other\",\"Model\":\"gemini-4-hydrogen\",\"Language\":\"en\"}",
                "{\"Service\":\"GoogleApi\",\"Model\":\"gemma4:31b\",\"Language\":\"en\"}", "{\"Model\":\"gemma4:31b\",\"Language\":\"invalid\"}",
                "{\"Service\":\"GoogleApi\",\"Model\":\"gemini-3.8-flash\",\"Language\":\"th\",\"ThinkingLevel\":\"xhigh\"}",
                "{\"Service\":\"GoogleApi\",\"Model\":\"gemini-4-hydrogen\",\"Language\":\"th\",\"ThinkingLevel\":null}" })
            {
                File.Delete(store.SettingsPath);
                File.WriteAllText(path, json);
                try { store.Load(); throw new InvalidOperationException("Invalid service/model/language preferences were accepted."); }
                catch (InvalidDataException) { }
            }
        }
        finally { write.Invoke(null, [legacyTarget, null]); store.DeleteKey(); File.Delete(path); File.Delete(store.SettingsPath); }
    }

    private static void Contracts(GoogleApiClient cloud, Handler handler)
    {
        async Task<string> Translate(string key, string model, string source, string language, StoryContext owner, CancellationToken token, string level = "low")
        {
            var id = Guid.NewGuid();
            var frame = new DialogueFrame(id, source, "", true, new(Guid.NewGuid(), Guid.NewGuid(), id, source, ""));
            var result = await cloud.TranslateAsync(key, model, [frame], language, new(owner, "", [], "", ""), false, level, token);
            return result.Translations.Single().Text;
        }

        var page = 0;
        handler.Next = (request, _) =>
        {
            Check(request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/v1beta/models", "Model discovery changed destination or generated content.");
            if (page++ == 0)
            {
                Check(!request.RequestUri!.Query.Contains("pageToken", StringComparison.Ordinal), "First model page reused a stale token.");
                return Task.FromResult(Reply("{\"models\":[{\"name\":\"models/gemini-4-hydrogen\",\"supportedGenerationMethods\":[\"generateContent\"]},{\"name\":\"models/gemini-3-pro-image\",\"supportedGenerationMethods\":[\"generateContent\"]},{\"name\":\"models/gemini-embedding-2\",\"supportedGenerationMethods\":[\"embedContent\"]}],\"nextPageToken\":\"page +/2\"}"));
            }
            Check(Uri.UnescapeDataString(request.RequestUri!.Query).Contains("pageToken=page +/2", StringComparison.Ordinal), "Model page token was not encoded and followed.");
            return Task.FromResult(CloudFixture.Models("gemini-3.8-flash", "gemini-4-hydrogen", "gemini-flash-latest", "gemini-3.8-flash-tts"));
        };
        Check(UiPump.Wait(cloud.ListModelsAsync("smoke-secret", default)).SequenceEqual(new[] { "gemini-3.8-flash", "gemini-4-hydrogen", "gemini-flash-latest" }) && page == 2, "Google model pagination/filtering/discovery failed.");
        handler.Next = (_, _) => Task.FromResult(Translated());
        Check(UiPump.Wait(Translate("smoke-secret", "gemini-4-hydrogen", "ARE YOU AWAKE?", "th", new(), default)) == "ตื่นแล้วเหรอ?", "Non-streamed translation failed.");
        using (var body = JsonDocument.Parse(handler.Body!))
        {
            var instruction = body.RootElement.GetProperty("system_instruction").GetString()!;
            Check(instruction.Contains("For Thai lettering", StringComparison.Ordinal) &&
                instruction.Contains("natural contemporary spoken Thai", StringComparison.Ordinal) &&
                instruction.Contains("Keep trailing particles minimal", StringComparison.Ordinal) &&
                instruction.Contains("ครับ/ค่ะ", StringComparison.Ordinal),
                "Thai lettering lost the conversational register guidance in the actual request.");
            Check(body.RootElement.GetProperty("stream").ValueKind == JsonValueKind.False &&
                body.RootElement.GetProperty("store").ValueKind == JsonValueKind.False && body.RootElement.GetProperty("background").ValueKind == JsonValueKind.False &&
                !body.RootElement.TryGetProperty("previous_interaction_id", out _) && !body.RootElement.TryGetProperty("messages", out _) &&
                body.RootElement.GetProperty("response_format").GetProperty("mime_type").GetString() == "application/json" &&
                body.RootElement.GetProperty("response_format").GetProperty("schema").GetProperty("properties").TryGetProperty("translations", out _) &&
                !body.RootElement.GetProperty("response_format").GetProperty("schema").GetProperty("properties").TryGetProperty("memory", out _) &&
                CloudFixture.Frames(handler.Body!).Single().GetProperty("source").GetString() == "ARE YOU AWAKE?" &&
                body.RootElement.GetProperty("input").ValueKind == JsonValueKind.String, "Cloud request changed source, streamed output or uploaded artwork.");
        }
        handler.Next = (_, _) => Task.FromResult(Translated("Ready?"));
        Check(UiPump.Wait(Translate("smoke-secret", "gemini-4-hydrogen", "준비됐어?", "en", new(), default)) == "Ready?",
            "English translation failed.");
        using (var body = JsonDocument.Parse(handler.Body!))
        {
            var instruction = body.RootElement.GetProperty("system_instruction").GetString()!;
            Check(instruction.Contains("Translate comic lettering into English", StringComparison.Ordinal) &&
                !instruction.Contains("For Thai lettering", StringComparison.Ordinal), "Thai register guidance spilled into another language.");
        }
        handler.Next = (_, _) => Task.FromResult(Translated());
        string Reject(Action action)
        {
            try { action(); } catch (TranslationException ex) { Check(!ex.Message.Contains("smoke-secret", StringComparison.Ordinal), "Error exposed a credential."); return ex.Message; }
            throw new InvalidOperationException("Invalid cloud response/input was accepted.");
        }
        foreach (var (model, levels) in new[]
        {
            ("gemini-4-hydrogen", new[] { "default", "low", "medium", "high", "xhigh" }),
            ("gemini-3.8-flash", new[] { "default", "low", "medium", "high" }),
            ("gemini-3.5-flash-lite", new[] { "default", "minimal", "low", "medium", "high" }),
            ("gemini-3-pro-preview", new[] { "default", "low", "high" }),
            ("gemini-5-pro", new[] { "default" })
        })
        {
            foreach (var level in levels)
            {
                UiPump.Wait(Translate("smoke-secret", model, "source", "th", new(), default, level));
                using var body = JsonDocument.Parse(handler.Body!);
                var config = body.RootElement.GetProperty("generation_config");
                Check(level == "default" ? !config.TryGetProperty("thinking_level", out _) : config.GetProperty("thinking_level").GetString() == level,
                    "The chosen thinking level was not sent, or Default forced an explicit level.");
            }
            var beforeUnsupported = handler.Calls;
            foreach (var level in new[] { "minimal", "low", "medium", "high", "xhigh", "invalid" }.Except(levels))
                Reject(() => UiPump.Wait(Translate("smoke-secret", model, "source", "th", new(), default, level)));
            Check(handler.Calls == beforeUnsupported, "An unsupported thinking level reached the network.");
        }
        handler.Next = (_, _) => Task.FromResult(Reply("{\"models\":[],\"nextPageToken\":\"repeated\"}"));
        var beforeLoop = handler.Calls;
        Reject(() => UiPump.Wait(cloud.ListModelsAsync("smoke-secret", default)));
        Check(handler.Calls == beforeLoop + 2, "Repeated model pagination token did not stop discovery.");
        handler.Next = async (request, _) =>
        {
            using var response = CloudFixture.Reply(await request.Content!.ReadAsStringAsync(), _ => "คำตอบจริง");
            var outer = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            outer["steps"]!.AsArray().Insert(0, new JsonObject { ["type"] = "thought", ["summary"] = "private thought text" });
            return Reply(outer.ToJsonString());
        };
        Check(UiPump.Wait(Translate("smoke-secret", "gemini-4-hydrogen", "source", "th", new(), default)) == "คำตอบจริง", "Thought metadata was treated as translated dialogue.");
        foreach (var (status, body, expected) in new (int, string, string[])[]
        {
            (400, """{"error":{"status":"INVALID_ARGUMENT","message":"smoke-secret","details":[{"reason":"API_KEY_INVALID"}]}}""", ["HTTP 400", "API_KEY_INVALID"]),
            (403, """{"error":{"details":[{"reason":"SERVICE_DISABLED"}]}}""", ["HTTP 403", "เปิด Generative"]),
            (400, """{"error":{"details":[{"fieldViolations":[{"field":"generation_config.thinking_level"}]}]}}""", ["Thinking"]),
            (429, """{"error":{"status":"RESOURCE_EXHAUSTED","details":[{"violations":[{"quotaId":"GenerateRequestsPerDayPerProject"}]},{"retryDelay":"4.2s"}]}}""", ["รายวัน", "5 วินาที"]),
            (429, """{"error":{"details":[{"violations":[{"quotaId":"InputTokensPerMinute"}]}]}}""", ["โทเคนต่อนาที"]),
            (502, "smoke-secret", ["HTTP 502"]),
            (403, new string('x', 65537), ["HTTP 403"]),
            (200, """{"status":"failed","errors":[{"code":"https://example.test/content_blocked","message":"smoke-secret"}]}""", ["บล็อกเนื้อหา"]),
            (200, """{"status":"incomplete","error":{"code":"max_tokens"}}""", ["โทเคน"]),
            (200, """{"status":"requires_continuation"}""", ["requires_continuation"]),
            (200, """{"status":"completed","steps":[]}""", ["ว่าง"])
        })
        {
            handler.Next = (_, _) => Task.FromResult(Reply(body, (HttpStatusCode)status));
            var failure = Reject(() => UiPump.Wait(Translate("smoke-secret", "gemini-4-hydrogen", "source", "th", new(), default)));
            Check(expected.All(part => failure.Contains(part)), "Missing Google diagnostic: " + failure);
        }
        handler.Next = (_, _) =>
        {
            var response = Reply("smoke-secret", HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(12));
            return Task.FromResult(response);
        };
        Check(Reject(() => UiPump.Wait(cloud.ListModelsAsync("smoke-secret", default))).Contains("12 วินาที"), "Lost Retry-After.");
        handler.Next = (_, _) => throw new HttpRequestException(HttpRequestError.NameResolutionError, "smoke-secret");
        Check(Reject(() => UiPump.Wait(cloud.ListModelsAsync("smoke-secret", default))).Contains("DNS"), "Lost DNS error.");
        foreach (var code in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.TooManyRequests, HttpStatusCode.PaymentRequired, HttpStatusCode.NotFound, HttpStatusCode.InternalServerError })
        {
            handler.Next = (_, _) => Task.FromResult(Reply("private server body smoke-secret", code));
            var beforeFailure = handler.Calls;
            Reject(() => UiPump.Wait(Translate("smoke-secret", "gemini-4-hydrogen", "source", "th", new(), default)));
            Check(handler.Calls == beforeFailure + 1, "Failed inference automatically retried a metered request.");
        }
        foreach (var json in new[] { "[]", "not JSON", "{}", "{\"status\":\"in_progress\"}",
            "{\"status\":\"completed\",\"steps\":[{\"type\":\"model_output\",\"content\":[{\"type\":\"text\",\"text\":\" \"}]}]}",
            "{\"status\":\"incomplete\",\"error\":{\"code\":\"max_tokens\"},\"steps\":[]}",
            "{\"status\":\"failed\",\"error\":{\"code\":\"content_blocked\",\"message\":\"smoke-secret\"},\"steps\":[]}",
            "{\"status\":\"completed\",\"errors\":[{\"code\":\"content_blocked\",\"message\":\"smoke-secret\"}],\"steps\":[]}",
            "{\"status\":\"completed\",\"output_text\":\"SDK convenience property is not REST output\"}",
            new string('x', 1024 * 1024 + 1) })
        {
            handler.Next = (_, _) => Task.FromResult(Reply(json));
            Reject(() => UiPump.Wait(Translate("smoke-secret", "gemini-4-hydrogen", "source", "th", new(), default)));
        }
        handler.Next = (_, _) => throw new HttpRequestException("private transport detail");
        Reject(() => UiPump.Wait(Translate("smoke-secret", "gemini-4-hydrogen", "source", "th", new(), default)));
        handler.Next = (_, _) => throw new TaskCanceledException();
        Reject(() => UiPump.Wait(Translate("smoke-secret", "gemini-4-hydrogen", "source", "th", new(), default)));
        var calls = handler.Calls;
        Reject(() => UiPump.Wait(Translate("", "gemini-4-hydrogen", "source", "th", new(), default)));
        foreach (var invalid in new[] { "gemma4:31b", "gemini-flash-latest/..", "gemini-3-pro-image", "../gemini-4-hydrogen", "gemini-4-hydrogen\nsecret" })
            Reject(() => UiPump.Wait(Translate("smoke-secret", invalid, "source", "th", new(), default)));
        Reject(() => UiPump.Wait(Translate("smoke-secret", "gemini-4-hydrogen", new string('x', 20001), "th", new(), default)));
        Check(handler.Calls == calls, "Invalid input reached the network.");
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { UiPump.Wait(Translate("smoke-secret", "gemini-4-hydrogen", "source", "th", new(), cancelled.Token)); throw new InvalidOperationException("Cancellation was ignored."); }
        catch (OperationCanceledException) { }
    }

    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!;
        Check(button.IsEffectivelyEnabled, "Disabled test action: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void WindowFlow(ImportedPage fixture, TranslationSettingsStore store, GoogleApiClient cloud, Handler handler, string directory, string? artifacts)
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
        using (var sent = JsonDocument.Parse(handler.Body!))
            Check(sent.RootElement.GetProperty("generation_config").GetProperty("thinking_level").GetString() == "low", "Selected-frame translation ignored the saved thinking level.");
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

        handler.Next = (_, _) => Task.FromResult(Reply("""{"error":{"message":"smoke-secret","details":[{"reason":"API_KEY_INVALID"}]}}""", HttpStatusCode.BadRequest));
        UiPump.Wait(window.TranslateSelectedAsync());
        Check(document.SelectedText == original && ToastChecks.Host(window).History[0] is { Activity: ToastActivity.Translate } notice &&
              notice.Title.Contains("แปลไม่สำเร็จ") && notice.Details is { } detail && detail.Contains("HTTP 400") &&
              detail.Contains("API_KEY_INVALID") && !detail.Contains("smoke-secret"), "Failed translation lost work, activity or its error.");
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

        Click(window, "AppSettingsButton");
        Check(window.FindControl<Border>("TranslationPrompt")!.IsVisible && !window.FindControl<Grid>("WorkspaceSurface")!.IsEnabled, "Settings did not isolate focus/input.");
        Check(string.IsNullOrEmpty(window.FindControl<TextBox>("CloudKeyInput")!.Text), "Settings revealed the stored secret.");
        handler.Next = (_, _) => Task.FromResult(CloudFixture.Models("gemini-4-hydrogen", "gemini-3.8-flash"));
        Click(window, "LoadCloudModelsButton");
        UiPump.Until(() => window.FindControl<Button>("LoadCloudModelsButton")!.IsEnabled);
        var thinkingInput = window.FindControl<ComboBox>("CloudThinkingInput")!;
        void ChooseThinking(string label) => thinkingInput.SelectedItem = thinkingInput.Items.Cast<object>().Single(item => item.ToString()!.Equals(label, StringComparison.Ordinal));
        Check(thinkingInput.SelectedItem!.ToString()!.Equals("ต่ำ", StringComparison.Ordinal), "Initial thinking selection was not Low.");
        ChooseThinking("สูงมาก");
        window.FindControl<ComboBox>("CloudModelInput")!.SelectedItem = "gemini-3.8-flash";
        Check(thinkingInput.SelectedItem!.ToString()!.Equals("ต่ำ", StringComparison.Ordinal) && !thinkingInput.Items.Cast<object>().Any(item => item.ToString()!.Equals("สูงมาก", StringComparison.Ordinal)),
            "Changing models retained an unsupported thinking level.");
        ChooseThinking("สูง");
        Click(window, "SaveCloudSettingsButton");
        UiPump.Until(() => !window.FindControl<Border>("TranslationPrompt")!.IsVisible);
        Check(store.Load() is { Model: "gemini-3.8-flash", ThinkingLevel: "high" } && store.ReadKey() == "smoke-secret" && !document.IsDirty, "Settings lost thinking/key or changed project content.");
        Check(window.FindControl<Button>("AppSettingsButton")!.IsEnabled, "Settings save left the workspace locked.");
        window.FindControl<ComboBox>("ModelPicker")!.SelectedItem = "gemini-4-hydrogen";
        UiPump.Until(() => window.FindControl<Button>("AppSettingsButton")!.IsEnabled);
        Check(store.Load().Model == "gemini-4-hydrogen", "Toolbar model choice was not saved.");
        Click(window, "AppSettingsButton");
        Check(thinkingInput.SelectedItem!.ToString()!.Equals("สูง", StringComparison.Ordinal), "Reopening settings lost the saved thinking choice.");
        ChooseThinking("สูงมาก"); Click(window, "SaveCloudSettingsButton");
        UiPump.Until(() => !window.FindControl<Border>("TranslationPrompt")!.IsVisible);
        window.FindControl<ComboBox>("ModelPicker")!.SelectedItem = "gemini-3.8-flash";
        UiPump.Until(() => window.FindControl<Button>("AppSettingsButton")!.IsEnabled);
        Check(store.Load().ThinkingLevel == "low", "Toolbar model changes retained an incompatible thinking level.");
        window.FindControl<ComboBox>("ModelPicker")!.SelectedItem = "gemini-4-hydrogen";
        UiPump.Until(() => window.FindControl<Button>("AppSettingsButton")!.IsEnabled);
        if (artifacts is not null)
        {
            window.Width = 1100; window.Height = 650;
            Click(window, "AppSettingsButton");
            window.SettingsSurface.FindControl<ListBox>("Categories")!.SelectedIndex = Moxzk.Desktop.Views.SettingsWindow.GoogleCategoryIndex;
            Dispatcher.UIThread.RunJobs();
            foreach (var name in new[] { "CloudKeyInput", "CloudModelInput", "CloudLanguageInput", "GoogleAdvanced", "SaveCloudSettingsButton", "CancelCloudSettingsButton" })
            {
                var control = window.FindControl<Control>(name)!; var point = control.TranslatePoint(default, window.SettingsSurface)!.Value;
                Check(control.Bounds.Width > 0 && point.X >= 0 && point.Y >= 0 && point.X + control.Bounds.Width <= window.SettingsSurface.Bounds.Width + 1 &&
                    point.Y + control.Bounds.Height <= window.SettingsSurface.Bounds.Height + 1, "Google settings control escaped the compact viewport: " + name);
            }
            var advanced = window.FindControl<Button>("GoogleAdvanced")!;
            var closedBounds = advanced.Bounds;
            Check(!thinkingInput.IsEffectivelyVisible, "Thinking settings opened in the common Google form.");
            Click(window, "GoogleAdvanced");
            UiPump.Until(() => thinkingInput.IsEffectivelyVisible && thinkingInput.Bounds.Width > 0);
            Check(advanced.Bounds == closedBounds && !window.FindControl<TextBox>("CloudKeyInput")!.IsEffectivelyVisible,
                "Advanced Google settings reflowed the button or left the common form visible.");
            using var frame = window.SettingsSurface.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(artifacts, "translation-settings.png"), PngBitmapEncoderOptions.Default);
            Click(window, "CancelCloudSettingsButton");
        }
        Click(window, "AppSettingsButton"); ChooseThinking("ปานกลาง"); Click(window, "CancelCloudSettingsButton");
        Check(store.Load().ThinkingLevel == "low" && !document.IsDirty, "Cancelling thinking settings saved changes or modified the project.");
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(fixture.Document with { Id = Guid.NewGuid() }))]);
        document.AddRegion(20, 20, 80, 40);
        document.UpdateWorkflow(new WorkflowRecipe { Images = ImageInputMode.Page });
        var beforeBlank = handler.Calls;
        UiPump.Wait(window.TranslateSelectedAsync());
        Check(handler.Calls == beforeBlank, "A source-free manual frame was sent to translation.");
        document.UpdateSource("KABUKICHO MAIN STREET");
        document.UpdateRegion(document.SelectedRegion! with { Kind = TextRegionKind.BackgroundText });
        handler.Next = (_, _) => Task.FromResult(Translated("ถนนหลักคาบูกิโจ"));
        UiPump.Wait(window.TranslateSelectedAsync());
        using (var sent = JsonDocument.Parse(handler.Body!))
        {
            var input = sent.RootElement.GetProperty("input");
            Check(input.ValueKind == JsonValueKind.Array && input.EnumerateArray().Count(part => part.GetProperty("type").GetString() == "image") == 1 &&
                document.SelectedText is { Text: "ถนนหลักคาบูกิโจ" },
                "Explicit sign translation did not honor the project's full-page attachment or create lettering.");
        }
        document.MarkSaved(document.CaptureSnapshot());
        window.Close();
        store.DeleteKey();
        UiPump.Wait(store.SaveAsync(new(), null));
        var unconfigured = new MainWindow(store, cloud);
        unconfigured.Show();
        var fresh = UiPump.Wait(ImageImport.DecodeAsync(fixture.Document with { Id = Guid.NewGuid() }));
        unconfigured.AddImages([fresh]);
        unconfigured.Document.AddText(20, 20);
        unconfigured.Document.UpdateText(unconfigured.Document.SelectedText! with { Source = "ARE YOU AWAKE?" });
        calls = handler.Calls;
        UiPump.Wait(unconfigured.TranslateSelectedAsync());
        Check(unconfigured.FindControl<Border>("TranslationPrompt")!.IsVisible && handler.Calls == calls, "Missing key should open configuration without sending a request.");
        var initialThinking = unconfigured.FindControl<ComboBox>("CloudThinkingInput")!;
        Check(!initialThinking.IsEnabled, "Thinking selection was available without a model.");
        unconfigured.FindControl<TextBox>("CloudKeyInput")!.Text = "smoke-secret";
        handler.Next = (_, _) => Task.FromResult(CloudFixture.Models("gemini-4-hydrogen"));
        Click(unconfigured, "LoadCloudModelsButton");
        UiPump.Until(() => unconfigured.FindControl<Button>("LoadCloudModelsButton")!.IsEnabled);
        unconfigured.FindControl<ComboBox>("CloudModelInput")!.SelectedItem = "gemini-4-hydrogen";
        Check(initialThinking.IsEnabled && initialThinking.SelectedItem!.ToString()!.Equals("ต่ำ", StringComparison.Ordinal), "First model selection used the model default instead of the app's Low default.");
        Click(unconfigured, "CancelCloudSettingsButton");
        Check(unconfigured.Document.SelectedText!.Source == "ARE YOU AWAKE?", "Cancelling setup lost source text.");
        unconfigured.Document.MarkSaved(unconfigured.Document.CaptureSnapshot());
        unconfigured.Close();
        UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th"), "smoke-secret"));
    }

    private static void RealPage(TranslationSettingsStore store, GoogleApiClient cloud, Handler handler, string directory, string? artifacts)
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

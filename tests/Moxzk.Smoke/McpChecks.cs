using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Mcp;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Views;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class McpChecks
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class NoCloudHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException($"Unexpected Google network request during MCP smoke test: {request.RequestUri}");
    }

    private static void Click(Control control)
    {
        Check(control.IsEffectivelyEnabled, $"Disabled MCP control: {control.Name}");
        control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static PageDocument CreateFixturePage(string name, params SourceRegion[] regions)
    {
        using var bitmap = new SKBitmap(900, 1200);
        bitmap.Erase(SKColors.White);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return new PageDocument(Guid.NewGuid(), name, png.ToArray(), 900, 1200, []) { Regions = [.. regions] };
    }

    private static (string FileName, string Arguments) ResolveMcpProxyLaunch()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "Moxzk.Mcp.exe"),
            Path.Combine(baseDir, "Moxzk.Mcp.dll")
        };

        // Artifacts layout: <compiled>/bin/Moxzk.Smoke/<config>/ -> <compiled>/bin/Moxzk.Mcp/<config>/
        var baseInfo = new DirectoryInfo(baseDir);
        var configName = baseInfo.Name;
        if (baseInfo.Parent is { Name: "Moxzk.Smoke" } smokeParent && smokeParent.Parent is { } binDir)
        {
            candidates.Add(Path.Combine(binDir.FullName, "Moxzk.Mcp", configName, "Moxzk.Mcp.exe"));
            candidates.Add(Path.Combine(binDir.FullName, "Moxzk.Mcp", configName, "Moxzk.Mcp.dll"));
        }

        // Standard repo layout: walk up to find src/Moxzk.Mcp/bin
        for (var dir = baseInfo; dir is not null; dir = dir.Parent)
        {
            var mcpBin = Path.Combine(dir.FullName, "src", "Moxzk.Mcp", "bin");
            if (!Directory.Exists(mcpBin)) continue;
            foreach (var cfg in new[] { "Release", "Debug" })
            {
                candidates.Add(Path.Combine(mcpBin, cfg, "net10.0", "Moxzk.Mcp.exe"));
                candidates.Add(Path.Combine(mcpBin, cfg, "net10.0", "Moxzk.Mcp.dll"));
            }
            break;
        }

        foreach (var path in candidates)
        {
            var full = Path.GetFullPath(path);
            if (!File.Exists(full)) continue;
            if (full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return (full, "");
            var dotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "dotnet.exe");
            return (File.Exists(dotnet) ? dotnet : "dotnet", $"\"{full}\"");
        }

        throw new FileNotFoundException("Could not locate Moxzk.Mcp executable for MCP smoke tests.");
    }

    private sealed class McpStdioClient : IDisposable
    {
        private readonly Process _process;
        private readonly StreamWriter _stdin;
        private readonly StreamReader _stdout;
        private int _nextId = 1;

        public McpStdioClient(string registryDir)
        {
            var (fileName, arguments) = ResolveMcpProxyLaunch();
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = Utf8NoBom,
                StandardOutputEncoding = Utf8NoBom,
                CreateNoWindow = true
            };
            psi.Environment["MOXZK_MCP_REGISTRY_DIR"] = registryDir;
            _process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start Moxzk.Mcp.");
            _stdin = _process.StandardInput;
            _stdout = _process.StandardOutput;
        }

        public JsonObject Request(string method, JsonNode? parameters = null)
        {
            var id = _nextId++;
            var msg = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["method"] = method
            };
            if (parameters is not null) msg["params"] = parameters;
            var line = msg.ToJsonString();

            var responseLine = UiPump.Wait(SendAndReadAsync(line));
            Check(!string.IsNullOrWhiteSpace(responseLine), $"Empty JSON-RPC response for {method}.");
            var parsed = JsonNode.Parse(responseLine!)?.AsObject()
                ?? throw new InvalidOperationException($"Invalid JSON-RPC response for {method}: {responseLine}");
            Check(parsed["id"]?.GetValue<int>() == id, $"Mismatched JSON-RPC id for {method}.");
            return parsed;
        }

        public void Notify(string method, JsonNode? parameters = null)
        {
            var msg = new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method
            };
            if (parameters is not null) msg["params"] = parameters;
            UiPump.Wait(WriteLineAsync(msg.ToJsonString()));
        }

        public (bool IsError, string Text, JsonObject? Json) CallTool(string name, JsonObject? arguments = null)
        {
            var response = Request("tools/call", new JsonObject
            {
                ["name"] = name,
                ["arguments"] = arguments ?? new JsonObject()
            });
            Check(response["error"] is null, $"JSON-RPC protocol error calling {name}: {response["error"]}");
            var result = response["result"]!.AsObject();
            var isError = result["isError"]?.GetValue<bool>() == true;
            var content = result["content"]!.AsArray();
            var text = content.OfType<JsonObject>()
                .FirstOrDefault(c => c["type"]?.GetValue<string>() == "text")?["text"]?.GetValue<string>() ?? "";
            JsonObject? json = null;
            if (!isError && text.StartsWith('{'))
            {
                try { json = JsonNode.Parse(text)?.AsObject(); }
                catch (JsonException) { }
            }
            return (isError, text, json);
        }

        private async Task WriteLineAsync(string line)
        {
            await _stdin.WriteLineAsync(line).ConfigureAwait(false);
            await _stdin.FlushAsync().ConfigureAwait(false);
        }

        private async Task<string?> SendAndReadAsync(string line)
        {
            await _stdin.WriteLineAsync(line).ConfigureAwait(false);
            await _stdin.FlushAsync().ConfigureAwait(false);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            return await _stdout.ReadLineAsync(cts.Token).ConfigureAwait(false);
        }

        public void Dispose()
        {
            try
            {
                _stdin.Close();
                if (!_process.WaitForExit(3000))
                    _process.Kill(entireProcessTree: true);
            }
            catch { }
            finally
            {
                _process.Dispose();
            }
        }
    }

    public static void Run(string? artifacts)
    {
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-mcp-" + Guid.NewGuid().ToString("N"));
        var registryDir = Path.Combine(directory, "mcp-windows");
        var settingsDir = Path.Combine(directory, "settings");
        Directory.CreateDirectory(registryDir);
        Directory.CreateDirectory(settingsDir);

        var previousRegistryEnv = Environment.GetEnvironmentVariable("MOXZK_MCP_REGISTRY_DIR");
        Environment.SetEnvironmentVariable("MOXZK_MCP_REGISTRY_DIR", registryDir);

        var store = new TranslationSettingsStore(settingsDir);
        MainWindow? window = null;
        try
        {
            // 1. AppPreferences defaults, persistence, backward-compat, and Antigravity config merge.
            var defaults = new AppPreferences();
            Check(defaults.McpEnabled && defaults.GoogleApiEnabled, "AppPreferences must default both McpEnabled and GoogleApiEnabled to true.");
            foreach (var (mcp, google) in new[] { (true, false), (false, true), (false, false), (true, true) })
            {
                UiPump.Wait(store.SaveApplicationAsync(defaults with { McpEnabled = mcp, GoogleApiEnabled = google }, null));
                var loaded = store.LoadApplication();
                Check(loaded.McpEnabled == mcp && loaded.GoogleApiEnabled == google,
                    $"AppPreferences roundtrip failed for ({mcp}, {google}).");
            }
            // Legacy JSON without mcpEnabled/googleApiEnabled must default to true/true.
            var appFile = Path.Combine(settingsDir, "application.json");
            if (File.Exists(appFile))
            {
                var node = JsonNode.Parse(File.ReadAllText(appFile))!.AsObject();
                node.Remove("mcpEnabled");
                node.Remove("googleApiEnabled");
                File.WriteAllText(appFile, node.ToJsonString());
                var legacyLoaded = store.LoadApplication();
                Check(legacyLoaded.McpEnabled && legacyLoaded.GoogleApiEnabled, "Legacy application.json did not default dual toggles to true.");
            }

            // Antigravity mcp_config.json safe merge (preserves existing servers, rejects malformed JSON).
            var configFile = Path.Combine(directory, "mcp_config.json");
            File.WriteAllText(configFile, """{"mcpServers":{"other":{"command":"other.exe","args":["--x"]}}}""");
            var (mergeOk, _) = UiPump.Wait(McpAntigravitySetup.UpdateAntigravityConfigAsync(configFile, @"C:\fake\Moxzk.Mcp.exe"));
            Check(mergeOk, "UpdateAntigravityConfigAsync failed on valid existing config.");
            var mergedRoot = JsonNode.Parse(File.ReadAllText(configFile))!.AsObject();
            var mergedServers = mergedRoot["mcpServers"]!.AsObject();
            Check(mergedServers["other"]?["command"]?.GetValue<string>() == "other.exe" &&
                  mergedServers["moxzk"]?["command"]?.GetValue<string>() == @"C:\fake\Moxzk.Mcp.exe",
                "UpdateAntigravityConfigAsync did not preserve existing servers or add moxzk.");
            var brokenConfig = Path.Combine(directory, "broken_mcp_config.json");
            File.WriteAllText(brokenConfig, "{ not valid json");
            var (brokenOk, _) = UiPump.Wait(McpAntigravitySetup.UpdateAntigravityConfigAsync(brokenConfig, @"C:\fake\Moxzk.Mcp.exe"));
            Check(!brokenOk && File.ReadAllText(brokenConfig) == "{ not valid json",
                "UpdateAntigravityConfigAsync overwrote malformed mcp_config.json.");

            // 2. Guided workflow prerequisites across all 4 toggle states + Settings UI category 0.
            var localRecipe = new WorkflowRecipe { Reader = ReadingEngine.Local };
            UiPump.Wait(store.SaveApplicationAsync(new AppPreferences
            {
                McpEnabled = true,
                GoogleApiEnabled = false,
                Google = new("gemini-4-hydrogen", "th"),
                Workflow = localRecipe
            }, null));
            using var noCloud = new NoCloudHandler();
            using var http = new HttpClient(noCloud);
            window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(directory, "recovery")) { Width = 1200, Height = 720 };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var manualText = new TextObject(Guid.NewGuid(), 420, 120, 260, 110, Text: "คำแปลที่แก้เอง", Bold: true);
            var regionA = new SourceRegion(Guid.NewGuid(), 80, 100, 280, 140, "Hello Robin!");
            var regionB = new SourceRegion(Guid.NewGuid(), 420, 120, 260, 110, "Keep this", manualText.Id);
            var regionC = new SourceRegion(Guid.NewGuid(), 80, 320, 85, 52, "This long line should overflow a tiny narrow balloon box.");
            var page1 = CreateFixturePage("01.png", regionA, regionB, regionC) with { Texts = [manualText] };

            var regionP2 = new SourceRegion(Guid.NewGuid(), 120, 180, 300, 150, "Next page line");
            var page2 = CreateFixturePage("02.png", regionP2);

            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page1)), UiPump.Wait(ImageImport.DecodeAsync(page2))]);
            window.Document.UpdateStory(new StoryContext("โรบินเป็นรุ่นพี่ ใช้ภาษาพูด", "Robin → โรบิน") { Accumulate = true });
            window.Document.SelectPage(page1.Id);
            Dispatcher.UIThread.RunJobs();

            var primary = window.FindControl<Button>("GuidedPrimary")!;
            var mcpToggle = window.FindControl<ToggleButton>("McpToggleButton")!;
            var googleToggle = window.FindControl<ToggleButton>("GoogleApiToggleButton")!;
            var copyPromptBtn = window.FindControl<Button>("CopyAntigravityPromptButton")!;

            // State 1: MCP ON + Google OFF (no Google key)
            Check(window.IsMcpEnabled && !window.IsGoogleApiEnabled && window.IsMcpHostRunning,
                "State 1 (MCP ON, Google OFF): MCP host should be running.");
            Check(mcpToggle.IsChecked == true && googleToggle.IsChecked == false,
                "State 1: Top-bar toggle states do not match preferences.");
            Check(primary.Content is not "ตั้งค่า Google",
                $"State 1 (MCP ON, Google OFF) must not block on Google setup, got '{primary.Content}'.");
            Check(copyPromptBtn.IsVisible, "State 1: Copy Antigravity prompt button should be visible when pages are ready for MCP.");

            // State 2: MCP ON + Google ON (still no Google key) -> still MCP-primary, no Google key block
            googleToggle.IsChecked = true;
            Click(googleToggle);
            UiPump.Until(() => window.IsGoogleApiEnabled);
            Dispatcher.UIThread.RunJobs();
            Check(primary.Content is not "ตั้งค่า Google" && window.IsMcpHostRunning,
                $"State 2 (MCP ON, Google ON, no key) must not block on Google setup, got '{primary.Content}'.");

            // State 3: MCP OFF + Google ON (no key -> requires Google setup; with key -> unlocked)
            mcpToggle.IsChecked = false;
            Click(mcpToggle);
            UiPump.Until(() => !window.IsMcpEnabled && !window.IsMcpHostRunning);
            Dispatcher.UIThread.RunJobs();
            Check(primary.Content is "ตั้งค่า Google",
                $"State 3 (MCP OFF, Google ON, no key) must require Google setup, got '{primary.Content}'.");

            // Save Google key via Settings UI to verify unlock
            Click(primary);
            UiPump.Until(() => window.SettingsSurface.IsVisible);
            Check(window.SettingsSurface.FindControl<ListBox>("Categories")!.SelectedIndex == SettingsWindow.GoogleCategoryIndex,
                "Clicking 'ตั้งค่า Google' did not open Google category (index 1).");
            window.FindControl<TextBox>("CloudKeyInput")!.Text = "isolated-mcp-test-key";
            Click(window.FindControl<Button>("SaveCloudSettingsButton")!);
            UiPump.Until(() => !window.SettingsSurface.IsVisible);
            Dispatcher.UIThread.RunJobs();
            Check(primary.Content is not "ตั้งค่า Google",
                $"State 3 (MCP OFF, Google ON, with key) did not unlock Start, got '{primary.Content}'.");

            // State 4: MCP OFF + Google OFF (local only, saved Google key preserved)
            googleToggle.IsChecked = false;
            Click(googleToggle);
            UiPump.Until(() => !window.IsGoogleApiEnabled);
            Dispatcher.UIThread.RunJobs();
            Check(store.ReadKey() == "isolated-mcp-test-key", "Disabling Google API toggle erased the saved API key.");
            Check(primary.Content is not "ตั้งค่า Google" && !window.IsMcpHostRunning,
                $"State 4 (MCP OFF, Google OFF) must not block on Google setup, got '{primary.Content}'.");

            // Re-enable MCP ON for live Named Pipe + Moxzk.Mcp stdio E2E test
            mcpToggle.IsChecked = true;
            Click(mcpToggle);
            UiPump.Until(() => window.IsMcpEnabled && window.IsMcpHostRunning && Directory.GetFiles(registryDir, "*.json").Length == 1);
            Dispatcher.UIThread.RunJobs();

            // 3. End-to-end Named Pipe + McpWorkspaceBridge + real Moxzk.Mcp stdio JSON-RPC roundtrip
            using var client = new McpStdioClient(registryDir);

            // 3a. initialize + notifications/initialized
            var initResp = client.Request("initialize", new JsonObject
            {
                ["protocolVersion"] = "2024-11-05",
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "moxzk-smoke", ["version"] = "1.0" }
            });
            Check(initResp["result"]?["serverInfo"]?["name"]?.GetValue<string>() == "moxzk-mcp",
                $"Unexpected initialize serverInfo: {initResp}");
            client.Notify("notifications/initialized");

            // 3b. tools/list
            var toolsResp = client.Request("tools/list");
            var toolNames = toolsResp["result"]!["tools"]!.AsArray()
                .Select(t => t!["name"]!.GetValue<string>())
                .ToHashSet(StringComparer.Ordinal);
            foreach (var expectedTool in new[]
            {
                "list_open_windows", "get_project_overview", "get_story_context", "update_story_context",
                "get_page_translation_packet", "get_visual_context", "update_source_text",
                "apply_page_translation", "run_local_step", "focus_canvas_target"
            })
            {
                Check(toolNames.Contains(expectedTool), $"Missing MCP tool in tools/list: {expectedTool}");
            }

            // 3c. list_open_windows
            var (winErr, winText, winJson) = client.CallTool("list_open_windows");
            Check(!winErr && winJson is not null, $"list_open_windows failed: {winText}");
            var windows = winJson!["windows"]!.AsArray();
            var docIdStr = window.Document.DocumentId.ToString();
            Check(windows.Count == 1 && windows[0]!["documentId"]!.GetValue<string>() == docIdStr &&
                  windows[0]!["pageCount"]!.GetValue<int>() == 2,
                $"list_open_windows mismatch: {winText}");

            // 3d. get_project_overview
            var (ovErr, ovText, ovJson) = client.CallTool("get_project_overview", new JsonObject { ["documentId"] = docIdStr });
            Check(!ovErr && ovJson is not null, $"get_project_overview failed: {ovText}");
            Check(ovJson!["documentId"]!.GetValue<string>() == docIdStr &&
                  ovJson["selectedPageId"]!.GetValue<string>() == page1.Id.ToString() &&
                  ovJson["pages"]!.AsArray().Count == 2 &&
                  ovJson["storySummary"]!["hasNotes"]!.GetValue<bool>() &&
                  ovJson["storySummary"]!["hasGlossary"]!.GetValue<bool>(),
                $"get_project_overview mismatch: {ovText}");

            // 3e. get_story_context
            var (stErr, stText, stJson) = client.CallTool("get_story_context", new JsonObject { ["documentId"] = docIdStr });
            Check(!stErr && stJson is not null, $"get_story_context failed: {stText}");
            Check(stJson!["notes"]!.GetValue<string>() == "โรบินเป็นรุ่นพี่ ใช้ภาษาพูด" &&
                  stJson["glossary"]!.GetValue<string>() == "Robin → โรบิน" &&
                  stJson["accumulate"]!.GetValue<bool>(),
                $"get_story_context mismatch: {stText}");

            // 3f. get_page_translation_packet (with balloon size hints)
            var (pktErr, pktText, pktJson) = client.CallTool("get_page_translation_packet", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page1.Id.ToString()
            });
            Check(!pktErr && pktJson is not null, $"get_page_translation_packet failed: {pktText}");
            var sourceStamp = pktJson!["sourceStamp"]!.GetValue<string>();
            Check(!string.IsNullOrWhiteSpace(sourceStamp) &&
                  pktJson["thaiGuidance"]!.GetValue<string>().Contains("Thai lettering", StringComparison.Ordinal),
                "Packet missing sourceStamp or thaiGuidance.");
            var frames = pktJson["frames"]!.AsArray().OfType<JsonObject>().ToList();
            Check(frames.Count == 3, $"Expected 3 frames on page 1, got {frames.Count}.");
            var frameA = frames.Single(f => f["id"]!.GetValue<string>() == regionA.Id.ToString());
            var frameB = frames.Single(f => f["id"]!.GetValue<string>() == regionB.Id.ToString());
            var frameC = frames.Single(f => f["id"]!.GetValue<string>() == regionC.Id.ToString());
            Check(frameA["translate"]!.GetValue<bool>() &&
                  !frameB["translate"]!.GetValue<bool>() &&
                  frameC["translate"]!.GetValue<bool>(),
                "Packet translate flags did not preserve existing manual translation on region B.");
            Check(frameA["width"]!.GetValue<double>() == 280 &&
                  frameA["height"]!.GetValue<double>() == 140 &&
                  frameA["estimatedThaiChars"]!.GetValue<int>() > 0 &&
                  frameC["estimatedThaiChars"]!.GetValue<int>() < frameA["estimatedThaiChars"]!.GetValue<int>(),
                "Packet balloon size hints (width/height/estimatedThaiChars) are missing or inconsistent.");

            // 3g. Safety guards: wrong documentId, stale sourceStamp, replaceExisting: false
            var (wrongDocErr, _, _) = client.CallTool("apply_page_translation", new JsonObject
            {
                ["documentId"] = Guid.NewGuid().ToString(),
                ["pageId"] = page1.Id.ToString(),
                ["sourceStamp"] = sourceStamp,
                ["translations"] = new JsonArray(new JsonObject { ["id"] = regionA.Id.ToString(), ["text"] = "ห้ามลง" })
            });
            Check(wrongDocErr, "Wrong documentId was not rejected.");

            var (staleErr, _, _) = client.CallTool("apply_page_translation", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page1.Id.ToString(),
                ["sourceStamp"] = "stale-stamp-0000",
                ["translations"] = new JsonArray(new JsonObject { ["id"] = regionA.Id.ToString(), ["text"] = "ห้ามลง" })
            });
            Check(staleErr, "Stale sourceStamp was not rejected.");

            var (protectErr, _, _) = client.CallTool("apply_page_translation", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page1.Id.ToString(),
                ["sourceStamp"] = sourceStamp,
                ["replaceExisting"] = false,
                ["translations"] = new JsonArray(new JsonObject { ["id"] = regionB.Id.ToString(), ["text"] = "เขียนทับไม่ได้" })
            });
            Check(protectErr && window.Document.Pages[0].Texts.Single(t => t.Id == manualText.Id).Text == "คำแปลที่แก้เอง",
                "replaceExisting: false did not protect existing manual translation.");

            // 3h. Valid apply_page_translation on page 1 + PageMemory sync + overflowingFrames + 1-step Undo/Redo
            var longOverflowThai = "ข้อความภาษาไทยที่ยาวมากๆ เพื่อทดสอบว่ากรอบแคบจะรายงานว่าข้อความล้นกรอบกลับมาให้เอเจนต์ช่วยย่อคำได้ถูกต้องแน่นอน";
            var (applyErr, applyText, applyJson) = client.CallTool("apply_page_translation", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page1.Id.ToString(),
                ["sourceStamp"] = sourceStamp,
                ["translations"] = new JsonArray(
                    new JsonObject { ["id"] = regionA.Id.ToString(), ["text"] = "หวัดดีโรบิน!" },
                    new JsonObject { ["id"] = regionC.Id.ToString(), ["text"] = longOverflowThai }),
                ["memory"] = new JsonObject
                {
                    ["summary"] = "ทักทายโรบินในฉากแรก",
                    ["terms"] = new JsonArray(new JsonObject { ["source"] = "Robin", ["translation"] = "โรบิน" })
                }
            });
            Check(!applyErr && applyJson is not null && applyJson["applied"]!.GetValue<bool>() &&
                  applyJson["translatedCount"]!.GetValue<int>() == 2,
                $"apply_page_translation failed: {applyText}");
            var overflows = applyJson!["overflowingFrames"]!.AsArray();
            Check(overflows.Any(o => o!["regionId"]?.GetValue<string>() == regionC.Id.ToString()),
                $"Expected region C in overflowingFrames, got: {applyText}");

            Dispatcher.UIThread.RunJobs();
            var appliedPage1 = window.Document.Pages[0];
            Check(appliedPage1.Texts.Any(t => t.Text == "หวัดดีโรบิน!") &&
                  appliedPage1.Texts.Single(t => t.Id == manualText.Id).Text == "คำแปลที่แก้เอง",
                "apply_page_translation did not apply new translations or damaged manual text.");
            Check(window.Document.Story.Memories.Any(m => m.PageId == page1.Id && m.Summary == "ทักทายโรบินในฉากแรก" &&
                  m.Terms.Any(t => t.Source == "Robin" && t.Translation == "โรบิน")),
                "apply_page_translation did not sync PageMemory into Document.Story.");

            // 1-step Undo must revert BOTH texts and PageMemory cleanly; Redo restores both.
            window.Document.Undo();
            Dispatcher.UIThread.RunJobs();
            Check(window.Document.Pages[0].Texts.Length == 1 &&
                  window.Document.Pages[0].Texts[0].Id == manualText.Id &&
                  window.Document.Story.Memories.IsEmpty,
                "1-step Undo did not atomically revert MCP page translation and PageMemory.");
            window.Document.Redo();
            Dispatcher.UIThread.RunJobs();
            Check(window.Document.Pages[0].Texts.Length == 3 &&
                  window.Document.Story.Memories.Length == 1,
                "Redo did not restore MCP page translation and PageMemory.");

            // 3i. Non-focus-stealing background page apply (page 1 stays selected while page 2 is translated)
            Check(window.Document.SelectedPageId == page1.Id, "Page 1 should be selected before background apply.");
            var (pkt2Err, pkt2Text, pkt2Json) = client.CallTool("get_page_translation_packet", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page2.Id.ToString()
            });
            Check(!pkt2Err && pkt2Json is not null, $"get_page_translation_packet (page 2) failed: {pkt2Text}");
            var stamp2 = pkt2Json!["sourceStamp"]!.GetValue<string>();
            var (apply2Err, apply2Text, _) = client.CallTool("apply_page_translation", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page2.Id.ToString(),
                ["sourceStamp"] = stamp2,
                ["translations"] = new JsonArray(new JsonObject { ["id"] = regionP2.Id.ToString(), ["text"] = "บรรทัดหน้าถัดไป" })
            });
            Check(!apply2Err, $"Background apply_page_translation on page 2 failed: {apply2Text}");
            Dispatcher.UIThread.RunJobs();
            Check(window.Document.SelectedPageId == page1.Id,
                "Background page apply stole SelectedPageId from page 1.");
            Check(window.Document.Pages[1].Texts.Any(t => t.Text == "บรรทัดหน้าถัดไป"),
                "Background page apply did not write translation to page 2.");

            Console.WriteLine("PASS: MCP AppPreferences, 4-state dual-system prerequisites, Antigravity config merge, Named Pipe + Moxzk.Mcp stdio JSON-RPC E2E, 1-step Undo + PageMemory sync, safety guards, and non-focus-stealing background apply.");
        }
        finally
        {
            if (window is not null)
            {
                window.Document.MarkSaved(window.Document.CaptureSnapshot());
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }
            store.DeleteKey();
            Environment.SetEnvironmentVariable("MOXZK_MCP_REGISTRY_DIR", previousRegistryEnv);
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) == Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) &&
                Path.GetFileName(directory).StartsWith("moxzk-mcp-", StringComparison.Ordinal))
            {
                try { Directory.Delete(directory, true); }
                catch (IOException) { }
            }
        }
    }
}

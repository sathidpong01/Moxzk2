using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Mcp;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Views;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static partial class McpChecks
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

    private static void ClickMenuItem(MenuItem item)
    {
        Check(item.IsEnabled, $"Disabled MCP menu item: {item.Name}");
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void SaveWindowFrame(Window surface, string? directory, string name)
    {
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        surface.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        using var frame = surface.CaptureRenderedFrame()
            ?? throw new InvalidOperationException($"Failed to capture rendered frame for {name}.");
        frame.Save(Path.Combine(directory, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    private static void VerifyAssistantPreferences(TranslationSettingsStore store, string settingsDir)
    {
        var defaults = new AppPreferences();
        Check(defaults.AssistantModelMode == AppPreferences.AssistantModelModeStandard &&
              defaults.AssistantCustomModel == "" &&
              defaults.AssistantEffort == "medium" &&
              defaults.ResolveAssistantModelId() == AppPreferences.StandardAssistantModelId,
            "AppPreferences assistant defaults or ResolveAssistantModelId mismatch.");

        Check((defaults with { AssistantModelMode = AppPreferences.AssistantModelModeAuto }).ResolveAssistantModelId() is null,
            "Auto assistant model mode must resolve to null.");
        Check((defaults with { AssistantModelMode = AppPreferences.AssistantModelModeCustom, AssistantCustomModel = "  gemini-custom-1  " })
                .ResolveAssistantModelId() == "gemini-custom-1",
            "Custom assistant model mode must trim and return custom model id.");

        // Roundtrip persistence across modes and effort levels.
        foreach (var (mode, custom, effort, expectedId) in new (string, string, string, string?)[]
        {
            (AppPreferences.AssistantModelModeStandard, "", "low", AppPreferences.StandardAssistantModelId),
            (AppPreferences.AssistantModelModeAuto, "", "medium", null),
            (AppPreferences.AssistantModelModeCustom, "gemini-custom-slug", "high", "gemini-custom-slug")
        })
        {
            var prefs = defaults with
            {
                AssistantModelMode = mode,
                AssistantCustomModel = custom,
                AssistantEffort = effort
            };
            prefs.Validate();
            UiPump.Wait(store.SaveApplicationAsync(prefs, null));
            var loaded = store.LoadApplication();
            loaded.Validate();
            Check(loaded.AssistantModelMode == mode &&
                  loaded.AssistantCustomModel == custom &&
                  loaded.AssistantEffort == effort &&
                  loaded.ResolveAssistantModelId() == expectedId,
                $"AppPreferences assistant roundtrip failed for ({mode}, {custom}, {effort}).");
        }

        // Backward-compatible JSON load without new assistant fields.
        var appFile = store.SettingsPath;
        Check(File.Exists(appFile), $"Expected settings file to exist after saving preferences: {appFile}");
        var node = JsonNode.Parse(File.ReadAllText(appFile))!.AsObject();
        node.Remove("assistantModelMode");
        node.Remove("assistantCustomModel");
        node.Remove("assistantEffort");
        node.Remove("AssistantModelMode");
        node.Remove("AssistantCustomModel");
        node.Remove("AssistantEffort");
        File.WriteAllText(appFile, node.ToJsonString());
        var legacy = store.LoadApplication();
        legacy.Validate();
        Check(legacy.AssistantModelMode == AppPreferences.AssistantModelModeStandard &&
              legacy.AssistantCustomModel == "" &&
              legacy.AssistantEffort == "medium" &&
              legacy.ResolveAssistantModelId() == AppPreferences.StandardAssistantModelId,
            "Legacy application.json without assistant fields did not fall back to safe defaults.");

        // Validation failures must throw InvalidDataException.
        var invalidCases = new AppPreferences[]
        {
            defaults with { AssistantModelMode = AppPreferences.AssistantModelModeCustom, AssistantCustomModel = "" },
            defaults with { AssistantModelMode = AppPreferences.AssistantModelModeCustom, AssistantCustomModel = "   " },
            defaults with { AssistantModelMode = AppPreferences.AssistantModelModeCustom, AssistantCustomModel = "bad\nmodel" },
            defaults with { AssistantModelMode = AppPreferences.AssistantModelModeCustom, AssistantCustomModel = new string('x', 129) },
            defaults with { AssistantModelMode = "invalid-mode" },
            defaults with { AssistantEffort = "extreme" }
        };
        foreach (var bad in invalidCases)
        {
            var threw = false;
            try { bad.Validate(); }
            catch (InvalidDataException) { threw = true; }
            Check(threw, $"Invalid AppPreferences passed Validate(): mode={bad.AssistantModelMode}, custom='{bad.AssistantCustomModel}', effort={bad.AssistantEffort}");
        }
    }

    private static void VerifyAssistantCliSetup(string directory)
    {
        var root = Path.Combine(directory, "assistant-setup");
        var emptyLocal = Path.Combine(root, "empty-local");
        var emptyProfile = Path.Combine(root, "empty-profile");
        var localWithAgy = Path.Combine(root, "local-with-agy");
        var pathExeDir = Path.Combine(root, "path-exe");
        var pathCmdDir = Path.Combine(root, "path-cmd");
        var profileWithAgy = Path.Combine(root, "profile-with-agy");
        Directory.CreateDirectory(emptyLocal);
        Directory.CreateDirectory(emptyProfile);
        Directory.CreateDirectory(Path.Combine(localWithAgy, "agy", "bin"));
        Directory.CreateDirectory(pathExeDir);
        Directory.CreateDirectory(pathCmdDir);
        Directory.CreateDirectory(Path.Combine(profileWithAgy, ".local", "bin"));

        var localAgy = Path.Combine(localWithAgy, "agy", "bin", "agy.exe");
        var pathAgyExe = Path.Combine(pathExeDir, "agy.exe");
        var pathAgyCmd = Path.Combine(pathCmdDir, "agy.cmd");
        var profileAgy = Path.Combine(profileWithAgy, ".local", "bin", "agy.exe");
        File.WriteAllText(localAgy, "stub");
        File.WriteAllText(pathAgyExe, "stub");
        File.WriteAllText(pathAgyCmd, "stub");
        File.WriteAllText(profileAgy, "stub");

        // LocateCliExecutable: missing, localAppData, PATH (.exe & .cmd), userProfile.
        Check(AssistantCliSetup.LocateCliExecutable("", emptyLocal, emptyProfile) is null,
            "LocateCliExecutable should return null when agy is missing.");
        Check(string.Equals(AssistantCliSetup.LocateCliExecutable(pathExeDir, localWithAgy, profileWithAgy), Path.GetFullPath(localAgy), StringComparison.OrdinalIgnoreCase),
            "LocateCliExecutable should prefer %LOCALAPPDATA%\\agy\\bin\\agy.exe.");
        Check(string.Equals(AssistantCliSetup.LocateCliExecutable(pathExeDir, emptyLocal, profileWithAgy), Path.GetFullPath(pathAgyExe), StringComparison.OrdinalIgnoreCase),
            "LocateCliExecutable should find agy.exe in PATH.");
        Check(string.Equals(AssistantCliSetup.LocateCliExecutable(pathCmdDir, emptyLocal, profileWithAgy), Path.GetFullPath(pathAgyCmd), StringComparison.OrdinalIgnoreCase),
            "LocateCliExecutable should find agy.cmd in PATH.");
        Check(string.Equals(AssistantCliSetup.LocateCliExecutable("", emptyLocal, profileWithAgy), Path.GetFullPath(profileAgy), StringComparison.OrdinalIgnoreCase),
            "LocateCliExecutable should fall back to %USERPROFILE%\\.local\\bin\\agy.exe.");

        // LocateWindowsTerminal: missing, PATH, WindowsApps.
        var wtPathDir = Path.Combine(root, "wt-path");
        var wtAppsLocal = Path.Combine(root, "wt-apps-local");
        Directory.CreateDirectory(wtPathDir);
        Directory.CreateDirectory(Path.Combine(wtAppsLocal, "Microsoft", "WindowsApps"));
        var wtInPath = Path.Combine(wtPathDir, "wt.exe");
        var wtInApps = Path.Combine(wtAppsLocal, "Microsoft", "WindowsApps", "wt.exe");
        File.WriteAllText(wtInPath, "stub");
        File.WriteAllText(wtInApps, "stub");
        Check(AssistantCliSetup.LocateWindowsTerminal("", emptyLocal) is null,
            "LocateWindowsTerminal should return null when wt.exe is missing.");
        Check(string.Equals(AssistantCliSetup.LocateWindowsTerminal(wtPathDir, wtAppsLocal), Path.GetFullPath(wtInPath), StringComparison.OrdinalIgnoreCase),
            "LocateWindowsTerminal should prefer wt.exe on PATH.");
        Check(string.Equals(AssistantCliSetup.LocateWindowsTerminal("", wtAppsLocal), Path.GetFullPath(wtInApps), StringComparison.OrdinalIgnoreCase),
            "LocateWindowsTerminal should fall back to WindowsApps\\wt.exe.");

        // DeploySkill: extracts embedded UTF-8 SKILL.md without BOM and is idempotent.
        var workspaceDir = Path.Combine(root, "workspace with spaces");
        var (deployOk, deployMsg) = AssistantCliSetup.DeploySkill(workspaceDir);
        Check(deployOk, $"DeploySkill failed: {deployMsg}");
        var skillPath = Path.Combine(workspaceDir, ".agents", "skills", "moxzk-translator", "SKILL.md");
        Check(File.Exists(skillPath), "DeploySkill did not write SKILL.md.");
        var skillBytes = File.ReadAllBytes(skillPath);
        Check(skillBytes.Length > 200 &&
              !(skillBytes.Length >= 3 && skillBytes[0] == 0xEF && skillBytes[1] == 0xBB && skillBytes[2] == 0xBF),
            "Deployed SKILL.md should be non-empty UTF-8 without BOM.");
        var skillText = Utf8NoBom.GetString(skillBytes);
        Check(skillText.Contains("moxzk-translator", StringComparison.Ordinal) &&
              skillText.Contains("Thai", StringComparison.OrdinalIgnoreCase),
            "Deployed SKILL.md is missing expected skill content.");
        var (deploy2Ok, deploy2Msg) = AssistantCliSetup.DeploySkill(workspaceDir);
        Check(deploy2Ok && File.ReadAllBytes(skillPath).SequenceEqual(skillBytes),
            $"DeploySkill second run failed or mutated file: {deploy2Msg}");

        // UpdateCliSettingsAsync: merges mcp(moxzk/*) + trustedWorkspaces preserving existing keys, idempotent.
        var cliSettingsPath = Path.Combine(root, "cli-settings", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(cliSettingsPath)!);
        File.WriteAllText(cliSettingsPath, """
            {
              "theme": "dark",
              "permissions": {
                "allow": ["read(*)"]
              },
              "trustedWorkspaces": ["C:\\Existing\\Workspace"]
            }
            """, Utf8NoBom);
        var (setOk, setMsg) = UiPump.Wait(AssistantCliSetup.UpdateCliSettingsAsync(cliSettingsPath, workspaceDir));
        Check(setOk, $"UpdateCliSettingsAsync failed: {setMsg}");
        var parsed = JsonNode.Parse(File.ReadAllText(cliSettingsPath))!.AsObject();
        var allow = parsed["permissions"]!["allow"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        var trusted = parsed["trustedWorkspaces"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Check(parsed["theme"]?.GetValue<string>() == "dark" &&
              allow.Contains("read(*)") &&
              allow.Contains("mcp(moxzk/*)") &&
              trusted.Contains(@"C:\Existing\Workspace") &&
              trusted.Any(w => string.Equals(w, Path.GetFullPath(workspaceDir), StringComparison.OrdinalIgnoreCase)),
            $"UpdateCliSettingsAsync did not merge properly: {parsed.ToJsonString()}");

        // Idempotent second run must not duplicate entries.
        var (set2Ok, set2Msg) = UiPump.Wait(AssistantCliSetup.UpdateCliSettingsAsync(cliSettingsPath, workspaceDir + Path.DirectorySeparatorChar));
        Check(set2Ok, $"UpdateCliSettingsAsync idempotent run failed: {set2Msg}");
        var parsed2 = JsonNode.Parse(File.ReadAllText(cliSettingsPath))!.AsObject();
        Check(parsed2["permissions"]!["allow"]!.AsArray().Count(n => n!.GetValue<string>() == "mcp(moxzk/*)") == 1 &&
              parsed2["trustedWorkspaces"]!.AsArray().Count == 2,
            $"UpdateCliSettingsAsync duplicated entries on second run: {parsed2.ToJsonString()}");

        // Respects deny / ask conflicts (both exact mcp(moxzk/*) and wildcard mcp(*)).
        foreach (var (bucket, rule) in new[] { ("deny", "mcp(moxzk/*)"), ("deny", "mcp(*)"), ("ask", "mcp(moxzk/*)"), ("ask", "mcp(*)") })
        {
            var conflictFile = Path.Combine(root, "cli-settings", $"conflict-{bucket}-{rule.Length}.json");
            File.WriteAllText(conflictFile, $"{{\"permissions\":{{\"{bucket}\":[\"{rule}\"],\"allow\":[\"read(*)\"]}}}}", Utf8NoBom);
            var (cOk, cMsg) = UiPump.Wait(AssistantCliSetup.UpdateCliSettingsAsync(conflictFile, workspaceDir));
            Check(cOk, $"UpdateCliSettingsAsync with {bucket}:{rule} conflict failed: {cMsg}");
            var cRoot = JsonNode.Parse(File.ReadAllText(conflictFile))!.AsObject();
            var cAllow = cRoot["permissions"]!["allow"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
            Check(!cAllow.Contains("mcp(moxzk/*)") && cAllow.Contains("read(*)"),
                $"UpdateCliSettingsAsync bypassed {bucket}:{rule} conflict.");
        }

        // Refuses to overwrite malformed JSON.
        var brokenSettings = Path.Combine(root, "cli-settings", "broken.json");
        File.WriteAllText(brokenSettings, "{ not valid json", Utf8NoBom);
        var (brokenOk, _) = UiPump.Wait(AssistantCliSetup.UpdateCliSettingsAsync(brokenSettings, workspaceDir));
        Check(!brokenOk && File.ReadAllText(brokenSettings) == "{ not valid json",
            "UpdateCliSettingsAsync overwrote malformed settings.json.");
    }

    private static void VerifyAssistantCliLauncher(string directory)
    {
        var runRoot = Path.Combine(directory, "launcher runs", "o'connor test");
        var workDir = Path.Combine(directory, "work dir", "it's workspace");
        var fakeCli = Path.Combine(directory, "cli dir", "agy.exe");
        var thaiPrompt = "ช่วยแปลมังงะหน้านี้เป็นภาษาไทยให้เป็นธรรมชาติ\nบรรทัดที่สอง · ทดสอบ UTF-8";

        // 1. Standard model + high effort: prompt UTF-8 no BOM, script UTF-8 BOM, quoting, --model, single invocation.
        var standardOpts = new AssistantLaunchOptions(
            PromptText: thaiPrompt,
            CliExecutablePath: fakeCli,
            WorkingDirectory: workDir,
            ModelId: AppPreferences.StandardAssistantModelId,
            Effort: "high",
            InstallFirst: false,
            ProjectTitle: "โปรเจกต์ 'ทดสอบ';ตอนที่ 1");
        var (promptPath, scriptPath) = AssistantCliLauncher.WriteLaunchFiles(standardOpts, runRoot);
        Check(File.Exists(promptPath) && File.Exists(scriptPath), "WriteLaunchFiles did not create prompt and script files.");

        var promptBytes = File.ReadAllBytes(promptPath);
        Check(!(promptBytes.Length >= 3 && promptBytes[0] == 0xEF && promptBytes[1] == 0xBB && promptBytes[2] == 0xBF),
            "Prompt file must be UTF-8 without BOM.");
        Check(Utf8NoBom.GetString(promptBytes) == thaiPrompt,
            "Prompt file did not preserve Thai UTF-8 text verbatim.");

        var scriptBytes = File.ReadAllBytes(scriptPath);
        Check(scriptBytes.Length >= 3 && scriptBytes[0] == 0xEF && scriptBytes[1] == 0xBB && scriptBytes[2] == 0xBF,
            "Launch .ps1 script must have UTF-8 BOM for Windows PowerShell 5.1.");
        var scriptText = Encoding.UTF8.GetString(scriptBytes, 3, scriptBytes.Length - 3);
        Check(scriptText.Contains("it''s workspace", StringComparison.Ordinal) &&
              scriptText.Contains("o''connor test", StringComparison.Ordinal) &&
              scriptText.Contains("'--model', 'gemini-helium'", StringComparison.Ordinal) &&
              scriptText.Contains("'--effort', 'high'", StringComparison.Ordinal) &&
              scriptText.Contains("& $agy @modelArgs", StringComparison.Ordinal) &&
              !scriptText.Contains("& $agy @baseArgs", StringComparison.Ordinal) &&
              !scriptText.Contains("Read-Host", StringComparison.Ordinal) &&
              !scriptText.Contains("กำลังติดตั้งโปรแกรมผู้ช่วยแปล", StringComparison.Ordinal),
            $"Standard launch script missing expected quoting, model, or single invocation:\n{scriptText}");

        // 2. Auto model (ModelId == null): omits --model.
        var autoOpts = standardOpts with { ModelId = null, Effort = "low" };
        var (_, autoScriptPath) = AssistantCliLauncher.WriteLaunchFiles(autoOpts, runRoot);
        var autoScript = File.ReadAllText(autoScriptPath, Encoding.UTF8);
        Check(!autoScript.Contains("'--model'", StringComparison.Ordinal) &&
              autoScript.Contains("'--effort', 'low'", StringComparison.Ordinal) &&
              autoScript.Contains("& $agy @baseArgs", StringComparison.Ordinal),
            "Auto launch script should omit --model.");

        // 3. InstallFirst mode: includes install command execution and non-blocking login check without Read-Host trap.
        var installOpts = standardOpts with { CliExecutablePath = null, InstallFirst = true };
        var (_, installScriptPath) = AssistantCliLauncher.WriteLaunchFiles(installOpts, runRoot);
        var installScript = File.ReadAllText(installScriptPath, Encoding.UTF8);
        Check(installScript.Contains("กำลังติดตั้งโปรแกรมผู้ช่วยแปล", StringComparison.Ordinal) &&
              installScript.Contains($"        {AssistantCliSetup.InstallCommand}", StringComparison.Ordinal) &&
              installScript.Contains("login --status", StringComparison.Ordinal) &&
              installScript.Contains("& $agy login", StringComparison.Ordinal) &&
              !installScript.Contains("Read-Host", StringComparison.Ordinal),
            "InstallFirst launch script missing install command or non-blocking login check.");

        // 4. BuildTerminalStartInfo: wt.exe vs powershell.exe fallback.
        var wtPsi = AssistantCliLauncher.BuildTerminalStartInfo(scriptPath, workDir, @"C:\Apps\wt.exe", "ผู้ช่วยแปล;ตอนที่ 1");
        Check(wtPsi.FileName == @"C:\Apps\wt.exe" &&
              !wtPsi.UseShellExecute &&
              wtPsi.WorkingDirectory == workDir &&
              wtPsi.ArgumentList.Contains("new-tab") &&
              wtPsi.ArgumentList.Contains("--title") &&
              wtPsi.ArgumentList.Contains("-d") &&
              wtPsi.ArgumentList.Contains(workDir) &&
              wtPsi.ArgumentList.Contains("powershell.exe") &&
              wtPsi.ArgumentList.Contains(scriptPath) &&
              !wtPsi.ArgumentList.Any(a => a.Contains(';')),
            "BuildTerminalStartInfo (wt.exe) arguments or title sanitization mismatch.");

        var psPsi = AssistantCliLauncher.BuildTerminalStartInfo(scriptPath, workDir, null, "ผู้ช่วยแปล");
        Check(psPsi.FileName == "powershell.exe" &&
              psPsi.UseShellExecute &&
              psPsi.WorkingDirectory == workDir &&
              psPsi.Arguments.Contains("-NoLogo -NoExit -ExecutionPolicy Bypass -File", StringComparison.Ordinal) &&
              psPsi.Arguments.Contains(scriptPath, StringComparison.Ordinal),
            "BuildTerminalStartInfo (powershell.exe fallback) mismatch.");

        // 5. CleanupOldFiles removes stale files and preserves recent files.
        var cleanupDir = Path.Combine(directory, "launcher-cleanup");
        Directory.CreateDirectory(cleanupDir);
        var staleFile = Path.Combine(cleanupDir, "launch-old.ps1");
        var freshFile = Path.Combine(cleanupDir, "launch-fresh.ps1");
        File.WriteAllText(staleFile, "old");
        File.WriteAllText(freshFile, "fresh");
        File.SetLastWriteTimeUtc(staleFile, DateTime.UtcNow.AddDays(-3));
        File.SetLastWriteTimeUtc(freshFile, DateTime.UtcNow.AddHours(-1));
        AssistantCliLauncher.CleanupOldFiles(cleanupDir, TimeSpan.FromDays(1));
        Check(!File.Exists(staleFile) && File.Exists(freshFile),
            "CleanupOldFiles did not delete stale files or deleted fresh files.");
    }

    private static void VerifyAssistantWorkspaceFlow(string directory, string? artifacts)
    {
        var flowSettingsDir = Path.Combine(directory, "assistant-flow-settings");
        Directory.CreateDirectory(flowSettingsDir);
        var flowStore = new TranslationSettingsStore(flowSettingsDir);
        UiPump.Wait(flowStore.SaveApplicationAsync(new AppPreferences
        {
            McpEnabled = true,
            GoogleApiEnabled = false,
            Workflow = new WorkflowRecipe { Reader = ReadingEngine.Local }
        }, null));

        using var noCloud = new NoCloudHandler();
        using var http = new HttpClient(noCloud);
        MainWindow? window = null;
        try
        {
            window = new MainWindow(flowStore, new GoogleApiClient(http), Path.Combine(directory, "assistant-flow-recovery"))
            {
                Width = 1280,
                Height = 760
            };
            window.Show();
            Dispatcher.UIThread.RunJobs();

            // Raw blank imported image (zero regions, zero texts) in assistant-primary mode.
            var rawPage = CreateFixturePage("01-raw.png");
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(rawPage))]);
            window.Document.SelectPage(rawPage.Id);
            Dispatcher.UIThread.RunJobs();

            var primary = window.FindControl<Button>("GuidedPrimary")!;
            var menuButton = window.FindControl<Button>("GuidedAssistantMenuButton")!;
            var prepItem = window.FindControl<MenuItem>("AssistantPrepLocalItem")!;
            var copyItem = window.FindControl<MenuItem>("AssistantCopyPromptItem")!;
            var settingsItem = window.FindControl<MenuItem>("AssistantOpenSettingsItem")!;
            var copyLegacyBtn = window.FindControl<Button>("CopyAntigravityPromptButton")!;

            Check(primary.IsVisible && primary.IsEnabled &&
                  Equals(primary.Content, "แปลด้วยผู้ช่วย 1 หน้า"),
                $"Raw blank image in assistant-primary mode should show 'แปลด้วยผู้ช่วย 1 หน้า', got '{primary.Content}'.");
            Check(menuButton.IsVisible && menuButton.IsEnabled,
                "GuidedAssistantMenuButton should be visible and enabled on raw blank image.");
            Check(prepItem.IsEnabled && copyItem.IsEnabled && settingsItem.IsEnabled,
                "Assistant split-button menu items should be enabled on raw blank image.");
            Check(!copyLegacyBtn.IsVisible,
                "Legacy CopyAntigravityPromptButton must stay hidden.");

            SaveWindowFrame(window, artifacts, "main-assistant-split-button");

            // Clicking AssistantCopyPromptItem builds and copies the Thai prompt (with Step 0 detect/ocr).
            string? copiedPrompt = null;
            window.BuildAntigravityPromptOverride = () =>
            {
                copiedPrompt = window.BuildAntigravityPrompt("ทั้งเรื่อง (1 หน้า)", [rawPage.Id]);
                return copiedPrompt;
            };
            ClickMenuItem(copyItem);
            UiPump.Until(() => copiedPrompt is not null);
            window.BuildAntigravityPromptOverride = null;
            Check(copiedPrompt!.Contains(window.Document.DocumentId.ToString(), StringComparison.Ordinal) &&
                  copiedPrompt.Contains("moxzk-translator", StringComparison.Ordinal) &&
                  copiedPrompt.Contains("detect", StringComparison.Ordinal) &&
                  copiedPrompt.Contains("ocr", StringComparison.Ordinal),
                $"AssistantCopyPromptItem produced unexpected prompt: {copiedPrompt}");
            if (window.Clipboard is { } clipboard)
            {
                var clipText = UiPump.Wait(clipboard.TryGetTextAsync());
                if (clipText is not null)
                    Check(clipText == copiedPrompt, "Clipboard text did not match copied assistant prompt.");
            }

            // Missing CLI -> opens AssistantInstallPrompt without calling PrepareAssistantEnvOverride or LaunchAssistantOverride.
            var prepareCalls = 0;
            var launchCalls = 0;
            AssistantLaunchOptions? capturedLaunch = null;
            window.LocateAssistantCliOverride = () => null;
            window.PrepareAssistantEnvOverride = _ =>
            {
                prepareCalls++;
                return Task.FromResult<(bool, string, string?)>((true, "ok", null));
            };
            window.LaunchAssistantOverride = opts =>
            {
                launchCalls++;
                capturedLaunch = opts;
                return Process.GetCurrentProcess();
            };

            Click(primary);
            UiPump.Until(() => window.IsAssistantInstallPromptVisible);
            Check(prepareCalls == 0 && launchCalls == 0,
                $"Missing CLI should open AssistantInstallPrompt without preparing/launching (prepare={prepareCalls}, launch={launchCalls}).");
            var installCopyBtn = window.FindControl<Button>("AssistantInstallCopyCommandButton")!;
            var installConfirmBtn = window.FindControl<Button>("AssistantInstallConfirmButton")!;
            var installCancelBtn = window.FindControl<Button>("AssistantInstallCancelButton")!;
            Check(Equals(installCopyBtn.Content, "คัดลอกคำสั่งติดตั้ง"),
                $"Expected initial copy caption 'คัดลอกคำสั่งติดตั้ง', got '{installCopyBtn.Content}'.");
            Click(installCopyBtn);
            UiPump.Until(() => Equals(installCopyBtn.Content, "คัดลอกคำสั่งแล้ว"));
            window.Width = 1000;
            window.Height = 560;
            Dispatcher.UIThread.RunJobs();
            foreach (var modalBtn in new[] { installConfirmBtn, installCopyBtn, installCancelBtn })
            {
                var pos = modalBtn.TranslatePoint(default, window);
                Check(modalBtn.IsEffectivelyVisible && pos is { } p &&
                      p.X >= 0 && p.X + modalBtn.Bounds.Width <= window.ClientSize.Width + 0.5 &&
                      p.Y >= 0 && p.Y + modalBtn.Bounds.Height <= window.ClientSize.Height + 0.5,
                    $"AssistantInstallPrompt button '{modalBtn.Name}' overflows window at 1000x560.");
            }
            window.Width = 1280;
            window.Height = 760;
            Dispatcher.UIThread.RunJobs();
            Click(installCancelBtn);
            UiPump.Until(() => !window.IsAssistantInstallPromptVisible);
            Click(primary);
            UiPump.Until(() => window.IsAssistantInstallPromptVisible);
            Check(Equals(installCopyBtn.Content, "คัดลอกคำสั่งติดตั้ง"),
                $"Reopened AssistantInstallPrompt did not reset copy caption, got '{installCopyBtn.Content}'.");
            Click(installCancelBtn);
            UiPump.Until(() => !window.IsAssistantInstallPromptVisible);

            // Found CLI -> calls PrepareAssistantEnvOverride and LaunchAssistantOverride with expected AssistantLaunchOptions.
            const string fakeCliPath = @"C:\fake\agy\bin\agy.exe";
            window.LocateAssistantCliOverride = () => fakeCliPath;
            Click(primary);
            UiPump.Until(() => launchCalls == 1);
            Check(prepareCalls == 1 && capturedLaunch is not null,
                $"Expected 1 prepare + 1 launch call, got prepare={prepareCalls}, launch={launchCalls}.");
            Check(capturedLaunch!.CliExecutablePath == fakeCliPath &&
                  capturedLaunch.WorkingDirectory == AssistantCliSetup.WorkspaceDirectory &&
                  capturedLaunch.ModelId == AppPreferences.StandardAssistantModelId &&
                  capturedLaunch.Effort == "medium" &&
                  !capturedLaunch.InstallFirst &&
                  capturedLaunch.PromptText.Contains(window.Document.DocumentId.ToString(), StringComparison.Ordinal),
                $"AssistantLaunchOptions mismatch: {capturedLaunch}");
            Check(window.HasActiveAssistantSession,
                "HasActiveAssistantSession should be true while returned process handle is alive.");

            // Duplicate-launch guard: second click while process handle is alive must NOT launch again.
            Click(primary);
            Dispatcher.UIThread.RunJobs();
            Check(launchCalls == 1 && prepareCalls == 1,
                $"Duplicate-launch guard failed: expected 1 launch, got {launchCalls}.");

            // Settings window category 0 (ผู้ช่วยแปล): loads/saves model mode + custom model + effort & fits at MinHeight.
            ClickMenuItem(settingsItem);
            UiPump.Until(() => window.SettingsSurface.IsVisible);
            var settingsWindow = window.SettingsSurface;
            var categories = settingsWindow.FindControl<ListBox>("Categories")!;
            var modelModeInput = settingsWindow.FindControl<ComboBox>("AssistantModelModeInput")!;
            var customModelInput = settingsWindow.FindControl<TextBox>("AssistantCustomModelInput")!;
            var effortInput = settingsWindow.FindControl<ComboBox>("AssistantEffortInput")!;
            var installMcpBtn = settingsWindow.FindControl<Button>("InstallAntigravityMcpButton")!;
            var copyMcpBtn = settingsWindow.FindControl<Button>("CopyMcpConfigButton")!;
            var saveSettingsBtn = window.FindControl<Button>("SaveCloudSettingsButton")!;

            Check(categories.SelectedIndex == SettingsWindow.McpCategoryIndex,
                $"AssistantOpenSettingsItem did not open category 0, got {categories.SelectedIndex}.");
            Check(modelModeInput.SelectedIndex == 0 && !customModelInput.IsVisible && effortInput.SelectedIndex == 1,
                "Settings category 0 did not load default standard/medium assistant preferences.");

            SaveWindowFrame(settingsWindow, artifacts, "settings-assistant-category");

            // Resize to MinWidth x MinHeight and check all controls fit above Save/Cancel footer (both default and custom modes).
            settingsWindow.Width = settingsWindow.MinWidth;
            settingsWindow.Height = settingsWindow.MinHeight;
            Dispatcher.UIThread.RunJobs();

            void CheckFitsAboveFooter(Control control)
            {
                settingsWindow.UpdateLayout();
                var bottom = control.TranslatePoint(new Point(0, control.Bounds.Height), settingsWindow);
                var footerTop = saveSettingsBtn.TranslatePoint(default, settingsWindow);
                Check(control.IsEffectivelyVisible && bottom is { } b && footerTop is { } f && b.Y <= f.Y,
                    $"Settings control '{control.Name}' does not fit above footer at MinHeight (bottom={bottom?.Y}, footerTop={footerTop?.Y}).");
            }

            CheckFitsAboveFooter(modelModeInput);
            CheckFitsAboveFooter(effortInput);
            CheckFitsAboveFooter(installMcpBtn);
            CheckFitsAboveFooter(copyMcpBtn);

            // Switch to Custom mode -> custom model TextBox becomes visible and everything still fits at MinHeight.
            modelModeInput.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            Check(customModelInput.IsVisible, "AssistantCustomModelInput must be visible when Custom mode is selected.");
            CheckFitsAboveFooter(customModelInput);
            CheckFitsAboveFooter(effortInput);
            CheckFitsAboveFooter(installMcpBtn);
            CheckFitsAboveFooter(copyMcpBtn);
            SaveWindowFrame(settingsWindow, artifacts, "settings-assistant-custom-minheight");

            // Check LocalPage buttons fit cleanly at MinWidth x MinHeight without clipping or footer overlap.
            categories.SelectedIndex = SettingsWindow.LocalCategoryIndex;
            Dispatcher.UIThread.RunJobs();
            foreach (var localBtnName in new[] { "InstallDetector", "InstallClean", "InstallAutoOcr" })
            {
                var localBtn = settingsWindow.FindControl<Button>(localBtnName)!;
                CheckFitsAboveFooter(localBtn);
                var btnPos = localBtn.TranslatePoint(default, settingsWindow);
                Check(localBtn.Bounds.Width >= 116 && btnPos is { } bp && bp.X + localBtn.Bounds.Width <= settingsWindow.ClientSize.Width + 0.5,
                    $"Settings LocalPage button '{localBtnName}' clipped or under-sized (width={localBtn.Bounds.Width}).");
            }
            categories.SelectedIndex = SettingsWindow.McpCategoryIndex;
            Dispatcher.UIThread.RunJobs();

            customModelInput.Text = "  gemini-custom-ui  ";
            effortInput.SelectedIndex = 2;
            Click(saveSettingsBtn);
            UiPump.Until(() => !settingsWindow.IsVisible);

            var savedCustom = flowStore.LoadApplication();
            Check(savedCustom.AssistantModelMode == AppPreferences.AssistantModelModeCustom &&
                  savedCustom.AssistantCustomModel == "gemini-custom-ui" &&
                  savedCustom.AssistantEffort == "high" &&
                  savedCustom.ResolveAssistantModelId() == "gemini-custom-ui",
                $"Settings did not save custom assistant preferences: {savedCustom}");

            // Reopen Settings -> verify persisted custom values load back, then switch to Auto + Low and save.
            ClickMenuItem(settingsItem);
            UiPump.Until(() => settingsWindow.IsVisible);
            Check(modelModeInput.SelectedIndex == 2 &&
                  customModelInput.IsVisible &&
                  customModelInput.Text == "gemini-custom-ui" &&
                  effortInput.SelectedIndex == 2,
                "Reopened Settings did not restore saved custom assistant preferences.");

            modelModeInput.SelectedIndex = 1;
            effortInput.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Check(!customModelInput.IsVisible, "AssistantCustomModelInput must hide when Auto mode is selected.");
            Click(saveSettingsBtn);
            UiPump.Until(() => !settingsWindow.IsVisible);

            var savedAuto = flowStore.LoadApplication();
            Check(savedAuto.AssistantModelMode == AppPreferences.AssistantModelModeAuto &&
                  savedAuto.AssistantEffort == "low" &&
                  savedAuto.ResolveAssistantModelId() is null,
                $"Settings did not save auto/low assistant preferences: {savedAuto}");
        }
        finally
        {
            if (window is not null)
            {
                window.Document.MarkSaved(window.Document.CaptureSnapshot());
                window.Close();
                if (window.HasActiveAssistantSession)
                {
                    UiPump.Until(() => window.FindControl<Button>("KeepEditingButton")!.IsEffectivelyVisible);
                    Click(window.FindControl<Button>("KeepEditingButton")!);
                    UiPump.Until(() => !window.FindControl<Button>("KeepEditingButton")!.IsEffectivelyVisible);
                    Check(window.IsVisible && window.HasActiveAssistantSession, "Cancel closing must keep the assistant.");
                    Dispatcher.UIThread.RunJobs();
                    window.Close();
                    UiPump.Until(() => window.FindControl<Button>("DiscardButton")!.IsEffectivelyVisible);
                    Click(window.FindControl<Button>("DiscardButton")!);
                }
                UiPump.Until(() => !window.IsVisible);
            }
            flowStore.DeleteKey();
        }
    }

    private static PageDocument CreateFixturePage(string name, params SourceRegion[] regions) =>
        CreateFixturePageSized(name, 900, 1200, regions);

    private static PageDocument CreateFixturePageSized(string name, int width, int height, params SourceRegion[] regions)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.White);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return new PageDocument(Guid.NewGuid(), name, png.ToArray(), width, height, []) { Regions = [.. regions] };
    }

    private static bool HasNonWhitePixel(byte[] pngBytes)
    {
        using var bitmap = SKBitmap.Decode(pngBytes);
        Check(bitmap is not null && bitmap.Width > 0 && bitmap.Height > 0, "Decoded PNG bitmap was empty.");
        for (var y = 0; y < bitmap!.Height; y++)
        for (var x = 0; x < bitmap.Width; x++)
        {
            var pixel = bitmap.GetPixel(x, y);
            if (pixel.Red < 245 || pixel.Green < 245 || pixel.Blue < 245)
                return true;
        }
        return false;
    }

    private static string? ResolveDotnetRoot()
    {
        var envRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        if (!string.IsNullOrWhiteSpace(envRoot) && File.Exists(Path.Combine(envRoot, "dotnet.exe")))
            return envRoot;

        if (!string.IsNullOrWhiteSpace(Environment.ProcessPath) &&
            string.Equals(Path.GetFileName(Environment.ProcessPath), "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            var processDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (!string.IsNullOrWhiteSpace(processDir) && File.Exists(Path.Combine(processDir, "dotnet.exe")))
                return processDir;
        }

        // Walk up from <DOTNET_ROOT>/shared/Microsoft.NETCore.App/<ver>/System.Private.CoreLib.dll
        var coreLib = typeof(object).Assembly.Location;
        if (!string.IsNullOrWhiteSpace(coreLib))
        {
            var candidate = Directory.GetParent(coreLib)?.Parent?.Parent?.Parent?.FullName;
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(Path.Combine(candidate, "dotnet.exe")))
                return candidate;
        }

        var userDotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet");
        if (File.Exists(Path.Combine(userDotnet, "dotnet.exe")))
            return userDotnet;

        return null;
    }

    private static (string FileName, string Arguments) ResolveMcpProxyLaunch(string? dotnetRoot)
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

        string? firstExe = null;
        string? firstDll = null;
        foreach (var path in candidates)
        {
            var full = Path.GetFullPath(path);
            if (!File.Exists(full)) continue;
            if (full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                firstExe ??= full;
            else if (full.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                firstDll ??= full;
        }

        if (firstExe is not null && !string.IsNullOrWhiteSpace(dotnetRoot))
            return (firstExe, "");

        if (firstDll is not null)
        {
            var dotnetExe = !string.IsNullOrWhiteSpace(dotnetRoot)
                ? Path.Combine(dotnetRoot, "dotnet.exe")
                : "dotnet";
            return (dotnetExe, $"\"{firstDll}\"");
        }

        if (firstExe is not null)
            return (firstExe, "");

        throw new FileNotFoundException("Could not locate Moxzk.Mcp executable for MCP smoke tests.");
    }

    private static string ResolveMcpExecutablePath()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "Moxzk.Mcp.exe")
        };

        var baseInfo = new DirectoryInfo(baseDir);
        var configName = baseInfo.Name;
        if (baseInfo.Parent is { Name: "Moxzk.Smoke" } smokeParent && smokeParent.Parent is { } binDir)
            candidates.Add(Path.Combine(binDir.FullName, "Moxzk.Mcp", configName, "Moxzk.Mcp.exe"));

        for (var dir = baseInfo; dir is not null; dir = dir.Parent)
        {
            var mcpBin = Path.Combine(dir.FullName, "src", "Moxzk.Mcp", "bin");
            if (!Directory.Exists(mcpBin)) continue;
            foreach (var cfg in new[] { "Release", "Debug" })
                candidates.Add(Path.Combine(mcpBin, cfg, "net10.0", "Moxzk.Mcp.exe"));
            break;
        }

        foreach (var path in candidates)
        {
            var full = Path.GetFullPath(path);
            if (File.Exists(full))
                return full;
        }

        throw new FileNotFoundException("Could not locate Moxzk.Mcp.exe for live replacement smoke test.");
    }

    private sealed class McpStdioClient : IDisposable
    {
        private readonly Process _process;
        private readonly StreamWriter _stdin;
        private readonly StreamReader _stdout;
        private readonly StringBuilder _stderr = new();
        private readonly object _stderrLock = new();
        private int _nextId = 1;

        public bool IsRunning => !_process.HasExited;

        public McpStdioClient(string registryDir, string? executablePathOverride = null, Guid? assistantRun = null)
        {
            var dotnetRoot = ResolveDotnetRoot();
            var (fileName, arguments) = string.IsNullOrWhiteSpace(executablePathOverride)
                ? ResolveMcpProxyLaunch(dotnetRoot)
                : (executablePathOverride, "");
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = Utf8NoBom,
                StandardOutputEncoding = Utf8NoBom,
                StandardErrorEncoding = Utf8NoBom,
                CreateNoWindow = true
            };
            psi.Environment["MOXZK_MCP_REGISTRY_DIR"] = registryDir;
            if (assistantRun.HasValue) psi.Environment["MOXZK_ASSISTANT_RUN"] = assistantRun.ToString();
            if (!string.IsNullOrWhiteSpace(dotnetRoot))
            {
                psi.Environment["DOTNET_ROOT"] = dotnetRoot;
                if (psi.Environment.ContainsKey("DOTNET_ROOT_X64"))
                    psi.Environment["DOTNET_ROOT_X64"] = dotnetRoot;
            }

            _process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start Moxzk.Mcp.");
            _process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                lock (_stderrLock)
                {
                    if (_stderr.Length > 0) _stderr.AppendLine();
                    _stderr.Append(e.Data);
                }
            };
            _process.BeginErrorReadLine();
            _stdin = _process.StandardInput;
            _stdout = _process.StandardOutput;
        }

        private string FormatProcessDiagnostics()
        {
            var exited = false;
            int? exitCode = null;
            try
            {
                exited = _process.HasExited;
                if (exited)
                {
                    _process.WaitForExit(500);
                    exitCode = _process.ExitCode;
                }
            }
            catch { }

            string stderrText;
            lock (_stderrLock)
            {
                stderrText = _stderr.ToString().Trim();
            }

            return $"exited={exited}, exitCode={exitCode?.ToString() ?? "n/a"}, stderr={(stderrText.Length == 0 ? "<empty>" : stderrText)}";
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
            if (string.IsNullOrWhiteSpace(responseLine))
                throw new InvalidOperationException($"Empty JSON-RPC response for {method} ({FormatProcessDiagnostics()}).");
            var parsed = JsonNode.Parse(responseLine!)?.AsObject()
                ?? throw new InvalidOperationException($"Invalid JSON-RPC response for {method}: {responseLine} ({FormatProcessDiagnostics()})");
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
            var (isError, text, json, _) = CallToolWithImage(name, arguments);
            return (isError, text, json);
        }

        public (bool IsError, string Text, JsonObject? Json, string? ImageBase64) CallToolWithImage(string name, JsonObject? arguments = null)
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
            var imageBase64 = content.OfType<JsonObject>()
                .FirstOrDefault(c => c["type"]?.GetValue<string>() == "image")?["data"]?.GetValue<string>();
            JsonObject? json = null;
            if (!isError && text.StartsWith('{'))
            {
                try { json = JsonNode.Parse(text)?.AsObject(); }
                catch (JsonException) { }
            }
            return (isError, text, json, imageBase64);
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
                {
                    _process.Kill(entireProcessTree: true);
                    _process.WaitForExit(3000);
                }
            }
            catch { }
            finally
            {
                _process.Dispose();
            }
        }
    }

    private static void VerifyLiveMcpExecutableReplacement(string directory, string registryDir)
    {
        var builtExe = ResolveMcpExecutablePath();
        var builtHasDll = File.Exists(Path.Combine(Path.GetDirectoryName(builtExe)!, "Moxzk.Mcp.dll"));

        var liveRoot = Path.Combine(directory, "live-setup-test");
        var installDir = Path.Combine(liveRoot, "install");
        var sourceV2Dir = Path.Combine(liveRoot, "source-v2");
        Directory.CreateDirectory(sourceV2Dir);

        // Stage initial v1 executable (and any dev companion files) into the isolated install directory.
        var (v1Ok, v1Msg) = McpAntigravitySetup.StageExecutable(builtExe, installDir);
        Check(v1Ok, $"Initial StageExecutable failed: {v1Msg}");
        var installedExe = Path.Combine(installDir, "Moxzk.Mcp.exe");
        Check(File.Exists(installedExe), "StageExecutable did not create Moxzk.Mcp.exe in installDir.");

        // Place an unrelated .old file, a nested subdirectory retired-looking file, and an unlocked stale retired file.
        var unrelatedOld = Path.Combine(installDir, ".keep.old");
        File.WriteAllText(unrelatedOld, "user-owned");
        var nestedDir = Path.Combine(installDir, "sub");
        Directory.CreateDirectory(nestedDir);
        var nestedRetired = Path.Combine(nestedDir, $".Moxzk.Mcp.exe.{Guid.NewGuid():N}.old");
        File.WriteAllText(nestedRetired, "nested-untouched");
        var staleUnlockedRetired = Path.Combine(installDir, $".Moxzk.Mcp.exe.{Guid.NewGuid():N}.old");
        File.WriteAllText(staleUnlockedRetired, "stale-retired");

        // Prepare v2 bytes (distinct content, single-file layout with no companion files).
        var sourceV2Exe = Path.Combine(sourceV2Dir, "Moxzk.Mcp.exe");
        var builtBytes = File.ReadAllBytes(builtExe);
        var marker = Encoding.ASCII.GetBytes("\nMOXZK_LIVE_REPLACE_V2_MARKER");
        var v2Bytes = new byte[builtBytes.Length + marker.Length];
        Buffer.BlockCopy(builtBytes, 0, v2Bytes, 0, builtBytes.Length);
        Buffer.BlockCopy(marker, 0, v2Bytes, builtBytes.Length, marker.Length);
        File.WriteAllBytes(sourceV2Exe, v2Bytes);

        // Start the staged Moxzk.Mcp.exe as an actual live running process holding the Windows executable image lock.
        var liveClient = new McpStdioClient(registryDir, executablePathOverride: installedExe);
        try
        {
            var initResp = liveClient.Request("initialize", new JsonObject
            {
                ["protocolVersion"] = "2024-11-05",
                ["capabilities"] = new JsonObject(),
                ["clientInfo"] = new JsonObject { ["name"] = "moxzk-live-replace", ["version"] = "1.0" }
            });
            Check(initResp["result"]?["serverInfo"]?["name"]?.GetValue<string>() == "moxzk-mcp" && liveClient.IsRunning,
                $"Staged Moxzk.Mcp.exe did not stay running as a live process: {initResp}");

            // Replace while liveClient holds the active Windows image lock on installedExe.
            var (v2Ok, v2Msg) = McpAntigravitySetup.StageExecutable(sourceV2Exe, installDir);
            Check(v2Ok, $"Live StageExecutable replacement failed while Moxzk.Mcp.exe was running: {v2Msg}");
            Check(File.ReadAllBytes(installedExe).SequenceEqual(v2Bytes),
                "Live replacement did not write new v2 bytes to Moxzk.Mcp.exe.");
            Check(!File.Exists(staleUnlockedRetired),
                "StageExecutable did not clean up unlocked stale retired file.");
            Check(File.Exists(unrelatedOld) && File.Exists(nestedRetired),
                "CleanupRetiredFiles touched unrelated or nested .old files.");

            var retiredExeFiles = Directory.GetFiles(installDir, ".*.old", SearchOption.TopDirectoryOnly)
                .Where(p => McpAntigravitySetup.IsRetiredFileName(Path.GetFileName(p)) &&
                            Path.GetFileName(p).StartsWith(".Moxzk.Mcp.exe.", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            Check(retiredExeFiles.Length == 1,
                $"Expected 1 locked retired .Moxzk.Mcp.exe.<guid>.old file while process is running, found {retiredExeFiles.Length}.");

            if (builtHasDll)
            {
                Check(!File.Exists(Path.Combine(installDir, "Moxzk.Mcp.dll")),
                    "Stale companion Moxzk.Mcp.dll was left behind when staging single-file v2 executable.");
            }

            // Running process must still be alive and responsive after side-step rename.
            Check(liveClient.IsRunning, "Live Moxzk.Mcp.exe process unexpectedly exited during side-step replacement.");
            var toolsResp = liveClient.Request("tools/list");
            Check(toolsResp["result"]?["tools"] is JsonArray, "Live Moxzk.Mcp.exe stopped responding after side-step rename.");

            // Rollback safety: if step 2 of SideStepReplace fails, destPath must be restored and never left missing.
            var rollbackTemp = Path.Combine(installDir, $".Moxzk.Mcp.exe.{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(rollbackTemp, Encoding.ASCII.GetBytes("BROKEN_V3"));
            var retiredCountBeforeRollback = Directory.GetFiles(installDir, ".*.old", SearchOption.TopDirectoryOnly)
                .Count(p => McpAntigravitySetup.IsRetiredFileName(Path.GetFileName(p)));
            try
            {
                var (rbOk, _) = McpAntigravitySetup.SideStepReplace(
                    rollbackTemp,
                    installedExe,
                    static (_, _) => throw new IOException("Simulated step-2 move failure"));
                Check(!rbOk, "SideStepReplace unexpectedly succeeded when step 2 threw IOException.");
                Check(File.Exists(installedExe) && File.ReadAllBytes(installedExe).SequenceEqual(v2Bytes),
                    "SideStepReplace failed to roll back destPath after step-2 failure.");
                var retiredCountAfterRollback = Directory.GetFiles(installDir, ".*.old", SearchOption.TopDirectoryOnly)
                    .Count(p => McpAntigravitySetup.IsRetiredFileName(Path.GetFileName(p)));
                Check(retiredCountAfterRollback == retiredCountBeforeRollback,
                    "SideStepReplace left an extra retired .old file after rolling back.");
            }
            finally
            {
                if (File.Exists(rollbackTemp)) File.Delete(rollbackTemp);
            }
        }
        finally
        {
            liveClient.Dispose();
        }

        // After the old process exits, a subsequent stage cleans up all retired .old files cleanly.
        var (cleanupOk, cleanupMsg) = McpAntigravitySetup.StageExecutable(sourceV2Exe, installDir);
        Check(cleanupOk, $"Subsequent StageExecutable after process stop failed: {cleanupMsg}");
        var remainingRetired = Directory.GetFiles(installDir, ".*.old", SearchOption.TopDirectoryOnly)
            .Where(p => McpAntigravitySetup.IsRetiredFileName(Path.GetFileName(p)))
            .ToArray();
        Check(remainingRetired.Length == 0,
            $"Expected 0 retired .old files after process stopped and re-staged, found: {string.Join(", ", remainingRetired)}");
        Check(File.Exists(unrelatedOld) && File.Exists(nestedRetired),
            "Subsequent CleanupRetiredFiles touched unrelated or nested .old files.");
        Check(File.ReadAllBytes(installedExe).SequenceEqual(v2Bytes),
            "Subsequent re-stage altered already up-to-date Moxzk.Mcp.exe.");
    }

    private static void CheckMcpLayoutAndClean(string? artifacts)
    {
        var effect = new SourceRegion(Guid.NewGuid(), 100, 100, 300, 650) { Kind = TextRegionKind.FreeText };
        var page = CreateFixturePageSized("mock.png", 1400, 1900, effect);
        var run = new WorkflowRun { McpStep = true, Recipe = new() { Read = StepPolicy.Skip, Translate = StepPolicy.Skip } };
        Check(!MainWindow.CanClean(run, page, effect) &&
            !MainWindow.CanClean(run, page, effect with { Source = "文字" }), "MCP cleaned unlettered text.");
        var initial = new TextObject(Guid.NewGuid(), 100, 100, 300, 650, Text: "น่ารักจัง", FontSize: 46);
        var placed = McpLettering.Place(page, effect, initial, effect.Kind, [], default);
        Check(placed.Bold && placed.FontSize > 46 && placed.Y > 100 && !TextFitting.Overflows(placed),
            $"Large emphasis was not centred and enlarged: {placed}, overflow={TextFitting.Overflows(placed)}.");
        var largeAside = effect with { Kind = TextRegionKind.Aside };
        var placedAside = McpLettering.Place(page, largeAside, initial with { Text = "น่ารักมาก" }, largeAside.Kind, [], default);
        Check(placedAside.Bold && placedAside.FontSize > 46 && !TextFitting.Overflows(placedAside),
            $"Large Aside emphasis was not enlarged: {placedAside}, overflow={TextFitting.Overflows(placedAside)}.");
        var smallAside = new SourceRegion(Guid.NewGuid(), 100, 100, 140, 167, "话说回来") { Kind = TextRegionKind.Aside };
        var placedSmallAside = McpLettering.Place(page, smallAside,
            new TextObject(Guid.NewGuid(), 100, 100, 140, 167, Text: "ว่าแต่เดี๋ยวนี้ฮิตท้าดวลตัวต่อตัวกันเหรอ?", FontSize: 31),
            smallAside.Kind, [], default);
        Check(!placedSmallAside.Bold && placedSmallAside.FontSize <= 46,
            $"Small Aside was unexpectedly promoted to bold display emphasis: {placedSmallAside}.");
        var linked = effect with { TextId = initial.Id, Source = "好可爱" };
        var ready = page with { Texts = [placed], Regions = [linked] };
        var background = linked with { Kind = TextRegionKind.BackgroundText };
        Check(LocalClean.NeedsClean(ready, linked) && !LocalClean.NeedsClean(ready, background) &&
            !MainWindow.CanClean(run, ready, background), "Background text was queued for cleanup.");
        Check(MainWindow.CanClean(run, ready, linked) &&
            !MainWindow.CanClean(run, ready with { Patches = [new(Guid.NewGuid(), 4, 4, 492, 842, new byte[] { 1 })] }, linked),
            "MCP repeated or suppressed a Clean pass.");
        var top = new SourceRegion(Guid.NewGuid(), 100, 100, 160, 240, "A") { Kind = TextRegionKind.Balloon };
        var bottom = top with { Id = Guid.NewGuid(), Y = 280 };
        var twins = page with { Regions = [top, bottom] };
        var a = McpLettering.Place(twins, top, initial with { Text = "ให้ชิเฮ็นกับซังคาคุดู" }, top.Kind, ["ชิเฮ็น", "ซังคาคุ"], default);
        var b = McpLettering.Place(twins, bottom, initial with { Id = Guid.NewGuid(), Text = "จะสารภาพรักแล้วเหรอ" }, bottom.Kind, ["เหรอ"], default);
        Check(a.Y + a.Height <= b.Y && McpLettering.Collisions(twins with { Texts = [a, b] }, default).Length == 0 &&
            McpLettering.Collisions(twins with { Texts = [a, a with { Id = b.Id }] }, default).Length == 1,
            "Twin balloon spacing or collision reporting failed.");
        Check(ThaiLineBreaking.ForLayout(b).Contains("เหรอ"), "Split Thai question particle.");
        var wrapped = ThaiLineBreaking.ForLayout(a);
        Check(wrapped.Contains("ชิเฮ็น") && wrapped.Contains("ซังคาคุ"), $"Name split: {wrapped}");
        var tall = new SourceRegion(Guid.NewGuid(), 100, 100, 160, 280, "没事吧n！") { Kind = TextRegionKind.Balloon };
        var tallPlaced = McpLettering.Place(page with { Regions = [tall] }, tall, initial with { Text = "อ๊ากก!" }, tall.Kind, [], default);
        Check(!TextFitting.Overflows(tallPlaced) && !TextFitting.Overflows(tallPlaced with { Text = "อ๊ากก!\nเพิ่มอีกบรรทัด" }),
            $"Centered lettering lost vertical headroom or overflowed: {tallPlaced}");
        Check(McpWorkspaceBridge.VisualReview(page with { Regions = [tall] })?.Length == 1 &&
            McpWorkspaceBridge.VisualReview(page with { Regions = [tall with { TextId = tallPlaced.Id }] }) is null,
            "Translated suspicious-n balloon remained in visualReview.");
        using var mock = new SKBitmap(400, 500);
        mock.Erase(SKColors.White);
        var mask = new byte[400 * 500];
        foreach (var y in new[] { 170, 190, 210 })
        for (int j = y; j < y + 5; j++)
        for (int x = 140; x < 145; x++)
        {
            mock.SetPixel(x, j, SKColors.Black);
            if (y < 210) mask[j * 400 + x] = 255;
        }
        using var encoded = mock.Encode(SKEncodedImageFormat.Png, 100);
        var crop = new CleanArea(0, 0, 400, 500, encoded.ToArray());
        Check(McpLettering.KeepEllipsis(".....", "……") && McpLettering.KeepEllipsis("︙", "...") &&
            !McpLettering.KeepEllipsis("あーあ…", "…") && !McpLettering.KeepEllipsis("...", "หา?"),
            "Ellipsis preservation swallowed dialogue or missed a vertical ellipsis.");
        using var strokes = new SKBitmap(400, 500);
        strokes.Erase(SKColors.White);
        var strokeMask = new byte[400 * 500];
        for (int y = 140; y < 175; y++)
        for (int x = 150; x < 152; x++)
        {
            strokes.SetPixel(x, y, SKColors.Black);
            if (y < 160) strokeMask[y * 400 + x] = 255;
        }
        using var strokePng = strokes.Encode(SKEncodedImageFormat.Png, 100);
        ResidualInk.Refine(crop with { Image = strokePng.ToArray() }, tall with { Source = "もうひとり–" },
            page with { Regions = [tall] }, strokeMask, default);
        Check(strokeMask[174 * 400 + 150] == 255, "Missed thin vertical dash.");
        var horizontal = new byte[400 * 500];
        strokes.Erase(SKColors.White);
        foreach (var x in new[] { 125, 140, 155 })
        for (int i = x; i < x + 4; i++)
        for (int j = 175; j < 179; j++)
        {
            strokes.SetPixel(i, j, SKColors.Black);
            if (x < 155) horizontal[j * 400 + i] = 255;
        }
        using var horizontalPng = strokes.Encode(SKEncodedImageFormat.Png, 100);
        ResidualInk.Refine(crop with { Image = horizontalPng.ToArray() }, tall, page with { Regions = [tall] }, horizontal, default);
        Check(horizontal[176 * 400 + 156] == 255, "Missed horizontal ellipsis.");
        strokes.Erase(SKColors.White);
        var rubyMask = new byte[400 * 500];
        for (int y = 140; y < 180; y++)
        for (int x = 140; x < 154; x++) { strokes.SetPixel(x, y, SKColors.Black); rubyMask[y * 400 + x] = 255; }
        foreach (var y in new[] { 148, 156 })
        for (int j = y; j < y + 6; j++)
        for (int x = 157; x < 162; x++) strokes.SetPixel(x, j, SKColors.Black);
        using var rubyWhitePng = strokes.Encode(SKEncodedImageFormat.Png, 100);
        ResidualInk.Refine(crop with { Image = rubyWhitePng.ToArray() }, tall with { Source = "人のうち" },
            page with { Regions = [tall] }, rubyMask, default);
        Check(rubyMask[150 * 400 + 159] == 255, "Missed white-bordered paired ruby kana.");
        for (int y = 146; y < 166; y++) strokes.SetPixel(163, y, new SKColor(200, 200, 200));
        var rubyShadedMask = new byte[400 * 500];
        for (int y = 140; y < 180; y++)
        for (int x = 140; x < 154; x++) rubyShadedMask[y * 400 + x] = 255;
        using var rubyShadedPng = strokes.Encode(SKEncodedImageFormat.Png, 100);
        ResidualInk.Refine(crop with { Image = rubyShadedPng.ToArray() }, tall with { Source = "人のうち" },
            page with { Regions = [tall] }, rubyShadedMask, default);
        Check(rubyShadedMask[150 * 400 + 159] == 0, "Ruby recovery ignored non-white border.");
        strokes.Erase(SKColors.White);
        for (int y = 120; y < 360; y += 4)
        for (int x = 110; x < 250; x += 4) strokes.SetPixel(x, y, SKColors.Black);
        using var damaged = strokes.Copy();
        for (int y = 120; y < 360; y += 6)
        for (int x = 120; x < 200; x++) damaged.SetPixel(x, y, SKColors.Black);
        Check(!ResidualInk.Damaged(strokes, strokes, tall, 0, 0, default) &&
            ResidualInk.Damaged(strokes, damaged, tall, 0, 0, default), "Damaged tone detection failed.");
        strokes.Erase(SKColors.White);
        damaged.Erase(SKColors.White);
        var caption = new SourceRegion(Guid.NewGuid(), 40, 40, 200, 200) { Kind = TextRegionKind.Aside };
        for (int i = 80; i < 120; i++) strokes.SetPixel(i, i, SKColors.Black);
        Check(!ResidualInk.Damaged(strokes, damaged, caption, 0, 0, default), "Isolated glyph mistaken for a broken contour.");
        for (int i = 15; i < 80; i++) strokes.SetPixel(i, i, SKColors.Black);
        // Crossing-line false-positive check was removed so grey shading and overlapping lines can be cleaned.
        Check(!ResidualInk.Damaged(strokes, damaged, caption, 0, 0, default) &&
            !ResidualInk.Damaged(strokes, strokes, caption, 0, 0, default), "Crossing line falsely triggered damagedBackground.");
        var small = tallPlaced with { FontSize = 12 };
        var warnings = ArtworkFit.Inspect(page with { Texts = [small], Regions = [tall with { TextId = small.Id }] },
            mock, false, default).Issues;
        Check(warnings.Any(q => q.Type == "smallFont") &&
            warnings.Any(q => q.Type == "translationWithoutClean" && q.Severity == "high"), "Missing unclean or tiny text warning.");
        var captions = Enumerable.Range(0, 7).Select(i => small with { Id = Guid.NewGuid(), Y = 80 + i * 180 }).ToArray();
        var reviewPage = page with
        {
            Texts = [.. captions],
            Regions = [.. captions.Select(t => tall with { Id = Guid.NewGuid(), Y = t.Y, Height = 150, TextId = t.Id }),
                background, effect with { Id = Guid.NewGuid() }]
        };
        var review = UiPump.Wait(Task.Run(() => McpWorkspaceBridge.ReviewRenderedAsync(reviewPage, 8000000, default)));
        var meta = JsonNode.Parse(review.Reply.Content!.Single(b => b.Type == "text").Text!)!;
        Check(review.NeedsReview && (string)meta["status"]! == "confirmedDefect" &&
            (int)meta["categoryCounts"]!["completeness"]! == 7 && (int)meta["categoryCounts"]!["layout"]! >= 7 &&
            (int)meta["totalRegions"]! == 9 && (int)meta["checkedRegions"]! == 7 &&
            (int)meta["uncheckedRegions"]! == 2 && (int)meta["cropCount"]! == 6 && (int)meta["omittedCrops"]! == 1 &&
            meta["issues"]!.AsArray().Any(issue => issue!["regionId"]!.GetValue<Guid>() == reviewPage.Regions[6].Id),
            "Review coverage or QA category status was incorrect.");
        var unverifiedPage = page with { Texts = [], Regions = [background] };
        var manualPage = page with { Regions = [], Texts = [small, small with { Id = Guid.NewGuid() }] };
        var manualReviewResult = UiPump.Wait(Task.Run(() => McpWorkspaceBridge.ReviewRenderedAsync(manualPage, 8000000, default)));
        var overlapMeta = JsonNode.Parse(manualReviewResult.Reply.Content!.Single().Text!)!;
        Check(manualReviewResult.NeedsReview && (string)overlapMeta["status"]! == "confirmedDefect" &&
            (int)overlapMeta["cropCount"]! == 0, "Manual collisions without region crops must flag the page.");
        var unverifiedReview = UiPump.Wait(Task.Run(() => McpWorkspaceBridge.ReviewRenderedAsync(unverifiedPage, 8000000, default)));
        var unverifiedMeta = JsonNode.Parse(unverifiedReview.Reply.Content!.Single(b => b.Type == "text").Text!)!;
        Check(!unverifiedReview.NeedsReview && (string)unverifiedMeta["status"]! == "unverified",
            "Page with regions but zero checked regions was not marked unverified.");
        var protectedArea = effect with { X = 200, Y = 110, Width = 40, Height = 40, Kind = TextRegionKind.BackgroundText };
        mask[120 * 400 + 220] = 255;
        ResidualInk.Refine(crop, tall, page with { Regions = [tall, protectedArea] }, mask, default);
        Check(mask[212 * 400 + 142] == 255 && mask[120 * 400 + 220] == 0, "Missed dot or damaged preserved artwork.");
        mock.Erase(SKColors.White);
        for (int x = 160; x < 200; x++) mock.SetPixel(x, 240, SKColors.Black);
        var testPage = page with { Regions = [tall with { TextId = tallPlaced.Id }], Texts = [tallPlaced],
            Patches = [new(Guid.NewGuid(), 4, 4, 352, 472, new byte[] { 1 })] };
        var manualReview = ArtworkFit.Inspect(testPage, mock, true, default);
        Check(manualReview.Shifts.Count == 0 && manualReview.Issues.Any(i => i.Type == "artworkCollision"),
            "Failed to flag artwork collision or shifted manual text.");
        ArtworkFit.Track(tallPlaced);
        Check(ArtworkFit.Inspect(testPage, mock, true, default).Shifts.ContainsKey(tallPlaced.Id),
            "Automatic fit failed to avoid dark line.");
        using var prior = new SKBitmap(400, 500);
        prior.Erase(SKColors.Transparent);
        using var overlay = new SKBitmap(400, 500);
        overlay.Erase(SKColors.Transparent);
        for (int x = 100; x <= 120; x++)
        for (int y = 100; y <= 120; y++) prior.SetPixel(x, y, SKColors.White);
        overlay.SetPixel(110, 110, SKColors.Black);
        overlay.SetPixel(130, 130, SKColors.Black);
        using var priorEncoded = prior.Encode(SKEncodedImageFormat.Png, 100);
        var overlap = ResidualInk.MergeOverlap(crop, LocalClean.CreateResult(crop, mock, overlay),
            new CleanPatch(Guid.NewGuid(), 0, 0, 400, 500, priorEncoded.ToArray()), default);
        using var merged = SKBitmap.Decode(overlap.Patch.Image.ToArray());
        var mergedWithoutPreview = ResidualInk.MergeOverlap(crop, LocalClean.CreateResult(crop, mock, overlay, false),
            new CleanPatch(Guid.NewGuid(), 0, 0, 400, 500, priorEncoded.ToArray()), default);
        Check(mergedWithoutPreview.Preview.Length == 0 && mergedWithoutPreview.Patch.Image.Span.SequenceEqual(overlap.Patch.Image.Span),
            "Automatic overlap merge encoded an unwanted preview or changed the patch.");
        Check(merged.GetPixel(110, 110).Alpha == 0 && merged.GetPixel(130, 130).Alpha == 255,
            "Overlapping Clean reconstructed glyph or changed unrelated pixels.");
        mock.Erase(SKColors.White);
        overlay.Erase(SKColors.Transparent);
        for (int y = 115; y < 125; y++)
        for (int x = 120; x < 126; x++)
        {
            mock.SetPixel(x, y, SKColors.Black);
            overlay.SetPixel(x, y, SKColors.White);
            mock.SetPixel(x + 20, y, SKColors.Black);
        }
        for (int y = 80; y < 180; y++) mock.SetPixel(105, y, SKColors.Black);
        using var originalPng = mock.Encode(SKEncodedImageFormat.Png, 100);
        var paper = crop with { Image = originalPng.ToArray() };
        var dialogue = tall with { X = 100, Y = 100, Width = 80, Height = 60, Source = "WHAT?" };
        var partialClean = LocalClean.CreateResult(paper, mock, overlay);
        var repaired = ResidualInk.RepairDialogue(paper, dialogue, page with { Regions = [dialogue] }, partialClean, default);
        var withoutPreview = ResidualInk.RepairDialogue(paper, dialogue, page with { Regions = [dialogue] },
            partialClean with { Preview = [] }, default, mock);
        Check(withoutPreview.Preview.Length == 0 && repaired.Patch.Image.Span.SequenceEqual(withoutPreview.Patch.Image.Span) &&
            ResidualInk.Damaged(paper, dialogue, repaired, default) == ResidualInk.Damaged(paper, dialogue, withoutPreview, default, mock),
            "Automatic repair changed the patch, damage verdict or preview policy.");
        using var checkedImage = SKBitmap.Decode(repaired.Preview);
        Check(ResidualInk.White(checkedImage.GetPixel(141, 116)) && ResidualInk.Dark(checkedImage.GetPixel(105, 116)),
            "Clean must repair letters but keep the continuous outline.");
        Check(ResidualInk.RepairDialogue(paper, dialogue, page with { Regions = [dialogue,
            protectedArea with { X = 135, Y = 110 }] }, partialClean, default) == partialClean, "Protected region was cleaned.");
        // CJK vertical balloon residual ink repair (white field, detached stroke inside column, border preserved).
        using var cjkOrig = new SKBitmap(400, 500);
        using var cjkOverlay = new SKBitmap(400, 500);
        cjkOrig.Erase(SKColors.White);
        cjkOverlay.Erase(SKColors.Transparent);
        for (int y = 110; y < 130; y++)
        for (int x = 128; x < 138; x++)
        {
            cjkOrig.SetPixel(x, y, SKColors.Black);
            cjkOverlay.SetPixel(x, y, SKColors.White);
        }
        // Detached faint grey residual stroke strictly inside the same vertical column below erased glyphs.
        for (int y = 140; y < 146; y++)
        for (int x = 130; x < 136; x++)
            cjkOrig.SetPixel(x, y, new SKColor(120, 120, 120));
        // Continuous border stroke outside text column must remain intact.
        for (int y = 80; y < 190; y++) cjkOrig.SetPixel(105, y, SKColors.Black);
        using var cjkPng = cjkOrig.Encode(SKEncodedImageFormat.Png, 100);
        var cjkArea = crop with { Image = cjkPng.ToArray() };
        var cjkDialogue = tall with { X = 100, Y = 100, Width = 80, Height = 80, Source = "而且他们俩都很明显" };
        var cjkPartial = LocalClean.CreateResult(cjkArea, cjkOrig, cjkOverlay);
        var cjkRepaired = ResidualInk.RepairDialogue(cjkArea, cjkDialogue, page with { Regions = [cjkDialogue] }, cjkPartial, default);
        using var cjkChecked = SKBitmap.Decode(cjkRepaired.Preview);
        Check(ResidualInk.White(cjkChecked.GetPixel(132, 142)) && ResidualInk.Dark(cjkChecked.GetPixel(105, 142)),
            "CJK RepairDialogue must clean detached grey residual stroke while keeping border contour.");
        // Non-white background must NOT be altered.
        using var cjkTone = cjkOrig.Copy();
        cjkTone.Erase(new SKColor(180, 180, 180));
        for (int y = 140; y < 146; y++)
        for (int x = 130; x < 136; x++)
            cjkTone.SetPixel(x, y, new SKColor(90, 90, 90));
        using var cjkTonePng = cjkTone.Encode(SKEncodedImageFormat.Png, 100);
        var cjkToneArea = crop with { Image = cjkTonePng.ToArray() };
        var cjkTonePartial = LocalClean.CreateResult(cjkToneArea, cjkTone, cjkOverlay);
        Check(ResidualInk.RepairDialogue(cjkToneArea, cjkDialogue, page with { Regions = [cjkDialogue] }, cjkTonePartial, default) == cjkTonePartial,
            "CJK RepairDialogue must not alter non-white backgrounds.");
        Check(McpWorkspaceBridge.VisualReview(page with { Regions = [dialogue, dialogue with { Id = Guid.NewGuid(), X = 112 }] })?.Length == 2,
            "Overlapping dialogue was not flagged before translation.");
        var narrow = tall with { Width = 87, Height = 228 };
        var speech = tall with { Width = 164, Height = 244, Source = "No meeting" };
        // Tahoma has wider Thai glyphs. Start within the range where automatic fitting can keep the name intact.
        CheckThaiBalloons(initial with { FontFamily = "Tahoma", FontSize = 28 });
        if (Avalonia.Media.FontManager.Current.SystemFonts.Any(font => font.Name == "MN Kha Ki"))
            CheckThaiBalloons(initial with { FontFamily = "MN Kha Ki" });

        void CheckThaiBalloons(TextObject style)
        {
            var named = McpLettering.Place(page with { Regions = [narrow] }, narrow,
                style with { Text = "มะ มารุยามะคุง" }, narrow.Kind, ["มารุยามะ"], default);
            Check(ThaiLineBreaking.ForLayout(named).Contains("มารุยามะ") && !TextFitting.Overflows(named),
                $"MCP split name in narrow balloon: {named}");
            var balanced = McpLettering.Place(page with { Regions = [speech] }, speech, style with
                { Text = "ถึงไม่มีประชุมแก๊ง ก็ไม่ได้แปลว่าจะมานั่งอู้ได้นะ" }, speech.Kind, [], default);
            Check(!TextFitting.Overflows(balanced) && !ThaiLineBreaking.ForLayout(balanced).EndsWith("\nนะ", StringComparison.Ordinal),
                $"Left a final particle alone in a roomy balloon: {balanced}");
        }
        var manual = McpLettering.Place(page with { Regions = [speech] }, speech,
            initial with { Text = "เอาน่า\nคุณหนู" }, speech.Kind, ["คุณหนู"], default);
        Check(manual.Text == "เอาน่า\nคุณหนู" && ThaiLineBreaking.ForLayout(manual).Contains("คุณหนู"),
            "Lost a deliberate break or split a protected term.");
        var guardDoc = new EditorDocument();
        guardDoc.LoadProject([page with { Regions = [tall] }]);
        var guardTarget = PageTranslation.Capture(guardDoc.DocumentId, guardDoc.Pages, page.Id);
        var guardRef = PageTranslation.Reference(guardDoc.Pages, guardDoc.Story, page.Id, "th");
        var badPlaced = tallPlaced with { Text = "ไม่เป็นไรนะ!", Width = double.NaN };
        Check(!guardDoc.TryApplyPageTranslation(guardTarget, [new(guardTarget.Frames[0].Target, "ไม่เป็นไรนะ!", 46) { NewLettering = badPlaced }],
            guardRef, "th", null, false), "Accepted non-finite NewLettering.");
        Check(guardDoc.Pages[0].Texts.IsEmpty && !guardDoc.CanUndo, "Rejected NewLettering mutated document state.");
        if (artifacts != null)
        {
            Directory.CreateDirectory(artifacts);
            using var image = ImageImport.DecodeArtwork(page);
            using var frame = PageExport.Render(page with { Texts = [placed, a with { Id = Guid.NewGuid(), X = 500 }, b with { X = 500 }] }, image);
            frame.Save(Path.Combine(artifacts, "mock-layout.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
    }

    private static void CheckPacketOwnership(MainWindow window, McpStdioClient client)
    {
        var document = window.Document;
        var doc = document.DocumentId.ToString();
        var pages = Enumerable.Range(1, 5).Select(n => CreateFixturePage($"batch-{n}.png",
            new SourceRegion(Guid.NewGuid(), 500, 50, 200, 120, "A") { Kind = TextRegionKind.Balloon },
            new SourceRegion(Guid.NewGuid(), 100, 50, 200, 120, "B") { Kind = TextRegionKind.Balloon },
            new SourceRegion(Guid.NewGuid(), 500, 800, 200, 120) { Kind = TextRegionKind.Balloon },
            new SourceRegion(Guid.NewGuid(), 100, 800, 200, 120) { Kind = TextRegionKind.Balloon })).ToArray();
        window.AddImages(pages.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToList());
        JsonArray Fetch() => client.CallTool("get_pages_translation_packet", new JsonObject
        {
            ["documentId"] = doc, ["pageIds"] = new JsonArray(pages.Select(p => (JsonNode)p.Id.ToString()).ToArray())
        }).Json!["pages"]!.AsArray();
        var outside = pages[0].Regions[2] with { Kind = TextRegionKind.FreeText };
        var reviewPage = pages[0] with { Regions = [outside] };
        var note = new WorkflowNote(Guid.NewGuid(), reviewPage.Id, outside.Id, WorkflowStep.Read, "review",
            Candidate: "DD", Target: new(document.DocumentId, reviewPage.Id, outside.Id, outside.X, outside.Y,
                outside.Width, outside.Height, ""));
        Check(LocalOcr.IsReviewCandidate("DD", .95f) && !LocalOcr.IsReviewCandidate("DD", .55f) &&
            McpWorkspaceBridge.ReviewCandidates([note], reviewPage)?.Length == 1 &&
            McpWorkspaceBridge.ReviewCandidates([note with { Reviewed = true }], reviewPage) == null &&
            McpWorkspaceBridge.ReviewCandidates([note], reviewPage with { Regions = [outside with { X = 10 }] }) == null,
            "Uncertain SFX review lost or stale.");
        var initial = Fetch();
        var changed = pages[2];
        document.SelectPage(changed.Id);
        document.SelectRegion(changed.Regions[0].Id);
        document.UpdateRegion(changed.Regions[0] with { Y = 450 });
        document.EndEdit();
        var moved = Fetch()[2]!;
        Check(moved["frames"]![0]!["source"]!.GetValue<string>() == "B" &&
            !JsonNode.DeepEquals(initial[2]!["sourceStamp"], moved["sourceStamp"]) &&
            !JsonNode.DeepEquals(initial[2]!["packetStamp"], moved["packetStamp"]), "Moving a crop retained an obsolete request or frame order.");
        document.Undo();
        var restored = Fetch()[2]!;
        Check(JsonNode.DeepEquals(initial[2]!["packetStamp"], restored["packetStamp"]) &&
            JsonNode.DeepEquals(initial[2]!["sourceStamp"], restored["sourceStamp"]), "Undo did not restore packet.");
        document.Redo();
        var staleSource = client.CallTool("apply_page_translation", new JsonObject
        {
            ["documentId"] = doc, ["pageId"] = changed.Id.ToString(),
            ["sourceStamp"] = initial[2]!["sourceStamp"]!.DeepClone(),
            ["packetStamp"] = moved["packetStamp"]!.DeepClone(),
            ["translations"] = new JsonArray(new JsonObject { ["id"] = "f1", ["text"] = "เอ" })
        });
        Check(staleSource.IsError && staleSource.Text.Contains("sourceStamp", StringComparison.Ordinal) &&
            document.SelectedPage!.Texts.IsEmpty, "A fresh frame order hid an obsolete translation.");
        var entries = new JsonArray();
        foreach (var page in initial)
            entries.Add(new JsonObject
            {
                ["pageId"] = page!["pageId"]!.DeepClone(), ["sourceStamp"] = page["sourceStamp"]!.DeepClone(),
                ["packetStamp"] = page["packetStamp"]!.DeepClone(),
                ["translations"] = new JsonArray(new JsonObject { ["id"] = "f1", ["text"] = "เอ" })
            });
        // Isolate stale ordering from the source check above.
        entries[2]!["sourceStamp"] = moved["sourceStamp"]!.DeepClone();
        var (_, message, result) = client.CallTool("apply_pages_translation",
            new JsonObject { ["documentId"] = doc, ["pages"] = entries });
        Check(result?["appliedCount"]?.GetValue<int>() == 4 && result["failedCount"]!.GetValue<int>() == 1 &&
            document.Pages.Single(p => p.Id == changed.Id).Texts.IsEmpty, $"Stale page affected batch: {message}");

        JsonObject Blank() => new()
        {
            ["documentId"] = doc, ["pageId"] = changed.Id.ToString(), ["regionId"] = "f3",
            ["expectedSource"] = "", ["packetStamp"] = moved["packetStamp"]!.DeepClone()
        };
        Check(!client.CallTool("delete_region", Blank()).IsError, "Fresh blank deletion refused.");
        var revision = document.Revision;
        var update = Blank();
        update["newSource"] = "wrong";
        var crop = Blank();
        crop.Remove("expectedSource");
        Check(client.CallTool("delete_region", Blank()).IsError &&
            client.CallTool("update_source_text", update).IsError &&
            client.CallToolWithImage("get_visual_context", crop).Item1 &&
            document.Revision == revision, "A shifted blank frame accepted a stale short ID.");
        document.Undo();
        Check(document.Pages.Single(p => p.Id == changed.Id).Regions.Length == 4, "Rejected requests added history.");
    }

    private static void CheckChapter(MainWindow window, string registryDir, string directory)
    {
        var timer = Stopwatch.StartNew();
        var pages = new List<PageDocument>();
        foreach (var file in HardTestFixtures.Chapter())
        {
            using var stream = File.OpenRead(file);
            using var image = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(file), stream));
            var page = image.Document;
            var regions = new List<SourceRegion>();
            foreach (var box in UiPump.Wait(LocalDetection.DetectAsync(page)))
            {
                var region = box.ToSourceRegion();
                var result = UiPump.Wait(LocalOcr.ReadLocalAsync(page, region, ReadingEngine.OneOcr, true, default));
                regions.Add(region with { Source = result.Text });
            }
            pages.Add(page with { Regions = [.. regions] });
            Console.WriteLine($"{page.Name}: {regions.Count(r => r.Source.Length > 0)}/{regions.Count} readable");
        }

        var path = Path.Combine(directory, "chapter.mzk");
        // Exercise MCP lettering, Fit, story memory and export independently of optional Clean inference.
        UiPump.Wait(ProjectFile.SaveAsync(path, new(Guid.NewGuid(), 0, [.. pages])
        {
            Story = new() { Accumulate = true }, Workflow = WorkflowRecipe.FullAutomatic with { Clean = StepPolicy.Skip }
        }));
        window.Document.MarkSaved(window.Document.CaptureSnapshot());
        Check(UiPump.Wait(window.OpenProjectFromAsync(path)), "Chapter open failed.");
        window.LocateAssistantCliOverride = () => "mock";
        window.PrepareAssistantEnvOverride = _ => Task.FromResult<(bool, string, string?)>((true, "ok", null));
        window.LaunchAssistantOverride = options =>
        {
            File.WriteAllText(AssistantSession.StatePath(options.RunId!.Value), Environment.ProcessId.ToString());
            return Process.GetCurrentProcess();
        };
        Click(window.FindControl<Button>("GuidedPrimary")!);
        UiPump.Until(() => window.HasActiveAssistantSession);
        var plan = window.AssistantPlan!;
        Check(plan.PageIds.SequenceEqual(pages.Select(p => p.Id)), "The chapter assistant plan must retain all pending page identities.");
        using var client = new McpStdioClient(registryDir, assistantRun: plan.Id);
        client.Request("initialize", new JsonObject { ["protocolVersion"] = "2024-11-05", ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "chapter-test", ["version"] = "1.0" } });
        client.Notify("notifications/initialized");
        var doc = window.Document.DocumentId.ToString();
        var applied = 0;
        var bytes = 0;
        foreach (var batch in pages.Chunk(5))
        {
            var (error, text, packet) = client.CallTool("get_pages_translation_packet", new JsonObject
            {
                ["documentId"] = doc, ["compact"] = applied > 0,
                ["pageIds"] = new JsonArray(batch.Select(p => (JsonNode)p.Id.ToString()).ToArray())
            });
            Check(!error && packet != null, text);
            bytes += Encoding.UTF8.GetByteCount(text);
            var entries = new JsonArray();
            foreach (var item in packet!["pages"]!.AsArray())
            {
                var translations = new JsonArray();
                foreach (var frame in item!["frames"]!.AsArray().Where(f => f!["translate"]!.GetValue<bool>()))
                    translations.Add(new JsonObject { ["id"] = frame!["id"]!.DeepClone(), ["text"] = "ทดสอบ" });
                if (translations.Count == 0) continue;
                entries.Add(new JsonObject
                {
                    ["pageId"] = item["pageId"]!.DeepClone(), ["sourceStamp"] = item["sourceStamp"]!.DeepClone(),
                    ["packetStamp"] = item["packetStamp"]!.DeepClone(), ["translations"] = translations,
                    ["memory"] = new JsonObject { ["summary"] = "ทดสอบ", ["terms"] = new JsonArray() }
                });
            }
            if (entries.Count == 0) continue;
            var (failed, message, result) = client.CallTool("apply_pages_translation",
                new JsonObject { ["documentId"] = doc, ["pages"] = entries });
            Check(!failed && result!["appliedCount"]!.GetValue<int>() == entries.Count, message);
            applied += entries.Count;
        }
        // End the mock CLI like a real run. Reopening during a live session prompts for cancellation.
        File.WriteAllText(AssistantSession.StatePath(plan.Id), "done");
        UiPump.Until(() => !window.HasActiveAssistantSession);
        Check(applied > 0 && UiPump.Wait(window.SaveProjectToAsync(path)) &&
            UiPump.Wait(window.OpenProjectFromAsync(path)), "Chapter save/reopen failed.");
        var reopened = window.Document.Pages;
        Check(window.Document.Story.Memories.Length == applied && reopened.Select(p => p.Id).SequenceEqual(pages.Select(p => p.Id)) &&
              reopened.Zip(pages).All(pair => pair.First.Artwork.Span.SequenceEqual(pair.Second.Artwork.Span)), "Chapter identity or memory changed.");
        using var source = ImageImport.DecodeArtwork(reopened[0]);
        UiPump.Wait(PageExport.PngAsync(Path.Combine(directory, "first.png"), reopened[0], source));
        var zip = Path.Combine(directory, "chapter.zip");
        UiPump.Wait(PageExport.ZipAsync(zip, reopened));
        using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
        Check(archive.Entries.Count == HardTestFixtures.PageCount, "Incomplete chapter export.");
        Console.WriteLine($"PASS: {pages.Count} pages, {applied} pages with mock lettering, {bytes} packet bytes, {timer.Elapsed}, peak process {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MiB.");
    }

    public static void Run(string? artifacts, bool chapter = false)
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
            // 1. AppPreferences defaults, persistence, backward-compat, assistant CLI setup/launcher, and Antigravity config merge.
            VerifyAssistantPreferences(store, settingsDir);
            VerifyAssistantCliSetup(directory);
            VerifyAssistantCliLauncher(directory);
            VerifyAssistantBoundaries(directory, artifacts);
            VerifyAssistantWorkspaceFlow(directory, artifacts);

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

            // Antigravity mcp_config.json safe merge (preserves existing servers, sets timeoutSeconds=600, rejects malformed JSON).
            var defaultJsonRoot = JsonNode.Parse(McpAntigravitySetup.GetConfigJson(@"C:\fake\Moxzk.Mcp.exe"))!.AsObject();
            Check(defaultJsonRoot["mcpServers"]?["moxzk"]?["timeoutSeconds"]?.GetValue<int>() == McpAntigravitySetup.DefaultTimeoutSeconds,
                "GetConfigJson must emit default timeoutSeconds=600.");
            var configFile = Path.Combine(directory, "mcp_config.json");
            File.WriteAllText(configFile, """{"mcpServers":{"other":{"command":"other.exe","args":["--x"]}}}""");
            var (mergeOk, mergeMsg) = UiPump.Wait(McpAntigravitySetup.UpdateAntigravityConfigAsync(configFile, @"C:\fake\Moxzk.Mcp.exe"));
            Check(mergeOk &&
                  mergeMsg.Contains("Antigravity", StringComparison.Ordinal) &&
                  (mergeMsg.Contains("รีสตาร์ต", StringComparison.Ordinal) || mergeMsg.Contains("รีโหลด", StringComparison.Ordinal)),
                $"UpdateAntigravityConfigAsync failed or omitted Antigravity reload guidance: {mergeMsg}");
            var mergedRoot = JsonNode.Parse(File.ReadAllText(configFile))!.AsObject();
            var mergedServers = mergedRoot["mcpServers"]!.AsObject();
            Check(mergedServers["other"]?["command"]?.GetValue<string>() == "other.exe" &&
                  mergedServers["moxzk"]?["command"]?.GetValue<string>() == @"C:\fake\Moxzk.Mcp.exe" &&
                  mergedServers["moxzk"]?["timeoutSeconds"]?.GetValue<int>() == McpAntigravitySetup.DefaultTimeoutSeconds,
                "UpdateAntigravityConfigAsync did not preserve existing servers or add moxzk with timeoutSeconds=600.");
            File.WriteAllText(configFile, """{"mcpServers":{"moxzk":{"command":"old.exe","timeoutSeconds":120}}}""");
            UiPump.Wait(McpAntigravitySetup.UpdateAntigravityConfigAsync(configFile, @"C:\fake\Moxzk.Mcp.exe"));
            Check(JsonNode.Parse(File.ReadAllText(configFile))?["mcpServers"]?["moxzk"]?["timeoutSeconds"]?.GetValue<int>() == McpAntigravitySetup.DefaultTimeoutSeconds,
                "UpdateAntigravityConfigAsync must upgrade too-short timeoutSeconds (< 600) to 600.");
            File.WriteAllText(configFile, """{"mcpServers":{"moxzk":{"command":"old.exe","timeoutSeconds":900,"customFlag":true}}}""");
            UiPump.Wait(McpAntigravitySetup.UpdateAntigravityConfigAsync(configFile, @"C:\fake\Moxzk.Mcp.exe"));
            var preservedMoxzk = JsonNode.Parse(File.ReadAllText(configFile))?["mcpServers"]?["moxzk"]?.AsObject();
            Check(preservedMoxzk?["timeoutSeconds"]?.GetValue<int>() == 900 && preservedMoxzk?["customFlag"]?.GetValue<bool>() == true,
                "UpdateAntigravityConfigAsync must preserve larger user timeoutSeconds and extra properties.");
            var brokenConfig = Path.Combine(directory, "broken_mcp_config.json");
            File.WriteAllText(brokenConfig, "{ not valid json");
            var (brokenOk, _) = UiPump.Wait(McpAntigravitySetup.UpdateAntigravityConfigAsync(brokenConfig, @"C:\fake\Moxzk.Mcp.exe"));
            Check(!brokenOk && File.ReadAllText(brokenConfig) == "{ not valid json",
                "UpdateAntigravityConfigAsync overwrote malformed mcp_config.json.");

            // Live-in-use Moxzk.Mcp.exe side-step replacement, rollback safety, and stale .old cleanup.
            VerifyLiveMcpExecutableReplacement(directory, registryDir);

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
            var regionA = new SourceRegion(Guid.NewGuid(), 80, 100, 280, 140, "Hello Robin!") { Kind = TextRegionKind.Balloon };
            var regionB = new SourceRegion(Guid.NewGuid(), 420, 120, 260, 110, "Keep this", manualText.Id) { Kind = TextRegionKind.Balloon };
            var regionC = new SourceRegion(Guid.NewGuid(), 80, 320, 85, 52, "This long line should overflow a tiny narrow balloon box.") { Kind = TextRegionKind.Balloon };
            var page1 = CreateFixturePage("01.png", regionA, regionB, regionC) with { Texts = [manualText] };

            var regionP2 = new SourceRegion(Guid.NewGuid(), 120, 180, 300, 150, "Next page line") { Kind = TextRegionKind.Balloon };
            var blankBalloonP2 = new SourceRegion(Guid.NewGuid(), 520, 160, 140, 130, "") { Kind = TextRegionKind.Balloon };
            var blankFreeTextP2 = new SourceRegion(Guid.NewGuid(), 680, 400, 90, 60, "") { Kind = TextRegionKind.FreeText };
            var dupFreeTextP2 = new SourceRegion(Guid.NewGuid(), 130, 500, 200, 80, "Duplicate SFX") { Kind = TextRegionKind.FreeText };
            var page2 = CreateFixturePage("02.png", regionP2, blankBalloonP2, blankFreeTextP2, dupFreeTextP2);

            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page1)), UiPump.Wait(ImageImport.DecodeAsync(page2))]);
            window.Document.UpdateStory(new StoryContext("โรบินเป็นรุ่นพี่ ใช้ภาษาพูด", "Robin → โรบิน") { Accumulate = true });
            window.Document.SelectPage(page1.Id);
            Dispatcher.UIThread.RunJobs();

            var primary = window.FindControl<Button>("GuidedPrimary")!;
            var assistantMenuButton = window.FindControl<Button>("GuidedAssistantMenuButton")!;
            var prepLocalItem = window.FindControl<MenuItem>("AssistantPrepLocalItem")!;
            var copyPromptItem = window.FindControl<MenuItem>("AssistantCopyPromptItem")!;
            var openSettingsItem = window.FindControl<MenuItem>("AssistantOpenSettingsItem")!;
            var mcpToggle = window.FindControl<ToggleButton>("McpToggleButton")!;
            var googleToggle = window.FindControl<ToggleButton>("GoogleApiToggleButton")!;
            var copyPromptBtn = window.FindControl<Button>("CopyAntigravityPromptButton")!;

            // State 1: MCP ON + Google OFF (no Google key) -> assistant split-button primary on prepped pages
            Check(window.IsMcpEnabled && !window.IsGoogleApiEnabled && window.IsMcpHostRunning,
                "State 1 (MCP ON, Google OFF): MCP host should be running.");
            Check(mcpToggle.IsChecked == true && googleToggle.IsChecked == false,
                "State 1: Top-bar toggle states do not match preferences.");
            Check(primary.Content is string s1Label && s1Label == "ผู้ช่วยแปลต่อ 2 หน้า",
                $"State 1 (MCP ON, Google OFF) expected 'ผู้ช่วยแปลต่อ 2 หน้า', got '{primary.Content}'.");
            Check(assistantMenuButton.IsVisible && assistantMenuButton.IsEnabled,
                "State 1: GuidedAssistantMenuButton should be visible and enabled.");
            Check(prepLocalItem.IsEnabled && copyPromptItem.IsEnabled && openSettingsItem.IsEnabled,
                "State 1: Assistant split-button menu items should be enabled.");
            Check(!copyPromptBtn.IsVisible, "State 1: Legacy CopyAntigravityPromptButton should stay hidden.");

            // State 2: MCP ON + Google ON (still no Google key) -> still MCP-primary split button, no Google key block
            googleToggle.IsChecked = true;
            Click(googleToggle);
            UiPump.Until(() => window.IsGoogleApiEnabled);
            Dispatcher.UIThread.RunJobs();
            Check(primary.Content is "ผู้ช่วยแปลต่อ 2 หน้า" && assistantMenuButton.IsVisible && window.IsMcpHostRunning,
                $"State 2 (MCP ON, Google ON, no key) must keep assistant split button, got '{primary.Content}'.");

            // State 3: MCP OFF + Google ON (no key -> requires Google setup; with key -> unlocked)
            mcpToggle.IsChecked = false;
            Click(mcpToggle);
            UiPump.Until(() => !window.IsMcpEnabled && !window.IsMcpHostRunning);
            Dispatcher.UIThread.RunJobs();
            Check(primary.Content is "ตั้งค่า Google" && !assistantMenuButton.IsVisible,
                $"State 3 (MCP OFF, Google ON, no key) must require Google setup without assistant menu, got '{primary.Content}'.");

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

            if (chapter)
            {
                CheckChapter(window, registryDir, directory);
                return;
            }

            var guidance = client.Request("prompts/get", new JsonObject { ["name"] = "moxzk_translate_thai" });
            var promptBody = guidance["result"]!["messages"]![0]!["content"]!["text"]!.GetValue<string>();
            Check(promptBody.Contains("sourceChanged") && promptBody.Contains("suggestedAngle") &&
                promptBody.Contains("protectedMask") && promptBody.Contains("manualOverride"), "Outdated MCP prompt");

            // 3b. tools/list
            var toolsResp = client.Request("tools/list");
            var toolNames = toolsResp["result"]!["tools"]!.AsArray()
                .Select(t => t!["name"]!.GetValue<string>())
                .ToHashSet(StringComparer.Ordinal);
            foreach (var expectedTool in new[]
            {
                "list_open_windows", "get_project_overview", "get_story_context", "update_story_context",
                "get_page_translation_packet", "get_pages_translation_packet", "get_visual_context",
                "update_source_text", "delete_region", "preserve_artwork", "apply_page_translation", "apply_pages_translation",
                "get_pages_visual_context", "apply_visual_review", "review_rendered_pages",
                "adjust_lettering", "run_local_step", "focus_canvas_target"
            })
            {
                Check(toolNames.Contains(expectedTool), $"Missing MCP tool in tools/list: {expectedTool}");
            }

            // 3c. Exercise registry pruning through the real proxy.
            var livePath = Directory.GetFiles(registryDir, "*.json").Single();
            var deadId = Guid.NewGuid().ToString("N");
            const int deadPid = int.MaxValue;
            var deadPath = Path.Combine(registryDir, $"{deadPid}-{deadId}.json");
            var deadEntry = new McpWindowRecord(McpProtocol.PipeName(deadPid, deadId), deadPid, deadId,
                Guid.NewGuid().ToString(), "fixture", "", 0, DateTime.UtcNow.ToString("O"));
            File.WriteAllText(deadPath, JsonSerializer.Serialize(deadEntry, McpProtocol.WireJson));
            var corrupt = Path.Combine(registryDir, $"{deadPid}-{Guid.NewGuid():N}.json");
            var recent = Path.Combine(registryDir, $"{deadPid}-{Guid.NewGuid():N}.json");
            File.WriteAllText(corrupt, "{");
            File.WriteAllText(recent, "{");
            File.SetLastWriteTimeUtc(corrupt, DateTime.UtcNow.AddDays(-2));
            var (winErr, winText, winJson) = client.CallTool("list_open_windows");
            Check(!winErr && winJson is not null, $"list_open_windows failed: {winText}");
            Check(File.Exists(livePath) && !File.Exists(deadPath) && !File.Exists(corrupt) && File.Exists(recent),
                "Registry scan retained stale entries or removed live/fresh ones.");
            File.Delete(recent);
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
            // Natural manga RTL reading order: top-right (regionB) -> top-left (regionA) -> bottom-left (regionC).
            Check(frames[0]["id"]!.GetValue<string>() == regionB.Id.ToString() &&
                  frames[1]["id"]!.GetValue<string>() == regionA.Id.ToString() &&
                  frames[2]["id"]!.GetValue<string>() == regionC.Id.ToString(),
                $"Page 1 frames are not in manga RTL reading order: {string.Join(", ", frames.Select(f => f["id"]!.GetValue<string>()))}");

            var frameA = frames.Single(f => f["id"]!.GetValue<string>() == regionA.Id.ToString());
            var frameB = frames.Single(f => f["id"]!.GetValue<string>() == regionB.Id.ToString());
            var frameC = frames.Single(f => f["id"]!.GetValue<string>() == regionC.Id.ToString());
            Check(frameA["translate"]!.GetValue<bool>() &&
                  !frameB["translate"]!.GetValue<bool>() &&
                  frameC["translate"]!.GetValue<bool>(),
                "Packet translate flags did not preserve existing manual translation on region B.");
            Check(frameA["x"]!.GetValue<double>() == 80 &&
                  frameA["y"]!.GetValue<double>() == 100 &&
                  frameA["width"]!.GetValue<double>() == 280 &&
                  frameA["height"]!.GetValue<double>() == 140 &&
                  frameB["x"]!.GetValue<double>() == 420 &&
                  frameB["y"]!.GetValue<double>() == 120 &&
                  frameA["estimatedThaiChars"]!.GetValue<int>() > 0 &&
                  frameC["estimatedThaiChars"]!.GetValue<int>() < frameA["estimatedThaiChars"]!.GetValue<int>(),
                "Packet coordinates (x/y) or balloon size hints (width/height/estimatedThaiChars) are missing or inconsistent.");

            // Calibrated estimatedThaiChars sanity on 1440px manga page dimensions (75x104 and 159x371).
            var comfort1440 = McpWorkspaceBridge.ComfortableDialogueFontSize(1440);
            var estSmall1440 = McpWorkspaceBridge.EstimateThaiChars(75, 104, comfort1440);
            var estTall1440 = McpWorkspaceBridge.EstimateThaiChars(159, 371, comfort1440);
            Check(estSmall1440 >= 12 && estSmall1440 <= 32 && estTall1440 >= 80 && estTall1440 <= 220,
                $"Calibrated EstimateThaiChars out of realistic range for 1440px page: 75x104={estSmall1440}, 159x371={estTall1440}.");

            // Reading-order unit check: tall right balloon + two stacked staggered left balloons, and 2x2 grid with Y jitter.
            var tallRight = (Id: Guid.NewGuid(), X: 600.0, Y: 100.0, W: 120.0, H: 300.0);
            var leftTop = (Id: Guid.NewGuid(), X: 200.0, Y: 100.0, W: 120.0, H: 120.0);
            var leftBottom = (Id: Guid.NewGuid(), X: 230.0, Y: 260.0, W: 120.0, H: 120.0);
            var sortedTall = McpWorkspaceBridge.SortMangaReadingOrder([leftBottom, leftTop, tallRight], b => b);
            Check(sortedTall[0].Id == tallRight.Id && sortedTall[1].Id == leftTop.Id && sortedTall[2].Id == leftBottom.Id,
                "SortMangaReadingOrder failed tall-right + stacked-left column layout.");

            var gTR = (Id: Guid.NewGuid(), X: 550.0, Y: 125.0, W: 150.0, H: 120.0);
            var gTL = (Id: Guid.NewGuid(), X: 150.0, Y: 100.0, W: 150.0, H: 120.0);
            var gBR = (Id: Guid.NewGuid(), X: 550.0, Y: 520.0, W: 150.0, H: 120.0);
            var gBL = (Id: Guid.NewGuid(), X: 150.0, Y: 500.0, W: 150.0, H: 120.0);
            var sortedGrid = McpWorkspaceBridge.SortMangaReadingOrder([gBL, gTL, gBR, gTR], b => b);
            Check(sortedGrid[0].Id == gTR.Id && sortedGrid[1].Id == gTL.Id && sortedGrid[2].Id == gBR.Id && sortedGrid[3].Id == gBL.Id,
                "SortMangaReadingOrder failed 2x2 manga grid with Y jitter.");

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
            var appliedFrames = applyJson["frames"]!.AsArray().OfType<JsonObject>().ToList();
            Check(appliedFrames.Count == 2 &&
                  applyJson["readableMinFontSize"]!.GetValue<double>() >= 14 &&
                  appliedFrames.Any(f => f["regionId"]?.GetValue<string>() == regionA.Id.ToString() &&
                      f["fittedFontSize"]!.GetValue<double>() >= 14 &&
                      !f["overflows"]!.GetValue<bool>() &&
                      !f["belowReadableMinimum"]!.GetValue<bool>()) &&
                  appliedFrames.Any(f => f["regionId"]?.GetValue<string>() == regionC.Id.ToString() &&
                      f["fittedFontSize"]!.GetValue<double>() <= 12.1 &&
                      f["overflows"]!.GetValue<bool>() &&
                      f["belowReadableMinimum"]!.GetValue<bool>()),
                $"apply_page_translation per-frame fittedFontSize/belowReadableMinimum report mismatch: {applyText}");
            var smallFonts = applyJson["smallFontFrames"]!.AsArray();
            Check(smallFonts.Any(s => s!["regionId"]?.GetValue<string>() == regionC.Id.ToString()),
                $"Expected region C in smallFontFrames, got: {applyText}");

            // Visual inspection: includeOverlay=false (raw white artwork) vs includeOverlay=true (rendered Thai text pixels).
            var (rawVisErr, rawVisText, rawVisJson, rawVisB64) = client.CallToolWithImage("get_visual_context", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page1.Id.ToString(),
                ["regionId"] = regionA.Id.ToString(),
                ["includeOverlay"] = false
            });
            Check(!rawVisErr && rawVisJson is not null && !string.IsNullOrWhiteSpace(rawVisB64) &&
                  rawVisJson["includeOverlay"]?.GetValue<bool>() == false,
                $"get_visual_context(includeOverlay=false) failed: {rawVisText}");
            Check(!HasNonWhitePixel(Convert.FromBase64String(rawVisB64!)),
                "Raw fixture crop (includeOverlay=false) unexpectedly contained non-white pixels.");

            var (ovVisErr, ovVisText, ovVisJson, ovVisB64) = client.CallToolWithImage("get_visual_context", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page1.Id.ToString(),
                ["regionId"] = regionA.Id.ToString(),
                ["includeOverlay"] = true
            });
            Check(!ovVisErr && ovVisJson is not null && !string.IsNullOrWhiteSpace(ovVisB64) &&
                  ovVisJson["includeOverlay"]?.GetValue<bool>() == true,
                $"get_visual_context(includeOverlay=true) failed: {ovVisText}");
            Check(HasNonWhitePixel(Convert.FromBase64String(ovVisB64!)),
                "Rendered overlay crop (includeOverlay=true) did not draw translated Thai lettering.");

            var (fullOvErr, fullOvText, fullOvJson, fullOvB64) = client.CallToolWithImage("get_visual_context", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page1.Id.ToString(),
                ["includeOverlay"] = true,
                ["maxWidth"] = 600
            });
            Check(!fullOvErr && fullOvJson is not null && !string.IsNullOrWhiteSpace(fullOvB64) &&
                  fullOvJson["includeOverlay"]?.GetValue<bool>() == true &&
                  HasNonWhitePixel(Convert.FromBase64String(fullOvB64!)),
                $"Full-page get_visual_context(includeOverlay=true) failed: {fullOvText}");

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

            // 3i. Page 2 packet: blank Balloon flagged with blankSource/needsVisualOcr, blank FreeText excluded.
            Check(window.Document.SelectedPageId == page1.Id, "Page 1 should be selected before background apply.");
            var (pkt2Err, pkt2Text, pkt2Json) = client.CallTool("get_page_translation_packet", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page2.Id.ToString()
            });
            Check(!pkt2Err && pkt2Json is not null, $"get_page_translation_packet (page 2) failed: {pkt2Text}");
            var p2Frames = pkt2Json!["frames"]!.AsArray().OfType<JsonObject>().ToList();
            Check(p2Frames.Any(f => f["id"]!.GetValue<string>() == blankBalloonP2.Id.ToString() &&
                                    f["blankSource"]?.GetValue<bool>() == true &&
                                    f["needsVisualOcr"]?.GetValue<bool>() == true &&
                                    f["translate"]!.GetValue<bool>() == false),
                $"Expected blank Balloon to appear with blankSource/needsVisualOcr on page 2: {pkt2Text}");
            Check(!p2Frames.Any(f => f["id"]!.GetValue<string>() == blankFreeTextP2.Id.ToString()),
                $"Blank FreeText noise region should be excluded from packet frames: {pkt2Text}");

            Check(pkt2Json["visualReview"]!.AsArray().Any(node =>
                node!["regionId"]!.GetValue<string>() == blankFreeTextP2.Id.ToString()), "Missing unread outside text.");
            var (sheetError, sheetText, sheetInfo, sheetImage) = client.CallToolWithImage("get_visual_context", new JsonObject
            {
                ["documentId"] = docIdStr, ["pageId"] = page2.Id.ToString(),
                ["regionIds"] = new JsonArray(blankFreeTextP2.Id.ToString(), blankBalloonP2.Id.ToString())
            });
            Check(!sheetError && sheetInfo!["tiles"]!.AsArray().Count == 2 && !string.IsNullOrEmpty(sheetImage),
                $"Crop sheet failed: {sheetText}");
            var (multiError, multiText, _, multiImage) = client.CallToolWithImage("get_pages_visual_context", new JsonObject
            {
                ["documentId"] = docIdStr, ["pages"] = new JsonArray(
                    new JsonObject { ["pageId"] = page1.Id.ToString(), ["maxWidth"] = 640 },
                    new JsonObject { ["pageId"] = page2.Id.ToString(), ["regionIds"] = new JsonArray(blankBalloonP2.Id.ToString()) })
            });
            Check(!multiError && !string.IsNullOrEmpty(multiImage), $"Multi-page images failed: {multiText}");
            var reviewed = client.CallToolWithImage("review_rendered_pages", new JsonObject
            {
                ["documentId"] = docIdStr, ["pageIds"] = new JsonArray(page1.Id.ToString())
            });
            Check(!reviewed.Item1 && reviewed.Item3?["issues"] != null && !string.IsNullOrEmpty(reviewed.Item4),
                $"Missing comparison crops: {reviewed.Item2}");
            JsonObject BatchEdit(string expected) => new()
            {
                ["documentId"] = docIdStr, ["pages"] = new JsonArray(new JsonObject
                {
                    ["pageId"] = page2.Id.ToString(), ["packetStamp"] = pkt2Json["packetStamp"]!.DeepClone(),
                    ["items"] = new JsonArray(
                        new JsonObject { ["regionId"] = blankFreeTextP2.Id.ToString(), ["expectedSource"] = "", ["preserveArtwork"] = true },
                        new JsonObject { ["regionId"] = blankBalloonP2.Id.ToString(), ["expectedSource"] = expected, ["newSource"] = "呜" })
                })
            };
            var geometry = BatchEdit("");
            var edits = geometry["pages"]![0]!["items"]!.AsArray();
            edits[0]!.AsObject().Remove("preserveArtwork");
            edits[0]!["deleteRegion"] = true;
            edits[1]!["bounds"] = new JsonObject { ["x"] = 515, ["y"] = 160, ["width"] = -1, ["height"] = 130 };
            Check(!client.CallTool("apply_visual_review", geometry.DeepClone().AsObject()).Item3!["pages"]![0]!["applied"]!.GetValue<bool>() &&
                window.Document.Pages[1].Regions.Contains(blankFreeTextP2), "Bad bounds leaked deletion.");
            edits[1]!["bounds"]!["width"] = 145;
            Check(client.CallTool("apply_visual_review", geometry.DeepClone().AsObject()).Item3!["pages"]![0]!["applied"]!.GetValue<bool>() &&
                window.Document.Pages[1].Regions.Any(r => r.Id == blankBalloonP2.Id && r.Width == 145 && r.Source == "呜") &&
                !window.Document.Pages[1].Regions.Contains(blankFreeTextP2), "Batch resize/delete failed.");
            window.Document.Undo();
            edits[1]!.AsObject().Remove("bounds");
            edits[1]!["mergeRegions"] = new JsonArray(regionP2.Id.ToString());
            Check(client.CallTool("apply_visual_review", geometry.DeepClone().AsObject()).Item3!["pages"]![0]!["applied"]!.GetValue<bool>() &&
                window.Document.Pages[1].Regions.Any(r => r.Id == blankBalloonP2.Id && r.Width == 540 && r.X == 120) &&
                !window.Document.Pages[1].Regions.Contains(regionP2), "Batch merge lost union geometry.");
            window.Document.Undo();
            Check(window.Document.Pages[1].Regions.SequenceEqual(page2.Regions), "Batch geometry undo failed.");
            var missed = BatchEdit("");
            var newItems = missed["pages"]![0]!["items"]!.AsArray();
            newItems.Clear();
            var extra = new JsonObject { ["regionId"] = "new", ["expectedSource"] = "", ["newSource"] = "Listen!",
                ["bounds"] = new JsonObject { ["x"] = 530, ["y"] = 170, ["width"] = 80, ["height"] = 40 } };
            newItems.Add(extra);
            Check(!client.CallTool("apply_visual_review", missed.DeepClone().AsObject()).Item3!["pages"]![0]!["applied"]!.GetValue<bool>(),
                "A missed aside cannot duplicate an existing balloon.");
            extra["bounds"]!["y"] = 20;
            Check(client.CallTool("apply_visual_review", missed).Item3!["pages"]![0]!["applied"]!.GetValue<bool>() &&
                window.Document.Pages[1].Regions.Last() is { Kind: TextRegionKind.Aside, Source: "Listen!" }, "Missing aside not added.");
            window.Document.Undo();
            Check(window.Document.Pages[1].Regions.SequenceEqual(page2.Regions), "Adding a missed aside must be undoable.");
            var mixed = BatchEdit("");
            mixed["pages"]![0]!["items"]![0]!["bounds"] = new JsonObject
                { ["x"] = 690, ["y"] = 400, ["width"] = 80, ["height"] = 60 };
            Check(client.CallTool("apply_visual_review", mixed).Item3!["pages"]![0]!["applied"]!.GetValue<bool>() &&
                window.Document.Pages[1].Regions.Any(r => r.Id == blankFreeTextP2.Id && r.X == 690 &&
                    r.Kind == TextRegionKind.BackgroundText), "Preservation lost corrected bounds.");
            window.Document.Undo();
            var staleReview = client.CallTool("apply_visual_review", BatchEdit("stale"));
            Check(staleReview.Item3!["pages"]![0]!["applied"]!.GetValue<bool>() == false &&
                window.Document.Pages[1].Regions.Contains(blankFreeTextP2), "Partial edits leaked from stale batch.");
            var accepted = client.CallTool("apply_visual_review", BatchEdit(""));
            Check(!accepted.IsError && window.Document.Pages[1].Regions.Any(r => r.Id == blankBalloonP2.Id && r.Source == "呜") &&
                window.Document.Pages[1].Regions.Any(r => r.Id == blankFreeTextP2.Id && r.Kind == TextRegionKind.BackgroundText),
                $"Batch OCR/preserve failed: {accepted.Text}");
            window.Document.Undo();
            Check(window.Document.Pages[1].Regions.Contains(blankFreeTextP2) &&
                window.Document.Pages[1].Regions.Contains(blankBalloonP2), "Batch Undo did not restore both regions.");
            var explicitDefaults = BatchEdit("");
            var defaultItem = explicitDefaults["pages"]![0]!["items"]![1]!.AsObject();
            defaultItem["deleteRegion"] = false;
            defaultItem["preserveArtwork"] = false;
            defaultItem["bounds"] = null;
            defaultItem["mergeRegions"] = null;
            Check(client.CallTool("apply_visual_review", explicitDefaults).Item3!["pages"]![0]!["applied"]!.GetValue<bool>() &&
                window.Document.Pages[1].Regions.Any(r => r.Id == blankBalloonP2.Id && r.Source == "呜"),
                "apply_visual_review rejected explicit false/null optional fields.");
            window.Document.Undo();
            var noopDelete = BatchEdit("");
            noopDelete["pages"]![0]!["items"] = new JsonArray(new JsonObject
            {
                ["regionId"] = blankBalloonP2.Id.ToString(),
                ["expectedSource"] = "",
                ["deleteRegion"] = false
            });
            Check(!client.CallTool("apply_visual_review", noopDelete).Item3!["pages"]![0]!["applied"]!.GetValue<bool>() &&
                window.Document.Pages[1].Regions.Contains(blankBalloonP2),
                "apply_visual_review accepted no-op deleteRegion=false.");
            var keep = client.CallTool("preserve_artwork", new JsonObject
            {
                ["documentId"] = docIdStr, ["pageId"] = page2.Id.ToString(),
                ["regionId"] = blankFreeTextP2.Id.ToString(), ["expectedSource"] = ""
            });
            Check(!keep.IsError && window.Document.Pages[1].Regions.Any(r => r.Id == blankFreeTextP2.Id &&
                r.Kind == TextRegionKind.BackgroundText), $"Artwork preservation failed: {keep.Text}");
            window.Document.Undo();
            Check(window.Document.Pages[1].Regions.Contains(blankFreeTextP2), "Preserve artwork lost Undo.");
            var note = new WorkflowNote(Guid.NewGuid(), page2.Id, blankBalloonP2.Id, WorkflowStep.Read, "unread");
            var fixedPage = page2 with { Regions = [blankBalloonP2 with { Source = "呜" }] };
            Check(McpWorkspaceBridge.BuildReadNoteMap([note], fixedPage).Count == 0 &&
                McpWorkspaceBridge.BuildReadNoteMap([note], page2).Count == 1, "OCR note did not follow source state.");

            // 3j. Safe undoable delete_region: protects linked translations & expectedSource, deletes duplicates without stealing focus.
            var (delProtectedErr, _, _) = client.CallTool("delete_region", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page1.Id.ToString(),
                ["regionId"] = regionB.Id.ToString(),
                ["expectedSource"] = "Keep this"
            });
            Check(delProtectedErr && window.Document.Pages[0].Regions.Any(r => r.Id == regionB.Id),
                "delete_region did not protect a region with linked non-blank translation.");

            var (delMismatchErr, _, _) = client.CallTool("delete_region", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page2.Id.ToString(),
                ["regionId"] = dupFreeTextP2.Id.ToString(),
                ["expectedSource"] = "Wrong source"
            });
            Check(delMismatchErr && window.Document.Pages[1].Regions.Any(r => r.Id == dupFreeTextP2.Id),
                "delete_region did not reject mismatched expectedSource.");

            var (delDupErr, delDupText, delDupJson) = client.CallTool("delete_region", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page2.Id.ToString(),
                ["regionId"] = dupFreeTextP2.Id.ToString(),
                ["expectedSource"] = "Duplicate SFX",
                ["reason"] = "duplicate"
            });
            Check(!delDupErr && delDupJson is not null && delDupJson["deleted"]!.GetValue<bool>(),
                $"delete_region failed on unlinked duplicate FreeText: {delDupText}");
            Dispatcher.UIThread.RunJobs();
            Check(window.Document.SelectedPageId == page1.Id, "delete_region stole SelectedPageId from page 1.");
            Check(!window.Document.Pages[1].Regions.Any(r => r.Id == dupFreeTextP2.Id),
                "delete_region did not remove duplicate region from page 2.");

            // 1-step Undo restores deleted region; Redo removes it again.
            window.Document.Undo();
            Dispatcher.UIThread.RunJobs();
            Check(window.Document.Pages[1].Regions.Any(r => r.Id == dupFreeTextP2.Id),
                "Undo did not restore region removed by delete_region.");
            window.Document.Redo();
            Dispatcher.UIThread.RunJobs();
            Check(!window.Document.Pages[1].Regions.Any(r => r.Id == dupFreeTextP2.Id),
                "Redo did not re-apply delete_region.");

            // Deleting a blank Balloon with expectedSource: "" also succeeds and is undoable.
            var (delBlankErr, delBlankText, _) = client.CallTool("delete_region", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page2.Id.ToString(),
                ["regionId"] = blankBalloonP2.Id.ToString(),
                ["expectedSource"] = ""
            });
            Check(!delBlankErr && !window.Document.Pages[1].Regions.Any(r => r.Id == blankBalloonP2.Id),
                $"delete_region failed on blank Balloon: {delBlankText}");

            // Non-focus-stealing background page apply on page 2 using refreshed sourceStamp after delete_region.
            var (pkt2FreshErr, pkt2FreshText, pkt2FreshJson) = client.CallTool("get_page_translation_packet", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page2.Id.ToString()
            });
            Check(!pkt2FreshErr && pkt2FreshJson is not null, $"Refreshed get_page_translation_packet (page 2) failed: {pkt2FreshText}");
            var stamp2 = pkt2FreshJson!["sourceStamp"]!.GetValue<string>();
            var (apply2Err, apply2Text, _) = client.CallTool("apply_page_translation", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page2.Id.ToString(),
                ["sourceStamp"] = stamp2,
                ["translations"] = new JsonArray(new JsonObject { ["id"] = regionP2.Id.ToString(), ["text"] = "บรรทัดหน้าถัดไป",
                    ["delivery"] = "raised", ["emotion"] = "surprise", ["intensity"] = 3, ["confidence"] = "medium" }),
                ["memory"] = new JsonObject
                {
                    ["summary"] = "สรุปหน้าสอง",
                    ["terms"] = new JsonArray()
                }
            });
            Check(!apply2Err, $"Background apply_page_translation on page 2 failed: {apply2Text}");
            Check(window.Document.Pages[1].Regions.Single(r => r.Id == regionP2.Id).Speech?.Cue is
                { Delivery: "raised", Emotion: "surprise" }, "MCP dropped delivery metadata.");
            Dispatcher.UIThread.RunJobs();
            Check(window.Document.SelectedPageId == page1.Id,
                "Background page apply stole SelectedPageId from page 1.");
            Check(window.Document.Pages[1].Texts.Any(t => t.Text == "บรรทัดหน้าถัดไป"),
                "Background page apply did not write translation to page 2.");

            // 3k. neighboringDialogue cap (nearest 2 preceding pages & <= 2000 chars) + squeezed-below-readable smallFontFrames check.
            var regionP3 = new SourceRegion(Guid.NewGuid(), 100, 100, 300, 140, "UNIQUE_PAGE3_MARKER") { Kind = TextRegionKind.Balloon };
            var regionP4 = new SourceRegion(Guid.NewGuid(), 100, 100, 300, 140, "UNIQUE_PAGE4_MARKER") { Kind = TextRegionKind.Balloon };
            // Page 5 is 1440px wide (readableMinFontSize = 19) with a narrow box that fits medium Thai at ~14px (no overflow, below readable min).
            var squeezedRegionP5 = new SourceRegion(Guid.NewGuid(), 100, 100, 95, 72, "Squeezed dialogue") { Kind = TextRegionKind.Balloon };
            var page3 = CreateFixturePage("03.png", regionP3);
            var page4 = CreateFixturePage("04.png", regionP4);
            var page5 = CreateFixturePageSized("05.png", 1440, 1920, squeezedRegionP5);
            window.AddImages([
                UiPump.Wait(ImageImport.DecodeAsync(page3)),
                UiPump.Wait(ImageImport.DecodeAsync(page4)),
                UiPump.Wait(ImageImport.DecodeAsync(page5))
            ]);
            Dispatcher.UIThread.RunJobs();

            var (pkt5Err, pkt5Text, pkt5Json) = client.CallTool("get_page_translation_packet", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page5.Id.ToString()
            });
            Check(!pkt5Err && pkt5Json is not null, $"get_page_translation_packet (page 5) failed: {pkt5Text}");
            var neighbor5 = pkt5Json!["automatic"]!["neighboringDialogue"]!.GetValue<string>();
            var summary5 = pkt5Json["automatic"]!["summary"]!.GetValue<string>();
            Check(neighbor5.Contains("UNIQUE_PAGE3_MARKER", StringComparison.Ordinal) &&
                  neighbor5.Contains("UNIQUE_PAGE4_MARKER", StringComparison.Ordinal) &&
                  !neighbor5.Contains("Hello Robin!", StringComparison.Ordinal) &&
                  !neighbor5.Contains("Next page line", StringComparison.Ordinal) &&
                  neighbor5.Length <= PageTranslation.NeighboringDialogueCharacters,
                $"neighboringDialogue was not bounded to nearest 2 preceding pages (<= {PageTranslation.NeighboringDialogueCharacters} chars): {neighbor5}");
            Check(summary5.Contains("ทักทายโรบินในฉากแรก", StringComparison.Ordinal),
                $"automatic.summary lost earlier page 1 summary on page 5: {summary5}");
            var summaryMeta5 = pkt5Json["automatic"]!["summaryMeta"]!.AsObject();
            Check(summaryMeta5["totalPages"]!.GetValue<int>() == 2 &&
                  summaryMeta5["includedPages"]!.GetValue<int>() == 2 &&
                  summaryMeta5["compactedPages"]!.GetValue<int>() == 0 &&
                  summaryMeta5["omittedPages"]!.GetValue<int>() == 0 &&
                  !summaryMeta5["truncated"]!.GetValue<bool>() &&
                  summaryMeta5["maxCharacters"]!.GetValue<int>() == McpWorkspaceBridge.PacketSummaryMaxCharacters,
                $"Short chapter summaryMeta mismatch on page 5: {summaryMeta5}");

            // Apply medium Thai text to squeezedRegionP5: fits around 13-16px (below 19px readableMinFontSize) without overflowing.
            var stamp5 = pkt5Json["sourceStamp"]!.GetValue<string>();
            var (apply5Err, apply5Text, apply5Json) = client.CallTool("apply_page_translation", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page5.Id.ToString(),
                ["sourceStamp"] = stamp5,
                ["translations"] = new JsonArray(new JsonObject
                {
                    ["id"] = squeezedRegionP5.Id.ToString(),
                    ["text"] = "เดี๋ยวสิ นายจะรีบไปไหนน่ะ รอฉันด้วยได้ไหม อย่าเพิ่งรีบเดินหนีไปเลย!"
                })
            });
            Check(!apply5Err && apply5Json is not null, $"apply_page_translation (page 5) failed: {apply5Text}");
            var p5Overflows = apply5Json!["overflowingFrames"]!.AsArray();
            var p5Small = apply5Json["smallFontFrames"]!.AsArray();
            var p5Frame = apply5Json["frames"]!.AsArray().OfType<JsonObject>().Single();
            Check(apply5Json["readableMinFontSize"]!.GetValue<double>() == 19 &&
                  p5Overflows.Count == 0 &&
                  p5Small.Count == 1 &&
                  p5Frame["belowReadableMinimum"]!.GetValue<bool>() &&
                  !p5Frame["overflows"]!.GetValue<bool>() &&
                  p5Frame["fittedFontSize"]!.GetValue<double>() < 19,
                $"Expected page 5 squeezed frame to report belowReadableMinimum without overflow: {apply5Text}");

            // 3l. Bounded automatic.summary compaction (unit + E2E 11+ and 40+ page chapters) & full PageMemory preservation in .moxzk.
            var emptySummary = McpWorkspaceBridge.BuildBoundedAutomaticSummary([]);
            Check(emptySummary.Summary == "" && emptySummary.TotalPages == 0 && !emptySummary.Truncated,
                "BuildBoundedAutomaticSummary failed empty input check.");

            var hugeSingle = new McpWorkspaceBridge.SummaryEntry(1, "01.png", new string('ก', 2000));
            var hugeSingleResult = McpWorkspaceBridge.BuildBoundedAutomaticSummary([hugeSingle]);
            Check(hugeSingleResult.Summary.Length <= McpWorkspaceBridge.PacketSummaryMaxCharacters &&
                  hugeSingleResult.Truncated &&
                  hugeSingleResult.TotalPages == 1 &&
                  hugeSingleResult.IncludedPages == 1 &&
                  hugeSingleResult.OmittedPages == 0 &&
                  hugeSingleResult.Summary.EndsWith('…'),
                $"BuildBoundedAutomaticSummary failed single 2000-char summary cap (len={hugeSingleResult.Summary.Length}).");

            var unitEntries44 = Enumerable.Range(1, 44)
                .Select(i => new McpWorkspaceBridge.SummaryEntry(
                    i,
                    $"{i:D2}.png",
                    $"หน้า {i:D2}: เหตุการณ์ต่อเนื่องในฉากโรงเรียน ตัวละครสนทนากันเรื่องแผนการเดินทางและเบาะแสสำคัญของตอนที่ {i:D2} พร้อมรายละเอียดบทสนทนาและอารมณ์ของตัวละครอย่างครบถ้วน [UNIT_MARK_{i:D2}] " +
                    new string('ข', 180)))
                .ToList();
            var unitBounded1 = McpWorkspaceBridge.BuildBoundedAutomaticSummary(unitEntries44);
            var unitBounded2 = McpWorkspaceBridge.BuildBoundedAutomaticSummary(unitEntries44);
            Check(unitBounded1 == unitBounded2, "BuildBoundedAutomaticSummary is not deterministic.");
            Check(unitBounded1.Summary.Length <= McpWorkspaceBridge.PacketSummaryMaxCharacters &&
                  unitBounded1.TotalPages == 44 &&
                  unitBounded1.Truncated &&
                  unitBounded1.OmittedPages > 0 &&
                  unitBounded1.CompactedPages > 0 &&
                  unitBounded1.IncludedPages + unitBounded1.OmittedPages == 44 &&
                  unitBounded1.Summary.Contains("UNIT_MARK_44", StringComparison.Ordinal) &&
                  unitBounded1.Summary.Contains("ละเว้นสรุปเก่า", StringComparison.Ordinal),
                $"BuildBoundedAutomaticSummary failed 44-page unit bound check: len={unitBounded1.Summary.Length}, meta={unitBounded1}");

            // Expand live document to 42 pages and populate chained PageMemory entries for pages 1..41.
            var extraPages = new List<PageDocument>(37);
            for (var p = 6; p <= 42; p++)
            {
                var r = new SourceRegion(Guid.NewGuid(), 20, 20, 140, 80, $"Chapter line {p:D2}") { Kind = TextRegionKind.Balloon };
                extraPages.Add(CreateFixturePageSized($"{p:D2}.png", 200, 200, r));
            }
            window.AddImages(extraPages.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToList());
            Dispatcher.UIThread.RunJobs();
            Check(window.Document.Pages.Length == 42, $"Expected 42 pages for long-chapter MCP test, got {window.Document.Pages.Length}.");

            var expectedFullSummaries = new Dictionary<Guid, string>();
            var storyWithMemories = window.Document.Story;
            var lang = window.McpLanguage;
            var ownerStamp = PageTranslation.Hash(new { storyWithMemories.Notes, storyWithMemories.Glossary, language = lang });
            var chainStamp = ownerStamp;
            var allMemories = new List<PageMemory>(41);

            for (var i = 0; i < 41; i++)
            {
                var curPage = window.Document.Pages[i];
                var srcStamp = PageTranslation.DialogueStamp(curPage);
                var existingMem = storyWithMemories.Memories.FirstOrDefault(m =>
                    m.PageId == curPage.Id &&
                    m.SourceStamp == srcStamp &&
                    m.PrefixStamp == chainStamp &&
                    m.OwnerStamp == ownerStamp);

                PageMemory mem;
                if (existingMem is not null && !string.IsNullOrWhiteSpace(existingMem.Summary))
                {
                    mem = existingMem;
                }
                else
                {
                    var pageNum = i + 1;
                    var fullSummary =
                        $"สรุปเหตุการณ์หน้า {pageNum:D2} [FULL_MEM_MARKER_{pageNum:D2}]: โรบินและกลุ่มเพื่อนสำรวจห้องเก็บของเก่า พบเอกสารลับที่เชื่อมโยงกับคดีในเมือง และวางแผนแยกย้ายกันไปตรวจสอบเบาะแสเพิ่มเติมในฉากถัดไป " +
                        new string('ค', 190);
                    mem = new PageMemory(curPage.Id, srcStamp, chainStamp, ownerStamp, fullSummary, []);
                }

                allMemories.Add(mem);
                expectedFullSummaries[curPage.Id] = mem.Summary;
                chainStamp = PageTranslation.Hash(new { previous = chainStamp, curPage.Id, sourceStamp = srcStamp, memory = mem });
            }

            window.Document.UpdateStory(storyWithMemories with { Memories = [.. allMemories] });
            Dispatcher.UIThread.RunJobs();

            // Page 12 (11 preceding memories): summary must already be bounded <= 2,000 chars and stay inline-sized.
            var page12 = window.Document.Pages[11];
            var (pkt12Err, pkt12Text, pkt12Json) = client.CallTool("get_page_translation_packet", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page12.Id.ToString()
            });
            Check(!pkt12Err && pkt12Json is not null, $"get_page_translation_packet (page 12) failed: {pkt12Text}");
            var summary12 = pkt12Json!["automatic"]!["summary"]!.GetValue<string>();
            var meta12 = pkt12Json["automatic"]!["summaryMeta"]!.AsObject();
            Check(summary12.Length <= McpWorkspaceBridge.PacketSummaryMaxCharacters &&
                  meta12["totalPages"]!.GetValue<int>() == 11 &&
                  meta12["truncated"]!.GetValue<bool>() &&
                  meta12["includedPages"]!.GetValue<int>() + meta12["omittedPages"]!.GetValue<int>() == 11 &&
                  summary12.Contains("FULL_MEM_MARKER_11", StringComparison.Ordinal),
                $"Page 12 bounded automatic.summary check failed: len={summary12.Length}, meta={meta12}");

            // Page 42 (41 preceding memories): summary stays strictly bounded <= 2,000 chars with omission indicator and recent detail.
            var page42 = window.Document.Pages[41];
            var (pkt42Err, pkt42Text, pkt42Json) = client.CallTool("get_page_translation_packet", new JsonObject
            {
                ["documentId"] = docIdStr,
                ["pageId"] = page42.Id.ToString()
            });
            Check(!pkt42Err && pkt42Json is not null, $"get_page_translation_packet (page 42) failed: {pkt42Text}");
            var summary42 = pkt42Json!["automatic"]!["summary"]!.GetValue<string>();
            var meta42 = pkt42Json["automatic"]!["summaryMeta"]!.AsObject();
            Check(summary42.Length <= McpWorkspaceBridge.PacketSummaryMaxCharacters &&
                  meta42["totalPages"]!.GetValue<int>() == 41 &&
                  meta42["truncated"]!.GetValue<bool>() &&
                  meta42["omittedPages"]!.GetValue<int>() > 0 &&
                  meta42["compactedPages"]!.GetValue<int>() > 0 &&
                  meta42["includedPages"]!.GetValue<int>() + meta42["omittedPages"]!.GetValue<int>() == 41 &&
                  summary42.Contains("ละเว้นสรุปเก่า", StringComparison.Ordinal) &&
                  summary42.Contains("FULL_MEM_MARKER_41", StringComparison.Ordinal) &&
                  summary42.Contains("FULL_MEM_MARKER_40", StringComparison.Ordinal) &&
                  !summary42.Contains("FULL_MEM_MARKER_06", StringComparison.Ordinal),
                $"Page 42 bounded automatic.summary check failed: len={summary42.Length}, meta={meta42}");

            // Packet size on page 42 must stay bounded (O(1), not growing linearly vs page 12).
            Check(pkt42Text.Length <= 8000 && Math.Abs(pkt42Text.Length - pkt12Text.Length) <= 1500,
                $"Packet text grew unexpectedly across long chapter: page12={pkt12Text.Length}, page42={pkt42Text.Length}.");

            // Full PageMemory must remain completely preserved in memory, get_story_context, and .moxzk save/reload.
            Check(window.Document.Story.Memories.Length == 41,
                $"Expected 41 full PageMemory records in Document.Story, got {window.Document.Story.Memories.Length}.");
            foreach (var (pid, fullText) in expectedFullSummaries)
            {
                var stored = window.Document.Story.Memories.SingleOrDefault(m => m.PageId == pid);
                Check(stored is not null && string.Equals(stored.Summary, fullText, StringComparison.Ordinal),
                    $"In-memory PageMemory was altered or truncated for page {pid}.");
            }

            var (fullStoryErr, fullStoryText, fullStoryJson) = client.CallTool("get_story_context", new JsonObject { ["documentId"] = docIdStr });
            Check(!fullStoryErr && fullStoryJson is not null &&
                  fullStoryJson["memories"]!.AsArray().Count == 41,
                $"get_story_context did not retain all 41 PageMemory entries: {fullStoryText}");

            var mzkPath = Path.Combine(directory, "long-chapter-memory.mzk");
            UiPump.Wait(window.SaveProjectToAsync(mzkPath));
            UiPump.Wait(window.OpenProjectFromAsync(mzkPath));
            Dispatcher.UIThread.RunJobs();
            Check(window.Document.Story.Memories.Length == 41,
                $"Reloaded .mzk lost PageMemory entries: got {window.Document.Story.Memories.Length}.");
            foreach (var (pid, fullText) in expectedFullSummaries)
            {
                var reloaded = window.Document.Story.Memories.SingleOrDefault(m => m.PageId == pid);
                Check(reloaded is not null && string.Equals(reloaded.Summary, fullText, StringComparison.Ordinal),
                    $"Reloaded .mzk PageMemory was altered or truncated for page {pid}.");
            }

            // 3m. Multi-page MCP batch packet (short IDs + compact mode) & sequential apply_pages_translation + JPEG full-page visual.
            var batchExtra = new[] { 43, 44 }.Select(p =>
            {
                var r = new SourceRegion(Guid.NewGuid(), 20, 20, 140, 80, $"Chapter line {p:D2}") { Kind = TextRegionKind.Balloon };
                return CreateFixturePageSized($"{p:D2}.png", 200, 200, r);
            }).ToList();
            window.AddImages(batchExtra.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToList());
            Dispatcher.UIThread.RunJobs();
            var batchPages = new[] { window.Document.Pages[41], window.Document.Pages[42], window.Document.Pages[43] };
            var (batchFullErr, batchFullText, batchFullJson) = client.CallTool("get_pages_translation_packet", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["pageIds"] = new JsonArray(batchPages.Select(p => (JsonNode)p.Id.ToString()).ToArray()),
                ["compact"] = false
            });
            Check(!batchFullErr && batchFullJson is not null &&
                  batchFullJson["shortFrameIds"]!.GetValue<bool>() &&
                  batchFullJson["thaiGuidance"] is not null &&
                  batchFullJson["owner"] is not null &&
                  batchFullJson["pages"]!.AsArray().Count == 3 &&
                  batchFullJson["pages"]![0]!["frames"]![0]!["id"]!.GetValue<string>() == "f1",
                $"get_pages_translation_packet (full) failed: {batchFullText}");

            var (batchCompactErr, batchCompactText, batchCompactJson) = client.CallTool("get_pages_translation_packet", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["pageIds"] = new JsonArray(batchPages.Select(p => (JsonNode)p.Id.ToString()).ToArray()),
                ["compact"] = true
            });
            Check(!batchCompactErr && batchCompactJson is not null &&
                  batchCompactJson["compact"]!.GetValue<bool>() &&
                  batchCompactJson["thaiGuidance"] is not null &&
                  batchCompactJson["owner"] is null &&
                  batchCompactJson["automatic"]!["neighboringDialogue"] is not null &&
                  batchCompactText.Length < batchFullText.Length,
                $"get_pages_translation_packet (compact) should retain thaiGuidance/neighboringDialogue while omitting owner: full={batchFullText.Length}, compact={batchCompactText.Length}");

            var batchApplyItems = new JsonArray();
            for (var i = 0; i < 3; i++)
            {
                var pNode = batchCompactJson!["pages"]![i]!;
                batchApplyItems.Add(new JsonObject
                {
                    ["pageId"] = pNode["pageId"]!.GetValue<string>(),
                    ["packetStamp"] = pNode["packetStamp"]!.GetValue<string>(),
                    ["sourceStamp"] = pNode["sourceStamp"]!.GetValue<string>(),
                    ["translations"] = new JsonArray(new JsonObject
                    {
                        ["id"] = "f1",
                        ["text"] = $"คำแปลชุดที่ {i + 1}",
                        ["delivery"] = "shout", ["intensity"] = i == 2 ? 9 : 4, ["confidence"] = "high"
                    }),
                    ["memory"] = new JsonObject
                    {
                        ["summary"] = $"สรุปสั้นชุดหน้า {42 + i}",
                        ["terms"] = new JsonArray()
                    }
                });
            }

            var (batchApplyErr, batchApplyText, batchApplyJson) = client.CallTool("apply_pages_translation", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["pages"] = batchApplyItems
            });
            Check(!batchApplyErr && batchApplyJson is not null &&
                  batchApplyJson["appliedCount"]!.GetValue<int>() == 3 &&
                  batchApplyJson["failedCount"]!.GetValue<int>() == 0 &&
                  window.Document.Story.Memories.Length == 44,
                $"apply_pages_translation failed or broke PageMemory chain: {batchApplyText}");
            Check(window.Document.Pages[42].Regions.Single().Speech?.Cue.Delivery == "shout" &&
                window.Document.Pages[43].Regions.Single().Speech == null, "Batch MCP mixed delivery across short IDs.");

            // A packet stamp belongs to the page, not just its text.
            var noStamp = (JsonObject)batchApplyItems[0]!.DeepClone();
            noStamp["documentId"] = window.Document.DocumentId.ToString();
            noStamp.Remove("packetStamp");

            // Per-page Undo works independently for each page applied in the batch.
            window.Document.Undo();
            Check(window.Document.Story.Memories.Length == 43 &&
                  window.Document.Pages[43].Texts.IsEmpty &&
                  window.Document.Pages[42].Texts.Length == 1,
                "apply_pages_translation did not create independent per-page Undo entries.");

            noStamp["pageId"] = batchPages[2].Id.ToString();
            noStamp["sourceStamp"] = batchApplyItems[2]!["sourceStamp"]!.DeepClone();
            Check(client.CallTool("apply_page_translation", noStamp).Item1 && window.Document.Pages[43].Texts.IsEmpty,
                "Short ID applied without a packet stamp.");
            window.Document.Redo();
            Check(window.Document.Pages[43].Texts.Length == 1, "Rejected short ID erased Redo.");

            // Full-page raw get_visual_context defaults to <= 960px JPEG; cropped region stays PNG.
            var (fullJpgErr, fullJpgText, fullJpgJson, fullJpgB64) = client.CallToolWithImage("get_visual_context", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["pageId"] = batchPages[0].Id.ToString()
            });
            Check(!fullJpgErr && fullJpgJson is not null && !string.IsNullOrEmpty(fullJpgB64) &&
                  fullJpgJson["renderedWidth"]!.GetValue<int>() <= McpWorkspaceBridge.DefaultFullPageVisualMaxWidth,
                $"Full-page get_visual_context default sizing check failed: {fullJpgText}");

            AutomaticFinishChecks.CheckSmallUnreadableCleanCandidates();
            CheckMcpLayoutAndClean(artifacts);
            CheckPacketOwnership(window, client);
            var scopeArgs = new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(), ["step"] = "fit",
                ["pageIds"] = new JsonArray(window.Document.Pages[0].Id.ToString()), ["scope"] = "current"
            };
            Check(client.CallTool("run_local_step", scopeArgs.DeepClone().AsObject()).IsError, "Conflicting page scope accepted.");
            scopeArgs.Remove("scope");
            var scoped = client.CallTool("run_local_step", scopeArgs);
            Check(!scoped.IsError && scoped.Json!["pages"]!.AsArray().Count == 1 &&
                  scoped.Json["pages"]![0]!["pageId"]!.GetValue<string>() == window.Document.Pages[0].Id.ToString(),
                  $"Implicit pages scope failed: {scoped.Text}");
            var nullIdsScope = client.CallTool("run_local_step", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(), ["step"] = "fit",
                ["scope"] = "all", ["pageIds"] = null
            });
            Check(!nullIdsScope.IsError, $"Explicit null pageIds with scope=all was rejected: {nullIdsScope.Text}");
            var nullScopeIds = client.CallTool("run_local_step", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(), ["step"] = "fit",
                ["scope"] = null, ["pageIds"] = new JsonArray(window.Document.Pages[0].Id.ToString())
            });
            Check(!nullScopeIds.IsError && nullScopeIds.Json!["pages"]!.AsArray().Count == 1,
                $"Explicit null scope with pageIds was rejected: {nullScopeIds.Text}");
            Check(scoped.Json!["elapsedMs"]?.GetValue<long>() >= 0 &&
                  (scoped.Json["backends"] is null || scoped.Json["backends"]!.GetValueKind() == JsonValueKind.Null),
                $"run_local_step(fit) missing elapsedMs or included unexpected backends: {scoped.Text}");
            var cleanStep = client.CallTool("run_local_step", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["step"] = "clean",
                ["pageIds"] = new JsonArray(window.Document.Pages[2].Id.ToString())
            });
            Check(!cleanStep.IsError && cleanStep.Json!["elapsedMs"]?.GetValue<long>() >= 0 &&
                  cleanStep.Json["backends"] is JsonObject backends &&
                  backends["flatFills"]?.GetValue<long>() >= 0 &&
                  backends["gpuCleans"]?.GetValue<long>() >= 0 &&
                  backends["cpuCleans"]?.GetValue<long>() >= 0 &&
                  backends["gpuFallbacks"]?.GetValue<long>() >= 0,
                $"run_local_step(clean) missing elapsedMs or backends telemetry: {cleanStep.Text}");

            // (a) apply_visual_review: actionable mismatch error with regionId + actualSource (\n visible), CRLF/LF normalization, distinct duplicate/translated errors.
            var multiLineRegion = new SourceRegion(Guid.NewGuid(), 100, 100, 200, 140, "第一行\n第二行") { Kind = TextRegionKind.Balloon };
            var translatedRegion = new SourceRegion(Guid.NewGuid(), 360, 100, 200, 140, "Done", Guid.NewGuid()) { Kind = TextRegionKind.Balloon };
            var ergPage = CreateFixturePage("ergonomics.png", multiLineRegion, translatedRegion);
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(ergPage))]);
            Dispatcher.UIThread.RunJobs();
            var ergPkt = client.CallTool("get_page_translation_packet", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["pageId"] = ergPage.Id.ToString()
            }).Json!;
            JsonObject VisualReviewCall(JsonArray items) => new()
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["pages"] = new JsonArray(new JsonObject
                {
                    ["pageId"] = ergPage.Id.ToString(),
                    ["packetStamp"] = ergPkt["packetStamp"]!.DeepClone(),
                    ["items"] = items
                })
            };
            var mismatchRes = client.CallTool("apply_visual_review", VisualReviewCall(new JsonArray(new JsonObject
            {
                ["regionId"] = multiLineRegion.Id.ToString(),
                ["expectedSource"] = "第一行 第二行",
                ["newSource"] = "แก้ไข"
            })));
            var mismatchErr = mismatchRes.Json!["pages"]![0]!["error"]!.GetValue<string>();
            Check(!mismatchRes.Json["pages"]![0]!["applied"]!.GetValue<bool>() &&
                  mismatchErr.Contains(multiLineRegion.Id.ToString(), StringComparison.Ordinal) &&
                  mismatchErr.Contains(@"""第一行\n第二行""", StringComparison.Ordinal),
                $"apply_visual_review mismatch error missing regionId or escaped actualSource: {mismatchErr}");

            var dupRes = client.CallTool("apply_visual_review", VisualReviewCall(new JsonArray(
                new JsonObject { ["regionId"] = multiLineRegion.Id.ToString(), ["expectedSource"] = "第一行\n第二行", ["newSource"] = "หนึ่ง" },
                new JsonObject { ["regionId"] = multiLineRegion.Id.ToString(), ["expectedSource"] = "第一行\n第二行", ["newSource"] = "สอง" })));
            var dupErr = dupRes.Json!["pages"]![0]!["error"]!.GetValue<string>();
            Check(!dupRes.Json["pages"]![0]!["applied"]!.GetValue<bool>() &&
                  dupErr.Contains(multiLineRegion.Id.ToString(), StringComparison.Ordinal) &&
                  dupErr.Contains("ซ้ำ", StringComparison.Ordinal),
                $"apply_visual_review duplicate error was not distinct: {dupErr}");

            var alreadyTranslatedRes = client.CallTool("apply_visual_review", VisualReviewCall(new JsonArray(new JsonObject
            {
                ["regionId"] = translatedRegion.Id.ToString(),
                ["expectedSource"] = "Done",
                ["newSource"] = "แก้ไขไม่ได้"
            })));
            var translatedErr = alreadyTranslatedRes.Json!["pages"]![0]!["error"]!.GetValue<string>();
            Check(!alreadyTranslatedRes.Json["pages"]![0]!["applied"]!.GetValue<bool>() &&
                  translatedErr.Contains(translatedRegion.Id.ToString(), StringComparison.Ordinal) &&
                  translatedErr.Contains("คำแปลแล้ว", StringComparison.Ordinal),
                $"apply_visual_review already-translated error was not distinct: {translatedErr}");

            var crlfOkRes = client.CallTool("apply_visual_review", VisualReviewCall(new JsonArray(new JsonObject
            {
                ["regionId"] = multiLineRegion.Id.ToString(),
                ["expectedSource"] = "第一行\r\n第二行",
                ["newSource"] = "第一行\nแก้ไขแล้ว"
            })));
            Check(crlfOkRes.Json!["pages"]![0]!["applied"]!.GetValue<bool>() &&
                  window.Document.Pages.Single(p => p.Id == ergPage.Id).Regions.Single(r => r.Id == multiLineRegion.Id).Source == "第一行\nแก้ไขแล้ว",
                $"apply_visual_review did not normalize CRLF/LF expectedSource: {crlfOkRes.Text}");
            window.Document.Undo();

            // (b) SuspiciousSource CJK vertical-ellipsis colon detection without English/numeric false positives.
            foreach (var cjkColon in new[]
            {
                "这样子说不定还挺帅的：",
                "而且他们俩都很明显：说曹操曹操到",
                "没想到你也打着一样的主意啊：？",
                "这样子:"
            })
            {
                var vr = McpWorkspaceBridge.VisualReview(CreateFixturePage("colon.png",
                    new SourceRegion(Guid.NewGuid(), 100, 100, 200, 140, cjkColon) { Kind = TextRegionKind.Balloon }));
                Check(vr?.Length == 1 && JsonSerializer.Serialize(vr[0]).Contains("\"possiblePunctuation\"", StringComparison.Ordinal),
                    $"Expected VisualReview possiblePunctuation for CJK colon '{cjkColon}'.");
            }
            foreach (var safeColon in new[] { "Note: hello", "12:30", "第12:30", "时间：12:30", "https://example.com" })
            {
                var vr = McpWorkspaceBridge.VisualReview(CreateFixturePage("safe.png",
                    new SourceRegion(Guid.NewGuid(), 100, 100, 200, 140, safeColon) { Kind = TextRegionKind.Balloon }));
                Check(vr is null, $"Unexpected VisualReview false positive for safe colon '{safeColon}'.");
            }

            // (c) apply_pages_translation concise JSON shape hints on malformed translations/memory.
            var badTransRes = client.CallTool("apply_pages_translation", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["pages"] = new JsonArray(new JsonObject
                {
                    ["pageId"] = ergPage.Id.ToString(),
                    ["sourceStamp"] = ergPkt["sourceStamp"]!.DeepClone(),
                    ["packetStamp"] = ergPkt["packetStamp"]!.DeepClone(),
                    ["translations"] = new JsonArray(new JsonObject { ["wrong"] = "f1" })
                })
            });
            var badTransErr = badTransRes.Json!["results"]![0]!["error"]!.GetValue<string>();
            Check(badTransRes.Json["failedCount"]!.GetValue<int>() == 1 &&
                  badTransErr.Contains("translations: [{\"id\":\"f1\",\"text\":\"...\"}]", StringComparison.Ordinal),
                $"apply_pages_translation missing translations shape hint: {badTransErr}");

            var badMemRes = client.CallTool("apply_pages_translation", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["pages"] = new JsonArray(new JsonObject
                {
                    ["pageId"] = ergPage.Id.ToString(),
                    ["sourceStamp"] = ergPkt["sourceStamp"]!.DeepClone(),
                    ["packetStamp"] = ergPkt["packetStamp"]!.DeepClone(),
                    ["translations"] = new JsonArray(new JsonObject { ["id"] = "f1", ["text"] = "ทดสอบ" }),
                    ["memory"] = "not-an-object"
                })
            });
            var badMemErr = badMemRes.Json!["results"]![0]!["error"]!.GetValue<string>();
            Check(badMemRes.Json["failedCount"]!.GetValue<int>() == 1 &&
                  badMemErr.Contains("memory: {\"summary\":\"...\",\"terms\":[{\"source\":\"...\",\"translation\":\"...\"}]}", StringComparison.Ordinal),
                $"apply_pages_translation missing memory shape hint: {badMemErr}");

            // (d) adjust_lettering E2E: nudge colliding frames, style/outline defaults, wrap clearing & auto-shrink, Undo/Redo, non-focus-stealing, validation errors.
            var adjLeft = new SourceRegion(Guid.NewGuid(), 100, 100, 100, 180, "住手啊") { Kind = TextRegionKind.Aside };
            var adjRight = new SourceRegion(Guid.NewGuid(), 202, 100, 120, 180, "不知道") { Kind = TextRegionKind.Aside };
            var adjPage = CreateFixturePage("adjust-lettering.png", adjLeft, adjRight);
            var origSelectedId = window.Document.SelectedPageId;
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(adjPage))]);
            window.Document.SelectPage(origSelectedId!.Value);
            Dispatcher.UIThread.RunJobs();
            var adjPkt = client.CallTool("get_pages_translation_packet", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["pageIds"] = new JsonArray(adjPage.Id.ToString())
            }).Json!["pages"]![0]!;
            var adjApply = client.CallTool("apply_pages_translation", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["pages"] = new JsonArray(new JsonObject
                {
                    ["pageId"] = adjPage.Id.ToString(),
                    ["sourceStamp"] = adjPkt["sourceStamp"]!.DeepClone(),
                    ["packetStamp"] = adjPkt["packetStamp"]!.DeepClone(),
                    ["translations"] = new JsonArray(
                        new JsonObject { ["id"] = adjLeft.Id.ToString(), ["text"] = "หยุดนะ!!" },
                        new JsonObject { ["id"] = adjRight.Id.ToString(), ["text"] = "ไม่รู้เรื่อง" })
                })
            });
            Check(!adjApply.IsError && adjApply.Json!["appliedCount"]!.GetValue<int>() == 1,
                $"adjust_lettering setup apply failed: {adjApply.Text}");
            var createdLeft = window.Document.Pages.First(p => p.Id == adjPage.Id).Texts.First(t => ThaiLineBreaking.SameWording(t.Text, "หยุดนะ!!"));
            var createdRight = window.Document.Pages.First(p => p.Id == adjPage.Id).Texts.First(t => ThaiLineBreaking.SameWording(t.Text, "ไม่รู้เรื่อง"));
            Check(createdRight.Text == "ไม่รู้\nเรื่อง" && createdRight.Wrap is null,
                $"Expected direct newline materialization on aside frame: {createdRight}");
            // Attach a legacy Wrap and set outlineWidth=0 on left to verify default white outlineColor and Wrap clearing.
            var preAdjPage = window.Document.Pages.First(p => p.Id == adjPage.Id);
            window.Document.TryApplyLetteringAdjustments(preAdjPage,
                [.. preAdjPage.Texts.Select(t =>
                {
                    if (t.Id != createdLeft.Id) return t;
                    var singleLine = t with { Text = "หยุดนะ!!", OutlineWidth = 0, OutlineColor = 0xFF000000 };
                    return singleLine with { Wrap = BalloonWrap.Create(singleLine, [2]) };
                })]);

            // Validation errors: mixing dx+x, empty adjustment item, invalid outlineColor.
            var mixErr = client.CallTool("adjust_lettering", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["pages"] = new JsonArray(new JsonObject
                {
                    ["pageId"] = adjPage.Id.ToString(),
                    ["items"] = new JsonArray(new JsonObject { ["textId"] = createdLeft.Id.ToString(), ["dx"] = -4, ["x"] = 90 })
                })
            });
            Check(mixErr.Json!["pages"]![0]!["applied"]!.GetValue<bool>() == false &&
                  mixErr.Json["pages"]![0]!["error"]!.GetValue<string>().Contains("dx", StringComparison.Ordinal),
                $"Expected error when mixing dx and x: {mixErr.Text}");
            var emptyErr = client.CallTool("adjust_lettering", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["pages"] = new JsonArray(new JsonObject
                {
                    ["pageId"] = adjPage.Id.ToString(),
                    ["items"] = new JsonArray(new JsonObject { ["textId"] = createdLeft.Id.ToString() })
                })
            });
            Check(emptyErr.Json!["pages"]![0]!["applied"]!.GetValue<bool>() == false,
                $"Expected error for empty adjust item: {emptyErr.Text}");
            var colorErr = client.CallTool("adjust_lettering", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["pages"] = new JsonArray(new JsonObject
                {
                    ["pageId"] = adjPage.Id.ToString(),
                    ["items"] = new JsonArray(new JsonObject { ["textId"] = createdLeft.Id.ToString(), ["outlineColor"] = "not-a-color" })
                })
            });
            Check(colorErr.Json!["pages"]![0]!["applied"]!.GetValue<bool>() == false,
                $"Expected error for invalid outlineColor: {colorErr.Text}");

            // Valid adjustment: nudge left frame, add outline (defaults to white), bold, tighten/expand text (clears Wrap & auto-shrinks if needed), style right frame via regionId.
            var adjRes = client.CallTool("adjust_lettering", new JsonObject
            {
                ["documentId"] = window.Document.DocumentId.ToString(),
                ["pages"] = new JsonArray(new JsonObject
                {
                    ["pageId"] = adjPage.Id.ToString(),
                    ["items"] = new JsonArray(
                        new JsonObject
                        {
                            ["textId"] = createdLeft.Id.ToString(),
                            ["dx"] = -20,
                            ["text"] = "หยุดเดี๋ยวนี้เลยนะพวกนายทั้งคู่",
                            ["outlineWidth"] = 4,
                            ["bold"] = true
                        },
                        new JsonObject
                        {
                            ["regionId"] = adjRight.Id.ToString(),
                            ["dx"] = 20,
                            ["fontSize"] = 30,
                            ["outlineWidth"] = 3,
                            ["outlineColor"] = "#112233"
                        })
                })
            });
            Check(!adjRes.IsError && adjRes.Json!["pages"]![0]!["applied"]!.GetValue<bool>() &&
                  adjRes.Json["pages"]![0]!["adjustedCount"]!.GetValue<int>() == 2 &&
                  adjRes.Json["pages"]![0]!["collidingFrames"]!.AsArray().Count == 0,
                $"adjust_lettering valid call failed: {adjRes.Text}");
            Check(window.Document.SelectedPageId == origSelectedId, "adjust_lettering must not switch selected page.");
            var afterAdjPage = window.Document.Pages.First(p => p.Id == adjPage.Id);
            var afterLeft = afterAdjPage.Texts.First(t => t.Id == createdLeft.Id);
            var afterRight = afterAdjPage.Texts.First(t => t.Id == createdRight.Id);
            Check(Math.Abs(afterLeft.X - (createdLeft.X - 20)) < 0.01 &&
                  afterLeft.OutlineWidth == 4 && afterLeft.OutlineColor == 0xFFFFFFFF &&
                  afterLeft.Bold && afterLeft.Wrap is null &&
                  afterLeft.Text.Contains('\n') &&
                  ThaiLineBreaking.SameWording(afterLeft.Text, "หยุดเดี๋ยวนี้เลยนะพวกนายทั้งคู่") &&
                  !TextFitting.Overflows(afterLeft),
                $"adjust_lettering left frame mismatch: {afterLeft}");
            Check(Math.Abs(afterRight.X - (createdRight.X + 20)) < 0.01 &&
                  afterRight.FontSize == 30 && afterRight.OutlineWidth == 3 &&
                  afterRight.OutlineColor == 0xFF112233,
                $"adjust_lettering right frame mismatch: {afterRight}");
            // 1 atomic Undo reverts both adjustments on the page.
            window.Document.Undo();
            var undoneAdjPage = window.Document.Pages.First(p => p.Id == adjPage.Id);
            Check(undoneAdjPage.Texts.First(t => t.Id == createdLeft.Id).Text == "หยุดนะ!!" &&
                  undoneAdjPage.Texts.First(t => t.Id == createdRight.Id).FontSize == createdRight.FontSize,
                "adjust_lettering must be 1 atomic Undo step per page.");
            window.Document.Redo();
            Check(window.Document.Pages.First(p => p.Id == adjPage.Id).Texts.First(t => t.Id == createdLeft.Id).OutlineWidth == 4,
                "adjust_lettering Redo failed.");

            foreach (var replacement in new[] { "ขอเวลา\nอีก3 วัน", "ขอเวลาอีก 3 วัน" })
            {
                var current = window.Document.Pages.First(p => p.Id == adjPage.Id);
                var result = client.CallTool("apply_page_translation", new JsonObject
                {
                    ["documentId"] = window.Document.DocumentId.ToString(),
                    ["pageId"] = adjPage.Id.ToString(),
                    ["sourceStamp"] = PageTranslation.SourceStamp(current),
                    ["replaceExisting"] = true,
                    ["translations"] = new JsonArray(new JsonObject { ["id"] = adjRight.Id.ToString(), ["text"] = replacement })
                });
                var replaced = window.Document.Pages.First(p => p.Id == adjPage.Id).Texts.First(t => t.Id == createdRight.Id);
                Check(!result.IsError && ThaiLineBreaking.Unwrap(replaced.Text) == ThaiLineBreaking.Unwrap(replacement) &&
                    (!replacement.Contains('\n') || replaced.Text == replacement),
                    $"MCP ignored a spacing correction or explicit newline: {replaced.Text} ({result.Text}).");
            }

            Console.WriteLine("PASS: MCP AppPreferences, 4-state dual-system prerequisites, Antigravity config merge, live-in-use Moxzk.Mcp.exe side-step replacement & rollback/cleanup, Named Pipe + Moxzk.Mcp stdio JSON-RPC E2E, RTL reading order, blank Balloon flagging, calibrated sizing/smallFontFrames, includeOverlay rendering, bounded neighboringDialogue, bounded automatic.summary (11+ and 40+ pages) with full .mzk/.moxzk PageMemory preservation, multi-page batch packets (compact + short IDs + sequential apply_pages_translation + per-page Undo), JPEG full-page visual default, undoable delete_region, and non-focus-stealing background apply.");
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

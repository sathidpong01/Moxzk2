using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Moxzk.Desktop.Persistence;

namespace Moxzk.Desktop.Mcp;

internal static class AssistantCliSetup
{
    public const string InstallCommand = "irm https://antigravity.google/cli/install.ps1 | iex";
    public const string SkillResourceName = "Moxzk.Desktop.Mcp.moxzk-translator.SKILL.md";

    private const string MoxzkAllowRule = "mcp(moxzk/*)";
    private const string WildcardMcpRule = "mcp(*)";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string WorkspaceDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Moxzk",
        "assistant-workspace");

    public static string SkillFilePath => Path.Combine(
        WorkspaceDirectory,
        ".agents",
        "skills",
        "moxzk-translator",
        "SKILL.md");

    public static string CliSettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".gemini",
        "antigravity-cli",
        "settings.json");

    public static string? LocateCliExecutable(
        string? pathEnvOverride = null,
        string? localAppDataOverride = null,
        string? userProfileOverride = null)
    {
        var localAppData = localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var localCandidate = Path.Combine(localAppData, "agy", "bin", "agy.exe");
            if (File.Exists(localCandidate))
                return Path.GetFullPath(localCandidate);
        }

        var pathEnv = pathEnvOverride ?? Environment.GetEnvironmentVariable("PATH");
        var fromPath = FindInPath(pathEnv, "agy.exe", "agy.cmd");
        if (fromPath is not null)
            return fromPath;

        var userProfile = userProfileOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            var userLocalCandidate = Path.Combine(userProfile, ".local", "bin", "agy.exe");
            if (File.Exists(userLocalCandidate))
                return Path.GetFullPath(userLocalCandidate);
        }

        return null;
    }

    public static string? LocateWindowsTerminal(
        string? pathEnvOverride = null,
        string? localAppDataOverride = null)
    {
        var pathEnv = pathEnvOverride ?? Environment.GetEnvironmentVariable("PATH");
        var fromPath = FindInPath(pathEnv, "wt.exe");
        if (fromPath is not null)
            return fromPath;

        var localAppData = localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            var windowsAppsCandidate = Path.Combine(localAppData, "Microsoft", "WindowsApps", "wt.exe");
            if (File.Exists(windowsAppsCandidate))
                return Path.GetFullPath(windowsAppsCandidate);
        }

        return null;
    }

    internal static (bool Success, string Message) DeploySkill(string workspaceDir)
    {
        if (string.IsNullOrWhiteSpace(workspaceDir))
            return (false, "ไม่พบโฟลเดอร์งานสำหรับคู่มือแปลภาษาไทย");

        try
        {
            using var resourceStream = typeof(AssistantCliSetup).Assembly.GetManifestResourceStream(SkillResourceName);
            if (resourceStream is null)
                return (false, "ไม่พบคู่มือแปลภาษาไทยที่ฝังอยู่ในโปรแกรม");

            string skillText;
            using (var reader = new StreamReader(resourceStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                skillText = reader.ReadToEnd();
            }

            var expectedBytes = Utf8NoBom.GetBytes(skillText);
            var targetPath = Path.Combine(workspaceDir, ".agents", "skills", "moxzk-translator", "SKILL.md");
            var targetDir = Path.GetDirectoryName(targetPath)!;
            Directory.CreateDirectory(targetDir);

            if (File.Exists(targetPath))
            {
                try
                {
                    var existingBytes = File.ReadAllBytes(targetPath);
                    if (existingBytes.AsSpan().SequenceEqual(expectedBytes))
                        return (true, "");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }

            var tempPath = Path.Combine(targetDir, $".SKILL.md.{Guid.NewGuid():N}.tmp");
            try
            {
                using (var fs = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(expectedBytes, 0, expectedBytes.Length);
                    fs.Flush(flushToDisk: true);
                }

                File.Move(tempPath, targetPath, overwrite: true);
                return (true, "");
            }
            finally
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, $"เตรียมคู่มือแปลภาษาไทยไม่สำเร็จ: {ex.Message}");
        }
    }

    internal static async Task<(bool Success, string Message)> UpdateCliSettingsAsync(
        string settingsPath,
        string workspaceDir,
        CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(settingsPath))
            return (false, "ไม่พบเส้นทางไฟล์ตั้งค่าของโปรแกรมผู้ช่วย");

        try
        {
            var normalizedWorkspace = NormalizeWorkspacePath(workspaceDir);
            var fileExisted = File.Exists(settingsPath);
            JsonObject root;

            if (fileExisted)
            {
                var existingText = await File.ReadAllTextAsync(settingsPath, Encoding.UTF8, token).ConfigureAwait(false);
                if (string.IsNullOrWhiteSpace(existingText))
                {
                    root = new JsonObject();
                }
                else
                {
                    JsonNode? parsed;
                    try
                    {
                        parsed = JsonNode.Parse(existingText, documentOptions: new JsonDocumentOptions
                        {
                            CommentHandling = JsonCommentHandling.Skip,
                            AllowTrailingCommas = true
                        });
                    }
                    catch (JsonException)
                    {
                        return (false, "ไฟล์ตั้งค่าของโปรแกรมผู้ช่วย (settings.json) อ่านไม่ได้ จึงไม่ได้แก้ไขไฟล์เดิม · ยังเปิดใช้งานและกดอนุญาตในหน้าต่างผู้ช่วยเองได้");
                    }

                    if (parsed is not JsonObject obj)
                        return (false, "โครงสร้างไฟล์ตั้งค่าของโปรแกรมผู้ช่วย (settings.json) ไม่ใช่รูปแบบที่รองรับ จึงไม่ได้แก้ไขไฟล์เดิม · ยังเปิดใช้งานและกดอนุญาตในหน้าต่างผู้ช่วยเองได้");

                    root = obj;
                }
            }
            else
            {
                root = new JsonObject();
            }

            var changed = !fileExisted;

            JsonObject permissions;
            if (root["permissions"] is JsonObject existingPermissions)
            {
                permissions = existingPermissions;
            }
            else if (root["permissions"] is null)
            {
                permissions = new JsonObject();
                root["permissions"] = permissions;
                changed = true;
            }
            else
            {
                return (false, "ส่วนตั้งค่าสิทธิ์ (permissions) ใน settings.json ไม่ใช่รูปแบบที่รองรับ จึงไม่ได้แก้ไขไฟล์เดิม");
            }

            var hasConflict = ContainsMoxzkConflict(permissions["deny"]) || ContainsMoxzkConflict(permissions["ask"]);
            if (!hasConflict)
            {
                JsonArray allow;
                if (permissions["allow"] is JsonArray existingAllow)
                {
                    allow = existingAllow;
                }
                else if (permissions["allow"] is null)
                {
                    allow = new JsonArray();
                    permissions["allow"] = allow;
                    changed = true;
                }
                else
                {
                    return (false, "ส่วนตั้งค่า permissions.allow ใน settings.json ไม่ใช่รายการ จึงไม่ได้แก้ไขไฟล์เดิม");
                }

                if (!ContainsRule(allow, MoxzkAllowRule))
                {
                    allow.Add(MoxzkAllowRule);
                    changed = true;
                }
            }

            if (!string.IsNullOrWhiteSpace(normalizedWorkspace))
            {
                JsonArray trusted;
                if (root["trustedWorkspaces"] is JsonArray existingTrusted)
                {
                    trusted = existingTrusted;
                }
                else if (root["trustedWorkspaces"] is null)
                {
                    trusted = new JsonArray();
                    root["trustedWorkspaces"] = trusted;
                    changed = true;
                }
                else
                {
                    return (false, "ส่วนรายการโฟลเดอร์ที่เชื่อถือ (trustedWorkspaces) ใน settings.json ไม่ใช่รายการ จึงไม่ได้แก้ไขไฟล์เดิม");
                }

                if (!ContainsWorkspace(trusted, normalizedWorkspace))
                {
                    trusted.Add(normalizedWorkspace);
                    changed = true;
                }
            }

            if (changed)
            {
                var dir = Path.GetDirectoryName(settingsPath);
                if (!string.IsNullOrWhiteSpace(dir))
                    Directory.CreateDirectory(dir);

                var updatedBytes = Utf8NoBom.GetBytes(root.ToJsonString(IndentedJson) + Environment.NewLine);
                await AtomicFile.WriteAsync(
                    settingsPath,
                    (stream, ct) => stream.WriteAsync(updatedBytes, ct).AsTask(),
                    token).ConfigureAwait(false);
            }

            return (true, "");
        }
        catch (OperationCanceledException)
        {
            return (false, "ยกเลิกการอัปเดตการตั้งค่าโปรแกรมผู้ช่วยแล้ว");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, $"ไม่สามารถบันทึกการตั้งค่าโปรแกรมผู้ช่วย (settings.json): {ex.Message}");
        }
    }

    public static async Task<(bool Success, string Message, string? Warning)> PrepareEnvironmentAsync(
        CancellationToken token = default)
    {
        var mcpResult = await McpAntigravitySetup.InstallAsync(token).ConfigureAwait(false);
        if (!mcpResult.Success)
            return (false, mcpResult.Message, null);

        var skillResult = await Task.Run(() => DeploySkill(WorkspaceDirectory), token).ConfigureAwait(false);
        if (!skillResult.Success)
            return (false, skillResult.Message, null);

        var cliSettingsResult = await UpdateCliSettingsAsync(CliSettingsPath, WorkspaceDirectory, token).ConfigureAwait(false);
        if (!cliSettingsResult.Success)
        {
            return (true, "เตรียมตัวเชื่อมและคู่มือแปลเรียบร้อยแล้ว", cliSettingsResult.Message);
        }

        return (true, "เตรียมตัวเชื่อม คู่มือแปล และสิทธิ์ผู้ช่วยเรียบร้อยแล้ว", null);
    }

    private static string? FindInPath(string? pathEnv, params string[] fileNames)
    {
        if (string.IsNullOrWhiteSpace(pathEnv))
            return null;

        foreach (var rawEntry in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var entry = rawEntry.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(entry))
                continue;

            foreach (var fileName in fileNames)
            {
                try
                {
                    var candidate = Path.Combine(entry, fileName);
                    if (File.Exists(candidate))
                        return Path.GetFullPath(candidate);
                }
                catch (ArgumentException) { }
            }
        }

        return null;
    }

    private static bool ContainsMoxzkConflict(JsonNode? node)
    {
        if (node is not JsonArray arr)
            return false;

        foreach (var item in arr)
        {
            if (item is JsonValue val && val.TryGetValue<string>(out var text))
            {
                var trimmed = text.Trim();
                if (string.Equals(trimmed, MoxzkAllowRule, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(trimmed, WildcardMcpRule, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool ContainsRule(JsonArray array, string rule)
    {
        foreach (var item in array)
        {
            if (item is JsonValue val && val.TryGetValue<string>(out var text) &&
                string.Equals(text.Trim(), rule, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ContainsWorkspace(JsonArray array, string normalizedTarget)
    {
        foreach (var item in array)
        {
            if (item is JsonValue val && val.TryGetValue<string>(out var text))
            {
                var existing = NormalizeWorkspacePath(text);
                if (string.Equals(existing, normalizedTarget, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    private static string NormalizeWorkspacePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";

        try
        {
            var full = Path.GetFullPath(path.Trim());
            var root = Path.GetPathRoot(full);
            if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }
}

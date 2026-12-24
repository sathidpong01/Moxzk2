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
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string WorkspaceDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moxzk", "assistant-workspace");
    public static string SkillFilePath => Path.Combine(WorkspaceDirectory, ".agents", "skills", "moxzk-translator", "SKILL.md");
    public static string CliSettingsPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "antigravity-cli", "settings.json");

    public static string? LocateCliExecutable(string? pathEnvOverride = null, string? localAppDataOverride = null, string? userProfileOverride = null)
    {
        var local = localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local) && Path.Combine(local, "agy", "bin", "agy.exe") is var c1 && File.Exists(c1)) return Path.GetFullPath(c1);
        if (FindInPath(pathEnvOverride ?? Environment.GetEnvironmentVariable("PATH"), "agy.exe", "agy.cmd") is { } fromPath) return fromPath;
        var profile = userProfileOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return !string.IsNullOrWhiteSpace(profile) && Path.Combine(profile, ".local", "bin", "agy.exe") is var c2 && File.Exists(c2) ? Path.GetFullPath(c2) : null;
    }

    public static string? LocateWindowsTerminal(string? pathEnvOverride = null, string? localAppDataOverride = null)
    {
        if (FindInPath(pathEnvOverride ?? Environment.GetEnvironmentVariable("PATH"), "wt.exe") is { } fromPath) return fromPath;
        var local = localAppDataOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return !string.IsNullOrWhiteSpace(local) && Path.Combine(local, "Microsoft", "WindowsApps", "wt.exe") is var c && File.Exists(c) ? Path.GetFullPath(c) : null;
    }

    internal static (bool Success, string Message) DeploySkill(string workspaceDir)
    {
        if (string.IsNullOrWhiteSpace(workspaceDir)) return (false, "ไม่พบโฟลเดอร์งานสำหรับคู่มือแปลภาษาไทย");
        try
        {
            using var resource = typeof(AssistantCliSetup).Assembly.GetManifestResourceStream(SkillResourceName);
            if (resource is null) return (false, "ไม่พบคู่มือแปลภาษาไทยที่ฝังอยู่ในโปรแกรม");
            using var reader = new StreamReader(resource, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var expected = Utf8NoBom.GetBytes(reader.ReadToEnd());
            var target = Path.Combine(workspaceDir, ".agents", "skills", "moxzk-translator", "SKILL.md");
            var dir = Path.GetDirectoryName(target)!;
            Directory.CreateDirectory(dir);
            try { if (File.Exists(target) && File.ReadAllBytes(target).AsSpan().SequenceEqual(expected)) return (true, ""); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            var temp = Path.Combine(dir, $".SKILL.md.{Guid.NewGuid():N}.tmp");
            try
            {
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { fs.Write(expected); fs.Flush(true); }
                File.Move(temp, target, overwrite: true);
                return (true, "");
            }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (false, $"เตรียมคู่มือแปลภาษาไทยไม่สำเร็จ: {ex.Message}"); }
    }

    internal static async Task<(bool Success, string Message)> UpdateCliSettingsAsync(string settingsPath, string workspaceDir, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(settingsPath)) return (false, "ไม่พบเส้นทางไฟล์ตั้งค่าของโปรแกรมผู้ช่วย");
        try
        {
            var normalized = NormalizeWorkspacePath(workspaceDir);
            var existed = File.Exists(settingsPath);
            var root = new JsonObject();
            if (existed)
            {
                var text = await File.ReadAllTextAsync(settingsPath, Encoding.UTF8, token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    try
                    {
                        if (JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) is not JsonObject obj)
                            return (false, "โครงสร้างไฟล์ตั้งค่าของโปรแกรมผู้ช่วย (settings.json) ไม่ใช่รูปแบบที่รองรับ จึงไม่ได้แก้ไขไฟล์เดิม · ยังเปิดใช้งานและกดอนุญาตในหน้าต่างผู้ช่วยเองได้");
                        root = obj;
                    }
                    catch (JsonException) { return (false, "ไฟล์ตั้งค่าของโปรแกรมผู้ช่วย (settings.json) อ่านไม่ได้ จึงไม่ได้แก้ไขไฟล์เดิม · ยังเปิดใช้งานและกดอนุญาตในหน้าต่างผู้ช่วยเองได้"); }
                }
            }
            var changed = !existed;
            if (!TryEnsureChild(root, "permissions", static () => new JsonObject(), ref changed, out var perms))
                return (false, "ส่วนตั้งค่าสิทธิ์ (permissions) ใน settings.json ไม่ใช่รูปแบบที่รองรับ จึงไม่ได้แก้ไขไฟล์เดิม");
            if (!ArrayMatches(perms["deny"], IsConflict) && !ArrayMatches(perms["ask"], IsConflict))
            {
                if (!TryEnsureChild(perms, "allow", static () => new JsonArray(), ref changed, out var allow))
                    return (false, "ส่วนตั้งค่า permissions.allow ใน settings.json ไม่ใช่รายการ จึงไม่ได้แก้ไขไฟล์เดิม");
                if (!ArrayMatches(allow, t => string.Equals(t, MoxzkAllowRule, StringComparison.OrdinalIgnoreCase))) { allow.Add(MoxzkAllowRule); changed = true; }
            }
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                if (!TryEnsureChild(root, "trustedWorkspaces", static () => new JsonArray(), ref changed, out var trusted))
                    return (false, "ส่วนรายการโฟลเดอร์ที่เชื่อถือ (trustedWorkspaces) ใน settings.json ไม่ใช่รายการ จึงไม่ได้แก้ไขไฟล์เดิม");
                if (!ArrayMatches(trusted, t => string.Equals(NormalizeWorkspacePath(t), normalized, StringComparison.OrdinalIgnoreCase))) { trusted.Add(normalized); changed = true; }
            }
            if (changed)
            {
                if (Path.GetDirectoryName(settingsPath) is { Length: > 0 } dir) Directory.CreateDirectory(dir);
                var bytes = Utf8NoBom.GetBytes(root.ToJsonString(IndentedJson) + Environment.NewLine);
                await AtomicFile.WriteAsync(settingsPath, (s, ct) => s.WriteAsync(bytes, ct).AsTask(), token).ConfigureAwait(false);
            }
            return (true, "");
        }
        catch (OperationCanceledException) { return (false, "ยกเลิกการอัปเดตการตั้งค่าโปรแกรมผู้ช่วยแล้ว"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (false, $"ไม่สามารถบันทึกการตั้งค่าโปรแกรมผู้ช่วย (settings.json): {ex.Message}"); }
    }

    public static async Task<(bool Success, string Message, string? Warning)> PrepareEnvironmentAsync(CancellationToken token = default)
    {
        var mcp = await McpAntigravitySetup.InstallAsync(token).ConfigureAwait(false);
        if (!mcp.Success) return (false, mcp.Message, null);
        var skill = await Task.Run(() => DeploySkill(WorkspaceDirectory), token).ConfigureAwait(false);
        if (!skill.Success) return (false, skill.Message, null);
        var cli = await UpdateCliSettingsAsync(CliSettingsPath, WorkspaceDirectory, token).ConfigureAwait(false);
        return cli.Success
            ? (true, "เตรียมตัวเชื่อม คู่มือแปล และสิทธิ์ผู้ช่วยเรียบร้อยแล้ว", null)
            : (true, "เตรียมตัวเชื่อมและคู่มือแปลเรียบร้อยแล้ว", cli.Message);
    }

    private static bool TryEnsureChild<T>(JsonObject parent, string key, Func<T> factory, ref bool changed, out T result) where T : JsonNode
    {
        if (parent[key] is T existing) { result = existing; return true; }
        if (parent[key] is not null) { result = null!; return false; }
        parent[key] = result = factory(); changed = true; return true;
    }

    private static bool IsConflict(string text) =>
        string.Equals(text, MoxzkAllowRule, StringComparison.OrdinalIgnoreCase) || string.Equals(text, WildcardMcpRule, StringComparison.OrdinalIgnoreCase);

    private static bool ArrayMatches(JsonNode? node, Func<string, bool> predicate) =>
        node is JsonArray arr && arr.Any(item => item is JsonValue v && v.TryGetValue<string>(out var t) && predicate(t.Trim()));

    private static string? FindInPath(string? pathEnv, params string[] fileNames)
    {
        if (string.IsNullOrWhiteSpace(pathEnv)) return null;
        foreach (var raw in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var entry = raw.Trim().Trim('"');
            if (entry.Length == 0) continue;
            foreach (var name in fileNames)
                try { var c = Path.Combine(entry, name); if (File.Exists(c)) return Path.GetFullPath(c); }
                catch (ArgumentException) { }
        }
        return null;
    }

    private static string NormalizeWorkspacePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        try
        {
            var full = Path.GetFullPath(path.Trim());
            return string.Equals(full, Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase)
                ? full : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return path.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar); }
    }
}

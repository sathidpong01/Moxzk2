using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Moxzk.Desktop.Persistence;

namespace Moxzk.Desktop.Mcp;

internal static class McpAntigravitySetup
{
    public const string ServerKey = "moxzk";
    public const int DefaultTimeoutSeconds = 600;
    private const string RetiredSuffix = ".old";
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly string[] CompanionFiles = ["Moxzk.Mcp.dll", "Moxzk.Mcp.deps.json", "Moxzk.Mcp.runtimeconfig.json", "Moxzk.Mcp.pdb"];

    public static string StableInstallDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moxzk", "mcp");
    public static string StableExecutablePath => Path.Combine(StableInstallDirectory, "Moxzk.Mcp.exe");
    public static string AntigravityConfigPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "config", "mcp_config.json");

    public static string GetConfigJson(string? executablePath = null) => new JsonObject
    {
        ["mcpServers"] = new JsonObject
        {
            [ServerKey] = new JsonObject
            {
                ["command"] = string.IsNullOrWhiteSpace(executablePath) ? StableExecutablePath : executablePath,
                ["args"] = new JsonArray(),
                ["timeoutSeconds"] = DefaultTimeoutSeconds
            }
        }
    }.ToJsonString(IndentedJson);

    public static async Task<(bool Success, string Message)> InstallAsync(CancellationToken token = default)
    {
        try
        {
            var stage = await Task.Run(() => StageExecutable(token), token).ConfigureAwait(false);
            return stage.Success ? await UpdateAntigravityConfigAsync(AntigravityConfigPath, StableExecutablePath, token).ConfigureAwait(false) : stage;
        }
        catch (OperationCanceledException) { return (false, "ยกเลิกการติดตั้ง Moxzk MCP แล้ว"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return (false, $"ติดตั้ง Moxzk MCP ไม่สำเร็จ: {ex.Message}"); }
    }

    private static (bool Success, string Message) StageExecutable(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var sourceExe = LocateSourceExecutable();
        if (sourceExe is null)
        {
            CleanupRetiredFiles(StableInstallDirectory);
            return File.Exists(StableExecutablePath)
                ? (true, "")
                : (false, "ไม่พบไฟล์ Moxzk.Mcp.exe ในโฟลเดอร์โปรแกรม · กรุณาบิลด์โปรเจกต์ใหม่ก่อนติดตั้ง");
        }
        return StageExecutable(sourceExe, StableInstallDirectory, token);
    }

    internal static (bool Success, string Message) StageExecutable(string sourceExe, string destDir, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(destDir);
        CleanupRetiredFiles(destDir);
        var sourceDir = Path.GetDirectoryName(sourceExe)!;
        var main = CopyFileIfChanged(sourceExe, Path.Combine(destDir, "Moxzk.Mcp.exe"), token);
        if (!main.Success) return main;
        foreach (var companion in CompanionFiles)
        {
            token.ThrowIfCancellationRequested();
            var src = Path.Combine(sourceDir, companion);
            var dst = Path.Combine(destDir, companion);
            if (File.Exists(src)) { var r = CopyFileIfChanged(src, dst, token); if (!r.Success) return r; }
            else if (File.Exists(dst)) RetireFileBestEffort(dst);
        }
        return (true, "");
    }

    internal static (bool Success, string Message) CopyFileIfChanged(string sourcePath, string destPath, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (File.Exists(destPath) && FilesAreIdentical(sourcePath, destPath)) return (true, "");
        var destDir = Path.GetDirectoryName(destPath)!;
        Directory.CreateDirectory(destDir);
        var fileName = Path.GetFileName(destPath);
        var tempPath = Path.Combine(destDir, $".{fileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.Copy(sourcePath, tempPath, overwrite: true);
            try { File.Move(tempPath, destPath, overwrite: true); return (true, ""); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(destPath)) { return SideStepReplace(tempPath, destPath); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(destPath)) { return (false, BusyMessage(ex, fileName)); }
        finally { TryDeleteQuietly(tempPath); }
    }

    internal static (bool Success, string Message) SideStepReplace(string tempPath, string destPath, Action<string, string>? moveNewIntoPlace = null)
    {
        var fileName = Path.GetFileName(destPath);
        var retiredPath = BuildRetiredPath(destPath);
        try { File.Move(destPath, retiredPath, overwrite: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (false, BusyMessage(ex, fileName)); }
        var moved = false;
        try
        {
            if (moveNewIntoPlace is not null) moveNewIntoPlace(tempPath, destPath);
            else File.Move(tempPath, destPath, overwrite: false);
            moved = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryRestoreRetiredFile(retiredPath, destPath);
            return (false, BusyMessage(ex, fileName));
        }
        finally { if (!moved) TryRestoreRetiredFile(retiredPath, destPath); }
        TryDeleteQuietly(retiredPath);
        return (true, "");
    }

    internal static void CleanupRetiredFiles(string destDir)
    {
        if (string.IsNullOrWhiteSpace(destDir) || !Directory.Exists(destDir)) return;
        IEnumerable<string> candidates;
        try { candidates = Directory.EnumerateFiles(destDir, $".*{RetiredSuffix}", SearchOption.TopDirectoryOnly); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        foreach (var path in candidates)
            if (IsRetiredFileName(Path.GetFileName(path))) TryDeleteQuietly(path);
    }

    internal static bool IsRetiredFileName(string fileName)
    {
        if (string.IsNullOrEmpty(fileName) || !fileName.StartsWith('.') || !fileName.EndsWith(RetiredSuffix, StringComparison.OrdinalIgnoreCase)) return false;
        var span = fileName.AsSpan(1, fileName.Length - 1 - RetiredSuffix.Length);
        var lastDot = span.LastIndexOf('.');
        return lastDot > 0 && span[(lastDot + 1)..] is { Length: 32 } guid && Guid.TryParseExact(guid, "N", out _);
    }

    private static string BusyMessage(Exception ex, string fileName) => ex is IOException
        ? $"ไฟล์ {fileName} กำลังถูกใช้งานอยู่ · ปิดเซิร์ฟเวอร์ MCP ใน Antigravity แล้วลองอีกครั้ง"
        : $"ไม่สามารถแทนที่ไฟล์ {fileName} ได้ · ปิดเซิร์ฟเวอร์ MCP ใน Antigravity แล้วลองอีกครั้ง";

    private static string BuildRetiredPath(string destPath) =>
        Path.Combine(Path.GetDirectoryName(destPath)!, $".{Path.GetFileName(destPath)}.{Guid.NewGuid():N}{RetiredSuffix}");

    private static void RetireFileBestEffort(string path)
    {
        if (!File.Exists(path)) return;
        try { File.Delete(path); return; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        var retired = BuildRetiredPath(path);
        try { File.Move(path, retired, overwrite: false); TryDeleteQuietly(retired); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryRestoreRetiredFile(string retiredPath, string destPath)
    {
        try { if (File.Exists(retiredPath) && !File.Exists(destPath)) File.Move(retiredPath, destPath, overwrite: false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDeleteQuietly(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool FilesAreIdentical(string pathA, string pathB)
    {
        try
        {
            if (new FileInfo(pathA).Length != new FileInfo(pathB).Length) return false;
            using var a = new FileStream(pathA, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var b = new FileStream(pathB, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return SHA256.HashData(a).SequenceEqual(SHA256.HashData(b));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string? LocateSourceExecutable()
    {
        var baseDir = AppContext.BaseDirectory;
        var direct = Path.Combine(baseDir, "Moxzk.Mcp.exe");
        if (File.Exists(direct)) return direct;
        var current = new DirectoryInfo(baseDir);
        for (var i = 0; i < 6 && current is not null; i++, current = current.Parent)
        {
            if (!string.Equals(current.Name, "Moxzk.Desktop", StringComparison.OrdinalIgnoreCase)) continue;
            var mcpDir = Path.Combine(current.Parent?.FullName ?? "", "Moxzk.Mcp", "bin");
            if (!Directory.Exists(mcpDir)) break;
            var candidate = Directory.EnumerateFiles(mcpDir, "Moxzk.Mcp.exe", SearchOption.AllDirectories).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (candidate is not null) return candidate;
        }
        return null;
    }

    internal static async Task<(bool Success, string Message)> UpdateAntigravityConfigAsync(string configPath, string executablePath, CancellationToken token = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);
        var root = new JsonObject();
        if (File.Exists(configPath))
        {
            var text = await File.ReadAllTextAsync(configPath, Encoding.UTF8, token).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    if (JsonNode.Parse(text, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) is not JsonObject obj)
                        return (false, "โครงสร้างไฟล์ mcp_config.json เดิมไม่ใช่ JSON Object · ไม่ได้เขียนทับไฟล์");
                    root = obj;
                }
                catch (JsonException) { return (false, "ไฟล์ mcp_config.json เดิมอ่านไม่ได้ · กรุณาตรวจรูปแบบ JSON หรือคัดลอกคอนฟิกไปวางเอง"); }
            }
        }
        if (root["mcpServers"] is not JsonObject servers)
        {
            if (root["mcpServers"] is not null) return (false, "ฟิลด์ mcpServers ใน mcp_config.json ไม่ใช่ JSON Object · ไม่ได้เขียนทับไฟล์");
            root["mcpServers"] = servers = new JsonObject();
        }
        var entry = servers[ServerKey] as JsonObject ?? new JsonObject();
        entry["command"] = executablePath;
        entry["args"] = new JsonArray();
        if (entry["timeoutSeconds"] is not JsonValue tv || !tv.TryGetValue<int>(out var old) || old is >= 0 and < DefaultTimeoutSeconds)
            entry["timeoutSeconds"] = DefaultTimeoutSeconds;
        servers[ServerKey] = entry;
        var bytes = Encoding.UTF8.GetBytes(root.ToJsonString(IndentedJson) + Environment.NewLine);
        await AtomicFile.WriteAsync(configPath, (stream, ct) => stream.WriteAsync(bytes, ct).AsTask(), token).ConfigureAwait(false);
        return (true, "ติดตั้ง Moxzk MCP สำหรับ Antigravity แล้ว · รีสตาร์ตหรือรีโหลดเซิร์ฟเวอร์ MCP ใน Antigravity เพื่อให้เวอร์ชันใหม่มีผล");
    }
}

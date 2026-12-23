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

    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private const string RetiredSuffix = ".old";

    private static readonly string[] CompanionFiles =
    [
        "Moxzk.Mcp.dll",
        "Moxzk.Mcp.deps.json",
        "Moxzk.Mcp.runtimeconfig.json",
        "Moxzk.Mcp.pdb"
    ];

    public static string StableInstallDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Moxzk",
        "mcp");

    public static string StableExecutablePath => Path.Combine(StableInstallDirectory, "Moxzk.Mcp.exe");

    public static string AntigravityConfigPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".gemini",
        "config",
        "mcp_config.json");

    public static string GetConfigJson(string? executablePath = null)
    {
        var commandPath = string.IsNullOrWhiteSpace(executablePath) ? StableExecutablePath : executablePath;
        var root = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                [ServerKey] = new JsonObject
                {
                    ["command"] = commandPath,
                    ["args"] = new JsonArray(),
                    ["timeoutSeconds"] = DefaultTimeoutSeconds
                }
            }
        };
        return root.ToJsonString(IndentedJson);
    }

    public static async Task<(bool Success, string Message)> InstallAsync(CancellationToken token = default)
    {
        try
        {
            var stageResult = await Task.Run(() => StageExecutable(token), token).ConfigureAwait(false);
            if (!stageResult.Success)
                return stageResult;

            var configResult = await UpdateAntigravityConfigAsync(AntigravityConfigPath, StableExecutablePath, token).ConfigureAwait(false);
            return configResult;
        }
        catch (OperationCanceledException)
        {
            return (false, "ยกเลิกการติดตั้ง Moxzk MCP แล้ว");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return (false, $"ติดตั้ง Moxzk MCP ไม่สำเร็จ: {ex.Message}");
        }
    }

    private static (bool Success, string Message) StageExecutable(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var sourceExe = LocateSourceExecutable();
        if (sourceExe is null)
        {
            CleanupRetiredFiles(StableInstallDirectory);
            if (File.Exists(StableExecutablePath))
                return (true, "");
            return (false, "ไม่พบไฟล์ Moxzk.Mcp.exe ในโฟลเดอร์โปรแกรม · กรุณาบิลด์โปรเจกต์ใหม่ก่อนติดตั้ง");
        }

        return StageExecutable(sourceExe, StableInstallDirectory, token);
    }

    internal static (bool Success, string Message) StageExecutable(
        string sourceExe,
        string destDir,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(destDir);
        CleanupRetiredFiles(destDir);

        var sourceDir = Path.GetDirectoryName(sourceExe)!;
        var destExe = Path.Combine(destDir, "Moxzk.Mcp.exe");
        var copyMain = CopyFileIfChanged(sourceExe, destExe, token);
        if (!copyMain.Success)
            return copyMain;

        foreach (var companion in CompanionFiles)
        {
            token.ThrowIfCancellationRequested();
            var src = Path.Combine(sourceDir, companion);
            var dst = Path.Combine(destDir, companion);
            if (File.Exists(src))
            {
                var result = CopyFileIfChanged(src, dst, token);
                if (!result.Success)
                    return result;
            }
            else if (File.Exists(dst))
            {
                // Single-file publish has no side-by-side companion files; retire stale copies best-effort.
                RetireFileBestEffort(dst);
            }
        }

        return (true, "");
    }

    internal static (bool Success, string Message) CopyFileIfChanged(
        string sourcePath,
        string destPath,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (File.Exists(destPath) && FilesAreIdentical(sourcePath, destPath))
            return (true, "");

        var destDir = Path.GetDirectoryName(destPath)!;
        Directory.CreateDirectory(destDir);
        var fileName = Path.GetFileName(destPath);
        var tempPath = Path.Combine(destDir, $".{fileName}.{Guid.NewGuid():N}.tmp");

        try
        {
            File.Copy(sourcePath, tempPath, overwrite: true);
            try
            {
                File.Move(tempPath, destPath, overwrite: true);
                return (true, "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && File.Exists(destPath))
            {
                // Windows rejects overwriting a mapped/running executable in place,
                // but NTFS permits renaming it within the same directory.
                return SideStepReplace(tempPath, destPath);
            }
        }
        catch (IOException) when (File.Exists(destPath))
        {
            return (false, $"ไฟล์ {fileName} กำลังถูกใช้งานอยู่ · ปิดเซิร์ฟเวอร์ MCP ใน Antigravity แล้วลองอีกครั้ง");
        }
        catch (UnauthorizedAccessException) when (File.Exists(destPath))
        {
            return (false, $"ไม่สามารถแทนที่ไฟล์ {fileName} ได้ · ปิดเซิร์ฟเวอร์ MCP ใน Antigravity แล้วลองอีกครั้ง");
        }
        finally
        {
            TryDeleteQuietly(tempPath);
        }
    }

    internal static (bool Success, string Message) SideStepReplace(
        string tempPath,
        string destPath,
        Action<string, string>? moveNewIntoPlace = null)
    {
        var fileName = Path.GetFileName(destPath);
        var retiredPath = BuildRetiredPath(destPath);

        try
        {
            File.Move(destPath, retiredPath, overwrite: false);
        }
        catch (IOException)
        {
            return (false, $"ไฟล์ {fileName} กำลังถูกใช้งานอยู่ · ปิดเซิร์ฟเวอร์ MCP ใน Antigravity แล้วลองอีกครั้ง");
        }
        catch (UnauthorizedAccessException)
        {
            return (false, $"ไม่สามารถแทนที่ไฟล์ {fileName} ได้ · ปิดเซิร์ฟเวอร์ MCP ใน Antigravity แล้วลองอีกครั้ง");
        }

        var movedNewIntoPlace = false;
        try
        {
            if (moveNewIntoPlace is not null)
                moveNewIntoPlace(tempPath, destPath);
            else
                File.Move(tempPath, destPath, overwrite: false);
            movedNewIntoPlace = true;
        }
        catch (IOException)
        {
            TryRestoreRetiredFile(retiredPath, destPath);
            return (false, $"ไฟล์ {fileName} กำลังถูกใช้งานอยู่ · ปิดเซิร์ฟเวอร์ MCP ใน Antigravity แล้วลองอีกครั้ง");
        }
        catch (UnauthorizedAccessException)
        {
            TryRestoreRetiredFile(retiredPath, destPath);
            return (false, $"ไม่สามารถแทนที่ไฟล์ {fileName} ได้ · ปิดเซิร์ฟเวอร์ MCP ใน Antigravity แล้วลองอีกครั้ง");
        }
        finally
        {
            if (!movedNewIntoPlace)
                TryRestoreRetiredFile(retiredPath, destPath);
        }

        // Best-effort immediate cleanup; if still locked by a running process,
        // CleanupRetiredFiles will remove it on a subsequent install.
        TryDeleteQuietly(retiredPath);
        return (true, "");
    }

    internal static void CleanupRetiredFiles(string destDir)
    {
        if (string.IsNullOrWhiteSpace(destDir) || !Directory.Exists(destDir))
            return;

        IEnumerable<string> candidates;
        try
        {
            candidates = Directory.EnumerateFiles(destDir, $".*{RetiredSuffix}", SearchOption.TopDirectoryOnly);
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }

        foreach (var path in candidates)
        {
            if (!IsRetiredFileName(Path.GetFileName(path)))
                continue;
            TryDeleteQuietly(path);
        }
    }

    internal static bool IsRetiredFileName(string fileName)
    {
        if (string.IsNullOrEmpty(fileName) ||
            !fileName.StartsWith('.') ||
            !fileName.EndsWith(RetiredSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Matches .{originalFileName}.{32-hex-guid}.old
        var withoutPrefixAndSuffix = fileName.AsSpan(1, fileName.Length - 1 - RetiredSuffix.Length);
        var lastDot = withoutPrefixAndSuffix.LastIndexOf('.');
        if (lastDot <= 0)
            return false;

        var guidPart = withoutPrefixAndSuffix[(lastDot + 1)..];
        return guidPart.Length == 32 && Guid.TryParseExact(guidPart, "N", out _);
    }

    private static string BuildRetiredPath(string destPath)
    {
        var dir = Path.GetDirectoryName(destPath)!;
        var fileName = Path.GetFileName(destPath);
        return Path.Combine(dir, $".{fileName}.{Guid.NewGuid():N}{RetiredSuffix}");
    }

    private static void RetireFileBestEffort(string path)
    {
        if (!File.Exists(path))
            return;

        try
        {
            File.Delete(path);
            return;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        var retiredPath = BuildRetiredPath(path);
        try
        {
            File.Move(path, retiredPath, overwrite: false);
            TryDeleteQuietly(retiredPath);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryRestoreRetiredFile(string retiredPath, string destPath)
    {
        try
        {
            if (File.Exists(retiredPath) && !File.Exists(destPath))
                File.Move(retiredPath, destPath, overwrite: false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static void TryDeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static bool FilesAreIdentical(string pathA, string pathB)
    {
        try
        {
            var infoA = new FileInfo(pathA);
            var infoB = new FileInfo(pathB);
            if (infoA.Length != infoB.Length) return false;
            using var streamA = new FileStream(pathA, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var streamB = new FileStream(pathB, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var hashA = SHA256.HashData(streamA);
            var hashB = SHA256.HashData(streamB);
            return hashA.SequenceEqual(hashB);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static string? LocateSourceExecutable()
    {
        var baseDir = AppContext.BaseDirectory;
        var direct = Path.Combine(baseDir, "Moxzk.Mcp.exe");
        if (File.Exists(direct)) return direct;

        // Development layout fallback: src/Moxzk.Desktop/bin/<Config>/net10.0/... -> src/Moxzk.Mcp/bin/<Config>/net10.0/...
        var current = new DirectoryInfo(baseDir);
        for (var i = 0; i < 6 && current is not null; i++, current = current.Parent)
        {
            if (!string.Equals(current.Name, "Moxzk.Desktop", StringComparison.OrdinalIgnoreCase)) continue;
            var mcpDir = Path.Combine(current.Parent?.FullName ?? "", "Moxzk.Mcp", "bin");
            if (!Directory.Exists(mcpDir)) break;

            var candidate = Directory.EnumerateFiles(mcpDir, "Moxzk.Mcp.exe", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (candidate is not null) return candidate;
        }

        return null;
    }

    internal static async Task<(bool Success, string Message)> UpdateAntigravityConfigAsync(
        string configPath,
        string executablePath,
        CancellationToken token = default)
    {
        var dir = Path.GetDirectoryName(configPath)!;
        Directory.CreateDirectory(dir);

        JsonObject root;
        if (File.Exists(configPath))
        {
            var existingText = await File.ReadAllTextAsync(configPath, Encoding.UTF8, token).ConfigureAwait(false);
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
                    return (false, "ไฟล์ mcp_config.json เดิมอ่านไม่ได้ · กรุณาตรวจรูปแบบ JSON หรือคัดลอกคอนฟิกไปวางเอง");
                }

                if (parsed is not JsonObject obj)
                    return (false, "โครงสร้างไฟล์ mcp_config.json เดิมไม่ใช่ JSON Object · ไม่ได้เขียนทับไฟล์");

                root = obj;
            }
        }
        else
        {
            root = new JsonObject();
        }

        JsonObject servers;
        if (root["mcpServers"] is JsonObject existingServers)
        {
            servers = existingServers;
        }
        else if (root["mcpServers"] is null)
        {
            servers = new JsonObject();
            root["mcpServers"] = servers;
        }
        else
        {
            return (false, "ฟิลด์ mcpServers ใน mcp_config.json ไม่ใช่ JSON Object · ไม่ได้เขียนทับไฟล์");
        }

        var serverEntry = servers[ServerKey] as JsonObject ?? new JsonObject();
        serverEntry["command"] = executablePath;
        serverEntry["args"] = new JsonArray();
        if (serverEntry["timeoutSeconds"] is not JsonValue timeoutVal ||
            !timeoutVal.TryGetValue<int>(out var existingTimeout) ||
            (existingTimeout >= 0 && existingTimeout < DefaultTimeoutSeconds))
        {
            serverEntry["timeoutSeconds"] = DefaultTimeoutSeconds;
        }
        servers[ServerKey] = serverEntry;

        var updatedBytes = Encoding.UTF8.GetBytes(root.ToJsonString(IndentedJson) + Environment.NewLine);
        await AtomicFile.WriteAsync(configPath, (stream, ct) => stream.WriteAsync(updatedBytes, ct).AsTask(), token).ConfigureAwait(false);

        return (true, "ติดตั้ง Moxzk MCP สำหรับ Antigravity แล้ว · รีสตาร์ตหรือรีโหลดเซิร์ฟเวอร์ MCP ใน Antigravity เพื่อให้เวอร์ชันใหม่มีผล");
    }
}

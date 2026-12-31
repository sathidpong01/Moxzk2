using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using Moxzk.Desktop.Mcp;

namespace Moxzk.Mcp;

internal sealed class McpPipeClient
{
    public const string UnavailableMessage = "ยังไม่ได้เปิดหน้าต่าง Moxzk หรือระบบ MCP ในแอปถูกปิดอยู่";
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(10);

    public IReadOnlyList<McpWindowRecord> ScanRegistry()
    {
        var dir = McpProtocol.RegistryDirectory;
        if (!Directory.Exists(dir)) return Array.Empty<McpWindowRecord>();

        IEnumerable<string> files;
        try { files = Directory.GetFiles(dir, "*.json", SearchOption.TopDirectoryOnly); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Array.Empty<McpWindowRecord>(); }

        var entries = new List<(McpWindowRecord Entry, DateTimeOffset LastActive)>();
        foreach (var file in files)
        {
            McpWindowRecord? entry;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                entry = JsonSerializer.Deserialize<McpWindowRecord>(stream, McpProtocol.WireJson);
            }
            catch (JsonException) { Prune(file, corrupt: true); continue; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            if (entry is null || string.IsNullOrWhiteSpace(entry.PipeName) || entry.Pid <= 0)
            {
                Prune(file, corrupt: true);
                continue;
            }
            if (!IsProcessAlive(entry.Pid))
            {
                Prune(file, corrupt: false, entry.Pid);
                continue;
            }
            entries.Add((entry, DateTimeOffset.TryParse(entry.LastActiveUtc, out var ts) ? ts : DateTimeOffset.MinValue));
        }

        entries.Sort((a, b) => b.LastActive.CompareTo(a.LastActive));
        return entries.Select(x => x.Entry).ToArray();
    }

    public async Task<IReadOnlyList<McpWindowRecord>> ListLiveWindowsAsync(CancellationToken cancellationToken)
    {
        var candidates = ScanRegistry();
        if (candidates.Count == 0) return Array.Empty<McpWindowRecord>();
        var live = new List<McpWindowRecord>(candidates.Count);
        foreach (var candidate in candidates)
            if (await ProbePipeAsync(candidate.PipeName, cancellationToken).ConfigureAwait(false))
                live.Add(candidate);
        return live;
    }

    public async Task<McpWireResponse> CallToolAsync(string action, JsonElement arguments, string? documentId, string? windowId, CancellationToken cancellationToken)
    {
        var hasExplicitTarget = !string.IsNullOrWhiteSpace(windowId) || !string.IsNullOrWhiteSpace(documentId);
        McpWindowRecord[] FindTargets() => ScanRegistry().Where(entry =>
            (string.IsNullOrWhiteSpace(windowId) || string.Equals(entry.WindowId, windowId, StringComparison.Ordinal)) &&
            (string.IsNullOrWhiteSpace(documentId) || string.Equals(entry.DocumentId, documentId, StringComparison.Ordinal))).ToArray();

        var targets = FindTargets();
        if (targets.Length == 0 && !string.IsNullOrWhiteSpace(documentId))
        {
            for (var attempt = 0; attempt < 5 && targets.Length == 0; attempt++)
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                targets = FindTargets();
            }
        }
        if (targets.Length == 0) return McpWireResponse.Failure(UnavailableMessage);

        var rawRunId = Environment.GetEnvironmentVariable("MOXZK_ASSISTANT_RUN");
        Guid? assistantRunId = string.IsNullOrWhiteSpace(rawRunId) ? null : Guid.TryParse(rawRunId, out var parsed) ? parsed : Guid.Empty;
        var request = new McpWireRequest(action, arguments, assistantRunId);

        foreach (var target in targets)
        {
            using var pipe = new NamedPipeClientStream(".", target.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectCts.CancelAfter(ConnectTimeout);
                await pipe.ConnectAsync(connectCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (UnauthorizedAccessException)
            {
                if (hasExplicitTarget) return McpWireResponse.Failure("Windows ไม่อนุญาตให้เชื่อมต่อ MCP · ตรวจสอบว่าเปิดผู้ช่วยและ Moxzk ด้วยบัญชีและระดับสิทธิ์เดียวกัน");
                continue;
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException)
            {
                if (hasExplicitTarget) return McpWireResponse.Failure("เชื่อมต่อหน้าต่าง Moxzk ไม่สำเร็จ · เปิดผู้ช่วยอีกครั้ง");
                continue;
            }

            try
            {
                using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                requestCts.CancelAfter(RequestTimeout);
                await McpProtocol.WriteAsync(pipe, request, requestCts.Token).ConfigureAwait(false);
                return await McpProtocol.ReadAsync<McpWireResponse>(pipe, requestCts.Token).ConfigureAwait(false)
                    ?? McpWireResponse.Failure(UnavailableMessage);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (OperationCanceledException) { return McpWireResponse.Failure("คำขอไปยังหน้าต่าง Moxzk หมดเวลาการเชื่อมต่อ"); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
            { return McpWireResponse.Failure($"{UnavailableMessage} ({ex.Message})"); }
        }

        return McpWireResponse.Failure(UnavailableMessage);
    }

    private static async Task<bool> ProbePipeAsync(string pipeName, CancellationToken cancellationToken)
    {
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            probeCts.CancelAfter(ProbeTimeout);
            await pipe.ConnectAsync(probeCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { return false; }
    }

    private static void Prune(string file, bool corrupt, int? expectedPid = null)
    {
        try
        {
            var name = Path.GetFileNameWithoutExtension(file).Split('-');
            if (name.Length != 2 || !int.TryParse(name[0], out var pid) || pid <= 0 ||
                !Guid.TryParseExact(name[1], "N", out _) || expectedPid is { } expected && pid != expected ||
                File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) return;
            if (corrupt && (File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddDays(-1) || IsProcessAlive(pid))) return;
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static bool IsProcessAlive(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
        catch { return true; }
    }
}

using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Moxzk.Mcp;

internal sealed record McpWindowEntry(
    string PipeName,
    int Pid,
    string WindowId,
    string DocumentId,
    string ProjectName,
    string ProjectPath,
    int PageCount,
    string LastActiveUtc);

internal sealed record McpPipeRequest(
    string Action,
    JsonElement Arguments, string? AssistantRunId);

internal sealed record McpContentBlock(
    string Type,
    string? Text = null,
    string? Data = null,
    string? MimeType = null);

internal sealed record McpPipeResponse(
    bool Ok,
    IReadOnlyList<McpContentBlock>? Content = null,
    string? Error = null);

internal sealed class McpPipeClient
{
    public const int MaxMessageBytes = 32 * 1024 * 1024;
    public const string UnavailableMessage = "ยังไม่ได้เปิดหน้าต่าง Moxzk หรือระบบ MCP ในแอปถูกปิดอยู่";

    private static readonly JsonSerializerOptions WireJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        MaxDepth = 32
    };

    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(10);

    public static string GetRegistryDirectory()
    {
        var overrideDir = Environment.GetEnvironmentVariable("MOXZK_MCP_REGISTRY_DIR");
        if (!string.IsNullOrWhiteSpace(overrideDir))
        {
            return overrideDir;
        }

        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Moxzk",
            "mcp-windows");
    }

    public IReadOnlyList<McpWindowEntry> ScanRegistry()
    {
        var dir = GetRegistryDirectory();
        if (!Directory.Exists(dir))
        {
            return Array.Empty<McpWindowEntry>();
        }

        var entries = new List<(McpWindowEntry Entry, DateTimeOffset LastActive)>();
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(dir, "*.json", SearchOption.TopDirectoryOnly);
        }
        catch (IOException)
        {
            return Array.Empty<McpWindowEntry>();
        }
        catch (UnauthorizedAccessException)
        {
            return Array.Empty<McpWindowEntry>();
        }

        foreach (var file in files)
        {
            McpWindowEntry? entry;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                entry = JsonSerializer.Deserialize<McpWindowEntry>(stream, WireJson);
            }
            catch
            {
                continue;
            }

            if (entry is null ||
                string.IsNullOrWhiteSpace(entry.PipeName) ||
                entry.Pid <= 0 ||
                !IsProcessAlive(entry.Pid))
            {
                continue;
            }

            var parsedTime = DateTimeOffset.TryParse(entry.LastActiveUtc, out var ts)
                ? ts
                : DateTimeOffset.MinValue;

            entries.Add((entry, parsedTime));
        }

        entries.Sort((a, b) => b.LastActive.CompareTo(a.LastActive));
        return entries.Select(x => x.Entry).ToArray();
    }

    public async Task<IReadOnlyList<McpWindowEntry>> ListLiveWindowsAsync(CancellationToken cancellationToken)
    {
        var candidates = ScanRegistry();
        if (candidates.Count == 0)
        {
            return Array.Empty<McpWindowEntry>();
        }

        var live = new List<McpWindowEntry>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (await ProbePipeAsync(candidate.PipeName, cancellationToken).ConfigureAwait(false))
            {
                live.Add(candidate);
            }
        }

        return live;
    }

    public async Task<McpPipeResponse> CallToolAsync(
        string action,
        JsonElement arguments,
        string? documentId,
        string? windowId,
        CancellationToken cancellationToken)
    {
        var candidates = ScanRegistry();
        var hasExplicitTarget = !string.IsNullOrWhiteSpace(windowId) || !string.IsNullOrWhiteSpace(documentId);

        var targets = candidates.Where(entry =>
            (string.IsNullOrWhiteSpace(windowId) || string.Equals(entry.WindowId, windowId, StringComparison.Ordinal)) &&
            (string.IsNullOrWhiteSpace(documentId) || string.Equals(entry.DocumentId, documentId, StringComparison.Ordinal)))
            .ToArray();

        if (targets.Length == 0)
        {
            return new McpPipeResponse(false, Error: UnavailableMessage);
        }

        var rawRunId = Environment.GetEnvironmentVariable("MOXZK_ASSISTANT_RUN");
        var assistantRunId = string.IsNullOrWhiteSpace(rawRunId)
            ? null
            : Guid.TryParse(rawRunId, out var parsedRunId) ? parsedRunId.ToString() : Guid.Empty.ToString();
        var request = new McpPipeRequest(action, arguments, assistantRunId);

        foreach (var target in targets)
        {
            using var pipe = new NamedPipeClientStream(
                ".",
                target.PipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

            try
            {
                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                connectCts.CancelAfter(ConnectTimeout);
                await pipe.ConnectAsync(connectCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                if (hasExplicitTarget)
                {
                    return new McpPipeResponse(false, Error: UnavailableMessage);
                }

                continue;
            }

            try
            {
                using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                requestCts.CancelAfter(RequestTimeout);
                await WriteFrameAsync(pipe, request, requestCts.Token).ConfigureAwait(false);
                return await ReadFrameAsync<McpPipeResponse>(pipe, requestCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                return new McpPipeResponse(false, Error: "คำขอไปยังหน้าต่าง Moxzk หมดเวลาการเชื่อมต่อ");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
            {
                return new McpPipeResponse(false, Error: $"{UnavailableMessage} ({ex.Message})");
            }
        }

        return new McpPipeResponse(false, Error: UnavailableMessage);
    }

    private static async Task<bool> ProbePipeAsync(string pipeName, CancellationToken cancellationToken)
    {
        using var pipe = new NamedPipeClientStream(
            ".",
            pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        try
        {
            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            probeCts.CancelAfter(ProbeTimeout);
            await pipe.ConnectAsync(probeCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
        catch
        {
            // If we cannot inspect HasExited (e.g. Win32Exception), let the pipe probe decide.
            return true;
        }
    }

    public static async Task WriteFrameAsync<T>(Stream stream, T value, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(value, WireJson);
        if (payload.Length is < 1 or > MaxMessageBytes)
        {
            throw new InvalidDataException($"MCP pipe message size {payload.Length} is out of range.");
        }

        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<T> ReadFrameAsync<T>(Stream stream, CancellationToken cancellationToken)
    {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 1 or > MaxMessageBytes)
        {
            throw new InvalidDataException($"Invalid MCP pipe message length: {length}.");
        }

        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(payload, WireJson)
            ?? throw new InvalidDataException("Empty MCP pipe response.");
    }
}

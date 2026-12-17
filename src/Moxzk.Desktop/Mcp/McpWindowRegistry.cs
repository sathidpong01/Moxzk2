using System.Text.Json;
using Moxzk.Desktop.Persistence;

namespace Moxzk.Desktop.Mcp;

internal sealed class McpWindowRegistry : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _filePath;
    private bool _disposed;

    public int Pid { get; }
    public string WindowId { get; }
    public string PipeName { get; }

    public McpWindowRegistry()
    {
        Pid = Environment.ProcessId;
        WindowId = Guid.NewGuid().ToString("N");
        PipeName = McpProtocol.PipeName(Pid, WindowId);
        _filePath = Path.Combine(McpProtocol.RegistryDirectory, $"{Pid}-{WindowId}.json");
    }

    public async Task PublishAsync(Guid documentId, string projectName, string? projectPath, int pageCount, CancellationToken token = default)
    {
        if (_disposed) return;

        var record = new McpWindowRecord(
            PipeName,
            Pid,
            WindowId,
            documentId.ToString("D"),
            projectName,
            projectPath ?? "",
            pageCount,
            DateTime.UtcNow.ToString("O"));

        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            var dir = Path.GetDirectoryName(_filePath)!;
            Directory.CreateDirectory(dir);
            var payload = JsonSerializer.SerializeToUtf8Bytes(record, McpProtocol.WireJson);
            await AtomicFile.WriteAsync(_filePath, (stream, ct) => stream.WriteAsync(payload, ct).AsTask(), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally
        {
            _gate.Release();
        }
    }

    public void Unregister()
    {
        try
        {
            if (File.Exists(_filePath)) File.Delete(_filePath);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Unregister();
        _gate.Dispose();
    }
}

using System.Text.Json;

namespace Moxzk.Desktop.Mcp;

internal sealed class McpWindowRegistry : IDisposable
{
    private readonly object _sync = new();
    private readonly string _filePath;
    private (McpWindowRecord Record, CancellationToken Token)? _pending;
    private Task? _writer;
    private bool _reportedFailure;
    public event Action? PublishFailed;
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

    public Task PublishAsync(Guid documentId, string projectName, string? projectPath, int pageCount, CancellationToken token = default)
    {
        if (_disposed || token.IsCancellationRequested) return Task.CompletedTask;

        var record = new McpWindowRecord(
            PipeName,
            Pid,
            WindowId,
            documentId.ToString("D"),
            projectName,
            projectPath ?? "",
            pageCount,
            DateTime.UtcNow.ToString("O"));

        lock (_sync)
        {
            if (_disposed) return Task.CompletedTask;
            _pending = (record, token);
            // Never cancel the writer itself: it also owns later, independent updates.
            return _writer ??= Task.Run(DrainAsync);
        }
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            McpWindowRecord record;
            CancellationToken token;
            lock (_sync)
            {
                if (_disposed || _pending is null)
                {
                    _writer = null;
                    return;
                }
                (record, token) = _pending.Value;
                _pending = null;
            }

            var temporary = Path.Combine(Path.GetDirectoryName(_filePath)!, $".{Path.GetFileName(_filePath)}.{Guid.NewGuid():N}.tmp");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
                var payload = JsonSerializer.SerializeToUtf8Bytes(record, McpProtocol.WireJson);
                await File.WriteAllBytesAsync(temporary, payload, token).ConfigureAwait(false);
                lock (_sync)
                {
                    if (_disposed || token.IsCancellationRequested) continue;
                    File.Move(temporary, _filePath, overwrite: true);
                    _reportedFailure = false;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine($"MCP registry: {ex.Message}");
                if (!_reportedFailure) PublishFailed?.Invoke();
                _reportedFailure = true;
            }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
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
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _pending = null;
        }
        Unregister();
    }
}

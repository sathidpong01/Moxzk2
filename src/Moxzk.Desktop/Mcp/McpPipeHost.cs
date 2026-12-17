using System.IO.Pipes;

namespace Moxzk.Desktop.Mcp;

internal sealed class McpPipeHost : IDisposable
{
    private readonly string _pipeName;
    private readonly Func<McpWireRequest, CancellationToken, Task<McpWireResponse>> _handler;
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _acceptLoop;
    private int _activeRequests;
    private bool _disposed;

    public bool IsRunning => _acceptLoop is not null && !_disposed && !_shutdown.IsCancellationRequested;
    public bool IsBusy => Volatile.Read(ref _activeRequests) > 0;
    public event Action<bool>? BusyChanged;

    public McpPipeHost(string pipeName, Func<McpWireRequest, CancellationToken, Task<McpWireResponse>> handler)
    {
        _pipeName = pipeName;
        _handler = handler;
    }

    public void Start()
    {
        if (_disposed || _acceptLoop is not null) return;
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_shutdown.Token));
    }

    private async Task AcceptLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                var connected = server;
                server = null;
                _ = Task.Run(() => HandleClientAsync(connected, token), token);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch (IOException)
            {
                server?.Dispose();
                if (!token.IsCancellationRequested)
                    await Task.Delay(100, token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                server?.Dispose();
                if (!token.IsCancellationRequested)
                    await Task.Delay(250, token).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream pipe, CancellationToken token)
    {
        await using (pipe)
        {
            try
            {
                while (!token.IsCancellationRequested && pipe.IsConnected)
                {
                    var request = await McpProtocol.ReadAsync<McpWireRequest>(pipe, token).ConfigureAwait(false);
                    if (request is null) break;

                    McpWireResponse response;
                    if (Interlocked.Increment(ref _activeRequests) == 1)
                        BusyChanged?.Invoke(true);
                    try
                    {
                        response = await _handler(request, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        response = McpWireResponse.Failure("หน้าต่าง Moxzk กำลังปิดหรือหยุดให้บริการ MCP");
                    }
                    catch (Exception ex)
                    {
                        response = McpWireResponse.Failure(string.IsNullOrWhiteSpace(ex.Message) ? "เกิดข้อผิดพลาดระหว่างประมวลผลคำสั่ง MCP" : ex.Message);
                    }
                    finally
                    {
                        if (Interlocked.Decrement(ref _activeRequests) == 0)
                            BusyChanged?.Invoke(false);
                    }

                    await McpProtocol.WriteAsync(pipe, response, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) { }
            catch (InvalidDataException) { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _shutdown.Cancel(); }
        catch (ObjectDisposedException) { }
        _shutdown.Dispose();
    }
}

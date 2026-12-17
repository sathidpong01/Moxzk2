using System.Text;
using Moxzk.Mcp;

var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
using var stdin = new StreamReader(Console.OpenStandardInput(), utf8NoBom, detectEncodingFromByteOrderMarks: true, bufferSize: 64 * 1024, leaveOpen: true);
using var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8NoBom, bufferSize: 64 * 1024, leaveOpen: true)
{
    NewLine = "\n",
    AutoFlush = true
};

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, args) =>
{
    args.Cancel = true;
    cts.Cancel();
};

var server = new McpStdioServer(stdin, stdout, new McpPipeClient());
try
{
    await server.RunAsync(cts.Token).ConfigureAwait(false);
}
catch (OperationCanceledException)
{
    // Clean shutdown on cancellation.
}
catch (Exception ex)
{
    await Console.Error.WriteLineAsync($"moxzk-mcp fatal error: {ex}").ConfigureAwait(false);
    Environment.ExitCode = 1;
}

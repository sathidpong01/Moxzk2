using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Moxzk.Desktop.Mcp;

namespace Moxzk.Mcp;

internal sealed class McpStdioServer(TextReader input, TextWriter output, McpPipeClient pipeClient)
{
    private const string DefaultProtocolVersion = "2025-03-26";
    private const string ServerName = "moxzk-mcp";
    private const string ServerVersion = "1.0.0";
    private static readonly JsonSerializerOptions OutputJson = new() { WriteIndented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonSerializerOptions PrettyTextJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly JsonElement EmptyObjectElement = ParseEmptyObject();
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            string? line;
            try { line = await input.ReadLineAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            if (line is null) break;
            if (!string.IsNullOrWhiteSpace(line)) await HandleLineAsync(line, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandleLineAsync(string line, CancellationToken token)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(line); }
        catch (JsonException ex) { await WriteErrorAsync(null, -32700, $"Parse error: {ex.Message}", token).ConfigureAwait(false); return; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { await WriteErrorAsync(null, -32600, "Invalid Request: expected JSON object.", token).ConfigureAwait(false); return; }
            var hasId = root.TryGetProperty("id", out var idEl);
            var idNode = hasId ? JsonNode.Parse(idEl.GetRawText()) : null;
            if (!root.TryGetProperty("method", out var methodEl) || methodEl.ValueKind != JsonValueKind.String)
            {
                if (hasId) await WriteErrorAsync(idNode, -32600, "Invalid Request: missing method.", token).ConfigureAwait(false);
                return;
            }
            if (!hasId) return; // JSON-RPC 2.0 notification.
            var method = methodEl.GetString()!;
            JsonElement? args = root.TryGetProperty("params", out var p) ? p : null;
            try { await DispatchAsync(idNode, method, args, token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { await WriteErrorAsync(idNode, -32603, $"Internal error: {ex.Message}", token).ConfigureAwait(false); }
        }
    }

    private Task DispatchAsync(JsonNode? id, string method, JsonElement? p, CancellationToken token) => method switch
    {
        "initialize" => WriteResultAsync(id, BuildInitializeResult(p), token),
        "ping" => WriteResultAsync(id, new JsonObject(), token),
        "tools/list" => WriteResultAsync(id, new JsonObject { ["tools"] = McpToolCatalog.BuildToolsList() }, token),
        "tools/call" => HandleToolCallAsync(id, p, token),
        "prompts/list" => WriteResultAsync(id, new JsonObject { ["prompts"] = McpToolCatalog.BuildPromptsList() }, token),
        "prompts/get" => HandlePromptGetAsync(id, p, token),
        _ => WriteErrorAsync(id, -32601, $"Method not found: {method}", token)
    };

    private static JsonObject BuildInitializeResult(JsonElement? p) => new()
    {
        ["protocolVersion"] = GetOptionalString(p, "protocolVersion") ?? DefaultProtocolVersion,
        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject(), ["prompts"] = new JsonObject() },
        ["serverInfo"] = new JsonObject { ["name"] = ServerName, ["version"] = ServerVersion }
    };

    private async Task HandleToolCallAsync(JsonNode? id, JsonElement? p, CancellationToken token)
    {
        var toolName = GetOptionalString(p, "name");
        if (toolName is null) { await WriteErrorAsync(id, -32602, "Invalid params: missing tool name.", token).ConfigureAwait(false); return; }
        var arguments = p is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty("arguments", out var argsEl) && argsEl.ValueKind == JsonValueKind.Object ? argsEl : EmptyObjectElement;
        if (!McpToolCatalog.IsKnownTool(toolName)) { await WriteResultAsync(id, TextResult($"ไม่พบเครื่องมือ '{toolName}'", isError: true), token).ConfigureAwait(false); return; }
        if (string.Equals(toolName, "list_open_windows", StringComparison.Ordinal))
        {
            var windows = await pipeClient.ListLiveWindowsAsync(token).ConfigureAwait(false);
            var payload = JsonSerializer.Serialize(new { count = windows.Count, windows = windows.Select(w => new { w.WindowId, w.DocumentId, w.ProjectName, w.ProjectPath, w.PageCount, w.LastActiveUtc, w.Pid }) }, PrettyTextJson);
            await WriteResultAsync(id, TextResult(payload, isError: false), token).ConfigureAwait(false);
            return;
        }
        var response = await pipeClient.CallToolAsync(toolName, arguments, GetOptionalString(arguments, "documentId"), GetOptionalString(arguments, "windowId"), token).ConfigureAwait(false);
        await WriteResultAsync(id, BuildToolResult(response), token).ConfigureAwait(false);
    }

    private async Task HandlePromptGetAsync(JsonNode? id, JsonElement? p, CancellationToken token)
    {
        var promptName = GetOptionalString(p, "name");
        if (promptName is null) { await WriteErrorAsync(id, -32602, "Invalid params: missing prompt name.", token).ConfigureAwait(false); return; }
        JsonElement? args = p is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty("arguments", out var a) ? a : null;
        if (McpToolCatalog.BuildPromptGetResult(promptName, args) is not { } result)
        { await WriteErrorAsync(id, -32602, $"Unknown prompt: {promptName}", token).ConfigureAwait(false); return; }
        await WriteResultAsync(id, result, token).ConfigureAwait(false);
    }

    private static JsonObject BuildToolResult(McpWireResponse response)
    {
        var content = new JsonArray();
        if (response.Content is { Count: > 0 })
            foreach (var block in response.Content)
                content.Add(string.Equals(block.Type, "image", StringComparison.Ordinal)
                    ? new JsonObject { ["type"] = "image", ["data"] = block.Data ?? "", ["mimeType"] = string.IsNullOrWhiteSpace(block.MimeType) ? "image/png" : block.MimeType }
                    : new JsonObject { ["type"] = "text", ["text"] = block.Text ?? "" });
        if (content.Count == 0)
            content.Add(new JsonObject { ["type"] = "text", ["text"] = response.Ok ? "{}" : string.IsNullOrWhiteSpace(response.Error) ? McpPipeClient.UnavailableMessage : response.Error });
        return new JsonObject { ["isError"] = !response.Ok, ["content"] = content };
    }

    private static JsonObject TextResult(string text, bool isError) =>
        new() { ["isError"] = isError, ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) };

    private static string? GetOptionalString(JsonElement? el, string name) =>
        el is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String && prop.GetString() is { } s && !string.IsNullOrWhiteSpace(s) ? s : null;

    private Task WriteResultAsync(JsonNode? id, JsonNode result, CancellationToken token) =>
        WriteLineAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }, token);

    private Task WriteErrorAsync(JsonNode? id, int code, string message, CancellationToken token) =>
        WriteLineAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }, token);

    private async Task WriteLineAsync(JsonObject message, CancellationToken token)
    {
        var json = message.ToJsonString(OutputJson);
        await _writeLock.WaitAsync(token).ConfigureAwait(false);
        try { await output.WriteLineAsync(json.AsMemory(), token).ConfigureAwait(false); await output.FlushAsync(token).ConfigureAwait(false); }
        finally { _writeLock.Release(); }
    }

    private static JsonElement ParseEmptyObject() { using var doc = JsonDocument.Parse("{}"); return doc.RootElement.Clone(); }
}

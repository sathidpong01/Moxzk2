using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Moxzk.Mcp;

internal sealed class McpStdioServer(
    TextReader input,
    TextWriter output,
    McpPipeClient pipeClient)
{
    private const string DefaultProtocolVersion = "2025-03-26";
    private const string ServerName = "moxzk-mcp";
    private const string ServerVersion = "1.0.0";

    private static readonly JsonSerializerOptions OutputJson = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions PrettyTextJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonElement EmptyObjectElement = ParseEmptyObject();

    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await input.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (line is null)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            await HandleLineAsync(line, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandleLineAsync(string line, CancellationToken cancellationToken)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(line);
        }
        catch (JsonException ex)
        {
            await WriteErrorAsync(null, -32700, $"Parse error: {ex.Message}", cancellationToken).ConfigureAwait(false);
            return;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                await WriteErrorAsync(null, -32600, "Invalid Request: expected JSON object.", cancellationToken).ConfigureAwait(false);
                return;
            }

            var hasId = root.TryGetProperty("id", out var idElement);
            JsonNode? idNode = hasId ? JsonNode.Parse(idElement.GetRawText()) : null;

            if (!root.TryGetProperty("method", out var methodElement) || methodElement.ValueKind != JsonValueKind.String)
            {
                if (hasId)
                {
                    await WriteErrorAsync(idNode, -32600, "Invalid Request: missing method.", cancellationToken).ConfigureAwait(false);
                }

                return;
            }

            var method = methodElement.GetString()!;
            JsonElement? paramsElement = root.TryGetProperty("params", out var p) ? p : null;

            if (!hasId)
            {
                // JSON-RPC 2.0 notification: never send a response.
                return;
            }

            try
            {
                await DispatchRequestAsync(idNode, method, paramsElement, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                await WriteErrorAsync(idNode, -32603, $"Internal error: {ex.Message}", cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task DispatchRequestAsync(
        JsonNode? idNode,
        string method,
        JsonElement? paramsElement,
        CancellationToken cancellationToken)
    {
        switch (method)
        {
            case "initialize":
                await WriteResultAsync(idNode, BuildInitializeResult(paramsElement), cancellationToken).ConfigureAwait(false);
                return;

            case "ping":
                await WriteResultAsync(idNode, new JsonObject(), cancellationToken).ConfigureAwait(false);
                return;

            case "tools/list":
                await WriteResultAsync(
                    idNode,
                    new JsonObject { ["tools"] = McpToolCatalog.BuildToolsList() },
                    cancellationToken).ConfigureAwait(false);
                return;

            case "tools/call":
                await HandleToolCallAsync(idNode, paramsElement, cancellationToken).ConfigureAwait(false);
                return;

            case "prompts/list":
                await WriteResultAsync(
                    idNode,
                    new JsonObject { ["prompts"] = McpToolCatalog.BuildPromptsList() },
                    cancellationToken).ConfigureAwait(false);
                return;

            case "prompts/get":
                await HandlePromptGetAsync(idNode, paramsElement, cancellationToken).ConfigureAwait(false);
                return;

            default:
                await WriteErrorAsync(idNode, -32601, $"Method not found: {method}", cancellationToken).ConfigureAwait(false);
                return;
        }
    }

    private static JsonObject BuildInitializeResult(JsonElement? paramsElement)
    {
        var protocolVersion = DefaultProtocolVersion;
        if (paramsElement is { ValueKind: JsonValueKind.Object } p &&
            p.TryGetProperty("protocolVersion", out var pv) &&
            pv.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(pv.GetString()))
        {
            protocolVersion = pv.GetString()!;
        }

        return new JsonObject
        {
            ["protocolVersion"] = protocolVersion,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject(),
                ["prompts"] = new JsonObject()
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = ServerName,
                ["version"] = ServerVersion
            }
        };
    }

    private async Task HandleToolCallAsync(
        JsonNode? idNode,
        JsonElement? paramsElement,
        CancellationToken cancellationToken)
    {
        if (paramsElement is not { ValueKind: JsonValueKind.Object } p ||
            !p.TryGetProperty("name", out var nameElement) ||
            nameElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(nameElement.GetString()))
        {
            await WriteErrorAsync(idNode, -32602, "Invalid params: missing tool name.", cancellationToken).ConfigureAwait(false);
            return;
        }

        var toolName = nameElement.GetString()!;
        var arguments = p.TryGetProperty("arguments", out var argsElement) && argsElement.ValueKind == JsonValueKind.Object
            ? argsElement
            : EmptyObjectElement;

        if (!McpToolCatalog.IsKnownTool(toolName))
        {
            await WriteResultAsync(
                idNode,
                BuildToolErrorResult($"ไม่พบเครื่องมือ '{toolName}'"),
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.Equals(toolName, "list_open_windows", StringComparison.Ordinal))
        {
            var windows = await pipeClient.ListLiveWindowsAsync(cancellationToken).ConfigureAwait(false);
            var payload = JsonSerializer.Serialize(
                new
                {
                    count = windows.Count,
                    windows = windows.Select(w => new
                    {
                        w.WindowId,
                        w.DocumentId,
                        w.ProjectName,
                        w.ProjectPath,
                        w.PageCount,
                        w.LastActiveUtc,
                        w.Pid
                    })
                },
                PrettyTextJson);

            await WriteResultAsync(
                idNode,
                new JsonObject
                {
                    ["isError"] = false,
                    ["content"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = payload
                        }
                    }
                },
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var documentId = GetOptionalString(arguments, "documentId");
        var windowId = GetOptionalString(arguments, "windowId");
        var response = await pipeClient.CallToolAsync(toolName, arguments, documentId, windowId, cancellationToken).ConfigureAwait(false);

        await WriteResultAsync(idNode, BuildToolResult(response), cancellationToken).ConfigureAwait(false);
    }

    private async Task HandlePromptGetAsync(
        JsonNode? idNode,
        JsonElement? paramsElement,
        CancellationToken cancellationToken)
    {
        if (paramsElement is not { ValueKind: JsonValueKind.Object } p ||
            !p.TryGetProperty("name", out var nameElement) ||
            nameElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(nameElement.GetString()))
        {
            await WriteErrorAsync(idNode, -32602, "Invalid params: missing prompt name.", cancellationToken).ConfigureAwait(false);
            return;
        }

        var promptName = nameElement.GetString()!;
        JsonElement? args = p.TryGetProperty("arguments", out var argsElement) ? argsElement : null;
        var result = McpToolCatalog.BuildPromptGetResult(promptName, args);
        if (result is null)
        {
            await WriteErrorAsync(idNode, -32602, $"Unknown prompt: {promptName}", cancellationToken).ConfigureAwait(false);
            return;
        }

        await WriteResultAsync(idNode, result, cancellationToken).ConfigureAwait(false);
    }

    private static JsonObject BuildToolResult(McpPipeResponse response)
    {
        var content = new JsonArray();
        if (response.Content is { Count: > 0 })
        {
            foreach (var block in response.Content)
            {
                if (string.Equals(block.Type, "image", StringComparison.Ordinal))
                {
                    content.Add(new JsonObject
                    {
                        ["type"] = "image",
                        ["data"] = block.Data ?? string.Empty,
                        ["mimeType"] = string.IsNullOrWhiteSpace(block.MimeType) ? "image/png" : block.MimeType
                    });
                }
                else
                {
                    content.Add(new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = block.Text ?? string.Empty
                    });
                }
            }
        }

        if (content.Count == 0)
        {
            var fallback = response.Ok
                ? "{}"
                : string.IsNullOrWhiteSpace(response.Error)
                    ? McpPipeClient.UnavailableMessage
                    : response.Error;

            content.Add(new JsonObject
            {
                ["type"] = "text",
                ["text"] = fallback
            });
        }

        return new JsonObject
        {
            ["isError"] = !response.Ok,
            ["content"] = content
        };
    }

    private static JsonObject BuildToolErrorResult(string message) => new()
    {
        ["isError"] = true,
        ["content"] = new JsonArray
        {
            new JsonObject
            {
                ["type"] = "text",
                ["text"] = message
            }
        }
    };

    private static string? GetOptionalString(JsonElement obj, string propertyName)
    {
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propertyName, out var prop) &&
            prop.ValueKind == JsonValueKind.String)
        {
            var value = prop.GetString();
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        return null;
    }

    private async Task WriteResultAsync(JsonNode? idNode, JsonNode result, CancellationToken cancellationToken)
    {
        var message = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode,
            ["result"] = result
        };

        await WriteLineAsync(message, cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteErrorAsync(JsonNode? idNode, int code, string errorMessage, CancellationToken cancellationToken)
    {
        var message = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = idNode,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = errorMessage
            }
        };

        await WriteLineAsync(message, cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteLineAsync(JsonObject message, CancellationToken cancellationToken)
    {
        var json = message.ToJsonString(OutputJson);
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await output.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
            await output.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private static JsonElement ParseEmptyObject()
    {
        using var doc = JsonDocument.Parse("{}");
        return doc.RootElement.Clone();
    }
}

using System.Buffers.Binary;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Moxzk.Desktop.Mcp;

public sealed record McpWindowRecord(
    string PipeName,
    int Pid,
    string WindowId,
    string DocumentId,
    string ProjectName,
    string ProjectPath,
    int PageCount,
    string LastActiveUtc);

public sealed record McpWireRequest(
    string Action,
    JsonElement? Arguments = null, Guid? AssistantRunId = null);

public sealed record McpContentBlock(
    string Type,
    string? Text = null,
    string? Data = null,
    string? MimeType = null);

public sealed record McpWireResponse(
    bool Ok,
    IReadOnlyList<McpContentBlock>? Content = null,
    string? Error = null)
{
    public static McpWireResponse SuccessText(string text) =>
        new(true, [new("text", Text: text)]);

    public static McpWireResponse SuccessJson<T>(T payload) =>
        SuccessText(JsonSerializer.Serialize(payload, McpProtocol.PayloadJson));

    public static McpWireResponse SuccessBlocks(params McpContentBlock[] blocks) =>
        new(true, blocks);

    public static McpWireResponse Failure(string error) =>
        new(false, null, error);
}

public static class McpActions
{
    public const string GetProjectOverview = "get_project_overview";
    public const string GetStoryContext = "get_story_context";
    public const string UpdateStoryContext = "update_story_context";
    public const string GetPageTranslationPacket = "get_page_translation_packet";
    public const string GetPagesTranslationPacket = "get_pages_translation_packet";
    public const string GetPagesVisualContext = "get_pages_visual_context";
    public const string ReviewRenderedPages = "review_rendered_pages";
    public const string ApplyVisualReview = "apply_visual_review";
    public const string GetVisualContext = "get_visual_context";
    public const string UpdateSourceText = "update_source_text";
    public const string PreserveArtwork = "preserve_artwork";
    public const string DeleteRegion = "delete_region";
    public const string ApplyPageTranslation = "apply_page_translation";
    public const string ApplyPagesTranslation = "apply_pages_translation";
    public const string AdjustLettering = "adjust_lettering";
    public const string RunLocalStep = "run_local_step";
    public const string FocusCanvasTarget = "focus_canvas_target";
}

public static class McpProtocol
{
    // Limits for automatic repairs only. Manual edits and saved projects retain their own ranges.
    public const int MinimumRepairFont = 12;
    public const int MaximumRepairFont = 999;
    public const int MaximumRepairOutline = 64;
    public const int BatchPages = 15;
    public const int BatchMaxFrames = 100;
    public const long BatchMaxImageBytes = 8L * 1024 * 1024; // 8 MiB target encoded budget per window
    public const int MaxMessageBytes = 32 * 1024 * 1024; // 33,554,432 bytes

    public static readonly JsonSerializerOptions WireJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        MaxDepth = 32
    };

    public static readonly JsonSerializerOptions PayloadJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    public static string RegistryDirectory
    {
        get
        {
            var env = Environment.GetEnvironmentVariable("MOXZK_MCP_REGISTRY_DIR");
            if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Moxzk",
                "mcp-windows");
        }
    }

    public static string PipeName(int pid, string windowId) => $"moxzk-mcp-v1-{pid}-{windowId}";

    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, WireJson);
        if (bytes.Length is < 1 or > MaxMessageBytes)
            throw new InvalidDataException($"MCP message size {bytes.Length} is out of bounds.");

        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await stream.WriteAsync(header, token).ConfigureAwait(false);
        await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    public static async Task<T?> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        var header = new byte[4];
        var read = 0;
        while (read < 4)
        {
            var n = await stream.ReadAsync(header.AsMemory(read, 4 - read), token).ConfigureAwait(false);
            if (n == 0)
            {
                if (read == 0) return default;
                throw new EndOfStreamException("Unexpected EOF while reading MCP frame header.");
            }
            read += n;
        }

        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 1 or > MaxMessageBytes)
            throw new InvalidDataException($"Invalid MCP message length: {length}.");

        var bytes = new byte[length];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes, WireJson)
            ?? throw new InvalidDataException("Empty MCP JSON payload.");
    }
}

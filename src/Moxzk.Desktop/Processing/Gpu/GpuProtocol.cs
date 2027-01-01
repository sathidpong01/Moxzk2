using System.Buffers.Binary;
using System.Text.Json;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Processing.Gpu;

internal sealed record GpuDetectRequest(byte[] Artwork, int Width, int Height, SourceRegion[] ExistingRegions);
internal sealed record GpuSegRequest(byte[] Artwork, int Width, int Height);
internal sealed record GpuSegResult(int MapWidth, int MapHeight, byte[] Map);
internal sealed record GpuOcrJaItem(byte[] Png, bool Dialogue, bool Inferred, bool ShortCommon = false);
internal sealed record GpuCleanItem(CleanArea Area, byte[] Mask, bool SoftFeather = false);

internal sealed record GpuRequest(
    string Kind,
    CleanArea? Area = null,
    SourceRegion? Region = null,
    byte[]? Mask = null,
    int Device = 0,
    string PciBusId = "",
    GpuDetectRequest? Detect = null,
    GpuOcrJaItem[]? OcrItems = null,
    GpuCleanItem[]? CleanItems = null,
    GpuSegRequest? Seg = null,
    bool SoftFeather = false);

internal sealed record GpuReply(
    bool Success,
    string Reason = "",
    CleanResult? Clean = null,
    byte[]? Mask = null,
    bool LowMemory = false,
    DetectedRegion[]? Detections = null,
    string[]? Texts = null,
    CleanResult?[]? Cleans = null,
    bool FallbackToCpu = false,
    GpuSegResult? Seg = null);

internal static class GpuProtocol
{
    private const int Maximum = 64 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { MaxDepth = 16, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true };
    public static async Task WriteAsync<T>(Stream stream, T value, CancellationToken token)
    {
        var bytes = await Task.Run(() => JsonSerializer.SerializeToUtf8Bytes(value, Json), token).ConfigureAwait(false);
        if (bytes.Length > Maximum) throw new InvalidDataException("GPU message too large.");
        var header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await stream.WriteAsync(header, token).ConfigureAwait(false); await stream.WriteAsync(bytes, token).ConfigureAwait(false); await stream.FlushAsync(token).ConfigureAwait(false);
    }
    public static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token)
    {
        var header = new byte[4]; await stream.ReadExactlyAsync(header, token).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 1 or > Maximum) throw new InvalidDataException("Invalid GPU message length.");
        var bytes = new byte[length]; await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException("Empty GPU reply.");
    }
}

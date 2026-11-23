using System.Buffers.Binary;
using System.Text.Json;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Processing.Gpu;

internal sealed record GpuRequest(string Kind, CleanArea? Area = null, SourceRegion? Region = null, byte[]? Mask = null, int Device = 0, string PciBusId = "");
internal sealed record GpuReply(bool Success, string Reason = "", CleanResult? Clean = null, byte[]? Mask = null, bool LowMemory = false);

internal static class GpuProtocol
{
    private const int Maximum = 32 * 1024 * 1024;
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

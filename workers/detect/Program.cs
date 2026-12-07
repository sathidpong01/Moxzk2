using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;

if (args is not ([_, _, _] or [_, _, _, "--watch-parent"]))
    return 2;
var (requestPath, artworkPath, replyPath) = (args[0], args[1], args[2]);

const int version = 1;
var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
json.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
try
{
    if (new FileInfo(requestPath).Length > 128 * 1024 || new FileInfo(artworkPath).Length is < 1 or > 64 * 1024 * 1024)
        throw new DetectionException("ขนาดคำขอหรือภาพต้นฉบับไม่ถูกต้อง");
    var request = JsonSerializer.Deserialize<DetectRequest>(await File.ReadAllBytesAsync(requestPath), json);
    if (request is null || request.Version != version || request.Regions.Length > 512 ||
        request.Width < 1 || request.Height < 1 || (long)request.Width * request.Height > 32_000_000 ||
        request.Regions.Any(b => b.X < 0 || b.Y < 0 || b.Width < 1 || b.Height < 1 ||
            (long)b.X + b.Width > request.Width || (long)b.Y + b.Height > request.Height))
        throw new DetectionException("ข้อมูลหน้าสำหรับตรวจจับไม่ถูกต้อง");

    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
    if (args.Length == 4)
        _ = Task.Run(() => StopWhenParentClosesAsync(timeout));
    var artwork = await File.ReadAllBytesAsync(artworkPath, timeout.Token);
    var page = new PageDocument(Guid.NewGuid(), "artwork", artwork, request.Width, request.Height, [])
    {
        Regions = request.Regions.Select(b => new SourceRegion(Guid.NewGuid(), b.X, b.Y, b.Width, b.Height)).ToImmutableArray()
    };
    await LocalDetection.EnsureModelAsync(timeout.Token);
    var results = await LocalDetection.DetectAsync(page, timeout.Token);
    var candidates = results.Select(box => new
    {
        Bounds = new { box.X, box.Y, box.Width, box.Height },
        Detection = new
        {
            box.Kind, box.Confidence, box.Balloon,
            TextShape = box.TextShape is { } q ? new[] { q.A, q.B, q.C, q.D } : null
        }
    }).ToArray();
    await File.WriteAllBytesAsync(replyPath, JsonSerializer.SerializeToUtf8Bytes(new { Version = version, Candidates = candidates }, json));
    return 0;
}
catch (Exception error)
{
    var message = error switch
    {
        DetectionException => error.Message,
        HttpRequestException => "ดาวน์โหลดโมเดลตรวจจับไม่สำเร็จ",
        OperationCanceledException => "ตรวจจับเกินเวลาที่กำหนด",
        _ => $"ตัวตรวจจับทำงานไม่สำเร็จ ({error.GetType().Name})"
    };
    await File.WriteAllBytesAsync(replyPath, JsonSerializer.SerializeToUtf8Bytes(new { Version = version, Error = message }, json));
    return 1;
}

static async Task StopWhenParentClosesAsync(CancellationTokenSource cancellation)
{
    try
    {
        using var pipe = Console.OpenStandardInput();
        if (await pipe.ReadAsync(new byte[1], cancellation.Token) == 0)
            cancellation.Cancel();
    }
    catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { }
}

sealed record DetectRequest(int Version, int Width, int Height, Bounds[] Regions);
sealed record Bounds(int X, int Y, int Width, int Height);

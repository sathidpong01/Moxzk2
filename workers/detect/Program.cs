using System.Collections.Immutable;
using System.Reflection;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Processing;
using System.Text.Json;
using System.Text.Json.Serialization;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;

if (args is ["--oneocr-worker", var runtime])
{
    var oneOcr = typeof(LocalOcr).Assembly.GetType("Moxzk.Desktop.Ocr.OneOcr", throwOnError: true)!;
    return await Invoke<Task<int>>(oneOcr, "RunWorkerAsync", runtime);
}
const int version = 1;
var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
json.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
if (args is ["--gpu-worker", var gpuRuntime])
    return await CleanGpu.RunWorkerAsync(gpuRuntime);
if (args is ["--clean-session", var directory, ..] &&
    (args.Length == 2 || args is [_, _, "--gpu"]))
    return await CleanSession.RunAsync(directory, version, json, preferGpu: args.Length == 3);

var read = args is ["--read", ..];
var clean = args is ["--clean", ..];
if (read || clean)
    args = args[1..];
if (args is not ([_, _, _] or [_, _, _, "--watch-parent"]))
    return 2;
var (requestPath, artworkPath, replyPath) = (args[0], args[1], args[2]);

if (clean)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
    if (args.Length == 4)
        _ = Task.Run(() => StopWhenParentClosesAsync(timeout));
    return await CleanSession.ProcessAsync(requestPath, artworkPath, replyPath, version, json, timeout.Token) - '0';
}

try
{
    if (new FileInfo(requestPath).Length > 128 * 1024 || new FileInfo(artworkPath).Length is < 1 or > 64 * 1024 * 1024)
        throw new DetectionException("ขนาดคำขอหรือภาพต้นฉบับไม่ถูกต้อง");
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(read ? 120 : 300));
    if (args.Length == 4)
        _ = Task.Run(() => StopWhenParentClosesAsync(timeout));
    var input = await File.ReadAllBytesAsync(requestPath, timeout.Token);
    if (read)
    {
        var draft = JsonSerializer.Deserialize<ReadRequest>(input, json);
        if (draft is null || draft.Version != version || !ValidPage(draft.Width, draft.Height) ||
            draft.Region is null || !draft.Region.Within(draft.Width, draft.Height) || !Enum.IsDefined(draft.Kind) ||
            draft.Reader is not (ReadingEngine.Local or ReadingEngine.English or ReadingEngine.Japanese or ReadingEngine.Chinese or ReadingEngine.OneOcr) ||
            draft.TextShape is { } points && (draft.Kind is TextRegionKind.Unknown or TextRegionKind.Balloon ||
                points.Length != 4 || points.Any(point => !draft.Region.Contains(point))))
            throw new OcrException("ข้อมูลกรอบสำหรับอ่านต้นฉบับไม่ถูกต้อง");
        var image = await File.ReadAllBytesAsync(artworkPath, timeout.Token);
        var document = new PageDocument(Guid.NewGuid(), "artwork", image, draft.Width, draft.Height, []);
        var box = draft.Region;
        var region = new SourceRegion(Guid.NewGuid(), box.X, box.Y, box.Width, box.Height)
        {
            Kind = draft.Kind,
            TextShape = draft.TextShape is [var a, var b, var c, var d] ? new TextQuadrilateral(a, b, c, d) : null
        };
        try
        {
            // Invoke the pinned Avalonia draft entry point to retain the empty-result review and crop.
            var result = await Invoke<Task<OcrSuggestion>>(typeof(LocalOcr), "ReadLocalAsync",
                document, region, draft.Reader, true, timeout.Token);
            await File.WriteAllBytesAsync(Path.ChangeExtension(replyPath, ".png"), result.Preview, timeout.Token);
            await File.WriteAllBytesAsync(replyPath, JsonSerializer.SerializeToUtf8Bytes(
                new { Version = version, result.Text, result.Status, result.Script, result.Language }, json), timeout.Token);
            return 0;
        }
        finally { Invoke<object?>(typeof(LocalOcr), "ReleaseResources"); }
    }

    var request = JsonSerializer.Deserialize<DetectRequest>(input, json);
    if (request is null || request.Version != version || request.Regions is null || request.Regions.Length > 512 ||
        !ValidPage(request.Width, request.Height) || request.Regions.Any(b => !b.Within(request.Width, request.Height)))
        throw new DetectionException("ข้อมูลหน้าสำหรับตรวจจับไม่ถูกต้อง");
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
        DetectionException or OcrException => error.Message,
        HttpRequestException => "ดาวน์โหลดโมเดลไม่สำเร็จ",
        OperationCanceledException => read ? "หยุดอ่านต้นฉบับแล้ว" : "หยุดตรวจจับแล้ว",
        _ => $"ตัวประมวลผลทำงานไม่สำเร็จ ({error.GetType().Name})"
    };
    var payload = read && error is OcrException && error.GetType().FullName == "Moxzk.Desktop.Ocr.OneOcrSetupException"
        ? JsonSerializer.SerializeToUtf8Bytes(new { Version = version, Error = message, ErrorCode = "one_ocr_setup_required" }, json)
        : JsonSerializer.SerializeToUtf8Bytes(new { Version = version, Error = message }, json);
    await File.WriteAllBytesAsync(replyPath, payload);
    return 1;
}

static bool ValidPage(int width, int height) => width > 0 && height > 0 && (long)width * height <= 32_000_000;

static T Invoke<T>(Type type, string method, params object[] arguments)
{
    var signature = arguments.Select(value => value.GetType()).ToArray();
    var entry = type.GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic, null, signature, null)
        ?? throw new MissingMethodException(type.FullName, method);
    return (T)entry.Invoke(null, arguments)!;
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
sealed record ReadRequest(int Version, int Width, int Height, Bounds Region, TextRegionKind Kind,
    ReadingEngine Reader, TextPoint[]? TextShape);

sealed record Bounds(int X, int Y, int Width, int Height)
{
    public bool Within(int width, int height) =>
        X >= 0 && Y >= 0 && Width > 0 && Height > 0 && (long)X + Width <= width && (long)Y + Height <= height;

    public bool Contains(Bounds other) =>
        other.X >= X && other.Y >= Y && (long)other.X + other.Width <= (long)X + Width &&
        (long)other.Y + other.Height <= (long)Y + Height;

    public bool Contains(TextPoint point) =>
        double.IsFinite(point.X) && double.IsFinite(point.Y) &&
        point.X >= X && point.X <= (long)X + Width && point.Y >= Y && point.Y <= (long)Y + Height;
}

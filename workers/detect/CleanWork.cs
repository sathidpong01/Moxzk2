using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using SkiaSharp;

internal static class CleanWork
{
    private const int MaxCropEdge = 1024;
    private const int MaxCropBytes = 8 * 1024 * 1024;
    private const int MaxPatchBytes = 4 * 1024 * 1024;
    private const int MaxInputBytes = 64 * 1024 * 1024;

    private static readonly MethodInfo GenerateDetected = typeof(LocalClean).GetMethod(
        "GenerateForDetectedTextAsync", BindingFlags.Static | BindingFlags.NonPublic,
        [typeof(CleanArea), typeof(SourceRegion), typeof(byte[]), typeof(CancellationToken), typeof(bool)])
        ?? throw new MissingMethodException(typeof(LocalClean).FullName, "GenerateForDetectedTextAsync");
    private static readonly PropertyInfo BackendProperty = typeof(CleanResult).GetProperty(
        "Backend", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new MissingMemberException(typeof(CleanResult).FullName, "Backend");

    public static async Task RunAsync(byte[] input, string requestPath, string imagePath, string replyPath,
        int version, JsonSerializerOptions json, CancellationToken token)
    {
        var request = JsonSerializer.Deserialize<CleanRequest>(input, json);
        if (request is null || request.Version != version || request.Operation is not { } operation ||
            !Enum.IsDefined(operation))
            throw new CleanException("คำขอลบข้อความไม่ถูกต้อง");
        if (operation is CleanOperation.CheckModels or CleanOperation.InstallModel)
        {
            var model = JsonSerializer.Deserialize<ModelRequest>(input, json)!;
            var models = await ModelWork.RunAsync(operation == CleanOperation.InstallModel, model, imagePath, token);
            await File.WriteAllBytesAsync(replyPath, JsonSerializer.SerializeToUtf8Bytes(
                new { Version = version, Models = models }, json), token);
            return;
        }
        if (operation == CleanOperation.ProbeGpu)
        {
            var gpu = await CleanGpu.ProbeAsync(token);
            await File.WriteAllBytesAsync(replyPath, JsonSerializer.SerializeToUtf8Bytes(
                new { Version = version, Gpu = gpu }, json), token);
            return;
        }
        if (!Enum.IsDefined(request.Kind) ||
            request.Width < 1 || request.Height < 1 || (long)request.Width * request.Height > 32_000_000 ||
            request.Region is not { } box || !box.Within(request.Width, request.Height) ||
            request.Balloon is { } balloon && (!balloon.Within(request.Width, request.Height) || !balloon.Contains(box)) ||
            request.TextShape is { } points && (request.Kind is TextRegionKind.Unknown or TextRegionKind.Balloon ||
                points.Length != 4 || points.Any(point => !box.Contains(point))))
            throw new CleanException("ข้อมูลกรอบสำหรับลบข้อความไม่ถูกต้อง");

        var region = new SourceRegion(Guid.NewGuid(), box.X, box.Y, box.Width, box.Height)
        {
            Kind = request.Kind,
            Balloon = request.Balloon is { } owner ? new(owner.X, owner.Y, owner.Width, owner.Height) : null,
            TextShape = request.TextShape is [var a, var b, var c, var d] ? new(a, b, c, d) : null
        };

        if (operation == CleanOperation.Prepare)
        {
            if (request.Area is not null)
                throw new CleanException("การเตรียมพื้นที่ต้องใช้ภาพต้นฉบับ");
            var artwork = await ReadSizedAsync(imagePath, MaxInputBytes, token);
            var patches = await ReadPatchesAsync(request, requestPath, token);
            var page = new PageDocument(Guid.NewGuid(), "artwork", artwork, request.Width, request.Height, [])
            {
                Patches = patches
            };
            var prepared = await LocalClean.PrepareAsync(page, region, token);
            var bounds = new Bounds(prepared.X, prepared.Y, prepared.Width, prepared.Height);
            await File.WriteAllBytesAsync(Path.ChangeExtension(replyPath, ".png"), prepared.Image, token);
            await File.WriteAllBytesAsync(replyPath, JsonSerializer.SerializeToUtf8Bytes(
                new { Version = version, Area = bounds }, json), token);
            return;
        }

        if (request.Patches is not null || request.Area is not { } area ||
            !area.Within(request.Width, request.Height) || !area.Contains(box) ||
            area.Width > MaxCropEdge || area.Height > MaxCropEdge)
            throw new CleanException("ขนาดพื้นที่ลบข้อความไม่ถูกต้อง");

        var image = await ReadSizedAsync(imagePath, MaxCropBytes, token);
        CheckPngDimensions(image, area);
        var crop = new CleanArea(area.X, area.Y, area.Width, area.Height, image);
        if (operation == CleanOperation.Suggest)
        {
            var useGpu = await CleanGpu.ReadyAsync(token);
            var suggestion = await CleanMaskSuggestion.CreateAsync(crop, region, token, useGpu);
            await File.WriteAllBytesAsync(Path.ChangeExtension(replyPath, ".mask"), suggestion, token);
            await File.WriteAllBytesAsync(replyPath, JsonSerializer.SerializeToUtf8Bytes(
                new { Version = version, Area = area,
                    Backend = useGpu && CleanGpu.UsedGpu ? "gpu" : "cpu", Gpu = CleanGpu.Preferred ? CleanGpu.Info() : null }, json), token);
            return;
        }

        var size = area.Width * area.Height;
        var mask = await ReadSizedAsync(Path.ChangeExtension(requestPath, ".mask"), size, token);
        if (mask.Length != size || mask.Any(value => value is not (0 or 255)) || !mask.Contains((byte)255))
            throw new CleanException("ระบายพื้นที่ที่ต้องการลบก่อนสร้างตัวอย่าง · ข้อมูลมาสก์ต้องตรงกับขนาดภาพ");

        await CleanGpu.ReadyAsync(token);
        CleanResult result;
        if (operation == CleanOperation.Detected)
        {
            // This entry point retains the original flat fill, adaptive crop and full-context fallback.
            result = await (Task<CleanResult>)GenerateDetected.Invoke(null, [crop, region, mask, token, true])!;
        }
        else
        {
            try
            {
                await LocalClean.EnsureModelAsync(null, token);
            }
            catch (Exception error) when (error is CleanException or IOException or UnauthorizedAccessException or HttpRequestException)
            {
                token.ThrowIfCancellationRequested();
                throw new CleanSetupException(error is CleanException ? error.Message :
                    "เตรียมโมเดลลบข้อความไม่สำเร็จ · ตรวจอินเทอร์เน็ตและพื้นที่ว่าง แล้วลองใหม่", error);
            }

            try
            {
                result = await LocalClean.GenerateAsync(crop, mask, token);
            }
            catch (CleanException error) when (!File.Exists(LocalClean.ModelPath))
            {
                throw new CleanSetupException(error.Message, error);
            }
        }
        var backend = BackendProperty.GetValue(result) ?? throw new CleanException("ตัวประมวลผลไม่แจ้งวิธีลบข้อความ");
        await File.WriteAllBytesAsync(Path.ChangeExtension(replyPath, ".patch.png"), result.Patch.Image, token);
        await File.WriteAllBytesAsync(Path.ChangeExtension(replyPath, ".png"), result.Preview, token);
        var resultArea = new Bounds(result.Patch.X, result.Patch.Y, result.Patch.Width, result.Patch.Height);
        await File.WriteAllBytesAsync(replyPath, JsonSerializer.SerializeToUtf8Bytes(
            new { Version = version, Area = resultArea, Backend = backend, Gpu = CleanGpu.Preferred ? CleanGpu.Info() : null }, json), token);
    }

    private static async Task<ImmutableArray<CleanPatch>> ReadPatchesAsync(CleanRequest request,
        string requestPath, CancellationToken token)
    {
        var bounds = request.Patches ?? [];
        if (bounds.Length > 512)
            throw new CleanException("จำนวนชั้นแก้ภาพเกินขอบเขต");
        var patches = ImmutableArray.CreateBuilder<CleanPatch>(bounds.Length);
        var remainingBytes = MaxInputBytes;
        for (var index = 0; index < bounds.Length; index++)
        {
            var patch = bounds[index];
            if (patch is null || !patch.Within(request.Width, request.Height) ||
                patch.Width > MaxCropEdge || patch.Height > MaxCropEdge)
                throw new CleanException("ขนาดชั้นแก้ภาพไม่ถูกต้อง");
            var path = Path.ChangeExtension(requestPath, $".patch-{index}.png");
            var png = await ReadSizedAsync(path, Math.Min(remainingBytes, MaxPatchBytes), token);
            CheckPngDimensions(png, patch);
            remainingBytes -= png.Length;
            patches.Add(new CleanPatch(Guid.NewGuid(), patch.X, patch.Y, patch.Width, patch.Height, png));
        }
        return patches.MoveToImmutable();
    }

    private static void CheckPngDimensions(byte[] png, Bounds bounds)
    {
        using var stream = new SKMemoryStream(png);
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png ||
            codec.Info.Width != bounds.Width || codec.Info.Height != bounds.Height)
            throw new CleanException("รูปแบบหรือขนาดภาพพื้นที่ลบข้อความไม่ถูกต้อง");
    }

    private static async Task<byte[]> ReadSizedAsync(string path, int max, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        if (stream.Length < 1 || stream.Length > max)
            throw new CleanException("ขนาดข้อมูลลบข้อความเกินขอบเขต");
        var bytes = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(bytes, token);
        return bytes;
    }

    private enum CleanOperation { Prepare, Suggest, Manual, Detected, ProbeGpu, CheckModels, InstallModel }
    private sealed record CleanRequest(int Version, CleanOperation? Operation, int Width, int Height,
        Bounds Region, TextRegionKind Kind, Bounds? Balloon, TextPoint[]? TextShape, Bounds? Area, Bounds?[]? Patches);
}

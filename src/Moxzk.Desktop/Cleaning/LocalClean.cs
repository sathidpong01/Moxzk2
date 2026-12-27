using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using SkiaSharp;
using Moxzk.Desktop.Processing.Gpu;

namespace Moxzk.Desktop.Cleaning;

public sealed class CleanException(string message, Exception? inner = null) : Exception(message, inner);
public sealed record CleanArea(int X, int Y, int Width, int Height, byte[] Image);
internal enum CleanBackend { FlatFill, Gpu, Cpu }
public sealed record CleanResult(CleanPatch Patch, byte[] Preview)
{
    internal CleanBackend Backend { get; init; }
    internal bool FellBackToCpu { get; init; }
}

public static class LocalClean
{
    internal static readonly System.Diagnostics.ActivitySource Trace = new("Moxzk.Clean");
    private static readonly SerializedModel<InferenceSession> Model = new();
    internal static void ReleaseResources() { Model.Dispose(); SkiaBuffers.ReleaseResources(); }
    internal static bool ReleaseCachedModel() => Model.TryReleaseCache();

    public const string ModelHash = "DE31FFA5BA26916B8EA35319F6C12151FF9654D4261BCCF0583A69BB095315F9";
    public const string ModelUrl = "https://huggingface.co/ogkalu/lama-manga-onnx-dynamic/resolve/ee4ed4a8447b6730fc41d34f90876b6c48af925a/lama-manga-dynamic.onnx";
    public static string ModelPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moxzk", "Avalonia", "models", "lama-manga-dynamic.onnx");
    private static readonly HttpClient Download = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20), PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromMinutes(15) };

    public static async Task EnsureModelAsync(IProgress<double>? progress, CancellationToken token)
    {
        if (File.Exists(ModelPath)) return;
        using var response = await Download.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await InstallModelAsync(input, progress, token).ConfigureAwait(false);
    }

    public static Task InstallModelAsync(Stream input, IProgress<double>? progress, CancellationToken token) =>
        VerifiedFile.InstallAsync(
            ModelPath,
            206291843,
            ModelHash,
            input,
            progress,
            "ไฟล์โมเดลมีขนาดไม่ถูกต้อง",
            "ตรวจสอบโมเดลไม่ผ่าน · ดาวน์โหลดใหม่ได้ โดยงานเดิมยังอยู่",
            msg => new CleanException(msg),
            token);

    private static (int X, int Y, int Right, int Bottom) CropBounds(PageDocument page, SourceRegion region)
    {
        var x = Math.Max(0, (int)Math.Floor(region.X) - 96);
        var y = Math.Max(0, (int)Math.Floor(region.Y) - 96);
        var right = Math.Min(page.PixelWidth, (int)Math.Ceiling(region.X + region.Width) + 96);
        var bottom = Math.Min(page.PixelHeight, (int)Math.Ceiling(region.Y + region.Height) + 96);
        return (x, y, right, bottom);
    }

    internal static bool HasReplacement(PageDocument page, SourceRegion region) =>
        !string.IsNullOrWhiteSpace(region.Source) && region.TextId is { } id &&
        page.Texts.Any(t => t.Id == id && !string.IsNullOrWhiteSpace(t.Text));

    internal static bool NeedsClean(PageDocument page, SourceRegion region) =>
        region.Kind != TextRegionKind.BackgroundText && HasReplacement(page, region) && !HasMatchingPatch(page, region);

    // Existing projects store patch bounds, not the source ID. Prefer keeping a possible manual repair.
    internal static bool HasMatchingPatch(PageDocument page, SourceRegion region)
    {
        var (x, y, right, bottom) = CropBounds(page, region);
        return page.Patches.Any(p => p.X == x && p.Y == y && p.Width == right - x && p.Height == bottom - y);
    }

    public static Task<CleanArea> PrepareAsync(PageDocument page, SourceRegion region, CancellationToken token = default) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (page.Artwork.Length is < 1 or > 64 * 1024 * 1024 || page.PixelWidth < 1 || page.PixelHeight < 1 || (long)page.PixelWidth * page.PixelHeight > 32_000_000 ||
            !double.IsFinite(region.X) || !double.IsFinite(region.Y) || !double.IsFinite(region.Width) || !double.IsFinite(region.Height) ||
            region.X < 0 || region.Y < 0 || region.Width < 1 || region.Height < 1 || region.X + region.Width > page.PixelWidth || region.Y + region.Height > page.PixelHeight)
            throw new CleanException("ภาพหรือกรอบต้นฉบับไม่ถูกต้อง");
        var (x, y, right, bottom) = CropBounds(page, region);
        if (right <= x || bottom <= y || right - x > 1024 || bottom - y > 1024)
            throw new CleanException("พื้นที่ใหญ่เกินไป · แบ่งกรอบต้นฉบับให้เล็กลงก่อนลบข้อความ (รวมบริบทรอบกรอบไม่เกิน 1024 px)");
        using var crop = SkiaBuffers.CropPageWithPatches(page, x, y, right, bottom, token);
        using var png = crop.Encode(SKEncodedImageFormat.Png, 100);
        return new CleanArea(x, y, crop.Width, crop.Height, png.ToArray());
    }, token);

    public static Task<CleanResult> GenerateAsync(CleanArea area, byte[] mask, CancellationToken token = default) =>
        GenerateAsync(area, mask, token, includePreview: true, predecodedSource: null);

    internal static async Task<CleanResult> GenerateAsync(CleanArea area, byte[] mask, CancellationToken token,
        bool includePreview, SKBitmap? predecodedSource)
    {
        token.ThrowIfCancellationRequested();
        var attemptGpu = !GpuWorker.IsWorker && GpuAcceleration.Enabled &&
            area.Width is >= 1 and <= 1024 && area.Height is >= 1 and <= 1024 &&
            mask.Length == area.Width * area.Height && mask.Any(v => v != 0);
        if (attemptGpu && await GpuAcceleration.TryAsync(new("clean", area, Mask: mask), token).ConfigureAwait(false) is { Clean: { } result })
            return result with { Backend = CleanBackend.Gpu };
        var local = await GenerateLocalAsync(area, mask, token, includePreview, predecodedSource).ConfigureAwait(false);
        return local with { Backend = CleanBackend.Cpu, FellBackToCpu = attemptGpu };
    }

    internal static async Task<CleanResult> GenerateForDetectedTextAsync(CleanArea area, SourceRegion region, byte[] mask, CancellationToken token,
        bool adaptContext = true, bool includePreview = true, SKBitmap? predecodedSource = null)
    {
        using var decoded = predecodedSource is null ? SkiaBuffers.DecodeBitmap(area.Image) : null;
        var source = predecodedSource ?? decoded;
        if (region.Balloon is not null)
        {
            using var flat = Trace.StartActivity("flat");
            if (await Task.Run(() => FlatBalloonFill.TryCreate(area, region, mask, token, includePreview, source), token).ConfigureAwait(false) is { } filled)
                return filled with { Backend = CleanBackend.FlatFill };
        }
        using var lama = Trace.StartActivity("lama");
        await EnsureModelAsync(null, token).ConfigureAwait(false);
        if (adaptContext && await Task.Run(() => CleanInferenceCrop.TryCreate(area, region, mask, token, source), token).ConfigureAwait(false) is { } crop)
        {
            try
            {
                using var cropBitmap = SkiaBuffers.DecodeBitmap(crop.Area.Image);
                var result = await GenerateAsync(crop.Area, crop.Mask, token, includePreview: false, predecodedSource: cropBitmap).ConfigureAwait(false);
                return await Task.Run(() => CleanInferenceCrop.Expand(area, result, includePreview, source), token).ConfigureAwait(false);
            }
            catch (CleanException) { token.ThrowIfCancellationRequested(); }
        }
        return await GenerateAsync(area, mask, token, includePreview, source).ConfigureAwait(false);
    }

    internal static SKBitmap Composite(SKBitmap source, SKBitmap patch, int x = 0, int y = 0)
    {
        var composite = new SKBitmap(source.Width, source.Height);
        try
        {
            using var canvas = new SKCanvas(composite);
            canvas.Clear(SKColors.Transparent);
            canvas.DrawBitmap(source, 0, 0);
            canvas.DrawBitmap(patch, x, y);
            return composite;
        }
        catch { composite.Dispose(); throw; }
    }

    internal static CleanResult CreateResult(CleanArea area, SKBitmap source, SKBitmap patch, bool includePreview = true)
    {
        using var composite = includePreview ? Composite(source, patch) : null;
        return EncodeResult(area, patch, composite);
    }

    internal static CleanResult EncodeResult(CleanArea area, SKBitmap patch, SKBitmap? composite)
    {
        using var png = patch.Encode(SKEncodedImageFormat.Png, 100);
        using var preview = composite?.Encode(SKEncodedImageFormat.Png, 100);
        return new(new CleanPatch(Guid.NewGuid(), area.X, area.Y, area.Width, area.Height, png.ToArray()), preview?.ToArray() ?? []);
    }

    private static Task<CleanResult> GenerateLocalAsync(CleanArea area, byte[] mask, CancellationToken token,
        bool includePreview = true, SKBitmap? predecodedSource = null) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (area.Width is < 1 or > 1024 || area.Height is < 1 or > 1024 || mask.Length != area.Width * area.Height || !mask.Any(v => v != 0))
            throw new CleanException("ระบายพื้นที่ที่ต้องการลบก่อนสร้างตัวอย่าง");
        try
        {
            if (!File.Exists(ModelPath)) throw new FileNotFoundException("Missing LaMa model.", ModelPath);
            if (!VerifiedFile.Verify(ModelPath, 206291843, ModelHash))
            {
                File.Delete(ModelPath);
                throw new CleanException("ตรวจสอบโมเดลไม่ผ่าน · กดดาวน์โหลดและสร้างตัวอย่างใหม่ งานเดิมยังอยู่");
            }
            token.ThrowIfCancellationRequested();
            using var decoded = predecodedSource is null ? SkiaBuffers.DecodeBitmap(area.Image) : null;
            var source = predecodedSource ?? decoded ?? throw new CleanException("อ่านพื้นที่ลบข้อความ ไม่ได้");
            if (source.Width != area.Width || source.Height != area.Height) throw new CleanException("ขนาดพื้นที่ลบข้อความ ไม่ถูกต้อง");
            var width = CleanInferenceCrop.PaddedSize(area.Width);
            var height = CleanInferenceCrop.PaddedSize(area.Height);
            var plane = height * width;
            var image = new DenseTensor<float>(new[] { 1, 3, height, width });
            var inputMask = new DenseTensor<float>(new[] { 1, 1, height, width });
            var imgSpan = image.Buffer.Span;
            var rOut = imgSpan[..plane];
            var gOut = imgSpan.Slice(plane, plane);
            var bOut = imgSpan.Slice(plane * 2, plane);
            var mOut = inputMask.Buffer.Span;
            const float inv255 = 1f / 255f;
            if (source.ColorType == SKColorType.Bgra8888)
            {
                var srcSpan = source.GetPixelSpan();
                var srcRowBytes = source.RowBytes;
                for (var y = 0; y < height; y++)
                {
                    var sy = Math.Min(y, area.Height - 1);
                    var srcRow = srcSpan.Slice(sy * srcRowBytes, area.Width * 4);
                    var maskRow = mask.AsSpan(sy * area.Width, area.Width);
                    var dstOffset = y * width;
                    for (var x = 0; x < width; x++)
                    {
                        var sx = Math.Min(x, area.Width - 1);
                        var px = sx * 4;
                        var dst = dstOffset + x;
                        bOut[dst] = srcRow[px] * inv255;
                        gOut[dst] = srcRow[px + 1] * inv255;
                        rOut[dst] = srcRow[px + 2] * inv255;
                        mOut[dst] = maskRow[sx] > 0 ? 1f : 0f;
                    }
                }
            }
            else
            {
                for (var y = 0; y < height; y++)
                {
                    var sy = Math.Min(y, area.Height - 1);
                    var dstOffset = y * width;
                    for (var x = 0; x < width; x++)
                    {
                        var sx = Math.Min(x, area.Width - 1);
                        var c = source.GetPixel(sx, sy);
                        var dst = dstOffset + x;
                        rOut[dst] = c.Red * inv255;
                        gOut[dst] = c.Green * inv255;
                        bOut[dst] = c.Blue * inv255;
                        mOut[dst] = mask[sy * area.Width + sx] > 0 ? 1f : 0f;
                    }
                }
            }
            return Model.Run(ModelHash, () =>
            {
                using var options = new SessionOptions { IntraOpNumThreads = SkiaBuffers.CpuThreads };
                GpuWorker.Configure(options, "clean");
                return new InferenceSession(ModelPath, options);
            }, session =>
            {
                token.ThrowIfCancellationRequested();
                using var run = new RunOptions();
                using var cancellation = token.Register(() => run.Terminate = true);
                using var inference = Trace.StartActivity("inferenceAndCompose");
                using var output = session.Run(new[] { NamedOnnxValue.CreateFromTensor("image", image), NamedOnnxValue.CreateFromTensor("mask", inputMask) }, session.OutputNames, run);
                token.ThrowIfCancellationRequested();
                var tensor = output.First().AsTensor<float>();
                if (!tensor.Dimensions.SequenceEqual(new[] { 1, 3, height, width })) throw new CleanException("ขนาดผลการลบข้อความ ไม่ตรงกับพื้นที่");
                using var patch = new SKBitmap(area.Width, area.Height);
                if (patch.ColorType == SKColorType.Bgra8888 && tensor is DenseTensor<float> dense)
                {
                    var outSpan = dense.Buffer.Span;
                    var outR = outSpan[..plane];
                    var outG = outSpan.Slice(plane, plane);
                    var outB = outSpan.Slice(plane * 2, plane);
                    var dstSpan = System.Runtime.InteropServices.MemoryMarshal.AsBytes(patch.GetPixelSpan());
                    var dstRowBytes = patch.RowBytes;
                    dstSpan.Clear();
                    for (var y = 0; y < area.Height; y++)
                    {
                        var maskRow = mask.AsSpan(y * area.Width, area.Width);
                        var dstRow = dstSpan.Slice(y * dstRowBytes, area.Width * 4);
                        var srcOffset = y * width;
                        for (var x = 0; x < area.Width; x++)
                        {
                            if (maskRow[x] == 0) continue;
                            var si = srcOffset + x;
                            var px = x * 4;
                            dstRow[px] = Channel(outB[si]);
                            dstRow[px + 1] = Channel(outG[si]);
                            dstRow[px + 2] = Channel(outR[si]);
                            dstRow[px + 3] = 255;
                        }
                    }
                }
                else
                {
                    patch.Erase(SKColors.Transparent);
                    for (var y = 0; y < area.Height; y++)
                    for (var x = 0; x < area.Width; x++)
                        if (mask[y * area.Width + x] != 0)
                            patch.SetPixel(x, y, new SKColor(Channel(tensor[0, 0, y, x]), Channel(tensor[0, 1, y, x]), Channel(tensor[0, 2, y, x])));
                }
                token.ThrowIfCancellationRequested();
                return CreateResult(area, source, patch, includePreview);
            }, token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OnnxRuntimeException or DllNotFoundException or TypeInitializationException)
        {
            token.ThrowIfCancellationRequested();
            throw new CleanException("สร้างตัวอย่างภาพหลังลบข้อความ ไม่สำเร็จ · ตรวจโมเดลและลองพื้นที่เล็กลง งานเดิมยังอยู่", ex);
        }
    }, token);

    private static byte Channel(float value) => float.IsFinite(value) ? (byte)Math.Clamp(value * 255, 0, 255) : throw new CleanException("โมเดลส่งค่าสีที่ไม่ถูกต้อง");
}

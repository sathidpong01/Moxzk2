using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Moxzk.Desktop.Editing;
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
    private static readonly SerializedModel<InferenceSession> Model = new();
    internal static void ReleaseResources() => Model.Dispose();
    internal static bool ReleaseCachedModel() => Model.TryReleaseCache();

    public const string ModelHash = "DE31FFA5BA26916B8EA35319F6C12151FF9654D4261BCCF0583A69BB095315F9";
    public const string ModelUrl = "https://huggingface.co/ogkalu/lama-manga-onnx-dynamic/resolve/ee4ed4a8447b6730fc41d34f90876b6c48af925a/lama-manga-dynamic.onnx";
    public static string ModelPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moxzk", "Avalonia", "models", "lama-manga-dynamic.onnx");
    private static readonly HttpClient Download = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = TimeSpan.FromMinutes(15) };

    public static async Task EnsureModelAsync(IProgress<double>? progress, CancellationToken token)
    {
        if (File.Exists(ModelPath)) return;
        using var response = await Download.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await InstallModelAsync(input, progress, token).ConfigureAwait(false);
    }

    public static async Task InstallModelAsync(Stream input, IProgress<double>? progress, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath)!);
        await AtomicFile.WriteAsync(ModelPath, async (stream, ct) =>
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920]; long total = 0; int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > 206291843) throw new CleanException("ไฟล์โมเดลมีขนาดไม่ถูกต้อง");
                hash.AppendData(buffer, 0, read);
                await stream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                progress?.Report(total / 206291843.0);
            }
            if (total != 206291843 || Convert.ToHexString(hash.GetHashAndReset()) != ModelHash)
                throw new CleanException("ตรวจสอบโมเดลไม่ผ่าน · ดาวน์โหลดใหม่ได้ โดยงานเดิมยังอยู่");
        }, token).ConfigureAwait(false);
    }

    private static (int X, int Y, int Right, int Bottom) CropBounds(PageDocument page, SourceRegion region)
    {
        var x = Math.Max(0, (int)Math.Floor(region.X) - 96);
        var y = Math.Max(0, (int)Math.Floor(region.Y) - 96);
        var right = Math.Min(page.PixelWidth, (int)Math.Ceiling(region.X + region.Width) + 96);
        var bottom = Math.Min(page.PixelHeight, (int)Math.Ceiling(region.Y + region.Height) + 96);
        return (x, y, right, bottom);
    }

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
        using var stream = new SKMemoryStream(page.Artwork.ToArray());
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info.Width != page.PixelWidth || codec.Info.Height != page.PixelHeight) throw new CleanException("อ่านภาพหรือขนาดภาพต้นฉบับไม่ได้");
        using var original = SKBitmap.Decode(codec) ?? throw new CleanException("อ่านภาพต้นฉบับไม่ได้");
        using var crop = new SKBitmap(right - x, bottom - y);
        using (var canvas = new SKCanvas(crop))
        {
            canvas.Clear(SKColors.White);
            canvas.Translate(-x, -y);
            canvas.DrawBitmap(original, 0, 0);
            foreach (var patch in page.Patches)
            {
                token.ThrowIfCancellationRequested();
                using var image = SKBitmap.Decode(patch.Image.ToArray()) ?? throw new CleanException("อ่านชั้นแก้ภาพไม่ได้");
                canvas.DrawBitmap(image, patch.X, patch.Y);
            }
        }
        using var png = crop.Encode(SKEncodedImageFormat.Png, 100);
        return new CleanArea(x, y, crop.Width, crop.Height, png.ToArray());
    }, token);

    public static async Task<CleanResult> GenerateAsync(CleanArea area, byte[] mask, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var attemptGpu = !GpuWorker.IsWorker && GpuAcceleration.Enabled &&
            area.Width is >= 1 and <= 1024 && area.Height is >= 1 and <= 1024 &&
            mask.Length == area.Width * area.Height && mask.Any(v => v != 0);
        if (attemptGpu && await GpuAcceleration.TryAsync(new("clean", area, Mask: mask), token).ConfigureAwait(false) is { Clean: { } result })
            return result with { Backend = CleanBackend.Gpu };
        var local = await GenerateLocalAsync(area, mask, token).ConfigureAwait(false);
        return local with { Backend = CleanBackend.Cpu, FellBackToCpu = attemptGpu };
    }

    internal static async Task<CleanResult> GenerateForDetectedTextAsync(CleanArea area, SourceRegion region, byte[] mask, CancellationToken token,
        bool adaptContext = true)
    {
        if (region.Balloon is not null &&
            await Task.Run(() => FlatBalloonFill.TryCreate(area, region, mask, token), token).ConfigureAwait(false) is { } filled)
            return filled with { Backend = CleanBackend.FlatFill };
        await EnsureModelAsync(null, token).ConfigureAwait(false);
        if (adaptContext && await Task.Run(() => CleanInferenceCrop.TryCreate(area, region, mask, token), token).ConfigureAwait(false) is { } crop)
        {
            try
            {
                var result = await GenerateAsync(crop.Area, crop.Mask, token).ConfigureAwait(false);
                return await Task.Run(() => CleanInferenceCrop.Expand(area, result), token).ConfigureAwait(false);
            }
            catch (CleanException) { token.ThrowIfCancellationRequested(); }
        }
        return await GenerateAsync(area, mask, token).ConfigureAwait(false);
    }

    internal static CleanResult CreateResult(CleanArea area, SKBitmap source, SKBitmap patch)
    {
        using var png = patch.Encode(SKEncodedImageFormat.Png, 100);
        using var composite = new SKBitmap(area.Width, area.Height);
        using (var canvas = new SKCanvas(composite))
        { canvas.DrawBitmap(source, 0, 0); canvas.DrawBitmap(patch, 0, 0); }
        using var preview = composite.Encode(SKEncodedImageFormat.Png, 100);
        return new(new CleanPatch(Guid.NewGuid(), area.X, area.Y, area.Width, area.Height, png.ToArray()), preview.ToArray());
    }

    private static Task<CleanResult> GenerateLocalAsync(CleanArea area, byte[] mask, CancellationToken token) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (area.Width is < 1 or > 1024 || area.Height is < 1 or > 1024 || mask.Length != area.Width * area.Height || !mask.Any(v => v != 0))
            throw new CleanException("ระบายพื้นที่ที่ต้องการลบก่อนสร้างตัวอย่าง");
        try
        {
            bool valid;
            using (var file = File.OpenRead(ModelPath)) valid = Convert.ToHexString(SHA256.HashData(file)) == ModelHash;
            if (!valid)
            {
                File.Delete(ModelPath);
                throw new CleanException("ตรวจสอบโมเดลไม่ผ่าน · กดดาวน์โหลดและสร้างตัวอย่างใหม่ งานเดิมยังอยู่");
            }
            token.ThrowIfCancellationRequested();
            using var source = SKBitmap.Decode(area.Image) ?? throw new CleanException("อ่านพื้นที่ลบข้อความ ไม่ได้");
            if (source.Width != area.Width || source.Height != area.Height) throw new CleanException("ขนาดพื้นที่ลบข้อความ ไม่ถูกต้อง");
            var width = CleanInferenceCrop.PaddedSize(area.Width);
            var height = CleanInferenceCrop.PaddedSize(area.Height);
            var image = new DenseTensor<float>(new[] { 1, 3, height, width });
            var inputMask = new DenseTensor<float>(new[] { 1, 1, height, width });
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var sx = Math.Min(x, area.Width - 1); var sy = Math.Min(y, area.Height - 1);
                var c = source.GetPixel(sx, sy);
                image[0, 0, y, x] = c.Red / 255f; image[0, 1, y, x] = c.Green / 255f; image[0, 2, y, x] = c.Blue / 255f;
                inputMask[0, 0, y, x] = mask[sy * area.Width + sx] > 0 ? 1 : 0;
            }
            return Model.Run(ModelHash, () =>
            {
                using var options = new SessionOptions { IntraOpNumThreads = 4 };
                GpuWorker.Configure(options, "clean");
                return new InferenceSession(ModelPath, options);
            }, session =>
            {
                token.ThrowIfCancellationRequested();
                using var run = new RunOptions();
                using var cancellation = token.Register(() => run.Terminate = true);
                using var output = session.Run(new[] { NamedOnnxValue.CreateFromTensor("image", image), NamedOnnxValue.CreateFromTensor("mask", inputMask) }, session.OutputNames, run);
                token.ThrowIfCancellationRequested();
                var tensor = output.First().AsTensor<float>();
                if (!tensor.Dimensions.SequenceEqual(new[] { 1, 3, height, width })) throw new CleanException("ขนาดผลการลบข้อความ ไม่ตรงกับพื้นที่");
                using var patch = new SKBitmap(area.Width, area.Height);
                patch.Erase(SKColors.Transparent);
                for (var y = 0; y < area.Height; y++)
                for (var x = 0; x < area.Width; x++)
                    if (mask[y * area.Width + x] != 0)
                        patch.SetPixel(x, y, new SKColor(Channel(tensor[0, 0, y, x]), Channel(tensor[0, 1, y, x]), Channel(tensor[0, 2, y, x])));
                token.ThrowIfCancellationRequested();
                return CreateResult(area, source, patch);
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

using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Processing.Gpu;
using SkiaSharp;

namespace Moxzk.Desktop.Cleaning;

internal sealed record PageSegmentationMap(int PageWidth, int PageHeight, int MapWidth, int MapHeight, byte[] Map)
{
    internal float Sample(int pageX, int pageY)
    {
        if (MapWidth < 1 || MapHeight < 1 || PageWidth < 1 || PageHeight < 1 || Map.Length != MapWidth * MapHeight)
            return 0f;
        var sx = Math.Clamp((pageX + 0.5f) * MapWidth / PageWidth - 0.5f, 0f, MapWidth - 1);
        var sy = Math.Clamp((pageY + 0.5f) * MapHeight / PageHeight - 0.5f, 0f, MapHeight - 1);
        var x0 = (int)Math.Floor(sx);
        var y0 = (int)Math.Floor(sy);
        var x1 = Math.Min(MapWidth - 1, x0 + 1);
        var y1 = Math.Min(MapHeight - 1, y0 + 1);
        var fx = sx - x0;
        var fy = sy - y0;
        var v00 = Map[y0 * MapWidth + x0];
        var v10 = Map[y0 * MapWidth + x1];
        var v01 = Map[y1 * MapWidth + x0];
        var v11 = Map[y1 * MapWidth + x1];
        var v0 = v00 + (v10 - v00) * fx;
        var v1 = v01 + (v11 - v01) * fx;
        return (v0 + (v1 - v0) * fy) * (1f / 255f);
    }
}

public static class TextSegmenter
{
    private const int InputSize = 1024;
    private static readonly SerializedModel<InferenceSession> Model = new();
    internal static void ReleaseResources() => Model.Dispose();
    internal static bool ReleaseCachedModel() => Model.TryReleaseCache();

    public const long ModelSize = 94669756;
    public const string ModelHash = "1A86ACE74961413CBD650002E7BB4DCEC4980FFA21B2F19B86933372071D718F";
    public const string ModelUrl = "https://huggingface.co/mayocream/comic-text-detector-onnx/resolve/a5d67ec772adef819ef5b0e7aa701fcf4c8bf74a/comic-text-detector.onnx";
    public static string ModelPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moxzk", "Avalonia", "models", "comic-text-detector.onnx");
    private static readonly HttpClient Download = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20), PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromMinutes(15) };

    public static bool IsInstalled
    {
        get
        {
            var path = ModelPath;
            return File.Exists(path) && new FileInfo(path).Length == ModelSize;
        }
    }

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
            ModelSize,
            ModelHash,
            input,
            progress,
            "ไฟล์โมเดลแยกพิกเซลข้อความมีขนาดไม่ถูกต้อง",
            "ตรวจสอบโมเดลแยกพิกเซลข้อความไม่ผ่าน · ดาวน์โหลดใหม่ได้ โดยงานเดิมยังอยู่",
            msg => new CleanException(msg),
            token);

    internal static async Task<PageSegmentationMap?> SegmentPageAsync(PageDocument page, SKBitmap? predecodedPage, CancellationToken token, bool allowGpu = true)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(ModelPath)) return null;
        if (!VerifiedFile.Verify(ModelPath, ModelSize, ModelHash))
        {
            File.Delete(ModelPath);
            throw new CleanException("ตรวจสอบโมเดลแยกพิกเซลข้อความไม่ผ่าน · ดาวน์โหลดใหม่ได้ โดยงานเดิมยังอยู่");
        }
        if (allowGpu && !GpuWorker.IsWorker && GpuAcceleration.Enabled &&
            page.Artwork.Length is >= 1 and <= 32 * 1024 * 1024 &&
            page.PixelWidth >= 1 && page.PixelHeight >= 1 && (long)page.PixelWidth * page.PixelHeight <= 32_000_000)
        {
            var request = new GpuRequest("seg-page", Seg: new GpuSegRequest(page.Artwork.ToArray(), page.PixelWidth, page.PixelHeight));
            if (await GpuAcceleration.TryAsync(request, token).ConfigureAwait(false) is { Seg: { } gpuSeg })
                return new PageSegmentationMap(page.PixelWidth, page.PixelHeight, gpuSeg.MapWidth, gpuSeg.MapHeight, gpuSeg.Map);
        }
        return await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            using var owned = predecodedPage is null ? SkiaBuffers.CropPageWithPatches(page, 0, 0, page.PixelWidth, page.PixelHeight, token) : null;
            var bitmap = predecodedPage ?? owned ?? throw new CleanException("อ่านภาพต้นฉบับเพื่อแยกพิกเซลข้อความไม่ได้");
            return SegmentBitmapCore(bitmap, token, configureGpu: false);
        }, token).ConfigureAwait(false);
    }

    internal static GpuSegResult SegmentInWorker(GpuSegRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(ModelPath) || !VerifiedFile.Verify(ModelPath, ModelSize, ModelHash))
            throw new CleanException("ไม่พบหรือตรวจสอบโมเดลแยกพิกเซลข้อความไม่ผ่าน");
        using var bitmap = SkiaBuffers.DecodeBitmap(request.Artwork) ?? throw new CleanException("อ่านภาพสำหรับแยกพิกเซลข้อความไม่ได้");
        if (bitmap.Width != request.Width || bitmap.Height != request.Height)
            throw new CleanException("ขนาดภาพสำหรับแยกพิกเซลข้อความไม่ตรง");
        var map = SegmentBitmapCore(bitmap, token, configureGpu: true);
        return new GpuSegResult(map.MapWidth, map.MapHeight, map.Map);
    }

    internal static PageSegmentationMap? SegmentCropLocal(SKBitmap pageOrCrop, SKRectI cropRect, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(ModelPath)) return null;
        if (cropRect.Width < 1 || cropRect.Height < 1 ||
            cropRect.Left < 0 || cropRect.Top < 0 ||
            cropRect.Right > pageOrCrop.Width || cropRect.Bottom > pageOrCrop.Height)
            return null;
        using var crop = new SKBitmap(cropRect.Width, cropRect.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(crop))
        {
            canvas.Clear(SKColors.Black);
            canvas.DrawBitmap(pageOrCrop, new SKRect(cropRect.Left, cropRect.Top, cropRect.Right, cropRect.Bottom),
                new SKRect(0, 0, cropRect.Width, cropRect.Height));
        }
        return SegmentBitmapCore(crop, token, configureGpu: false);
    }

    private static PageSegmentationMap SegmentBitmapCore(SKBitmap bitmap, CancellationToken token, bool configureGpu)
    {
        token.ThrowIfCancellationRequested();
        var scale = Math.Min((float)InputSize / bitmap.Width, (float)InputSize / bitmap.Height);
        var nw = Math.Clamp((int)Math.Round(bitmap.Width * scale), 1, InputSize);
        var nh = Math.Clamp((int)Math.Round(bitmap.Height * scale), 1, InputSize);

        using var resized = new SKBitmap(InputSize, InputSize, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(resized))
        using (var image = SKImage.FromBitmap(bitmap))
        {
            canvas.Clear(SKColors.Black);
            canvas.DrawImage(image, new SKRect(0, 0, bitmap.Width, bitmap.Height),
                new SKRect(0, 0, nw, nh), new SKSamplingOptions(SKFilterMode.Linear));
        }

        const int plane = InputSize * InputSize;
        var input = new DenseTensor<float>(new[] { 1, 3, InputSize, InputSize });
        var tensorSpan = input.Buffer.Span;
        var rOut = tensorSpan[..plane];
        var gOut = tensorSpan.Slice(plane, plane);
        var bOut = tensorSpan.Slice(plane * 2, plane);
        const float inv255 = 1f / 255f;
        var srcSpan = resized.GetPixelSpan();
        var rowBytes = resized.RowBytes;
        for (var y = 0; y < InputSize; y++)
        {
            if ((y & 63) == 0) token.ThrowIfCancellationRequested();
            var srcRow = srcSpan.Slice(y * rowBytes, InputSize * 4);
            var dstOffset = y * InputSize;
            for (var x = 0; x < InputSize; x++)
            {
                var px = x * 4;
                var dst = dstOffset + x;
                bOut[dst] = srcRow[px] * inv255;
                gOut[dst] = srcRow[px + 1] * inv255;
                rOut[dst] = srcRow[px + 2] * inv255;
            }
        }

        try
        {
            return Model.Run(ModelHash, () =>
            {
                using var options = new SessionOptions { IntraOpNumThreads = SkiaBuffers.CpuThreads, InterOpNumThreads = 1, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
                if (configureGpu) GpuWorker.Configure(options, "seg-page");
                return new InferenceSession(ModelPath, options);
            }, session =>
            {
                token.ThrowIfCancellationRequested();
                using var run = new RunOptions();
                using var cancellation = token.Register(() => run.Terminate = true);
                using var outputs = session.Run(new[] { NamedOnnxValue.CreateFromTensor("images", input) }, new[] { "seg" }, run);
                token.ThrowIfCancellationRequested();
                var seg = outputs.First().AsTensor<float>();
                if (!seg.Dimensions.SequenceEqual(new[] { 1, 1, InputSize, InputSize }))
                    throw new CleanException("ขนาดผลแยกพิกเซลข้อความไม่ตรงตามกำหนด");
                var map = new byte[nw * nh];
                if (seg is DenseTensor<float> dense)
                {
                    var segSpan = dense.Buffer.Span;
                    for (var y = 0; y < nh; y++)
                    {
                        var srcOffset = y * InputSize;
                        var dstOffset = y * nw;
                        for (var x = 0; x < nw; x++)
                        {
                            var v = segSpan[srcOffset + x];
                            map[dstOffset + x] = float.IsFinite(v) ? (byte)Math.Clamp((int)Math.Round(v * 255f), 0, 255) : (byte)0;
                        }
                    }
                }
                else
                {
                    for (var y = 0; y < nh; y++)
                    for (var x = 0; x < nw; x++)
                    {
                        var v = seg[0, 0, y, x];
                        map[y * nw + x] = float.IsFinite(v) ? (byte)Math.Clamp((int)Math.Round(v * 255f), 0, 255) : (byte)0;
                    }
                }
                return new PageSegmentationMap(bitmap.Width, bitmap.Height, nw, nh, map);
            }, token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OnnxRuntimeException or DllNotFoundException or TypeInitializationException)
        {
            token.ThrowIfCancellationRequested();
            if (configureGpu && ex is OnnxRuntimeException) throw;
            throw new CleanException("แยกพิกเซลข้อความไม่สำเร็จ · ตรวจโมเดลและลองใหม่ งานเดิมยังอยู่", ex);
        }
    }
}

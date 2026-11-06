using System.Collections.Immutable;
using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Persistence;
using SkiaSharp;

namespace Moxzk.Desktop.Detection;

public sealed class DetectionException(string message) : Exception(message);
public sealed record DetectedRegion(double X, double Y, double Width, double Height, float Confidence);

public static class LocalDetection
{
    public const int MaximumCandidates = 256;
    public const long ModelSize = 11120765;
    public const string ModelHash = "5FE9E4F576E49D4E7E8B0E029D6D3CDC252ABD4694113E1CAE120E62C931EA79";
    public const string ModelUrl = "https://huggingface.co/ogkalu/comic-text-and-bubble-detector/resolve/16e8a622f91fabc6b5b65c96d32d1183f8843546/detector-v4-s_int8.onnx";
    public static string ModelPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moxzk", "Avalonia", "models", "detector-v4-s_int8.onnx");
    private static readonly HttpClient Download = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = TimeSpan.FromMinutes(5) };

    public static async Task EnsureModelAsync(CancellationToken token)
    {
        if (File.Exists(ModelPath)) return;
        using var response = await Download.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await InstallModelAsync(input, token).ConfigureAwait(false);
    }

    public static async Task InstallModelAsync(Stream input, CancellationToken token = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ModelPath)!);
        await AtomicFile.WriteAsync(ModelPath, async (stream, ct) =>
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920]; long total = 0; int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > ModelSize) throw new DetectionException("ขนาดโมเดลตรวจจับไม่ถูกต้อง · งานเดิมยังอยู่");
                hash.AppendData(buffer, 0, read);
                await stream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            }
            if (total != ModelSize || Convert.ToHexString(hash.GetHashAndReset()) != ModelHash)
                throw new DetectionException("ตรวจสอบโมเดลไม่ผ่าน · เลือก detector-v4-s_int8.onnx รุ่นที่รองรับแล้วลองใหม่");
        }, token).ConfigureAwait(false);
    }

    public static Task<ImmutableArray<DetectedRegion>> DetectAsync(PageDocument page, CancellationToken token = default) => Task.Run(() =>
    {
        token.ThrowIfCancellationRequested();
        if (page.Artwork.Length is < 1 or > 64 * 1024 * 1024 || page.PixelWidth < 1 || page.PixelHeight < 1 || (long)page.PixelWidth * page.PixelHeight > 32_000_000)
            throw new DetectionException("ภาพหรือขนาดภาพไม่ถูกต้อง");
        // shortcut: one resized page per inference, add overlapping slices before supporting long strips.
        if (Math.Max(page.PixelWidth, page.PixelHeight) / (double)Math.Min(page.PixelWidth, page.PixelHeight) > 3.5)
            throw new DetectionException("ภาพยาวเกินขอบเขตตรวจจับรอบนี้ · แบ่งภาพเป็นหน้าที่มีสัดส่วนไม่เกิน 3.5:1 หรือลากกรอบเองได้");
        try
        {
            if (!File.Exists(ModelPath) || new FileInfo(ModelPath).Length != ModelSize)
                throw new DetectionException("ยังไม่มีโมเดลตรวจจับที่รองรับ · ดาวน์โหลดหรือติดตั้งจากไฟล์ก่อน");
            using var stream = File.OpenRead(ModelPath);
            if (Convert.ToHexString(SHA256.HashData(stream)) != ModelHash) throw new DetectionException("โมเดลตรวจจับเสียหาย · ติดตั้งจากไฟล์ใหม่ได้ งานเดิมยังอยู่");
            using var imageStream = new SKMemoryStream(page.Artwork.ToArray());
            using var codec = SKCodec.Create(imageStream);
            if (codec is null || codec.Info.Width != page.PixelWidth || codec.Info.Height != page.PixelHeight) throw new DetectionException("อ่านภาพต้นฉบับหรือขนาดภาพไม่ได้");
            using var original = SKBitmap.Decode(codec) ?? throw new DetectionException("อ่านภาพต้นฉบับไม่ได้");
            using var resized = new SKBitmap(640, 640);
            using var image = SKImage.FromBitmap(original);
            using (var canvas = new SKCanvas(resized))
            using (var paint = new SKPaint { IsAntialias = true })
            { canvas.Clear(SKColors.White); canvas.DrawImage(image, new SKRect(0, 0, 640, 640), new SKSamplingOptions(SKFilterMode.Linear), paint); }
            var input = new DenseTensor<float>(new[] { 1, 3, 640, 640 });
            for (var y = 0; y < 640; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = 0; x < 640; x++)
                {
                    var c = resized.GetPixel(x, y);
                    input[0, 0, y, x] = c.Red / 255f; input[0, 1, y, x] = c.Green / 255f; input[0, 2, y, x] = c.Blue / 255f;
                }
            }
            using var options = new SessionOptions { IntraOpNumThreads = 4, InterOpNumThreads = 1, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
            using var session = new InferenceSession(ModelPath, options);
            using var run = new RunOptions();
            using var cancellation = token.Register(() => run.Terminate = true);
            token.ThrowIfCancellationRequested();
            var sizes = new DenseTensor<long>(new long[] { page.PixelWidth, page.PixelHeight }, new[] { 1, 2 });
            using var output = session.Run(new[] { NamedOnnxValue.CreateFromTensor("images", input), NamedOnnxValue.CreateFromTensor("orig_target_sizes", sizes) }, session.OutputNames, run);
            token.ThrowIfCancellationRequested();
            var labels = output.First(v => v.Name == "labels").AsTensor<long>();
            var boxes = output.First(v => v.Name == "boxes").AsTensor<float>();
            var scores = output.First(v => v.Name == "scores").AsTensor<float>();
            if (labels.Rank != 2 || labels.Dimensions[0] != 1 || labels.Length > 10_000 ||
                !scores.Dimensions.SequenceEqual(labels.Dimensions) || !boxes.Dimensions.SequenceEqual(new[] { 1, (int)labels.Length, 4 }))
                throw new DetectionException("รูปแบบผลตรวจจับไม่ถูกต้อง · งานเดิมยังอยู่");
            var candidates = new List<DetectedRegion>();
            for (var i = 0; i < labels.Length; i++)
            {
                if (labels[0, i] is not (1 or 2) || !float.IsFinite(scores[0, i]) || scores[0, i] is < .3f or > 1) continue;
                var x = boxes[0, i, 0]; var y = boxes[0, i, 1]; var right = boxes[0, i, 2]; var bottom = boxes[0, i, 3];
                if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(right) || !float.IsFinite(bottom)) continue;
                var left = Math.Clamp(Math.Floor(x), 0, page.PixelWidth); var top = Math.Clamp(Math.Floor(y), 0, page.PixelHeight);
                var width = Math.Clamp(Math.Ceiling(right), 0, page.PixelWidth) - left; var height = Math.Clamp(Math.Ceiling(bottom), 0, page.PixelHeight) - top;
                if (width >= 2 && height >= 2) candidates.Add(new(left, top, width, height, scores[0, i]));
            }
            var kept = new List<DetectedRegion>();
            foreach (var box in candidates.OrderByDescending(v => v.Confidence))
            {
                if (page.Regions.Any(r => Overlaps(box, new(r.X, r.Y, r.Width, r.Height, 1))) || kept.Any(r => Overlaps(box, r))) continue;
                kept.Add(box);
                if (kept.Count == MaximumCandidates) break;
            }
            return kept.OrderBy(r => r.Y).ThenBy(r => r.X).ToImmutableArray();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OnnxRuntimeException or DllNotFoundException or TypeInitializationException)
        { token.ThrowIfCancellationRequested(); throw new DetectionException("ตรวจจับไม่สำเร็จ · ตรวจโมเดลแล้วลองใหม่ งานเดิมยังอยู่"); }
    }, token);

    public static bool Overlaps(DetectedRegion a, DetectedRegion b)
    {
        var intersection = Math.Max(0, Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X)) * Math.Max(0, Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y));
        return intersection > 0 && (intersection / Math.Min(a.Width * a.Height, b.Width * b.Height) >= .8 || intersection / (a.Width * a.Height + b.Width * b.Height - intersection) >= .5);
    }
}

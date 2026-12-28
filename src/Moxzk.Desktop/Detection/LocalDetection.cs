using System.Collections.Immutable;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Processing.Gpu;
using SkiaSharp;

namespace Moxzk.Desktop.Detection;

public sealed class DetectionException(string message) : Exception(message);
public sealed record DetectedRegion(double X, double Y, double Width, double Height, float Confidence)
{
    public BalloonBounds? Balloon { get; init; }
    public TextRegionKind Kind { get; init; }
    public TextQuadrilateral? TextShape { get; init; }
    public double? LineAngle { get; init; }
    internal SourceRegion ToSourceRegion() => new(Guid.NewGuid(), X, Y, Width, Height) { Balloon = Balloon, Kind = Kind, TextShape = TextShape, LineAngle = LineAngle };
}

public static class LocalDetection
{
    public const int MaximumCandidates = 256;
    public const long ModelSize = 11120765;
    public const string ModelHash = "5FE9E4F576E49D4E7E8B0E029D6D3CDC252ABD4694113E1CAE120E62C931EA79";
    public const string ModelUrl = "https://huggingface.co/ogkalu/comic-text-and-bubble-detector/resolve/16e8a622f91fabc6b5b65c96d32d1183f8843546/detector-v4-s_int8.onnx";
    public static string ModelPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moxzk", "Avalonia", "models", "detector-v4-s_int8.onnx");
    private static readonly HttpClient Download = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20), PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly SerializedModel<InferenceSession> Model = new();
    internal static void ReleaseResources() => Model.Dispose();
    internal static bool ReleaseCachedModel() => Model.TryReleaseCache();

    public static async Task EnsureModelAsync(CancellationToken token)
    {
        if (File.Exists(ModelPath)) return;
        using var response = await Download.GetAsync(ModelUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        await InstallModelAsync(input, token).ConfigureAwait(false);
    }

    public static Task InstallModelAsync(Stream input, CancellationToken token = default) =>
        VerifiedFile.InstallAsync(
            ModelPath,
            ModelSize,
            ModelHash,
            input,
            null,
            "ขนาดโมเดลตรวจจับไม่ถูกต้อง · งานเดิมยังอยู่",
            "ตรวจสอบโมเดลไม่ผ่าน · เลือก detector-v4-s_int8.onnx รุ่นที่รองรับแล้วลองใหม่",
            msg => new DetectionException(msg),
            token);

    public static async Task<ImmutableArray<DetectedRegion>> DetectAsync(PageDocument page, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ValidatePage(page);
        if (!GpuWorker.IsWorker && GpuAcceleration.Enabled && page.Artwork.Length <= 32 * 1024 * 1024 &&
            File.Exists(ModelPath) && new FileInfo(ModelPath).Length == ModelSize && VerifiedFile.Verify(ModelPath, ModelSize, ModelHash))
        {
            var payload = new GpuDetectRequest(page.Artwork.ToArray(), page.PixelWidth, page.PixelHeight, page.Regions.ToArray());
            if (await GpuAcceleration.TryAsync(new("detect-page", Detect: payload), token).ConfigureAwait(false) is { Detections: { } detections })
                return detections.ToImmutableArray();
        }
        return await Task.Run(() => DetectLocalCore(page, token, configureGpu: false), token).ConfigureAwait(false);
    }

    internal static DetectedRegion[] DetectInWorker(GpuDetectRequest request, CancellationToken token)
    {
        var page = new PageDocument(Guid.Empty, "gpu-detect", request.Artwork, request.Width, request.Height, [])
        { Regions = request.ExistingRegions.ToImmutableArray() };
        ValidatePage(page);
        return DetectLocalCore(page, token, configureGpu: true).ToArray();
    }

    private static void ValidatePage(PageDocument page)
    {
        if (page.Artwork.Length is < 1 or > 64 * 1024 * 1024 || page.PixelWidth < 1 || page.PixelHeight < 1 || (long)page.PixelWidth * page.PixelHeight > 32_000_000)
            throw new DetectionException("ภาพหรือขนาดภาพไม่ถูกต้อง");
        // shortcut: one resized page per inference, add overlapping slices before supporting long strips.
        if (Math.Max(page.PixelWidth, page.PixelHeight) / (double)Math.Min(page.PixelWidth, page.PixelHeight) > 3.5)
            throw new DetectionException("ภาพยาวเกินขอบเขตตรวจจับรอบนี้ · แบ่งภาพเป็นหน้าที่มีสัดส่วนไม่เกิน 3.5:1 หรือลากกรอบเองได้");
    }

    private static ImmutableArray<DetectedRegion> DetectLocalCore(PageDocument page, CancellationToken token, bool configureGpu)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!File.Exists(ModelPath) || new FileInfo(ModelPath).Length != ModelSize)
                throw new DetectionException("ยังไม่มีโมเดลตรวจจับที่รองรับ · ดาวน์โหลดหรือติดตั้งจากไฟล์ก่อน");
            if (!VerifiedFile.Verify(ModelPath, ModelSize, ModelHash))
                throw new DetectionException("โมเดลตรวจจับเสียหาย · ติดตั้งจากไฟล์ใหม่ได้ งานเดิมยังอยู่");
            using var original = SkiaBuffers.CropPage(page, 0, 0, page.PixelWidth, page.PixelHeight,
                "อ่านภาพต้นฉบับหรือขนาดภาพไม่ได้", "อ่านภาพต้นฉบับไม่ได้", msg => new DetectionException(msg));
            return Model.Run(ModelHash, () =>
            {
                using var options = new SessionOptions { IntraOpNumThreads = SkiaBuffers.CpuThreads, InterOpNumThreads = 1, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
                if (configureGpu) GpuWorker.Configure(options, "detect-page");
                return new InferenceSession(ModelPath, options);
            }, session =>
            {
                using var image = SKImage.FromBitmap(original);
                var bounds = new SKRectI(0, 0, page.PixelWidth, page.PixelHeight);
                var whole = DetectArea(session, image, bounds, token);
                var balloons = whole.Where(entry => entry.Label == 0)
                    .Select(entry => new BalloonBounds(entry.Box.X, entry.Box.Y, entry.Box.Width, entry.Box.Height)).ToArray();
                var candidates = whole.Where(entry => entry.Label != 0).Select(entry => entry.Box).OrderByDescending(box => box.Confidence);
                var kept = new List<DetectedRegion>();
                foreach (var box in candidates)
                {
                    if (page.Regions.Any(r => Overlaps(box, new(r.X, r.Y, r.Width, r.Height, 1))) || kept.Any(r => Overlaps(box, r))) continue;
                    var balloon = balloons.Where(b => b.Contains(box.X, box.Y, box.X + box.Width, box.Y + box.Height))
                        .MinBy(b => b.Width * b.Height);
                    kept.Add(box with { Balloon = balloon, Kind = balloon is not null ? TextRegionKind.Balloon : box.Kind });
                    if (kept.Count == MaximumCandidates) break;
                }
                if (kept.Count < MaximumCandidates) AddDetachedText(original, page, balloons, kept, token);
                return kept.OrderBy(r => r.Y).ThenBy(r => r.X).ToImmutableArray();
            }, token);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OnnxRuntimeException or DllNotFoundException or TypeInitializationException)
        {
            token.ThrowIfCancellationRequested();
            if (configureGpu && ex is OnnxRuntimeException) throw;
            throw new DetectionException("ตรวจจับไม่สำเร็จ · ตรวจโมเดลแล้วลองใหม่ งานเดิมยังอยู่");
        }
    }

    private static void AddDetachedText(SKBitmap image, PageDocument page, BalloonBounds[] balloons,
        List<DetectedRegion> kept, CancellationToken token)
    {
        SKPoint[][] polygons;
        // The lettering detector also uses a text-line pass to find small or angled
        // text missed by the page detector. Comic frames remain the primary result.
        // Require a higher text-line score to suppress speedlines and background strokes.
        const float minimumScore = .65f;
        try { polygons = CleanMaskSuggestion.DetectPolygons(image, 1536, minimumScore, token); }
        catch (Exception ex) when (ex is CleanException or IOException or UnauthorizedAccessException or OnnxRuntimeException
            or DllNotFoundException or TypeInitializationException) { token.ThrowIfCancellationRequested(); return; }
        var candidates = new List<DetectedRegion>(polygons.Length);
        foreach (var polygon in polygons)
        {
            token.ThrowIfCancellationRequested();
            if (polygon.Any(p => !float.IsFinite(p.X) || !float.IsFinite(p.Y))) continue;
            var x = Math.Clamp(Math.Floor(polygon.Min(p => p.X)), 0, page.PixelWidth);
            var y = Math.Clamp(Math.Floor(polygon.Min(p => p.Y)), 0, page.PixelHeight);
            var right = Math.Clamp(Math.Ceiling(polygon.Max(p => p.X)), 0, page.PixelWidth);
            var bottom = Math.Clamp(Math.Ceiling(polygon.Max(p => p.Y)), 0, page.PixelHeight);
            var width = right - x; var height = bottom - y;
            if (width < 8 || height < 8) continue;
            var points = polygon.Select(p => new TextPoint(Math.Clamp(p.X, x, right), Math.Clamp(p.Y, y, bottom))).ToArray();
            candidates.Add(new DetectedRegion(x, y, width, height, minimumScore)
            {
                Kind = TextRegionKind.FreeText, TextShape = new(points[0], points[1], points[2], points[3])
            });
        }
        MergeDetachedCandidates(kept, page.Regions, balloons, candidates);
    }

    internal static void MergeDetachedCandidate(List<DetectedRegion> kept, IReadOnlyList<SourceRegion> existingRegions,
        IReadOnlyList<BalloonBounds> balloons, DetectedRegion candidate) =>
        MergeDetachedCandidates(kept, existingRegions, balloons, [candidate]);

    internal static void MergeDetachedCandidates(List<DetectedRegion> kept, IReadOnlyList<SourceRegion> existingRegions,
        IReadOnlyList<BalloonBounds> balloons, IReadOnlyList<DetectedRegion> candidates)
    {
        var initialCount = kept.Count;
        var overlapCounts = new int[initialCount];
        var eligible = new List<DetectedRegion>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (balloons.Any(b => CoversOrOverlaps(candidate, b.X, b.Y, b.Width, b.Height)) ||
                existingRegions.Any(r => CoversOrOverlaps(candidate, r.X, r.Y, r.Width, r.Height))) continue;
            eligible.Add(candidate);
            for (var i = 0; i < initialCount; i++)
                if (CoversOrOverlaps(candidate, kept[i].X, kept[i].Y, kept[i].Width, kept[i].Height))
                    overlapCounts[i]++;
        }
        for (int i = 0; i < initialCount; i++)
        {
            var box = kept[i];
            if (overlapCounts[i] < 2 || box.Kind != TextRegionKind.FreeText || box.TextShape != null || box.Balloon != null) continue;
            var lines = eligible.Where(c => c.TextShape != null && CoversOrOverlaps(c, box.X, box.Y, box.Width, box.Height))
                .Select(c => c.TextShape!).ToArray();
            if (lines.Length == overlapCounts[i] && LineAngle.Estimate(lines) is { } angle)
                kept[i] = box with { LineAngle = angle };
        }
        foreach (var candidate in eligible)
        {
            var overlapping = kept.FindIndex(r => CoversOrOverlaps(candidate, r.X, r.Y, r.Width, r.Height));
            if (overlapping >= 0)
            {
                // Only attach a single-line polygon's TextShape when exactly one detached polygon
                // matches the detector's FreeText box. Replacing a multi-column or multi-line box
                // with one inner polygon discards its sibling column(s).
                if (overlapping < initialCount && overlapCounts[overlapping] == 1)
                {
                    var existing = kept[overlapping];
                    if (existing.Kind == TextRegionKind.FreeText && existing.TextShape is null &&
                        IntersectionOverUnion(existing, candidate) >= .5)
                        kept[overlapping] = candidate with { Confidence = existing.Confidence };
                }
                continue;
            }
            if (kept.Count >= MaximumCandidates) break;
            kept.Add(candidate);
        }
    }

    private static List<(int Label, DetectedRegion Box)> DetectArea(InferenceSession session, SKImage image, SKRectI bounds, CancellationToken token)
    {
        const int inputSize = 640;
        using var resized = new SKBitmap(inputSize, inputSize);
        using (var canvas = new SKCanvas(resized))
        using (var paint = new SKPaint { IsAntialias = true })
        {
            canvas.Clear(SKColors.White);
            canvas.DrawImage(image, bounds, new SKRect(0, 0, inputSize, inputSize), new SKSamplingOptions(SKFilterMode.Linear), paint);
        }
        const int plane = inputSize * inputSize;
        var input = new DenseTensor<float>(new[] { 1, 3, inputSize, inputSize });
        var tensorSpan = input.Buffer.Span;
        var rOut = tensorSpan[..plane];
        var gOut = tensorSpan.Slice(plane, plane);
        var bOut = tensorSpan.Slice(plane * 2, plane);
        const float inv255 = 1f / 255f;
        if (resized.ColorType == SKColorType.Bgra8888)
        {
            var srcSpan = resized.GetPixelSpan();
            var rowBytes = resized.RowBytes;
            for (var y = 0; y < inputSize; y++)
            {
                token.ThrowIfCancellationRequested();
                var srcRow = srcSpan.Slice(y * rowBytes, inputSize * 4);
                var dstOffset = y * inputSize;
                for (var x = 0; x < inputSize; x++)
                {
                    var px = x * 4;
                    var dst = dstOffset + x;
                    bOut[dst] = srcRow[px] * inv255;
                    gOut[dst] = srcRow[px + 1] * inv255;
                    rOut[dst] = srcRow[px + 2] * inv255;
                }
            }
        }
        else
        {
            for (var y = 0; y < inputSize; y++)
            {
                token.ThrowIfCancellationRequested();
                var dstOffset = y * inputSize;
                for (var x = 0; x < inputSize; x++)
                {
                    var color = resized.GetPixel(x, y);
                    var dst = dstOffset + x;
                    rOut[dst] = color.Red * inv255;
                    gOut[dst] = color.Green * inv255;
                    bOut[dst] = color.Blue * inv255;
                }
            }
        }
        using var run = new RunOptions();
        using var cancellation = token.Register(() => run.Terminate = true);
        token.ThrowIfCancellationRequested();
        var sizes = new DenseTensor<long>(new long[] { bounds.Width, bounds.Height }, new[] { 1, 2 });
        using var output = session.Run(new[] { NamedOnnxValue.CreateFromTensor("images", input), NamedOnnxValue.CreateFromTensor("orig_target_sizes", sizes) }, session.OutputNames, run);
        token.ThrowIfCancellationRequested();
        var labels = output.First(v => v.Name == "labels").AsTensor<long>();
        var boxes = output.First(v => v.Name == "boxes").AsTensor<float>();
        var scores = output.First(v => v.Name == "scores").AsTensor<float>();
        if (labels.Rank != 2 || labels.Dimensions[0] != 1 || labels.Length > 10_000 ||
            !scores.Dimensions.SequenceEqual(labels.Dimensions) || !boxes.Dimensions.SequenceEqual(new[] { 1, (int)labels.Length, 4 }))
            throw new DetectionException("รูปแบบผลตรวจจับไม่ถูกต้อง · งานเดิมยังอยู่");
        var results = new List<(int, DetectedRegion)>();
        for (var i = 0; i < labels.Length; i++)
        {
            var label = labels[0, i]; var confidence = scores[0, i];
            if (label is not (0 or 1 or 2) || !float.IsFinite(confidence) || confidence is < .3f or > 1) continue;
            var x = boxes[0, i, 0]; var y = boxes[0, i, 1]; var right = boxes[0, i, 2]; var bottom = boxes[0, i, 3];
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(right) || !float.IsFinite(bottom)) continue;
            var left = Math.Clamp(Math.Floor(x), 0, bounds.Width); var top = Math.Clamp(Math.Floor(y), 0, bounds.Height);
            var width = Math.Clamp(Math.Ceiling(right), 0, bounds.Width) - left; var height = Math.Clamp(Math.Ceiling(bottom), 0, bounds.Height) - top;
            if (width < 2 || height < 2) continue;
            results.Add(((int)label, new(bounds.Left + left, bounds.Top + top, width, height, confidence)
                { Kind = label == 2 ? TextRegionKind.FreeText : TextRegionKind.Balloon }));
        }
        return results;
    }

    private static double IntersectionArea(double ax, double ay, double aw, double ah, double bx, double by, double bw, double bh) =>
        Math.Max(0, Math.Min(ax + aw, bx + bw) - Math.Max(ax, bx)) *
        Math.Max(0, Math.Min(ay + ah, by + bh) - Math.Max(ay, by));

    internal static double IntersectionOverUnion(DetectedRegion a, DetectedRegion b)
    {
        var intersection = IntersectionArea(a.X, a.Y, a.Width, a.Height, b.X, b.Y, b.Width, b.Height);
        var union = a.Width * a.Height + b.Width * b.Height - intersection;
        return union > 0 ? intersection / union : 0;
    }

    private static bool CoversOrOverlaps(DetectedRegion candidate, double left, double top, double w, double h)
    {
        var intersection = IntersectionArea(candidate.X, candidate.Y, candidate.Width, candidate.Height, left, top, w, h);
        if (intersection <= 0) return false;
        var candidateArea = candidate.Width * candidate.Height;
        var otherArea = w * h;
        var minArea = Math.Min(candidateArea, otherArea);
        var union = candidateArea + otherArea - intersection;
        return intersection >= candidateArea * .5 ||
               (minArea > 0 && intersection / minArea >= .8) ||
               (union > 0 && intersection / union >= .5);
    }

    public static bool Overlaps(DetectedRegion a, DetectedRegion b)
    {
        var intersection = IntersectionArea(a.X, a.Y, a.Width, a.Height, b.X, b.Y, b.Width, b.Height);
        return intersection > 0 && (intersection / Math.Min(a.Width * a.Height, b.Width * b.Height) >= .8 || intersection / (a.Width * a.Height + b.Width * b.Height - intersection) >= .5);
    }
}

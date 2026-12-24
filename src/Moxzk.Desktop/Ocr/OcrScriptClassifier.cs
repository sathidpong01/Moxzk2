using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Imaging;
using RapidOcrNet;
using SkiaSharp;

namespace Moxzk.Desktop.Ocr;

internal sealed record ScriptGuess(string Script, string? Bucket);

internal static class OcrScriptClassifier
{
    private sealed class Models : IDisposable
    {
        public readonly TextDetector Detector = new();
        public readonly InferenceSession Session;
        public readonly string[] Labels;
        public Models()
        {
            using var options = RapidOcr.GetDefaultSessionOptions(SkiaBuffers.CpuThreads);
            InferenceSession? session = null;
            try
            {
                Detector.InitModel(Path.Combine(AppContext.BaseDirectory, "models", "v5", RapidOcr.DefaultDetModelPath), options);
                session = new(Path.Combine(AutoOcrModels.DirectoryPath, "osd_lstm.onnx"), options);
                Labels = JsonSerializer.Deserialize<string[]>(File.ReadAllText(Path.Combine(AutoOcrModels.DirectoryPath, "osd_labels.json"))) ?? throw new InvalidDataException("Invalid script labels.");
                Session = session;
            }
            catch { session?.Dispose(); Detector.Dispose(); throw; }
        }
        public void Dispose() { Detector.Dispose(); Session.Dispose(); }
    }
    private static readonly SerializedModel<Models> Cache = new();
    internal static void ReleaseResources() => Cache.Dispose();
    internal static ScriptGuess Detect(SKBitmap crop, CancellationToken token) => Cache.Run<ScriptGuess>("osd-v1", () => new(), models =>
    {
        var options = RapidOcrOptions.Default;
        var boxes = models.Detector.GetTextBoxes(crop, ScaleParam.GetScaleParam(crop, 1024), options.BoxScoreThresh, options.BoxThresh, options.UnClipRatio, token);
        if (boxes is null || boxes.Count == 0) return new("", null);
        var votes = new Dictionary<string, double>(); var scriptVotes = new Dictionary<string, double>();
        foreach (var box in boxes.OrderByDescending(b => (b.BoxPoints.Max(p => p.X) - b.BoxPoints.Min(p => p.X)) * (b.BoxPoints.Max(p => p.Y) - b.BoxPoints.Min(p => p.Y))).Take(3))
        {
            token.ThrowIfCancellationRequested();
            var left = Math.Clamp(box.BoxPoints.Min(p => p.X), 0, crop.Width - 1);
            var top = Math.Clamp(box.BoxPoints.Min(p => p.Y), 0, crop.Height - 1);
            var right = Math.Clamp(box.BoxPoints.Max(p => p.X), left + 1, crop.Width);
            var bottom = Math.Clamp(box.BoxPoints.Max(p => p.Y), top + 1, crop.Height);
            using var line = new SKBitmap(right - left, bottom - top);
            using (var canvas = new SKCanvas(line)) { canvas.Clear(SKColors.White); canvas.DrawBitmap(crop, -left, -top); }
            using var upright = Upright(line);
            var tensor = Preprocess(upright);
            using var run = new RunOptions(); using var cancellation = token.Register(() => run.Terminate = true);
            using var result = models.Session.Run([NamedOnnxValue.CreateFromTensor(models.Session.InputNames[0], tensor)], models.Session.OutputNames, run);
            var scores = result.First().AsTensor<float>();
            var classes = scores.Dimensions[^1];
            if (classes != models.Labels.Length) throw new InvalidDataException("Script labels do not match the model.");
            var values = scores.ToArray(); var previous = 2;
            for (var offset = 0; offset < values.Length; offset += classes)
            {
                var best = 0;
                for (var c = 1; c < classes; c++) if (values[offset + c] > values[offset + best]) best = c;
                if (best > 2 && best != previous)
                {
                    var script = models.Labels[best]; var bucket = AutoOcrModels.Bucket(script);
                    var key = bucket ?? script;
                    var value = values[offset + best]; double sum = 0, probabilitySum = 0;
                    for (var c = 0; c < classes; c++) { sum += Math.Exp(values[offset + c] - value); probabilitySum += values[offset + c]; }
                    // The exported network normally returns probabilities; accept logits too.
                    var probability = value is >= 0 and <= 1 && Math.Abs(probabilitySum - 1) < .01 ? value : 1 / sum;
                    votes[key] = votes.GetValueOrDefault(key) + probability;
                    scriptVotes[script] = scriptVotes.GetValueOrDefault(script) + probability;
                }
                previous = best;
            }
        }
        token.ThrowIfCancellationRequested();
        if (votes.Count == 0) return new("", null);
        var selected = votes.MaxBy(v => v.Value);
        if (selected.Value < .35) return new("", null);
        var selectedScript = scriptVotes.Where(v => (AutoOcrModels.Bucket(v.Key) ?? v.Key) == selected.Key).MaxBy(v => v.Value).Key;
        return new(selectedScript, AutoOcrModels.Bucket(selectedScript));
    }, token);

    private static SKBitmap Upright(SKBitmap line)
    {
        if (line.Height <= line.Width * 1.5) return line.Copy();
        var rotated = new SKBitmap(line.Height, line.Width);
        using var canvas = new SKCanvas(rotated); canvas.Translate(0, line.Width); canvas.RotateDegrees(-90); canvas.DrawBitmap(line, 0, 0);
        return rotated;
    }
    private static DenseTensor<float> Preprocess(SKBitmap line)
    {
        var width = Math.Clamp((int)Math.Round(line.Width * 48.0 / line.Height), 8, 4096);
        using var scaled = line.Resize(new SKImageInfo(width, 48), new SKSamplingOptions(SKCubicResampler.CatmullRom)) ?? throw new InvalidDataException("Cannot resize script sample.");
        var grey = new byte[width * 48]; var histogram = new int[256];
        if (scaled.ColorType == SKColorType.Bgra8888)
        {
            var srcSpan = scaled.GetPixelSpan();
            var rowBytes = scaled.RowBytes;
            for (var y = 0; y < 48; y++)
            {
                var srcRow = srcSpan.Slice(y * rowBytes, width * 4);
                var gOffset = y * width;
                for (var x = 0; x < width; x++)
                {
                    var px = x * 4;
                    var g = (byte)Math.Clamp((int)Math.Floor(.3 * srcRow[px + 2] + .5 * srcRow[px + 1] + .2 * srcRow[px] + .5), 0, 255);
                    grey[gOffset + x] = g;
                    histogram[g]++;
                }
            }
        }
        else
        {
            for (var y = 0; y < 48; y++) for (var x = 0; x < width; x++)
            {
                var color = scaled.GetPixel(x, y); var g = (byte)Math.Clamp((int)Math.Floor(.3 * color.Red + .5 * color.Green + .2 * color.Blue + .5), 0, 255);
                grey[y * width + x] = g; histogram[g]++;
            }
        }
        var dark = histogram.Take(64).Sum() > grey.Length / 2;
        if (dark) for (var i = 0; i < grey.Length; i++) grey[i] = (byte)(255 - grey[i]);
        var minima = new int[256]; var maxima = new int[256]; var row = 24 * width;
        for (var x = 1; x < width - 1; x++)
        {
            var prev = grey[row + x - 1]; var current = grey[row + x]; var next = grey[row + x + 1];
            if (current < prev && current <= next || current <= prev && current < next) minima[current]++;
            if (current > prev && current >= next || current >= prev && current > next) maxima[current]++;
        }
        if (minima.Sum() == 0) minima[0] = 1;
        if (maxima.Sum() == 0) maxima[255] = 1;
        var black = Percentile(minima, .25); var white = Percentile(maxima, .75); var contrast = (white - black) / 2;
        if (contrast <= 0) contrast = 1;
        var tensor = new DenseTensor<float>([1, 1, 48, width]); var buffer = tensor.Buffer.Span;
        for (var i = 0; i < grey.Length; i++) buffer[i] = (float)((grey[i] - black) / contrast - 1);
        return tensor;
    }
    private static double Percentile(int[] buckets, double fraction)
    {
        var target = Math.Clamp(buckets.Sum() * fraction, 1, buckets.Sum()); var sum = 0; var index = 0;
        while (index <= 255 && sum < target) sum += buckets[index++];
        return index == 0 ? 0 : index - (sum - target) / buckets[index - 1];
    }
}

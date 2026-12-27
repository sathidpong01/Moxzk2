using System.Collections.Concurrent;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing.Gpu;
using SkiaSharp;

namespace Moxzk.Desktop.Ocr;

internal sealed record JapaneseOcrInput(SKBitmap Crop, bool Dialogue, bool Inferred, bool ShortCommon = false);

internal sealed class JapaneseOcr : IDisposable
{
    private const int ImageSize = 224;
    private const int SequenceLength = 256;
    private const int HeadSize = 64;
    private const int AttentionHeads = 4 * 4; // Four decoder layers, four heads each.
    private const int StartToken = 2;
    private const int EndToken = 3;
    private const int LastPosition = 127;
    private const int MaxGpuBatchSize = 16;
    private static readonly long[] CacheShape = [4, 1, 4, SequenceLength, HeadSize];
    internal static int PoolCapacity => GpuWorker.IsWorker ? 1 : Math.Clamp(Environment.ProcessorCount - 1, 2, 4);
    internal static double RetryThreshold = .97;
    private static readonly Pool PoolInstance = new();
    private static readonly object VocabLock = new();
    private static string[]? _sharedVocabulary;

    private readonly InferenceSession _encoder;
    private readonly InferenceSession _decoderStart;
    private readonly InferenceSession _decoderStep;
    private readonly string[] _vocabulary;
    // Each model instance is rented exclusively by one caller, so attention buffers are safely reused.
    private readonly float[] _keys = new float[AttentionHeads * SequenceLength * HeadSize];
    private readonly float[] _values = new float[AttentionHeads * SequenceLength * HeadSize];

    private sealed class Pool : IDisposable
    {
        private readonly SemaphoreSlim _slots = new(PoolCapacity, PoolCapacity);
        private readonly ConcurrentBag<(int Generation, JapaneseOcr Model)> _idle = [];
        private readonly object _initLock = new();
        private int _generation;
        private int _active;
        private int _disposed;

        public TResult Run<TResult>(Func<JapaneseOcr, TResult> work, CancellationToken token)
        {
            _slots.Wait(token);
            JapaneseOcr? model = null;
            var modelGen = 0;
            Interlocked.Increment(ref _active);
            try
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                token.ThrowIfCancellationRequested();
                var currentGen = Volatile.Read(ref _generation);
                while (_idle.TryTake(out var entry))
                {
                    if (entry.Generation == currentGen)
                    {
                        model = entry.Model;
                        modelGen = entry.Generation;
                        break;
                    }
                    entry.Model.Dispose();
                }
                if (model is null)
                {
                    lock (_initLock)
                    {
                        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                        token.ThrowIfCancellationRequested();
                        modelGen = Volatile.Read(ref _generation);
                        model = new JapaneseOcr();
                    }
                }
                token.ThrowIfCancellationRequested();
                return work(model);
            }
            finally
            {
                if (model is not null)
                {
                    if (Volatile.Read(ref _disposed) != 0 || modelGen != Volatile.Read(ref _generation))
                        model.Dispose();
                    else
                        _idle.Add((modelGen, model));
                }
                Interlocked.Decrement(ref _active);
                _slots.Release();
            }
        }

        public bool TryReleaseCache()
        {
            if (Volatile.Read(ref _active) != 0) return false;
            Interlocked.Increment(ref _generation);
            while (_idle.TryTake(out var entry)) entry.Model.Dispose();
            return Volatile.Read(ref _active) == 0;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            Interlocked.Increment(ref _generation);
            while (_idle.TryTake(out var entry)) entry.Model.Dispose();
        }
    }

    private JapaneseOcr()
    {
        var assets = AutoOcrModels.ForBucket("ja");
        var directory = AutoOcrModels.DirectoryPath;
        lock (VocabLock)
        {
            _sharedVocabulary ??= File.ReadAllLines(Path.Combine(directory, assets[3].File));
            _vocabulary = _sharedVocabulary;
        }
        using var options = new SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL };
        if (GpuWorker.IsWorker) GpuWorker.Configure(options, "ocr-ja-batch");
        _encoder = new(Path.Combine(directory, assets[0].File), options);
        try
        {
            _decoderStart = new(Path.Combine(directory, assets[1].File), options);
            try { _decoderStep = new(Path.Combine(directory, assets[2].File), options); }
            catch { _decoderStart.Dispose(); throw; }
        }
        catch { _encoder.Dispose(); throw; }
    }

    internal static void ReleaseResources() => PoolInstance.Dispose();
    internal static bool ReleaseCachedModel() => PoolInstance.TryReleaseCache();

    internal static bool IsKana(char character) =>
        character is >= '\u3041' and <= '\u3096' or >= '\u30A1' and <= '\u30FA';

    internal static bool IsKanji(char character) =>
        character is >= '\u3400' and <= '\u4DBF' or >= '\u4E00' and <= '\u9FFF';

    internal static string Read(SKBitmap crop, bool dialogue, bool inferred, CancellationToken token, bool shortCommon = false) =>
        PoolInstance.Run(model => ReadWithModel(model, crop, dialogue, inferred, token, shortCommon), token);

    internal static async Task<string[]> ReadBatchAsync(IReadOnlyList<JapaneseOcrInput> items, CancellationToken token)
    {
        if (items.Count == 0) return [];
        var results = new string[items.Count];
        var useGpu = !GpuWorker.IsWorker && GpuAcceleration.Enabled;
        if (useGpu)
        {
            var offset = 0;
            while (offset < items.Count)
            {
                token.ThrowIfCancellationRequested();
                var count = Math.Min(MaxGpuBatchSize, items.Count - offset);
                var payload = new GpuOcrJaItem[count];
                var okEncode = true;
                for (var i = 0; i < count; i++)
                {
                    var item = items[offset + i];
                    using var png = item.Crop.Encode(SKEncodedImageFormat.Png, 100);
                    if (png is null) { okEncode = false; break; }
                    payload[i] = new GpuOcrJaItem(png.ToArray(), item.Dialogue, item.Inferred, item.ShortCommon);
                }
                if (okEncode && await GpuAcceleration.TryAsync(new("ocr-ja-batch", OcrItems: payload), token).ConfigureAwait(false) is { Texts: { } texts } &&
                    texts.Length == count)
                {
                    Array.Copy(texts, 0, results, offset, count);
                    offset += count;
                    continue;
                }
                // GPU failed or disabled mid-batch; fall back to parallel CPU pool for remaining items.
                break;
            }
            if (offset == items.Count) return results;
            await Parallel.ForEachAsync(Enumerable.Range(offset, items.Count - offset),
                new ParallelOptions { MaxDegreeOfParallelism = PoolCapacity, CancellationToken = token },
                (i, ct) =>
                {
                    var item = items[i];
                    results[i] = Read(item.Crop, item.Dialogue, item.Inferred, ct, item.ShortCommon);
                    return ValueTask.CompletedTask;
                }).ConfigureAwait(false);
            return results;
        }
        await Parallel.ForEachAsync(Enumerable.Range(0, items.Count),
            new ParallelOptions { MaxDegreeOfParallelism = PoolCapacity, CancellationToken = token },
            (i, ct) =>
            {
                var item = items[i];
                results[i] = Read(item.Crop, item.Dialogue, item.Inferred, ct, item.ShortCommon);
                return ValueTask.CompletedTask;
            }).ConfigureAwait(false);
        return results;
    }

    internal static string[] ReadBatchInWorker(GpuOcrJaItem[] items, CancellationToken token)
    {
        return PoolInstance.Run(model =>
        {
            var texts = new string[items.Length];
            for (var i = 0; i < items.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var item = items[i];
                using var crop = SkiaBuffers.DecodeBitmap(item.Png) ?? throw new IOException("Invalid OCR crop PNG.");
                texts[i] = ReadWithModel(model, crop, item.Dialogue, item.Inferred, token, item.ShortCommon);
            }
            return texts;
        }, token);
    }

    private static string ReadWithModel(JapaneseOcr model, SKBitmap crop, bool dialogue, bool inferred, CancellationToken token, bool shortCommon)
    {
        var candidate = model.Recognize(crop, margin: 0, token);
        if (dialogue && candidate.Score < RetryThreshold)
        {
            // Give close-cropped characters another pass with some white space.
            var margin = Math.Max(crop.Width, crop.Height) > ImageSize ? .08 : .14;
            var padded = model.Recognize(crop, margin, token);
            if (shortCommon && candidate.Score >= .93 && padded.Score >= .93 && candidate.Text == padded.Text &&
                candidate.Text.Length is >= 2 and <= 8 && candidate.Text.Count(IsKana) == 1 &&
                candidate.Text.All(c => IsKana(c) || "ー…‥.!?、。！？".Contains(c)))
                return candidate.Text;
            if (padded.Score > candidate.Score + .02) candidate = padded;
            else if (!inferred && candidate.Score >= .90 && padded.Score >= candidate.Score &&
                IsSingleKanjiChange(candidate.Text, padded.Text))
            {
                // Two different margins must agree before overriding a plausible kanji.
                var confirmation = model.Recognize(crop, margin == .14 ? .08 : .04, token);
                if (confirmation.Text == padded.Text && confirmation.Score >= candidate.Score) candidate = padded;
            }
            if (inferred && candidate.Score < .89)
            {
                var wider = model.Recognize(crop, margin: .24, token);
                if (wider.Score > candidate.Score + .02) candidate = wider;
            }
        }
        var kana = candidate.Text.Count(IsKana);
        if (!inferred) return candidate.Score >= (dialogue ? .78 : .90) ? candidate.Text : "";
        // The language model can produce Japanese text from unrelated ink. Require
        // clear kana evidence and a stronger score when the classifier was uncertain.
        return (kana >= 2 && candidate.Score >= .89 ||
            kana == 1 && candidate.Text.Any(IsKanji) && candidate.Score >= .94)
            ? candidate.Text : "";
    }

    private static bool IsSingleKanjiChange(string original, string alternate)
    {
        if (original.Length != alternate.Length) return false;
        var changed = false;
        for (var i = 0; i < original.Length; i++)
        {
            if (original[i] == alternate[i]) continue;
            if (changed || !IsKanji(original[i]) || !IsKanji(alternate[i])) return false;
            changed = true;
        }
        return changed;
    }

    private (string Text, double Score) Recognize(SKBitmap crop, double margin, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var pixels = Preprocess(crop, margin);
        using var run = new RunOptions();
        using var cancellation = token.Register(() => run.Terminate = true);
        using var image = OrtValue.CreateTensorValueFromMemory(pixels, [1, 3, ImageSize, ImageSize]);
        using var encoded = _encoder.Run(run, _encoder.InputNames, [image], _encoder.OutputNames);
        var currentToken = new long[] { StartToken };
        using var inputIds = OrtValue.CreateTensorValueFromMemory(currentToken, [1, 1]);
        using var first = _decoderStart.Run(run, _decoderStart.InputNames, [encoded[0], inputIds], _decoderStart.OutputNames);
        Array.Clear(_keys);
        Array.Clear(_values);
        CopyStep(first[1], _keys, 0);
        CopyStep(first[2], _values, 0);
        using var keyCache = OrtValue.CreateTensorValueFromMemory(_keys, CacheShape);
        using var valueCache = OrtValue.CreateTensorValueFromMemory(_values, CacheShape);
        var position = new long[1];
        using var positionIds = OrtValue.CreateTensorValueFromMemory(position, [1, 1]);
        OrtValue[] stepInputs = [encoded[0], inputIds, positionIds, keyCache, valueCache, first[3], first[4]];

        var text = new StringBuilder();
        var (next, logScore) = BestToken(first[0]);
        var repeated = 0;
        for (var index = 1; index < LastPosition; index++)
        {
            token.ThrowIfCancellationRequested();
            if (next == EndToken)
            {
                var decoded = text.ToString();
                return decoded.Any(c => IsKana(c) || IsKanji(c)) ? (decoded, Math.Exp(logScore / index)) : ("", 0);
            }
            if (next < 5) break;
            repeated = next == currentToken[0] ? repeated + 1 : 1;
            if (repeated >= 8) break;
            text.Append(_vocabulary[next]);
            currentToken[0] = next;
            position[0] = index + 1;
            using var step = _decoderStep.Run(run, _decoderStep.InputNames, stepInputs, _decoderStep.OutputNames);
            CopyStep(step[1], _keys, index);
            CopyStep(step[2], _values, index);
            var (predicted, score) = BestToken(step[0]);
            next = predicted;
            logScore += score;
        }
        return ("", 0);
    }

    private (int Token, double LogScore) BestToken(OrtValue output)
    {
        var logits = output.GetTensorDataAsSpan<float>();
        var best = 0;
        for (var i = 1; i < _vocabulary.Length; i++)
            if (logits[i] > logits[best]) best = i;
        double sum = 0;
        for (var i = 0; i < _vocabulary.Length; i++) sum += Math.Exp(logits[i] - logits[best]);
        return (best, -Math.Log(sum));
    }

    private static void CopyStep(OrtValue step, float[] cache, int index)
    {
        var slice = step.GetTensorDataAsSpan<float>();
        for (var head = 0; head < AttentionHeads; head++)
            slice.Slice(head * HeadSize, HeadSize).CopyTo(cache.AsSpan((head * SequenceLength + index) * HeadSize, HeadSize));
    }

    private static float[] Preprocess(SKBitmap crop, double margin)
    {
        // Match the Python model input: a centered, aspect-preserving RGB crop on white.
        var border = Math.Round(Math.Min(crop.Width, crop.Height) * margin);
        var scale = ImageSize / (Math.Max(crop.Width, crop.Height) + 2 * border);
        var width = Math.Max(1, (int)(crop.Width * scale));
        var height = Math.Max(1, (int)(crop.Height * scale));
        using var square = new SKBitmap(ImageSize, ImageSize, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(square);
        using var image = SKImage.FromBitmap(crop);
        canvas.Clear(SKColors.White);
        var left = (ImageSize - width) / 2;
        var top = (ImageSize - height) / 2;
        canvas.DrawImage(image, new SKRect(left, top, left + width, top + height), new SKSamplingOptions(SKFilterMode.Linear));
        canvas.Flush();
        var bytes = square.GetPixelSpan();
        const int plane = ImageSize * ImageSize;
        var pixels = new float[3 * plane];
        for (var i = 0; i < plane; i++)
        {
            pixels[i] = bytes[4 * i + 2] / 255f;
            pixels[plane + i] = bytes[4 * i + 1] / 255f;
            pixels[2 * plane + i] = bytes[4 * i] / 255f;
        }
        return pixels;
    }

    public void Dispose()
    {
        _decoderStep.Dispose();
        _decoderStart.Dispose();
        _encoder.Dispose();
    }
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace Moxzk.Desktop.Ocr;

// Snipping Tool's OneOCR ABI, as used by the Python reference's oneocr adapter.
// Keep its DLLs and native handles inside the OneOCR subprocess.
internal sealed class OneOcrNative : IDisposable
{
    private readonly nint _runtime;
    private readonly nint _library;
    private readonly ReleaseHandle _releasePipeline, _releaseOptions, _releaseResult;
    private readonly RunPipeline _recognize;
    private readonly ReadHandle _lineCount, _lineText, _lineBounds, _lineWordCount;
    private readonly ReadAt _lineAt, _wordAt;
    private readonly ReadFloat _wordConfidence;
    private long _pipeline, _options;

    public OneOcrNative(string directory)
    {
        _runtime = Load(Path.Combine(directory, "onnxruntime.dll"));
        try
        {
            _library = Load(Path.Combine(directory, "oneocr.dll"));
            _releasePipeline = Export<ReleaseHandle>("ReleaseOcrPipeline");
            _releaseOptions = Export<ReleaseHandle>("ReleaseOcrProcessOptions");
            _releaseResult = Export<ReleaseHandle>("ReleaseOcrResult");
            _recognize = Export<RunPipeline>("RunOcrPipeline");
            _lineCount = Export<ReadHandle>("GetOcrLineCount");
            _lineAt = Export<ReadAt>("GetOcrLine");
            _lineText = Export<ReadHandle>("GetOcrLineContent");
            _lineBounds = Export<ReadHandle>("GetOcrLineBoundingBox");
            _lineWordCount = Export<ReadHandle>("GetOcrLineWordCount");
            _wordAt = Export<ReadAt>("GetOcrWord");
            _wordConfidence = Export<ReadFloat>("GetOcrWordConfidence");
            var releaseInit = Export<ReleaseHandle>("ReleaseOcrInitOptions");
            long init = 0;
            try
            {
                Check(Export<CreateOptions>("CreateOcrInitOptions")(out init));
                Check(Export<SetFlag>("OcrInitOptionsSetUseModelDelayLoad")(init, 0));
                Check(Export<CreatePipeline>("CreateOcrPipeline")(
                    Path.Combine(directory, "oneocr.onemodel"), "kj)TGtrK>f]b[Piow.gU+nC@s\"\"\"\"\"\"4", init, out _pipeline));
                Check(Export<CreateOptions>("CreateOcrProcessOptions")(out _options));
                Check(Export<SetLimit>("OcrProcessOptionsSetMaxRecognitionLineCount")(_options, 1000));
                if (NativeLibrary.TryGetExport(_library, "OcrProcessOptionsSetEnableWordLevelConfidence", out var enableConfAddr))
                    Marshal.GetDelegateForFunctionPointer<SetFlag>(enableConfAddr)(_options, 1);
            }
            finally
            {
                if (init != 0) releaseInit(init);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal sealed record ReadResult(string Text, float? AverageConfidence, float? MaxConfidence, float? MinConfidence,
        string? ColumnAlternative = null);

    internal string Read(SKBitmap bitmap) => ReadDetailed(bitmap).Text;

    internal static Action<SKBitmap, IReadOnlyList<DetectedLine>, ReadResult>? TestObserver { get; set; }

    internal ReadResult ReadDetailed(SKBitmap bitmap)
    {
        var lines = ReadLines(bitmap);
        var original = JoinLines(lines);
        var (avg, max, min) = ConfidenceStats(lines);
        ReadResult? result;
        try { result = ReadVertical(bitmap, lines, original); }
        catch (InvalidDataException) { result = null; }
        if (result is not null && ColumnAlternative(lines, result.Text) is { } alternative)
            result = result with { ColumnAlternative = alternative };
        result ??= new(original, avg, max, min);
        if (result.ColumnAlternative is null && GroupVertical(lines, result.Text) is { } grouped)
            result = result with { ColumnAlternative = grouped };
        TestObserver?.Invoke(bitmap, lines, result);
        return result;
    }

    // Group within one crop only. Compare to a fixed column centre to avoid chaining
    // neighbouring columns through a fragment that lies between them.
    internal static string? GroupVertical(IReadOnlyList<DetectedLine> lines, string current)
    {
        if (lines.Count is < 2 or > 16 || !current.Any(JapaneseOcr.IsKana) ||
            lines.Any(l => l.Bounds is not { } b || !float.IsFinite(b.CenterX + b.Top + b.Height) ||
                b.Width <= 0 || b.Height <= 0 || l.Text.Length == 0 || l.Text.Contains('\n') ||
                (!l.Text.Any(IsCjk) && l.Text is not ("!" or "?" or ":" or "…")) ||
                l.Confidences is not { Length: > 0 } scores ||
                scores.Any(s => !float.IsFinite(s) || s < .85f))) return null;

        var ordered = lines.OrderByDescending(l => l.Bounds!.Value.CenterX).ToArray();
        var width = ordered.Max(l => l.Bounds!.Value.Width);
        var groups = new List<string>();
        float? previousLeft = null;
        for (int i = 0; i < ordered.Length;)
        {
            var start = i++;
            var anchor = ordered[start].Bounds!.Value.CenterX;
            while (i < ordered.Length && anchor - ordered[i].Bounds!.Value.CenterX <= width * .28f) i++;
            var parts = ordered[start..i].OrderBy(l => l.Bounds!.Value.Top).ToArray();
            var box = parts[0].Bounds!.Value;
            if (box.Width < width * .65f || !parts[0].Text.Any(IsCjk) ||
                (parts.Length == 1 && box.Height < box.Width * 1.25f)) return null;
            var bottom = box.Top + box.Height;
            var left = box.Left;
            foreach (var part in parts.Skip(1))
            {
                var next = part.Bounds!.Value;
                if (next.Top < bottom - width * .1f || next.Top > bottom + width * .8f ||
                    (part.Text.Any(IsCjk) && next.Width < width * .65f)) return null;
                bottom = next.Top + next.Height;
                left = Math.Min(left, next.Left);
            }
            if (previousLeft is float edge && parts.Any(p => p.Bounds!.Value.Left + p.Bounds.Value.Width > edge + width * .15f))
                return null;
            previousLeft = left;
            groups.Add(string.Concat(parts.Select(p => p.Text)));
        }

        var joined = string.Join('\n', groups);
        if (joined == current) return null;
        // Reflow only unchanged text, or recover a fragmented outer column
        // when all surviving columns still match verbatim.
        if (joined.Replace("\n", "") == current.Replace("\n", "") ||
            lines.Select(l => l.Text).Order(StringComparer.Ordinal).SequenceEqual(current.Split('\n').Order(StringComparer.Ordinal)))
            return joined;
        if (groups.Count >= 3 && groups.Count < lines.Count &&
            (string.Join('\n', groups.Skip(1)) == current || string.Join('\n', groups.SkipLast(1)) == current))
            return joined;
        return null;
    }

    // Only offer intact outer columns. Never replace a corrected character or reorder the middle.
    internal static string? ColumnAlternative(IReadOnlyList<DetectedLine> lines, string corrected)
    {
        var kept = corrected.Split('\n');
        if (kept.Length < 2 || kept.Length >= lines.Count || !corrected.Any(JapaneseOcr.IsKana) ||
            lines.Any(l => l.Bounds is not { } b || b.Width <= 0 || b.Height <= b.Width * 1.25f ||
                !l.Text.Any(IsCjk) || l.Text.Contains('\n'))) return null;

        var columns = lines.OrderByDescending(l => l.Bounds!.Value.CenterX).ToArray();
        var widths = columns.Select(l => l.Bounds!.Value.Width).Order().ToArray();
        var median = (widths[(widths.Length - 1) / 2] + widths[widths.Length / 2]) / 2;
        for (int i = 0; i < columns.Length; i++)
        {
            var box = columns[i].Bounds!.Value;
            if (box.Width < median * .70f) return null;
            if (i > 0 && columns[i - 1].Bounds!.Value.Left < box.Left + box.Width * .85f) return null;
        }

        var start = Array.FindIndex(columns, l => l.Text == kept[0]);
        if (start < 0 || start + kept.Length > columns.Length) return null;
        for (int i = 0; i < columns.Length; i++)
        {
            if (i >= start && i < start + kept.Length)
            {
                if (columns[i].Text != kept[i - start]) return null;
            }
            else if (kept.Contains(columns[i].Text) || columns[i].Confidences is not { Length: > 0 } scores ||
                scores.Any(score => !float.IsFinite(score) || score < .85f)) return null;
        }
        return string.Join('\n', columns.Select(l => l.Text));
    }

    private static (float? Average, float? Max, float? Min) ConfidenceStats(IEnumerable<DetectedLine> lines)
    {
        float sum = 0, max = 0, min = float.MaxValue;
        var count = 0;
        foreach (var line in lines)
        {
            if (line.Confidences is not { Length: > 0 } scores) continue;
            foreach (var score in scores)
            {
                if (!float.IsFinite(score)) continue;
                sum += score;
                if (score > max) max = score;
                if (score < min) min = score;
                count++;
            }
        }
        return count > 0 ? (sum / count, max, min) : (null, null, null);
    }

    private static string JoinLines(List<DetectedLine> lines) =>
        string.Join('\n', lines.OrderBy(line => line.Bounds?.Top ?? line.Index).ThenBy(line => line.Bounds?.Left ?? 0).Select(line => line.Text)).Trim();

    private List<DetectedLine> ReadLines(SKBitmap bitmap)
    {
        var width = Math.Max(50, bitmap.Width);
        var height = Math.Max(50, bitmap.Height);
        using var padded = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(padded))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(bitmap, (width - bitmap.Width) / 2, (height - bitmap.Height) / 2);
        }
        var image = new ImageData { Type = 3, Width = width, Height = height, Reserved = 0, Stride = padded.RowBytes, Pixels = padded.GetPixels() };
        long result = 0;
        try
        {
            Check(_recognize(_pipeline, ref image, _options, out result));
            Check(_lineCount(result, out var count));
            if (count is < 0 or > 1000) throw new InvalidDataException("Unexpected OneOCR line count.");
            var lines = new List<DetectedLine>((int)count);
            var characters = 0;
            for (var i = 0; i < count; i++)
            {
                Check(_lineAt(result, i, out var line));
                Check(_lineText(line, out var textAddress));
                var text = Marshal.PtrToStringUTF8((nint)textAddress);
                if (string.IsNullOrEmpty(text)) continue;
                characters += text.Length + 1;
                if (characters > 20_000) throw new InvalidDataException("OneOCR result is too long.");
                var confidences = ReadWordConfidences(line);
                if (_lineBounds(line, out var boundsAddress) != 0 || boundsAddress == 0)
                {
                    lines.Add(new(i, null, text, confidences));
                    continue;
                }
                var bounds = Marshal.PtrToStructure<Bounds>((nint)boundsAddress);
                // Retain the Python worker's correction for inverted Latin lines.
                if (bounds.X1 > bounds.X2 && bounds.Y1 > bounds.Y4 && text.All(char.IsAscii))
                    text = new string(text.Reverse().ToArray());
                lines.Add(new(i, bounds, text, confidences));
            }
            return lines;
        }
        finally
        {
            if (result != 0) _releaseResult(result);
        }
    }

    private float[]? ReadWordConfidences(long line)
    {
        if (_lineWordCount(line, out var count) != 0 || count is <= 0 or > 1000) return null;
        var scores = new float[(int)count];
        var valid = 0;
        for (var w = 0; w < count; w++)
        {
            if (_wordAt(line, w, out var word) != 0 || word == 0) continue;
            if (_wordConfidence(word, out var conf) == 0 && float.IsFinite(conf) && conf is >= 0f and <= 1f)
                scores[valid++] = conf;
        }
        if (valid == 0) return null;
        return valid == scores.Length ? scores : scores[..valid];
    }

    private ReadResult? ReadVertical(SKBitmap bitmap, List<DetectedLine> lines, string original)
    {
        var originalCjk = original.Count(IsCjk);
        if (originalCjk < 2 || originalCjk * 2 < original.Count(char.IsLetterOrDigit) ||
            bitmap.Height < bitmap.Width * .85 || (long)bitmap.Width * bitmap.Height > 500_000)
            return null;
        var pixels = bitmap.Pixels;
        var darkness = new bool[pixels.Length];
        var counts = new int[bitmap.Width];
        var light = 0;
        for (var i = 0; i < pixels.Length; i++)
        {
            var pixel = pixels[i];
            var brightness = (pixel.Red + pixel.Green + pixel.Blue) / 3;
            if (brightness > 200) light++;
            if (brightness >= 145) continue;
            darkness[i] = true;
            counts[i % bitmap.Width]++;
        }
        if (light < pixels.Length * .65) return null;

        var scrambled = LooksHorizontallyScrambled(lines);
        var columns = FilterColumns(ChineseVerticalOcr.FindColumns(bitmap, darkness, counts), bitmap);
        if (columns.Count >= 2 || (columns.Count == 1 && !scrambled &&
            !lines.Any(line => line.Bounds is { } bounds && bounds.Height > bounds.Width * 1.34 && line.Text.Any(IsCjk))))
        {
            var reading = ReadColumns(bitmap, columns, lines, original, originalCjk, useExisting: true);
            if (reading is not null) return reading;
        }

        if (ChineseVerticalOcr.RemoveEdgeInk(bitmap.Width, bitmap.Height, pixels, darkness, counts, default))
        {
            var cleanedColumns = FilterColumns(ChineseVerticalOcr.FindColumns(bitmap, darkness, counts), bitmap);
            if (cleanedColumns.Count >= 2)
            {
                using var cleaned = new SKBitmap(bitmap.Width, bitmap.Height) { Pixels = pixels };
                var reading = ReadColumns(cleaned, cleanedColumns, lines, original, originalCjk, useExisting: false);
                if (reading is not null) return reading;
            }
        }

        if ((scrambled || columns.Count == 0) && bitmap.Width >= 48 && bitmap.Height >= 64)
        {
            var deskewed = ReadDeskewed(bitmap, lines, original, originalCjk);
            if (deskewed is not null && (scrambled || deskewed.AverageConfidence is not { } dAvg ||
                ConfidenceStats(lines).Average is not { } oAvg || dAvg >= oAvg))
                return deskewed;
        }

        return null;
    }

    private static List<SKRectI> FilterColumns(List<SKRectI> columns, SKBitmap bitmap)
    {
        if (columns.Count == 0 || (columns.Count == 1 && bitmap.Height < bitmap.Width * 1.1)) return [];
        var widest = columns.Max(column => column.Width);
        columns.RemoveAll(column => column.Width < widest * .53);
        return columns;
    }

    private static bool LooksHorizontallyScrambled(List<DetectedLine> lines)
    {
        if (lines.Count < 2) return false;
        var horizontalShort = 0;
        foreach (var line in lines)
        {
            if (line.Bounds is not { } b) continue;
            var letters = line.Text.Count(char.IsLetterOrDigit);
            if (b.Width >= b.Height * 1.15f && letters is >= 1 and <= 5) horizontalShort++;
        }
        return horizontalShort >= 2 && horizontalShort * 2 >= lines.Count;
    }

    private ReadResult? ReadDeskewed(SKBitmap bitmap, List<DetectedLine> lines, string original, int originalCjk)
    {
        ReadOnlySpan<float> angles = [-15f, -12f, -8f, 8f, 12f, 15f];
        SKBitmap? bestBitmap = null;
        List<SKRectI>? bestColumns = null;
        var bestScore = -1;
        try
        {
            foreach (var angle in angles)
            {
                var rotated = ChineseVerticalOcr.RotateOnWhite(bitmap, angle);
                List<SKRectI> cols;
                try { cols = FilterColumns(ChineseVerticalOcr.FindColumnsForBitmap(rotated), rotated); }
                catch { rotated.Dispose(); throw; }
                if (cols.Count < 2)
                {
                    rotated.Dispose();
                    continue;
                }
                var score = cols.Count * 10_000 - cols.Sum(c => c.Width);
                if (score > bestScore)
                {
                    bestBitmap?.Dispose();
                    bestBitmap = rotated;
                    bestColumns = cols;
                    bestScore = score;
                }
                else
                {
                    rotated.Dispose();
                }
            }
            if (bestBitmap is null || bestColumns is null) return null;
            return ReadColumns(bestBitmap, bestColumns, lines, original, originalCjk, useExisting: false);
        }
        finally
        {
            bestBitmap?.Dispose();
        }
    }

    private ReadResult? ReadColumns(SKBitmap bitmap, List<SKRectI> columns, List<DetectedLine> lines, string original, int originalCjk, bool useExisting)
    {
        // A tall native line with the expected placement can retain wording
        // from the initial read. Ignore small side annotations between columns.
        var padding = (Math.Max(50, bitmap.Width) - bitmap.Width) / 2;
        var rotate = original.Count(JapaneseOcr.IsKana) < 2;
        var readings = new List<string>(columns.Count);
        var collected = new List<DetectedLine>();
        foreach (var column in columns.AsEnumerable().Reverse())
        {
            var center = (column.Left + column.Right) / 2.0 + padding;
            var main = useExisting ? lines.Where(line => IsMainColumn(line, column, center)).ToArray() : [];
            var existing = main.Length == 1 ? main[0] : null;
            using var crop = CropColumn(bitmap, column, rotate);
            var candidateLines = ReadLines(crop);
            var candidate = JoinLines(candidateLines);
            if (rotate && candidate.Count(char.IsAsciiLetter) > original.Count(char.IsAsciiLetter))
            {
                using var upright = CropColumn(bitmap, column, rotate: false);
                candidateLines = ReadLines(upright);
                candidate = JoinLines(candidateLines);
            }
            if (existing is not null)
            {
                var existingCjk = existing.Text.Count(IsCjk);
                var candidateCjk = candidate.Count(IsCjk);
                var existingAvg = ConfidenceStats([existing]).Average;
                var candidateAvg = ConfidenceStats(candidateLines).Average;
                var keepExisting = existingCjk > candidateCjk || !candidate.Any(IsCjk) ||
                    (existingCjk == candidateCjk && (candidateAvg is null || existingAvg is null || existingAvg >= candidateAvg - .01f));
                if (keepExisting)
                {
                    candidate = existing.Text;
                    candidateLines = [existing];
                }
            }
            if (candidate.Length == 0) return null;
            readings.Add(candidate);
            collected.AddRange(candidateLines);
        }
        var text = string.Join('\n', readings);
        if (text.Count(IsCjk) < originalCjk * .67) return null;
        var (avg, max, min) = ConfidenceStats(collected);
        return new(text, avg, max, min);
    }

    private static bool IsMainColumn(DetectedLine line, SKRectI column, double center) =>
        line.Bounds is { } bounds && Math.Abs(bounds.CenterX - center) <= column.Width * .45 &&
        bounds.Height > bounds.Width * 1.25 && bounds.Width >= column.Width * .70 && line.Text.Any(IsCjk);

    private static SKBitmap CropColumn(SKBitmap bitmap, SKRectI column, bool rotate)
    {
        var pad = Math.Max(4, (int)Math.Round(column.Width * .15));
        var source = new SKRect(Math.Max(0, column.Left - pad), Math.Max(0, column.Top - pad),
            Math.Min(bitmap.Width, column.Right + pad), Math.Min(bitmap.Height, column.Bottom + pad));
        var image = rotate ? new SKBitmap((int)source.Height, (int)source.Width) : new SKBitmap((int)source.Width, (int)source.Height);
        using var canvas = new SKCanvas(image);
        if (rotate)
        {
            canvas.Translate(0, source.Width);
            canvas.RotateDegrees(-90);
        }
        canvas.DrawBitmap(bitmap, source, new SKRect(0, 0, source.Width, source.Height));
        return image;
    }

    private static bool IsCjk(char value) => JapaneseOcr.IsKana(value) || value is >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';
    internal sealed record DetectedLine(int Index, Bounds? Bounds, string Text, float[]? Confidences);

    public void Dispose()
    {
        if (_options != 0) _releaseOptions(_options);
        if (_pipeline != 0) _releasePipeline(_pipeline);
        if (_library != 0) NativeLibrary.Free(_library);
        NativeLibrary.Free(_runtime);
    }

    private T Export<T>(string symbol) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, symbol));

    private static nint Load(string file)
    {
        const uint dllDirectoryAndDefaultDirectories = 0x1100;
        var handle = LoadLibraryEx(file, 0, dllDirectoryAndDefaultDirectories);
        return handle != 0 ? handle : throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private static void Check(long status)
    {
        if (status != 0) throw new InvalidDataException($"OneOCR native status {status}.");
    }

    [DllImport("kernel32.dll", EntryPoint = "LoadLibraryExW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadLibraryEx(string file, nint reserved, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct ImageData
    {
        public int Type, Width, Height, Reserved;
        public long Stride;
        public nint Pixels;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Bounds
    {
        public float X1, Y1, X2, Y2, X3, Y3, X4, Y4;
        public readonly float Left => Math.Min(Math.Min(X1, X2), Math.Min(X3, X4));
        public readonly float Top => Math.Min(Math.Min(Y1, Y2), Math.Min(Y3, Y4));
        public readonly float Width => Math.Max(Math.Max(X1, X2), Math.Max(X3, X4)) - Left;
        public readonly float Height => Math.Max(Math.Max(Y1, Y2), Math.Max(Y3, Y4)) - Top;
        public readonly float CenterX => Left + Width / 2;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate long CreateOptions(out long options);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate long SetFlag(long options, byte value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate long SetLimit(long options, long value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate long CreatePipeline([MarshalAs(UnmanagedType.LPUTF8Str)] string model,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string key, long options, out long pipeline);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate long RunPipeline(long pipeline, ref ImageData image, long options, out long result);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate long ReadHandle(long handle, out long value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate long ReadAt(long handle, long index, out long value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate long ReadFloat(long handle, out float value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void ReleaseHandle(long handle);
}

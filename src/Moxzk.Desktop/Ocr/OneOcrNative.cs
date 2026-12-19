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
    private readonly ReadHandle _lineCount, _lineText, _lineBounds;
    private readonly ReadAt _lineAt;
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

    internal string Read(SKBitmap bitmap)
    {
        var lines = ReadLines(bitmap);
        var original = JoinLines(lines);
        try { return ReadVertical(bitmap, lines, original) ?? original; }
        catch (InvalidDataException) { return original; }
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
                if (_lineBounds(line, out var boundsAddress) != 0 || boundsAddress == 0)
                {
                    lines.Add(new(i, null, text));
                    continue;
                }
                var bounds = Marshal.PtrToStructure<Bounds>((nint)boundsAddress);
                // Retain the Python worker's correction for inverted Latin lines.
                if (bounds.X1 > bounds.X2 && bounds.Y1 > bounds.Y4 && text.All(char.IsAscii))
                    text = new string(text.Reverse().ToArray());
                lines.Add(new(i, bounds, text));
            }
            return lines;
        }
        finally
        {
            if (result != 0) _releaseResult(result);
        }
    }

    private string? ReadVertical(SKBitmap bitmap, List<DetectedLine> lines, string original)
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

        var columns = ChineseVerticalOcr.FindColumns(bitmap, darkness, counts);
        if (columns.Count == 0 || (columns.Count == 1 && bitmap.Height < bitmap.Width * 1.1)) return null;
        var widest = columns.Max(column => column.Width);
        columns.RemoveAll(column => column.Width < widest * .53);
        if (columns.Count == 1 && lines.Any(line => line.Bounds is { } bounds && bounds.Height > bounds.Width * 1.34 && line.Text.Any(IsCjk)))
            return null;

        // A tall native line with the expected placement can retain wording
        // from the initial read. Ignore small side annotations between columns.
        var padding = (Math.Max(50, bitmap.Width) - bitmap.Width) / 2;
        var rotate = original.Count(JapaneseOcr.IsKana) < 2;
        var readings = new List<string>(columns.Count);
        foreach (var column in columns.AsEnumerable().Reverse())
        {
            var center = (column.Left + column.Right) / 2.0 + padding;
            var main = lines.Where(line => IsMainColumn(line, column, center)).ToArray();
            var existing = main.Length == 1 ? main[0].Text : "";
            using var crop = CropColumn(bitmap, column, rotate);
            var candidate = JoinLines(ReadLines(crop));
            if (rotate && candidate.Count(char.IsAsciiLetter) > original.Count(char.IsAsciiLetter))
            {
                using var upright = CropColumn(bitmap, column, rotate: false);
                candidate = JoinLines(ReadLines(upright));
            }
            if (existing.Count(IsCjk) >= candidate.Count(IsCjk) || !candidate.Any(IsCjk))
                candidate = existing;
            if (candidate.Length == 0) return null;
            readings.Add(candidate);
        }
        var text = string.Join('\n', readings);
        return text.Count(IsCjk) >= originalCjk * .67 ? text : null;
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
    private sealed record DetectedLine(int Index, Bounds? Bounds, string Text);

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
    private struct Bounds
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
    private delegate void ReleaseHandle(long handle);
}

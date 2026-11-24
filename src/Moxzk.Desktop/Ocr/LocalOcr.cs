using RapidOcrNet;
using SkiaSharp;
using Moxzk.Desktop.Editing;
using Microsoft.ML.OnnxRuntime;
using Moxzk.Desktop.Cleaning;
using System.Globalization;
using System.Text;

namespace Moxzk.Desktop.Ocr;

public sealed class OcrException(string message) : Exception(message);
public sealed record OcrSuggestion(string Text, byte[] Preview)
{
    public string Status { get; init; } = "readable";
    public string Script { get; init; } = "";
    public string Language { get; init; } = "und";
}

public static class LocalOcr
{
    private static readonly SerializedModel<RapidOcr> Cache = new();
    internal static void ReleaseResources() { Cache.Dispose(); OcrScriptClassifier.ReleaseResources(); }
    public static Task<OcrSuggestion> ReadAsync(PageDocument page, SourceRegion region, CancellationToken cancellationToken = default) => ReadCoreAsync(page, region, false, cancellationToken);
    internal static Task<OcrSuggestion> ReadDraftAsync(PageDocument page, SourceRegion region, CancellationToken cancellationToken = default) => ReadCoreAsync(page, region, true, cancellationToken);
    private static Task<OcrSuggestion> ReadCoreAsync(PageDocument page, SourceRegion region, bool allowEmpty, CancellationToken cancellationToken) => Task.Run<OcrSuggestion>(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (page.Artwork.IsEmpty || page.Artwork.Length > 64 * 1024 * 1024 || page.PixelWidth < 1 || page.PixelHeight < 1 ||
                (long)page.PixelWidth * page.PixelHeight > 32_000_000 ||
                !double.IsFinite(region.X) || !double.IsFinite(region.Y) || !double.IsFinite(region.Width) || !double.IsFinite(region.Height) ||
                region.X < 0 || region.Y < 0 || region.Width < 1 || region.Height < 1 ||
                region.X + region.Width > page.PixelWidth + .001 || region.Y + region.Height > page.PixelHeight + .001)
                throw new OcrException("พื้นที่ต้นฉบับหรือภาพไม่ถูกต้อง · เลือกกรอบที่อยู่ภายในภาพ");
            using var input = new MemoryStream(page.Artwork.ToArray(), writable: false);
            using var stream = new SKManagedStream(input);
            using var codec = SKCodec.Create(stream) ?? throw new OcrException("อ่านภาพต้นฉบับไม่ได้");
            if (codec.Info.Width != page.PixelWidth || codec.Info.Height != page.PixelHeight)
                throw new OcrException("ขนาดภาพไม่ตรงกับข้อมูลหน้านี้");
            cancellationToken.ThrowIfCancellationRequested();
            using var artwork = SKBitmap.Decode(codec) ?? throw new OcrException("อ่านภาพต้นฉบับไม่ได้");
            var left = (int)Math.Floor(region.X);
            var top = (int)Math.Floor(region.Y);
            var right = Math.Min(page.PixelWidth, (int)Math.Ceiling(region.X + region.Width));
            var bottom = Math.Min(page.PixelHeight, (int)Math.Ceiling(region.Y + region.Height));
            using var crop = new SKBitmap(right - left, bottom - top);
            using (var canvas = new SKCanvas(crop))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(artwork, new SKRect(left, top, right, bottom), new SKRect(0, 0, crop.Width, crop.Height));
            }
            cancellationToken.ThrowIfCancellationRequested();
            var scale = Math.Min(1, Math.Min(320.0 / crop.Width, 180.0 / crop.Height));
            using var preview = new SKBitmap(Math.Max(1, (int)(crop.Width * scale)), Math.Max(1, (int)(crop.Height * scale)));
            using (var canvas = new SKCanvas(preview)) canvas.DrawBitmap(crop, new SKRect(0, 0, preview.Width, preview.Height));
            using var data = preview.Encode(SKEncodedImageFormat.Png, 100);
            var previewBytes = data.ToArray();
            await AutoOcrModels.EnsureClassifierAsync(cancellationToken).ConfigureAwait(false);
            var script = OcrScriptClassifier.Detect(crop, cancellationToken);
            if (script.Bucket is not { } bucket)
            {
                if (!allowEmpty) throw new OcrException("ยังอ่านกรอบนี้ในเครื่องไม่ได้ · ปรับกรอบหรือเลือก Google / Local OCR could not identify a supported script.");
                return new("", previewBytes) { Status = "unclear", Script = script.Script };
            }
            await AutoOcrModels.EnsureBucketAsync(bucket, cancellationToken).ConfigureAwait(false);
            var bundled = Path.Combine(AppContext.BaseDirectory, "models", "v5");
            var required = new[] { RapidOcr.DefaultDetModelPath, RapidOcr.DefaultClsModelPath }.Concat(bucket == "latin" ? [RapidOcr.DefaultRecModelPath, RapidOcr.DefaultKeysFilePath] : []);
            if (required.Any(file => !File.Exists(Path.Combine(bundled, file)))) throw new OcrException("ไฟล์ตัวอ่านมากับแอปไม่ครบ · เปิดชุดแอปล่าสุดใหม่ / Bundled OCR files are missing.");
            using var upright = script.Script.EndsWith("-dn", StringComparison.Ordinal) ? RotateUpsideDown(crop) : null;
            // The bundled Chinese orientation classifier can invert upright Thai
            // and other scripts. Use the script model's orientation instead.
            var result = Cache.Run(bucket, () => CreateEngine(bucket), engine => engine.Detect(upright ?? crop, RapidOcrOptions.Default with { DoAngle = false }, cancellationToken), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var text = result.StrRes.Trim();
            if (bucket == "arabic") text = ArabicLogicalOrder(text);
            if (string.IsNullOrWhiteSpace(text) && !allowEmpty) throw new OcrException("ยังอ่านข้อความในกรอบนี้ไม่ได้ · ปรับกรอบหรือเลือก Google / No readable text in this region.");
            if (text.Length > 20_000) throw new OcrException("ข้อความที่อ่านได้ยาวเกินไป · แบ่งกรอบต้นฉบับให้เล็กลง");
            var scores = result.TextBlocks.SelectMany(b => b.CharScores ?? []).ToArray();
            var status = text.Length == 0 ? "empty" : script.Confidence < .6 || script.Script.StartsWith("Common", StringComparison.Ordinal) || scores.Length == 0 || scores.Average() < .75 ? "unclear" : "readable";
            return new(text, previewBytes) { Status = status, Script = script.Script, Language = script.Script.Replace("_vert", "", StringComparison.Ordinal).Replace("-dn", "", StringComparison.Ordinal) + " · Auto" };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or OnnxRuntimeException or DllNotFoundException or TypeInitializationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new OcrException("เตรียมตัวอ่านอัตโนมัติไม่สำเร็จ · ตรวจอินเทอร์เน็ตและโมเดลใน Settings แล้วลองใหม่ / Auto OCR setup failed; check Local models in Settings.");
        }
    }, cancellationToken);
    private static RapidOcr CreateEngine(string bucket)
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "models", "v5");
        var rec = bucket == "latin" ? Path.Combine(bundled, RapidOcr.DefaultRecModelPath) : Path.Combine(AutoOcrModels.DirectoryPath, AutoOcrModels.ForBucket(bucket)[0].File);
        var dict = bucket == "latin" ? Path.Combine(bundled, RapidOcr.DefaultKeysFilePath) : Path.Combine(AutoOcrModels.DirectoryPath, AutoOcrModels.ForBucket(bucket)[1].File);
        var engine = new RapidOcr();
        try { engine.InitModels(Path.Combine(bundled, RapidOcr.DefaultDetModelPath), Path.Combine(bundled, RapidOcr.DefaultClsModelPath), rec, dict, numThread: 4); return engine; }
        catch { engine.Dispose(); throw; }
    }
    private static SKBitmap RotateUpsideDown(SKBitmap crop)
    {
        var upright = new SKBitmap(crop.Width, crop.Height);
        using var canvas = new SKCanvas(upright); canvas.Translate(crop.Width, crop.Height); canvas.RotateDegrees(180); canvas.DrawBitmap(crop, 0, 0);
        return upright;
    }
    // PaddleOCR's Arabic models emit visual order; preserve Latin/numeric runs
    // while reversing RTL text units into logical storage order.
    internal static string ArabicLogicalOrder(string text) => string.Join('\n', text.ReplaceLineEndings("\n").Split('\n').Select(line =>
    {
        var units = new List<string>(); var latin = new StringBuilder();
        void FlushLatin()
        {
            if (latin.Length == 0) return;
            var value = latin.ToString(); var core = value.Trim(' ');
            var leading = value.Length - value.TrimStart(' ').Length; var trailing = value.Length - value.TrimEnd(' ').Length;
            if (core.Length == 0) units.Add(value);
            else { if (leading > 0) units.Add(new(' ', leading)); units.Add(core); if (trailing > 0) units.Add(new(' ', trailing)); }
            latin.Clear();
        }
        var elements = StringInfo.GetTextElementEnumerator(line);
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement(); var c = element[0];
            if (element.Length == 1 && (char.IsAsciiLetterOrDigit(c) || " :*./%+-".Contains(c))) latin.Append(element);
            else { FlushLatin(); units.Add(element); }
        }
        FlushLatin();
        units.Reverse(); return string.Concat(units);
    }));
}

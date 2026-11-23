using RapidOcrNet;
using SkiaSharp;
using Moxzk.Desktop.Editing;
using Microsoft.ML.OnnxRuntime;

namespace Moxzk.Desktop.Ocr;

public sealed class OcrException(string message) : Exception(message);
public sealed record OcrSuggestion(string Text, byte[] Preview);

public static class LocalOcr
{
    public static Task<OcrSuggestion> ReadAsync(PageDocument page, SourceRegion region, CancellationToken cancellationToken = default) => ReadCoreAsync(page, region, false, cancellationToken);
    internal static Task<OcrSuggestion> ReadDraftAsync(PageDocument page, SourceRegion region, CancellationToken cancellationToken = default) => ReadCoreAsync(page, region, true, cancellationToken);
    private static Task<OcrSuggestion> ReadCoreAsync(PageDocument page, SourceRegion region, bool allowEmpty, CancellationToken cancellationToken) => Task.Run(() =>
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
            // Each request owns its sessions, so closing/cancelling never disposes another run's native state.
            using var engine = new RapidOcr();
            var models = Path.Combine(AppContext.BaseDirectory, "models", "v5");
            engine.InitModels(Path.Combine(models, RapidOcr.DefaultDetModelPath), Path.Combine(models, RapidOcr.DefaultClsModelPath),
                Path.Combine(models, RapidOcr.DefaultRecModelPath), Path.Combine(models, RapidOcr.DefaultKeysFilePath), numThread: 4);
            cancellationToken.ThrowIfCancellationRequested();
            var result = engine.Detect(crop, RapidOcrOptions.Default, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var text = result.StrRes.Trim();
            if (string.IsNullOrWhiteSpace(text) && !allowEmpty) throw new OcrException("ตัวอ่านในเครื่องอ่านกรอบนี้ไม่ได้ · รองรับ English/Latin · เลือก Google สำหรับญี่ปุ่น/จีน หรือปรับกรอบ / Local OCR could not read this region.");
            if (text.Length > 20_000) throw new OcrException("ข้อความที่อ่านได้ยาวเกินไป · แบ่งกรอบต้นฉบับให้เล็กลง");
            var scale = Math.Min(1, Math.Min(320.0 / crop.Width, 180.0 / crop.Height));
            using var preview = new SKBitmap(Math.Max(1, (int)(crop.Width * scale)), Math.Max(1, (int)(crop.Height * scale)));
            using (var canvas = new SKCanvas(preview)) canvas.DrawBitmap(crop, new SKRect(0, 0, preview.Width, preview.Height));
            using var data = preview.Encode(SKEncodedImageFormat.Png, 100);
            return new OcrSuggestion(text, data.ToArray());
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OnnxRuntimeException or DllNotFoundException or TypeInitializationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new OcrException("เริ่ม OCR ไม่สำเร็จ · ตรวจไฟล์ models/v5 และ ONNX Runtime ในชุดแอป แล้วลองใหม่");
        }
    }, cancellationToken);
}

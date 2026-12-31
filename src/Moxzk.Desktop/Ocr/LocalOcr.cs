using RapidOcrNet;
using SkiaSharp;
using Moxzk.Desktop.Editing;
using Microsoft.ML.OnnxRuntime;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Processing.Gpu;
using System.Globalization;
using System.Text;

namespace Moxzk.Desktop.Ocr;

public class OcrException(string message) : Exception(message);
public sealed record OcrSuggestion(string Text, byte[] Preview)
{
    public string ReviewCandidate { get; init; } = "";
    public string? ColumnAlternative { get; init; }
    public string? RetryAlternative { get; init; }
    internal OneOcrRetry.Mode? RetryMode { get; init; }
    internal string? Alternative => ColumnAlternative ?? RetryAlternative;
    public string Status { get; init; } = "readable";
    public string Script { get; init; } = "";
    public string Language { get; init; } = "und";
}

public static class LocalOcr
{
    internal static readonly System.Diagnostics.ActivitySource Trace = new("Moxzk.Ocr");
    // Several ONNX sessions stay resident for each crop. Large per-session pools compete on small inputs.
    internal const int CropThreads = 2;
    // Keep the bundled reader warm when script detection switches to an optional language.
    private static readonly SerializedModel<RapidOcr> Latin = new();
    private static readonly SerializedModel<RapidOcr> OtherScripts = new();
    private static readonly SerializedModel<TextRecognizer> RecognizerCache = new();
    private static bool _japaneseAssetsVerified;
    private static long _oneOcrRetryAt;
    internal static bool ReleaseDownloadedModels() =>
        OtherScripts.TryReleaseCache() && RecognizerCache.TryReleaseCache() &&
        OcrScriptClassifier.ReleaseCachedModel() && JapaneseOcr.ReleaseCachedModel();

    internal static void ReleaseResources()
    {
        Latin.Dispose();
        OtherScripts.Dispose();
        RecognizerCache.Dispose();
        OcrScriptClassifier.ReleaseResources();
        JapaneseOcr.ReleaseResources();
        OneOcr.Stop();
    }
    public static Task<OcrSuggestion> ReadAsync(PageDocument page, SourceRegion region, CancellationToken cancellationToken = default) => ReadCoreAsync(page, region, false, cancellationToken);
    internal static Task<OcrSuggestion> ReadDraftAsync(PageDocument page, SourceRegion region, CancellationToken cancellationToken = default) => ReadCoreAsync(page, region, true, cancellationToken);
    internal static Task<OcrSuggestion> ReadOneOcrAsync(PageDocument page, SourceRegion region, bool allowEmpty, CancellationToken cancellationToken) =>
        ReadCoreAsync(page, region, allowEmpty, cancellationToken, ReadingEngine.OneOcr);
    internal static Task<OcrSuggestion> ReadLocalAsync(PageDocument page, SourceRegion region, ReadingEngine reader, bool allowEmpty, CancellationToken cancellationToken, bool includePreview = true) =>
        ReadCoreAsync(page, region, allowEmpty, cancellationToken, reader, includePreview);

    internal static SKBitmap SliceCrop(SKImage pageImage, int pixelWidth, int pixelHeight, SourceRegion region, out int left, out int top)
    {
        if (!double.IsFinite(region.X) || !double.IsFinite(region.Y) || !double.IsFinite(region.Width) || !double.IsFinite(region.Height) ||
            region.X < 0 || region.Y < 0 || region.Width < 1 || region.Height < 1 ||
            region.X + region.Width > pixelWidth + .001 || region.Y + region.Height > pixelHeight + .001)
            throw new OcrException("พื้นที่ต้นฉบับหรือภาพไม่ถูกต้อง · เลือกกรอบที่อยู่ภายในภาพ");
        left = (int)Math.Floor(region.X);
        top = (int)Math.Floor(region.Y);
        var right = Math.Min(pixelWidth, (int)Math.Ceiling(region.X + region.Width));
        var bottom = Math.Min(pixelHeight, (int)Math.Ceiling(region.Y + region.Height));
        var crop = new SKBitmap(right - left, bottom - top);
        try
        {
            using var canvas = new SKCanvas(crop);
            canvas.Clear(SKColors.White);
            canvas.DrawImage(pageImage, new SKRect(left, top, right, bottom), new SKRect(0, 0, right - left, bottom - top));
            return crop;
        }
        catch { crop.Dispose(); throw; }
    }

    internal static bool IsJapaneseScript(ScriptGuess script) =>
        script.Script is "Japanese" or "Japanese_vert" or "Japanese-dn" or "Japanese_vert-dn";

    internal static bool ShouldTryPrimaryJapanese(SKBitmap crop, TextRegionKind kind, ScriptGuess script, bool assumed) =>
        IsJapaneseScript(script) && (assumed || kind is TextRegionKind.Balloon or TextRegionKind.Unknown || crop.Height >= crop.Width * 1.5);

    internal static Task<OcrSuggestion> ReadCropLocalAsync(
        SKBitmap crop,
        SourceRegion region,
        int left,
        int top,
        ReadingEngine reader,
        bool allowEmpty,
        CancellationToken cancellationToken,
        bool includePreview = true,
        ScriptGuess? preclassifiedScript = null,
        string? precomputedJapaneseText = null) => Task.Run(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await ReadFromCropAsync(crop, region, left, top, allowEmpty, cancellationToken, reader, includePreview,
                preclassifiedScript, precomputedJapaneseText).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or OnnxRuntimeException or DllNotFoundException or TypeInitializationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new OcrException("เตรียมตัวอ่านอัตโนมัติไม่สำเร็จ · ตรวจอินเทอร์เน็ตและโมเดลในการตั้งค่าแล้วลองใหม่");
        }
    }, cancellationToken);

    private static Task<OcrSuggestion> ReadCoreAsync(PageDocument page, SourceRegion region, bool allowEmpty, CancellationToken cancellationToken,
        ReadingEngine reader = ReadingEngine.Local, bool includePreview = true) => Task.Run<OcrSuggestion>(async () =>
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
            var left = (int)Math.Floor(region.X);
            var top = (int)Math.Floor(region.Y);
            var right = Math.Min(page.PixelWidth, (int)Math.Ceiling(region.X + region.Width));
            var bottom = Math.Min(page.PixelHeight, (int)Math.Ceiling(region.Y + region.Height));
            using var crop = SkiaBuffers.CropPage(page, left, top, right, bottom,
                "ขนาดภาพไม่ตรงกับข้อมูลหน้านี้", "อ่านภาพต้นฉบับไม่ได้", msg => new OcrException(msg));
            return await ReadFromCropAsync(crop, region, left, top, allowEmpty, cancellationToken, reader, includePreview).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or OnnxRuntimeException or DllNotFoundException or TypeInitializationException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new OcrException("เตรียมตัวอ่านอัตโนมัติไม่สำเร็จ · ตรวจอินเทอร์เน็ตและโมเดลในการตั้งค่าแล้วลองใหม่");
        }
    }, cancellationToken);

    private static async Task<OcrSuggestion> ReadFromCropAsync(
        SKBitmap crop,
        SourceRegion region,
        int left,
        int top,
        bool allowEmpty,
        CancellationToken cancellationToken,
        ReadingEngine reader,
        bool includePreview,
        ScriptGuess? preclassifiedScript = null,
        string? precomputedJapaneseText = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] previewBytes;
        if (includePreview)
        {
            var scale = Math.Min(1, Math.Min(320.0 / crop.Width, 180.0 / crop.Height));
            using var preview = new SKBitmap(Math.Max(1, (int)(crop.Width * scale)), Math.Max(1, (int)(crop.Height * scale)));
            using (var canvas = new SKCanvas(preview)) canvas.DrawBitmap(crop, new SKRect(0, 0, preview.Width, preview.Height));
            using var data = preview.Encode(SKEncodedImageFormat.Png, 100);
            previewBytes = data.ToArray();
        }
        else
        {
            previewBytes = [];
        }
        if (reader == ReadingEngine.OneOcr)
            return await ReadOneOcrCoreAsync(crop, region, previewBytes, allowEmpty, cancellationToken).ConfigureAwait(false);

        ScriptGuess? forced = reader switch
        {
            ReadingEngine.Japanese => new("Japanese", "ch"),
            ReadingEngine.Chinese => new("Han", "ch"),
            ReadingEngine.English => new("Latin", "latin"),
            _ => null
        };
        ScriptGuess? detected = null;
        if (forced is null)
        {
            if (preclassifiedScript is not null)
            {
                detected = preclassifiedScript;
            }
            else
            {
                await AutoOcrModels.EnsureClassifierAsync(cancellationToken).ConfigureAwait(false);
                using (Trace.StartActivity("classify"))
                    detected = OcrScriptClassifier.Detect(crop, cancellationToken);
            }
            if (IsOtherScript(detected) && await TryReadOneOcrAsync(crop, detected, region.Kind, cancellationToken).ConfigureAwait(false) is { } other)
                return Complete(other, detected, previewBytes, allowEmpty, oneOcr: true);
        }
        var (text, script, result) = await RecognizeAsync(crop, region.Kind, cancellationToken, forced, detected,
            precomputedJapaneseText: precomputedJapaneseText).ConfigureAwait(false);
        if (script.Bucket == "latin" && result is not null)
            text = TryReadLatinFragments(crop, result, cancellationToken) ?? text;
        if (forced is null && text.Length == 0 && script.Bucket is null && region.Kind is TextRegionKind.Balloon or TextRegionKind.Unknown &&
            crop.Width is >= 28 and <= 160 && crop.Height is >= 16 and <= 72 && crop.Width >= crop.Height * 1.25)
        {
            // The script classifier can miss a short utterance even when the recognizer reads it clearly.
            var candidate = await RecognizeAsync(crop, region.Kind, cancellationToken, new("Latin", "latin"), pass: "shortLatin").ConfigureAwait(false);
            if (candidate.Result?.TextBlocks is [var line] && CountAsciiLetters(candidate.Text) >= 2 &&
                line.CharScores is { Length: > 0 } scores && scores.All(score => score >= .92f))
                (text, script, _) = candidate;
        }
        if (text.Length == 0 && region.Kind.IsOutsideBalloon() && IsDarkBackground(crop))
        {
            // Some outlined effects are white ink over dark artwork.
            // Only invert genuinely dark-background crops so black-on-white strokes
            // do not invert into white-on-black hallucinations.
            using var inverted = InvertBitmap(crop);
            var alternate = await RecognizeAsync(inverted, region.Kind, cancellationToken, forced, pass: "inverted").ConfigureAwait(false);
            if (alternate.Text.Length > 0) (text, script, _) = alternate;
        }
        if (text.Length == 0 && crop.Width <= 2048 && crop.Height <= 2048 &&
            region.TextShape is { } shape && shape.IsInside(region))
        {
            // Use the existing text outline to separate angled lettering
            // from nearby strokes when the ordinary read returns nothing.
            using var isolated = IsolateText(crop, shape, left, top);
            var alternate = await RecognizeAsync(isolated, region.Kind, cancellationToken, forced, pass: "isolated").ConfigureAwait(false);
            if (alternate.Text.Length > 0) (text, script, _) = alternate;
        }
        if (text.Length == 0 && ChineseVerticalOcr.CanRetryOutside(crop, region.Kind, script))
        {
            using var upright = script.Script.EndsWith("-dn", StringComparison.Ordinal) ? RotateUpsideDown(crop) : null;
            var candidate = script.Bucket == "ch"
                ? ChineseVerticalOcr.Read(upright ?? crop, text, script, cancellationToken, outside: true)
                : await TryReadCachedChineseAsync(() => ChineseVerticalOcr.Read(upright ?? crop, text, script, cancellationToken, outside: true), cancellationToken).ConfigureAwait(false);
            if (candidate is not null)
                (text, script) = (candidate, script.Bucket == "ch" ? script : new("Common", "ch"));
        }
        if (text.Length == 0 && ChineseVerticalOcr.CanRetryHeading(crop, region.Kind, script) &&
            await TryReadCachedChineseAsync(() => ChineseVerticalOcr.ReadHeading(crop, cancellationToken), cancellationToken).ConfigureAwait(false) is { } heading)
            (text, script) = (heading, forced ?? new("Common", "ch"));
        if (text.Length == 0 && detected is { } ambiguous && BaseScript(ambiguous) is "" or "Common" &&
            await TryReadOneOcrAsync(crop, ambiguous, region.Kind, cancellationToken).ConfigureAwait(false) is { } alternative)
            return Complete(alternative, ambiguous, previewBytes, allowEmpty, oneOcr: true);
        return Complete(text, script, previewBytes, allowEmpty, forced: forced is not null);
    }

    private static OcrSuggestion Complete(string text, ScriptGuess script, byte[] preview, bool allowEmpty, bool oneOcr = false, bool forced = false)
    {
        var empty = string.IsNullOrWhiteSpace(text);
        if (empty && !allowEmpty) throw new OcrException("ยังอ่านข้อความในกรอบนี้ไม่ได้ · ปรับกรอบหรือเปลี่ยนตัวอ่าน");
        if (text.Length > 20_000) throw new OcrException("ข้อความที่อ่านได้ยาวเกินไป · แบ่งกรอบต้นฉบับให้เล็กลง");
        var language = BaseScript(script);
        if (language.Length == 0) language = "und";
        if (oneOcr) language += " · OneOCR";
        else if (script.Bucket is null) language = "und";
        else if (!forced) language += " · Auto";
        return new(text, preview) { Status = empty ? "empty" : "readable", Script = script.Script, Language = language };
    }

    private static string BaseScript(ScriptGuess script) =>
        script.Script.Replace("_vert", "", StringComparison.Ordinal).Replace("-dn", "", StringComparison.Ordinal);

    private static bool IsOtherScript(ScriptGuess script) =>
        BaseScript(script) is not ("" or "Common" or "Latin" or "Japanese" or "HanS" or "HanT");

    private static async Task<OcrSuggestion> ReadOneOcrCoreAsync(SKBitmap crop, SourceRegion region, byte[] previewBytes, bool allowEmpty, CancellationToken token)
    {
        var result = await OneOcr.ReadDetailedAsync(crop, token).ConfigureAwait(false);
        var text = result.Text;
        var refinedByChinese = false;

        var kana = text.Count(JapaneseOcr.IsKana);
        var han = text.Count(IsHan);
        if (AutoOcrModels.ChineseInstalled && (kana == 0 || (kana == 1 && han >= 6)))
        {
            var letters = text.Count(char.IsLetterOrDigit);
            var isHanDominant = han > 0 && han * 2 >= letters;
            var lowConfidence = result.MinConfidence is < .85f || result.AverageConfidence is < .92f || kana > 0;
            var outside = region.Kind.IsOutsideBalloon();

            if (crop.Width >= 20 && crop.Height >= 32 && crop.Height >= crop.Width * .85 && (long)crop.Width * crop.Height <= 500_000 &&
                ((isHanDominant && lowConfidence) || (text.Length == 0 && region.Kind is TextRegionKind.Balloon or TextRegionKind.FreeText)))
            {
                var vertical = await TryReadCachedChineseAsync(() =>
                    ChineseVerticalOcr.Read(crop, text, new("Han", "ch"), token, outside, originalScore: result.AverageConfidence), token).ConfigureAwait(false);
                if (vertical is not null)
                {
                    text = vertical;
                    refinedByChinese = true;
                }
            }

            if (!refinedByChinese && region.Kind == TextRegionKind.Balloon &&
                crop.Width <= 180 && crop.Height <= 480 && crop.Height >= crop.Width * 1.35 &&
                (text.Length == 0 || (han is >= 1 and <= 2 && (result.MinConfidence is < .85f || result.AverageConfidence is < .85f || letters > han))))
            {
                var shortText = await TryReadCachedChineseAsync(() =>
                    ChineseVerticalOcr.ReadShort(crop, text, null, token), token).ConfigureAwait(false);
                if (shortText is not null)
                {
                    text = shortText;
                    refinedByChinese = true;
                }
            }
        }

        if (region.Kind.IsOutsideBalloon() && !refinedByChinese)
        {
            if (!IsUsableOutsideText(text, new("", null), result.AverageConfidence, result.MaxConfidence, oneOcr: true))
                text = "";
            if (text.Length == 0 && IsDarkBackground(crop))
            {
                using var inverted = InvertBitmap(crop);
                var alt = await OneOcr.ReadDetailedAsync(inverted, token).ConfigureAwait(false);
                if (IsUsableOutsideText(alt.Text, new("", null), alt.AverageConfidence, alt.MaxConfidence, oneOcr: true))
                    text = alt.Text;
            }
        }

        OneOcrRetry.Mode? retry = null;
        string? offered = null;
        if (!refinedByChinese && text == result.Text && (text.Length > 0 || region.Kind == TextRegionKind.Balloon) &&
            OneOcrRetry.Select(region.Kind, crop.Width, crop.Height, result) is { } mode)
        {
            using var adjusted = OneOcrRetry.Prepare(crop, mode, token);
            if (adjusted != null)
            {
                retry = mode;
                try
                {
                    var second = await OneOcr.ReadDetailedAsync(adjusted, token).ConfigureAwait(false);
                    if (OneOcrRetry.Offer(mode, result, second)) offered = second.Text;
                }
                catch (OcrException) { token.ThrowIfCancellationRequested(); }
            }
        }
        token.ThrowIfCancellationRequested();
        var suggestion = Complete(text, new("", null), previewBytes, allowEmpty, oneOcr: true) with
            { RetryMode = retry, RetryAlternative = offered };
        if (region.Kind == TextRegionKind.Balloon && !refinedByChinese && suggestion.Text == result.Text &&
            result.ColumnAlternative is { Length: > 0 and <= 20000 } alternative)
            return suggestion with { ColumnAlternative = alternative };
        // Keep uncertain short lettering available for review without auto-translating noise.
        var candidate = result.Text.Trim();
        if (text.Length == 0 && region.Kind.IsOutsideBalloon() &&
            IsReviewCandidate(candidate, result.AverageConfidence))
            return suggestion with { ReviewCandidate = candidate };
        return suggestion;
    }

    private static SKBitmap InvertBitmap(SKBitmap crop)
    {
        var inverted = new SKBitmap(crop.Width, crop.Height);
        if (crop.ColorType == SKColorType.Bgra8888 && inverted.ColorType == SKColorType.Bgra8888)
        {
            var src = crop.GetPixelSpan();
            var dst = inverted.GetPixelSpan();
            for (var y = 0; y < crop.Height; y++)
            {
                var srcRow = src.Slice(y * crop.RowBytes, crop.Width * 4);
                var dstRow = dst.Slice(y * inverted.RowBytes, crop.Width * 4);
                for (var x = 0; x < srcRow.Length; x += 4)
                {
                    dstRow[x] = (byte)(255 - srcRow[x]);
                    dstRow[x + 1] = (byte)(255 - srcRow[x + 1]);
                    dstRow[x + 2] = (byte)(255 - srcRow[x + 2]);
                    dstRow[x + 3] = 255;
                }
            }
            return inverted;
        }
        var pixels = crop.Pixels;
        for (var i = 0; i < pixels.Length; i++)
        {
            var color = pixels[i];
            pixels[i] = new((byte)(255 - color.Red), (byte)(255 - color.Green), (byte)(255 - color.Blue));
        }
        inverted.Pixels = pixels;
        return inverted;
    }

    private static bool IsHan(char value) => value is >= '\u3400' and <= '\u4dbf' or >= '\u4e00' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';

    private static async Task<string?> TryReadOneOcrAsync(SKBitmap crop, ScriptGuess script, TextRegionKind kind, CancellationToken token)
    {
        using var timing = Trace.StartActivity("oneOCR");
        if (!OperatingSystem.IsWindows() || Environment.TickCount64 < Volatile.Read(ref _oneOcrRetryAt)) return null;
        try
        {
            var result = await OneOcr.ReadDetailedAsync(crop, token).ConfigureAwait(false);
            if (!MatchesDetectedScript(result.Text, script.Bucket)) return null;
            if (kind.IsOutsideBalloon() && !IsUsableOutsideText(result.Text, script, result.AverageConfidence, result.MaxConfidence, oneOcr: true)) return null;
            return result.Text;
        }
        catch (OneOcrSetupException)
        {
            Volatile.Write(ref _oneOcrRetryAt, Environment.TickCount64 + 30_000);
            return null;
        }
        catch (OcrException) { return null; }
    }

    internal static bool IsDarkBackground(SKBitmap crop)
    {
        var total = crop.Width * crop.Height;
        if (total == 0) return false;
        var light = 0;
        var dark = 0;
        if (crop.ColorType == SKColorType.Bgra8888)
        {
            var span = crop.GetPixelSpan();
            for (var y = 0; y < crop.Height; y++)
            {
                var row = span.Slice(y * crop.RowBytes, crop.Width * 4);
                for (var x = 0; x < row.Length; x += 4)
                {
                    var brightness = (row[x] + row[x + 1] + row[x + 2]) / 3;
                    if (brightness > 200) light++;
                    else if (brightness < 145) dark++;
                }
            }
        }
        else
        {
            var pixels = crop.Pixels;
            for (var i = 0; i < pixels.Length; i++)
            {
                var color = pixels[i];
                var brightness = (color.Red + color.Green + color.Blue) / 3;
                if (brightness > 200) light++;
                else if (brightness < 145) dark++;
            }
        }
        return light < total * .65 && dark >= total * .25;
    }

    internal static bool IsUsableOutsideText(string text, ScriptGuess script, float? averageScore, float? maxScore = null, bool oneOcr = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var lettersOrDigits = 0;
        var hasCjk = false;
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c)) lettersOrDigits++;
            if (!hasCjk && (JapaneseOcr.IsKana(c) || JapaneseOcr.IsKanji(c))) hasCjk = true;
        }
        if (lettersOrDigits == 0) return false;
        if (lettersOrDigits == 1 && (oneOcr || !hasCjk || averageScore is not >= .98f)) return false;
        if (averageScore is { } score && score < .72f)
        {
            var singleAsciiWord = script.Bucket == "latin" &&
                text.Length >= 3 && AllAsciiLetters(text) &&
                score >= .50f && maxScore is >= .70f;
            if (!singleAsciiWord) return false;
        }
        if (oneOcr && IsOneOcrOutsideNoise(text, lettersOrDigits)) return false;
        if (IsOtherScript(script))
        {
            if (averageScore is { } otherScore && otherScore < .78f) return false;
            var scriptChars = CountScriptChars(text, script.Bucket);
            var baseChars = 0;
            foreach (var c in text)
            {
                if (!char.IsWhiteSpace(c) &&
                    CharUnicodeInfo.GetUnicodeCategory(c) is not (UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark))
                    baseChars++;
            }
            if (scriptChars < 2 || scriptChars * 2 < baseChars) return false;
        }
        return true;
    }

    internal static bool IsReviewCandidate(string text, float? confidence)
    {
        var trimmed = text.AsSpan().Trim();
        return confidence is >= .90f && trimmed.Length is > 0 and <= 12 && ContainsLetterOrDigit(trimmed);
    }

    private static bool ContainsLetter(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
            if (char.IsLetter(c)) return true;
        return false;
    }

    private static int CountAsciiLetters(ReadOnlySpan<char> text)
    {
        var count = 0;
        foreach (var c in text)
            if (char.IsAsciiLetter(c)) count++;
        return count;
    }

    private static int CountLetters(ReadOnlySpan<char> text)
    {
        var count = 0;
        foreach (var c in text)
            if (char.IsLetter(c)) count++;
        return count;
    }

    private static bool ContainsLetterOrDigit(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
            if (char.IsLetterOrDigit(c)) return true;
        return false;
    }

    private static bool ContainsKana(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
            if (JapaneseOcr.IsKana(c)) return true;
        return false;
    }

    private static bool AllAsciiLetters(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
            if (!char.IsAsciiLetter(c)) return false;
        return true;
    }

    private static bool HasLowPaddleScore(OcrResult? paddle)
    {
        if (paddle is null) return false;
        foreach (var line in paddle.TextBlocks)
        {
            if (line.CharScores is not { } scores) continue;
            foreach (var score in scores)
                if (score < .55f) return true;
        }
        return false;
    }

    private static bool IsOneOcrOutsideNoise(string text, int lettersOrDigits)
    {
        var trimmed = text.Trim();
        // Repeated 2-letter ASCII hallucinations on SFX strokes (e.g. "DD", "II").
        if (lettersOrDigits == 2 && trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[0] == trimmed[1])
            return true;

        var han = 0; var kana = 0; var latin = 0; var digits = 0; var otherLetters = 0;
        foreach (var c in text)
        {
            if (IsHan(c)) han++;
            else if (JapaneseOcr.IsKana(c)) kana++;
            else if (char.IsAsciiLetter(c)) latin++;
            else if (char.IsAsciiDigit(c)) digits++;
            else if (char.IsLetter(c)) otherLetters++;
        }

        // Tiny mixed-script fragments (e.g. "二4\nA"): 2+ non-digit scripts with no coherent run.
        // Kanji and kana form a single Japanese run, including two-letter commands like 待て.
        var japanese = han + kana;
        var nonDigitScripts = (japanese > 0 ? 1 : 0) + (latin > 0 ? 1 : 0) + (otherLetters > 0 ? 1 : 0);
        if (lettersOrDigits <= 4 && nonDigitScripts >= 2 && Math.Max(japanese, Math.Max(latin, otherLetters)) <= 1)
            return true;

        // Digit glued to 1-2 kana with no Han (e.g. "1ファ" from SFX strokes).
        if (lettersOrDigits <= 3 && digits >= 1 && kana is >= 1 and <= 2 && han == 0)
            return true;

        return false;
    }

    private static (float? Average, float? Max) PaddleScoreStats(OcrResult? result)
    {
        if (result is null) return (null, null);
        var sum = 0f; var max = 0f; var count = 0;
        foreach (var line in result.TextBlocks)
            if (line.CharScores is { Length: > 0 } scores)
                foreach (var score in scores) { sum += score; if (score > max) max = score; count++; }
        return count > 0 ? (sum / count, max) : (null, null);
    }

    private static int CountScriptChars(string text, string? bucket) => bucket switch
    {
        "th" => text.Count(c => c is >= '\u0e01' and <= '\u0e5b' && char.IsLetterOrDigit(c)),
        "ta" => text.Count(c => c is >= '\u0b80' and <= '\u0bff' && char.IsLetterOrDigit(c)),
        "te" => text.Count(c => c is >= '\u0c00' and <= '\u0c7f' && char.IsLetterOrDigit(c)),
        "devanagari" => text.Count(c => c is >= '\u0900' and <= '\u097f' && char.IsLetterOrDigit(c)),
        "el" => text.Count(c => c is >= '\u0370' and <= '\u03ff' or >= '\u1f00' and <= '\u1fff' && char.IsLetter(c)),
        "cyrillic" => text.Count(c => c is >= '\u0400' and <= '\u052f' && char.IsLetter(c)),
        "arabic" => text.Count(c => c is >= '\u0600' and <= '\u06ff' or >= '\u0750' and <= '\u077f' or >= '\u08a0' and <= '\u08ff' && char.IsLetter(c)),
        "korean" => text.Count(c => c is >= '\u1100' and <= '\u11ff' or >= '\u3130' and <= '\u318f' or >= '\uac00' and <= '\ud7af' && char.IsLetter(c)),
        _ => text.Count(char.IsLetterOrDigit)
    };

    // A script mismatch is common on short crops. Keep the existing script
    // recognizer available when OneOCR returns letters from another alphabet.
    private static bool MatchesDetectedScript(string text, string? bucket) => CountScriptChars(text, bucket) > 0;

    private static SKBitmap IsolateText(SKBitmap crop, TextQuadrilateral shape, int left, int top)
    {
        var points = shape.Points().Select(p => new SKPoint((float)(p.X - left), (float)(p.Y - top))).ToArray();
        var edge = Enumerable.Range(0, points.Length)
            .Select(i => points[(i + 1) % points.Length] - points[i]).MaxBy(p => Math.Abs(p.X));
        var degrees = Math.IEEERemainder(Math.Atan2(edge.Y, edge.X) * 180 / Math.PI, 180);
        var correction = Math.Abs(degrees) is >= 5 and <= 45 ? -degrees : 0;
        var rotation = SKMatrix.CreateRotationDegrees((float)correction);
        var rotated = points.Select(p => rotation.MapPoint(p)).ToArray();
        var minX = rotated.Min(p => p.X);
        var minY = rotated.Min(p => p.Y);
        const int padding = 8;
        var image = new SKBitmap(
            (int)Math.Ceiling(rotated.Max(p => p.X) - minX) + 2 * padding,
            (int)Math.Ceiling(rotated.Max(p => p.Y) - minY) + 2 * padding);
        using var canvas = new SKCanvas(image);
        using var outline = new SKPath();
        outline.MoveTo(points[0]);
        foreach (var point in points.Skip(1)) outline.LineTo(point);
        outline.Close();
        canvas.Clear(SKColors.White);
        canvas.Translate(padding - minX, padding - minY);
        canvas.RotateDegrees((float)correction);
        canvas.ClipPath(outline, SKClipOperation.Intersect, antialias: true);
        using var source = SKImage.FromBitmap(crop);
        canvas.DrawImage(source, 0, 0, new SKSamplingOptions(SKFilterMode.Linear));
        return image;
    }

    private static string? TryReadLatinFragments(SKBitmap crop, OcrResult original, CancellationToken token)
    {
        if (crop.Width is < 48 or > 384 || crop.Height is < 48 or > 384) return null;
        var fragments = original.TextBlocks.Select(line => (Line: line, Length: line.Text.Count(char.IsLetterOrDigit))).ToArray();
        if (fragments.Length < 2 || fragments.Sum(fragment => fragment.Length) > 14 ||
            fragments.Count(fragment => fragment.Length <= 3) * 2 < fragments.Length) return null;

        var tilt = fragments.Where(fragment => fragment.Length >= 2).Select(fragment =>
        {
            var points = fragment.Line.BoxPoints;
            return Math.Atan2(points[1].Y - points[0].Y, points[1].X - points[0].X) * 180 / Math.PI;
        }).Where(angle => Math.Abs(angle) is >= 8 and <= 30).Order().ToArray();
        var correction = tilt.Length == 0 ? 0 : -Math.Round(tilt[tilt.Length / 2] / 8) * 8;
        if (correction == 0) return null;

        // A few high-confidence fragments can still be the wrong reading. Prefer a candidate
        // that recovers several longer lines rather than isolated characters.
        using var transformed = EnlargeAndRotate(crop, correction);
        using var timing = Trace.StartActivity("fragments");
        var retry = Latin.Run("latin", () => CreateEngine("latin"), engine =>
            engine.Detect(transformed, RapidOcrOptions.Default with { DoAngle = false }, token), token);
        var usableLines = retry.TextBlocks.Count(line => line.Text.Count(char.IsLetterOrDigit) >= 4 &&
            line.CharScores is { Length: > 0 } scores && scores.Average() >= .75);
        return usableLines >= 3 && retry.StrRes.Count(char.IsLetterOrDigit) >= 16 ? retry.StrRes.Trim() : null;
    }

    private static SKBitmap EnlargeAndRotate(SKBitmap crop, double degrees)
    {
        var radians = degrees * Math.PI / 180;
        var cos = Math.Abs(Math.Cos(radians)); var sin = Math.Abs(Math.Sin(radians));
        var width = (int)Math.Ceiling(2 * (crop.Width * cos + crop.Height * sin));
        var height = (int)Math.Ceiling(2 * (crop.Height * cos + crop.Width * sin));
        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        using var image = SKImage.FromBitmap(crop);
        canvas.Clear(SKColors.White);
        canvas.Translate(width / 2f, height / 2f);
        canvas.RotateDegrees((float)degrees);
        canvas.Scale(2);
        canvas.DrawImage(image, -crop.Width / 2f, -crop.Height / 2f, new SKSamplingOptions(SKCubicResampler.Mitchell));
        return bitmap;
    }

    private static async Task<(string Text, ScriptGuess Script, OcrResult? Result)> RecognizeAsync(SKBitmap crop, TextRegionKind kind, CancellationToken token,
        ScriptGuess? assumedScript = null, ScriptGuess? detectedScript = null, string pass = "first", string? precomputedJapaneseText = null)
    {
        using var attempt = Trace.StartActivity(pass);
        var script = assumedScript ?? detectedScript ?? OcrScriptClassifier.Detect(crop, token);
        var dialogue = kind is TextRegionKind.Balloon or TextRegionKind.Unknown;
        var japanese = IsJapaneseScript(script);
        using var upright = script.Script.EndsWith("-dn", StringComparison.Ordinal) ? RotateUpsideDown(crop) : null;
        var input = upright ?? crop;
        if (japanese && (assumedScript is not null || dialogue || crop.Height >= crop.Width * 1.5))
        {
            var reading = precomputedJapaneseText is not null && pass == "first"
                ? precomputedJapaneseText
                : await TryReadJapaneseAsync(input, dialogue, inferred: false, token).ConfigureAwait(false);
            if (reading.Length > 0) return (reading, new(script.Script, "ja"), null);
        }

        var result = script.Bucket is { } bucket ? await ReadPaddleAsync(input, bucket, token).ConfigureAwait(false) : null;
        var text = result?.StrRes.Trim() ?? "";
        if (assumedScript is null && !japanese && CanRetryJapanese(crop, kind, script, text, result))
        {
            var shortCommon = kind == TextRegionKind.Balloon && script.Script == "Common" &&
                !ContainsLetter(text) && crop.Width <= 36 && crop.Height <= 76 && crop.Height >= crop.Width * 1.35;
            var reading = await TryReadJapaneseAsync(crop, dialogue, inferred: true, token, shortCommon).ConfigureAwait(false);
            if (reading.Length > 0) return (reading, new("Japanese", "ja"), null);
        }
        if ((assumedScript is null || assumedScript.Script == "Han") && ChineseVerticalOcr.CanRetry(input, kind, script, text, result))
        {
            var outside = kind == TextRegionKind.FreeText;
            var vertical = script.Bucket == "ch"
                ? ChineseVerticalOcr.Read(input, text, script, token, outside, result)
                : await TryReadCachedChineseAsync(() => ChineseVerticalOcr.Read(input, text, script, token, outside, result), token).ConfigureAwait(false);
            if (vertical is not null) return (vertical, script.Bucket == "ch" ? script : new("Common", "ch"), null);
        }
        if ((assumedScript is null || assumedScript.Script == "Han") && ChineseVerticalOcr.CanRetryShort(input, kind, script, text, result))
        {
            var shortText = script.Bucket == "ch" ? ChineseVerticalOcr.ReadShort(input, text, result, token) :
                await TryReadCachedChineseAsync(() => ChineseVerticalOcr.ReadShort(input, text, result, token), token).ConfigureAwait(false);
            if (shortText is not null) return (shortText, script.Bucket == "ch" ? script : new("Common", "ch"), null);
        }
        if (assumedScript is null && kind.IsOutsideBalloon())
        {
            var (avgScore, maxScore) = PaddleScoreStats(result);
            if (!IsUsableOutsideText(text, script, avgScore, maxScore)) text = "";
        }
        return (script.Bucket == "arabic" ? ArabicLogicalOrder(text) : text, script, result);
    }

    private static async Task<string?> TryReadCachedChineseAsync(Func<string?> read, CancellationToken token)
    {
        using var timing = Trace.StartActivity("chineseRetry");
        if (!AutoOcrModels.ChineseInstalled) return null;
        try
        {
            await AutoOcrModels.EnsureBucketAsync("ch", token).ConfigureAwait(false);
            return read();
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or InvalidDataException or OnnxRuntimeException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static bool CanRetryJapanese(SKBitmap crop, TextRegionKind kind, ScriptGuess script, string text, OcrResult? paddle)
    {
        // Keep scripts already recognized by Paddle. A Japanese balloon can be
        // tagged Common/Han or an unrelated script when only a few glyphs are visible.
        if (kind != TextRegionKind.Balloon && (kind != TextRegionKind.Unknown || crop.Height < crop.Width * 1.45)) return false;
        if (script.Script.Length == 0 || crop.Width < 18 || crop.Height < 26 || crop.Height < crop.Width * .85 ||
            !AutoOcrModels.JapaneseInstalled) return false;
        if (script.Bucket == "ch")
            return !ContainsLetter(text) || ContainsKana(text) || HasLowPaddleScore(paddle);
        return !ContainsLetter(text) || (script.Bucket != "latin" && CountLetters(text) < 3);
    }

    private static async Task<string> TryReadJapaneseAsync(SKBitmap crop, bool dialogue, bool inferred, CancellationToken token, bool shortCommon = false)
    {
        using var timing = Trace.StartActivity("japanese");
        try
        {
            if (!Volatile.Read(ref _japaneseAssetsVerified))
            {
                await AutoOcrModels.EnsureBucketAsync("ja", token).ConfigureAwait(false);
                Volatile.Write(ref _japaneseAssetsVerified, true);
            }
            return JapaneseOcr.Read(crop, dialogue, inferred, token, shortCommon);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException or UnauthorizedAccessException or InvalidDataException or OnnxRuntimeException)
        {
            token.ThrowIfCancellationRequested();
            // The shared CJK recognizer remains available if the optional model cannot load.
            return "";
        }
    }

    internal static T RunRecognizer<T>(string bucket, Func<TextRecognizer, T> work, CancellationToken token) =>
        RecognizerCache.Run(bucket, () => CreateRecognizer(bucket), work, token);

    private static TextRecognizer CreateRecognizer(string bucket)
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "models", "v5");
        var rec = bucket == "latin" ? Path.Combine(bundled, RapidOcr.DefaultRecModelPath) : Path.Combine(AutoOcrModels.DirectoryPath, AutoOcrModels.ForBucket(bucket)[0].File);
        var dict = bucket == "latin" ? Path.Combine(bundled, RapidOcr.DefaultKeysFilePath) : Path.Combine(AutoOcrModels.DirectoryPath, AutoOcrModels.ForBucket(bucket)[1].File);
        var recognizer = new TextRecognizer();
        try { recognizer.InitModel(rec, dict, numThread: CropThreads); return recognizer; }
        catch { recognizer.Dispose(); throw; }
    }

    private static async Task<OcrResult> ReadPaddleAsync(SKBitmap crop, string bucket, CancellationToken token)
    {
        using var timing = Trace.StartActivity("paddle");
        await AutoOcrModels.EnsureBucketAsync(bucket, token).ConfigureAwait(false);
        var bundled = Path.Combine(AppContext.BaseDirectory, "models", "v5");
        var required = new[] { RapidOcr.DefaultDetModelPath, RapidOcr.DefaultClsModelPath }.Concat(bucket == "latin" ? [RapidOcr.DefaultRecModelPath, RapidOcr.DefaultKeysFilePath] : []);
        if (required.Any(file => !File.Exists(Path.Combine(bundled, file)))) throw new OcrException("ไฟล์ตัวอ่านมากับแอปไม่ครบ · เปิดชุดแอปล่าสุดใหม่");
        // Use the script model's orientation instead of the bundled Chinese classifier.
        var cache = bucket == "latin" ? Latin : OtherScripts;
        var result = cache.Run(bucket, () => CreateEngine(bucket), engine => engine.Detect(crop, RapidOcrOptions.Default with { DoAngle = false }, token), token);
        token.ThrowIfCancellationRequested();
        return result;
    }

    private static RapidOcr CreateEngine(string bucket)
    {
        using var timing = Trace.StartActivity("loadEngine");
        timing?.SetTag("bucket", bucket);
        var bundled = Path.Combine(AppContext.BaseDirectory, "models", "v5");
        var rec = bucket == "latin" ? Path.Combine(bundled, RapidOcr.DefaultRecModelPath) : Path.Combine(AutoOcrModels.DirectoryPath, AutoOcrModels.ForBucket(bucket)[0].File);
        var dict = bucket == "latin" ? Path.Combine(bundled, RapidOcr.DefaultKeysFilePath) : Path.Combine(AutoOcrModels.DirectoryPath, AutoOcrModels.ForBucket(bucket)[1].File);
        var engine = new RapidOcr();
        try { engine.InitModels(Path.Combine(bundled, RapidOcr.DefaultDetModelPath), Path.Combine(bundled, RapidOcr.DefaultClsModelPath), rec, dict, numThread: CropThreads); return engine; }
        catch { engine.Dispose(); throw; }
    }
    internal static SKBitmap RotateUpsideDown(SKBitmap crop)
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

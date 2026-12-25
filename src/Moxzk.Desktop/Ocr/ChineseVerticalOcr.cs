using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using RapidOcrNet;
using SkiaSharp;

namespace Moxzk.Desktop.Ocr;

internal static class ChineseVerticalOcr
{
    private static readonly SerializedModel<TextRecognizer> Cache = new();

    internal static void ReleaseResources() => Cache.Dispose();

    internal static bool CanRetry(SKBitmap crop, TextRegionKind kind, ScriptGuess script, string text, OcrResult? paddle)
    {
        if (text.Any(JapaneseOcr.IsKana) || !IsTallCrop(crop, .85))
            return false;

        var letters = text.Count(char.IsLetterOrDigit);
        if (kind == TextRegionKind.FreeText)
        {
            if (script.Bucket != "ch" && !AutoOcrModels.ChineseInstalled) return false;
            return text.Length == 0 ||
                (letters <= 2 && AverageScore(paddle) < .75f) ||
                (script.Bucket == "ch" && (HasLowScore(paddle, .75f) || LooksHorizontallyScrambled(paddle)));
        }

        if (kind is not (TextRegionKind.Balloon or TextRegionKind.Unknown))
            return false;

        if (script.Bucket == "ch")
            return letters < 3 || HasLowScore(paddle, .70f) || LooksHorizontallyScrambled(paddle);

        return AutoOcrModels.ChineseInstalled && IsTallCrop(crop, 1.1) &&
            (letters == 0 || (letters <= 1 && AverageScore(paddle) < .75f));
    }

    internal static bool CanRetryOutside(SKBitmap crop, TextRegionKind kind, ScriptGuess script) =>
        kind == TextRegionKind.FreeText && IsTallCrop(crop, .85) &&
        (script.Script is "" or "Common" || IsHanScript(script) || AutoOcrModels.ChineseInstalled);

    internal static bool CanRetryHeading(SKBitmap crop, TextRegionKind kind, ScriptGuess script) =>
        kind == TextRegionKind.FreeText && script.Script is "" or "Han" &&
        crop.Width is >= 28 and <= 140 && crop.Height is >= 16 and <= 70 &&
        crop.Width >= crop.Height * 1.4 && crop.Width <= crop.Height * 3.0;

    internal static bool CanRetryShort(SKBitmap crop, TextRegionKind kind, ScriptGuess script, string original, OcrResult? paddle = null)
    {
        if (kind != TextRegionKind.Balloon || !IsTallCrop(crop, 1.35) || crop.Width > 180 || crop.Height > 480)
            return false;
        if (original.Length == 0) return true;
        if (IsHanScript(script) && original.Count(char.IsLetterOrDigit) == 1 && original.Any(IsHan) && original.Length > 1)
            return true;
        if (script.Bucket == "ch" && original.Count(char.IsLetterOrDigit) <= 2 && HasLowScore(paddle, .60f))
            return true;
        return script.Bucket is not (null or "ch" or "latin") && original.Length == 1 && char.IsAsciiLetter(original[0]);
    }

    private static bool IsTallCrop(SKBitmap crop, double ratio) =>
        crop.Width >= 20 && crop.Height >= 32 && crop.Height >= crop.Width * ratio && (long)crop.Width * crop.Height <= 500_000;

    private static bool IsHanScript(ScriptGuess script) => script.Script.StartsWith("Han", StringComparison.Ordinal);

    private static bool HasLowScore(OcrResult? paddle, float limit) =>
        paddle?.TextBlocks.SelectMany(line => line.CharScores ?? []).Any(score => score < limit) == true;

    private static float AverageScore(OcrResult? paddle)
    {
        if (paddle is null) return 0f;
        var sum = 0f; var count = 0;
        foreach (var line in paddle.TextBlocks)
            if (line.CharScores is { Length: > 0 } scores)
                foreach (var score in scores) { sum += score; count++; }
        return count > 0 ? sum / count : 0f;
    }

    internal static bool LooksHorizontallyScrambled(OcrResult? paddle)
    {
        if (paddle is null || paddle.TextBlocks.Length < 2) return false;
        var horizontalShort = 0;
        foreach (var block in paddle.TextBlocks)
        {
            if (block.BoxPoints is not { Length: >= 4 } pts) continue;
            var width = pts.Max(p => p.X) - pts.Min(p => p.X);
            var height = pts.Max(p => p.Y) - pts.Min(p => p.Y);
            var letters = block.Text.Count(char.IsLetterOrDigit);
            if (width >= height * 1.15 && letters is >= 1 and <= 5) horizontalShort++;
        }
        return horizontalShort >= 2 && horizontalShort * 2 >= paddle.TextBlocks.Length;
    }

    internal static string? Read(SKBitmap crop, string original, ScriptGuess script, CancellationToken token, bool outside = false, OcrResult? paddle = null, float? originalScore = null)
    {
        var pixels = crop.Pixels;
        var darkness = new bool[pixels.Length];
        var counts = new int[crop.Width];
        var lightPixels = 0;
        for (var y = 0; y < crop.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < crop.Width; x++)
            {
                var index = y * crop.Width + x;
                var color = pixels[index];
                var brightness = (color.Red + color.Green + color.Blue) / 3;
                if (brightness > 200) lightPixels++;
                if (brightness >= 145) continue;
                darkness[index] = true;
                counts[x]++;
            }
        }
        if (lightPixels < pixels.Length * .65) return null;

        var threshold = outside ? .92f : IsHanScript(script) ? .80f : .88f;
        var requireMultiColumn = crop.Height < crop.Width * 1.1;
        var columns = FindColumns(crop, darkness, counts);
        var reading = columns.Count >= (requireMultiColumn ? 2 : 1)
            ? ReadColumns(crop, columns, original, threshold, outside, paddle, originalScore, token)
            : null;
        if (reading is not null) return reading;

        if ((outside || IsHanScript(script)) && RemoveEdgeInk(crop.Width, crop.Height, pixels, darkness, counts, token))
        {
            var cleanedColumns = FindColumns(crop, darkness, counts);
            if (cleanedColumns.Count >= (requireMultiColumn ? 2 : 1))
            {
                using var cleaned = new SKBitmap(crop.Width, crop.Height) { Pixels = pixels };
                reading = ReadColumns(cleaned, cleanedColumns, original, threshold, outside, paddle, originalScore, token);
                if (reading is not null) return reading;
            }
        }

        if (crop.Width >= 48 && crop.Height >= 64)
            return ReadDeskewed(crop, original, threshold, outside, paddle, originalScore, token);

        return null;
    }

    private static string? ReadDeskewed(SKBitmap crop, string original, float threshold, bool outside, OcrResult? paddle, float? originalScore, CancellationToken token)
    {
        ReadOnlySpan<float> angles = [-15f, -12f, -8f, 8f, 12f, 15f];
        SKBitmap? bestBitmap = null;
        List<SKRectI>? bestColumns = null;
        var bestScore = -1;
        try
        {
            foreach (var angle in angles)
            {
                token.ThrowIfCancellationRequested();
                var rotated = RotateOnWhite(crop, angle);
                List<SKRectI> cols;
                try { cols = FindColumnsForBitmap(rotated, token); }
                catch { rotated.Dispose(); throw; }
                if (cols.Count < 2)
                {
                    rotated.Dispose();
                    continue;
                }
                // Prefer the angle that separates the most vertical columns with
                // the tightest column widths (sharpest vertical projection).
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
            return ReadColumns(bestBitmap, bestColumns, original, threshold, outside, paddle, originalScore, token);
        }
        finally
        {
            bestBitmap?.Dispose();
        }
    }

    internal static List<SKRectI> FindColumnsForBitmap(SKBitmap crop, CancellationToken token = default)
    {
        var pixels = crop.Pixels;
        var darkness = new bool[pixels.Length];
        var counts = new int[crop.Width];
        for (var y = 0; y < crop.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < crop.Width; x++)
            {
                var index = y * crop.Width + x;
                var color = pixels[index];
                if ((color.Red + color.Green + color.Blue) / 3 >= 145) continue;
                darkness[index] = true;
                counts[x]++;
            }
        }
        return FindColumns(crop, darkness, counts);
    }

    internal static SKBitmap RotateOnWhite(SKBitmap source, float degrees)
    {
        var radians = degrees * Math.PI / 180;
        var cos = Math.Abs(Math.Cos(radians));
        var sin = Math.Abs(Math.Sin(radians));
        var width = (int)Math.Ceiling(source.Width * cos + source.Height * sin);
        var height = (int)Math.Ceiling(source.Height * cos + source.Width * sin);
        var rotated = new SKBitmap(width, height);
        using var canvas = new SKCanvas(rotated);
        canvas.Clear(SKColors.White);
        canvas.Translate(width / 2f, height / 2f);
        canvas.RotateDegrees(degrees);
        canvas.DrawBitmap(source, -source.Width / 2f, -source.Height / 2f);
        return rotated;
    }

    private static string? ReadColumns(SKBitmap crop, List<SKRectI> columns, string original, float threshold, bool outside, OcrResult? paddle, float? originalScore, CancellationToken token)
    {
        if (columns.Count == 0) return null;
        var originalLength = original.Count(char.IsLetterOrDigit);
        var effectiveThreshold = outside ? (columns.Count >= 2 ? .88f : .92f) : threshold;
        var minimumHan = outside ? (columns.Count >= 2 ? 4 : 3) : 2;
        var columnFloor = !outside && columns.Count >= 2 ? effectiveThreshold - .16f : effectiveThreshold;
        return Cache.Run("ch", CreateRecognizer, recognizer =>
        {
            var readings = new List<string>(columns.Count);
            var hanCount = 0;
            double letterScoreSum = 0; var letterScoreCount = 0;
            double allScoreSum = 0; var allScoreCount = 0;
            foreach (var column in columns.AsEnumerable().Reverse())
            {
                token.ThrowIfCancellationRequested();
                using var rotated = RotateColumn(crop, column);
                var line = recognizer.GetTextLine(rotated, token);
                var chars = line.Chars ?? [];
                var value = string.Concat(chars).Trim();
                var han = value.Count(IsHan);
                var letters = value.Count(char.IsLetterOrDigit);
                if (han == 0 || han * 2 < letters || value.Any(JapaneseOcr.IsKana) ||
                    line.CharScores is not { Length: > 0 } scores)
                    return null;
                var letterScores = chars.Zip(scores).Where(pair => pair.First.Any(char.IsLetterOrDigit)).Select(pair => pair.Second).ToArray();
                if (letterScores.Length == 0) return null;
                var colLetterAvg = letterScores.Average();
                var colAllAvg = scores.Average();
                if (colLetterAvg < columnFloor || colAllAvg < columnFloor - .10f)
                    return null;
                letterScoreSum += letterScores.Sum();
                letterScoreCount += letterScores.Length;
                allScoreSum += scores.Sum();
                allScoreCount += scores.Length;
                hanCount += han;
                readings.Add(value);
            }
            if (hanCount < minimumHan || letterScoreCount == 0 || allScoreCount == 0) return null;
            var overallLetterAvg = (float)(letterScoreSum / letterScoreCount);
            var overallAllAvg = (float)(allScoreSum / allScoreCount);
            if (overallLetterAvg < effectiveThreshold || overallAllAvg < effectiveThreshold - .10f)
                return null;
            var newLetters = readings.Sum(value => value.Count(char.IsLetterOrDigit));
            var baselineScore = originalScore ?? AverageScore(paddle);
            var beatsOriginal = newLetters > originalLength ||
                (newLetters >= originalLength &&
                    (originalLength == 0 ||
                        (columns.Count >= 2 && (LooksHorizontallyScrambled(paddle) || original.Any(JapaneseOcr.IsKana) || overallLetterAvg > baselineScore + .02f)) ||
                        (originalScore is not null && overallLetterAvg > baselineScore + .04f)));
            return beatsOriginal ? string.Concat(readings) : null;
        }, token);
    }

    internal static string? ReadShort(SKBitmap crop, string original, OcrResult? paddle, CancellationToken token)
    {
        var glyphs = FindShortGlyphs(crop, token);
        var single = original.Count(char.IsLetterOrDigit) == 1 && original.Any(IsHan);
        if (glyphs.Count < 1 || glyphs.Count > 3 || (single && glyphs.Count != 1))
            return null;

        var primary = RecognizeGlyphStrip(crop, glyphs, token);
        if (primary is { } match)
        {
            if (single)
            {
                // A single glyph needs corroboration from the original Han route and a
                // clear margin over the original letter's recognition score.
                var oldHanScores = paddle?.TextBlocks.SelectMany(block =>
                    block.Text.Zip(block.CharScores ?? []).Where(pair => IsHan(pair.First)).Select(pair => pair.Second)).ToArray();
                if (match.Han == 1 && match.HanScores[0] >= .99f && oldHanScores is [var oldScore] && match.HanScores[0] >= oldScore + .035f)
                {
                    var previous = original.First(IsHan);
                    var recovered = match.Reading.First(IsHan);
                    return recovered == previous ? null : original.Replace(previous, recovered);
                }
                return null;
            }

            if (glyphs.Count == 1)
                return match.Han == 1 && match.HanScores[0] >= .96f ? match.Reading : null;

            if (match.Han >= 1 && match.Han <= glyphs.Count && match.HanScores.All(score => score >= .94f) &&
                (match.Han == glyphs.Count || match.Reading.Any(char.IsPunctuation)))
                return match.Reading;
        }

        if (!single && glyphs.Count == 2 &&
            glyphs[1].Width < glyphs[0].Width * .65 && glyphs[1].Height < glyphs[0].Height * .75 &&
            RecognizeGlyphStrip(crop, [glyphs[0]], token) is { Han: 1 } isolated &&
            isolated.HanScores[0] >= .98f)
            return isolated.Reading;

        return null;
    }

    private static (string Reading, int Han, float[] HanScores)? RecognizeGlyphStrip(SKBitmap crop, IReadOnlyList<SKRectI> glyphs, CancellationToken token)
    {
        // Place the upright glyphs in reading order with an even margin. This
        // keeps isolated glyphs readable when a vertical leader dominates the crop.
        var cells = new List<SKRectI>(glyphs.Count);
        for (var i = 0; i < glyphs.Count; i++)
        {
            var glyph = glyphs[i];
            var pad = Math.Max(2, (int)Math.Round(glyph.Width * .20));
            var topLimit = i == 0 ? 0 : (glyphs[i - 1].Bottom + glyph.Top) / 2;
            var bottomLimit = i + 1 == glyphs.Count ? crop.Height : (glyph.Bottom + glyphs[i + 1].Top) / 2;
            cells.Add(new(Math.Max(0, glyph.Left - pad), Math.Max(topLimit, glyph.Top - pad),
                Math.Min(crop.Width, glyph.Right + pad), Math.Min(bottomLimit, glyph.Bottom + pad)));
        }
        var cell = cells.Max(glyph => Math.Max(glyph.Width, glyph.Height)) + 4;
        using var image = new SKBitmap(cell * cells.Count, cell);
        using (var canvas = new SKCanvas(image))
        {
            canvas.Clear(SKColors.White);
            for (var i = 0; i < cells.Count; i++)
            {
                var glyph = cells[i];
                var x = i * cell + (cell - glyph.Width) / 2;
                var y = (cell - glyph.Height) / 2;
                canvas.DrawBitmap(crop, glyph, new SKRect(x, y, x + glyph.Width, y + glyph.Height));
            }
        }

        var line = Cache.Run("ch", CreateRecognizer, recognizer => recognizer.GetTextLine(image, token), token);
        if (line.Chars is not { Length: > 0 } chars || line.CharScores is not { Length: > 0 } scores) return null;
        var reading = string.Concat(chars).Trim();
        var han = reading.Count(IsHan);
        var hanScores = chars.Zip(scores).Where(pair => pair.First.Any(IsHan)).Select(pair => pair.Second).ToArray();
        if (han != hanScores.Length || reading.Count(char.IsLetterOrDigit) != han || han == 0) return null;
        return (reading, han, hanScores);
    }

    internal static string? ReadHeading(SKBitmap crop, CancellationToken token)
    {
        var pixels = crop.Pixels;
        var light = pixels.Count(color => color.Red + color.Green + color.Blue >= 600);
        if (light < pixels.Length * .75) return null;
        var line = Cache.Run("ch", CreateRecognizer, recognizer => recognizer.GetTextLine(crop, token), token);
        return line.Chars is [{ Length: 1 } first, { Length: 1 } second] &&
            IsHan(first[0]) && IsHan(second[0]) &&
            line.CharScores is [>= .97f, >= .97f] ? first + second : null;
    }

    private static List<SKRectI> FindShortGlyphs(SKBitmap crop, CancellationToken token)
    {
        var pixels = crop.Pixels;
        var margin = (int)Math.Round(crop.Width * .18);
        var rows = new (int Ink, int Left, int Right)[crop.Height];
        var peak = 0;
        var light = 0;
        for (var y = 0; y < crop.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            var left = crop.Width;
            var right = 0;
            var ink = 0;
            for (var x = 0; x < crop.Width; x++)
            {
                var color = pixels[y * crop.Width + x];
                var brightness = (color.Red + color.Green + color.Blue) / 3;
                if (brightness > 200) light++;
                if (x < margin || x >= crop.Width - margin || brightness >= 145) continue;
                left = Math.Min(left, x);
                right = x + 1;
                ink++;
            }
            rows[y] = (ink, left, right);
            peak = Math.Max(peak, ink);
        }
        if (light < pixels.Length * .8 || peak < 8) return [];

        var glyphs = new List<SKRectI>();
        var minimumInk = Math.Max(3, (int)Math.Ceiling(peak * .14));
        var gap = Math.Max(2, (int)Math.Round(crop.Width * .035));
        for (var y = 0; y < rows.Length; y++)
        {
            if (rows[y].Ink < minimumInk) continue;
            var top = y;
            var last = y;
            var left = rows[y].Left;
            var right = rows[y].Right;
            while (++y < rows.Length && y - last <= gap + 1)
            {
                if (rows[y].Ink < minimumInk) continue;
                last = y;
                left = Math.Min(left, rows[y].Left);
                right = Math.Max(right, rows[y].Right);
            }
            y--;
            var height = last + 1 - top;
            var width = right - left;
            if (height < peak * .23 || width < peak * .50) continue;
            if (height < width * .55 || height > width * 1.5) return [];
            glyphs.Add(new(left, top, right, last + 1));
        }
        if (glyphs.Count == 3)
        {
            // An extended thin stroke can link the spoken name to detached
            // emphasis marks. Reflow the glyphs above the stroke together.
            var from = glyphs[1].Bottom;
            var to = glyphs[2].Top;
            var strokeRows = 0;
            for (var i = from; i < to; i++)
                if (rows[i].Ink > 0 && rows[i].Ink < minimumInk) strokeRows++;
            if (to - from >= 2 * Math.Max(glyphs[1].Height, glyphs[2].Height) &&
                strokeRows >= (to - from) * .70)
                glyphs.RemoveAt(2);
        }
        if (glyphs.Count == 0) return [];
        // Every glyph must overlap the same central axis.
        return glyphs.Max(glyph => glyph.Left) < glyphs.Min(glyph => glyph.Right) ? glyphs : [];
    }

    // An edge of the balloon can join two columns in the projection. Use the
    // border-connected mask only after the untouched crop fails recognition.
    internal static bool RemoveEdgeInk(int width, int height, SKColor[] pixels, bool[] darkness, int[] counts, CancellationToken token)
    {
        var queue = new Queue<int>();
        void Remove(int x, int y)
        {
            var index = y * width + x;
            if (!darkness[index]) return;
            darkness[index] = false;
            pixels[index] = SKColors.White;
            counts[x]--;
            queue.Enqueue(index);
        }
        for (var x = 0; x < width; x++)
        {
            Remove(x, 0);
            Remove(x, height - 1);
        }
        for (var y = 1; y < height - 1; y++)
        {
            Remove(0, y);
            Remove(width - 1, y);
        }
        if (queue.Count == 0) return false;
        while (queue.TryDequeue(out var index))
        {
            token.ThrowIfCancellationRequested();
            var x = index % width;
            var y = index / width;
            for (var row = Math.Max(0, y - 1); row <= Math.Min(height - 1, y + 1); row++)
                for (var column = Math.Max(0, x - 1); column <= Math.Min(width - 1, x + 1); column++)
                    Remove(column, row);
        }
        return true;
    }

    internal static List<SKRectI> FindColumns(SKBitmap crop, bool[] darkness, int[] counts)
    {
        var columns = new List<SKRectI>();
        var minimumInk = Math.Max(2, (int)Math.Ceiling(crop.Height * .034));
        var gap = Math.Max(1, (int)Math.Round(crop.Width * .008));
        for (var x = 0; x < crop.Width; x++)
        {
            if (counts[x] < minimumInk) continue;
            var left = x;
            var lastInk = x;
            while (++x < crop.Width && x - lastInk <= gap + 1)
                if (counts[x] >= minimumInk) lastInk = x;
            x--;

            var right = lastInk + 1;
            var width = right - left;
            if (width < Math.Max(7, crop.Width * .095) || crop.Height < 1.35 * width) continue;

            var minRowInk = Math.Max(2, (int)Math.Ceiling(width * .09));
            var top = crop.Height;
            var bottom = 0;
            var ink = 0;
            for (var y = 0; y < crop.Height; y++)
            {
                var row = 0;
                for (var i = y * crop.Width + left; i < y * crop.Width + right; i++)
                    if (darkness[i]) row++;
                if (row < minRowInk) continue;
                top = Math.Min(top, y);
                bottom = y + 1;
                ink += row;
            }
            var height = bottom - top;
            if (height < width * 1.34) continue;
            var density = ink / (double)(width * height);
            if (density is < .095 or > .68) continue;
            columns.Add(new(left, top, right, bottom));
            if (columns.Count > 8) return [];
        }
        return columns;
    }

    private static SKBitmap RotateColumn(SKBitmap crop, SKRectI column)
    {
        var pad = Math.Max(2, (int)Math.Round(column.Width * .15));
        var source = new SKRect(
            Math.Max(0, column.Left - pad), Math.Max(0, column.Top - pad),
            Math.Min(crop.Width, column.Right + pad), Math.Min(crop.Height, column.Bottom + pad));
        var rotated = new SKBitmap((int)source.Height, (int)source.Width);
        using var canvas = new SKCanvas(rotated);
        canvas.Translate(0, source.Width);
        canvas.RotateDegrees(-90);
        canvas.DrawBitmap(crop, source, new SKRect(0, 0, source.Width, source.Height));
        return rotated;
    }

    private static TextRecognizer CreateRecognizer()
    {
        var assets = AutoOcrModels.ForBucket("ch");
        var recognizer = new TextRecognizer();
        try
        {
            recognizer.InitModel(Path.Combine(AutoOcrModels.DirectoryPath, assets[0].File),
                Path.Combine(AutoOcrModels.DirectoryPath, assets[1].File), numThread: 4);
            return recognizer;
        }
        catch
        {
            recognizer.Dispose();
            throw;
        }
    }

    private static bool IsHan(char value) => value is >= '\u3400' and <= '\u4dbf' or >= '\u4e00' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';
}

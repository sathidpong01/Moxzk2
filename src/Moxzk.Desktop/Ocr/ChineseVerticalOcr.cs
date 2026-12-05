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
        if (kind is not (TextRegionKind.Balloon or TextRegionKind.Unknown) ||
            !IsTallCrop(crop, 1.1) || script.Bucket != "ch" ||
            text.Any(JapaneseOcr.IsKana))
            return false;

        var letters = text.Count(char.IsLetterOrDigit);
        return letters < 3 || paddle?.TextBlocks.SelectMany(line => line.CharScores ?? []).Any(score => score < .70f) == true;
    }

    internal static bool CanRetryOutside(SKBitmap crop, TextRegionKind kind, ScriptGuess script) =>
        kind == TextRegionKind.FreeText && IsTallCrop(crop, 1.8) &&
        (script.Script == "Common" || IsHanScript(script));

    internal static bool CanRetryHeading(SKBitmap crop, TextRegionKind kind, ScriptGuess script) =>
        kind == TextRegionKind.FreeText && script.Script is "" or "Han" &&
        crop.Width is >= 28 and <= 140 && crop.Height is >= 16 and <= 70 &&
        crop.Width >= crop.Height * 1.4 && crop.Width <= crop.Height * 3.0;

    internal static bool CanRetryShort(SKBitmap crop, TextRegionKind kind, ScriptGuess script, string original)
    {
        if (kind != TextRegionKind.Balloon || !IsTallCrop(crop, 1.35) || crop.Width > 180 || crop.Height > 480)
            return false;
        if (IsHanScript(script)) return original.Count(char.IsLetterOrDigit) == 1 && original.Any(IsHan) && original.Length > 1;
        return script.Bucket is null && original.Length == 0 ||
            script.Bucket is not (null or "ch" or "latin") && original.Length == 1 && char.IsAsciiLetter(original[0]);
    }

    private static bool IsTallCrop(SKBitmap crop, double ratio) =>
        crop.Width >= 20 && crop.Height >= 32 && crop.Height >= crop.Width * ratio && (long)crop.Width * crop.Height <= 500_000;

    private static bool IsHanScript(ScriptGuess script) => script.Script.StartsWith("Han", StringComparison.Ordinal);

    internal static string? Read(SKBitmap crop, string original, ScriptGuess script, CancellationToken token, bool outside = false)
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
        if (lightPixels < pixels.Length * (outside ? .72 : .65)) return null;

        var threshold = outside ? .94f : IsHanScript(script) ? .80f : .88f;
        var minimumHan = outside ? 3 : 2;
        var reading = ReadColumns(crop, FindColumns(crop, darkness, counts), original, threshold, minimumHan, token);
        if (reading is not null || !(outside || IsHanScript(script)) ||
            !RemoveEdgeInk(crop.Width, crop.Height, pixels, darkness, counts, token))
            return reading;

        var cleanedColumns = FindColumns(crop, darkness, counts);
        if (cleanedColumns.Count == 0) return null;
        using var cleaned = new SKBitmap(crop.Width, crop.Height) { Pixels = pixels };
        return ReadColumns(cleaned, cleanedColumns, original, threshold, minimumHan, token);
    }

    private static string? ReadColumns(SKBitmap crop, List<SKRectI> columns, string original, float threshold, int minimumHan, CancellationToken token)
    {
        if (columns.Count == 0) return null;
        var originalLength = original.Count(char.IsLetterOrDigit);
        return Cache.Run("ch", CreateRecognizer, recognizer =>
        {
            var readings = new List<string>(columns.Count);
            var hanCount = 0;
            foreach (var column in columns.AsEnumerable().Reverse())
            {
                token.ThrowIfCancellationRequested();
                using var rotated = RotateColumn(crop, column);
                var line = recognizer.GetTextLine(rotated, token);
                var value = string.Concat(line.Chars ?? []).Trim();
                var han = value.Count(IsHan);
                var letters = value.Count(char.IsLetterOrDigit);
                if (han == 0 || han * 2 < letters || value.Any(JapaneseOcr.IsKana) ||
                    line.CharScores is not { Length: > 0 } scores || scores.Average() < threshold)
                    return null;
                hanCount += han;
                readings.Add(value);
            }
            return hanCount >= minimumHan && readings.Sum(value => value.Count(char.IsLetterOrDigit)) > originalLength
                ? string.Concat(readings)
                : null;
        }, token);
    }

    internal static string? ReadShort(SKBitmap crop, string original, OcrResult? paddle, CancellationToken token)
    {
        var glyphs = FindShortGlyphs(crop, token);
        var single = original.Any(IsHan);
        if (glyphs.Count < (single ? 1 : 2) || glyphs.Count > 3 || single && glyphs.Count != 1)
            return null;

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

        if (!single)
            return han >= 2 && han <= glyphs.Count && hanScores.All(score => score >= .94f) &&
                (han == glyphs.Count || reading.Any(char.IsPunctuation)) ? reading : null;

        // A single glyph needs corroboration from the original Han route and a
        // clear margin over the original letter's recognition score.
        var oldHanScores = paddle?.TextBlocks.SelectMany(block =>
            block.Text.Zip(block.CharScores ?? []).Where(pair => IsHan(pair.First)).Select(pair => pair.Second)).ToArray();
        if (han != 1 || hanScores[0] < .99f || oldHanScores is not [var oldScore] || hanScores[0] < oldScore + .035f)
            return null;
        var previous = original.First(IsHan);
        var recovered = reading.First(IsHan);
        return recovered == previous ? null : original.Replace(previous, recovered);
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
    private static bool RemoveEdgeInk(int width, int height, SKColor[] pixels, bool[] darkness, int[] counts, CancellationToken token)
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

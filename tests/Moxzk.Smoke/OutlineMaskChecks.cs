using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class OutlineMaskChecks
{
    // Same geometry as Comic Translate test_free_text_outline_mask.py, revision bafc1af.
    internal static void Run()
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
        using var sample = new SKBitmap(100, 100);
        sample.Erase(new SKColor(160, 130, 100));
        sample.Erase(SKColors.White, new SKRectI(37, 0, 58, 73));
        sample.Erase(SKColors.Black, new SKRectI(45, 35, 50, 65));
        var original = sample.Bytes;
        using var encoded = sample.Encode(SKEncodedImageFormat.Png, 100);
        var area = new CleanArea(0, 0, 100, 100, encoded.ToArray());
        var region = new SourceRegion(Guid.NewGuid(), 20, 10, 60, 80, "x")
        {
            Kind = TextRegionKind.FreeText,
            TextShape = new(new(45,35), new(50,35), new(50,65), new(45,65))
        };
        var page = new PageDocument(Guid.NewGuid(), "synthetic", area.Image, 100, 100, []) { Regions = [region] };
        var baseline = UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region, useGpu: false));
        Check(baseline[5037] == 255 && baseline[5057] == 255 && baseline[5030] == 0, "Original outline fixture");
        var tight = region with { X = 43, Width = 9 };
        var clipped = UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, tight, useGpu: false));
        var mask = clipped.ToArray();
        FreeTextOutline.Extend(sample, area, tight, page, mask, default);
        Check(mask[5037] == 255 && mask[5057] == 255 && mask[5030] == 0, "Clipped outline");
        var balloonControl = clipped.ToArray();
        FreeTextOutline.Extend(sample, area, tight with { Kind = TextRegionKind.Balloon }, page, balloonControl, default);
        Check(balloonControl.SequenceEqual(clipped), "Unexpected expansion for Balloon");
        foreach (var kind in new[] { TextRegionKind.FreeText, TextRegionKind.Aside, TextRegionKind.SoundEffect })
        {
            var outside = clipped.ToArray();
            FreeTextOutline.Extend(sample, area, tight with { Kind = kind }, page, outside, default);
            Check(outside[5037] == 255 && outside[5057] == 255 && outside[5030] == 0, "Missing white outline expansion for " + kind);
        }
        var neighbour = new SourceRegion(Guid.NewGuid(), 36, 10, 4, 75);
        var guarded = clipped.ToArray();
        FreeTextOutline.Extend(sample, area, tight, page with { Regions = [tight, neighbour] }, guarded, default);
        Check(guarded[5037] == 0 && guarded[5040] == 255, "Neighbour protection");
        if (!TextSegmenter.IsInstalled)
        {
            var (suggested, review) = UiPump.Wait(CleanMaskSuggestion.ForPageAsync(page, area, tight, default, false));
            Check(!review && suggested.SequenceEqual(mask), "Page mask did not use adaptive outline");
        }
        Check(original.SequenceEqual(sample.Bytes), "Original artwork changed");
        var sparse = clipped.ToArray();
        Check(FreeTextOutline.Extend(sample, area, region, page, sparse, default) && sparse.SequenceEqual(clipped),
            "Uncertain mask should stay unchanged for review");
        foreach (var (label, m) in new[] { ("old", clipped), ("extra4", GrowFour(clipped,100,100)), ("adaptive", mask) })
        {
            int rim = 0, outside = 0;
            for (var y = 35; y < 65; y++)
            for (var x = 0; x < 100; x++)
            {
                if (m[y * 100 + x] == 0) continue;
                if (x < 37 || x > 57) outside++;
                else if (x < 45 || x >= 50) rim++;
            }
            if (label == "adaptive") Check(rim == 480 && outside == 0, "Outline missed or exceeded its band");
            Console.WriteLine($"{label}: {rim}/480 rim, {outside} outside (30 scanlines)");
        }
        using var line = sample.Copy();
        line.Erase(SKColors.Black, new SKRectI(36, 0, 37, 100));
        var protectedMask = clipped.ToArray();
        FreeTextOutline.Extend(line, area, tight, page, protectedMask, default);
        Check(Enumerable.Range(0, 100).All(y => protectedMask[y * 100 + 36] == 0), "Panel line was covered");

        // Both overlapping inference windows must see the same outline across the output seam.
        var wide = new SourceRegion(Guid.NewGuid(), 100, 43, 1400, 9) { Kind = TextRegionKind.FreeText };
        var chapter = page with { PixelWidth = 1600, Regions = [wide] };
        var tiles = LocalClean.GetTileBounds(chapter, wide);
        Check(tiles.Length == 2, "Missing seam");
        foreach (var tile in tiles)
        {
            var part = LocalClean.ClampRegionToBounds(wide, tile.InferX, 0, tile.InferX + tile.InferWidth, 100)!;
            using var crop = new SKBitmap(tile.InferWidth, 100);
            crop.Erase(new SKColor(60, 60, 60));
            int seam = tiles[1].X - tile.InferX;
            crop.Erase(SKColors.White, new SKRectI(seam - 70, 37, seam + 70, 58));
            crop.Erase(SKColors.Black, new SKRectI(seam - 60, 45, seam + 60, 50));
            var band = new byte[crop.Width * crop.Height];
            for (int y = 43; y < 52; y++) Array.Fill(band, (byte)255, y * crop.Width + seam - 62, 124);
            FreeTextOutline.Extend(crop, new(tile.InferX, 0, crop.Width, crop.Height, []), part, chapter, band, default);
            foreach (int x in new[] { seam - 1, seam })
                Check(band[37 * crop.Width + x] == 255 && band[57 * crop.Width + x] == 255 &&
                    band[36 * crop.Width + x] == 0, "Dark tile seam lost its outline");
        }
    }

    // Two additional 5x5 square dilations are equivalent to a single radius-four square.
    internal static byte[] GrowFour(byte[] source, int w, int h)
    {
        var rows = new byte[source.Length];
        var output = new byte[source.Length];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            if (source[y*w+x] != 0) Array.Fill(rows, (byte)255, y*w + Math.Max(0,x-4), Math.Min(w,x+5)-Math.Max(0,x-4));
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            if (rows[y*w+x] != 0)
                for (int v = Math.Max(0,y-4); v < Math.Min(h,y+5); v++) output[v*w+x] = 255;
        return output;
    }
}

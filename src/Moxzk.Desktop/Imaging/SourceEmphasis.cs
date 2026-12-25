using System.Runtime.CompilerServices;
using Moxzk.Desktop.Editing;
using SkiaSharp;

namespace Moxzk.Desktop.Imaging;

internal enum BalloonEdge { Unknown, Smooth, Angular, Wavy, Burst, Broken }

internal sealed record SourceInk(string Script, bool Vertical, double Size, double Weight, BalloonEdge Edge);
internal sealed record Emphasis(SourceInk Ink, double Ratio, double Factor, int Evidence);

internal static class SourceEmphasis
{
    // Weak keys are immutable page revisions. Never retain bitmaps, OCR text or flood-fill buffers.
    private static readonly ConditionalWeakTable<PageDocument, Dictionary<Guid, SourceInk>> Cache = new();

    internal static Dictionary<Guid, Emphasis> Analyze(DialogueContext context, PageDocument page,
        SKBitmap image, CancellationToken token)
    {
        var result = new Dictionary<Guid, Emphasis>();
        if (context.Pages.IsDefaultOrEmpty) return result;
        var current = Read(page, image, token);
        if (current.Count == 0) return result;
        var pages = context.Pages.Where(p => p.Regions.Any(r => r.Balloon != null && r.Source.Length > 0)).ToArray();
        var sample = new List<SourceInk>();
        var count = Math.Min(9, pages.Length);
        for (var i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var other = pages[i * (pages.Length - 1) / Math.Max(1, count - 1)];
            if (other.Id == page.Id) sample.AddRange(current.Values);
            else
            {
                try { sample.AddRange(Read(other, null, token).Values); }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
                { /* Missing reference artwork must not invalidate the active page. */ }
            }
        }
        foreach (var group in sample.GroupBy(s => (s.Script, s.Vertical)))
        {
            if (group.Count() < 4) continue;
            var size = DialogueScale.Median(group.Select(s => s.Size));
            var weight = DialogueScale.Median(group.Select(s => s.Weight));
            var common = group.GroupBy(s => s.Edge).Where(g => g.Count() * 2 >= group.Count()).Select(g => g.Key).ToHashSet();
            foreach (var r in page.Regions)
            {
                if (!current.TryGetValue(r.Id, out var ink) || (ink.Script, ink.Vertical) != group.Key) continue;
                result[r.Id] = Estimate(ink, size, weight, common.Contains(ink.Edge), r.Source);
            }
        }
        return result;
    }

    internal static bool ShouldBold(Emphasis? visual, SpeechCue? speech) =>
        visual is { Evidence: >= 2, Factor: > 1, Ink.Edge: BalloonEdge.Burst or BalloonEdge.Wavy } &&
        speech is { Valid: true, Delivery: "shout" or "scream", Confidence: "high", Intensity: >= 4 };

    internal static double Combine(Emphasis? visual, SpeechCue? speech)
    {
        var original = visual?.Factor ?? 1;
        if (speech is not { Valid: true } || speech.Confidence == "low") return original;
        // Delivery controls volume. An angry whisper stays quiet.
        var strength = speech.Delivery switch
        {
            "whisper" => -.24, "soft" => -.12, "weak" => -.18, "trembling" => -.07, "thought" => -.05,
            "emphasis" => .13, "raised" => .2, "shout" => .32, "scream" => .42, _ => 0
        };
        if (strength == 0 || original != 1 && Math.Sign(original - 1) != Math.Sign(strength)) return original;
        var weight = speech.Confidence == "high" ? .35 : .18;
        var suggestion = strength * (.4 + .12 * speech.Intensity);
        // Blend overlapping evidence once. Never weaken a stronger source cue.
        var delta = (1 - weight) * (original - 1) + weight * suggestion;
        if (Math.Abs(delta) < Math.Abs(original - 1)) return original;
        return Math.Clamp(1 + delta, .8, 1.35);
    }

    internal static Emphasis Estimate(SourceInk ink, double size, double weight, bool common, string source)
    {
        var ratio = ink.Size / size;
        var stroke = ink.Weight / weight;
        var loud = source.IndexOfAny(['!', '！']) >= 0;
        if (ratio is < .48 or > 3 || ratio > 2.25 && !(loud && ink.Edge is BalloonEdge.Burst or BalloonEdge.Wavy))
            return new(ink, ratio, 1, 0);
        var quiet = !loud && (source.Contains('…') || source.Contains("...", StringComparison.Ordinal));
        var burst = !common && (ink.Edge == BalloonEdge.Burst || ink.Edge == BalloonEdge.Wavy && loud && ratio > 1.1);
        var soft = !common && ink.Edge == BalloonEdge.Broken;
        var larger = ratio >= 1.14;
        var smaller = ratio <= .86;
        var heavy = stroke >= 1.22;
        var strong = (larger ? 1 : 0) + (heavy ? 1 : 0) + (burst ? 1 : 0) + (loud ? 1 : 0);
        var weak = (smaller ? 1 : 0) + (soft ? 1 : 0) + (quiet ? 1 : 0) + (stroke < .8 ? 1 : 0);
        // A single punctuation mark, an unusual outline or a noisy stroke alone is insufficient.
        var factor = 1d;
        if (!smaller && !soft && (strong >= 2 && (larger || burst || heavy) || ratio >= 1.35 && stroke >= .8))
            factor += Math.Clamp(.35 * (ratio - 1) + (burst ? .10 : 0) + (heavy ? .045 : 0) + (loud ? .04 : 0), .05, .28);
        else if (!loud && !burst && !heavy && (smaller && weak >= 2 || soft && quiet))
            factor -= Math.Clamp(.35 * (1 - ratio) + (soft ? .04 : 0), .04, .14);
        return new(ink, ratio, factor, factor == 1 ? 0 : factor > 1 ? strong : weak);
    }

    private static Dictionary<Guid, SourceInk> Read(PageDocument page, SKBitmap? supplied, CancellationToken token)
    {
        if (Cache.TryGetValue(page, out var cached)) return cached;
        using var decoded = supplied == null ? SKBitmap.Decode(page.Artwork.Span) : null;
        var image = supplied ?? decoded;
        if (image == null) return [];
        var values = new Dictionary<Guid, SourceInk>();
        foreach (var r in page.Regions)
        {
            token.ThrowIfCancellationRequested();
            if (r.Kind != TextRegionKind.Balloon || r.Balloon is not { } box || !box.IsInside(page) ||
                r.Source.Length is 0 or > 512 || !ContainsLetter(r.Source)) continue;
            if (Measure(image, r, token) is { } ink) values[r.Id] = ink;
        }
        return Cache.GetValue(page, _ => values);
    }

    internal static SourceInk? Measure(SKBitmap image, SourceRegion region, CancellationToken token)
    {
        var x0 = (int)region.X;
        var y0 = (int)region.Y;
        var w = (int)region.Width;
        var h = (int)region.Height;
        if (w < 6 || h < 6 || (long)w * h > 1_000_000 || x0 < 0 || y0 < 0 ||
            x0 + w > image.Width || y0 + h > image.Height || region.Balloon is not { } box) return null;
        var source = region.Source;
        var cjk = false;
        var hasAsciiLetter = false;
        foreach (var c in source)
        {
            if (c is >= '一' and <= '鿿' or >= '぀' and <= 'ヿ') { cjk = true; break; }
            if (!hasAsciiLetter && char.IsAsciiLetter(c)) hasAsciiLetter = true;
        }
        if (!cjk && !hasAsciiLetter) return null;
        var lines = source.Split(['\n', '\r'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0) return null;
        var longest = 0;
        foreach (var line in lines)
        {
            var count = 0;
            foreach (var c in line)
                if (!char.IsWhiteSpace(c)) count++;
            if (count > longest) longest = count;
        }
        var rows = new int[h];
        var cols = new int[w];
        var previous = new bool[w];
        int total = 0, runs = 0;
        var bgra = SkiaBuffers.BgraSpan(image);
        var rowBytes = image.RowBytes;
        for (var y = 0; y < h; y++)
        {
            token.ThrowIfCancellationRequested();
            var left = false;
            for (var x = 0; x < w; x++)
            {
                var dark = Dark(SkiaBuffers.ReadPixel(image, bgra, rowBytes, x0 + x, y0 + y));
                if (dark)
                {
                    rows[y]++; cols[x]++; total++;
                    if (!left) runs++;
                    if (!previous[x]) runs++;
                }
                previous[x] = left = dark;
            }
        }
        if (total < 18 || total > w * h * .43 || runs < 8) return null;
        var horizontal = Bands(rows, w, cjk);
        var vertical = Bands(cols, h, cjk);
        double Cost(double[] bands, int length) => bands.Length == 0 ? double.PositiveInfinity :
            Math.Abs(bands.Length - lines.Length) / (double)lines.Length +
            Math.Abs(Math.Log(length / (DialogueScale.Median(bands) * longest * (cjk ? 1.1 : .7))));
        var down = cjk && (longest == 1 && lines.Length == 1 || Cost(vertical, h) <= Cost(horizontal, w));
        var main = down ? vertical : horizontal;
        if (main.Length == 0 || Math.Abs(main.Length - lines.Length) > Math.Max(1, lines.Length / 2)) return null;
        var size = DialogueScale.Median(main);
        var pitch = (down ? h : w) / (double)longest;
        if (size < 5 || pitch / size < (cjk ? .55 : .25) || pitch / size > 2.6) return null;
        return new(cjk ? "CJK" : "Latin", down, size / image.Width, 2d * total / runs / size, Outline(image, region, token));
    }

    private static bool ContainsLetter(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
            if (char.IsLetter(c)) return true;
        return false;
    }

    private static bool Dark(SKColor c) => c.Alpha > 150 && c.Red + c.Green * 2 + c.Blue < 540;

    private static double[] Bands(int[] projection, int length, bool cjk)
    {
        var spans = new List<int>();
        var threshold = Math.Max(1, Math.Max(length / 100, (int)Math.Round(projection.Max() * .12)));
        int start = -1, last = -1;
        for (var i = 0; i < projection.Length; i++)
        {
            if (projection[i] < threshold) continue;
            if (start < 0) start = i;
            else if (i - last > (cjk ? 1 : 2)) { spans.Add(last - start + 1); start = i; }
            last = i;
        }
        if (start >= 0) spans.Add(last - start + 1);
        if (spans.Count == 0) return [];
        // Narrow, parallel ruby, punctuation and detached strokes are not main text bands.
        var typical = spans.Order().ElementAt((int)(spans.Count * .75));
        return spans.Where(n => n >= Math.Max(4, typical * .60) && n <= typical * 1.6).Select(n => (double)n).ToArray();
    }

    internal static BalloonEdge Outline(SKBitmap image, SourceRegion region, CancellationToken token)
    {
        var box = region.Balloon!;
        var radius = BalloonSafeArea.OutlineRadii(image, region, token);
        if (radius == null || radius.Min() < 35) return BalloonEdge.Unknown;
        const int rays = 96;
        // Check for repeated ink gaps separately. A leaking fill alone does not establish a whisper.
        var border = new bool[rays];
        var bgra = SkiaBuffers.BgraSpan(image);
        var rowBytes = image.RowBytes;
        for (var i = 0; i < rays; i++)
        {
            var angle = i * Math.Tau / rays;
            var dx = Math.Cos(angle) * box.Width / 2;
            var dy = Math.Sin(angle) * box.Height / 2;
            for (var j = 105; j >= 83; j--)
            {
                var x = (int)(box.X + box.Width / 2 + dx * j / 100);
                var y = (int)(box.Y + box.Height / 2 + dy * j / 100);
                if (x < 0 || x >= image.Width || y < 0 || y >= image.Height || !Dark(SkiaBuffers.ReadPixel(image, bgra, rowBytes, x, y))) continue;
                border[i] = true;
                break;
            }
        }
        var hits = border.Count(n => n);
        int gaps = 0, peaks = 0, waves = 0;
        for (var i = 0; i < rays; i++)
        {
            if (!border[i] && border[(i + 1) % rays]) gaps++;
            var left = radius[(i + rays - 3) % rays];
            var right = radius[(i + 3) % rays];
            if (left == 0 || right == 0 || radius[i] <= radius[(i + 1) % rays] ||
                radius[i] < radius[(i + rays - 1) % rays]) continue;
            var delta = radius[i] - Math.Max(left, right);
            if (delta >= 12) peaks++;
            if (delta >= 5) waves++;
        }
        if (peaks >= 5) return BalloonEdge.Burst;
        if (gaps >= 8 && hits is >= 36 and <= 76 && radius.Count(n => n >= 108) > 22) return BalloonEdge.Broken;
        if (waves >= 6) return BalloonEdge.Wavy;
        return radius.Count(n => n >= 108) > 32 ? BalloonEdge.Angular : BalloonEdge.Smooth;
    }
}

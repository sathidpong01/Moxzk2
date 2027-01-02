using Avalonia.Media;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

internal static class ThaiBalloonLayout
{
    // Relative to the measured fit, so a small balloon doesn't inherit a large page's point size.
    private const double FirstRepairRatio = .92, OrphanRepairRatio = .78, UnframedFallbackRatio = .72;
    private static ReadOnlySpan<int> SearchDirections => [0, -1, 1];
    private const int MaxSearchLines = 16; // Bound the cost of the line balancing search.
    private const double BalanceWeight = .14, LineWeight = .009, DisplacementWeight = .18;

    private static readonly string[] Phrases =
        ["ใช่ไหม", "ใช่มั้ย", "ใช่ปะ", "หรือเปล่า", "รึเปล่า", "จริง ๆ", "ยังไง", "นั่นแหละ", "งั้นเหรอ", "งั้นหรอ", "เป็นอะไร", "ไม่เป็นไร", "ทำไม",
            "ที่นี่", "ที่นั่น", "ที่ไหน", "เดี๋ยวนี้", "เมื่อไหร่", "เพราะฉะนั้น", "ตู้กดน้ำ", "ซะหน่อย", "นิดหน่อย", "นี่นา"];
    private static readonly string[] Particles =
        ["นะ", "สิ", "เนี่ย", "น่ะ", "ล่ะ", "วะ", "จ๊ะ", "นา", "นึง", "ค่ะ", "ครับ", "คะ", "เหรอ", "หรอ", "ไหม", "หรอก", "จัง", "เลย", "เอง", "เถอะ", "แล้ว", "ๆ"];
    private static readonly string[] JoinPrevious = ["นี้", "นั้น", "นี่", "นั่น", "ไหน", "ไหม", "เหรอ", "ด้วย", "กัน"];
    private static readonly string[] JoinNext = ["ไม่", "อย่า", "ยัง", "กำลัง", "จะ", "ก็", "ของ", "พวก", "แค่", "ให้", "เพราะ"];

    internal static TextObject? Arrange(BalloonSafeArea area, TextObject original, string[] names, CancellationToken token,
        int? preferredSize = null)
    {
        var value = original.Text;
        if (value.Length is 0 or > 512 || value.Contains('\n') || value.Contains('\r') ||
            !value.Any(c => c is >= 'ก' and <= '๛')) return null;
        var ends = ThaiLineBreaking.Boundaries(value);
        if (ends.Length is 0 or > 80 || ends[^1] != value.Length) return null;
        var cuts = new[] { 0 }.Concat(ends).ToArray();
        var penalties = new double[cuts.Length];
        var protectedNames = McpLettering.ExpandProtectedTerms(value, names);
        foreach (var term in protectedNames.Concat(Phrases))
        {
            if (term.Length < 2) continue;
            for (var start = value.IndexOf(term, StringComparison.Ordinal); start >= 0;
                start = value.IndexOf(term, start + 1, StringComparison.Ordinal))
                for (var i = 1; i < cuts.Length && cuts[i] < start + term.Length; i++)
                    if (cuts[i] > start) penalties[i] = double.PositiveInfinity;
        }
        for (var i = 1; i < ends.Length; i++)
        {
            var c = value[cuts[i]];
            if (ThaiLineBreaking.IsAttachedTrailingChar(c) || ThaiLineBreaking.IsAttachedLeadingChar(value[cuts[i] - 1]))
                penalties[i] = double.PositiveInfinity;
            else if (!char.IsWhiteSpace(value[cuts[i] - 1])) penalties[i] += .07;
        }
        // Measure shaped clusters once. Recheck the shortlisted line breaks at the
        // actual point size because glyph rounding and contextual shaping can differ.
        var sample = original with { FontSize = 64, Alignment = ParagraphAlignment.Left };
        using var measured = PageDrawing.CreateNativeLayout(sample, value, TextWrapping.NoWrap);
        if (measured.TextLines.Count != 1) return null;
        var line = measured.TextLines[0];
        var prefix = new double[cuts.Length];
        var trailing = new double[cuts.Length];
        var orphan = new bool[cuts.Length];
        for (var i = 1; i < cuts.Length; i++)
        {
            var part = value[cuts[i - 1]..cuts[i]];
            var length = part.TrimEnd().Length;
            double Measure(int count) => count == 0 ? 0 :
                line.GetTextBounds(cuts[i - 1], count).Sum(b => b.Rectangle.Width) / sample.FontSize;
            prefix[i] = prefix[i - 1] + Measure(part.Length);
            trailing[i] = length == part.Length ? 0 : Measure(part.Length) - Measure(length);
            var word = part.Trim().TrimEnd('!', '?', '…', '.', '~', '〜', '～', '♡', '♥', '♪', '★', '☆', '✨');
            orphan[i] = Particles.Contains(word);
            if (i > 1 && JoinPrevious.Contains(word)) penalties[i - 1] += .85;
            if (i < ends.Length && JoinNext.Contains(word)) penalties[i] += .75;
        }

        var ceiling = (int)Math.Min(Math.Floor(area.Height * 100 / original.LineSpacing), Math.Round(original.FontSize * 1.5));
        // A new layout should not buy whitespace at the cost of legibility. Allow
        // a small step down only to repair an existing broken ending.
        var baselineSize = TextFitting.FontSizeToFit(original);
        var baseline = original with { FontSize = baselineSize ?? TextFitting.MinimumAutomaticFontSize };
        var wasAwkward = McpLettering.Awkward(baseline);
        var protectsTerm = protectedNames.Any(w => w.Length >= 2 && value.Contains(w, StringComparison.Ordinal));
        var floor = Math.Max(TextFitting.MinimumAutomaticFontSize,
            (int)Math.Ceiling(baseline.FontSize * (wasAwkward ? FirstRepairRatio : 1)));
        // A larger balloon may exceed the first pass's page-wide cap. Keep all ink and line checks.
        if (preferredSize is { } target)
        {
            ceiling = Math.Min((int)Math.Floor(area.Height * 100 / original.LineSpacing), target);
            floor = target;
        }
        var bestScore = double.NegativeInfinity;
        TextObject? best = null;
        var awkwardBestScore = double.NegativeInfinity;
        TextObject? awkwardBest = null;
        var trailingWidth = trailing.Sum();
        SearchSizes(ceiling, floor);
        var searchedFloor = floor;
        if (preferredSize is null && best is null && (wasAwkward || protectsTerm))
        {
            var repairFloor = Math.Max(TextFitting.MinimumAutomaticFontSize, (int)Math.Floor(baseline.FontSize * (protectsTerm ? UnframedFallbackRatio : OrphanRepairRatio)));
            if (repairFloor < searchedFloor)
            {
                SearchSizes(searchedFloor - 1, repairFloor);
                searchedFloor = repairFloor;
            }
        }
        if (preferredSize is null && best is null && area.Frame is null)
        {
            var fallbackFloor = Math.Max(TextFitting.MinimumAutomaticFontSize, (int)Math.Floor(baseline.FontSize * UnframedFallbackRatio));
            if (fallbackFloor < searchedFloor) SearchSizes(searchedFloor - 1, fallbackFloor);
        }
        return best ?? awkwardBest;

        void SearchSizes(int maxSize, int minSize)
        {
            for (var size = maxSize; size >= minSize; size--)
            {
                token.ThrowIfCancellationRequested();
                if (best is not null && Math.Log(size) < bestScore) break;
                var step = size * original.LineSpacing / 100;
                var maximum = Math.Min(Math.Min(ends.Length, MaxSearchLines), (int)((area.Height - 2) / step));
                for (var count = 1; count <= maximum; count++)
                {
                    var height = count * step + 1;
                    var center = area.CenterY - height / 2;
                    var slack = (area.Height - height) / 2;
                    // Search symmetrically, at most half a line away from the balloon centre.
                    var displacement = slack > 0 ? Math.Min(.22, step / (2 * slack)) : 0;
                    foreach (var direction in SearchDirections)
                    {
                        if (direction != 0 && displacement == 0) continue;
                        var shift = direction * displacement;
                        var top = center + slack * shift;
                        var widths = new double[count];
                        for (var row = 0; row < count; row++)
                            widths[row] = Math.Floor(area.WidthAt(top + row * step, top + (row + 1) * step + 1));
                        if (widths.Min() < 1 || widths.Sum() + trailingWidth * size < prefix[^1] * size) continue;
                        var plan = Balance(size, widths);
                        if (plan is null) continue;
                        var (breaks, cost) = plan.Value;
                        var score = Math.Log(size) - cost * BalanceWeight - count * LineWeight - Math.Abs(shift) * DisplacementWeight;
                        if (score <= bestScore) continue;
                        var width = widths.Max();
                        var candidateText = breaks.Length > 0 ? ThaiLineBreaking.Insert(value, breaks) : value;
                        var candidate = original with
                        {
                            X = area.CenterX - width / 2, Y = top, Width = width,
                            Height = height, FontSize = size, Text = candidateText, Wrap = null
                        };
                        using var layout = PageDrawing.CreateTextLayout(candidate);
                        if (layout.TextLines.Count != count || TextFitting.Overflows(candidate, layout)) continue;
                        var offset = TextFitting.DrawingOffset(candidate, layout);
                        var y = top + offset.Y;
                        var safe = true;
                        foreach (var actual in layout.TextLines)
                        {
                            var shiftY = PageDrawing.LineBaselineShift(layout, actual);
                            var bottom = y + shiftY + actual.Height + actual.OverhangAfter;
                            var available = area.WidthAt(Math.Min(y, bottom - actual.Extent), Math.Max(y + actual.Height, bottom));
                            var left = actual.Start + offset.X + actual.OverhangLeading;
                            var right = actual.Start + offset.X + actual.WidthIncludingTrailingWhitespace - actual.OverhangTrailing;
                            if (left < (width - available) / 2 - .001 || right > (width + available) / 2 + .001)
                            { safe = false; break; }
                            y += actual.Height;
                        }
                        if (!safe) continue;
                        if (McpLettering.Awkward(candidate))
                        {
                            if (best is null && size >= baseline.FontSize && wasAwkward && score > awkwardBestScore)
                            {
                                awkwardBest = candidate;
                                awkwardBestScore = score;
                            }
                            continue;
                        }
                        best = candidate;
                        bestScore = score;
                    }
                }
            }
        }

        (int[] Breaks, double Cost)? Balance(int size, double[] widths)
        {
            var count = widths.Length;
            var n = ends.Length;
            var parent = new int[count, n + 1];
            var prev = Enumerable.Repeat(double.PositiveInfinity, n + 1).ToArray();
            var next = new double[n + 1];
            var target = Math.Min(1, prefix[n] * size / widths.Sum());
            prev[0] = 0;
            for (var row = 0; row < count; row++)
            {
                token.ThrowIfCancellationRequested();
                Array.Fill(next, double.PositiveInfinity);
                for (var end = row + 1; end <= n - (count - row - 1); end++)
                {
                    if (double.IsInfinity(penalties[end])) continue;
                    for (var start = end - 1; start >= row; start--)
                    {
                        var w = (prefix[end] - prefix[start] - trailing[end]) * size;
                        if (w > widths[row] + .001) break;
                        if (w <= 0 || double.IsInfinity(prev[start])) continue;
                        var deviation = w / widths[row] - target;
                        var cost = prev[start] + deviation * deviation + penalties[end];
                        if (count > 1 && start == end - 1 && orphan[end]) cost += 3;
                        if (count > 1 && w < size * 1.4) cost += .6;
                        if (count > 1 && end == n && w < .40 * target * widths[row]) cost += 1;
                        if (cost >= next[end]) continue;
                        next[end] = cost;
                        parent[row, end] = start;
                    }
                }
                (prev, next) = (next, prev);
            }
            if (double.IsInfinity(prev[n])) return null;
            var indices = new int[count - 1];
            var cursor = n;
            for (var row = count - 1; row > 0; row--)
            {
                cursor = parent[row, cursor];
                indices[row - 1] = cuts[cursor];
            }
            return (indices, prev[n]);
        }
    }
}

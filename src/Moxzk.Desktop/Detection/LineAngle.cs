using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Detection;

internal static class LineAngle
{
    internal static double? Suggest(SourceRegion? region)
    {
        if (region is not { Kind: TextRegionKind.FreeText, Balloon: null } || region.Height > region.Width) return null;
        return region.TextShape is { } line ? Estimate([line]) : region.LineAngle;
    }

    internal static double? Estimate(IEnumerable<TextQuadrilateral> lines)
    {
        double dx = 0, dy = 0;
        double min = 90, max = -90;
        foreach (var line in lines)
        {
            var (a, b, c, d) = line;
            // Screen coordinates, clockwise TL/TR/BR/BL. Reject reversed, folded and vertical columns.
            static double Cross(TextPoint p, TextPoint q, TextPoint r) =>
                (q.X - p.X) * (r.Y - q.Y) - (q.Y - p.Y) * (r.X - q.X);
            if (Cross(a,b,c) <= 0 || Cross(b,c,d) <= 0 || Cross(c,d,a) <= 0 || Cross(d,a,b) <= 0 ||
                b.X <= a.X || c.X <= d.X || d.Y <= a.Y || c.Y <= b.Y) return null;
            var width = (b.X - a.X + c.X - d.X) / 2;
            var height = (c.Y - b.Y + d.Y - a.Y) / 2;
            if (width < Math.Max(24, 1.6 * height)) return null;
            foreach (var (start, end) in new[] { (a, b), (d, c) })
            {
                var x = end.X - start.X;
                var y = end.Y - start.Y;
                var degrees = Math.Atan2(y, x) * 180 / Math.PI;
                min = Math.Min(min, degrees);
                max = Math.Max(max, degrees);
                if (max - min > 4 || Math.Abs(degrees) > 45) return null;
                dx += x;
                dy += y;
            }
        }
        var angle = Math.Round(Math.Atan2(dy, dx) * 180 / Math.PI, 1);
        return Math.Abs(angle) >= 3 ? angle : null;
    }
}

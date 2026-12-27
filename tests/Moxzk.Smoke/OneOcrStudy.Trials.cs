using System.Diagnostics;
using System.Text.Json;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Processing;

namespace Moxzk.Smoke;

internal static partial class OneOcrStudy
{
    static class Truth
    {
        internal static readonly Dictionary<string, string[][]> Pages =
            File.ReadLines("tests/Moxzk.Smoke/OneOcrStudy.tsv").Select(s => s.Split('\t'))
                .GroupBy(s => s[0]).ToDictionary(g => g.Key, g => g.ToArray());
    }

    static SourceRegion[] ReadRegions(string dir)
    {
        using var data = JsonDocument.Parse(File.ReadAllBytes(dir + "/page.json"));
        return data.RootElement.GetProperty("regions").Deserialize<SourceRegion[]>()!;
    }

    static void Trial(string dir, PageDocument page, string trace)
    {
        var name = Path.GetFileName(dir);
        var regions = ReadRegions(dir);
        var output = new List<object>();
        var used = new HashSet<Guid>();
        foreach (var row in Truth.Pages[name])
        {
            var b = row[1].Split(' ').Select(int.Parse).ToArray();
            var scale = page.PixelHeight / 950d;
            var x = Math.Round(b[0] * scale);
            var y = Math.Round(b[1] * scale);
            var w = Math.Round((b[2] - b[0]) * scale);
            var h = Math.Round((b[3] - b[1]) * scale);
            double IoU(SourceRegion r)
            {
                var intersection = Math.Max(0, Math.Min(x + w, r.X + r.Width) - Math.Max(x, r.X)) *
                    Math.Max(0, Math.Min(y + h, r.Y + r.Height) - Math.Max(y, r.Y));
                return intersection / (w * h + r.Width * r.Height - intersection);
            }
            var hit = regions.Where(r => !used.Contains(r.Id)).MaxBy(IoU);
            var iou = hit == null ? 0 : IoU(hit);
            if (iou < .5) hit = null;
            if (hit != null) used.Add(hit.Id);
            var reference = new SourceRegion(Guid.NewGuid(), x, y, w, h) { Kind = hit?.Kind ?? TextRegionKind.Balloon };
            object Measure(string method, SourceRegion target)
            {
                var prefix = $"{dir}/{method}{output.Count}";
                File.WriteAllText(trace, prefix);
                var timer = Stopwatch.StartNew();
                var result = UiPump.Wait(LocalOcr.ReadLocalAsync(page, target, ReadingEngine.OneOcr, true, default, includePreview: false));
                var first = timer.Elapsed.TotalMilliseconds;
                var times = new List<double>();
                for (int k = 0; k < 3; k++)
                {
                    File.WriteAllText(trace, prefix + "-warm" + k);
                    timer.Restart();
                    var next = UiPump.Wait(LocalOcr.ReadLocalAsync(page, target, ReadingEngine.OneOcr, true, default, includePreview: false));
                    times.Add(timer.Elapsed.TotalMilliseconds);
                    if (next.Text != result.Text) throw new InvalidDataException(prefix);
                }
                return new { target, result.Text, first, median = times.Order().ElementAt(1) };
            }
            var r = hit ?? reference;
            var dx = Math.Min(r.Width * .08, Math.Min(r.X, page.PixelWidth - r.X - r.Width));
            var dy = Math.Min(r.Height * .08, Math.Min(r.Y, page.PixelHeight - r.Y - r.Height));
            output.Add(new
            {
                truth = row[2].Replace('|', '\n'),
                iou,
                index = Array.FindIndex(regions, a => a.Id == hit?.Id),
                C = Measure("C", reference),
                A = Measure("A", r),
                F = Measure("F", r with { X = r.X - dx, Y = r.Y - dy, Width = r.Width + 2 * dx, Height = r.Height + 2 * dy })
            });
        }
        File.WriteAllText(dir + "/trial.json", JsonSerializer.Serialize(output));
    }

    record Line(string Text, double X, double Y, double W, double H);
    static double Median(IEnumerable<double> values)
    {
        var a = values.Order().ToArray();
        return a.Length == 0 ? 1 : (a[a.Length / 2] + a[(a.Length - 1) / 2]) / 2;
    }

    // Experimental replay of ppocr_lines and small-line filtering on OneOCR geometry.
    static void Replay(string dir, bool japanese)
    {
        var regions = ReadRegions(dir);
        var output = new List<object>();
        for (int i = 0; i < regions.Length; i++)
        {
            var r = regions[i];
            using var data = JsonDocument.Parse(File.ReadAllBytes($"{dir}/{i}.json"));
            var lines = new List<Line>();
            var conflicts = new List<string>();
            foreach (var entry in data.RootElement.GetProperty("lines").EnumerateArray())
            {
                var b = entry.GetProperty("Bounds");
                double Field(string key) => b.ValueKind == JsonValueKind.Null ? 0 : b.GetProperty(key).GetDouble();
                var line = new Line(entry.GetProperty("Text").GetString()!,
                    Math.Floor(r.X) + Field("Left") - Math.Max(0, 50 - (int)Math.Ceiling(r.X + r.Width) + (int)Math.Floor(r.X)) / 2,
                    Math.Floor(r.Y) + Field("Top") - Math.Max(0, 50 - (int)Math.Ceiling(r.Y + r.Height) + (int)Math.Floor(r.Y)) / 2,
                    Math.Max(1, Field("Width")), Math.Max(1, Field("Height")));
                lines.Add(line);
                double Score(SourceRegion block)
                {
                    double Axis(double p, double size, double start, double span)
                    {
                        var a = start - .08 * span;
                        var z = start + 1.08 * span;
                        return Math.Max(0, Math.Min(p + size, z) - Math.Max(p, a)) / size;
                    }
                    var center = Axis(line.X + line.W / 2, .001, block.X, block.Width) * Axis(line.Y + line.H / 2, .001, block.Y, block.Height);
                    return Axis(line.X, line.W, block.X, block.Width) * Axis(line.Y, line.H, block.Y, block.Height) + (center > 0 ? .15 : 0);
                }
                var best = regions.MaxBy(Score)!;
                if (Score(best) < .35 || Score(best) > Score(r) + .00001) conflicts.Add(line.Text);
            }
            var result = Arrange(lines, japanese, r.Width, r.Height);
            output.Add(new { result.rtl, lines, conflicts, result.ordered, result.small, result.joined, result.filtered });
        }
        File.WriteAllText(dir + "/replay.json", JsonSerializer.Serialize(output));
    }

    record Arrangement(bool rtl, string ordered, string[] small, string joined, string filtered);
    static Arrangement Arrange(List<Line> lines, bool japanese, double width, double height)
    {
        var horizontal = lines.Sum(l => Math.Max(0, l.W / l.H - 1));
        var vertical = lines.Sum(l => Math.Max(0, l.H / l.W - 1));
        bool rtl = vertical > horizontal * 1.15 + .2 || (horizontal <= vertical * 1.15 + .2 && height > width * 1.25);
        var sorted = rtl ? lines.OrderByDescending(l => l.X).ThenBy(l => l.Y) : lines.OrderBy(l => l.Y).ThenBy(l => l.X);
        double Thickness(Line l) => rtl ? l.W : l.H;
        var thickness = Median(lines.Select(Thickness));
        var area = Median(lines.Select(l => l.W * l.H));
        bool Small(Line l) => japanese && Thickness(l) < .7 * thickness && l.W * l.H < .75 * area;
        var kept = sorted.Where(l => !Small(l)).ToList();
        var ordered = string.Join("\n", sorted.Select(l => l.Text));
        return new(rtl, ordered, sorted.Where(Small).Select(l => l.Text).ToArray(),
            string.Join(japanese ? "" : " ", sorted.Select(l => l.Text)),
            kept.Count == 0 ? ordered : string.Join("\n", kept.Select(l => l.Text)));
    }
}

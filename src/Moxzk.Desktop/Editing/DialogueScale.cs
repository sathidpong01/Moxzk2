using System.Collections.Immutable;

namespace Moxzk.Desktop.Editing;

// Both lengths are fractions of the page width, independent of the source resolution.
public sealed record DialogueScale(double Font, double Balloon)
{
    internal bool Valid => Font is >= .012 and <= .05 && Balloon is >= .04 and <= .6;

    internal static bool IsDialogue(TextObject text) => !text.Bold &&
        !(text.Text.TrimEnd() is { Length: <= 12 } s && s.EndsWith('!'));

    internal static double Median(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        return (sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    }

    internal double PageSize(int width, double local)
    {
        var basis = Font * width;
        return Math.Clamp(.8 * basis + .2 * local, .95 * basis, 1.05 * basis);
    }
}

internal readonly record struct DialogueContext(ImmutableArray<PageDocument> Pages, DialogueScale? Saved);

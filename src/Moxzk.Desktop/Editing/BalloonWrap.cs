using System.Globalization;

namespace Moxzk.Desktop.Editing;

// Store display-only UTF-16 positions by value, never inject breaks into the translation.
// Moving or recolouring preserves a plan; changing text or metrics invalidates it.
public sealed record BalloonWrap(string Stamp, string Positions)
{
    private static string Signature(TextObject t) => PageTranslation.Hash(new
    {
        t.Text, t.Width, t.FontFamily, t.FontSize, t.Bold, t.Italic, t.Alignment, t.LineSpacing
    });

    internal static BalloonWrap Create(TextObject text, int[] indices) =>
        new(Signature(text), string.Join(',', indices.Select(i => i.ToString(CultureInfo.InvariantCulture))));

    internal bool Valid()
    {
        if (Stamp is not { Length: 64 } || !Stamp.All(Uri.IsHexDigit) || Positions is not { Length: > 0 and <= 128 }) return false;
        int previous = 0;
        foreach (var field in Positions.Split(','))
        {
            if (!int.TryParse(field, NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n <= previous || n >= 512)
                return false;
            previous = n;
        }
        return true;
    }

    internal bool Matches(TextObject text) => text.Text.Length <= 512 && Valid() && Stamp == Signature(text);
    internal int[] Indices() => Positions.Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray();
}

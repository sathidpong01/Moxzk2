using System.Collections.Immutable;

namespace Moxzk.Desktop.Editing;

public sealed record TypographyChange(string? FontFamily = null, double? FontSize = null,
    double? LineSpacing = null, bool? Bold = null, bool? Italic = null, bool? Underline = null,
    ParagraphAlignment? Alignment = null, uint? Color = null, double? OutlineWidth = null, uint? OutlineColor = null)
{
    public TextObject Apply(TextObject text) => text with
    {
        FontFamily = FontFamily ?? text.FontFamily, FontSize = FontSize ?? text.FontSize,
        LineSpacing = LineSpacing ?? text.LineSpacing, Bold = Bold ?? text.Bold,
        Italic = Italic ?? text.Italic, Underline = Underline ?? text.Underline,
        Alignment = Alignment ?? text.Alignment, Color = Color ?? text.Color,
        OutlineWidth = OutlineWidth ?? text.OutlineWidth, OutlineColor = OutlineColor ?? text.OutlineColor
    };
}

public sealed partial class EditorDocument
{
    public int UpdateTypography(TypographyChange change)
    {
        if (SelectedPage is not { } page || SelectedTextId is null) return 0;
        var changed = 0;
        var texts = page.Texts.Select(text =>
        {
            if (text.Id != SelectedTextId && !_additionalTextIds.Contains(text.Id)) return text;
            var next = change.Apply(text);
            if (next == text) return text;
            ValidateText(page, next);
            changed++;
            return next;
        }).ToImmutableArray();
        if (changed > 0) ReplacePage(page with { Texts = texts });
        return changed;
    }
}

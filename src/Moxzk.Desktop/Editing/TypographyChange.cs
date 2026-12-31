using System.Collections.Immutable;

namespace Moxzk.Desktop.Editing;

public sealed record TypographyChange(string? FontFamily = null, double? FontSize = null,
    double? LineSpacing = null, bool? Bold = null, bool? Italic = null, bool? Underline = null,
    ParagraphAlignment? Alignment = null, uint? Color = null, double? OutlineWidth = null, uint? OutlineColor = null,
    bool PreserveColorAlpha = false)
{
    internal static TypographyChange From(TextObject text) => new(text.FontFamily, text.FontSize, text.LineSpacing,
        text.Bold, text.Italic, text.Underline, text.Alignment, text.Color, text.OutlineWidth, text.OutlineColor);

    internal static uint WithRgb(uint original, uint rgb) => (original & 0xFF000000) | (rgb & 0xFFFFFF);

    private uint ResolveColor(uint original, uint? color) =>
        color is not { } value ? original : PreserveColorAlpha ? WithRgb(original, value) : value;

    public TextObject Apply(TextObject text) => text with
    {
        FontFamily = FontFamily ?? text.FontFamily, FontSize = FontSize ?? text.FontSize,
        LineSpacing = LineSpacing ?? text.LineSpacing, Bold = Bold ?? text.Bold,
        Italic = Italic ?? text.Italic, Underline = Underline ?? text.Underline,
        Alignment = Alignment ?? text.Alignment, Color = ResolveColor(text.Color, Color),
        OutlineWidth = OutlineWidth ?? text.OutlineWidth, OutlineColor = ResolveColor(text.OutlineColor, OutlineColor)
    };
}

public sealed partial class EditorDocument
{
    public int UpdateSelectedFontSizes(IReadOnlyDictionary<Guid, double> sizes)
    {
        if (SelectedPage is not { } page) return 0;
        var ids = SelectedTexts.Select(t => t.Id).ToHashSet();
        if (sizes.Keys.Any(id => !ids.Contains(id))) throw new ArgumentException("Font sizes must target selected lettering.", nameof(sizes));
        var changed = 0;
        var texts = page.Texts.Select(text =>
        {
            if (!sizes.TryGetValue(text.Id, out var size) || size == text.FontSize) return text;
            var next = text with { FontSize = size };
            ValidateText(page, next);
            changed++;
            return next;
        }).ToImmutableArray();
        if (changed == 0) return 0;
        EndEdit();
        ReplacePage(page with { Texts = texts }, EditKind.Fit);
        return changed;
    }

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
        if (changed > 0)
        {
            var kind = change switch
            {
                { FontFamily: not null, Color: not null } => EditKind.Typography,
                { Color: not null } => EditKind.TextColor,
                { OutlineColor: not null } => EditKind.OutlineColor,
                { FontSize: not null } => EditKind.FontSize,
                { LineSpacing: not null } => EditKind.LineSpacing,
                { OutlineWidth: not null } => EditKind.OutlineWidth,
                _ => EditKind.Typography
            };
            ReplacePage(page with { Texts = texts }, kind);
        }
        return changed;
    }
}

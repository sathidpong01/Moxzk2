using System.Collections.Immutable;

namespace Moxzk.Desktop.Editing;

public static class LetteringMovement
{
    public static PageDocument Translate(PageDocument page, IReadOnlySet<Guid> ids, double dx, double dy)
    {
        if (!double.IsFinite(dx) || !double.IsFinite(dy)) throw new ArgumentOutOfRangeException(nameof(dx));
        var selected = page.Texts.Where(t => ids.Contains(t.Id)).ToArray();
        if (selected.Length == 0) return page;
        // Clamp one shared displacement so frames keep their spacing at the page edge.
        dx = Math.Clamp(dx, -selected.Min(t => t.X), Math.Max(0, page.PixelWidth - selected.Max(t => t.X + t.Width)));
        dy = Math.Clamp(dy, -selected.Min(t => t.Y), Math.Max(0, page.PixelHeight - selected.Max(t => t.Y + t.Height)));
        if (dx == 0 && dy == 0) return page;
        return page with { Texts = page.Texts.Select(t => ids.Contains(t.Id) ? t with { X = t.X + dx, Y = t.Y + dy } : t).ToImmutableArray() };
    }
}

public sealed partial class EditorDocument
{
    public void TranslateSelectedTexts(double dx, double dy)
    {
        if (SelectedRegionId is not null || SelectedPage is not { } page) return;
        var next = LetteringMovement.Translate(page, SelectedTexts.Select(t => t.Id).ToHashSet(), dx, dy);
        if (next == page) return;
        EndEdit();
        ReplacePage(next, EditKind.MoveText);
    }
}

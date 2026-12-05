using System.Collections.Immutable;

namespace Moxzk.Desktop.Editing;

public enum LayerMove { Forward, Backward, Front, Back }

public static class LetteringLayers
{
    public static bool CanMove(PageDocument page, IReadOnlySet<Guid> ids, bool forward)
    {
        IEnumerable<TextObject> texts = forward ? page.Texts : page.Texts.Reverse();
        return texts.SkipWhile(t => !ids.Contains(t.Id)).Any(t => !ids.Contains(t.Id));
    }

    public static PageDocument Arrange(PageDocument page, IReadOnlySet<Guid> ids, LayerMove move)
    {
        var forward = move switch
        {
            LayerMove.Forward or LayerMove.Front => true,
            LayerMove.Backward or LayerMove.Back => false,
            _ => throw new ArgumentOutOfRangeException(nameof(move))
        };
        if (!CanMove(page, ids, forward)) return page;
        var texts = page.Texts.ToArray();
        if (move == LayerMove.Front)
            texts = [.. texts.Where(t => !ids.Contains(t.Id)), .. texts.Where(t => ids.Contains(t.Id))];
        else if (move == LayerMove.Back)
            texts = [.. texts.Where(t => ids.Contains(t.Id)), .. texts.Where(t => !ids.Contains(t.Id))];
        else if (forward)
        {
            for (var i = texts.Length - 2; i >= 0; i--)
                if (ids.Contains(texts[i].Id) && !ids.Contains(texts[i + 1].Id))
                    (texts[i], texts[i + 1]) = (texts[i + 1], texts[i]);
        }
        else
        {
            for (var i = 1; i < texts.Length; i++)
                if (ids.Contains(texts[i].Id) && !ids.Contains(texts[i - 1].Id))
                    (texts[i], texts[i - 1]) = (texts[i - 1], texts[i]);
        }
        return page with { Texts = texts.ToImmutableArray() };
    }
}

public sealed partial class EditorDocument
{
    public void ArrangeSelectedTexts(LayerMove move)
    {
        if (SelectedRegionId is not null || SelectedPage is not { } page) return;
        var next = LetteringLayers.Arrange(page, SelectedTexts.Select(t => t.Id).ToHashSet(), move);
        if (next == page) return;
        EndEdit();
        ReplacePage(next, EditKind.ArrangeText);
    }
}

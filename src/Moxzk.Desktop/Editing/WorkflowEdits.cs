using System.Collections.Immutable;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop.Editing;

public sealed partial class EditorDocument
{
    public void UpdateWorkflow(WorkflowRecipe recipe)
    {
        recipe.Validate(); if (recipe == Workflow) return;
        EndEdit();
        _undo.Push(new(new(EditKind.Workflow), Pages, Pages, SelectedPageId, SelectedTextId, SelectedRegionId, Story, Story,
            _additionalTextIds, true, Workflow, recipe));
        _redo.Clear(); Workflow = recipe; Revision++; Changed?.Invoke();
    }
    public bool TryApplyOcrBatch(IReadOnlyList<(OcrTarget Target, string Text)> results)
    {
        if (results.Count == 0) return true;
        var pageId = results[0].Target.PageId;
        if (results.Any(r => r.Target.PageId != pageId || !IsCurrentOcrTarget(r.Target) || string.IsNullOrWhiteSpace(r.Text) || r.Text.Length > 20000) ||
            results.Select(r => r.Target.RegionId).Distinct().Count() != results.Count) return false;
        EndEdit(); var page = Pages.First(p => p.Id == pageId);
        var values = results.ToDictionary(r => r.Target.RegionId, r => r.Text.Trim());
        var regions = page.Regions.Select(r => values.TryGetValue(r.Id, out var text) ? r with { Source = text } : r).ToImmutableArray();
        if (page.Regions.SequenceEqual(regions)) return true;
        var next = Pages.Replace(page, page with { Regions = regions });
        _undo.Push(new(new(EditKind.Read, pageId), Pages, next, pageId, SelectedTextId, SelectedRegionId, Story, Story));
        _redo.Clear(); Pages = next; Revision++; Changed?.Invoke(); return true;
    }
    public bool TryApplyWorkflowFit(Guid pageId, IReadOnlyList<TextObject> captured, IReadOnlyDictionary<Guid, double> sizes)
    {
        var page = Pages.FirstOrDefault(p => p.Id == pageId);
        if (page is null || captured.Any(t => page.Texts.FirstOrDefault(v => v.Id == t.Id) != t) ||
            sizes.Any(p => !double.IsFinite(p.Value) || p.Value is < 1 or > 999 || !captured.Any(t => t.Id == p.Key))) return false;
        var texts = page.Texts.Select(t => sizes.TryGetValue(t.Id, out var size) ? t with { FontSize = size } : t).ToImmutableArray();
        if (page.Texts.SequenceEqual(texts)) return true;
        EndEdit(); var next = Pages.Replace(page, page with { Texts = texts });
        _undo.Push(new(new(EditKind.Fit, pageId), Pages, next, pageId, SelectedTextId, SelectedRegionId, Story, Story));
        _redo.Clear(); Pages = next; Revision++; Changed?.Invoke(); return true;
    }
}

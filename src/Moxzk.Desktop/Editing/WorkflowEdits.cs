using System.Collections.Immutable;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop.Editing;

public sealed record BalloonPlacement(BalloonBounds Frame, double FontSize, BalloonWrap? Wrap = null, string? WrappedText = null)
{
    public DialogueScale? Dialogue { get; init; }
    internal TextObject Apply(TextObject text) => text with
    {
        X = Frame.X, Y = Frame.Y, Width = Frame.Width, Height = Frame.Height, FontSize = FontSize,
        Text = WrappedText ?? text.Text, Wrap = WrappedText is not null ? null : Wrap
    };

    internal bool Valid(PageDocument page, TextObject text) =>
        FontSize is >= 12 and <= 999 && Frame is not null && Frame.IsInside(page) &&
        page.Regions.Any(r => r.TextId == text.Id && r.Kind == TextRegionKind.Balloon &&
            r.Balloon?.Contains(Frame.X, Frame.Y, Frame.X + Frame.Width, Frame.Y + Frame.Height) == true) &&
        (WrappedText is null || WrappedText.Length is > 0 and <= 512 && Imaging.ThaiLineBreaking.SameWording(WrappedText, text.Text)) &&
        (Wrap is null || Wrap.Matches(Apply(text)));
}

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
    internal void ApplyVisualReview(PageDocument page, ImmutableArray<SourceRegion> regions)
    {
        if (regions.SequenceEqual(page.Regions)) return;
        EndEdit();
        var next = Pages.Replace(page, (page with { Regions = regions }).TrackEdits(page));
        _undo.Push(new(new(EditKind.EditRegion, page.Id), Pages, next, SelectedPageId, SelectedTextId, SelectedRegionId,
            Story, Story, _additionalTextIds));
        if (SelectedPageId == page.Id && SelectedRegionId is { } selected && !regions.Any(r => r.Id == selected))
            SelectedRegionId = null;
        _redo.Clear();
        Pages = next;
        Revision++;
        Changed?.Invoke();
    }

    internal bool TryApplyLetteringAdjustments(PageDocument expectedPage, ImmutableArray<TextObject> updatedTexts)
    {
        if (!Pages.Contains(expectedPage)) return false;
        if (updatedTexts.SequenceEqual(expectedPage.Texts)) return true;
        EndEdit();
        var next = Pages.Replace(expectedPage, (expectedPage with { Texts = updatedTexts }).TrackEdits(expectedPage));
        var changed = updatedTexts.Zip(expectedPage.Texts).Count(pair => pair.First != pair.Second);
        _undo.Push(new(new(EditKind.AssistantLettering, expectedPage.Id, changed), Pages, next, SelectedPageId, SelectedTextId, SelectedRegionId,
            Story, Story, _additionalTextIds));
        _redo.Clear();
        Pages = next;
        Revision++;
        Changed?.Invoke();
        return true;
    }

    public bool TryApplyOcrBatch(IReadOnlyList<(OcrTarget Target, string Text)> results)
    {
        if (results.Count == 0) return true;
        var pageId = results[0].Target.PageId;
        if (results.Any(r => r.Target.PageId != pageId || !IsCurrentOcrTarget(r.Target) || string.IsNullOrWhiteSpace(r.Text) || r.Text.Length > 20000) ||
            results.Select(r => r.Target.RegionId).Distinct().Count() != results.Count) return false;
        EndEdit(); var page = Pages.First(p => p.Id == pageId);
        var values = results.ToDictionary(r => r.Target.RegionId, r => r.Text.Trim());
        var updated = page.AcceptReadings(values);
        if (updated == page) return true;
        var next = Pages.Replace(page, updated);
        _undo.Push(new(new(EditKind.Read, pageId), Pages, next, pageId, SelectedTextId, SelectedRegionId, Story, Story));
        _redo.Clear(); Pages = next; Revision++; Changed?.Invoke(); return true;
    }
    public bool TryApplyWorkflowFit(Guid pageId, IReadOnlyList<TextObject> captured, IReadOnlyDictionary<Guid, double> sizes,
        IReadOnlyDictionary<Guid, int>? shifts = null, IReadOnlyDictionary<Guid, BalloonPlacement>? layouts = null)
    {
        var page = Pages.FirstOrDefault(p => p.Id == pageId);
        if (page is null || captured.Any(t => page.Texts.FirstOrDefault(v => v.Id == t.Id) != t) ||
            sizes.Any(p => !double.IsFinite(p.Value) || p.Value is < 1 or > 999 || !captured.Any(t => t.Id == p.Key))) return false;
        if (shifts != null && shifts.Any(pair => !captured.Any(t => t.Id == pair.Key &&
            t.Y + pair.Value >= 0 && t.Height > pair.Value))) return false;
        if (layouts != null && layouts.Any(pair => sizes.ContainsKey(pair.Key) || shifts?.ContainsKey(pair.Key) == true ||
            !captured.Any(t => t.Id == pair.Key && pair.Value.Valid(page, t)))) return false;
        var texts = page.Texts.Select(t =>
        {
            if (layouts?.TryGetValue(t.Id, out var layout) == true) return layout.Apply(t);
            var fitted = false;
            if (sizes.TryGetValue(t.Id, out var size)) { t = t with { FontSize = size }; fitted = true; }
            if (shifts != null && shifts.TryGetValue(t.Id, out var dy)) { t = t with { Y = t.Y + dy, Height = t.Height - dy }; fitted = true; }
            if (fitted && !t.Text.Contains('\n') &&
                page.Regions.FirstOrDefault(r => r.TextId == t.Id)?.Kind != TextRegionKind.BackgroundText)
                t = Imaging.ThaiLineBreaking.Materialize(t);
            return t;
        }).ToImmutableArray();
        if (page.Texts.SequenceEqual(texts)) return true;
        var regions = page.Regions;
        if (regions.Any(r => r.Speech is not null))
        {
            var oldById = page.Texts.ToDictionary(t => t.Id);
            var newById = texts.ToDictionary(t => t.Id);
            for (var i = 0; i < regions.Length; i++)
            {
                var r = regions[i];
                if (r.Speech is null || r.TextId is not { } tid || !oldById.TryGetValue(tid, out var oldText)) continue;
                var newText = newById[tid];
                if (oldText.Text != newText.Text && r.Speech.Current(r, oldText) is { } cue)
                    regions = regions.SetItem(i, r with { Speech = SpeechAnnotation.Bind(cue, r, newText) });
            }
        }
        EndEdit();
        var fitted = (page with { Texts = texts, Regions = regions }).RecordFit(texts.Where((t, index) => t != page.Texts[index]), false);
        var next = Pages.Replace(page, fitted);
        var install = Dialogue is null ? layouts?.Values.Select(v => v.Dialogue).FirstOrDefault(d => d is { Valid: true }) : null;
        _undo.Push(new(new(EditKind.Fit, pageId), Pages, next, pageId, SelectedTextId, SelectedRegionId, Story, Story,
            pageId == SelectedPageId ? _additionalTextIds : [], InstalledDialogue: install));
        Dialogue ??= install;
        _redo.Clear(); Pages = next; Revision++; Changed?.Invoke(); return true;
    }
}

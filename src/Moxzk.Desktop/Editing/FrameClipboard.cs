using System.Collections.Immutable;

namespace Moxzk.Desktop.Editing;

public sealed partial class EditorDocument
{
    private sealed record FrameCopy(Guid PageId, TextObject[] Texts, SourceRegion[] Regions, ImmutableDictionary<Guid, string> Bases);
    private FrameCopy? _frames;
    private TypographyChange? _style;
    private ImmutableHashSet<Guid> _regionGroup = [];
    internal bool HasRegionGroup => !_regionGroup.IsEmpty;
    internal bool IsRegionSelected(Guid id) => SelectedRegionId == id || _regionGroup.Contains(id);
    internal IEnumerable<SourceRegion> SelectedRegions => SelectedPage?.Regions.Where(r => IsRegionSelected(r.Id)) ?? [];

    internal void SelectRegions(IEnumerable<Guid> ids)
    {
        var requested = ids.ToHashSet();
        var valid = SelectedPage?.Regions.Where(r => requested.Contains(r.Id)).Select(r => r.Id).ToImmutableHashSet() ?? [];
        if (valid.Count == 0) { SelectText(null); return; }
        if (valid.Count == 1) { SelectRegion(valid.Single()); return; }
        if (valid.SetEquals(_regionGroup)) return;
        EndEdit();
        SelectedTextId = SelectedRegionId = null;
        _additionalTextIds = [];
        _regionGroup = valid;
        Changed?.Invoke();
    }

    private FrameCopy? CaptureFrames()
    {
        if (SelectedPage is not { } page) return null;
        if (SelectedRegionId != null || HasRegionGroup)
            return new(page.Id, [], SelectedRegions.ToArray(), ImmutableDictionary<Guid, string>.Empty);

        // A linked text stores its source on its region. Copies are standalone.
        var sources = TranslationBasis.Sources(page);
        var texts = SelectedTexts.Select(t => sources.TryGetValue(t.Id, out var source) ? t with { Source = source } : t).ToArray();
        return texts.Length == 0 ? null : new(page.Id, texts, [], page.TranslationSources);
    }

    internal void CopyFrames(bool cut)
    {
        if (CaptureFrames() is not { } frames) return;
        _frames = frames;
        if (cut) DeleteSelection();
    }

    internal bool PasteFrames(bool duplicate)
    {
        var frames = duplicate ? CaptureFrames() : _frames;
        if (frames is null || SelectedPage is not { } page) return false;
        var offset = frames.PageId == page.Id ? 12 : 0;
        double X(double x, double width) => Math.Clamp(x + offset, 0, Math.Max(0, page.PixelWidth - width));
        double Y(double y, double height) => Math.Clamp(y + offset, 0, Math.Max(0, page.PixelHeight - height));

        if (frames.Regions.Length > 0)
        {
            if (!CanAddRegions(page, frames.Regions.Length)) return false;
            // Detection coordinates and linked lettering belong to the original artwork.
            var regions = frames.Regions.Select(r => r with
            {
                Id = Guid.NewGuid(), X = X(r.X, r.Width), Y = Y(r.Y, r.Height),
                Width = Math.Min(r.Width, page.PixelWidth), Height = Math.Min(r.Height, page.PixelHeight),
                TextId = null, Balloon = null, TextShape = null, LineAngle = null
            }).ToArray();
            EndEdit();
            SelectedTextId = null;
            SelectedRegionId = regions.Length == 1 ? regions[0].Id : null;
            _regionGroup = regions.Length > 1 ? regions.Select(r => r.Id).ToImmutableHashSet() : [];
            _additionalTextIds = [];
            ReplacePage(page with { Regions = page.Regions.AddRange(regions) }, EditKind.AddRegion);
            return true;
        }
        if (frames.Texts.Length == 0 || !CanAddTexts(page, frames.Texts.Length)) return false;
        var texts = frames.Texts.Select(t => t with
        {
            Id = Guid.NewGuid(), X = X(t.X, t.Width), Y = Y(t.Y, t.Height),
            Width = Math.Min(t.Width, page.PixelWidth), Height = Math.Min(t.Height, page.PixelHeight)
        }).ToArray();
        EndEdit();
        SelectedTextId = texts[^1].Id;
        SelectedRegionId = null;
        _regionGroup = [];
        _additionalTextIds = texts.SkipLast(1).Select(t => t.Id).ToImmutableHashSet();
        var bases = page.TranslationSources;
        for (var i = 0; i < texts.Length; i++)
            if (frames.Bases.TryGetValue(frames.Texts[i].Id, out var basis))
                bases = bases.Add(texts[i].Id, basis);
        ReplacePage(page with { Texts = page.Texts.AddRange(texts), TranslationSources = bases }, EditKind.AddText);
        return true;
    }

    internal bool HasCopiedStyle => _style is not null;

    internal void CopyStyle()
    {
        if (!HasMultipleTexts && SelectedText is { } text)
            _style = TypographyChange.From(text);
    }

    internal int PasteStyle()
    {
        if (_style is null) return 0;
        EndEdit();
        return UpdateTypography(_style);
    }
}

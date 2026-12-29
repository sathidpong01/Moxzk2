using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop.Editing;

public sealed record CleanProof(string Geometry, ImmutableDictionary<Guid, string> Parts);
public sealed record FitProof(string Content, string Layout, bool Manual);
public sealed record PageEvidence(bool Detected, ImmutableDictionary<Guid, CleanProof> Clean,
    ImmutableDictionary<Guid, FitProof> Fit, ImmutableDictionary<Guid, string> Read)
{
    internal static readonly PageEvidence Empty = new(false, ImmutableDictionary<Guid, CleanProof>.Empty,
        ImmutableDictionary<Guid, FitProof>.Empty, ImmutableDictionary<Guid, string>.Empty);
    internal bool HasData => Detected || !Clean.IsEmpty || !Fit.IsEmpty || !Read.IsEmpty;

    internal bool Valid(PageDocument p)
    {
        static bool Hash(string? s) => s is { Length: 64 } && s.All(char.IsAsciiHexDigitUpper);
        return Clean != null && Fit != null && Read != null && Clean.Count <= 128 && Fit.Count <= 1000 && Read.Count <= 1000 &&
            Clean.All(k => p.Regions.Any(r => r.Id == k.Key) && k.Value != null && Hash(k.Value.Geometry) &&
                k.Value.Parts is { Count: > 0 and <= 128 } && k.Value.Parts.All(t => t.Key != Guid.Empty && Hash(t.Value))) &&
            Fit.All(k => p.Texts.Any(t => t.Id == k.Key) && k.Value != null && Hash(k.Value.Content) && Hash(k.Value.Layout)) &&
            Read.All(k => p.Regions.Any(r => r.Id == k.Key) && Hash(k.Value));
    }
}

internal enum WorkState { Pending, Waiting, Done, Review, Skipped }
internal sealed record FrameWork(Guid Id, WorkState Read, WorkState Translate, WorkState Clean, WorkState Fit)
{
    internal bool Pending => Read == WorkState.Pending || Translate == WorkState.Pending || Clean == WorkState.Pending || Fit == WorkState.Pending;
    internal bool Review => Read == WorkState.Review || Translate == WorkState.Review || Clean == WorkState.Review || Fit == WorkState.Review;
    private static readonly ConditionalWeakTable<CleanPatch, string> Hashes = new();
    internal static string Part(CleanPatch p) => Hashes.GetValue(p, static patch => PageTranslation.Hash(new
    {
        patch.X, patch.Y, patch.Width, patch.Height, Image = Convert.ToHexString(SHA256.HashData(patch.Image.Span))
    }));
    private static readonly ConditionalWeakTable<SourceRegion, string> Geometries = new();
    internal static string Geometry(SourceRegion region) => Geometries.GetValue(region, static r =>
        PageTranslation.Hash(new { r.X, r.Y, r.Width, r.Height, r.TextShape, r.Kind, r.Balloon }));
    // Translation can classify OCR free text without changing its bounds or quadrilateral.
    internal static bool MatchesRead(SourceRegion r, string stamp) =>
        stamp == Geometry(r) ||
        (r.Kind is TextRegionKind.Aside or TextRegionKind.SoundEffect &&
         stamp == Geometry(r with { Kind = TextRegionKind.FreeText }));

    internal static FitProof FitBasis(PageDocument page, TextObject t, bool manual)
    {
        var region = page.Regions.FirstOrDefault(r => r.TextId == t.Id);
        return new(TranslationBasis.Stamp(t.Text), PageTranslation.Hash(new
        {
            Layout = t with { Source = "", Text = "" }, Shape = region == null ? null : Geometry(region),
            page.PixelWidth, page.PixelHeight
        }), manual);
    }

    internal static WorkState CleanState(PageDocument page, SourceRegion r)
    {
        if (page.Evidence.Clean.TryGetValue(r.Id, out var proof))
        {
            if (proof.Geometry != Geometry(r) || !proof.Parts.All(pair =>
                page.Patches.Any(p => p.Id == pair.Key && Part(p) == pair.Value))) return WorkState.Review;
            var owned = page.Patches.Where(p => proof.Parts.ContainsKey(p.Id)).ToImmutableArray();
            return LocalClean.HasMatchingPatch(page with { Patches = owned }, r) ? WorkState.Done : WorkState.Review;
        }
        if (page.Patches.IsEmpty) return WorkState.Pending;
        var known = page.Evidence.Clean.Values.SelectMany(c => c.Parts.Keys).ToHashSet();
        // Unattributed legacy edits, including incomplete tile sets, must not be overwritten.
        if (LocalClean.HasMatchingPatch(page with { Patches = [.. page.Patches.Where(p => !known.Contains(p.Id))] }, r))
            return WorkState.Review;
        var tiles = LocalClean.GetTileBounds(page, r);
        return page.Patches.Any(p => !known.Contains(p.Id) && tiles.Any(t => t.X == p.X && t.Y == p.Y &&
            p.Width == t.Width && p.Height == t.Height)) ? WorkState.Review : WorkState.Pending;
    }

    internal static FrameWork Evaluate(PageDocument page, SourceRegion? r, TextObject? t, WorkflowRecipe recipe)
    {
        var id = r?.Id ?? t!.Id;
        if (r?.Kind == TextRegionKind.BackgroundText)
            return new(id, WorkState.Skipped, WorkState.Skipped, WorkState.Skipped, WorkState.Skipped);
        var source = r?.Source ?? t!.Source;
        bool blank = string.IsNullOrWhiteSpace(source);
        bool translated = !string.IsNullOrWhiteSpace(t?.Text);
        bool moved = r != null && page.Evidence.Read.TryGetValue(r.Id, out var geometry) && !MatchesRead(r, geometry);
        bool stale = translated && (TranslationBasis.Changed(page, t!, source) || moved);
        var read = recipe.Read == StepPolicy.Skip || r == null ? WorkState.Skipped :
            moved || blank && translated ? WorkState.Review : blank ? WorkState.Pending : WorkState.Done;
        var translate = recipe.Translate == StepPolicy.Skip ? WorkState.Skipped : stale || moved ? WorkState.Review :
            translated ? WorkState.Done : blank ? WorkState.Waiting : WorkState.Pending;
        var clean = recipe.Clean == StepPolicy.Skip || r == null ? WorkState.Skipped :
            !translated || blank || stale ? WorkState.Waiting : CleanState(page, r);
        var fit = recipe.Fit == StepPolicy.Skip ? WorkState.Skipped :
            !translated || stale ? WorkState.Waiting : FitState(page, t!);
        return new(id, read, translate, clean, fit);
    }

    internal static bool NeedsRead(PageDocument page, SourceRegion r) =>
        r.Kind != TextRegionKind.BackgroundText && string.IsNullOrWhiteSpace(r.Source) &&
        !page.Texts.Any(t => t.Id == r.TextId && !string.IsNullOrWhiteSpace(t.Text));

    internal static bool CanFit(PageDocument page, TextObject t)
    {
        var r = page.Regions.FirstOrDefault(r => r.TextId == t.Id);
        return !string.IsNullOrWhiteSpace(t.Text) && r?.Kind != TextRegionKind.BackgroundText &&
            !TranslationBasis.Changed(page, t, r?.Source ?? t.Source) &&
            (r == null || !page.Evidence.Read.TryGetValue(r.Id, out var geometry) || MatchesRead(r, geometry)) &&
            (!page.Evidence.Fit.TryGetValue(t.Id, out var fit) ||
                !fit.Manual && fit.Content != TranslationBasis.Stamp(t.Text) && fit.Layout == FitBasis(page, t, false).Layout);
    }

    internal static WorkState FitState(PageDocument page, TextObject t)
    {
        if (t.Angle.GetValueOrDefault() != 0 && TextFitting.Overflows(page, t)) return WorkState.Review;
        if (page.Evidence.Fit.TryGetValue(t.Id, out var proof))
        {
            var current = FitBasis(page, t, proof.Manual);
            if (current == proof) return TextFitting.Overflows(page, t) ? WorkState.Review : WorkState.Done;
            if (proof.Layout != current.Layout || proof.Manual) return WorkState.Review;
        }
        if (TextFitting.FontSizeToFit(t) is not { } size) return WorkState.Review;
        return size < t.FontSize ? WorkState.Pending : WorkState.Done;
    }

    private static readonly ConditionalWeakTable<PageDocument, Dictionary<WorkflowRecipe, FrameWork[]>> Plans = new();
    internal static FrameWork[] ForPage(PageDocument page, WorkflowRecipe recipe)
    {
        var cache = Plans.GetOrCreateValue(page);
        lock (cache)
        {
            if (cache.TryGetValue(recipe, out var plan)) return plan;
            var linked = page.Regions.Where(r => r.TextId.HasValue).Select(r => r.TextId!.Value).ToHashSet();
            var texts = page.Texts.ToDictionary(t => t.Id);
            if (cache.Count >= 8) cache.Clear();
            return cache[recipe] = [.. page.Regions.Select(r => Evaluate(page, r,
                r.TextId is { } id ? texts.GetValueOrDefault(id) : null, recipe)),
                .. page.Texts.Where(t => !linked.Contains(t.Id)).Select(t => Evaluate(page, null, t, recipe))];
        }
    }
}

internal static class FitEvidence
{
    internal static PageDocument RecordFit(this PageDocument page, IEnumerable<TextObject> targets, bool manual)
    {
        var fit = page.Evidence.Fit;
        foreach (var t in targets.Where(t => !string.IsNullOrEmpty(t.Source) || page.Regions.Any(r => r.TextId == t.Id))) fit = fit.SetItem(t.Id, FrameWork.FitBasis(page, t, manual));
        return page with { Evidence = page.Evidence with { Fit = fit } };
    }
}

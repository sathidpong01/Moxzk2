using System.Collections.Immutable;

namespace Moxzk.Desktop.Editing;

public enum SearchField { Source, Lettering, Both }
public sealed record TextMatch(Guid PageId, Guid ObjectId, bool IsRegion, string Label, string Preview, int Occurrences)
{
    public SearchField Field { get; init; } = IsRegion ? SearchField.Source : SearchField.Lettering;
    public int FirstOffset { get; init; }
    public int PreviewOffset { get; init; }
    public int PreviewLength { get; init; }
    public string PreviewBefore => Preview[..PreviewOffset];
    public string PreviewHit => Preview.Substring(PreviewOffset, PreviewLength);
    public string PreviewAfter => Preview[(PreviewOffset + PreviewLength)..];
}
public sealed record TextSearchResults(ImmutableArray<TextMatch> Matches, int Frames, long Occurrences);
public sealed record TextReplacement(ProjectSnapshot Before, ImmutableArray<PageDocument> Pages, int Frames, long Occurrences);

public static class TextSearch
{
    public const int DisplayLimit = 500;

    public static TextSearchResults Find(ProjectSnapshot snapshot, string query, SearchField field, bool matchCase, CancellationToken token = default, Guid? pageId = null)
    {
        var matches = ImmutableArray.CreateBuilder<TextMatch>();
        var frames = 0; long occurrences = 0;
        if (query.Length == 0) return new([], 0, 0);
        for (var p = 0; p < snapshot.Pages.Length; p++)
        {
            var page = snapshot.Pages[p];
            if (pageId != null && page.Id != pageId) continue;
            foreach (var (id, region, index, value, actualField) in Fields(page, field))
            {
                token.ThrowIfCancellationRequested();
                var count = Count(value, query, matchCase, token);
                if (count == 0) continue;
                frames++; occurrences += count;
                if (matches.Count >= DisplayLimit) continue;
                var offset = value.IndexOf(query, Comparison(matchCase));
                var start = Math.Max(0, offset - 30);
                var preview = value.Substring(start, Math.Min(160, value.Length - start)).Replace('\n', ' ').Replace('\r', ' ');
                matches.Add(new(page.Id, id, region,
                    $"หน้า {p + 1} · {page.Name} · {(actualField == SearchField.Source ? "ต้นฉบับ" : "ข้อความ")} {index + 1} · {count} จุด", preview, count)
                {
                    Field = actualField, FirstOffset = offset, PreviewOffset = offset - start,
                    PreviewLength = Math.Min(query.Length, preview.Length - (offset - start))
                });
            }
        }
        return new(matches.ToImmutable(), frames, occurrences);
    }

    public static TextReplacement PrepareReplacement(ProjectSnapshot snapshot, string query, string replacement,
        SearchField field, bool matchCase, TextMatch? only = null, CancellationToken token = default, int? singleOffset = null, Guid? pageId = null)
    {
        if (query.Length == 0) return new(snapshot, snapshot.Pages, 0, 0);
        var pages = snapshot.Pages.ToBuilder();
        var frames = 0; long occurrences = 0, changedCharacters = 0;
        for (var p = 0; p < pages.Count; p++)
        {
            var page = pages[p];
            if (pageId != null && page.Id != pageId) continue;
            if (only is not null && only.PageId != page.Id) continue;
            ImmutableArray<TextObject>.Builder? texts = null;
            ImmutableArray<SourceRegion>.Builder? regions = null;
            foreach (var (id, region, index, value, actualField) in Fields(page, field))
            {
                token.ThrowIfCancellationRequested();
                if (only is not null && (only.ObjectId != id || only.IsRegion != region || field == SearchField.Both && only.Field != actualField)) continue;
                var count = singleOffset is { } offset
                    ? offset >= 0 && offset <= value.Length - query.Length && value.AsSpan(offset, query.Length).Equals(query, Comparison(matchCase)) ? 1 : 0
                    : Count(value, query, matchCase, token);
                if (count == 0) continue;
                var length = value.Length + (long)count * (replacement.Length - query.Length);
                if (length > 1_000_000 || (changedCharacters += length) > 16_000_000)
                    throw new InvalidOperationException("ผลแทนที่ใหญ่เกินขีดจำกัด · ลดข้อความแทนที่หรือแทนที่ทีละกรอบ");
                var next = singleOffset is { } position ? value.Remove(position, query.Length).Insert(position, replacement)
                    : value.Replace(query, replacement, Comparison(matchCase));
                if (next == value) continue;
                if (region)
                    (regions ??= page.Regions.ToBuilder())[index] = page.Regions[index] with { Source = next };
                else
                {
                    var item = texts?[index] ?? page.Texts[index];
                    (texts ??= page.Texts.ToBuilder())[index] = actualField == SearchField.Source ? item with { Source = next } : item with { Text = next };
                }
                frames++; occurrences += count;
            }
            if (texts is not null || regions is not null)
                pages[p] = (page with { Texts = texts?.MoveToImmutable() ?? page.Texts, Regions = regions?.MoveToImmutable() ?? page.Regions }).TrackEdits(page);
        }
        return new(snapshot, frames == 0 ? snapshot.Pages : pages.MoveToImmutable(), frames, occurrences);
    }

    internal static StringComparison Comparison(bool matchCase) => matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

    internal static string? MatchValue(PageDocument page, TextMatch match) =>
        Fields(page, match.Field).FirstOrDefault(f => f.Id == match.ObjectId && f.Region == match.IsRegion).Value;

    internal static int NextOffset(PageDocument page, TextMatch match, string query, bool matchCase, int start, bool backwards = false)
    {
        var value = MatchValue(page, match);
        if (value is null || query.Length == 0) return -1;
        var comparison = Comparison(matchCase);
        if (!backwards) return start <= value.Length ? value.IndexOf(query, start, comparison) : -1;
        // Follow the same non-overlapping sequence as Count and Replace, even for "aa" in "aaa".
        var previous = -1;
        for (var offset = match.FirstOffset; offset >= 0 && offset < start; offset = value.IndexOf(query, offset + query.Length, comparison))
            previous = offset;
        return previous;
    }
    private static int Count(string value, string query, bool matchCase, CancellationToken token)
    {
        var count = 0; var offset = 0;
        while ((offset = value.IndexOf(query, offset, Comparison(matchCase))) >= 0)
        { token.ThrowIfCancellationRequested(); count++; offset += query.Length; }
        return count;
    }

    private static IEnumerable<(Guid Id, bool Region, int Index, string Value, SearchField Field)> Fields(PageDocument page, SearchField field)
    {
        HashSet<Guid>? linked = null;
        if (field != SearchField.Lettering)
            for (var i = 0; i < page.Regions.Length; i++)
            {
                var region = page.Regions[i];
                if (region.TextId is { } id) (linked ??= []).Add(id);
                yield return (region.Id, true, i, region.Source, SearchField.Source);
            }
        for (var i = 0; i < page.Texts.Length; i++)
        {
            var text = page.Texts[i];
            if (field != SearchField.Lettering && linked?.Contains(text.Id) != true)
                yield return (text.Id, false, i, text.Source, SearchField.Source);
            if (field != SearchField.Source)
                yield return (text.Id, false, i, text.Text, SearchField.Lettering);
        }
    }
}

public sealed partial class EditorDocument
{
    public bool TryApplyTextReplacement(TextReplacement replacement)
    {
        if (replacement.Before.DocumentId != DocumentId || replacement.Before.Pages != Pages || replacement.Frames == 0) return false;
        EndEdit();
        var targets = Pages.Zip(replacement.Pages).Where(pair => pair.First != pair.Second).Take(2).ToArray();
        Apply(replacement.Pages, new(EditKind.ReplaceText, targets.Length == 1 ? targets[0].First.Id : null, replacement.Frames));
        return true;
    }
}

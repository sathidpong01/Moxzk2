using System.Collections.Immutable;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Persistence;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class EditorPropertyChecks
{
    public static void Run()
    {
        using var bitmap = new SKBitmap(20, 20);
        bitmap.Erase(SKColors.White);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var artwork = png.ToArray();
        PageHistory(artwork);
        SearchReplacement(artwork);
        SaveAs(artwork);
        Console.WriteLine("PASS: generated page-history, scoped replacement and Save As properties.");
    }

    private static PageDocument Page(byte[] artwork, string value = "source")
    {
        var linked = new TextObject(Guid.NewGuid(), 0, 0, 8, 8, Text: value);
        var standalone = new TextObject(Guid.NewGuid(), 10, 10, 8, 8, Source: value, Text: "");
        return new(Guid.NewGuid(), "same.png", artwork, 20, 20, [linked, standalone])
        {
            Regions = [new(Guid.NewGuid(), 0, 0, 8, 8, value, linked.Id)]
        };
    }

    private static void PageHistory(byte[] artwork)
    {
        const int seed = 1792;
        var random = new Random(seed);
        for (var sample = 0; sample < 64; sample++)
        {
            var doc = new EditorDocument();
            var original = Enumerable.Range(0, random.Next(1, 7)).Select(_ => Page(artwork)).ToArray();
            doc.LoadProject([.. original]);
            var order = original.ToList();
            var states = new List<PageDocument[]> { original };
            var step = 0;
            var notifications = 0;
            doc.Changed += () =>
            {
                notifications++;
                Require(doc.Pages.IsEmpty ? doc.SelectedPageId is null : doc.SelectedPage is not null,
                    $"Changed exposed an invalid page selection (seed {seed}, sample {sample}, step {step}).");
                Require((doc.SelectedTextId is null || doc.SelectedText is not null) &&
                    (doc.SelectedRegionId is null || doc.SelectedRegion is not null),
                    $"Changed exposed a stale frame selection (sample {sample}, step {step}).");
            };

            for (; step < 24; step++)
            {
                var index = random.Next(order.Count);
                var action = order.Count == 0 ? 0 : step == 0 ? 2 : random.Next(3);
                var revision = doc.Revision;
                switch (action)
                {
                    case 0:
                        var added = Page(artwork);
                        var insert = random.Next(order.Count + 1);
                        var beforeInsert = notifications;
                        doc.AddPages([added], insert == order.Count ? null : order[insert].Id);
                        order.Insert(insert, added);
                        Require(doc.SelectedPageId == added.Id && doc.SelectedRegionId is null &&
                            doc.SelectedTextId is null && notifications == beforeInsert + 1,
                            $"Insertion did not publish the new page in one change (sample {sample}, step {step}).");
                        break;
                    case 1:
                        var moved = order[index];
                        var destination = random.Next(order.Count);
                        doc.MovePage(moved.Id, destination);
                        order.RemoveAt(index);
                        order.Insert(destination, moved);
                        break;
                    case 2:
                        var removed = order[index];
                        doc.SelectPage(removed.Id);
                        doc.SelectRegion(removed.Regions[0].Id);
                        var changes = notifications;
                        doc.RemovePage(removed.Id);
                        order.RemoveAt(index);
                        var successor = order.Count == 0 ? null : (Guid?)order[Math.Min(index, order.Count - 1)].Id;
                        Require(doc.SelectedPageId == successor && doc.SelectedRegionId is null &&
                            doc.SelectedTextId is null && notifications == changes + 1,
                            $"Removal did not publish the adjacent page in one change (sample {sample}, step {step}).");
                        break;
                }
                var changed = !order.SequenceEqual(states[^1]);
                Require(doc.Pages.SequenceEqual(order) && doc.Revision == revision + (changed ? 1 : 0),
                    $"Edit changed page identity, content or order (sample {sample}, step {step}).");
                if (changed) states.Add([.. order]);
            }
            for (var index = states.Count - 2; index >= 0; index--)
            {
                doc.Undo();
                Require(doc.Pages.SequenceEqual(states[index]), $"Undo did not restore state {sample}/{index}.");
            }
            Require(!doc.CanUndo && !doc.IsDirty, $"Undo did not restore the saved project (sample {sample}).");
            for (var index = 1; index < states.Count; index++)
            {
                doc.Redo();
                Require(doc.Pages.SequenceEqual(states[index]), $"Redo did not restore state {sample}/{index}.");
            }
            Require(!doc.CanRedo, $"Redo retained an extra transition (sample {sample}).");
        }
    }

    private static void SearchReplacement(byte[] artwork)
    {
        string[] values = ["", "aaa", "aAaA", "น้ำ น้ำ", "漫画", "🙂🙂", "a\na", "a$1", "hidden"];
        string[] terms = ["", "a", "A", "aa", "น้ำ", "漫", "🙂", "$1", "absent", " "];
        foreach (var value in values)
        foreach (var query in terms)
        foreach (var replacement in new[] { "", "$1🙂", query })
        foreach (var field in Enum.GetValues<SearchField>())
        foreach (var matchCase in new[] { true, false })
        {
            var first = Page(artwork, value);
            var second = Page(artwork, value + "x" + value);
            var snapshot = new ProjectSnapshot(Guid.NewGuid(), 0, [first, second]);
            var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            foreach (var only in new TextMatch?[] { null, new(second.Id,
                field == SearchField.Source ? second.Regions[0].Id : second.Texts[0].Id, field == SearchField.Source, "", "", 0) })
            foreach (var offset in new int?[] { null, 1 })
            {
                var expectedFrames = 0;
                long expectedOccurrences = 0;
                string Replace(PageDocument page, Guid id, string original)
                {
                    if (query.Length == 0 || only is not null && (page.Id != only.PageId || id != only.ObjectId)) return original;
                    var result = new System.Text.StringBuilder();
                    var count = 0;
                    for (var index = 0; index < original.Length;)
                    {
                        if ((offset is null || offset == index) && original.AsSpan(index).StartsWith(query, comparison))
                        {
                            result.Append(replacement);
                            index += query.Length;
                            count++;
                        }
                        else result.Append(original[index++]);
                    }
                    var next = result.ToString();
                    if (next != original) { expectedFrames++; expectedOccurrences += count; }
                    return next;
                }

                var actual = TextSearch.PrepareReplacement(snapshot, query, replacement, field, matchCase, only, singleOffset: offset);
                foreach (var (before, after) in snapshot.Pages.Zip(actual.Pages))
                {
                    var linked = before.Texts[0];
                    var standalone = before.Texts[1];
                    var region = before.Regions[0];
                    if (field is SearchField.Source or SearchField.Both)
                    {
                        region = region with { Source = Replace(before, region.Id, region.Source) };
                        standalone = standalone with { Source = Replace(before, standalone.Id, standalone.Source) };
                    }
                    if (field is SearchField.Lettering or SearchField.Both)
                        linked = linked with { Text = Replace(before, linked.Id, linked.Text) };
                    var recordSource = region.Source != before.Regions[0].Source && !string.IsNullOrWhiteSpace(linked.Text) ||
                        linked.Text != before.Texts[0].Text && !string.IsNullOrWhiteSpace(linked.Text) && !string.IsNullOrWhiteSpace(region.Source);
                    Require(after.TranslationSources.Count == (recordSource ? 1 : 0) &&
                        (!recordSource || after.TranslationSources[linked.Id] == TranslationBasis.Stamp(linked.Text == before.Texts[0].Text ? before.Regions[0].Source : region.Source)) &&
                        (before with { Texts = after.Texts, Regions = after.Regions, TranslationSources = after.TranslationSources, Evidence = after.Evidence }) == after &&
                        after.Texts.SequenceEqual([linked, standalone]) && after.Regions.SequenceEqual([region]),
                        $"Replacement changed an unexpected field (query '{query}', {field}, offset {offset}).");
                }
                Require(actual.Pages.Length == snapshot.Pages.Length && actual.Frames == expectedFrames &&
                    actual.Occurrences == expectedOccurrences && (actual.Pages == snapshot.Pages) == (expectedFrames == 0),
                    $"Replacement counts or no-op identity disagreed (query '{query}', {field}, offset {offset}).");
            }
        }
    }

    private static void SaveAs(byte[] artwork)
    {
        var directory = Directory.CreateTempSubdirectory("moxzk-properties-");
        try
        {
            var originalPath = Path.Combine(directory.FullName, "original.moxzk");
            var copyPath = Path.Combine(directory.FullName, "copy.moxzk");
            var pages = Enumerable.Range(1, 4).Select(index => Page(artwork, $"ต้นฉบับ {index}")).ToImmutableArray();
            var doc = new EditorDocument();
            doc.LoadProject(pages);
            UiPump.Wait(ProjectFile.SaveAsync(originalPath, doc.CaptureSnapshot()));
            var original = File.ReadAllBytes(originalPath);
            for (var destination = 0; destination < pages.Length; destination++)
            {
                doc.MovePage(pages[^1].Id, destination);
                UiPump.Wait(ProjectFile.SaveAsync(copyPath, doc.CaptureSnapshot()));
                var actual = UiPump.Wait(ProjectFile.LoadAsync(copyPath));
                Require(File.ReadAllBytes(originalPath).SequenceEqual(original) && actual.Pages.Length == pages.Length &&
                    actual.Pages.Zip(doc.Pages).All(pair =>
                        (pair.First with { Texts = pair.Second.Texts, Regions = pair.Second.Regions, Artwork = pair.Second.Artwork }) == pair.Second &&
                        pair.First.Texts.SequenceEqual(pair.Second.Texts) && pair.First.Regions.SequenceEqual(pair.Second.Regions) &&
                        pair.First.Artwork.Span.SequenceEqual(pair.Second.Artwork.Span)),
                    $"Save As changed the original or lost identity, order, links or artwork (destination {destination}).");
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void Require(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }
}

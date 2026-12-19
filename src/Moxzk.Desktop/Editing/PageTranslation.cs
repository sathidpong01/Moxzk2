using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Moxzk.Desktop.Editing;

public sealed record DialogueFrame(Guid Id, string Source, string Text, bool Translate, TranslationTarget Target, TextRegionKind Kind = TextRegionKind.Unknown);
public sealed record PageTranslationTarget(Guid DocumentId, Guid PageId, ImmutableArray<DialogueFrame> Frames,
    ImmutableArray<Guid> Predecessors, string SourceStamp);
public sealed record TranslationReference(StoryContext Owner, string Summary, ImmutableArray<MemoryTerm> Terms,
    string PrefixStamp, string OwnerStamp)
{
    public string NeighboringDialogue { get; init; } = "";
}
public sealed record MemoryUpdate(string Summary, ImmutableArray<MemoryTerm> Terms);
public sealed record TranslatedFrame(Guid Id, string Text, TextRegionKind? Kind = null);
public sealed record PageTranslationReply(ImmutableArray<TranslatedFrame> Translations, MemoryUpdate? Memory, string Warning = "");
public sealed record LetteringAppearance(uint Color, bool Bold, double OutlineWidth, uint OutlineColor)
{
    internal TextObject Apply(TextObject text) => text with { Color = Color, Bold = Bold, OutlineWidth = OutlineWidth, OutlineColor = OutlineColor };
}
public sealed record PreparedTranslation(TranslationTarget Target, string Text, double? InitialFontSize,
    LetteringAppearance? Appearance = null, TextRegionKind? Kind = null, bool PreserveArtwork = false);

public static class PageTranslation
{
    public const int ChunkFrames = 64, ChunkCharacters = 20_000, PageOutputCharacters = 200_000;
    public const int MemoryCharacters = 6000;
    public const int NeighboringPageLimit = 2;
    public const int NeighboringDialogueCharacters = 2000;

    public static string Summaries(IEnumerable<string> entries, int maximum = MemoryCharacters)
    {
        var kept = new Queue<string>(); var length = 0;
        foreach (var entry in entries.Where(s => !string.IsNullOrWhiteSpace(s)))
        {
            if (entry.Length > maximum) continue;
            while (kept.Count > 0 && length + entry.Length + 2 > maximum) length -= kept.Dequeue().Length + 2;
            kept.Enqueue(entry); length += entry.Length + 2;
        }
        return string.Join("\n\n", kept);
    }

    public static ImmutableArray<DialogueFrame> Frames(Guid documentId, PageDocument page, Guid? selected = null, bool replaceExisting = false) =>
        [.. page.Regions.Where(r => !string.IsNullOrWhiteSpace(r.Source)).Select(r =>
        {
            var text = page.Texts.FirstOrDefault(t => t.Id == r.TextId);
            var target = new TranslationTarget(documentId, page.Id, text?.Id, r.Source, text?.Text ?? "", r.Id);
            return new DialogueFrame(r.Id, r.Source, target.Text,
                selected == r.Id || selected is null && (r.Kind != TextRegionKind.BackgroundText || text is not null) &&
                (replaceExisting || string.IsNullOrWhiteSpace(target.Text)), target, r.Kind);
        }).Concat(page.Texts.Where(t => !page.Regions.Any(r => r.TextId == t.Id) && !string.IsNullOrWhiteSpace(t.Source))
            .OrderBy(t => t.Y).ThenBy(t => t.X).ThenBy(t => t.Id).Select(t =>
                new DialogueFrame(t.Id, t.Source, t.Text, selected == t.Id || selected is null && (replaceExisting || string.IsNullOrWhiteSpace(t.Text)),
                    new(documentId, page.Id, t.Id, t.Source, t.Text))))];

    public static PageTranslationTarget Capture(Guid documentId, ImmutableArray<PageDocument> pages, Guid pageId, Guid? selected = null, bool replaceExisting = false)
    {
        var page = pages.First(p => p.Id == pageId);
        return new(documentId, pageId, Frames(documentId, page, selected, replaceExisting),
            [.. pages.TakeWhile(p => p.Id != pageId).Select(p => p.Id)], SourceStamp(page));
    }

    public static string Hash<T>(T value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    public static string SourceStamp(PageDocument page) => Hash(new
    {
        regions = page.Regions.Where(r => !string.IsNullOrWhiteSpace(r.Source)).Select(r => new { r.Id, r.Source, r.TextId, text = page.Texts.FirstOrDefault(t => t.Id == r.TextId)?.Text ?? "" }).ToArray(),
        standalone = page.Texts.Where(t => !page.Regions.Any(r => r.TextId == t.Id) && !string.IsNullOrWhiteSpace(t.Source)).OrderBy(t => t.Id).Select(t => new { t.Id, t.Source, t.Text }).ToArray()
    });

    public static TranslationReference Reference(ImmutableArray<PageDocument> pages, StoryContext owner, Guid pageId, string language)
    {
        var ownerStamp = Hash(new { owner.Notes, owner.Glossary, language });
        var stamp = ownerStamp;
        var summaries = new List<string>();
        var referencePages = new List<PageDocument>();
        var terms = new Dictionary<string, MemoryTerm>(StringComparer.OrdinalIgnoreCase);
        if (owner.Accumulate)
            foreach (var page in pages.TakeWhile(p => p.Id != pageId))
            {
                referencePages.Add(page);
                var sourceStamp = SourceStamp(page);
                var memory = owner.Memories.FirstOrDefault(m => m.PageId == page.Id && m.SourceStamp == sourceStamp && m.PrefixStamp == stamp && m.OwnerStamp == ownerStamp);
                if (memory is not null)
                {
                    if (memory.Summary.Length > 0) summaries.Add($"หน้า {pages.IndexOf(page) + 1} · {page.Name}\n{memory.Summary}");
                    foreach (var term in memory.Terms) terms.TryAdd(term.Source, term);
                }
                stamp = Hash(new { previous = stamp, page.Id, sourceStamp, memory });
            }
        var sources = pages.First(p => p.Id == pageId);
        var dialogue = Frames(Guid.Empty, sources);
        var nearbyPages = new List<string>();
        var neighborStart = Math.Max(0, referencePages.Count - NeighboringPageLimit);
        for (var i = neighborStart; i < referencePages.Count; i++)
        {
            var gap = referencePages[i];
            var nearby = new List<string>();
            var label = $"หน้า {pages.IndexOf(gap) + 1} · {gap.Name}";
            var length = label.Length;
            foreach (var frame in Frames(Guid.Empty, gap).Reverse())
            {
                var text = frame.Source + (frame.Text.Length == 0 ? "" : " → " + frame.Text);
                var addition = 1 + text.Length;
                if (length + addition > NeighboringDialogueCharacters)
                {
                    if (nearby.Count == 0 && NeighboringDialogueCharacters - length - 1 > 16)
                    {
                        var allowance = NeighboringDialogueCharacters - length - 2;
                        nearby.Add(text[..allowance] + "…");
                    }
                    break;
                }
                nearby.Add(text); length += addition;
            }
            nearby.Reverse();
            if (nearby.Count > 0) nearbyPages.Add(label + "\n" + string.Join('\n', nearby));
        }
        return new(owner with { Memories = [] }, Summaries(summaries),
            [.. terms.Values.Where(t => dialogue.Any(f => f.Source.Contains(t.Source, StringComparison.OrdinalIgnoreCase))).Take(32)], stamp, ownerStamp)
            { NeighboringDialogue = Summaries(nearbyPages, NeighboringDialogueCharacters) };
    }

    public static ImmutableArray<ImmutableArray<DialogueFrame>> Chunks(ImmutableArray<DialogueFrame> frames)
    {
        var chunks = ImmutableArray.CreateBuilder<ImmutableArray<DialogueFrame>>();
        var current = ImmutableArray.CreateBuilder<DialogueFrame>(); var size = 0;
        foreach (var frame in frames)
        {
            var length = frame.Source.Length + frame.Text.Length;
            if (length > ChunkCharacters) throw new InvalidDataException("กรอบหนึ่งยาวเกิน 20,000 ตัวอักษร · ย่อหรือแยกข้อความก่อนแปล");
            if (current.Count == ChunkFrames || size + length > ChunkCharacters)
            { if (current.Any(f => f.Translate)) chunks.Add(current.ToImmutable()); current.Clear(); size = 0; }
            current.Add(frame); size += length;
        }
        if (current.Any(f => f.Translate)) chunks.Add(current.ToImmutable());
        return [.. chunks.Select(chunk =>
        {
            var result = chunk; var used = chunk.Sum(f => f.Source.Length + f.Text.Length);
            var first = frames.IndexOf(chunk[0]); var last = frames.IndexOf(chunk[^1]);
            foreach (var index in new[] { first - 1, last + 1 })
            {
                if (index < 0 || index >= frames.Length || result.Length == ChunkFrames) continue;
                var neighbor = frames[index]; var length = neighbor.Source.Length + neighbor.Text.Length;
                if (used + length > ChunkCharacters) continue;
                result = index < first ? result.Insert(0, neighbor with { Translate = false }) : result.Add(neighbor with { Translate = false });
                used += length;
            }
            return result;
        })];
    }
}

public sealed partial class EditorDocument
{
    public bool IsCurrentPageTranslation(PageTranslationTarget target, bool accumulate) =>
        target.DocumentId == DocumentId && Pages.FirstOrDefault(p => p.Id == target.PageId) is { } page &&
        PageTranslation.SourceStamp(page) == target.SourceStamp && (!accumulate ||
            Pages.TakeWhile(p => p.Id != page.Id).Select(p => p.Id).SequenceEqual(target.Predecessors));

    public bool TryApplyPageTranslation(PageTranslationTarget target, IReadOnlyList<PreparedTranslation> outputs,
        TranslationReference reference, string language, MemoryUpdate? memory, bool collectMemory, string fontFamily = TextObject.DefaultFontFamily)
    {
        if (!TextObject.IsValidFontFamily(fontFamily) || Story.Accumulate != reference.Owner.Accumulate || !IsCurrentPageTranslation(target, reference.Owner.Accumulate) ||
            reference.Owner.Accumulate && PageTranslation.Reference(Pages, reference.Owner with { Memories = Story.Memories }, target.PageId, language).PrefixStamp != reference.PrefixStamp)
            return false;
        var expected = target.Frames.Where(f => f.Translate).Select(f => f.Id).ToHashSet();
        if (expected.Count == 0 || outputs.Count != expected.Count || outputs.Any(o => !IsCurrentTranslationTarget(o.Target) ||
            !expected.Remove(o.Target.RegionId ?? o.Target.TextId ?? Guid.Empty) || string.IsNullOrWhiteSpace(o.Text) || o.Text.Length > 40_000 ||
            o.PreserveArtwork && (o.Target.TextId is not null || o.Target.RegionId is null || o.Kind != TextRegionKind.BackgroundText) ||
            o.InitialFontSize is { } size && (!double.IsFinite(size) || size is < 1 or > 999)) || expected.Count != 0 || outputs.Sum(o => (long)o.Text.Length) > PageTranslation.PageOutputCharacters)
            return false;
        EndEdit();
        var page = Pages.First(p => p.Id == target.PageId); var updated = page;
        Guid? createdSelection = null;
        foreach (var output in outputs)
        {
            var text = updated.Texts.FirstOrDefault(t => t.Id == output.Target.TextId);
            if (text is not null) updated = updated with { Texts = updated.Texts.Replace(text, text with { Text = output.Text }) };
            else
            {
                var region = updated.Regions.First(r => r.Id == output.Target.RegionId);
                if (output.PreserveArtwork)
                {
                    updated = updated with { Regions = updated.Regions.Replace(region, region with { Kind = TextRegionKind.BackgroundText }) };
                    continue;
                }
                var created = new TextObject(Guid.NewGuid(), region.X, region.Y, region.Width, region.Height, Text: output.Text,
                    FontFamily: fontFamily, FontSize: output.InitialFontSize ?? TextObject.InitialFontSize(page.PixelWidth));
                if (output.Appearance is { } appearance) created = appearance.Apply(created);
                var kind = region.Kind.IsOutsideBalloon() && output.Kind is TextRegionKind.Aside or TextRegionKind.SoundEffect ? output.Kind.Value : region.Kind;
                updated = updated with { Texts = updated.Texts.Add(created), Regions = updated.Regions.Replace(region, region with { TextId = created.Id, Kind = kind }) };
                if (SelectedRegionId == region.Id && SelectedPageId == page.Id) createdSelection = created.Id;
            }
        }
        var story = Story;
        if (collectMemory && reference.Owner.Accumulate)
        {
            const string fallbackLabel = "อ้างอิงต้นฉบับ · โมเดลไม่ได้ส่งสรุป\n";
            memory ??= new(fallbackLabel + PageTranslation.Summaries(target.Frames.Select(f => f.Source), 2000 - fallbackLabel.Length), []);
            var record = new PageMemory(page.Id, PageTranslation.SourceStamp(updated), reference.PrefixStamp, reference.OwnerStamp, memory.Summary, memory.Terms);
            story = story with { Memories = [.. story.Memories.Where(m => m.PageId != page.Id), record] };
            story.Validate();
        }
        var next = Pages.Replace(page, updated);
        if (story == Story && SameContent(Pages, next)) return true;
        _undo.Push(new(new(EditKind.Translate, page.Id), Pages, next, page.Id, target.Frames.First(f => f.Translate).Target.TextId,
            target.Frames.First(f => f.Translate).Target.RegionId, Story, story));
        if (createdSelection is not null) SelectedTextId = createdSelection;
        _redo.Clear(); Pages = next; Story = story; Revision++; Changed?.Invoke(); return true;
    }

    public bool TryRemoveSourceRegion(Guid documentId, Guid pageId, Guid regionId, string expectedSource, out string error)
    {
        error = "";
        if (documentId != DocumentId)
        {
            error = "documentId ไม่ตรงกับโปรเจกต์ที่เปิดอยู่";
            return false;
        }

        var page = Pages.FirstOrDefault(p => p.Id == pageId);
        if (page is null)
        {
            error = "ไม่พบหน้าที่ระบุ";
            return false;
        }

        var region = page.Regions.FirstOrDefault(r => r.Id == regionId);
        if (region is null)
        {
            error = "ไม่พบกรอบต้นฉบับ (regionId) ที่ระบุ";
            return false;
        }

        if (!string.Equals(region.Source, expectedSource, StringComparison.Ordinal))
        {
            error = "ต้นฉบับของกรอบนี้เปลี่ยนไปแล้ว (expectedSource ไม่ตรง) · กรุณาอ่านข้อมูลหน้าใหม่";
            return false;
        }

        if (region.TextId is { } textId &&
            page.Texts.FirstOrDefault(t => t.Id == textId) is { } linkedText &&
            !string.IsNullOrWhiteSpace(linkedText.Text))
        {
            error = "กรอบนี้มีคำแปลที่เชื่อมอยู่แล้ว · ไม่สามารถลบกรอบผ่าน MCP ได้เพื่อปกป้องคำแปลเดิม";
            return false;
        }

        EndEdit();
        var updated = page with { Regions = page.Regions.Remove(region) };
        var next = Pages.Replace(page, updated);

        _undo.Push(new(new(EditKind.RemoveRegion, page.Id), Pages, next, SelectedPageId, SelectedTextId, SelectedRegionId,
            Story, Story, _additionalTextIds));
        if (SelectedPageId == page.Id && SelectedRegionId == region.Id)
            SelectedRegionId = null;
        _redo.Clear();
        Pages = next;
        Revision++;
        Changed?.Invoke();
        return true;
    }
}

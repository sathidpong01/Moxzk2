using System.Collections.Immutable;

namespace Moxzk.Desktop.Editing;

public sealed record MemoryTerm(string Source, string Translation);
public sealed record PageMemory(Guid PageId, string SourceStamp, string PrefixStamp, string OwnerStamp,
    string Summary, ImmutableArray<MemoryTerm> Terms);

public sealed record StoryContext(string Notes = "", string Glossary = "")
{
    public bool Accumulate { get; init; } = true;
    public ImmutableArray<PageMemory> Memories { get; init; } = [];
    public const int FieldLimit = 8_000;
    public bool IsEmpty => string.IsNullOrWhiteSpace(Notes) && string.IsNullOrWhiteSpace(Glossary);

    public void Validate()
    {
        if (Notes is null || Glossary is null || Notes.Length > FieldLimit || Glossary.Length > FieldLimit)
            throw new InvalidDataException("บริบทเรื่องและคลังคำศัพท์รองรับช่องละไม่เกิน 8,000 ตัวอักษร");
        if (Memories.IsDefault || Memories.Length > 1000 || Memories.Any(m => m is null || m.PageId == Guid.Empty ||
            !Stamp(m.SourceStamp) || !Stamp(m.PrefixStamp) || !Stamp(m.OwnerStamp) || m.Summary is null || m.Summary.Length > 2000 ||
            m.Terms.IsDefault || m.Terms.Length > 32 || m.Terms.Any(t => !ValidTerm(t)) ||
            m.Terms.Select(t => t.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() != m.Terms.Length) ||
            Memories.Select(m => m.PageId).Distinct().Count() != Memories.Length)
            throw new InvalidDataException("ข้อมูลบริบทสะสมไม่ถูกต้องหรือใหญ่เกินกำหนด");
    }

    public static bool ValidTerm(MemoryTerm? term) => term is not null && !string.IsNullOrWhiteSpace(term.Source) &&
        !string.IsNullOrWhiteSpace(term.Translation) && term.Source.Length <= 128 && term.Translation.Length <= 128;
    private static bool Stamp(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

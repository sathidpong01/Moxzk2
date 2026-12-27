using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Serialization;

namespace Moxzk.Desktop.Editing;

public sealed record MemoryTerm(string Source, string Translation);
public sealed record PageMemory(Guid PageId, string SourceStamp, string PrefixStamp, string OwnerStamp,
    string Summary, ImmutableArray<MemoryTerm> Terms);

public sealed record CharacterProfile(
    string Name,
    ImmutableArray<string> Aliases = default,
    string Gender = "",
    string Personality = "",
    string SpeechStyle = "",
    string SelfPronoun = "",
    string AddressRules = "")
{
    public ImmutableArray<string> Aliases { get; init; } = Aliases.IsDefault ? [] : Aliases;

    public const int NameLimit = 100;
    public const int AliasLimit = 80;
    public const int MaxAliases = 8;
    public const int FieldLimit = 240;

    [JsonIgnore]
    public int CharacterCount =>
        (Name?.Length ?? 0) +
        (Aliases.IsDefault ? 0 : Aliases.Sum(a => a?.Length ?? 0)) +
        (Gender?.Length ?? 0) +
        (Personality?.Length ?? 0) +
        (SpeechStyle?.Length ?? 0) +
        (SelfPronoun?.Length ?? 0) +
        (AddressRules?.Length ?? 0);

    public bool IsValid() =>
        !string.IsNullOrWhiteSpace(Name) && Name.Length <= NameLimit &&
        !Aliases.IsDefault && Aliases.Length <= MaxAliases &&
        Aliases.All(a => !string.IsNullOrWhiteSpace(a) && a.Length <= AliasLimit) &&
        Aliases.Select(a => a.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == Aliases.Length &&
        Gender is { Length: <= FieldLimit } &&
        Personality is { Length: <= FieldLimit } &&
        SpeechStyle is { Length: <= FieldLimit } &&
        SelfPronoun is { Length: <= FieldLimit } &&
        AddressRules is { Length: <= FieldLimit };

    public bool Equals(CharacterProfile? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return string.Equals(Name, other.Name, StringComparison.Ordinal) &&
               string.Equals(Gender, other.Gender, StringComparison.Ordinal) &&
               string.Equals(Personality, other.Personality, StringComparison.Ordinal) &&
               string.Equals(SpeechStyle, other.SpeechStyle, StringComparison.Ordinal) &&
               string.Equals(SelfPronoun, other.SelfPronoun, StringComparison.Ordinal) &&
               string.Equals(AddressRules, other.AddressRules, StringComparison.Ordinal) &&
               Aliases.Length == other.Aliases.Length &&
               Aliases.SequenceEqual(other.Aliases, StringComparer.Ordinal);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Name, StringComparer.Ordinal);
        hash.Add(Gender, StringComparer.Ordinal);
        hash.Add(Personality, StringComparer.Ordinal);
        hash.Add(SpeechStyle, StringComparer.Ordinal);
        hash.Add(SelfPronoun, StringComparer.Ordinal);
        hash.Add(AddressRules, StringComparer.Ordinal);
        foreach (var alias in Aliases) hash.Add(alias, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}

public sealed record StoryBible(
    ImmutableArray<CharacterProfile> Characters = default,
    string SettingAndArcs = "",
    ImmutableArray<MemoryTerm> Glossary = default)
{
    public ImmutableArray<CharacterProfile> Characters { get; init; } = Characters.IsDefault ? [] : Characters;
    public ImmutableArray<MemoryTerm> Glossary { get; init; } = Glossary.IsDefault ? [] : Glossary;

    public const int MaxTotalCharacters = 4_000;
    public const int MaxCharacters = 24;
    public const int MaxSettingAndArcsLength = 1_600;
    public const int MaxGlossaryTerms = 64;

    public static readonly StoryBible Empty = new();

    [JsonIgnore]
    public bool IsEmpty =>
        (Characters.IsDefault || Characters.IsEmpty) &&
        string.IsNullOrWhiteSpace(SettingAndArcs) &&
        (Glossary.IsDefault || Glossary.IsEmpty);

    [JsonIgnore]
    public int TotalLength =>
        (SettingAndArcs?.Length ?? 0) +
        (Characters.IsDefault ? 0 : Characters.Sum(c => c?.CharacterCount ?? 0)) +
        (Glossary.IsDefault ? 0 : Glossary.Sum(t => (t?.Source?.Length ?? 0) + (t?.Translation?.Length ?? 0)));

    public void Validate()
    {
        if (Characters.IsDefault || Characters.Length > MaxCharacters ||
            Characters.Any(c => c is null || !c.IsValid()) ||
            Characters.Select(c => c.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Characters.Length)
            throw new InvalidDataException("ข้อมูลตัวละครใน StoryBible ไม่ถูกต้องหรือใหญ่เกินกำหนด");
        if (SettingAndArcs is null || SettingAndArcs.Length > MaxSettingAndArcsLength)
            throw new InvalidDataException("ข้อมูลฉากและโครงเรื่องใน StoryBible รองรับไม่เกิน 1,600 ตัวอักษร");
        if (Glossary.IsDefault || Glossary.Length > MaxGlossaryTerms ||
            Glossary.Any(t => !StoryContext.ValidTerm(t)) ||
            Glossary.Select(t => t.Source.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Glossary.Length)
            throw new InvalidDataException("คลังคำศัพท์อัตโนมัติใน StoryBible ไม่ถูกต้องหรือใหญ่เกินกำหนด");
        if (TotalLength > MaxTotalCharacters)
            throw new InvalidDataException("ข้อมูล StoryBible รวมเกิน 4,000 ตัวอักษร");
    }

    public static StoryBible? Normalize(StoryBible? candidate) =>
        candidate is null || candidate.IsEmpty ? null : candidate;

    public StoryBible Merge(StoryBible? update)
    {
        if (update is null || update.IsEmpty) return this;

        var charList = new List<CharacterProfile>(Characters.Length + update.Characters.Length);
        var charIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var existing in Characters)
        {
            if (existing is null || string.IsNullOrWhiteSpace(existing.Name)) continue;
            var key = existing.Name.Trim();
            if (charIndex.TryAdd(key, charList.Count))
                charList.Add(existing with { Name = key });
        }

        foreach (var incoming in update.Characters)
        {
            if (incoming is null || string.IsNullOrWhiteSpace(incoming.Name)) continue;
            var key = incoming.Name.Trim();
            if (charIndex.TryGetValue(key, out var idx))
            {
                var prev = charList[idx];
                var mergedAliases = MergeAliases(prev.Aliases, incoming.Aliases);
                charList[idx] = prev with
                {
                    Aliases = mergedAliases,
                    Gender = PickNonEmpty(incoming.Gender, prev.Gender, CharacterProfile.FieldLimit),
                    Personality = PickNonEmpty(incoming.Personality, prev.Personality, CharacterProfile.FieldLimit),
                    SpeechStyle = PickNonEmpty(incoming.SpeechStyle, prev.SpeechStyle, CharacterProfile.FieldLimit),
                    SelfPronoun = PickNonEmpty(incoming.SelfPronoun, prev.SelfPronoun, CharacterProfile.FieldLimit),
                    AddressRules = PickNonEmpty(incoming.AddressRules, prev.AddressRules, CharacterProfile.FieldLimit)
                };
            }
            else if (charList.Count < MaxCharacters)
            {
                var sanitized = new CharacterProfile(
                    TruncateClean(key, CharacterProfile.NameLimit),
                    MergeAliases([], incoming.Aliases),
                    TruncateClean((incoming.Gender ?? "").Trim(), CharacterProfile.FieldLimit),
                    TruncateClean((incoming.Personality ?? "").Trim(), CharacterProfile.FieldLimit),
                    TruncateClean((incoming.SpeechStyle ?? "").Trim(), CharacterProfile.FieldLimit),
                    TruncateClean((incoming.SelfPronoun ?? "").Trim(), CharacterProfile.FieldLimit),
                    TruncateClean((incoming.AddressRules ?? "").Trim(), CharacterProfile.FieldLimit));
                if (sanitized.IsValid() && charIndex.TryAdd(sanitized.Name, charList.Count))
                    charList.Add(sanitized);
            }
        }

        var nextArcs = !string.IsNullOrWhiteSpace(update.SettingAndArcs)
            ? TruncateClean(update.SettingAndArcs.Trim(), MaxSettingAndArcsLength)
            : TruncateClean((SettingAndArcs ?? "").Trim(), MaxSettingAndArcsLength);

        var glossaryList = new List<MemoryTerm>(Glossary.Length + update.Glossary.Length);
        var glossarySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var term in Glossary)
        {
            if (term is null) continue;
            var cleaned = new MemoryTerm(term.Source.Trim(), term.Translation.Trim());
            if (StoryContext.ValidTerm(cleaned) && glossarySet.Add(cleaned.Source) && glossaryList.Count < MaxGlossaryTerms)
                glossaryList.Add(cleaned);
        }
        foreach (var term in update.Glossary)
        {
            if (term is null) continue;
            var cleaned = new MemoryTerm(term.Source.Trim(), term.Translation.Trim());
            if (StoryContext.ValidTerm(cleaned) && glossarySet.Add(cleaned.Source) && glossaryList.Count < MaxGlossaryTerms)
                glossaryList.Add(cleaned);
        }

        // Enforce <= MaxTotalCharacters by trimming lowest-priority auto-discovered glossary tail first, then arcs.
        var total = nextArcs.Length + charList.Sum(c => c.CharacterCount) + glossaryList.Sum(t => t.Source.Length + t.Translation.Length);
        while (total > MaxTotalCharacters && glossaryList.Count > 0)
        {
            var last = glossaryList[^1];
            glossaryList.RemoveAt(glossaryList.Count - 1);
            total -= last.Source.Length + last.Translation.Length;
        }
        if (total > MaxTotalCharacters && nextArcs.Length > 0)
        {
            var excess = total - MaxTotalCharacters;
            var allowedArc = Math.Max(0, nextArcs.Length - excess);
            nextArcs = allowedArc == 0 ? "" : TruncateClean(nextArcs, allowedArc);
            total = nextArcs.Length + charList.Sum(c => c.CharacterCount) + glossaryList.Sum(t => t.Source.Length + t.Translation.Length);
        }
        while (total > MaxTotalCharacters && charList.Count > 0)
        {
            var last = charList[^1];
            charList.RemoveAt(charList.Count - 1);
            total -= last.CharacterCount;
        }

        return new StoryBible([.. charList], nextArcs, [.. glossaryList]);
    }

    public string ToPromptSummary()
    {
        if (IsEmpty) return "";
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(SettingAndArcs))
        {
            sb.AppendLine("[ฉากและโครงเรื่อง]");
            sb.AppendLine(SettingAndArcs.Trim());
        }
        if (!Characters.IsEmpty)
        {
            sb.AppendLine("[ตัวละคร]");
            foreach (var c in Characters)
            {
                sb.Append("- ").Append(c.Name);
                if (!c.Aliases.IsEmpty) sb.Append(" (").Append(string.Join(", ", c.Aliases)).Append(')');
                if (!string.IsNullOrWhiteSpace(c.Gender)) sb.Append(" | เพศ: ").Append(c.Gender);
                if (!string.IsNullOrWhiteSpace(c.SelfPronoun)) sb.Append(" | แทนตัว: ").Append(c.SelfPronoun);
                if (!string.IsNullOrWhiteSpace(c.AddressRules)) sb.Append(" | เรียกผู้อื่น: ").Append(c.AddressRules);
                if (!string.IsNullOrWhiteSpace(c.SpeechStyle)) sb.Append(" | สำเนียง: ").Append(c.SpeechStyle);
                if (!string.IsNullOrWhiteSpace(c.Personality)) sb.Append(" | นิสัย: ").Append(c.Personality);
                sb.AppendLine();
            }
        }
        if (!Glossary.IsEmpty)
        {
            sb.AppendLine("[คำศัพท์สะสมอัตโนมัติ — บันทึก/คลังคำศัพท์เจ้าของเรื่องมีสิทธิ์เหนือกว่าเสมอ]");
            foreach (var t in Glossary)
                sb.Append("- ").Append(t.Source).Append(" → ").Append(t.Translation).AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    public bool Equals(StoryBible? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return string.Equals(SettingAndArcs, other.SettingAndArcs, StringComparison.Ordinal) &&
               Characters.Length == other.Characters.Length &&
               Characters.SequenceEqual(other.Characters) &&
               Glossary.Length == other.Glossary.Length &&
               Glossary.SequenceEqual(other.Glossary);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(SettingAndArcs, StringComparer.Ordinal);
        foreach (var c in Characters) hash.Add(c);
        foreach (var t in Glossary) hash.Add(t);
        return hash.ToHashCode();
    }

    private static ImmutableArray<string> MergeAliases(ImmutableArray<string> existing, ImmutableArray<string> incoming)
    {
        var list = new List<string>(CharacterProfile.MaxAliases);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddAll(ImmutableArray<string> source)
        {
            if (source.IsDefault) return;
            foreach (var raw in source)
            {
                if (list.Count >= CharacterProfile.MaxAliases || string.IsNullOrWhiteSpace(raw)) continue;
                var clean = TruncateClean(raw.Trim(), CharacterProfile.AliasLimit);
                if (!string.IsNullOrWhiteSpace(clean) && seen.Add(clean)) list.Add(clean);
            }
        }
        AddAll(existing);
        AddAll(incoming);
        return [.. list];
    }

    private static string PickNonEmpty(string? preferred, string? fallback, int maxLength)
    {
        var value = !string.IsNullOrWhiteSpace(preferred) ? preferred.Trim() : (fallback ?? "").Trim();
        return TruncateClean(value, maxLength);
    }

    private static string TruncateClean(string value, int maxLength)
    {
        if (maxLength <= 0 || string.IsNullOrEmpty(value)) return "";
        if (value.Length <= maxLength) return value;
        if (maxLength == 1) return "…";
        var cut = maxLength - 1;
        while (cut > 1 && char.IsLowSurrogate(value[cut])) cut--;
        return value[..cut].TrimEnd() + "…";
    }
}

public sealed record StoryContext(string Notes = "", string Glossary = "")
{
    public bool Accumulate { get; init; } = true;
    public ImmutableArray<PageMemory> Memories { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public StoryBible? Bible { get; init; }
    public const int FieldLimit = 8_000;
    public bool IsEmpty => string.IsNullOrWhiteSpace(Notes) && string.IsNullOrWhiteSpace(Glossary);
    [JsonIgnore]
    public bool HasBible => Bible is { IsEmpty: false };
    [JsonIgnore]
    public StoryBible EffectiveBible => Bible ?? StoryBible.Empty;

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
        Bible?.Validate();
    }

    public static bool ValidTerm(MemoryTerm? term) => term is not null && !string.IsNullOrWhiteSpace(term.Source) &&
        !string.IsNullOrWhiteSpace(term.Translation) && term.Source.Length <= 128 && term.Translation.Length <= 128;
    private static bool Stamp(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}

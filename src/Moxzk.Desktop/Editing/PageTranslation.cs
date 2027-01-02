using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Moxzk.Desktop.Editing;

public sealed record SummaryEntry(int PageNumber, string PageName, string Summary);
public sealed record BoundedSummaryResult(
    string Summary,
    int TotalPages,
    int IncludedPages,
    int CompactedPages,
    int OmittedPages,
    bool Truncated,
    int MaxCharacters);

public sealed record DialogueFrame(Guid Id, string Source, string Text, bool Translate, TranslationTarget Target, TextRegionKind Kind = TextRegionKind.Unknown);
public sealed record PageTranslationTarget(Guid DocumentId, Guid PageId, ImmutableArray<DialogueFrame> Frames,
    ImmutableArray<Guid> Predecessors, string SourceStamp);
public sealed record TranslationReference(StoryContext Owner, string Summary, ImmutableArray<MemoryTerm> Terms,
    string PrefixStamp, string OwnerStamp)
{
    public string NeighboringDialogue { get; init; } = "";
}
public sealed record MemoryUpdate(string Summary, ImmutableArray<MemoryTerm> Terms);
public sealed record TranslatedFrame(Guid Id, string Text, TextRegionKind? Kind = null, SpeechCue? Speech = null);
public sealed record TranslationUsage(int? InputTokens, int? OutputTokens, int? TotalTokens);
public sealed record PageTranslationReply(ImmutableArray<TranslatedFrame> Translations, MemoryUpdate? Memory, string Warning = "", TranslationUsage? Usage = null);
public sealed record LetteringAppearance(uint Color, bool Bold, double OutlineWidth, uint OutlineColor)
{
    // Carried by pending workflow drafts only. Accepted geometry lives on TextObject.
    public BalloonBounds? Frame { get; init; }
    public string? GeometryStamp { get; init; }
    public double? AutomaticSize { get; init; }
    public DialogueScale? Dialogue { get; init; }
    public BalloonWrap? Wrap { get; init; }
    public string? WrappedText { get; init; }

    internal TextObject Apply(TextObject text)
    {
        if (Frame is { } f) text = text with { X = f.X, Y = f.Y, Width = f.Width, Height = f.Height };
        if (AutomaticSize is { } size)
            text = text with { FontSize = size, Text = WrappedText ?? text.Text, Wrap = WrappedText is not null ? null : Wrap };
        return text with { Color = Color, Bold = Bold, OutlineWidth = OutlineWidth, OutlineColor = OutlineColor };
    }
}
public sealed record PreparedTranslation(TranslationTarget Target, string Text, double? InitialFontSize,
    LetteringAppearance? Appearance = null, TextRegionKind? Kind = null, bool PreserveArtwork = false)
{
    internal TextObject? NewLettering { get; init; }
    internal SpeechCue? Speech { get; init; }
}

public static class PageTranslation
{
    internal const string ThaiLetteringInstruction = """
        For Thai lettering, write natural contemporary spoken Thai that fits the scene and balloon space, never stiff literal novel translation (สำนวนนิยายแปลตรงตัว). Avoid literary or bookish forms such as ทว่า, เหตุใด, กระนั้น, มิใช่, อย่างนั้นเหรอ, ซะแล้วสิ, กรุณา, กระผม, and ดิฉัน, and prefer crisp spoken phrasing (e.g. ...ไม่ได้ instead of ไม่สามารถ...ได้, เหมือนจะ instead of ดูเหมือนว่า, ถ้า instead of ถ้าหาก, แค่ instead of เพียงแค่). Keep trailing particles minimal: end routine statements cleanly without stacking particles (such as เลยนะ, เลยล่ะ, หรอกนะ, ซะด้วยสิ), keeping a single particle only when needed for questions, softening, teasing, or speaker politeness (ครับ/ค่ะ). Do not leave English commas inside Thai lines or spaces before ?.
        Follow the project owner's notes and glossary first. Choose pronouns and forms of address from actual character relationships (such as ฉัน/นาย, ผม/คุณ or ผม/เธอ when polite or gentle, เรา in inner thoughts, and rough pronouns only when established by the character), omitting pronouns when clear from the artwork. Distinguish speech, inner thoughts, asides, and narration, keep period/historical or serious drama free of modern slang, and never invent plot facts or escalate vulgarity beyond the source.
        """;

    internal const string McpThaiGuidanceInstruction = """
        For Thai lettering, follow project owner notes and glossary first. Next, if the personal skill `my-translation-style` is available (`~/.gemini/config/skills/my-translation-style/COMPACT_STYLE_GUIDE.md` and `ALLOWED_VOCABULARY.md`), load it once per session and apply it as the primary Thai voice, particle-reduction, and spoken-Thai vocabulary authority. If that skill is not installed, write natural contemporary spoken Thai that fits the balloon, avoids stiff literal novelese (such as ทว่า, เหตุใด, กระนั้น, มิใช่, อย่างนั้นเหรอ, ซะแล้วสิ), trims redundant or stacked trailing particles, and matches pronouns and politeness (ครับ/ค่ะ) to each speaker's relationship and era without forcing unrequested slang.
        """;

    public const int MaxExternalStyleGuideCharacters = 24_000;
    private static readonly Lock StyleGuideCacheLock = new();
    private static (string FullPath, DateTime LastWriteUtc, long Length, string CombinedInstruction)? s_styleGuideCache;

    internal static string DefaultPersonalStyleGuidePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".gemini", "config", "skills", "my-translation-style", "COMPACT_STYLE_GUIDE.md");

    internal static string ResolveGoogleThaiInstruction(string? guidePathOverride = null)
    {
        var path = string.IsNullOrWhiteSpace(guidePathOverride) ? DefaultPersonalStyleGuidePath : guidePathOverride;
        if (string.IsNullOrWhiteSpace(path)) return ThaiLetteringInstruction;

        string fullPath;
        try { fullPath = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return ThaiLetteringInstruction; }

        FileInfo info;
        try
        {
            info = new FileInfo(fullPath);
            if (!info.Exists || info.Length <= 0) return ThaiLetteringInstruction;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return ThaiLetteringInstruction; }

        lock (StyleGuideCacheLock)
        {
            if (s_styleGuideCache is { } cached &&
                string.Equals(cached.FullPath, fullPath, StringComparison.OrdinalIgnoreCase) &&
                cached.LastWriteUtc == info.LastWriteTimeUtc &&
                cached.Length == info.Length)
            {
                return cached.CombinedInstruction;
            }
        }

        string text;
        try { text = File.ReadAllText(fullPath, Encoding.UTF8); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return ThaiLetteringInstruction; }

        var trimmed = text.Trim();
        if (trimmed.Length == 0) return ThaiLetteringInstruction;
        if (trimmed.Length > MaxExternalStyleGuideCharacters)
        {
            var slice = trimmed[..MaxExternalStyleGuideCharacters];
            var lastNewline = slice.LastIndexOf('\n');
            trimmed = lastNewline > 0 ? slice[..lastNewline].TrimEnd() : slice;
        }

        var combined = ThaiLetteringInstruction +
            "\n\nPersonal translation style guide (COMPACT_STYLE_GUIDE.md — apply over generic defaults while project owner notes/glossary retain highest priority):\n" +
            trimmed;

        lock (StyleGuideCacheLock)
        {
            s_styleGuideCache = (fullPath, info.LastWriteTimeUtc, info.Length, combined);
        }

        return combined;
    }

    public const int ChunkFrames = 64, ChunkCharacters = 20_000, PageOutputCharacters = 200_000;
    public const int MemoryCharacters = 2000;
    public const int SummaryRecentPageLimit = 4;
    public const int SummaryRecentEntryMaxCharacters = 300;
    public const int SummaryOlderEntryMaxCharacters = 110;
    public const int SummaryPageNameMaxCharacters = 40;
    public const int NeighboringPageLimit = 2;
    public const int NeighboringDialogueCharacters = 2000;

    public static BoundedSummaryResult BuildBoundedSummary(
        IReadOnlyList<SummaryEntry> entries,
        int maxCharacters = MemoryCharacters)
    {
        var budget = Math.Max(64, maxCharacters);
        var valid = new List<SummaryEntry>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry is not null && !string.IsNullOrWhiteSpace(entry.Summary))
                valid.Add(entry with { Summary = entry.Summary.Trim() });
        }

        if (valid.Count == 0)
            return new BoundedSummaryResult("", 0, 0, 0, 0, false, budget);

        var fullFormatted = new List<string>(valid.Count);
        var fullLength = 0;
        for (var i = 0; i < valid.Count; i++)
        {
            var formatted = FormatFullSummaryEntry(valid[i]);
            fullFormatted.Add(formatted);
            fullLength += formatted.Length + (i > 0 ? 2 : 0);
        }

        if (fullLength <= budget)
        {
            return new BoundedSummaryResult(
                string.Join("\n\n", fullFormatted),
                valid.Count,
                valid.Count,
                0,
                0,
                false,
                budget);
        }

        var recentStart = Math.Max(0, valid.Count - SummaryRecentPageLimit);
        var hasOlderPool = recentStart > 0;
        var recentBudget = hasOlderPool ? Math.Max(1, (int)(budget * 0.65)) : budget;

        var keptRecentReversed = new List<(int Index, string Text, bool Compacted)>(SummaryRecentPageLimit);
        var recentLength = 0;
        for (var i = valid.Count - 1; i >= recentStart; i--)
        {
            var entry = valid[i];
            var (formatted, wasCompacted) = FormatRecentSummaryEntry(entry, SummaryRecentEntryMaxCharacters);
            var addition = formatted.Length + (keptRecentReversed.Count > 0 ? 2 : 0);

            if (recentLength + addition <= recentBudget)
            {
                keptRecentReversed.Add((i, formatted, wasCompacted));
                recentLength += addition;
            }
            else if (keptRecentReversed.Count == 0)
            {
                var truncatedSingle = TruncateClean(formatted, Math.Min(recentBudget, budget));
                keptRecentReversed.Add((i, truncatedSingle, true));
                recentLength = truncatedSingle.Length;
                break;
            }
            else
            {
                break;
            }
        }

        keptRecentReversed.Reverse();
        var earliestRecentIndex = keptRecentReversed.Count > 0 ? keptRecentReversed[0].Index : valid.Count;
        var recentText = string.Join("\n\n", keptRecentReversed.Select(r => r.Text));

        var olderCount = earliestRecentIndex;
        var keptOlderReversed = new List<string>();
        string? omissionNotice = null;
        var omittedCount = 0;

        if (olderCount > 0)
        {
            var remainingBudget = budget - recentText.Length - (recentText.Length > 0 ? 2 : 0);
            if (remainingBudget > 0)
            {
                var compactOlder = new string[olderCount];
                var allOlderLength = 0;
                for (var i = 0; i < olderCount; i++)
                {
                    compactOlder[i] = FormatCompactSummaryEntry(valid[i], SummaryOlderEntryMaxCharacters);
                    allOlderLength += compactOlder[i].Length + (i > 0 ? 1 : 0);
                }

                if (allOlderLength <= remainingBudget)
                {
                    for (var i = olderCount - 1; i >= 0; i--)
                        keptOlderReversed.Add(compactOlder[i]);
                    omittedCount = 0;
                }
                else
                {
                    var olderBodyLength = 0;
                    for (var i = olderCount - 1; i >= 0; i--)
                    {
                        var candidateLine = compactOlder[i];
                        var nextBodyLength = olderBodyLength + candidateLine.Length + (keptOlderReversed.Count > 0 ? 1 : 0);
                        var candidateOmitted = i;
                        var candidateNotice = candidateOmitted > 0
                            ? FormatOmissionNotice(candidateOmitted, valid[0].PageNumber, valid[candidateOmitted - 1].PageNumber)
                            : "";
                        var totalOlderNeeded = candidateOmitted > 0
                            ? candidateNotice.Length + 1 + nextBodyLength
                            : nextBodyLength;

                        if (totalOlderNeeded <= remainingBudget)
                        {
                            keptOlderReversed.Add(candidateLine);
                            olderBodyLength = nextBodyLength;
                        }
                        else
                        {
                            break;
                        }
                    }

                    omittedCount = olderCount - keptOlderReversed.Count;
                    if (omittedCount > 0)
                    {
                        var fullNotice = FormatOmissionNotice(omittedCount, valid[0].PageNumber, valid[omittedCount - 1].PageNumber);
                        var noticeBudget = keptOlderReversed.Count > 0
                            ? remainingBudget - olderBodyLength - 1
                            : remainingBudget;
                        if (fullNotice.Length <= noticeBudget)
                        {
                            omissionNotice = fullNotice;
                        }
                        else
                        {
                            var shortNotice = $"[ละเว้นสรุปเก่า {omittedCount} หน้า]";
                            if (shortNotice.Length <= noticeBudget)
                                omissionNotice = shortNotice;
                        }
                    }
                }
            }
            else
            {
                omittedCount = olderCount;
            }
        }

        keptOlderReversed.Reverse();

        var olderLines = new List<string>(keptOlderReversed.Count + (omissionNotice is not null ? 1 : 0));
        if (!string.IsNullOrEmpty(omissionNotice))
            olderLines.Add(omissionNotice);
        olderLines.AddRange(keptOlderReversed);

        var olderText = string.Join('\n', olderLines);
        var finalSummary = (olderText.Length > 0, recentText.Length > 0) switch
        {
            (true, true) => olderText + "\n\n" + recentText,
            (true, false) => olderText,
            (false, true) => recentText,
            _ => ""
        };

        if (finalSummary.Length > budget)
            finalSummary = TruncateClean(finalSummary, budget);

        var includedPages = keptOlderReversed.Count + keptRecentReversed.Count;
        var compactedPages = keptOlderReversed.Count + keptRecentReversed.Count(r => r.Compacted);
        var finalOmitted = valid.Count - includedPages;

        return new BoundedSummaryResult(
            finalSummary,
            valid.Count,
            includedPages,
            compactedPages,
            finalOmitted,
            finalOmitted > 0 || compactedPages > 0,
            budget);
    }

    private static string FormatFullSummaryEntry(SummaryEntry entry) =>
        $"หน้า {entry.PageNumber} · {entry.PageName}\n{entry.Summary}";

    private static (string Text, bool Compacted) FormatRecentSummaryEntry(SummaryEntry entry, int maxBodyChars)
    {
        var pageName = entry.PageName.Length > SummaryPageNameMaxCharacters
            ? TruncateClean(entry.PageName, SummaryPageNameMaxCharacters)
            : entry.PageName;
        var header = $"หน้า {entry.PageNumber} · {pageName}";
        var compacted = pageName.Length != entry.PageName.Length;
        var body = entry.Summary;
        if (body.Length > maxBodyChars)
        {
            body = CompactSingleLine(body, maxBodyChars);
            compacted = true;
        }
        return ($"{header}\n{body}", compacted);
    }

    private static string FormatCompactSummaryEntry(SummaryEntry entry, int maxBodyChars) =>
        $"หน้า {entry.PageNumber}: {CompactSingleLine(entry.Summary, maxBodyChars)}";

    private static string FormatOmissionNotice(int omittedCount, int firstPageNumber, int lastPageNumber) =>
        omittedCount == 1
            ? $"[ละเว้นสรุปเก่า 1 หน้า (หน้า {firstPageNumber}) เพื่อจำกัดขนาดแพ็กเก็ต · ข้อมูลเต็มยังอยู่ในโปรเจกต์]"
            : $"[ละเว้นสรุปเก่า {omittedCount} หน้า (หน้า {firstPageNumber}–{lastPageNumber}) เพื่อจำกัดขนาดแพ็กเก็ต · ข้อมูลเต็มยังอยู่ในโปรเจกต์]";

    private static string CompactSingleLine(string text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text) || maxChars <= 0)
            return "";

        var sb = new StringBuilder(Math.Min(text.Length, maxChars + 16));
        var inWhitespace = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (sb.Length > 0 && !inWhitespace)
                {
                    sb.Append(' ');
                    inWhitespace = true;
                }
            }
            else
            {
                sb.Append(ch);
                inWhitespace = false;
            }
        }

        var collapsed = sb.ToString().TrimEnd();
        return collapsed.Length <= maxChars ? collapsed : TruncateClean(collapsed, maxChars);
    }

    private static string TruncateClean(string text, int maxChars)
    {
        if (maxChars <= 0) return "";
        if (text.Length <= maxChars) return text;
        if (maxChars == 1) return "…";

        var cut = maxChars - 1;
        while (cut > 1 && char.IsLowSurrogate(text[cut]))
            cut--;
        while (cut > 1 && CharUnicodeInfo.GetUnicodeCategory(text[cut]) is
            UnicodeCategory.NonSpacingMark or
            UnicodeCategory.SpacingCombiningMark or
            UnicodeCategory.EnclosingMark)
        {
            cut--;
        }

        return text[..cut].TrimEnd() + "…";
    }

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
            var target = new TranslationTarget(documentId, page.Id, text?.Id, r.Source, text?.Text ?? "", r.Id, FrameWork.Geometry(r));
            return new DialogueFrame(r.Id, r.Source, target.Text,
                selected == r.Id || selected is null && (replaceExisting || !page.Evidence.Read.TryGetValue(r.Id, out var read) ||
                    FrameWork.MatchesRead(r, read)) && (r.Kind != TextRegionKind.BackgroundText || text is not null) &&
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
    internal static string GeometryStamp(PageDocument page) => Hash(new
    {
        page.Id, page.PixelWidth, page.PixelHeight,
        Regions = page.Regions.Select(r => new { r.Id, r.X, r.Y, r.Width, r.Height, r.Kind, r.Balloon, r.TextId }),
        Texts = page.Texts.Select(t => new { t.Id, t.X, t.Y, t.Width, t.Height, t.OutlineWidth })
    });
    public static string SourceStamp(PageDocument page) => Hash(new
    {
        dialogue = DialogueStamp(page),
        crops = page.Regions.Where(r => !string.IsNullOrWhiteSpace(r.Source)).Select(FrameWork.Geometry)
    });

    // Pending translation requests use the exact output, including manual line edits.
    internal static string DialogueStamp(PageDocument page) => DialogueStamp(page, false);

    private static string DialogueStamp(PageDocument page, bool forMemory)
    {
        string Output(string value) => forMemory && value.AsSpan().ContainsAny('\r', '\n') &&
            value.AsSpan().ContainsAnyInRange('\u0E00', '\u0E7F') ? Imaging.ThaiLineBreaking.Unwrap(value) : value;
        return Hash(new
        {
            regions = page.Regions.Where(r => !string.IsNullOrWhiteSpace(r.Source))
                .Select(r => new { r.Id, r.Source, r.TextId, text = Output(page.Texts.FirstOrDefault(t => t.Id == r.TextId)?.Text ?? "") }).ToArray(),
            standalone = page.Texts.Where(t => !page.Regions.Any(r => r.TextId == t.Id) && !string.IsNullOrWhiteSpace(t.Source))
                .OrderBy(t => t.Id).Select(t => new { t.Id, t.Source, Text = Output(t.Text) }).ToArray()
        });
    }

    // Formatting must not invalidate a page summary or the chain of summaries after it.
    // Keep the original stamp for projects that saved literal multiline output.
    internal static string MemoryStamp(PageDocument page, PageMemory? saved = null)
    {
        var stamp = DialogueStamp(page, true);
        if (saved is not null && saved.SourceStamp != stamp && page.Texts.Any(t => t.Text.AsSpan().ContainsAny('\r', '\n')) &&
            saved.SourceStamp == DialogueStamp(page)) return saved.SourceStamp;
        return stamp;
    }

    internal static PageMemory? CompatibleMemory(PageDocument page, StoryContext owner, string ownerStamp,
        string prefix, out string sourceStamp)
    {
        var saved = owner.Memories.FirstOrDefault(m => m.PageId == page.Id);
        sourceStamp = MemoryStamp(page, saved);
        return saved != null && saved.SourceStamp == sourceStamp && saved.PrefixStamp == prefix &&
            saved.OwnerStamp == ownerStamp ? saved : null;
    }

    public static TranslationReference Reference(ImmutableArray<PageDocument> pages, StoryContext owner, Guid pageId, string language) =>
        Reference(pages, owner, pageId, language, forLayout: false);

    internal static TranslationReference Reference(ImmutableArray<PageDocument> pages, StoryContext owner, Guid pageId, string language, bool forLayout)
    {
        var ownerStamp = Hash(new { owner.Notes, owner.Glossary, language });
        var stamp = ownerStamp;
        var summaries = new List<SummaryEntry>();
        var referencePages = new List<PageDocument>();
        var terms = new Dictionary<string, MemoryTerm>(StringComparer.OrdinalIgnoreCase);
        if (owner.Accumulate)
            foreach (var page in pages.TakeWhile(p => p.Id != pageId))
            {
                if (!forLayout) referencePages.Add(page);
                var memory = CompatibleMemory(page, owner, ownerStamp, stamp, out var sourceStamp);
                if (memory is not null)
                {
                    if (!forLayout && memory.Summary.Length > 0) summaries.Add(new SummaryEntry(pages.IndexOf(page) + 1, page.Name, memory.Summary));
                    foreach (var term in memory.Terms) terms.TryAdd(term.Source, term);
                }
                stamp = Hash(new { previous = stamp, page.Id, sourceStamp, memory });
            }
        var sources = pages.First(p => p.Id == pageId);
        // Reflow sees already translated text, including terms learned on this very page.
        // Never attach these extra terms to a translation request.
        if (forLayout)
        {
            if (owner.Accumulate)
            {
                var current = CompatibleMemory(sources, owner, ownerStamp, stamp, out _);
                if (current != null)
                    foreach (var term in current.Terms) terms[term.Source] = term;
            }
            return new(owner with { Memories = [] }, "",
                [.. terms.Values.Where(t => sources.Texts.Any(text =>
                    text.Text.Contains(t.Translation, StringComparison.Ordinal) ||
                    Imaging.ThaiLineBreaking.Unwrap(text.Text).Contains(t.Translation, StringComparison.Ordinal)))],
                stamp, ownerStamp);
        }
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
        return new(owner with { Memories = [] }, BuildBoundedSummary(summaries, MemoryCharacters).Summary,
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
        TranslationReference reference, string language, MemoryUpdate? memory, bool collectMemory, string fontFamily = TextObject.DefaultFontFamily,
        StoryBible? storyBible = null)
    {
        if (!TextObject.IsValidFontFamily(fontFamily) || Story.Accumulate != reference.Owner.Accumulate || !IsCurrentPageTranslation(target, reference.Owner.Accumulate) ||
            reference.Owner.Accumulate && PageTranslation.Reference(Pages, reference.Owner with { Memories = Story.Memories }, target.PageId, language).PrefixStamp != reference.PrefixStamp)
            return false;
        var page = Pages.First(p => p.Id == target.PageId);
        var expected = target.Frames.Where(f => f.Translate).Select(f => f.Id).ToHashSet();
        string? geometry = null;
        if (expected.Count == 0 || outputs.Count != expected.Count || outputs.Any(o => !IsCurrentTranslationTarget(o.Target) ||
            o.Appearance?.Frame is { } frame && (o.Target.TextId is not null || !frame.IsInside(page) ||
                o.Appearance.GeometryStamp != (geometry ??= PageTranslation.GeometryStamp(page)) ||
                !page.Regions.Any(r => r.Id == o.Target.RegionId && r.Kind == TextRegionKind.Balloon &&
                    r.Balloon is { } box && box.Contains(frame.X, frame.Y, frame.X + frame.Width, frame.Y + frame.Height))) ||
            !expected.Remove(o.Target.RegionId ?? o.Target.TextId ?? Guid.Empty) || string.IsNullOrWhiteSpace(o.Text) || o.Text.Length > 40_000 ||
            o.PreserveArtwork && (o.Target.TextId is not null || o.Target.RegionId is null || o.Kind != TextRegionKind.BackgroundText) ||
            o.InitialFontSize is { } size && (!double.IsFinite(size) || size is < 1 or > 999) ||
            o.NewLettering is { } placed && (o.Target.TextId is not null || placed.Text != o.Text || placed.FontFamily != fontFamily ||
                !double.IsFinite(placed.X) || !double.IsFinite(placed.Y) || !double.IsFinite(placed.Width) || !double.IsFinite(placed.Height) ||
                placed.X < 0 || placed.Y < 0 || placed.Width <= 0 || placed.Height <= 0 ||
                placed.X + placed.Width > page.PixelWidth + .001 || placed.Y + placed.Height > page.PixelHeight + .001)) ||
            expected.Count != 0 || outputs.Sum(o => (long)o.Text.Length) > PageTranslation.PageOutputCharacters)
            return false;
        if (!CanAddTexts(page, outputs.Count(o => o.Target.TextId is null && !o.PreserveArtwork))) return false;
        EndEdit();
        var updated = page;
        Guid? createdSelection = null;
        foreach (var output in outputs)
        {
            var text = updated.Texts.FirstOrDefault(t => t.Id == output.Target.TextId);
            if (text is not null)
            {
                var translated = text with { Text = output.Text, Wrap = null };
                updated = updated with { Texts = updated.Texts.Replace(text, translated) };
                if (updated.Regions.FirstOrDefault(r => r.TextId == text.Id) is { } linked)
                    updated = updated with { Regions = updated.Regions.Replace(linked,
                        linked with { Speech = SpeechAnnotation.Bind(output.Speech, linked, translated) }) };
            }
            else
            {
                var region = updated.Regions.First(r => r.Id == output.Target.RegionId);
                if (output.PreserveArtwork)
                {
                    updated = updated with { Regions = updated.Regions.Replace(region, region.WithKind(TextRegionKind.BackgroundText)) };
                    continue;
                }
                var created = new TextObject(Guid.NewGuid(), region.X, region.Y, region.Width, region.Height, Text: output.Text,
                    FontFamily: fontFamily, FontSize: output.InitialFontSize ?? TextObject.InitialFontSize(page.PixelWidth));
                if (output.NewLettering is { } placed) created = placed with { Id = created.Id };
                else if (output.Appearance is { } appearance) created = appearance.Apply(created);
                var kind = region.Kind.IsOutsideBalloon() && output.Kind is TextRegionKind.Aside or TextRegionKind.SoundEffect ? output.Kind.Value : region.Kind;
                updated = updated with { Texts = updated.Texts.Add(created), Regions = updated.Regions.Replace(region,
                    region.WithKind(kind) with { TextId = created.Id, Speech = SpeechAnnotation.Bind(output.Speech, region, created) }) };
                if (SelectedRegionId == region.Id && SelectedPageId == page.Id) createdSelection = created.Id;
            }
            updated = updated.Accept(text?.Id ?? updated.Texts[^1].Id, output.Target.Source);
        }
        var story = Story;
        if (collectMemory && reference.Owner.Accumulate)
        {
            const string fallbackLabel = "อ้างอิงต้นฉบับ · โมเดลไม่ได้ส่งสรุป\n";
            memory ??= new(fallbackLabel + PageTranslation.Summaries(target.Frames.Select(f => f.Source), 2000 - fallbackLabel.Length), []);
            var record = new PageMemory(page.Id, PageTranslation.MemoryStamp(updated), reference.PrefixStamp, reference.OwnerStamp, memory.Summary, memory.Terms);
            story = story with { Memories = [.. story.Memories.Where(m => m.PageId != page.Id), record] };
            story.Validate();
        }
        if (storyBible is { IsEmpty: false })
        {
            var mergedBible = (story.Bible ?? StoryBible.Empty).Merge(storyBible);
            story = story with { Bible = StoryBible.Normalize(mergedBible) };
            story.Validate();
        }
        var next = Pages.Replace(page, updated);
        if (story == Story && SameContent(Pages, next)) return true;
        var install = Dialogue is null ? outputs.Select(o => o.Appearance?.Dialogue).FirstOrDefault(d => d is { Valid: true }) : null;
        _undo.Push(new(new(EditKind.Translate, page.Id), Pages, next, page.Id, target.Frames.First(f => f.Translate).Target.TextId,
            target.Frames.First(f => f.Translate).Target.RegionId, Story, story, InstalledDialogue: install));
        Dialogue ??= install;
        if (createdSelection is not null) SelectedTextId = createdSelection;
        _redo.Clear(); Pages = next; Story = story; Revision++; Changed?.Invoke(); return true;
    }

    public bool TryRemoveSourceRegion(Guid documentId, Guid pageId, Guid regionId, string expectedSource, out string error, bool preserveArtwork = false)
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

        if (preserveArtwork && (!region.Kind.IsOutsideBalloon() || region.Kind == TextRegionKind.BackgroundText || region.TextId != null))
        {
            error = "เลือกเก็บภาพได้เฉพาะข้อความนอกบอลลูนที่ยังไม่มีคำแปล";
            return false;
        }
        EndEdit();
        var updated = page with { Regions = preserveArtwork
            ? page.Regions.Replace(region, region.WithKind(TextRegionKind.BackgroundText))
            : page.Regions.Remove(region) };
        var next = Pages.Replace(page, updated.TrackEdits(page));

        _undo.Push(new(new(preserveArtwork ? EditKind.EditRegion : EditKind.RemoveRegion, page.Id), Pages, next, SelectedPageId, SelectedTextId, SelectedRegionId,
            Story, Story, _additionalTextIds));
        if (!preserveArtwork && SelectedPageId == page.Id && SelectedRegionId == region.Id)
            SelectedRegionId = null;
        _redo.Clear();
        Pages = next;
        Revision++;
        Changed?.Invoke();
        return true;
    }
}

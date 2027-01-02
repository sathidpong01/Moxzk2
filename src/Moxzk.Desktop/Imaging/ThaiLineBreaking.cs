using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Media;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Imaging;

internal static partial class ThaiLineBreaking
{
    private static readonly ConditionalWeakTable<string, int[]> Opportunities = new();
    internal static int[] Boundaries(string value) => Opportunities.GetValue(value, FindBreaks);

    public static string ForLayout(TextObject text) => ForLayout(text, out _, out _);

    public static string ForLayout(TextObject text, out int[] insertedBreaks, out bool hasDictionaryBreaks)
    {
        insertedBreaks = [];
        var breaks = Boundaries(text.Text);
        hasDictionaryBreaks = breaks.Length > 0;
        if (text.Wrap is { } wrap && wrap.Matches(text))
        {
            var planned = wrap.Indices();
            // Saved positions predate the current dictionary. Only reject cuts inside a grapheme.
            var graphemes = StringInfo.ParseCombiningCharacters(text.Text);
            if (planned.All(i => Array.BinarySearch(graphemes, i) >= 0))
            {
                insertedBreaks = planned;
                return Insert(text.Text, planned);
            }
        }
        if (!hasDictionaryBreaks) return text.Text;
        using var measured = PageDrawing.CreateNativeLayout(text with { Alignment = ParagraphAlignment.Left }, text.Text, TextWrapping.NoWrap);
        var insertions = new List<int>();
        var breakIndex = 0;
        foreach (var line in measured.TextLines)
        {
            var start = line.FirstTextSourceIndex;
            var end = Math.Min(text.Text.Length, start + line.Length);
            if (!text.Text.AsSpan(start, end - start).ContainsAnyInRange('\u0E00', '\u0E7F')) continue;
            while (breakIndex < breaks.Length && breaks[breakIndex] <= start) breakIndex++;
            var width = 0.0;
            var lineStart = start;
            while (breakIndex < breaks.Length && breaks[breakIndex] <= end)
            {
                var next = breaks[breakIndex++];
                var visibleEnd = next;
                while (visibleEnd > start && char.IsWhiteSpace(text.Text[visibleEnd - 1])) visibleEnd--;
                var visibleWidth = visibleEnd == start ? 0 : line.GetTextBounds(start, visibleEnd - start).Sum(bound => bound.Rectangle.Width);
                if (visibleEnd > start && start > lineStart && width + visibleWidth > text.Width + .001)
                {
                    insertions.Add(start);
                    lineStart = start;
                    width = 0;
                }
                width += line.GetTextBounds(start, next - start).Sum(bound => bound.Rectangle.Width);
                start = next;
            }
        }
        if (insertions.Count == 0) return text.Text;
        insertedBreaks = insertions.ToArray();
        return Insert(text.Text, insertedBreaks);
    }

    internal static bool IsAttachedTrailingChar(char c) =>
        c is 'ๆ' or 'ฯ' or '!' or '?' or '.' or ',' or '…' or '~' or '〜' or '～' or '♡' or '♥' or '♪' or '★' or '☆' or '✨' or ')' or ']' or '}' or '”' or '’' or '！' or '？';

    internal static bool IsAttachedLeadingChar(char c) => c is '(' or '[' or '{' or '“' or '‘';

    // Generated lines insert a newline without consuming the space at a word boundary.
    internal static string Unwrap(string value) => value.Replace("\r", "").Replace("\n", "");

    internal static bool SameWording(string a, string b) => Unwrap(a) == Unwrap(b);

    internal static string RetranslatedText(string existing, string incoming) =>
        existing.Contains('\n') && !incoming.AsSpan().ContainsAny('\r', '\n') && Unwrap(existing) == incoming
            ? existing : incoming;

    internal static TextObject Materialize(TextObject text)
    {
        if (string.IsNullOrWhiteSpace(text.Text) || !text.Text.AsSpan().ContainsAnyInRange('\u0E00', '\u0E7F'))
            return text.Wrap is null ? text : text with { Wrap = null };
        var value = ForLayout(text, out _, out var dictionary);
        using var layout = PageDrawing.CreateNativeLayout(text, value,
            dictionary ? TextWrapping.WrapWithOverflow : TextWrapping.Wrap);
        if (TextFitting.Overflows(text, layout))
            return text.Wrap is null ? text : text with { Wrap = null };
        if (layout.TextLines.Count <= 1) return text.Wrap is null ? text : text with { Wrap = null };
        var lines = new List<string>(layout.TextLines.Count);
        foreach (var line in layout.TextLines)
        {
            var length = Math.Min(line.Length, value.Length - line.FirstTextSourceIndex);
            if (length <= 0) continue;
            var part = value.Substring(line.FirstTextSourceIndex, length).TrimEnd('\r', '\n');
            if (part.Length > 0) lines.Add(part);
        }
        if (lines.Count == 0) return text.Wrap is null ? text : text with { Wrap = null };
        var joined = string.Join('\n', lines);
        return SameWording(joined, text.Text)
            ? text with { Text = joined, Wrap = null }
            : text.Wrap is null ? text : text with { Wrap = null };
    }

    internal static string EditableText(TextObject text) =>
        text.Text.Contains('\n') ? text.Text : Materialize(text).Text;

    internal static string Insert(string value, int[] insertions)
    {
        var result = new StringBuilder(value.Length + insertions.Length);
        var copied = 0;
        foreach (var position in insertions)
        {
            result.Append(value, copied, position - copied).Append('\n');
            copied = position;
        }
        return result.Append(value, copied, value.Length - copied).ToString();
    }

    private static int[] FindBreaks(string text)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362) || !text.AsSpan().ContainsAnyInRange('\u0E00', '\u0E7F')) return [];
        var graphemes = StringInfo.ParseCombiningCharacters(text).ToHashSet();
        graphemes.Add(text.Length);
        var result = new List<int>();
        // A joined sentence-final particle can skew the dictionary's segmentation of the preceding word.
        var segmentEnds = JoinedParticleRegex().Matches(text)
            .Select(match => match.Index).Append(text.Length);
        try
        {
            var start = 0;
            foreach (var end in segmentEnds)
            {
                if (!graphemes.Contains(end)) continue;
                if (!AddDictionaryBreaks(text[start..end], start, graphemes, result)) return [];
                start = end;
            }
            // ICU can segment เหรอ as เห + รอ when it follows a verb without spaces.
            var protectedWords = ProtectedThaiWordRegex().Matches(text);
            var inside = new HashSet<int>();
            foreach (Match word in protectedWords)
            {
                for (var i = 1; i < word.Length; i++) inside.Add(word.Index + i);
                // The first repeated letter usually ends the preceding syllable (ลุงงง, ไปเลยยย).
                if (word.Groups[1].Success && word.Index > 0 && char.IsBetween(text[word.Index - 1], 'ก', '๎'))
                    inside.Add(word.Index);
                else if (word.Index > 0 && graphemes.Contains(word.Index)) result.Add(word.Index);
            }
            return result.Where(index =>
                !inside.Contains(index) &&
                (index == 0 || index == text.Length || (!IsAttachedTrailingChar(text[index]) && !IsAttachedLeadingChar(text[index - 1]))))
                .Distinct().Order().ToArray();
        }
        catch (DllNotFoundException) { return []; }
        catch (EntryPointNotFoundException) { return []; }
    }

    private static bool AddDictionaryBreaks(string segment, int offset, HashSet<int> graphemes, List<int> result)
    {
        var pinned = GCHandle.Alloc(segment, GCHandleType.Pinned);
        var iterator = IntPtr.Zero;
        try
        {
            var status = 0;
            // UBRK_LINE uses ICU's Thai dictionary as well as Unicode punctuation/spacing rules.
            iterator = Open(2, "th", pinned.AddrOfPinnedObject(), segment.Length, ref status);
            if (iterator == IntPtr.Zero || status > 0) return false;
            for (var position = Next(iterator); position >= 0; position = Next(iterator))
            {
                if (graphemes.Contains(offset + position)) result.Add(offset + position);
            }
            return true;
        }
        finally
        {
            if (iterator != IntPtr.Zero) Close(iterator);
            pinned.Free();
        }
    }

    [GeneratedRegex(@"(?<=[\u0E01-\u0E4E])มั้ง(?=$|[\s?!.,…])", RegexOptions.CultureInvariant)]
    private static partial Regex JoinedParticleRegex();

    [GeneratedRegex(@"เหรอ|หรอ|หรือเปล่า|รึเปล่า|ใช่มั้ย|ใช่ไหม|ใช่ปะ|นี่นา|ซะหน่อย|นิดหน่อย|([\u0E01-\u0E4E])\1{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex ProtectedThaiWordRegex();

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll", EntryPoint = "ubrk_open", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern IntPtr Open(int type, [MarshalAs(UnmanagedType.LPUTF8Str)] string locale, IntPtr text, int length, ref int status);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll", EntryPoint = "ubrk_next", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int Next(IntPtr iterator);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("icu.dll", EntryPoint = "ubrk_close", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern void Close(IntPtr iterator);
}

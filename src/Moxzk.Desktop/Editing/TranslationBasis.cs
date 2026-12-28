using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace Moxzk.Desktop.Editing;

internal static class TranslationBasis
{
    internal const string Warning = "ต้นฉบับเปลี่ยนหลังแปล";
    private static readonly ConditionalWeakTable<string, string> Digests = new();

    // Keep punctuation, spaces and Unicode code points exactly as entered.
    internal static string Stamp(string source) => Digests.GetValue(source, static s =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s.Replace("\r\n", "\n").Replace('\r', '\n')))));

    internal static bool Changed(PageDocument page, TextObject text, string source) =>
        page.TranslationSources.TryGetValue(text.Id, out var basis) &&
        !string.IsNullOrWhiteSpace(text.Text) && basis != Stamp(source);

    internal static PageDocument Accept(this PageDocument page, Guid id, string source) =>
        page with { TranslationSources = page.TranslationSources.SetItem(id, Stamp(source)) };

    // Source lives on the linked region, or on the lettering after unlinking.
    // An old project gets its first comparison point only when content is edited.
    internal static PageDocument TrackEdits(this PageDocument next, PageDocument previous)
    {
        var oldTexts = previous.Texts.ToDictionary(t => t.Id);
        var oldSources = Sources(previous);
        var sources = next.Regions == previous.Regions ? oldSources : Sources(next);
        var bases = previous.TranslationSources;
        foreach (var text in next.Texts)
        {
            if (!oldTexts.TryGetValue(text.Id, out var old)) continue;
            var source = sources.GetValueOrDefault(text.Id, text.Source);
            var before = oldSources.GetValueOrDefault(text.Id, old.Source);
            if (old.Text != text.Text)
            {
                bases = string.IsNullOrWhiteSpace(text.Text) || string.IsNullOrWhiteSpace(source)
                    ? bases.Remove(text.Id) : bases.SetItem(text.Id, Stamp(source));
            }
            else if (source != before && !bases.ContainsKey(text.Id) &&
                !string.IsNullOrWhiteSpace(before) && !string.IsNullOrWhiteSpace(text.Text))
                bases = bases.SetItem(text.Id, Stamp(before));
        }
        var read = previous.Evidence.Read;
        var clean = previous.Evidence.Clean;
        if (next.Regions != previous.Regions)
        {
            var oldRegions = previous.Regions.ToDictionary(r => r.Id);
            foreach (var r in next.Regions)
            {
                if (!oldRegions.Remove(r.Id, out var prior) || prior == r) continue;
                if (string.IsNullOrWhiteSpace(r.Source)) read = read.Remove(r.Id);
                else if (prior.Source != r.Source) read = read.SetItem(r.Id, FrameWork.Geometry(r));
                else if (!read.ContainsKey(r.Id) && FrameWork.Geometry(prior) != FrameWork.Geometry(r))
                    read = read.SetItem(r.Id, FrameWork.Geometry(prior));
            }
            read = read.RemoveRange(oldRegions.Keys);
            clean = clean.RemoveRange(oldRegions.Keys);
        }
        return next with { TranslationSources = bases, Evidence = next.Evidence with { Read = read, Clean = clean } };
    }

    internal static Dictionary<Guid, string> Sources(PageDocument page) =>
        page.Regions.Where(r => r.TextId.HasValue).ToDictionary(r => r.TextId!.Value, r => r.Source);
}

public sealed partial class EditorDocument
{
    internal bool SelectedTranslationChanged => !HasMultipleTexts && SelectedPage is { } page &&
        SelectedText is { } text && TranslationBasis.Changed(page, text, SelectedSource);

    internal void KeepTranslation()
    {
        EndEdit();
        if (!SelectedTranslationChanged || string.IsNullOrWhiteSpace(SelectedSource)) return;
        ReplacePage(SelectedPage!.Accept(SelectedText!.Id, SelectedSource), EditKind.KeepTranslation);
    }
}

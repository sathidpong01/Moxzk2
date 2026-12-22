using System.Text.Json;

namespace Moxzk.Desktop.Editing;

public sealed record SpeechCue(string Emotion, string Delivery, int Intensity, string Confidence)
{
    internal const string Instruction = """
        For spoken dialogue or thoughts, infer delivery from the surrounding scene while translating. Omit these optional fields for ordinary speech or insufficient context. Include delivery (whisper, soft, normal, emphasis, raised, shout, scream, trembling, weak, thought), intensity (integer 1-5), confidence (low, medium, high) and optional emotion (neutral, happy, angry, sad, fear, surprise, embarrassed, playful, serious, desperate, unknown) on that translation object. Anger can be quiet. Do not infer volume from punctuation alone. Never put labels or font sizes in the text.
        """;

    internal bool Valid => Intensity is >= 1 and <= 5 && Confidence is "low" or "medium" or "high" &&
        Delivery is "whisper" or "soft" or "normal" or "emphasis" or "raised" or "shout" or "scream" or "trembling" or "weak" or "thought" &&
        Emotion is "neutral" or "happy" or "angry" or "sad" or "fear" or "surprise" or "embarrassed" or "playful" or "serious" or "desperate" or "unknown";

    internal static bool IsField(string name) => name is "emotion" or "delivery" or "intensity" or "confidence";

    internal static SpeechCue? Read(JsonElement item)
    {
        if (!item.TryGetProperty("intensity", out var level) || level.ValueKind != JsonValueKind.Number ||
            !level.TryGetInt32(out var intensity) ||
            item.EnumerateObject().Where(p => IsField(p.Name)).GroupBy(p => p.Name).Any(g => g.Count() > 1)) return null;
        string ReadString(string name, string fallback = "") => !item.TryGetProperty(name, out var value) ? fallback :
            value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim().ToLowerInvariant() : "";
        var cue = new SpeechCue(ReadString("emotion", "unknown"), ReadString("delivery"), intensity, ReadString("confidence"));
        return cue.Valid ? cue : null;
    }
}

public sealed record SpeechAnnotation(SpeechCue Cue, string Stamp)
{
    private static string Signature(SourceRegion region, TextObject text) =>
        PageTranslation.Hash(new { region.Id, region.Source, text.Text, textId = text.Id });

    internal static SpeechAnnotation? Bind(SpeechCue? cue, SourceRegion region, TextObject text) =>
        cue is { Valid: true } && region.Kind == TextRegionKind.Balloon ? new(cue, Signature(region, text)) : null;

    internal SpeechCue? Current(SourceRegion region, TextObject text) =>
        Cue is { Valid: true } && region.Kind == TextRegionKind.Balloon && region.TextId == text.Id &&
        Stamp == Signature(region, text) ? Cue : null;
}

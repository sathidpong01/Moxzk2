using System.Collections.Immutable;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;

namespace Moxzk.Desktop.Settings;

public sealed record AppPreferences
{
    public const string AssistantModelModeStandard = "standard";
    public const string AssistantModelModeAuto = "auto";
    public const string AssistantModelModeCustom = "custom";
    public const string StandardAssistantModelId = "gemini-helium";

    public int Version { get; init; } = 1;
    public TranslationPreferences Google { get; init; } = new();
    public ImmutableArray<GoogleApiProfile> GoogleProfiles { get; init; } = [GoogleApiProfile.Default];
    public Guid ActiveGoogleProfileId { get; init; }
    public string ReadingModel { get; init; } = "";
    public string ReadingThinking { get; init; } = "low";
    public WorkflowRecipe Workflow { get; init; } = new();
    public string DefaultFontFamily { get; init; } = TextObject.DefaultFontFamily;
    public int RequestTimeoutSeconds { get; init; } = 300;
    public int ImageRequestMiB { get; init; } = 8;
    public int CropsPerRequest { get; init; } = 4;
    public bool RecoveryEnabled { get; init; } = true;
    public int RecoverySeconds { get; init; } = 30;
    public bool GpuEnabled { get; init; }
    public bool McpEnabled { get; init; } = true;
    public bool GoogleApiEnabled { get; init; } = true;
    public string AssistantModelMode { get; init; } = AssistantModelModeStandard;
    public string AssistantCustomModel { get; init; } = "";
    public string AssistantEffort { get; init; } = "medium";
    public string EffectiveReadingModel => ReadingModel.Length == 0 ? Google.Model : ReadingModel;

    public string? ResolveAssistantModelId() => AssistantModelMode switch
    {
        AssistantModelModeStandard => StandardAssistantModelId,
        AssistantModelModeAuto => null,
        AssistantModelModeCustom => string.IsNullOrWhiteSpace(AssistantCustomModel) ? null : AssistantCustomModel.Trim(),
        _ => null
    };

    public void Validate()
    {
        if (Version != 1 || Google is null || Workflow is null || ReadingModel is null || ReadingThinking is null ||
            !TextObject.IsValidFontFamily(DefaultFontFamily) ||
            RequestTimeoutSeconds is < 30 or > 600 || ImageRequestMiB is < 1 or > 16 ||
            CropsPerRequest is < 1 or > 8 || RecoverySeconds is < 15 or > 300)
            throw new InvalidDataException("การตั้งค่าแอปไม่ถูกต้อง");
        Workflow.Validate();
        ValidateGoogle(Google);
        if (GoogleProfiles.IsDefaultOrEmpty || GoogleProfiles.Length > GoogleApiProfile.MaxProfiles ||
            GoogleProfiles.Any(p => p is null || p.Id == GoogleApiProfile.Development.Id || string.IsNullOrWhiteSpace(p.Name) ||
                p.Name.Length > GoogleApiProfile.MaxNameLength || p.Name.Any(char.IsControl)) ||
            GoogleProfiles.Select(p => p.Id).Distinct().Count() != GoogleProfiles.Length ||
            GoogleProfiles.Select(p => p.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != GoogleProfiles.Length ||
            !GoogleProfiles.Any(p => p.Id == ActiveGoogleProfileId))
            throw new InvalidDataException("ชื่อโปรไฟล์ API ต้องไม่ว่างหรือซ้ำกัน");
        if (ReadingModel.Length != 0 && !GoogleApiClient.ValidModel(ReadingModel) ||
            !new[] { "default", "minimal", "low", "medium", "high", "xhigh" }.Contains(ReadingThinking) ||
            EffectiveReadingModel.Length != 0 && !GoogleApiClient.ThinkingLevels(EffectiveReadingModel).Contains(ReadingThinking))
            throw new InvalidDataException("โมเดลอ่านภาพหรือระดับความคิดไม่ถูกต้อง");
        if (AssistantModelMode is not (AssistantModelModeStandard or AssistantModelModeAuto or AssistantModelModeCustom) ||
            AssistantEffort is not ("low" or "medium" or "high") ||
            AssistantCustomModel is null ||
            (AssistantModelMode == AssistantModelModeCustom &&
             (string.IsNullOrWhiteSpace(AssistantCustomModel) ||
              AssistantCustomModel.Trim().Length > 128 ||
              AssistantCustomModel.Length > 128 ||
              AssistantCustomModel.Any(char.IsControl))))
            throw new InvalidDataException("การตั้งค่ารุ่นหรือความละเอียดของผู้ช่วยแปลไม่ถูกต้อง");
    }
    internal static void ValidateGoogle(TranslationPreferences value)
    {
        if (value.Model is null || value.Model.Length != 0 && !GoogleApiClient.ValidModel(value.Model) ||
            value.Language is null || !TranslationPreferences.Languages.ContainsKey(value.Language) ||
            value.ThinkingLevel is null || (value.Model.Length == 0
                ? value.ThinkingLevel is not ("default" or "low")
                : !GoogleApiClient.ThinkingLevels(value.Model).Contains(value.ThinkingLevel)))
            throw new InvalidDataException("การตั้งค่าโมเดล ภาษา หรือระดับความคิดไม่ถูกต้อง");
    }
}

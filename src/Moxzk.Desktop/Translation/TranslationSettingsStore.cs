using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Settings;
using System.Text.Json.Serialization;

namespace Moxzk.Desktop.Translation;

public sealed record TranslationPreferences(string Model = "", string Language = "th", string ThinkingLevel = "low")
{
    public static IReadOnlyDictionary<string, string> Languages { get; } = new Dictionary<string, string>
        { ["th"] = "Thai", ["en"] = "English", ["ja"] = "Japanese", ["zh"] = "Chinese", ["ko"] = "Korean" };
}

public sealed class TranslationSettingsStore
{
    public const string DevelopmentKeyVariable = "MOXZK_DEV_GOOGLE_API_KEY";
    private readonly string _directory;
    private readonly string _target;
    private readonly bool _allowDevelopmentKey;
    public string SettingsPath => Path.Combine(_directory, "settings.json");
    public string DirectoryPath => _directory;
    private string FilePath => Path.Combine(_directory, "translation.json");
    private static readonly JsonSerializerOptions SettingsJson = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        IgnoreReadOnlyProperties = true
    };

    public TranslationSettingsStore(string? directory = null)
    {
        _allowDevelopmentKey = directory is null;
        _directory = Path.GetFullPath(directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moxzk", "Avalonia"));
        _target = directory is null ? "Moxzk.Avalonia.GoogleApi" :
            "Moxzk.Avalonia.GoogleApi." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_directory.ToUpperInvariant())));
    }

    public TranslationPreferences Load() => LoadApplication().Google;

    public AppPreferences LoadApplication()
    {
        if (!File.Exists(SettingsPath))
        {
            var google = LoadLegacy();
            return new() { Google = google, ReadingThinking = google.ThinkingLevel };
        }
        if (new FileInfo(SettingsPath).Length > 32768) throw new InvalidDataException("ไฟล์ตั้งค่าแอปมีขนาดไม่ถูกต้อง");
        var settings = JsonSerializer.Deserialize<AppPreferences>(File.ReadAllBytes(SettingsPath), SettingsJson)
            ?? throw new InvalidDataException("อ่านการตั้งค่าแอปไม่ได้");
        settings.Validate();
        return settings;
    }

    private TranslationPreferences LoadLegacy()
    {
        if (!File.Exists(FilePath)) return new();
        if (new FileInfo(FilePath).Length > 8192) throw new InvalidDataException("ไฟล์ตั้งค่าการแปลมีขนาดไม่ถูกต้อง");
        using var json = JsonDocument.Parse(File.ReadAllBytes(FilePath));
        var value = json.RootElement.Deserialize<TranslationPreferences>() ?? throw new InvalidDataException("อ่านการตั้งค่าการแปลไม่ได้");
        if (value.Language is null || !TranslationPreferences.Languages.ContainsKey(value.Language))
            throw new InvalidDataException("ภาษาแปลในการตั้งค่าไม่ถูกต้อง");
        if (!json.RootElement.TryGetProperty("Service", out var service)) return new("", value.Language);
        if (service.ValueKind != JsonValueKind.String || service.GetString() != "GoogleApi")
            throw new InvalidDataException("บริการแปลในการตั้งค่าไม่ถูกต้อง");
        if (!json.RootElement.TryGetProperty("ThinkingLevel", out _) && value.Model is { Length: > 0 } &&
            !GoogleApiClient.ThinkingLevels(value.Model).Contains("low")) value = value with { ThinkingLevel = "default" };
        AppPreferences.ValidateGoogle(value);
        return value;
    }

    public bool UsesDevelopmentKey => _allowDevelopmentKey &&
        !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(DevelopmentKeyVariable));

    public string? ReadKey()
    {
        if (!UsesDevelopmentKey) return WindowsCredentials.Get(_target);
        var key = Environment.GetEnvironmentVariable(DevelopmentKeyVariable)!.Trim();
        if (key.Length > 1024 || key.Any(c => c < '!' || c > '~'))
            throw new InvalidDataException("API key สำหรับทดสอบมีรูปแบบไม่ถูกต้อง");
        return key;
    }
    public void DeleteKey() => WindowsCredentials.Set(_target, null);

    public Task SaveAsync(TranslationPreferences preferences, string? newKey, CancellationToken cancellationToken = default)
    {
        var current = LoadApplication();
        var readingLevel = GoogleApiClient.ThinkingLevels(current.ReadingModel.Length == 0 ? preferences.Model : current.ReadingModel).Contains(current.ReadingThinking)
            ? current.ReadingThinking : "default";
        return SaveApplicationAsync(current with { Google = preferences, ReadingThinking = readingLevel }, newKey, cancellationToken);
    }

    public async Task SaveApplicationAsync(AppPreferences preferences, string? newKey, CancellationToken cancellationToken = default)
    {
        preferences.Validate();
        newKey = string.IsNullOrWhiteSpace(newKey) ? null : newKey.Trim();
        if (newKey is not null && (newKey.Length > 1024 || newKey.Any(c => c < '!' || c > '~')))
            throw new InvalidDataException("รูปแบบ API key ไม่ถูกต้อง");
        var key = newKey;
        await Task.Run(async () =>
        {
            var previous = key is null ? null : WindowsCredentials.Get(_target);
            if (key is not null) WindowsCredentials.Set(_target, key);
            try
            {
                Directory.CreateDirectory(_directory);
                await AtomicFile.WriteAsync(SettingsPath, (stream, token) => JsonSerializer.SerializeAsync(stream,
                    preferences, SettingsJson, token), cancellationToken);
            }
            catch
            {
                if (key is not null) WindowsCredentials.Set(_target, previous);
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

}

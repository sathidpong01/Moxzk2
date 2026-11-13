using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Moxzk.Desktop.Persistence;

namespace Moxzk.Desktop.Translation;

public sealed record TranslationPreferences(string Model = "", string Language = "th", string ThinkingLevel = "low")
{
    public static IReadOnlyDictionary<string, string> Languages { get; } = new Dictionary<string, string>
        { ["th"] = "Thai", ["en"] = "English", ["ja"] = "Japanese", ["zh"] = "Chinese", ["ko"] = "Korean" };
}

public sealed class TranslationSettingsStore
{
    private readonly string _directory;
    private readonly string _target;
    private string FilePath => Path.Combine(_directory, "translation.json");

    public TranslationSettingsStore(string? directory = null)
    {
        _directory = Path.GetFullPath(directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moxzk", "Avalonia"));
        _target = directory is null ? "Moxzk.Avalonia.GoogleApi" :
            "Moxzk.Avalonia.GoogleApi." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_directory.ToUpperInvariant())));
    }

    public TranslationPreferences Load()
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
        Validate(value);
        return value;
    }

    public string? ReadKey() => WindowsCredentials.Get(_target);
    public void DeleteKey() => WindowsCredentials.Set(_target, null);

    public async Task SaveAsync(TranslationPreferences preferences, string? newKey, CancellationToken cancellationToken = default)
    {
        Validate(preferences);
        newKey = string.IsNullOrWhiteSpace(newKey) ? null : newKey.Trim();
        if (newKey is not null && (newKey.Length > 1024 || newKey.Any(c => c < '!' || c > '~')))
            throw new InvalidDataException("รูปแบบ API key ไม่ถูกต้อง");
        var key = newKey;
        await Task.Run(async () =>
        {
            var previous = key is null ? null : ReadKey();
            if (key is not null) WindowsCredentials.Set(_target, key);
            try
            {
                Directory.CreateDirectory(_directory);
                await AtomicFile.WriteAsync(FilePath, (stream, token) => JsonSerializer.SerializeAsync(stream,
                    new { Service = "GoogleApi", preferences.Model, preferences.Language, preferences.ThinkingLevel }, cancellationToken: token), cancellationToken);
            }
            catch
            {
                if (key is not null) WindowsCredentials.Set(_target, previous);
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private static void Validate(TranslationPreferences value)
    {
        if (value.Model is null || value.Model.Length != 0 && !GoogleApiClient.ValidModel(value.Model) ||
            value.Language is null || !TranslationPreferences.Languages.ContainsKey(value.Language) ||
            value.ThinkingLevel is null || (value.Model.Length == 0
                ? value.ThinkingLevel is not ("default" or "low")
                : !GoogleApiClient.ThinkingLevels(value.Model).Contains(value.ThinkingLevel)))
            throw new InvalidDataException("การตั้งค่าโมเดล ภาษา หรือระดับความคิดไม่ถูกต้อง");
    }
}

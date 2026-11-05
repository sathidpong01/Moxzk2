using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Moxzk.Desktop.Persistence;

namespace Moxzk.Desktop.Translation;

public sealed record TranslationPreferences(string Model = "", string Language = "th")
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
        _target = directory is null ? "Moxzk.Avalonia.OllamaCloud" :
            "Moxzk.Avalonia.OllamaCloud." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_directory.ToUpperInvariant())));
    }

    public TranslationPreferences Load()
    {
        if (!File.Exists(FilePath)) return new();
        if (new FileInfo(FilePath).Length > 8192) throw new InvalidDataException("ไฟล์ตั้งค่าการแปลมีขนาดไม่ถูกต้อง");
        var value = JsonSerializer.Deserialize<TranslationPreferences>(File.ReadAllBytes(FilePath)) ?? throw new InvalidDataException("อ่านการตั้งค่าการแปลไม่ได้");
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
                await AtomicFile.WriteAsync(FilePath, (stream, token) => JsonSerializer.SerializeAsync(stream, preferences, cancellationToken: token), cancellationToken);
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
        if (value.Model is null || value.Model.Length > 256 || value.Model.Any(char.IsControl) ||
            value.Model.Any(char.IsWhiteSpace) || value.Language is null || !TranslationPreferences.Languages.ContainsKey(value.Language))
            throw new InvalidDataException("การตั้งค่าโมเดลหรือภาษาแปลไม่ถูกต้อง");
    }
}

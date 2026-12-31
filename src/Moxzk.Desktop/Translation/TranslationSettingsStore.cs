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
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private bool _useStoredProfileInDevelopment;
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

    private readonly Func<string, string?> _readCredential = WindowsCredentials.Get;
    private readonly Action<string, string?> _writeCredential = WindowsCredentials.Set;

    internal TranslationSettingsStore(string directory, Func<string, string?> read, Action<string, string?> write)
        : this(directory)
    {
        _readCredential = read;
        _writeCredential = write;
    }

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

    internal Guid EffectiveProfileId(Guid savedProfile) =>
        UsesDevelopmentKey && !_useStoredProfileInDevelopment ? GoogleApiProfile.Development.Id : savedProfile;

    internal void SelectProfileForSession(Guid profileId) =>
        _useStoredProfileInDevelopment = profileId != GoogleApiProfile.Development.Id;

    private string CredentialTarget(Guid profileId) => profileId == Guid.Empty ? _target : $"{_target}.Profile.{profileId:N}";
    private Guid SavedProfileId() => File.Exists(SettingsPath) ? LoadApplication().ActiveGoogleProfileId : Guid.Empty;

    public string? ReadKey(Guid? profileId = null)
    {
        profileId ??= UsesDevelopmentKey && !_useStoredProfileInDevelopment
            ? GoogleApiProfile.Development.Id : SavedProfileId();
        if (profileId != GoogleApiProfile.Development.Id) return _readCredential(CredentialTarget(profileId.Value));
        if (!UsesDevelopmentKey) return null;
        var key = Environment.GetEnvironmentVariable(DevelopmentKeyVariable)!.Trim();
        if (key.Length > 1024 || key.Any(c => c < '!' || c > '~'))
            throw new InvalidDataException("API key สำหรับทดสอบมีรูปแบบไม่ถูกต้อง");
        return key;
    }
    public void DeleteKey(Guid? profileId = null)
    {
        var id = profileId ?? SavedProfileId();
        if (id != GoogleApiProfile.Development.Id) _writeCredential(CredentialTarget(id), null);
    }

    public Task SaveAsync(TranslationPreferences preferences, string? newKey, CancellationToken cancellationToken = default)
    {
        var current = LoadApplication();
        var readingLevel = GoogleApiClient.ThinkingLevels(current.ReadingModel.Length == 0 ? preferences.Model : current.ReadingModel).Contains(current.ReadingThinking)
            ? current.ReadingThinking : "default";
        return SaveApplicationAsync(current with { Google = preferences, ReadingThinking = readingLevel }, newKey, cancellationToken);
    }

    public Task SaveApplicationAsync(AppPreferences preferences, string? newKey, CancellationToken cancellationToken = default) =>
        SaveProfilesAsync(preferences, string.IsNullOrWhiteSpace(newKey) ? new Dictionary<Guid, string>() :
            new Dictionary<Guid, string> { [preferences.ActiveGoogleProfileId] = newKey }, cancellationToken);

    internal async Task SaveProfilesAsync(AppPreferences preferences, IReadOnlyDictionary<Guid, string> keys,
        CancellationToken cancellationToken = default, IReadOnlySet<Guid>? deletedKeys = null)
    {
        preferences.Validate();
        var updates = keys.Select(p => (Id: p.Key, Key: p.Value.Trim())).ToArray();
        if (updates.Any(p => p.Key.Length is 0 or > 1024 || p.Key.Any(c => c < '!' || c > '~') ||
            !preferences.GoogleProfiles.Any(profile => profile.Id == p.Id)))
            throw new InvalidDataException("รูปแบบ API key หรือโปรไฟล์ไม่ถูกต้อง");
        var changes = updates.ToDictionary(p => p.Id, p => (string?)p.Key);
        if (deletedKeys is not null)
            foreach (var id in deletedKeys)
            {
                if (id == GoogleApiProfile.Development.Id) throw new InvalidDataException("ลบคีย์ทดสอบไม่ได้");
                changes.TryAdd(id, null); // A replacement typed after staging deletion wins.
            }
        await _saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(async () =>
            {
                var previous = new List<(string Target, string? Key)>();
                try
                {
                    foreach (var (id, key) in changes)
                    {
                        var target = CredentialTarget(id);
                        var oldKey = _readCredential(target);
                        if (oldKey == key) continue;
                        _writeCredential(target, key);
                        previous.Add((target, oldKey));
                    }
                    Directory.CreateDirectory(_directory);
                    await AtomicFile.WriteAsync(SettingsPath, (stream, token) => JsonSerializer.SerializeAsync(stream,
                        preferences, SettingsJson, token), cancellationToken);
                }
                catch
                {
                    for (var i = previous.Count - 1; i >= 0; i--)
                        _writeCredential(previous[i].Target, previous[i].Key);
                    throw;
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally { _saveGate.Release(); }
    }

}

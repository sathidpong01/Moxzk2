using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;
using Moxzk.Desktop.Persistence;

namespace Moxzk.Desktop.Ocr;

internal sealed record OcrAsset(
    [property: JsonPropertyName("file")] string File,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("hash")] string Hash);

internal static class AutoOcrModels
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) }) { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly SemaphoreSlim DownloadGate = new(1, 1);
    internal static readonly OcrAsset[] Assets = LoadCatalog();
    private static readonly OcrAsset[] JapaneseAssets = Assets.Where(a => a.File.StartsWith("manga-ocr-mobile-", StringComparison.Ordinal)).ToArray();
    static AutoOcrModels() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("Moxzk-Avalonia/2.5");
    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moxzk", "Avalonia", "models", "auto-ocr-v1");
    public static long DownloadBytes => Assets.Sum(a => a.Size);
    public static int InstalledFiles => Assets.Count(a => HasSize(Path.Combine(DirectoryPath, a.File), a.Size));
    public static bool Installed => InstalledFiles == Assets.Length;
    public static bool ClassifierInstalled => Assets.Take(2).All(a => HasSize(Path.Combine(DirectoryPath, a.File), a.Size));
    internal static bool JapaneseInstalled => JapaneseAssets.All(a => HasSize(Path.Combine(DirectoryPath, a.File), a.Size));
    internal static bool ChineseInstalled => ForBucket("ch").All(a => HasSize(Path.Combine(DirectoryPath, a.File), a.Size));
    private static OcrAsset[] LoadCatalog()
    {
        using var stream = typeof(AutoOcrModels).Assembly.GetManifestResourceStream("Moxzk.Desktop.Ocr.ModelCatalog.json") ?? throw new InvalidDataException("Missing OCR model catalog.");
        return JsonSerializer.Deserialize<OcrAsset[]>(stream) ?? throw new InvalidDataException("Invalid OCR model catalog.");
    }
    private static bool HasSize(string path, long size) => File.Exists(path) && new FileInfo(path).Length == size;
    internal static string? Bucket(string script) => script.Replace("_vert", "", StringComparison.Ordinal).Replace("-dn", "", StringComparison.Ordinal) switch
    {
        "Latin" or "Vietnamese" or "Fraktur" => "latin", "HanS" or "HanT" or "Japanese" or "Common" => "ch", "Hangul" => "korean",
        "Cyrillic" => "cyrillic", "Thai" => "th", "Greek" => "el", "Arabic" => "arabic",
        "Devanagari" => "devanagari", "Tamil" => "ta", "Telugu" => "te", _ => null
    };
    internal static OcrAsset[] ForBucket(string? bucket) => bucket is null ? Assets[..2] : bucket == "latin" ? [] :
        bucket == "ja" ? JapaneseAssets :
        [Assets.Single(a => a.File == bucket + "_PP-OCRv5_rec_mobile.onnx"), Assets.Single(a => a.File == (bucket == "ch" ? "ppocrv5_dict.txt" : $"ppocrv5_{bucket}_dict.txt"))];
    public static Task EnsureAllAsync(IProgress<string>? progress, CancellationToken token) => EnsureAsync(Assets, progress, token);
    internal static Task EnsureClassifierAsync(CancellationToken token) => EnsureAsync(Assets[..2], null, token);
    internal static Task EnsureBucketAsync(string bucket, CancellationToken token) => EnsureAsync(ForBucket(bucket), null, token);
    private static async Task EnsureAsync(OcrAsset[] files, IProgress<string>? progress, CancellationToken token)
    {
        await DownloadGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(DirectoryPath);
            var licensePath = Path.Combine(DirectoryPath, "Apache-2.0.txt");
            if (!File.Exists(licensePath))
            {
                var license = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Assets", "Ocr.LICENSE.txt"), token).ConfigureAwait(false);
                await AtomicFile.WriteAsync(licensePath, (output, ct) => output.WriteAsync(license, ct).AsTask(), token).ConfigureAwait(false);
            }
            var noticePath = Path.Combine(DirectoryPath, "NOTICE.txt");
            const string japaneseAttribution = "Manga OCR Mobile: ogkalu, Apache-2.0.";
            var installingJapanese = ReferenceEquals(files, JapaneseAssets) || ReferenceEquals(files, Assets);
            if (!File.Exists(noticePath) || installingJapanese && !File.ReadAllText(noticePath).Contains(japaneseAttribution, StringComparison.Ordinal))
            {
                var notice = Encoding.UTF8.GetBytes($"Optional Moxzk automatic OCR models.\nPP-OCRv5: PaddlePaddle/PaddleOCR and RapidAI/RapidOCR, Apache-2.0.\nOSD LSTM: Tesseract OSD, converted to ONNX by ogkalu; Apache-2.0 Tesseract/tessdata.\n{japaneseAttribution}\nClassifier preprocessing follows the project's Python reference and Tesseract's black/white normalization. Arabic logical-order conversion follows PaddleOCR's decoder.\nModels are unmodified. Pinned sources and hashes: Moxzk Ocr/ModelCatalog.json.\nhttps://github.com/PaddlePaddle/PaddleOCR\nhttps://github.com/RapidAI/RapidOCR\nhttps://github.com/tesseract-ocr/tessdata\nhttps://huggingface.co/ogkalu/image-script-identification\nhttps://huggingface.co/ogkalu/manga-ocr-mobile\n");
                await AtomicFile.WriteAsync(noticePath, (output, ct) => output.WriteAsync(notice, ct).AsTask(), token).ConfigureAwait(false);
            }
            for (var i = 0; i < files.Length; i++)
            {
                var asset = files[i]; token.ThrowIfCancellationRequested();
                progress?.Report($"เตรียมตัวอ่านอัตโนมัติ {i + 1}/{files.Length}");
                if (await VerifyAsync(asset, DirectoryPath, token).ConfigureAwait(false)) continue;
                using var response = await Http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength is { } size && size != asset.Size) throw new InvalidDataException("Unexpected OCR model size.");
                await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                await InstallAsync(asset, input, DirectoryPath, token).ConfigureAwait(false);
            }
        }
        finally { DownloadGate.Release(); }
    }
    internal static async Task<bool> VerifyAsync(OcrAsset asset, string directory, CancellationToken token)
    {
        var path = Path.Combine(directory, asset.File);
        if (!HasSize(path, asset.Size)) return false;
        await using var input = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(input, token).ConfigureAwait(false)).Equals(asset.Hash, StringComparison.OrdinalIgnoreCase);
    }
    internal static Task InstallAsync(OcrAsset asset, Stream input, string directory, CancellationToken token)
    {
        Directory.CreateDirectory(directory);
        return AtomicFile.WriteAsync(Path.Combine(directory, asset.File), async (output, ct) =>
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920]; long total = 0; int count;
            while ((count = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += count;
                if (total > asset.Size) throw new InvalidDataException("OCR model is too large.");
                hash.AppendData(buffer, 0, count); await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            }
            if (total != asset.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(asset.Hash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("OCR model verification failed.");
        }, token);
    }
}

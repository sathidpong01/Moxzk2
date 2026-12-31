using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Moxzk.Desktop.Persistence;

namespace Moxzk.Desktop.Processing.Gpu;

internal sealed record GpuPackage(string Name, string Url, long Bytes, string Hash, string[] Files, string Prefix = "");
internal sealed record GpuAddonReceipt(string Version, Dictionary<string, string> Files);

internal static class GpuAddon
{
    public const string Version = "ort1.29-cuda13-cudnn9.16-1";
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moxzk", "Avalonia", "gpu");
    public static string InstalledPath => Path.Combine(Root, Version);
    internal static readonly GpuPackage[] Packages =
    [
        new("ONNX Runtime", "https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime.gpu.windows/1.29.0/microsoft.ml.onnxruntime.gpu.windows.1.29.0.nupkg", 140996553,
            "B9EBF51477BE65146C1268D69EAECC2F8C81564340ED7197D42A7B75C1D4EDF7", ["onnxruntime.dll", "onnxruntime_providers_shared.dll", "onnxruntime_providers_cuda.dll"], "runtimes/win-x64/native/"),
        new("cuDNN", "https://developer.download.nvidia.com/compute/cudnn/redist/cudnn/windows-x86_64/cudnn-windows-x86_64-9.16.0.29_cuda13-archive.zip", 335375136,
            "606C405A46E55BEC01BE8DD81092D238900F4028FEE10A7ED1BC32CD5E23714E", ["cudnn64_9.dll", "cudnn_adv64_9.dll", "cudnn_cnn64_9.dll", "cudnn_engines_precompiled64_9.dll", "cudnn_engines_runtime_compiled64_9.dll", "cudnn_graph64_9.dll", "cudnn_heuristic64_9.dll", "cudnn_ops64_9.dll"]),
        new("cuBLAS", "https://developer.download.nvidia.com/compute/cuda/redist/libcublas/windows-x86_64/libcublas-windows-x86_64-13.1.0.3-archive.zip", 403672823,
            "4AC4847BBE4F7709B244956FCFC32197A2954EE70B155CB67EEBD9EE26F7E339", ["cublas64_13.dll", "cublasLt64_13.dll"]),
        new("CUDA Runtime", "https://developer.download.nvidia.com/compute/cuda/redist/cuda_cudart/windows-x86_64/cuda_cudart-windows-x86_64-13.0.96-archive.zip", 2873447,
            "A2ED875F9997AA24904FB70CC9DB3ACD9308433CDE99BC8E63EC1271C9DA31B4", ["cudart64_13.dll"])
    ];
    internal static IEnumerable<string> InstalledNames => Packages.SelectMany(package =>
        package.Files.Concat(Enumerable.Range(0, 10).Select(i => $"{package.Name.Replace(' ', '-')}-license-{i}.txt")))
        .Append("runtime.json");

    internal static void Remove(Action delete)
    {
        if (!InstallGate.Wait(0)) throw new IOException("กำลังติดตั้งชุด GPU");
        try { GpuAcceleration.WithWorkerStopped(delete, removingAddon: true); }
        finally { InstallGate.Release(); }
    }

    public static long DownloadBytes => Packages.Sum(p => p.Bytes);
    public static bool Installed => File.Exists(Path.Combine(InstalledPath, "runtime.json"));
    private static readonly SemaphoreSlim InstallGate = new(1, 1);
    private static readonly HttpClient Download = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20), PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromMinutes(30) };
    public static async Task InstallAsync(IProgress<string>? progress, CancellationToken token, string? root = null,
        Func<GpuPackage, CancellationToken, Task<Stream>>? source = null, GpuPackage[]? packages = null)
    {
        root = Path.GetFullPath(root ?? Root); packages ??= Packages;
        await InstallGate.WaitAsync(token).ConfigureAwait(false);
        var staging = Path.Combine(root, ".install-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("GPU directory must not be a link.");
            Directory.CreateDirectory(staging);
            var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var package in packages)
            {
                token.ThrowIfCancellationRequested(); progress?.Report($"กำลังโหลด {package.Name}");
                var archive = Path.Combine(staging, "download.zip");
                using (var input = source is null ? await Download.GetStreamAsync(package.Url, token).ConfigureAwait(false) : await source(package, token).ConfigureAwait(false))
                await using (var output = File.Create(archive))
                using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
                {
                    var buffer = new byte[81920]; long length = 0; int read;
                    var progressClock = System.Diagnostics.Stopwatch.StartNew();
                    while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        length += read; if (length > package.Bytes) throw new InvalidDataException("GPU download exceeds pinned size.");
                        hash.AppendData(buffer, 0, read); await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                        if (progressClock.ElapsedMilliseconds >= 150 || length == package.Bytes)
                        { progress?.Report($"{package.Name} · {length / 1048576} / {package.Bytes / 1048576} MiB"); progressClock.Restart(); }
                    }
                    if (length != package.Bytes || Convert.ToHexString(hash.GetHashAndReset()) != package.Hash) throw new InvalidDataException("GPU download checksum mismatch.");
                }
                await Task.Run(() => Extract(archive, staging, package, hashes, token), token).ConfigureAwait(false);
                File.Delete(archive);
            }
            await File.WriteAllTextAsync(Path.Combine(staging, "runtime.json"), JsonSerializer.Serialize(new GpuAddonReceipt(Version, hashes)), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var destination = Path.Combine(root, Version);
            var backup = Path.Combine(root, ".previous-" + Guid.NewGuid().ToString("N"));
            if (Directory.Exists(destination)) Directory.Move(destination, backup);
            try { Directory.Move(staging, destination); }
            catch { if (Directory.Exists(backup)) Directory.Move(backup, destination); throw; }
            if (Directory.Exists(backup)) SafeDelete(root, backup);
        }
        finally { if (Directory.Exists(staging)) SafeDelete(root, staging); InstallGate.Release(); }
    }
    private static void Extract(string archive, string target, GpuPackage package, Dictionary<string, string> hashes, CancellationToken token)
    {
        using var zip = ZipFile.OpenRead(archive);
        foreach (var file in package.Files)
        {
            token.ThrowIfCancellationRequested();
            var entry = zip.Entries.SingleOrDefault(e => e.Name == file && (package.Prefix.Length > 0 ? e.FullName.StartsWith(package.Prefix, StringComparison.Ordinal) : e.FullName.Contains("/bin/", StringComparison.Ordinal)));
            if (entry is null || entry.Length is < 1 or > 1024L * 1024 * 1024) throw new InvalidDataException("Incomplete GPU package.");
            var outputPath = Path.Combine(target, file);
            if (Path.GetFileName(file) != file || hashes.ContainsKey(file)) throw new InvalidDataException("Invalid GPU file name.");
            using (var input = entry.Open()) using (var output = File.Create(outputPath))
            {
                var buffer = new byte[81920]; int read;
                while ((read = input.Read(buffer)) > 0) { token.ThrowIfCancellationRequested(); output.Write(buffer, 0, read); }
            }
            using var stream = File.OpenRead(outputPath); hashes.Add(file, Convert.ToHexString(SHA256.HashData(stream)));
        }
        // Preserve publisher license notices without extracting arbitrary archive paths.
        var licenses = zip.Entries.Where(e => e.Name.Contains("LICENSE", StringComparison.OrdinalIgnoreCase) || e.Name.StartsWith("EULA", StringComparison.OrdinalIgnoreCase)).Take(10).ToArray();
        for (var i = 0; i < licenses.Length; i++)
            if (licenses[i].Length is > 0 and < 1024 * 1024) licenses[i].ExtractToFile(Path.Combine(target, package.Name.Replace(' ', '-') + "-license-" + i + ".txt"), true);
    }
    public static async Task<bool> VerifyAsync(string? directory = null, CancellationToken token = default)
    {
        directory = Path.GetFullPath(directory ?? InstalledPath);
        try
        {
            return await Task.Run(() =>
            {
                var receiptPath = Path.Combine(directory, "runtime.json");
                if (!File.Exists(receiptPath) || new FileInfo(receiptPath).Length > 32768) return false;
                var receipt = JsonSerializer.Deserialize<GpuAddonReceipt>(File.ReadAllText(receiptPath));
                var files = Packages.SelectMany(p => p.Files).ToArray();
                if (receipt is null || receipt.Version != Version || receipt.Files is null || receipt.Files.Count != files.Length || files.Any(f => !receipt.Files.ContainsKey(f))) return false;
                foreach (var name in files)
                {
                    token.ThrowIfCancellationRequested(); var path = Path.Combine(directory, name);
                    if (!string.Equals(VerifiedFile.TryGetHash(path), receipt.Files[name], StringComparison.OrdinalIgnoreCase)) return false;
                }
                return true;
            }, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException) { return false; }
    }
    private static void SafeDelete(string root, string path)
    {
        var resolved = Path.GetFullPath(path);
        if (!resolved.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
            File.GetAttributes(resolved).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Unsafe GPU cleanup path.");
        Directory.Delete(resolved, true);
    }
}

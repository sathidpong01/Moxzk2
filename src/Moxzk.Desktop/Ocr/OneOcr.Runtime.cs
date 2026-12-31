using System.Diagnostics;

namespace Moxzk.Desktop.Ocr;

internal static partial class OneOcr
{
    private const string TempPrefix = "moxzk-oneocr-";
    private static readonly string[] RuntimeFiles = ["oneocr.dll", "oneocr.onemodel", "onnxruntime.dll"];
    private static FileInfo[]? _verifiedFiles;

    // Session creation is serialized by Gate. Recheck the package before reusing the parent's verification.
    private static async Task PrepareRuntimeAsync(string directory, CancellationToken token)
    {
        if (_verifiedFiles is not { } files || files.Any(file =>
            new FileInfo(file.FullName) is not { Exists: true } current ||
            current.Length != file.Length || current.LastWriteTimeUtc != file.LastWriteTimeUtc))
        {
            var source = await VerifySourceAsync(token).ConfigureAwait(false);
            files = RuntimeFiles.Select(name => new FileInfo(Path.Combine(source, name))).ToArray();
            if (files.Any(file => !file.Exists)) throw new IOException("Missing OneOCR runtime.");
            _verifiedFiles = files;
        }
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            File.Copy(file.FullName, Path.Combine(directory, file.Name));
        }
    }

    private static bool IsRuntime(string root, string directory)
    {
        var info = new DirectoryInfo(directory);
        if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
            !string.Equals(info.Parent?.FullName, Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), StringComparison.OrdinalIgnoreCase) ||
            !info.Name.StartsWith(TempPrefix, StringComparison.Ordinal)) return false;
        var suffix = info.Name[TempPrefix.Length..];
        return suffix.Length == 12 && suffix[8] == '.' &&
            suffix.Remove(8, 1).All(char.IsAsciiLetterOrDigit);
    }

    internal static void SweepStale(string root)
    {
        try
        {
            foreach (var path in Directory.EnumerateDirectories(root, TempPrefix + "*"))
                if (Directory.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-1))
                    TryRemoveRuntime(root, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static void TryRemoveRuntime(string root, string directory)
    {
        try
        {
            if (!IsRuntime(root, directory)) return;
            var files = new DirectoryInfo(directory).GetFileSystemInfos();
            if (files.Any(file => (file.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0 ||
                !RuntimeFiles.Contains(file.Name) && file.Name != "worker.lock")) return;
            // Also protect older workers which had no lock. Never partially remove an in-use model.
            foreach (var file in files)
                using (File.Open(file.FullName, FileMode.Open, FileAccess.Read, FileShare.None)) { }
            foreach (var file in files) file.Delete();
            Directory.Delete(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    internal static async Task<int> RunWorkerAsync(string directory)
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("MOXZK_ONEOCR_PARENT"), out var id) ||
            id <= 0 || id == Environment.ProcessId || !IsRuntime(Path.GetTempPath(), directory)) return 2;
        try
        {
            using var parent = Process.GetProcessById(id);
            if (parent.HasExited || !string.Equals(parent.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))
                return 2;
            using var lease = File.Open(Path.Combine(directory, "worker.lock"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var exited = parent.WaitForExitAsync();
            var work = Task.Run(() => RunEngineAsync(directory, exited));
            if (await Task.WhenAny(work, exited).ConfigureAwait(false) == exited &&
                await Task.WhenAny(work, Task.Delay(5000)).ConfigureAwait(false) != work)
                return 2; // Native call wedged. The next session can sweep after the OS releases the DLLs.
            return await work.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException or
            System.ComponentModel.Win32Exception or UnauthorizedAccessException) { return 2; }
        finally { TryRemoveRuntime(Path.GetTempPath(), directory); }
    }
}

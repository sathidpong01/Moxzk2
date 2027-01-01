using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Processing.Gpu;

namespace Moxzk.Desktop.Settings;

internal enum StorageItem { Detector, Clean, AutoOcr, Gpu, Workflows }

internal sealed class LocalStorage(string directory)
{
    private readonly string _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));

    // The settings directory may be an isolated fixture. Never resolve deletions against a global model path.
    internal static string Child(string parent, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name != Path.GetFileName(name) ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new IOException("ชื่อไฟล์ไม่ถูกต้อง");
        var path = Path.Combine(parent, name);
        if (File.Exists(path) || Directory.Exists(path))
            RejectLink(path);
        return path;
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("ไม่จัดการไฟล์หรือโฟลเดอร์ที่เป็นลิงก์");
    }

    private (string Folder, IEnumerable<string> Names) Installation(StorageItem item)
    {
        var models = item == StorageItem.Gpu ? Child(_root, "gpu") : Child(_root, "models");
        return item switch
        {
            StorageItem.Detector => (models, [Path.GetFileName(LocalDetection.ModelPath)]),
            StorageItem.Clean => (models, [Path.GetFileName(LocalClean.ModelPath), Path.GetFileName(TextSegmenter.ModelPath)]),
            StorageItem.AutoOcr => (Child(models, Path.GetFileName(AutoOcrModels.DirectoryPath)), AutoOcrModels.InstalledNames),
            StorageItem.Gpu => (Child(models, GpuAddon.Version), GpuAddon.InstalledNames),
            _ => throw new ArgumentOutOfRangeException(nameof(item))
        };
    }

    private static IEnumerable<string> Files(string folder, IEnumerable<string> names) =>
        names.Select(name => Child(folder, name)).Where(File.Exists);

    internal long Size(StorageItem item)
    {
        if (!Directory.Exists(_root)) return 0;
        RejectLink(_root);
        if (item == StorageItem.Workflows)
        {
            var cache = Child(_root, "workflows");
            if (!Directory.Exists(cache)) return 0;
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            return new DirectoryInfo(cache).EnumerateFiles("*", options).Sum(file => file.Length);
        }
        var (folder, names) = Installation(item);
        return Files(folder, names).Sum(path => new FileInfo(path).Length);
    }

    internal (Dictionary<StorageItem, long?> Sizes, int OcrFiles) Measure()
    {
        var sizes = new Dictionary<StorageItem, long?>();
        foreach (var item in Enum.GetValues<StorageItem>())
        {
            try { sizes[item] = Size(item); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { sizes[item] = null; }
        }
        var installed = 0;
        if (sizes[StorageItem.AutoOcr] > 0)
        {
            try { installed = AutoOcrModels.CountInstalled(Installation(StorageItem.AutoOcr).Folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { sizes[StorageItem.AutoOcr] = null; }
        }
        return (sizes, installed);
    }

    internal async Task RemoveAsync(StorageItem item)
    {
        if (!Directory.Exists(_root)) return;
        RejectLink(_root);
        if (item == StorageItem.Workflows)
        {
            await WorkflowCache.SweepUnsavedAsync(Child(_root, "workflows")).ConfigureAwait(false);
            return;
        }

        void DeleteFiles()
        {
            var (folder, names) = Installation(item);
            // Validate every component before the first deletion. Keep unknown files and shared model directories.
            var paths = Files(folder, names).ToArray();
            foreach (var path in paths) File.Delete(path);
            if (item is StorageItem.AutoOcr or StorageItem.Gpu && Directory.Exists(folder) &&
                !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        }

        switch (item)
        {
            case StorageItem.Gpu:
                GpuAddon.Remove(DeleteFiles);
                break;
            case StorageItem.AutoOcr:
                GpuAcceleration.WithWorkerStopped(() => AutoOcrModels.Remove(DeleteFiles));
                break;
            case StorageItem.Detector:
            case StorageItem.Clean:
                GpuAcceleration.WithWorkerStopped(() =>
                {
                    if (!(item == StorageItem.Detector
                        ? LocalDetection.ReleaseCachedModel()
                        : LocalClean.ReleaseCachedModel() && TextSegmenter.ReleaseCachedModel()))
                        throw new IOException("โมเดลกำลังทำงาน");
                    DeleteFiles();
                });
                break;
            default: throw new ArgumentOutOfRangeException(nameof(item));
        }
    }
}

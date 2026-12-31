using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop.Persistence;

public sealed partial class WorkflowCache
{
    private FileStream? _lease;
    private string LeasePath => Path.Combine(_directory, "session.lock");
    private string PendingMove => Path.Combine(_directory, "save.pending");
    internal bool Unsaved { get; }
    internal long BlobBytes => _blobBytes;

    // A saved project is keyed by a path hash. Never infer temporary ownership
    // from a project name or delete an old hash directory of unknown origin.
    internal WorkflowCache(string root, Guid documentId)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(documentId, Guid.Empty);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _directory = Path.Combine(_root, $"unsaved-{documentId:N}");
        Unsaved = true;
    }

    private static bool Linked(string path) => File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private void CheckDirectory()
    {
        if (Path.GetDirectoryName(_directory) != _root || Linked(_root) || Linked(_directory) ||
            new FileInfo(LeasePath).LinkTarget is not null)
            throw new IOException("ไม่สามารถจัดการโฟลเดอร์ร่างงานที่เป็นลิงก์ได้");
    }

    private void EnsureSession()
    {
        if (_lease is not null) return;
        Directory.CreateDirectory(_directory);
        CheckDirectory();
        _lease = new FileStream(LeasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite);
    }

    public void Dispose() => Interlocked.Exchange(ref _lease, null)?.Dispose();

    internal WorkflowRun? OpenSession()
    {
        if (File.Exists(Path.Combine(_directory, "run.json"))) EnsureSession();
        return Load();
    }

    // A failed Save As must not turn the only review copy into a startup cleanup candidate.
    internal Task ProtectMoveAsync() => Unsaved
        ? File.WriteAllBytesAsync(PendingMove, [])
        : Task.CompletedTask;

    private static void KeepPayload(HashSet<string> keep, WorkflowPayload payload)
    {
        foreach (var reading in payload.Readings) keep.Add(reading.PreviewHash);
        foreach (var clean in payload.Clean)
        {
            keep.Add(clean.ImageHash);
            keep.Add(clean.MaskHash);
            keep.Add(clean.PatchHash);
            keep.Add(clean.PreviewHash);
        }
    }

    private static void KeepRun(HashSet<string> keep, HashSet<string> drafts, WorkflowRun run)
    {
        keep.UnionWith(run.Artwork.Values);
        foreach (var job in run.Jobs)
        {
            keep.Add(job.ArtworkStamp);
            if (job.DraftHash.Length > 0) drafts.Add(job.DraftHash);
            if (job.Draft is { } pending) KeepPayload(keep, pending);
        }
    }

    // Snapshot mutable job fields on the caller's thread. Only prune at a boundary
    // where no step is assembling a payload from individual PutAsync calls.
    public Task PruneUnusedBlobsAsync(WorkflowRun? activeRun)
    {
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var drafts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (activeRun is not null) KeepRun(keep, drafts, activeRun);
        return MaintainAsync(() =>
        {
            // A failed checkpoint can leave a different, still recoverable run on disk.
            if (Load() is { } saved) KeepRun(keep, drafts, saved);
            foreach (var hash in drafts)
            {
                keep.Add(hash);
                KeepPayload(keep, ReadPayload(hash));
            }
            _blobBytes = -1;
            long remaining = 0;
            foreach (var file in new DirectoryInfo(_directory).EnumerateFiles("*.blob"))
            {
                var hash = Path.GetFileNameWithoutExtension(file.Name);
                if (hash.Length == 64 && ValidHash(hash) && !keep.Contains(hash)) file.Delete();
                else remaining += file.Length;
            }
            _blobBytes = remaining;
        });
    }

    private Task MaintainAsync(Action action, bool delete = false) => Task.Run(async () =>
    {
        await _write.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!Directory.Exists(_directory)) return;
            CheckDirectory();
            bool attached = _lease is not null;
            Dispose();
            try
            {
                // Another window may still need blobs no longer in run.json.
                FileStream exclusive;
                try { exclusive = new(LeasePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
                catch (IOException) { return; }
                using (exclusive)
                {
                    if (Directory.EnumerateFileSystemEntries(_directory).Any(Linked)) return;
                    action();
                }
                if (delete)
                {
                    File.Delete(LeasePath);
                    Directory.Delete(_directory);
                    _blobBytes = 0;
                }
            }
            finally { if (!delete && attached) EnsureSession(); }
        }
        finally { _write.Release(); }
    });

    internal Task DeleteDirectoryAsync()
    {
        if (!Unsaved) throw new InvalidOperationException("ลบได้เฉพาะแคชงานที่ยังไม่บันทึก");
        return MaintainAsync(() =>
        {
            foreach (var file in Directory.EnumerateFiles(_directory))
            {
                var name = Path.GetFileName(file);
                if (name is "run.json" or "save.pending" || name.EndsWith(".blob", StringComparison.Ordinal) &&
                    name.Length == 69 && ValidHash(name[..64])) File.Delete(file);
            }
        }, delete: true);
    }

    internal static async Task SweepUnsavedAsync(string root)
    {
        try
        {
            if (!Directory.Exists(root) || Linked(root)) return;
            foreach (var path in Directory.EnumerateDirectories(root, "unsaved-*"))
            {
                if (!Guid.TryParseExact(Path.GetFileName(path).AsSpan("unsaved-".Length), "N", out var id) ||
                    id == Guid.Empty) continue;
                using var cache = new WorkflowCache(root, id);
                try
                {
                    if (!Linked(path) && File.Exists(cache.LeasePath) && !File.Exists(cache.PendingMove) &&
                        Directory.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddDays(-7))
                        await cache.DeleteDirectoryAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}

using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop.Persistence;

internal sealed record RecoveryEntry(Guid SessionId, string FileName, DateTime UpdatedUtc, long Length)
{
    public string Label => $"{Path.GetFileNameWithoutExtension(FileName)} · {UpdatedUtc.ToLocalTime():g} · {Length / 1048576d:0.0} MB";
}

internal sealed class RecoverySession : IAsyncDisposable
{
    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moxzk", "Avalonia", "recovery");
    private readonly SemaphoreSlim _write = new(1);
    private FileStream? _lease;
    public string CheckpointPath { get; }
    public Guid Id { get; }
    private RecoverySession(string root, Guid id, string fileName, FileStream lease)
    { Id = id; CheckpointPath = Path.Combine(Path.GetFullPath(root), id.ToString("N"), fileName); _lease = lease; }

    public static RecoverySession Create(string root, string title)
    {
        var id = Guid.NewGuid(); var directory = Path.Combine(Path.GetFullPath(root), id.ToString("N"));
        Directory.CreateDirectory(directory);
        var invalid = Path.GetInvalidFileNameChars();
        var name = string.Concat(Path.GetFileNameWithoutExtension(title).Where(c => !invalid.Contains(c)).Take(80)).Trim().TrimEnd('.');
        var lease = new FileStream(Path.Combine(directory, "session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        return new(root, id, "Recovery-" + (name.Length == 0 ? "Untitled" : name) + ProjectFile.PrimaryExtension, lease);
    }

    public static RecoverySession? Claim(string root, RecoveryEntry entry)
    {
        if (entry.SessionId == Guid.Empty || Path.GetFileName(entry.FileName) != entry.FileName || !ProjectFile.IsSupportedExtension(entry.FileName))
            throw new ArgumentException("Invalid recovery entry.", nameof(entry));
        var directory = Path.Combine(Path.GetFullPath(root), entry.SessionId.ToString("N"));
        if (!Directory.Exists(directory) || File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) return null;
        FileStream lease;
        try { lease = new(Path.Combine(directory, "session.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return null; }
        var session = new RecoverySession(root, entry.SessionId, entry.FileName, lease);
        if (File.Exists(session.CheckpointPath) && !File.GetAttributes(session.CheckpointPath).HasFlag(FileAttributes.ReparsePoint)) return session;
        lease.Dispose(); return null;
    }

    public static RecoveryEntry[] FindAbandoned(string root)
    {
        if (!Directory.Exists(root)) return [];
        var entries = new List<RecoveryEntry>();
        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "N", out var id) || id == Guid.Empty) continue;
            try
            {
                if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint)) continue;
                var lockPath = Path.Combine(directory, "session.lock");
                if (new FileInfo(lockPath).LinkTarget is not null) continue;
                using var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                if (!Directory.EnumerateFileSystemEntries(directory).Any(path => path != lockPath))
                {
                    lease.Dispose();
                    File.Delete(lockPath);
                    Directory.Delete(directory);
                    continue;
                }
                entries.AddRange(Directory.EnumerateFiles(directory, "*")
                    .Where(ProjectFile.IsSupportedExtension)
                    .Select(path => new FileInfo(path))
                    .Where(file => !file.Attributes.HasFlag(FileAttributes.ReparsePoint)).Select(file => new RecoveryEntry(id, file.Name, file.LastWriteTimeUtc, file.Length)));
            }
            catch (IOException) { /* Leave unavailable sessions intact. */ }
            catch (UnauthorizedAccessException) { /* Another account may own the session. */ }
        }
        return [.. entries.OrderByDescending(entry => entry.UpdatedUtc)];
    }

    public async Task SaveAsync(ProjectSnapshot snapshot, CancellationToken token = default)
    {
        await _write.WaitAsync(token).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_lease is null, this);
            await ProjectFile.SaveAsync(CheckpointPath, snapshot, token).ConfigureAwait(false);
        }
        finally { _write.Release(); }
    }

    public async Task DiscardAsync()
    {
        await _write.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_lease is null, this);
            File.Delete(CheckpointPath);
            _lease.Dispose(); _lease = null;
            var directory = Path.GetDirectoryName(CheckpointPath)!;
            File.Delete(Path.Combine(directory, "session.lock"));
            try { Directory.Delete(directory); }
            catch (IOException) { /* Retain any unexpected files. */ }
        }
        finally { _write.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        await _write.WaitAsync().ConfigureAwait(false);
        try { _lease?.Dispose(); _lease = null; }
        finally { _write.Release(); }
    }
}

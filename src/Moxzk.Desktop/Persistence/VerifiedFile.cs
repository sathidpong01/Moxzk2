using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Moxzk.Desktop.Persistence;

internal static class VerifiedFile
{
    private readonly record struct Stamp(long Length, long LastWriteTicks, string Hash);
    private static readonly ConcurrentDictionary<string, Stamp> Cache = new(StringComparer.OrdinalIgnoreCase);

    internal static string? TryGetHash(string path, long? expectedSize = null)
    {
        var full = Path.GetFullPath(path);
        var info = new FileInfo(full);
        if (!info.Exists || expectedSize is { } expected && info.Length != expected)
        {
            Cache.TryRemove(full, out _);
            return null;
        }
        var ticks = info.LastWriteTimeUtc.Ticks;
        if (Cache.TryGetValue(full, out var cached) && cached.Length == info.Length && cached.LastWriteTicks == ticks)
            return cached.Hash;
        using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var hash = Convert.ToHexString(SHA256.HashData(stream));
        Cache[full] = new Stamp(info.Length, ticks, hash);
        return hash;
    }

    internal static bool Verify(string path, long expectedSize, string expectedHash) =>
        string.Equals(TryGetHash(path, expectedSize), expectedHash, StringComparison.OrdinalIgnoreCase);

    internal static async Task InstallAsync(
        string path,
        long expectedSize,
        string expectedHash,
        Stream input,
        IProgress<double>? progress,
        string sizeError,
        string hashError,
        Func<string, Exception> errorFactory,
        CancellationToken token)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        await AtomicFile.WriteAsync(full, async (stream, ct) =>
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long total = 0;
            int read;
            while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > expectedSize) throw errorFactory(sizeError);
                hash.AppendData(buffer, 0, read);
                await stream.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                progress?.Report(total / (double)expectedSize);
            }
            if (total != expectedSize || !Convert.ToHexString(hash.GetHashAndReset()).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                throw errorFactory(hashError);
        }, token).ConfigureAwait(false);

        var info = new FileInfo(full);
        if (info.Exists && info.Length == expectedSize)
            Cache[full] = new Stamp(info.Length, info.LastWriteTimeUtc.Ticks, expectedHash.ToUpperInvariant());
    }
}

using System.Security.Cryptography;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Persistence;

namespace Moxzk.Smoke;

internal static class CleanResourceChecks
{
    private sealed class Model : IDisposable
    {
        public int Disposals;
        public void Dispose() => Interlocked.Increment(ref Disposals);
    }

    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }

    public static void Run()
    {
        using var cache = new SerializedModel<Model>();
        var first = new Model(); var second = new Model(); var creates = 0;
        Model Create() { creates++; return first; }
        cache.Run("one", Create, _ => 0, default);
        cache.Run("one", Create, _ => 0, default);
        Check(creates == 1 && first.Disposals == 0, "Repeated requests reloaded a native model.");
        try { cache.Run<int>("one", Create, _ => throw new OperationCanceledException(), default); }
        catch (OperationCanceledException) { }
        cache.Run("one", Create, _ => 0, default);
        Check(creates == 1, "A cancelled request poisoned the shared model.");

        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim();
        var active = Task.Run(() => cache.Run("one", Create, model =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Resource test was not released.");
            Check(model.Disposals == 0, "An active model was disposed.");
            return 42;
        }, default));
        Check(entered.Wait(TimeSpan.FromSeconds(10)), "Native request did not enter.");
        try
        {
            using var cancellation = new CancellationTokenSource();
            var queued = Task.Run(() => cache.Run<int>("one", Create, _ => throw new InvalidOperationException("Cancelled waiter ran."), cancellation.Token));
            cancellation.Cancel();
            try { queued.GetAwaiter().GetResult(); throw new InvalidOperationException("Cancelled waiter completed."); }
            catch (OperationCanceledException) { }
            Check(!active.IsCompleted && first.Disposals == 0, "Cancelling a waiter terminated another request.");
        }
        finally { release.Set(); }
        Check(active.GetAwaiter().GetResult() == 42, "Active request changed after waiter cancellation.");

        Check(cache.TryReleaseCache() && first.Disposals == 1, "Idle cache eviction did not release the model.");
        var replacement = new Model();
        cache.Run("one", () => replacement, _ => 0, default);
        Check(replacement.Disposals == 0, "Eviction permanently disabled the cache.");

        try { cache.Run<int>("two", () => throw new IOException("Missing model"), _ => 0, default); }
        catch (IOException) { }
        Check(first.Disposals == 1 && replacement.Disposals == 1, "Replacing a model leaked the previous native resource.");
        cache.Run("two", () => second, _ => 0, default);
        Check(second.Disposals == 0, "Failed initialization poisoned retry.");

        using var live = new ManualResetEventSlim(); using var finish = new ManualResetEventSlim();
        var closing = Task.Run(() => cache.Run("two", () => second, model =>
        {
            live.Set();
            if (!finish.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Shutdown test was not released.");
            Check(model.Disposals == 0, "Shutdown disposed an in-use native model.");
            return 0;
        }, default));
        Check(live.Wait(TimeSpan.FromSeconds(10)), "Shutdown request did not enter.");
        try { Check(!cache.TryReleaseCache(), "Eviction released a model while in use."); cache.Dispose(); Check(second.Disposals == 0, "Shutdown raced the active request."); }
        finally { finish.Set(); }
        closing.GetAwaiter().GetResult();
        Check(second.Disposals == 1, "Shutdown did not release its native model.");
        try { cache.Run("two", () => second, _ => 0, default); throw new InvalidOperationException("Disposed cache accepted work."); }
        catch (ObjectDisposedException) { }
        CheckVerifiedFile();
        Console.WriteLine("PASS: model reuse/replacement, initialization retry, queued cancellation isolation, nonblocking shutdown disposal and VerifiedFile cache.");
    }

    private static void CheckVerifiedFile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "moxzk-verified-file-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var payload = "moxzk-model-bytes"u8.ToArray();
            var expectedHash = Convert.ToHexString(SHA256.HashData(payload));
            var target = Path.Combine(dir, "model.bin");
            UiPump.Wait(VerifiedFile.InstallAsync(target, payload.Length, expectedHash, new MemoryStream(payload),
                null, "size", "hash", msg => new InvalidDataException(msg), default));
            Check(VerifiedFile.Verify(target, payload.Length, expectedHash), "VerifiedFile failed on freshly installed file.");
            Check(VerifiedFile.Verify(target, payload.Length, expectedHash), "VerifiedFile failed on cached file.");
            var bad = Path.Combine(dir, "bad.bin");
            var wrongHashFailed = false;
            try
            {
                UiPump.Wait(VerifiedFile.InstallAsync(bad, payload.Length, new string('0', 64), new MemoryStream(payload),
                    null, "size", "hash", msg => new InvalidDataException(msg), default));
            }
            catch (InvalidDataException) { wrongHashFailed = true; }
            Check(wrongHashFailed && Directory.GetFiles(dir, "*.tmp").Length == 0,
                "VerifiedFile failed to reject a hash mismatch cleanly.");
            File.WriteAllBytes(target, "moxzk-model-tampr"u8.ToArray());
            File.SetLastWriteTimeUtc(target, DateTime.UtcNow.AddMinutes(1));
            Check(!VerifiedFile.Verify(target, payload.Length, expectedHash),
                "VerifiedFile did not invalidate cache after file modification.");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}

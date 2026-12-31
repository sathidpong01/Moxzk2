using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using SkiaSharp;

namespace Moxzk.Desktop.Ocr;

internal sealed class OneOcrSetupException() : OcrException(OneOcr.SetupMessage);

internal static partial class OneOcr
{
    private const int MaxEncodedBytes = 32 * 1024 * 1024;
    internal const string SetupMessage = "เปิด Windows OneOCR ไม่ได้ · ติดตั้งหรืออัปเดต Snipping Tool แล้วลองใหม่ หรือเลือกตัวอ่านในเครื่อง";
    private const string ReadMessage = "Windows OneOCR อ่านกรอบนี้ไม่สำเร็จ · ลองใหม่หรือเปลี่ยนตัวอ่าน";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Session? _session;
    private static bool _stopped;

    internal sealed record Result(string Text, float? AverageConfidence, float? MaxConfidence, float? MinConfidence, string? ColumnAlternative = null);

    private sealed record Reply(string? Text = null, string? Error = null, float? AverageConfidence = null, float? MaxConfidence = null, float? MinConfidence = null, string? ColumnAlternative = null);

    private sealed class Session : IDisposable
    {
        public required Process Process { get; init; }
        public required DirectoryInfo Directory { get; init; }

        public void Kill()
        {
            try { if (!Process.HasExited) Process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        }

        public void Dispose()
        {
            try
            {
                if (!Process.HasExited) Process.StandardInput.Close();
                if (!Process.WaitForExit(1000)) { Kill(); Process.WaitForExit(1000); }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or Win32Exception) { Kill(); }
            finally
            {
                Process.Dispose();
                TryRemoveRuntime(Path.GetTempPath(), Directory.FullName);
            }
        }
    }

    internal static async Task EnsureReadyAsync(CancellationToken token)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try { await GetSessionAsync(token).ConfigureAwait(false); }
        finally { Gate.Release(); }
    }

    internal static async Task<string> ReadAsync(SKBitmap crop, CancellationToken token) =>
        (await ReadDetailedAsync(crop, token).ConfigureAwait(false)).Text;

    private const int RawBgraMagic = -1;

    internal static async Task<Result> ReadDetailedAsync(SKBitmap crop, CancellationToken token)
    {
        if (crop.Width > 10_000 || crop.Height > 10_000) throw new OcrException("กรอบใหญ่เกินขนาดที่ Windows OneOCR รองรับ · แบ่งกรอบให้เล็กลง");
        var rawByteCount = (long)crop.Width * crop.Height * 4;
        var useRaw = crop.ColorType == SKColorType.Bgra8888 && crop.RowBytes == crop.Width * 4 && rawByteCount is > 0 and <= MaxEncodedBytes;
        byte[]? encoded = null;
        byte[] header;
        if (useRaw)
        {
            header = new byte[12];
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(0, 4), RawBgraMagic);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4, 4), crop.Width);
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8, 4), crop.Height);
            encoded = crop.GetPixelSpan().ToArray();
        }
        else
        {
            using var png = crop.Encode(SKEncodedImageFormat.Png, 100);
            if (png is null || png.Size > MaxEncodedBytes) throw new OcrException(ReadMessage);
            encoded = png.ToArray();
            header = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(header, encoded.Length);
        }
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var session = await GetSessionAsync(token).ConfigureAwait(false);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(45));
            using var interrupt = deadline.Token.Register(session.Kill);
            try
            {
                var input = session.Process.StandardInput.BaseStream;
                await input.WriteAsync(header, deadline.Token).ConfigureAwait(false);
                await input.WriteAsync(encoded, deadline.Token).ConfigureAwait(false);
                await input.FlushAsync(deadline.Token).ConfigureAwait(false);
                var reply = await ReadReplyAsync(session.Process.StandardOutput, deadline.Token).ConfigureAwait(false);
                deadline.Token.ThrowIfCancellationRequested();
                return reply.Error is null && reply.Text is { } text
                    ? new(text, reply.AverageConfidence, reply.MaxConfidence, reply.MinConfidence, reply.ColumnAlternative)
                    : throw new OcrException(ReadMessage);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or OperationCanceledException or ObjectDisposedException)
            {
                ReleaseSession();
                token.ThrowIfCancellationRequested();
                throw new OcrException(ReadMessage);
            }
        }
        finally { Gate.Release(); }
    }

    internal static void Stop()
    {
        Volatile.Write(ref _stopped, true);
        ReleaseSession();
    }

    private static void ReleaseSession() => Interlocked.Exchange(ref _session, null)?.Dispose();

    private static async Task<Session> GetSessionAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows() || Volatile.Read(ref _stopped)) throw new OneOcrSetupException();
        if (Volatile.Read(ref _session) is { } current && !current.Process.HasExited) return current;
        ReleaseSession();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        Session? pending = null;
        try
        {
            var executable = Environment.ProcessPath ?? throw new IOException("Missing application host.");
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
            };
            if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Assembly.GetEntryAssembly()?.Location ?? throw new IOException("Missing application entrypoint."));
            foreach (var key in new[] { "MOXZK_DEV_GOOGLE_API_KEY", "GOOGLE_API_KEY", "GEMINI_API_KEY" })
                start.Environment.Remove(key);
            start.Environment["MOXZK_ONEOCR_PARENT"] = Environment.ProcessId.ToString();
            await Task.Run(() => SweepStale(Path.GetTempPath()), deadline.Token).ConfigureAwait(false);
            pending = new() { Process = new Process { StartInfo = start }, Directory = Directory.CreateTempSubdirectory(TempPrefix) };
            await Task.Run(() => PrepareRuntimeAsync(pending.Directory.FullName, deadline.Token), deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            start.ArgumentList.Add("--oneocr-worker");
            start.ArgumentList.Add(pending.Directory.FullName);
            pending.Process.Start();
            pending.Process.BeginErrorReadLine();
            using var interrupt = deadline.Token.Register(pending.Kill);
            var reply = await ReadReplyAsync(pending.Process.StandardOutput, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            if (reply.Error is not null) throw new OneOcrSetupException();
            Interlocked.Exchange(ref _session, pending);
            var ready = pending;
            pending = null;
            if (Volatile.Read(ref _stopped))
            {
                ReleaseSession();
                throw new OneOcrSetupException();
            }
            return ready;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or JsonException or OperationCanceledException)
        {
            token.ThrowIfCancellationRequested();
            throw new OneOcrSetupException();
        }
        finally { pending?.Dispose(); }
    }

    private static async Task<Reply> ReadReplyAsync(StreamReader input, CancellationToken token) =>
        JsonSerializer.Deserialize<Reply>(await input.ReadLineAsync(token).ConfigureAwait(false) ?? throw new EndOfStreamException())
        ?? throw new InvalidDataException("Missing OneOCR reply.");

    private static async Task<int> RunEngineAsync(string directory, Task parentExited)
    {
        await using var input = Console.OpenStandardInput();
        await using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        async Task ReplyAsync(Reply reply) => await output.WriteLineAsync(JsonSerializer.Serialize(reply)).ConfigureAwait(false);
        OneOcrNative engine;
        try
        {
            engine = new(directory);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or EntryPointNotFoundException or BadImageFormatException)
        {
            Console.Error.WriteLine(ex.Message);
            await ReplyAsync(new(Error: SetupMessage)).ConfigureAwait(false);
            return 1;
        }
        using (engine)
        {
            await ReplyAsync(new()).ConfigureAwait(false);
            var header = new byte[4];
            while (!parentExited.IsCompleted)
            {
                var read = input.ReadAsync(header.AsMemory(0, 1)).AsTask();
                if (await Task.WhenAny(read, parentExited).ConfigureAwait(false) == parentExited ||
                    await read.ConfigureAwait(false) == 0) break;
                await input.ReadExactlyAsync(header.AsMemory(1)).ConfigureAwait(false);
                var size = BinaryPrimitives.ReadInt32LittleEndian(header);
                if (size == RawBgraMagic)
                {
                    var dims = new byte[8];
                    await input.ReadExactlyAsync(dims).ConfigureAwait(false);
                    var w = BinaryPrimitives.ReadInt32LittleEndian(dims.AsSpan(0, 4));
                    var h = BinaryPrimitives.ReadInt32LittleEndian(dims.AsSpan(4, 4));
                    var rawLength = (long)w * h * 4;
                    if (w is < 1 or > 10_000 || h is < 1 or > 10_000 || rawLength is < 1 or > MaxEncodedBytes) return 2;
                    var raw = new byte[(int)rawLength];
                    await input.ReadExactlyAsync(raw).ConfigureAwait(false);
                    try
                    {
                        using var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
                        raw.AsSpan().CopyTo(bitmap.GetPixelSpan());
                        var result = engine.ReadDetailed(bitmap);
                        await ReplyAsync(new(Text: result.Text, AverageConfidence: result.AverageConfidence, MaxConfidence: result.MaxConfidence, MinConfidence: result.MinConfidence, ColumnAlternative: result.ColumnAlternative)).ConfigureAwait(false);
                    }
                    catch (InvalidDataException)
                    {
                        await ReplyAsync(new(Error: ReadMessage)).ConfigureAwait(false);
                    }
                    continue;
                }
                if (size is < 1 or > MaxEncodedBytes) return 2;
                var bytes = new byte[size];
                await input.ReadExactlyAsync(bytes).ConfigureAwait(false);
                try
                {
                    using var bitmap = SKBitmap.Decode(bytes) ?? throw new InvalidDataException("Invalid OneOCR image.");
                    if (bitmap.Width > 10_000 || bitmap.Height > 10_000 || (long)bitmap.Width * bitmap.Height > 32_000_000)
                        throw new InvalidDataException("Unsupported OneOCR image dimensions.");
                    var result = engine.ReadDetailed(bitmap);
                    await ReplyAsync(new(Text: result.Text, AverageConfidence: result.AverageConfidence, MaxConfidence: result.MaxConfidence, MinConfidence: result.MinConfidence, ColumnAlternative: result.ColumnAlternative)).ConfigureAwait(false);
                }
                catch (InvalidDataException)
                {
                    await ReplyAsync(new(Error: ReadMessage)).ConfigureAwait(false);
                }
            }
        }
        return 0;
    }

    private static async Task<string> VerifySourceAsync(CancellationToken token)
    {
        // Read the protected package through Windows, then load a private copy
        // in the worker. WindowsApps can deny loading directly from its path.
        const string script = """
            $ErrorActionPreference = 'Stop'
            [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
            $package = Get-AppxPackage -Name Microsoft.ScreenSketch | Sort-Object Version -Descending | Select-Object -First 1
            if (-not $package) { exit 1 }
            $dir = Join-Path $package.InstallLocation 'SnippingTool'
            foreach ($name in 'oneocr.dll', 'onnxruntime.dll') {
                $signature = Get-AuthenticodeSignature -LiteralPath (Join-Path $dir $name)
                if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(?:^|, )O=Microsoft Corporation(?:,|$)') { exit 1 }
            }
            [Console]::Write($dir)
            """;
        var shell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        using var process = new Process { StartInfo = new(shell)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
        } };
        process.StartInfo.Environment.Remove("PSModulePath");
        foreach (var arg in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script })
            process.StartInfo.ArgumentList.Add(arg);
        foreach (var key in new[] { "MOXZK_DEV_GOOGLE_API_KEY", "GOOGLE_API_KEY", "GEMINI_API_KEY" })
            process.StartInfo.Environment.Remove(key);
        process.Start();
        using var interrupt = token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        });
        var source = await process.StandardOutput.ReadToEndAsync(token).ConfigureAwait(false);
        await process.WaitForExitAsync(token).ConfigureAwait(false);
        if (process.ExitCode != 0 || !Path.IsPathFullyQualified(source)) throw new IOException("Snipping Tool runtime is unavailable.");
        return source;
    }
}

using System.Diagnostics;
using System.Reflection;
using Moxzk.Desktop.Cleaning;
using SkiaSharp;

namespace Moxzk.Desktop.Processing.Gpu;

public sealed record GpuStatus(bool Supported, bool Installed, bool Ready, string Message, GpuAdapter? Adapter = null, bool Checking = false);

internal static class GpuAcceleration
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static Process? _worker;
    private static bool _preferred;
    private static string _stderr = "";
    public static GpuStatus Status { get; private set; } = new(false, false, false, "ยังไม่ได้ตรวจ GPU");
    public static bool Enabled => Volatile.Read(ref _preferred) && Status.Ready && !Status.Checking;
    internal static bool LastUsedGpu { get; private set; }
    internal static string Diagnostic => _stderr;
    public static event Action? Changed;
    internal static Func<CancellationToken, Task<GpuAdapter?>> HardwareProbe = GpuHardware.FindAsync;
    internal static Func<CancellationToken, Task<bool>> AddonVerifier = t => GpuAddon.VerifyAsync(token: t);
    internal static Func<GpuRequest, CancellationToken, Task<GpuReply>>? RequestOverride;
    internal static string? HostOverride;
    public static void SetPreference(bool value) { Volatile.Write(ref _preferred, value); if (!value) Stop(); }
    private static void Publish(GpuStatus status) { Status = status; Changed?.Invoke(); }
    public static async Task RefreshAsync(CancellationToken token = default)
    {
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            Stop();
            Publish(Status with { Ready = false, Checking = true, Message = "กำลังตรวจ GPU" });
            var hardware = await HardwareProbe(token).ConfigureAwait(false);
            if (hardware is null || !hardware.Supported)
            { Publish(new(false, GpuAddon.Installed, false, "ใช้ CPU · ต้องมี NVIDIA ที่รองรับและไดรเวอร์รุ่นใหม่")); return; }
            if (!await AddonVerifier(token).ConfigureAwait(false))
            { Publish(new(true, false, false, $"{hardware.Name} · เตรียมชุด GPU ก่อนเปิดใช้", hardware)); return; }
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromSeconds(45));
            Publish(new(true, true, false, "กำลังทดสอบ GPU", hardware, Checking: true));
            var reply = await SendAsync(new("probe", Device: hardware.Index, PciBusId: hardware.PciBusId), deadline.Token).ConfigureAwait(false);
            if (!reply.Success) Stop();
            Publish(new(true, true, reply.Success, reply.Success ? $"{hardware.Name} · VRAM ว่าง {hardware.FreeBytes / GpuMemoryPlan.MiB:N0} จาก {hardware.TotalBytes / GpuMemoryPlan.MiB:N0} MiB · ปรับตามงาน" : reply.Reason, hardware));
            if (!_preferred) Stop();
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            Stop(); token.ThrowIfCancellationRequested();
            Publish(Status with { Ready = false, Checking = false, Message = "GPU ยังใช้ไม่ได้ · ใช้ CPU และตรวจใหม่ได้" });
        }
        finally { Gate.Release(); }
    }
    public static async Task<GpuReply?> TryAsync(GpuRequest request, CancellationToken token)
    {
        if (!Enabled || GpuWorker.IsWorker) return null;
        await Gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            LastUsedGpu = false;
            if (!Enabled) return null;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(3));
            var reply = await SendAsync(request, deadline.Token).ConfigureAwait(false);
            if (!reply.Success)
            {
                if (!reply.LowMemory && !reply.FallbackToCpu) { Stop(); Publish(Status with { Ready = false, Message = reply.Reason }); }
                else Publish(Status with { Message = reply.Reason });
                return null;
            }
            Validate(request, reply);
            LastUsedGpu = request.Kind != "clean-batch" || (reply.Cleans?.Any(c => c is not null) ?? false);
            Publish(Status with { Message = $"{Status.Adapter?.Name} · กรอบล่าสุดใช้ GPU · ปรับ VRAM ตามงาน" });
            return reply;
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            Stop(); token.ThrowIfCancellationRequested();
            Publish(Status with { Ready = false, Message = "GPU หยุดทำงาน · กลับไปใช้ CPU" }); return null;
        }
        finally { Gate.Release(); }
    }
    private static bool IsFailure(Exception ex) => ex is IOException or InvalidDataException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException or System.Text.Json.JsonException or UnauthorizedAccessException;
    private static async Task<GpuReply> SendAsync(GpuRequest request, CancellationToken token)
    {
        if (RequestOverride is { } test) return await test(request, token).ConfigureAwait(false);
        if (_worker is null || _worker.HasExited)
        {
            Stop();
            if (request.Kind != "probe")
            {
                var check = await SendAsync(new("probe", Device: Status.Adapter?.Index ?? 0, PciBusId: Status.Adapter?.PciBusId ?? ""), token).ConfigureAwait(false);
                if (!check.Success) return check;
            }
            else Start();
        }
        var worker = _worker!;
        using var cancellation = token.Register(Stop);
        await GpuProtocol.WriteAsync(worker.StandardInput.BaseStream, request, token).ConfigureAwait(false);
        return await GpuProtocol.ReadAsync<GpuReply>(worker.StandardOutput.BaseStream, token).ConfigureAwait(false);
    }
    private static void Start()
    {
        var entry = Assembly.GetEntryAssembly()?.Location ?? throw new IOException("Missing application entrypoint.");
        var executable = HostOverride ?? Environment.ProcessPath ?? throw new IOException("Missing application host.");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(entry);
        start.ArgumentList.Add("--gpu-worker"); start.ArgumentList.Add(GpuAddon.InstalledPath);
        // Deliberately independent of a machine's CUDA Toolkit/PATH. CPU native libraries
        // remain in the parent process; this child resolves only the verified add-on.
        var applicationPath = HostOverride is null ? AppContext.BaseDirectory : Path.GetDirectoryName(executable)!;
        start.Environment["PATH"] = string.Join(Path.PathSeparator, GpuAddon.InstalledPath, applicationPath, Environment.GetFolderPath(Environment.SpecialFolder.System), Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        foreach (var key in new[] { "MOXZK_DEV_GOOGLE_API_KEY", "GOOGLE_API_KEY", "GEMINI_API_KEY" }) start.Environment.Remove(key);
        start.Environment["MOXZK_GPU_PARENT"] = Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment.Remove("CUDA_VISIBLE_DEVICES"); start.Environment["CUDA_DEVICE_ORDER"] = "PCI_BUS_ID";
        foreach (var key in start.Environment.Keys.Where(k => k.StartsWith("CUDA_PATH", StringComparison.OrdinalIgnoreCase) || k is "CUDA_HOME" or "CUDA_BIN_PATH" or "CUDA_TOOLKIT_ROOT_DIR" or "CUDNN_PATH" or "CUDNN_HOME").ToArray()) start.Environment.Remove(key);
        var worker = new Process { StartInfo = start, EnableRaisingEvents = true };
        _stderr = ""; worker.ErrorDataReceived += (_, e) => { if (e.Data is { } line && _stderr.Length < 8192) _stderr += line + "\n"; };
        worker.Start(); worker.BeginErrorReadLine(); _worker = worker;
    }
    // Called on a storage worker. Keep probes and inference out until the DLLs have been removed.
    internal static void WithWorkerStopped(Action delete, bool removingAddon = false)
    {
        if (!Gate.Wait(0)) throw new IOException("GPU กำลังทำงาน");
        try
        {
            Stop(waitForExit: true);
            delete();
        }
        finally
        {
            try
            {
                if (removingAddon)
                    Publish(Status with { Ready = false, Installed = GpuAddon.Installed, Checking = false,
                        Message = "ใช้ CPU · ตรวจชุด GPU อีกครั้งหากต้องการเปิดใช้" });
            }
            finally { Gate.Release(); }
        }
    }

    public static void Stop() => Stop(waitForExit: false);

    private static void Stop(bool waitForExit)
    {
        LastUsedGpu = false;
        var worker = Interlocked.Exchange(ref _worker, null);
        if (worker is null) return;
        try
        {
            if (!worker.HasExited) worker.Kill(true);
            if (waitForExit && !worker.WaitForExit(5000)) throw new IOException("รอโปรเซส GPU ปิดไม่สำเร็จ");
        }
        catch (Exception ex) when (!waitForExit && ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally { worker.Dispose(); }
    }
    private static void Validate(GpuRequest request, GpuReply reply)
    {
        if (request.Kind == "detect-page")
        {
            if (request.Detect is not { } detect) throw new InvalidDataException("Missing detect request.");
            if (reply.Detections is not { } detections || detections.Length > Moxzk.Desktop.Detection.LocalDetection.MaximumCandidates)
                throw new InvalidDataException("Invalid GPU detection reply.");
            foreach (var d in detections)
            {
                if (!double.IsFinite(d.X) || !double.IsFinite(d.Y) || !double.IsFinite(d.Width) || !double.IsFinite(d.Height) ||
                    d.X < 0 || d.Y < 0 || d.Width < 1 || d.Height < 1 ||
                    d.X + d.Width > detect.Width + .01 || d.Y + d.Height > detect.Height + .01)
                    throw new InvalidDataException("GPU detection bounds out of page.");
            }
            return;
        }
        if (request.Kind == "seg-page")
        {
            if (reply.Seg is not { MapWidth: >= 1 and <= 1024, MapHeight: >= 1 and <= 1024, Map: { } map } ||
                map.Length != reply.Seg.MapWidth * reply.Seg.MapHeight)
                throw new InvalidDataException("Invalid GPU segmentation reply.");
            return;
        }
        if (request.Kind == "ocr-ja-batch")
        {
            if (request.OcrItems is not { } items || reply.Texts is not { } texts || texts.Length != items.Length || texts.Any(t => t is null))
                throw new InvalidDataException("Invalid GPU OCR batch reply.");
            return;
        }
        if (request.Kind == "clean-batch")
        {
            if (request.CleanItems is not { } items || reply.Cleans is not { } cleans || cleans.Length != items.Length)
                throw new InvalidDataException("Invalid GPU clean-batch reply.");
            for (var i = 0; i < items.Length; i++)
            {
                if (cleans[i] is { } result)
                    ValidateCleanResult(items[i].Area, items[i].Mask, result);
            }
            return;
        }
        if (request.Area is not { } area) throw new InvalidDataException("Missing GPU area.");
        if (request.Kind == "mask")
        {
            if (reply.Mask is not { } mask || mask.Length != area.Width * area.Height || mask.Any(v => v is not (0 or 255))) throw new InvalidDataException("Invalid GPU mask.");
            if (request.Region is not { } region) throw new InvalidDataException("Missing mask region.");
            for (var y = 0; y < area.Height; y++) for (var x = 0; x < area.Width; x++)
                if (mask[y * area.Width + x] != 0 && (area.X + x + .5 < region.X || area.Y + y + .5 < region.Y || area.X + x + .5 >= region.X + region.Width || area.Y + y + .5 >= region.Y + region.Height))
                    throw new InvalidDataException("GPU mask exceeded its source region.");
            return;
        }
        ValidateCleanResult(area, request.Mask!, reply.Clean ?? throw new InvalidDataException("Missing GPU image."));
    }
    private static void ValidateCleanResult(CleanArea area, byte[] mask, CleanResult result)
    {
        var patch = result.Patch;
        if (patch.X != area.X || patch.Y != area.Y || patch.Width != area.Width || patch.Height != area.Height || patch.Image.Length is < 1 or > 8 * 1024 * 1024 || result.Preview.Length is < 1 or > 8 * 1024 * 1024)
            throw new InvalidDataException("GPU output differs from its crop.");
        using var image = Decode(patch.Image.ToArray(), area); using var preview = Decode(result.Preview, area);
        for (var y = 0; y < area.Height; y++) for (var x = 0; x < area.Width; x++)
            if (mask[y * area.Width + x] == 0 && image.GetPixel(x, y).Alpha != 0) throw new InvalidDataException("GPU changed pixels outside the mask.");
    }
    private static SKBitmap Decode(byte[] bytes, CleanArea area)
    {
        using var stream = new SKMemoryStream(bytes); using var codec = SKCodec.Create(stream);
        if (codec is null || codec.Info.Width != area.Width || codec.Info.Height != area.Height) throw new InvalidDataException("Invalid GPU image dimensions.");
        return SKBitmap.Decode(codec) ?? throw new InvalidDataException("Invalid GPU PNG.");
    }
}

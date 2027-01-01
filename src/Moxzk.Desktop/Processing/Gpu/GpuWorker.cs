using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Ocr;

namespace Moxzk.Desktop.Processing.Gpu;

internal static class GpuWorker
{
    public static bool IsWorker { get; private set; }
    private static int _device, _memoryDevice;
    private static GpuMemoryPlan? _plan;
    private static string? _residentKind;
    private static long _residentBytes;
    public static void Configure(SessionOptions options, string kind)
    {
        if (!IsWorker || _plan is null) return;
        using var cuda = new OrtCUDAProviderOptions();
        cuda.UpdateOptions(new Dictionary<string, string> { ["device_id"] = _device.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["gpu_mem_limit"] = _plan.Budget(kind).ToString(System.Globalization.CultureInfo.InvariantCulture), ["arena_extend_strategy"] = "kSameAsRequested",
            ["cudnn_conv_algo_search"] = "HEURISTIC", ["cudnn_conv_use_max_workspace"] = "0", ["do_copy_in_default_stream"] = "1" });
        options.AppendExecutionProvider_CUDA(cuda);
    }
    public static async Task<int> RunAsync(string directory)
    {
        IsWorker = true;
        using var parent = WatchParent();
        try
        {
            if (!await GpuAddon.VerifyAsync(directory).ConfigureAwait(false)) return 3;
            if (typeof(InferenceSession).Assembly.GetName().Version is not { Major: 1, Minor: 29 }) return 3;
            var nativePath = Path.Combine(Path.GetFullPath(directory), "onnxruntime.dll");
            NativeLibrary.SetDllImportResolver(typeof(InferenceSession).Assembly, (name, _, _) => name is "onnxruntime" or "onnxruntime.dll" ? NativeLibrary.Load(nativePath) : IntPtr.Zero);
            if (!OrtEnv.Instance().GetAvailableProviders().Contains("CUDAExecutionProvider")) return 4;
            using var input = Console.OpenStandardInput(); using var output = Console.OpenStandardOutput();
            while (true)
            {
                GpuRequest request;
                try { request = await GpuProtocol.ReadAsync<GpuRequest>(input, CancellationToken.None).ConfigureAwait(false); }
                catch (EndOfStreamException) { return 0; }
                GpuReply reply;
                try { reply = await ExecuteAsync(request).ConfigureAwait(false); }
                catch (Exception ex) when (IsOutOfMemory(ex))
                { ReleaseCache(); reply = new(false, "VRAM ไม่พอสำหรับกรอบนี้ · ใช้ CPU", LowMemory: true); }
                catch (Exception ex) when (ex is CleanException or OnnxRuntimeException or IOException or ArgumentException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException)
                { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); reply = new(false, "GPU ประมวลผลไม่ได้ · ใช้ CPU แทน"); }
                await GpuProtocol.WriteAsync(output, reply, CancellationToken.None).ConfigureAwait(false);
                if (!reply.Success && !reply.LowMemory && !reply.FallbackToCpu) return 5;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or DllNotFoundException or EntryPointNotFoundException or OnnxRuntimeException or BadImageFormatException)
        { Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message); return 6; }
        finally
        {
            LocalClean.ReleaseResources();
            CleanMaskSuggestion.ReleaseResources();
            TextSegmenter.ReleaseResources();
            LocalDetection.ReleaseResources();
            JapaneseOcr.ReleaseResources();
        }
    }
    private static System.Diagnostics.Process? WatchParent()
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("MOXZK_GPU_PARENT"), out var id) || id == Environment.ProcessId) return null;
        try
        {
            var parent = System.Diagnostics.Process.GetProcessById(id);
            parent.EnableRaisingEvents = true;
            parent.Exited += (_, _) => System.Diagnostics.Process.GetCurrentProcess().Kill();
            return parent;
        }
        catch (ArgumentException) { System.Diagnostics.Process.GetCurrentProcess().Kill(); return null; }
    }
    private static async Task<GpuReply> ExecuteAsync(GpuRequest request)
    {
        if (request.Kind == "probe")
        {
            if (request.Device is < 0 or > 63) return new(false, "หมายเลข GPU ไม่ถูกต้อง");
            _device = _memoryDevice = request.Device;
            if (request.PciBusId.Length > 0)
            {
                if (request.PciBusId.Length > 32 || request.PciBusId.Any(c => !Uri.IsHexDigit(c) && c is not (':' or '.')) || CuInit(0) != 0 || CuDeviceByPci(out _device, request.PciBusId) != 0)
                    return new(false, "จับคู่ GPU กับไดรเวอร์ไม่สำเร็จ");
            }
            var (total, free) = Memory(); _plan = GpuMemoryPlan.Create(total, free);
            if (_plan is null) return new(false, "VRAM ว่างไม่พอ · ใช้ CPU");
            using var options = new SessionOptions(); Configure(options, "mask"); options.AddSessionConfigEntry("session.disable_cpu_ep_fallback", "1");
            var bytes = Convert.FromBase64String("CAg6awoPCgFYCgFXEgFZIgRDb252EglncHUtcHJvYmUqEwgBCAEIAQgBEAFCAVdKBAAAAEBaGwoBWBIWChQIARIQCgIIAQoCCAEKAggICgIICGIbCgFZEhYKFAgBEhAKAggBCgIIAQoCCAgKAggIQgIQDQ==");
            using var session = new InferenceSession(bytes, options);
            var tensor = new DenseTensor<float>(new[] { 1, 1, 8, 8 }); tensor.Buffer.Span.Fill(1);
            using var result = session.Run(new[] { NamedOnnxValue.CreateFromTensor("X", tensor) });
            if (result.First().AsTensor<float>().Any(v => Math.Abs(v - 2) > .001)) return new(false, "ทดสอบ GPU ไม่ผ่าน");
            return new(true);
        }
        if (_plan is null)
            return new(false, "คำขอประมวลผลบน GPU ไม่ถูกต้อง");
        var stage = GpuMemoryPlan.StageOf(request.Kind);
        if (request.Kind is "detect-page") return await ExecuteDetectPageAsync(request, stage).ConfigureAwait(false);
        if (request.Kind is "seg-page") return await ExecuteSegPageAsync(request, stage).ConfigureAwait(false);
        if (request.Kind is "ocr-ja-batch") return await ExecuteOcrJaBatchAsync(request, stage).ConfigureAwait(false);
        if (request.Kind is "clean-batch") return await ExecuteCleanBatchAsync(request, stage).ConfigureAwait(false);
        if (request.Kind is not ("clean" or "mask") || request.Area is not { } area || area.Width is < 1 or > 1024 || area.Height is < 1 or > 1024 || area.Image.Length is < 1 or > 8 * 1024 * 1024)
            return new(false, "คำขอประมวลผลบน GPU ไม่ถูกต้อง");
        var estimate = GpuMemoryPlan.Estimate(request.Kind, area.Width, area.Height);
        if (!PrepareStage(stage, request.Kind, estimate, out var budgetReply, out var before))
            return budgetReply!;
        GpuReply reply;
        if (request.Kind == "clean")
        {
            if (request.Mask is null || request.Mask.Length != area.Width * area.Height) return new(false, "มาสก์ไม่ถูกต้อง");
            reply = new(true, Clean: await LocalClean.GenerateAsync(area, request.Mask, CancellationToken.None, includePreview: true, predecodedSource: null, softFeather: request.SoftFeather).ConfigureAwait(false));
        }
        else
        {
            if (request.Region is null) return new(false, "ไม่พบกรอบต้นฉบับ");
            reply = new(true, Mask: await CleanMaskSuggestion.CreateAsync(area, request.Region).ConfigureAwait(false));
        }
        _residentKind = stage;
        _residentBytes = Math.Clamp(_residentBytes + before - Memory().Free, 0, _plan.Budget(request.Kind));
        return reply;
    }

    private static bool PrepareStage(string stage, string kind, long estimate, out GpuReply? errorReply, out long freeBefore)
    {
        if (_residentKind != stage) ReleaseCache();
        var (totalBytes, freeBytes) = Memory();
        var current = GpuMemoryPlan.Create(totalBytes, Math.Min(totalBytes, freeBytes + _residentBytes));
        // Recreate a warm session only when a larger job needs a larger arena. A
        // released model returns its arena before we inspect free memory again.
        if (current is null || estimate > current.Budget(kind) || estimate > _plan!.Budget(kind))
        {
            ReleaseCache();
            (totalBytes, freeBytes) = Memory();
            current = GpuMemoryPlan.Create(totalBytes, freeBytes);
        }
        if (current is null || estimate > current.Budget(kind))
        {
            errorReply = new(false, $"กรอบนี้ต้องการ VRAM ประมาณ {estimate / GpuMemoryPlan.MiB:N0} MiB · ว่าง {freeBytes / GpuMemoryPlan.MiB:N0} MiB · ใช้ CPU", LowMemory: true);
            freeBefore = freeBytes;
            return false;
        }
        if (_residentKind is null) _plan = current;
        errorReply = null;
        freeBefore = freeBytes;
        return true;
    }

    private static Task<GpuReply> ExecuteDetectPageAsync(GpuRequest request, string stage)
    {
        if (request.Detect is not { } detect || detect.Artwork.Length is < 1 or > 32 * 1024 * 1024 ||
            detect.Width < 1 || detect.Height < 1 || (long)detect.Width * detect.Height > 32_000_000)
            return Task.FromResult(new GpuReply(false, "คำขอตรวจจับบน GPU ไม่ถูกต้อง"));
        var estimate = GpuMemoryPlan.Estimate(request.Kind, detect.Width, detect.Height);
        if (!PrepareStage(stage, request.Kind, estimate, out var budgetReply, out var before))
            return Task.FromResult(budgetReply!);
        try
        {
            var detections = LocalDetection.DetectInWorker(detect, CancellationToken.None);
            _residentKind = stage;
            _residentBytes = Math.Clamp(_residentBytes + before - Memory().Free, 0, _plan!.Budget(request.Kind));
            return Task.FromResult(new GpuReply(true, Detections: detections));
        }
        catch (Exception ex) when (IsOutOfMemory(ex))
        {
            ReleaseCache();
            return Task.FromResult(new GpuReply(false, "VRAM ไม่พอสำหรับตรวจจับหน้านี้ · ใช้ CPU", LowMemory: true));
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or DetectionException or InvalidOperationException)
        {
            Console.Error.WriteLine($"detect-page GPU fallback: {ex.GetType().Name}: {ex.Message}");
            ReleaseCache();
            return Task.FromResult(new GpuReply(false, "ตรวจจับบน GPU ไม่รองรับ · ใช้ CPU แทน", FallbackToCpu: true));
        }
    }

    private static Task<GpuReply> ExecuteSegPageAsync(GpuRequest request, string stage)
    {
        if (request.Seg is not { } seg || seg.Artwork.Length is < 1 or > 32 * 1024 * 1024 ||
            seg.Width < 1 || seg.Height < 1 || (long)seg.Width * seg.Height > 32_000_000)
            return Task.FromResult(new GpuReply(false, "คำขอแยกพิกเซลข้อความบน GPU ไม่ถูกต้อง"));
        var estimate = GpuMemoryPlan.Estimate(request.Kind, seg.Width, seg.Height);
        if (!PrepareStage(stage, request.Kind, estimate, out var budgetReply, out var before))
            return Task.FromResult(budgetReply!);
        try
        {
            var map = TextSegmenter.SegmentInWorker(seg, CancellationToken.None);
            _residentKind = stage;
            _residentBytes = Math.Clamp(_residentBytes + before - Memory().Free, 0, _plan!.Budget(request.Kind));
            return Task.FromResult(new GpuReply(true, Seg: map));
        }
        catch (Exception ex) when (IsOutOfMemory(ex))
        {
            ReleaseCache();
            return Task.FromResult(new GpuReply(false, "VRAM ไม่พอสำหรับแยกพิกเซลข้อความ · ใช้ CPU", LowMemory: true));
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or CleanException or InvalidOperationException)
        {
            Console.Error.WriteLine($"seg-page GPU fallback: {ex.GetType().Name}: {ex.Message}");
            ReleaseCache();
            return Task.FromResult(new GpuReply(false, "แยกพิกเซลข้อความบน GPU ไม่รองรับ · ใช้ CPU แทน", FallbackToCpu: true));
        }
    }

    private static Task<GpuReply> ExecuteOcrJaBatchAsync(GpuRequest request, string stage)
    {
        if (request.OcrItems is not { Length: >= 1 and <= 64 } items)
            return Task.FromResult(new GpuReply(false, "คำขอ OCR ญี่ปุ่นบน GPU ไม่ถูกต้อง"));
        var estimate = GpuMemoryPlan.Estimate(request.Kind, 224, 224);
        if (!PrepareStage(stage, request.Kind, estimate, out var budgetReply, out var before))
            return Task.FromResult(budgetReply!);
        try
        {
            var texts = JapaneseOcr.ReadBatchInWorker(items, CancellationToken.None);
            _residentKind = stage;
            _residentBytes = Math.Clamp(_residentBytes + before - Memory().Free, 0, _plan!.Budget(request.Kind));
            return Task.FromResult(new GpuReply(true, Texts: texts));
        }
        catch (Exception ex) when (IsOutOfMemory(ex))
        {
            ReleaseCache();
            return Task.FromResult(new GpuReply(false, "VRAM ไม่พอสำหรับอ่านญี่ปุ่น · ใช้ CPU", LowMemory: true));
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or IOException or InvalidOperationException or FileNotFoundException)
        {
            Console.Error.WriteLine($"ocr-ja-batch GPU fallback: {ex.GetType().Name}: {ex.Message}");
            ReleaseCache();
            return Task.FromResult(new GpuReply(false, "อ่านญี่ปุ่นบน GPU ไม่รองรับ · ใช้ CPU แทน", FallbackToCpu: true));
        }
    }

    private static async Task<GpuReply> ExecuteCleanBatchAsync(GpuRequest request, string stage)
    {
        if (request.CleanItems is not { Length: >= 1 and <= 64 } items)
            return new(false, "คำขอ clean-batch บน GPU ไม่ถูกต้อง");
        foreach (var item in items)
        {
            if (item.Area.Width is < 1 or > 1024 || item.Area.Height is < 1 or > 1024 ||
                item.Area.Image.Length is < 1 or > 8 * 1024 * 1024 ||
                item.Mask.Length != item.Area.Width * item.Area.Height)
                return new(false, "รายการ clean-batch ไม่ถูกต้อง");
        }
        var results = new CleanResult?[items.Length];
        var anyOom = false;
        var anySuccess = false;
        for (var i = 0; i < items.Length; i++)
        {
            var item = items[i];
            if (!item.Mask.Any(b => b != 0)) continue;
            var estimate = GpuMemoryPlan.Estimate("clean", item.Area.Width, item.Area.Height);
            if (!PrepareStage(stage, "clean", estimate, out _, out var before))
            {
                anyOom = true;
                continue;
            }
            try
            {
                results[i] = await LocalClean.GenerateAsync(item.Area, item.Mask, CancellationToken.None, includePreview: true, predecodedSource: null, softFeather: item.SoftFeather).ConfigureAwait(false);
                _residentKind = stage;
                _residentBytes = Math.Clamp(_residentBytes + before - Memory().Free, 0, _plan!.Budget("clean"));
                anySuccess = true;
            }
            catch (Exception ex) when (IsOutOfMemory(ex))
            {
                ReleaseCache();
                anyOom = true;
            }
        }
        if (!anySuccess && anyOom)
            return new(false, "VRAM ไม่พอสำหรับ clean-batch · ใช้ CPU", LowMemory: true);
        return new(true, Cleans: results, LowMemory: anyOom);
    }

    private static void ReleaseCache()
    {
        if (!LocalClean.ReleaseCachedModel() || !CleanMaskSuggestion.ReleaseCachedModel() ||
            !TextSegmenter.ReleaseCachedModel() ||
            !LocalDetection.ReleaseCachedModel() || !JapaneseOcr.ReleaseCachedModel())
            throw new InvalidOperationException("GPU model is still in use.");
        _residentKind = null; _residentBytes = 0;
    }
    private static bool IsOutOfMemory(Exception ex) =>
        ex is OnnxRuntimeException && (ex.Message.Contains("out of memory", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("Failed to allocate memory", StringComparison.OrdinalIgnoreCase) ||
        ex.Message.Contains("CUDNN_STATUS_ALLOC_FAILED", StringComparison.OrdinalIgnoreCase)) ||
        ex.InnerException is { } inner && IsOutOfMemory(inner);
    private static (long Total, long Free) Memory()
    {
        if (NvmlInit() != 0 || NvmlDevice((uint)_memoryDevice, out var device) != 0 || NvmlMemory(device, out var memory) != 0 || memory.Total > long.MaxValue || memory.Free > memory.Total)
            throw new InvalidOperationException("Cannot inspect free VRAM.");
        return ((long)memory.Total, (long)memory.Free);
    }
    [StructLayout(LayoutKind.Sequential)] private struct DeviceMemory { public ulong Total, Free, Used; }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2", CallingConvention = CallingConvention.Cdecl)] private static extern int NvmlInit();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2", CallingConvention = CallingConvention.Cdecl)] private static extern int NvmlDevice(uint index, out IntPtr device);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo", CallingConvention = CallingConvention.Cdecl)] private static extern int NvmlMemory(IntPtr device, out DeviceMemory memory);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport("nvcuda.dll", EntryPoint = "cuInit")] private static extern int CuInit(uint flags);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] [DllImport("nvcuda.dll", EntryPoint = "cuDeviceGetByPCIBusId", CharSet = CharSet.Ansi)] private static extern int CuDeviceByPci(out int device, string pciBusId);
}

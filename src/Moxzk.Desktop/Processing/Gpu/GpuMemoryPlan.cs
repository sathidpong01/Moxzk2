namespace Moxzk.Desktop.Processing.Gpu;

public sealed record GpuAdapter(int Index, string Name, long TotalBytes, long FreeBytes, int ComputeCapability, int DriverMajor, string PciBusId = "")
{
    public bool Supported => ComputeCapability >= 75 && DriverMajor >= 580 && TotalBytes >= 2 * GpuMemoryPlan.GiB;
}

public sealed record GpuMemoryPlan(long CleanBytes, long MaskBytes)
{
    public const long MiB = 1024 * 1024, GiB = 1024 * MiB;
    public static GpuMemoryPlan? Create(long total, long free)
    {
        if (total < 2 * GiB || free < 0 || free > total) return null;
        // Limits, not allocations. Clean and mask execute serially and share this pool;
        // the worker releases the other model before switching processors.
        var reserve = Math.Clamp(free / 10, 128 * MiB, 384 * MiB);
        var available = Math.Min(5 * GiB, Math.Max(0, free - reserve) * 85 / 100);
        available = available / (32 * MiB) * (32 * MiB);
        if (available < 256 * MiB) return null;
        return new(available, available);
    }
    public long Budget(string kind) => kind switch
    {
        "clean" or "clean-batch" => CleanBytes,
        "mask" or "seg-page" => MaskBytes,
        "detect-page" => CleanBytes,
        "ocr-ja-batch" => CleanBytes,
        _ => MaskBytes
    };

    public static string StageOf(string kind) => kind switch
    {
        "clean" or "clean-batch" => "clean",
        "mask" => "mask",
        "seg-page" => "seg",
        "detect-page" => "detect",
        "ocr-ja-batch" => "ocr-ja",
        _ => kind
    };

    public static long Estimate(string kind, int width, int height) => kind switch
    {
        "clean" or "clean-batch" => 256 * MiB + (long)Math.Max(64, (width + 7) / 8 * 8) * Math.Max(64, (height + 7) / 8 * 8) * 1536,
        "detect-page" => 320 * MiB,
        "seg-page" => 384 * MiB,
        "ocr-ja-batch" => 384 * MiB,
        _ => 192 * MiB
    };

    internal static long EstimateBatch(IReadOnlyList<GpuCleanItem> items)
    {
        long max = 256 * MiB;
        foreach (var item in items)
        {
            var est = Estimate("clean", item.Area.Width, item.Area.Height);
            if (est > max) max = est;
        }
        return max;
    }
}

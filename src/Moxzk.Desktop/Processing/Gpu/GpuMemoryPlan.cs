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
        var reserve = Math.Max(256 * MiB, total / 14) + 128 * MiB;
        var available = Math.Min(5 * GiB, Math.Max(0, free - reserve) * 4 / 5);
        available = available / (64 * MiB) * (64 * MiB);
        if (available < 512 * MiB) return null;
        var mask = Math.Clamp(available / 4, 128 * MiB, 512 * MiB);
        return new(available - mask, mask);
    }
    public long Budget(string kind) => kind == "clean" ? CleanBytes : MaskBytes;
    public static long Estimate(string kind, int width, int height) => kind == "clean"
        ? 128 * MiB + (long)Math.Max(64, (width + 7) / 8 * 8) * Math.Max(64, (height + 7) / 8 * 8) * 1536
        : 192 * MiB;
}

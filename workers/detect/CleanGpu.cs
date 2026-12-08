using System.Reflection;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Processing.Gpu;

internal static class CleanGpu
{
    private static readonly Assembly Desktop = typeof(LocalClean).Assembly;
    private static readonly Type Acceleration = Desktop.GetType("Moxzk.Desktop.Processing.Gpu.GpuAcceleration", throwOnError: true)!;
    private static readonly Action<bool> SetPreference = Bind<Action<bool>>(Acceleration, "SetPreference");
    private static readonly Func<CancellationToken, Task> Refresh = Bind<Func<CancellationToken, Task>>(Acceleration, "RefreshAsync");
    private static readonly PropertyInfo Current = Acceleration.GetProperty("Status")!;
    private static readonly PropertyInfo LastUsed = Acceleration.GetProperty("LastUsedGpu", BindingFlags.Static | BindingFlags.NonPublic)!;
    private static readonly Action Stop = Bind<Action>(Acceleration, "Stop");
    private static bool _preferred, _probed;

    public static void Begin(bool preferred)
    {
        _preferred = preferred;
        _probed = false;
        SetPreference(preferred);
    }

    public static bool Preferred => _preferred;
    public static bool UsedGpu => (bool)LastUsed.GetValue(null)!;

    public static async Task<bool> ReadyAsync(CancellationToken token)
    {
        if (!_preferred) return false;
        if (!_probed) await ProbeAsync(token);
        return Status.Ready;
    }

    public static async Task<StatusInfo> ProbeAsync(CancellationToken token)
    {
        if (_preferred)
        {
            await Refresh(token);
            _probed = true;
        }
        return Info();
    }

    public static StatusInfo Info()
    {
        var status = Status;
        return _preferred
            ? new(status.Ready, status.Installed, status.Message)
            : new(false, status.Installed, "ใช้ CPU · ปิดการใช้ NVIDIA");
    }

    public static void End() => Stop();

    public static void Invalidate()
    {
        Stop();
        _probed = false;
    }

    public static Task<int> RunWorkerAsync(string path) =>
        Bind<Func<string, Task<int>>>(Desktop.GetType("Moxzk.Desktop.Processing.Gpu.GpuWorker", throwOnError: true)!,
            "RunAsync")(path);

    private static GpuStatus Status => (GpuStatus)Current.GetValue(null)!;

    private static T Bind<T>(Type type, string name) where T : Delegate =>
        (type.GetMethod(name, BindingFlags.Static | BindingFlags.Public)
            ?? throw new MissingMethodException(type.FullName, name)).CreateDelegate<T>();

    internal sealed record StatusInfo(bool Ready, bool Installed, string Message);
}

using System.ComponentModel;
using System.Diagnostics;

namespace Moxzk.Desktop.Mcp;

internal sealed class AssistantSession(AssistantRunPlan plan, bool installing)
{
    public AssistantRunPlan Plan => plan;
    public bool Draining { get; set; }
    public bool Connected { get; set; }
    public bool Failed { get; private set; }
    public bool ClosedByUser { get; private set; }
    public string Status => Draining ? "กำลังทำ Clean/Fit ที่เหลือ…" : Connected ? "ผู้ช่วยกำลังแปล…" :
        installing ? "กำลังติดตั้งหรือรอลงชื่อเข้าใช้…" : "รอผู้ช่วยเชื่อมต่อ…";
    private readonly DateTime _launchUtc = DateTime.UtcNow;
    private readonly long _started = Stopwatch.GetTimestamp();

    internal static string StatePath(Guid id) => Path.Combine(AssistantCliLauncher.TempDirectory, $"{id:N}.state");

    internal bool Stop()
    {
        var path = StatePath(plan.Id);
        try
        {
            // A delayed Windows Terminal tab must see cancellation even before it has published its PID.
            File.WriteAllText(path + ".stop", "");
            var state = File.Exists(path) ? File.ReadAllText(path).Trim() : "";
            if (state is "" or "done" or "failed") return true;
            var parts = state.Split('|');
            if (parts.Length != 2 || !int.TryParse(parts[0], out var pid) || pid <= 0 ||
                pid == Environment.ProcessId || !long.TryParse(parts[1], out var ticks)) return false;
            using var shell = Process.GetProcessById(pid);
            _ = shell.Handle; // Pin this process identity while checking and stopping the tree.
            if (shell.HasExited) return true;
            if (!string.Equals(shell.ProcessName, "powershell", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(shell.ProcessName, "pwsh", StringComparison.OrdinalIgnoreCase)) return false;
            var started = shell.StartTime.ToUniversalTime();
            if (started.Ticks != ticks || started < _launchUtc.AddSeconds(-1)) return false;
            shell.Kill(entireProcessTree: true);
            File.Delete(path);
            File.Delete(path + ".stop");
            return true;
        }
        catch (ArgumentException) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or
            InvalidOperationException or AggregateException or NotSupportedException) { return false; }
    }

    // wt.exe may exit immediately. PowerShell owns the marker until the CLI returns, even with -NoExit.
    public bool Poll()
    {
        var path = StatePath(plan.Id);
        try
        {
            var state = File.Exists(path) ? File.ReadAllText(path).Trim() : "";
            if (state == "done") return false;
            if (state == "failed") return Fail();
            if (!int.TryParse(state.Split('|')[0], out var pid))
                return Stopwatch.GetElapsedTime(_started) < TimeSpan.FromSeconds(45) || Fail();
            using var shell = Process.GetProcessById(pid);
            if (!shell.HasExited) return true;
            return ResolveAfterShellExit(path);
        }
        catch (ArgumentException) { return ResolveAfterShellExit(path); }
        catch (InvalidOperationException) { return ResolveAfterShellExit(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return Stopwatch.GetElapsedTime(_started) < TimeSpan.FromSeconds(45) || Fail();
        }
    }

    private bool ResolveAfterShellExit(string path)
    {
        try
        {
            var finalState = File.Exists(path) ? File.ReadAllText(path).Trim() : "";
            if (finalState == "done") return false;
            if (finalState == "failed") return Fail();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        ClosedByUser = true;
        return false;
    }

    private bool Fail() { Failed = true; return false; }
}

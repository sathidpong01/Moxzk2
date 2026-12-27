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
    private readonly long _started = Stopwatch.GetTimestamp();

    internal static string StatePath(Guid id) => Path.Combine(AssistantCliLauncher.TempDirectory, $"{id:N}.state");

    // wt.exe may exit immediately. PowerShell owns the marker until the CLI returns, even with -NoExit.
    public bool Poll()
    {
        var path = StatePath(plan.Id);
        try
        {
            var state = File.Exists(path) ? File.ReadAllText(path).Trim() : "";
            if (state == "done") return false;
            if (state == "failed") return Fail();
            if (!int.TryParse(state, out var pid))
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

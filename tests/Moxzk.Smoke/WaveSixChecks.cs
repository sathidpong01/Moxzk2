using System.Diagnostics;
using Moxzk.Desktop;
using Moxzk.Desktop.Mcp;
using Moxzk.Desktop.Ocr;

namespace Moxzk.Smoke;

internal static class WaveSixChecks
{
    private static void Check(bool pass, string message)
    {
        if (!pass) throw new InvalidOperationException(message);
    }

    internal static void Run()
    {
        var root = Directory.CreateTempSubdirectory("moxzk-wave6-");
        try
        {
            Runtime(root.FullName);
            Logs(root.FullName);
            StopAssistant(root.FullName);
            Console.WriteLine("PASS: Wave 6 stale/locked OneOCR runtimes, worker exit, guarded assistant tree stop, crash log rotation and secret omission.");
        }
        finally { root.Delete(true); }
    }

    private static void Runtime(string root)
    {
        string Fixture(int days)
        {
            var folder = Directory.CreateDirectory(Path.Combine(root, "moxzk-oneocr-" + Path.GetRandomFileName()));
            File.WriteAllText(Path.Combine(folder.FullName, "oneocr.dll"), "fake");
            File.WriteAllText(Path.Combine(folder.FullName, "oneocr.onemodel"), "fake");
            folder.LastWriteTimeUtc = DateTime.UtcNow.AddDays(-days);
            return folder.FullName;
        }
        var stale = Fixture(2);
        var active = Fixture(2);
        var fresh = Fixture(0);
        var unknown = Fixture(2);
        File.WriteAllText(Path.Combine(unknown, "notes.txt"), "owner");
        Directory.SetLastWriteTimeUtc(unknown, DateTime.UtcNow.AddDays(-2));
        using (File.Open(Path.Combine(active, "oneocr.onemodel"), FileMode.Open, FileAccess.Read, FileShare.None))
            OneOcr.SweepStale(root);
        Check(!Directory.Exists(stale) && File.Exists(Path.Combine(active, "oneocr.dll")) &&
            Directory.Exists(fresh) && File.Exists(Path.Combine(unknown, "oneocr.dll")), "Unsafe runtime sweep.");
        OneOcr.TryRemoveRuntime(Path.Combine(root, "other"), fresh);
        Check(Directory.Exists(fresh), "Cleanup crossed its root.");
        var worker = Directory.CreateTempSubdirectory("moxzk-oneocr-");
        var old = Environment.GetEnvironmentVariable("MOXZK_ONEOCR_PARENT");
        try
        {
            File.WriteAllText(Path.Combine(worker.FullName, "oneocr.onemodel"), "fixture");
            Environment.SetEnvironmentVariable("MOXZK_ONEOCR_PARENT", int.MaxValue.ToString());
            Check(UiPump.Wait(OneOcr.RunWorkerAsync(worker.FullName)) == 2 && !Directory.Exists(worker.FullName),
                "A worker with a dead parent left its runtime behind.");
        }
        finally { Environment.SetEnvironmentVariable("MOXZK_ONEOCR_PARENT", old); }
    }

    private static void Logs(string root)
    {
        var keep = Path.Combine(root, "notes.log");
        File.WriteAllText(keep, "owner");
        const string key = "AIzaSy123456789012345678901234567890123";
        for (var i = 0; i < 13; i++)
        {
            try { throw new IOException($"?key={key} Authorization: Bearer private-token\napi_key=secret"); }
            catch (IOException ex) { CrashLog.Write(new AggregateException("private-token", ex), $"test-{i}", root); }
        }
        var logs = Directory.GetFiles(root, "crash-*.log").Select(File.ReadAllText).ToArray();
        Check(logs.Length == 10 && File.Exists(keep) && logs.Any(t => t.Contains("test-12")) &&
            logs.All(t => t.Contains("UTC ") && t.Contains("Moxzk ") && t.Contains("System.IO.IOException") &&
                t.Contains("WaveSixChecks.Logs") && !t.Contains(key) && !t.Contains("private-token") && !t.Contains("secret")),
            "Crash log rotation, stack or redaction failed.");
    }

    private static void StopAssistant(string root)
    {
        var plan = new AssistantRunPlan(Guid.NewGuid(), new(), []);
        var session = new AssistantSession(plan, false);
        var state = AssistantSession.StatePath(plan.Id);
        Directory.CreateDirectory(AssistantCliLauncher.TempDirectory);
        var fake = Path.Combine(root, "wait.ps1");
        var marker = Path.Combine(root, "child.pid");
        File.WriteAllText(fake, """
            $child = Start-Process powershell.exe -ArgumentList '-NoProfile','-Command','Start-Sleep 60' -WindowStyle Hidden -PassThru
            [IO.File]::WriteAllText((Join-Path $PSScriptRoot 'child.pid'), [string]$child.Id)
            $child.WaitForExit()
            """);
        var files = AssistantCliLauncher.WriteLaunchFiles(new("test", fake, root, null, "low", false, "fixture", plan.Id), root);
        using var shell = Process.Start(new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            ArgumentList = { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", files.ScriptPath }
        })!;
        try
        {
            UiPump.Until(() => File.Exists(marker) && new FileInfo(marker).Length > 0);
            using var child = Process.GetProcessById(int.Parse(File.ReadAllText(marker)));
            var valid = File.ReadAllText(state);
            File.WriteAllText(state, $"{shell.Id}|1");
            Check(!session.Stop() && !shell.HasExited, "PID reuse guard did not reject a stale timestamp.");
            File.WriteAllText(state, valid);
            Check(session.Stop() && shell.WaitForExit(5000) && child.WaitForExit(5000), "Assistant subprocess tree survived disconnect.");
        }
        finally
        {
            if (!shell.HasExited) { shell.Kill(true); shell.WaitForExit(); }
            File.Delete(state);
            File.Delete(state + ".stop");
        }
    }
}

using System.Diagnostics;
using System.Globalization;

namespace Moxzk.Desktop.Processing.Gpu;

internal static class GpuHardware
{
    public static async Task<GpuAdapter?> FindAsync(CancellationToken token)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess) return null;
        var executable = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "nvidia-smi.exe");
        if (!File.Exists(executable)) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(6));
        using var process = new Process { StartInfo = new(executable)
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } };
        process.StartInfo.ArgumentList.Add("--query-gpu=index,name,memory.total,memory.free,compute_cap,driver_version,pci.bus_id");
        process.StartInfo.ArgumentList.Add("--format=csv,noheader,nounits");
        try
        {
            process.Start();
            using var cancel = timeout.Token.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); await error.ConfigureAwait(false);
            if (process.ExitCode != 0 || output.Length > 16384) return null;
            return Parse(output).Where(a => a.Supported).OrderByDescending(a => a.FreeBytes).FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception or OperationCanceledException)
        { token.ThrowIfCancellationRequested(); return null; }
    }
    internal static IEnumerable<GpuAdapter> Parse(string output)
    {
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split(',', StringSplitOptions.TrimEntries);
            if (fields.Length is not (6 or 7) || !int.TryParse(fields[0], out var index) || index < 0 || fields[1].Length > 256 ||
                !long.TryParse(fields[2], out var total) || !long.TryParse(fields[3], out var free) ||
                !decimal.TryParse(fields[4], CultureInfo.InvariantCulture, out var capability) ||
                !int.TryParse(fields[5].Split('.')[0], out var driver) || total <= 0 || total > 1024 * 1024 || free < 0 || free > total) continue;
            yield return new(index, fields[1], total * GpuMemoryPlan.MiB, free * GpuMemoryPlan.MiB, (int)(capability * 10), driver, fields.Length == 7 ? fields[6] : "");
        }
    }
}

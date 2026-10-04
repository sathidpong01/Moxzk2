param(
    [Parameter(Mandatory = $true)]
    [string]$Executable,
    [int]$TimeoutSeconds = 30
)

$ErrorActionPreference = "Stop"
$executablePath = (Resolve-Path -LiteralPath $Executable).Path

Add-Type @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public class WindowHelper {
    public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")]
    public static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    public static string GetProcessWindowTitle(int pid) {
        string foundTitle = null;
        EnumWindows((hWnd, lParam) => {
            uint procId;
            GetWindowThreadProcessId(hWnd, out procId);
            if (procId == pid && IsWindowVisible(hWnd)) {
                StringBuilder sb = new StringBuilder(256);
                GetWindowText(hWnd, sb, sb.Capacity);
                string title = sb.ToString();
                if (!string.IsNullOrWhiteSpace(title) && title != "Tooltip" && !title.StartsWith("_q_")) {
                    foundTitle = title;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);
        return foundTitle;
    }
}
"@ -ErrorAction SilentlyContinue

$process = Start-Process -FilePath $executablePath -WindowStyle Hidden -PassThru

try {
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    do {
        Start-Sleep -Milliseconds 250
        $process.Refresh()

        if ($process.HasExited) {
            throw "Bundle exited during startup with code $($process.ExitCode)."
        }

        $title = $process.MainWindowTitle
        if ([string]::IsNullOrWhiteSpace($title)) {
            $title = [WindowHelper]::GetProcessWindowTitle($process.Id)
        }

        if ($title -like "*Unhandled exception*") {
            throw "Bundle opened an unhandled-exception dialog: $title"
        }

        if (-not [string]::IsNullOrWhiteSpace($title)) {
            Write-Output "Bundle smoke test passed. Window title: $title"
            return
        }
    } while ([DateTime]::UtcNow -lt $deadline)

    throw "Bundle did not open a window within $TimeoutSeconds seconds."
}
finally {
    if (-not $process.HasExited) {
        & taskkill.exe /PID $process.Id /T /F | Out-Null
    }
}

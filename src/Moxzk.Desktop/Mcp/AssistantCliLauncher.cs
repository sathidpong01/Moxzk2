using System.Diagnostics;
using System.Text;

namespace Moxzk.Desktop.Mcp;

internal sealed record AssistantLaunchOptions(
    string PromptText, string? CliExecutablePath, string WorkingDirectory,
    string? ModelId, string Effort, bool InstallFirst, string ProjectTitle, Guid? RunId = null,
    IReadOnlyList<string>? WindowPrompts = null);

internal static class AssistantCliLauncher
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    public static string TempDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Moxzk", "assistant-runs");

    internal static (string PromptPath, string ScriptPath) WriteLaunchFiles(AssistantLaunchOptions options, string? tempDirOverride = null)
    {
        var tempDir = string.IsNullOrWhiteSpace(tempDirOverride) ? TempDirectory : tempDirOverride;
        Directory.CreateDirectory(tempDir);
        var runId = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24];
        var scriptPath = Path.Combine(tempDir, $"launch-{runId}.ps1");
        if (options.WindowPrompts is { Count: > 1 } windows)
        {
            var windowPaths = new List<string>(windows.Count);
            for (var i = 0; i < windows.Count; i++)
            {
                var wp = Path.Combine(tempDir, $"prompt-{runId}-w{i + 1:00}.txt");
                File.WriteAllText(wp, windows[i] ?? "", Utf8NoBom);
                windowPaths.Add(wp);
            }
            File.WriteAllText(scriptPath, BuildWindowedLaunchScript(options, windowPaths), Utf8WithBom);
            return (windowPaths[0], scriptPath);
        }
        var promptPath = Path.Combine(tempDir, $"prompt-{runId}.txt");
        File.WriteAllText(promptPath, options.PromptText ?? "", Utf8NoBom);
        File.WriteAllText(scriptPath, BuildLaunchScript(options, promptPath), Utf8WithBom);
        return (promptPath, scriptPath);
    }

    internal static ProcessStartInfo BuildTerminalStartInfo(string scriptPath, string workingDirectory, string? wtPath, string title)
    {
        var safeTitle = SanitizeTitle(title);
        if (!string.IsNullOrWhiteSpace(wtPath))
        {
            var psi = new ProcessStartInfo { FileName = wtPath, WorkingDirectory = workingDirectory, UseShellExecute = false };
            foreach (var arg in new[] { "new-tab", "--title", safeTitle, "-d", workingDirectory, "powershell.exe", "-NoLogo", "-NoExit", "-ExecutionPolicy", "Bypass", "-File", scriptPath })
                psi.ArgumentList.Add(arg);
            return psi;
        }
        return new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoLogo -NoExit -ExecutionPolicy Bypass -File \"{scriptPath.Replace("\"", "\\\"")}\"",
            WorkingDirectory = workingDirectory,
            UseShellExecute = true
        };
    }

    internal static void CleanupOldFiles(string tempDir, TimeSpan maxAge)
    {
        if (string.IsNullOrWhiteSpace(tempDir) || !Directory.Exists(tempDir)) return;
        var cutoffUtc = DateTime.UtcNow - maxAge;
        IEnumerable<string> files;
        try { files = Directory.EnumerateFiles(tempDir, "*", SearchOption.TopDirectoryOnly); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        foreach (var file in files)
        {
            try { if (File.GetLastWriteTimeUtc(file) < cutoffUtc) File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    public static Process? Launch(AssistantLaunchOptions options)
    {
        CleanupOldFiles(TempDirectory, TimeSpan.FromDays(1));
        var workDir = string.IsNullOrWhiteSpace(options.WorkingDirectory) ? AssistantCliSetup.WorkspaceDirectory : options.WorkingDirectory;
        Directory.CreateDirectory(workDir);
        var (_, scriptPath) = WriteLaunchFiles(options with { WorkingDirectory = workDir });
        var title = string.IsNullOrWhiteSpace(options.ProjectTitle) ? "ผู้ช่วยแปล Moxzk" : $"ผู้ช่วยแปล Moxzk · {options.ProjectTitle.Trim()}";
        return Process.Start(BuildTerminalStartInfo(scriptPath, workDir, AssistantCliSetup.LocateWindowsTerminal(), title));
    }

    private static string InstallScript(AssistantLaunchOptions options) => !options.InstallFirst ? "" : $$"""
                Write-Host 'กำลังติดตั้งโปรแกรมผู้ช่วยแปล (Antigravity CLI)…' -ForegroundColor Cyan
                Write-Host 'หากระบบสอบถามสิทธิ์หรือการเชื่อมต่ออินเทอร์เน็ต กรุณากดอนุญาต' -ForegroundColor Gray
                try {
                    $prevPreference = $ErrorActionPreference
                    $ErrorActionPreference = 'Stop'
                    {{AssistantCliSetup.InstallCommand}}
                    $ErrorActionPreference = $prevPreference
                } catch {
                    $ErrorActionPreference = 'Continue'
                    Write-Host ''
                    Write-Host 'ติดตั้งโปรแกรมผู้ช่วยไม่สำเร็จ (อาจถูกอินเทอร์เน็ต ไฟร์วอลล์ หรือแอนตี้ไวรัสบล็อก)' -ForegroundColor Red
                    Write-Host "รายละเอียด: $($_.Exception.Message)" -ForegroundColor DarkGray
                    Write-Host 'วิธีแก้ไข: ลองเปิด PowerShell ใหม่แล้ววางคำสั่งนี้ด้วยตนเอง:' -ForegroundColor Yellow
                    Write-Host '  {{AssistantCliSetup.InstallCommand}}' -ForegroundColor White
                    exit 1
                }
                $machinePath = [Environment]::GetEnvironmentVariable('Path', 'Machine')
                $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')
                $env:Path = (@($machinePath, $userPath, $env:Path) | Where-Object { $_ }) -join ';'
                $agy = ''
                foreach ($c in @((Join-Path $env:LOCALAPPDATA 'agy\bin\agy.exe'), (Join-Path $env:USERPROFILE '.local\bin\agy.exe'))) {
                    if ($c -and (Test-Path -LiteralPath $c)) { $agy = $c; break }
                }
                if (-not $agy) {
                    $cmd = Get-Command agy.exe, agy.cmd, agy -ErrorAction SilentlyContinue | Select-Object -First 1
                    if ($cmd) { $agy = $cmd.Source }
                }
                if (-not $agy) {
                    Write-Host ''
                    Write-Host 'ติดตั้งเสร็จแล้วแต่ยังไม่พบไฟล์โปรแกรมผู้ช่วย (agy.exe)' -ForegroundColor Red
                    Write-Host 'วิธีแก้ไข: ลองปิดหน้าต่างนี้ เปิด PowerShell ใหม่แล้วรันคำสั่ง:' -ForegroundColor Yellow
                    Write-Host '  {{AssistantCliSetup.InstallCommand}}' -ForegroundColor White
                    exit 1
                }
                Write-Host ''
                Write-Host 'ติดตั้งโปรแกรมผู้ช่วยเรียบร้อยแล้ว! กำลังตรวจสอบบัญชี Google…' -ForegroundColor Green
                $ErrorActionPreference = 'Continue'
                & $agy login --status *> $null
                if ($LASTEXITCODE -ne 0) {
                    Write-Host 'กำลังเปิดเบราว์เซอร์เพื่อลงชื่อเข้าใช้บัญชี Google ครั้งแรก…' -ForegroundColor Cyan
                    & $agy login
                    if ($LASTEXITCODE -ne 0) {
                        Write-Host 'ยังไม่ได้ลงชื่อเข้าใช้บัญชี Google · เปิดผู้ช่วยแปลอีกครั้งเมื่อพร้อม' -ForegroundColor Yellow
                        exit 1
                    }
                }
            """;

    private static string RunStart(Guid? id) => id is not { } runId ? "" : $$"""
        $env:MOXZK_ASSISTANT_RUN = '{{runId}}'
        $statePath = '{{Escape(AssistantSession.StatePath(runId))}}'
        $started = [Diagnostics.Process]::GetCurrentProcess().StartTime.ToUniversalTime().Ticks
        [IO.File]::WriteAllText($statePath, "$PID|$started")
        if ([IO.File]::Exists("$statePath.stop")) { exit 0 }
        """;

    private static string BuildLaunchScript(AssistantLaunchOptions options, string promptPath)
    {
        var workDir = Escape(options.WorkingDirectory);
        var prompt = Escape(promptPath);
        var cli = Escape(options.CliExecutablePath ?? "");
        var modelId = string.IsNullOrWhiteSpace(options.ModelId) ? null : Escape(options.ModelId.Trim());
        var effort = Escape(string.IsNullOrWhiteSpace(options.Effort) ? "medium" : options.Effort.Trim());
        var title = Escape(string.IsNullOrWhiteSpace(options.ProjectTitle) ? "Moxzk" : options.ProjectTitle.Trim());
        var runStart = RunStart(options.RunId);
        var runEnd = options.RunId.HasValue
            ? "    $result = if ($completed) { 'done' } else { 'failed' }\r\n    [IO.File]::WriteAllText($statePath, $result)\r\n    Remove-Item Env:MOXZK_ASSISTANT_RUN -ErrorAction SilentlyContinue"
            : "";
        var invoke = modelId is not null
            ? $"    $modelArgs = @('--model', '{modelId}') + $baseArgs\r\n    & $agy @modelArgs"
            : "    & $agy @baseArgs";

        return $$"""
            [Console]::InputEncoding = [Console]::OutputEncoding = $OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            try { & chcp.com 65001 | Out-Null } catch {}
            $workDir = '{{workDir}}'
            $promptPath = '{{prompt}}'
            $agy = '{{cli}}'

            {{runStart}}
            $completed = $false
            try {
                if ($workDir -and (Test-Path -LiteralPath $workDir)) { Set-Location -LiteralPath $workDir }
            {{InstallScript(options)}}
                if (-not $agy -or -not (Test-Path -LiteralPath $agy)) {
                    $cmd = Get-Command agy.exe, agy.cmd, agy -ErrorAction SilentlyContinue | Select-Object -First 1
                    if ($cmd) { $agy = $cmd.Source }
                }
                if (-not $agy) {
                    Write-Host 'ไม่พบโปรแกรมผู้ช่วย (agy.exe) ในเครื่องนี้' -ForegroundColor Red
                    Write-Host 'ติดตั้งได้ด้วยคำสั่ง: {{AssistantCliSetup.InstallCommand}}' -ForegroundColor Yellow
                    exit 1
                }
                $prompt = [System.IO.File]::ReadAllText($promptPath, [System.Text.UTF8Encoding]::new($false))
                Write-Host 'กำลังเปิดผู้ช่วยแปลสำหรับโปรเจกต์: {{title}}' -ForegroundColor Cyan
                $baseArgs = @('--effort', '{{effort}}', '-i', $prompt)
                $ErrorActionPreference = 'Continue'
            {{invoke}}
                $completed = $? -and ($LASTEXITCODE -eq 0)
            } finally {
            {{runEnd}}
                if ($promptPath -and (Test-Path -LiteralPath $promptPath)) {
                    Remove-Item -LiteralPath $promptPath -Force -ErrorAction SilentlyContinue
                }
            }
            """;
    }

    private static string BuildWindowedLaunchScript(AssistantLaunchOptions options, IReadOnlyList<string> promptPaths)
    {
        var workDir = Escape(options.WorkingDirectory);
        var cli = Escape(options.CliExecutablePath ?? "");
        var modelId = string.IsNullOrWhiteSpace(options.ModelId) ? null : Escape(options.ModelId.Trim());
        var effort = Escape(string.IsNullOrWhiteSpace(options.Effort) ? "medium" : options.Effort.Trim());
        var title = Escape(string.IsNullOrWhiteSpace(options.ProjectTitle) ? "Moxzk" : options.ProjectTitle.Trim());
        var runStart = RunStart(options.RunId);
        var runEnd = options.RunId.HasValue
            ? "    $result = if ($completed) { 'done' } else { 'failed' }\r\n    [IO.File]::WriteAllText($statePath, $result)\r\n    Remove-Item Env:MOXZK_ASSISTANT_RUN -ErrorAction SilentlyContinue"
            : "";
        var pathArray = string.Join(", ", promptPaths.Select(p => $"'{Escape(p)}'"));
        var invoke = modelId is not null
            ? $"        $modelArgs = @('--model', '{modelId}') + $baseArgs\r\n        & $agy @modelArgs"
            : "        & $agy @baseArgs";

        return $$"""
            [Console]::InputEncoding = [Console]::OutputEncoding = $OutputEncoding = [System.Text.UTF8Encoding]::new($false)
            try { & chcp.com 65001 | Out-Null } catch {}
            $workDir = '{{workDir}}'
            $promptPaths = @({{pathArray}})
            $agy = '{{cli}}'

            {{runStart}}
            $completed = $false
            try {
                if ($workDir -and (Test-Path -LiteralPath $workDir)) { Set-Location -LiteralPath $workDir }
            {{InstallScript(options)}}
                if (-not $agy -or -not (Test-Path -LiteralPath $agy)) {
                    $cmd = Get-Command agy.exe, agy.cmd, agy -ErrorAction SilentlyContinue | Select-Object -First 1
                    if ($cmd) { $agy = $cmd.Source }
                }
                if (-not $agy) {
                    Write-Host 'ไม่พบโปรแกรมผู้ช่วย (agy.exe) ในเครื่องนี้' -ForegroundColor Red
                    Write-Host 'ติดตั้งได้ด้วยคำสั่ง: {{AssistantCliSetup.InstallCommand}}' -ForegroundColor Yellow
                    exit 1
                }
                $ErrorActionPreference = 'Continue'
                $allOk = $true
                for ($i = 0; $i -lt $promptPaths.Count; $i++) {
                    $wp = $promptPaths[$i]
                    $winNum = $i + 1
                    $total = $promptPaths.Count
                    $prompt = [System.IO.File]::ReadAllText($wp, [System.Text.UTF8Encoding]::new($false))
                    Write-Host ("กำลังรันชุดที่ $winNum/$total (เริ่มงาน): " + '{{title}}') -ForegroundColor Cyan
                    $baseArgs = @('--effort', '{{effort}}', '-p', $prompt)
            {{invoke}}
                    if (-not ($? -and ($LASTEXITCODE -eq 0))) {
                        Write-Host "ชุดที่ $winNum/$total หยุดทำงาน (exit=$LASTEXITCODE)" -ForegroundColor Yellow
                        $allOk = $false
                        break
                    }
                    Write-Host "เสร็จสิ้นชุดที่ $winNum/$total" -ForegroundColor Green
                }
                $completed = $allOk
            } finally {
            {{runEnd}}
                foreach ($wp in $promptPaths) {
                    if ($wp -and (Test-Path -LiteralPath $wp)) {
                        Remove-Item -LiteralPath $wp -Force -ErrorAction SilentlyContinue
                    }
                }
            }
            """;
    }

    private static string Escape(string value) =>
        string.IsNullOrEmpty(value) ? "" : value.Replace("\r", " ").Replace("\n", " ").Replace("'", "''");

    private static string SanitizeTitle(string title)
    {
        var trimmed = string.IsNullOrWhiteSpace(title) ? "ผู้ช่วยแปล Moxzk" : title.Trim();
        var cleaned = new string(trimmed.Select(ch => char.IsControl(ch) || ch == ';' ? ' ' : ch).ToArray()).Trim();
        return cleaned.Length == 0 ? "ผู้ช่วยแปล Moxzk" : cleaned;
    }
}

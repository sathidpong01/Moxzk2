using System.Diagnostics;
using System.Text;

namespace Moxzk.Desktop.Mcp;

internal sealed record AssistantLaunchOptions(
    string PromptText,
    string? CliExecutablePath,
    string WorkingDirectory,
    string? ModelId,
    string Effort,
    bool InstallFirst,
    string ProjectTitle, Guid? RunId = null);

internal static class AssistantCliLauncher
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    public static string TempDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Moxzk",
        "assistant-runs");

    internal static (string PromptPath, string ScriptPath) WriteLaunchFiles(
        AssistantLaunchOptions options,
        string? tempDirOverride = null)
    {
        var tempDir = string.IsNullOrWhiteSpace(tempDirOverride) ? TempDirectory : tempDirOverride;
        Directory.CreateDirectory(tempDir);

        var runId = $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..24];
        var promptPath = Path.Combine(tempDir, $"prompt-{runId}.txt");
        var scriptPath = Path.Combine(tempDir, $"launch-{runId}.ps1");

        File.WriteAllText(promptPath, options.PromptText ?? "", Utf8NoBom);
        var scriptContent = BuildLaunchScript(options, promptPath);
        File.WriteAllText(scriptPath, scriptContent, Utf8WithBom);

        return (promptPath, scriptPath);
    }

    internal static ProcessStartInfo BuildTerminalStartInfo(
        string scriptPath,
        string workingDirectory,
        string? wtPath,
        string title)
    {
        var safeTitle = SanitizeTitle(title);

        if (!string.IsNullOrWhiteSpace(wtPath))
        {
            var psi = new ProcessStartInfo
            {
                FileName = wtPath,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false
            };
            psi.ArgumentList.Add("new-tab");
            psi.ArgumentList.Add("--title");
            psi.ArgumentList.Add(safeTitle);
            psi.ArgumentList.Add("-d");
            psi.ArgumentList.Add(workingDirectory);
            psi.ArgumentList.Add("powershell.exe");
            psi.ArgumentList.Add("-NoLogo");
            psi.ArgumentList.Add("-NoExit");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(scriptPath);
            return psi;
        }

        var escapedScript = scriptPath.Replace("\"", "\\\"");
        return new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoLogo -NoExit -ExecutionPolicy Bypass -File \"{escapedScript}\"",
            WorkingDirectory = workingDirectory,
            UseShellExecute = true
        };
    }

    internal static void CleanupOldFiles(string tempDir, TimeSpan maxAge)
    {
        if (string.IsNullOrWhiteSpace(tempDir) || !Directory.Exists(tempDir))
            return;

        var cutoffUtc = DateTime.UtcNow - maxAge;
        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(tempDir, "*", SearchOption.TopDirectoryOnly);
        }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }

        foreach (var file in files)
        {
            try
            {
                var lastWriteUtc = File.GetLastWriteTimeUtc(file);
                if (lastWriteUtc < cutoffUtc)
                    File.Delete(file);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public static Process? Launch(AssistantLaunchOptions options)
    {
        CleanupOldFiles(TempDirectory, TimeSpan.FromDays(1));

        var workingDirectory = string.IsNullOrWhiteSpace(options.WorkingDirectory)
            ? AssistantCliSetup.WorkspaceDirectory
            : options.WorkingDirectory;
        Directory.CreateDirectory(workingDirectory);

        var normalizedOptions = options with { WorkingDirectory = workingDirectory };
        var (_, scriptPath) = WriteLaunchFiles(normalizedOptions);
        var wtPath = AssistantCliSetup.LocateWindowsTerminal();
        var title = string.IsNullOrWhiteSpace(options.ProjectTitle)
            ? "ผู้ช่วยแปล Moxzk"
            : $"ผู้ช่วยแปล Moxzk · {options.ProjectTitle.Trim()}";
        var startInfo = BuildTerminalStartInfo(scriptPath, workingDirectory, wtPath, title);
        return Process.Start(startInfo);
    }

    private static string BuildLaunchScript(AssistantLaunchOptions options, string promptPath)
    {
        var sb = new StringBuilder();
        var escapedWorkDir = EscapePowerShellSingleQuoted(options.WorkingDirectory);
        var escapedPromptPath = EscapePowerShellSingleQuoted(promptPath);
        var escapedCliPath = EscapePowerShellSingleQuoted(options.CliExecutablePath ?? "");
        var modelId = string.IsNullOrWhiteSpace(options.ModelId) ? null : options.ModelId.Trim();
        var effort = string.IsNullOrWhiteSpace(options.Effort) ? "medium" : options.Effort.Trim();
        var projectTitle = string.IsNullOrWhiteSpace(options.ProjectTitle) ? "Moxzk" : options.ProjectTitle.Trim();

        sb.AppendLine("[Console]::InputEncoding = [Console]::OutputEncoding = $OutputEncoding = [System.Text.UTF8Encoding]::new($false)");
        sb.AppendLine("try { & chcp.com 65001 | Out-Null } catch {}");
        sb.AppendLine($"$workDir = '{escapedWorkDir}'");
        sb.AppendLine($"$promptPath = '{escapedPromptPath}'");
        sb.AppendLine($"$agy = '{escapedCliPath}'");
        sb.AppendLine();
        if (options.RunId is { } runId)
        {
            sb.AppendLine($"$env:MOXZK_ASSISTANT_RUN = '{runId}'");
            sb.AppendLine($"$statePath = '{EscapePowerShellSingleQuoted(AssistantSession.StatePath(runId))}'");
            sb.AppendLine("[IO.File]::WriteAllText($statePath, [string]$PID)");
        }
        sb.AppendLine("$completed = $false");
        sb.AppendLine("try {");
        sb.AppendLine("    if ($workDir -and (Test-Path -LiteralPath $workDir)) {");
        sb.AppendLine("        Set-Location -LiteralPath $workDir");
        sb.AppendLine("    }");
        sb.AppendLine();

        if (options.InstallFirst)
        {
            sb.AppendLine("    Write-Host 'กำลังติดตั้งโปรแกรมผู้ช่วยแปล (Antigravity CLI)…' -ForegroundColor Cyan");
            sb.AppendLine("    Write-Host 'หากระบบสอบถามสิทธิ์หรือการเชื่อมต่ออินเทอร์เน็ต กรุณากดอนุญาต' -ForegroundColor Gray");
            sb.AppendLine("    try {");
            sb.AppendLine("        $prevPreference = $ErrorActionPreference");
            sb.AppendLine("        $ErrorActionPreference = 'Stop'");
            sb.AppendLine($"        {AssistantCliSetup.InstallCommand}");
            sb.AppendLine("        $ErrorActionPreference = $prevPreference");
            sb.AppendLine("    } catch {");
            sb.AppendLine("        $ErrorActionPreference = 'Continue'");
            sb.AppendLine("        Write-Host ''");
            sb.AppendLine("        Write-Host 'ติดตั้งโปรแกรมผู้ช่วยไม่สำเร็จ (อาจถูกอินเทอร์เน็ต ไฟร์วอลล์ หรือแอนตี้ไวรัสบล็อก)' -ForegroundColor Red");
            sb.AppendLine("        Write-Host \"รายละเอียด: $($_.Exception.Message)\" -ForegroundColor DarkGray");
            sb.AppendLine("        Write-Host 'วิธีแก้ไข: ลองเปิด PowerShell ใหม่แล้ววางคำสั่งนี้ด้วยตนเอง:' -ForegroundColor Yellow");
            sb.AppendLine($"        Write-Host '  {AssistantCliSetup.InstallCommand}' -ForegroundColor White");
            sb.AppendLine("        exit 1");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine("    $machinePath = [Environment]::GetEnvironmentVariable('Path', 'Machine')");
            sb.AppendLine("    $userPath = [Environment]::GetEnvironmentVariable('Path', 'User')");
            sb.AppendLine("    $env:Path = (@($machinePath, $userPath, $env:Path) | Where-Object { $_ }) -join ';'");
            sb.AppendLine("    $candidates = @(");
            sb.AppendLine("        (Join-Path $env:LOCALAPPDATA 'agy\\bin\\agy.exe'),");
            sb.AppendLine("        (Join-Path $env:USERPROFILE '.local\\bin\\agy.exe')");
            sb.AppendLine("    )");
            sb.AppendLine("    $agy = ''");
            sb.AppendLine("    foreach ($c in $candidates) {");
            sb.AppendLine("        if ($c -and (Test-Path -LiteralPath $c)) { $agy = $c; break }");
            sb.AppendLine("    }");
            sb.AppendLine("    if (-not $agy) {");
            sb.AppendLine("        $cmd = Get-Command agy.exe, agy.cmd, agy -ErrorAction SilentlyContinue | Select-Object -First 1");
            sb.AppendLine("        if ($cmd) { $agy = $cmd.Source }");
            sb.AppendLine("    }");
            sb.AppendLine("    if (-not $agy) {");
            sb.AppendLine("        Write-Host ''");
            sb.AppendLine("        Write-Host 'ติดตั้งเสร็จแล้วแต่ยังไม่พบไฟล์โปรแกรมผู้ช่วย (agy.exe)' -ForegroundColor Red");
            sb.AppendLine("        Write-Host 'วิธีแก้ไข: ลองปิดหน้าต่างนี้ เปิด PowerShell ใหม่แล้วรันคำสั่ง:' -ForegroundColor Yellow");
            sb.AppendLine($"        Write-Host '  {AssistantCliSetup.InstallCommand}' -ForegroundColor White");
            sb.AppendLine("        exit 1");
            sb.AppendLine("    }");
            sb.AppendLine();
            sb.AppendLine("    Write-Host ''");
            sb.AppendLine("    Write-Host 'ติดตั้งโปรแกรมผู้ช่วยเรียบร้อยแล้ว! กำลังตรวจสอบบัญชี Google…' -ForegroundColor Green");
            sb.AppendLine("    $ErrorActionPreference = 'Continue'");
            sb.AppendLine("    & $agy login --status *> $null");
            sb.AppendLine("    if ($LASTEXITCODE -ne 0) {");
            sb.AppendLine("        Write-Host 'กำลังเปิดเบราว์เซอร์เพื่อลงชื่อเข้าใช้บัญชี Google ครั้งแรก…' -ForegroundColor Cyan");
            sb.AppendLine("        & $agy login");
            sb.AppendLine("        if ($LASTEXITCODE -ne 0) {");
            sb.AppendLine("            Write-Host 'ยังไม่ได้ลงชื่อเข้าใช้บัญชี Google · เปิดผู้ช่วยแปลอีกครั้งเมื่อพร้อม' -ForegroundColor Yellow");
            sb.AppendLine("            exit 1");
            sb.AppendLine("        }");
            sb.AppendLine("    }");
            sb.AppendLine();
        }

        sb.AppendLine("    if (-not $agy -or -not (Test-Path -LiteralPath $agy)) {");
        sb.AppendLine("        $cmd = Get-Command agy.exe, agy.cmd, agy -ErrorAction SilentlyContinue | Select-Object -First 1");
        sb.AppendLine("        if ($cmd) { $agy = $cmd.Source }");
        sb.AppendLine("    }");
        sb.AppendLine("    if (-not $agy) {");
        sb.AppendLine("        Write-Host 'ไม่พบโปรแกรมผู้ช่วย (agy.exe) ในเครื่องนี้' -ForegroundColor Red");
        sb.AppendLine($"        Write-Host 'ติดตั้งได้ด้วยคำสั่ง: {AssistantCliSetup.InstallCommand}' -ForegroundColor Yellow");
        sb.AppendLine("        exit 1");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.AppendLine("    $prompt = [System.IO.File]::ReadAllText($promptPath, [System.Text.UTF8Encoding]::new($false))");
        sb.AppendLine($"    Write-Host 'กำลังเปิดผู้ช่วยแปลสำหรับโปรเจกต์: {EscapePowerShellSingleQuoted(projectTitle)}' -ForegroundColor Cyan");
        sb.AppendLine($"    $baseArgs = @('--effort', '{EscapePowerShellSingleQuoted(effort)}', '-i', $prompt)");
        sb.AppendLine("    $ErrorActionPreference = 'Continue'");

        if (modelId is not null)
        {
            sb.AppendLine($"    $modelArgs = @('--model', '{EscapePowerShellSingleQuoted(modelId)}') + $baseArgs");
            sb.AppendLine("    & $agy @modelArgs");
        }
        else
        {
            sb.AppendLine("    & $agy @baseArgs");
        }

        sb.AppendLine("    $completed = $? -and ($LASTEXITCODE -eq 0)");
        sb.AppendLine("} finally {");
        if (options.RunId.HasValue)
        {
            sb.AppendLine("    $result = if ($completed) { 'done' } else { 'failed' }");
            sb.AppendLine("    [IO.File]::WriteAllText($statePath, $result)");
            sb.AppendLine("    Remove-Item Env:MOXZK_ASSISTANT_RUN -ErrorAction SilentlyContinue");
        }
        sb.AppendLine("    if ($promptPath -and (Test-Path -LiteralPath $promptPath)) {");
        sb.AppendLine("        Remove-Item -LiteralPath $promptPath -Force -ErrorAction SilentlyContinue");
        sb.AppendLine("    }");
        sb.AppendLine("}");

        return sb.ToString();
    }

    private static string EscapePowerShellSingleQuoted(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        return value
            .Replace("\r", " ")
            .Replace("\n", " ")
            .Replace("'", "''");
    }

    private static string SanitizeTitle(string title)
    {
        var trimmed = string.IsNullOrWhiteSpace(title) ? "ผู้ช่วยแปล Moxzk" : title.Trim();
        var cleaned = new StringBuilder(trimmed.Length);
        foreach (var ch in trimmed)
        {
            if (char.IsControl(ch) || ch == ';')
                cleaned.Append(' ');
            else
                cleaned.Append(ch);
        }

        var result = cleaned.ToString().Trim();
        return result.Length == 0 ? "ผู้ช่วยแปล Moxzk" : result;
    }
}

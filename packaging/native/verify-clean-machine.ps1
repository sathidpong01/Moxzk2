param(
    [Parameter(Mandatory)][string]$KitDirectory,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [switch]$ValidateOnly
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Safe-Path([string]$Root, [string]$Relative) {
    if ([string]::IsNullOrWhiteSpace($Relative) -or $Relative -match '[:\\<>"|?*\x00-\x1f]' -or
        $Relative -match '(^|/)(\.|\.\.|)(/|$)' -or $Relative -match '[. ](/|$)' -or
        $Relative -match '(?i)(^|/)(con|prn|aux|nul|com[1-9]|lpt[1-9])(\.|/|$)') {
        throw "Unsafe relative path: $Relative"
    }
    $path = [IO.Path]::GetFullPath((Join-Path $Root $Relative))
    if (-not $path.StartsWith($Root.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Path escaped root: $Relative"
    }
    $cursor = $path
    while ($cursor) {
        if ((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Reparse points are forbidden: $cursor"
        }
        $cursor = [IO.Path]::GetDirectoryName($cursor)
    }
    return $path
}

function Check-File([string]$Path, $Entry) {
    $file = Get-Item -LiteralPath $Path
    if ($file.PSIsContainer -or [string]$Entry.sha256 -notmatch '^[a-fA-F0-9]{64}$' -or
        $Entry.size -lt 0 -or $file.Length -ne $Entry.size -or
        (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash -ine $Entry.sha256) {
        throw "Size/hash mismatch: $Path"
    }
}

function Native-Registration {
    $key = '{B9D07E6C-9A28-40A1-B69F-F6B9F2C95B7E}_is1'
    foreach ($root in @('HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall',
        'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall',
        'HKCU:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall',
        'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall')) {
        if (Test-Path -LiteralPath "$root\$key") { return $true }
    }
    return $false
}

function Quote-Argument([string]$Value) {
    if ($Value.Contains('"') -or $Value -match '[\r\n]' -or $Value.EndsWith('\')) { throw "Unsupported process argument: $Value" }
    return '"' + $Value + '"'
}

function Run-Process([string]$Name, [string]$Executable, [string[]]$Arguments, [int]$Seconds = 240) {
    $record = [ordered]@{ name = $Name; executable = $Executable; arguments = $Arguments; exit_code = $null; status = 'FAIL'; started_utc = [DateTime]::UtcNow.ToString('o') }
    $script:commands.Add($record)
    $process = Start-Process -FilePath $Executable -ArgumentList (($Arguments | ForEach-Object { Quote-Argument $_ }) -join ' ') -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput (Join-Path $output "$Name-stdout.txt") -RedirectStandardError (Join-Path $output "$Name-stderr.txt")
    # PS 5.1 must retain the native handle before exit to expose ExitCode.
    $null = $process.Handle
    if (-not $process.WaitForExit($Seconds * 1000)) {
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        throw "$Name timed out after $Seconds seconds"
    }
    $process.WaitForExit()
    $record.exit_code = $process.ExitCode
    if ($process.ExitCode -ne 0) { throw "$Name exited $($process.ExitCode); inspect $Name-stderr.txt and installer logs." }
    $record.status = 'PASS'
}

$kit = (Resolve-Path -LiteralPath $KitDirectory).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $output) -or $output.StartsWith($kit.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'OutputDirectory must be new and outside KitDirectory.'
}
$null = Safe-Path ([IO.Path]::GetDirectoryName($output)) ([IO.Path]::GetFileName($output))
$null = New-Item -ItemType Directory -Path $output
$commands = [Collections.Generic.List[object]]::new()
$report = [ordered]@{
    schema_version = 1; status = 'FAIL'; g7 = 'MANUAL REQUIRED'; release_accepted = $false
    clean_machine_proven = $false; host = [Environment]::OSVersion.VersionString
    powershell = $PSVersionTable.PSVersion.ToString(); kit = $kit; output = $output
    validate_only = [bool]$ValidateOnly; commands = $commands; installed_hashes = @(); kit_validation = 'NOT RUN'
    checks = [ordered]@{ base = 'NOT RUN'; import = 'NOT RUN'; canvas = 'NOT RUN'; translation = 'NOT RUN'; detect = 'NOT RUN'; ocr = 'NOT RUN'; 'ocr-paddle' = 'NOT RUN'; clean = 'NOT RUN'; 'clean-aot' = 'NOT RUN'; 'ocr-oneocr' = 'NOT RUN (worker absent from Candidate)' }
    manual_required = @('Independent fresh Windows 10 and Windows 11 evidence without Python/developer runtimes',
        'Physical Thai/Japanese/Chinese IME composition, plus English caret and selection', 'Process/DLL/file audit and hardware/provider matrix',
        'Upgrade and owner-data preservation checks', 'Legal redistribution review and owner whole-chapter acceptance')
    error = $null; uninstall = 'NOT RUN'
}
$fixtureProcess = $null
$installAttempted = $false
$install = Join-Path $output 'installed'
$savedEnvironment = @{}
$exitCode = 1
try {
    $manifestPath = Safe-Path $kit 'kit-manifest.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    if ($manifest.schema_version -ne 1 -or @($manifest.files).Count -eq 0) { throw 'Expected nonempty kit schema_version 1.' }
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $manifest.files) {
        $relative = [string]$entry.relative_path
        if (-not $seen.Add($relative)) { throw "Case-insensitive kit collision: $relative" }
        Check-File (Safe-Path $kit $relative) $entry
    }
    foreach ($relative in @($manifest.installer, $manifest.stage_manifest, $manifest.fixture_project, $manifest.fixture_image, 'tools/translation-fixture.ps1')) {
        $null = Safe-Path $kit ([string]$relative)
        if (-not $seen.Contains([string]$relative)) { throw "Required kit file is not hash checked: $relative" }
    }
    $stagePath = Safe-Path $kit $manifest.stage_manifest
    $stage = Get-Content -LiteralPath $stagePath -Raw | ConvertFrom-Json
    if ($stage.schema_version -ne 1 -or @($stage.files).Count -eq 0 -or $stage.release_accepted -ne $false) { throw 'Expected unaccepted stage schema_version 1.' }
    $stageSeen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in $stage.files) {
        $relative = [string]$entry.relative_path
        $null = Safe-Path $output $relative
        if (-not $stageSeen.Add($relative)) { throw "Case-insensitive stage collision: $relative" }
        if ($relative -notmatch '^(app|models|prerequisites)/' -or $entry.sha256 -notmatch '^[a-fA-F0-9]{64}$' -or $entry.size -lt 0) { throw "Invalid stage entry: $relative" }
    }
    if (-not $stageSeen.Contains('app/moxzk-native-app.exe')) { throw 'Native application missing from stage manifest.' }
    $hasOneOcr = $stageSeen.Contains('app/moxzk-oneocr-worker.exe')
    if ($hasOneOcr) {
        if (-not $manifest.PSObject.Properties['oneocr_fixture_image']) { throw 'OneOCR Candidate requires oneocr_fixture_image in kit manifest.' }
        $null = Safe-Path $kit ([string]$manifest.oneocr_fixture_image)
        if (-not $seen.Contains([string]$manifest.oneocr_fixture_image)) { throw 'OneOCR fixture is not hash checked.' }
        $report.checks['ocr-oneocr'] = 'NOT RUN'
    }
    foreach ($name in @('manga_fixture_image', 'paddle_fixture_image')) {
        if ($manifest.PSObject.Properties[$name]) {
            $null = Safe-Path $kit ([string]$manifest.$name)
            if (-not $seen.Contains([string]$manifest.$name)) { throw "OCR fixture is not hash checked: $name" }
        }
    }
    $report.kit_manifest_sha256 = (Get-FileHash -LiteralPath $manifestPath).Hash
    $report.kit_validation = 'PASS'
    if ($ValidateOnly) {
        $report.status = 'PASS'; $exitCode = 0
    } else {
        if (-not [Environment]::Is64BitProcess) { throw 'Run x64 Windows PowerShell; x86 registry views are not accepted.' }
        if (Native-Registration) { throw 'Existing Moxzk Native installation detected; refusing to modify its AppId or uninstall registration.' }
        foreach ($name in @('PATH', 'QT_PLUGIN_PATH', 'QT_QPA_PLATFORM_PLUGIN_PATH', 'QT_QPA_PLATFORM', 'MOXZK_TRANSLATION_TEST_PORT', 'TEMP', 'TMP')) {
            $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
        }
        $installAttempted = $true
        Run-Process 'install' (Safe-Path $kit $manifest.installer) @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/SP-', '/TASKS=', '/NOICONS', "/DIR=$install", "/LOG=$(Join-Path $output 'install.log')") 600
        foreach ($entry in $stage.files) {
            if ($entry.relative_path.StartsWith('app/', [StringComparison]::OrdinalIgnoreCase)) {
                $path = Safe-Path $install $entry.relative_path.Substring(4)
            } elseif ($entry.relative_path.StartsWith('models/', [StringComparison]::OrdinalIgnoreCase)) {
                $path = Safe-Path (Join-Path $env:LOCALAPPDATA 'Moxzk') $entry.relative_path
            } else { continue }
            Check-File $path $entry
            $report.installed_hashes += [ordered]@{ relative_path = $entry.relative_path; path = $path; sha256 = $entry.sha256; status = 'PASS' }
        }
        if ((Get-FileHash -LiteralPath (Join-Path $install 'stage-manifest.json')).Hash -ne (Get-FileHash -LiteralPath $stagePath).Hash) { throw 'Installed stage manifest differs from kit.' }
        $env:PATH = "$install;$env:SystemRoot\System32;$env:SystemRoot"
        $env:QT_PLUGIN_PATH = $install
        $env:QT_QPA_PLATFORM_PLUGIN_PATH = Join-Path $install 'platforms'
        $env:QT_QPA_PLATFORM = 'windows'
        $runtimeTemp = Join-Path $output 'runtime-temp'
        $null = New-Item -ItemType Directory -Path $runtimeTemp
        $env:TEMP = $runtimeTemp
        $env:TMP = $runtimeTemp
        $binary = Join-Path $install 'moxzk-native-app.exe'
        $project = Safe-Path $kit $manifest.fixture_project
        $image = Safe-Path $kit $manifest.fixture_image
        $mangaImage = $image
        $paddleImage = $image
        if ($manifest.PSObject.Properties['manga_fixture_image']) { $mangaImage = Safe-Path $kit $manifest.manga_fixture_image }
        if ($manifest.PSObject.Properties['paddle_fixture_image']) { $paddleImage = Safe-Path $kit $manifest.paddle_fixture_image }
        $fixtureOutput = Join-Path $output 'translation-fixture'
        $null = New-Item -ItemType Directory -Path $fixtureOutput
        $powerShell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
        $fixtureArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Safe-Path $kit 'tools/translation-fixture.ps1'), '-OutputDirectory', $fixtureOutput)
        $fixtureRecord = [ordered]@{ name = 'translation-fixture'; executable = $powerShell; arguments = $fixtureArgs; exit_code = $null; status = 'FAIL'; started_utc = [DateTime]::UtcNow.ToString('o') }
        $commands.Add($fixtureRecord)
        $fixtureProcess = Start-Process -FilePath $powerShell -ArgumentList (($fixtureArgs | ForEach-Object { Quote-Argument $_ }) -join ' ') -WindowStyle Hidden -PassThru `
            -RedirectStandardOutput (Join-Path $output 'fixture-stdout.txt') -RedirectStandardError (Join-Path $output 'fixture-stderr.txt')
        $null = $fixtureProcess.Handle
        $readyPath = Join-Path $fixtureOutput 'fixture-ready.json'
        $deadline = [DateTime]::UtcNow.AddSeconds(20)
        while (-not (Test-Path -LiteralPath $readyPath)) {
            if ($fixtureProcess.HasExited -or [DateTime]::UtcNow -gt $deadline) { throw 'Offline translation fixture failed to start.' }
            Start-Sleep -Milliseconds 100
        }
        $ready = Get-Content -LiteralPath $readyPath -Raw | ConvertFrom-Json
        if ($ready.port -lt 1 -or $ready.port -gt 65535) { throw 'Invalid fixture port.' }
        $env:MOXZK_TRANSLATION_TEST_PORT = [string]$ready.port
        $cases = @(
            @('base', '--self-test', $project), @('import', '--self-test-import', $image),
            @('canvas', '--self-test-canvas', $project), @('translation', '--self-test-translate', $project),
            @('detect', '--self-test-detect', $image), @('ocr', '--self-test-ocr', $mangaImage),
            @('ocr-paddle', '--self-test-ocr-paddle', $paddleImage), @('clean', '--self-test-clean', $project),
            @('clean-aot', '--self-test-clean-aot', $project))
        if ($hasOneOcr) { $cases += ,@('ocr-oneocr', '--self-test-ocr-oneocr', (Safe-Path $kit $manifest.oneocr_fixture_image)) }
        foreach ($case in $cases) {
            $proof = Join-Path $output $case[0]
            $report.checks[$case[0]] = 'FAIL'
            Run-Process $case[0] $binary @($case[1], $case[2], $proof)
            $result = Get-Content -LiteralPath (Join-Path $proof 'result.json') -Raw | ConvertFrom-Json
            if ($result.save_reopen_pixel_equal -ne $true -or $result.export_equal -ne $true -or $result.visible_window -ne $false) { throw "Incomplete native result: $($case[0])" }
            $report.checks[$case[0]] = 'PASS'
        }
        $report.status = 'MANUAL REQUIRED'; $exitCode = 2
    }
} catch {
    $report.status = 'FAIL'; $report.error = $_.Exception.Message; $exitCode = 1
} finally {
    if ($fixtureProcess) {
        try {
            $null = New-Item -ItemType File -Path (Join-Path $output 'translation-fixture/fixture-stop') -Force
            if (-not $fixtureProcess.WaitForExit(10000)) { Stop-Process -Id $fixtureProcess.Id -Force; throw 'Translation fixture failed to stop.' }
            $fixtureProcess.WaitForExit()
            $fixtureRecord.exit_code = $fixtureProcess.ExitCode
            if ($fixtureProcess.ExitCode -ne 0) { throw "Translation fixture exited $($fixtureProcess.ExitCode)" }
            $fixtureRecord.status = 'PASS'
            $fixtureErrors = Join-Path $output 'translation-fixture/fixture-errors.txt'
            if ((Test-Path -LiteralPath $fixtureErrors) -and (Get-Item -LiteralPath $fixtureErrors).Length -gt 0) { throw "Unexpected fixture errors; inspect $fixtureErrors" }
            $report.fixture_shutdown = 'PASS'
        } catch { $report.fixture_shutdown = $_.Exception.Message; $report.status = 'FAIL'; $exitCode = 1 }
    }
    if ($installAttempted) {
        try {
            $uninstaller = Safe-Path $install 'unins000.exe'
            if (Test-Path -LiteralPath $uninstaller) {
                Run-Process 'uninstall' $uninstaller @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', "/LOG=$(Join-Path $output 'uninstall.log')") 180
                if (Native-Registration) { throw 'Native uninstall registration remains.' }
                if (Test-Path -LiteralPath (Join-Path $install 'moxzk-native-app.exe')) { throw 'Installed native executable remains.' }
                $report.uninstall = 'PASS'
            } elseif (Native-Registration) { throw 'Installer left registration without dedicated uninstaller; manual recovery required.' }
            else { $report.uninstall = 'NOT INSTALLED' }
        } catch { $report.uninstall = $_.Exception.Message; $report.status = 'FAIL'; $exitCode = 1 }
    }
    foreach ($name in $savedEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name], 'Process') }
    try {
        if ($report.kit_validation -eq 'PASS') {
            foreach ($entry in $manifest.files) { Check-File (Safe-Path $kit $entry.relative_path) $entry }
            $report.kit_unchanged = 'PASS'
        }
    } catch { $report.kit_unchanged = $_.Exception.Message; $report.status = 'FAIL'; $exitCode = 1 }
    $report.exit_code = $exitCode
    $report | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $output 'report.json') -Encoding UTF8
}
Write-Output "$($report.status): $(Join-Path $output 'report.json'); G7 MANUAL REQUIRED."
exit $exitCode

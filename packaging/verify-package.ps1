#Requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Manifest, [Parameter(Mandatory)][string]$DriverDirectory)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $IsWindows) { throw 'Package verification requires Windows x64.' }
$manifestPath = (Resolve-Path -LiteralPath $Manifest).Path
$packageDirectory = Split-Path $manifestPath -Parent
$package = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
if ($package.appId -ne '{AC2149F5-D45C-4A62-95FA-58B403E69623}' -or $package.runtime -ne 'win-x64' -or -not $package.selfContained) { throw 'Unexpected package identity.' }
if ($package.product -cnotin @('Moxzk', 'Moxzk Avalonia')) { throw 'Unexpected package product name.' }
$registry = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::CurrentUser, [Microsoft.Win32.RegistryView]::Registry64)
$uninstallKey = "Software\Microsoft\Windows\CurrentVersion\Uninstall\$($package.appId)_is1"
function Test-Installed {
    $key = $registry.OpenSubKey($uninstallKey)
    if ($null -eq $key) { return $false }
    $key.Dispose(); return $true
}
if (Test-Installed) { $registry.Dispose(); throw 'An existing Moxzk installation prevents this isolated installer test.' }
$programs = [Environment]::GetFolderPath('Programs')
$shortcut = Join-Path $programs "$($package.product).lnk"
$legacyShortcut = Join-Path $programs 'Moxzk Avalonia.lnk'
if ((Test-Path -LiteralPath $shortcut) -or (Test-Path -LiteralPath $legacyShortcut)) {
    $registry.Dispose(); throw 'An existing Start menu shortcut must not be replaced by this test.'
}
$work = Join-Path ([IO.Path]::GetTempPath()) "moxzk-package-check-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $work | Out-Null
$installed = Join-Path $work 'installed'
function Payload-Path([string]$Root, [string]$Relative) {
    $resolved = [IO.Path]::GetFullPath((Join-Path $Root $Relative))
    if (-not $resolved.StartsWith(([IO.Path]::GetFullPath($Root) + [IO.Path]::DirectorySeparatorChar), [StringComparison]::OrdinalIgnoreCase)) { throw "Package path escapes its root: $Relative" }
    return $resolved
}
function Check-Payload([string]$Root) {
    foreach ($file in $package.payload) {
        $path = Payload-Path $Root $file.path
        if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -ne $file.length -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $file.sha256) { throw "Payload mismatch: $($file.path)" }
    }
}
function Data-Snapshot {
    $data = Join-Path $env:LOCALAPPDATA 'Moxzk/Avalonia'
    if (-not (Test-Path -LiteralPath $data)) { return '' }
    return (@(Get-ChildItem -LiteralPath $data -Recurse -File | Where-Object Name -ne 'session.lock' | Sort-Object FullName | ForEach-Object {
        "$([IO.Path]::GetRelativePath($data, $_.FullName))`t$($_.Length)`t$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash)"
    }) -join "`n")
}
$native = $null
$installedByTest = $false
try {
    foreach ($artifact in $package.artifacts) {
        if ([IO.Path]::GetFileName($artifact.name) -ne $artifact.name) { throw 'Artifact name must be a filename.' }
        if ((Get-FileHash -LiteralPath (Join-Path $packageDirectory $artifact.name) -Algorithm SHA256).Hash -ne $artifact.sha256) { throw "Artifact hash mismatch: $($artifact.name)" }
    }
    $zipName = @($package.artifacts | Where-Object name -Like '*.zip')
    $setupName = @($package.artifacts | Where-Object name -Like '*-Setup.exe')
    if ($zipName.Count -ne 1 -or $setupName.Count -ne 1) { throw 'Expected one ZIP and one installer.' }
    $zipRoot = Join-Path $work 'portable'
    [IO.Compression.ZipFile]::ExtractToDirectory((Join-Path $packageDirectory $zipName[0].name), $zipRoot)
    Check-Payload $zipRoot
    if (@(Get-ChildItem $zipRoot -File -Recurse).Count -ne @($package.payload).Count) { throw 'Unexpected ZIP payload files.' }
    $setup = Start-Process -FilePath (Join-Path $packageDirectory $setupName[0].name) -WindowStyle Hidden -PassThru -Wait -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/DIR=`"$installed`"", "/LOG=`"$(Join-Path $work 'install.log')`"")
    $installedByTest = Test-Path -LiteralPath (Join-Path $installed 'unins000.exe')
    if ($setup.ExitCode -ne 0 -or -not $installedByTest -or -not (Test-Installed)) { throw "Installation failed: $($setup.ExitCode)" }
    Check-Payload $installed
    if (-not (Test-Path -LiteralPath $shortcut)) { throw 'Start menu shortcut is missing.' }
    if ($package.product -ceq 'Moxzk') {
        $key = $registry.OpenSubKey($uninstallKey)
        try {
            if ($key.GetValue('DisplayName') -cne $package.product -or $key.GetValue('DisplayVersion') -ne $package.displayVersion) {
                throw 'The name or version in Installed apps differs from the package.'
            }
        } finally { $key.Dispose() }
    }
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class MoxzkPackageWindow {
    private delegate bool EnumProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
    public static int Close(uint process) {
        int count = 0;
        EnumWindows((window, parameter) => {
            GetWindowThreadProcessId(window, out uint owner);
            if (owner == process) { PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero); count++; }
            return true;
        }, IntPtr.Zero);
        return count;
    }
}
'@
    $native = Start-Process -FilePath (Join-Path $installed 'Moxzk.Desktop.exe') -WorkingDirectory $installed -WindowStyle Hidden -PassThru
    Start-Sleep -Seconds 4
    if ($native.HasExited) { throw "Installed application exited at startup: $($native.ExitCode)" }
    if ([MoxzkPackageWindow]::Close([uint32]$native.Id) -eq 0 -or -not $native.WaitForExit(10000) -or $native.ExitCode -ne 0) { throw 'Installed application did not close normally.' }
    $probe = Join-Path $work 'probe'
    Copy-Item -LiteralPath $installed -Destination $probe -Recurse
    foreach ($name in @('Moxzk.Smoke.exe','Moxzk.Smoke.dll','Moxzk.Smoke.deps.json','Moxzk.Smoke.runtimeconfig.json','Avalonia.Headless.dll')) {
        if (Test-Path -LiteralPath (Join-Path $probe $name)) { throw "Test driver would replace package file: $name" }
        Copy-Item -LiteralPath (Join-Path $DriverDirectory $name) -Destination $probe
    }
    & (Join-Path $probe 'Moxzk.Smoke.exe') --package (Join-Path $work 'checks') *> (Join-Path $work 'probe.log')
    if ($LASTEXITCODE -ne 0) { Get-Content (Join-Path $work 'probe.log') -Tail 25 | Write-Host; throw "Packaged runtime checks failed: $LASTEXITCODE" }
    $beforeUninstall = Data-Snapshot
    $uninstaller = Start-Process -FilePath (Join-Path $installed 'unins000.exe') -WindowStyle Hidden -PassThru -Wait -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART',"/LOG=`"$(Join-Path $work 'uninstall.log')`"")
    if ($uninstaller.ExitCode -ne 0 -or (Test-Installed) -or (Test-Path -LiteralPath (Join-Path $installed 'Moxzk.Desktop.exe')) -or (Test-Path -LiteralPath $shortcut)) { throw 'Uninstall did not remove the isolated application.' }
    $installedByTest = $false
    if ((Data-Snapshot) -cne $beforeUninstall) { throw 'Uninstall changed application data.' }
    [ordered]@{ sourceCommit = $package.sourceCommit; informationalVersion = $package.informationalVersion; zipHashes = 'passed'; installedHashes = 'passed'; nativeStartupAndClose = 'passed'; packagedRuntimeOcrAndThai = 'passed'; uninstallAndDataPreservation = 'passed' } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $work 'verification.json') -Encoding utf8NoBOM
    Write-Host "PASS: ZIP, installer, native startup/close, packaged OCR/render/export, uninstall and preserved application data. Evidence: $work"
    $work
} finally {
    if ($null -ne $native -and -not $native.HasExited) { Stop-Process -Id $native.Id -Force }
    if ($installedByTest) {
        Start-Process -FilePath (Join-Path $installed 'unins000.exe') -WindowStyle Hidden -Wait -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART' | Out-Null
    }
    $registry.Dispose()
}

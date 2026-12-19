#Requires -Version 7.0
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Medium')]
param([switch]$SkipTests, [switch]$CleanOnly, [string]$DotnetPath)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $IsWindows) { throw 'This command builds the Windows preview; run it on Windows.' }
Import-Module (Join-Path $PSScriptRoot 'BuildArtifacts.psm1') -Force
$repository = [IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
$managed = Resolve-BuildPath $repository (Join-Path $repository 'artifacts/build')
$latest = Resolve-BuildPath $repository (Join-Path $managed 'latest')

if ($WhatIfPreference) {
    Write-Host "Latest output: $latest"
    Get-LegacyBuildPlan $repository | Select-Object @{Name='OldBuild';Expression={[IO.Path]::GetRelativePath($repository,$_.Path)}},@{Name='MiB';Expression={[Math]::Round($_.Bytes/1MB,1)}} | Format-Table -AutoSize
    Write-Host 'Preview only: nothing was built, moved or removed.'
    return
}
if (-not $PSCmdlet.ShouldProcess($latest, $(if ($CleanOnly) {'Verify latest and remove older builds'} else {'Build, verify, publish latest and remove older builds'}))) { return }
New-Item -ItemType Directory -Path $managed -Force | Out-Null
$lockPath = Resolve-BuildPath $repository (Join-Path $managed '.build.lock')
try { $lease = [IO.File]::Open($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None) }
catch { throw 'Another build/cleanup is running. Wait for it to finish.' }
$work = $null
try {
    Repair-LatestBuild $repository
    if (-not $CleanOnly) {
        $DotnetPath = Resolve-DotnetPath $DotnetPath
        $id = [guid]::NewGuid().ToString('N')
        $work = Resolve-BuildPath $repository (Join-Path $managed ".work-$id")
        $compiled = Join-Path $work 'compiled'; $payload = Join-Path $work 'payload'
        New-Item -ItemType Directory -Path $work -Force | Out-Null
        @{kind='moxzk-build-work';repository=$repository} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $work '.build-work.json') -Encoding utf8NoBOM
        $log = Join-Path $managed 'build.log'; Set-Content -LiteralPath $log -Value '' -Encoding utf8NoBOM
        function Invoke-BuildStep([string]$Label, [string[]]$Arguments) {
            Write-Host $Label; Add-Content -LiteralPath $log -Value "`n$Label"
            & $DotnetPath @Arguments *>> $log
            if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $log -Tail 25 | Write-Host; throw "$Label failed. Previous build is retained. See $log" }
        }
        Push-Location $repository
        try {
            if (-not $SkipTests) { & (Join-Path $repository 'tests/BuildArtifacts.Tests.ps1') }
            Invoke-WithDotnetRoot $DotnetPath {
                [xml]$definition = Get-Content -LiteralPath 'Directory.Build.props' -Raw
                $version = [string]$definition.Project.PropertyGroup.Version
                $commit = (git rev-parse HEAD).Trim(); if ($LASTEXITCODE -ne 0) { throw 'Cannot identify source commit.' }
                $revision = [int](git rev-list --count HEAD); if ($LASTEXITCODE -ne 0 -or $revision -gt 65535) { throw 'Cannot derive Windows build number.' }
                $dirty = [bool](git status --porcelain)
                $information = "$version+build.$revision.g$($commit.Substring(0,8))" + $(if ($dirty) {'.dirty'} else {''})
                $metadata = @("-p:FileVersion=$($version.Split('-')[0]).$revision", "-p:InformationalVersion=$information", '-p:IncludeSourceRevisionInInformationalVersion=false')
                Invoke-BuildStep 'Restoring pinned dependencies' @('restore','Moxzk.slnx','--locked-mode','--artifacts-path',$compiled)
                Invoke-BuildStep 'Building Release' (@('build','Moxzk.slnx','-c','Release','--no-restore','-warnaserror','--artifacts-path',$compiled) + $metadata)
                if (-not $SkipTests) {
                    $oldImage = $env:MOXZK_TRANSLATION_TEST_IMAGE
                    try {
                        $env:MOXZK_TRANSLATION_TEST_IMAGE = $null
                        Invoke-BuildStep 'Running headless smoke checks' @((Join-Path $compiled 'bin/Moxzk.Smoke/release/Moxzk.Smoke.dll'),(Join-Path $managed 'checks/workspace.png'))
                    } finally { $env:MOXZK_TRANSLATION_TEST_IMAGE = $oldImage }
                }
                Invoke-BuildStep 'Publishing Windows x64' (@('publish','src/Moxzk.Desktop/Moxzk.Desktop.csproj','-c','Release','-r','win-x64','--self-contained','true','-warnaserror','-p:RestoreLockedMode=true','-p:PublishTrimmed=false','--artifacts-path',$compiled,'--output',$payload) + $metadata)
                $mcpPayload = Join-Path $work 'mcp-payload'
                Invoke-BuildStep 'Publishing MCP stdio proxy' (@('publish','src/Moxzk.Mcp/Moxzk.Mcp.csproj','-c','Release','-r','win-x64','--self-contained','true','-warnaserror','-p:RestoreLockedMode=true','-p:PublishTrimmed=false','--artifacts-path',$compiled,'--output',$mcpPayload) + $metadata)
                foreach ($mcpFile in @('Moxzk.Mcp.exe','Moxzk.Mcp.pdb')) {
                    $src = Join-Path $mcpPayload $mcpFile
                    if (Test-Path -LiteralPath $src) { Copy-Item -LiteralPath $src -Destination (Join-Path $payload $mcpFile) -Force }
                }
                foreach ($required in @('Moxzk.Desktop.exe','Moxzk.Desktop.dll','Moxzk.Desktop.deps.json','Moxzk.Desktop.runtimeconfig.json','Moxzk.Mcp.exe','hostfxr.dll','hostpolicy.dll','coreclr.dll','LICENSE','THIRD_PARTY_NOTICES.md','Assets/Ocr.LICENSE.txt')) {
                    if (-not (Test-Path -LiteralPath (Join-Path $payload $required))) { throw "Incomplete publish: $required" }
                }
                if (@(Get-ChildItem -LiteralPath (Join-Path $payload 'models/v5') -File).Count -lt 4) { throw 'Incomplete OCR model payload.' }
                if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $payload 'Moxzk.Desktop.exe')).ProductVersion -ne $information) { throw 'Published version does not match this build.' }
                if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $payload 'Moxzk.Mcp.exe')).ProductVersion -ne $information) { throw 'Published MCP proxy version does not match this build.' }
                $hashes = @{}; foreach ($name in @('Moxzk.Desktop.exe','Moxzk.Desktop.dll','Moxzk.Mcp.exe')) { $hashes[$name] = (Get-FileHash -LiteralPath (Join-Path $payload $name) -Algorithm SHA256).Hash }
                [ordered]@{kind='moxzk-local-build';repository=$repository;sourceCommit=$commit;dirty=$dirty;version=$information;runtime='win-x64';selfContained=$true;tests=$(if($SkipTests){'skipped'}else{'passed'});hashes=$hashes} |
                    ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $payload 'build.json') -Encoding utf8NoBOM
                [void](Publish-LatestBuild $repository $payload (Join-Path $managed ".previous-$id"))
            }
        } finally { Pop-Location }
    }
    [void](Assert-LatestBuild $repository $latest)
    Remove-StaleBuildWork $repository $work
    $removed = Remove-LegacyBuilds $repository
    Write-Host ("Latest: {0}`nRemoved {1} old build directories ({2:N2} GiB)." -f (Join-Path $latest 'Moxzk.Desktop.exe'),$removed.Directories,($removed.Bytes/1GB))
} finally {
    try { if ($work -and (Test-Path -LiteralPath $work)) { Remove-BuildWork $repository $work } }
    finally { $lease.Dispose() }
}

#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$projectRoot = [IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
Import-Module (Join-Path $projectRoot 'scripts/BuildArtifacts.psm1') -Force
$sandbox = Resolve-BuildPath $projectRoot (Join-Path $projectRoot ('artifacts/build-script-tests/' + [guid]::NewGuid().ToString('N')))
$repo = Join-Path $sandbox 'repo'; $outside = Join-Path $sandbox 'outside'; $junction = Join-Path $repo 'artifacts/linked'
New-Item -ItemType Directory -Path $repo,$outside -Force | Out-Null
$checks = 0
function Check([bool]$Condition, [string]$Message) { if (-not $Condition) { throw $Message }; $script:checks++ }
function Reject([scriptblock]$Action) { $failed = $false; try { & $Action } catch { $failed = $true }; Check $failed 'Expected safe refusal.' }
function Payload([string]$Path, [string]$Text) {
    New-Item -ItemType Directory -Path $Path -Force | Out-Null
    $hashes = @{}
    foreach ($name in @('Moxzk.Desktop.exe','Moxzk.Desktop.dll')) {
        Set-Content -LiteralPath (Join-Path $Path $name) -Value $Text
        $hashes[$name] = (Get-FileHash -LiteralPath (Join-Path $Path $name) -Algorithm SHA256).Hash
    }
    @{kind='moxzk-local-build';repository=$repo;hashes=$hashes} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Path 'build.json')
}
try {
    $mockPublish = Join-Path $sandbox 'publish.cmd'
    Set-Content -LiteralPath $mockPublish -Value '@exit /b 0'
    $proxyStage = New-Item -ItemType Directory -Path (Join-Path $sandbox 'mcp-payload')
    $proxy = Join-Path $proxyStage.FullName 'Moxzk.Mcp.exe'
    $proxyLog = Join-Path $sandbox 'publish.log'
    Reject { Publish-McpProxy $mockPublish @() $sandbox $outside 'missing' $proxyLog }
    Copy-Item -LiteralPath (Join-Path $PSHOME 'pwsh.exe') -Destination $proxy
    Reject { Publish-McpProxy $mockPublish @() $sandbox $outside 'wrong-version' $proxyLog }
    Check (-not (Test-Path (Join-Path $outside 'Moxzk.Mcp.exe'))) 'Invalid proxy copied.'
    Publish-McpProxy $mockPublish @() $sandbox $outside ([Diagnostics.FileVersionInfo]::GetVersionInfo($proxy).ProductVersion) $proxyLog
    Check ((Get-FileHash (Join-Path $outside 'Moxzk.Mcp.exe')).Hash -eq (Get-FileHash $proxy).Hash) 'Wrong proxy copied.'
    $legacy = Join-Path $repo 'artifacts/old/publish'; Payload $legacy 'old'
    New-Item -ItemType Directory -Path (Join-Path $repo 'artifacts/old/evidence'),(Join-Path $repo 'artifacts/ux-flow') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $repo 'artifacts/old/evidence/owner.moxzk') -Value 'keep project'
    Set-Content -LiteralPath (Join-Path $repo 'artifacts/ux-flow/index.html') -Value 'keep prototype'
    Set-Content -LiteralPath (Join-Path $repo '.env') -Value 'not a real key'
    $latest = Join-Path $repo 'artifacts/build/latest'; Payload $latest 'first'
    $emptyBin = Join-Path $repo 'src/Moxzk.Mcp/bin'
    New-Item -ItemType Directory -Path $emptyBin -Force | Out-Null
    $plan = @(Get-LegacyBuildPlan $repo 3>&1)
    Check ($plan.Count -eq 1 -and $plan[0].Path -eq $legacy) 'Cleanup included evidence/prototype/latest.'
    $removed = Remove-LegacyBuilds $repo
    Check (Test-Path -LiteralPath $emptyBin) 'Cleanup removed an empty build directory.'
    Check ($removed.Directories -eq 1 -and -not (Test-Path -LiteralPath $legacy)) 'Old publish was not removed.'
    Check ((Test-Path -LiteralPath (Join-Path $repo 'artifacts/old/evidence/owner.moxzk')) -and (Test-Path -LiteralPath (Join-Path $repo '.env'))) 'Cleanup removed owner data.'

    $currentPackage = Join-Path $repo 'artifacts/packages/Moxzk-preview'
    $pythonPackage = Join-Path $repo 'artifacts/packages/Moxzk-python'
    New-Item -ItemType Directory -Path $currentPackage,$pythonPackage -Force | Out-Null
    @{product='Moxzk';appId='{AC2149F5-D45C-4A62-95FA-58B403E69623}'} | ConvertTo-Json |
        Set-Content -LiteralPath (Join-Path $currentPackage 'package.json')
    @{product='Moxzk';appId='{74FE278D-74B3-4E79-A439-94BC0141324F}'} | ConvertTo-Json |
        Set-Content -LiteralPath (Join-Path $pythonPackage 'package.json')
    $results = @(Get-LegacyBuildPlan $repo 3>&1)
    $warnings = @($results | Where-Object { $_ -is [System.Management.Automation.WarningRecord] })
    Check ($warnings.Count -eq 1 -and $warnings[0].Message -eq "Not a recognized old build: $pythonPackage") 'Unexpected package retention warning.'
    $plan = @($results | Where-Object { $_ -isnot [System.Management.Automation.WarningRecord] })
    Check ($plan.Count -eq 1 -and $plan[0].Path -eq $currentPackage) 'Cleanup confused the current Moxzk package with the Python package.'

    $id = [guid]::NewGuid().ToString('N'); $stage = Join-Path $repo "artifacts/build/.work-$id/payload"; $backup = Join-Path $repo "artifacts/build/.previous-$id"
    Payload $stage 'second'; [void](Publish-LatestBuild $repo $stage $backup)
    Check ((Get-Content -LiteralPath (Join-Path $latest 'Moxzk.Desktop.dll') -Raw).Trim() -eq 'second' -and -not (Test-Path -LiteralPath $backup)) 'Promotion retained an old build or wrong payload.'

    Payload $stage 'third'; $calls = [ref]0
    $failMove = { param($from,$to) $calls.Value++; if ($calls.Value -eq 2) { throw 'Injected promotion failure' }; Move-Item -LiteralPath $from -Destination $to -ErrorAction Stop }.GetNewClosure()
    Reject { Publish-LatestBuild $repo $stage $backup $failMove }
    [void](Assert-LatestBuild $repo $latest)
    Check ((Get-Content -LiteralPath (Join-Path $latest 'Moxzk.Desktop.dll') -Raw).Trim() -eq 'second') 'Failed promotion lost the working build.'
    Set-Content -LiteralPath (Join-Path $stage 'Moxzk.Desktop.dll') -Value 'corrupt'
    Reject { Publish-LatestBuild $repo $stage $backup }
    [void](Assert-LatestBuild $repo $latest)
    Payload $stage 'third'
    Set-Content -LiteralPath (Join-Path $latest 'owner.moxzk') -Value 'keep'
    Reject { Publish-LatestBuild $repo $stage $backup }
    Remove-Item -LiteralPath (Join-Path $latest 'owner.moxzk')

    Move-Item -LiteralPath $latest -Destination $backup
    Repair-LatestBuild $repo
    Check ((Test-Path -LiteralPath $latest) -and -not (Test-Path -LiteralPath $backup)) 'Interrupted promotion was not recovered.'
    Reject { Resolve-BuildPath $repo $outside }
    Reject { Remove-BuildWork $repo (Join-Path $repo 'artifacts') }
    New-Item -ItemType Junction -Path $junction -Target $outside | Out-Null
    Set-Content -LiteralPath (Join-Path $outside 'keep.txt') -Value 'outside data'
    Reject { Resolve-BuildPath $repo (Join-Path $junction 'keep.txt') }
    Reject { Get-BuildTreeFiles $repo (Join-Path $repo 'artifacts') }
    Remove-Item -LiteralPath $junction -Force
    Check (Test-Path -LiteralPath (Join-Path $outside 'keep.txt')) 'Junction target was changed.'

    $mcpStage = Join-Path $repo "artifacts/build/.work-$([guid]::NewGuid().ToString('N'))/payload"
    Payload $mcpStage 'fourth'
    $mcpExe = Join-Path $mcpStage 'Moxzk.Mcp.exe'
    Set-Content -LiteralPath $mcpExe -Value 'mcp-binary'
    $mcpManifest = Get-Content -LiteralPath (Join-Path $mcpStage 'build.json') -Raw | ConvertFrom-Json
    $mcpManifest.hashes | Add-Member -NotePropertyName 'Moxzk.Mcp.exe' -NotePropertyValue (Get-FileHash -LiteralPath $mcpExe -Algorithm SHA256).Hash
    $mcpManifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $mcpStage 'build.json')
    [void](Assert-LatestBuild $repo $mcpStage)
    Set-Content -LiteralPath $mcpExe -Value 'tampered-mcp'
    Reject { Assert-LatestBuild $repo $mcpStage }

    $fakeProfile = Join-Path $sandbox 'fake-profile'
    $fakeUserDotnetDir = Join-Path $fakeProfile '.dotnet'
    $fakeUserDotnet = Join-Path $fakeUserDotnetDir 'dotnet.exe'
    New-Item -ItemType Directory -Path $fakeUserDotnetDir -Force | Out-Null
    Set-Content -LiteralPath $fakeUserDotnet -Value 'fake-dotnet'
    Check ((Resolve-DotnetPath '' $fakeProfile) -eq $fakeUserDotnet) 'Default dotnet resolution did not prefer %USERPROFILE%\.dotnet\dotnet.exe.'
    Push-Location $fakeProfile
    try {
        Check ((Resolve-DotnetPath '.\.dotnet\dotnet.exe') -eq $fakeUserDotnet) 'Relative -DotnetPath was not resolved to canonical full path.'
    } finally { Pop-Location }
    Reject { Resolve-DotnetPath (Join-Path $sandbox 'missing\dotnet.exe') }

    $savedDotnetRoot = [Environment]::GetEnvironmentVariable('DOTNET_ROOT', 'Process')
    $savedDotnetRootX64 = [Environment]::GetEnvironmentVariable('DOTNET_ROOT_X64', 'Process')
    try {
        [Environment]::SetEnvironmentVariable('DOTNET_ROOT', [NullString]::Value, 'Process')
        [Environment]::SetEnvironmentVariable('DOTNET_ROOT_X64', [NullString]::Value, 'Process')
        $childRoot = Invoke-WithDotnetRoot $fakeUserDotnet {
            Check ([Environment]::GetEnvironmentVariable('DOTNET_ROOT', 'Process') -eq $fakeUserDotnetDir) 'DOTNET_ROOT was not set to the dotnet directory.'
            Check (-not (Test-Path Env:DOTNET_ROOT_X64)) 'Unset DOTNET_ROOT_X64 should remain unset.'
            (& cmd.exe /d /c 'echo %DOTNET_ROOT%').Trim()
        }
        Check ($childRoot -eq $fakeUserDotnetDir) "Child process did not inherit DOTNET_ROOT (got '$childRoot')."
        Check (-not (Test-Path Env:DOTNET_ROOT)) 'DOTNET_ROOT was not restored to unset after completion.'

        $staleRoot = Join-Path $sandbox 'stale-dotnet'
        [Environment]::SetEnvironmentVariable('DOTNET_ROOT', $staleRoot, 'Process')
        [Environment]::SetEnvironmentVariable('DOTNET_ROOT_X64', $staleRoot, 'Process')
        $childBoth = Invoke-WithDotnetRoot $fakeUserDotnet {
            (& cmd.exe /d /c 'echo %DOTNET_ROOT%^|%DOTNET_ROOT_X64%').Trim()
        }
        Check ($childBoth -eq "$fakeUserDotnetDir|$fakeUserDotnetDir") "Child process did not inherit overridden DOTNET_ROOT/DOTNET_ROOT_X64 (got '$childBoth')."
        Check ([Environment]::GetEnvironmentVariable('DOTNET_ROOT', 'Process') -eq $staleRoot) 'DOTNET_ROOT was not restored to its previous value.'
        Check ([Environment]::GetEnvironmentVariable('DOTNET_ROOT_X64', 'Process') -eq $staleRoot) 'DOTNET_ROOT_X64 was not restored to its previous value.'

        Reject { Invoke-WithDotnetRoot $fakeUserDotnet { throw 'Injected build step failure' } }
        Check ([Environment]::GetEnvironmentVariable('DOTNET_ROOT', 'Process') -eq $staleRoot) 'DOTNET_ROOT was not restored after a thrown failure.'
        Check ([Environment]::GetEnvironmentVariable('DOTNET_ROOT_X64', 'Process') -eq $staleRoot) 'DOTNET_ROOT_X64 was not restored after a thrown failure.'

        $repoScripts = Join-Path $repo 'scripts'
        $repoPackaging = Join-Path $repo 'packaging'
        New-Item -ItemType Directory -Path $repoScripts,$repoPackaging -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $projectRoot 'scripts/build.ps1') -Destination (Join-Path $repoScripts 'build.ps1') -Force
        Copy-Item -LiteralPath (Join-Path $projectRoot 'scripts/BuildArtifacts.psm1') -Destination (Join-Path $repoScripts 'BuildArtifacts.psm1') -Force
        Copy-Item -LiteralPath (Join-Path $projectRoot 'packaging/build.ps1') -Destination (Join-Path $repoPackaging 'build.ps1') -Force
        Set-Content -LiteralPath (Join-Path $repo 'Directory.Build.props') -Value '<Project><PropertyGroup><Product>Moxzk</Product><Version>0.1.0-preview.1</Version></PropertyGroup></Project>'
        $customDotnetDir = Join-Path $sandbox 'custom-dotnet'
        New-Item -ItemType Directory -Path $customDotnetDir -Force | Out-Null
        $fakeDotnetCmd = Join-Path $customDotnetDir 'dotnet.cmd'
        Set-Content -LiteralPath $fakeDotnetCmd -Value "@echo off`r`necho CHILD_DOTNET_ROOT=%DOTNET_ROOT%`r`necho CHILD_DOTNET_ROOT_X64=%DOTNET_ROOT_X64%`r`nexit /b 42`r`n"

        $workDirsBefore = @(Get-ChildItem -LiteralPath (Join-Path $repo 'artifacts/build') -Directory | Where-Object Name -Match '^\.work-').Count
        [Environment]::SetEnvironmentVariable('DOTNET_ROOT', [NullString]::Value, 'Process')
        [Environment]::SetEnvironmentVariable('DOTNET_ROOT_X64', $staleRoot, 'Process')
        Reject { & (Join-Path $repoScripts 'build.ps1') -SkipTests -DotnetPath $fakeDotnetCmd -Confirm:$false 6>$null }
        $buildLog = Get-Content -LiteralPath (Join-Path $repo 'artifacts/build/build.log') -Raw
        Check ($buildLog.Contains("CHILD_DOTNET_ROOT=$customDotnetDir")) 'build.ps1 did not pass DOTNET_ROOT to child dotnet/apphost processes.'
        Check ($buildLog.Contains("CHILD_DOTNET_ROOT_X64=$customDotnetDir")) 'build.ps1 did not align preset DOTNET_ROOT_X64 for child x64 apphosts.'
        Check (-not (Test-Path Env:DOTNET_ROOT)) 'build.ps1 leaked DOTNET_ROOT after failure.'
        Check ([Environment]::GetEnvironmentVariable('DOTNET_ROOT_X64', 'Process') -eq $staleRoot) 'build.ps1 did not restore DOTNET_ROOT_X64 after failure.'
        Check (@(Get-ChildItem -LiteralPath (Join-Path $repo 'artifacts/build') -Directory | Where-Object Name -Match '^\.work-').Count -eq $workDirsBefore) 'build.ps1 left its own failed work directory behind.'
        [void](Assert-LatestBuild $repo $latest)

        $fakeIscc = Join-Path $sandbox 'fake-iscc.exe'
        Set-Content -LiteralPath $fakeIscc -Value 'fake-iscc'
        [Environment]::SetEnvironmentVariable('DOTNET_ROOT', [NullString]::Value, 'Process')
        [Environment]::SetEnvironmentVariable('DOTNET_ROOT_X64', $staleRoot, 'Process')
        Reject { & (Join-Path $repoPackaging 'build.ps1') -DotnetPath $fakeDotnetCmd -IsccPath $fakeIscc 6>$null }
        $packageRestoreLog = @(Get-ChildItem -LiteralPath (Join-Path $repo 'artifacts/package-work') -Filter 'restore.log' -Recurse -File | Select-Object -First 1)
        Check ($packageRestoreLog.Count -eq 1) 'packaging/build.ps1 did not invoke the restore step.'
        $packageLogText = Get-Content -LiteralPath $packageRestoreLog[0].FullName -Raw
        Check ($packageLogText.Contains("CHILD_DOTNET_ROOT=$customDotnetDir")) 'packaging/build.ps1 did not pass DOTNET_ROOT to child dotnet/apphost processes.'
        Check ($packageLogText.Contains("CHILD_DOTNET_ROOT_X64=$customDotnetDir")) 'packaging/build.ps1 did not align preset DOTNET_ROOT_X64 for child x64 apphosts.'
        Check (-not (Test-Path Env:DOTNET_ROOT)) 'packaging/build.ps1 leaked DOTNET_ROOT after failure.'
        Check ([Environment]::GetEnvironmentVariable('DOTNET_ROOT_X64', 'Process') -eq $staleRoot) 'packaging/build.ps1 did not restore DOTNET_ROOT_X64 after failure.'
    } finally {
        [Environment]::SetEnvironmentVariable('DOTNET_ROOT', $(if ($null -eq $savedDotnetRoot) { [NullString]::Value } else { $savedDotnetRoot }), 'Process')
        [Environment]::SetEnvironmentVariable('DOTNET_ROOT_X64', $(if ($null -eq $savedDotnetRootX64) { [NullString]::Value } else { $savedDotnetRootX64 }), 'Process')
    }
    Write-Output "PASS: $checks build-retention and DOTNET_ROOT checks (scope, owner data, hashes, promotion/rollback, interrupted recovery, links, dotnet root)."
} finally {
    if (Test-Path -LiteralPath $junction) { Remove-Item -LiteralPath $junction -Force }
    $checked = Resolve-BuildPath $projectRoot $sandbox
    [void](Get-BuildTreeFiles $projectRoot $checked)
    if ([IO.Path]::GetRelativePath($projectRoot,$checked).Replace('\','/') -notmatch '^artifacts/build-script-tests/[0-9a-f]{32}$') { throw 'Invalid test cleanup target.' }
    Remove-Item -LiteralPath $checked -Recurse -Force
}

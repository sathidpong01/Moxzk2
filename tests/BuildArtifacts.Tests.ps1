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
    $legacy = Join-Path $repo 'artifacts/old/publish'; Payload $legacy 'old'
    New-Item -ItemType Directory -Path (Join-Path $repo 'artifacts/old/evidence'),(Join-Path $repo 'artifacts/ux-flow') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $repo 'artifacts/old/evidence/owner.moxzk') -Value 'keep project'
    Set-Content -LiteralPath (Join-Path $repo 'artifacts/ux-flow/index.html') -Value 'keep prototype'
    Set-Content -LiteralPath (Join-Path $repo '.env') -Value 'not a real key'
    $latest = Join-Path $repo 'artifacts/build/latest'; Payload $latest 'first'
    $plan = @(Get-LegacyBuildPlan $repo)
    Check ($plan.Count -eq 1 -and $plan[0].Path -eq $legacy) 'Cleanup included evidence/prototype/latest.'
    $removed = Remove-LegacyBuilds $repo
    Check ($removed.Directories -eq 1 -and -not (Test-Path -LiteralPath $legacy)) 'Old publish was not removed.'
    Check ((Test-Path -LiteralPath (Join-Path $repo 'artifacts/old/evidence/owner.moxzk')) -and (Test-Path -LiteralPath (Join-Path $repo '.env'))) 'Cleanup removed owner data.'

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
    Write-Output "PASS: $checks build-retention checks (scope, owner data, hashes, promotion/rollback, interrupted recovery, links)."
} finally {
    if (Test-Path -LiteralPath $junction) { Remove-Item -LiteralPath $junction -Force }
    $checked = Resolve-BuildPath $projectRoot $sandbox
    [void](Get-BuildTreeFiles $projectRoot $checked)
    if ([IO.Path]::GetRelativePath($projectRoot,$checked).Replace('\','/') -notmatch '^artifacts/build-script-tests/[0-9a-f]{32}$') { throw 'Invalid test cleanup target.' }
    Remove-Item -LiteralPath $checked -Recurse -Force
}

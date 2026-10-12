param(
    [string]$MattCheckout,
    [string]$ApolloCheckout,
    [string]$AsyncCheckout,
    [string]$BackupPath
)

$ErrorActionPreference = 'Stop'
$taskRepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\..'))
$taskLock = Get-Content -LiteralPath (Join-Path $taskRepoRoot 'skills-lock.json') -Raw | ConvertFrom-Json
$taskSources = @{
    'mattpocock/skills' = @{ path = $MattCheckout; ref = '49dd158d1076134a641b33efb035946536778336' }
    'apollographql/skills' = @{ path = $ApolloCheckout; ref = '5f02fcfcebec678e2e55777b639e32346622a963' }
    'wshobson/agents' = @{ path = $AsyncCheckout; ref = '46891e7e60da0e52baf1050b7b6391b64e84c6d9' }
}

function Get-TaskHash([byte[]]$Bytes) {
    $taskSha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($taskSha.ComputeHash($Bytes))).Replace('-', '').ToLowerInvariant() }
    finally { $taskSha.Dispose() }
}

function Get-TaskTree([string]$Path, [bool]$NormalizeText) {
    $taskBase = [IO.Path]::GetFullPath($Path).TrimEnd('\', '/')
    if (-not (Test-Path -LiteralPath (Join-Path $taskBase 'SKILL.md'))) { throw "Missing SKILL.md: $taskBase" }
    $taskMap = @{}
    foreach ($taskFile in (Get-ChildItem -LiteralPath $taskBase -Recurse -File -Force)) {
        $taskBytes = [IO.File]::ReadAllBytes($taskFile.FullName)
        if ($NormalizeText -and $taskFile.Extension -in @('.md', '.yaml', '.yml', '.json', '.sh', '.toml', '.txt', '.svg', '.py', '.js', '.ts')) {
            $taskText = [IO.File]::ReadAllText($taskFile.FullName).Replace("`r`n", "`n")
            $taskBytes = [Text.Encoding]::UTF8.GetBytes($taskText)
        }
        $taskRelative = $taskFile.FullName.Substring($taskBase.Length + 1).Replace('\', '/')
        $taskMap[$taskRelative] = Get-TaskHash $taskBytes
    }
    return $taskMap
}

function Assert-TaskTrees($Expected, $Observed, [string]$Label) {
    if ($Expected.Count -ne $Observed.Count) { throw "File count mismatch: $Label" }
    foreach ($taskKey in $Expected.Keys) {
        if (-not $Observed.ContainsKey($taskKey) -or $Observed[$taskKey] -ne $Expected[$taskKey]) {
            throw "Content mismatch: $Label/$taskKey"
        }
    }
}

foreach ($taskSource in $taskSources.Values) {
    $taskActualRef = (& git -C $taskSource.path rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $taskActualRef -ne $taskSource.ref) { throw 'Source revision mismatch' }
}

$taskEntries = @()
foreach ($taskProperty in ($taskLock.skills.PSObject.Properties | Sort-Object Name)) {
    $taskSkillName = $taskProperty.Name
    $taskEntry = $taskProperty.Value
    if (-not $taskSources.ContainsKey($taskEntry.source)) { throw "Unexpected source: $taskSkillName" }
    $taskSource = $taskSources[$taskEntry.source]
    if ($taskEntry.ref -ne $taskSource.ref) { throw "Lock revision mismatch: $taskSkillName" }
    $taskSkillRelative = $taskEntry.skillPath -replace '/SKILL\.md$', ''
    $taskUpstream = Get-TaskTree (Join-Path $taskSource.path $taskSkillRelative) $true
    $taskInstalledPath = Join-Path $taskRepoRoot ('.agents/skills/' + $taskSkillName)
    $taskInstalled = Get-TaskTree $taskInstalledPath $true
    Assert-TaskTrees $taskUpstream $taskInstalled "upstream/$taskSkillName"
    $taskRaw = Get-TaskTree $taskInstalledPath $false
    foreach ($taskMirror in @('.claude/skills', 'agent/skills')) {
        Assert-TaskTrees $taskRaw (Get-TaskTree (Join-Path $taskRepoRoot ($taskMirror + '/' + $taskSkillName)) $false) "$taskMirror/$taskSkillName"
    }
    $taskTreeLines = @($taskInstalled.Keys | Sort-Object | ForEach-Object { $_ + ':' + $taskInstalled[$_] })
    $taskEntries += [ordered]@{
        name = $taskSkillName; source = $taskEntry.source; ref = $taskEntry.ref
        skill_path = $taskEntry.skillPath; installer_computed_hash = $taskEntry.computedHash
        files = $taskInstalled.Count
        canonical_lf_tree_sha256 = Get-TaskHash ([Text.Encoding]::UTF8.GetBytes(($taskTreeLines -join "`n")))
        upstream_content_match = $true; mirrors_byte_identical = $true
    }
}

if ($taskEntries.Count -ne 40 -or @($taskEntries | Where-Object source -eq 'mattpocock/skills').Count -ne 38) {
    throw 'Unexpected installed skill counts'
}
foreach ($taskSurface in @('.agents/skills', '.claude/skills', 'agent/skills')) {
    if (Test-Path -LiteralPath (Join-Path $taskRepoRoot ($taskSurface + '/resolving-merge-conflicts/SKILL.md'))) {
        throw 'Retired skill is still active'
    }
}
$taskGraph = Get-TaskTree (Join-Path $taskRepoRoot '.agents/skills/graphify') $false
Assert-TaskTrees (Get-TaskTree (Join-Path $BackupPath 'codex-skills/graphify') $false) $taskGraph 'preserved graphify'
$taskDomainBaseline = 'c1701f1f40d13ac8c3c38929bcdfb01de5e73fc5'
$taskOldDomain = (& git -C $taskRepoRoot show "${taskDomainBaseline}:CONTEXT.md") -join "`n"
if ($LASTEXITCODE -ne 0) { throw 'Cannot read the pinned domain baseline' }
$taskNewDomain = [IO.File]::ReadAllText((Join-Path $taskRepoRoot 'GLOSSARY.md')).Replace("`r`n", "`n").TrimEnd("`n")
if ($taskOldDomain -ne $taskNewDomain) { throw 'Canonical domain vocabulary changed' }
if (Test-Path -LiteralPath (Join-Path $taskRepoRoot 'CONTEXT.md')) { throw 'Old domain file remains' }

$taskManifest = [ordered]@{
    verified_at = [DateTimeOffset]::Now.ToString('o')
    branch = (& git -C $taskRepoRoot branch --show-current).Trim()
    domain_baseline = $taskDomainBaseline
    installer = 'skills@1.7.2, pinned GitHub tree URLs, --copy'
    backup_path = $BackupPath
    surfaces = @('.agents/skills', '.claude/skills', 'agent/skills')
    checks = @{ upstream_files_canonical_lf = $true; mirrors_byte_identical = $true; graphify_preserved = $true; domain_rename_preserves_content = $true; retired_skill_inactive = $true }
    hash_definition = 'SHA256 of UTF8 LF-joined sorted relative-path:content-sha256 records; source text normalized to LF. Installer hash uses its own algorithm.'
    skills = $taskEntries
}
$taskManifestPath = Join-Path $taskRepoRoot 'docs/rust-migration/skill-installation.json'
[IO.File]::WriteAllText($taskManifestPath, ($taskManifest | ConvertTo-Json -Depth 12) + "`n", (New-Object Text.UTF8Encoding($false)))
Write-Output "PASS: 38 Matt + 2 Rust skills match pinned sources; three mirrors identical; graphify and domain contents preserved."

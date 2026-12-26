# Local build retention. Never traverse links or infer that a whole artifacts/
# experiment is disposable: it may also contain editable projects and evidence.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-BuildPath([string]$Repository, [string]$Path) {
    $root = [IO.Path]::GetFullPath($Repository).TrimEnd([IO.Path]::DirectorySeparatorChar)
    $full = [IO.Path]::GetFullPath($Path)
    if (-not $full.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Build path is outside the repository: $full"
    }
    $cursor = $full
    while ($cursor.Length -ge $root.Length) {
        if (Test-Path -LiteralPath $cursor) {
            $entry = Get-Item -LiteralPath $cursor -Force
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Build path contains a link/junction: $cursor" }
        }
        if ($cursor -eq $root) { break }
        $cursor = [IO.Path]::GetDirectoryName($cursor)
    }
    return $full
}

function Get-BuildTreeFiles([string]$Repository, [string]$Path) {
    $full = Resolve-BuildPath $Repository $Path
    $pending = [Collections.Generic.Stack[string]]::new(); $pending.Push($full)
    $files = [Collections.Generic.List[IO.FileInfo]]::new()
    while ($pending.Count) {
        foreach ($entry in Get-ChildItem -LiteralPath $pending.Pop() -Force) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Refusing recursive operation through link: $($entry.FullName)" }
            if ($entry.PSIsContainer) { $pending.Push($entry.FullName) } else { $files.Add($entry) }
        }
    }
    return ,$files.ToArray()
}

function Test-LegacyBuild([string]$Repository, [string]$Path) {
    $full = Resolve-BuildPath $Repository $Path
    $relative = [IO.Path]::GetRelativePath($Repository, $full).Replace('\','/')
    $files = Get-BuildTreeFiles $Repository $full
    if ($files.Where({ $_.Extension -in @('.mzk','.moxzk','.mxpr','.sqlite','.db') -or $_.Name -like '.env*' -or $_.Name -eq 'settings.json' }).Count) {
        throw "Contains project/settings data; retained: $full"
    }
    if ($relative -match '^(src/Moxzk.Desktop|src/Moxzk.Mcp|tests/Moxzk.Smoke)/(bin|obj)$') { return $files }
    if ($relative -notmatch '^artifacts/' -or $relative -match '^artifacts/build(/|$)') { throw "Not a recognized old build: $full" }
    if ($relative -match '^artifacts/packages/[^/]+$') {
        $manifestPath = Join-Path $full 'package.json'
        if (Test-Path -LiteralPath $manifestPath) {
            $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
            if ($manifest.product -eq 'Moxzk Avalonia' -or ($manifest.product -eq 'Moxzk' -and
                $manifest.PSObject.Properties.Match('appId').Count -eq 1 -and $manifest.appId -eq '{AC2149F5-D45C-4A62-95FA-58B403E69623}')) { return $files }
        }
    }
    if ([IO.Path]::GetFileName($full) -eq 'obj' -and $files.Where({ $_.Name -eq 'project.assets.json' }).Count) { return $files }
    if ([IO.Path]::GetFileName($full) -in @('bin','publish','application','driver') -and
        $files.Where({ $_.Name -in @('Moxzk.Desktop.dll','Moxzk.Smoke.dll') }).Count -and
        $files.Where({ $_.Name -in @('Moxzk.Desktop.exe','Moxzk.Smoke.exe') }).Count) { return $files }
    throw "Not a recognized old build: $full"
}

function Get-LegacyBuildPlan([string]$Repository) {
    $candidates = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($project in @('src/Moxzk.Desktop','src/Moxzk.Mcp','tests/Moxzk.Smoke')) {
        foreach ($name in @('bin','obj')) {
            $path = Join-Path $Repository "$project/$name"
            if (Test-Path -LiteralPath $path) { [void]$candidates.Add($path) }
        }
    }
    $artifacts = Join-Path $Repository 'artifacts'
    $pending = [Collections.Generic.Stack[string]]::new()
    if (Test-Path -LiteralPath $artifacts) { $pending.Push((Resolve-BuildPath $Repository $artifacts)) }
    while ($pending.Count) {
        foreach ($entry in Get-ChildItem -LiteralPath $pending.Pop() -Force) {
            if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { Write-Warning "Retained link: $($entry.FullName)"; continue }
            if ($entry.PSIsContainer) {
                if ($entry.FullName -eq (Join-Path $artifacts 'build') -or $entry.Name -in @('node_modules','.git')) { continue }
                $pending.Push($entry.FullName); continue
            }
            if ($entry.Name -notin @('Moxzk.Desktop.exe','Moxzk.Smoke.exe','package.json')) { continue }
            if ($entry.Name -eq 'package.json') {
                if ($entry.Directory.Parent.FullName -eq (Join-Path $artifacts 'packages')) { [void]$candidates.Add($entry.DirectoryName) }
                continue
            }
            $directory = $entry.Directory
            while ($directory.FullName -ne $artifacts) {
                if ($directory.Name -in @('bin','publish','application','driver')) {
                    [void]$candidates.Add($directory.FullName)
                    $obj = Join-Path $directory.Parent.FullName 'obj'
                    if (Test-Path -LiteralPath $obj) { [void]$candidates.Add($obj) }
                    break
                }
                $directory = $directory.Parent
            }
        }
    }
    foreach ($path in $candidates | Sort-Object) {
        try {
            $files = @(Test-LegacyBuild $Repository $path)
            if ($files.Count -eq 0) { continue }
            [pscustomobject]@{ Path = (Resolve-BuildPath $Repository $path); Bytes = [long](($files | Measure-Object -Property Length -Sum).Sum); Files = $files.Count }
        } catch { Write-Warning $_.Exception.Message }
    }
}

function Remove-LegacyBuilds([string]$Repository) {
    $total = [long]0; $count = 0
    foreach ($item in @(Get-LegacyBuildPlan $Repository)) {
        # Re-check both containment and data protection immediately before removal.
        [void](Test-LegacyBuild $Repository $item.Path)
        $checkedPath = Resolve-BuildPath $Repository $item.Path
        Remove-Item -LiteralPath $checkedPath -Recurse -Force -ErrorAction Stop
        $total += $item.Bytes; $count++
        Write-Host ("Removed old build: {0}" -f [IO.Path]::GetRelativePath($Repository, $checkedPath))
    }
    return [pscustomobject]@{ Directories = $count; Bytes = $total }
}

function Assert-LatestBuild([string]$Repository, [string]$Path) {
    $full = Resolve-BuildPath $Repository $Path
    $files = Get-BuildTreeFiles $Repository $full
    if ($files.Where({ $_.Extension -in @('.mzk','.moxzk','.mxpr','.sqlite','.db') -or $_.Name -like '.env*' -or $_.Name -eq 'settings.json' }).Count) {
        throw "Contains project/settings data; retained: $full"
    }
    $manifest = Get-Content -LiteralPath (Join-Path $full 'build.json') -Raw | ConvertFrom-Json
    if ($manifest.kind -ne 'moxzk-local-build' -or $manifest.repository -ne [IO.Path]::GetFullPath($Repository)) { throw 'Unknown latest-build ownership.' }
    foreach ($name in @('Moxzk.Desktop.exe','Moxzk.Desktop.dll')) {
        $expected = $manifest.hashes.$name
        if ((Get-FileHash -LiteralPath (Join-Path $full $name) -Algorithm SHA256).Hash -ne $expected) { throw "Latest build hash mismatch: $name" }
    }
    foreach ($name in @('Moxzk.Mcp.exe')) {
        if ($manifest.hashes.PSObject.Properties.Match($name).Count -eq 1) {
            $expected = $manifest.hashes.$name
            if ((Get-FileHash -LiteralPath (Join-Path $full $name) -Algorithm SHA256).Hash -ne $expected) { throw "Latest build hash mismatch: $name" }
        }
    }
    return $manifest
}

function Repair-LatestBuild([string]$Repository) {
    $managed = Resolve-BuildPath $Repository (Join-Path $Repository 'artifacts/build')
    $latest = Resolve-BuildPath $Repository (Join-Path $managed 'latest')
    if (Test-Path -LiteralPath $latest) { return }
    foreach ($entry in Get-ChildItem -LiteralPath $managed -Directory | Where-Object Name -Match '^\.previous-[0-9a-f]{32}$' | Sort-Object LastWriteTime -Descending) {
        [void](Assert-LatestBuild $Repository $entry.FullName)
        $source = Resolve-BuildPath $Repository $entry.FullName
        Move-Item -LiteralPath $source -Destination $latest -ErrorAction Stop
        Write-Host 'Restored the previous verified build after an interrupted replacement.'
        return
    }
}

function Remove-StaleBuildWork([string]$Repository, [string]$Except) {
    [void](Assert-LatestBuild $Repository (Join-Path $Repository 'artifacts/build/latest'))
    foreach ($entry in Get-ChildItem -LiteralPath (Join-Path $Repository 'artifacts/build') -Directory) {
        if ($entry.FullName -ne $Except -and $entry.Name -match '^\.(work|previous)-[0-9a-f]{32}$') { Remove-BuildWork $Repository $entry.FullName }
    }
}

function Remove-BuildWork([string]$Repository, [string]$Path) {
    $full = Resolve-BuildPath $Repository $Path
    $relative = [IO.Path]::GetRelativePath($Repository, $full).Replace('\','/')
    if ($relative -notmatch '^artifacts/build/\.(work|previous)-[0-9a-f]{32}$') { throw "Unknown build work directory: $full" }
    [void](Get-BuildTreeFiles $Repository $full)
    if ($relative -match '/\.previous-') { [void](Assert-LatestBuild $Repository $full) }
    else {
        $owner = Get-Content -LiteralPath (Join-Path $full '.build-work.json') -Raw | ConvertFrom-Json
        if ($owner.repository -ne [IO.Path]::GetFullPath($Repository) -or $owner.kind -ne 'moxzk-build-work') { throw 'Unknown build work ownership.' }
    }
    Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction Stop
}

function Publish-LatestBuild([string]$Repository, [string]$Staging, [string]$Backup,
    [scriptblock]$MoveDirectory = { param($from, $to) Move-Item -LiteralPath $from -Destination $to -ErrorAction Stop }) {
    $root = Join-Path $Repository 'artifacts/build'
    $latest = Resolve-BuildPath $Repository (Join-Path $root 'latest')
    $stage = Resolve-BuildPath $Repository $Staging; $previous = Resolve-BuildPath $Repository $Backup
    if ([IO.Path]::GetRelativePath($Repository, $stage).Replace('\','/') -notmatch '^artifacts/build/\.work-[0-9a-f]{32}/payload$' -or
        [IO.Path]::GetRelativePath($Repository, $previous).Replace('\','/') -notmatch '^artifacts/build/\.previous-[0-9a-f]{32}$') { throw 'Invalid build promotion paths.' }
    [void](Assert-LatestBuild $Repository $stage)
    $hadLatest = Test-Path -LiteralPath $latest
    if ($hadLatest) { [void](Assert-LatestBuild $Repository $latest); & $MoveDirectory $latest $previous }
    try { & $MoveDirectory $stage $latest; [void](Assert-LatestBuild $Repository $latest) }
    catch {
        if (Test-Path -LiteralPath $latest) { & $MoveDirectory $latest $stage }
        if ($hadLatest) { & $MoveDirectory $previous $latest }
        throw
    }
    if ($hadLatest) { Remove-BuildWork $Repository $previous }
    return $latest
}

function Resolve-DotnetPath([string]$DotnetPath, [string]$UserProfile = $env:USERPROFILE) {
    $candidate = $DotnetPath
    if ([string]::IsNullOrWhiteSpace($candidate)) {
        if (-not [string]::IsNullOrWhiteSpace($UserProfile)) {
            $local = Join-Path $UserProfile '.dotnet/dotnet.exe'
            if (Test-Path -LiteralPath $local -PathType Leaf) { $candidate = $local }
        }
        if ([string]::IsNullOrWhiteSpace($candidate)) {
            $candidate = (Get-Command -Name 'dotnet' -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
        }
    } elseif (Test-Path -LiteralPath $candidate -PathType Leaf) {
        $candidate = @(Resolve-Path -LiteralPath $candidate)[0].ProviderPath
    } else {
        $candidate = (Get-Command -Name $candidate -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    }
    $fullPath = [IO.Path]::GetFullPath($candidate)
    if (-not (Test-Path -LiteralPath $fullPath -PathType Leaf)) {
        throw "Dotnet executable not found: $fullPath"
    }
    return $fullPath
}

function Set-ProcessEnvironmentVariable([string]$Name, $Value) {
    if ($null -eq $Value) { [Environment]::SetEnvironmentVariable($Name, [NullString]::Value, 'Process') }
    else { [Environment]::SetEnvironmentVariable($Name, [string]$Value, 'Process') }
}

function Invoke-WithDotnetRoot([string]$DotnetPath, [scriptblock]$ScriptBlock) {
    $resolvedDotnet = Resolve-DotnetPath $DotnetPath
    $dotnetRoot = [IO.Path]::GetDirectoryName($resolvedDotnet)
    if ([string]::IsNullOrWhiteSpace($dotnetRoot)) {
        throw "Cannot determine DOTNET_ROOT from: $resolvedDotnet"
    }
    $previousDotnetRoot = [Environment]::GetEnvironmentVariable('DOTNET_ROOT', 'Process')
    $previousDotnetRootX64 = [Environment]::GetEnvironmentVariable('DOTNET_ROOT_X64', 'Process')
    try {
        Set-ProcessEnvironmentVariable 'DOTNET_ROOT' $dotnetRoot
        if (-not [string]::IsNullOrEmpty($previousDotnetRootX64)) {
            Set-ProcessEnvironmentVariable 'DOTNET_ROOT_X64' $dotnetRoot
        }
        & $ScriptBlock
    } finally {
        Set-ProcessEnvironmentVariable 'DOTNET_ROOT' $previousDotnetRoot
        Set-ProcessEnvironmentVariable 'DOTNET_ROOT_X64' $previousDotnetRootX64
    }
}

function Publish-McpProxy([string]$DotnetPath, [string[]]$PublishOptions, [string]$WorkDirectory,
    [string]$ApplicationDirectory, [string]$ExpectedVersion, [string]$Log) {
    $stage = Join-Path $WorkDirectory 'mcp-payload'
    & $DotnetPath publish 'src/Moxzk.Mcp/Moxzk.Mcp.csproj' --output $stage @PublishOptions *>> $Log
    if ($LASTEXITCODE -ne 0) { throw "MCP publish failed. See $Log" }
    $source = Join-Path $stage 'Moxzk.Mcp.exe'
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw 'Missing published Moxzk.Mcp.exe.' }
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo($source).ProductVersion -cne $ExpectedVersion) {
        throw 'Published MCP proxy version does not match this build.'
    }
    Copy-Item -LiteralPath $source -Destination $ApplicationDirectory -Force -ErrorAction Stop
}

Export-ModuleMember -Function Publish-McpProxy,Resolve-BuildPath,Get-BuildTreeFiles,Get-LegacyBuildPlan,Remove-LegacyBuilds,Assert-LatestBuild,Remove-BuildWork,Publish-LatestBuild,Repair-LatestBuild,Remove-StaleBuildWork,Resolve-DotnetPath,Invoke-WithDotnetRoot

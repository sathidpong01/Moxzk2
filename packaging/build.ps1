[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$AvaloniaRoot,
    [string]$Dotnet,
    [string]$InnoCompiler,
    [string]$VcRedist,
    [string]$WorkerFixture
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Get-RelativePath([string]$Base, [string]$Target) {
    $root = [IO.Path]::GetFullPath($Base).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $full = [IO.Path]::GetFullPath($Target)
    if ($full.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
        return $full.Substring($root.Length)
    }
    return $full
}
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$AvaloniaRoot = (Resolve-Path -LiteralPath $AvaloniaRoot).Path
if ($WorkerFixture) { $WorkerFixture = (Resolve-Path -LiteralPath $WorkerFixture).Path }
if ($InnoCompiler) { $InnoCompiler = (Resolve-Path -LiteralPath $InnoCompiler).Path }
if (-not $Dotnet) {
    $userDotnet = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
    $Dotnet = if (Test-Path -LiteralPath $userDotnet) { $userDotnet } else { (Get-Command dotnet).Source }
}

$avaloniaCommit = 'f859188d8c8d3936975ea9ae566a15ce571e5607'
$triple = 'x86_64-pc-windows-msvc'
Push-Location -LiteralPath $repo
try {
    if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'Run this script on Windows.' }
    if (git status --porcelain) { throw 'Commit the Rust source before packaging to record an exact revision.' }
    $commit = git rev-parse HEAD
    if ((git rev-parse --is-shallow-repository) -eq 'true') {
        throw 'Fetch the full Rust branch history before deriving the build number.'
    }
    $build = git rev-list --count HEAD
    $package = (cargo metadata --locked --no-deps --format-version 1 | ConvertFrom-Json).packages |
        Where-Object Name -EQ 'moxzk'
    $version = "$($package.version)+build.$build"
    $numeric = ($package.version -split '[-+]')[0]
    if (($numeric.Split('.') + $build) | Where-Object { [int]$_ -gt [UInt16]::MaxValue }) {
        throw 'Windows version components must be between 0 and 65535.'
    }
    $fileVersion = "$numeric.$build"
    $packageName = "Moxzk-Rust-$version-win-x64-g$($commit.Substring(0, 8))"
    $outputRoot = Join-Path $repo 'artifacts/windows'
    $output = Join-Path $outputRoot $packageName
    if (Test-Path -LiteralPath $output) { throw "Package already exists at $output" }
    $stage = Join-Path $outputRoot ('.work-' + [Guid]::NewGuid().ToString('N'))
    $payload = Join-Path $stage 'payload'
    $documents = Join-Path $payload 'licenses'
    $worker = Join-Path $payload 'detect-worker'
    $delivery = Join-Path $stage 'delivery'
    $reference = Join-Path $stage 'avalonia'
    foreach ($path in @($payload, $documents, $worker, $delivery, $reference)) {
        New-Item -ItemType Directory -Path $path | Out-Null
    }

    $sourceArchive = Join-Path $stage 'avalonia.tar'
    git -C $AvaloniaRoot archive --format=tar "--output=$sourceArchive" $avaloniaCommit src Directory.Build.props global.json LICENSE THIRD_PARTY_NOTICES.md
    tar -xf $sourceArchive -C $reference
    $expectedSdk = (Get-Content -LiteralPath (Join-Path $reference 'global.json') -Raw | ConvertFrom-Json).sdk.version
    $sdk = & $Dotnet --version
    if ($sdk -ne $expectedSdk) { throw "Expected .NET SDK $expectedSdk, found $sdk." }

    if (-not $VcRedist -and $env:VCToolsRedistDir) {
        $candidate = Join-Path $env:VCToolsRedistDir 'x64/Microsoft.VC143.CRT'
        if (Test-Path -LiteralPath (Join-Path $candidate 'vcruntime140.dll')) {
            $VcRedist = $candidate
        }
    }
    if (-not $VcRedist) {
        $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
        if (Test-Path -LiteralPath $vswhere) {
            $installation = & $vswhere -products '*' -latest -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
            if ($installation) {
                $redistRoot = Join-Path $installation 'VC/Redist/MSVC'
                if (Test-Path -LiteralPath $redistRoot) {
                    $VcRedist = Get-ChildItem -LiteralPath $redistRoot -Directory |
                        Where-Object { $_.Name -as [Version] } |
                        Sort-Object { [Version]$_.Name } -Descending |
                        ForEach-Object { Join-Path $_.FullName 'x64/Microsoft.VC143.CRT' } |
                        Where-Object { Test-Path -LiteralPath (Join-Path $_ 'vcruntime140.dll') } |
                        Select-Object -First 1
                }
            }
        }
    }
    if (-not $VcRedist) {
        throw 'The Visual Studio x64 Microsoft.VC143.CRT redistributable directory was not found. Specify it with -VcRedist.'
    }
    $VcRedist = (Resolve-Path -LiteralPath $VcRedist).Path
    $crtNames = @('vcruntime140.dll', 'vcruntime140_1.dll', 'msvcp140.dll', 'msvcp140_1.dll')
    $crtFiles = foreach ($name in $crtNames) {
        $file = Get-Item -LiteralPath (Join-Path $VcRedist $name)
        $signature = Get-AuthenticodeSignature -LiteralPath $file.FullName
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
            throw "Expected a Microsoft-signed Visual C++ runtime: $name"
        }
        $file
    }

    cargo build --locked --release --target $triple
    $metadata = cargo metadata --locked --format-version 1 --filter-platform $triple | ConvertFrom-Json
    $exe = Join-Path $metadata.target_directory "$triple/release/moxzk.exe"
    Copy-Item -LiteralPath $exe -Destination (Join-Path $payload 'moxzk.exe')
    $workerPublish = Join-Path $stage 'worker-publish'
    & $Dotnet publish workers/detect/Moxzk.DetectWorker.csproj -c Release -r win-x64 --self-contained true --artifacts-path (Join-Path $stage 'dotnet') -o $workerPublish "-p:MoxzkAvaloniaRoot=$reference"
    Get-ChildItem -LiteralPath $workerPublish -Recurse -File |
        Where-Object { $_.Extension -ne '.pdb' -and $_.Name -ne 'Moxzk.Desktop.exe' } |
        ForEach-Object {
            $destination = Join-Path $worker (Get-RelativePath $workerPublish $_.FullName)
            New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
            Copy-Item -LiteralPath $_.FullName -Destination $destination
        }

    # The editor and the worker are separate native processes with different DLL search roots.
    Copy-Item -LiteralPath (Join-Path $VcRedist 'vcruntime140.dll') -Destination $payload
    Copy-Item -LiteralPath @($crtFiles.FullName) -Destination $worker
    Copy-Item -LiteralPath 'README.md' -Destination $payload
    Copy-Item -LiteralPath 'LICENSE','assets/LICENSE-lucide.txt' -Destination $documents
    Copy-Item -LiteralPath (Join-Path $reference 'THIRD_PARTY_NOTICES.md') -Destination (Join-Path $documents 'avalonia-worker-notices.md')
    Copy-Item -LiteralPath (Join-Path $reference 'src/Moxzk.Desktop/Assets/icon.ico') -Destination (Join-Path $payload 'Moxzk.ico')
    $sdkRoot = Split-Path -Parent (Get-Command $Dotnet).Source
    foreach ($notice in @('LICENSE.txt', 'ThirdPartyNotices.txt')) {
        $sourceNotice = Join-Path $sdkRoot $notice
        if (Test-Path -LiteralPath $sourceNotice) {
            Copy-Item -LiteralPath $sourceNotice -Destination (Join-Path $documents "dotnet-$notice")
        }
    }
    $crateList = foreach ($crate in ($metadata.packages | Sort-Object name,version)) {
        if ($crate.id -eq $package.id) { continue }
        $root = Split-Path -Parent $crate.manifest_path
        $licenseFiles = @(
            Get-ChildItem -LiteralPath $root -File |
                Where-Object Name -Match '^(LICENSE|LICENCE|NOTICE|COPYING)($|[._-])'
        )
        if ($crate.license_file) {
            $licensePath = if ([IO.Path]::IsPathRooted($crate.license_file)) {
                $crate.license_file
            } else {
                Join-Path $root $crate.license_file
            }
            $licenseFiles += Get-Item -LiteralPath $licensePath
        }
        $folder = "cargo/$($crate.name)-$($crate.version)"
        if ($licenseFiles.Count) {
            $crateFolder = Join-Path $documents $folder
            New-Item -ItemType Directory -Path $crateFolder -Force | Out-Null
            foreach ($licenseFile in ($licenseFiles | Sort-Object FullName -Unique)) {
                Copy-Item -LiteralPath $licenseFile.FullName -Destination $crateFolder
            }
        }
        [pscustomobject]@{ name = $crate.name; version = $crate.version; license = $crate.license; files = if ($licenseFiles.Count) { $folder } else { $null } }
    }
    [IO.File]::WriteAllText((Join-Path $documents 'cargo-dependencies.json'), ($crateList | ConvertTo-Json -Depth 4), [Text.UTF8Encoding]::new($false))

    $files = @(
        Get-ChildItem -LiteralPath $payload -Recurse -File | ForEach-Object {
            $name = (Get-RelativePath $payload $_.FullName).Replace('\', '/')
            [pscustomobject]@{ path = $name; bytes = $_.Length; sha256 = (Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant() }
        } | Sort-Object path
    )
    $manifest = [ordered]@{
        name = 'Moxzk Rust'
        version = $version
        target = $triple
        source_commit = $commit
        avalonia_worker_source = $avaloniaCommit
        rustc = rustc --version
        dotnet_sdk = $sdk
        msvc_runtime = ($crtFiles | Where-Object Name -EQ 'vcruntime140.dll').VersionInfo.FileVersion
        files = $files
    }
    $manifestPath = Join-Path $payload 'package.json'
    [IO.File]::WriteAllText($manifestPath, ($manifest | ConvertTo-Json -Depth 5), [Text.UTF8Encoding]::new($false))
    Copy-Item -LiteralPath $manifestPath -Destination $delivery

    $zipPath = Join-Path $delivery "$packageName.zip"
    $zip = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
    $timestamp = [DateTimeOffset]::Parse((git show -s --format=%cI $commit)).ToUniversalTime()
    try {
        foreach ($name in @($files.path) + 'package.json') {
            $entry = $zip.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $timestamp
            $stream = $entry.Open()
            try {
                $file = [IO.File]::OpenRead((Join-Path $payload $name))
                try { $file.CopyTo($stream) } finally { $file.Dispose() }
            } finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }

    & (Join-Path $PSScriptRoot 'verify.ps1') -Archive $zipPath -WorkerFixture $WorkerFixture
    if ($InnoCompiler) {
        & $InnoCompiler "/DPayload=$payload" "/DOutputDir=$delivery" "/DPackageName=$packageName" "/DDisplayVersion=$version" "/DFileVersion=$fileVersion" (Join-Path $PSScriptRoot 'Moxzk.Rust.iss')
    }
    $sums = Get-ChildItem -LiteralPath $delivery -File | Sort-Object Name | ForEach-Object {
        "$((Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant())  $($_.Name)"
    }
    [IO.File]::WriteAllText((Join-Path $delivery 'SHA256SUMS.txt'), ($sums -join "`n") + "`n", [Text.UTF8Encoding]::new($false))
    Move-Item -LiteralPath $delivery -Destination $output
    Get-ChildItem -LiteralPath $outputRoot -Directory -Filter 'Moxzk-Rust-*' |
        Where-Object { $_.FullName -ne $output } |
        Remove-Item -Recurse -Force
    Write-Output $output
} finally {
    if ($stage -and (Test-Path -LiteralPath $stage)) {
        Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
    }
    Pop-Location
}

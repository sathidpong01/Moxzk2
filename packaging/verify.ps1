[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string]$Archive,
    [string]$WorkerFixture
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Get-RelativePath([string]$Base, [string]$Target) {
    $root = [IO.Path]::GetFullPath($Base).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $full = [IO.Path]::GetFullPath($Target)
    if ($full.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
        return $full.Substring($root.Length)
    }
    return $full
}
$archivePath = (Resolve-Path -LiteralPath $Archive).Path
$verification = Join-Path ([IO.Path]::GetTempPath()) ('moxzk-package-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $verification | Out-Null
try {
    [IO.Compression.ZipFile]::ExtractToDirectory($archivePath, $verification)
    $manifest = Get-Content -LiteralPath (Join-Path $verification 'package.json') -Raw | ConvertFrom-Json
    if ($manifest.target -ne 'x86_64-pc-windows-msvc') { throw 'Unexpected package target.' }
    $actual = @(
        Get-ChildItem -LiteralPath $verification -Recurse -File |
            ForEach-Object { (Get-RelativePath $verification $_.FullName).Replace('\', '/') }
    )
    $expected = @($manifest.files.path) + 'package.json'
    if (Compare-Object ($expected | Sort-Object) ($actual | Sort-Object) -CaseSensitive) {
        throw 'Archive members differ from the manifest.'
    }
    foreach ($asset in $manifest.files) {
        $path = Join-Path $verification $asset.path
        if ((Get-Item -LiteralPath $path).Length -ne $asset.bytes -or
            (Get-FileHash -LiteralPath $path).Hash -ine $asset.sha256) {
            throw "Archive payload differs from the manifest: $($asset.path)"
        }
    }
    $required = @(
        'moxzk.exe', 'vcruntime140.dll', 'detect-worker/Moxzk.DetectWorker.exe',
        'detect-worker/hostfxr.dll', 'detect-worker/coreclr.dll', 'detect-worker/vcruntime140.dll',
        'detect-worker/vcruntime140_1.dll', 'detect-worker/msvcp140.dll', 'detect-worker/msvcp140_1.dll'
    )
    foreach ($relative in $required) {
        if (-not ($actual -ccontains $relative)) { throw "Required payload file missing: $relative" }
    }
    $exe = Join-Path $verification 'moxzk.exe'
    $stream = [IO.File]::OpenRead($exe)
    try {
        $reader = [IO.BinaryReader]::new($stream)
        $stream.Position = 0x3c
        $stream.Position = $reader.ReadInt32()
        if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) {
            throw 'Expected a Windows x64 executable.'
        }
    } finally { $stream.Dispose() }
    $worker = Join-Path $verification 'detect-worker/Moxzk.DetectWorker.exe'
    $PSNativeCommandUseErrorActionPreference = $false
    & $worker
    if ($LASTEXITCODE -ne 2) { throw "Bundled worker usage check failed with exit code $LASTEXITCODE." }
    if ($WorkerFixture) {
        Add-Type -AssemblyName System.Drawing
        $image = [Drawing.Image]::FromFile((Resolve-Path -LiteralPath $WorkerFixture).Path)
        try { $request = @{ version = 1; width = $image.Width; height = $image.Height; regions = @() } }
        finally { $image.Dispose() }
        $requestPath = Join-Path $verification 'worker-request.json'
        $replyPath = Join-Path $verification 'worker-reply.json'
        [IO.File]::WriteAllText($requestPath, ($request | ConvertTo-Json -Compress), [Text.UTF8Encoding]::new($false))
        & $worker $requestPath (Resolve-Path -LiteralPath $WorkerFixture).Path $replyPath
        if ($LASTEXITCODE -ne 0) { throw "Bundled worker Detect failed with exit code $LASTEXITCODE." }
        $reply = Get-Content -LiteralPath $replyPath -Raw | ConvertFrom-Json
        if ($reply.version -ne 1 -or $reply.error -or $null -eq $reply.candidates) {
            throw 'Bundled worker returned an unexpected Detect reply.'
        }
        Write-Output "Bundled Detect returned $(@($reply.candidates).Count) candidates."
    }
    Write-Output "Verified $($manifest.version): $($manifest.files.Count) payload files."
} finally {
    $resolved = (Resolve-Path -LiteralPath $verification).Path
    $tempRoot = (Resolve-Path -LiteralPath ([IO.Path]::GetTempPath())).Path
    if ((Split-Path -Parent $resolved) -eq $tempRoot.TrimEnd('\', '/') -and
        (Split-Path -Leaf $resolved) -match '^moxzk-package-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}

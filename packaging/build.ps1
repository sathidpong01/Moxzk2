#Requires -Version 7.0
[CmdletBinding()]
param([string]$DotnetPath, [string]$IsccPath = $env:MOXZK_ISCC)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $IsWindows) { throw 'Windows x64 is required to build this preview.' }
$repository = Split-Path $PSScriptRoot -Parent
Import-Module (Join-Path $repository 'scripts/BuildArtifacts.psm1') -Force
$DotnetPath = Resolve-DotnetPath $DotnetPath
Push-Location $repository
try {
    if (-not $IsccPath) {
        $compilerCandidates = @(
            (Join-Path $env:LOCALAPPDATA 'Programs/Inno Setup 6/ISCC.exe'),
            (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6/ISCC.exe'),
            (Join-Path $env:ProgramFiles 'Inno Setup 7/ISCC.exe')
        )
        $IsccPath = $compilerCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    }
    if (-not $IsccPath -or -not (Test-Path -LiteralPath $IsccPath)) { throw 'Install Inno Setup or pass -IsccPath. CI uses packaging/install-inno.ps1.' }
    [xml]$definition = Get-Content -LiteralPath 'Directory.Build.props' -Raw
    $version = [string]$definition.Project.PropertyGroup.Version
    $product = [string]$definition.Project.PropertyGroup.Product
    if ($version -notmatch '^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$') { throw 'Directory.Build.props must contain a SemVer release number.' }
    if ((git rev-parse --is-shallow-repository) -ne 'false') { throw 'A full Git history is required for the build number.' }
    $revision = [int](git rev-list --count HEAD)
    if ($revision -gt 65535) { throw 'Git build number exceeds Windows file-version capacity.' }
    $commit = (git rev-parse HEAD).Trim()
    $dirty = [bool](git status --porcelain)
    $display = "$version+build.$revision"
    $informational = "$display.g$($commit.Substring(0, 8))" + $(if ($dirty) { '.dirty' } else { '' })
    $fileVersion = "$($version.Split('-')[0]).$revision"
    $packageName = "$product-$display-win-x64" + $(if ($dirty) { '-dirty' } else { '' })
    $output = Join-Path $repository "artifacts/packages/$packageName"
    $work = Join-Path $repository "artifacts/package-work/$([guid]::NewGuid().ToString('N'))"
    New-Item -ItemType Directory -Path $output,$work -Force | Out-Null
    function Invoke-Checked([string]$File, [string[]]$Arguments, [string]$Log) {
        Write-Host "Running $([IO.Path]::GetFileNameWithoutExtension($Log))"
        try { & $File @Arguments *> $Log }
        catch { if (Test-Path -LiteralPath $Log) { Get-Content -LiteralPath $Log -Tail 30 | Write-Host }; throw }
        if ($LASTEXITCODE -ne 0) { Get-Content -LiteralPath $Log -Tail 30 | Write-Host; throw "Command failed with exit $LASTEXITCODE. See $Log" }
    }
    $metadata = @("-p:FileVersion=$fileVersion", "-p:InformationalVersion=$informational", '-p:IncludeSourceRevisionInInformationalVersion=false')
    $application = Join-Path $work 'application'
    $driver = Join-Path $work 'driver'
    Write-Host "Version check: $informational / $fileVersion"
    Invoke-WithDotnetRoot $DotnetPath {
        Invoke-Checked $DotnetPath @('restore','Moxzk.slnx','--locked-mode','--artifacts-path',$work) (Join-Path $work 'restore.log')
        Invoke-Checked $DotnetPath (@('build','Moxzk.slnx','-c','Release','--no-restore','-warnaserror','--artifacts-path',$work) + $metadata) (Join-Path $work 'build.log')
        $sourceRunner = Join-Path $work 'bin/Moxzk.Smoke/release/Moxzk.Smoke.dll'
        $fixture = Join-Path $work 'fixtures'
        Invoke-Checked $DotnetPath @($sourceRunner,'--prepare-fixtures',$fixture) (Join-Path $work 'fixtures.log')
        $previousFixture = $env:MOXZK_PROCESSING_TEST_IMAGE
        $previousOwnerFixture = $env:MOXZK_TRANSLATION_TEST_IMAGE
        try {
            $env:MOXZK_PROCESSING_TEST_IMAGE = Join-Path $fixture 'processing.png'
            $env:MOXZK_TRANSLATION_TEST_IMAGE = $null
            Invoke-Checked $DotnetPath @($sourceRunner,(Join-Path $work 'smoke/workspace.png')) (Join-Path $work 'smoke.log')
        } finally { $env:MOXZK_PROCESSING_TEST_IMAGE = $previousFixture; $env:MOXZK_TRANSLATION_TEST_IMAGE = $previousOwnerFixture }
        $publish = @('-c','Release','-r','win-x64','--self-contained','true','-warnaserror','-p:RestoreLockedMode=true','-p:PublishTrimmed=false','-p:DebugType=None','-p:DebugSymbols=false','--artifacts-path',$work) + $metadata
        Invoke-Checked $DotnetPath (@('publish','src/Moxzk.Desktop/Moxzk.Desktop.csproj','--output',$application) + $publish) (Join-Path $work 'publish.log')
        Publish-McpProxy $DotnetPath $publish $work $application $informational (Join-Path $work 'mcp-publish.log')
        Invoke-Checked $DotnetPath (@('publish','tests/Moxzk.Smoke/Moxzk.Smoke.csproj','--output',$driver) + $publish) (Join-Path $work 'driver.log')
    }
    foreach ($required in @('Moxzk.Desktop.exe','Moxzk.Desktop.dll','Moxzk.Mcp.exe','hostfxr.dll','hostpolicy.dll','coreclr.dll','LICENSE','THIRD_PARTY_NOTICES.md','Assets/Ocr.LICENSE.txt')) {
        if (-not (Test-Path -LiteralPath (Join-Path $application $required))) { throw "Missing package file: $required" }
    }
    if (@(Get-ChildItem (Join-Path $application 'models/v5') -File).Count -lt 4) { throw 'OCR model payload is incomplete.' }
    $nativeVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $application 'Moxzk.Desktop.exe'))
    if ($nativeVersion.FileVersion -ne $fileVersion -or $nativeVersion.ProductVersion -ne $informational -or
        $nativeVersion.ProductName -cne $product -or $nativeVersion.FileDescription -cne $product) {
        throw 'Application metadata differs from the selected release identity.'
    }
    $payload = @(Get-ChildItem $application -File -Recurse | ForEach-Object {
        [ordered]@{ path = [IO.Path]::GetRelativePath($application, $_.FullName); length = $_.Length; sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash }
    })
    if ($payload.path -contains 'Moxzk.Smoke.dll') { throw 'Test drivers must not ship in the application.' }
    $zip = Join-Path $output "$packageName.zip"
    if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip }
    [IO.Compression.ZipFile]::CreateFromDirectory($application, $zip, [IO.Compression.CompressionLevel]::Optimal, $false)
    Invoke-Checked $IsccPath @("/DAppSource=$application", "/DAppProduct=$product", "/DDisplayVersion=$display", "/DFileVersion=$fileVersion", "/DPackageOutput=$output", "/DPackageName=$packageName", (Join-Path $PSScriptRoot 'Moxzk.Avalonia.iss')) (Join-Path $work 'installer.log')
    $installer = Join-Path $output "$packageName-Setup.exe"
    $setupVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($installer)
    if ($setupVersion.FileVersion.Trim() -ne $fileVersion -or $setupVersion.ProductVersion.Trim() -ne $display -or
        $setupVersion.ProductName.Trim() -cne $product) { throw 'Installer metadata differs from the application.' }
    $artifacts = @($zip,$installer) | ForEach-Object { [ordered]@{ name = [IO.Path]::GetFileName($_); sha256 = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash } }
    $manifestPath = Join-Path $output 'package.json'
    [ordered]@{
        product = $product; version = $version; displayVersion = $display; fileVersion = $fileVersion; informationalVersion = $informational
        sourceCommit = $commit; dirty = $dirty; runtime = 'win-x64'; selfContained = $true
        appId = '{AC2149F5-D45C-4A62-95FA-58B403E69623}'; signed = $false
        payload = $payload; artifacts = @($artifacts)
    } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM
    @($artifacts | ForEach-Object { "$($_.sha256)  $($_.name)" }) | Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding utf8NoBOM
    Write-Host "Built $packageName"
    [pscustomobject]@{ Manifest = $manifestPath; WorkDirectory = $work; ApplicationDirectory = $application; DriverDirectory = $driver; DotnetPath = $DotnetPath }
} finally { Pop-Location }

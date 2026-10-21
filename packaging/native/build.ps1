param(
    [Parameter(Mandatory)][string]$SourceStage,
    [Parameter(Mandatory)][string]$InputManifest,
    [Parameter(Mandatory)][string]$OutputDirectory,
    [Parameter(Mandatory)][string]$ReadObj,
    [string]$ModelDirectory,
    [string]$VcRedistPath,
    [ValidateSet('Candidate', 'Release')][string]$Mode = 'Candidate',
    [string]$Version = '0.0.0',
    [string]$Iscc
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
    while ($cursor -and $cursor.Length -ge $Root.Length) {
        if ((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Reparse points are forbidden: $cursor"
        }
        $cursor = [IO.Path]::GetDirectoryName($cursor)
    }
    return $path
}

function File-Proof([string]$Path, [string]$Relative, [string]$Role) {
    $item = Get-Item -LiteralPath $Path
    if ($item.PSIsContainer) { throw "Expected file: $Path" }
    [ordered]@{ relative_path = $Relative; size = $item.Length; sha256 = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant(); role = $Role }
}

$source = (Resolve-Path -LiteralPath $SourceStage).Path
$destination = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path -LiteralPath $destination) -or $destination.StartsWith($source.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'OutputDirectory must be new and outside SourceStage.'
}
if ($Version -notmatch '^\d+\.\d+\.\d+(\.\d+)?$') { throw 'Version must contain three or four numeric components.' }
$reader = (Resolve-Path -LiteralPath $ReadObj).Path
$plan = Get-Content -LiteralPath $InputManifest -Raw | ConvertFrom-Json
if ($plan.schema_version -ne 1) { throw 'Expected input schema_version 1.' }
$flavor = if ($plan.PSObject.Properties['runtime_flavor']) { [string]$plan.runtime_flavor } else { 'Cpu' }
if ($flavor -cnotin @('Cpu', 'Cuda', 'DirectMl')) { throw 'runtime_flavor must be Cpu, Cuda, or DirectMl.' }
$providerNames = switch ($flavor) {
    'Cpu' { @() }
    'DirectMl' { @('DirectML.dll', 'onnxruntime_providers_shared.dll') }
    'Cuda' { @('onnxruntime_providers_cuda.dll', 'onnxruntime_providers_shared.dll',
        'cublas64_13.dll', 'cublasLt64_13.dll', 'cudart64_13.dll', 'cudnn64_9.dll',
        'cudnn_adv64_9.dll', 'cudnn_cnn64_9.dll', 'cudnn_engines_precompiled64_9.dll',
        'cudnn_engines_runtime_compiled64_9.dll', 'cudnn_engines_tensor_ir64_9.dll',
        'cudnn_ext64_9.dll', 'cudnn_graph64_9.dll', 'cudnn_heuristic64_9.dll', 'cudnn_ops64_9.dll',
        'cufft64_12.dll', 'cufftw64_12.dll', 'curand64_10.dll', 'nvblas64_13.dll',
        'nvJitLink_130_0.dll', 'nvrtc64_130_0.dll', 'nvrtc-builtins64_134.dll') }
}
$models = if ($ModelDirectory) { (Resolve-Path -LiteralPath $ModelDirectory).Path } else { $null }
$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$selected = @()
$binaryNames = @('moxzk-native-app.exe', 'libmoxzk_qt_text.dll', 'libc++.dll', 'libunwind.dll',
    'Qt6Core.dll', 'Qt6Gui.dll', 'Qt6Widgets.dll', 'onnxruntime.dll', 'moxzk-openblas.dll',
    'platforms/qwindows.dll', 'imageformats/qjpeg.dll', 'imageformats/qwebp.dll') + @($providerNames)
foreach ($entry in $plan.files) {
    $relative = [string]$entry.relative_path
    $root = if ($entry.role -eq 'model') { $models } else { $source }
    if (-not $root) { throw "ModelDirectory required for $relative" }
    $path = Safe-Path $root $relative
    $target = if ($entry.role -eq 'model') { "models/$relative" } else { "app/$relative" }
    if (-not $seen.Add($target)) { throw "Case-insensitive destination collision: $target" }
    if ($relative -match '(?i)python|pyside|oneocr|\.dll\.a$|(^|/)provenance\.json$|(^|/)imports[^/]*\.txt$|spike' -and
        $relative -cne 'moxzk-oneocr-worker.exe') {
        throw "Forbidden development/Python/restricted payload: $relative"
    }
    switch ($entry.role) {
        'app' { if ($relative -cne 'moxzk-native-app.exe') { throw 'Only the native application may be executable.' } }
        'worker' { if ($relative -cne 'moxzk-oneocr-worker.exe') { throw 'Only the owned native OneOCR worker is permitted.' } }
        'bridge' { if ($relative -cne 'libmoxzk_qt_text.dll') { throw 'Unexpected bridge.' } }
        { $_ -in 'runtime', 'qt-plugin' } { if ($relative -notin $binaryNames -or $relative -in 'moxzk-native-app.exe', 'libmoxzk_qt_text.dll') { throw "Unapproved native runtime path: $relative" } }
        'config' { if ($relative -cne 'qt.conf') { throw 'Only qt.conf is a runtime config.' } }
        'notice' { if ($relative -match '(?i)\.(exe|dll|ps1|bat|cmd|py|pyd|lib|a)$') { throw 'Executable notice forbidden.' } }
        'model' { if ($relative -notmatch '^(detection|ocr|inpainting)/' -or $relative -match '(?i)\.(exe|dll|ps1|bat|cmd|py|pyd|lib|a)$') { throw 'Unexpected model path/type.' } }
        default { throw "Unknown payload role: $($entry.role)" }
    }
    $proof = File-Proof $path $relative $entry.role
    if ($proof.size -ne $entry.size -or $entry.sha256 -notmatch '^[a-fA-F0-9]{64}$' -or $proof.sha256 -ne $entry.sha256) {
        throw "Stale size/hash: $relative"
    }
    $selected += [pscustomobject]@{ source = $path; target = $target; proof = $proof; component = $entry.component }
}
foreach ($required in @('moxzk-native-app.exe', 'libmoxzk_qt_text.dll', 'Qt6Core.dll', 'Qt6Gui.dll', 'Qt6Widgets.dll', 'platforms/qwindows.dll', 'imageformats/qjpeg.dll', 'imageformats/qwebp.dll', 'onnxruntime.dll', 'moxzk-openblas.dll', 'libc++.dll', 'libunwind.dll', 'qt.conf')) {
    if (-not $seen.Contains("app/$required")) { throw "Required runtime missing: $required" }
}
foreach ($required in $providerNames) {
    if (-not $seen.Contains("app/$required")) { throw "Required $flavor runtime missing: $required" }
}
foreach ($notice in $plan.notices) {
    if (-not ($selected | Where-Object { $_.proof.role -eq 'notice' -and $_.proof.relative_path -ceq $notice.relative_path })) {
        throw "Notice missing from checked payload: $($notice.relative_path)"
    }
    if ([string]::IsNullOrWhiteSpace($notice.artifact_identity) -and [string]::IsNullOrWhiteSpace($notice.source_url)) {
        throw "Notice needs a source URL or artifact identity: $($notice.relative_path)"
    }
    if ($Mode -eq 'Release' -and $notice.component -match '(?i)qt' -and [string]::IsNullOrWhiteSpace($notice.qt_replacement_instructions)) {
        throw 'Release Qt notice needs corresponding source and replacement instructions.'
    }
}
foreach ($entry in $selected | Where-Object { $_.proof.role -ne 'notice' -and $_.proof.role -ne 'config' }) {
    $proofs = @($plan.notices | Where-Object { $_.component -ceq $entry.component })
    if (-not $entry.component -or $proofs.Count -eq 0) { throw "Missing component notice: $($entry.target)" }
    if ($Mode -eq 'Release' -and -not ($proofs | Where-Object { $_.redistribution_approved -eq $true -and -not [string]::IsNullOrWhiteSpace($_.source_offer) })) {
        throw "Release redistribution/source proof missing: $($entry.component)"
    }
    if ($Mode -eq 'Release' -and $entry.proof.relative_path -match '(?i)(^Qt6|^platforms/|^imageformats/)' -and
        -not ($proofs | Where-Object { -not [string]::IsNullOrWhiteSpace($_.qt_replacement_instructions) })) {
        throw 'Release Qt binaries need corresponding source and replacement instructions.'
    }
}
foreach ($required in $plan.required_models) {
    $null = Safe-Path $source ([string]$required)
    if (-not $seen.Contains("models/$required") -and ($Mode -eq 'Release' -or -not $plan.external_models)) { throw "Required model missing: $required" }
}
if ($Mode -eq 'Release' -and @($plan.required_models).Count -eq 0) { throw 'Release requires an explicit nonempty model inventory.' }
$vc = $null
if ($VcRedistPath) {
    $vc = File-Proof (Resolve-Path -LiteralPath $VcRedistPath).Path 'prerequisites/vc_redist.x64.exe' 'prerequisite'
    if ($vc.sha256 -ne $plan.vc_runtime.sha256 -or $vc.size -ne $plan.vc_runtime.size) { throw 'Stale VC redistributable hash/size.' }
    $signature = Get-AuthenticodeSignature -LiteralPath $VcRedistPath
    if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { throw 'VC redistributable must carry a valid Microsoft signature.' }
}
if ($Mode -eq 'Release' -and $plan.vc_runtime.required -and (-not $vc -or $plan.vc_runtime.redistribution_approved -ne $true)) {
    throw 'Release requires an explicitly approved, pinned VC redistributable.'
}

$imports = @()
foreach ($entry in $selected | Where-Object { $_.proof.role -in 'app', 'worker', 'bridge', 'runtime', 'qt-plugin' }) {
    $output = & $reader '--coff-imports' $entry.source 2>&1
    if ($LASTEXITCODE -ne 0) { throw "PE inspection failed: $($entry.target)" }
    $names = @($output | ForEach-Object { if ($_ -match '^\s*Name:\s*(\S+\.dll)\s*$') { $Matches[1] } } | Sort-Object -Unique)
    if ($names.Count -eq 0) { throw "No PE imports reported: $($entry.target)" }
    foreach ($name in $names) {
        if ($name -match '(?i)python|pyside|oneocr') { throw "Forbidden native import: $name" }
        $bundled = $selected | Where-Object { [IO.Path]::GetFileName($_.target) -ieq $name }
        $systemDll = Join-Path ([Environment]::SystemDirectory) $name
        if (-not $bundled -and $name -notmatch '^(?i)(api-ms-win-|ext-ms-)' -and -not (Test-Path -LiteralPath $systemDll)) {
            throw "Unresolved direct PE import: $name"
        }
        if (-not $bundled -and $name -match '^(?i)(msvcp|vcruntime|concrt)\d' -and -not $plan.vc_runtime.required) {
            throw "VC import requires vc_runtime.required: $name"
        }
    }
    $imports += [ordered]@{ relative_path = $entry.target; imports = $names }
}

$null = New-Item -ItemType Directory -Path $destination
foreach ($entry in $selected) {
    $target = Safe-Path $destination $entry.target
    $null = New-Item -ItemType Directory -Path (Split-Path $target) -Force
    Copy-Item -LiteralPath $entry.source -Destination $target
    $copied = File-Proof $target $entry.target $entry.proof.role
    if ($copied.sha256 -ne $entry.proof.sha256) { throw "Input changed while copying: $($entry.target)" }
}
if ($vc) {
    $null = New-Item -ItemType Directory -Path (Join-Path $destination 'prerequisites')
    Copy-Item -LiteralPath $VcRedistPath -Destination (Join-Path $destination $vc.relative_path)
    if ((Get-FileHash -LiteralPath (Join-Path $destination $vc.relative_path)).Hash -ne $vc.sha256) { throw 'VC artifact changed while copying.' }
}
$payload = @($selected | ForEach-Object { File-Proof (Join-Path $destination $_.target) $_.target $_.proof.role })
if ($vc) { $payload += $vc }
$manifest = [ordered]@{
    schema_version = 1; mode = $Mode; runtime_flavor = $flavor; release_accepted = $false; version = $Version
    source_stage = [ordered]@{ path = $source; app_sha256 = ($selected | Where-Object { $_.proof.role -eq 'app' }).proof.sha256; bridge_sha256 = ($selected | Where-Object { $_.proof.role -eq 'bridge' }).proof.sha256 }
    input_manifest_sha256 = (Get-FileHash -LiteralPath $InputManifest).Hash.ToLowerInvariant()
    pe_inspector = [ordered]@{ path = $reader; sha256 = (Get-FileHash -LiteralPath $reader).Hash.ToLowerInvariant() }
    files = $payload; direct_pe_imports = $imports; notices = @($plan.notices | ForEach-Object {
        $currentNotice = $_
        [ordered]@{ component = $_.component; relative_path = $_.relative_path; sha256 = ($selected | Where-Object { $_.proof.relative_path -ceq $currentNotice.relative_path }).proof.sha256; redistribution_approved = $_.redistribution_approved; source_offer = $_.source_offer; artifact_identity = $_.artifact_identity; source_url = $_.source_url; qt_replacement_instructions = $_.qt_replacement_instructions }
    })
    required_models = @($plan.required_models); external_models = $plan.external_models; vc_runtime = $plan.vc_runtime
    remaining_gates = @('Clean Windows 10 and 11 install/process/DLL audit', 'Selected runtime provider session/kernel evidence and device matrix', 'Owner whole-chapter acceptance', 'Legal approval independent of this manifest')
}
$manifest | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $destination 'stage-manifest.json') -Encoding UTF8
if ($Iscc) {
    & $Iscc "/DStageRoot=$destination" "/DAppVersion=$Version" "/DBuildMode=$Mode" (Join-Path $PSScriptRoot 'MoxzkNative.iss')
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup compilation failed.' }
}
$inventory = @(Get-ChildItem -LiteralPath $destination -File -Recurse | ForEach-Object {
    $relative = $_.FullName.Substring($destination.TrimEnd('\').Length + 1).Replace('\', '/')
    File-Proof $_.FullName $relative 'package-file'
})
[ordered]@{ schema_version = 1; excludes = @('package-inventory.json'); files = $inventory } | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $destination 'package-inventory.json') -Encoding UTF8
Write-Output "Native $Mode staged at $destination. Release acceptance remains open."

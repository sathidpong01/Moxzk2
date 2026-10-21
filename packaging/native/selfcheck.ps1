param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = [IO.Path]::GetFullPath($OutputDirectory)
$buildRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../build'))
if (-not $root.StartsWith($buildRoot.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $root)) {
    throw 'Selfcheck output must be a new directory under repository build/.'
}
$null = New-Item -ItemType Directory -Path $root
$source = Join-Path $root 'source'
$null = New-Item -ItemType Directory -Path $source
$files = @()
foreach ($path in @('moxzk-native-app.exe', 'libmoxzk_qt_text.dll', 'Qt6Core.dll', 'Qt6Gui.dll', 'Qt6Widgets.dll', 'platforms/qwindows.dll', 'imageformats/qjpeg.dll', 'imageformats/qwebp.dll', 'onnxruntime.dll', 'moxzk-openblas.dll', 'libc++.dll', 'libunwind.dll', 'qt.conf', 'notice.txt', 'moxzk-oneocr-worker.exe')) {
    $full = Join-Path $source $path
    $null = New-Item -ItemType Directory -Path (Split-Path $full) -Force
    Set-Content -LiteralPath $full -Value "selfcheck fixture $path" -Encoding UTF8
    $role = switch ($path) {
        'moxzk-native-app.exe' { 'app' }
        'moxzk-oneocr-worker.exe' { 'worker' }
        'libmoxzk_qt_text.dll' { 'bridge' }
        'qt.conf' { 'config' }
        'notice.txt' { 'notice' }
        default { 'runtime' }
    }
    $files += [ordered]@{ relative_path = $path; size = (Get-Item -LiteralPath $full).Length; sha256 = (Get-FileHash -LiteralPath $full).Hash; role = $role; component = 'fixture' }
}
$reader = Join-Path $root 'fixture-readobj.ps1'
Set-Content -LiteralPath $reader -Value "'  Name: KERNEL32.dll'; `$global:LASTEXITCODE = 0" -Encoding UTF8
$plan = [ordered]@{
    schema_version = 1; files = $files
    notices = @([ordered]@{ component = 'fixture'; relative_path = 'notice.txt'; redistribution_approved = $false; source_offer = ''; artifact_identity = 'Synthetic test fixture, not a distributable runtime'; source_url = ''; qt_replacement_instructions = '' })
    required_models = @('detection/required.onnx'); external_models = $true
    vc_runtime = [ordered]@{ required = $true; redistribution_approved = $false; sha256 = ''; size = 0 }
}
$inputPath = Join-Path $root 'input.json'
$modelSource = ''
function Write-Plan { $plan | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath $inputPath -Encoding UTF8 }
function Reject([string]$Name, [string]$Expected, [string]$Mode = 'Candidate') {
    Write-Plan
    $rejected = $false
    try {
        & (Join-Path $PSScriptRoot 'build.ps1') -SourceStage $source -InputManifest $inputPath -OutputDirectory (Join-Path $root $Name) -ReadObj $reader -Mode $Mode -ModelDirectory $modelSource | Out-Null
    } catch {
        if ($_.Exception.Message -notmatch $Expected) { throw "Wrong rejection for $Name`: $($_.Exception.Message)" }
        $rejected = $true
    }
    if (-not $rejected) { throw "Expected rejection: $Name" }
    Write-Output "PASS $Name"
}
Write-Plan
$candidate = Join-Path $root 'candidate'
& (Join-Path $PSScriptRoot 'build.ps1') -SourceStage $source -InputManifest $inputPath -OutputDirectory $candidate -ReadObj $reader
$inventory = Get-Content -LiteralPath (Join-Path $candidate 'package-inventory.json') -Raw | ConvertFrom-Json
$actual = @(Get-ChildItem -LiteralPath $candidate -Recurse -File | Where-Object Name -ne 'package-inventory.json')
if (@($inventory.files).Count -ne $actual.Count) { throw 'Inventory does not cover every package file.' }
foreach ($entry in $inventory.files) {
    if ((Get-FileHash -LiteralPath (Join-Path $candidate $entry.relative_path)).Hash -ne $entry.sha256) { throw 'Inventory hash mismatch.' }
}
$manifest = Get-Content -LiteralPath (Join-Path $candidate 'stage-manifest.json') -Raw | ConvertFrom-Json
$notice = $files | Where-Object relative_path -eq 'notice.txt'
if ($manifest.release_accepted -or $manifest.mode -ne 'Candidate' -or $manifest.runtime_flavor -cne 'Cpu' -or $manifest.notices[0].sha256 -ne $notice.sha256) { throw 'Candidate/proof status invalid.' }
if (-not ($manifest.direct_pe_imports | Where-Object relative_path -eq 'app/moxzk-oneocr-worker.exe')) { throw 'Owned worker omitted from PE audit.' }
Write-Output 'PASS candidate inventory and notice hash'
Reject 'candidate' 'OutputDirectory must be new'
$files[0].sha256 = '0' * 64
Reject 'stale-hash' 'Stale size/hash'
$files[0].sha256 = (Get-FileHash -LiteralPath (Join-Path $source 'moxzk-native-app.exe')).Hash
$plan.files = $files + @([ordered]@{ relative_path = 'MOXZK-NATIVE-APP.EXE'; size = $files[0].size; sha256 = $files[0].sha256; role = 'app'; component = 'fixture' })
Reject 'collision' 'destination collision'
$plan.files = $files
$original = $files[0].relative_path
$files[0].relative_path = '../escape.exe'
Reject 'traversal' 'Unsafe relative path'
$files[0].relative_path = 'python311.dll'
Reject 'python-payload' 'Forbidden development/Python'
$files[0].relative_path = 'oneocr.dll'
Reject 'microsoft-oneocr-payload' 'Forbidden development/Python'
$files[0].relative_path = $original
$worker = $files | Where-Object relative_path -eq 'moxzk-oneocr-worker.exe'
$worker.relative_path = 'unexpected-worker.exe'
Reject 'unowned-worker' 'Only the owned native OneOCR worker'
$worker.relative_path = 'moxzk-oneocr-worker.exe'
$plan.external_models = $false
Reject 'missing-model' 'Required model missing'
$plan.external_models = $true
$notices = $plan.notices
$plan.notices = @()
Reject 'missing-notice' 'Missing component notice'
$plan.notices = @([ordered]@{ component = 'fixture'; relative_path = 'absent.txt'; redistribution_approved = $false; source_offer = ''; artifact_identity = 'fixture'; source_url = ''; qt_replacement_instructions = '' })
Reject 'missing-notice-file' 'Notice missing'
$plan.notices = $notices
Reject 'release-legal-proof' 'redistribution/source proof' 'Release'
$plan.notices[0].redistribution_approved = $true
$plan.notices[0].source_offer = 'Synthetic source offer for guard test only'
$plan.notices[0].qt_replacement_instructions = 'Synthetic replacement instructions for guard test only'
Reject 'release-missing-model' 'Required model missing' 'Release'
$plan.required_models = @()
Reject 'release-empty-model-list' 'explicit nonempty model inventory' 'Release'
$plan.required_models = @('detection/required.onnx')
$modelSource = Join-Path $root 'model-source'
$null = New-Item -ItemType Directory -Path (Join-Path $modelSource 'detection')
$modelFile = Join-Path $modelSource 'detection/required.onnx'
Set-Content -LiteralPath $modelFile -Value 'Synthetic model fixture' -Encoding UTF8
$plan.files = $files + @([ordered]@{ relative_path = 'detection/required.onnx'; size = (Get-Item -LiteralPath $modelFile).Length; sha256 = (Get-FileHash -LiteralPath $modelFile).Hash; role = 'model'; component = 'fixture' })
Reject 'release-missing-vc' 'approved, pinned VC redistributable' 'Release'
Set-Content -LiteralPath $reader -Value "'  Name: python311.dll'; `$global:LASTEXITCODE = 0" -Encoding UTF8
Reject 'python-import' 'Forbidden native import'
Set-Content -LiteralPath $reader -Value "'  Name: not-a-windows-runtime-moxzk-fixture.dll'; `$global:LASTEXITCODE = 0" -Encoding UTF8
Reject 'unresolved-import' 'Unresolved direct PE import'
Set-Content -LiteralPath $reader -Value "if (`$args[1] -like '*moxzk-oneocr-worker.exe') { '  Name: python311.dll' } else { '  Name: KERNEL32.dll' }; `$global:LASTEXITCODE = 0" -Encoding UTF8
Reject 'worker-python-import' 'Forbidden native import'
Set-Content -LiteralPath $reader -Value "'  Name: KERNEL32.dll'; `$global:LASTEXITCODE = 0" -Encoding UTF8
$plan.files = $files
function Runtime-Fixtures([string[]]$Names) {
    foreach ($name in $Names) {
        $path = Join-Path $source $name
        Set-Content -LiteralPath $path -Value "selfcheck fixture $name" -Encoding UTF8
        [ordered]@{ relative_path = $name; size = (Get-Item -LiteralPath $path).Length; sha256 = (Get-FileHash -LiteralPath $path).Hash; role = 'runtime'; component = 'fixture' }
    }
}
function Accept-Flavor([string]$Flavor) {
    $plan.runtime_flavor = $Flavor
    Write-Plan
    $output = Join-Path $root "candidate-$Flavor"
    & (Join-Path $PSScriptRoot 'build.ps1') -SourceStage $source -InputManifest $inputPath -OutputDirectory $output -ReadObj $reader | Out-Null
    $staged = Get-Content -LiteralPath (Join-Path $output 'stage-manifest.json') -Raw | ConvertFrom-Json
    if ($staged.runtime_flavor -cne $Flavor -or $staged.release_accepted -or
        @($staged.files).Count -ne @($plan.files).Count -or
        @($staged.remaining_gates | Where-Object { $_ -match 'session/kernel evidence' }).Count -ne 1) { throw "Invalid $Flavor manifest." }
    Write-Output "PASS candidate-$Flavor inventory and unaccepted provider status"
}
$plan.runtime_flavor = 'Cpu'
Accept-Flavor 'Cpu'
$plan.runtime_flavor = 'cuda'
Reject 'invalid-flavor' 'runtime_flavor must be'
$dml = @(Runtime-Fixtures @('DirectML.dll', 'onnxruntime_providers_shared.dll'))
$cuda = @(Runtime-Fixtures @('onnxruntime_providers_cuda.dll', 'onnxruntime_providers_shared.dll',
    'cublas64_13.dll', 'cublasLt64_13.dll', 'cudart64_13.dll', 'cudnn64_9.dll',
    'cudnn_adv64_9.dll', 'cudnn_cnn64_9.dll', 'cudnn_engines_precompiled64_9.dll',
    'cudnn_engines_runtime_compiled64_9.dll', 'cudnn_engines_tensor_ir64_9.dll',
    'cudnn_ext64_9.dll', 'cudnn_graph64_9.dll', 'cudnn_heuristic64_9.dll', 'cudnn_ops64_9.dll',
    'cufft64_12.dll', 'cufftw64_12.dll', 'curand64_10.dll', 'nvblas64_13.dll',
    'nvJitLink_130_0.dll', 'nvrtc64_130_0.dll', 'nvrtc-builtins64_134.dll'))
$plan.files = $files + $dml
Accept-Flavor 'DirectMl'
$plan.files = $files + @($dml | Where-Object relative_path -ne 'DirectML.dll')
Reject 'missing-dml-provider' 'Required DirectMl runtime missing: DirectML.dll'
$plan.files = $files + @($dml | Where-Object relative_path -ne 'onnxruntime_providers_shared.dll')
Reject 'missing-shared-provider' 'Required DirectMl runtime missing: onnxruntime_providers_shared.dll'
$plan.files = $files + $cuda
Accept-Flavor 'Cuda'
$plan.files = $files + @($cuda | Where-Object relative_path -ne 'onnxruntime_providers_cuda.dll')
Reject 'missing-cuda-provider' 'Required Cuda runtime missing: onnxruntime_providers_cuda.dll'
$plan.files = $files + @($cuda | Where-Object relative_path -ne 'nvrtc-builtins64_134.dll')
Reject 'missing-dynamic-cuda-runtime' 'Required Cuda runtime missing: nvrtc-builtins64_134.dll'
$plan.files = $files + $cuda + @($dml | Where-Object relative_path -eq 'DirectML.dll')
Reject 'cuda-with-dml' 'Unapproved native runtime path: DirectML.dll'
$plan.runtime_flavor = 'DirectMl'
$plan.files = $files + $dml + @($cuda | Where-Object relative_path -eq 'onnxruntime_providers_cuda.dll')
Reject 'dml-with-cuda' 'Unapproved native runtime path: onnxruntime_providers_cuda.dll'
$plan.runtime_flavor = 'Cpu'
$plan.files = $files + $dml
Reject 'cpu-with-provider' 'Unapproved native runtime path: DirectML.dll'
$plan.runtime_flavor = 'Cuda'
$plan.files = $files + $cuda
$cuda[0].sha256 = '0' * 64
Reject 'stale-provider-hash' 'Stale size/hash: onnxruntime_providers_cuda.dll'
$cuda[0].sha256 = (Get-FileHash -LiteralPath (Join-Path $source 'onnxruntime_providers_cuda.dll')).Hash
$plan.files = $files + $cuda + @(Runtime-Fixtures @('unknown-gpu-runtime.dll'))
Reject 'unowned-gpu-dll' 'Unapproved native runtime path: unknown-gpu-runtime.dll'
Write-Output 'PASS all staging guard selfchecks. Synthetic PE reader is not runtime verification.'

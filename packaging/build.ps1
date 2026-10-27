$ErrorActionPreference = "Stop"
$projectRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$python = Join-Path $projectRoot ".venv\Scripts\python.exe"
$spec = Join-Path $PSScriptRoot "moxzk.spec"
$inno = (Get-Command ISCC.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source)
if (-not $inno) {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
    )
    $inno = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}

if (-not (Test-Path -LiteralPath $python)) {
    throw "Project Python environment not found: $python"
}
if (-not (Test-Path -LiteralPath $inno)) {
    throw "Inno Setup 6 was not found. Install JRSoftware.InnoSetup with winget first."
}

Push-Location $projectRoot
try {
    $Version = & $python -c "from pathlib import Path; from app.version import VERSION, revision_build; print(f'{VERSION}+build.{revision_build(Path.cwd()):04d}')"
    if ($LASTEXITCODE -ne 0) { throw "Could not determine Moxzk version." }
    $NumericVersion = & $python -c "from pathlib import Path; from app.version import VERSION, revision_build; print(f'{VERSION}.{revision_build(Path.cwd())}')"
    if ($LASTEXITCODE -ne 0) { throw "Could not determine numeric Windows version." }
    & $python -m PyInstaller --clean --noconfirm --distpath dist --workpath build $spec
    if ($LASTEXITCODE -ne 0) { throw "PyInstaller failed." }

    $bundle = Join-Path $projectRoot "dist\Moxzk\Moxzk.exe"
    if (-not (Test-Path -LiteralPath $bundle)) { throw "Bundled Moxzk.exe was not created." }

    & (Join-Path $PSScriptRoot "smoke_bundle.ps1") -Executable $bundle

    & $inno "/DAppVersion=$Version" "/DAppNumericVersion=$NumericVersion" (Join-Path $PSScriptRoot "Moxzk.iss")
    if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed." }

    $installer = Join-Path $projectRoot "release\Moxzk-Setup-$Version.exe"
    if (-not (Test-Path -LiteralPath $installer)) { throw "Installer was not created." }
    Get-Item -LiteralPath $installer | Select-Object FullName, Length, LastWriteTime
}
finally {
    Pop-Location
}

#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$EnvFile = (Join-Path (Split-Path $PSScriptRoot -Parent) '.env'),
    [switch]$Check
)

$ErrorActionPreference = 'Stop'
$repository = Split-Path $PSScriptRoot -Parent
if (-not (Test-Path -LiteralPath $EnvFile -PathType Leaf)) {
    throw 'Create .env from .env.example and fill GOOGLE_API_KEY.'
}
if ((Get-Item -LiteralPath $EnvFile).Length -gt 8192) { throw 'Local key file exceeds 8 KB.' }

# A deliberately small dotenv format: comments, blank lines and one literal key.
# Never dot-source, Invoke-Expression, expand variables, or echo file contents.
$key = $null
$lineNumber = 0
foreach ($line in [IO.File]::ReadAllLines((Resolve-Path -LiteralPath $EnvFile).Path)) {
    $lineNumber++
    $entry = $line.Trim()
    if (-not $entry -or $entry.StartsWith('#')) { continue }
    if ($entry -notmatch '^GOOGLE_API_KEY\s*=\s*(.*)$' -or $null -ne $key) {
        throw "Expected one GOOGLE_API_KEY assignment; check line $lineNumber."
    }
    $key = $Matches[1].Trim()
    if ($key.StartsWith('"') -or $key.EndsWith('"') -or $key.StartsWith("'") -or $key.EndsWith("'")) {
        if ($key.Length -lt 2 -or -not (($key.StartsWith('"') -and $key.EndsWith('"')) -or
            ($key.StartsWith("'") -and $key.EndsWith("'")))) { throw "Unmatched quotes in local key file at line $lineNumber." }
        $key = $key.Substring(1, $key.Length - 2)
    }
}
if ([string]::IsNullOrWhiteSpace($key)) { throw 'Fill GOOGLE_API_KEY in your local .env file.' }
if ($key.Length -gt 1024 -or $key -match '[^\x21-\x7E]') { throw 'Local API key format is invalid.' }
if ($Check) { Write-Output 'Local key file is ready. No network request was made.'; return }

$variable = 'MOXZK_DEV_GOOGLE_API_KEY'
$previousKey = [Environment]::GetEnvironmentVariable($variable, 'Process')
$dotnet = Join-Path $env:USERPROFILE '.dotnet/dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet -ErrorAction Stop).Source }
# Build before exporting the key so build servers never inherit this file's secret.
& $dotnet build (Join-Path $repository 'src/Moxzk.Desktop') -c Release
if ($LASTEXITCODE -ne 0) { throw "Development build failed with code $LASTEXITCODE." }
try {
    [Environment]::SetEnvironmentVariable($variable, $key, 'Process')
    & $dotnet (Join-Path $repository 'src/Moxzk.Desktop/bin/Release/net10.0/Moxzk.Desktop.dll')
    if ($LASTEXITCODE -ne 0) { throw "Development app exited with code $LASTEXITCODE." }
} finally {
    [Environment]::SetEnvironmentVariable($variable, $previousKey, 'Process')
    $key = $null
}

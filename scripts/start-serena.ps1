#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $root
$localSdk = Join-Path $HOME '.dotnet'
if (Test-Path -LiteralPath (Join-Path $localSdk 'dotnet.exe')) {
    $env:DOTNET_ROOT = $localSdk
    $env:PATH = "$localSdk;$env:PATH"
}
$env:PYTHONUTF8 = '1'
& serena start-mcp-server --context codex --agent-interface tools --project $root --enable-web-dashboard false --open-web-dashboard false
exit $LASTEXITCODE

[CmdletBinding()]
param(
    [switch]$Rebuild,
    [switch]$SkipHooks,
    [switch]$KeepSnapshots,
    [switch]$InstallTool,
    [switch]$ConfigureMcp,
    [switch]$PrintMcpConfig,
    [switch]$SkipBenchmark
)

$ErrorActionPreference = 'Stop'
$repository = (Resolve-Path -LiteralPath (Split-Path $PSScriptRoot -Parent)).Path
$graphOutDir = Join-Path $repository 'graphify-out'
$graphJsonPath = Join-Path $graphOutDir 'graph.json'

function Resolve-GraphifyPython {
    $candidates = @()
    if ($env:APPDATA) {
        $candidates += (Join-Path $env:APPDATA 'uv\tools\graphifyy\Scripts\python.exe')
    }
    if ($env:USERPROFILE) {
        $candidates += (Join-Path $env:USERPROFILE '.local\share\uv\tools\graphifyy\Scripts\python.exe')
    }
    $graphifyCmd = Get-Command graphify -ErrorAction SilentlyContinue
    if ($graphifyCmd -and $graphifyCmd.Source) {
        $binDir = Split-Path $graphifyCmd.Source -Parent
        $candidates += (Join-Path $binDir 'python.exe')
        $candidates += (Join-Path (Split-Path $binDir -Parent) 'Scripts\python.exe')
    }
    $pythonCmd = Get-Command python -ErrorAction SilentlyContinue
    if ($pythonCmd -and $pythonCmd.Source) {
        $candidates += $pythonCmd.Source
    }

    foreach ($candidate in ($candidates | Select-Object -Unique)) {
        if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) { continue }
        & $candidate -c "import graphify" 2>$null
        if ($LASTEXITCODE -eq 0) {
            return (Resolve-Path -LiteralPath $candidate).Path
        }
    }
    return $null
}

function Update-CodexMcpConfig {
    param(
        [Parameter(Mandatory = $true)][string]$PythonPath,
        [Parameter(Mandatory = $true)][string]$GraphPath
    )

    $codexDir = Join-Path $env:USERPROFILE '.codex'
    $codexConfig = Join-Path $codexDir 'config.toml'
    if (-not (Test-Path -LiteralPath $codexDir -PathType Container)) {
        New-Item -ItemType Directory -Path $codexDir -Force | Out-Null
    }

    $escapedPy = $PythonPath.Replace('\', '\\')
    $escapedGraph = $GraphPath.Replace('\', '\\')
    $section = @(
        '[mcp_servers.graphify]'
        "command = `"$escapedPy`""
        "args = [`"-m`", `"graphify.serve`", `"$escapedGraph`"]"
    ) -join [Environment]::NewLine

    if (Test-Path -LiteralPath $codexConfig -PathType Leaf) {
        $raw = [IO.File]::ReadAllText($codexConfig, [Text.UTF8Encoding]::new($false))
        Copy-Item -LiteralPath $codexConfig -Destination "$codexConfig.bak" -Force
        $pattern = '(?ms)^\[mcp_servers\.graphify\]\r?\n.*?(?=^\[|\z)'
        if ([regex]::IsMatch($raw, $pattern)) {
            $updated = [regex]::Replace($raw, $pattern, "$section$([Environment]::NewLine)$([Environment]::NewLine)")
        } else {
            $trimmed = $raw.TrimEnd()
            $updated = if ($trimmed) { "$trimmed$([Environment]::NewLine)$([Environment]::NewLine)$section$([Environment]::NewLine)" } else { "$section$([Environment]::NewLine)" }
        }
        [IO.File]::WriteAllText($codexConfig, $updated, [Text.UTF8Encoding]::new($false))
    } else {
        [IO.File]::WriteAllText($codexConfig, "$section$([Environment]::NewLine)", [Text.UTF8Encoding]::new($false))
    }

    Write-Output "Updated Codex MCP config: $codexConfig"
}

function Update-AntigravityMcpConfig {
    param(
        [Parameter(Mandatory = $true)][string]$PythonPath,
        [Parameter(Mandatory = $true)][string]$GraphPath
    )

    $agDir = Join-Path $env:USERPROFILE '.gemini\antigravity'
    $agConfig = Join-Path $agDir 'mcp_config.json'
    if (-not (Test-Path -LiteralPath $agDir -PathType Container)) {
        New-Item -ItemType Directory -Path $agDir -Force | Out-Null
    }

    $data = [ordered]@{ mcpServers = [ordered]@{} }
    if (Test-Path -LiteralPath $agConfig -PathType Leaf) {
        Copy-Item -LiteralPath $agConfig -Destination "$agConfig.bak" -Force
        $parsed = Get-Content -LiteralPath $agConfig -Raw -Encoding UTF8 | ConvertFrom-Json
        if ($null -ne $parsed) {
            $data = [ordered]@{}
            foreach ($prop in $parsed.PSObject.Properties) {
                $data[$prop.Name] = $prop.Value
            }
            if (-not $data.Contains('mcpServers') -or $null -eq $data['mcpServers']) {
                $data['mcpServers'] = [ordered]@{}
            } else {
                $servers = [ordered]@{}
                foreach ($sp in $data['mcpServers'].PSObject.Properties) {
                    $servers[$sp.Name] = $sp.Value
                }
                $data['mcpServers'] = $servers
            }
        }
    }

    $data['mcpServers']['graphify'] = [ordered]@{
        command = $PythonPath
        args = @('-m', 'graphify.serve', $GraphPath)
    }

    $json = $data | ConvertTo-Json -Depth 10
    [IO.File]::WriteAllText($agConfig, "$json$([Environment]::NewLine)", [Text.UTF8Encoding]::new($false))
    Write-Output "Updated Antigravity MCP config: $agConfig"
}

Push-Location -LiteralPath $repository
try {
    $graphifyCmd = Get-Command graphify -ErrorAction SilentlyContinue
    if (-not $graphifyCmd) {
        if ($InstallTool) {
            $uvCmd = Get-Command uv -ErrorAction SilentlyContinue
            if (-not $uvCmd) {
                throw 'graphify is not installed and uv was not found in PATH. Install uv or run: pip install graphifyy'
            }
            Write-Output 'Installing graphifyy via uv tool...'
            & uv tool install --upgrade graphifyy
            if ($LASTEXITCODE -ne 0) { throw "uv tool install graphifyy failed with code $LASTEXITCODE." }
            $graphifyCmd = Get-Command graphify -ErrorAction SilentlyContinue
        } else {
            throw 'graphify CLI not found in PATH. Run: uv tool install graphifyy (or re-run this script with -InstallTool).'
        }
    }

    if ($Rebuild -or -not (Test-Path -LiteralPath $graphJsonPath -PathType Leaf)) {
        Write-Output 'Building clean code graph (AST only, using .graphifyignore)...'
        & graphify extract . --code-only --force --max-workers 2
        if ($LASTEXITCODE -ne 0) { throw "graphify extract failed with code $LASTEXITCODE." }
        Write-Output 'Refreshing GRAPH_REPORT.md without HTML viz...'
        & graphify cluster-only . --no-viz --no-label
        if ($LASTEXITCODE -ne 0) { throw "graphify cluster-only failed with code $LASTEXITCODE." }
    } else {
        Write-Output 'Updating code graph incrementally...'
        & graphify update .
        if ($LASTEXITCODE -ne 0) { throw "graphify update failed with code $LASTEXITCODE." }
    }

    if (-not $KeepSnapshots -and (Test-Path -LiteralPath $graphOutDir -PathType Container)) {
        $oldSnapshots = Get-ChildItem -LiteralPath $graphOutDir -Directory -ErrorAction SilentlyContinue |
            Where-Object { $_.Name -match '^\d{4}-\d{2}-\d{2}$' }
        foreach ($dir in $oldSnapshots) {
            Remove-Item -LiteralPath $dir.FullName -Recurse -Force
        }
        $staleHtml = Join-Path $graphOutDir 'graph.html'
        if (Test-Path -LiteralPath $staleHtml -PathType Leaf) {
            Remove-Item -LiteralPath $staleHtml -Force
        }
    }

    $graphifyPython = Resolve-GraphifyPython
    if ($graphifyPython) {
        if (-not (Test-Path -LiteralPath $graphOutDir -PathType Container)) {
            New-Item -ItemType Directory -Path $graphOutDir -Force | Out-Null
        }
        $pyMarker = Join-Path $graphOutDir '.graphify_python'
        [IO.File]::WriteAllText($pyMarker, $graphifyPython, [Text.UTF8Encoding]::new($false))
        Write-Output "Recorded local graphify Python: $graphifyPython"
    } else {
        Write-Warning 'Could not locate the Python interpreter that imports graphify. MCP config generation will be skipped.'
    }

    if (-not $SkipHooks) {
        $gitAttrWasClean = $false
        & git diff --quiet -- .gitattributes 2>$null
        if ($LASTEXITCODE -eq 0) { $gitAttrWasClean = $true }
        Write-Output 'Installing git hooks (post-commit / post-checkout) for automatic graph refresh...'
        & graphify hook install
        if ($LASTEXITCODE -ne 0) { throw "graphify hook install failed with code $LASTEXITCODE." }
        if ($gitAttrWasClean) {
            & git checkout -- .gitattributes 2>$null
        }
    }

    if ($ConfigureMcp) {
        if (-not $graphifyPython) {
            throw 'Cannot configure MCP because the graphify Python interpreter was not found.'
        }
        Update-AntigravityMcpConfig -PythonPath $graphifyPython -GraphPath $graphJsonPath
        Update-CodexMcpConfig -PythonPath $graphifyPython -GraphPath $graphJsonPath
    } elseif ($PrintMcpConfig -and $graphifyPython) {
        $escapedPy = $graphifyPython.Replace('\', '\\')
        $escapedGraph = $graphJsonPath.Replace('\', '\\')
        Write-Output ''
        Write-Output '--- Antigravity MCP snippet (~/.gemini/antigravity/mcp_config.json) ---'
        Write-Output @"
{
  "mcpServers": {
    "graphify": {
      "command": "$escapedPy",
      "args": ["-m", "graphify.serve", "$escapedGraph"]
    }
  }
}
"@
        Write-Output '--- Codex MCP snippet (~/.codex/config.toml) ---'
        Write-Output @"
[mcp_servers.graphify]
command = "$escapedPy"
args = ["-m", "graphify.serve", "$escapedGraph"]
"@
    }

    if (-not $SkipBenchmark) {
        Write-Output ''
        & graphify benchmark
    }
} finally {
    Pop-Location
}

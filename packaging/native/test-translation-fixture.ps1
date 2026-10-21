param([Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $OutputDirectory) { throw 'OutputDirectory must be new' }
$out = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$server = Join-Path $PSScriptRoot 'translation-fixture.ps1'
$job = Start-Job -ScriptBlock { param($s,$o) & $s -OutputDirectory $o } -ArgumentList $server,$out
try {
    for ($i=0; $i -lt 100 -and -not (Test-Path "$out/fixture-ready.json"); $i++) { Start-Sleep -Milliseconds 100 }
    $port = (Get-Content "$out/fixture-ready.json" -Raw | ConvertFrom-Json).port
    $text = 'synthetic' + "`n" + '[{"block_id":"block-0"},{"block_id":"block-1"}]'
    foreach ($model in @('fixture','fixture-fail')) {
        $body = @{model=$model;messages=@(@{content=@(@{type='text';text=$text})})} | ConvertTo-Json -Depth 8
        $response = Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:$port/v1/chat/completions" -ContentType 'application/json' -Body $body -TimeoutSec 10
        $content = $response.choices[0].message.content
        if ($model -eq 'fixture-fail') {
            if ($content -ne '{broken') { throw 'Failure fixture changed' }
        } else {
            $translations = ($content | ConvertFrom-Json).translations
            if ($translations.Count -ne 2 -or $translations[0].block_id -ne 'block-0' -or $translations[1].block_id -ne 'block-1') { throw 'Response block identities changed' }
            if ($translations[0].text -notmatch '<tag>&' -or $translations[1].text.Length -lt 20) { throw 'Unicode response truncated' }
        }
    }
    if (Test-Path "$out/fixture-errors.txt") { throw (Get-Content "$out/fixture-errors.txt" -Raw) }
    $badBody = @{model='fixture';messages=@(@{content=@(@{text='[]'})})} | ConvertTo-Json -Depth 8
    $rejected = $false
    try { $null = Invoke-RestMethod -Method Post -Uri "http://127.0.0.1:$port/v1/chat/completions" -ContentType 'application/json' -Body $badBody -TimeoutSec 2 }
    catch { $rejected = $true }
    if (-not $rejected -or (Get-Content "$out/fixture-errors.txt" -Raw) -notmatch 'Unexpected synthetic block identities') { throw 'Unexpected request errors were not retained' }
} finally {
    New-Item -ItemType File -Path "$out/fixture-stop" -Force | Out-Null
    $null = Wait-Job $job -Timeout 10
    if ($job.State -ne 'Completed') { Stop-Job $job; throw 'Fixture did not shut down within 10 seconds' }
    Receive-Job $job
    Remove-Job $job
}
@{passed=$true;checks=@('two-block Unicode success','intentional malformed response','unexpected request rejected and logged','bounded graceful shutdown');powershell=$PSVersionTable.PSVersion.ToString()} | ConvertTo-Json | Set-Content "$out/selfcheck.json" -Encoding UTF8
Get-Content "$out/selfcheck.json"

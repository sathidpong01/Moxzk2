param([Parameter(Mandatory=$true)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$listener = New-Object System.Net.Sockets.TcpListener([System.Net.IPAddress]::Loopback, 0)
$requests = New-Object System.Collections.Generic.List[object]
# Exact UTF-8 fixtures from verify_native_editor_translation.py; ASCII source works in PS 5.1.
$translations = @{
    'block-0' = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('4Liq4Lin4Lix4Liq4LiU4Li1IDx0YWc+JiDwn5iAIOC5geC4peC5ieC4p+C5gOC4iOC4reC4geC4seC4meC4meC4sA=='))
    'block-1' = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('4Lie4Lij4Li44LmI4LiH4LiZ4Li14LmJ4LmA4LiI4Lit4LiB4Lix4LiZ4LiZ4LiwIOC4reC4ouC5iOC4suC4peC4t+C4oeC4o+C4reC4lOC5ieC4p+C4og=='))
}
try {
    $listener.Start()
    @{port=$listener.LocalEndpoint.Port} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputDirectory 'fixture-ready.json') -Encoding UTF8
    while (-not (Test-Path -LiteralPath (Join-Path $OutputDirectory 'fixture-stop'))) {
        if (-not $listener.Pending()) { Start-Sleep -Milliseconds 50; continue }
        $client = $listener.AcceptTcpClient()
        try {
            $stream = $client.GetStream()
            $stream.ReadTimeout = 5000
            $header = New-Object System.IO.MemoryStream
            do {
                $next = $stream.ReadByte()
                if ($next -lt 0) { throw 'Peer closed before HTTP headers' }
                $header.WriteByte([byte]$next)
                if ($header.Length -gt 16384) { throw 'Fixture headers too large' }
                $headerText = [Text.Encoding]::ASCII.GetString($header.ToArray())
            } until ($headerText.EndsWith("`r`n`r`n"))
            if ($headerText -notmatch '^POST /v1/chat/completions HTTP/1\.[01]' -or
                $headerText -notmatch '(?im)^Content-Length:\s*(\d+)\s*$') { throw 'Unexpected fixture request' }
            $length = [int]$Matches[1]
            if ($length -le 0 -or $length -gt 65536) { throw 'Fixture body out of bounds' }
            if ($headerText -match '(?im)^Authorization:\s*(.*?)\r?$' -and $Matches[1].Trim() -notin @('', 'Bearer')) { throw 'Fixture received a credential' }
            $bodyBytes = New-Object byte[] $length
            $received = 0
            while ($received -lt $length) {
                $count = $stream.Read($bodyBytes, $received, $length - $received)
                if ($count -eq 0) { throw 'Peer closed before fixture body' }
                $received += $count
            }
            $body = [Text.Encoding]::UTF8.GetString($bodyBytes) | ConvertFrom-Json
            $text = $body.messages[-1].content[0].text
            # Culture-sensitive search treats LF as ignorable on current .NET/Windows.
            $blocks = $text.Substring($text.LastIndexOf("`n", [StringComparison]::Ordinal) + 1) | ConvertFrom-Json
            if (@($blocks).Count -ne 2 -or $blocks[0].block_id -ne 'block-0' -or $blocks[1].block_id -ne 'block-1') { throw 'Unexpected synthetic block identities' }
            $requests.Add(@{model=$body.model;block_ids=@($blocks | ForEach-Object {$_.block_id})})
            $requests | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $OutputDirectory 'fixture-requests.json') -Encoding UTF8
            if ($body.model -eq 'fixture-fail') { $content = '{broken' }
            else {
                if ($requests.Count -gt 1) { Start-Sleep -Milliseconds 350 }
                $content = @{translations=@($blocks | ForEach-Object {@{block_id=$_.block_id;text=$translations[$_.block_id]}})} | ConvertTo-Json -Depth 6 -Compress
            }
            $payload = [Text.Encoding]::UTF8.GetBytes((@{choices=@(@{finish_reason='stop';message=@{content=$content}})} | ConvertTo-Json -Depth 7 -Compress))
            $responseHeader = [Text.Encoding]::ASCII.GetBytes("HTTP/1.1 200 OK`r`nContent-Type: application/json`r`nContent-Length: $($payload.Length)`r`nConnection: close`r`n`r`n")
            try { $stream.Write($responseHeader,0,$responseHeader.Length); $stream.Write($payload,0,$payload.Length) }
            catch [System.IO.IOException] { } # Cancellation deliberately disconnects pending requests.
        } catch {
            $_ | Out-String | Add-Content -LiteralPath (Join-Path $OutputDirectory 'fixture-errors.txt') -Encoding UTF8
        } finally { $client.Dispose() }
    }
} finally { $listener.Stop() }

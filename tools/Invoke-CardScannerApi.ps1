<#
.SYNOPSIS
  Roept de CardScanner-API aan, thuis en onderweg.

.DESCRIPTION
  Thuis (op het LAN) gaat het rechtstreeks naar http://server:5090. Is die niet bereikbaar (bv. op kantoor: de
  server accepteert alleen het lokale netwerk), dan gaat het verzoek via FreedClaude naar de server zelf en wordt
  daar tegen http://localhost:5090 uitgevoerd.

  FreedClaude heeft de API-key (env FREEDCLAUDE_API_KEY) en de linkSecret van de server (Credential Manager) nodig,
  zie de skill clauderemote. Het clientId van de server staat in %USERPROFILE%\.cardscanner\freedclaude-clientid.txt
  (of env CARDSCANNER_FREEDCLAUDE_CLIENT). Niets hiervan staat in de repo.

.EXAMPLE
  .\tools\Invoke-CardScannerApi.ps1 /api/listings?channel=Vinted
  .\tools\Invoke-CardScannerApi.ps1 /api/conversations/check -Method POST -Body '{"channel":"Vinted","conversations":[]}'
  .\tools\Invoke-CardScannerApi.ps1 /api/photos/<scanId>/front -OutFile C:\temp\front.jpg

.OUTPUTS
  De response-body als tekst (JSON), of niets bij -OutFile. Bij een HTTP-fout: een exception met status en body.
#>
param(
    [Parameter(Mandatory, Position = 0)][string]$Path,
    [ValidateSet('GET', 'POST', 'PUT', 'DELETE')][string]$Method = 'GET',
    [string]$Body,
    [string]$OutFile,
    [string]$Server = $(if ($env:CARDSCANNER_SERVER) { $env:CARDSCANNER_SERVER } else { 'http://server:5090' }),
    [switch]$ViaRemote
)

$ErrorActionPreference = 'Stop'
if (-not $Path.StartsWith('/')) { $Path = "/$Path" }

function Test-Direct {
    try {
        $r = Invoke-WebRequest -UseBasicParsing -Uri "$Server/health" -TimeoutSec 4
        return $r.StatusCode -eq 200
    } catch { return $false }
}

if (-not $ViaRemote -and (Test-Direct)) {
    $args = @{ UseBasicParsing = $true; Uri = "$Server$Path"; Method = $Method; TimeoutSec = 600 }
    if ($Body) { $args.ContentType = 'application/json; charset=utf-8'; $args.Body = [Text.Encoding]::UTF8.GetBytes($Body) }
    if ($OutFile) { Invoke-WebRequest @args -OutFile $OutFile | Out-Null; return }
    $resp = Invoke-WebRequest @args
    return [Text.Encoding]::UTF8.GetString($resp.RawContentStream.ToArray())
}

# Via FreedClaude: het verzoek draait op de server tegen localhost.
$clientId = $env:CARDSCANNER_FREEDCLAUDE_CLIENT
$idFile = Join-Path $env:USERPROFILE '.cardscanner\freedclaude-clientid.txt'
if (-not $clientId -and (Test-Path $idFile)) { $clientId = (Get-Content $idFile -Raw).Trim() }
if (-not $clientId) { throw "Server niet bereikbaar op $Server en geen FreedClaude-clientId ($idFile)." }
$send = Join-Path $env:USERPROFILE '.claude\skills\clauderemote\send-command.ps1'
if (-not (Test-Path $send)) { throw "Server niet bereikbaar op $Server en $send ontbreekt." }

if ($OutFile) {
    # Bestanden (foto's) passen niet in de commando-uitvoer: de server PUT ze naar een blob-SAS van de hub.
    $apiKey = $env:FREEDCLAUDE_API_KEY
    if (-not $apiKey) { $apiKey = [Environment]::GetEnvironmentVariable('FREEDCLAUDE_API_KEY', 'User') }
    if (-not $apiKey) { throw 'Geen FREEDCLAUDE_API_KEY.' }
    $hub = 'https://fnc-freedclaude-hub-prd-we-01.azurewebsites.net/api'
    $sas = Invoke-RestMethod -Uri "$hub/clients/$clientId/files" -Method Post -Headers @{ 'X-Api-Key' = $apiKey } `
        -ContentType 'application/json' -Body (@{ fileName = [IO.Path]::GetFileName($OutFile) } | ConvertTo-Json)
    $up = $sas.uploadUrl.Replace("'", "''")
    $fileScript = @"
`$ErrorActionPreference = 'Stop'
`$r = Invoke-WebRequest -UseBasicParsing -Uri 'http://localhost:5090$($Path.Replace("'", "''"))' -TimeoutSec 120
Invoke-WebRequest -UseBasicParsing -Uri '$up' -Method Put -Headers @{ 'x-ms-blob-type' = 'BlockBlob' } -Body `$r.RawContentStream.ToArray() | Out-Null
'CSFILE:' + [int]`$r.StatusCode
"@
    $res = & $send -ClientId $clientId -Script $fileScript
    if ($res.Status -ne 'Completed' -or $res.Output -notmatch 'CSFILE:2\d\d') { throw "FreedClaude-bestand mislukt: $($res.Status) $($res.Output) $($res.Error)" }
    Invoke-WebRequest -UseBasicParsing -Uri $sas.downloadUrl -OutFile $OutFile | Out-Null
    return
}

$bodyB64 = if ($Body) { [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($Body)) } else { '' }
$binary = [bool]$OutFile
$remote = @"
`$ErrorActionPreference = 'Stop'
`$a = @{ UseBasicParsing = `$true; Uri = 'http://localhost:5090$($Path.Replace("'", "''"))'; Method = '$Method'; TimeoutSec = 280 }
if ('$bodyB64') { `$a.ContentType = 'application/json; charset=utf-8'; `$a.Body = [Convert]::FromBase64String('$bodyB64') }
try { `$r = Invoke-WebRequest @a; `$bytes = `$r.RawContentStream.ToArray(); `$code = [int]`$r.StatusCode }
catch {
  `$code = if (`$_.Exception.Response) { [int]`$_.Exception.Response.StatusCode } else { 0 }
  `$bytes = [byte[]]@()
  if (`$_.Exception.Response) { `$s = `$_.Exception.Response.GetResponseStream(); `$m = New-Object IO.MemoryStream; `$s.CopyTo(`$m); `$bytes = `$m.ToArray() }
  elseif (`$_.ErrorDetails) { `$bytes = [Text.Encoding]::UTF8.GetBytes(`$_.ErrorDetails.Message) }
  else { `$bytes = [Text.Encoding]::UTF8.GetBytes(`$_.Exception.Message) }
}
'CSAPI:' + `$code + ':' + [Convert]::ToBase64String(`$bytes)
"@

$result = & $send -ClientId $clientId -Script $remote
if ($result.Status -ne 'Completed') { throw "FreedClaude: $($result.Status) $($result.Error)" }
$line = ($result.Output -split "`r?`n" | Where-Object { $_ -like 'CSAPI:*' } | Select-Object -Last 1)
if (-not $line) { throw "FreedClaude: onverwachte uitvoer: $($result.Output) $($result.Error)" }
$parts = $line.Split(':', 3)
$code = [int]$parts[1]
$bytes = [Convert]::FromBase64String($parts[2])
if ($code -lt 200 -or $code -ge 300) { throw "HTTP $code op $Method $Path (via FreedClaude): $([Text.Encoding]::UTF8.GetString($bytes))" }
if ($binary) { [IO.File]::WriteAllBytes($OutFile, $bytes); return }
return [Text.Encoding]::UTF8.GetString($bytes)

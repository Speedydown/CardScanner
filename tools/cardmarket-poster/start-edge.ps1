<#
.SYNOPSIS
    Start Edge met het eigen Cardmarket-profiel en de debug-poort voor post-queue.mjs.

.DESCRIPTION
    Gebruikt een apart profiel (%LOCALAPPDATA%\CardmarketBrowser), zodat je normale Edge-profiel
    niet open staat voor CDP. Log daarna zelf in op Cardmarket (Cloudflare Turnstile).
    Er staan geen credentials in dit script.

.EXAMPLE
    .\start-edge.ps1
    .\start-edge.ps1 -Port 9335
#>
[CmdletBinding()]
param(
    [int] $Port = 9334,
    [string] $ProfileDir = (Join-Path $env:LOCALAPPDATA 'CardmarketBrowser'),
    [string] $Url = 'https://www.cardmarket.com'
)

$ErrorActionPreference = 'Stop'

# Draait er al een browser op die poort? Dan niet nog een starten.
try {
    $version = Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/version" -TimeoutSec 2
    Write-Host "Er draait al een browser met debug-poort $Port ($($version.Browser)). Log in op Cardmarket als dat nog niet is gebeurd."
    return
}
catch {
    # niets op die poort: starten
}

$candidates = @(
    (Join-Path ${env:ProgramFiles(x86)} 'Microsoft\Edge\Application\msedge.exe'),
    (Join-Path $env:ProgramFiles 'Microsoft\Edge\Application\msedge.exe'),
    (Join-Path $env:LOCALAPPDATA 'Microsoft\Edge\Application\msedge.exe')
)
$edge = $candidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $edge) {
    $command = Get-Command msedge.exe -ErrorAction SilentlyContinue
    if ($command) { $edge = $command.Source }
}
if (-not $edge) {
    throw 'msedge.exe niet gevonden. Installeer Microsoft Edge of start hem handmatig (zie README.md).'
}

New-Item -ItemType Directory -Force -Path $ProfileDir | Out-Null

Start-Process -FilePath $edge -ArgumentList @(
    "--user-data-dir=`"$ProfileDir`"",
    "--remote-debugging-port=$Port",
    '--no-first-run',
    $Url
)

# Wachten tot de debug-poort antwoordt.
$deadline = (Get-Date).AddSeconds(20)
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 500
    try {
        Invoke-RestMethod -Uri "http://127.0.0.1:$Port/json/version" -TimeoutSec 2 | Out-Null
        Write-Host "Edge draait met debug-poort $Port en profiel $ProfileDir."
        Write-Host 'Log nu zelf in op Cardmarket en draai daarna: node post-queue.mjs --server http://server:5090 --dry-run'
        return
    }
    catch {
        # nog niet klaar
    }
}

Write-Warning "Edge is gestart, maar poort $Port antwoordt nog niet. Draaide er al een Edge met dit profiel zonder debug-poort? Sluit die en probeer opnieuw."

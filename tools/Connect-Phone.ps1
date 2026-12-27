<#
.SYNOPSIS
    Verbindt adb draadloos (TCP/IP, poort 5555) met de telefoon en installeert optioneel de Release-APK.

.DESCRIPTION
    - Hangt de telefoon aan USB, dan zet het script hem eerst in TCP-modus ('adb tcpip 5555') en zoekt het zelf het
      wifi-IP op. Dat blijft werken tot de telefoon herstart; daarna één keer met USB aansluiten en dit script draaien.
    - Zonder USB verbindt het met het opgegeven of laatst bekende adres.
    - Met -Install bouwt het de Release-APK (dotnet publish) en installeert die met 'adb install -r'.

.EXAMPLE
    .\tools\Connect-Phone.ps1
.EXAMPLE
    .\tools\Connect-Phone.ps1 -Install
.EXAMPLE
    .\tools\Connect-Phone.ps1 -Address 192.168.1.192
#>
[CmdletBinding()]
param(
    [string]$Address = $env:CARDSCANNER_PHONE,
    [int]$Port = 5555,
    [switch]$Install,
    [string]$OutputDir = 'C:\temp\cardscanner-release'
)

$ErrorActionPreference = 'Stop'
$lastFile = Join-Path $env:USERPROFILE '.cardscanner\phone-address.txt'

function Get-UsbSerial {
    # Een USB-toestel heeft een serial zonder ':' (draadloze verbindingen zijn ip:poort).
    adb devices | Select-Object -Skip 1 | ForEach-Object {
        if ($_ -match '^(\S+)\s+device$' -and $Matches[1] -notmatch ':') { $Matches[1] }
    } | Select-Object -First 1
}

$usb = Get-UsbSerial
if ($usb) {
    $ipText = (adb -s $usb shell ip -f inet addr show wlan0) -join ' '
    $ip = [regex]::Match($ipText, 'inet (\d+\.\d+\.\d+\.\d+)').Groups[1].Value
    if (-not $ip) { throw "De telefoon ($usb) heeft geen wifi-IP. Zet wifi aan op hetzelfde netwerk als de pc." }
    $Address = $ip
    Write-Host "USB-toestel $usb, wifi-IP ${ip}: TCP-modus op poort $Port aanzetten"
    adb -s $usb tcpip $Port | Out-Host
    Start-Sleep -Seconds 3
}

if (-not $Address -and (Test-Path $lastFile)) { $Address = (Get-Content $lastFile -Raw).Trim() }
if (-not $Address) { throw 'Geen adres bekend: sluit de telefoon één keer met USB aan of geef -Address op.' }

$target = if ($Address -match ':\d+$') { $Address } else { "${Address}:$Port" }
$result = adb connect $target
Write-Host $result
if ($result -notmatch 'connected') {
    throw "Geen verbinding met $target. Herstart gehad? Sluit de telefoon met USB aan en draai dit script opnieuw."
}

New-Item -ItemType Directory -Force (Split-Path $lastFile) | Out-Null
Set-Content -Path $lastFile -Value ($target -replace ":$Port$", '') -Encoding utf8

if ($Install) {
    $repo = Split-Path $PSScriptRoot -Parent
    dotnet publish (Join-Path $repo 'src\CardScanner.App') -f net11.0-android -c Release -p:AndroidPackageFormat=apk -o $OutputDir
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish mislukt.' }
    $apk = Get-ChildItem $OutputDir -Filter '*-Signed.apk' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    adb -s $target install -r $apk.FullName | Out-Host
}

adb devices -l | Out-Host

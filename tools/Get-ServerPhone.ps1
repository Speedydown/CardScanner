<#
.SYNOPSIS
    Laat zien welke Android-toestellen via USB aan \\server hangen (adb op de server).

.DESCRIPTION
    Op server staan adb (C:\CardScanner\tools\platform-tools) en de Google USB-driver. Hangt er een telefoon met
    USB-debugging aan, dan moet je op de telefoon één keer "Altijd toestaan vanaf deze computer" kiezen.
    Met -Shell voer je een adb-shellcommando uit op het (enige) toestel.

.EXAMPLE
    .\tools\Get-ServerPhone.ps1
.EXAMPLE
    .\tools\Get-ServerPhone.ps1 -Shell 'getprop ro.product.model'
#>
[CmdletBinding()]
param(
    [string]$ComputerName = 'server',
    [string]$Shell
)

Invoke-Command -ComputerName $ComputerName -ArgumentList $Shell -ScriptBlock {
    param($shellCommand)
    $adb = 'C:\CardScanner\tools\platform-tools\adb.exe'
    & $adb start-server 2>$null | Out-Null
    & $adb devices -l
    if ($shellCommand) {
        & $adb shell $shellCommand
    }
    Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue |
        Where-Object { $_.FriendlyName -match 'ADB|Android|OnePlus' } |
        Select-Object FriendlyName, Status | Format-Table -AutoSize | Out-String
}

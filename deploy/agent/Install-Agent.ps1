<#
.SYNOPSIS
    Zet de server-agent op \\server: kopieert deploy\agent en de skills marktplaats/vinted naar C:\CardScanner\agent
    en registreert de geplande taak 'CardScanner agent' (SYSTEM, elk kwartier). Herhaalbaar; bevat geen secrets.
.EXAMPLE
    .\deploy\agent\Install-Agent.ps1
    .\deploy\agent\Install-Agent.ps1 -RunNow
#>
param([string]$ComputerName = 'server', [switch]$RunNow)

$ErrorActionPreference = 'Stop'
$repo = Resolve-Path "$PSScriptRoot\..\.."
$s = New-PSSession -ComputerName $ComputerName
try {
    Invoke-Command $s { New-Item -ItemType Directory -Force C:\CardScanner\agent\skills\marktplaats, C:\CardScanner\agent\skills\vinted | Out-Null }
    foreach ($f in 'AGENT.md', 'Run-Agent.ps1', 'phone.ps1') {
        Copy-Item "$PSScriptRoot\$f" "C:\CardScanner\agent\$f" -ToSession $s -Force
    }
    foreach ($skill in 'marktplaats', 'vinted') {
        foreach ($f in 'SKILL.md', 'notes.md') {
            Copy-Item "$repo\.claude\skills\$skill\$f" "C:\CardScanner\agent\skills\$skill\$f" -ToSession $s -Force
        }
    }
    Invoke-Command $s {
        $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument '-NoProfile -ExecutionPolicy Bypass -File C:\CardScanner\agent\Run-Agent.ps1'
        $trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).Date -RepetitionInterval (New-TimeSpan -Minutes 15)
        $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit (New-TimeSpan -Minutes 27) -MultipleInstances IgnoreNew -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
        $principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -LogonType ServiceAccount -RunLevel Highest
        Register-ScheduledTask -TaskName 'CardScanner agent' -Action $action -Trigger $trigger -Settings $settings -Principal $principal -Force | Out-Null
        if ($using:RunNow) { Start-ScheduledTask -TaskName 'CardScanner agent' }
        Get-ScheduledTask 'CardScanner agent' | Select-Object TaskName, State
    }
}
finally { Remove-PSSession $s }

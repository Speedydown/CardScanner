<#
.SYNOPSIS
    Zet Node en Claude Code (cli.js) op 'server' in C:\CardScanner\node en C:\CardScanner\claude (herhaalbaar).

.DESCRIPTION
    server heeft een Intel Atom D510 zonder SSE4.2. De native claude.exe (Bun, ook die uit het npm-pakket vanaf 2.1.113)
    start daar niet ("this CPU is missing SSE4.2 support, which Bun requires"). Node draait wel. Daarom:
      1. Download op deze pc de Node-zip (win-x64) en het npm-pakket @anthropic-ai/claude-code@<versie> (cli.js).
      2. Kopieer beide via PS Remoting naar server en vervang de oude versie.
      3. Controleer 'node cli.js --version' op server.
    De service vindt ze via Claude:NodePath en Claude:CliPath (zet Deploy-Server.ps1). Geen secrets.

.EXAMPLE
    .\deploy\Install-ClaudeCli.ps1
#>
[CmdletBinding()]
param(
    [string]$ComputerName = 'server',
    [string]$NodeVersion = '24.15.0',
    # De laatste versie met cli.js; daarna bevat het npm-pakket alleen de native (Bun) claude.exe.
    [string]$ClaudeVersion = '2.1.112',
    [string]$RemoteRoot = 'C:\CardScanner'
)
$ErrorActionPreference = 'Stop'

$work = Join-Path $env:TEMP ("cardscanner-claude-install-" + (Get-Date -Format yyyyMMdd-HHmmss))
New-Item -ItemType Directory -Force $work | Out-Null
try {
    # 1. Node
    $nodeName = "node-v$NodeVersion-win-x64"
    $nodeZip = Join-Path $work "$nodeName.zip"
    Write-Host "Node $NodeVersion downloaden"
    Invoke-WebRequest "https://nodejs.org/dist/v$NodeVersion/$nodeName.zip" -OutFile $nodeZip -UseBasicParsing
    Expand-Archive $nodeZip -DestinationPath $work
    $nodeDir = Join-Path $work $nodeName

    # 1b. Claude Code (npm pack: alleen het tarball, geen install-scripts)
    Write-Host "@anthropic-ai/claude-code@$ClaudeVersion downloaden"
    Push-Location $work
    try {
        & npm pack "@anthropic-ai/claude-code@$ClaudeVersion" --silent | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "npm pack mislukt ($LASTEXITCODE)" }
        $tgz = Get-ChildItem $work -Filter 'anthropic-ai-claude-code-*.tgz' | Select-Object -First 1
        & tar -xzf $tgz.FullName
        if ($LASTEXITCODE -ne 0) { throw "tar mislukt ($LASTEXITCODE)" }
    }
    finally { Pop-Location }
    $claudeDir = Join-Path $work 'package'
    if (-not (Test-Path (Join-Path $claudeDir 'cli.js'))) { throw "Geen cli.js in claude-code $ClaudeVersion (vanaf 2.1.113 is het pakket native)." }

    # 2. Naar server
    $session = New-PSSession -ComputerName $ComputerName
    try {
        $targets = Invoke-Command -Session $session -ArgumentList $RemoteRoot {
            param($root)
            $ErrorActionPreference = 'Stop'
            $t = @{ Node = Join-Path $root 'node'; Claude = Join-Path $root 'claude' }
            foreach ($dir in $t.Values) {
                if (Test-Path "$dir.new") { Remove-Item "$dir.new" -Recurse -Force }
            }
            $t
        }
        Write-Host "Kopiëren naar ${ComputerName}:$RemoteRoot (node, claude)"
        Copy-Item $nodeDir -Destination "$($targets.Node).new" -ToSession $session -Recurse -Force
        Copy-Item $claudeDir -Destination "$($targets.Claude).new" -ToSession $session -Recurse -Force

        # 3. Wisselen en controleren
        $version = Invoke-Command -Session $session -ArgumentList $targets {
            param($t)
            $ErrorActionPreference = 'Stop'
            # Een lopende herkenning houdt node.exe/cli.js vast: stop de service tijdens de wissel.
            $service = Get-Service CardScanner -ErrorAction SilentlyContinue
            $wasRunning = $service -and $service.Status -eq 'Running'
            if ($wasRunning) { Stop-Service CardScanner -Force; $service.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60)) }
            Get-Process node -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$($t.Node)\*" } | Stop-Process -Force
            try {
                foreach ($dir in $t.Values) {
                    robocopy "$dir.new" $dir /MIR /R:3 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
                    if ($LASTEXITCODE -ge 8) { throw "robocopy naar $dir mislukt ($LASTEXITCODE)" }
                    Remove-Item "$dir.new" -Recurse -Force
                }
            }
            finally {
                if ($wasRunning) { Start-Service CardScanner }
            }
            $env:DISABLE_AUTOUPDATER = '1'
            & (Join-Path $t.Node 'node.exe') (Join-Path $t.Claude 'cli.js') --version
        }
        Write-Host "claude op ${ComputerName}: $version" -ForegroundColor Green
    }
    finally {
        Remove-PSSession $session -ErrorAction SilentlyContinue
    }
}
finally {
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}

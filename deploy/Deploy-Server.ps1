<#
.SYNOPSIS
    Publiceert CardScanner.Server en zet hem op 'server' als Windows-service 'CardScanner' op poort 5090 (herhaalbaar).

.DESCRIPTION
    Draait vanaf de dev-pc en heeft PS Remoting (admin) op het doel nodig. Bevat geen secrets:
      1. dotnet publish (Release, win-x64, self-contained: server heeft alleen oudere ASP.NET-runtimes).
      2. Kopieert de bestanden via een PS Remoting-sessie naar C:\CardScanner\app.new, stopt de service en spiegelt
         ze naar C:\CardScanner\app (appsettings.Production.json en logs blijven staan).
      3. Voegt de vaste, niet-geheime instellingen samen in C:\CardScanner\appsettings.Production.json (paden van
         foto's, cache, logs en Claude). Bestaande sleutels (ConnectionStrings, Claude:OAuthToken, Anthropic:ApiKey)
         blijven staan.
      4. Maakt de mappen C:\CardScanner\{app,logs,cache,work,claude-home} en E:\CardScanner\photos, en geeft het
         service-account (virtueel account NT SERVICE\CardScanner) daar de rechten.
      5. Maakt of werkt de service bij (automatisch starten, herstart bij een fout) en start hem.
      6. Firewallregel 'CardScanner 5090': inbound TCP 5090, alleen vanaf LocalSubnet.
      7. Controleert vanaf deze pc dat GET /health 200 geeft.

    Claude Code (cli.js op Node; server heeft een CPU zonder SSE4.2, dus geen native claude.exe) zet je met
    deploy\Install-ClaudeCli.ps1. Het token zet je met Set-CardScannerSetting (zie hieronder), nooit in git.

    Dot-source het script (. .\deploy\Deploy-Server.ps1) om alleen de functies te laden (gebruikt door de tests).

.EXAMPLE
    .\deploy\Deploy-Server.ps1
.EXAMPLE
    .\deploy\Deploy-Server.ps1 -SkipPublish -PublishDir C:\temp\cs-publish
#>
[CmdletBinding()]
param(
    [string]$ComputerName = 'server',
    [string]$PhotoPath = 'E:\CardScanner\photos',
    [int]$Port = 5090,
    [string]$PublishDir,
    [switch]$SkipPublish
)

# Vast: de server leest appsettings.Production.json in de map boven de app (CardScannerConfiguration).
$RemoteRoot = 'C:\CardScanner'
$ServiceName = 'CardScanner'
$ServiceAccount = "NT SERVICE\$ServiceName"
$FirewallRuleName = 'CardScanner 5090'

function Get-CardScannerServerSettings {
    <# De niet-geheime instellingen die de deploy op server vastzet ("Sectie:Sleutel" = waarde). #>
    param([string]$Root = 'C:\CardScanner', [string]$PhotoPath = 'E:\CardScanner\photos')
    [ordered]@{
        'Storage:PhotoPath'   = $PhotoPath
        'Storage:CachePath'   = Join-Path $Root 'cache'
        'Logs:Path'           = Join-Path $Root 'logs'
        'Claude:CliPath'      = Join-Path $Root 'claude\cli.js'
        'Claude:NodePath'     = Join-Path $Root 'node\node.exe'
        'Claude:SafeMode'     = $false
        'Claude:HomePath'     = Join-Path $Root 'claude-home'
        'Claude:WorkPath'     = Join-Path $Root 'work'
        'Claude:GitBashPath'  = 'C:\Program Files\Git\bin\bash.exe'
        'Claude:TimeoutSeconds' = 300
    }
}

function Merge-CardScannerSettings {
    <#
    .SYNOPSIS
        Zet waarden ("Sectie:Sleutel" = waarde) in de JSON van een appsettings.Production.json en geeft de nieuwe JSON terug.
    .DESCRIPTION
        Alle andere sleutels blijven staan (ConnectionStrings, tokens). Een waarde $null of '' wordt overgeslagen.
        Moet op Windows PowerShell 5.1 draaien (server).
    #>
    param(
        [AllowEmptyString()][AllowNull()][string]$Json,
        [System.Collections.IDictionary]$Values = @{}
    )
    $root = if ([string]::IsNullOrWhiteSpace($Json)) { [pscustomobject]@{} } else { $Json | ConvertFrom-Json }
    foreach ($path in $Values.Keys) {
        $value = $Values[$path]
        if ($null -eq $value -or ($value -is [string] -and $value -eq '')) { continue }
        $parts = $path -split ':'
        $node = $root
        for ($i = 0; $i -lt $parts.Count - 1; $i++) {
            $name = $parts[$i]
            if (-not ($node.PSObject.Properties.Name -contains $name) -or $null -eq $node.$name -or $node.$name -isnot [System.Management.Automation.PSCustomObject]) {
                $node | Add-Member -NotePropertyName $name -NotePropertyValue ([pscustomobject]@{}) -Force
            }
            $node = $node.$name
        }
        $leaf = $parts[-1]
        if ($node.PSObject.Properties.Name -contains $leaf) { $node.$leaf = $value }
        else { $node | Add-Member -NotePropertyName $leaf -NotePropertyValue $value }
    }
    $root | ConvertTo-Json -Depth 20
}

function Set-CardScannerSetting {
    <#
    .SYNOPSIS
        Zet instellingen (ook secrets) in C:\CardScanner\appsettings.Production.json op server, zonder ze te tonen.
    .EXAMPLE
        Set-CardScannerSetting -Values @{ 'Claude:OAuthToken' = $token; 'Claude:Mode' = 'Cli' } -Restart
    #>
    param(
        [string]$ComputerName = 'server',
        [Parameter(Mandatory)][System.Collections.IDictionary]$Values,
        [switch]$Restart
    )
    Invoke-Command -ComputerName $ComputerName -ArgumentList ${function:Merge-CardScannerSettings}.ToString(), (Join-Path $RemoteRoot 'appsettings.Production.json'), ([hashtable]$Values), $ServiceName, ([bool]$Restart) {
        param($mergeSource, $file, $values, $serviceName, $restart)
        $ErrorActionPreference = 'Stop'
        $merge = [scriptblock]::Create($mergeSource)
        $json = if (Test-Path $file) { [IO.File]::ReadAllText($file) } else { $null }
        $new = & $merge -Json $json -Values $values
        if ($new -ne $json) { [IO.File]::WriteAllText($file, $new, (New-Object Text.UTF8Encoding $false)) }
        if ($restart -and (Get-Service $serviceName -ErrorAction SilentlyContinue)) { Restart-Service $serviceName -Force }
    }
}

function Set-CardmarketMailPassword {
    <#
    .SYNOPSIS
        Vraagt (verborgen) het IMAP-wachtwoord van de mailbox met de Cardmarket-mails en zet het op server.
        De server leest dan elke 10 minuten de verkoopmails en boekt verkochte kaarten af.
    .EXAMPLE
        . .\deploy\Deploy-Server.ps1; Set-CardmarketMailPassword
    #>
    param([string]$User = 'speedy@speedydown.nl', [string]$ComputerName = 'server')
    $secure = Read-Host -AsSecureString "IMAP-wachtwoord van $User"
    $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))
    Set-CardScannerSetting -ComputerName $ComputerName -Values @{ 'CardmarketMail:User' = $User; 'CardmarketMail:Password' = $plain } -Restart
    Write-Host 'Opgeslagen; de service is herstart. Controle: Invoke-RestMethod -Method Post http://server:5090/api/sales/mail/sync'
}

function Set-CardTraderToken {
    <#
    .SYNOPSIS
        Vraagt (verborgen) het API-token van CardTrader (cardtrader.com > Settings > API) en zet het op server.
    .EXAMPLE
        . .\deploy\Deploy-Server.ps1; Set-CardTraderToken
    #>
    param([string]$ComputerName = 'server')
    $secure = Read-Host -AsSecureString 'CardTrader API-token'
    $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))
    Set-CardScannerSetting -ComputerName $ComputerName -Values @{ 'CardTrader:Token' = $plain } -Restart
    Write-Host 'Opgeslagen; de service is herstart. Controle: Invoke-RestMethod -Method Post http://server:5090/api/cardtrader/sync'
}

function Set-EbayApp {
    <#
    .SYNOPSIS
        Zet de eBay-app (developer.ebay.com > Application Keys, Production) op server: Client ID, (verborgen) Client
        Secret en de RuName (User Tokens > Get a Token from eBay via Your Application). Koppel daarna je account via
        http://server:5090/api/ebay/connect en POST /api/ebay/connect met de code uit de URL.
    .EXAMPLE
        . .\deploy\Deploy-Server.ps1; Set-EbayApp -ClientId 'Teake-CardScan-PRD-...' -RuName 'Teake-Teake-CardSc-abcde' -PostalCode '1234AB'
    #>
    param(
        [Parameter(Mandatory)][string]$ClientId,
        [Parameter(Mandatory)][string]$RuName,
        [string]$PostalCode,
        [string]$ComputerName = 'server'
    )
    $secure = Read-Host -AsSecureString 'eBay Client Secret (Cert ID)'
    $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))
    $values = @{ 'Ebay:ClientId' = $ClientId; 'Ebay:ClientSecret' = $plain; 'Ebay:RuName' = $RuName }
    if ($PostalCode) { $values['Ebay:LocationPostalCode'] = $PostalCode }
    Set-CardScannerSetting -ComputerName $ComputerName -Values $values -Restart
    Write-Host 'Opgeslagen; de service is herstart. Koppel nu je account: open http://server:5090/api/ebay/connect'
}
function Invoke-CardScannerRequest {
    <# Statuscode + body van een GET, ook bij 4xx/5xx (Windows PowerShell 5.1 gooit dan een exceptie). #>
    param([string]$Uri)
    try {
        $r = Invoke-WebRequest -Uri $Uri -UseBasicParsing -TimeoutSec 30
        [pscustomobject]@{ Status = [int]$r.StatusCode; Body = $r.Content }
    }
    catch {
        $response = $_.Exception.Response
        if ($null -eq $response) { throw }
        $body = ''
        try { $body = (New-Object System.IO.StreamReader($response.GetResponseStream())).ReadToEnd() } catch { }
        [pscustomobject]@{ Status = [int]$response.StatusCode; Body = $body }
    }
}

function Invoke-CardScannerDeploy {
    $ErrorActionPreference = 'Stop'
    $repo = Split-Path -Parent $PSScriptRoot
    $appDir = Join-Path $RemoteRoot 'app'
    $settingsFile = Join-Path $RemoteRoot 'appsettings.Production.json'
    $settings = Get-CardScannerServerSettings -Root $RemoteRoot -PhotoPath $PhotoPath

    # 1. Publish
    if (-not $PublishDir) { $script:PublishDir = Join-Path $env:TEMP ('cardscanner-publish-' + (Get-Date -Format yyyyMMdd-HHmmss)) }
    if (-not $SkipPublish) {
        Write-Host "Publiceren naar $PublishDir"
        & dotnet publish (Join-Path $repo 'src\CardScanner.Server') -c Release -r win-x64 --self-contained true -o $PublishDir --nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish mislukt ($LASTEXITCODE)" }
    }
    if (-not (Test-Path (Join-Path $PublishDir 'CardScanner.Server.exe'))) { throw "Geen CardScanner.Server.exe in $PublishDir" }
    # Nooit een lokaal productiebestand meesturen (kan dev-wachtwoorden bevatten).
    Remove-Item (Join-Path $PublishDir 'appsettings.Production.json') -ErrorAction SilentlyContinue

    $session = New-PSSession -ComputerName $ComputerName
    try {
        # 2. Nieuwe bestanden klaarzetten (de draaiende service blijft tot de wissel hieronder in de lucht)
        $staging = Invoke-Command -Session $session -ArgumentList $RemoteRoot {
            param($root)
            $ErrorActionPreference = 'Stop'
            $staging = Join-Path $root 'app.new'
            if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
            New-Item -ItemType Directory -Force $root | Out-Null
            $staging
        }
        Write-Host "Bestanden kopiëren naar ${ComputerName}:$appDir"
        Copy-Item -Path $PublishDir -Destination $staging -ToSession $session -Recurse -Force

        # 3. Instellingen samenvoegen (alleen niet-geheime waarden; de rest blijft staan)
        $hasDb = Invoke-Command -Session $session -ArgumentList ${function:Merge-CardScannerSettings}.ToString(), $settingsFile, ([hashtable]$settings) {
            param($mergeSource, $file, $values)
            $ErrorActionPreference = 'Stop'
            $merge = [scriptblock]::Create($mergeSource)
            # ReadAllText: UTF-8 (met of zonder BOM); Get-Content in 5.1 leest ANSI en verminkt een wachtwoord.
            $json = if (Test-Path $file) { [IO.File]::ReadAllText($file) } else { $null }
            $new = & $merge -Json $json -Values $values
            if ($new -ne $json) { [IO.File]::WriteAllText($file, $new, (New-Object Text.UTF8Encoding $false)) }
            [bool](($new | ConvertFrom-Json).ConnectionStrings.CardScanner)
        }
        if (-not $hasDb) { Write-Warning "$settingsFile heeft geen ConnectionStrings:CardScanner: /health geeft dan 503." }

        # 2b, 4, 5, 6. Stoppen, wisselen, mappen + rechten, service, firewall, starten
        $remote = Invoke-Command -Session $session -ArgumentList $ServiceName, $ServiceAccount, $FirewallRuleName, $RemoteRoot, $appDir, $settingsFile, $Port, $staging, ([hashtable]$settings) {
            param($name, $account, $ruleName, $root, $appDir, $settingsFile, $port, $staging, $settings)
            $ErrorActionPreference = 'Stop'
            function Assert-Native([string]$what) {
                if ($LASTEXITCODE -ne 0) { throw "$what mislukt met exitcode $LASTEXITCODE" }
            }

            if (Get-Service $name -ErrorAction SilentlyContinue) {
                Stop-Service $name -Force
                (Get-Service $name).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
            }
            Get-Process CardScanner.Server -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$root\*" } | Stop-Process -Force
            try {
                robocopy $staging $appDir /MIR /XF appsettings.Production.json /XD logs /R:3 /W:2 /NFL /NDL /NJH /NJS /NP | Out-Null
                if ($LASTEXITCODE -ge 8) { throw "robocopy mislukt met exitcode $LASTEXITCODE" }
                Remove-Item $staging -Recurse -Force

                $exe = Join-Path $appDir 'CardScanner.Server.exe'
                if (-not (Get-Service $name -ErrorAction SilentlyContinue)) {
                    New-Service -Name $name -BinaryPathName "`"$exe`"" -DisplayName 'CardScanner API' -StartupType Automatic `
                        -Description 'CardScanner: kaartherkenning, prijzen en verkoopwachtrij (http 5090, MySQL + foto''s)' | Out-Null
                }
                sc.exe config $name binPath= "`"$exe`"" start= auto obj= $account | Out-Null; Assert-Native 'sc config'
                sc.exe failure $name reset= 86400 actions= restart/5000/restart/15000/restart/60000 | Out-Null; Assert-Native 'sc failure'
                sc.exe failureflag $name 1 | Out-Null; Assert-Native 'sc failureflag'

                # Een nieuwe map in de root van C:/E: erft "Authenticated Users: Modify". Dicht zetten: alleen Administrators
                # en SYSTEM (de service krijgt hieronder eigen rechten), zodat geen gewone gebruiker node.exe/cli.js
                # vervangt of het token en DB-wachtwoord leest.
                $photoRoot = Split-Path $settings['Storage:PhotoPath']   # E:\CardScanner
                foreach ($dir in $root, $photoRoot) {
                    # Nooit een schijfroot (bv. PhotoPath H:\photos geeft H:\) dichtzetten.
                    if ([string]::IsNullOrEmpty($dir) -or [IO.Path]::GetPathRoot($dir) -eq $dir.TrimEnd('\') + '\') { continue }
                    New-Item -ItemType Directory -Force $dir | Out-Null
                    icacls $dir /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' /Q | Out-Null; Assert-Native "icacls $dir"
                    icacls $dir /grant "${account}:RX" /Q | Out-Null; Assert-Native "icacls $dir"
                }

                # Mappen en rechten voor het virtuele service-account (bestaat zodra de service bestaat).
                $writable =@($settings['Storage:PhotoPath'], $settings['Storage:CachePath'], $settings['Logs:Path'],
                    $settings['Claude:WorkPath'], $settings['Claude:HomePath'])
                foreach ($dir in $writable) {
                    New-Item -ItemType Directory -Force $dir | Out-Null
                    icacls $dir /grant "${account}:(OI)(CI)M" /Q | Out-Null; Assert-Native "icacls $dir"
                }
                foreach ($dir in $appDir, (Split-Path $settings['Claude:CliPath']), (Split-Path $settings['Claude:NodePath'])) {
                    New-Item -ItemType Directory -Force $dir | Out-Null
                    icacls $dir /grant "${account}:(OI)(CI)RX" /Q | Out-Null; Assert-Native "icacls $dir"
                }
                icacls $settingsFile /grant "${account}:R" /Q | Out-Null; Assert-Native "icacls $settingsFile"

                # Alleen vanaf het lokale netwerk (de app filtert daarnaast zelf op private ranges).
                $rule = Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue
                if (-not $rule) {
                    New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Protocol TCP -LocalPort $port `
                        -RemoteAddress LocalSubnet -Action Allow -Profile Any | Out-Null
                }
                else {
                    $rule | Set-NetFirewallRule -Enabled True -Direction Inbound -Action Allow -Profile Any
                    $rule | Get-NetFirewallPortFilter | Set-NetFirewallPortFilter -Protocol TCP -LocalPort $port
                    $rule | Get-NetFirewallAddressFilter | Set-NetFirewallAddressFilter -RemoteAddress LocalSubnet
                }

                Start-Service $name
            }
            catch {
                # Laat de API nooit plat: start wat er staat (oud of nieuw) en meld de fout.
                Start-Service $name -ErrorAction SilentlyContinue
                throw
            }
            $health = $null
            $until = (Get-Date).AddSeconds(120)
            while ((Get-Date) -lt $until) {
                try { $health = Invoke-RestMethod "http://localhost:$port/health" -TimeoutSec 10; break }
                catch { Start-Sleep -Seconds 3 }
            }
            $svc = Get-CimInstance Win32_Service -Filter "Name='$name'"
            $remoteAddress = (Get-NetFirewallRule -DisplayName $ruleName | Get-NetFirewallAddressFilter).RemoteAddress -join ','
            @{ State = $svc.State; StartMode = $svc.StartMode; Account = $svc.StartName; Firewall = $remoteAddress; LocalHealth = $health }
        }
        Write-Host ("Service {0}: {1}, {2}, draait als {3}; firewall {4} vanaf {5}" -f $ServiceName, $remote.State, $remote.StartMode, $remote.Account, $FirewallRuleName, $remote.Firewall)
    }
    finally {
        Remove-PSSession $session -ErrorAction SilentlyContinue
    }

    # 7. Controle vanaf deze pc (de catalogus kan na een eerste deploy nog laden: dan 'degraded', maar wel 200)
    $base = "http://${ComputerName}:$Port"
    $health = Invoke-CardScannerRequest "$base/health"
    Write-Host "GET $base/health -> $($health.Status) $($health.Body)"
    if ($health.Status -ne 200) { throw 'Controle na deploy mislukt: /health geeft geen 200.' }
    Write-Host 'Deploy OK' -ForegroundColor Green
}

if ($MyInvocation.InvocationName -ne '.') { Invoke-CardScannerDeploy }

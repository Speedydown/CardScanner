<#
.SYNOPSIS
    EÃ©n ronde van de server-agent: Claude Code (cli.js op Node) met AGENT.md als prompt, via de telefoon en de
    lokale CardScanner-API. Draait elk kwartier als geplande taak 'CardScanner agent' (SYSTEM).

.DESCRIPTION
    - Slot tegen overlap (agent.lock met PID).
    - Het Claude-token komt uit C:\CardScanner\appsettings.Production.json (Claude:OAuthToken) en gaat alleen als
      env var naar het proces, nooit in argumenten of logs.
    - Na MaxMinutes wordt de hele procesboom gestopt.
    - Resultaat: C:\CardScanner\logs\agent\runs\yyyyMMdd-HHmm.json met startedUtc, finishedUtc, exitCode, summary,
      items en error. GET /api/agent/runs leest die bestanden.
#>
param([int]$MaxMinutes = 25)

$ErrorActionPreference = 'Stop'
$root = 'C:\CardScanner'
$agentDir = "$root\agent"
$runsDir = "$root\logs\agent\runs"
$lock = "$agentDir\agent.lock"
New-Item -ItemType Directory -Force $runsDir, "$root\work\agent", "$root\agent-home" | Out-Null

if (Test-Path $lock) {
    $old = Get-Content $lock -ErrorAction SilentlyContinue
    if ($old -and (Get-Process -Id $old -ErrorAction SilentlyContinue)) { return }
}
Set-Content $lock $PID

$started = [DateTimeOffset]::UtcNow
$runFile = Join-Path $runsDir ($started.ToString('yyyyMMdd-HHmm') + '.json')
$run = [ordered]@{ startedUtc = $started.ToString('o'); finishedUtc = $null; exitCode = $null; summary = $null; items = @(); error = $null }

try {
    $settings = Get-Content "$root\appsettings.Production.json" -Raw | ConvertFrom-Json
    $claude = $settings.Claude
    $token = $claude.OAuthToken
    if (-not $token) { throw 'Geen Claude:OAuthToken in appsettings.Production.json.' }

    $local = [TimeZoneInfo]::ConvertTime($started, [TimeZoneInfo]::FindSystemTimeZoneById('W. Europe Standard Time'))
    $mayPost = $local.Minute -lt 15
    $prompt = (Get-Content "$agentDir\AGENT.md" -Raw -Encoding UTF8) +
        "`n`n## Deze ronde`nTijd: $($local.ToString('yyyy-MM-dd HH:mm')) (Nederland). " +
        $(if ($mayPost) { 'Dit is de ronde op het hele uur: nieuwe advertenties plaatsen mag (max. 1 per platform).' } else { 'Geen nieuwe advertenties plaatsen deze ronde (alleen op het hele uur).' })

    $psi = [Diagnostics.ProcessStartInfo]::new($claude.NodePath)
    $psi.Arguments = "`"$($claude.CliPath)`" -p --output-format stream-json --verbose --model $(if ($claude.Model) { $claude.Model } else { 'claude-sonnet-5-5' }) --dangerously-skip-permissions --setting-sources user --strict-mcp-config --no-session-persistence"
    $psi.WorkingDirectory = "$root\work\agent"
    $psi.UseShellExecute = $false
    $psi.RedirectStandardInput = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [Text.Encoding]::UTF8
    $psi.EnvironmentVariables['CLAUDE_CODE_OAUTH_TOKEN'] = $token
    $psi.EnvironmentVariables.Remove('ANTHROPIC_API_KEY')
    $psi.EnvironmentVariables['DISABLE_AUTOUPDATER'] = '1'
    $psi.EnvironmentVariables['HOME'] = "$root\agent-home"
    $psi.EnvironmentVariables['USERPROFILE'] = "$root\agent-home"
    $psi.EnvironmentVariables['CLAUDE_CONFIG_DIR'] = "$root\agent-home\.claude"
    $psi.EnvironmentVariables['BASH_MAX_TIMEOUT_MS'] = '300000'
    if ($claude.GitBashPath) { $psi.EnvironmentVariables['CLAUDE_CODE_GIT_BASH_PATH'] = $claude.GitBashPath }
    $psi.EnvironmentVariables['PATH'] = "$root\tools\platform-tools;$(Split-Path $claude.NodePath);" + $psi.EnvironmentVariables['PATH']

    # Verloop van de ronde (stream-json, per regel met seconden sinds de start) voor analyse.
    $transcriptDir = "$root\logs\agent\transcripts"
    New-Item -ItemType Directory -Force $transcriptDir | Out-Null
    $transcript = Join-Path $transcriptDir ($started.ToString('yyyyMMdd-HHmm') + '.jsonl')
    $writer = [IO.StreamWriter]::new($transcript, $false, [Text.UTF8Encoding]::new($false))
    $writer.AutoFlush = $true

    $p = [Diagnostics.Process]::Start($psi)
    $stderr = $p.StandardError.ReadToEndAsync()
    $bytes = [Text.Encoding]::UTF8.GetBytes($prompt)
    $p.StandardInput.BaseStream.Write($bytes, 0, $bytes.Length)
    $p.StandardInput.Close()

    $sw = [Diagnostics.Stopwatch]::StartNew()
    $resultLine = $null
    $timedOut = $false
    $read = $p.StandardOutput.ReadLineAsync()
    while ($true) {
        if ($read.Wait(1000)) {
            $line = $read.Result
            if ($null -eq $line) { break }
            $writer.WriteLine(('{0:N0}' -f $sw.Elapsed.TotalSeconds) + "`t" + $line)
            if ($line -like '{"type":"result"*') { $resultLine = $line }
            $read = $p.StandardOutput.ReadLineAsync()
        }
        if ($sw.Elapsed.TotalMinutes -ge $MaxMinutes) { $timedOut = $true; break }
    }
    $writer.Dispose()
    if ($timedOut) {
        & taskkill /PID $p.Id /T /F *> $null
        throw "Ronde gestopt na $MaxMinutes minuten (verloop: $transcript)."
    }
    $p.WaitForExit(30000) | Out-Null
    $run.exitCode = $p.ExitCode
    $cli = $null
    if ($resultLine) { try { $cli = $resultLine | ConvertFrom-Json } catch { } }
    $text = if ($cli) { $cli.result } else { '' }
    if ($cli -and $cli.is_error) { throw "Claude-fout: $($cli.result)" }
    # Het laatste JSON-object in het antwoord is het resultaat.
    $json = $null
    $m = [regex]::Matches($text, '(?s)\{.*\}')
    if ($m.Count) { try { $json = $m[$m.Count - 1].Value | ConvertFrom-Json } catch { } }
    if ($json) {
        $run.summary = $json.summary
        $run.items = @($json.items | Where-Object { $_ })
        $run.error = $json.error
    }
    else {
        $run.summary = ($text -replace '\s+', ' ').Trim()
        if (-not $text) { $run.error = 'Geen resultaat van Claude: ' + (($stderr.Result -replace '\s+', ' ').Trim()) }
    }
}
catch {
    $run.error = $_.Exception.Message
}
finally {
    $run.finishedUtc = [DateTimeOffset]::UtcNow.ToString('o')
    $tmp = "$runFile.tmp"
    $run | ConvertTo-Json -Depth 6 | Set-Content $tmp -Encoding UTF8
    Move-Item $tmp $runFile -Force
    Remove-Item $lock -ErrorAction SilentlyContinue
    # Runs ouder dan 14 dagen opruimen.
    Get-ChildItem $runsDir, "$root\logs\agent\transcripts" -File -ErrorAction SilentlyContinue | Where-Object LastWriteTime -lt (Get-Date).AddDays(-14) | Remove-Item -ErrorAction SilentlyContinue
}

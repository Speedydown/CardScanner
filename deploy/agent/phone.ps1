<#
.SYNOPSIS
    Bedient de agent-telefoon (OnePlus 6T) via adb op \\server. Gebruikt door de server-agent (Claude).

.EXAMPLE
    phone.ps1 dump                 # zichtbare elementen: tekst | beschrijving | id | midden x,y
    phone.ps1 tap 540 1200
    phone.ps1 taptext "Berichten"  # tik op het eerste element met deze tekst of beschrijving
    phone.ps1 type "Hallo, de kaart is nog beschikbaar"
    phone.ps1 key BACK|HOME|ENTER|DEL
    phone.ps1 swipe up|down        # scrollen
    phone.ps1 open vinted|marktplaats
    phone.ps1 shot                 # screenshot naar C:\CardScanner\work\phone.png (lees met Read)
    phone.ps1 push <foto.jpg>...   # foto's naar de galerij (map Pictures/CardScanner)
    phone.ps1 clearphotos          # die map weer leegmaken
#>
param([Parameter(Position = 0, Mandatory)][string]$Command, [Parameter(Position = 1, ValueFromRemainingArguments)][string[]]$Rest)

$ErrorActionPreference = 'Stop'
$env:ADB_VENDOR_KEYS = 'C:\Users\speed\.android\adbkey'
$adb = 'C:\CardScanner\tools\platform-tools\adb.exe'
$serial = '192.168.1.224:5555'
$work = 'C:\CardScanner\work'

function Invoke-Adb { & $adb -s $serial @args }

function Assert-Phone {
    # adb-daemon los starten, anders erft hij de stdout-pipe en wacht de aanroeper (Bash-tool) eeuwig.
    if (-not (Get-Process adb -ErrorAction SilentlyContinue)) { Start-Process $adb 'start-server' -WindowStyle Hidden -Wait }
    if ((& $adb -s $serial get-state 2>$null) -ne 'device') {
        & $adb connect $serial *> $null
        Start-Sleep 2
        if ((& $adb -s $serial get-state 2>$null) -ne 'device') { throw "Telefoon $serial niet bereikbaar via adb." }
    }
    Invoke-Adb shell input keyevent KEYCODE_WAKEUP | Out-Null
    # Vergrendelscherm (zonder pincode) wegvegen; pocket mode blokkeert anders alle tikken.
    if ((Invoke-Adb shell 'dumpsys window | grep -c "isKeyguardShowing=true"') -ne '0') {
        Invoke-Adb shell 'settings put system oem_acc_anti_misoperation_screen 0; input swipe 540 1900 540 600 300' | Out-Null
        Start-Sleep 1
    }
}

function Get-Nodes {
    for ($i = 0; $i -lt 4; $i++) {
        $out = Invoke-Adb shell 'uiautomator dump /sdcard/ui.xml >/dev/null 2>&1; cat /sdcard/ui.xml; rm /sdcard/ui.xml'
        $xml = ($out -join "`n")
        $start = $xml.IndexOf('<?xml')
        if ($start -ge 0) { return ([xml]$xml.Substring($start)).SelectNodes('//node') }
        Start-Sleep 1
    }
    throw 'uiautomator gaf geen scherm terug.'
}

function Get-Center([string]$bounds) {
    if ($bounds -match '\[(\d+),(\d+)\]\[(\d+),(\d+)\]') {
        return @([int](([int]$Matches[1] + [int]$Matches[3]) / 2), [int](([int]$Matches[2] + [int]$Matches[4]) / 2))
    }
}

# Wachtwoordmanager en wachtwoordvelden nooit tonen.
function Test-Secret($n) {
    $n.password -eq 'true' -or $n.package -like 'com.lastpass*' -or $n.'resource-id' -match 'password|passwd'
}

Assert-Phone
switch ($Command) {
    'dump' {
        $nodes = Get-Nodes
        if ($nodes | Where-Object { $_.package -like 'com.lastpass*' }) { 'LastPass staat open: niet uitlezen. Druk op BACK of HOME.'; break }
        foreach ($n in $nodes) {
            $text = $n.text; $desc = $n.'content-desc'; $id = ($n.'resource-id' -replace '^.*?:id/', '')
            if (-not $text -and -not $desc -and $n.clickable -ne 'true' -and $n.class -notmatch 'EditText') { continue }
            if (Test-Secret $n) { $text = '<verborgen>' }
            $c = Get-Center $n.bounds
            $cls = $n.class -replace '^.*\.', ''
            "{0} | {1} | {2} | {3} | {4},{5}" -f $text, $desc, $id, $cls, $c[0], $c[1]
        }
    }
    # Een gewone 'input tap' komt op de 6T niet aan; een korte druk (swipe van 120 ms op dezelfde plek) wel.
    'tap' { Invoke-Adb shell input touchscreen swipe $Rest[0] $Rest[1] $Rest[0] $Rest[1] 120 }
    'taptext' {
        $want = $Rest -join ' '
        $n = Get-Nodes | Where-Object { -not (Test-Secret $_) -and ($_.text -eq $want -or $_.'content-desc' -eq $want) } | Select-Object -First 1
        if (-not $n) { $n = Get-Nodes | Where-Object { -not (Test-Secret $_) -and ($_.text -like "*$want*" -or $_.'content-desc' -like "*$want*") } | Select-Object -First 1 }
        if (-not $n) { throw "Niets gevonden met tekst '$want'." }
        $c = Get-Center $n.bounds
        Invoke-Adb shell input touchscreen swipe $c[0] $c[1] $c[0] $c[1] 120
        "getikt op '$($n.text)$($n.'content-desc')' ($($c[0]),$($c[1]))"
    }
    'type' {
        # input text kent geen spaties en geen newlines: per regel typen, spatie als %s, Enter met shift via keycombination ontbreekt -> regels los.
        $lines = ($Rest -join ' ') -split "`n"
        for ($i = 0; $i -lt $lines.Count; $i++) {
            $t = $lines[$i] -replace '([\\"`$&|;<>()''*?~!#])', '\$1' -replace ' ', '%s'
            if ($t) { Invoke-Adb shell "input text `"$t`"" }
            if ($i -lt $lines.Count - 1) { Invoke-Adb shell input keyevent KEYCODE_ENTER }
        }
    }
    'key' { Invoke-Adb shell input keyevent ("KEYCODE_" + $Rest[0].ToUpper()) }
    'swipe' {
        if ($Rest[0] -eq 'down') { Invoke-Adb shell input swipe 540 700 540 1800 400 } else { Invoke-Adb shell input swipe 540 1800 540 700 400 }
    }
    'open' {
        $pkg = @{ vinted = 'fr.vinted'; marktplaats = 'nl.marktplaats.android' }[$Rest[0]]
        if (-not $pkg) { $pkg = $Rest[0] }
        Invoke-Adb shell monkey -p $pkg -c android.intent.category.LAUNCHER 1 | Out-Null
        Start-Sleep 3
    }
    'shot' {
        $nodes = Get-Nodes
        if ($nodes | Where-Object { $_.package -like 'com.lastpass*' -or $_.password -eq 'true' }) { 'Wachtwoord of LastPass op het scherm: geen screenshot.'; break }
        New-Item -ItemType Directory -Force $work | Out-Null
        Invoke-Adb shell screencap -p /sdcard/shot.png
        Invoke-Adb pull /sdcard/shot.png "$work\phone.png" | Out-Null
        Invoke-Adb shell rm /sdcard/shot.png
        "$work\phone.png"
    }
    'push' {
        # Via /data/local/tmp en dan cp naar /storage/emulated/0: zo loopt het via de mediaopslag van Android
        # en staat de foto meteen in de galerij (nieuwste eerst in elke foto-kiezer).
        Invoke-Adb shell mkdir -p /storage/emulated/0/Pictures/CardScanner | Out-Null
        foreach ($f in $Rest) {
            $name = Split-Path $f -Leaf
            cmd /c "`"$adb`" -s $serial push `"$f`" /data/local/tmp/$name >nul 2>&1"
            Invoke-Adb shell "cp '/data/local/tmp/$name' '/storage/emulated/0/Pictures/CardScanner/$name'; rm '/data/local/tmp/$name'" | Out-Null
        }
        Start-Sleep 2
        $count = Invoke-Adb shell 'content query --uri content://media/external/images/media --projection relative_path | grep -c Pictures/CardScanner'
        "gepusht: $($Rest.Count), in galerij: $count (album CardScanner; wacht 3 s in de kiezer tot de miniaturen geladen zijn)"
    }
    'clearphotos' {
        Invoke-Adb shell 'rm -f /storage/emulated/0/Pictures/CardScanner/*' | Out-Null
        'leeg'
    }    default { throw "Onbekend commando '$Command'." }
}

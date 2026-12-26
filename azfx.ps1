# Azoth Extreme lighting runner.
#   azfx.ps1 -Design designs\name.json     apply a design (hardware / static / animated)
#   azfx.ps1 -Stop                         stop a running animation
#   azfx.ps1 -Status                       show device state and running animation
#   azfx.ps1 -Busy                         BUSY while a file is being sent to the screen, else FREE (touches nothing)
param([string]$Design, [string]$OledUpload, [string]$OledImage, [string]$OledLabel, [string]$OledSource, [int]$MaxFrames = 60, [int]$OledPreset = -1, [switch]$OledShowCustom, [switch]$Flash, [switch]$Stop, [switch]$Status, [switch]$Busy, [switch]$AudioTest, [switch]$Worker, [double]$Seconds = 0)
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
# While a file is being sent to the screen the keyboard belongs to that upload: no other command may compile, stop, start or
# send anything. This runs before everything else, so it also covers a freshly edited engine.
function Test-Upload {
    $m = $null
    try { $m = [System.Threading.Mutex]::OpenExisting("Global\AzothExOledUpload") } catch { return $false }
    try { if ($m.WaitOne(0)) { $m.ReleaseMutex(); return $false }; return $true }
    catch [System.Threading.AbandonedMutexException] { try { $m.ReleaseMutex() } catch {}; return $false }
    finally { $m.Dispose() }
}
$uploading = Test-Upload
if ($Busy) { if ($uploading) { "BUSY" } else { "FREE" }; return }
if ($uploading) { "BUSY: a file is being sent to the screen. Nothing was changed; try again when 'azfx.ps1 -Busy' says FREE."; exit 3 }
if ($Design) {   # a missing design must not cost the lighting that is running now
    $dp = if ([IO.Path]::IsPathRooted($Design)) { $Design } else { Join-Path $here $Design }
    if (-not (Test-Path -LiteralPath $dp)) { "design not found: $dp (nothing was changed)"; exit 2 }
}
$dll = Join-Path $here "AzLight.dll"
$srcs = @((Join-Path $here "AzHid.cs"), (Join-Path $here "AzFx.cs"))
$stale = -not (Test-Path $dll)
if (-not $stale) { foreach ($s in $srcs) { if ((Get-Item $s).LastWriteTime -gt (Get-Item $dll).LastWriteTime) { $stale = $true } } }
if ($stale) {
    $tmp = Join-Path $here ("AzLight_" + [guid]::NewGuid().ToString("N").Substring(0,8) + ".dll")
    Add-Type -Path $srcs -OutputAssembly $tmp -OutputType Library -ReferencedAssemblies UIAutomationClient, UIAutomationTypes, WindowsBase, System.Drawing
    try { Move-Item -Force $tmp $dll -ErrorAction Stop }
    catch {
        # DLL locked by a running animation: stop it, then swap in the new build
        Set-Content -Path (Join-Path $here "anim.stop") -Value "stop"
        $pf = Join-Path $here "anim.pid"
        if (Test-Path $pf) { $op = Get-Process -Id (Get-Content $pf | Select-Object -First 1) -ErrorAction SilentlyContinue; if ($op) { if (-not $op.WaitForExit(5000)) { Stop-Process -Id $op.Id -Force; Start-Sleep 1 } } }
        Remove-Item -ErrorAction SilentlyContinue $pf, (Join-Path $here "anim.stop")
        Move-Item -Force $tmp $dll
    }
}
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -Path $dll

. (Join-Path $here "switch-lib.ps1")
$pidFile  = Join-Path $here "anim.pid"
$stopFile = Join-Path $here "anim.stop"
$logFile  = Join-Path $here "azfx.log"
function Log($m) { $line = "{0:yyyy-MM-dd HH:mm:ss} {1}" -f (Get-Date), $m; Add-Content -Path $logFile -Value $line; $line }

function Get-Anim {
    if (Test-Path $pidFile) {
        $p = Get-Content $pidFile | Select-Object -First 1
        $proc = Get-Process -Id $p -ErrorAction SilentlyContinue
        if ($proc -and $proc.ProcessName -match "powershell") { return $proc }
    }
    return $null
}
function Stop-Anim {
    $proc = Get-Anim
    if ($proc) {
        Set-Content -Path $stopFile -Value "stop"
        if (-not $proc.WaitForExit(4000)) { Stop-Process -Id $proc.Id -Force }
        Log "stopped animation pid $($proc.Id)" | Out-Null
    }
    Remove-Item -ErrorAction SilentlyContinue $pidFile, $stopFile
}
function Hex2Rgb([string]$h) { $h = $h.TrimStart('#'); return @([Convert]::ToInt32($h.Substring(0,2),16), [Convert]::ToInt32($h.Substring(2,2),16), [Convert]::ToInt32($h.Substring(4,2),16)) }
$oledOffFlag = Join-Path $here "oled-off.flag"
function Oled-Power([bool]$on) {
    # 00 69 00 00 00 <1|0>: OLED screen on/off (same as G-Helper's SetOledEnabled); the stored image/animation is kept
    $d = [AzFx]::Open()
    try { $p = New-Object byte[] 6; $p[1] = 0x69; $p[5] = [byte]([int]$on); $r = $d.Xfer($p); $msg = "oled power " + $(if ($on) {"on"} else {"off"}) + " | IN " + [AzHid]::ToHex($r, 8) }
    finally { $d.Dispose() }
    Log $msg | Out-Null; return $msg
}
function Oled-WakeIfSilent { if (Test-Path $oledOffFlag) { Oled-Power $true | Out-Null; Remove-Item -ErrorAction SilentlyContinue $oledOffFlag } }
function Palette($arr) { $l = New-Object 'System.Collections.Generic.List[double[]]'; foreach ($c in $arr) { $r = Hex2Rgb $c; $l.Add([double[]]@($r[0],$r[1],$r[2])) }; return ,$l }

function Static-Rgb($j) {
    $rgb = New-Object byte[] (81*3)
    $base = Hex2Rgb $j.base
    for ($k = 0; $k -lt 81; $k++) { $rgb[$k*3]=$base[0]; $rgb[$k*3+1]=$base[1]; $rgb[$k*3+2]=$base[2] }
    if ($j.keys) {
        foreach ($prop in $j.keys.PSObject.Properties) {
            $idx = [Array]::IndexOf([AzFx]::Names, $prop.Name)
            if ($idx -ge 0) { $c = Hex2Rgb $prop.Value; $rgb[$idx*3]=$c[0]; $rgb[$idx*3+1]=$c[1]; $rgb[$idx*3+2]=$c[2] }
        }
    }
    return ,$rgb
}
function To-Scene($j, $match) {
    $s = New-Object AzScene
    $s.Name = [string]$j.name
    if ($j.brightness) { $s.Bright = [int]$j.brightness }
    if ($j.type -eq "static") { $s.StaticRgb = (Static-Rgb $j) }
    else { $s.Effect = [string]$j.effect; $s.Cols = (Palette $j.colors); if ($j.speed) { $s.Speed = [double]$j.speed }; if ($j.boost -eq $false -and $null -ne $j.boost) { $s.Boost = $false } }
    if ($match) { $s.Match = [string[]]@($match) }
    return $s
}

if ($Status) {
    $a = Get-Anim
    if ($a) { "animation running pid=$($a.Id): " + (Get-Content (Join-Path $here "anim.current") -ErrorAction SilentlyContinue) + " | scene: " + (Get-Content (Join-Path $here "scene.state") -ErrorAction SilentlyContinue); return }
    $d = [AzFx]::Open()
    try {
        $r = $d.Xfer([AzHid]::Hex("00 12 00"))
        $modes = @{0="Static";1="Breathing";2="ColorCycle";3="Reactive";4="Wave";5="Ripple";6="StarryNight";7="Quicksand";8="Current";9="RainDrop";15="Direct";241="Direct(host)"}
        "mode=" + $modes[[int]$r[10]] + " (0x{0:X2}) profile={1}" -f $r[10], $r[11]
        $b = $d.Xfer([AzHid]::Hex("00 12 01")); "battery={0}% charging={1}" -f $b[6], $b[9]
    } finally { $d.Dispose() }
    $a = Get-Anim; if ($a) { "animation running pid=$($a.Id): " + (Get-Content (Join-Path $here "anim.current") -ErrorAction SilentlyContinue) + " | scene: " + (Get-Content (Join-Path $here "scene.state") -ErrorAction SilentlyContinue) } else { "no animation running" }
    return
}
if ($AudioTest) { for ($i=0; $i -lt 30; $i++) { $p = [AzAudio]::Peaks(); "{0:F3} {1:F3} ok={2} {3}" -f $p[0], $p[1], [AzAudio]::Ok, [AzAudio]::LastError; Start-Sleep -Milliseconds 200 }; return }
. (Join-Path $here "recent-lib.ps1")
function Add-Recent([string]$label, [string]$source, [string]$bin) {
    $rdir = Join-Path $here "oled\recent"; New-Item -ItemType Directory -Force $rdir | Out-Null
    $rf = Join-Path $here "oled\recent.json"
    $list = Read-Recent $rf
    $key = if ($source) { $source } else { $bin }
    $sha = New-Object Security.Cryptography.SHA1Managed
    $id = ([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($key.ToLowerInvariant())))).Replace("-", "").Substring(0, 12)
    $cached = Join-Path $rdir "$id.bin"
    if ((Resolve-Path $bin).Path -ne $cached) { Copy-Item -Force $bin $cached }
    $new = New-Object System.Collections.ArrayList
    [void]$new.Add([pscustomobject]@{ id = $id; label = $label; source = $key; bin = $cached; time = (Get-Date).ToString("s") })
    foreach ($e in $list) { if ($e.id -ne $id) { [void]$new.Add($e) } }
    for ($i = 24; $i -lt $new.Count; $i++) { Remove-Item -ErrorAction SilentlyContinue $new[$i].bin }
    Write-Recent $rf ($new | Select-Object -First 24)
}
if ($OledImage) {
    if (-not $OledLabel) { $OledLabel = [IO.Path]::GetFileNameWithoutExtension($OledImage) }
    if (-not $OledSource) { $OledSource = $OledImage }
    $bin = Join-Path $here "oled\last-upload.bin"
    New-Item -ItemType Directory -Force (Join-Path $here "oled") | Out-Null
    $enc = [AzOled]::Encode($OledImage, $bin, $MaxFrames); "encoded: $enc"; Log "oled encode $(Split-Path -Leaf $OledImage): $enc" | Out-Null
    $OledUpload = $bin
}
if ($OledUpload) {
    # only one screen upload at a time: two interleaved uploads corrupt each other
    $script:oledMutex = New-Object System.Threading.Mutex($false, "Global\AzothExOledUpload")
    if (-not $script:oledMutex.WaitOne(0)) { "BUSY: another screen upload is running"; Log "oled upload refused: busy" | Out-Null; return }
    $f = if ([IO.Path]::IsPathRooted($OledUpload)) { $OledUpload } else { Join-Path $here $OledUpload }
    try { Oled-WakeIfSilent } catch { Log "oled wake failed: $($_.Exception.Message)" | Out-Null }
    $wasRunning = Get-Anim; $resume = $null
    if ($wasRunning) { $resume = (Get-Content -Raw -Encoding UTF8 (Join-Path $here "last-design.txt") -ErrorAction SilentlyContinue); Stop-Anim }
    try {
        $res = [AzOled]::Upload($f, $true); $res; Log ("oled upload " + (Split-Path -Leaf $f) + ": " + ($res -replace "`r?`n", " | ")) | Out-Null
        if ($res -match "show ack=00 61 03") {
            if (-not $OledLabel) { $OledLabel = [IO.Path]::GetFileNameWithoutExtension($f) }
            if (-not $OledSource) { $OledSource = $f }
            Add-Recent $OledLabel $OledSource $f
        }
    }
    finally { try { $script:oledMutex.ReleaseMutex() } catch {}; if ($resume -and (Test-Path $resume.Trim())) { Start-Process -FilePath "powershell.exe" -WindowStyle Hidden -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$($MyInvocation.MyCommand.Path)`" -Design `"$($resume.Trim())`"" } }
    return
}
if ($OledPreset -ge 0 -or $OledShowCustom) {
    # switch the screen to one of the 6 firmware animations (00 61 00 00 00 idx) or back to the uploaded custom one (00 61 03)
    if ($OledPreset -gt 5) { throw "OledPreset must be 0-5" }
    $m = New-Object System.Threading.Mutex($false, "Global\AzothExOledUpload")
    if (-not $m.WaitOne(0)) { "BUSY: a screen upload is running"; return }
    $wasRunning = Get-Anim; $resume = $null
    if ($wasRunning) { $resume = (Get-Content -Raw -Encoding UTF8 (Join-Path $here "last-design.txt") -ErrorAction SilentlyContinue); Stop-Anim }
    try {
        try { Oled-WakeIfSilent } catch {}
        $d = [AzFx]::Open()
        try {
            $p = New-Object byte[] 6; $p[1] = 0x61
            if ($OledShowCustom) { $p[2] = 0x03; $what = "custom" } else { $p[2] = 0x00; $p[5] = [byte]$OledPreset; $what = "preset $OledPreset" }
            $r = $d.Xfer($p); $msg = "oled show $what | IN " + [AzHid]::ToHex($r, 8)
        } finally { $d.Dispose() }
        Log $msg | Out-Null; $msg
    } finally {
        try { $m.ReleaseMutex() } catch {}
        if ($resume -and (Test-Path $resume.Trim())) { Start-Process -FilePath "powershell.exe" -WindowStyle Hidden -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$($MyInvocation.MyCommand.Path)`" -Design `"$($resume.Trim())`"" }
    }
    return
}
if ($Flash) { Set-Content -Path (Join-Path $here "flash.trigger") -Value "1"; "flash requested"; return }
if ($Stop) { Stop-Anim; "stopped"; return }
if (-not $Design) { throw "need -Design, -Stop or -Status" }

$path = if ([IO.Path]::IsPathRooted($Design)) { $Design } else { Join-Path $here $Design }
$j = Get-Content -Raw -Encoding UTF8 $path | ConvertFrom-Json
if ($j.brightness) { [AzFx]::Brightness = [int]$j.brightness }

if ($Worker) {
    # long-running animation process (single animated design, or a scene set)
    Set-Content -Path $pidFile -Value $PID
    Set-Content -Path (Join-Path $here "anim.current") -Value $j.name -Encoding UTF8
    [AzFx]::Brightness = 100
    $list = New-Object 'System.Collections.Generic.List[AzScene]'
    if ($j.type -eq "scenes") { foreach ($sc in $j.scenes) { $list.Add((To-Scene $sc.design $sc.match)) } }
    else { $list.Add((To-Scene $j $null)) }
    $fps = if ($j.fps) { [int]$j.fps } else { 30 }
    $watchApp = if ($env:AZ_NOTIFY_APP) { $env:AZ_NOTIFY_APP } else { "Claude_" }
    Start-Process -FilePath "powershell.exe" -WindowStyle Hidden -ArgumentList "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$(Join-Path $here 'notif-watch.ps1')`" -ParentPid $PID -App `"$watchApp`"" | Out-Null
    if ($j.rotate) { [AzDirector]::RotateSec = [double]$j.rotate }
    $res = [AzDirector]::Run($list, $fps, $stopFile, (Join-Path $here "scene.state"))
    Log "animation '$($j.name)' ended: $res" | Out-Null
    Remove-Item -ErrorAction SilentlyContinue $pidFile
    return
}

Set-Content -Path (Join-Path $here "last-design.txt") -Value (Resolve-Path -LiteralPath $path).ProviderPath -Encoding UTF8   # what an upload brings back, whoever applied it
# an animation is already running: hand it the new design instead of restarting it
if ($Seconds -le 0 -and (Switch-Live $here $j)) {
    $sw = Join-Path $here "switch.txt"
    for ($i = 0; $i -lt 20 -and ((Test-Path $sw) -or -not (Test-Switched $here $j.name)); $i++) { Start-Sleep -Milliseconds 100 }
    if (Test-Switched $here $j.name) { Log "switched live to '$($j.name)'"; return }
    Log "live switch to '$($j.name)' was not taken, restarting" | Out-Null
    Remove-Item -ErrorAction SilentlyContinue $sw
}
Stop-Anim
Remove-Item -ErrorAction SilentlyContinue (Join-Path $here "flash.trigger")   # drop stale lighthouse requests
if ($j.type -ne "silent") { try { Oled-WakeIfSilent } catch { Log "oled wake failed: $($_.Exception.Message)" | Out-Null } }
switch ($j.type) {
    "silent" {
        # sleep mode: every key dark, screen off, no animation worker and no notification watcher (so no lighthouse)
        $d = [AzFx]::Open()
        try {
            $d.Xfer([AzFx]::Aura(15, 0, 100, @(0,0,0), @(0,0,0), @(0,0,0), 0)) | Out-Null
            $ok = [AzFx]::SendFrame($d, (New-Object byte[] (81*3)))
            # also blank every LED id the 81-key map does not cover (indicators / unmapped LEDs keep their old colour otherwise)
            $acks = 0
            for ($base = 0; $base -lt 144; $base += 14) {
                $cnt = [Math]::Min(14, 144 - $base); $p = New-Object byte[] (5 + $cnt * 4)
                $p[1] = 0xC0; $p[2] = 0x81; $p[3] = $cnt
                for ($k = 0; $k -lt $cnt; $k++) { $p[5 + $k * 4] = [byte]($base + $k) }
                $r = $d.Xfer($p); if ($r -and $r[1] -eq 0xC0 -and $r[2] -eq 0x82) { $acks++ }
            }
        } finally { $d.Dispose() }
        Log "silent: blanked LED ids 0-143, acks=$acks" | Out-Null
        $o = Oled-Power $false; Set-Content -Path $oledOffFlag -Value "1"
        $o
        Log "applied silent '$($j.name)' keys-dark=$ok" | Out-Null
    }
    "hardware" {
        $modeIds = @{static=0;breathing=1;colorcycle=2;reactive=3;wave=4;ripple=5;starrynight=6;quicksand=7;current=8;raindrop=9}
        $m = $modeIds[[string]$j.mode.ToLower()]
        $sp = @{slow=255;normal=30;fast=10}[[string]$j.speed]; if (-not $sp) { $sp = 30 }
        $br = if ($j.brightness) { [int]$j.brightness } else { 100 }
        $d = [AzFx]::Open()
        try {
            if ($m -eq 4 -or $m -eq 5 -or $m -eq 7) {
                # Azoth needs wave/ripple/quicksand as a chunk sequence (tags 2..0 or 1..0), random colours
                $first = if ($m -eq 7) { 1 } else { 2 }
                for ($tag = $first; $tag -ge 0; $tag--) {
                    $p = New-Object byte[] 16; $p[1]=0x51; $p[2]=0x2C; $p[3]=$m; $p[4]=$tag
                    if ($tag -eq $first) { $p[5]=$sp; $p[6]=[Math]::Min(100,$br); $p[7]=1; $p[9]=2 }
                    $r = $d.Xfer($p); "OUT " + [AzHid]::ToHex($p,10) + " | IN " + [AzHid]::ToHex($r,10)
                }
            } else {
                $c1 = if ($j.color1) { Hex2Rgb $j.color1 } else { @(0,0,0) }
                $c2 = if ($j.color2) { Hex2Rgb $j.color2 } else { @(0,0,0) }
                $c3 = if ($j.color3) { Hex2Rgb $j.color3 } else { @(0,0,0) }
                $cm = 0
                if (($c1 -join ',') -eq '0,0,0') { $cm = 1 } elseif ($j.color2 -and $m -in 1,3,6,8,9) { $cm = 16 }
                $p = [AzFx]::Aura($m, $sp, $br, $c1, $c2, $c3, $cm)
                $r = $d.Xfer($p); "OUT " + [AzHid]::ToHex($p,19) + " | IN " + [AzHid]::ToHex($r,12)
            }
        } finally { $d.Dispose() }
        Log "applied hardware '$($j.name)'"
    }
    "static" {
        $rgb = New-Object byte[] (81*3)
        $base = Hex2Rgb $j.base
        for ($k = 0; $k -lt 81; $k++) { $rgb[$k*3]=$base[0]; $rgb[$k*3+1]=$base[1]; $rgb[$k*3+2]=$base[2] }
        if ($j.keys) {
            foreach ($prop in $j.keys.PSObject.Properties) {
                $idx = [Array]::IndexOf([AzFx]::Names, $prop.Name)
                if ($idx -ge 0) { $c = Hex2Rgb $prop.Value; $rgb[$idx*3]=$c[0]; $rgb[$idx*3+1]=$c[1]; $rgb[$idx*3+2]=$c[2] }
            }
        }
        $d = [AzFx]::Open()
        try {
            $d.Xfer([AzFx]::Aura(15, 0, 100, @(0,0,0), @(0,0,0), @(0,0,0), 0)) | Out-Null
            $ok = [AzFx]::SendFrame($d, $rgb)
        } finally { $d.Dispose() }
        Log "applied static '$($j.name)' ok=$ok"
    }
    { $_ -in "animated","scenes","static" } {
        $args2 = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$($MyInvocation.MyCommand.Path)`" -Worker -Design `"$path`" -Seconds $Seconds"
        $proc = Start-Process -FilePath "powershell.exe" -ArgumentList $args2 -WindowStyle Hidden -PassThru
        if ($Seconds -gt 0) { Start-Process -FilePath "cmd.exe" -ArgumentList "/c timeout /t $([int]$Seconds) /nobreak >nul & echo stop> `"$stopFile`"" -WindowStyle Hidden }
        Start-Sleep -Seconds 3
        Log "started animation '$($j.name)' pid $($proc.Id) running=$(-not $proc.HasExited)"
    }
    default { throw "unknown design type $($j.type)" }
}

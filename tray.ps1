# 夜魔 EX 灯效切换器 — tray icon menu for switching lighting designs.
# Launch with launch-tray.vbs (no console window).   tray.ps1 -SelfTest builds the menu without showing it and prints timings.
#
# How it stays quick: the menu is built once and kept. Opening it only refreshes ticks and titles. Files are looked at every few
# seconds while the menu is closed, and only then is it rebuilt. Icons are made one at a time in idle moments and kept in .cache.
param([switch]$SelfTest)
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$logFile = Join-Path $here "tray.log"
trap { Add-Content -Path $logFile -Value ("{0:s} ERROR {1}" -f (Get-Date), $_); continue }

# single instance
if (-not $SelfTest) {
    $mutex = New-Object System.Threading.Mutex($false, "AzothExLightTray")
    if (-not $mutex.WaitOne(0)) { return }
}

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
. (Join-Path $here "recent-lib.ps1")
. (Join-Path $here "switch-lib.ps1")
# any error inside a menu handler goes to tray.log instead of the .NET crash dialog
[System.Windows.Forms.Application]::SetUnhandledExceptionMode([System.Windows.Forms.UnhandledExceptionMode]::CatchException)
[System.Windows.Forms.Application]::add_ThreadException({ param($s, $e) Add-Content -Path $logFile -Value ("{0:s} HANDLER ERROR {1}" -f (Get-Date), $e.Exception.Message) -Encoding UTF8 })
Add-Type -Namespace AzTray -Name Power -MemberDefinition '[DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint f);'

$azfx = Join-Path $here "azfx.ps1"
$designDir = Join-Path $here "designs"
$startupLnk = Join-Path ([Environment]::GetFolderPath("Startup")) "夜魔EX灯效.lnk"
$lastFile = Join-Path $here "last-design.txt"
$gifDir = "C:\AzothGif"
# personal links live in local-config.json (not in git), e.g. { "benchUrl": "https://..." }
$benchUrl = ""
$localCfg = Join-Path $here "local-config.json"
if (Test-Path $localCfg) { try { $benchUrl = [string]((Get-Content -Raw -Encoding UTF8 $localCfg | ConvertFrom-Json).benchUrl) } catch {} }

function Run-Azfx([string]$argText, [bool]$wait = $false) {
    $p = Start-Process -FilePath "powershell.exe" -WindowStyle Hidden -PassThru `
        -ArgumentList "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$azfx`" $argText"
    if ($wait) { $p.WaitForExit(20000) | Out-Null }
}
function Read-Json($path) { return ([IO.File]::ReadAllText($path) | ConvertFrom-Json) }
function Current-Name {
    $f = Join-Path $here "anim.current"; $pf = Join-Path $here "anim.pid"
    if ((Test-Path $pf) -and (Get-Process -Id (Get-Content $pf | Select-Object -First 1) -ErrorAction SilentlyContinue)) {
        return (Get-Content -Raw -Encoding UTF8 $f -ErrorAction SilentlyContinue).Trim()
    }
    if (Test-Path $lastFile) { return (Read-Json (Get-Content -Raw -Encoding UTF8 $lastFile).Trim()).name }
    return ""
}
function Start-OledJob([string]$argText, [string]$label) {
    Add-Content -Path $logFile -Value ("{0:s} oled job: {1}" -f (Get-Date), $label) -Encoding UTF8
    if ($script:oledProc -and -not $script:oledProc.HasExited) { Add-Content -Path $logFile -Value ("{0:s} oled job refused: busy" -f (Get-Date)); $script:tray.ShowBalloonTip(1500, "夜魔 EX", "屏幕还在上传上一个文件，请稍等", [System.Windows.Forms.ToolTipIcon]::None); return }
    $out = Join-Path $here "oled\tray-upload.out"
    $script:oledLabel = $label; $script:oledOut = $out
    $script:oledProc = Start-Process -FilePath "powershell.exe" -NoNewWindow -PassThru -RedirectStandardOutput $out `
        -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$azfx`" $argText"
    $script:tray.ShowBalloonTip(2000, "夜魔 EX", "正在上传到屏幕：$label（大动图要一两分钟，灯效会暂停）", [System.Windows.Forms.ToolTipIcon]::None)
    $script:oledTimer.Start()
}
function Screen-Cmd([string]$argText, [string]$label) {
    if ($script:oledProc -and -not $script:oledProc.HasExited) { $script:tray.ShowBalloonTip(1500, "夜魔 EX", "屏幕还在上传，完成后再切", [System.Windows.Forms.ToolTipIcon]::None); return }
    Add-Content -Path $logFile -Value ("{0:s} screen cmd: {1}" -f (Get-Date), $argText) -Encoding UTF8
    $script:screenNow = $label
    Run-Azfx $argText
}
function Uploading { return (($script:oledProc -and -not $script:oledProc.HasExited) -or (Test-ScreenUpload)) }
function Apply($path) {
    if (Uploading) { $script:tray.ShowBalloonTip(2000, "夜魔 EX", "屏幕正在上传：" + $script:oledLabel + "。传完再切灯效，避免撞车", [System.Windows.Forms.ToolTipIcon]::None); return }
    $j = Read-Json $path
    Set-Content -Path $lastFile -Value $path -Encoding UTF8
    # a running animation takes the new design over at once; if it has not done so shortly, start it the long way
    if (Switch-Live $here $j) { $script:pendingPath = $path; $script:pendingName = [string]$j.name; $script:pendingTimer.Stop(); $script:pendingTimer.Start() }
    else { Run-Azfx "-Design `"$path`"" }
    $script:tray.ShowBalloonTip(1500, "夜魔 EX", "切换到：" + $j.name, [System.Windows.Forms.ToolTipIcon]::None)
}

# ---------- menu thumbnails: every lighting effect shows a tiny keyboard frame rendered by the real engine,
# every screen GIF shows a frame of itself. These functions only draw; the cache is further down.
$script:TW = 48; $script:TH = 24
function Thumb-Size { New-Object System.Drawing.Size($script:TW, $script:TH) }
function Init-Engine {
    $dllPath = Join-Path $here "AzLight.dll"
    if (-not (Test-Path $dllPath)) { return }
    $stamp = (Get-Item $dllPath).LastWriteTimeUtc.Ticks
    if ($script:engStamp -eq $stamp) { return }
    $script:engStamp = $stamp
    try {
        # load from bytes so the tray never locks AzLight.dll (azfx.ps1 rebuilds it)
        $asm = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($dllPath))
        $script:engType = $asm.GetType("AzFx")
        $script:engRender = $script:engType.GetMethod("Render")
        $kr = $asm.GetType("AzKeyRate"); if ($kr) { $kr.GetField("ForceLevel").SetValue($null, [double]1) }   # don't start key polling in the tray
        $script:kNames = $script:engType.GetField("Names").GetValue($null)
        $script:kX = $script:engType.GetField("X").GetValue($null)
        $script:kRow = $script:engType.GetField("Row").GetValue($null)
    } catch { $script:engRender = $null; Add-Content -Path $logFile -Value ("{0:s} thumb engine load failed: {1}" -f (Get-Date), $_.Exception.Message) }
}
function Key-Width([string]$n) {
    switch ($n) { "Space" { 6.25 } "Bksp" { 2 } "Tab" { 1.5 } "\" { 1.5 } "Caps" { 1.75 } "Enter" { 2.25 } "Shift" { 2.25 } "RShift" { 1.75 } "Ctrl" { 1.25 } "Win" { 1.25 } "Alt" { 1.25 } default { 1 } }
}
function Hex-Rgb([string]$h) { $h = $h.TrimStart('#'); ,([double[]]@([Convert]::ToInt32($h.Substring(0,2),16), [Convert]::ToInt32($h.Substring(2,2),16), [Convert]::ToInt32($h.Substring(4,2),16))) }
function Hue-Rgb([double]$h) {
    $h = ($h - [Math]::Floor($h)) * 6; $q = [int][Math]::Floor($h); $f = $h - $q; $u = [int](255 * $f); $d = 255 - $u
    if ($q -eq 0) { return ,@(255, $u, 0) } elseif ($q -eq 1) { return ,@($d, 255, 0) } elseif ($q -eq 2) { return ,@(0, 255, $u) }
    elseif ($q -eq 3) { return ,@(0, $d, 255) } elseif ($q -eq 4) { return ,@($u, 0, 255) } else { return ,@(255, 0, $d) }
}
function Draw-Keys([byte[]]$rgb) {
    $bmp = New-Object System.Drawing.Bitmap $script:TW, $script:TH
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::FromArgb(255, 16, 14, 20))
    $sx = ($script:TW - 2) / 16.0; $sy = 3.1; $oy = [Math]::Floor(($script:TH - 6 * $sy) / 2)
    for ($i = 0; $i -lt $script:kNames.Length; $i++) {
        $w = Key-Width ([string]$script:kNames[$i])
        $r = [int]$rgb[$i*3]; $gg = [int]$rgb[$i*3+1]; $b = [int]$rgb[$i*3+2]
        if ($r + $gg + $b -lt 30) { $r = 38; $gg = 36; $b = 44 }      # keep the layout visible on dark keys
        $br = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, $r, $gg, $b))
        $x0 = 1 + ($script:kX[$i] - $w / 2) * $sx
        $g.FillRectangle($br, [single]$x0, [single]($oy + $script:kRow[$i] * $sy), [single]([Math]::Max(1, $w * $sx - 0.8)), [single]2.4)
        $br.Dispose()
    }
    $g.Dispose(); return $bmp
}
function Design-Thumb($j, [string]$path) {
    try {
        Init-Engine
        if (-not $script:kNames) { return $null }
        $n = $script:kNames.Length; $acc = [byte[]]::new($n * 3)
        if ($j.type -eq "animated" -and $script:engRender) {
            $cols = New-Object 'System.Collections.Generic.List[double[]]'
            foreach ($c in $j.colors) { $cols.Add((Hex-Rgb $c)) }
            $buf = [byte[]]::new($n * 3)
            # sparse effects (a few moving objects) get the brightest of several moments; everything else one moment
            $times = if (@("glitch","balls","dragons","ecg","pendulum","orb","wheel") -contains [string]$j.effect) { @(1.3, 2.9, 4.7, 6.1) } else { @(2.9) }
            # slash is one plain colour until a key is pressed: press G for its icon and keep the moment of the cut
            $slash = ([string]$j.effect -eq "slash"); if ($slash) { $times = @(2.9, 2.91, 3.0) }
            foreach ($t in $times) {
                if ($slash) { [Array]::Clear($acc, 0, $acc.Length); if ($t -eq 2.91) { [void]$script:engType.GetMethod("Hit").Invoke($null, [object[]]@([int]48)) } }
                $argv = [object[]]::new(5)
                $argv[0] = [string]$j.effect; $argv[1] = [double]$t; $argv[2] = $cols.PSObject.BaseObject; $argv[3] = $buf; $argv[4] = $null
                [void]$script:engRender.Invoke($null, $argv)
                for ($k = 0; $k -lt $acc.Length; $k++) { if ($buf[$k] -gt $acc[$k]) { $acc[$k] = $buf[$k] } }
            }
        } elseif ($j.type -eq "hardware") {
            $c1 = if ($j.color1) { Hex-Rgb $j.color1 } else { $null }; $c2 = if ($j.color2) { Hex-Rgb $j.color2 } else { $c1 }
            for ($i = 0; $i -lt $n; $i++) {
                if ($c1) { $c = if (($i % 3) -eq 1 -and $c2) { $c2 } else { $c1 } }
                else { $c = Hue-Rgb ($script:kX[$i] / 16.0) }
                $acc[$i*3] = [byte]$c[0]; $acc[$i*3+1] = [byte]$c[1]; $acc[$i*3+2] = [byte]$c[2]
            }
        } elseif ($j.type -eq "static") {
            $base = if ($j.base) { Hex-Rgb $j.base } else { @(0,0,0) }
            for ($i = 0; $i -lt $n; $i++) { $acc[$i*3] = [byte]$base[0]; $acc[$i*3+1] = [byte]$base[1]; $acc[$i*3+2] = [byte]$base[2] }
            if ($j.keys) { foreach ($pp in $j.keys.PSObject.Properties) { $ix = [Array]::IndexOf($script:kNames, $pp.Name); if ($ix -ge 0) { $c = Hex-Rgb $pp.Value; $acc[$ix*3] = [byte]$c[0]; $acc[$ix*3+1] = [byte]$c[1]; $acc[$ix*3+2] = [byte]$c[2] } } }
        } elseif ($j.type -eq "scenes") {
            for ($i = 0; $i -lt $n; $i++) { $q = $i % 4; $c = @(@(255,0,0), @(255,180,0), @(0,200,255), @(140,0,255))[$q]; $acc[$i*3] = [byte]$c[0]; $acc[$i*3+1] = [byte]$c[1]; $acc[$i*3+2] = [byte]$c[2] }
        }   # silent stays dark
        $bmp = Draw-Keys $acc
        return $bmp
    } catch { Add-Content -Path $logFile -Value ("{0:s} thumb failed {1}: {2}" -f (Get-Date), $path, $_.Exception.Message); return $null }
}
function Gif-Thumb([string]$path) {
    try {
        if (-not $path -or -not (Test-Path $path)) { return $null }
        $bytes = [IO.File]::ReadAllBytes($path); $ms = New-Object IO.MemoryStream(,$bytes)
        $img = [System.Drawing.Image]::FromStream($ms)
        try { $fd = New-Object System.Drawing.Imaging.FrameDimension($img.FrameDimensionsList[0]); $cnt = $img.GetFrameCount($fd); if ($cnt -gt 1) { [void]$img.SelectActiveFrame($fd, [int][Math]::Floor($cnt * 0.45)) } } catch {}
        $bmp = New-Object System.Drawing.Bitmap $script:TW, $script:TH
        $g = [System.Drawing.Graphics]::FromImage($bmp); $g.Clear([System.Drawing.Color]::Black)
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $w = $script:TW; $h = [int][Math]::Round($w * $img.Height / [double]$img.Width); if ($h -gt $script:TH) { $h = $script:TH; $w = [int][Math]::Round($h * $img.Width / [double]$img.Height) }
        $g.DrawImage($img, [int](($script:TW - $w) / 2), [int](($script:TH - $h) / 2), $w, $h)
        $g.Dispose(); $img.Dispose(); $ms.Dispose()
        return $bmp
    } catch { Add-Content -Path $logFile -Value ("{0:s} gif thumb failed {1}: {2}" -f (Get-Date), $path, $_.Exception.Message); return $null }
}
function Preset-Gif([string]$name) {
    $lib = Join-Path $here "oled\library"
    if (Test-Path $lib) { $d = Get-ChildItem $lib -Directory | Where-Object { $_.Name -match ("\b" + [regex]::Escape($name) + "$") } | Select-Object -First 1
        if ($d) { $f = Get-ChildItem $d.FullName -File -Filter "01 *" | Select-Object -First 1; if ($f) { return $f.FullName } } }
    $g = Join-Path $here ("oled\gearlink\" + $name + ".gif"); if (Test-Path $g) { return $g }
    return $null
}
function Fix-Scaling($items) {
    foreach ($it in $items) {
        if ($it -is [System.Windows.Forms.ToolStripMenuItem] -and $it.DropDownItems.Count -gt 0) {
            $it.DropDown.ImageScalingSize = (Thumb-Size); Fix-Scaling $it.DropDownItems
        }
    }
}

# ---------- thumbnail cache: memory, then .cache\thumbs, else drawn later, one per idle tick
$script:cacheDir = Join-Path $here ".cache\thumbs"
[void][IO.Directory]::CreateDirectory($script:cacheDir)
$script:mem = @{}                                                   # key -> bitmap
$script:want = @{}                                                  # key -> menu items waiting for (or showing) this picture
$script:todo = New-Object System.Collections.Queue
$script:queued = @{}
$script:md5 = [Security.Cryptography.MD5]::Create()
function Thumb-File([string]$key) { return (Join-Path $script:cacheDir ([BitConverter]::ToString($script:md5.ComputeHash([Text.Encoding]::UTF8.GetBytes($key))).Replace("-", "") + ".png")) }
function Set-Thumb($item, [string]$kind, [string]$path, [long]$ticks, $j) {
    # gives the item its picture now if there is one, and queues it for drawing if there is none or the engine is newer
    if (-not $path) { return }
    $key = "3|$kind|$path|$ticks"
    if (-not $script:want.ContainsKey($key)) { $script:want[$key] = New-Object System.Collections.ArrayList }
    [void]$script:want[$key].Add($item)
    $stale = $false
    if (-not $script:mem.ContainsKey($key)) {
        $f = Thumb-File $key
        if ([IO.File]::Exists($f)) {
            try {
                $ms = New-Object IO.MemoryStream(,[IO.File]::ReadAllBytes($f)); $tmp = [System.Drawing.Image]::FromStream($ms)
                $script:mem[$key] = New-Object System.Drawing.Bitmap $tmp; $tmp.Dispose(); $ms.Dispose()
                $stale = ($kind -eq "d" -and $j.type -eq "animated" -and [IO.File]::GetLastWriteTimeUtc($f) -lt $script:dllTime)
            } catch {}
        }
    }
    if ($script:mem.ContainsKey($key)) { $item.Image = $script:mem[$key] }
    if ((-not $script:mem.ContainsKey($key) -or $stale) -and -not $script:queued.ContainsKey($key)) {
        $script:queued[$key] = $true; $script:todo.Enqueue(@($key, $kind, $path, $j))
    }
}
function Draw-Next {
    # one picture; returns $false when nothing is left
    if ($script:todo.Count -eq 0) { return $false }
    $q = $script:todo.Dequeue(); $key = $q[0]; $script:queued.Remove($key)
    $bmp = if ($q[1] -eq "d") { Design-Thumb $q[3] $q[2] } else { Gif-Thumb $q[2] }
    if ($bmp) {
        $script:mem[$key] = $bmp
        try { $bmp.Save((Thumb-File $key), [System.Drawing.Imaging.ImageFormat]::Png) } catch {}
        if ($script:want.ContainsKey($key)) { foreach ($it in $script:want[$key]) { if (-not $it.IsDisposed) { $it.Image = $bmp } } }
    }
    return $true
}

# icon: small red ring on dark, drawn at runtime
$bmp = New-Object System.Drawing.Bitmap 32, 32
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = "AntiAlias"; $g.Clear([System.Drawing.Color]::Transparent)
$g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 20, 16, 24))), 2, 8, 28, 16)
$g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 255, 10, 30))), 6, 11, 10, 10)
$g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 255, 190, 61))), 18, 11, 10, 10)
$g.Dispose()
$icon = [System.Drawing.Icon]::FromHandle($bmp.GetHicon())

$tray = New-Object System.Windows.Forms.NotifyIcon
$tray.Icon = $icon; $tray.Text = "夜魔 EX 灯效"; $tray.Visible = $true
$menu = New-Object System.Windows.Forms.ContextMenuStrip
$tray.ContextMenuStrip = $menu

$order = @("showcase.json","inkwar-redblue.json","inkwar-pinkgold.json","inkwar-purpleyellow.json","inkwar-orangeteal.json","hive-pinkgold.json","hive-redgold.json","hive-glacier.json","hive-lime.json","slash-red.json","slash-gold.json","slash-pink.json","slash-green.json","slash-white.json","score-pinkcyan.json","score-redgold.json","score-pinkgold.json","score-aurora.json","chilun.json","orb.json","balls.json","glitch-cyan.json","glitch-gold.json","glitch-purple.json","glitch-red.json","pendulum.json","dragons.json","dragons_gold.json","ecg.json","ecg_green.json","rainbow-wave.json","rainbow-diag.json","rainbow-ring.json","rainbow-spin.json","rainbow-cycle.json","hw-static.json","hw-breathing.json","hw-colorcycle.json","hw-wave.json","hw-ripple.json","hw-reactive.json","hw-starrynight.json","hw-quicksand.json","hw-current.json","hw-raindrop.json","smart-scenes.json","hw-gold-starry.json","silent.json")
$groups = [ordered]@{ "scenes" = "轮播 / 场景"; "animated" = "动画"; "static" = "逐键"; "hardware" = "官方灯效（键盘自带）"; "silent" = "静默" }

$script:rank = @{}; for ($i = 0; $i -lt $order.Count; $i++) { $script:rank[$order[$i]] = $i }
$script:parsed = @{}                                                # path -> @(ticks, design); a design file is read once per change
function Get-Designs {
    $list = New-Object System.Collections.ArrayList
    foreach ($f in (New-Object IO.DirectoryInfo $designDir).GetFiles("*.json")) {
        if ($f.Name -like "test-*" -or $f.Name -eq "queue.json") { continue }
        $t = $f.LastWriteTimeUtc.Ticks; $c = $script:parsed[$f.FullName]
        if (-not $c -or $c[0] -ne $t) { try { $c = @($t, (Read-Json $f.FullName)); $script:parsed[$f.FullName] = $c } catch { continue } }
        $rk = $script:rank[$f.Name]; if ($null -eq $rk) { $rk = 999 }
        [void]$list.Add([pscustomobject]@{ Rank = $rk; File = $f.Name; Path = $f.FullName; Ticks = $t; J = $c[1] })
    }
    return @($list | Sort-Object Rank, File)
}
$script:libDir = Join-Path $here "oled\library"; $script:recentFile = Join-Path $here "oled\recent.json"
function Menu-Signature {
    # changes whenever the menu would look different apart from its ticks
    $sb = New-Object Text.StringBuilder
    foreach ($f in (New-Object IO.DirectoryInfo $designDir).GetFiles("*.json")) { [void]$sb.Append($f.Name).Append($f.LastWriteTimeUtc.Ticks) }
    if ([IO.Directory]::Exists($script:libDir)) { foreach ($f in (New-Object IO.DirectoryInfo $script:libDir).GetFiles("*", [IO.SearchOption]::AllDirectories)) { [void]$sb.Append($f.FullName).Append($f.LastWriteTimeUtc.Ticks) } }
    [void]$sb.Append([IO.File]::GetLastWriteTimeUtc($script:recentFile).Ticks).Append([IO.File]::GetLastWriteTimeUtc((Join-Path $here "AzLight.dll")).Ticks)
    return $sb.ToString()
}
function New-Item2([string]$text) { return (New-Object System.Windows.Forms.ToolStripMenuItem $text) }
$script:onDesign = { param($s, $e) Apply $s.Tag }
$script:onRecent = { param($s, $e) $t = $s.Tag; $script:screenNow = $null
    Start-OledJob ("-OledUpload `"" + $t.bin + "`" -OledLabel `"" + $t.label + "`" -OledSource `"" + $t.source + "`"") ([string]$t.label) }
$script:onLibrary = { param($s, $e) $t = $s.Tag; $script:screenNow = $null
    Start-OledJob ("-OledImage `"" + $t[0] + "`" -MaxFrames 200 -OledLabel `"" + $t[1] + "`"") ([string]$t[1]) }

function Build-Menu {
    $old = @($menu.Items); $menu.SuspendLayout(); $menu.Items.Clear()
    $script:want = @{}
    $script:dllTime = [IO.File]::GetLastWriteTimeUtc((Join-Path $here "AzLight.dll"))
    $script:designItems = New-Object System.Collections.ArrayList   # @(item, name, parent)
    $script:recentItems = New-Object System.Collections.ArrayList   # @(item, label)
    $script:libItems = New-Object System.Collections.ArrayList      # @(item, label, parent)
    $script:presetItems = New-Object System.Collections.ArrayList
    $title = $menu.Items.Add("夜魔 EX"); $title.Enabled = $false
    [void]$menu.Items.Add("-")

    # --- keyboard
    $script:kbMenu = New-Item2 "键盘区 · 灯效"; [void]$menu.Items.Add($script:kbMenu); $kb = $script:kbMenu.DropDownItems
    $designs = Get-Designs
    foreach ($gk in $groups.Keys) {
        # one entry per effect family; a family with several colour skins gets a submenu
        $fams = [ordered]@{}
        foreach ($d in $designs) { if ($d.J.type -eq $gk) {
            $fam = if ($d.J.family) { [string]$d.J.family } else { [string]$d.J.name }
            if (-not $fams.Contains($fam)) { $fams[$fam] = New-Object System.Collections.ArrayList }; [void]$fams[$fam].Add($d) } }
        if ($fams.Count -eq 0) { continue }
        $hdr = $kb.Add($groups[$gk]); $hdr.Enabled = $false
        foreach ($fk in $fams.Keys) {
            $lst = $fams[$fk]; $parent = $null
            if ($lst.Count -gt 1) { $parent = New-Item2 $fk; [void]$kb.Add($parent) }
            foreach ($d in $lst) {
                $mi = New-Item2 $(if ($parent -and $d.J.skin) { [string]$d.J.skin } else { [string]$d.J.name })
                $mi.Tag = $d.Path; $mi.Add_Click($script:onDesign)
                Set-Thumb $mi "d" $d.Path $d.Ticks $d.J
                if ($parent) { [void]$parent.DropDownItems.Add($mi) } else { [void]$kb.Add($mi) }
                [void]$script:designItems.Add(@($mi, [string]$d.J.name, $parent))
            }
        }
    }
    $hdrOn = $kb.Add("板载（不依赖电脑）"); $hdrOn.Enabled = $false
    $script:onbItem = New-Item2 "板载"
    $script:onbItem.Add_Click({
        $script:tray.ShowBalloonTip(2000, "夜魔 EX", "切回键盘板载灯效…可能会弹出一次管理员确认", [System.Windows.Forms.ToolTipIcon]::None)
        Start-Process -FilePath "powershell.exe" -WindowStyle Hidden -ArgumentList "-NoProfile -ExecutionPolicy Bypass -STA -File `"$(Join-Path $here 'restore-onboard.ps1')`""
    })
    [void]$kb.Add($script:onbItem)

    # --- screen
    $script:scMenu = New-Item2 "屏幕区 · GIF"; [void]$menu.Items.Add($script:scMenu); $sc = $script:scMenu.DropDownItems
    $script:busyItem = $sc.Add("正在上传"); $script:busyItem.Enabled = $false; $script:busyItem.Visible = $false
    $up = $sc.Add("上传图片 / GIF…")
    $up.Add_Click({
        $dlg = New-Object System.Windows.Forms.OpenFileDialog
        $dlg.Title = "选择要放到键盘屏幕上的图片或 GIF"
        $dlg.Filter = "图片和动图|*.gif;*.png;*.jpg;*.jpeg;*.bmp|所有文件|*.*"
        if (Test-Path $gifDir) { $dlg.InitialDirectory = $gifDir }
        # an invisible topmost owner keeps the dialog in front of other windows
        $owner = New-Object System.Windows.Forms.Form
        $owner.TopMost = $true; $owner.ShowInTaskbar = $false; $owner.StartPosition = "CenterScreen"
        $owner.Size = New-Object System.Drawing.Size(1, 1); $owner.Opacity = 0
        $owner.Show(); $owner.Activate()
        Add-Content -Path $logFile -Value ("{0:s} upload dialog opened" -f (Get-Date))
        $script:inDialog = $true; try { $res = $dlg.ShowDialog($owner) } finally { $script:inDialog = $false }
        $owner.Close(); $owner.Dispose()
        if ($res -eq [System.Windows.Forms.DialogResult]::OK) {
            Add-Content -Path $logFile -Value ("{0:s} upload requested: {1}" -f (Get-Date), $dlg.FileName) -Encoding UTF8
            $script:screenNow = $null
            Start-OledJob ("-OledImage `"" + $dlg.FileName + "`"") ([IO.Path]::GetFileName($dlg.FileName))
        } else { Add-Content -Path $logFile -Value ("{0:s} upload dialog cancelled" -f (Get-Date)) }
        $dlg.Dispose()
    })
    # recently uploaded screen images (newest first)
    $recent = Read-Recent $script:recentFile                        # already an array; wrapping it in @() would nest it
    $sub = New-Item2 ("最近上传（" + $recent.Count + "）")
    foreach ($rc in $recent) {
        if (-not $rc.bin -or -not [IO.File]::Exists([string]$rc.bin)) { continue }
        $ri = New-Item2 ([string]$rc.label); $ri.Tag = $rc; $ri.Add_Click($script:onRecent)
        $src = [string]$rc.source; if ($src -and [IO.File]::Exists($src)) { Set-Thumb $ri "g" $src ([IO.File]::GetLastWriteTimeUtc($src).Ticks) $null }
        [void]$sub.DropDownItems.Add($ri); [void]$script:recentItems.Add(@($ri, [string]$rc.label))
    }
    if ($sub.DropDownItems.Count -eq 0) { $none = $sub.DropDownItems.Add("还没有上传记录"); $none.Enabled = $false }
    [void]$sc.Add($sub)
    # GIF library: oled\library\<animation>\<variant>.gif  (official Gear Link art and our variants), one click uploads
    $libMenu = New-Item2 "动画库（上传要几分钟）"
    if ([IO.Directory]::Exists($script:libDir)) {
        foreach ($dir in ((New-Object IO.DirectoryInfo $script:libDir).GetDirectories() | Sort-Object Name)) {
            $gifs = @($dir.GetFiles() | Where-Object { $_.Extension -match '^\.(gif|png|jpg|jpeg)$' } | Sort-Object Name)
            if ($gifs.Count -eq 0) { continue }
            $dm = New-Item2 $dir.Name
            foreach ($g in $gifs) {
                $short = [IO.Path]::GetFileNameWithoutExtension($g.Name); $label = $dir.Name + " · " + $short
                $gi = New-Item2 $short; $gi.Tag = @($g.FullName, $label); $gi.Add_Click($script:onLibrary)
                Set-Thumb $gi "g" $g.FullName $g.LastWriteTimeUtc.Ticks $null
                [void]$dm.DropDownItems.Add($gi); [void]$script:libItems.Add(@($gi, $label, $dm))
            }
            [void]$libMenu.DropDownItems.Add($dm)
        }
    }
    if ($libMenu.DropDownItems.Count -eq 0) { $n0 = $libMenu.DropDownItems.Add("（oled\library 里还没有动画）"); $n0.Enabled = $false }
    [void]$sc.Add($libMenu)
    # firmware animations: instant, the uploaded custom animation stays stored
    $preMenu = New-Item2 "键盘自带动画（秒切）"
    $presets = @("rog-logo", "city-rog", "building-rog", "rog-explosion", "cityfirework", "rog-shines")
    for ($k = 0; $k -lt $presets.Count; $k++) {
        $pi = New-Item2 ("自带 " + $presets[$k]); $pi.Tag = $k
        $pg = Preset-Gif $presets[$k]; if ($pg) { Set-Thumb $pi "g" $pg ([IO.File]::GetLastWriteTimeUtc($pg).Ticks) $null }
        $pi.Add_Click({ param($s, $e) Screen-Cmd ("-OledPreset " + $s.Tag) ([string]$s.Text) })
        [void]$preMenu.DropDownItems.Add($pi); [void]$script:presetItems.Add($pi)
    }
    [void]$preMenu.DropDownItems.Add("-")
    $ci = New-Item2 "回到上传的自定义动画"; $ci.Add_Click({ param($s, $e) Screen-Cmd "-OledShowCustom" "" })
    [void]$preMenu.DropDownItems.Add($ci)
    [void]$sc.Add($preMenu)

    # --- the rest
    [void]$menu.Items.Add("-")
    $flash = $menu.Items.Add("橙光测试"); $flash.Add_Click({ Run-Azfx "-Flash" })
    $script:awayItem = New-Item2 "出门模式（电脑不休眠）"
    $script:awayItem.Add_Click({
        $script:awayMode = -not $script:awayMode
        # ES_CONTINUOUS | ES_SYSTEM_REQUIRED while on; ES_CONTINUOUS alone clears it
        if ($script:awayMode) { [AzTray.Power]::SetThreadExecutionState([uint32]"0x80000001") | Out-Null } else { [AzTray.Power]::SetThreadExecutionState([uint32]"0x80000000") | Out-Null }
    })
    [void]$menu.Items.Add($script:awayItem)
    $script:autoItem = New-Item2 "开机自动运行（恢复上次灯效）"
    $script:autoItem.Add_Click({
        if (Test-Path $startupLnk) { Remove-Item $startupLnk }
        else {
            $tmpLnk = Join-Path (Split-Path $startupLnk) "AzothExTray.lnk"
            $ws = New-Object -ComObject WScript.Shell; $l = $ws.CreateShortcut($tmpLnk)
            $l.TargetPath = "wscript.exe"; $l.Arguments = "`"$(Join-Path $here 'launch-tray.vbs')`" restore"; $l.WorkingDirectory = $here; $l.Save()
            Move-Item -Force $tmpLnk $startupLnk
        }
    })
    [void]$menu.Items.Add($script:autoItem)
    [void]$menu.Items.Add("-")
    if ($benchUrl) { $bench = $menu.Items.Add("打开手机灯效台"); $bench.Add_Click({ Start-Process $benchUrl }) }
    $folder = $menu.Items.Add("打开灯效文件夹"); $folder.Add_Click({ Start-Process explorer.exe $here })
    $hb = $menu.Items.Add("一键交还 Gear Link（停用自制灯效）")
    $hb.Add_Click({
        $tray.ShowBalloonTip(2000, "夜魔 EX", "正在交还 Gear Link…可能会弹出一次管理员确认", [System.Windows.Forms.ToolTipIcon]::None)
        $hbPath = Join-Path $script:here 'handback.ps1'
        Add-Content -Path $script:logFile -Value ("{0:s} handback clicked: {1}" -f (Get-Date), $hbPath)
        try {
            $p = Start-Process -FilePath "powershell.exe" -WindowStyle Hidden -PassThru -ErrorAction Stop -ArgumentList "-NoProfile -ExecutionPolicy Bypass -STA -File `"$hbPath`""
            Add-Content -Path $script:logFile -Value ("{0:s} handback started pid {1}" -f (Get-Date), $p.Id)
        } catch {
            Add-Content -Path $script:logFile -Value ("{0:s} handback FAILED: {1}" -f (Get-Date), $_.Exception.Message)
            [System.Windows.Forms.MessageBox]::Show("交还脚本没能启动：`n" + $_.Exception.Message, "夜魔 EX") | Out-Null
            return
        }
        $tray.Visible = $false; [System.Windows.Forms.Application]::Exit()
    })
    [void]$menu.Items.Add("-")
    $quit = $menu.Items.Add("退出切换器（灯效继续运行）"); $quit.Add_Click({ $tray.Visible = $false; [System.Windows.Forms.Application]::Exit() })
    $menu.ImageScalingSize = (Thumb-Size)
    Fix-Scaling $menu.Items
    $menu.ResumeLayout()
    $script:menuSig = Menu-Signature
    foreach ($it in $old) { $it.Dispose() }                         # the old menu would otherwise pile up in memory
    # pictures nobody shows any more
    foreach ($k in @($script:mem.Keys)) { if (-not $script:want.ContainsKey($k)) { $script:mem[$k].Dispose(); $script:mem.Remove($k) } }
}
function Refresh-Menu {
    # ticks, titles and the pictures of the two main entries; no file is read except the state of the running effect
    $cur = Current-Name
    $script:kbMenu.Text = "键盘区 · 灯效" + $(if ($cur) { "（" + $cur + "）" } else { "" }); $script:kbMenu.Image = $null
    $first = @{}
    foreach ($d in $script:designItems) {
        $on = ($d[1] -eq $cur); $d[0].Checked = $on; $par = $d[2]
        if ($par) { $h = $par.GetHashCode()
            if (-not $first.ContainsKey($h)) { $first[$h] = 1; $par.Checked = $false; $par.Image = $d[0].Image }
            if ($on) { $par.Checked = $true; $par.Image = $d[0].Image } }
        if ($on) { $script:kbMenu.Image = $d[0].Image }
    }
    $script:onbItem.Checked = ($cur -eq "")
    $busy = Uploading
    $script:busyItem.Visible = $busy; if ($busy) { $script:busyItem.Text = "正在上传：" + $script:oledLabel + "（完成前请勿切换）" }
    $now = if ($script:screenNow) { $script:screenNow } elseif ($script:recentItems.Count -gt 0) { $script:recentItems[0][1] } else { "" }
    $script:scMenu.Text = "屏幕区 · GIF" + $(if ($now) { "（" + $now + "）" } else { "" }); $script:scMenu.Image = $null
    for ($i = 0; $i -lt $script:recentItems.Count; $i++) { $on = ($i -eq 0 -and -not $script:screenNow); $script:recentItems[$i][0].Checked = $on; if ($on) { $script:scMenu.Image = $script:recentItems[$i][0].Image } }
    $first = @{}
    foreach ($g in $script:libItems) {
        $on = ($now -eq $g[1]); $g[0].Checked = $on; $h = $g[2].GetHashCode()
        if (-not $first.ContainsKey($h)) { $first[$h] = 1; $g[2].Checked = $false; $g[2].Image = $g[0].Image }
        if ($on) { $g[2].Checked = $true }
    }
    foreach ($p in $script:presetItems) { $on = ($script:screenNow -eq $p.Text); $p.Checked = $on; if ($on) { $script:scMenu.Image = $p.Image } }
    $script:awayItem.Checked = $script:awayMode
    $script:autoItem.Checked = [IO.File]::Exists($startupLnk)
}
$script:pendingTimer = New-Object System.Windows.Forms.Timer
$script:pendingTimer.Interval = 1500
$script:pendingTimer.Add_Tick({
    $script:pendingTimer.Stop()
    $sw = Join-Path $here "switch.txt"
    if (-not (Test-Switched $here $script:pendingName)) {              # the running effect did not take it: start it the long way
        try { [IO.File]::Delete($sw) } catch {}
        Add-Content -Path $logFile -Value ("{0:s} live switch not taken: {1}" -f (Get-Date), $script:pendingName) -Encoding UTF8
        Run-Azfx "-Design `"$($script:pendingPath)`""
    }
})
$script:oledTimer = New-Object System.Windows.Forms.Timer
$script:oledTimer.Interval = 1500
$script:oledTimer.Add_Tick({
    if ($script:oledProc -and $script:oledProc.HasExited) {
        $script:oledTimer.Stop()
        $txt = (Get-Content -Raw -Encoding UTF8 $script:oledOut -ErrorAction SilentlyContinue)
        $ok = $txt -match "show ack=00 61 03"
        $msg = if ($ok) { "屏幕已更新：" + $script:oledLabel } elseif ($txt -match "BUSY") { "另一个屏幕上传还在进行，这次没有开始：" + $script:oledLabel } else { "屏幕上传失败：" + $script:oledLabel + "（详情见 oled\tray-upload.out）" }
        $script:tray.ShowBalloonTip(3000, "夜魔 EX", $msg, [System.Windows.Forms.ToolTipIcon]::None)
    }
})
$script:awayMode = $false
$script:screenNow = $null
$menu.Add_Opening({ Refresh-Menu })
$tray.Add_MouseUp({ param($s, $e) if ($e.Button -eq [System.Windows.Forms.MouseButtons]::Left) {
    $m = [System.Windows.Forms.NotifyIcon].GetMethod("ShowContextMenu", [System.Reflection.BindingFlags]"Instance,NonPublic"); $m.Invoke($tray, $null) } })
$script:dllTime = [DateTime]::MinValue
if ($SelfTest) {
    $w = [Diagnostics.Stopwatch]::StartNew(); Build-Menu; "build (first): " + $w.ElapsedMilliseconds + " ms, pictures to draw: " + $script:todo.Count
    $w.Restart(); $n = 0; while (Draw-Next) { $n++ }; "drew $n pictures: " + $w.ElapsedMilliseconds + " ms"
    $w.Restart(); Build-Menu; "rebuild: " + $w.ElapsedMilliseconds + " ms, pictures to draw: " + $script:todo.Count
    $w.Restart(); Refresh-Menu; "open: " + $w.ElapsedMilliseconds + " ms"; $w.Restart(); Refresh-Menu; "open again: " + $w.ElapsedMilliseconds + " ms"
    $w.Restart(); [void](Menu-Signature); "look for changes: " + $w.ElapsedMilliseconds + " ms"
    "designs: " + $script:designItems.Count + ", without picture: " + @($script:designItems | Where-Object { -not $_[0].Image }).Count + "; library: " + $script:libItems.Count + ", recent: " + $script:recentItems.Count
    "top: " + (($menu.Items | ForEach-Object { $_.Text }) -join " | ")
    $tray.Visible = $false; $tray.Dispose(); return
}
Build-Menu; Refresh-Menu
# idle work, never while the menu is open or the screen is being written: draw missing pictures, notice changed files
$script:idleTicks = 0
$script:idleTimer = New-Object System.Windows.Forms.Timer
$script:idleTimer.Interval = 150
$script:idleTimer.Add_Tick({
    if ($menu.Visible -or $script:inDialog) { return }
    $script:idleTicks++
    if ($script:todo.Count -gt 0) { if (-not (Uploading)) { [void](Draw-Next) } }
    elseif ($script:idleTimer.Interval -ne 1000) { $script:idleTimer.Interval = 1000 }
    if ($script:idleTicks % 6 -eq 0 -and (Menu-Signature) -ne $script:menuSig) { Build-Menu; if ($script:todo.Count -gt 0) { $script:idleTimer.Interval = 150 } }
})
$script:idleTimer.Start()

# started at login: put the last design back
if ($args -contains "restore" -and (Test-Path $lastFile)) {
    $p = (Get-Content -Raw -Encoding UTF8 $lastFile).Trim()
    if (Test-Path $p) { Start-Sleep -Seconds 8; Run-Azfx "-Design `"$p`"" }
}
Add-Content -Path $logFile -Value ("{0:s} tray started" -f (Get-Date))
[System.Windows.Forms.Application]::Run()
$tray.Dispose()

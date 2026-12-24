# 夜魔 EX 灯效切换器 — tray icon menu for switching lighting designs.
# Launch with launch-tray.vbs (no console window).
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$logFile = Join-Path $here "tray.log"
trap { Add-Content -Path $logFile -Value ("{0:s} ERROR {1}" -f (Get-Date), $_); continue }

# single instance
$mutex = New-Object System.Threading.Mutex($false, "AzothExLightTray")
if (-not $mutex.WaitOne(0)) { return }

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
. (Join-Path $here "recent-lib.ps1")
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
function Read-Json($path) { return (Get-Content -Raw -Encoding UTF8 $path | ConvertFrom-Json) }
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
function Apply($path) {
    if ($script:oledProc -and -not $script:oledProc.HasExited) { $script:tray.ShowBalloonTip(2000, "夜魔 EX", "屏幕正在上传：" + $script:oledLabel + "。传完再切灯效，避免撞车", [System.Windows.Forms.ToolTipIcon]::None); return }
    Set-Content -Path $lastFile -Value $path -Encoding UTF8
    Run-Azfx "-Design `"$path`""
    $script:tray.ShowBalloonTip(1500, "夜魔 EX", "切换到：" + (Read-Json $path).name, [System.Windows.Forms.ToolTipIcon]::None)
}


# ---------- menu thumbnails: every lighting effect shows a tiny keyboard frame rendered by the real engine,
# every screen GIF shows a frame of itself. Cached by path + modified time.
$script:thumbs = @{}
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
        $script:thumbs = @{}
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
        $key = "d|" + $path + "|" + (Get-Item $path).LastWriteTimeUtc.Ticks
        if ($script:thumbs.ContainsKey($key)) { return $script:thumbs[$key] }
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
        $script:thumbs[$key] = $bmp; return $bmp
    } catch { Add-Content -Path $logFile -Value ("{0:s} thumb failed {1}: {2}" -f (Get-Date), $path, $_.Exception.Message); return $null }
}
function Gif-Thumb([string]$path) {
    try {
        if (-not $path -or -not (Test-Path $path)) { return $null }
        $key = "g|" + $path + "|" + (Get-Item $path).LastWriteTimeUtc.Ticks
        if ($script:thumbs.ContainsKey($key)) { return $script:thumbs[$key] }
        $bytes = [IO.File]::ReadAllBytes($path); $ms = New-Object IO.MemoryStream(,$bytes)
        $img = [System.Drawing.Image]::FromStream($ms)
        try { $fd = New-Object System.Drawing.Imaging.FrameDimension($img.FrameDimensionsList[0]); $cnt = $img.GetFrameCount($fd); if ($cnt -gt 1) { [void]$img.SelectActiveFrame($fd, [int][Math]::Floor($cnt * 0.45)) } } catch {}
        $bmp = New-Object System.Drawing.Bitmap $script:TW, $script:TH
        $g = [System.Drawing.Graphics]::FromImage($bmp); $g.Clear([System.Drawing.Color]::Black)
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $w = $script:TW; $h = [int][Math]::Round($w * $img.Height / [double]$img.Width); if ($h -gt $script:TH) { $h = $script:TH; $w = [int][Math]::Round($h * $img.Width / [double]$img.Height) }
        $g.DrawImage($img, [int](($script:TW - $w) / 2), [int](($script:TH - $h) / 2), $w, $h)
        $g.Dispose(); $img.Dispose(); $ms.Dispose()
        $script:thumbs[$key] = $bmp; return $bmp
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

function Build-Menu {
    $menu.Items.Clear()
    $title = $menu.Items.Add("夜魔 EX"); $title.Enabled = $false
    $menu.Items.Add("-") | Out-Null
    $cur = Current-Name
    $kbMenu = New-Object System.Windows.Forms.ToolStripMenuItem ("键盘区 · 灯效" + $(if ($cur) { "（" + $cur + "）" } else { "" }))
    $menu.Items.Add($kbMenu) | Out-Null
    $kb = $kbMenu.DropDownItems
    $files = Get-ChildItem $designDir -Filter *.json | Where-Object { $_.Name -notlike "test-*" -and $_.Name -ne "queue.json" }
    $files = $files | Sort-Object @{ Expression = { $i = [Array]::IndexOf($order, $_.Name); if ($i -lt 0) { 999 } else { $i } } }, Name
    foreach ($gk in $groups.Keys) {
        $items = @()
        foreach ($f in $files) { try { $j = Read-Json $f.FullName; if ($j.type -eq $gk) {
            $fam = if ($j.family) { [string]$j.family } else { [string]$j.name }
            $skin = if ($j.skin) { [string]$j.skin } else { [string]$j.name }
            $items += ,@($j.name, $f.FullName, $fam, $skin, (Design-Thumb $j $f.FullName)) } } catch {} }
        if ($items.Count -eq 0) { continue }
        $hdr = $kb.Add($groups[$gk]); $hdr.Enabled = $false
        # one entry per effect family; a family with several colour skins gets a submenu
        $fams = [ordered]@{}
        foreach ($it in $items) { if (-not $fams.Contains($it[2])) { $fams[$it[2]] = New-Object System.Collections.ArrayList }; [void]$fams[$it[2]].Add($it) }
        foreach ($fk in $fams.Keys) {
            $lst = $fams[$fk]
            if ($lst.Count -eq 1) {
                $it = $lst[0]
                $mi = New-Object System.Windows.Forms.ToolStripMenuItem ($it[0])
                $mi.Tag = $it[1]; $mi.Checked = ($it[0] -eq $cur); if ($it[4]) { $mi.Image = $it[4] }
                if ($mi.Checked -and $it[4]) { $kbMenu.Image = $it[4] }
                $mi.Add_Click({ param($s, $e) Apply $s.Tag })
                $kb.Add($mi) | Out-Null
            } else {
                $parent = New-Object System.Windows.Forms.ToolStripMenuItem ($fk)
                if ($lst[0][4]) { $parent.Image = $lst[0][4] }
                foreach ($it in $lst) {
                    $mi = New-Object System.Windows.Forms.ToolStripMenuItem ($it[3])
                    $mi.Tag = $it[1]; $mi.Checked = ($it[0] -eq $cur); if ($it[4]) { $mi.Image = $it[4] }
                    if ($mi.Checked) { $parent.Checked = $true; if ($it[4]) { $parent.Image = $it[4]; $kbMenu.Image = $it[4] } }
                    $mi.Add_Click({ param($s, $e) Apply $s.Tag })
                    [void]$parent.DropDownItems.Add($mi)
                }
                $kb.Add($parent) | Out-Null
            }
        }
    }
    $hdrOn = $kb.Add("板载（不依赖电脑）"); $hdrOn.Enabled = $false
    $onb = New-Object System.Windows.Forms.ToolStripMenuItem "板载"
    $onb.Checked = ($cur -eq "")
    $onb.Add_Click({
        $script:tray.ShowBalloonTip(2000, "夜魔 EX", "切回键盘板载灯效…可能会弹出一次管理员确认", [System.Windows.Forms.ToolTipIcon]::None)
        Start-Process -FilePath "powershell.exe" -WindowStyle Hidden -ArgumentList "-NoProfile -ExecutionPolicy Bypass -STA -File `"$(Join-Path $here 'restore-onboard.ps1')`""
    })
    $kb.Add($onb) | Out-Null
    $rf = Join-Path $here "oled\recent.json"
    $recent = Read-Recent $rf          # already an array; wrapping it in @() would nest it
    $nowShow = if ($script:screenNow) { $script:screenNow } elseif ($recent.Count -gt 0) { [string]$recent[0].label } else { "" }
    $scMenu = New-Object System.Windows.Forms.ToolStripMenuItem ("屏幕区 · GIF" + $(if ($nowShow) { "（" + $nowShow + "）" } else { "" }))
    $menu.Items.Add($scMenu) | Out-Null
    $sc = $scMenu.DropDownItems
    $busy = ($script:oledProc -and -not $script:oledProc.HasExited)
    if ($busy) { $bi = $sc.Add("正在上传：" + $script:oledLabel + "（完成前请勿切换）"); $bi.Enabled = $false; $sc.Add("-") | Out-Null }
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
        $res = $dlg.ShowDialog($owner)
        $owner.Close()
        if ($res -eq [System.Windows.Forms.DialogResult]::OK) {
            Add-Content -Path $logFile -Value ("{0:s} upload requested: {1}" -f (Get-Date), $dlg.FileName) -Encoding UTF8
            $script:screenNow = $null
            Start-OledJob ("-OledImage `"" + $dlg.FileName + "`"") ([IO.Path]::GetFileName($dlg.FileName))
        } else { Add-Content -Path $logFile -Value ("{0:s} upload dialog cancelled" -f (Get-Date)) }
    })
    # recently uploaded screen images (newest first)
    $sub = New-Object System.Windows.Forms.ToolStripMenuItem ("最近上传（" + $recent.Count + "）")
    $first = $true
    foreach ($r in $recent) {
        if (-not $r.bin -or -not (Test-Path $r.bin)) { continue }
        $ri = New-Object System.Windows.Forms.ToolStripMenuItem ([string]$r.label)
        $rt = Gif-Thumb ([string]$r.source); if ($rt) { $ri.Image = $rt; if ($first -and -not $script:screenNow) { $scMenu.Image = $rt } }
        $ri.Checked = ($first -and -not $script:screenNow); $first = $false
        $ri.Tag = $r
        $ri.Add_Click({ param($s, $e) $t = $s.Tag; $script:screenNow = $null
            Start-OledJob ("-OledUpload `"" + $t.bin + "`" -OledLabel `"" + $t.label + "`" -OledSource `"" + $t.source + "`"") ([string]$t.label) })
        $sub.DropDownItems.Add($ri) | Out-Null
    }
    if ($sub.DropDownItems.Count -eq 0) { $none = $sub.DropDownItems.Add("还没有上传记录"); $none.Enabled = $false }
    $sc.Add($sub) | Out-Null
    # GIF library: oled\library\<animation>\<variant>.gif  (official Gear Link art and our variants), one click uploads
    $lib = Join-Path $here "oled\library"
    $libMenu = New-Object System.Windows.Forms.ToolStripMenuItem "动画库（上传要几分钟）"
    if (Test-Path $lib) {
        foreach ($dir in (Get-ChildItem $lib -Directory | Sort-Object Name)) {
            $gifs = @(Get-ChildItem $dir.FullName -File | Where-Object { $_.Extension -match '^\.(gif|png|jpg|jpeg)$' } | Sort-Object Name)
            if ($gifs.Count -eq 0) { continue }
            $dm = New-Object System.Windows.Forms.ToolStripMenuItem ($dir.Name)
            foreach ($g in $gifs) {
                $label = $dir.Name + " · " + [IO.Path]::GetFileNameWithoutExtension($g.Name)
                $gi = New-Object System.Windows.Forms.ToolStripMenuItem ([IO.Path]::GetFileNameWithoutExtension($g.Name))
                $gt = Gif-Thumb $g.FullName; if ($gt) { $gi.Image = $gt; if (-not $dm.Image) { $dm.Image = $gt } }
                $gi.Tag = @($g.FullName, $label); $gi.Checked = ($nowShow -eq $label); if ($gi.Checked) { $dm.Checked = $true }
                $gi.Add_Click({ param($s, $e) $t = $s.Tag; $script:screenNow = $null
                    Start-OledJob ("-OledImage `"" + $t[0] + "`" -MaxFrames 200 -OledLabel `"" + $t[1] + "`"") ([string]$t[1]) })
                [void]$dm.DropDownItems.Add($gi)
            }
            [void]$libMenu.DropDownItems.Add($dm)
        }
    }
    if ($libMenu.DropDownItems.Count -eq 0) { $n0 = $libMenu.DropDownItems.Add("（oled\library 里还没有动画）"); $n0.Enabled = $false }
    $sc.Add($libMenu) | Out-Null
    # firmware animations: instant, the uploaded custom animation stays stored
    $preMenu = New-Object System.Windows.Forms.ToolStripMenuItem "键盘自带动画（秒切）"
    $presets = @("rog-logo", "city-rog", "building-rog", "rog-explosion", "cityfirework", "rog-shines")
    for ($k = 0; $k -lt $presets.Count; $k++) {
        $pi = New-Object System.Windows.Forms.ToolStripMenuItem ("自带 " + $presets[$k]); $pi.Tag = $k
        $pt = Gif-Thumb (Preset-Gif $presets[$k]); if ($pt) { $pi.Image = $pt; if ($script:screenNow -eq ("自带 " + $presets[$k])) { $scMenu.Image = $pt } }
        $pi.Checked = ($script:screenNow -eq ("自带 " + $presets[$k]))
        $pi.Add_Click({ param($s, $e) Screen-Cmd ("-OledPreset " + $s.Tag) ([string]$s.Text) })
        [void]$preMenu.DropDownItems.Add($pi)
    }
    [void]$preMenu.DropDownItems.Add("-")
    $ci = New-Object System.Windows.Forms.ToolStripMenuItem "回到上传的自定义动画"
    $ci.Add_Click({ param($s, $e) Screen-Cmd "-OledShowCustom" "" })
    [void]$preMenu.DropDownItems.Add($ci)
    $sc.Add($preMenu) | Out-Null
    $menu.Items.Add("-") | Out-Null
    $flash = $menu.Items.Add("橙光测试"); $flash.Add_Click({ Run-Azfx "-Flash" })
    $away = New-Object System.Windows.Forms.ToolStripMenuItem "出门模式（电脑不休眠）"
    $away.Checked = $script:awayMode
    $away.Add_Click({
        $script:awayMode = -not $script:awayMode
        # ES_CONTINUOUS | ES_SYSTEM_REQUIRED while on; ES_CONTINUOUS alone clears it
        if ($script:awayMode) { [AzTray.Power]::SetThreadExecutionState([uint32]"0x80000001") | Out-Null } else { [AzTray.Power]::SetThreadExecutionState([uint32]"0x80000000") | Out-Null }
    })
    $menu.Items.Add($away) | Out-Null
    $auto = New-Object System.Windows.Forms.ToolStripMenuItem "开机自动运行（恢复上次灯效）"
    $auto.Checked = (Test-Path $startupLnk)
    $auto.Add_Click({
        if (Test-Path $startupLnk) { Remove-Item $startupLnk }
        else {
            $tmpLnk = Join-Path (Split-Path $startupLnk) "AzothExTray.lnk"
            $ws = New-Object -ComObject WScript.Shell; $l = $ws.CreateShortcut($tmpLnk)
            $l.TargetPath = "wscript.exe"; $l.Arguments = "`"$(Join-Path $here 'launch-tray.vbs')`" restore"; $l.WorkingDirectory = $here; $l.Save()
            Move-Item -Force $tmpLnk $startupLnk
        }
    })
    $menu.Items.Add($auto) | Out-Null
    $menu.Items.Add("-") | Out-Null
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
    $menu.Items.Add("-") | Out-Null
    $quit = $menu.Items.Add("退出切换器（灯效继续运行）"); $quit.Add_Click({ $tray.Visible = $false; [System.Windows.Forms.Application]::Exit() })
    $menu.ImageScalingSize = (Thumb-Size)
    Fix-Scaling $menu.Items
}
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
$menu.Add_Opening({ Build-Menu })
$tray.Add_MouseUp({ param($s, $e) if ($e.Button -eq [System.Windows.Forms.MouseButtons]::Left) {
    $m = [System.Windows.Forms.NotifyIcon].GetMethod("ShowContextMenu", [System.Reflection.BindingFlags]"Instance,NonPublic"); $m.Invoke($tray, $null) } })
Build-Menu

# started at login: put the last design back
if ($args -contains "restore" -and (Test-Path $lastFile)) {
    $p = (Get-Content -Raw -Encoding UTF8 $lastFile).Trim()
    if (Test-Path $p) { Start-Sleep -Seconds 8; Run-Azfx "-Design `"$p`"" }
}
Add-Content -Path $logFile -Value ("{0:s} tray started" -f (Get-Date))
[System.Windows.Forms.Application]::Run()
$tray.Dispose()

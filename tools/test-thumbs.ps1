$here = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)   # the project folder
$logFile = Join-Path $here "thumbtest.log"
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
$src = Get-Content -Raw -Encoding UTF8 (Join-Path $here "tray.ps1")
$a = $src.IndexOf("# ---------- menu thumbnails"); $b = $src.IndexOf("# ---------- thumbnail cache")
Invoke-Expression $src.Substring($a, $b - $a)
function Read-Json($path) { return ([IO.File]::ReadAllText($path) | ConvertFrom-Json) }
$list = @()
foreach ($f in (Get-ChildItem (Join-Path $here "designs") -Filter *.json | Where-Object { $_.Name -notlike "test-*" } | Sort-Object Name)) {
    $j = Read-Json $f.FullName; $t = Design-Thumb $j $f.FullName; $list += ,@($f.BaseName, $t)
}
foreach ($g in (Get-ChildItem (Join-Path $here "oled\library") -Recurse -File -Filter *.gif)) { $lbl = $g.Directory.Name.Substring(0,2) + "/" + $g.BaseName; $gt = Gif-Thumb $g.FullName; $list += ,@($lbl, $gt) }
$cols = 6; $cw = 200; $ch = 30; $rows = [Math]::Ceiling($list.Count / $cols)
$sheet = New-Object System.Drawing.Bitmap ($cols * $cw), ($rows * $ch)
$gr = [System.Drawing.Graphics]::FromImage($sheet); $gr.Clear([System.Drawing.Color]::FromArgb(255,40,40,46))
$font = New-Object System.Drawing.Font("Segoe UI", 8)
for ($i = 0; $i -lt $list.Count; $i++) {
    $x = ($i % $cols) * $cw; $y = [Math]::Floor($i / $cols) * $ch
    if ($list[$i][1]) { $gr.DrawImage($list[$i][1], $x + 2, $y + 3, 48, 24) } else { $gr.DrawString("NULL", $font, [System.Drawing.Brushes]::Red, $x + 4, $y + 8) }
    $gr.DrawString([string]$list[$i][0], $font, [System.Drawing.Brushes]::White, $x + 54, $y + 8)
}
$sheet.Save((Join-Path $here "thumb_sheet.png"), [System.Drawing.Imaging.ImageFormat]::Png)
"items=" + $list.Count + " nulls=" + (@($list | Where-Object { -not $_[1] })).Count

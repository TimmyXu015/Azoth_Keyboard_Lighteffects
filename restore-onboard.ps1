# Stop our custom lighting and let the keyboard reload its own stored (onboard / official-app) lighting.
# Re-enumerating the USB device needs one admin confirmation. Prints a one-line result.
param([switch]$Quiet)
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$log = Join-Path $here "handback.log"
function Log($m) { Add-Content -Path $log -Value ("{0:s} {1}" -f (Get-Date), $m) -Encoding UTF8 }
Add-Type -AssemblyName System.Windows.Forms

& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $here "azfx.ps1") -Stop | Out-Null
Remove-Item -ErrorAction SilentlyContinue (Join-Path $here "last-design.txt")
Log "restore-onboard: custom lighting stopped"

$ids = Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -match '^USB\\VID_0B05&PID_(1B3F|1B42|1CEF|1CF1)\\[^&]+$' } | Select-Object -ExpandProperty InstanceId
$restarted = $false
foreach ($id in $ids) {
    try {
        $p = Start-Process -FilePath "pnputil.exe" -ArgumentList "/restart-device `"$id`"" -Verb RunAs -WindowStyle Hidden -PassThru -Wait -ErrorAction Stop
        Log "pnputil restart $id exit=$($p.ExitCode)"; if ($p.ExitCode -eq 0) { $restarted = $true }
    } catch { Log "restart declined/failed: $($_.Exception.Message)" }
}
Start-Sleep -Seconds 4
$mode = "?"
try {
    Add-Type -Path (Join-Path $here "AzLight.dll")
    $d = [AzFx]::Open(); try { $r = $d.Xfer([AzHid]::Hex("00 12 00")); if ($r) { $mode = "{0:X2}" -f $r[10] } } finally { $d.Dispose() }
} catch {}
Log "restore-onboard: restarted=$restarted mode=$mode"
if ($restarted -and $mode -ne "0F" -and $mode -ne "F1" -and $mode -ne "?") {
    $msg = "已切回键盘板载灯效。"
} else {
    $msg = "已停止自制灯效。键盘可能还停在最后一帧：拔下键盘 USB 线再插回去，就会恢复板载灯效。"
}
if (-not $Quiet) { [System.Windows.Forms.MessageBox]::Show($msg, "夜魔 EX", "OK", "Information") | Out-Null }
"restarted=$restarted mode=$mode :: $msg"

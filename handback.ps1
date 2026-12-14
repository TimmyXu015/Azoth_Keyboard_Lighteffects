# 一键交还 Gear Link: stop our lighting, remove our autostart, hand the keyboard back to its onboard/official lighting.
param([switch]$Quiet)
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$log = Join-Path $here "handback.log"
function Log($m) { Add-Content -Path $log -Value ("{0:s} {1}" -f (Get-Date), $m) -Encoding UTF8; $m }
Add-Type -AssemblyName System.Windows.Forms

# 1) stop our animation worker (and with it the notification watcher)
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $here "azfx.ps1") -Stop | Out-Null
Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -match 'notif-watch\.ps1|azfx\.ps1.*-Worker' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }
Log "stopped custom lighting"

# 2) remove our autostart
$lnk = Join-Path ([Environment]::GetFolderPath("Startup")) "夜魔EX灯效.lnk"
if (Test-Path $lnk) { Remove-Item $lnk; Log "removed autostart" | Out-Null }
Remove-Item -ErrorAction SilentlyContinue (Join-Path $here "last-design.txt")

# 3) make sure Gear Link's background apps are running (start their logon tasks if not)
# only start an app whose process is missing (a task in state "Ready" may still have its app running; starting it again makes duplicates)
foreach ($t in "GearLink_KBServiceTask","GearLink_KBAgentTask","GearLink_MacroServerTask","GearLink_PowerNotificationTask","GearLink_UtilityCompanionTask") {
    $proc = $t -replace 'Task$',''
    if (Get-Process -Name $proc -ErrorAction SilentlyContinue) { continue }
    try { Start-ScheduledTask -TaskPath "\ASUS\" -TaskName $t -ErrorAction Stop; Log "started $t" | Out-Null } catch { Log "could not start $t ($($_.Exception.Message))" | Out-Null }
}

# 4) hand the keyboard back to its stored lighting (shared with the tray's 板载 item)
$res = & powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -File (Join-Path $here "restore-onboard.ps1") -Quiet
Log "restore: $res" | Out-Null
$ok = "$res" -match "^restarted=True mode=(?!0F|F1|\?)"
if (-not $ok) {
    $msg = "已停止自制灯效，键盘交还给 Gear Link。`n`n键盘可能还停在最后一帧灯效：拔下键盘 USB 线再插回去，就会恢复官方灯效。"
} else {
    $msg = "已停止自制灯效，键盘已交还给 Gear Link，并恢复了板载灯效。"
}
if (-not $Quiet) { [System.Windows.Forms.MessageBox]::Show($msg, "夜魔 EX", "OK", "Information") | Out-Null }
$msg

# Point the desktop shortcut of the tray at az-icon.ico (WScript.Shell cannot open the Chinese-named .lnk directly)
$here = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)   # the project folder
$ico = Join-Path $here "az-icon.ico"
$desk = [Environment]::GetFolderPath("Desktop")
$lnk = Join-Path $desk "夜魔EX灯效切换器.lnk"
$tmp = Join-Path $desk "AzothExTray.lnk"
if (-not (Test-Path $lnk)) { "missing shortcut: $lnk"; exit 1 }
Move-Item -Force $lnk $tmp
try {
    $ws = New-Object -ComObject WScript.Shell
    $l = $ws.CreateShortcut($tmp); $l.IconLocation = "$ico,0"; $l.Save()
    "icon=" + $ws.CreateShortcut($tmp).IconLocation
} finally { Move-Item -Force $tmp $lnk }
Start-Process ie4uinit.exe -ArgumentList "-show" -WindowStyle Hidden
"ok $lnk"

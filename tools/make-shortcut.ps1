# Creates the desktop shortcut for the lighting tray
$here = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)   # the project folder
$ws = New-Object -ComObject WScript.Shell
$desk = [Environment]::GetFolderPath("Desktop")
$tmp = Join-Path $desk "AzothExTray.lnk"
$lnk = Join-Path $desk "夜魔EX灯效切换器.lnk"
$l = $ws.CreateShortcut($tmp)
$l.TargetPath = "wscript.exe"
$l.Arguments = "`"$(Join-Path $here 'launch-tray.vbs')`""
$l.WorkingDirectory = $here
$l.IconLocation = "$(Join-Path $here 'az-icon.ico'),0"
$l.Description = "夜魔 EX 灯效切换器"
$l.Save()
Move-Item -Force $tmp $lnk
"created: " + (Test-Path $lnk)

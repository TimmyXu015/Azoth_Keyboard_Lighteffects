# Diagnostic: can this process read the notification list (UserNotificationListener)? Prints app names only.
$ErrorActionPreference = "Continue"
try {
  [Windows.UI.Notifications.Management.UserNotificationListener, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
  $l = [Windows.UI.Notifications.Management.UserNotificationListener]::Current
  "access=" + $l.GetAccessStatus()
} catch { "listener error: " + $_.Exception.Message }
"focus/dnd:"
try { Get-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\WindowsPowerShell\v1.0\powershell.exe" -ErrorAction Stop | Select-Object Enabled, ShowInActionCenter | Format-List | Out-String } catch { "no per-app key for powershell" }
Get-ChildItem "HKCU:\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings" | ForEach-Object { $_.PSChildName } | Where-Object { $_ -match "laude|nthropic" }

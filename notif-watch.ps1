# Watches the Windows notification list for NEW notifications from the Claude desktop app and
# requests a keyboard flash. Reads only notification ids and the sending app id - never the content.
#   notif-watch.ps1 -List    count current notifications per app (diagnostic)
param([switch]$List, [string]$App = "Claude_", [int]$ParentPid = 0)
Add-Type -AssemblyName System.Runtime.WindowsRuntime
[Windows.UI.Notifications.Management.UserNotificationListener, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
[Windows.UI.Notifications.UserNotification, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
$asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
$listType = [System.Collections.Generic.IReadOnlyList[Windows.UI.Notifications.UserNotification]]
$m = $asTask.MakeGenericMethod($listType)
$l = [Windows.UI.Notifications.Management.UserNotificationListener]::Current
function Get-Notifs { $task = $m.Invoke($null, @($l.GetNotificationsAsync([Windows.UI.Notifications.NotificationKinds]::Toast))); $task.Wait(5000) | Out-Null; return $task.Result }
if ($List) {
    $all = Get-Notifs
    "total=" + $all.Count
    $all | ForEach-Object { $_.AppInfo.AppUserModelId } | Group-Object | ForEach-Object { "{0,3}  {1}" -f $_.Count, $_.Name }
    return
}
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$trigger = Join-Path $here "flash.trigger"
$seen = @{}
foreach ($n in (Get-Notifs)) { $seen[$n.Id] = 1 }
while ($true) {
    Start-Sleep -Milliseconds 800
    if ($ParentPid -and -not (Get-Process -Id $ParentPid -ErrorAction SilentlyContinue)) { break }
    try {
        foreach ($n in (Get-Notifs)) {
            if ($seen.ContainsKey($n.Id)) { continue }
            $seen[$n.Id] = 1
            $aumid = ""; try { $aumid = $n.AppInfo.AppUserModelId } catch {}
            if ($aumid -like "$App*") { Set-Content -Path $trigger -Value "1" }
        }
    } catch {}
}

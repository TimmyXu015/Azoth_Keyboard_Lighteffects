# Diagnostic: creation time of notifications from one app (no content)
Add-Type -AssemblyName System.Runtime.WindowsRuntime
[Windows.UI.Notifications.Management.UserNotificationListener, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
[Windows.UI.Notifications.UserNotification, Windows.UI.Notifications, ContentType = WindowsRuntime] | Out-Null
$asTask = ([System.WindowsRuntimeSystemExtensions].GetMethods() | Where-Object { $_.Name -eq 'AsTask' -and $_.GetParameters().Count -eq 1 -and $_.GetParameters()[0].ParameterType.Name -eq 'IAsyncOperation`1' })[0]
$m = $asTask.MakeGenericMethod([System.Collections.Generic.IReadOnlyList[Windows.UI.Notifications.UserNotification]])
$l = [Windows.UI.Notifications.Management.UserNotificationListener]::Current
$t = $m.Invoke($null, @($l.GetNotificationsAsync([Windows.UI.Notifications.NotificationKinds]::Toast))); $t.Wait(5000) | Out-Null
$t.Result | Where-Object { $_.AppInfo.AppUserModelId -like "Claude_*" } | ForEach-Object { "id={0} created={1:yyyy-MM-dd HH:mm:ss}" -f $_.Id, $_.CreationTime.LocalDateTime }
Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.CommandLine -match 'notif-watch' } | ForEach-Object { "watcher pid={0} started={1:HH:mm:ss}" -f $_.ProcessId, $_.CreationDate }

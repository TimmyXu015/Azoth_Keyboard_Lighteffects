# Diagnostic: list top-level windows that appear while a test toast is shown
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = [System.Windows.Automation.Condition]::TrueCondition
function Snap { $h = @{}; foreach ($e in $root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)) { try { $k = "$($e.Current.ClassName)|$($e.Current.Name)|$($e.Current.ProcessId)"; $h[$k] = 1 } catch {} }; return $h }
$before = Snap
Start-Process powershell -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'toast-test.ps1')`"" -WindowStyle Hidden
$seen = @{}
for ($i = 0; $i -lt 25; $i++) {
    Start-Sleep -Milliseconds 200
    $now = Snap
    foreach ($k in $now.Keys) { if (-not $before.ContainsKey($k) -and -not $seen.ContainsKey($k)) { $seen[$k] = 1; "NEW: $k" } }
}
"done"
$fa = Get-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings" -ErrorAction SilentlyContinue
"NOC_GLOBAL_SETTING_TOASTS_ENABLED=" + $fa.NOC_GLOBAL_SETTING_TOASTS_ENABLED

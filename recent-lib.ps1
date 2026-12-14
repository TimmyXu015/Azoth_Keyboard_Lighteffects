# Shared read/write for oled\recent.json (newest first). Robust against PowerShell 5.1's habit of
# wrapping arrays as {"value": [...], "Count": n} when re-serialising them.
function Read-Recent([string]$rf) {
    $out = New-Object System.Collections.ArrayList
    if (-not (Test-Path $rf)) { return ,$out.ToArray() }
    try { $raw = Get-Content -Raw -Encoding UTF8 $rf | ConvertFrom-Json } catch { return ,$out.ToArray() }
    $stack = New-Object System.Collections.Stack
    $stack.Push($raw)
    $found = New-Object System.Collections.ArrayList
    while ($stack.Count -gt 0) {
        $o = $stack.Pop()
        if ($null -eq $o) { continue }
        if ($o -is [System.Array]) { for ($i = $o.Count - 1; $i -ge 0; $i--) { $stack.Push($o[$i]) }; continue }
        if ($o.PSObject.Properties['bin'] -and $o.bin) { [void]$found.Add($o); continue }
        if ($o.PSObject.Properties['value']) { $stack.Push($o.value) }
    }
    $seen = @{}
    foreach ($e in $found) { if (-not $seen.ContainsKey($e.id)) { $seen[$e.id] = 1; [void]$out.Add($e) } }
    return ,$out.ToArray()
}
function Write-Recent([string]$rf, $entries) {
    $parts = @()
    foreach ($e in $entries) {
        $parts += ([pscustomobject]@{ id = [string]$e.id; label = [string]$e.label; source = [string]$e.source; bin = [string]$e.bin; time = [string]$e.time } | ConvertTo-Json -Compress)
    }
    Set-Content -Path $rf -Encoding UTF8 -Value ("[`r`n" + ($parts -join ",`r`n") + "`r`n]")
}

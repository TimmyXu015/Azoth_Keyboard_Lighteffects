# Azoth Extreme HID helper. Usage:
#   az.ps1 -List                       list matching HID paths + caps
#   az.ps1 -Cmd "00 12 00;00 12 01"     send packets (hex, first byte = report id) and print replies
param([switch]$List, [string]$Cmd, [string]$CmdFile, [int]$Timeout = 1000, [string]$Match = "vid_0b05&pid_1b3f&mi_01", [int]$Show = 24)
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)   # the project folder
$dll = Join-Path $here "AzHid.dll"
$src = Join-Path $here "AzHid.cs"
if (-not (Test-Path $dll) -or (Get-Item $src).LastWriteTime -gt (Get-Item $dll).LastWriteTime) {
    Add-Type -Path $src -OutputAssembly $dll -OutputType Library
}
Add-Type -Path $dll
if ($List) {
    foreach ($p in [AzHid]::Paths("vid_0b05&pid_1b3f")) {
        try { $d = New-Object AzHid $p; "{0}  page=0x{1:X4} usage=0x{2:X2} in={3} out={4}" -f $p, $d.UsagePage, $d.Usage, $d.InLen, $d.OutLen; $d.Dispose() }
        catch { "$p  (open failed: $($_.Exception.Message))" }
    }
    return
}
if ($CmdFile) { $Cmd = (Get-Content -Raw (Join-Path $here $CmdFile)) }
$paths = [AzHid]::Paths($Match)
if ($paths.Count -eq 0) { throw "device not found: $Match" }
$d = New-Object AzHid $paths[0]
try {
    $d.TimeoutMs = $Timeout
    foreach ($c in ($Cmd -split ";")) {
        if (-not $c.Trim()) { continue }
        $r = $d.Xfer([AzHid]::Hex($c))
        "OUT " + [AzHid]::ToHex([AzHid]::Hex($c), $Show)
        "IN  " + [AzHid]::ToHex($r, $Show)
    }
} finally { $d.Dispose() }

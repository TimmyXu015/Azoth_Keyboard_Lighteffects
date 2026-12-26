# Shared by tray.ps1 and azfx.ps1.

# True while a file is being sent to the screen (by anyone): the keyboard must be left alone.
function Test-ScreenUpload {
    $m = $null
    try { $m = [System.Threading.Mutex]::OpenExisting("Global\AzothExOledUpload") } catch { return $false }
    try { if ($m.WaitOne(0)) { $m.ReleaseMutex(); return $false }; return $true }
    catch [System.Threading.AbandonedMutexException] { try { $m.ReleaseMutex() } catch {}; return $false }
    finally { $m.Dispose() }
}

# True once the running worker really shows this design. The worker writes the name after it has switched; that switch.txt is gone only
# means that somebody picked it up.
function Test-Switched([string]$dir, [string]$name) {
    try { return ([IO.File]::ReadAllText((Join-Path $dir "anim.current")).Trim() -eq $name) } catch { return $false }
}

# Hands an animated design to the animation worker that is already running (it fades over at once). Returns $false when that is
# not possible (nothing running, another kind of design, engine sources changed): then the design must be started the long way.
function Switch-Live([string]$dir, $j) {
    if ([string]$j.type -ne "animated" -or -not $j.effect -or -not $j.colors) { return $false }
    try {
        $live = Join-Path $dir "anim.live"; $pidf = Join-Path $dir "anim.pid"
        if (-not [IO.File]::Exists($live) -or -not [IO.File]::Exists($pidf)) { return $false }
        $id = [IO.File]::ReadAllText($live).Trim()
        if ($id -ne [IO.File]::ReadAllText($pidf).Trim()) { return $false }
        $proc = Get-Process -Id ([int]$id) -ErrorAction SilentlyContinue
        if (-not $proc -or $proc.ProcessName -notmatch "powershell") { return $false }
        $built = [IO.File]::GetLastWriteTimeUtc((Join-Path $dir "AzLight.dll"))
        foreach ($s in "AzHid.cs", "AzFx.cs") { if ([IO.File]::GetLastWriteTimeUtc((Join-Path $dir $s)) -gt $built) { return $false } }
        if ($proc.StartTime.ToUniversalTime() -lt $built) { return $false }      # it runs an older engine
        $inv = [Globalization.CultureInfo]::InvariantCulture
        $speed = if ($j.speed) { ([double]$j.speed).ToString($inv) } else { "1" }
        $bright = if ($j.brightness) { [int]$j.brightness } else { 100 }
        $boost = if ($null -ne $j.boost -and $j.boost -eq $false) { 0 } else { 1 }
        $fps = if ($j.fps) { [int]$j.fps } else { 30 }
        # one finished string per element: in PowerShell a comma binds tighter than +
        $lines = @("name=$($j.name)", "speed=$speed", "bright=$bright", "boost=$boost", "fps=$fps", "colors=$($j.colors -join ',')", "effect=$($j.effect)")
        $tmp = Join-Path $dir "switch.tmp"; $dst = Join-Path $dir "switch.txt"
        [IO.File]::WriteAllLines($tmp, [string[]]$lines)
        if ([IO.File]::Exists($dst)) { [IO.File]::Delete($dst) }
        [IO.File]::Move($tmp, $dst)                                             # the worker never sees a half-written file
        return $true
    } catch { return $false }
}

# builds oled\library\<animation>\<variant>.gif from the downloaded Gear Link originals and our recolours
$here = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)   # the project folder
$src = Join-Path $here "oled\gearlink"
$lib = Join-Path $here "oled\library"
$map = [ordered]@{
  "01 building-rog"    = @(@("building-rog.gif","原版"), @("building-rog_pinkgold.gif","粉金"))
  "10 rog-logo-20th"   = @(@("rog-logo-20th.gif","原版"))
  "11 rog-logo"        = @(@("rog-logo.gif","原版"), @("rog-logo_pinkgold.gif","粉金"))
  "12 rog-neon-glitch" = @(@("rog-neon-glitch.gif","原版"), @("rog-neon-glitch_pinkgold.gif","粉金"))
  "13 rog-shines"      = @(@("rog-shines.gif","原版"), @("rog-shines_pinkgold.gif","粉金"))
}
foreach ($k in $map.Keys) {
  $d = Join-Path $lib $k; New-Item -ItemType Directory -Force $d | Out-Null
  $i = 0
  foreach ($e in $map[$k]) { $i++; $f = Join-Path $src $e[0]; if (Test-Path $f) { Copy-Item -Force $f (Join-Path $d ("{0:00} {1}.gif" -f $i, $e[1])) } }
}
Get-ChildItem $lib -Recurse -File | ForEach-Object { $_.FullName.Substring($lib.Length) }

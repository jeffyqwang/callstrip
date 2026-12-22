# Read-only check, to run during a call: can the Zoom / Meet microphone and camera state be read? Clicks nothing, changes nothing.
#   powershell -STA -ExecutionPolicy Bypass -File tests\probe-readonly.ps1 [-Times 3]
# Please attach the output, and any "unknown label" line from callstrip.log, when reporting that a state shows as "?".
param([int]$Times = 3)
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $root 'src\load-types.ps1')
[void][CallStrip.Bar]::SetProcessDPIAware()
$z = New-Object CallStrip.ZoomProbe; $m = New-Object CallStrip.MeetProbe
foreach ($i in 1..$Times) {
  $sw = [Diagnostics.Stopwatch]::StartNew(); $a = $z.Poll(); $t1 = $sw.ElapsedMilliseconds
  $sw.Restart(); $b = $m.Poll(); $t2 = $sw.ElapsedMilliseconds
  "#$i  Zoom calls: $($a.Count) ($t1 ms)  Meet calls: $($b.Count) ($t2 ms)"
  foreach ($c in @($a) + @($b)) { "  $($c.App)  mic: $($c.Mic)  camera: $($c.Cam)  $($c.Note) $($c.CamNote)" }
  Start-Sleep -Milliseconds 500
}

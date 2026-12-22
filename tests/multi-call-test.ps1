# Several calls at once, without real ones: starts stand-in meeting windows (fake-call.cs) and checks that every call is
# listed and named, and that a click changes only the call it was meant for. Real Zoom / Chrome windows are not touched.
#   powershell -STA -ExecutionPolicy Bypass -File tests\multi-call-test.ps1      exit code 0 = passed
$ErrorActionPreference = 'Stop'
$env:CALLSTRIP_LANG = 'en'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $root 'src\load-types.ps1')
$out = Join-Path $PSScriptRoot 'out'; New-Item -ItemType Directory -Force -Path $out | Out-Null
$name = "FakeCall$PID"; $exe = Join-Path $out "$name.exe"
Add-Type -Path (Join-Path $PSScriptRoot 'fake-call.cs') -OutputAssembly $exe -OutputType WindowsApplication
[CallStrip.ZoomProbe]::ProcessName = $name; [CallStrip.MeetProbe]::ProcessName = $name
$script:fail = 0
function Check([string]$what, [bool]$ok, $got = '') { if ($ok) { "ok    $what" } else { $script:fail++; "FAIL  $what  got: $got" } }
function Start-Call([string]$a) { Start-Process $exe $a -PassThru }
$probe = New-Object CallStrip.Probe; $zp = $probe.ZoomP; $mp = $probe.MeetP
function Read-Calls { $probe.Label($zp.Poll(), 'zoom', 'Zoom'); $probe.Label($mp.Poll(), 'meet', 'Meet') }
function Show($c) { ($c | ForEach-Object { "$($_.Name):$($_.Mic)/$($_.Cam)" }) -join ' ' }
$all = @()
try {
  $z1 = Start-Call 'zoom'; $all += $z1; Start-Sleep -Milliseconds 700
  $s = Show (Read-Calls); Check 'one call has no number' ($s -eq 'Zoom:Off/Off') $s

  $z2 = Start-Call 'zoom'; $all += $z2; Start-Sleep -Milliseconds 500; [void](Read-Calls)
  $z3 = Start-Call 'zoom'; $all += $z3
  $all += Start-Call 'meet "Meet - aaa-bbbb-ccc"'                       # picture-in-picture window
  $all += Start-Call 'meet "Meet - ddd-eeee-fff - Google Chrome"'       # selected tab of a Chrome window
  $all += Start-Call 'meet "Meet - ggg-hhhh-iii - Microphone recording" tab'   # background tab
  Start-Sleep -Milliseconds 900
  $c = @(Read-Calls); $s = Show $c
  Check 'three Zoom and three Meet calls' ($c.Count -eq 6) $s
  Check 'numbered names' ((($c | ForEach-Object Name) -join ',') -eq 'Zoom 1,Zoom 2,Zoom 3,Meet 1,Meet 2,Meet 3') $s
  Check 'first call stays number 1' (($c | Where-Object Name -eq 'Zoom 1').Pid -eq $z1.Id) $s
  $bg = $c | Where-Object Info -eq 'ggg-hhhh-iii'
  Check 'background tab is listed but unknown' ($bg.Mic -eq 'Unknown' -and $bg.Note -like '*background tab*') $s

  $k2 = "zoom-$($z2.Id)"
  $e = $zp.Toggle($k2, $false); $c = @(Read-Calls)
  Check 'microphone of Zoom 2 only' (-not $e -and (($c | Where-Object App -eq 'zoom' | ForEach-Object { "$($_.Mic)/$($_.Cam)" }) -join ' ') -eq 'Off/Off On/Off Off/Off') "$e $(Show $c)"
  $e = $zp.Toggle("zoom-$($z3.Id)", $true); $c = @(Read-Calls)
  Check 'camera of Zoom 3 only' (-not $e -and (($c | Where-Object App -eq 'zoom' | ForEach-Object { "$($_.Mic)/$($_.Cam)" }) -join ' ') -eq 'Off/Off On/Off Off/On') "$e $(Show $c)"
  $tab = $c | Where-Object Info -eq 'ddd-eeee-fff'
  $e = $mp.Toggle($tab.Key, $false); $c = @(Read-Calls)
  $on = ($c | Where-Object { $_.App -eq 'meet' -and $_.Mic -eq 'On' } | ForEach-Object Info) -join ','
  Check 'microphone of one Meet call only' (-not $e -and $on -eq 'ddd-eeee-fff') "$e $(Show $c)"
  Check 'Zoom untouched by a Meet click' ((($c | Where-Object App -eq 'zoom' | ForEach-Object { "$($_.Mic)/$($_.Cam)" }) -join ' ') -eq 'Off/Off On/Off Off/On') (Show $c)

  Stop-Process $z1.Id; Start-Sleep -Milliseconds 500; $c = @(Read-Calls)
  Check 'other calls keep their number' ((($c | Where-Object App -eq 'zoom' | ForEach-Object Name) -join ',') -eq 'Zoom 2,Zoom 3') (Show $c)
  $e = $zp.Toggle("zoom-$($z1.Id)", $false); Check 'click on an ended call is reported' ($e -eq 'This call has ended') $e
} finally {
  foreach ($p in $all) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
  Start-Sleep -Milliseconds 400; Remove-Item $exe -ErrorAction SilentlyContinue
}
if ($script:fail) { "FAIL: $script:fail checks"; exit 1 }
'PASS'

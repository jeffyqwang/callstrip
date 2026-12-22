# Regression test that needs no call and touches no other program: refreshes the bar many times the way the real one does,
# draws every kind of state into one picture and fails if painting threw. Exit code 0 = passed.
# Each state is refreshed 20 times on purpose: a past bug (buttons losing their layout on refresh) never showed on the first paint.
#   powershell -STA -ExecutionPolicy Bypass -File tests\render-test.ps1 [-Lang en|zh] [-Out <png>] [-UpdateDocs]
# The picture goes to tests\out\bar-states.png; -UpdateDocs also overwrites docs\bar.png (used in the README).
param([ValidateSet('en', 'zh')][string]$Lang = 'en', [string]$Out, [switch]$UpdateDocs)
$ErrorActionPreference = 'Stop'
$env:CALLSTRIP_LANG = $Lang
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $root 'src\load-types.ps1')
[void][CallStrip.Bar]::SetProcessDPIAware()
if (-not $Out) { New-Item -ItemType Directory -Force -Path (Join-Path $PSScriptRoot 'out') | Out-Null; $Out = Join-Path $PSScriptRoot 'out\bar-states.png' }
$log = Join-Path ([IO.Path]::GetTempPath()) "callstrip-render-test-$PID.log"
[CallStrip.Log]::Path = $log

function S([string]$name, [string]$mic, [string]$cam = 'Off', [int]$spk = 1, [bool]$err = $false, [bool]$camErr = $false) {
  $s = New-Object CallStrip.AppState; $s.Present = $true; $s.Name = $name; $s.Key = $name; $s.App = $name.Substring(0, 4).ToLower()
  $s.Mic = [CallStrip.Mic]$mic; $s.Cam = [CallStrip.Mic]$cam; $s.Spk = $spk; $s.Err = $err; $s.CamErr = $camErr; $s
}
# Each case is the list of running calls. Speaker: 0 no audio, 1 playing, 2 muted here. $true = last click failed (red outline)
$cases = @(
  , @((S 'Zoom' 'Off' 'Off'), (S 'Meet' 'On' 'On' 2))
  , @((S 'Zoom 1' 'Off' 'Off' 2), (S 'Zoom 2' 'On' 'On'), (S 'Meet' 'Off' 'Off'))
  , @((S 'Zoom' 'Unknown' 'Unknown' 0 $true), (S 'Meet' 'Off' 'Off'))
  , @(, (S 'Meet' 'Off' 'Unknown' 1 $false $true))
)
$many = @(1..14 | ForEach-Object { S $(if ($_ -le 7) { "Zoom $_" } else { "Meet $($_ - 7)" }) $(if ($_ % 3) { 'Off' } else { 'On' }) })   # wraps into rows
$imgs = @()
foreach ($c in $cases + , $many) {
  $bar = New-Object CallStrip.Bar
  foreach ($i in 1..20) {
    if ($i -lt 20) { $bar.SetCalls(@((S 'Zoom' $(if ($i % 2) { 'On' } else { 'Off' }) $(if ($i % 3) { 'Off' } else { 'On' }) ($i % 3)), (S 'Meet' 'Off'))) }
    else { $bar.SetCalls($c) }
  }
  $bmp = New-Object Drawing.Bitmap($bar.Width, $bar.Height)
  $bar.DrawToBitmap($bmp, (New-Object Drawing.Rectangle(0, 0, $bar.Width, $bar.Height)))
  if ($c.Count -eq 14) { $wide = $bmp } else { $imgs += $bmp }
  $area = [Windows.Forms.Screen]::FromPoint((New-Object Drawing.Point($bar.AnchorCX, $bar.AnchorTop))).WorkingArea
  if ($bar.Width -gt $area.Width) { "FAIL: $($c.Count) calls are wider than the screen"; exit 1 }
  $bar.Dispose()
}
$w = 0; $h = 20; foreach ($im in $imgs) { $w = [math]::Max($w, $im.Width); $h += $im.Height + 20 }; $w += 40
$sheet = New-Object Drawing.Bitmap $w, $h
$g = [Drawing.Graphics]::FromImage($sheet); $g.Clear([Drawing.Color]::FromArgb(90, 110, 140))
$y = 20; foreach ($im in $imgs) { $g.DrawImage($im, 20, $y, $im.Width, $im.Height); $y += $im.Height + 20 }
$sheet.Save($Out)
if ($UpdateDocs) { $sheet.Save((Join-Path $root 'docs\bar.png')) }
$g.Dispose(); $sheet.Dispose()
$wide.Save([IO.Path]::ChangeExtension($Out, '.many.png'))

$errors = if (Test-Path $log) { @(Get-Content $log -Encoding UTF8 | Where-Object { $_ -match 'ERROR' }) } else { @() }
if ($errors.Count) { "FAIL: painting threw $($errors.Count) times (log: $log)"; $errors | Select-Object -First 5; exit 1 }
"PASS: $($cases.Count + 1) states, 20 refreshes each, no paint errors. Picture: $Out"

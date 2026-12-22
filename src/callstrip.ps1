# CallStrip: a small always-on-top bar that shows your microphone, camera and speaker for each running Zoom / Google Meet call.
#   [Z] Zoom 1  mic  camera  speaker | [Z] Zoom 2  mic  camera  speaker | [M] Meet  mic  camera  speaker  x
# Reading and clicking the buttons happens in callstrip.cs, muting on this PC in ../audio/app-audio-lib.ps1.
# Started at logon by the scheduled task from ../install.ps1; a mutex keeps it to a single instance.
# Files in %USERPROFILE%\.config\callstrip: callstrip.log, state.json (read by callstrip-ctl.ps1), position.txt,
# and optionally your own zoom.png / meet.png to replace the letter tiles.
# -Test uses its own mutex, toggle event and state file and allows screenshots, so it does not disturb a running bar.
param([switch]$Test, [int]$IntervalMs = 700)
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$tag = if ($Test) { '_Test' } else { '' }
$created = $false
$mtx = New-Object Threading.Mutex($true, "Local\CallStrip$tag", [ref]$created)
if (-not $created) { exit 0 }

$cfgDir = Join-Path $env:USERPROFILE '.config\callstrip'
New-Item -ItemType Directory -Force -Path $cfgDir | Out-Null
$stateFile = Join-Path $cfgDir "state$($tag.ToLower() -replace '_', '-').json"
$posFile   = Join-Path $cfgDir 'position.txt'
$root      = Split-Path $PSScriptRoot -Parent

. (Join-Path $root 'audio\app-audio-lib.ps1')     # Get-AppPids / Invoke-AppMute
. (Join-Path $PSScriptRoot 'load-types.ps1')        # CallStrip.*
[CallStrip.Log]::Path = Join-Path $cfgDir "callstrip$($tag.ToLower() -replace '_', '-').log"
function Write-BarLog([string]$m) { [CallStrip.Log]::Write($m) }
[void][CallStrip.Bar]::SetProcessDPIAware()
# Log exceptions that escape on the UI thread instead of showing the .NET dialog. Must be set before the first window exists
[Windows.Forms.Application]::SetUnhandledExceptionMode([Windows.Forms.UnhandledExceptionMode]::CatchException)
[Windows.Forms.Application]::add_ThreadException({ param($s, $e) Write-BarLog "ERROR unhandled on UI thread: $($e.Exception)" })

$probe = New-Object CallStrip.Probe
$probe.IntervalMs = $IntervalMs
$bar = New-Object CallStrip.Bar
$bar.Capturable = [bool]$Test
foreach ($n in 'Zoom', 'Meet') {
  $f = Join-Path $cfgDir "$($n.ToLower()).png"
  if (Test-Path $f) { try { $bar."${n}Icon" = [Drawing.Image]::FromFile($f) } catch { Write-BarLog "ERROR loading ${f}: $_" } }
}
if (-not $Test -and (Test-Path $posFile)) {
  $p = @((Get-Content $posFile -TotalCount 1) -split ',')
  if ($p.Count -eq 2) { $bar.AnchorCX = [int]$p[0]; $bar.AnchorTop = [int]$p[1] }
}

# ---------- Speaker: mute on this PC only ----------
$script:meetPids = @(); $script:meetPidsAt = [datetime]::MinValue
$script:spk = @{}            # call key -> 0 no audio yet, 1 playing, 2 muted here
$script:spkClicked = @{}     # call keys whose speaker was clicked, so their state is what the user wants
$script:mutedZoom = $false   # a Zoom call was muted from here and Windows may hand that mute on, see below
function Get-SpkState($call) {
  if ($call.App -eq 'zoom') { $pids = @($call.Pid) }
  else {
    # Meet = all of Chrome. Reading command lines through CIM is slow, so refresh every 15 s
    if ((Get-Date) -ge $script:meetPidsAt) { $script:meetPids = @(Get-AppPids 'Meet'); $script:meetPidsAt = (Get-Date).AddSeconds(15) }
    $pids = $script:meetPids
  }
  if ($pids.Count -eq 0) { return 0 }
  $r = [CallStripAudio.Session]::Run([uint32[]]$pids, 0) -split ','
  if ([int]$r[0] -eq 0) { 0 } elseif ([int]$r[1] -eq [int]$r[0]) { 2 } else { 1 }
}
function Update-Speakers($calls) {
  $new = @{}
  foreach ($c in $calls) {
    $v = Get-SpkState $c
    # Windows remembers the mute per program, so a Zoom call that starts while another one is muted (or was when it ended)
    # begins muted as well. Undo that once: only the call that was clicked should be silent
    if ($v -eq 2 -and $c.App -eq 'zoom' -and $script:mutedZoom -and -not $script:spkClicked[$c.Key] -and -not $script:spk[$c.Key]) {
      [void][CallStripAudio.Session]::Run([uint32[]]@($c.Pid), 3); $v = 1; $script:mutedZoom = $false
      Write-BarLog "$($c.Name) started muted because of an earlier call, sound turned back on"
    }
    $new[$c.Key] = $v
  }
  $script:spk = $new
  foreach ($k in @($script:spkClicked.Keys)) { if (-not $new.ContainsKey($k)) { $script:spkClicked.Remove($k) } }
}
function Switch-Speaker([string]$key) {
  $c = $probe.Calls | Where-Object { $_.Key -eq $key } | Select-Object -First 1
  if (-not $c) { return }
  try {
    # Zoom: just this meeting. Meet: all of Chrome, so every Meet call goes silent together
    $r = if ($c.App -eq 'zoom') { Invoke-AppMute 'Zoom' 1 $c.Pid $c.Name } else { Invoke-AppMute 'Meet' 1 }
    $script:spkClicked[$key] = $true
    if ($c.App -eq 'zoom' -and $r -and $r.Total -gt 0) { $script:mutedZoom = $r.Muted -eq $r.Total }
    Write-BarLog ("{0} speaker click: {1}" -f $c.Name, $(if ($r) { "$($r.Muted) of $($r.Total) audio sessions muted" } else { 'not running' }))
  } catch { Write-BarLog "ERROR $($c.Name) speaker click: $_" }
  $script:meetPidsAt = [datetime]::MinValue
  $script:nextAudio = [datetime]::MinValue
}

# ---------- Show / hide ----------
$script:hidden = $false        # hidden by the user (x or callstrip-ctl.ps1) until the current calls end
$script:lastPresent = [datetime]::MinValue
$script:absentSince = $null
$script:toggleSeq = 0
$script:nextAudio = [datetime]::MinValue
$script:nextTop = [datetime]::MinValue
$script:lastJson = ''
$script:lastPolls = -1; $script:pollsStuckSince = $null
$script:tickErr = 0
function Set-Hidden([bool]$v, [string]$why) {
  if ($script:hidden -ne $v) { $script:hidden = $v; Write-BarLog "$(if ($v) { 'hidden' } else { 'shown' }) ($why)" }
}

$bar.add_MicClick([Action[string]] { param($k) $probe.Request("${k}:mic") })
$bar.add_CamClick([Action[string]] { param($k) $probe.Request("${k}:cam") })
$bar.add_SpeakerClick([Action[string]] { param($k) Switch-Speaker $k })
$bar.add_HideClick([Action] { Set-Hidden $true 'x clicked' })
$bar.add_Moved([Action] { if (-not $Test) { "$($bar.AnchorCX),$($bar.AnchorTop)" | Set-Content -LiteralPath $posFile -Encoding ASCII } })

$toggleEv = New-Object Threading.EventWaitHandle($false, [Threading.EventResetMode]::AutoReset, "Local\CallStrip_Toggle$tag")

function Write-State($calls) {
  $o = [ordered]@{
    pid = $PID; visible = $bar.Visible; hidden = $script:hidden; toggleSeq = $script:toggleSeq
    calls = @($calls | ForEach-Object { [ordered]@{ app = $_.App; name = $_.Name; info = $_.Info; mic = "$($_.Mic)"; cam = "$($_.Cam)"; speaker = $_.Spk; note = $_.Note; camNote = $_.CamNote } })
  }
  $j = $o | ConvertTo-Json -Compress -Depth 4
  if ($j -ne $script:lastJson) { $script:lastJson = $j; [IO.File]::WriteAllText($stateFile, $j, (New-Object Text.UTF8Encoding($false))) }
}
function Format-Calls($calls) { if ($calls.Count) { ($calls | ForEach-Object { "$($_.Name)=$($_.Mic)" }) -join ' ' } else { 'no calls' } }

$timer = New-Object Windows.Forms.Timer
$timer.Interval = 300
$timer.Add_Tick({
  try {
    $now = Get-Date
    $calls = @($probe.Calls)
    $any = $calls.Count -gt 0
    if ($any) { $script:lastPresent = $now; $script:absentSince = $null }
    elseif ($script:hidden) {
      if (-not $script:absentSince) { $script:absentSince = $now }
      elseif (($now - $script:absentSince).TotalSeconds -gt 20) { Set-Hidden $false 'calls ended' }
    }
    if ($toggleEv.WaitOne(0)) { $script:toggleSeq++; if ($any) { Set-Hidden (-not $script:hidden) 'toggle command' } }

    if ($now -ge $script:nextAudio) {
      Update-Speakers $calls
      $script:nextAudio = $now.AddMilliseconds(900)
    }
    # Keep the bar for 3 s after the last call disappears, so one missed poll does not make it flicker
    $show = (($now - $script:lastPresent).TotalSeconds -lt 3) -and -not $script:hidden
    foreach ($c in $calls) { $c.Spk = [int]$script:spk[$c.Key] }
    if ($any) { $bar.SetCalls($calls) }
    if ($show -ne $bar.Visible) {
      if ($show) { $bar.Show(); $bar.KeepOnTop() } else { $bar.Hide() }
      Write-BarLog ("bar {0}: {1}" -f $(if ($show) { 'appears' } else { 'goes away' }), (Format-Calls $calls))
    }
    if ($show -and $now -ge $script:nextTop) { $bar.KeepOnTop(); $script:nextTop = $now.AddSeconds(3) }
    Write-State $calls

    # Self-check: no poll for 60 s means a cross-process call is stuck. Exit and let the watchdog start a fresh one
    $polls = $probe.Polls
    if ($polls -ne $script:lastPolls) { $script:lastPolls = $polls; $script:pollsStuckSince = $null }
    elseif (-not $script:pollsStuckSince) { $script:pollsStuckSince = $now }
    elseif (($now - $script:pollsStuckSince).TotalSeconds -gt 60) {
      Write-BarLog 'ERROR polling thread stuck for 60 s, exiting so the watchdog can restart it'
      $timer.Stop(); [Windows.Forms.Application]::Exit()
    }
  } catch {
    if ($script:tickErr++ % 200 -eq 0) { Write-BarLog "ERROR in refresh: $_" }
  }
})

Write-BarLog "started pid=$PID$(if ($Test) { ' (test)' })"
$probe.Start()
$timer.Start()
[Windows.Forms.Application]::Run()
Write-BarLog "stopped pid=$PID"
$mtx.ReleaseMutex()

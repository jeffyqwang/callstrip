# Show / hide the bar from a hotkey tool, a launcher or the command line.
#   bar not running  -> start it (through the scheduled task when installed)
#   in a call        -> toggle visibility (hiding only lasts until your current calls end)
#   not in a call    -> just say so; the bar appears by itself when a call starts
#   -Status          -> report only, change nothing
param([switch]$Status)
[Console]::OutputEncoding = [Text.Encoding]::UTF8
. (Join-Path $PSScriptRoot 'i18n.ps1')
$stateFile = Join-Path $env:USERPROFILE '.config\callstrip\state.json'
function Read-State { if (Test-Path $stateFile) { try { Get-Content $stateFile -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $null } } }
function Describe($s) {
  $mic = @{ On = (T 'mic on' '麦开着'); Off = (T 'mic muted' '麦已静音'); Unknown = (T 'mic unknown' '麦读不到') }
  $cam = @{ On = (T 'camera on' '摄像头开着'); Off = (T 'camera off' '摄像头关着'); Unknown = (T 'camera unknown' '摄像头读不到') }
  $parts = @()
  foreach ($a in $s.calls) {
    $items = @($mic["$($a.mic)"], $cam["$($a.cam)"])
    if ($a.speaker -eq 2) { $items += (T 'muted on this PC' '本机静音中') }
    $parts += "$($a.name): $($items -join ', ')"
  }
  $parts -join ' | '
}

$ev = $null
try { $ev = [Threading.EventWaitHandle]::OpenExisting('Local\CallStrip_Toggle') } catch { }
if (-not $ev) {
  if ($Status) { T 'CallStrip is not running' 'CallStrip 没在运行'; exit 0 }
  $t = Get-ScheduledTask -TaskPath '\CallStrip\' -TaskName 'CallStrip' -ErrorAction SilentlyContinue
  if ($t) { Start-ScheduledTask -InputObject $t }
  else {
    $ps = Join-Path $PSScriptRoot 'callstrip.ps1'
    Start-Process conhost.exe -ArgumentList "--headless powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -File `"$ps`"" -WindowStyle Hidden
  }
  T 'CallStrip started. It appears when you join a Zoom or Meet call' 'CallStrip 已启动：开着 Zoom / Meet 会时自动出现'
  exit 0
}

$s0 = Read-State
if ($Status) {
  if (-not $s0) { T 'CallStrip is running, no state yet' 'CallStrip 在运行，还没有状态'; exit 0 }
  if (@($s0.calls).Count -eq 0) { T 'CallStrip is running, not in a call' 'CallStrip 在运行，现在没在开会'; exit 0 }
  "$(if ($s0.visible) { T 'Visible' '显示中' } elseif ($s0.hidden) { T 'Hidden' '已隐藏' } else { T 'Not shown' '未显示' }) - $(Describe $s0)"
  exit 0
}

$seq0 = if ($s0) { $s0.toggleSeq } else { -1 }
[void]$ev.Set()
$s = $null
for ($i = 0; $i -lt 25; $i++) {
  Start-Sleep -Milliseconds 100
  $s = Read-State
  if ($s -and $s.toggleSeq -ne $seq0) { break }
}
if (-not $s -or $s.toggleSeq -eq $seq0) { T 'CallStrip did not respond. Log: %USERPROFILE%\.config\callstrip\callstrip.log' 'CallStrip 没响应（日志：%USERPROFILE%\.config\callstrip\callstrip.log）'; exit 1 }
if (@($s.calls).Count -eq 0) { T 'Not in a call. The bar appears when you join one' '现在没在开会：开会时会自动出现'; exit 0 }
"$(if ($s.hidden) { T 'Hidden until your calls end' '已隐藏（这轮会开完自动恢复）' } else { T 'Visible' '已显示' }) - $(Describe $s)"

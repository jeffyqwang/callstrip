# Mute one call on this PC only. People in the call still hear you and your microphone does not change.
# Handy with two calls open: the sound of one no longer leaks into the microphone of the other.
# While muted, a small badge with a countdown stays on screen (mute-badge.ps1); after 10 minutes the sound comes back by itself.
#   app-mute.ps1              toggle Zoom
#   app-mute.ps1 -App Meet    toggle Google Meet (all of Chrome, see app-audio-lib.ps1)
#   -On / -Off                force mute / unmute
#   -Status                   report only
param([switch]$Status, [switch]$On, [switch]$Off, [ValidateSet('Zoom', 'Meet')][string]$App = 'Zoom')
[Console]::OutputEncoding = [Text.Encoding]::UTF8
. (Join-Path $PSScriptRoot '..\src\i18n.ps1')
. (Join-Path $PSScriptRoot 'app-audio-lib.ps1')

$mode = if ($Status) { 0 } elseif ($On) { 2 } elseif ($Off) { 3 } else { 1 }
$proc = if ($App -eq 'Meet') { 'Chrome' } else { 'Zoom' }
$r = Invoke-AppMute $App $mode
if ($null -eq $r) { T "$proc is not running" "$proc 没在运行"; exit 0 }
$total = $r.Total; $muted = $r.Muted
if ($total -eq 0) { T "$App has no audio output right now, nothing to mute" "$App 现在没有声音输出，没东西可静音" }
elseif ($Status) { T "${App}: $muted of $total audio sessions muted" "$App 播放 $total 路，静音 $muted 路" }
elseif ($muted -eq $total) {
  if ($App -eq 'Meet') { T 'Meet is muted on this PC (all of Chrome). The call and your microphone are unchanged' 'Meet 已在本机静音（整个 Chrome 不出声），会议和麦克风不变' }
  else { T 'Zoom is muted on this PC. The call and your microphone are unchanged' 'Zoom 已在本机静音，会议和麦克风不变' }
}
elseif ($muted -eq 0) { T "$App sound is back" "$App 声音已恢复" }
else { T "$App is partly muted ($muted of $total). Run again to mute all" "$App 部分静音（$muted/$total 路），再执行一次会全部静音" }

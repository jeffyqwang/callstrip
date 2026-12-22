# Renders docs\demo.gif from the real bar control. The bar is excluded from screen capture on purpose, so it cannot simply be recorded.
# Needs ffmpeg in PATH. Touches no meeting app.
#   powershell -STA -ExecutionPolicy Bypass -File docs\make-demo.ps1
$ErrorActionPreference = 'Stop'
$env:CALLSTRIP_LANG = 'en'
$root = Split-Path $PSScriptRoot -Parent
. (Join-Path $root 'src\load-types.ps1')
[void][CallStrip.Bar]::SetProcessDPIAware()
$tmp = Join-Path ([IO.Path]::GetTempPath()) "callstrip-demo-$PID"
New-Item -ItemType Directory -Force -Path $tmp | Out-Null

$W = 960; $H = 260; $barY = 34
$bar = New-Object CallStrip.Bar
$priv = [Reflection.BindingFlags]'NonPublic,Instance'
$fHover = [CallStrip.Bar].GetField('hover', $priv); $mHit = [CallStrip.Bar].GetMethod('HitTest', $priv); $mTip = [CallStrip.Bar].GetMethod('TipFor', $priv)
$fTip = New-Object Drawing.Font('Segoe UI', 9); $fCap = New-Object Drawing.Font('Segoe UI Semibold', 13)
$script:n = 0; $list = New-Object Text.StringBuilder
$script:calls = @()

function St([string]$name, [string]$mic, [int]$spk = 1) {
  $s = New-Object CallStrip.AppState; $s.Present = $true; $s.Name = $name; $s.App = $name.Substring(0, 4).ToLower(); $s.Key = $name -replace ' ', '-'
  $s.Mic = [CallStrip.Mic]$mic; $s.Cam = [CallStrip.Mic]'Off'; $s.Spk = $spk; $s
}
function Rounded([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
  $p = New-Object Drawing.Drawing2D.GraphicsPath; $d = 2 * $r
  $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
  $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90); $p.CloseFigure(); $p
}
function BarX { [int](($W - $bar.Width) / 2) }
function Target([string]$id) {   # centre of a button, in picture coordinates
  $xs = @(); for ($x = 0; $x -lt $bar.Width; $x += 2) { if ($mHit.Invoke($bar, @([Drawing.Point](New-Object Drawing.Point($x, [int]($bar.Height / 2))))) -eq $id) { $xs += $x } }
  @(((BarX) + ($xs[0] + $xs[-1]) / 2), ($barY + $bar.Height / 2 + 4))
}
function Frame([double]$sec, [string]$caption, $cursor = $null, [string]$hover = '', [bool]$down = $false) {
  $bmp = New-Object Drawing.Bitmap $W, $H; $g = [Drawing.Graphics]::FromImage($bmp)
  $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'AntiAliasGridFit'
  $bg = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(226, 232, 240)); $g.FillRectangle($bg, 0, 0, $W, $H)
  if ($script:calls.Count) {
    $bar.SetCalls($script:calls)
    $fHover.SetValue($bar, $(if ($hover) { $hover } else { $null }))
    $b = New-Object Drawing.Bitmap $bar.Width, $bar.Height
    $bar.DrawToBitmap($b, (New-Object Drawing.Rectangle(0, 0, $bar.Width, $bar.Height)))
    $x0 = BarX; $tb = New-Object Drawing.TextureBrush $b; $tb.TranslateTransform($x0, $barY)
    $path = Rounded $x0 $barY $bar.Width $bar.Height 11; $g.FillPath($tb, $path)
    if ($hover) {
      $t = [string]$mTip.Invoke($bar, @($hover)); $sz = $g.MeasureString($t, $fTip); $c = Target $hover
      $tx = [math]::Min($c[0] - 24, $W - $sz.Width - 44); $ty = $barY + $bar.Height + 9
      $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(48, 49, 52))), (Rounded $tx $ty ($sz.Width + 24) ($sz.Height + 16) 8))
      $g.DrawString($t, $fTip, (New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(232, 234, 237))), ($tx + 12), ($ty + 8))
    }
    $b.Dispose()
  }
  $cs = $g.MeasureString($caption, $fCap)
  $g.DrawString($caption, $fCap, (New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(30, 41, 59))), (($W - $cs.Width) / 2), ($H - 52))
  if ($cursor) {
    $k = if ($down) { 1.25 } else { 1.5 }
    $pts = @(@(0, 0), @(0, 16), @(4, 12.5), @(6.8, 18.5), @(9.3, 17.4), @(6.6, 11.6), @(11.8, 11.6)) | ForEach-Object { New-Object Drawing.PointF(($cursor[0] + $_[0] * $k), ($cursor[1] + $_[1] * $k)) }
    $g.FillPolygon([Drawing.Brushes]::White, [Drawing.PointF[]]$pts); $g.DrawPolygon((New-Object Drawing.Pen ([Drawing.Color]::Black), 1.4), [Drawing.PointF[]]$pts)
  }
  $f = Join-Path $tmp ('f{0:000}.png' -f $script:n); $script:n++; $bmp.Save($f); $g.Dispose(); $bmp.Dispose()
  [void]$list.AppendLine("file '$($f -replace '\\', '/')'"); [void]$list.AppendLine("duration $($sec.ToString([Globalization.CultureInfo]::InvariantCulture))")
}
function Step-Cursor($from, $to, [string]$caption) {
  foreach ($i in 1..12) { $t = $i / 12.0; $e = $t * $t * (3 - 2 * $t); Frame 0.04 $caption @(($from[0] + ($to[0] - $from[0]) * $e), ($from[1] + ($to[1] - $from[1]) * $e)) }
}

Frame 1.3 'No call, nothing on screen'
$script:calls = @((St 'Zoom' 'Off')); Frame 1.6 'Join a call and the bar appears'
$script:calls = @((St 'Zoom' 'Off'), (St 'Meet' 'Off')); Frame 1.5 'Join another one'
$script:calls = @((St 'Zoom 1' 'Off'), (St 'Zoom 2' 'Off'), (St 'Meet' 'Off')); Frame 1.8 'And another one'
$start = @(($W - 90), ($H - 70)); $c1 = 'Muted is red. Click to unmute'
$p1 = Target 'Zoom-1:mic'; Step-Cursor $start $p1 $c1; Frame 1.7 $c1 $p1 'Zoom-1:mic'; Frame 0.12 $c1 $p1 'Zoom-1:mic' $true
$script:calls = @((St 'Zoom 1' 'On'), (St 'Zoom 2' 'Off'), (St 'Meet' 'Off')); Frame 2.2 'Live is green: only Zoom 1 can hear you' $p1 'Zoom-1:mic'
$c2 = 'Silence one call on this PC only'
$p2 = Target 'Zoom-2:spk'; Step-Cursor $p1 $p2 $c2; Frame 2.4 $c2 $p2 'Zoom-2:spk'; Frame 0.12 $c2 $p2 'Zoom-2:spk' $true
$script:calls = @((St 'Zoom 1' 'On'), (St 'Zoom 2' 'Off' 2), (St 'Meet' 'Off')); Frame 1.8 $c2 $p2 'Zoom-2:spk'
$c3 = 'Click again to mute yourself'
Step-Cursor $p2 $p1 $c3; Frame 0.9 $c3 $p1 'Zoom-1:mic'; Frame 0.12 $c3 $p1 'Zoom-1:mic' $true
$script:calls = @((St 'Zoom 1' 'Off'), (St 'Zoom 2' 'Off' 2), (St 'Meet' 'Off')); Frame 2.0 'Muted everywhere' $p1

# The concat demuxer ignores the duration of the last entry, so the last frame is listed once more
[void]$list.AppendLine("file '$((Join-Path $tmp ('f{0:000}.png' -f ($script:n - 1))) -replace '\\', '/')'")
$concat = Join-Path $tmp 'list.txt'; [IO.File]::WriteAllText($concat, $list.ToString())
$out = Join-Path $PSScriptRoot 'demo.gif'
$ErrorActionPreference = 'Continue'
ffmpeg -nostdin -y -loglevel error -f concat -safe 0 -i $concat -fps_mode vfr -vf 'split[a][b];[a]palettegen=stats_mode=full[p];[b][p]paletteuse=dither=none:diff_mode=rectangle' $out
if ($LASTEXITCODE -ne 0) { 'ffmpeg failed'; exit 1 }
Remove-Item -Recurse -Force $tmp
"$out  $([int]((Get-Item $out).Length / 1KB)) KB, $script:n frames"

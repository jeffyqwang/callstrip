# Badge shown while an app or a single Zoom meeting is muted on this PC, so you do not forget: red dot, "Zoom is muted" and a countdown.
# Started by app-audio-lib.ps1, one per app or meeting. Never takes focus, stays on top, invisible to screen sharing.
# When the sound comes back (badge clicked, unmuted elsewhere, or time is up) it turns green for 2.5 s and fades out.
param([double]$Minutes = 10, [ValidateSet('Zoom', 'Meet')][string]$App = 'Zoom', [uint32]$CallPid = 0, [string]$Label = $App)
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$created = $false
$mtx = New-Object Threading.Mutex($true, "Local\CallStrip_MuteBadge_${App}_$CallPid", [ref]$created)
if (-not $created) { exit 0 }
# Several badges stack: take the first free slot
for ($slot = 0; ; $slot++) {
  $free = $false
  $slotMtx = New-Object Threading.Mutex($true, "Local\CallStrip_MuteSlot_$slot", [ref]$free)
  if ($free) { break }
  $slotMtx.Dispose()
}

. (Join-Path $PSScriptRoot '..\src\i18n.ps1')
. (Join-Path $PSScriptRoot 'app-audio-lib.ps1')
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
if (-not ('CallStripAudio.Badge' -as [type])) {
Add-Type -ReferencedAssemblies System.Windows.Forms, System.Drawing -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
namespace CallStripAudio {
  public class Badge : Form {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint aff);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    struct RECT { public int L, T, R, B; }
    // Where the bar (window title "CallStrip") is, so the badge can stay clear of it. Empty when it is not shown
    public static System.Drawing.Rectangle BarRect() {
      IntPtr h = FindWindow(null, "CallStrip");
      if (h == IntPtr.Zero || !IsWindowVisible(h)) return System.Drawing.Rectangle.Empty;
      RECT r; GetWindowRect(h, out r); return System.Drawing.Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
    }
    public Badge() { SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true); }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams {
      get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x00000080 | 0x00000008; return cp; } // NOACTIVATE | TOOLWINDOW | TOPMOST
    }
    protected override void OnHandleCreated(EventArgs e) {
      base.OnHandleCreated(e);
      int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4);   // rounded corners on Windows 11
      int dark = 1;  DwmSetWindowAttribute(Handle, 20, ref dark, 4);
      SetWindowDisplayAffinity(Handle, 0x11);   // WDA_EXCLUDEFROMCAPTURE: not visible in screen sharing or recordings
    }
  }
}
'@
}
[void][CallStripAudio.Badge]::SetProcessDPIAware()   # draw in physical pixels so text stays sharp

function Get-Pids { @(Get-AppPids $App $CallPid) }

# ---------- Look ----------
$form = New-Object CallStripAudio.Badge
$g0 = $form.CreateGraphics(); $s = $g0.DpiX / 96.0; $g0.Dispose()
function Px([double]$v) { [int][math]::Round($v * $s) }
$fontName  = if ($CallStripZh) { 'Microsoft YaHei UI' } else { 'Segoe UI' }
$fontTitle = New-Object Drawing.Font($fontName, 10.5, [Drawing.FontStyle]::Bold)
$fontSub   = New-Object Drawing.Font($fontName, 9)
$cBg       = [Drawing.Color]::FromArgb(32, 33, 36)
$cBgHover  = [Drawing.Color]::FromArgb(48, 49, 53)
$cTitle    = [Drawing.Color]::FromArgb(240, 240, 240)
$cSub      = [Drawing.Color]::FromArgb(160, 164, 170)
$cRed      = [Drawing.Color]::FromArgb(234, 67, 53)
$cGreen    = [Drawing.Color]::FromArgb(52, 168, 83)

$state = @{ Title = (T "$Label is muted" "$Label 已静音"); Sub = ''; Dot = $cRed; Hover = $false; Done = $false }

$form.FormBorderStyle = 'None'
$form.ShowInTaskbar = $false
$form.TopMost = $true
$form.StartPosition = 'Manual'
$form.BackColor = $cBg
$form.Opacity = 0.96
$form.Cursor = [Windows.Forms.Cursors]::Hand

function Layout {
  $g = $form.CreateGraphics()
  $wT = $g.MeasureString($state.Title, $fontTitle).Width
  $wS = if ($state.Sub) { $g.MeasureString($state.Sub, $fontSub).Width } else { 0 }
  $g.Dispose()
  $w = (Px 16) + (Px 10) + (Px 10) + $wT + $(if ($wS) { (Px 12) + $wS } else { 0 }) + (Px 18)
  $w = [math]::Max([int]$w, (Px 160))
  $h = Px 40
  $wa = [Windows.Forms.Screen]::PrimaryScreen.WorkingArea
  $x = $wa.Left + [int](($wa.Width - $w) / 2)
  $y = $wa.Top + (Px 12) + $slot * (Px 48)
  # Go below the bar if it is in the way, or above it if there is no room. Recomputed every second, so it follows the bar
  $bar = [CallStripAudio.Badge]::BarRect()
  if (-not $bar.IsEmpty -and $bar.IntersectsWith((New-Object Drawing.Rectangle($x, $wa.Top, $w, ((Px 12) + ($slot + 1) * (Px 48)))))) {
    $y = $bar.Bottom + (Px 8) + $slot * (Px 48)
    if ($y + $h -gt $wa.Bottom) { $y = $bar.Top - (Px 8) - $h - $slot * (Px 48) }
  }
  $form.SetBounds($x, $y, $w, $h)
}

$form.Add_Paint({
  param($sender, $e)
  $g = $e.Graphics
  $g.SmoothingMode = 'AntiAlias'; $g.TextRenderingHint = 'ClearTypeGridFit'
  $g.Clear($(if ($state.Hover -and -not $state.Done) { $cBgHover } else { $cBg }))
  $h = $form.ClientSize.Height
  $d = Px 10; $x = Px 16
  $b = New-Object Drawing.SolidBrush $state.Dot
  $g.FillEllipse($b, $x, [int](($h - $d) / 2), $d, $d); $b.Dispose()
  $x += $d + (Px 10)
  $szT = $g.MeasureString($state.Title, $fontTitle)
  $bt = New-Object Drawing.SolidBrush $cTitle
  $g.DrawString($state.Title, $fontTitle, $bt, $x, [single](($h - $szT.Height) / 2)); $bt.Dispose()
  if ($state.Sub) {
    $x += $szT.Width + (Px 12)
    $szS = $g.MeasureString($state.Sub, $fontSub)
    $bs = New-Object Drawing.SolidBrush $cSub
    $g.DrawString($state.Sub, $fontSub, $bs, $x, [single](($h - $szS.Height) / 2 + (Px 1))); $bs.Dispose()
  }
})

# ---------- State ----------
$deadline = (Get-Date).AddMinutes($Minutes)
function Update-Countdown {
  $left = $deadline - (Get-Date); if ($left.TotalSeconds -lt 0) { $left = [TimeSpan]::Zero }
  $state.Sub = ((T 'back on in {0}:{1:00}. Click to unmute' '{0}:{1:00} 后自动恢复 · 点击恢复') -f [int][math]::Floor($left.TotalMinutes), $left.Seconds)
}

$fade = New-Object Windows.Forms.Timer; $fade.Interval = 40
$fade.Add_Tick({ if ($form.Opacity -le 0.06) { $fade.Stop(); $form.Close() } else { $form.Opacity -= 0.06 } })
$hold = New-Object Windows.Forms.Timer; $hold.Interval = 2500
$hold.Add_Tick({ $hold.Stop(); $fade.Start() })

# Confirmation once the sound is back: green dot and the reason
function Show-Restored([string]$why) {
  if ($state.Done) { return }
  $state.Done = $true; $timer.Stop()
  $state.Title = T "$Label sound is on" "$Label 已恢复出声"; $state.Sub = $why; $state.Dot = $cGreen
  $form.Cursor = [Windows.Forms.Cursors]::Default
  Layout; $form.Invalidate(); $hold.Start()
}

$form.Add_MouseEnter({ $state.Hover = $true; $form.Invalidate() })
$form.Add_MouseLeave({ $state.Hover = $false; $form.Invalidate() })
$form.Add_Click({
  if ($state.Done) { return }
  $p = Get-Pids
  if ($p.Count) { [void][CallStripAudio.Session]::Run([uint32[]]$p, 3) }
  Show-Restored (T 'unmuted by you' '已手动恢复')
})

$timer = New-Object Windows.Forms.Timer
$timer.Interval = 1000
$timer.Add_Tick({
  $p = Get-Pids
  if ($p.Count -eq 0) { $timer.Stop(); $form.Close(); return }
  if ((Get-Date) -ge $deadline) { [void][CallStripAudio.Session]::Run([uint32[]]$p, 3); Show-Restored (T "$Minutes minutes are up" "$Minutes 分钟到了，已自动恢复"); return }
  $r = ([CallStripAudio.Session]::Run([uint32[]]$p, 0)) -split ','
  # Sessions exist and none is muted = unmuted elsewhere (Volume Mixer, app-mute.ps1). No sessions at all: keep showing
  if ([int]$r[0] -gt 0 -and [int]$r[1] -eq 0) { Show-Restored (T 'unmuted by you' '已手动恢复'); return }
  Update-Countdown; Layout; $form.Invalidate()
})

Update-Countdown
Layout
$timer.Start()
[Windows.Forms.Application]::Run($form)
$mtx.ReleaseMutex()

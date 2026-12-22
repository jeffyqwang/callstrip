# Per-application mute through Windows Core Audio (the same switch as the app's row in the Volume Mixer).
# Shared by the bar, app-mute.ps1 and mute-badge.ps1. The call itself is not touched: your microphone stays as it is.
if (-not ('CallStripAudio.Session' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
namespace CallStripAudio {
  [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCls {}
  [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IMMDeviceEnumerator {
    int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
  }
  [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IMMDeviceCollection {
    int GetCount(out uint count);
    int Item(uint index, out IMMDevice device);
  }
  [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IMMDevice {
    int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
  }
  [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IAudioSessionManager2 {
    int GetAudioSessionControl(IntPtr a, int b, out IntPtr c);
    int GetSimpleAudioVolume(IntPtr a, int b, out IntPtr c);
    int GetSessionEnumerator(out IAudioSessionEnumerator e);
  }
  [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IAudioSessionEnumerator {
    int GetCount(out int count);
    int GetSession(int index, out IAudioSessionControl2 session);
  }
  [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface IAudioSessionControl2 {
    int GetState(out int s);
    int GetDisplayName(out IntPtr n);
    int SetDisplayName(IntPtr n, IntPtr g);
    int GetIconPath(out IntPtr p);
    int SetIconPath(IntPtr p, IntPtr g);
    int GetGroupingParam(out Guid g);
    int SetGroupingParam(IntPtr g, IntPtr c);
    int RegisterAudioSessionNotification(IntPtr n);
    int UnregisterAudioSessionNotification(IntPtr n);
    int GetSessionIdentifier(out IntPtr s);
    int GetSessionInstanceIdentifier(out IntPtr s);
    int GetProcessId(out uint pid);
  }
  [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
  interface ISimpleAudioVolume {
    int SetMasterVolume(float level, ref Guid ctx);
    int GetMasterVolume(out float level);
    int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
    int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
  }
  public static class Session {
    // Every playback session of the given processes, on all active output devices
    static List<ISimpleAudioVolume> Sessions(HashSet<uint> pids) {
      var list = new List<ISimpleAudioVolume>();
      var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCls();
      IMMDeviceCollection col; en.EnumAudioEndpoints(0 /*eRender*/, 1 /*ACTIVE*/, out col);
      uint n; col.GetCount(out n);
      Guid iid = typeof(IAudioSessionManager2).GUID;
      for (uint i = 0; i < n; i++) {
        IMMDevice dev; col.Item(i, out dev);
        object o; if (dev.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out o) != 0) continue;
        IAudioSessionEnumerator se; ((IAudioSessionManager2)o).GetSessionEnumerator(out se);
        int c; se.GetCount(out c);
        for (int k = 0; k < c; k++) {
          IAudioSessionControl2 s; se.GetSession(k, out s);
          uint pid; s.GetProcessId(out pid);
          if (pids.Contains(pid)) list.Add((ISimpleAudioVolume)s);
        }
      }
      return list;
    }
    // mode: 0 read, 1 toggle, 2 mute, 3 unmute. Returns "sessions,muted" after the operation
    public static string Run(uint[] pidArr, int mode) {
      var ss = Sessions(new HashSet<uint>(pidArr));
      if (ss.Count == 0) return "0,0";
      bool anyUnmuted = false;
      foreach (var s in ss) { bool m; s.GetMute(out m); if (!m) anyUnmuted = true; }
      bool? target = null;
      if (mode == 1) target = anyUnmuted; else if (mode == 2) target = true; else if (mode == 3) target = false;
      Guid g = Guid.Empty;
      if (target.HasValue) foreach (var s in ss) s.SetMute(target.Value, ref g);
      int muted = 0;
      foreach (var s in ss) { bool m; s.GetMute(out m); if (m) muted++; }
      return ss.Count + "," + muted;
    }
  }
}
'@
}

# Which processes to mute. Zoom = all of Zoom.exe, or just one meeting: each meeting has its own process, given as CallPid. Meet = your everyday Chrome: the browser process started without --user-data-dir
# plus its children (sound is played by a child, the audio service). Automated Chrome instances with their own
# --user-data-dir are left alone. Windows can only mute whole processes, so muting Meet mutes every tab of that Chrome.
function Get-AppPids([string]$App, [uint32]$CallPid = 0) {
  if ($CallPid) { return @(Get-Process -Id $CallPid -ErrorAction SilentlyContinue | ForEach-Object { [uint32]$_.Id }) }
  if ($App -eq 'Meet') {
    $all = @(Get-CimInstance Win32_Process -Filter "Name='chrome.exe'")
    $br = @($all | Where-Object { $_.CommandLine -notmatch '--type=' -and $_.CommandLine -notmatch '--user-data-dir' } | ForEach-Object { $_.ProcessId })
    return @($all | Where-Object { $br -contains $_.ProcessId -or $br -contains $_.ParentProcessId } | ForEach-Object { [uint32]$_.ProcessId })
  }
  return @(Get-Process -Name Zoom -ErrorAction SilentlyContinue | ForEach-Object { [uint32]$_.Id })
}

# The single entry point for muting, used by both the bar and app-mute.ps1.
# Mode: 0 read, 1 toggle, 2 mute, 3 unmute. Returns $null when the app is not running, otherwise @{ Total; Muted } sessions.
# CallPid limits it to one Zoom meeting, Label is the name shown on the badge.
# Once everything is muted it starts mute-badge.ps1 (countdown and automatic unmute; one per app or meeting).
$AppAudioDir = $PSScriptRoot
function Invoke-AppMute([string]$App, [int]$Mode, [uint32]$CallPid = 0, [string]$Label = $App) {
  $pids = @(Get-AppPids $App $CallPid)
  if ($pids.Count -eq 0) { return $null }
  $r = [CallStripAudio.Session]::Run([uint32[]]$pids, $Mode) -split ','
  $total = [int]$r[0]; $muted = [int]$r[1]
  if ($Mode -ne 0 -and $total -gt 0 -and $muted -eq $total) {
    $badge = Join-Path $AppAudioDir 'mute-badge.ps1'
    Start-Process powershell -WindowStyle Hidden -ArgumentList "-NoProfile -ExecutionPolicy Bypass -STA -File `"$badge`" -App $App -CallPid $CallPid -Label `"$Label`""
  }
  return @{ Total = $total; Muted = $muted }
}

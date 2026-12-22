// CallStrip, C# part. Loaded by callstrip.ps1 through Add-Type.
// Windows PowerShell 5.1 ships a C# 5 compiler, so no $"" strings, no ?. and no => members in this file.
//
//   ZoomProbe  Zoom microphone / camera through MSAA (IAccessible). Inside the Zoom meeting process, the button whose
//              name contains "Alt+A" is the microphone and the one with "Alt+V" is the camera. The label says what a
//              click WOULD do: "Unmute" = muted now, "Mute" = live now, "Start video" = camera off, "Stop video" = on.
//              When Zoom is shrunk to its floating window the buttons live there, otherwise in the toolbar child window.
//              Zoom runs one process per meeting, so every meeting gets its own ZoomCall.
//   MeetProbe  Google Meet microphone / camera through UI Automation on Chrome's accessibility tree. Sources, in order:
//              1. Meet's picture-in-picture window (Chrome opens it when the Meet tab goes to the background)
//              2. a Chrome window whose selected tab is Meet
//              Every meeting (told apart by the name in the title) gets its own MeetCall.
//              Meet in a background tab with picture-in-picture closed cannot be read (the bar shows a question mark).
//              Being in a call is still detected from the tab name ("Meet - xxx - Microphone recording").
//   Probe      Background STA thread that polls both every 0.7 s. The UI thread only reads snapshots, so a hung
//              cross-process call never freezes the bar.
//   Bar        The bar itself, one section per call: never takes focus, always on top, not in the taskbar, invisible to screen sharing.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;
using Accessibility;

namespace CallStrip {

  public enum Mic { Unknown = 0, On = 1, Off = 2 }

  // Interface language: English unless Zh is set (callstrip.ps1 sets it from the Windows display language)
  public static class Lang {
    public static bool Zh;
    public static string T(string en, string zh) { return Zh ? zh : en; }
    public static string UiFont { get { return Zh ? "Microsoft YaHei UI" : "Segoe UI"; } }
  }

  public class AppState {
    public string App = "zoom";   // "zoom" or "meet"
    public string Key = "zoom";   // identifies the call while it lasts, e.g. "zoom-1234"
    public string Name = "Zoom";  // shown in the bar: "Zoom", or "Zoom 1", "Zoom 2" while several are open
    public string Info = "";      // helps to tell calls apart, shown when hovering the name
    public int Num;               // the number in Name; a call keeps it until it ends
    public uint Pid;              // Zoom only: the meeting process
    public int Spk;               // sound on this PC: 0 = no audio output yet, 1 = playing, 2 = muted here
    public bool Present;          // in a call
    public Mic Mic;
    public string Note = "";      // why the microphone cannot be read, or why the last click failed (shown in the tooltip)
    public bool Err;              // the last microphone click failed: outline the button in red for a few seconds
    public Mic Cam;               // camera, using the same On / Off / Unknown enum
    public string CamNote = "";
    public bool CamErr;
    public AppState Copy() { return (AppState)MemberwiseClone(); }
  }

  public static class Log {
    public static string Path;
    static readonly object L = new object();
    // Every UI callback goes through here: log the error, never let it reach WinForms (that pops up the .NET
    // "unhandled exception" dialog, and an exception while painting also leaves the window blank)
    public static void Guard(string where, Action a) {
      try { a(); } catch (Exception e) { Write("ERROR in " + where + ": " + e); }
    }
    public static void Write(string m) {
      if (Path == null) return;
      lock (L) {
        try {
          var fi = new FileInfo(Path);
          if (fi.Exists && fi.Length > 512 * 1024) { File.Delete(Path + ".1"); File.Move(Path, Path + ".1"); }
          File.AppendAllText(Path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + m + "\r\n", Encoding.UTF8);
        } catch { }
      }
    }
  }

  public static class Win {
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool ScreenToClient(IntPtr h, ref Point p);
    [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr h, ref Point p);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
    public static Size ClientSize(IntPtr h) { RECT r; GetClientRect(h, out r); return new Size(r.R - r.L, r.B - r.T); }
    static IntPtr XY(int x, int y) { return new IntPtr((y << 16) | (x & 0xFFFF)); }
    // Post a left click to a window (client coordinates): the real mouse does not move and focus does not change
    public static void PostClick(IntPtr h, Point p) {
      PostMessage(h, 0x0200, IntPtr.Zero, XY(p.X, p.Y)); Thread.Sleep(80);              // WM_MOUSEMOVE
      PostMessage(h, 0x0201, new IntPtr(1), XY(p.X, p.Y)); Thread.Sleep(80);             // WM_LBUTTONDOWN + MK_LBUTTON
      PostMessage(h, 0x0202, IntPtr.Zero, XY(p.X, p.Y));                                 // WM_LBUTTONUP
    }
    // Post Alt+letter straight to a window. This bypasses system-wide hotkeys, which other programs often own (Alt+A
    // is a popular screenshot hotkey). vk / scan: A = 0x41 / 0x1E, V = 0x56 / 0x2F
    public static void PostAltKey(IntPtr h, int vk, int scan) {
      PostMessage(h, 0x0104, new IntPtr(0x12), new IntPtr(0x20380001)); Thread.Sleep(40);                               // WM_SYSKEYDOWN Alt
      PostMessage(h, 0x0104, new IntPtr(vk), new IntPtr(0x20000001 | (scan << 16))); Thread.Sleep(40);                 // WM_SYSKEYDOWN letter
      PostMessage(h, 0x0105, new IntPtr(vk), new IntPtr(unchecked((int)0xE0000001) | (scan << 16))); Thread.Sleep(40); // WM_SYSKEYUP letter
      PostMessage(h, 0x0101, new IntPtr(0x12), new IntPtr(unchecked((int)0xC0380001)));                                // WM_KEYUP Alt
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint p);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int L, T, R, B; }
    [DllImport("oleacc.dll")] public static extern int AccessibleObjectFromWindow(IntPtr h, uint id, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out object o);
    [DllImport("oleacc.dll")] public static extern int AccessibleChildren(IAccessible p, int start, int count, [Out] object[] kids, out int got);

    public class W { public IntPtr H; public uint Pid; public string Cls = "", Title = ""; public bool Visible; public Rectangle Rect; }

    public static HashSet<uint> Pids(string procName) {
      var s = new HashSet<uint>();
      foreach (var p in Process.GetProcessesByName(procName)) { s.Add((uint)p.Id); p.Dispose(); }
      return s;
    }

    public static List<W> TopWindows(HashSet<uint> pids) {
      var list = new List<W>();
      EnumProc f = delegate (IntPtr h, IntPtr l) {
        uint pid; GetWindowThreadProcessId(h, out pid);
        if (!pids.Contains(pid)) return true;
        var w = new W(); w.H = h; w.Pid = pid; w.Visible = IsWindowVisible(h);
        var sb = new StringBuilder(256); GetClassName(h, sb, 256); w.Cls = sb.ToString().Trim();
        sb = new StringBuilder(512); GetWindowText(h, sb, 512); w.Title = sb.ToString();
        RECT r; GetWindowRect(h, out r); w.Rect = Rectangle.FromLTRB(r.L, r.T, r.R, r.B);
        list.Add(w); return true;
      };
      EnumWindows(f, IntPtr.Zero);
      GC.KeepAlive(f);
      return list;
    }

    public static List<IntPtr> Children(IntPtr parent, string cls) {
      var list = new List<IntPtr>();
      EnumProc f = delegate (IntPtr h, IntPtr l) {
        var sb = new StringBuilder(256); GetClassName(h, sb, 256);
        if (sb.ToString().Trim() == cls) list.Add(h);
        return true;
      };
      EnumChildWindows(parent, f, IntPtr.Zero);
      GC.KeepAlive(f);
      return list;
    }
  }

  // ---------------- Zoom: MSAA ----------------
  public class ZoomProbe {
    public static string ProcessName = "Zoom";    // tests point this at a stand-in
    readonly SortedDictionary<uint, ZoomCall> calls = new SortedDictionary<uint, ZoomCall>();

    // One state per running meeting
    public List<AppState> Poll() {
      var live = new HashSet<uint>();
      var pids = Win.Pids(ProcessName);
      if (pids.Count > 0) foreach (var w in Win.TopWindows(pids)) if (w.Cls == "ConfMultiTabContentWndClass") live.Add(w.Pid);
      foreach (var gone in new List<uint>(calls.Keys)) if (!live.Contains(gone)) calls.Remove(gone);
      foreach (var pid in live) if (!calls.ContainsKey(pid)) calls[pid] = new ZoomCall(pid);
      var list = new List<AppState>();
      foreach (var c in calls.Values) { var st = c.Poll(); if (st.Present) list.Add(st); }
      return list;
    }
    public string Toggle(string key, bool camera) {
      foreach (var c in calls.Values) if (c.Key == key) return c.Toggle(camera);
      return Lang.T("This call has ended", "这个会已经结束了");
    }
  }

  // One Zoom meeting = one Zoom process
  public class ZoomCall {
    public readonly uint Pid; public readonly string Key;
    readonly HashSet<uint> self = new HashSet<uint>(); readonly string info = "";
    // One toggle button in the meeting: microphone (Alt+A) or camera (Alt+V)
    class Btn {
      public string What, Label; public Regex Name, OffRx, OnRx; public int Vk, Scan;
      public IAccessible acc; public object child; public IntPtr hwnd; public bool hiddenOk;
      public DateTime nextSearch = DateTime.MinValue; public int failStreak; public string lastOdd = "";
      public void Drop() { acc = null; child = null; hwnd = IntPtr.Zero; hiddenOk = false; }
      public void Reset() { Drop(); nextSearch = DateTime.MinValue; failStreak = 0; }
      public string Read() {
        if (acc == null) return null;
        if (!Win.IsWindow(hwnd) || (!hiddenOk && !Win.IsWindowVisible(hwnd))) { Drop(); return null; }
        try { string n = acc.get_accName(child); if (n != null && Name.IsMatch(n)) return n; } catch { }
        Drop(); return null;
      }
      public Mic StateOf(string n) {
        if (n == null) return Mic.Unknown;
        return OffRx.IsMatch(n) ? Mic.Off : (OnRx.IsMatch(n) ? Mic.On : Mic.Unknown);
      }
    }
    const RegexOptions I = RegexOptions.IgnoreCase;
    readonly Btn mic = new Btn(), cam = new Btn();
    List<Win.W> floats = new List<Win.W>(), meetings = new List<Win.W>(), others = new List<Win.W>();
    string winSig = ""; int budget;

    public ZoomCall(uint pid) {
      Pid = pid; Key = "zoom-" + pid; self.Add(pid);
      try { using (var p = Process.GetProcessById((int)pid)) info = Lang.T("Joined at ", "入会时间 ") + p.StartTime.ToString("HH:mm"); } catch { }
      // OffRx = the label shown while it is off ("Unmute"), OnRx = the label shown while it is on ("Mute")
      mic.What = "mic"; mic.Label = Lang.T("microphone", "麦克风"); mic.Vk = 0x41; mic.Scan = 0x1E;
      mic.Name  = new Regex(@"Alt\s*\+\s*A(?![A-Za-z])", I);
      mic.OffRx = new Regex(@"^\s*(解除静音|取消静音|解除靜音|取消靜音|unmute|ミュート解除|ミュートを解除)", I);
      mic.OnRx  = new Regex(@"^\s*(静音|靜音|mute|ミュート)", I);
      cam.What = "camera"; cam.Label = Lang.T("camera", "摄像头"); cam.Vk = 0x56; cam.Scan = 0x2F;
      cam.Name  = new Regex(@"Alt\s*\+\s*V(?![A-Za-z])", I);
      cam.OffRx = new Regex(@"^\s*(开启视频|开始视频|启动视频|打开视频|開啟視訊|開始視訊|啟動視訊|start video|ビデオの開始|ビデオを開始)", I);
      cam.OnRx  = new Regex(@"^\s*(停止视频|关闭视频|停止視訊|關閉視訊|stop video|ビデオの停止|ビデオを停止)", I);
    }

    public AppState Poll() {
      var st = new AppState(); st.Key = Key; st.Pid = Pid; st.Info = info;
      var wins = Win.TopWindows(self);
      bool inMeeting = false;
      foreach (var w in wins) if (w.Cls == "ConfMultiTabContentWndClass") { inMeeting = true; break; }
      if (!inMeeting) { mic.Reset(); cam.Reset(); return st; }
      st.Present = true;
      floats = new List<Win.W>(); meetings = new List<Win.W>(); others = new List<Win.W>();
      foreach (var w in wins) {
        if (w.Cls == "ConfMultiTabContentWndClass") { if (w.Visible) meetings.Insert(0, w); else meetings.Add(w); }
        else if (w.Visible && w.Rect.Width > 0 && w.Rect.Height > 0) { if (w.Cls == "ZPFloatVideoWndClass") floats.Add(w); else others.Add(w); }
      }
      var sig = new StringBuilder();
      foreach (var w in floats) sig.Append(w.H.ToInt64()).Append(',');
      foreach (var w in meetings) sig.Append(w.H.ToInt64()).Append(w.Visible ? "v," : "h,");
      if (sig.ToString() != winSig) { winSig = sig.ToString(); mic.Reset(); cam.Reset(); }   // floating window <-> full window: search again right away

      string mn = Find(mic);
      if (mn == null) st.Note = Lang.T("Can't find Zoom's microphone button (computer audio may not be joined yet)", "读不到 Zoom 的麦克风按钮（可能还没加入电脑音频）");
      else { st.Mic = mic.StateOf(mn); if (st.Mic == Mic.Unknown) st.Note = Odd(mic, mn); }
      string cn = Find(cam);
      if (cn == null) st.CamNote = Lang.T("Can't find Zoom's video button", "读不到 Zoom 的视频按钮");
      else { st.Cam = cam.StateOf(cn); if (st.Cam == Mic.Unknown) st.CamNote = Odd(cam, cn); }
      return st;
    }
    static string Odd(Btn b, string name) {
      if (name != b.lastOdd) { b.lastOdd = name; Log.Write("Zoom " + b.What + " button has an unknown label: " + name); }
      return Lang.T("Unknown Zoom button label: ", "没认出 Zoom 按钮的文字：") + name;
    }
    string Find(Btn b) {
      string name = b.Read();
      if (name == null && DateTime.Now >= b.nextSearch) {
        Search(b); name = b.Read();
        if (name == null) { b.failStreak++; b.nextSearch = DateTime.Now.AddSeconds(Math.Min(30, 3 << Math.Min(b.failStreak - 1, 4))); }
        else b.failStreak = 0;
      }
      return name;
    }

    // Search order:
    //   1. the floating window (ZPFloatVideoWndClass, when visible): the buttons are its children
    //   2. the toolbar child window (ZPControlPanelClass) of the full meeting window, entered through OBJID_WINDOW.
    //      Readable even while the toolbar is auto-hidden, but NOT reachable from the top of the meeting window
    //   3. any other visible window
    void Search(Btn b) {
      b.Drop();
      budget = 4000;
      foreach (var w in floats) if (TryWindow(b, w.H, 0xFFFFFFFC, false)) return;
      foreach (var m in meetings)
        foreach (var tb in Win.Children(m.H, "ZPControlPanelClass")) if (TryWindow(b, tb, 0, true)) return;
      foreach (var w in others) { if (budget <= 0) return; if (TryWindow(b, w.H, 0xFFFFFFFC, false)) return; }
    }

    bool TryWindow(Btn b, IntPtr h, uint objId, bool allowHidden) {
      var g = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
      object o = null;
      try { if (Win.AccessibleObjectFromWindow(h, objId, ref g, out o) != 0 || o == null) return false; } catch { return false; }
      var a = o as IAccessible; if (a == null) return false;
      if (!Walk(b, a, 0)) return false;
      b.hwnd = h; b.hiddenOk = allowHidden; return true;
    }

    bool Walk(Btn b, IAccessible a, int depth) {
      if (depth > 40 || budget-- <= 0) return false;
      int n = 0; try { n = a.accChildCount; } catch { return false; }
      if (n <= 0) return false;
      var kids = new object[n]; int got = 0;
      try { Win.AccessibleChildren(a, 0, n, kids, out got); } catch { return false; }
      for (int i = 0; i < got; i++) {
        var k = kids[i]; if (k == null) continue;
        var ka = k as IAccessible;
        string nm = null;
        try { nm = ka != null ? ka.get_accName(0) : a.get_accName(k); } catch { }
        if (nm != null && b.Name.IsMatch(nm)) { if (ka != null) { b.acc = ka; b.child = 0; } else { b.acc = a; b.child = k; } return true; }
        if (ka != null && Walk(b, ka, depth + 1)) return true;
      }
      return false;
    }

    // Wait until the state really changed (compare states, not labels: the two kinds of window word them differently)
    bool Changed(Btn b, Mic before, int ms) {
      for (int t = 0; t < ms; t += 200) {
        Thread.Sleep(200);
        string now = b.Read();
        if (now == null) { winSig = ""; Poll(); now = b.Read(); }
        Mic m = b.StateOf(now);
        if (m != Mic.Unknown && m != before) return true;
      }
      return false;
    }

    // Find the button in a window's MSAA tree and return the centre of its body on screen, staying clear of the small
    // "audio settings" / "video settings" arrow on its right
    static bool ButtonPoint(IntPtr h, uint objId, Regex name, out Point center) {
      center = Point.Empty;
      var g = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71"); object o = null;
      try { if (Win.AccessibleObjectFromWindow(h, objId, ref g, out o) != 0 || o == null) return false; } catch { return false; }
      IAccessible owner; object id;
      if (!FindBtn(o as IAccessible, name, 0, out owner, out id)) return false;
      var rects = new List<Rectangle>();
      CollectRects(owner, id, 0, rects);
      if (rects.Count == 0) return false;
      Rectangle btn = rects[0], body = Rectangle.Empty;
      for (int i = 1; i < rects.Count; i++) { var r = rects[i]; if (r.X == btn.X && r.Width > 0 && r.Width < btn.Width && r.Width > body.Width) body = r; }
      var use = body.Width > 0 ? body : new Rectangle(btn.X, btn.Y, Math.Max(1, (int)(btn.Width * 0.6)), btn.Height);
      if (use.Width <= 0 || use.Height <= 0) return false;
      center = new Point(use.X + use.Width / 2, use.Y + use.Height / 2);
      return true;
    }
    // Find the button by name: a full object gives (itself, 0), a simple child gives (its parent, child id)
    static bool FindBtn(IAccessible a, Regex name, int depth, out IAccessible owner, out object id) {
      owner = null; id = null;
      if (a == null || depth > 40) return false;
      int n = 0; try { n = a.accChildCount; } catch { }
      if (n <= 0) return false;
      var kids = new object[n]; int got = 0;
      try { Win.AccessibleChildren(a, 0, n, kids, out got); } catch { return false; }
      for (int i = 0; i < got; i++) {
        var k = kids[i]; if (k == null) continue;
        var ka = k as IAccessible;
        string nm = null; try { nm = ka != null ? ka.get_accName(0) : a.get_accName(k); } catch { }
        if (nm != null && name.IsMatch(nm)) { if (ka != null) { owner = ka; id = 0; } else { owner = a; id = k; } return true; }
        if (ka != null && FindBtn(ka, name, depth + 1, out owner, out id)) return true;
      }
      return false;
    }
    // The button's own rectangle first, then those of its descendants (body and settings arrow)
    static void CollectRects(IAccessible owner, object id, int depth, List<Rectangle> rects) {
      int x = 0, y = 0, w = 0, h = 0;
      try { owner.accLocation(out x, out y, out w, out h, id); rects.Add(new Rectangle(x, y, w, h)); } catch { }
      if (depth > 6 || !(id is int) || (int)id != 0) return;   // simple children have no children
      int n = 0; try { n = owner.accChildCount; } catch { }
      if (n <= 0) return;
      var kids = new object[n]; int got = 0;
      try { Win.AccessibleChildren(owner, 0, n, kids, out got); } catch { return; }
      for (int i = 0; i < got; i++) {
        var k = kids[i]; if (k == null) continue;
        var ka = k as IAccessible;
        if (ka != null) CollectRects(ka, 0, depth + 1, rects); else CollectRects(owner, k, depth + 1, rects);
      }
    }

    // camera = false toggles the microphone, true the camera. Returns null on success, otherwise the reason.
    // Zoom's MSAA default action works on some days and returns E_NOTIMPL on others, so several ways are tried in turn.
    // None of them moves the mouse or takes focus, and each only counts once the button state has really changed.
    public string Toggle(bool camera) {
      var b = camera ? cam : mic;
      if (b.Read() == null) { winSig = ""; Poll(); }
      Mic before = b.StateOf(b.Read());
      if (before == Mic.Unknown) return Lang.T("Can't find Zoom's " + b.Label + " button", "找不到 Zoom 的" + b.Label + "按钮");
      string what = "Zoom " + b.What + " toggled via ";
      var tried = new List<string>();

      try { b.acc.accDoDefaultAction(b.child); tried.Add("default action"); if (Changed(b, before, 1200)) { Log.Write(what + "default action"); return null; } }
      catch (NotImplementedException) { } catch (Exception e) { tried.Add("default action (" + e.Message + ")"); }

      var wins = Win.TopWindows(self);
      // 1. toolbar child window of the full meeting window (its layout exists even while the window or toolbar is hidden)
      foreach (var w in wins) {
        if (w.Cls != "ConfMultiTabContentWndClass") continue;
        foreach (var tb in Win.Children(w.H, "ZPControlPanelClass")) {
          Point p; if (!ButtonPoint(tb, 0, b.Name, out p)) continue;
          Win.ScreenToClient(tb, ref p);
          var cs = Win.ClientSize(tb); if (p.X < 0 || p.Y < 0 || p.X >= cs.Width || p.Y >= cs.Height) continue;
          Win.PostClick(tb, p); tried.Add("toolbar click");
          if (Changed(b, before, 2000)) { Log.Write(what + "toolbar click at " + p); return null; }
        }
      }
      // 2. floating window: post a hover first so the buttons appear, then click
      foreach (var w in wins) {
        if (w.Cls != "ZPFloatVideoWndClass" || !w.Visible || w.Rect.Width <= 0) continue;
        var cs = Win.ClientSize(w.H);
        Win.PostMessage(w.H, 0x0200, IntPtr.Zero, new IntPtr(((cs.Height / 2) << 16) | (cs.Width / 2))); Thread.Sleep(400);
        Point p; if (!ButtonPoint(w.H, 0xFFFFFFFC, b.Name, out p)) continue;
        Win.ScreenToClient(w.H, ref p);
        if (p.X < 0 || p.Y < 0 || p.X >= cs.Width || p.Y >= cs.Height) continue;
        Win.PostClick(w.H, p); tried.Add("floating window click");
        if (Changed(b, before, 2000)) { Log.Write(what + "floating window click at " + p); return null; }
      }
      // 3. post Alt+A / Alt+V straight to the meeting or floating window
      string key = camera ? "Alt+V" : "Alt+A";
      foreach (var w in wins) {
        if (w.Cls != "ConfMultiTabContentWndClass" && !(w.Cls == "ZPFloatVideoWndClass" && w.Visible && w.Rect.Width > 0)) continue;
        Win.PostAltKey(w.H, b.Vk, b.Scan); tried.Add(key + "(" + w.Cls + ")");
        if (Changed(b, before, 2000)) { Log.Write(what + key + " posted to " + w.Cls); return null; }
      }
      return Lang.T("Zoom did not respond (tried: ", "Zoom 没反应（试了：") + string.Join(", ", tried.ToArray()) + Lang.T(")", "）");
    }
  }

  // ---------------- Google Meet: UI Automation (Chrome) ----------------
  public class MeetProbe {
    public static string ProcessName = "chrome";  // tests point this at a stand-in
    const RegexOptions I = RegexOptions.IgnoreCase;
    static readonly Regex TitleRx   = new Regex(@"^Meet\s*[-–—]\s*\S", I);
    static readonly Regex OnRx      = new Regex(@"^\s*(关闭麦克风|關閉麥克風|turn off microphone|マイクをオフ)", I);
    static readonly Regex OffRx     = new Regex(@"^\s*(开启麦克风|打开麦克风|開啟麥克風|turn on microphone|マイクをオン)", I);
    static readonly Regex CamOnRx   = new Regex(@"^\s*(关闭摄像头|關閉攝影機|關閉相機|turn off camera|カメラをオフ)", I);
    static readonly Regex CamOffRx  = new Regex(@"^\s*(开启摄像头|打开摄像头|開啟攝影機|開啟相機|turn on camera|カメラをオン)", I);
    static readonly Regex LeaveRx   = new Regex(@"^\s*(退出通话|離開通話|leave call|通話から退出)", I);
    static readonly Regex CaptureRx = new Regex(@"麦克风|麥克風|摄像头|攝影機|microphone|camera|マイク|カメラ", I);
    static readonly PropertyCondition ButtonCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button);
    static readonly PropertyCondition TabCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem);
    static readonly Regex CodeRx = new Regex(@"\b[a-z]{3}-[a-z]{4}-[a-z]{3}\b");

    class Source { public IntPtr H; public bool Pip; }
    Dictionary<string, Source> sources = new Dictionary<string, Source>();    // call name -> window its buttons can be read from
    HashSet<string> liveTabs = new HashSet<string>();                         // call names whose tab is using the microphone / camera
    readonly List<Win.W> frames = new List<Win.W>();
    readonly List<MeetCall> calls = new List<MeetCall>();
    DateTime nextTabScan = DateTime.MinValue;

    // "Meet - abc-defg-hij - Google Chrome" and "Meet - abc-defg-hij - Microphone recording" both give "abc-defg-hij"
    static string CallName(string title) {
      var code = CodeRx.Match(title); if (code.Success) return code.Value;
      string rest = title.Substring(TitleRx.Match(title).Length - 1);
      int cut = rest.IndexOf(" - ", StringComparison.Ordinal);
      return (cut > 0 ? rest.Substring(0, cut) : rest).Trim();
    }

    void FindSources() {
      var found = new Dictionary<string, Source>(); frames.Clear();
      var pids = Win.Pids(ProcessName);
      if (pids.Count > 0) foreach (var w in Win.TopWindows(pids)) {
        if (!w.Visible || w.Cls != "Chrome_WidgetWin_1" || w.Rect.Width <= 0 || w.Title.Length == 0) continue;
        bool frame = w.Title.IndexOf("Google Chrome", StringComparison.OrdinalIgnoreCase) >= 0;
        if (frame) frames.Add(w);
        if (!TitleRx.IsMatch(w.Title)) continue;
        string name = CallName(w.Title); Source have;
        if (found.TryGetValue(name, out have) && (have.Pip || frame)) continue;   // picture-in-picture wins over the tab
        var src = new Source(); src.H = w.H; src.Pip = !frame; found[name] = src;
      }
      sources = found;
    }

    // One state per meeting
    public List<AppState> Poll() {
      FindSources();
      if (frames.Count == 0) liveTabs.Clear();
      else if (DateTime.Now >= nextTabScan) { liveTabs = ScanTabs(); nextTabScan = DateTime.Now.AddSeconds(2.5); }
      calls.RemoveAll(delegate (MeetCall c) { return !sources.ContainsKey(c.Name) && !liveTabs.Contains(c.Name); });
      var names = new List<string>(sources.Keys); foreach (var n in liveTabs) if (!names.Contains(n)) names.Add(n);
      foreach (var n in names) if (!calls.Exists(delegate (MeetCall c) { return c.Name == n; })) calls.Add(new MeetCall(n));
      var list = new List<AppState>();
      foreach (var c in calls) { var st = PollCall(c); if (st.Present) list.Add(st); }
      return list;
    }
    AppState PollCall(MeetCall c) {
      Source src; bool has = sources.TryGetValue(c.Name, out src);
      return c.Poll(has ? src.H : IntPtr.Zero, (has && src.Pip) || liveTabs.Contains(c.Name));
    }

    // Names of the calls whose tab is using the microphone / camera ("Meet - xxx - Microphone recording"), in any Chrome window
    HashSet<string> ScanTabs() {
      var names = new HashSet<string>();
      foreach (var w in frames) {
        try {
          foreach (AutomationElement t in AutomationElement.FromHandle(w.H).FindAll(TreeScope.Descendants, TabCond)) {
            string n; try { n = t.Current.Name; } catch { continue; }
            if (n != null && n.Length > 6 && TitleRx.IsMatch(n) && CaptureRx.IsMatch(n.Substring(6))) names.Add(CallName(n));
          }
        } catch { }
      }
      return names;
    }

    public string Toggle(string key, bool camera) {
      foreach (var c in calls) if (c.Key == key) { var call = c; return call.Toggle(camera, delegate { FindSources(); PollCall(call); }); }
      return Lang.T("This call has ended", "这个会已经结束了");
    }

    // One Google Meet meeting
    class MeetCall {
      static int nextId;
      public readonly string Name, Key;
      AutomationElement mic, cam; IntPtr srcHwnd; bool leaveSeen;
      DateTime nextSearch = DateTime.MinValue, nextCamSearch = DateTime.MinValue;
      public MeetCall(string name) { Name = name; Key = "meet-" + (++nextId); }

      void Drop() { mic = null; cam = null; srcHwnd = IntPtr.Zero; leaveSeen = false; }

      string Read(bool camera) {
        var el = camera ? cam : mic;
        if (el == null) return null;
        if (!Win.IsWindow(srcHwnd) || !Win.IsWindowVisible(srcHwnd)) { Drop(); return null; }
        Regex on = camera ? CamOnRx : OnRx, off = camera ? CamOffRx : OffRx;
        try { string n = el.Current.Name; if (n != null && (on.IsMatch(n) || off.IsMatch(n))) return n; } catch { }
        if (camera) cam = null; else mic = null;
        return null;
      }

      // src: window to read from, or zero. inCall: known to be in a call (picture-in-picture or a tab that is recording)
      public AppState Poll(IntPtr src, bool inCall) {
        var st = new AppState(); st.App = "meet"; st.Key = Key; st.Info = Name;
        if ((mic != null || cam != null) && srcHwnd != src) Drop();   // the source changed (picture-in-picture opened / closed, tab switched): do not keep reading a stale button
        string name = Read(false), cn = Read(true);
        // Retry every 2 s while the microphone is missing, every 10 s if only the camera is (walking the whole tree is not cheap)
        bool again = src != IntPtr.Zero && ((name == null && DateTime.Now >= nextSearch) || (name != null && cn == null && DateTime.Now >= nextCamSearch));
        if (again) {
          Search(src); name = Read(false); cn = Read(true);
          if (name == null) nextSearch = DateTime.Now.AddSeconds(2);
          if (cn == null) nextCamSearch = DateTime.Now.AddSeconds(10);
        }
        st.Present = inCall || (name != null && leaveSeen);
        if (!st.Present) return st;
        string why = src == IntPtr.Zero ? Lang.T("Meet is in a background tab without picture-in-picture. Switch to its tab, or move it to its own window, to read it.", "Meet 标签页在后台、画中画也没开，读不到（切到那个标签页，或把它拖成单独的窗口就能读）") : null;
        if (name == null) st.Note = why ?? Lang.T("Can't find Meet's microphone button", "读不到 Meet 的麦克风按钮");
        else st.Mic = OffRx.IsMatch(name) ? Mic.Off : Mic.On;
        if (cn == null) st.CamNote = why ?? Lang.T("Can't find Meet's camera button", "读不到 Meet 的摄像头按钮");
        else st.Cam = CamOffRx.IsMatch(cn) ? Mic.Off : Mic.On;
        return st;
      }

      void Search(IntPtr h) {
        Drop();
        AutomationElementCollection btns;
        try { btns = AutomationElement.FromHandle(h).FindAll(TreeScope.Descendants, ButtonCond); } catch { return; }
        AutomationElement m = null, c = null; bool leave = false;
        foreach (AutomationElement b in btns) {
          string n; try { n = b.Current.Name; } catch { continue; }
          if (string.IsNullOrEmpty(n)) continue;
          if (m == null && (OnRx.IsMatch(n) || OffRx.IsMatch(n))) m = b;
          else if (c == null && (CamOnRx.IsMatch(n) || CamOffRx.IsMatch(n))) c = b;
          else if (LeaveRx.IsMatch(n)) leave = true;
        }
        if (m != null || c != null) { mic = m; cam = c; srcHwnd = h; leaveSeen = leave; }
      }

      // camera = false toggles the microphone, true the camera
      public string Toggle(bool camera, Action refresh) {
        string what = camera ? Lang.T("camera", "摄像头") : Lang.T("microphone", "麦克风");
        if (Read(camera) == null) { nextSearch = DateTime.MinValue; nextCamSearch = DateTime.MinValue; refresh(); }
        string before = Read(camera);
        if (before == null) return Lang.T("Can't find Meet's " + what + " button (not readable in a background tab without picture-in-picture)", "读不到 Meet 的" + what + "按钮（Meet 标签页在后台、画中画又关着时读不到）");
        try {
          object p;
          if (!(camera ? cam : mic).TryGetCurrentPattern(InvokePattern.Pattern, out p)) return Lang.T("Meet's " + what + " button can't be clicked", "Meet 的" + what + "按钮不支持点击");
          ((InvokePattern)p).Invoke();
        } catch (Exception e) { return Lang.T("Click failed: ", "点击失败: ") + e.Message; }
        for (int i = 0; i < 8; i++) {
          Thread.Sleep(250);
          string now = Read(camera);
          if (now == null) { nextSearch = DateTime.MinValue; nextCamSearch = DateTime.MinValue; refresh(); now = Read(camera); }
          if (now != null && now != before) return null;
        }
        return Lang.T("Meet did not respond (the button did not change)", "Meet 没反应（按钮文字没变）");
      }
    }
  }

  // ---------------- Background polling thread ----------------
  public class Probe {
    public readonly ZoomProbe ZoomP = new ZoomProbe();
    public readonly MeetProbe MeetP = new MeetProbe();
    public int IntervalMs = 700;
    public int Polls;   // self-check: the UI thread watches this grow; if it stops, the polling thread is stuck
    readonly object L = new object();
    List<AppState> zoom = new List<AppState>(), meet = new List<AppState>();
    readonly Dictionary<string, string> errs = new Dictionary<string, string>();          // "zoom-1234:mic" -> why the last click failed
    readonly Dictionary<string, DateTime> errUntil = new Dictionary<string, DateTime>();
    readonly ConcurrentQueue<string> cmds = new ConcurrentQueue<string>();
    readonly AutoResetEvent wake = new AutoResetEvent(false);

    // Snapshot of every running call: Zoom first, then Meet, each by number
    public AppState[] Calls {
      get { lock (L) { var all = new List<AppState>(); foreach (var c in zoom) all.Add(WithErr(c)); foreach (var c in meet) all.Add(WithErr(c)); return all.ToArray(); } }
    }
    AppState WithErr(AppState src) {
      var s = src.Copy(); DateTime t;
      if (errUntil.TryGetValue(s.Key + ":mic", out t) && DateTime.Now < t) { s.Note = errs[s.Key + ":mic"]; s.Err = true; }
      if (errUntil.TryGetValue(s.Key + ":cam", out t) && DateTime.Now < t) { s.CamNote = errs[s.Key + ":cam"]; s.CamErr = true; }
      return s;
    }

    // A new call takes the lowest free number and keeps it until it ends. Numbers only show while an app has several calls
    readonly Dictionary<string, int> nums = new Dictionary<string, int>();
    public List<AppState> Label(List<AppState> calls, string app, string title) {
      foreach (var k in new List<string>(nums.Keys)) if (k.StartsWith(app + "-") && !calls.Exists(delegate (AppState c) { return c.Key == k; })) nums.Remove(k);
      foreach (var c in calls) {
        int n;
        if (!nums.TryGetValue(c.Key, out n)) {
          n = 1; while (calls.Exists(delegate (AppState o) { int used; return nums.TryGetValue(o.Key, out used) && used == n; })) n++;
          nums[c.Key] = n;
        }
        c.Num = n; c.Name = calls.Count > 1 ? title + " " + n : title;
      }
      calls.Sort(delegate (AppState a, AppState b) { return a.Num.CompareTo(b.Num); });
      return calls;
    }

    public void Start() {
      var t = new Thread(Loop); t.IsBackground = true; t.Name = "CallStripProbe";
      t.SetApartmentState(ApartmentState.STA); t.Start();
    }
    // id: call key + ":mic" or ":cam"
    public void Request(string id) { cmds.Enqueue(id); wake.Set(); }

    void Loop() {
      int ez = 0, em = 0;
      while (true) {
        string c;
        while (cmds.TryDequeue(out c)) {
          var parts = c.Split(':'); bool camera = parts[1] == "cam";
          string err;
          try { err = parts[0].StartsWith("zoom") ? ZoomP.Toggle(parts[0], camera) : MeetP.Toggle(parts[0], camera); } catch (Exception e) { err = e.Message; }
          Log.Write(parts[0] + (camera ? " camera" : " mic") + (err == null ? " click: ok" : " click: FAILED: " + err));
          if (err != null) lock (L) { errs[c] = err; errUntil[c] = DateTime.Now.AddSeconds(6); }
        }
        List<AppState> z = null, m = null;
        try { z = Label(ZoomP.Poll(), "zoom", "Zoom"); ez = 0; } catch (Exception e) { if (ez++ % 100 == 0) Log.Write("ERROR while polling Zoom: " + e.Message); }
        try { m = Label(MeetP.Poll(), "meet", "Meet"); em = 0; } catch (Exception e) { if (em++ % 100 == 0) Log.Write("ERROR while polling Meet: " + e.Message); }
        lock (L) { if (z != null) zoom = z; if (m != null) meet = m; }
        Interlocked.Increment(ref Polls);
        wake.WaitOne(IntervalMs);
      }
    }
  }

  // ---------------- Tooltip (hand-drawn: the WinForms ToolTip never shows on a window that is never activated) ----------------
  class Tip : Form {
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint aff);
    readonly float s; readonly bool capturable; readonly Font f; string text = "";
    public Tip(float scale, bool capturable) {
      s = scale; this.capturable = capturable;
      SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
      FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
      BackColor = Color.FromArgb(48, 49, 52); Text = "CallStripTip";
      f = new Font(Lang.UiFont, 9f);
    }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams {
      get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x80 | 0x8 | 0x20; return cp; }   // + TRANSPARENT: clicks go through
    }
    protected override void OnHandleCreated(EventArgs e) {
      base.OnHandleCreated(e);
      int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4);
      if (!capturable) SetWindowDisplayAffinity(Handle, 0x11);
    }
    int P(float v) { return (int)Math.Round(v * s); }
    // anchor: wanted top-left corner on screen; aboveY: if it does not fit below, put it above this line instead
    public void ShowAt(string t, Point anchor, int aboveY) {
      text = t;
      SizeF sz; using (var g = Graphics.FromHwnd(IntPtr.Zero)) sz = g.MeasureString(t, f);
      int w = (int)Math.Ceiling(sz.Width) + P(20), h = (int)Math.Ceiling(sz.Height) + P(12);
      var wa = Screen.FromPoint(anchor).WorkingArea;
      int x = Math.Max(wa.Left, Math.Min(anchor.X, wa.Right - w)), y = anchor.Y;
      if (y + h > wa.Bottom) y = aboveY - h;
      SetBounds(x, y, w, h); Invalidate();
      if (!Visible) Show();
    }
    protected override void OnPaint(PaintEventArgs e) {
      Log.Guard("tooltip paint", delegate {
        var g = e.Graphics; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        g.Clear(BackColor);
        using (var b = new SolidBrush(Color.FromArgb(232, 234, 237))) g.DrawString(text, f, b, P(10), P(6));
      });
    }
  }

  // ---------------- The bar ----------------
  public class Bar : Form {
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint aff);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

    class Sec { public string Key, Name; public Image Icon; public AppState St; public int Spk; public Rectangle LabelR, MicR, CamR, SpkR; public int SepX; }   // SepX: separator on the left, 0 = none
    readonly List<Sec> secs = new List<Sec>();
    readonly Dictionary<string, DateTime> busy = new Dictionary<string, DateTime>();
    Tip tipW;
    public Image ZoomIcon, MeetIcon;
    public bool Capturable;                     // tests only: allow screenshots
    public int AnchorCX = -1, AnchorTop = -1;   // physical pixels: horizontal centre and top edge
    public event Action<string> MicClick, CamClick, SpeakerClick;
    public event Action HideClick, Moved;
    readonly float s;
    readonly Font fName;
    Rectangle closeR;
    string hover, pressed, tipText; bool dragging; Point dragOff;

    static readonly Color Bg = Color.FromArgb(32, 33, 36), BgHover = Color.FromArgb(60, 64, 67), Text1 = Color.FromArgb(232, 234, 237),
      SepC = Color.FromArgb(72, 75, 80), Red = Color.FromArgb(242, 85, 72), Green = Color.FromArgb(30, 142, 62), GreenHover = Color.FromArgb(42, 160, 76),
      ZoomC = Color.FromArgb(45, 108, 230), MeetC = Color.FromArgb(0, 131, 116),
      Gray = Color.FromArgb(128, 134, 139), Light = Color.FromArgb(218, 220, 224);

    public Bar() {
      SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
      FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
      BackColor = Bg; Text = "CallStrip"; Cursor = Cursors.SizeAll;
      using (var g = Graphics.FromHwnd(IntPtr.Zero)) s = g.DpiX / 96f;   // not CreateGraphics: that creates the window handle before Capturable is set
      fName = new Font(Lang.UiFont, 9.5f, FontStyle.Bold);
    }
    void HideTip() { if (tipW != null && tipW.Visible) tipW.Hide(); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (!Visible) { HideTip(); tipText = null; hover = null; } }
    protected override bool ShowWithoutActivation { get { return true; } }
    protected override CreateParams CreateParams {
      get { var cp = base.CreateParams; cp.ExStyle |= 0x08000000 | 0x80 | 0x8; return cp; }   // NOACTIVATE | TOOLWINDOW | TOPMOST
    }
    protected override void OnHandleCreated(EventArgs e) {
      base.OnHandleCreated(e);
      int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4);   // rounded corners on Windows 11
      int dark = 1; DwmSetWindowAttribute(Handle, 20, ref dark, 4);
      if (!Capturable) SetWindowDisplayAffinity(Handle, 0x11);          // WDA_EXCLUDEFROMCAPTURE: not visible in screen sharing or recordings
    }
    public void KeepOnTop() { if (IsHandleCreated) SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); }
    int P(float v) { return (int)Math.Round(v * s); }

    // One section per call, in the given order
    public void SetCalls(AppState[] calls) {
      var list = new List<Sec>();
      foreach (var st in calls) {
        if (st == null || !st.Present) continue;
        var c = new Sec(); c.Key = st.Key; c.Name = st.Name; c.Icon = st.App == "zoom" ? ZoomIcon : MeetIcon; c.St = st; c.Spk = st.Spk; list.Add(c);
      }
      foreach (var n in list) {
        var o = Find(n.Key); if (o == null) continue;
        // Sections are new objects on every refresh: carry the layout over, or the buttons have size 0 and painting throws
        n.LabelR = o.LabelR; n.MicR = o.MicR; n.CamR = o.CamR; n.SpkR = o.SpkR; n.SepX = o.SepX;
        if (o.St.Mic != n.St.Mic || n.St.Err) busy.Remove(n.Key + ":mic");
        if (o.St.Cam != n.St.Cam || n.St.CamErr) busy.Remove(n.Key + ":cam");
        if (o.Spk != n.Spk) busy.Remove(n.Key + ":spk");
      }
      string before = Sig(secs), keys = Keys(secs);
      secs.Clear(); secs.AddRange(list);
      if (keys != Keys(secs) || Width < 20) DoLayout();
      if (before != Sig(secs)) { Invalidate(); RefreshTip(); }
    }
    Sec Find(string key) { foreach (var c in secs) if (c.Key == key) return c; return null; }
    static string Keys(List<Sec> l) { var b = new StringBuilder(); foreach (var c in l) b.Append(c.Key).Append('=').Append(c.Name).Append(','); return b.ToString(); }
    static string Sig(List<Sec> l) { var b = new StringBuilder(); foreach (var c in l) b.Append(c.Key).Append(c.St.Mic).Append(c.St.Cam).Append(c.Spk).Append(c.St.Err).Append(c.St.CamErr).Append(c.St.Note).Append('/').Append(c.St.CamNote).Append('|'); return b.ToString(); }

    int RowH { get { return P(40); } }
    // Sections go left to right and wrap to a new row when the screen is too narrow for all of them
    void DoLayout() {
      if (AnchorCX < 0) { var wa0 = Screen.PrimaryScreen.WorkingArea; AnchorCX = wa0.Left + wa0.Width / 2; AnchorTop = wa0.Top + P(12); }
      var wa = Screen.FromPoint(new Point(AnchorCX, AnchorTop)).WorkingArea;
      int h = RowH, btn = P(30), by = (h - btn) / 2, closeW = P(6) + P(24) + P(6), limit = wa.Width - P(24) - closeW;
      int x = P(12), y = 0, right = 0;
      using (var g = Graphics.FromHwnd(IntPtr.Zero)) {
        foreach (var c in secs) {
          int lw = P(18) + P(6) + (int)Math.Ceiling(g.MeasureString(c.Name, fName).Width), sep = P(10) + P(1) + P(12);
          int need = lw + P(6) + 3 * btn + 2 * P(2);
          c.SepX = 0;
          if (x > P(12)) {
            if (x + sep + need > limit) { x = P(12); y += h; }
            else { c.SepX = x + P(10); x += sep; }
          }
          c.LabelR = new Rectangle(x, y, lw, h); x += lw + P(6);
          c.MicR = new Rectangle(x, y + by, btn, btn); x += btn + P(2);
          c.CamR = new Rectangle(x, y + by, btn, btn); x += btn + P(2);
          c.SpkR = new Rectangle(x, y + by, btn, btn); x += btn;
          right = Math.Max(right, x);
        }
      }
      closeR = new Rectangle(right + P(6), (h - P(24)) / 2, P(24), P(24));
      int w = right + closeW, total = y + h;
      int left = Math.Max(wa.Left, Math.Min(AnchorCX - w / 2, wa.Right - w));
      int top = Math.Max(wa.Top, Math.Min(AnchorTop, wa.Bottom - total));
      SetBounds(left, top, w, total);
    }

    static GraphicsPath Round(RectangleF r, float rad) {
      var p = new GraphicsPath();
      if (r.Width < 2 || r.Height < 2) return p;                     // AddArc throws on empty sizes
      rad = Math.Max(0.5f, Math.Min(rad, Math.Min(r.Width, r.Height) / 2f));
      float d = rad * 2;
      p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
      p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90); p.CloseFigure(); return p;
    }
    static void FillRound(Graphics g, Rectangle r, float rad, Color c) { using (var p = Round(r, rad)) using (var b = new SolidBrush(c)) g.FillPath(b, p); }
    static Color Fade(Color c, bool half) { return half ? Color.FromArgb(110, c) : c; }

    protected override void OnPaint(PaintEventArgs e) { Log.Guard("bar paint", delegate { PaintBar(e); }); }
    void PaintBar(PaintEventArgs e) {
      var g = e.Graphics;
      g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
      g.InterpolationMode = InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = PixelOffsetMode.HighQuality;
      g.Clear(Bg);
      int h = RowH;
      foreach (var c in secs) {
        int y = c.LabelR.Y;
        if (c.SepX > 0) using (var p = new Pen(SepC, Math.Max(1, P(1)))) g.DrawLine(p, c.SepX, y + P(10), c.SepX, y + h - P(10));
        int isz = P(18), iy = y + (h - isz) / 2;
        var ir = new Rectangle(c.LabelR.X, iy, isz, isz);
        if (c.Icon != null) g.DrawImage(c.Icon, ir); else Tile(g, ir, c.St.App == "zoom" ? ZoomC : MeetC, c.Name.Substring(0, 1));
        var tsz = g.MeasureString(c.Name, fName);
        using (var b = new SolidBrush(Text1)) g.DrawString(c.Name, fName, b, c.LabelR.X + isz + P(6), y + (h - tsz.Height) / 2f);
        DrawMic(g, c); DrawCam(g, c); DrawSpk(g, c);
      }
      if (hover == "close") FillRound(g, closeR, P(6), BgHover);
      using (var p = new Pen(hover == "close" ? Text1 : Gray, P(1.6f))) {
        p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
        float cx = closeR.X + closeR.Width / 2f, cy = closeR.Y + closeR.Height / 2f, r = P(4.5f);
        g.DrawLine(p, cx - r, cy - r, cx + r, cy + r); g.DrawLine(p, cx - r, cy + r, cx + r, cy - r);
      }
    }

    // Default app mark: a coloured tile with the first letter. Put your own zoom.png / meet.png in the config folder to replace it
    static void Tile(Graphics g, Rectangle r, Color c, string letter) {
      FillRound(g, r, r.Width * 0.28f, c);
      using (var f = new Font("Segoe UI", r.Height * 0.68f, FontStyle.Bold, GraphicsUnit.Pixel)) using (var sf = new StringFormat(StringFormat.GenericTypographic)) {
        sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
        g.DrawString(letter, f, Brushes.White, new RectangleF(r.X, r.Y, r.Width, r.Height), sf);
      }
    }

    bool Busy(string id) { DateTime t; return busy.TryGetValue(id, out t) && DateTime.Now < t; }

    // Same look for microphone and camera. On: white icon on green (others can hear / see you). Off: red with a slash.
    // Unknown: grey with a question mark.
    void DrawMic(Graphics g, Sec c) { DrawToggle(g, c.Key + ":mic", c.MicR, c.St.Mic, c.St.Err, false); }
    void DrawCam(Graphics g, Sec c) { DrawToggle(g, c.Key + ":cam", c.CamR, c.St.Cam, c.St.CamErr, true); }
    void DrawToggle(Graphics g, string id, Rectangle r, Mic state, bool err, bool camera) {
      bool hv = hover == id, half = Busy(id);
      Color fg;
      if (state == Mic.On) { FillRound(g, r, P(8), Fade(hv ? GreenHover : Green, half)); fg = Color.White; }
      else { if (hv) FillRound(g, r, P(8), BgHover); fg = state == Mic.Off ? Red : Gray; }
      if (err) using (var p = new Pen(Red, P(1.5f))) using (var path = Round(new RectangleF(r.X + P(1), r.Y + P(1), r.Width - P(2), r.Height - P(2)), P(7))) g.DrawPath(p, path);
      Color bg = hv ? BgHover : Bg;
      if (camera) CamGlyph(g, r, Fade(fg, half), state == Mic.Off, state == Mic.Unknown, bg);
      else MicGlyph(g, r, Fade(fg, half), state == Mic.Off, state == Mic.Unknown, bg);
    }

    void DrawSpk(Graphics g, Sec c) {
      string id = c.Key + ":spk"; bool hv = hover == id, half = Busy(id);
      if (hv) FillRound(g, c.SpkR, P(8), BgHover);
      Color fg = c.Spk == 2 ? Red : (c.Spk == 1 ? Light : Gray);
      SpkGlyph(g, c.SpkR, Fade(fg, half), c.Spk == 2);
    }

    void MicGlyph(Graphics g, Rectangle r, Color col, bool slash, bool question, Color bg) {
      float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, u = r.Width / 30f;
      using (var pen = new Pen(col, 1.8f * u)) using (var br = new SolidBrush(col)) {
        pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
        using (var path = Round(new RectangleF(cx - 3.2f * u, cy - 8.5f * u, 6.4f * u, 11f * u), 3.2f * u)) g.FillPath(br, path);
        g.DrawArc(pen, cx - 6.2f * u, cy - 4.5f * u, 12.4f * u, 9.5f * u, 0, 180);
        g.DrawLine(pen, cx, cy + 5f * u, cx, cy + 8f * u);
        g.DrawLine(pen, cx - 3.5f * u, cy + 8f * u, cx + 3.5f * u, cy + 8f * u);
        if (slash) Slash(g, pen, bg, cx, cy, u);
        if (question) QMark(g, br, bg, cx, cy, u);
      }
    }

    // Camera: rounded body with a lens on the right
    void CamGlyph(Graphics g, Rectangle r, Color col, bool slash, bool question, Color bg) {
      float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, u = r.Width / 30f;
      using (var pen = new Pen(col, 1.8f * u)) using (var br = new SolidBrush(col)) {
        pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
        using (var path = Round(new RectangleF(cx - 9f * u, cy - 5f * u, 12f * u, 10f * u), 2.5f * u)) g.FillPath(br, path);
        var lens = new PointF[] { new PointF(cx + 3.8f * u, cy - 1.6f * u), new PointF(cx + 9f * u, cy - 4.8f * u),
                                  new PointF(cx + 9f * u, cy + 4.8f * u), new PointF(cx + 3.8f * u, cy + 1.6f * u) };
        g.FillPolygon(br, lens);
        using (var edge = new Pen(col, 0.8f * u)) { edge.LineJoin = LineJoin.Round; g.DrawPolygon(edge, lens); }
        if (slash) Slash(g, pen, bg, cx, cy, u);
        if (question) QMark(g, br, bg, cx, cy, u);
      }
    }

    // Slash: cut the icon with a thick line in the background colour, then draw the thin line
    static void Slash(Graphics g, Pen pen, Color bg, float cx, float cy, float u) {
      using (var bp = new Pen(bg, 4.6f * u)) { bp.StartCap = LineCap.Round; bp.EndCap = LineCap.Round; g.DrawLine(bp, cx - 7.5f * u, cy - 8.5f * u, cx + 7.5f * u, cy + 8.5f * u); }
      g.DrawLine(pen, cx - 7.5f * u, cy - 8.5f * u, cx + 7.5f * u, cy + 8.5f * u);
    }
    static void QMark(Graphics g, Brush br, Color bg, float cx, float cy, float u) {
      using (var f = new Font("Segoe UI", 6.5f, FontStyle.Bold)) {
        var sz = g.MeasureString("?", f);
        float qx = cx + 4.5f * u, qy = cy - 9.5f * u;
        using (var bb = new SolidBrush(bg)) g.FillEllipse(bb, qx - 1f * u, qy, sz.Width * 0.85f + 2f * u, sz.Height * 0.8f);
        g.DrawString("?", f, br, qx, qy - 1f * u);
      }
    }

    void SpkGlyph(Graphics g, Rectangle r, Color col, bool muted) {
      float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, u = r.Width / 30f, x0 = cx - 8f * u;
      using (var br = new SolidBrush(col)) using (var pen = new Pen(col, 1.8f * u)) {
        pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round; pen.LineJoin = LineJoin.Round;
        var pts = new PointF[] { new PointF(x0, cy - 3f * u), new PointF(x0 + 3.5f * u, cy - 3f * u), new PointF(x0 + 8f * u, cy - 7.5f * u),
                                 new PointF(x0 + 8f * u, cy + 7.5f * u), new PointF(x0 + 3.5f * u, cy + 3f * u), new PointF(x0, cy + 3f * u) };
        g.FillPolygon(br, pts);
        using (var edge = new Pen(col, 1f * u)) { edge.LineJoin = LineJoin.Round; g.DrawPolygon(edge, pts); }
        if (muted) {
          float mx = cx + 4.5f * u, d = 3f * u;
          g.DrawLine(pen, mx - d, cy - d, mx + d, cy + d); g.DrawLine(pen, mx - d, cy + d, mx + d, cy - d);
        } else {
          float ax = x0 + 8f * u;
          g.DrawArc(pen, ax - 4f * u, cy - 4f * u, 8f * u, 8f * u, -50, 100);
          g.DrawArc(pen, ax - 8.5f * u, cy - 8.5f * u, 17f * u, 17f * u, -50, 100);
        }
      }
    }

    string HitTest(Point p) {
      foreach (var c in secs) {
        if (c.MicR.Contains(p)) return c.Key + ":mic";
        if (c.CamR.Contains(p)) return c.Key + ":cam";
        if (c.SpkR.Contains(p)) return c.Key + ":spk";
      }
      if (closeR.Contains(p)) return "close";
      return null;
    }

    // Not a button: the name only has a tooltip and still drags the bar
    string LabelAt(Point p) { foreach (var c in secs) if (c.LabelR.Contains(p)) return c.Key + ":name"; return null; }

    string TipFor(string id) {
      if (id == null) return null;
      if (id == "close") return Lang.T("Hide the bar (it comes back for your next call)", "隐藏控制条（下次开会自动恢复）");
      var parts = id.Split(':'); var c = Find(parts[0]); if (c == null) return null;
      string t;
      if (parts[1] == "name") return string.IsNullOrEmpty(c.St.Info) ? null : c.Name + " · " + c.St.Info;
      if (parts[1] == "mic") {
        if (c.St.Mic == Mic.On) t = c.Name + Lang.T(" microphone is on: people can hear you. Click to mute", " 麦克风开着（会里的人听得到你）· 点击静音");
        else if (c.St.Mic == Mic.Off) t = c.Name + Lang.T(" microphone is muted. Click to unmute", " 麦克风已静音 · 点击打开");
        else t = c.Name + Lang.T(" microphone state is unknown", " 麦克风状态读不到");
        if (!string.IsNullOrEmpty(c.St.Note)) t += "\n" + c.St.Note;
        return t;
      }
      if (parts[1] == "cam") {
        if (c.St.Cam == Mic.On) t = c.Name + Lang.T(" camera is on: people can see you. Click to turn it off", " 摄像头开着（会里的人看得到你）· 点击关闭");
        else if (c.St.Cam == Mic.Off) t = c.Name + Lang.T(" camera is off. Click to turn it on", " 摄像头关着 · 点击打开");
        else t = c.Name + Lang.T(" camera state is unknown", " 摄像头状态读不到");
        if (!string.IsNullOrEmpty(c.St.CamNote)) t += "\n" + c.St.CamNote;
        return t;
      }
      if (c.Spk == 2) return c.Name + Lang.T(" is muted on this PC only. Click to hear it again", " 已在本机静音 · 点击恢复出声");
      if (c.Spk == 1) return c.Name + (c.St.App == "meet"
        ? Lang.T(" is playing on this PC. Click to mute it here only\nMutes all of Chrome. People still hear you. Turns back on after 10 minutes", " 的声音在本机播放 · 点击本机静音\n整个 Chrome 都不出声；会里的人照样听得到你；10 分钟后自动恢复")
        : Lang.T(" is playing on this PC. Click to mute it here only\nPeople still hear you. Turns back on after 10 minutes", " 的声音在本机播放 · 点击本机静音\n会里的人照样听得到你；10 分钟后自动恢复"));
      return c.Name + Lang.T(" has no audio output right now", " 现在没有声音输出，没东西可静音");
    }

    void RefreshTip() {
      string t = TipFor(hover);
      if (t == tipText) return;
      tipText = t;
      if (t == null) { HideTip(); return; }
      int x = P(8);
      if (hover == "close") x = closeR.X;
      else { var c = Find(hover.Split(':')[0]); if (c != null) x = hover.EndsWith(":name") ? c.LabelR.X : hover.EndsWith(":mic") ? c.MicR.X : (hover.EndsWith(":cam") ? c.CamR.X : c.SpkR.X); }
      if (tipW == null) tipW = new Tip(s, Capturable);
      tipW.ShowAt(t, PointToScreen(new Point(x, ClientSize.Height + P(6))), Top - P(6));
    }

    protected override void OnMouseDown(MouseEventArgs e) {
      base.OnMouseDown(e);
      Log.Guard("mouse down", delegate {
        if (e.Button != MouseButtons.Left) return;
        pressed = HitTest(e.Location);
        if (pressed == null) { dragging = true; dragOff = e.Location; HideTip(); tipText = null; }
      });
    }
    protected override void OnMouseMove(MouseEventArgs e) {
      base.OnMouseMove(e);
      Log.Guard("mouse move", delegate {
        if (dragging) { var mp = Control.MousePosition; Location = new Point(mp.X - dragOff.X, mp.Y - dragOff.Y); return; }
        string h = HitTest(e.Location);
        Cursor = h != null ? Cursors.Hand : Cursors.SizeAll;
        if (h == null) h = LabelAt(e.Location);
        if (h != hover) { hover = h; Invalidate(); RefreshTip(); }
      });
    }
    protected override void OnMouseUp(MouseEventArgs e) {
      base.OnMouseUp(e);
      Log.Guard("mouse up", delegate {
        if (dragging) { dragging = false; AnchorCX = Left + Width / 2; AnchorTop = Top; if (Moved != null) Moved(); return; }
        string h = HitTest(e.Location), p = pressed; pressed = null;
        if (p == null || p != h) return;
        Log.Write("clicked " + p);
        if (p == "close") { if (HideClick != null) HideClick(); return; }
        busy[p] = DateTime.Now.AddSeconds(3); Invalidate();
        var parts = p.Split(':');
        if (parts[1] == "mic") { if (MicClick != null) MicClick(parts[0]); }
        else if (parts[1] == "cam") { if (CamClick != null) CamClick(parts[0]); }
        else if (SpeakerClick != null) SpeakerClick(parts[0]);
      });
    }
    protected override void OnMouseLeave(EventArgs e) {
      base.OnMouseLeave(e);
      Log.Guard("mouse leave", delegate { hover = null; tipText = null; HideTip(); Invalidate(); });
    }
  }
}

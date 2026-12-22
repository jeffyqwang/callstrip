// Stand-in for a meeting app, used by multi-call-test.ps1. Windows are created off-screen and never take focus.
//   FakeCall.exe zoom [wav]            one Zoom-like meeting: same window classes and button labels, clicks arrive as posted mouse messages
//   FakeCall.exe meet <title> [tab]    one Meet-like window with that title; with tab, a browser window holding a background tab of that name
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

class FakeCall {
  delegate IntPtr WndProc(IntPtr h, uint m, IntPtr w, IntPtr l);
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct WNDCLASS { public uint style; public WndProc proc; public int a, b; public IntPtr inst, icon, cursor, back; public string menu, name; }
  [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr h; public uint m; public IntPtr w, l; public uint t; public int x, y; }
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct TCITEM { public uint mask, state, stateMask; public string text; public int cch, image; public IntPtr param; }
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClass(ref WNDCLASS c);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(uint ex, string cls, string text, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr id, IntPtr inst, IntPtr p);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
  [DllImport("user32.dll")] static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
  [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
  [DllImport("user32.dll")] static extern IntPtr DispatchMessage(ref MSG m);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SetWindowText(IntPtr h, string s);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, ref TCITEM l);
  [StructLayout(LayoutKind.Sequential)] struct ICC { public int size, flags; }
  [DllImport("comctl32.dll")] static extern bool InitCommonControlsEx(ref ICC i);

  static readonly WndProc proc = Proc;
  static IntPtr mic, cam; static bool micOn, camOn, zoom;
  static string MicText { get { return zoom ? (micOn ? "Mute (Alt+A)" : "Unmute (Alt+A)") : (micOn ? "Turn off microphone (ctrl + d)" : "Turn on microphone (ctrl + d)"); } }
  static string CamText { get { return zoom ? (camOn ? "Stop video, Alt+V" : "Start video, Alt+V") : (camOn ? "Turn off camera (ctrl + e)" : "Turn on camera (ctrl + e)"); } }
  static void Flip(bool camera) { if (camera) { camOn = !camOn; SetWindowText(cam, CamText); } else { micOn = !micOn; SetWindowText(mic, MicText); } }

  static IntPtr Proc(IntPtr h, uint m, IntPtr w, IntPtr l) {
    if (m == 0x0202 && zoom) { int x = (short)(l.ToInt64() & 0xFFFF); if (x < 150) Flip(false); else if (x < 300) Flip(true); }   // WM_LBUTTONUP on the window
    if (m == 0x0111) { if (l == mic) Flip(false); else if (l == cam) Flip(true); }                                                   // WM_COMMAND from a button
    return DefWindowProc(h, m, w, l);
  }
  static void Register(string cls) { var c = new WNDCLASS(); c.proc = proc; c.name = cls; RegisterClass(ref c); }
  static IntPtr Window(string cls, string title, bool show) {
    Register(cls);
    IntPtr h = CreateWindowEx(0x08000080, cls, title, 0x80000000, -4000, -4000, 480, 90, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);   // NOACTIVATE | TOOLWINDOW, popup
    if (show) ShowWindow(h, 4);
    return h;
  }
  static IntPtr Button(IntPtr parent, string text, int x) { return CreateWindowEx(0, "BUTTON", text, 0x50000000, x, 10, 140, 60, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero); }

  static void Main(string[] a) {
    zoom = a[0] == "zoom";
    if (zoom) {
      Window("ConfMultiTabContentWndClass", "Zoom Meeting", false);
      IntPtr f = Window("ZPFloatVideoWndClass", "Zoom", true);
      mic = Button(f, MicText, 5); cam = Button(f, CamText, 155);
      if (a.Length > 1) new System.Media.SoundPlayer(a[1]).PlayLooping();
    } else if (a.Length > 2) {
      var i = new ICC(); i.size = 8; i.flags = 8; InitCommonControlsEx(ref i);
      IntPtr f = Window("Chrome_WidgetWin_1", "Something else - Google Chrome", true);
      IntPtr t = CreateWindowEx(0, "SysTabControl32", "", 0x50000000, 0, 0, 470, 80, f, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
      int n = 0; foreach (var s in new string[] { "Something else", a[1] }) { var it = new TCITEM(); it.mask = 1; it.text = s; SendMessage(t, 0x133E, new IntPtr(n++), ref it); }
    } else {
      IntPtr f = Window("Chrome_WidgetWin_1", a[1], true);
      mic = Button(f, MicText, 5); cam = Button(f, CamText, 155); Button(f, "Leave call", 305);
    }
    MSG m; while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { TranslateMessage(ref m); DispatchMessage(ref m); }
  }
}

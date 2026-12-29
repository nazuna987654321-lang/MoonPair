using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

public static partial class IPadScreen
{
    delegate bool EnumProc(IntPtr h, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, IntPtr d);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr w, uint f);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr w, uint cmd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int p);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int k);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr h, ref Info m);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr z, int x, int y, int w, int height, uint f);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);

    struct Rect { public int l, t, r, b; }
    struct Info { public int size; public Rect monitor, work; public int flags; }

    static HashSet<IntPtr> seen;
    static IntPtr candidate, where;
    static Rect original;

    static void ResetFollow() { seen = null; candidate = IntPtr.Zero; }

    static bool Eligible(IntPtr h)
    {
        if (h == IntPtr.Zero || h != GetForegroundWindow() || !IsWindowVisible(h) || IsZoomed(h) || IsIconic(h) || GetWindow(h, 4) != IntPtr.Zero) return false;
        int cloak, pid;
        if (DwmGetWindowAttribute(h, 14, out cloak, 4) != 0 || cloak != 0 || (GetWindowLong(h, -20) & 0x08000089) != 0 || (GetWindowLong(h, -16) & 0x00cc0000) != 0x00cc0000) return false;
        var s = new StringBuilder(128);
        GetClassName(h, s, 128);
        if (!Regex.IsMatch(s.ToString(), @"^(Notepad|Chrome_WidgetWin_1|MozillaWindowClass|CabinetWClass|OpusApp|XLMAIN|PPTFrameClass)$")) return false;
        GetWindowThreadProcessId(h, out pid);
        try
        {
            using (var p = Process.GetProcessById(pid))
                return Regex.IsMatch(p.ProcessName, @"^(notepad|explorer|chrome|msedge|firefox|winword|excel|powerpnt|code)$", RegexOptions.IgnoreCase);
        }
        catch { return false; }
    }

    static void Follow()
    {
        var old = SetThreadDpiAwarenessContext(new IntPtr(-4));
        if (old == IntPtr.Zero) return;
        try
        {
            var all = new HashSet<IntPtr>();
            if (!EnumWindows(delegate(IntPtr w, IntPtr d) { all.Add(w); return true; }, IntPtr.Zero)) { ResetFollow(); return; }
            IntPtr h = GetForegroundWindow();
            bool fresh = seen != null && !seen.Contains(h);
            seen = all;
            Point p; Rect r;
            if ((GetAsyncKeyState(1) & 0x8000) != 0 || !GetCursorPos(out p) || !Eligible(h) || !GetWindowRect(h, out r)) { candidate = IntPtr.Zero; return; }
            IntPtr dest = MonitorFromPoint(p, 0);
            if (fresh) { candidate = h; original = r; where = dest; return; }
            var previous = candidate; candidate = IntPtr.Zero;
            if (previous != h || !original.Equals(r) || dest != where || dest == IntPtr.Zero || MonitorFromWindow(h, 2) == dest || Layout() != "dual") return;
            Info m = new Info { size = Marshal.SizeOf(typeof(Info)) };
            if (!GetMonitorInfo(dest, ref m)) return;
            int width = r.r - r.l, height = r.b - r.t;
            var a = m.work;
            if (width < 300 || height < 180 || width * 1.2 > a.r - a.l || height * 1.2 > a.b - a.t) return;
            if (Eligible(h) && GetWindowRect(h, out r) && r.Equals(original) && SetWindowPos(h, IntPtr.Zero, a.l + 40, a.t + 40, 0, 0, 0x415))
                Log("new window moved");
        }
        finally { SetThreadDpiAwarenessContext(old); }
    }
}

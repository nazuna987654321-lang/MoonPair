using System;
using System.Runtime.InteropServices;
using System.Collections.Generic;

public static partial class IPadScreen
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct Src { public long luid; public uint id, idx, flags; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct Tgt { public long luid; public uint id, idx, tech, rot, sc, num, den, scan, avail, flags; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct Path { public Src s; public Tgt t; public uint flags; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] struct Head { public int kind, size; public long luid; public uint id; }
    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)] struct Name
    {
        public Head h; public uint flags, tech, edid, plug;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string friendly;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string device;
    }
    [StructLayout(LayoutKind.Explicit, Size = 64)] struct Mode
    {
        [FieldOffset(0)] public uint kind;
        [FieldOffset(4)] public uint id;
        [FieldOffset(8)] public long adapter;
        [FieldOffset(24)] public uint pixel;
        [FieldOffset(16)] public uint w;
        [FieldOffset(20)] public uint height;
        [FieldOffset(28)] public int x;
        [FieldOffset(32)] public int y;
    }
    [StructLayout(LayoutKind.Sequential)] struct Point { public int x, y; }
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint f, out uint p, out uint m);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint f, ref uint p, [Out] Path[] paths, ref uint m, [Out] Mode[] modes, IntPtr topo);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref Name n);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point pt, uint f);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr mon, uint type, out uint dx, out uint dy);
    [DllImport("user32.dll")] static extern int SetDisplayConfig(uint pc, Path[] p, uint mc, Mode[] m, uint flags);

    public class Screen
    {
        public string Name, Path;
        public uint Width, Height, Num, Den, Source, Target;
        public double Hz;
        public int X, Y, ScalePct;
        public long Adapter;
    }

    static DisplaySettings D { get { return MoonPairConfig.Current.display; } }
    static void check(int r) { if (r != 0) throw new System.ComponentModel.Win32Exception(r); }

    public static Screen[] Read()
    {
        uint pc, mc;
        check(GetDisplayConfigBufferSizes(2, out pc, out mc));
        var pp = new Path[pc]; var mm = new Mode[mc];
        check(QueryDisplayConfig(2, ref pc, pp, ref mc, mm, IntPtr.Zero));
        var list = new List<Screen>();
        for (int i = 0; i < pc; i++)
        {
            Src s = pp[i].s; Tgt t = pp[i].t;
            Name n = new Name(); n.h = new Head { kind = 2, size = Marshal.SizeOf(typeof(Name)), luid = t.luid, id = t.id };
            check(DisplayConfigGetDeviceInfo(ref n));
            if (s.idx >= mc || mm[s.idx].kind != 1 || t.den == 0) throw new Exception("Unstable mode");
            var m = mm[s.idx];
            var old = SetThreadDpiAwarenessContext(new IntPtr(-4));
            if (old == IntPtr.Zero) throw new Exception("DPI context failed");
            uint dx, dy;
            try
            {
                IntPtr mon = MonitorFromPoint(new Point { x = m.x + (int)m.w / 2, y = m.y + (int)m.height / 2 }, 0);
                if (mon == IntPtr.Zero) throw new Exception("No monitor");
                check(GetDpiForMonitor(mon, 0, out dx, out dy));
            }
            finally { SetThreadDpiAwarenessContext(old); }
            list.Add(new Screen
            {
                Name = n.friendly, Path = n.device, Width = m.w, Height = m.height,
                X = m.x, Y = m.y, Num = t.num, Den = t.den,
                Hz = Math.Round((double)t.num / t.den, 5),
                ScalePct = (int)Math.Round(dx * 100.0 / 96),
                Adapter = s.luid, Source = s.id, Target = t.id
            });
        }
        return list.ToArray();
    }

    static bool Is(string path, string key) { return path != null && !string.IsNullOrEmpty(key) && path.StartsWith(key, StringComparison.OrdinalIgnoreCase); }

    public static string Layout()
    {
        bool a = false, b = false; var list = Read();
        foreach (var s in list)
        {
            if (Is(s.Path, D.internalPanelPrefix) && s.X == 0 && s.Y == 0 && s.Width == D.internalWidth && s.Height == D.internalHeight && Math.Abs(s.Hz - D.internalHz) < 0.2 && s.ScalePct == D.internalScalePct) a = true;
            else if (Is(s.Path, D.virtualDisplayPrefix) && s.Name == D.virtualDisplayName && s.Width == D.virtualWidth && s.Height == D.virtualHeight && Math.Abs(s.Hz - D.virtualHz) < 0.2 && s.ScalePct == D.virtualScalePct && s.X == (list.Length == 2 ? (int)D.internalWidth : 0) && s.Y == 0) b = true;
            else if (list.Length == 1 && Is(s.Path, D.virtualDisplayPrefix) && s.Name == D.virtualDisplayName && s.X == 0 && s.Y == 0 && Math.Abs(s.Hz - D.virtualHz) < 0.2 && (s.Width != D.virtualWidth || s.Height != D.virtualHeight)) return "padTransition";
            else return "?";
        }
        return a ? (b ? "dual" : "internal") : (b ? "solo" : "?");
    }

    public static bool VirtualDisplaySoloReady()
    {
        try
        {
            var list = Read();
            if (list.Length != 1) return false;
            var s = list[0];
            return Is(s.Path, D.virtualDisplayPrefix) && s.Name == D.virtualDisplayName && s.X == 0 && s.Y == 0 && s.Width == D.virtualWidth && s.Height == D.virtualHeight && Math.Abs(s.Hz - D.virtualHz) < 0.2;
        }
        catch { return false; }
    }

    public static bool VirtualDisplayAvailable()
    {
        try
        {
            uint pc, mc; check(GetDisplayConfigBufferSizes(1, out pc, out mc));
            var pp = new Path[pc]; var mm = new Mode[mc]; check(QueryDisplayConfig(1, ref pc, pp, ref mc, mm, IntPtr.Zero));
            for (int j = 0; j < pc; j++) if (pp[j].t.avail != 0 && pp[j].s.id == 0 && Is(Device(pp[j]), D.virtualDisplayPrefix)) return true;
            return false;
        }
        catch { return false; }
    }

    public static bool PanelAvailable()
    {
        uint pc, mc; check(GetDisplayConfigBufferSizes(1, out pc, out mc));
        var pp = new Path[pc]; var mm = new Mode[mc]; check(QueryDisplayConfig(1, ref pc, pp, ref mc, mm, IntPtr.Zero));
        for (int j = 0; j < pc; j++) if (pp[j].t.avail != 0 && pp[j].s.id == 0 && Is(Device(pp[j]), D.internalPanelPrefix)) return true;
        return false;
    }

    public static bool Panel() { foreach (var s in Read()) if (Is(s.Path, D.internalPanelPrefix)) return true; return false; }

    static string Device(Path p)
    {
        Name n = new Name(); n.h = new Head { kind = 2, size = Marshal.SizeOf(typeof(Name)), luid = p.t.luid, id = p.t.id };
        return DisplayConfigGetDeviceInfo(ref n) == 0 ? n.device : null;
    }

    public static void Switch(string dest, bool apply)
    {
        if ((dest == "dual" || dest == "internal") && !PanelAvailable()) throw new Exception("panel unavailable: refuse to disable last display");
        if (dest == "solo" && !VirtualDisplayAvailable()) throw new Exception("virtual display unavailable");
        string before = Layout();
        if (dest == "solo" && before != "dual") throw new Exception("need verified pair");
        if (dest == "internal" && before != "dual") throw new Exception("panel must be present first");
        var paths = new List<Path>(); var modes = new List<Mode>(); uint pc, mc;
        uint query = dest == "dual" ? 1u : 2u;
        check(GetDisplayConfigBufferSizes(query, out pc, out mc));
        var pp = new Path[pc]; var mm = new Mode[mc]; check(QueryDisplayConfig(query, ref pc, pp, ref mc, mm, IntPtr.Zero));
        foreach (string key in (dest == "dual" ? new string[] { D.internalPanelPrefix, D.virtualDisplayPrefix } : new string[] { dest == "solo" ? D.virtualDisplayPrefix : D.internalPanelPrefix }))
        {
            var matches = new List<Path>();
            for (int j = 0; j < pc; j++)
            {
                if ((pp[j].flags & 1) != 0 && !Is(Device(pp[j]), D.internalPanelPrefix) && !Is(Device(pp[j]), D.virtualDisplayPrefix)) throw new Exception("extra screen");
                if (pp[j].s.id == 0 && pp[j].t.avail != 0 && Is(Device(pp[j]), key)) matches.Add(pp[j]);
            }
            if (matches.Count != 1) throw new Exception("identity count " + matches.Count + " " + key);
            var p = matches[0]; p.flags = 1;
            if (dest == "dual")
            {
                p.t.scan = 1; p.t.rot = 1; p.t.sc = 128; p.s.idx = (uint)modes.Count; p.t.idx = uint.MaxValue;
                bool isPad = key == D.virtualDisplayPrefix;
                modes.Add(new Mode { kind = 1, id = p.s.id, adapter = p.s.luid, w = isPad ? D.virtualWidth : D.internalWidth, height = isPad ? D.virtualHeight : D.internalHeight, pixel = 4, x = isPad ? (int)D.internalWidth : 0, y = 0 });
                p.t.num = isPad ? (uint)Math.Round(D.virtualHz) : D.internalRefreshNum;
                p.t.den = isPad ? 1u : D.internalRefreshDen;
            }
            else
            {
                Mode src = mm[p.s.idx]; src.x = 0; src.y = 0; modes.Add(src); modes.Add(mm[p.t.idx]); p.s.idx = 0; p.t.idx = 1;
            }
            paths.Add(p);
        }
        var a = paths.ToArray(); var b = modes.Count == 0 ? null : modes.ToArray();
        uint flags = 0x20u | (dest == "dual" ? 0x400u : 0u);
        check(SetDisplayConfig((uint)a.Length, a, (uint)modes.Count, b, flags | 0x40));
        if (apply)
        {
            if (Layout() != before) throw new Exception("layout changed");
            check(SetDisplayConfig((uint)a.Length, a, (uint)modes.Count, b, flags | 0x80));
        }
    }

    public static bool Rescue()
    {
        if (!PanelAvailable())
        {
            Log("panel-unavailable: rescue skipped (keeping active display target)");
            return false;
        }
        for (int i = 0; i < 6; i++)
        {
            try
            {
                if (Panel()) return true;
                if (!PanelAvailable()) { Log("panel-unavailable during rescue: aborting cleanly"); return false; }
                if (i == 1 || i == 4) check(SetDisplayConfig(0, null, 0, null, 0x80 | 0xf));
                else Switch("dual", true);
            }
            catch (Exception e) { Log("restore " + e.Message); }
            System.Threading.Thread.Sleep(650);
        }
        if (!Panel()) throw new Exception("restore failed");
        return true;
    }
}

using System;
using System.IO;
using System.Threading;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Linq;
using System.Text.RegularExpressions;

public static partial class IPadScreen
{
    static string root = AppDomain.CurrentDomain.BaseDirectory;
    const string PanelPendingFile = "panel.pending";

    static string SunLogPath { get { return MoonPairConfig.Current.sunshine.logPath; } }
    static string SunProcName { get { return MoonPairConfig.Current.sunshine.processName; } }
    static int StreamUdpPort { get { return MoonPairConfig.Current.sunshine.streamUdpPort; } }

    static void Log(string s) { try { File.AppendAllText("pair.log", DateTime.Now.ToString("MM-dd HH:mm:ss.fff") + " " + s + "\r\n"); } catch { } }
    static bool Fresh(string f, double sec) { return File.Exists(f) && (DateTime.UtcNow - File.GetLastWriteTimeUtc(f)).TotalSeconds < sec; }
    static void Beat(string f) { if (!File.Exists(f)) File.WriteAllText(f, "1"); else if (!Fresh(f, 1.5)) File.SetLastWriteTimeUtc(f, DateTime.UtcNow); }
    static bool Live() { return IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Any(x => x.Port == StreamUdpPort); }

    static int cachedHostPid = 0;
    static DateTime nextHostCheckUtc = DateTime.MinValue;

    static string Host(bool forceRefresh = false)
    {
        int mySess = Process.GetCurrentProcess().SessionId;
        DateTime now = DateTime.UtcNow;
        if (!forceRefresh && cachedHostPid > 0)
        {
            if (now < nextHostCheckUtc) return cachedHostPid.ToString();
            try
            {
                using (var p = Process.GetProcessById(cachedHostPid))
                {
                    if (!p.HasExited && string.Equals(p.ProcessName, SunProcName, StringComparison.OrdinalIgnoreCase) && p.SessionId == mySess)
                    {
                        nextHostCheckUtc = now.AddSeconds(2.0);
                        return cachedHostPid.ToString();
                    }
                }
            }
            catch { }
            cachedHostPid = 0;
        }
        var ps = Process.GetProcessesByName(SunProcName).Where(p => p.SessionId == mySess).ToArray();
        if (ps.Length == 1)
        {
            cachedHostPid = ps[0].Id;
            nextHostCheckUtc = now.AddSeconds(2.0);
            foreach (var p in ps) p.Dispose();
            return cachedHostPid.ToString();
        }
        foreach (var p in ps) p.Dispose();
        cachedHostPid = 0;
        nextHostCheckUtc = now.AddSeconds(1.0);
        return "none";
    }

    static string Request() { return File.Exists("request") ? File.ReadAllText("request") : ""; }

    static string ReadLog(long pos)
    {
        using (var f = new FileStream(SunLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (pos > f.Length) throw new IOException("rotated");
            f.Position = Math.Max(pos, f.Length - 65536);
            using (var r = new StreamReader(f)) return r.ReadToEnd();
        }
    }

    static bool Capture(string s, int x)
    {
        int i = s.LastIndexOf("Capture: ", StringComparison.Ordinal);
        if (i < 0) return false;
        s = s.Substring(i);
        string res = D.virtualWidth + "x" + D.virtualHeight;
        int hz = (int)Math.Round(D.virtualHz);
        return Regex.IsMatch(s, @"Capture:\s*" + res + @",\s*Offset:\s*" + x + @"x0(?:\s|,)")
            && s.Contains("Display refresh rate [" + hz + "Hz]")
            && s.Contains("Desktop resolution [" + res + "]")
            && s.Contains("NvEnc: created encoder")
            && !s.Contains("Error:");
    }

    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
    [DllImport("user32.dll")] static extern bool PeekMessage(IntPtr p, IntPtr h, uint min, uint max, uint remove);

    static string ExtractSessionGuid(string req)
    {
        if (string.IsNullOrEmpty(req)) return "";
        var p = req.Split('|');
        return p.Length >= 4 ? p[3].Trim() : "";
    }

    static bool CancelOwned(string why, string expectedGuid)
    {
        if (!string.IsNullOrEmpty(expectedGuid))
        {
            string cur = Request();
            string curGuid = ExtractSessionGuid(cur);
            if (!string.IsNullOrEmpty(curGuid) && !string.Equals(curGuid, expectedGuid, StringComparison.OrdinalIgnoreCase))
            {
                Log("stale " + why + " ignored (expected=" + expectedGuid + " current=" + curGuid + ")");
                return false;
            }
        }
        Cancel(why);
        return true;
    }

    static bool WaitSoloReady(int maxMs, out string hostId)
    {
        var sw = Stopwatch.StartNew();
        hostId = "none";
        while (true)
        {
            hostId = Host(true);
            bool baseOk = File.Exists("trial.ok") && Fresh("guard", 3) && Fresh("pulse", 3) && hostId != "none";
            if (baseOk)
            {
                string lay = Layout();
                if (lay == "dual") return true;
                if (!PanelAvailable() && VirtualDisplaySoloReady())
                {
                    Log("solo ready in panel-unavailable single-VDD mode");
                    return true;
                }
            }
            if (sw.ElapsedMilliseconds >= maxMs) return false;
            Thread.Sleep(200);
        }
    }

    static void MarkPanelPending(string why)
    {
        try { File.WriteAllText(PanelPendingFile, "1|" + DateTime.UtcNow.ToString("o") + "|" + why); } catch { }
    }

    static void TryCompleteDeferredPanelRestore(string reqRaw, bool live)
    {
        if (!File.Exists(PanelPendingFile)) return;
        if (!PanelAvailable()) return;
        if (live || !string.IsNullOrEmpty(reqRaw))
        {
            if (reqRaw.StartsWith("extend|") && live && Layout() == "solo")
            {
                try { Switch("dual", true); File.Delete(PanelPendingFile); Log("panel returned during extend: restored dual & cleared panel.pending"); }
                catch (Exception e) { Log("panel return extend err " + e.Message); }
            }
            return;
        }
        try
        {
            if (Rescue()) { File.Delete(PanelPendingFile); Log("panel returned (idle): completed deferred panel restore " + Layout()); }
        }
        catch (Exception e) { Log("deferred panel restore err " + e.Message); }
    }

    static void Cancel(string why)
    {
        File.Delete("request"); Log(why);
        if (File.Exists("lease") || why == "emergency")
        {
            if (PanelAvailable())
            {
                if (Rescue()) { File.Delete("lease"); if (File.Exists(PanelPendingFile)) File.Delete(PanelPendingFile); Log("panel verified " + Layout()); }
            }
            else
            {
                File.Delete("lease");
                MarkPanelPending(why);
                Log("panel-unavailable: deferred panel restore (panel.pending saved, keeping single VDD alive)");
            }
        }
    }

    static void Guard()
    {
        var buf = Marshal.AllocHGlobal(80);
        bool key = RegisterHotKey(IntPtr.Zero, 22, 0x4003, 0x79);
        Log("guard started Ctrl+Alt+F10=" + key);
        MicStartupRecovery();
        if (File.Exists("lease")) Cancel("startup recovery");
        TryCompleteDeferredPanelRestore(Request(), Live());
        for (int j = 0; j < 6; j++) { try { if (!Panel() && PanelAvailable() && Layout() == "solo" && !Live()) Rescue(); break; } catch { Thread.Sleep(900); } }
        if (!key) return;
        int failures = 0;
        while (!File.Exists("stop"))
        {
            try
            {
                if (PeekMessage(buf, IntPtr.Zero, 0x312, 0x312, 1)) Cancel("emergency");
                if (File.Exists("lease") && !Fresh("pulse", 5) && !Fresh("lease", 5) && failures < 3)
                {
                    failures++; Cancel("heartbeat lost");
                }
                if (!File.Exists("lease")) failures = 0;
                if (File.Exists(PanelPendingFile)) TryCompleteDeferredPanelRestore(Request(), Live());
                Beat("guard");
            }
            catch (Exception e) { Log("guard " + e.Message); }
            Thread.Sleep(300);
        }
        Cancel("stop"); File.Delete("guard");
    }

    static bool Due(double elapsed, bool live, bool same) { return elapsed >= 23.5 && !live && same; }

    static void Worker()
    {
        string req = ""; bool last = false, blocked = false, confirmed = false, extendHealed = false; long pos = 0;
        bool staged = false; var lid = new Stopwatch(); bool repaired = false; var drift = new Stopwatch(); var gap = new Stopwatch(); var start = new Stopwatch(); var switched = new Stopwatch();
        int errors = 0; Log("worker ready");
        int dualOffsetX = (int)D.internalWidth;
        while (!File.Exists("stop"))
        {
            try
            {
                string r = Request();
                if (File.Exists("lease") && r == "" && !Fresh("lease", 2)) Cancel("orphan lease");
                Beat("pulse");
                string hostNow = (r != "" || req != "") ? Host(r != req) : "none";
                var rFields = r != "" ? r.Split('|') : null;
                bool reqValid = (rFields != null && rFields.Length >= 4 && hostNow == rFields[1]);
                bool liveNow = reqValid && Live();
                Mic(reqValid ? r : "", liveNow);
                TryCompleteDeferredPanelRestore(r, liveNow);
                if (r != req)
                {
                    if (File.Exists("lease"))
                    {
                        if (PanelAvailable()) { Rescue(); File.Delete("lease"); }
                        else { File.Delete("lease"); MarkPanelPending("session-switch"); Log("panel-unavailable on session switch: deferred panel restore"); }
                    }
                    req = r; last = blocked = confirmed = extendHealed = false; gap.Reset(); switched.Reset(); ResetFollow();
                    if (r != "") { pos = long.Parse(rFields[2]); Log("new " + r); }
                }
                if (req == "") { Thread.Sleep(600); continue; }
                var fields = rFields;
                if (hostNow != fields[1] || !Fresh("guard", 4)) { CancelOwned("host/guard lost", fields[3]); continue; }
                bool live = liveNow; bool leased = File.Exists("lease");
                if (live != last)
                {
                    Log("stream=" + live);
                    lid.Reset(); staged = false; drift.Reset();
                    if (live)
                    {
                        repaired = false; extendHealed = false; gap.Reset(); start.Restart(); confirmed = false; blocked = false;
                        if (leased && Layout() == "dual" && Request() == req) { File.Delete("lease"); leased = false; switched.Reset(); Log("resume: recheck extended capture"); }
                    }
                    else { gap.Restart(); pos = new FileInfo(SunLogPath).Length; }
                    last = live; ResetFollow();
                }
                if (!live)
                {
                    if (gap.IsRunning && Due(gap.Elapsed.TotalSeconds, Live(), Request() == req) && !Live())
                    {
                        if (File.Exists("lease"))
                        {
                            if (PanelAvailable()) { Rescue(); File.Delete("lease"); }
                            else { File.Delete("lease"); MarkPanelPending("grace-end"); }
                        }
                        switched.Reset();
                        if (PanelAvailable() && Layout() == "dual" && Request() == req && !Live() && Host() == fields[1]) Switch("internal", true);
                        gap.Reset(); Log("grace end " + Layout());
                    }
                }
                else if (fields[0] == "extend")
                {
                    if (!extendHealed && start.Elapsed.TotalSeconds > 1.2 && PanelAvailable() && (Layout() == "internal" || Layout() == "solo") && Request() == req && Live() && Host() == fields[1])
                    {
                        extendHealed = true; Switch("dual", true); Log("extend self-heal: restored dual after prior cancel");
                    }
                    bool followOn = File.Exists("follow.on");
                    if (followOn) Follow(); else ResetFollow();
                    if (!followOn && (extendHealed || start.Elapsed.TotalSeconds > 2.5)) { errors = 0; Thread.Sleep(600); continue; }
                }
                else if (!blocked)
                {
                    var l = Layout();
                    if (!leased && !PanelAvailable() && l == "solo")
                    {
                        if (!confirmed)
                        {
                            var s = ReadLog(pos);
                            if (Capture(s, 0)) { confirmed = true; MarkPanelPending("solo-panel-unavailable"); Log("solo panel-unavailable single-VDD verified"); }
                        }
                    }
                    else if (!leased && l == "dual" && start.Elapsed.TotalSeconds > 1.1)
                    {
                        string log = ReadLog(pos); int idx = log.LastIndexOf("CLIENT CONNECTED", StringComparison.Ordinal);
                        if (idx >= 0 && Capture(log.Substring(idx), dualOffsetX) && Request() == req && Live() && Fresh("guard", 2))
                        {
                            File.WriteAllText("lease", req); pos = new FileInfo(SunLogPath).Length;
                            if (Request() != req || !Live()) throw new Exception("session changed");
                            Switch("solo", true); switched.Restart(); Log("temporary solo applied"); confirmed = false;
                        }
                        else if (start.Elapsed.TotalSeconds > 12) { blocked = true; Log("no capture proof: staying extended"); }
                    }
                    else if (leased)
                    {
                        if (confirmed && l == "padTransition")
                        {
                            if (!lid.IsRunning) { lid.Restart(); Log("virtual display sole output changed size; preserve until panel available"); }
                            if (lid.Elapsed.TotalSeconds >= 3)
                            {
                                lid.Restart();
                                if (PanelAvailable() && Live() && Request() == req && Host() == fields[1] && Fresh("guard", 2) && File.Exists("lease") && Layout() == "padTransition")
                                {
                                    if (staged) { Cancel("panel returned twice"); continue; }
                                    staged = true; lid.Reset(); Log("panel available again; prepare target dual");
                                    Switch("dual", true);
                                }
                            }
                            Thread.Sleep(300); continue;
                        }
                        lid.Reset();
                        if (l == "dual" && confirmed && switched.Elapsed.TotalSeconds > 2)
                        {
                            if (!drift.IsRunning) { drift.Restart(); Log("dual detected during solo; waiting for fresh capture"); }
                            if (drift.Elapsed.TotalSeconds < 3.6) { Thread.Sleep(300); continue; }
                            var recent = ReadLog(pos);
                            if (!repaired && Capture(recent, dualOffsetX) && !recent.Contains("CLIENT DISCONNECTED") &&
                                Fresh(SunLogPath, 10) && Host() == fields[1] && Fresh("guard", 2) && Live() && Request() == req && File.Exists("lease") && Layout() == "dual")
                            {
                                repaired = true; drift.Reset(); pos = new FileInfo(SunLogPath).Length;
                                if (Request() != req || !Live() || !File.Exists("lease")) throw new Exception("session changed");
                                Switch("solo", true); switched.Restart(); confirmed = false; Log("one solo retry after dual");
                                Thread.Sleep(300); continue;
                            }
                            if (drift.Elapsed.TotalSeconds < 6 && !repaired) { Thread.Sleep(300); continue; }
                            CancelOwned("dual retained: no proof or retry used", fields[3]); continue;
                        }
                        drift.Reset();

                        if (l != "solo" && switched.Elapsed.TotalSeconds > 2 && start.Elapsed.TotalSeconds > 2) { CancelOwned("unexpected " + l, fields[3]); continue; }
                        var s = ReadLog(pos);
                        if (!confirmed && l == "solo" && Capture(s, 0)) { confirmed = true; Log("solo capture verified"); }
                        if ((!confirmed && switched.Elapsed.TotalSeconds > 9 && start.Elapsed.TotalSeconds > 9) || Regex.IsMatch(s, @"(?im)Error:.*(capture|encoder|nvenc|display|qsv)"))
                        {
                            CancelOwned("capture uncertain", fields[3]); continue;
                        }
                    }
                }
                errors = 0;
            }
            catch (Exception e)
            {
                Log("worker " + e.Message); if (++errors >= 3) { try { Cancel("api fallback"); errors = 0; } catch { File.Delete("pulse"); return; } }
            }
            Thread.Sleep(300);
        }
        File.Delete("pulse");
    }

    static void RunDiscover()
    {
        Console.WriteLine("DISPLAYS (Active):");
        try
        {
            foreach (var s in Read())
            {
                Console.WriteLine(string.Format("  - friendly=\"{0}\" res={1}x{2}@{3:F2}Hz scale={4}% pos=({5},{6}) path=\"{7}\"",
                    s.Name, s.Width, s.Height, s.Hz, s.ScalePct, s.X, s.Y, s.Path));
            }
        }
        catch (Exception e) { Console.WriteLine("  (display enumeration error: " + e.Message + ")"); }
        DiscoverAudioEndpoints();
    }

    static int Main(string[] args)
    {
        Directory.SetCurrentDirectory(root);
        string a = args.Length >= 1 ? args[0] : "";
        string arg2 = args.Length >= 2 ? args[1].Trim() : "";

        if (a == "discover")
        {
            RunDiscover();
            return 0;
        }

        string cfgErr;
        if (!MoonPairConfig.TryLoad(root, out cfgErr))
        {
            Console.Error.WriteLine("[MoonPair] ERROR: " + cfgErr);
            return 2;
        }

        try
        {
            if (a == "guard" || a == "worker")
            {
                bool first;
                using (var mutex = new Mutex(true, "Local\\MoonPair_" + a, out first))
                {
                    if (!first) return 0;
                    if (a == "guard") Guard(); else Worker();
                }
            }
            else if (a == "solo" || a == "extend")
            {
                string h = Host(true);
                if (a == "solo" && !WaitSoloReady(2500, out h)) throw new Exception("not ready (layout=" + Layout() + " host=" + h + ")");
                string sid = !string.IsNullOrEmpty(arg2) ? arg2 : Guid.NewGuid().ToString();
                long logLen = File.Exists(SunLogPath) ? new FileInfo(SunLogPath).Length : 0;
                File.WriteAllText("next", a + "|" + h + "|" + logLen + "|" + sid);
                if (File.Exists("request")) File.Replace("next", "request", null); else File.Move("next", "request");
            }
            else if (a == "end" || a == "rescue")
            {
                if (a == "end" && !string.IsNullOrEmpty(arg2)) CancelOwned("quit", arg2);
                else Cancel(a == "end" ? "quit" : "emergency");
            }
            else if (a == "on") File.WriteAllText("follow.on", "1");
            else if (a == "off") File.Delete("follow.on");
            else if (a == "trial")
            {
                if (!Fresh("guard", 2) || Live() || Layout() != "dual" || File.Exists("request")) throw new Exception("unsafe trial");
                File.WriteAllText("lease", "simulation"); Switch("solo", true); Thread.Sleep(1100); Log("trial simulated worker exit " + Layout());
            }
            else if (a == "mic-status") PrintMicStatus();
            else if (a == "mic-pause") { File.WriteAllText("mic.paused", "1"); Log("mic-pause requested"); }
            else if (a == "mic-resume") { File.Delete("mic.paused"); Log("mic-resume requested"); }
            else if (a == "mic-qemu-bind") StartQemuMicBind();
            else if (a == "mic-qemu-release") ReleaseQemuMicBind();
            else if (a == "check")
            {
                string res = D.virtualWidth + "x" + D.virtualHeight;
                int hz = (int)Math.Round(D.virtualHz);
                int offX = (int)D.internalWidth;
                string simLog = "Capture: " + res + ", Offset: " + offX + "x0\r\nDesktop resolution [" + res + "], Display refresh rate [" + hz + "Hz] NvEnc: created encoder";
                if (!Capture(simLog, offX)) throw new Exception("capture simulation");
                if (!Due(24, false, true) || Due(30, true, true) || Due(30, false, false) || Due(5, false, true) || Capture("failed", offX))
                    throw new Exception("simulation");
                Log("tests passed " + Layout() + " stream=" + Live());
            }
            else return 2;
            return 0;
        }
        catch (Exception e) { Log(a + " failed " + e.Message); return 1; }
    }
}

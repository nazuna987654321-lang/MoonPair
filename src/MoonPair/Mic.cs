using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using Microsoft.Win32;

public static partial class IPadScreen
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MM {}
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumeratorCom
    {
        void skip();
        void Default(int flow, int role, out IMMDeviceCom d);
        void Get([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDeviceCom d);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCom
    {
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        void b();
        void Id([MarshalAs(UnmanagedType.LPWStr)] out string id);
        void State(out int state);
    }
    [ComImport, Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")] class PC {}
    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Policy
    {
        void a(); void b(); void c(); void d(); void e(); void f(); void g(); void h(); void i(); void j();
        void SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }
    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        int m0(); int m1(); int m2(); int m3(); int m4(); int m5(); int m6(); int m7(); int m8(); int m9(); int m10();
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    static readonly Guid IID_IAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
    // Standard Windows MMDevice Audio Capture endpoint ID prefix (not a personal identifier)
    const string CapturePrefix = "{0.0.1.00000000}.";
    const string MicMuteFile = "mic.mute";
    const string MicPauseFile = "mic.paused";
    const string QemuBindLockFile = "mic.qemu-bind.lock";
    const string LegacyMicRestoreFile = "mic.restore";
    static IMMDeviceEnumeratorCom audio;

    static AudioSettings A { get { return MoonPairConfig.Current != null ? MoonPairConfig.Current.audio : null; } }

    static string ResolveMicBridgeExe()
    {
        if (A == null || string.IsNullOrWhiteSpace(A.micBridgeExePath)) return "";
        return System.IO.Path.IsPathRooted(A.micBridgeExePath)
            ? A.micBridgeExePath
            : System.IO.Path.GetFullPath(System.IO.Path.Combine(root, A.micBridgeExePath));
    }

    static void EnsureAudio()
    {
        if (audio == null) audio = (IMMDeviceEnumeratorCom)new MM();
    }

    static bool Active(string id)
    {
        if (string.IsNullOrEmpty(id) || !id.StartsWith("{0.0.1.")) return false;
        try
        {
            EnsureAudio();
            IMMDeviceCom d; audio.Get(id, out d);
            int state; d.State(out state);
            Marshal.ReleaseComObject(d);
            return state == 1;
        }
        catch { return false; }
    }

    static string[] Defaults()
    {
        EnsureAudio();
        return Enumerable.Range(0, 3).Select(i =>
        {
            try
            {
                IMMDeviceCom d; audio.Default(1, i, out d);
                string id; d.Id(out id);
                Marshal.ReleaseComObject(d);
                return id ?? "";
            }
            catch { return ""; }
        }).ToArray();
    }

    static bool SetAllCaptureRoles(string targetId)
    {
        if (string.IsNullOrEmpty(targetId) || !Active(targetId)) return false;
        string[] cur = Defaults();
        var pol = (Policy)new PC();
        for (int i = 0; i < 3; i++)
        {
            if (cur[i] != targetId) pol.SetDefaultEndpoint(targetId, i);
        }
        Marshal.ReleaseComObject(pol);
        return Defaults().All(x => x == targetId);
    }

    static bool TryGetMute(string id, out bool muted)
    {
        muted = false;
        if (!Active(id)) return false;
        try
        {
            EnsureAudio();
            IMMDeviceCom d; audio.Get(id, out d);
            Guid iid = IID_IAudioEndpointVolume;
            object obj;
            int hr = d.Activate(ref iid, 23, IntPtr.Zero, out obj);
            Marshal.ReleaseComObject(d);
            if (hr != 0 || obj == null) return false;
            var vol = (IAudioEndpointVolume)obj;
            hr = vol.GetMute(out muted);
            Marshal.ReleaseComObject(vol);
            return hr == 0;
        }
        catch { return false; }
    }

    static bool TrySetMute(string id, bool mute)
    {
        if (!Active(id)) return false;
        try
        {
            EnsureAudio();
            IMMDeviceCom d; audio.Get(id, out d);
            Guid iid = IID_IAudioEndpointVolume;
            object obj;
            int hr = d.Activate(ref iid, 23, IntPtr.Zero, out obj);
            Marshal.ReleaseComObject(d);
            if (hr != 0 || obj == null) return false;
            var vol = (IAudioEndpointVolume)obj;
            Guid ctx = Guid.Empty;
            hr = vol.SetMute(mute, ref ctx);
            Marshal.ReleaseComObject(vol);
            return hr == 0;
        }
        catch { return false; }
    }

    static string GetEndpointLabel(string id)
    {
        if (string.IsNullOrEmpty(id) || !id.StartsWith(CapturePrefix)) return "";
        string sub = id.Substring(CapturePrefix.Length);
        try
        {
            using (var p = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\" + sub + @"\Properties"))
            {
                if (p == null) return "";
                return (p.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6", "") as string) ?? "";
            }
        }
        catch { return ""; }
    }

    static bool IsVirtualMicLabel(string label)
    {
        if (string.IsNullOrEmpty(label)) return false;
        string s = label.ToLowerInvariant();
        return s.Contains("sunshine virtual microphone")
            || s.Contains("todesk")
            || s.Contains("steam streaming")
            || s.Contains("virtual audio")
            || s.Contains("vb-audio")
            || s.Contains("cable output")
            || s.Contains("nvidia");
    }

    static string FindActiveCaptureByPredicate(Func<string, string, bool> match)
    {
        try
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture"))
            {
                if (k == null) return null;
                foreach (string sub in k.GetSubKeyNames())
                {
                    using (var p = k.OpenSubKey(sub + @"\Properties"))
                    {
                        if (p == null) continue;
                        string label = (p.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6", "") as string) ?? "";
                        string desc = (p.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2", "") as string) ?? "";
                        string id = CapturePrefix + sub;
                        if (match(label, desc) && Active(id)) return id;
                    }
                }
            }
        }
        catch { }
        return null;
    }

    static void DiscoverAudioEndpoints()
    {
        Console.WriteLine("AUDIO CAPTURE ENDPOINTS (Active):");
        try
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture"))
            {
                if (k == null) return;
                foreach (string sub in k.GetSubKeyNames())
                {
                    string id = CapturePrefix + sub;
                    if (!Active(id)) continue;
                    using (var p = k.OpenSubKey(sub + @"\Properties"))
                    {
                        if (p == null) continue;
                        string label = (p.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6", "") as string) ?? "";
                        string desc = (p.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2", "") as string) ?? "";
                        Console.WriteLine("  - label=\"" + label + "\" desc=\"" + desc + "\"");
                    }
                }
            }
        }
        catch (Exception e) { Console.WriteLine("  (enumeration error: " + e.Message + ")"); }
    }

    static string cachedSunMicId = null;
    static DateTime nextSunScanUtc = DateTime.MinValue;
    static string cachedPhysicalId = null;
    static DateTime nextPhysicalScanUtc = DateTime.MinValue;
    static string cachedCableOutId = null;
    static DateTime nextCableScanUtc = DateTime.MinValue;

    static string Target()
    {
        if (A == null || string.IsNullOrWhiteSpace(A.virtualMicPattern)) return null;
        DateTime now = DateTime.UtcNow;
        if (cachedSunMicId != null && now < nextSunScanUtc && Active(cachedSunMicId)) return cachedSunMicId;
        string pat = A.virtualMicPattern;
        cachedSunMicId = FindActiveCaptureByPredicate((label, desc) =>
            label.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0);
        nextSunScanUtc = now.AddSeconds(cachedSunMicId != null ? 30.0 : 2.0);
        return cachedSunMicId;
    }

    static string FindPhysicalMic()
    {
        if (A == null || string.IsNullOrWhiteSpace(A.physicalMicPattern)) return null;
        DateTime now = DateTime.UtcNow;
        if (cachedPhysicalId != null && now < nextPhysicalScanUtc && Active(cachedPhysicalId)) return cachedPhysicalId;
        string pat = A.physicalMicPattern;
        cachedPhysicalId = FindActiveCaptureByPredicate((label, desc) =>
            label.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0);
        nextPhysicalScanUtc = now.AddSeconds(cachedPhysicalId != null ? 30.0 : 2.0);
        return cachedPhysicalId;
    }

    static string FindCableOutputMic()
    {
        if (A == null || string.IsNullOrWhiteSpace(A.bridgeDevicePattern)) return null;
        DateTime now = DateTime.UtcNow;
        if (cachedCableOutId != null && now < nextCableScanUtc && Active(cachedCableOutId)) return cachedCableOutId;
        string pat = A.bridgeDevicePattern;
        cachedCableOutId = FindActiveCaptureByPredicate((label, desc) =>
            label.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0);
        nextCableScanUtc = now.AddSeconds(cachedCableOutId != null ? 30.0 : 5.0);
        return cachedCableOutId;
    }

    static bool IsQemuBindLockActive()
    {
        if (!File.Exists(QemuBindLockFile)) return false;
        try
        {
            var parts = File.ReadAllText(QemuBindLockFile).Trim().Split('|');
            long expTicks;
            if (parts.Length >= 1 && long.TryParse(parts[0], out expTicks))
            {
                if (DateTime.UtcNow.Ticks < expTicks) return true;
            }
            File.Delete(QemuBindLockFile);
            Log("mic qemu-bind: stale lock expired -> cleaned");
        }
        catch
        {
            try { File.Delete(QemuBindLockFile); } catch { }
        }
        return false;
    }

    static void StartQemuMicBind()
    {
        try
        {
            string bridgeExe = ResolveMicBridgeExe();
            string cableOut = (!string.IsNullOrEmpty(bridgeExe) && File.Exists(bridgeExe)) ? FindCableOutputMic() : null;
            if (cableOut == null)
            {
                Log("mic qemu-bind: skipped (bridge device or MicBridge unavailable)");
                return;
            }
            EnsureMicBridgeRunning();
            long expTicks = DateTime.UtcNow.AddSeconds(20).Ticks;
            File.WriteAllText(QemuBindLockFile, expTicks + "|" + System.Diagnostics.Process.GetCurrentProcess().Id);
            bool ok = SetAllCaptureRoles(cableOut);
            Log("mic qemu-bind: locked & enforced bridge device=" + ok + " (ttl=20s)");
        }
        catch (Exception e)
        {
            Log("mic qemu-bind err " + e.Message);
        }
    }

    static void ReleaseQemuMicBind()
    {
        try
        {
            if (File.Exists(QemuBindLockFile))
            {
                File.Delete(QemuBindLockFile);
                Log("mic qemu-bind: released");
            }
        }
        catch (Exception e)
        {
            Log("mic qemu-bind release err " + e.Message);
        }
    }

    static void EnsureMicBridgeRunning()
    {
        try
        {
            string bridgeExe = ResolveMicBridgeExe();
            if (string.IsNullOrEmpty(bridgeExe) || !File.Exists(bridgeExe)) return;
            if (System.Diagnostics.Process.GetProcessesByName("MicBridge").Length > 0) return;
            var psi = new System.Diagnostics.ProcessStartInfo(bridgeExe)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
            };
            System.Diagnostics.Process.Start(psi);
            Log("mic solo: launched MicBridge.exe for virtual audio bus");
        }
        catch (Exception e) { Log("mic solo: launch MicBridge err " + e.Message); }
    }

    static string FindFallbackPhysicalMic()
    {
        string primaryPat = A != null ? (A.physicalMicPattern ?? "") : "";
        return FindActiveCaptureByPredicate((label, desc) =>
        {
            if (IsVirtualMicLabel(label)) return false;
            if (!string.IsNullOrEmpty(primaryPat) && label.IndexOf(primaryPat, StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (desc.IndexOf("Stereo Mix", StringComparison.OrdinalIgnoreCase) >= 0 || desc.IndexOf("AUX", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            return desc.IndexOf("Microphone", StringComparison.OrdinalIgnoreCase) >= 0
                || desc.IndexOf("Mic", StringComparison.OrdinalIgnoreCase) >= 0;
        });
    }

    static void NotifyAsync(string title, string message)
    {
        try
        {
            var t = new Thread(() =>
            {
                try
                {
                    using (var ni = new NotifyIcon())
                    {
                        ni.Icon = SystemIcons.Warning;
                        ni.Visible = true;
                        ni.BalloonTipIcon = ToolTipIcon.Warning;
                        ni.BalloonTipTitle = title;
                        ni.BalloonTipText = message;
                        ni.ShowBalloonTip(7000);
                        Thread.Sleep(7500);
                        ni.Visible = false;
                    }
                }
                catch { }
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
        catch { }
    }

    static void EnsurePhysicalMutedForSolo(string sessionGuid)
    {
        string phys = FindPhysicalMic();
        if (phys == null) return;
        if (File.Exists(MicMuteFile))
        {
            var parts = File.ReadAllText(MicMuteFile).Trim().Split('|');
            if (parts.Length == 3 && parts[2] == sessionGuid) return;
            if (parts.Length == 3)
            {
                File.WriteAllText(MicMuteFile, phys + "|" + parts[1] + "|" + sessionGuid);
                if (parts[1] == "0") TrySetMute(phys, true);
                return;
            }
        }
        bool alreadyMuted;
        if (!TryGetMute(phys, out alreadyMuted)) return;
        File.WriteAllText(MicMuteFile, phys + "|" + (alreadyMuted ? "1" : "0") + "|" + sessionGuid);
        if (!alreadyMuted)
        {
            if (TrySetMute(phys, true)) Log("mic solo: temporarily muted primary physical mic (origMuted=0)");
        }
        else
        {
            Log("mic solo: primary physical mic already muted by user (origMuted=1), preserving");
        }
    }

    static void RestorePhysicalMuteIfOwned(string why)
    {
        if (!File.Exists(MicMuteFile)) return;
        try
        {
            var parts = File.ReadAllText(MicMuteFile).Trim().Split('|');
            if (parts.Length != 3) { File.Delete(MicMuteFile); return; }
            bool origMuted = (parts[1] == "1");
            if (origMuted)
            {
                File.Delete(MicMuteFile);
                Log("mic mute restore: preserved user manual mute (" + why + ")");
                return;
            }
            string phys = Active(parts[0]) ? parts[0] : FindPhysicalMic();
            if (phys == null) return;
            if (TrySetMute(phys, false))
            {
                File.Delete(MicMuteFile);
                Log("mic mute restore: primary physical mic unmuted (" + why + ")");
            }
        }
        catch (Exception e)
        {
            Log("mic mute restore err " + e.HResult);
        }
    }

    static void MicStartupRecovery()
    {
        if (A == null || !A.enabled) return;
        try
        {
            if (File.Exists(LegacyMicRestoreFile)) File.Delete(LegacyMicRestoreFile);
            if (File.Exists(MicPauseFile)) return;
            string r = Request();
            bool inLiveSolo = r.StartsWith("solo|") && Live();
            if (!inLiveSolo)
            {
                RestorePhysicalMuteIfOwned("startup recovery");
                string phys = FindPhysicalMic();
                if (phys != null)
                {
                    string[] cur = Defaults();
                    if (cur.Any(x => IsVirtualMicLabel(GetEndpointLabel(x)) || !Active(x)))
                    {
                        if (SetAllCaptureRoles(phys)) Log("mic startup recovery: restored primary physical mic on all 3 roles");
                    }
                }
            }
        }
        catch (Exception e) { Log("mic startup recovery err " + e.HResult); }
    }

    static DateTime nextAudio;
    static string lastMicStateKey = "";
    static DateTime soloStartUtc = DateTime.MinValue;
    static DateTime soloSunReadyUtc = DateTime.MinValue;
    static string lastSunTarget = null;
    static bool soloAlerted = false;
    static bool unpluggedAlerted = false;
    static bool wasPaused = false;
    static DateTime mismatchSinceUtc = DateTime.MinValue;
    static DateTime retryWindowStartUtc = DateTime.MinValue;
    static int retryCountInWindow = 0;

    static bool CanApplyDebouncedCorrection(bool immediate)
    {
        DateTime now = DateTime.UtcNow;
        if (!immediate)
        {
            if (mismatchSinceUtc == DateTime.MinValue)
            {
                mismatchSinceUtc = now;
                return false;
            }
            if ((now - mismatchSinceUtc).TotalSeconds < 2.0) return false;
        }
        if (retryWindowStartUtc == DateTime.MinValue || (now - retryWindowStartUtc).TotalSeconds >= 20.0)
        {
            retryWindowStartUtc = now;
            retryCountInWindow = 0;
        }
        if (retryCountInWindow >= 3) return false;
        retryCountInWindow++;
        mismatchSinceUtc = DateTime.MinValue;
        return true;
    }

    static void Mic(string reqRaw, bool live)
    {
        if (A == null || !A.enabled) return;

        string mode = "";
        string guid = "";
        if (!string.IsNullOrEmpty(reqRaw))
        {
            var parts = reqRaw.Split('|');
            if (parts.Length >= 4) { mode = parts[0]; guid = parts[3]; }
        }

        bool wantSolo = (mode == "solo" && live);
        string stateKey = wantSolo ? ("solo|" + guid) : (mode == "extend" && live ? ("extend|" + guid) : "idle");
        bool stateChanged = (stateKey != lastMicStateKey);

        if (!stateChanged && DateTime.UtcNow < nextAudio && !File.Exists(QemuBindLockFile)) return;
        nextAudio = DateTime.UtcNow.AddMilliseconds(1500);
        try
        {
            if (File.Exists(LegacyMicRestoreFile)) { try { File.Delete(LegacyMicRestoreFile); } catch { } }

            if (stateChanged)
            {
                if ((mode == "solo" || mode == "extend") && live && File.Exists(MicPauseFile))
                {
                    try { File.Delete(MicPauseFile); Log("mic auto-management AUTO-RESUMED on new session " + stateKey); } catch { }
                }
                lastMicStateKey = stateKey;
                soloStartUtc = DateTime.UtcNow;
                soloSunReadyUtc = DateTime.MinValue;
                lastSunTarget = null;
                soloAlerted = false;
                unpluggedAlerted = false;
                mismatchSinceUtc = DateTime.MinValue;
                retryWindowStartUtc = DateTime.MinValue;
                retryCountInWindow = 0;
                nextSunScanUtc = DateTime.MinValue;
                nextPhysicalScanUtc = DateTime.MinValue;
                Log("mic state -> " + stateKey);
            }

            bool paused = File.Exists(MicPauseFile);
            if (paused)
            {
                if (!wasPaused) { wasPaused = true; Log("mic auto-management PAUSED (debug mode)"); }
                return;
            }
            else if (wasPaused)
            {
                wasPaused = false;
                mismatchSinceUtc = DateTime.MinValue;
                retryCountInWindow = 0;
                Log("mic auto-management RESUMED");
            }

            if (IsQemuBindLockActive())
            {
                if (wantSolo) EnsurePhysicalMutedForSolo(guid);
                string bridgeExe = ResolveMicBridgeExe();
                string cableLock = (!string.IsNullOrEmpty(bridgeExe) && File.Exists(bridgeExe)) ? FindCableOutputMic() : null;
                if (cableLock != null)
                {
                    EnsureMicBridgeRunning();
                    if (!Defaults().All(x => x == cableLock)) SetAllCaptureRoles(cableLock);
                }
                return;
            }

            if (wantSolo)
            {
                EnsurePhysicalMutedForSolo(guid);

                string sunMic = Target();
                if (sunMic != null)
                {
                    if (lastSunTarget != sunMic)
                    {
                        lastSunTarget = sunMic;
                        soloSunReadyUtc = DateTime.UtcNow.AddSeconds(2);
                        return;
                    }
                    if (DateTime.UtcNow < soloSunReadyUtc) return;
                    if (Request() != reqRaw || !Live()) return;
                    string bridgeExe = ResolveMicBridgeExe();
                    string cableOut = (!string.IsNullOrEmpty(bridgeExe) && File.Exists(bridgeExe)) ? FindCableOutputMic() : null;
                    string soloTarget = cableOut ?? sunMic;
                    if (cableOut != null) EnsureMicBridgeRunning();
                    string[] cur = Defaults();
                    if (cur.All(x => x == soloTarget))
                    {
                        mismatchSinceUtc = DateTime.MinValue;
                        nextAudio = DateTime.UtcNow.AddMilliseconds(4000);
                        return;
                    }
                    if (CanApplyDebouncedCorrection(stateChanged))
                    {
                        if (SetAllCaptureRoles(soloTarget))
                            Log("mic solo: default enforced -> " + (cableOut != null ? "Bridge virtual bus" : "Virtual stream microphone"));
                    }
                }
                else
                {
                    lastSunTarget = null;
                    if (!soloAlerted && (DateTime.UtcNow - soloStartUtc).TotalSeconds >= 12)
                    {
                        if (Request() != reqRaw || !Live()) return;
                        soloAlerted = true;
                        Log("mic solo ALERT: virtual stream microphone not detected after 12s; physical mic muted, not falling back");
                        NotifyAsync("MoonPair Microphone Alert", "Remote microphone not detected in solo mode. Local physical microphone remains muted for privacy.");
                    }
                }
                return;
            }

            RestorePhysicalMuteIfOwned(stateKey);

            string phys = FindPhysicalMic();
            string[] curDefs = Defaults();

            if (phys != null)
            {
                unpluggedAlerted = false;
                if (curDefs.All(x => x == phys))
                {
                    mismatchSinceUtc = DateTime.MinValue;
                    nextAudio = DateTime.UtcNow.AddMilliseconds(4000);
                    return;
                }
                if (CanApplyDebouncedCorrection(stateChanged))
                {
                    if (SetAllCaptureRoles(phys)) Log("mic local: primary physical mic default enforced (all 3 roles)");
                }
            }
            else
            {
                string fallback = FindFallbackPhysicalMic();
                if (fallback != null)
                {
                    unpluggedAlerted = false;
                    if (curDefs.All(x => x == fallback))
                    {
                        mismatchSinceUtc = DateTime.MinValue;
                        return;
                    }
                    if (CanApplyDebouncedCorrection(stateChanged))
                    {
                        if (SetAllCaptureRoles(fallback)) Log("mic local: fallback physical mic enforced");
                    }
                }
                else if (!unpluggedAlerted)
                {
                    unpluggedAlerted = true;
                    Log("mic local ALERT: primary physical mic unplugged and no active fallback physical mic available");
                    NotifyAsync("MoonPair Microphone Alert", "Primary physical microphone is unplugged and no fallback microphone is active.");
                }
            }
        }
        catch (Exception e)
        {
            Log("mic err " + e.HResult);
            nextAudio = DateTime.UtcNow.AddSeconds(5);
        }
    }

    static void PrintMicStatus()
    {
        string[] defs = Defaults();
        string phys = FindPhysicalMic();
        string sun = Target();
        string fb = FindFallbackPhysicalMic();
        bool pMuted = false; bool pHasMute = (phys != null && TryGetMute(phys, out pMuted));
        string report = string.Format(
            "Enabled={13}\r\nPaused={0}\r\nQemuBindLock={12}\r\nRole0(Console)={1} [{2}]\r\nRole1(Multimedia)={3} [{4}]\r\nRole2(Comm)={5} [{6}]\r\nPrimaryPhysicalMic={7} (muted={8})\r\nVirtualMic={9}\r\nFallbackPhysical={10}\r\nMicMuteFile={11}",
            File.Exists(MicPauseFile),
            defs[0], GetEndpointLabel(defs[0]),
            defs[1], GetEndpointLabel(defs[1]),
            defs[2], GetEndpointLabel(defs[2]),
            phys ?? "NONE", pHasMute ? pMuted.ToString() : "N/A",
            sun ?? "NONE",
            fb ?? "NONE",
            File.Exists(MicMuteFile) ? File.ReadAllText(MicMuteFile).Trim() : "NONE",
            IsQemuBindLockActive(),
            A != null && A.enabled
        );
        File.WriteAllText("mic.status.txt", report);
    }
}

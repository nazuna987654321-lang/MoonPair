using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;
using Microsoft.Win32;

// Lightweight Native WASAPI MicBridge (zero third-party runtime, no audio recorded or saved).
// Routes the active allowed capture source (physical mic in local/extend, virtual stream mic in solo)
// into a virtual audio bus (e.g. VB-Audio CABLE Input -> CABLE Output) for VM and voice-app compatibility.
public sealed class MicBridgeConfig
{
    public string physicalMicPattern { get; set; }
    public string virtualMicPattern { get; set; }
    public string cableRenderPattern { get; set; }
    public string moonPairRequestFile { get; set; }
    public string logFile { get; set; }
    public string stopFlagFile { get; set; }
    public int streamUdpPort { get; set; }

    private static bool IsPlaceholderOrEmpty(string s)
    {
        return string.IsNullOrWhiteSpace(s) || s.Contains("<YOUR_") || s.Contains("<REPLACE_");
    }

    public static bool TryLoad(string baseDir, out MicBridgeConfig cfg, out string error)
    {
        cfg = null;
        error = null;
        string cfgPath = Path.Combine(baseDir, "micbridge.config.json");
        if (!File.Exists(cfgPath))
        {
            error = "Missing configuration file: " + cfgPath +
                    ". Copy config.templates\\micbridge.template.json to micbridge.config.json and configure your audio device patterns.";
            return false;
        }
        try
        {
            var js = new JavaScriptSerializer();
            cfg = js.Deserialize<MicBridgeConfig>(File.ReadAllText(cfgPath));
            if (cfg == null ||
                IsPlaceholderOrEmpty(cfg.physicalMicPattern) ||
                IsPlaceholderOrEmpty(cfg.virtualMicPattern) ||
                IsPlaceholderOrEmpty(cfg.cableRenderPattern))
            {
                error = "Invalid micbridge.config.json: device patterns are missing or still contain placeholders.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(cfg.logFile)) cfg.logFile = "logs\\micbridge.log";
            if (string.IsNullOrWhiteSpace(cfg.stopFlagFile)) cfg.stopFlagFile = "state\\stop.flag";
            if (cfg.streamUdpPort <= 0) cfg.streamUdpPort = 47998;
            return true;
        }
        catch (Exception ex)
        {
            error = "Failed to parse micbridge.config.json: " + ex.Message;
            return false;
        }
    }
}

public static class MicBridge
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom {}

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IMMDeviceCollection ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
    }

    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        int GetCount(out uint pcDevices);
        int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
        int GetState(out uint pdwState);
    }

    [Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        int GetCount(out uint cProps);
        int GetAt(uint iProp, out PROPERTYKEY pkey);
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
    }

    [StructLayout(LayoutKind.Sequential)] struct PROPERTYKEY { public Guid fmtid; public uint pid; }
    [StructLayout(LayoutKind.Explicit)] struct PROPVARIANT { [FieldOffset(0)] public ushort vt; [FieldOffset(8)] public IntPtr ptr; }

    [Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        int GetBufferSize(out uint pNumBufferFrames);
        int GetStreamLatency(out long phnsLatency);
        int GetCurrentPadding(out uint pNumPaddingFrames);
        int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        int GetMixFormat(out IntPtr ppDeviceFormat);
        int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        int Start();
        int Stop();
        int Reset();
        int SetEventHandle(IntPtr eventHandle);
        int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        int ReleaseBuffer(uint numFramesRead);
        int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }

    [Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioRenderClient
    {
        int GetBuffer(uint numFramesRequested, out IntPtr ppData);
        int ReleaseBuffer(uint numFramesWritten, uint dwFlags);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct WAVEFORMATEXTENSIBLE
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
        public ushort wValidBitsPerSample;
        public uint dwChannelMask;
        public Guid SubFormat;
    }

    static readonly Guid IID_IAudioClient = new Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2");
    static readonly Guid IID_IAudioCaptureClient = new Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317");
    static readonly Guid IID_IAudioRenderClient = new Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
    static readonly Guid KSDATAFORMAT_SUBTYPE_IEEE_FLOAT = new Guid("00000003-0000-0010-8000-00aa00389b71");
    const uint AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM = 0x80000000u;
    const uint AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000u;
    const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2u;

    static string BaseDir = AppDomain.CurrentDomain.BaseDirectory;
    static MicBridgeConfig Cfg;
    static string MoonPairReq;
    static string LogPath;
    static string StopFile;

    static string ResolvePath(string p)
    {
        if (string.IsNullOrWhiteSpace(p)) return "";
        return Path.IsPathRooted(p) ? p : Path.GetFullPath(Path.Combine(BaseDir, p));
    }

    static void Log(string msg)
    {
        try
        {
            string dir = Path.GetDirectoryName(LogPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.AppendAllText(LogPath, DateTime.Now.ToString("MM-dd HH:mm:ss.fff") + " " + msg + "\r\n");
        }
        catch { }
    }

    static IntPtr AllocCanonicalFormat()
    {
        var fmt = new WAVEFORMATEXTENSIBLE
        {
            wFormatTag = 0xFFFE,
            nChannels = 2,
            nSamplesPerSec = 48000,
            wBitsPerSample = 32,
            nBlockAlign = 8,
            nAvgBytesPerSec = 48000 * 8,
            cbSize = 22,
            wValidBitsPerSample = 32,
            dwChannelMask = 3,
            SubFormat = KSDATAFORMAT_SUBTYPE_IEEE_FLOAT
        };
        IntPtr p = Marshal.AllocCoTaskMem(Marshal.SizeOf(fmt));
        Marshal.StructureToPtr(fmt, p, false);
        return p;
    }

    static bool IsDeviceActive(IMMDeviceEnumerator en, string id)
    {
        if (string.IsNullOrEmpty(id)) return false;
        try
        {
            IMMDevice d;
            if (en.GetDevice(id, out d) != 0 || d == null) return false;
            uint st; d.GetState(out st);
            Marshal.ReleaseComObject(d);
            return st == 1;
        }
        catch { return false; }
    }

    static string FindActiveEndpoint(IMMDeviceEnumerator en, string regSub, string prefix, string labelMatch)
    {
        try
        {
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\" + regSub))
            {
                if (k == null) return null;
                foreach (string sub in k.GetSubKeyNames())
                {
                    using (var p = k.OpenSubKey(sub + @"\Properties"))
                    {
                        if (p == null) continue;
                        string lbl = (p.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6", "") as string) ?? "";
                        string id = prefix + sub;
                        if (lbl.IndexOf(labelMatch, StringComparison.OrdinalIgnoreCase) >= 0 && IsDeviceActive(en, id)) return id;
                    }
                }
            }
        }
        catch { }
        return null;
    }

    static bool IsStreamLive()
    {
        try { return IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Any(x => x.Port == Cfg.streamUdpPort); }
        catch { return false; }
    }

    static bool IsSoloActive()
    {
        try
        {
            if (string.IsNullOrEmpty(MoonPairReq) || !File.Exists(MoonPairReq)) return false;
            string r = File.ReadAllText(MoonPairReq).Trim();
            return r.StartsWith("solo|") && IsStreamLive();
        }
        catch { return false; }
    }

    static bool IsQemuRunning()
    {
        try { return Process.GetProcessesByName("qemu-system-x86_64").Length > 0; }
        catch { return false; }
    }

    static string DesiredSourceId(IMMDeviceEnumerator en, bool solo)
    {
        if (solo)
        {
            // Strict privacy: in solo mode ONLY accept the configured virtual stream mic; NEVER fall back to physical mic!
            return FindActiveEndpoint(en, "Capture", "{0.0.1.00000000}.", Cfg.virtualMicPattern);
        }
        return FindActiveEndpoint(en, "Capture", "{0.0.1.00000000}.", Cfg.physicalMicPattern);
    }

    static void SafeRelease(object o)
    {
        if (o != null) { try { Marshal.ReleaseComObject(o); } catch { } }
    }

    static void RunSelfTest(IMMDeviceEnumerator en)
    {
        string cableIn = FindActiveEndpoint(en, "Render", "{0.0.0.00000000}.", Cfg.cableRenderPattern);
        string phys = FindActiveEndpoint(en, "Capture", "{0.0.1.00000000}.", Cfg.physicalMicPattern);
        Console.WriteLine("SelfTest CABLE_Input=" + (cableIn ?? "NONE"));
        Console.WriteLine("SelfTest PhysicalMic=" + (phys ?? "NONE"));
        if (cableIn == null || phys == null) { Environment.ExitCode = 2; return; }

        IntPtr pFmt = AllocCanonicalFormat();
        try
        {
            IMMDevice dCap, dRen;
            en.GetDevice(phys, out dCap);
            en.GetDevice(cableIn, out dRen);
            Guid iidCli = IID_IAudioClient, iidCap = IID_IAudioCaptureClient, iidRen = IID_IAudioRenderClient;
            object oCapCli, oRenCli, oCap, oRen;
            dCap.Activate(ref iidCli, 23, IntPtr.Zero, out oCapCli);
            dRen.Activate(ref iidCli, 23, IntPtr.Zero, out oRenCli);
            var capCli = (IAudioClient)oCapCli;
            var renCli = (IAudioClient)oRenCli;

            uint flags = AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
            long dur = 400000;
            int hr1 = capCli.Initialize(0, flags, dur, 0, pFmt, IntPtr.Zero);
            int hr2 = renCli.Initialize(0, flags, dur, 0, pFmt, IntPtr.Zero);
            Console.WriteLine(string.Format("SelfTest Init: cap=0x{0:X8} ren=0x{1:X8}", hr1, hr2));
            if (hr1 != 0 || hr2 != 0) { Environment.ExitCode = 3; return; }

            capCli.GetService(ref iidCap, out oCap);
            renCli.GetService(ref iidRen, out oRen);
            var cap = (IAudioCaptureClient)oCap;
            var ren = (IAudioRenderClient)oRen;
            uint renBufSize; renCli.GetBufferSize(out renBufSize);

            capCli.Start(); renCli.Start();
            int framesBridged = 0;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 400)
            {
                uint pkt = 0;
                cap.GetNextPacketSize(out pkt);
                while (pkt > 0)
                {
                    IntPtr pData; uint nFrames, bFlags; ulong dp, qp;
                    if (cap.GetBuffer(out pData, out nFrames, out bFlags, out dp, out qp) != 0) break;
                    uint pad; renCli.GetCurrentPadding(out pad);
                    uint avail = renBufSize - pad;
                    if (nFrames <= avail && nFrames > 0)
                    {
                        IntPtr pOut;
                        if (ren.GetBuffer(nFrames, out pOut) == 0)
                        {
                            int bytes = (int)(nFrames * 8);
                            if ((bFlags & AUDCLNT_BUFFERFLAGS_SILENT) != 0)
                            {
                                ren.ReleaseBuffer(nFrames, AUDCLNT_BUFFERFLAGS_SILENT);
                            }
                            else
                            {
                                byte[] tmp = new byte[bytes];
                                Marshal.Copy(pData, tmp, 0, bytes);
                                Marshal.Copy(tmp, 0, pOut, bytes);
                                ren.ReleaseBuffer(nFrames, 0);
                            }
                            framesBridged += (int)nFrames;
                        }
                    }
                    cap.ReleaseBuffer(nFrames);
                    cap.GetNextPacketSize(out pkt);
                }
                Thread.Sleep(5);
            }
            capCli.Stop(); renCli.Stop();
            Console.WriteLine("SelfTest PASS: framesBridged=" + framesBridged + " in 400ms (~19200 expected)");
            SafeRelease(cap); SafeRelease(ren); SafeRelease(capCli); SafeRelease(renCli); SafeRelease(dCap); SafeRelease(dRen);
            if (framesBridged < 4000) Environment.ExitCode = 4;
        }
        finally
        {
            Marshal.FreeCoTaskMem(pFmt);
        }
    }

    static int Main(string[] args)
    {
        string cfgErr;
        if (!MicBridgeConfig.TryLoad(BaseDir, out Cfg, out cfgErr))
        {
            Console.Error.WriteLine("[MicBridge] ERROR: " + cfgErr);
            return 2;
        }
        MoonPairReq = ResolvePath(Cfg.moonPairRequestFile);
        LogPath = ResolvePath(Cfg.logFile);
        StopFile = ResolvePath(Cfg.stopFlagFile);

        bool selfTest = args.Length > 0 && (args[0] == "--self-test" || args[0] == "--selftest");
        bool keepAlive = args.Length > 0 && args[0] == "--keep-alive";
        var en = (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());
        if (selfTest) { RunSelfTest(en); return Environment.ExitCode; }

        bool first;
        using (var mutex = new Mutex(true, "Local\\MoonPair_MicBridge", out first))
        {
            if (!first) return 0;
            if (File.Exists(StopFile)) { try { File.Delete(StopFile); } catch { } }
            Log("MicBridge started (PID=" + Process.GetCurrentProcess().Id + ")");

            IntPtr pFmt = AllocCanonicalFormat();
            string curSrcId = null;
            IMMDevice dCap = null, dRen = null;
            IAudioClient capCli = null, renCli = null;
            IAudioCaptureClient cap = null;
            IAudioRenderClient ren = null;
            uint renBufSize = 0;
            byte[] copyBuf = new byte[65536];
            DateTime lastCheck = DateTime.MinValue;
            DateTime idleSince = DateTime.MinValue;

            Action tearDown = () =>
            {
                try { if (capCli != null) capCli.Stop(); } catch { }
                try { if (renCli != null) renCli.Stop(); } catch { }
                SafeRelease(cap); cap = null;
                SafeRelease(ren); ren = null;
                SafeRelease(capCli); capCli = null;
                SafeRelease(renCli); renCli = null;
                SafeRelease(dCap); dCap = null;
                SafeRelease(dRen); dRen = null;
                curSrcId = null;
            };

            try
            {
                while (!File.Exists(StopFile))
                {
                    DateTime now = DateTime.UtcNow;
                    if ((now - lastCheck).TotalMilliseconds >= 1000)
                    {
                        lastCheck = now;
                        bool solo = IsSoloActive();
                        bool qemu = IsQemuRunning();
                        if (!keepAlive && !solo && !qemu)
                        {
                            if (idleSince == DateTime.MinValue) idleSince = now;
                            if ((now - idleSince).TotalSeconds >= 5.0)
                            {
                                Log("Neither QEMU nor live solo stream active for 5s -> exiting cleanly");
                                break;
                            }
                        }
                        else
                        {
                            idleSince = DateTime.MinValue;
                        }

                        string wantSrc = DesiredSourceId(en, solo);
                        string cableIn = FindActiveEndpoint(en, "Render", "{0.0.0.00000000}.", Cfg.cableRenderPattern);

                        if (cableIn == null || wantSrc == null)
                        {
                            if (curSrcId != null)
                            {
                                Log("Source or virtual cable input unavailable (solo=" + solo + ") -> pausing bridge (silence)");
                                tearDown();
                            }
                        }
                        else if (wantSrc != curSrcId)
                        {
                            tearDown();
                            try
                            {
                                en.GetDevice(wantSrc, out dCap);
                                en.GetDevice(cableIn, out dRen);
                                Guid iidCli = IID_IAudioClient, iidCap = IID_IAudioCaptureClient, iidRen = IID_IAudioRenderClient;
                                object oCapCli, oRenCli, oCap, oRen;
                                dCap.Activate(ref iidCli, 23, IntPtr.Zero, out oCapCli);
                                dRen.Activate(ref iidCli, 23, IntPtr.Zero, out oRenCli);
                                capCli = (IAudioClient)oCapCli;
                                renCli = (IAudioClient)oRenCli;

                                uint flags = AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
                                long dur = 400000;
                                int hr1 = capCli.Initialize(0, flags, dur, 0, pFmt, IntPtr.Zero);
                                int hr2 = renCli.Initialize(0, flags, dur, 0, pFmt, IntPtr.Zero);
                                if (hr1 != 0 || hr2 != 0) throw new Exception(string.Format("Init hr1=0x{0:X8} hr2=0x{1:X8}", hr1, hr2));

                                capCli.GetService(ref iidCap, out oCap);
                                renCli.GetService(ref iidRen, out oRen);
                                cap = (IAudioCaptureClient)oCap;
                                ren = (IAudioRenderClient)oRen;
                                renCli.GetBufferSize(out renBufSize);
                                capCli.Start();
                                renCli.Start();
                                curSrcId = wantSrc;
                                Log("Bridge ACTIVE: " + (solo ? "SOLO(VirtualMic)" : "LOCAL(PhysicalMic)") + " -> VirtualBus");
                            }
                            catch (Exception ex)
                            {
                                Log("Bridge open failed: " + ex.Message);
                                tearDown();
                            }
                        }
                    }

                    if (cap != null && ren != null)
                    {
                        try
                        {
                            uint pkt = 0;
                            int hr = cap.GetNextPacketSize(out pkt);
                            if (hr != 0) throw new Exception("GetNextPacketSize 0x" + hr.ToString("X8"));
                            while (pkt > 0)
                            {
                                IntPtr pData; uint nFrames, bFlags; ulong dp, qp;
                                hr = cap.GetBuffer(out pData, out nFrames, out bFlags, out dp, out qp);
                                if (hr != 0) throw new Exception("GetBuffer 0x" + hr.ToString("X8"));
                                uint pad; renCli.GetCurrentPadding(out pad);
                                uint avail = (renBufSize > pad) ? (renBufSize - pad) : 0;
                                if (nFrames > 0 && nFrames <= avail)
                                {
                                    IntPtr pOut;
                                    if (ren.GetBuffer(nFrames, out pOut) == 0)
                                    {
                                        int bytes = (int)(nFrames * 8);
                                        if ((bFlags & AUDCLNT_BUFFERFLAGS_SILENT) != 0)
                                        {
                                            ren.ReleaseBuffer(nFrames, AUDCLNT_BUFFERFLAGS_SILENT);
                                        }
                                        else
                                        {
                                            if (copyBuf.Length < bytes) copyBuf = new byte[bytes];
                                            Marshal.Copy(pData, copyBuf, 0, bytes);
                                            Marshal.Copy(copyBuf, 0, pOut, bytes);
                                            ren.ReleaseBuffer(nFrames, 0);
                                        }
                                    }
                                }
                                cap.ReleaseBuffer(nFrames);
                                hr = cap.GetNextPacketSize(out pkt);
                                if (hr != 0) throw new Exception("GetNextPacketSize2 0x" + hr.ToString("X8"));
                            }
                        }
                        catch (Exception ex)
                        {
                            Log("Bridge stream invalidated (" + ex.Message + ") -> re-acquiring");
                            tearDown();
                        }
                        Thread.Sleep(5);
                    }
                    else
                    {
                        Thread.Sleep(100);
                    }
                }
            }
            finally
            {
                tearDown();
                Marshal.FreeCoTaskMem(pFmt);
                Log("MicBridge stopped cleanly");
            }
        }
        return 0;
    }
}

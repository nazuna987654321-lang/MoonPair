using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace EasyTierWatchdog
{
    public sealed class WatchdogConfig
    {
        public string easyTierExe { get; set; }
        public string relayHost { get; set; }
        public int relayPort { get; set; }
        public int rpcPort { get; set; }
        public int streamUdpPort { get; set; }
        public string[] probeTargets { get; set; }
        public string defaultStrategy { get; set; }
        public Dictionary<string, string> strategyFiles { get; set; }

        private static bool IsPlaceholderOrEmpty(string s)
        {
            return string.IsNullOrWhiteSpace(s) || s.Contains("<YOUR_") || s.Contains("<REPLACE_");
        }

        public static bool TryLoad(string baseDir, out WatchdogConfig cfg, out string error)
        {
            cfg = null;
            error = null;
            string cfgPath = Path.Combine(baseDir, "watchdog.config.json");
            if (!File.Exists(cfgPath))
            {
                error = "Missing configuration file: " + cfgPath +
                        ". Copy config.templates\\watchdog.template.json to watchdog.config.json and set your relay host/port.";
                return false;
            }
            try
            {
                var js = new JavaScriptSerializer();
                cfg = js.Deserialize<WatchdogConfig>(File.ReadAllText(cfgPath));
                if (cfg == null || IsPlaceholderOrEmpty(cfg.easyTierExe) || IsPlaceholderOrEmpty(cfg.relayHost) || cfg.relayPort <= 0)
                {
                    error = "Invalid watchdog.config.json: easyTierExe, relayHost, or relayPort is missing/placeholder.";
                    return false;
                }
                if (cfg.rpcPort <= 0) cfg.rpcPort = 15888;
                if (cfg.streamUdpPort <= 0) cfg.streamUdpPort = 47998;
                if (string.IsNullOrWhiteSpace(cfg.defaultStrategy)) cfg.defaultStrategy = "B";
                if (cfg.probeTargets == null || cfg.probeTargets.Length == 0)
                {
                    cfg.probeTargets = new string[] { cfg.relayHost + ":" + cfg.relayPort };
                }
                if (cfg.strategyFiles == null) cfg.strategyFiles = new Dictionary<string, string>();
                return true;
            }
            catch (Exception ex)
            {
                error = "Failed to parse watchdog.config.json: " + ex.Message;
                return false;
            }
        }
    }

    internal sealed class NicInfo
    {
        public string Name;
        public int IfIndex;
        public string IPv4;
        public string Gateway;
        public bool InternetOk;
        public int ProbeMs;
        public string Description;
    }

    internal static class Program
    {
        private static readonly string RootDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        private static readonly string StateDir = Path.Combine(RootDir, "state");
        private static readonly string LogDir = Path.Combine(RootDir, "logs");
        private static readonly string EtOutLog = Path.Combine(LogDir, "easytier-daily.log");
        private static readonly string EtErrLog = Path.Combine(LogDir, "easytier-daily.err.log");
        private static readonly string StrategyFile = Path.Combine(StateDir, "active-strategy.txt");

        private static readonly Regex VirtualNicRegex = new Regex(
            @"Wintun|APNetwork|Tailscale|EasyTier|Hyper-V|vEthernet|VMware|VirtualBox|TAP|TUN|Loopback|ZeroTier|WireGuard|Bluetooth|Npcap|Virtual|Pseudo|KM-TEST|et_\d+",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static WatchdogConfig Cfg;
        private static string ExePath;
        private static readonly object LogLock = new object();

        private static int Main(string[] args)
        {
            string cfgErr;
            if (!WatchdogConfig.TryLoad(RootDir, out Cfg, out cfgErr))
            {
                Console.Error.WriteLine("[Watchdog] ERROR: " + cfgErr);
                return 2;
            }
            ExePath = Path.IsPathRooted(Cfg.easyTierExe)
                ? Cfg.easyTierExe
                : Path.Combine(RootDir, Cfg.easyTierExe);

            string overrideIface = "";
            bool testMode = false;
            int testDurationSec = 120;
            int pollIntervalSec = 15;
            string customStateDir = null;
            string mockChildExe = null;
            string mockChildArgs = null;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a == "--override" && i + 1 < args.Length) overrideIface = args[++i];
                else if (a == "--test-mode") testMode = true;
                else if (a == "--duration" && i + 1 < args.Length) int.TryParse(args[++i], out testDurationSec);
                else if (a == "--poll" && i + 1 < args.Length) int.TryParse(args[++i], out pollIntervalSec);
                else if (a == "--state-dir" && i + 1 < args.Length) customStateDir = args[++i];
                else if (a == "--mock-child" && i + 1 < args.Length) mockChildExe = args[++i];
                else if (a == "--mock-args" && i + 1 < args.Length) mockChildArgs = args[++i];
            }

            string effectiveStateDir = string.IsNullOrEmpty(customStateDir) ? StateDir : customStateDir;
            string effectiveLogDir = string.IsNullOrEmpty(customStateDir) ? LogDir : customStateDir;
            string effectiveWdLog = Path.Combine(effectiveLogDir, "watchdog.log");
            string effectiveStatusFile = Path.Combine(effectiveStateDir, "watchdog-status.json");
            string effectiveStoppedFlag = Path.Combine(effectiveStateDir, "stopped-by-user.flag");
            string effectivePausedFlag = Path.Combine(effectiveStateDir, "paused.flag");

            Directory.CreateDirectory(effectiveStateDir);
            Directory.CreateDirectory(effectiveLogDir);

            string mutexName = testMode
                ? "Local\\MoonPair_EasyTier_Watchdog_Test"
                : "Global\\MoonPair_EasyTier_Watchdog";
            bool createdNew = false;
            Mutex mutex = null;
            try
            {
                mutex = new Mutex(true, mutexName, out createdNew);
            }
            catch (UnauthorizedAccessException)
            {
                mutex = new Mutex(true, "Local\\MoonPair_EasyTier_Watchdog", out createdNew);
            }

            if (!createdNew)
            {
                Console.WriteLine("[Watchdog] Another watchdog instance is already running. Exiting.");
                if (mutex != null) mutex.Dispose();
                return 0;
            }

            try
            {
                RunLoop(
                    overrideIface, testMode, testDurationSec, pollIntervalSec,
                    effectiveWdLog, effectiveStatusFile, effectiveStoppedFlag, effectivePausedFlag,
                    mockChildExe, mockChildArgs);
                return 0;
            }
            finally
            {
                try { mutex.ReleaseMutex(); } catch { }
                mutex.Dispose();
            }
        }

        private static void RunLoop(
            string overrideIface, bool testMode, int testDurationSec, int pollIntervalSec,
            string wdLogPath, string statusFilePath, string stoppedFlagPath, string pausedFlagPath,
            string mockChildExe, string mockChildArgs)
        {
            int ownedPid = 0;
            DateTime ownedStart = DateTime.MinValue;
            string boundNicName = "";
            string boundNicIp = "";
            string boundNicGw = "";
            int backoffSec = 5;
            int relayDownConsec = 0;
            long prevEtBytes = 0;
            DateTime prevTickWall = DateTime.UtcNow;
            var restartTimes = new List<DateTime>();
            var runSw = Stopwatch.StartNew();

            Log(wdLogPath, "INFO", string.Format(
                "EasyTierWatchdog started (TestMode={0}, Poll={1}s, Override='{2}', MockChild={3})",
                testMode, pollIntervalSec, overrideIface, !string.IsNullOrEmpty(mockChildExe)));

            while (true)
            {
                if (testMode && runSw.Elapsed.TotalSeconds >= testDurationSec)
                {
                    Log(wdLogPath, "INFO", string.Format("TestMode duration {0}s reached. Exiting cleanly.", testDurationSec));
                    if (ownedPid > 0 && !string.IsNullOrEmpty(mockChildExe))
                    {
                        TryKillPid(ownedPid, ownedStart);
                    }
                    break;
                }

                DateTime nowUtc = DateTime.UtcNow;
                double wallDelta = (nowUtc - prevTickWall).TotalSeconds;
                prevTickWall = nowUtc;
                bool wakeDetected = wallDelta > (pollIntervalSec * 3);
                if (wakeDetected)
                {
                    Log(wdLogPath, "WARN", string.Format("System sleep/wake detected (wall jump={0:F1}s)", wallDelta));
                }

                if (File.Exists(stoppedFlagPath) || File.Exists(pausedFlagPath))
                {
                    string reason = File.Exists(stoppedFlagPath) ? "STOPPED_BY_USER" : "PAUSED";
                    WriteStatusJson(statusFilePath, nowUtc, reason, null, false, false, false, ownedPid, testMode);
                    SleepInterruptible(pollIntervalSec, testMode, runSw, testDurationSec);
                    continue;
                }

                NicInfo nic = SelectPhysicalNic(overrideIface);
                bool nicUp = nic != null;
                bool internetOk = nicUp && nic.InternetOk;
                bool relayOk = IsRelayTcpEstablished();
                bool rpcOk = IsLocalRpcListening();
                bool streamActive = IsStreamActive(pollIntervalSec, ref prevEtBytes);
                int externalEtCount = CountExternalEasyTier(ownedPid);

                string stateName = !nicUp ? "NO_PHYSICAL_NIC"
                    : !internetOk ? "NO_INTERNET"
                    : !relayOk ? "RELAY_DOWN"
                    : streamActive ? "STREAM_ACTIVE"
                    : "HEALTHY_IDLE";

                WriteStatusJson(statusFilePath, nowUtc, stateName, nic, internetOk, relayOk && rpcOk, streamActive, ownedPid, testMode);

                if (testMode && string.IsNullOrEmpty(mockChildExe))
                {
                    Log(wdLogPath, "INFO", string.Format(
                        "5-State: {0} | NIC={1}({2}) INTERNET={3} RELAY={4} RPC={5} STREAM={6} EXT_ET={7}",
                        stateName, nicUp ? nic.Name : "none", nicUp ? nic.IPv4 : "-",
                        internetOk, relayOk, rpcOk, streamActive, externalEtCount));
                    SleepInterruptible(pollIntervalSec, testMode, runSw, testDurationSec);
                    continue;
                }

                if (!string.IsNullOrEmpty(mockChildExe))
                {
                    bool mockAlive = IsPidAlive(ownedPid, ownedStart);
                    if (!mockAlive)
                    {
                        if (!internetOk)
                        {
                            Log(wdLogPath, "WARN", "MockMode: NIC/Internet unavailable, waiting backoff=" + backoffSec + "s");
                            SleepInterruptible(backoffSec, testMode, runSw, testDurationSec);
                            backoffSec = Math.Min(60, backoffSec * 2);
                            continue;
                        }
                        if (RateLimitExceeded(restartTimes, nowUtc))
                        {
                            Log(wdLogPath, "ERROR", "MockMode: Restart rate limit (5/10min) reached.");
                            SleepInterruptible(pollIntervalSec, testMode, runSw, testDurationSec);
                            continue;
                        }
                        string rsn = ownedPid == 0 ? "MOCK_INITIAL_START" : "MOCK_PROCESS_EXITED";
                        Log(wdLogPath, "INFO", string.Format("MockMode launching ({0}): {1} {2}", rsn, mockChildExe, mockChildArgs ?? ""));
                        var psi = new ProcessStartInfo(mockChildExe, mockChildArgs ?? "")
                        {
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };
                        var p = Process.Start(psi);
                        ownedPid = p.Id;
                        ownedStart = p.StartTime;
                        restartTimes.Add(nowUtc);
                        SleepInterruptible(backoffSec, testMode, runSw, testDurationSec);
                        backoffSec = Math.Min(60, backoffSec * 2);
                        continue;
                    }
                    SleepInterruptible(pollIntervalSec, testMode, runSw, testDurationSec);
                    continue;
                }

                if (externalEtCount > 0)
                {
                    Log(wdLogPath, "WARN", "External EasyTier process detected (" + externalEtCount + "); standing by to avoid conflict.");
                    SleepInterruptible(pollIntervalSec, false, runSw, testDurationSec);
                    continue;
                }

                if (!internetOk)
                {
                    Log(wdLogPath, "WARN", string.Format("NIC_UP={0} INTERNET_OK={1} — waiting {2}s before retry", nicUp, internetOk, backoffSec));
                    SleepInterruptible(backoffSec, false, runSw, testDurationSec);
                    backoffSec = Math.Min(60, backoffSec * 2);
                    continue;
                }

                bool ownedAlive = IsPidAlive(ownedPid, ownedStart);
                bool needRestart = false;
                string restartReason = "";

                if (!ownedAlive)
                {
                    needRestart = true;
                    restartReason = ownedPid == 0 ? "INITIAL_START" : "PROCESS_EXITED";
                }
                else
                {
                    bool nicChanged = !string.Equals(nic.Name, boundNicName, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(nic.IPv4, boundNicIp, StringComparison.Ordinal)
                        || !string.Equals(nic.Gateway, boundNicGw, StringComparison.Ordinal);

                    if (nicChanged)
                    {
                        if (streamActive && string.Equals(nic.Name, boundNicName, StringComparison.OrdinalIgnoreCase))
                        {
                            Log(wdLogPath, "WARN", "DHCP/GW changed during active stream; deferring restart until stream ends.");
                        }
                        else
                        {
                            needRestart = true;
                            restartReason = string.Format("NETWORK_CHANGED ({0}/{1} -> {2}/{3})", boundNicName, boundNicIp, nic.Name, nic.IPv4);
                        }
                    }
                    else if (!relayOk || !rpcOk)
                    {
                        relayDownConsec++;
                        if (relayDownConsec >= 2 && !streamActive)
                        {
                            needRestart = true;
                            restartReason = wakeDetected ? "POST_WAKE_RELAY_DOWN" : "RELAY_UNREACHABLE_2_TICKS";
                        }
                    }
                    else
                    {
                        relayDownConsec = 0;
                        backoffSec = 5;
                    }
                }

                if (needRestart)
                {
                    if (RateLimitExceeded(restartTimes, nowUtc))
                    {
                        Log(wdLogPath, "ERROR", "Restart rate limit reached (5/10min). Entering 300s cooldown.");
                        SleepInterruptible(300, false, runSw, testDurationSec);
                        continue;
                    }

                    if (ownedAlive) TryKillPid(ownedPid, ownedStart);
                    string cfgPath = GetActiveConfigPath();
                    Log(wdLogPath, "INFO", string.Format("Launching EasyTier ({0}): nic={1} ip={2} cfg={3}",
                        restartReason, nic.Name, nic.IPv4, Path.GetFileName(cfgPath)));

                    try
                    {
                        var psi = new ProcessStartInfo(ExePath,
                            string.Format("-c \"{0}\" --outbound-interface \"{1}\" --console-log-level info", cfgPath, nic.Name))
                        {
                            WorkingDirectory = RootDir,
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true
                        };
                        var proc = Process.Start(psi);
                        PumpStreamToFile(proc.StandardOutput, EtOutLog);
                        PumpStreamToFile(proc.StandardError, EtErrLog);

                        ownedPid = proc.Id;
                        ownedStart = proc.StartTime;
                        boundNicName = nic.Name;
                        boundNicIp = nic.IPv4;
                        boundNicGw = nic.Gateway;
                        relayDownConsec = 0;
                        restartTimes.Add(nowUtc);
                    }
                    catch (Exception ex)
                    {
                        Log(wdLogPath, "ERROR", "Failed to launch EasyTier: " + ex.Message);
                    }

                    SleepInterruptible(backoffSec, false, runSw, testDurationSec);
                    backoffSec = Math.Min(60, backoffSec * 2);
                    continue;
                }

                SleepInterruptible(pollIntervalSec, false, runSw, testDurationSec);
            }
        }

        private static void PumpStreamToFile(StreamReader reader, string filePath)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    using (var sw = new StreamWriter(filePath, true, Encoding.UTF8))
                    {
                        sw.AutoFlush = true;
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            sw.WriteLine(line);
                        }
                    }
                }
                catch { }
            });
        }

        private static NicInfo SelectPhysicalNic(string overrideName)
        {
            NetworkInterface[] allNics;
            try { allNics = NetworkInterface.GetAllNetworkInterfaces(); }
            catch { return null; }

            var candidates = new List<NicInfo>();
            foreach (var ni in allNics)
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;

                bool isOverride = !string.IsNullOrEmpty(overrideName);
                if (isOverride)
                {
                    if (!string.Equals(ni.Name, overrideName, StringComparison.OrdinalIgnoreCase)) continue;
                }
                else
                {
                    if (ni.NetworkInterfaceType != NetworkInterfaceType.Ethernet &&
                        ni.NetworkInterfaceType != NetworkInterfaceType.Wireless80211 &&
                        ni.NetworkInterfaceType != NetworkInterfaceType.GigabitEthernet)
                        continue;
                    if (VirtualNicRegex.IsMatch(ni.Name) || VirtualNicRegex.IsMatch(ni.Description))
                        continue;
                }

                IPInterfaceProperties props;
                try { props = ni.GetIPProperties(); } catch { continue; }
                IPv4InterfaceProperties ipv4Props = null;
                try { ipv4Props = props.GetIPv4Properties(); } catch { continue; }
                if (ipv4Props == null) continue;

                string ipv4 = null;
                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string s = ua.Address.ToString();
                    if (s.StartsWith("127.") || s.StartsWith("169.254.") || s.StartsWith("198.18.")) continue;
                    ipv4 = s;
                    break;
                }
                if (ipv4 == null) continue;

                string gw = null;
                foreach (var g in props.GatewayAddresses)
                {
                    if (g.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string s = g.Address.ToString();
                    if (s != "0.0.0.0") { gw = s; break; }
                }
                if (gw == null) continue;

                int ms = -1;
                foreach (string target in Cfg.probeTargets)
                {
                    string[] hp = target.Split(':');
                    int port;
                    if (hp.Length == 2 && int.TryParse(hp[1], out port))
                    {
                        ms = TcpProbeMs(ipv4, ipv4Props.Index, hp[0], port, 1800);
                        if (ms >= 0) break;
                    }
                }
                if (ms < 0) ms = TcpProbeMs(ipv4, ipv4Props.Index, Cfg.relayHost, Cfg.relayPort, 1800);

                candidates.Add(new NicInfo
                {
                    Name = ni.Name,
                    IfIndex = ipv4Props.Index,
                    IPv4 = ipv4,
                    Gateway = gw,
                    InternetOk = ms >= 0,
                    ProbeMs = ms >= 0 ? ms : 99999,
                    Description = ni.Description
                });
            }

            if (candidates.Count == 0) return null;
            candidates.Sort((a, b) =>
            {
                int cmp = b.InternetOk.CompareTo(a.InternetOk);
                if (cmp != 0) return cmp;
                return a.ProbeMs.CompareTo(b.ProbeMs);
            });
            return candidates[0];
        }

        private static int TcpProbeMs(string localIp, int ifIndex, string remoteIp, int remotePort, int timeoutMs)
        {
            Socket s = null;
            try
            {
                IPAddress ip;
                if (!IPAddress.TryParse(remoteIp, out ip)) return -1;
                s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                int netOrderIf = IPAddress.HostToNetworkOrder(ifIndex);
                s.SetSocketOption(SocketOptionLevel.IP, (SocketOptionName)31, BitConverter.GetBytes(netOrderIf)); // IP_UNICAST_IF
                s.Bind(new IPEndPoint(IPAddress.Parse(localIp), 0));
                var sw = Stopwatch.StartNew();
                IAsyncResult ar = s.BeginConnect(ip, remotePort, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs, false)) return -1;
                s.EndConnect(ar);
                sw.Stop();
                return (int)sw.ElapsedMilliseconds;
            }
            catch { return -1; }
            finally
            {
                if (s != null) { try { s.Close(); } catch { } }
            }
        }

        private static bool IsRelayTcpEstablished()
        {
            try
            {
                var conns = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections();
                foreach (var c in conns)
                {
                    if (c.State == TcpState.Established &&
                        c.RemoteEndPoint.Port == Cfg.relayPort &&
                        c.RemoteEndPoint.Address.ToString() == Cfg.relayHost)
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private static bool IsLocalRpcListening()
        {
            try
            {
                var listeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();
                foreach (var ep in listeners)
                {
                    if (ep.Port == Cfg.rpcPort) return true;
                }
            }
            catch { }
            return false;
        }

        private static bool IsStreamActive(int pollIntervalSec, ref long prevEtBytes)
        {
            try
            {
                var udpListeners = IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners();
                foreach (var ep in udpListeners)
                {
                    if (ep.Port == Cfg.streamUdpPort) return true;
                }
            }
            catch { }

            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.Name.StartsWith("et_", StringComparison.OrdinalIgnoreCase) && ni.OperationalStatus == OperationalStatus.Up)
                    {
                        var st = ni.GetIPv4Statistics();
                        long total = st.BytesSent + st.BytesReceived;
                        bool active = prevEtBytes > 0 && (total - prevEtBytes) > (50L * 1024L * pollIntervalSec);
                        prevEtBytes = total;
                        return active;
                    }
                }
            }
            catch { }
            return false;
        }

        private static int CountExternalEasyTier(int ownedPid)
        {
            int count = 0;
            try
            {
                foreach (var p in Process.GetProcesses())
                {
                    try
                    {
                        if (p.ProcessName.StartsWith("easytier-core", StringComparison.OrdinalIgnoreCase) && p.Id != ownedPid)
                        {
                            count++;
                        }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
            return count;
        }

        private static bool IsPidAlive(int pid, DateTime expectedStart)
        {
            if (pid <= 0) return false;
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    if (p.HasExited) return false;
                    return Math.Abs((p.StartTime - expectedStart).TotalSeconds) < 5.0;
                }
            }
            catch { return false; }
        }

        private static void TryKillPid(int pid, DateTime expectedStart)
        {
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    if (!p.HasExited && Math.Abs((p.StartTime - expectedStart).TotalSeconds) < 5.0)
                    {
                        p.Kill();
                        p.WaitForExit(3000);
                    }
                }
            }
            catch { }
        }

        private static bool RateLimitExceeded(List<DateTime> times, DateTime nowUtc)
        {
            DateTime cutoff = nowUtc.AddMinutes(-10);
            times.RemoveAll(t => t < cutoff);
            return times.Count >= 5;
        }

        private static string GetActiveConfigPath()
        {
            string code = (Cfg.defaultStrategy ?? "B").Trim().ToUpperInvariant();
            try
            {
                if (File.Exists(StrategyFile))
                {
                    string v = File.ReadAllText(StrategyFile).Trim().ToUpperInvariant();
                    if (Cfg.strategyFiles.ContainsKey(v)) code = v;
                }
            }
            catch { }
            string rel;
            if (!Cfg.strategyFiles.TryGetValue(code, out rel))
            {
                rel = "config\\strategy-b-relay.toml";
            }
            return Path.IsPathRooted(rel) ? rel : Path.Combine(RootDir, rel);
        }

        private static void WriteStatusJson(
            string path, DateTime utc, string state, NicInfo nic,
            bool internetOk, bool relayOk, bool streamActive, int ownedPid, bool testMode)
        {
            try
            {
                string json = string.Format(
                    "{{\r\n  \"timestamp\": \"{0}\",\r\n  \"state\": \"{1}\",\r\n  \"nic_up\": {2},\r\n  \"nic_name\": \"{3}\",\r\n  \"nic_ip\": \"{4}\",\r\n  \"nic_gw\": \"{5}\",\r\n  \"internet_ok\": {6},\r\n  \"relay_ok\": {7},\r\n  \"stream_active\": {8},\r\n  \"owned_pid\": {9},\r\n  \"test_mode\": {10}\r\n}}",
                    utc.ToLocalTime().ToString("o"),
                    state,
                    nic != null ? "true" : "false",
                    nic != null ? Escape(nic.Name) : "",
                    nic != null ? Escape(nic.IPv4) : "",
                    nic != null ? Escape(nic.Gateway) : "",
                    internetOk ? "true" : "false",
                    relayOk ? "true" : "false",
                    streamActive ? "true" : "false",
                    ownedPid,
                    testMode ? "true" : "false");
                File.WriteAllText(path, json, Encoding.UTF8);
            }
            catch { }
        }

        private static string Escape(string s) { return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\""); }

        private static void SleepInterruptible(int sec, bool testMode, Stopwatch sw, int maxDurationSec)
        {
            int endMs = sec * 1000;
            int slept = 0;
            while (slept < endMs)
            {
                if (testMode && sw.Elapsed.TotalSeconds >= maxDurationSec) break;
                int step = Math.Min(1000, endMs - slept);
                Thread.Sleep(step);
                slept += step;
            }
        }

        private static void Log(string logPath, string level, string msg)
        {
            string line = string.Format("[{0}] [{1}] {2}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), level, msg);
            Console.WriteLine(line);
            lock (LogLock)
            {
                try
                {
                    if (File.Exists(logPath) && new FileInfo(logPath).Length > 2 * 1024 * 1024)
                    {
                        string bak = logPath + ".1";
                        if (File.Exists(bak)) File.Delete(bak);
                        File.Move(logPath, bak);
                    }
                    File.AppendAllText(logPath, line + Environment.NewLine, Encoding.UTF8);
                }
                catch { }
            }
        }
    }
}

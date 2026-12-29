using System;
using System.IO;
using System.Web.Script.Serialization;

public sealed class DisplaySettings
{
    public string internalPanelPrefix { get; set; }
    public uint internalWidth { get; set; }
    public uint internalHeight { get; set; }
    public double internalHz { get; set; }
    public int internalScalePct { get; set; }
    public uint internalRefreshNum { get; set; }
    public uint internalRefreshDen { get; set; }

    public string virtualDisplayPrefix { get; set; }
    public string virtualDisplayName { get; set; }
    public uint virtualWidth { get; set; }
    public uint virtualHeight { get; set; }
    public double virtualHz { get; set; }
    public int virtualScalePct { get; set; }
}

public sealed class SunshineSettings
{
    public string logPath { get; set; }
    public string processName { get; set; }
    public int streamUdpPort { get; set; }
}

public sealed class AudioSettings
{
    public bool enabled { get; set; }
    public string physicalMicPattern { get; set; }
    public string virtualMicPattern { get; set; }
    public string bridgeDevicePattern { get; set; }
    public string micBridgeExePath { get; set; }
}

public sealed class MoonPairConfig
{
    public DisplaySettings display { get; set; }
    public SunshineSettings sunshine { get; set; }
    public AudioSettings audio { get; set; }

    public static MoonPairConfig Current { get; private set; }

    private static bool IsPlaceholderOrEmpty(string s)
    {
        return string.IsNullOrWhiteSpace(s) || s.Contains("<YOUR_") || s.Contains("<REPLACE_");
    }

    public static bool TryLoad(string baseDir, out string error)
    {
        error = null;
        string cfgPath = Path.Combine(baseDir, "moonpair.config.json");
        if (!File.Exists(cfgPath))
        {
            error = "Missing configuration file: " + cfgPath +
                    ". Copy config.templates\\moonpair.template.json to moonpair.config.json and run 'Pair.exe discover' to inspect your display/audio IDs.";
            return false;
        }
        try
        {
            var js = new JavaScriptSerializer();
            var cfg = js.Deserialize<MoonPairConfig>(File.ReadAllText(cfgPath));
            if (cfg == null || cfg.display == null || cfg.sunshine == null || cfg.audio == null)
            {
                error = "Invalid moonpair.config.json: missing display, sunshine, or audio section.";
                return false;
            }
            if (IsPlaceholderOrEmpty(cfg.display.internalPanelPrefix) ||
                IsPlaceholderOrEmpty(cfg.display.virtualDisplayPrefix) ||
                cfg.display.internalWidth == 0 || cfg.display.internalHeight == 0 ||
                cfg.display.virtualWidth == 0 || cfg.display.virtualHeight == 0)
            {
                error = "Incomplete display settings in moonpair.config.json (placeholder or zero dimensions). Refusing to modify display topology.";
                return false;
            }
            if (cfg.display.internalRefreshDen == 0) cfg.display.internalRefreshDen = 1;
            if (cfg.display.internalRefreshNum == 0) cfg.display.internalRefreshNum = (uint)Math.Round(cfg.display.internalHz);
            if (string.IsNullOrWhiteSpace(cfg.sunshine.processName)) cfg.sunshine.processName = "sunshine";
            if (cfg.sunshine.streamUdpPort <= 0) cfg.sunshine.streamUdpPort = 47998;
            if (cfg.audio.enabled && IsPlaceholderOrEmpty(cfg.audio.physicalMicPattern))
            {
                error = "Audio routing is enabled but audio.physicalMicPattern is unset/placeholder. Refusing to switch microphones.";
                return false;
            }
            Current = cfg;
            return true;
        }
        catch (Exception ex)
        {
            error = "Failed to parse moonpair.config.json: " + ex.Message;
            return false;
        }
    }
}

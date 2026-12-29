# Architecture Overview

MoonPair Suite separates host display/session automation, virtual audio bridging, and unattended cross-network mesh supervision into three small, zero-NuGet native C# (.NET Framework 4.8) binaries.

```mermaid
flowchart LR
    Client["Mobile Client (VoidLink / Moonlight)"]
    Mesh["EasyTier Mesh (P2P or Fixed Relay)"]
    WD["EasyTierWatchdog.exe (SYSTEM, ~16-30 MB RAM)"]
    Sun["Foundation Sunshine"]
    MP["MoonPair Pair.exe (Display + Session GUID + Smart Mic)"]
    MB["MicBridge.exe (On-demand WASAPI Forwarder)"]
    VBC["VB-CABLE (User-installed Virtual Bus)"]
    VDD["Virtual Display Driver (MTT / IDD)"]

    Client <-->|Encrypted Tunnel| Mesh
    WD -->|Auto-NIC + Health/Backoff| Mesh
    Mesh <-->|Virtual NIC 10.x.x.x| Sun
    Sun -->|prep-cmd do/undo + Session GUID| MP
    MP -->|QueryDisplayConfig / SetDisplayConfig| VDD
    MP -->|Default Mic + Physical Mic Mute| MB
    MB -->|WASAPI Capture -> Render| VBC
```

## Key Design Decisions
1. **Fail-Closed Configuration**: All binaries refuse to modify displays, audio endpoints, or spawn network processes if their JSON config is missing or still contains template placeholders.
2. **Session GUID Isolation**: Each streaming entry passes a unique session GUID to `Pair.exe`; stale exit/cancel requests from a superseded session are ignored instead of tearing down the newly active session.
3. **Internal-Panel-Unavailable State**: Laptop lid-closed / disconnected internal display is modeled independently; `Pair.exe` never disables the last active display target and defers panel restoration across worker restarts until the panel returns.
4. **Zero-Polling-Process Watchdog**: `EasyTierWatchdog.exe` uses managed IP Helper APIs (`NetworkInterface`, `IPGlobalProperties`) and Winsock `IP_UNICAST_IF` directly without spawning PowerShell or WMI child processes.

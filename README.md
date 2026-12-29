# MoonPair

> **Turn your tablet into a seamless extension of your PC.**

[English](README.md) | [简体中文](README_zh.md) | [日本語](README_ja.md)

> **Status: Experimental (`v0.1.0-alpha`)** — Personal experimental engineering project verified only on a single Windows 11 x64 laptop + iPad Pro (M1, 12.9") + Foundation Sunshine / VoidLink setup. **Cross-device compatibility is untested / unknown.** Not a widely tested commercial product. Licensed under the [MIT License](LICENSE).

---

## 1. Project Background & Use Cases

Using a tablet (such as an iPad running Moonlight / VoidLink) as a wireless secondary display or remote solo screen for a Windows laptop running Sunshine introduces several practical problems:
- **Display topology fragility**: Manually toggling between extended desktop and tablet-solo mode risks leaving the laptop's internal panel disabled if the stream drops, the client locks, or the laptop lid is closed.
- **Session race conditions**: Rapidly switching between Sunshine application entries can cause an old session's cleanup hook to overwrite a newly established session's display or microphone state.
- **Microphone privacy & routing**: In dual-screen mode on the same desk, you typically want your local USB microphone; in remote tablet-solo mode, you want the tablet's remote microphone while muting the local host microphone for privacy — and voice apps or QEMU virtual machines may fail to follow dynamic default-device changes.
- **Remote cellular streaming stability**: Running a system-wide TUN proxy alongside EasyTier on Windows can hijack outbound STUN/peer sockets unless outbound traffic is pinned to a physical NIC and supervised by a lightweight watchdog.

**MoonPair** is a lightweight, native C# (.NET Framework 4.8, zero external runtime dependencies) companion toolkit for Sunshine hosts that automates display topology leasing, session ownership isolation, lid-closed recovery, microphone routing, optional WASAPI virtual audio bridging (`MicBridge`), and optional EasyTier supervision (`EasyTierWatchdog`).

---

## 2. Four-Mode Comparison

| Entry Mode | Host Internal Panel | Virtual Display (Tablet) | Microphone Strategy | Typical Use Case |
| :--- | :---: | :---: | :--- | :--- |
| **1. Windows Extended** (`extend`) | Active (Primary) | Active (Extended) | Local physical mic | Desk dual-screen productivity |
| **2. Windows Tablet Solo** (`solo`) | Temporarily disabled (leased) | Active (Sole display) | Remote tablet mic; local physical mic temporarily muted | Couch / remote single-screen Windows |
| **3. macOS VM Dual** (`extend` + VM) | Active (Primary) | Active (VM window) | Local physical mic (via optional `MicBridge` for VM) | Dual-OS desk workflow |
| **4. macOS VM Solo** (`solo` + VM) | Temporarily disabled (leased) | Active (Sole display, VM fullscreen) | Remote tablet mic (via optional `MicBridge`); local physical mic muted | Full-screen remote macOS VM on tablet |

> Note: Modes 3 and 4 require your own VM launcher scripts; MoonPair itself handles the Windows display lease, session GUID isolation, and microphone routing.

---

## 3. Architecture

```mermaid
flowchart LR
    Client["Tablet Client<br/>(VoidLink / Moonlight)"] <-->|LAN or EasyTier| Sun["Sunshine Host"]
    Sun -->|Session Hooks + GUID| Pair["MoonPair (Pair.exe)<br/>Worker + Guard"]
    Pair -->|Win32 CCD API| Disp["Physical Panel +<br/>Virtual Display Driver"]
    Pair -->|MMDevice / IPolicyConfig| Audio["Default Capture Roles +<br/>Privacy Mute"]
    Pair -.->|Optional Solo / VM| MB["MicBridge.exe<br/>(WASAPI -> Virtual Cable)"]
    WD["EasyTierWatchdog.exe<br/>(Optional SYSTEM Task)"] -.->|NIC Select + Supervision| ET["easytier-core<br/>(--outbound-interface)"]
```

- **Fail-Closed Safety**: `Pair.exe`, `MicBridge.exe`, and `EasyTierWatchdog.exe` refuse to run (exit code `2`) if their JSON config is missing or still contains template placeholders, preventing accidental display shutdown or mic mis-routing.
- **Session Ownership Isolation**: Every session writes a GUID token; stale `end <old-guid>` calls from a previous Sunshine entry are ignored when a newer session owns the `request` file.
- **Emergency Recovery**: `Pair.exe guard` registers `Ctrl+Alt+F10` and monitors `worker` heartbeats (`pulse`), restoring the internal panel automatically if the worker exits abnormally or the stream drops past the grace period. When the internal panel is unavailable (e.g., lid closed), MoonPair never disables the last active display target and defers restoration via `panel.pending`.

---

## 4. Environment & Dependency Requirements

- **Tested OS**: Windows 11 x64 (with built-in `.NET Framework 4.8` `csc.exe` at `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`).
- **Required Third-Party Software** (NOT bundled — obtain from official upstream releases; see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)):
  - **Sunshine** (or Foundation Sunshine)
  - **Virtual Display Driver** (e.g., MTT Virtual Display Driver)
  - **Moonlight / VoidLink** client on the tablet
- **Optional Components** (NOT bundled):
  - **VB-Audio VB-CABLE** (Donationware, closed-source; only needed if using `MicBridge.exe`)
  - **EasyTier** + **Wintun** (only needed if using `EasyTierWatchdog.exe`)

---

## 5. Quick Start

```powershell
# 1. Build all three native C# executables (no Visual Studio or NuGet required)
powershell -ExecutionPolicy Bypass -File .\scripts\build-all.ps1

# 2. Discover your local display paths, resolutions, DPI, and active microphones (read-only)
.\build\MoonPair\Pair.exe discover

# 3. Copy the template and fill in your real display/audio values
Copy-Item .\config.templates\moonpair.template.json .\build\MoonPair\moonpair.config.json

# 4. Run the non-destructive automated regression & redaction suite
powershell -ExecutionPolicy Bypass -File .\tests\run-regression-tests.ps1
```

See [docs/architecture.md](docs/architecture.md) and [docs/troubleshooting.md](docs/troubleshooting.md) for Sunshine hook integration, optional `MicBridge` setup, and optional `EasyTierWatchdog` deployment.

---

## 6. Configuration Example (`moonpair.config.json`)

```json
{
  "display": {
    "internalPanelPrefix": "\\\\?\\DISPLAY#<YOUR_PANEL_ID>#",
    "internalWidth": 2560,
    "internalHeight": 1440,
    "internalHz": 165.0,
    "internalScalePct": 150,
    "internalRefreshNum": 165,
    "internalRefreshDen": 1,
    "virtualDisplayPrefix": "\\\\?\\DISPLAY#<YOUR_VDD_ID>#",
    "virtualDisplayName": "VDD by MTT",
    "virtualWidth": 2732,
    "virtualHeight": 2048,
    "virtualHz": 60.0,
    "virtualScalePct": 175
  },
  "sunshine": {
    "logPath": "C:\\Program Files\\Sunshine\\config\\sunshine.log",
    "processName": "sunshine",
    "streamUdpPort": 47998
  },
  "audio": {
    "enabled": true,
    "physicalMicPattern": "<YOUR_PHYSICAL_MIC_NAME>",
    "virtualMicPattern": "Sunshine Virtual Microphone",
    "bridgeDevicePattern": "VB-Audio Virtual Cable",
    "micBridgeExePath": "..\\MicBridge\\MicBridge.exe"
  }
}
```

Additional templates: [micbridge.template.json](config.templates/micbridge.template.json), [watchdog.template.json](config.templates/watchdog.template.json), [easytier-strategy-b.template.toml](config.templates/easytier-strategy-b.template.toml).

---

## 7. Test Methodology & Verified Performance Data

All numbers below were measured on a **single Windows 11 x64 laptop (16 logical processors)** and should be treated as single-environment engineering baselines, not universal guarantees:

- **MoonPair (`Pair.exe` worker) idle overhead** (120 s steady-state sampling after M1 polling optimization):
  - CPU time delta: `156.25 ms / 120 s` (~`0.13%` of 1 core / ~`0.008%` of 16 threads)
  - Working Set: `~16 MB`
- **EasyTierWatchdog (`EasyTierWatchdog.exe`) idle overhead** (120 s steady-state sampling + post-reboot SYSTEM task verification):
  - CPU time delta: `93.75 ms / 120 s` (~`0.078%` of 1 core)
  - Working Set: `16.4–28.8 MB`; disk read I/O: `0 KB`
- **Remote cellular streaming endurance test** (optional EasyTier fixed-relay Strategy B, `1600x1200 @ 30 FPS / 2 Mbps / HEVC`, mic disabled, 30 min):
  - ICMP RTT P50: `103 ms`; ICMP loss: `2.57%`; 3 brief cellular drops observed, each auto-recovered in `14–18 s` (classified as **daily usable, partial stability pass** — NOT zero-drop).
- **Automated non-destructive regression suite** (`tests\run-regression-tests.ps1`):
  - **14/14 passing** (fail-closed config checks, read-only `discover`, placeholder refusal, stale-session GUID isolation, non-admin installer refusal, Watchdog mutex/NIC/crash-recovery/stop-resume, and 0-violation privacy scan).

---

## 8. Known Issues & Limitations

- **Single-hardware validation & unknown cross-device compatibility**: Only tested on one laptop/tablet pair; cross-device compatibility with other laptops, GPUs, tablets, or virtual display drivers is **untested / unknown**. Multi-monitor (>2 displays) topologies are intentionally rejected (`extra screen`) to avoid unexpected display changes.
- **Undocumented Windows COM API**: Default capture device switching uses Windows' undocumented `IPolicyConfig` COM interface; future Windows updates could alter its behavior.
- **Cellular brief drops**: Remote streaming over cellular hotspots can still experience intermittent short disconnects depending on carrier NAT and relay conditions.
- **Windows-only**: Host tools require Windows 10/11 x64 and `.NET Framework 4.8`.
- **License**: Released under the [MIT License](LICENSE) for our own source code; third-party software (Sunshine, Virtual Display Driver, VB-CABLE, EasyTier, Wintun) is NOT bundled and remains under its respective upstream licenses (see [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)).

---

## 9. AI-Assisted Development Disclosure

This project was developed through human–AI collaboration:
- Requirements, real-hardware acceptance testing, and final engineering decisions were driven by the project owner.
- Early prototype scripts (`Native.cs`, `Guard.cs`, `Follow.cs`) originated from a user-commissioned AI coding session (2026-12-14); subsequent architecture reviews, resource optimization, session isolation, lid-closed recovery, `MicBridge`, `EasyTierWatchdog`, and open-source sanitization were collaboratively engineered and reviewed with AI assistants (ChatGPT and Antigravity).
- Every behavioral claim and performance figure in this repository is backed by local logs and repeatable tests; unverified platforms and scenarios are explicitly marked as untested.

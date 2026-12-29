# Troubleshooting & Recovery Guide

## 1. First-Time Setup Fails with "Missing configuration file"
Copy the matching template from `config.templates\` into the binary directory as `moonpair.config.json` / `micbridge.config.json` / `watchdog.config.json`.
Run `Pair.exe discover` to list your active display device paths (`\\?\DISPLAY#...`), resolutions, refresh rates, DPI scales, and active microphone names.

## 2. Display Topology Stuck After Rapid Mode Switching
1. Fully quit the active app session on the mobile client (not just disconnect).
2. Wait 2–3 seconds for `Pair.exe` to complete display restoration, then launch the next mode.
3. If needed, run `Pair.exe check` to inspect the current layout and active session state.

## 3. EasyTierWatchdog Refuses to Start or Logs `NO_PHYSICAL_NIC`
- Verify at least one hardware Wi-Fi/Ethernet adapter is `Up` with a valid non-APIPA IPv4 address and default gateway.
- Verify `watchdog.config.json` has a valid `relayHost` and `probeTargets`.
- If you previously ran `Stop`, remove `state\stopped-by-user.flag` (or run `Control-EasyTier.ps1 -Action resume`).

## 4. Clean Uninstallation of Scheduled Task
Run from an **Administrator PowerShell** inside the hardened installation directory:
```powershell
& 'C:\Program Files\MoonPair\EasyTier\admin\Uninstall-EasyTier-Task.ps1' -PurgeFiles
```

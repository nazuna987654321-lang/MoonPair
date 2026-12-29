# Security Policy

## Scope & Threat Model
`MoonPair Suite` includes optional privileged components (such as `EasyTierWatchdog.exe` running under `NT AUTHORITY\SYSTEM` via Windows Task Scheduler). Improper file permissions on privileged binaries, configs, or parent directories can create local privilege-escalation vectors.

## Mandatory Hardening Rules for Privileged Deployment
1. **Protected Directory Only**: Deploy `SYSTEM`-executed binaries strictly under a directory whose parent chain blocks non-admin writes (e.g., `C:\Program Files\MoonPair\`). Never execute `SYSTEM` tasks directly from user-writable drives/folders (e.g., drives granting `Authenticated Users:(M)`).
2. **Strict NTFS ACLs**: Disable inheritance (`/inheritance:r`) and grant write access strictly to `NT AUTHORITY\SYSTEM` and `BUILTIN\Administrators`.
3. **TOCTOU-Free Bootstrap**: Copy installation scripts into a pre-hardened directory and verify SHA-256 on the protected copy before executing.
4. **No Secrets in Source Control**: Never commit real EasyTier `network_secret` values, QR codes, SSH keys, or personal hardware/network identifiers.

## Privacy Guarantees
- `MicBridge` and `MoonPair` perform **zero audio recording** and write zero audio samples to disk.
- During solo remote sessions, `MoonPair` temporarily mutes the configured local physical microphone and restores its prior mute state on exit.

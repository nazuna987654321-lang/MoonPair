# Third-Party Notices & Dependencies

This repository contains **source code, configuration templates, and documentation only**. No third-party binaries, drivers, or closed-source installers are redistributed here. Users must obtain optional external dependencies directly from their official sources under their respective licenses:

| Component | Upstream Project | License | Distribution Note |
| :--- | :--- | :--- | :--- |
| **EasyTier** | `EasyTier/EasyTier` | **LGPL-3.0** | Optional cross-network mesh; Windows `outbound_interface` patch is prepared separately under LGPL-3.0 |
| **Wintun** | WireGuard LLC (`wintun.net`) | **GPL-2.0** | Official signed `wintun.dll` bundled in EasyTier official releases |
| **Npcap `Packet.dll`** | Nmap Software LLC (`npcap.com`) | Proprietary / Restricted | Do NOT redistribute; use official EasyTier release bundle or Npcap installer |
| **WinDivert** | `basil00/WinDivert` | **LGPL-3.0 / GPL-2.0** | Bundled in EasyTier official releases |
| **VB-CABLE** | VB-Audio Software (`vb-audio.com`) | **Donationware** (Closed-source, free for personal use) | Do NOT redistribute; optional virtual audio bus for `MicBridge` |
| **Foundation Sunshine** | `AlkaidLab/foundation-sunshine` | **GPL-3.0** | Host streaming server integrated via external `prep-cmd` |
| **VoidLink / Moonlight** | `The-Fried-Fish/VoidLink-previously-moonlight-zwm` | **GPL-3.0** | Mobile streaming client |
| **Virtual Display Driver** | e.g., `VirtualDisplayDriver` / MTT VDD | Upstream license | Optional Windows virtual display for headless/extend/solo modes |

> **Main Project License**: MoonPair's own source code in this repository is licensed under the [MIT License](LICENSE). All third-party components listed above are **not** bundled here and remain subject to their respective upstream licenses.

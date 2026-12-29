# MoonPair

> **让平板成为电脑的自然延伸。**

[English](README.md) | [简体中文](README_zh.md) | [日本語](README_ja.md)

> **当前状态：实验性预览版（`v0.1.0-alpha`）** — 个人实验性工程项目，仅在单台 Windows 11 x64 笔记本 + iPad Pro（M1 12.9"）+ Foundation Sunshine / VoidLink 环境下完成实机验证，**跨设备兼容性未知（未在其他机型/显卡/驱动组合上验证）**，并非商业成熟软件。自有代码采用 [MIT License](LICENSE) 开源。

---

## 1. 项目背景与使用场景

当使用平板（例如运行 Moonlight / VoidLink 的 iPad）作为 Windows 笔记本（运行 Sunshine）的无线副屏或远程独占屏时，日常使用常遇到以下痛点：
- **显示拓扑脆弱**：在双屏扩展与平板独占之间切换时，如果串流异常中断、平板锁屏或笔记本合盖，笔记本内置屏幕可能无法自动恢复。
- **跨入口时序竞争**：在 Sunshine 的多个应用入口之间快速切换时，旧会话的退出回收可能晚于新会话启动，导致误覆写新会话的显示拓扑或麦克风状态。
- **麦克风隐私与动态路由**：同桌双屏时希望使用电脑外接物理麦克风；远程独占时希望切换至平板回传麦克风并临时静音本机物理麦以保护隐私，同时部分语音应用或 QEMU 虚拟机无法动态跟随 Windows 默认录音设备变化。
- **跨网蜂窝串流稳定性**：宿主机存在全局代理 TUN 虚拟网卡时，EasyTier 的 STUN 与出站连接容易误入代理隧道，需要固定物理网卡出口并由轻量级守护进程维持无人值守运行。

**MoonPair** 是一套轻量级、原生 C#（基于系统内置 .NET Framework 4.8，零第三方运行时依赖）的 Sunshine 宿主机配套工具，提供显示拓扑租约管理、会话所有权隔离、合盖异常恢复、智能麦克风切换，以及可选的 WASAPI 虚拟音频桥接（`MicBridge`）与 EasyTier 无人值守守护（`EasyTierWatchdog`）。

---

## 2. 四模式功能对照表

| 入口模式 | 笔记本内屏状态 | 虚拟显示器（平板） | 麦克风路由策略 | 典型使用场景 |
| :--- | :---: | :---: | :--- | :--- |
| **1. 双屏扩展（Windows）**（`extend`） | 开启（主屏） | 开启（扩展副屏） | 电脑外接物理麦 | 桌面双屏办公与阅读 |
| **2. 平板独占（Windows）**（`solo`） | 临时停用（租约保护） | 开启（唯一活动屏） | 平板回传麦；临时静音本机物理麦 | 沙发 / 外出单屏远控 Windows |
| **3. macOS 双屏**（`extend` + VM） | 开启（主屏） | 开启（虚拟机窗口） | 电脑外接物理麦（可选经 `MicBridge` 接入 VM） | 桌面双系统协同工作 |
| **4. macOS 独占**（`solo` + VM） | 临时停用（租约保护） | 开启（唯一活动屏，VM 全屏） | 平板回传麦（可选经 `MicBridge`）；临时静音物理麦 | 平板全屏远程使用 macOS 虚拟机 |

> 说明：模式 3 与模式 4 需配合你自己的虚拟机启动脚本；MoonPair 本身负责 Windows 显示拓扑租约、会话 GUID 隔离与麦克风自动路由。

---

## 3. 架构图

```mermaid
flowchart LR
    Client["平板客户端<br/>(VoidLink / Moonlight)"] <-->|局域网或 EasyTier| Sun["Sunshine 宿主机"]
    Sun -->|会话钩子 + GUID| Pair["MoonPair (Pair.exe)<br/>Worker + Guard"]
    Pair -->|Win32 CCD API| Disp["物理内屏 +<br/>虚拟显示驱动"]
    Pair -->|MMDevice / IPolicyConfig| Audio["默认录音角色 +<br/>独占隐私静音"]
    Pair -.->|可选：独占 / VM| MB["MicBridge.exe<br/>(WASAPI -> 虚拟音频线)"]
    WD["EasyTierWatchdog.exe<br/>(可选：SYSTEM 计划任务)"] -.->|物理选卡 + 守护| ET["easytier-core<br/>(--outbound-interface)"]
```

- **Fail-Closed 安全设计**：`Pair.exe`、`MicBridge.exe`、`EasyTierWatchdog.exe` 在配置文件缺失或残留模板占位符时立即安全退出（退出码 `2`），绝不误关显示器或错误切换麦克风。
- **会话所有权隔离**：每次会话分配独立 GUID；旧入口延迟触发的 `end <old-guid>` 不会清除新会话的 `request`。
- **应急与合盖保护**：`Pair.exe guard` 注册 `Ctrl+Alt+F10` 热键并监控 `worker` 心跳（`pulse`），异常失联或断流超时后自动恢复内屏；若内屏不可用（如合盖状态），禁止关闭最后一个可用显示目标，并通过 `panel.pending` 延迟恢复。

---

## 4. 环境与依赖要求

- **实测系统**：Windows 11 x64（使用系统自带 `.NET Framework 4.8` `csc.exe`，路径 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`）。
- **必需第三方软件**（仓库**不包含**任何第三方二进制，请从官方渠道获取，详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)）：
  - **Sunshine**（或 Foundation Sunshine）
  - **虚拟显示器驱动**（如 MTT Virtual Display Driver）
  - 平板端 **Moonlight / VoidLink** 客户端
- **可选组件**（仓库不包含）：
  - **VB-Audio VB-CABLE**（Donationware 闭源软件；仅启用 `MicBridge.exe` 时需要）
  - **EasyTier** + **Wintun**（仅启用 `EasyTierWatchdog.exe` 时需要）

---

## 5. 快速开始

```powershell
# 1. 独立编译全部三个原生 C# 可执行程序（无需安装 Visual Studio 或 NuGet）
powershell -ExecutionPolicy Bypass -File .\scripts\build-all.ps1

# 2. 只读探测本机活动显示器路径、分辨率、DPI 及录音设备名称
.\build\MoonPair\Pair.exe discover

# 3. 复制配置模板并填入你的真实显示与音频设备参数
Copy-Item .\config.templates\moonpair.template.json .\build\MoonPair\moonpair.config.json

# 4. 运行非破坏性自动化回归与脱敏检查
powershell -ExecutionPolicy Bypass -File .\tests\run-regression-tests.ps1
```

更多关于 Sunshine 钩子接入、可选 `MicBridge` 与 `EasyTierWatchdog` 部署说明，请参见 [docs/architecture.md](docs/architecture.md) 与 [docs/troubleshooting.md](docs/troubleshooting.md)。

---

## 6. 配置示例（`moonpair.config.json`）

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

其他配置模板：[micbridge.template.json](config.templates/micbridge.template.json)、[watchdog.template.json](config.templates/watchdog.template.json)、[easytier-strategy-b.template.toml](config.templates/easytier-strategy-b.template.toml)。

---

## 7. 测试方法与实测性能数据

以下数据均在**单台 Windows 11 x64 笔记本（16 逻辑线程）**上实测采集，仅代表该实测环境的基线表现，不作跨机型保证：

- **MoonPair（`Pair.exe` worker）空载开销**（M1 轮询优化后 120 秒稳态采样）：
  - CPU 时间增量：`156.25 ms / 120 s`（约单核 `0.13%` / 整机 16 线程约 `0.008%`）
  - 内存 Working Set：约 `16 MB`
- **EasyTierWatchdog（`EasyTierWatchdog.exe`）空载开销**（120 秒稳态采样 + 重启后 SYSTEM 任务实测）：
  - CPU 时间增量：`93.75 ms / 120 s`（约单核 `0.078%`）
  - 内存 Working Set：`16.4–28.8 MB`；磁盘读 I/O：`0 KB`
- **蜂窝跨网耐久测试**（可选 EasyTier 固定中继策略 B，`1600×1200 @ 30 FPS / 2 Mbps / HEVC`，关闭麦克风，30 分钟）：
  - ICMP RTT 中位数 P50：`103 ms`；ICMP 丢包率：`2.57%`；期间发生 3 次蜂窝短断并在 `14–18 秒` 内自动恢复（定性为**日常可用、稳定性部分通过**，非零断连）。
- **非破坏性自动化回归套件**（`tests\run-regression-tests.ps1`）：
  - **14/14 通过**（涵盖独立编译、缺配置 fail-closed、只读 `discover`、占位符拒绝、过期会话 GUID 隔离、非管理员安装拒绝、Watchdog 互斥锁/无效网卡不回退/崩溃恢复/手动停启，以及 0 违规脱敏扫描）。

---

## 8. 已知问题与限制

- **单机验证与跨设备兼容性未知**：仅在单一笔记本与平板组合上完成实机验证，**跨设备兼容性未知**；超过 2 块活动显示器的拓扑会被主动拒绝（`extra screen`），以避免误操作额外外接屏。
- **Windows 未公开 COM 接口风险**：默认录音设备切换依赖 Windows 未公开的 `IPolicyConfig` COM 接口，未来系统大版本更新可能影响兼容性。
- **蜂窝网络短断**：跨网蜂窝热点受运营商 NAT 与公益中继波动影响，仍可能出现偶发短断。
- **平台限制**：宿主机工具仅支持 Windows 10/11 x64（`.NET Framework 4.8`）。
- **许可证说明**：本仓库自有源码采用 [MIT License](LICENSE)；未打包任何第三方软件（Sunshine、虚拟显示驱动、VB-CABLE、EasyTier、Wintun 均遵循其各自上游协议，详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)）。

---

## 9. AI 辅助开发说明

本项目采用人机协同方式完成开发：
- 需求定义、实机验收与关键工程决策由项目所有者主导。
- 早期基础原型（`Native.cs`、`Guard.cs`、`Follow.cs`）源自 2026-12-14 由用户委托的 AI 编程会话；后续的架构复核、后台性能优化、会话隔离、合盖兼容、`MicBridge`、`EasyTierWatchdog` 及开源脱敏工程化均在 AI 智能体（ChatGPT 与 Antigravity）协同下完成。
- 文档中的所有功能描述与性能数据均基于本地实测日志与可复现脚本，未验证平台与场景均如实标注。

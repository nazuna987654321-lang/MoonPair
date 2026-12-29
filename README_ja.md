# MoonPair

> **タブレットを、PCの自然な延長に。**

[English](README.md) | [简体中文](README_zh.md) | [日本語](README_ja.md)

> **ステータス：実験的プレリリース（`v0.1.0-alpha`）** — 個人の実験的エンジニアリングプロジェクトであり、単一の Windows 11 x64 ノート PC + iPad Pro（M1 12.9 インチ）+ Foundation Sunshine / VoidLink 環境のみで実機検証済みです。**他機種での互換性は未検証（未知）**であり、商用製品ではありません。独自コードは [MIT License](LICENSE) で公開しています。

---

## 1. プロジェクト背景とユースケース

タブレット（Moonlight / VoidLink を実行する iPad など）を Windows ノート PC（Sunshine ホスト）のワイヤレス拡張ディスプレイやリモート単独画面として使う場合、以下の実用上の課題が発生します。
- **ディスプレイ構成の不安定さ**：拡張モードとタブレット単独モードを切り替える際、配信切断・タブレットのスリープ・ノート PC の蓋を閉じた状態（クラムシェル）などで内蔵ディスプレイが復帰できなくなるリスクがあります。
- **セッション切り替えの競合**：Sunshine の複数エントリーを素早く切り替えると、古いセッションの終了処理が新しいセッションの画面構成やマイク設定を上書きしてしまうことがあります。
- **マイクのプライバシーとルーティング**：机上のデュアル画面では PC の外付け物理マイクを使いたい一方、外出先などの単独モードではタブレット側のマイクを使いつつ PC 側の物理マイクをミュートしたい場合があります。また、音声アプリや QEMU 仮想マシンは Windows の既定録音デバイス変更に動的追従できないことがあります。
- **モバイル回線経由の安定性**：Windows ホストにシステム全体の TUN プロキシが存在すると、EasyTier の STUN やピア接続がプロキシ側へ吸い込まれやすく、物理 NIC 固定と軽量な常駐監視が必要になります。

**MoonPair** は、Sunshine ホスト向けの軽量なネイティブ C#（Windows 標準 `.NET Framework 4.8`、外部ランタイム不要）補助ツール群です。ディスプレイ構成のリース管理、セッション所有権分離、内蔵パネル不可時の保護、マイク自動切替、および任意の WASAPI 仮想オーディオ橋渡し（`MicBridge`）と EasyTier 監視（`EasyTierWatchdog`）を提供します。

---

## 2. 4モード機能比較

| エントリーモード | ノート PC 内蔵パネル | 仮想ディスプレイ（タブレット） | マイク切り替え方針 | 主なユースケース |
| :--- | :---: | :---: | :--- | :--- |
| **1. Windows 拡張**（`extend`） | 有効（メイン） | 有効（拡張サブ画面） | PC 外付け物理マイク | 机上でのデュアル画面作業 |
| **2. タブレット単独**（`solo`） | 一時無効化（リース保護） | 有効（単独画面） | タブレット側マイク；PC 物理マイクを一時ミュート | ソファや外出先での単画面 Windows 操作 |
| **3. macOS VM デュアル**（`extend` + VM） | 有効（メイン） | 有効（VM ウィンドウ） | PC 物理マイク（任意で `MicBridge` 経由） | 机上での Windows + macOS 併用 |
| **4. macOS VM 単独**（`solo` + VM） | 一時無効化（リース保護） | 有効（単独画面・VM 全画面） | タブレット側マイク（任意で `MicBridge` 経由）；PC 物理マイクをミュート | タブレット全画面でのリモート macOS 利用 |

> 注：モード 3 および 4 には利用者自身の VM 起動スクリプトが必要です。MoonPair 自体は Windows のディスプレイリース、セッション GUID 分離、マイクルーティングを担当します。

---

## 3. アーキテクチャ

```mermaid
flowchart LR
    Client["タブレットクライアント<br/>(VoidLink / Moonlight)"] <-->|LAN または EasyTier| Sun["Sunshine ホスト"]
    Sun -->|セッションフック + GUID| Pair["MoonPair (Pair.exe)<br/>Worker + Guard"]
    Pair -->|Win32 CCD API| Disp["物理内蔵パネル +<br/>仮想ディスプレイドライバ"]
    Pair -->|MMDevice / IPolicyConfig| Audio["既定録音ロール +<br/>単独時ミュート保護"]
    Pair -.->|任意：単独 / VM| MB["MicBridge.exe<br/>(WASAPI -> 仮想ケーブル)"]
    WD["EasyTierWatchdog.exe<br/>(任意：SYSTEM タスク)"] -.->|物理 NIC 選択 + 監視| ET["easytier-core<br/>(--outbound-interface)"]
```

- **Fail-Closed 安全設計**：`Pair.exe`・`MicBridge.exe`・`EasyTierWatchdog.exe` は設定ファイル欠如またはテンプレートのプレースホルダー残存時に終了コード `2` で安全停止し、誤ってディスプレイを無効化したりマイクを誤切替したりしません。
- **セッション所有権分離**：各セッションに GUID を割り当て、古いエントリーから遅延到着した `end <old-guid>` による新セッションの上書きを防止します。
- **緊急復旧と蓋閉め保護**：`Pair.exe guard` が `Ctrl+Alt+F10` を登録し `worker` のハートビート（`pulse`）を監視します。内蔵パネルが利用不可（蓋閉め等）の場合は最後の有効画面を絶対に閉じず、`panel.pending` により復帰を遅延実行します。

---

## 4. 環境・依存要件

- **検証済み OS**：Windows 11 x64（OS 標準の `.NET Framework 4.8` `csc.exe`：`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`）。
- **必須サードパーティソフトウェア**（本リポジトリには**同梱していません**。公式配布元から入手してください。詳細は [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) を参照）：
  - **Sunshine**（または Foundation Sunshine）
  - **仮想ディスプレイドライバ**（MTT Virtual Display Driver 等）
  - タブレット側 **Moonlight / VoidLink** クライアント
- **任意コンポーネント**（同梱なし）：
  - **VB-Audio VB-CABLE**（Donationware・クローズドソース；`MicBridge.exe` 使用時のみ）
  - **EasyTier** + **Wintun**（`EasyTierWatchdog.exe` 使用時のみ）

---

## 5. クイックスタート

```powershell
# 1. 3つのネイティブ C# 実行ファイルを独立ビルド（Visual Studio / NuGet 不要）
powershell -ExecutionPolicy Bypass -File .\scripts\build-all.ps1

# 2. 現在のディスプレイパス・解像度・DPI・録音デバイスを読み取り専用で列挙
.\build\MoonPair\Pair.exe discover

# 3. テンプレートをコピーして実環境のデバイス値を設定
Copy-Item .\config.templates\moonpair.template.json .\build\MoonPair\moonpair.config.json

# 4. 非破壊の自動回帰テストおよび機密情報チェックを実行
powershell -ExecutionPolicy Bypass -File .\tests\run-regression-tests.ps1
```

Sunshine フック連携や任意の `MicBridge` / `EasyTierWatchdog` の設定手順は [docs/architecture.md](docs/architecture.md) および [docs/troubleshooting.md](docs/troubleshooting.md) を参照してください。

---

## 6. 設定例（`moonpair.config.json`）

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

その他のテンプレート：[micbridge.template.json](config.templates/micbridge.template.json)、[watchdog.template.json](config.templates/watchdog.template.json)、[easytier-strategy-b.template.toml](config.templates/easytier-strategy-b.template.toml)。

---

## 7. テスト手法と実測パフォーマンスデータ

以下は**単一の Windows 11 x64 ノート PC（16 論理スレッド）**での実測値であり、特定環境のベースラインとして参照してください（全機種での保証値ではありません）：

- **MoonPair（`Pair.exe` worker）アイドル時負荷**（M1 ポーリング最適化後の 120 秒定常計測）：
  - CPU 時間増分：`156.25 ms / 120 s`（1 コア比 約 `0.13%` / 16 スレッド全体比 約 `0.008%`）
  - メモリ Working Set：約 `16 MB`
- **EasyTierWatchdog（`EasyTierWatchdog.exe`）アイドル時負荷**（120 秒定常計測 + 再起動後 SYSTEM タスク実測）：
  - CPU 時間増分：`93.75 ms / 120 s`（1 コア比 約 `0.078%`）
  - メモリ Working Set：`16.4–28.8 MB`；ディスク読込 I/O：`0 KB`
- **モバイル回線経由の 30 分耐久テスト**（任意 EasyTier 固定リレー戦略 B、`1600×1200 @ 30 FPS / 2 Mbps / HEVC`、マイク無効）：
  - ICMP RTT 中央値 P50：`103 ms`；ICMP パケットロス：`2.57%`；3 回の短時間切断が発生し、いずれも `14–18 秒` で自動復旧（**日常利用可能・安定性部分合格**と評価、無切断保証なし）。
- **非破壊自動回帰スイート**（`tests\run-regression-tests.ps1`）：
  - **14/14 合格**（独立ビルド、設定欠如時の fail-closed、読み取り専用 `discover`、プレースホルダー拒否、期限切れセッション GUID 分離、非管理者インストーラ拒否、Watchdog 排他・無効 NIC・クラッシュ復旧・手動停止/再開、機密情報スキャン 0 違反）。

---

## 8. 既知の問題と制限事項

- **単一環境での検証・他機種互換性は未検証**：1 組のノート PC / タブレットのみで実機検証済みであり、**他機種・他 GPU・他仮想ディスプレイドライバでの互換性は未検証（未知）**です。3 画面以上の構成は意図的に拒否（`extra screen`）して意図しない画面変更を防いでいます。
- **未公開 Windows COM API**：既定録音デバイスの切替に未公開の `IPolicyConfig` COM インターフェースを使用しており、将来の Windows 更新で挙動が変わる可能性があります。
- **モバイル回線の短時間切断**：キャリア NAT やリレー経路の変動により、短時間の切断が発生する場合があります。
- **Windows 専用**：ホストツールは Windows 10/11 x64（`.NET Framework 4.8`）が必要です。
- **ライセンス**：本リポジトリの独自ソースコードは [MIT License](LICENSE) で公開しています。サードパーティ製品（Sunshine、仮想ディスプレイドライバ、VB-CABLE、EasyTier、Wintun）は同梱しておらず、それぞれの公式ライセンスに従います（[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) 参照）。

---

## 9. AI 支援開発に関する開示

本プロジェクトは人間と AI の協働によって開発されました：
- 要件定義、実機での受け入れテスト、および最終的な設計判断はプロジェクト所有者が主導しています。
- 初期プロトタイプ（`Native.cs`・`Guard.cs`・`Follow.cs`）は 2026-12-14 に所有者が依頼した AI コーディングセッションに由来し、その後のアーキテクチャレビュー、バックグラウンド負荷最適化、セッション分離、蓋閉め対応、`MicBridge`、`EasyTierWatchdog`、およびオープンソース向け脱敏整備は AI アシスタント（ChatGPT および Antigravity）との協働で実施されました。
- 本リポジトリに記載されたすべての機能説明と数値はローカルの実測ログと再現可能なテストに基づいており、未検証のプラットフォームや条件は明示しています。

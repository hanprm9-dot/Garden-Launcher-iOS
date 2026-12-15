<div align="center">

<p>
  <strong>English</strong> &nbsp;·&nbsp;
  <a href="README.vi.md">Tiếng Việt</a> &nbsp;·&nbsp;
  <a href="INSTALL.md">Installation Guide</a> &nbsp;·&nbsp;
  <a href="https://hanprm9-dot.github.io/Garden-Launcher-iOS/">Website</a> &nbsp;·&nbsp;
  <a href="https://discord.gg/tuTKv9xQ2Z">Discord</a>
</p>

<img src="assets/Garden-Launcher-Icon.png" alt="Garden Launcher Logo" width="104" height="104" />

<h1>Garden Launcher iOS</h1>

<p>
  Manages installing, modding, and launching <strong>Stardew Valley PC 1.6.15</strong> with <strong>SMAPI 4.5.2</strong> on iOS &amp; iPadOS — with <strong>0% JIT</strong> out of the box and optional <strong>⚡ ARM64 Mono JIT</strong>.
</p>

<p>
  <a href="https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest">
    <img src="https://img.shields.io/github/v/release/hanprm9-dot/Garden-Launcher-iOS?style=flat-square&color=2ea44f&label=Release" alt="Latest Release" />
  </a>
  <a href="https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases">
    <img src="https://img.shields.io/github/downloads/hanprm9-dot/Garden-Launcher-iOS/total?style=flat-square&color=0969da&label=Downloads" alt="Downloads" />
  </a>
  <img src="https://img.shields.io/badge/iOS%20%2F%20iPadOS-14.0%20–%2027+-111827?style=flat-square&logo=apple&logoColor=white" alt="iOS 14-27+" />
  <img src="https://img.shields.io/badge/SMAPI-4.5.2-8957e5?style=flat-square" alt="SMAPI 4.5.2" />
  <a href="LICENSE">
    <img src="https://img.shields.io/badge/License-MIT-f59e0b?style=flat-square" alt="MIT License" />
  </a>
  <a href="https://discord.gg/tuTKv9xQ2Z">
    <img src="https://img.shields.io/badge/Discord-Join-5865F2?style=flat-square&logo=discord&logoColor=white" alt="Discord" />
  </a>
  <a href="https://ko-fi.com/gardenlc/">
    <img src="https://img.shields.io/badge/Ko--fi-Support-FF5E5B?style=flat-square&logo=ko-fi&logoColor=white" alt="Ko-fi" />
  </a>
</p>

</div>

> [!IMPORTANT]
> **100% Clean Open-Source Launcher (0% Copyrighted Game Files)**
> Garden Launcher does **not** include any copyrighted files or assets from ConcernedApe LLC. You must supply your own legally owned **Stardew Valley PC 1.6.15** files (Steam or GOG).

---

## Requirements

- **iOS / iPadOS 14.0 or later** *(iOS 16.0+ recommended for Modern `UIScene` and `⚡ ARM64 JIT`)*
- A legally owned copy of **Stardew Valley PC 1.6.15** (`Content/` + core PC `.dll` files)
- An iOS sideloading tool (**TrollStore**, **SideStore**, **LiveContainer**, **Sideloadly**, or a signing certificate)

---

## Downloads (`v3.0.11`)

Choose the build that matches your iOS version and preferred runtime:

| Edition | Supported iOS | Bundle ID | Runtime / Mod Support | Download |
| :--- | :--- | :--- | :--- | :--- |
| **Standard (iOS 14–15)** | iOS / iPadOS 14.0 – 15.x | `com.gardenlauncher.sdvios` | **0% JIT + Real Harmony Engine** (Mono Interpreter Detour · Classic `UIApplicationDelegate`) | [`Garden-Launcher-3.0.11-iOS14-15.ipa`](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/download/v3.0.11/Garden-Launcher-3.0.11-iOS14-15.ipa) |
| **Standard (iOS 16–27+)** | iOS / iPadOS 16.0 – 27+ | `com.gardenlauncher.sdvios` | **0% JIT + Real Harmony Engine** (Mono Interpreter Detour · Modern `UIScene`) | [`Garden-Launcher-3.0.11-iOS16-27.ipa`](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/download/v3.0.11/Garden-Launcher-3.0.11-iOS16-27.ipa) |
| **⚡ ARM64 JIT (iOS 16–27+)** | iOS / iPadOS 16.0 – 27+ (A10–A19 / M1–M4) | `com.gardenlauncher.sdvios.jit` | **Real ARM64 Mono JIT + 5-Tier Native Harmony** (fastest load times + TXM support) | [`Garden-Launcher-3.0.11-JIT-iOS16-27.ipa`](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/download/v3.0.11/Garden-Launcher-3.0.11-JIT-iOS16-27.ipa) |

> [!TIP]
> Not sure which edition to pick? Start with **Standard (0% JIT)** — starting in **`v3.0.0`**, it runs **real C# Harmony mods** (Portraiture, SpaceCore, UI Info Suite 2, CJB, GMCM, Stardew Valley Expanded, Ridgeside Village, shaders, etc.) on every stock iPhone/iPad with zero JIT setup. Choose **⚡ ARM64 JIT** if you also want native ARM64 machine-code speed and faster heavy-modpack load times via **LiveContainer + StikDebug** or **TrollStore**.

---

## Quick Start

1. Download the matching `.ipa` from [Releases](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest) (or the table above).
2. Sideload the launcher by following the **[Installation Guide (`INSTALL.md`)](INSTALL.md)** — includes dedicated step-by-step guides for **TrollStore**, **SideStore**, **LiveContainer + StikDebug (including iOS 26/27 TXM)**, **Sideloadly**, and **Certificates**.
3. Open **Garden Launcher**, choose your language (**English** or **Tiếng Việt**), tap **Import Game Data**, and select your legal **Stardew Valley PC 1.6.15** folder or archive (`.zip` / `.rar` / `.7z`).
4. Close and reopen the app. Once loaded, **double-tap with 3 fingers** anywhere to open **Mod Garden**.

> [!NOTE]
> **Upgrading from an older version?** Install the new `.ipa` directly **over** your existing app using the same Bundle ID — **do not uninstall first**. All Saves, Mods, QuickSaves, and Settings are preserved automatically.

---

## Documentation

- **[Installation Guide (`INSTALL.md`)](INSTALL.md)** ([Tiếng Việt](INSTALL.vi.md)) — Compare sideloading methods and follow step-by-step setup guides
  - [SideStore Guide](docs/install-sidestore.md) · [LiveContainer + StikDebug (JIT) Guide](docs/install-livecontainer.md) · [TrollStore / Sideloadly / Certificate Guide](docs/install-trollstore-cert.md)
- **[Modding Guide](docs/modding.md)** ([Tiếng Việt](docs/vi/modding.md)) — Installing mods via Mod Garden, 0% JIT vs ARM64 JIT Harmony support, and Diagnostics
- **[Multiplayer & Co-op Guide](docs/coop.md)** ([Tiếng Việt](docs/vi/coop.md)) — 2-way LAN Co-op (PC ↔ iOS), Auto UDP Radar, Tailscale & ZeroTier
- **[FAQ & Troubleshooting](docs/faq.md)** ([Tiếng Việt](docs/vi/faq.md)) — RAM tuning for 4GB/6GB devices, common fixes, and controls tips
- **[Changelog](CHANGELOG.md)** — Full version history (`v1.0.0` – `v3.0.11`)

---

## Features

- **Dual Real Harmony Engine (`v3.0.0`):** Runs real C# Harmony detours on **both** **0% JIT** (Mono 8.0.33 Interpreter Detour with selective no-inline — 0% RX writes, works on stock iOS 14–27+) and **⚡ ARM64 Mono JIT** (5-tier native ARM64 patcher including Mode 5 TXM Mirrored Pool via StikDebug `universal.js`), with an optional Safe Mode toggle in **Settings → Engine**.
- **Built-in Mod Garden (7-Tab Native UI):** Open anytime with a **3-finger double-tap** to install `.zip`/`.rar`/`.7z`/`.xnb`/folders, edit `config.json` visually, switch Mod Profiles, auto-heal APFS case mismatches, inspect live SMAPI Console Logs, and run automated Mod Conflict Diagnostics.
- **Native Mobile Controls & External Input:** 4 touch modes (*Invisible*, *2-Button*, *Tap-to-Move A\**, *Hybrid*), exact diagonal tile targeting for watering/hoeing/planting, **Auto-Tool** (auto-enabled in Tap-to-Move), direct drag-and-drop furniture placement & pickup, Mobile green/red placement indicators, magnetic **Edit Layout** with Rect/Square/Circle PC keys, plus full MFi / Xbox / DualSense controller and Bluetooth keyboard/mouse support.
- **Cross-Platform Saves & 2-Way LAN Co-op:** Import/export saves between PC, Android, and iOS with automatic UTF-8 BOM & APFS normalization, 20 in-game QuickSave slots, automatic Lidgren UDP (`24642`) LAN room radar with 1-tap Join, and `#COOP` modlist sync codes.
- **Performance & Memory Shield:** Optional Telemetry HUD (real game-rendered FPS & live RAM), 60/45/30 FPS battery saver, automatic tilesheet pruning before Jetsam OOM, and instant Safe Area rotation sync.

---

## Support & Community

- **Questions & Troubleshooting:** Join our [Discord Server](https://discord.gg/tuTKv9xQ2Z) or open a [GitHub Issue](https://github.com/hanprm9-dot/Garden-Launcher-iOS/issues/new/choose).
- **Contributing & Security:** Read [CONTRIBUTING.md](CONTRIBUTING.md) and [SECURITY.md](SECURITY.md).

### Donate

Garden Launcher iOS is **100% free, open-source, and ad-free**. If you'd like to support ongoing development:

| International — Ko-fi | Vietnam — VietQR (NAPAS 24/7) |
| :---: | :---: |
| PayPal, Card, or Apple Pay<br /><br /><a href="https://ko-fi.com/gardenlc/"><img src="https://img.shields.io/badge/Ko--fi-Buy%20me%20a%20Coffee-FF5E5B?style=for-the-badge&logo=ko-fi&logoColor=white" alt="Support on Ko-fi" /></a> | **VietinBank** · Account: `14270686`<br /><img src="docs/assets/vietqr-garden.png" alt="VietQR VietinBank 14270686" width="190" /> |

---

## Building / Development

<details>
<summary><strong>Expand build instructions (Windows / Linux / macOS)</strong></summary>

### Prerequisites
- `.NET 8 / 6 SDK` (builds `ModGarden/SDVMobileControls` & `scripts/patch_harmony_v3`)
- `Clang` (LLVM 18+) or `Zig` (`zig cc`) + `ld64.lld` + `iPhoneOS16.5.sdk`
- `Python 3.10+` & `zsign`
- Base `SDViosport` runtime IPA (MIT) and patched runtime DLLs (`scripts/patch_harmony_v3` & `scripts/patch_perf_v7.ps1`)

### Build Commands
```bash
# 1. Build the open-source SDVMobileControls SMAPI mod & v3 Harmony DLL patcher
dotnet build ModGarden/SDVMobileControls/SDVMobileControls.csproj -c Release
dotnet run --project scripts/patch_harmony_v3/patch_harmony_v3.csproj

# 2. Package 0% JIT IPA (iOS 14–15 Classic UIApplicationDelegate)
python3 scripts/package_embedded.py --launcher --no-scene --min-ios=14.0 \
  <base.ipa> <SDVModGarden_ios14.dylib> <zsign> Garden-Launcher-3.0.11-iOS14-15.ipa \
  <v3-host.dll> <v3-touch.dll> <Lidgren.Network.dll>

# 3. Package 0% JIT IPA (iOS 16–27+ Modern UIScene)
python3 scripts/package_embedded.py --launcher --min-ios=16.0 \
  <base.ipa> <SDVModGarden_ios16.dylib> <zsign> Garden-Launcher-3.0.11-iOS16-27.ipa \
  <v3-host.dll> <v3-touch.dll> <Lidgren.Network.dll>

# 4. Build & sign ARM64 Mono JIT IPA (iOS 16–27+)
python3 scripts/build_jit.py
```

</details>

---

## Libraries & Attribution

- **ConcernedApe (Eric Barone)** — Creator of *Stardew Valley*. All game rights belong to ConcernedApe LLC.
- **[DeadAKJ/SDViosport](https://github.com/DeadAKJ/SDViosport)** — Open-source iOS .NET 8 / MonoGame host foundation (MIT).
- **[SMAPI (Pathoschild)](https://smapi.io/)** — Stardew Modding API 4.5.2 (LGPL-3.0).
- **Nguyễn Ngọc Nguyên ([@Mudkip267](https://github.com/Mudkip267/Garden-Launcher-iOS))** — Original Garden Launcher iOS vision & open-source foundation.
- **[LiveContainer](https://github.com/khanhduytran0/LiveContainer)** & **[StikDebug](https://github.com/StephenDev0/StikDebug)** — iOS container & JIT debugging ecosystem (`universal.js` TXM protocol).
- **[miniz](https://github.com/richgel999/miniz)**, **[zsign](https://github.com/zhlynn/zsign)**, **MonoGame**, and **.NET 8** — Open-source compression, signing, and runtime libraries.

---

## License

This project is licensed under the **[MIT License](LICENSE)**. Not affiliated with ConcernedApe LLC.

# Getting Started on Installing Garden Launcher iOS

**English** · [Tiếng Việt](INSTALL.vi.md) · [← Back to README](README.md)

This page helps you pick the best way to install **Garden Launcher iOS (`v3.0.14`)** and import your legal **Stardew Valley PC 1.6.15** files on your iPhone or iPad.

> [!WARNING]
> Garden Launcher **only works on iOS / iPadOS 14.0 and above**. It will not run on iOS 13 or older.

> [!TIP]
> Not sure which iOS / iPadOS version your device runs? Open **Settings → General → About → iOS Version** (or see [Apple's guide](https://support.apple.com/en-us/109065)).

---

## Step 1 — Pick Your Installation Method

Click any method name in the table below to open its full step-by-step guide:

| Method | Supported iOS | Computer Required | Supported Editions | Price |
| :--- | :--- | :--- | :--- | :--- |
| **[TrollStore](docs/install-trollstore-cert.md#trollstore)** | iOS 14.0 – 17.0 *(device-dependent)* | No\* | **0% JIT** & **⚡ ARM64 JIT** *(permanent, no 7-day refresh)* | Free |
| **[SideStore](docs/install-sidestore.md)** | iOS 14.0 – 27+ | First-time setup only | **0% JIT** & **⚡ ARM64 JIT** *(via StikDebug)* | Free |
| **[LiveContainer + SideStore](docs/install-livecontainer.md)** | iOS 15.0 – 27+ | First-time setup only | **0% JIT** & **⚡ ARM64 JIT** *(best for iOS 26/27 TXM & unlimited apps)* | Free |
| **[Sideloadly](docs/install-trollstore-cert.md#sideloadly)** | iOS 14.0 – 27+ | Yes (7-day refresh) | **0% JIT** | Free |
| **[Signing Certificate (KSign / ESign / Feather)](docs/install-trollstore-cert.md#signing-certificate-ksign--esign--feather)** | iOS 14.0 – 27+ | No\* | **0% JIT** *(or **⚡ JIT** if paired with StikDebug)* | Free / Paid |

> [!NOTE]
> **0% JIT vs ⚡ ARM64 JIT — Which IPA do I need?**
> - **Standard (`0% JIT` + Real Harmony Engine):** Works on **every** method above with zero debugger setup. Starting in **`v3.0.0`**, runs **real C# Harmony mods** (Portraiture, SpaceCore, UI Info Suite 2, CJB, GMCM, Stardew Valley Expanded, Ridgeside Village, custom shaders, etc.) on stock iOS 14–27+ without JIT!
>   - Use **`Garden-Launcher-3.0.14-iOS14-15.ipa`** on **iOS 14.0 – 15.x**.
>   - Use **`Garden-Launcher-3.0.14-iOS16-27.ipa`** on **iOS 16.0 – 27+**.
> - **⚡ ARM64 JIT (`Garden-Launcher-3.0.14-JIT-iOS16-27.ipa`, iOS 16.0+):** Enables real native ARM64 Mono JIT + 5-tier native ARM64 Harmony patching for the fastest heavy-modpack load times and native machine-code performance on **A10–A19 & M1–M4** via **LiveContainer + StikDebug**, **SideStore + StikDebug**, or **TrollStore**.

---

## Which Method Is Best for You?

### TrollStore
Best option if your device supports it.
- **Pros:** Permanent signing (never expires after 7 days), no app slot limit, supports both 0% JIT and native ARM64 JIT with zero PC needed.
- **Cons:** Only supported on specific older iOS versions (iOS 14.0 – 17.0, excluding 16.7.x+ and 17.0.1+).

### LiveContainer + SideStore *(Recommended for ⚡ ARM64 JIT & Latest iOS)*
Best free option on iOS 15 – 27+ if you want **⚡ ARM64 JIT** or want to keep your 3 Apple free App IDs free for other apps.
- **Pros:** Free, supports up to the latest iOS 26/27+, bypasses Apple's 3-app limit, supports multiple separate modpack containers, and automatically receives `universal.js` + `LCAppInfo.plist` configuration from Garden Launcher JIT.
- **Cons:** Requires a computer once for initial SideStore + pairing file setup; refresh SideStore weekly over Wi-Fi via LocalDevVPN.

### SideStore
Best free standalone option on iOS 14 – 27+ if you want Garden Launcher directly on your Home Screen.
- **Pros:** Free, refreshes directly on-device over Wi-Fi (no PC needed after setup), supports both 0% JIT and ⚡ ARM64 JIT via StikDebug.
- **Cons:** Counts toward Apple's free 3-active-app limit; requires refreshing every 7 days.

### Sideloadly
Fastest one-click option if you only want **0% JIT** and already have a Windows/macOS computer.
- **Pros:** Very quick drag-and-drop install, no VPN or pairing file needed for 0% JIT.
- **Cons:** Must reconnect to your computer every 7 days to refresh.

### Signing Certificate (KSign / ESign / Feather)
Best option if you **do not have a computer** and only need **0% JIT**.
- **Pros:** Installs directly on your iPhone/iPad with zero PC setup; paid Apple Developer certificates last up to 1 year with no 3-app limit.
- **Cons:** Free/leaked enterprise certificates can be revoked by Apple at any time (causing the app to stop opening until re-signed); enabling ⚡ ARM64 JIT still requires a pairing file from a computer.

---

## Step 2 — Import Your Legal Stardew Valley PC `1.6.15` Files

Garden Launcher ships **0% copyrighted game files**. After sideloading the IPA, import your own legally owned **Stardew Valley PC 1.6.15** files (from Steam or GOG):

### Option A — Import Archive or Folder in App *(Recommended)*
1. On your PC, compress your Stardew Valley `1.6.15` folder into a `.zip`, `.rar`, or `.7z` file (or transfer the folder directly) to your iPhone/iPad via AirDrop, iCloud Drive, or USB.
2. Open **Garden Launcher** and pick your language (**English** or **Tiếng Việt**).
3. Tap **Import Game Data** and select the archive or game folder.
4. Wait until all **4 core checkmarks** turn green, then swipe the app closed from the iOS App Switcher and reopen it.

### Option B — Manual Copy via Apple Files App
Copy the following items into **`On My iPhone → Garden Launcher → StardewValley/`** *(or into your LiveContainer data folder's `Documents/StardewValley/`)*:

```text
StardewValley/
├── Content/                    # Full PC 1.6.15 Content directory
├── Stardew Valley.dll
├── StardewValley.GameData.dll
├── xTile.dll
└── BmFont.dll
```

> [!NOTE]
> Open-source **SMAPI 4.5.2** (LGPL-3.0) and MIT runtime helpers (`Newtonsoft.Json.dll`, `Pintail.dll`, `TMXTile.dll`, `Lidgren.Network.dll`) are already bundled and kept up to date automatically by Garden Launcher.

---

## Upgrading Safely (`v1.x / v2.0.x` → `v3.0.14`)

> [!CAUTION]
> **Do NOT delete or uninstall your existing Garden Launcher app before upgrading!** Uninstalling deletes all local Saves, Mods, QuickSave slots, and Settings inside the app container.

1. Download the matching `v3.0.14` `.ipa` with the **same Bundle ID** (`com.gardenlauncher.sdvios` for 0% JIT, or `com.gardenlauncher.sdvios.jit` for JIT).
2. Install it directly **over** your existing app in TrollStore / SideStore / LiveContainer / Sideloadly / your signer.
3. Open the app — 100% of your Saves, Mods, Profiles, and Settings remain intact (bundled `0Harmony.dll` & `MonoMod.Common.dll` refresh automatically).

---

## Next Steps

- **Install Mods:** Double-tap with **3 fingers** in-game to open **Mod Garden**, or read the [Modding Guide](docs/modding.md).
- **Play Multiplayer:** Follow the [Multiplayer & Co-op Guide](docs/coop.md).
- **Need Help?** Check the [FAQ & Troubleshooting](docs/faq.md) or join our [Discord Server](https://discord.gg/tuTKv9xQ2Z).

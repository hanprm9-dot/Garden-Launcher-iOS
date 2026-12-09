# Installation Guide (`v2.0.6.1`)

**English** · [Tiếng Việt](../INSTALL.vi.md) · [← Back to README](../README.md) · [Full Installation Hub (`INSTALL.md`)](../INSTALL.md)

Garden Launcher `v2.0.6.1` ships **three official IPAs** for **iOS / iPadOS 14.0 through 27+**:

| Your Device & Preference | Official IPA File | Bundle ID |
| :--- | :--- | :--- |
| **iOS / iPadOS 14.0 – 15.x (0% JIT)** | `Garden-Launcher-2.0.6.1-iOS14-15.ipa` | `com.gardenlauncher.sdvios` |
| **iOS / iPadOS 16.0 – 27+ (0% JIT)** | `Garden-Launcher-2.0.6.1-iOS16-27.ipa` | `com.gardenlauncher.sdvios` |
| **iOS / iPadOS 16.0 – 27+ (⚡ ARM64 JIT)** | `Garden-Launcher-2.0.6.1-JIT-iOS16-27.ipa` | `com.gardenlauncher.sdvios.jit` |

---

## Step-by-Step Sideloading Guides

Pick the guide matching your sideloading tool *(see **[INSTALL.md](../INSTALL.md)** for full Pros/Cons comparison)*:

- **[SideStore (0% JIT & StikDebug JIT)](install-sidestore.md)** — Free, Wi-Fi refresh on-device after one-time PC setup
- **[LiveContainer + StikDebug (Recommended for ⚡ ARM64 JIT)](install-livecontainer.md)** — Bypasses Apple's 3-app limit + full iOS 26/27 TXM `universal.js` support
- **[TrollStore / Sideloadly / Certificates (KSign, ESign, Feather)](install-trollstore-cert.md)** — Permanent TrollStore install, quick PC Sideloadly, or on-device certificate signing

---

## Importing Your Legal Stardew Valley PC `1.6.15` Files

Garden Launcher ships **0% copyrighted game files**. Provide your own legal **Stardew Valley PC 1.6.15** copy (Steam or GOG):

1. Compress your PC Stardew Valley `1.6.15` folder into `.zip`, `.rar`, or `.7z` (or copy the folder directly) to your iPhone/iPad.
2. Open **Garden Launcher** → choose language (**English** / **Tiếng Việt**) → tap **Import Game Data** and pick your archive or folder.
3. Wait until all **4 core checkmarks** turn green, then swipe the app closed and reopen it.

*(Manual copy location in Apple Files app: `On My iPhone → Garden Launcher → StardewValley/` containing `Content/`, `Stardew Valley.dll`, `StardewValley.GameData.dll`, `xTile.dll`, and `BmFont.dll`.)*

---

## Upgrading Safely

- Install the new `v2.0.6.1` `.ipa` directly **over** your existing app using the **same Bundle ID**.
- **Do NOT delete/uninstall** the old app first — all Saves, Mods, Profiles, and Settings stay 100% intact.

# Installation Guide — LiveContainer + StikDebug (Recommended for ⚡ ARM64 JIT)

**English** · [Tiếng Việt](vi/install-livecontainer.md) · [← Back to Installation Hub](../INSTALL.md)

| Supported iOS | Requires Computer? | Supported Editions | Price |
| :--- | :--- | :--- | :--- |
| iOS 15.0 – 27+ | First-time setup only | **0% JIT** & **⚡ ARM64 JIT** *(A10–A19 / M1–M4, iOS 16–27 TXM)* | Free |

LiveContainer lets you install Garden Launcher **without using up Apple's 3-app limit** and allows keeping **multiple isolated modpack containers** (e.g., one for Stardew Valley Expanded and one for vanilla Co-op).

---

## Prerequisites

- A computer running Windows, macOS, or Linux + USB cable *(one-time setup)*
- **[iloader](https://github.com/nab138/iloader/releases)** on your computer
- **[LocalDevVPN](https://apps.apple.com/us/app/localdevvpn/id6755608044)** from the App Store
- **[StikDebug](https://github.com/StephenDev0/StikDebug/releases)** *(required for ⚡ ARM64 JIT on iOS 17.4 – 27+)*
- Garden Launcher IPA from [Latest Releases](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest):
  - **Recommended:** `Garden-Launcher-2.0.6.1-JIT-iOS16-27.ipa` *(iOS 16–27+)*
  - **Or 0% JIT:** `Garden-Launcher-2.0.6.1-iOS16-27.ipa`

---

## 1. Install LiveContainer + SideStore

1. Connect your iPhone/iPad to your computer via USB and tap **Trust**.
2. Open **iloader**, sign in with your Apple ID, and under **Installers** choose:
   - **LiveContainer + SideStore (Stable)** on iOS 15 – 26.3
   - **LiveContainer + SideStore (Nightly)** on iOS 26.4+
3. On your iPhone/iPad, trust your Apple ID in **Settings → General → VPN & Device Management**.
4. **iOS 16+:** Enable **Developer Mode** in **Settings → Privacy & Security → Developer Mode** and reboot.
5. Turn on **LocalDevVPN**, open **LiveContainer**, and complete its initial SideStore certificate import prompt.

---

## 2. Install Garden Launcher inside LiveContainer

1. Open **LiveContainer → Apps** tab.
2. Tap **`+`** in the top-right corner and pick your downloaded `Garden-Launcher-2.0.6.1-*.ipa`.
3. Choose **Private App** *(recommended so each container has clean isolated Documents/Mods/Saves)*.

---

## 3. Configure LiveContainer Settings

### For **0% JIT** (`Garden-Launcher-2.0.6.1-iOS16-27.ipa`)
1. Long-press **Garden Launcher** in LiveContainer → tap **Settings**.
2. Enable **Fix File Picker** (if needed on older LiveContainer builds).
3. Launch directly — **no StikDebug or JIT needed!**

### For **⚡ ARM64 JIT** (`Garden-Launcher-2.0.6.1-JIT-iOS16-27.ipa`)
1. Install **StikDebug** via SideStore (inside or alongside LiveContainer) and place its pairing file using **iloader → Manage Pairing File → Place**.
2. Long-press **Garden JIT** inside LiveContainer → tap **Settings**:
   - Turn **ON** **`Launch with JIT`**.
   - Set **JIT Enabler** to **StikDebug** (or **SideStore** on iOS 16).
   - **iOS 26 / iOS 27 TXM devices (A15–A19 / M2–M4):** Garden Launcher JIT (`v2.0.5+`) automatically bundles `universal.js`, exports it to `Documents/universal.js`, and configures `LCAppInfo.plist` for LiveContainer automatically!
   - In **StikDebug → Settings**, make sure **Silent Audio** and **Background Location** are enabled.
3. Turn on **LocalDevVPN** and tap **Run** on **Garden JIT** inside LiveContainer.
4. Once loaded, open **Mod Garden** (3-finger double-tap) — the sidebar badge will show **`ARM64 JIT`** along with the active JIT engine tier (Modes 1–5).

---

## 4. Import Stardew Valley PC `1.6.15` Files

Follow **[Step 2 — Import Your Legal Stardew Valley PC 1.6.15 Files](../INSTALL.md#step-2--import-your-legal-stardew-valley-pc-1615-files)** right inside Garden Launcher's first-run screen (tap **Import Game Data**).

> [!TIP]
> **Multiple Modpacks:** In LiveContainer, long-press **Garden JIT → Manage Data Folders** to create separate containers (e.g., `SVE-Modded` vs `Clean-Coop`) without reinstalling the IPA!

---

## Weekly Refresh Reminder

1. Turn on **LocalDevVPN** on Wi-Fi.
2. Open **SideStore** (inside LiveContainer) → **My Apps → Refresh All**.

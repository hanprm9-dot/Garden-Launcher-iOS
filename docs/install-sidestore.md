# Installation Guide — SideStore (0% JIT & ⚡ ARM64 JIT)

**English** · [Tiếng Việt](vi/install-sidestore.md) · [← Back to Installation Hub](../INSTALL.md)

| Supported iOS | Requires Computer? | Supported Editions | Price |
| :--- | :--- | :--- | :--- |
| iOS 14.0 – 27+ | First-time setup only | **0% JIT** & **⚡ ARM64 JIT** *(iOS 16+ via StikDebug)* | Free |

> [!NOTE]
> A computer (Windows, macOS, or Linux) is only needed **once** to install SideStore and generate your device pairing file. After setup, you refresh apps directly on your iPhone/iPad over Wi-Fi.

---

## Prerequisites

- A computer running Windows, macOS, or Linux + USB cable (Lightning / USB-C)
- **Windows only:** [iTunes](https://apps.microsoft.com/detail/9pb2mz1zmb1s) (non-Microsoft-Store or Store Apple Devices drivers)
- **Linux only:** `usbmuxd` installed and running
- **[iloader](https://github.com/nab138/iloader/releases)** on your computer (installs SideStore and places pairing files automatically)
- **[LocalDevVPN](https://apps.apple.com/us/app/localdevvpn/id6755608044)** from the App Store on your iPhone/iPad
- An Apple ID and a device passcode enabled *(required by iOS to generate a pairing file)*
- Garden Launcher IPA from [Latest Releases](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest):
  - **0% JIT:** `Garden-Launcher-2.0.6.1-iOS14-15.ipa` (iOS 14–15) or `Garden-Launcher-2.0.6.1-iOS16-27.ipa` (iOS 16–27+)
  - **⚡ ARM64 JIT (iOS 16+):** `Garden-Launcher-2.0.6.1-JIT-iOS16-27.ipa`

---

## 1. Install SideStore & Enable Developer Mode

1. Connect your iPhone/iPad to your computer via USB and tap **Trust** on your device.
2. Open **iloader** on your computer and sign in with your Apple ID.
3. Under **Installers**, install **SideStore (Stable)**.
4. On your iPhone/iPad, trust your Apple ID profile:
   - Go to **Settings → General → VPN & Device Management → [Your Apple ID] → Trust**.
5. **iOS 16+ only — Enable Developer Mode:**
   - Go to **Settings → Privacy & Security → Developer Mode** and toggle it **ON** (your device will restart).
   - *(Note: The Developer Mode menu only appears after sideloading an app like SideStore.)*
   - After restarting, tap **Turn On** and enter your passcode.

---

## 2. Sideload Garden Launcher via SideStore

1. Open **LocalDevVPN** and tap **Connect** (keep it enabled whenever using SideStore).
2. Open **SideStore** and go to the **My Apps** tab.
3. Tap the **`+`** button in the top-left corner and select your downloaded `Garden-Launcher-2.0.6.1-*.ipa`.
4. Wait for installation to finish — **Garden Launcher** (or **Garden JIT**) will appear on your Home Screen.

> [!TIP]
> **Using Standard `0% JIT`?** You are completely done with sideloading! Skip straight to **[Importing Stardew Valley PC 1.6.15 Files](../INSTALL.md#step-2--import-your-legal-stardew-valley-pc-1615-files)**.

---

## 3. Enabling ⚡ ARM64 JIT with StikDebug *(Optional — JIT IPA Only)*

Only follow this section if you installed **`Garden-Launcher-2.0.6.1-JIT-iOS16-27.ipa`** (iOS 16.0 – 27+).

### Setup StikDebug (One-Time)
1. Download the latest **StikDebug** IPA from [StephenDev0/StikDebug Releases](https://github.com/StephenDev0/StikDebug/releases) and install it through SideStore.
2. Connect your iPhone/iPad to your computer, open **iloader → Manage Pairing File**, and click **Place** next to **StikDebug**.
3. On your iPhone/iPad, turn on **LocalDevVPN** and open **StikDebug** once to verify it detects your device.

### Extra Settings for iOS 26 / iOS 27 (TXM & Non-TXM)
1. Open **StikDebug → Settings** and enable **Silent Audio** and **Background Location** (allow location access when prompted).
2. Check your device type in StikDebug:
   - **TXM devices (A15–A19 / M2–M4 on iOS 26/27):** Garden Launcher JIT bundles `universal.js` and auto-exports it to **`Files → On My iPhone → Garden JIT → universal.js`**. Select `universal.js` as your JIT script in StikDebug.
   - **Non-TXM devices (A12–A14 / M1 on iOS 26):** Garden Launcher uses **Mode 4 Mirrored RX/RW** automatically — no extra script needed!

### Launching with JIT
1. Turn on **LocalDevVPN** (must be on Wi-Fi; on cellular, briefly enable Airplane Mode + LocalDevVPN until launch completes).
2. Open **StikDebug** → tap **Connect App** → choose **Garden JIT**.
3. Once the game opens, **Mod Garden** will display **`ARM64 JIT`** in the sidebar badge.

---

## Weekly Refresh Reminder

Free Apple ID apps expire after **7 days**. Before they expire:
1. Turn on **LocalDevVPN** on Wi-Fi.
2. Open **SideStore → My Apps → Refresh All**.

# Installation Guide — TrollStore, Sideloadly & Certificates

**English** · [Tiếng Việt](vi/install-trollstore-cert.md) · [← Back to Installation Hub](../INSTALL.md)

---

## TrollStore

| Supported iOS | Requires Computer? | Supported Editions | Price |
| :--- | :--- | :--- | :--- |
| iOS 14.0 – 17.0 *(excluding 16.7.x+ / 17.0.1+)* | No | **0% JIT** & **⚡ ARM64 JIT** *(permanent)* | Free |

1. Install **TrollStore** on your device by following [ios.cfw.guide/installing-trollstore](https://ios.cfw.guide/installing-trollstore/).
2. Download the matching IPA from [Latest Releases](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest):
   - **iOS 14.0 – 15.x:** `Garden-Launcher-2.0.6.1-iOS14-15.ipa`
   - **iOS 16.0 – 17.0 (0% JIT):** `Garden-Launcher-2.0.6.1-iOS16-27.ipa`
   - **iOS 16.0 – 17.0 (⚡ ARM64 JIT):** `Garden-Launcher-2.0.6.1-JIT-iOS16-27.ipa`
3. Open the downloaded `.ipa` in Safari / Files → tap **Share** → choose **TrollStore** → tap **Install**.
4. *(JIT IPA only)* Inside TrollStore, tap **Garden JIT** → **Open with JIT** (permanent native JIT — zero VPN or PC needed!).
5. Proceed to **[Step 2 — Import Stardew Valley PC 1.6.15 Files](../INSTALL.md#step-2--import-your-legal-stardew-valley-pc-1615-files)**.

---

## Sideloadly

| Supported iOS | Requires Computer? | Supported Editions | Price |
| :--- | :--- | :--- | :--- |
| iOS 14.0 – 27+ | Yes (refresh every 7 days) | **0% JIT** | Free |

1. Install **[Sideloadly](https://sideloadly.io/)** on your Windows or macOS computer *(Windows users also need iTunes installed)*.
2. Download the matching **0% JIT** IPA from [Latest Releases](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest):
   - `Garden-Launcher-2.0.6.1-iOS14-15.ipa` (iOS 14–15)
   - `Garden-Launcher-2.0.6.1-iOS16-27.ipa` (iOS 16–27+)
3. Connect your iPhone/iPad via USB, drag the `.ipa` into Sideloadly, enter your Apple ID, and click **Start**.
4. On your device:
   - Trust your Apple ID in **Settings → General → VPN & Device Management**.
   - *(iOS 16+)* Enable **Developer Mode** in **Settings → Privacy & Security → Developer Mode** and reboot.
5. Proceed to **[Step 2 — Import Stardew Valley PC 1.6.15 Files](../INSTALL.md#step-2--import-your-legal-stardew-valley-pc-1615-files)**.

---

## Signing Certificate (KSign / ESign / Feather)

| Supported iOS | Requires Computer? | Supported Editions | Price |
| :--- | :--- | :--- | :--- |
| iOS 14.0 – 27+ | No *(for 0% JIT)* | **0% JIT** *(recommended)* | Free / Paid |

> [!WARNING]
> Free leaked enterprise certificates can be revoked by Apple at any time, which prevents the app from opening until re-signed. Always back up your **Saves** via **Mod Garden → Saves → Export** regularly, or use a paid personal Apple Developer Certificate / SideStore.

1. Download the matching **0% JIT** IPA from [Latest Releases](https://github.com/hanprm9-dot/Garden-Launcher-iOS/releases/latest):
   - `Garden-Launcher-2.0.6.1-iOS14-15.ipa` (iOS 14–15)
   - `Garden-Launcher-2.0.6.1-iOS16-27.ipa` (iOS 16–27+)
2. Import the `.ipa` into **KSign**, **ESign**, or **Feather**.
3. Sign with your certificate *(keep Bundle ID `com.gardenlauncher.sdvios` unchanged when upgrading so your Saves & Mods are preserved!)* and tap **Install**.
4. If prompted on first open, trust the certificate under **Settings → General → VPN & Device Management**.
5. Proceed to **[Step 2 — Import Stardew Valley PC 1.6.15 Files](../INSTALL.md#step-2--import-your-legal-stardew-valley-pc-1615-files)**.

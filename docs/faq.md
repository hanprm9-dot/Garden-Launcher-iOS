# ❓ FAQ & Troubleshooting

[← Back to README](../README.md)

---

### Which iOS / iPadOS versions are supported?
Garden Launcher supports **iOS & iPadOS 14.0 through 27+** via **three official IPAs**:
- **`Garden-Launcher-2.0.6-iOS14-15.ipa`** — for **iOS / iPadOS 14.0 – 15.x** *(0% JIT · Classic `UIApplicationDelegate`)*.
- **`Garden-Launcher-2.0.6-iOS16-27.ipa`** — for **iOS / iPadOS 16.0 – 27+** *(0% JIT · Modern `UIScene` / `SDVSceneDelegate`)*.
- **`Garden-Launcher-2.0.6-JIT-iOS16-27.ipa`** — for **iOS / iPadOS 16.0 – 27+** *(⚡ ARM64 Mono JIT via StikDebug / LiveContainer / TrollStore)*.

---

### Will updating erase my Saves or Mods?
**No!** Install the new `.ipa` directly **over** your existing app using the **same Bundle ID** (`com.gardenlauncher.sdvios`). Do **not** uninstall the old version first.

---

### How do I switch language between English and Tiếng Việt?
- On first launch of `v2.0.0`, a language picker lets you choose **English** (default) or **Tiếng Việt**.
- Anytime afterward, open **Mod Garden** (3-finger double-tap) and tap the **`EN | VI`** pill in the topbar (or switch inside **Controls → Engine** / **About**). Everything updates live — no restart required!

---

### Why were the Restart buttons removed in v2.0.0?
Calling `_exit(0)` to force-quit an iOS app can look like a crash to iOS Jetsam / SpringBoard and interrupt pending background file flushes. Simply swipe the app closed from the iOS App Switcher and reopen it whenever SMAPI needs to reload newly installed mods.

---

### My game crashes on launch or runs out of RAM (4GB / 6GB iPhones)
Heavy expansion modpacks (SVE + Ridgeside + East Scarp + HD assets) can approach iOS's per-app memory ceiling (Jetsam). To maximize stability:
1. Open **Mod Garden → Controls & HUD → Engine**:
   - Enable **Reduce Rain / Weather** and **RAM Warning Alerts (85% / 90%)**.
   - Set **Battery Saver FPS** to **45 FPS** or **30 FPS**.
   - Keep **Auto-Trim Large Logs** enabled.
2. When the **85% / 90% RAM alert** appears, tap **SAVE** in-game immediately to protect your day's progress.
3. Open **Mod Garden → Library** and check **Diagnostics** for broken/duplicate/Android-edition mods.

---

### How do I transfer a Save from PC or Android?
1. Zip your save folder (e.g. `MyFarm_123456789.zip`).
2. Open **Mod Garden → Saves → Import Save**.
3. Garden Launcher automatically strips UTF-8 BOMs, fixes APFS filename casing, synthesizes missing `SaveGameInfo`, and backs up any existing save to `Documents/Saves_Backup/`.

---

### How do I report a bug?
Open **Mod Garden → Bug Report** directly inside the app! Describe the issue, optionally attach up to 3 screenshots or short clips, and tap **Send Bug Report**. Your iOS container UUID and LAN IPs are automatically masked before `ErrorLogs.zip` is uploaded.

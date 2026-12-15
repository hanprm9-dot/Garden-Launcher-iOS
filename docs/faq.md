# FAQ & Troubleshooting

**English** · [Tiếng Việt](vi/faq.md) · [← Back to README](../README.md) · [Installation Hub](../INSTALL.md)

---

### Which iOS / iPadOS versions and editions are available?
Garden Launcher `v3.0.11` ships **three official IPAs** for **iOS & iPadOS 14.0 – 27+**:
- **`Garden-Launcher-3.0.11-iOS14-15.ipa`** — **0% JIT + Real Harmony Engine**, Classic `UIApplicationDelegate` (`iOS 14.0 – 15.x`).
- **`Garden-Launcher-3.0.11-iOS16-27.ipa`** — **0% JIT + Real Harmony Engine**, Modern `UIScene` (`iOS 16.0 – 27+`).
- **`Garden-Launcher-3.0.11-JIT-iOS16-27.ipa`** — **⚡ ARM64 Mono JIT + 5-Tier Native Harmony** (`iOS 16.0 – 27+`, A10–A19 / M1–M4 via LiveContainer + StikDebug or TrollStore).

---

### Will updating erase my Saves or Mods?
**No!** Install the new `.ipa` directly **over** your existing app using the **same Bundle ID** (`com.gardenlauncher.sdvios` for 0% JIT, or `com.gardenlauncher.sdvios.jit` for JIT). **Never uninstall the old app first.**

---

### How do I switch language between English and Tiếng Việt?
- On first launch, choose **English** or **Tiếng Việt**.
- Anytime afterward, open **Mod Garden** (3-finger double-tap) and tap the **`EN | VI`** toggle in the top-right bar (or switch under **Settings → Engine**). Everything updates live without restarting.

---

### Mod Garden says `Missing DLL file` (e.g., `SDV-Radiance`)
This means the installed mod folder has `manifest.json` declaring an `EntryDll`, but the compiled `.dll` is missing — usually because:
1. You downloaded a **GitHub `Source code (zip)`** (contains `.csproj`/`src/` without `.dll`), **or**
2. You installed a **translation-only pack (`i18n/`)** without installing the main mod first.

**Fix:** Delete the broken mod folder in **Mod Garden → Library**, download the compiled **Main Files `.zip`** from **Nexus Mods**, and install it again.
*(Tip for **SDV-Radiance**: since iOS runs the PC engine, open Generic Mod Config Menu or bind `F6` and set the performance preset to **Low Spec** or **Performance** for smooth FPS.)*

---

### Endless "Saving..." screen with SpaceCore / Polyamory Sweet
- Garden Launcher `v2.0.6+` includes an automatic **Zero-Harmony SpaceCore Serializer Bridge** that fixes custom location serialization crashes (e.g., `LantanaLagoon`).
- Make sure you installed the **official PC 1.6 version** of **SpaceCore** from Nexus Mods — **not** an Android SMAPI `-nrt` fork.

---

### Touch Controls Tips (`v2.0.6.1`)
- **Accurate Hoeing, Planting & Watering:** In Tap-to-Move, holding a **Hoe** and tapping diggable dirt walks up and hoes like Stardew Mobile (never auto-switches to Hoe); tapping adjacent diagonal tiles plants and waters the exact tapped tile.
- **Auto-Tool:** Defaults to **OFF** in `v2.0.6.1` (enable under **Mod Garden → Controls → Smart Assist & Combat** if desired; works on both taps and the `USE` button while protecting Fishing Rod, Slingshot, Bombs, Seeds, and placeables).
- **Chopping Trees / Mining Rocks:** Press and **hold** on trees/rocks to chop or mine like Stardew Mobile (release to stop).
- **Moving Furniture:** Hold a piece of furniture and drag directly anywhere in the room (green/red grid + `PUT`/`X` confirmation pills). To pick up placed furniture (including rugs & wall decor), press **`USE` with an empty hand** or **long-press** on it in Tap-to-Move.
- **Edit Layout Bar blocking a button?** Drag the **Edit Layout** top toolbar anywhere on screen, or tap **`Down` / `Up`** (`Xuống` / `Lên`) to flip it instantly.

---

### Game crashes or runs out of RAM on 4GB / 6GB iPhones
Heavy expansion packs (SVE + Ridgeside + East Scarp) can approach iOS's Jetsam memory ceiling:
1. Open **Mod Garden → Controls & Engine**:
   - Enable **Reduce Rain / Weather** and **RAM Warning Alerts (85% / 90%)**.
   - Set **Battery Saver FPS** to **45 FPS** or **30 FPS**.
   - Keep **Telemetry HUD** optional (you can toggle it ON in Settings to monitor live RAM & real game FPS).
2. When an **85% / 90% RAM warning** appears, tap **SAVE** in-game to protect your progress.
3. Open **Mod Garden → Library** and check **Diagnostics** for duplicate, broken, or Android-edition mods.

---

### How do I report a bug?
Open a **[GitHub Issue](https://github.com/hanprm9-dot/Garden-Launcher-iOS/issues/new/choose)** or ask in our **[Discord Server](https://discord.gg/tuTKv9xQ2Z)** — attach your **`SMAPI-latest.txt`** (copyable directly from **Mod Garden → Console Log**).

# Modding Guide

**English** · [Tiếng Việt](vi/modding.md) · [← Back to README](../README.md) · [Installation Hub](../INSTALL.md)

Garden Launcher bundles **SMAPI 4.5.2** (LGPL-3.0) and the built-in **Mod Garden** manager so you can install, diagnose, and configure PC 1.6 mods directly on iPhone/iPad.

---

## Opening Mod Garden

- **In-Game:** **Double-tap with 3 fingers** anywhere on screen after loading finishes.
- **Applying Mod Changes:** After installing or toggling mods, swipe the app closed from the iOS App Switcher and reopen it so SMAPI loads your changes cleanly.

---

## Installing Mods (Zero Manual Unzip)

1. Download **PC Stardew Valley 1.6** mods from [Nexus Mods](https://www.nexusmods.com/stardewvalley) or [ModDrop](https://www.moddrop.com/stardew-valley).
2. Open **Mod Garden → Install**.
3. Tap **Pick Mod Files** (supports `.zip`, `.rar`, `.7z`, `.tar.gz`, `.xnb`) or **Pick Mod Folder** — multi-select is supported.
4. Review the parsed preview (automatic dependency & conflict scan) and tap **Install All** (tap **Undo** to revert if needed).

> [!CAUTION]
> **Avoid these 3 common download mistakes:**
> 1. **Do NOT install SMAPI Android (`-nrt` / `-android`) forks** (e.g., `SpaceCore-nrt`). Garden Launcher runs **Stardew Valley PC 1.6.15** — always install the **official PC 1.6 version** from Nexus Mods!
> 2. **Do NOT download GitHub `Source code (zip)`** for C# mods (such as `SDV-Radiance`). Source repos contain `.csproj`/`.cs` files without the compiled `.dll` and will show `Missing DLL file`. Always download the compiled **Main Files** `.zip` from **Nexus Mods** (or compiled Release assets).
> 3. **Do NOT install old Stardew 1.5 / Harmony 1.2 mods** — only SMAPI 4.x / Stardew 1.6 builds are compatible.

---

## 0% JIT vs ⚡ ARM64 JIT Compatibility (`v3.0.0`)

| Mod Category | Standard (`0% JIT`) | ⚡ ARM64 JIT Edition |
| :--- | :---: | :---: |
| Content Patcher (`[CP]`) packs, Retextures, Portraits, Translations (`i18n`) | Full Support | Full Support |
| Major Expansions (*Stardew Valley Expanded*, *Ridgeside Village*, *East Scarp*) | Full Support | Full Support *(faster load)* |
| Frameworks (*Farm Type Manager*, *SpaceCore*, *Generic Mod Config Menu*) | Full Support | Full Support |
| Harmony C# Detour Mods (*Portraiture*, *HD Portraits*, *UI Info Suite 2*, *CJB*, *Automate*, etc.) | **Full Support** *(Mono 8.0.33 Interpreter Detour — 0% JIT!)* | **Full Support** *(5-tier Native ARM64 patcher)* |
| Shader Mods (`.mgfxo` GLSL ES, e.g., *SDV-Radiance*) | Full Support *(use Low Spec / Performance preset on mobile)* | Full Support *(fastest frame pacing)* |

> [!TIP]
> **Harmony Safe Mode (`v3.0.0`):** If a specific mod ever causes trouble, you can toggle **Harmony Mod Engine** OFF in **Mod Garden → Controls & Engine → Engine** and restart the app.

---

## Mod Garden Tools (Library & Console Tabs)

- **Library Tab:** Toggle mods ON/OFF, edit `config.json` visually with sliders & checkboxes, switch **Mod Profiles** (*All ON*, *Safe Mode*, or custom profiles), and run **Fix APFS Case** for mods with mismatched upper/lowercase filenames.
- **Automated Diagnostics:** Scans installed mods and `SMAPI-latest.txt` for missing dependencies, duplicate `UniqueID`s, Content Patcher `Action: Load` conflicts, portrait pack overrides, Android `-nrt` forks, legacy Harmony 1.2 DLLs, and GitHub source-code ZIPs missing their `.dll`.
- **Console Log Tab:** View live `SMAPI-latest.txt`, `engine-latest.log`, and `launcher-boot.log` on-device with error filtering and 1-tap copy/share.

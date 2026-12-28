# Changelog

All notable changes to **Garden Launcher iOS** are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/).

---

## [3.0.16] — 2026-12-28

- Fixed Professor Snail's Island Field Office (FieldOfficeMenu) touch donations so 1-tap auto-donates fossils cleanly without snapping them back to the backpack.
- Fixed Ginger Island Pirate Cove Darts minigame touch controls: aligned uiScreen ESC hit-testing, synced SInputState keyboard/ESC quit, and preserved exact BackBuffer dart aim.
- Guarded OALSoundBuffer.BindDataBuffer against DivideByZeroException when background audio cue mods load .ogg tracks before OpenAL buffer state is ready.

---

## [3.0.15] — 2026-12-21

- Fixed missing iOS keyboard on NumberSelectionMenu (e.g. Stardew Valley Fair wheel) with direct tap-to-type and cooldown retry.
- Fixed dropped items immediately magnetizing back into inventory by tagging DroppedByPlayerID and applying a 2.5s return cooldown.
- Enforced cooperative GC (MONO_THREADS_SUSPEND=coop) on ARM64 JIT to eliminate random SIGABRT crashes, refined A13/A14 TXM detection, and added image-relative crash offsets.

## [3.0.14] — 2026-12-19

- Fixed the two-column Bug Report layout on iPad.
- Fixed the invalid TileSheet reference black-screen loop on map reload.
- Enabled touch for SMAPI overlays on ItemGrabMenu, including Chests Anywhere.

## [3.0.13] — 2026-12-18

- **Chest & Inventory (`MobileInventoryShopHelper.cs`)**: Fixed item duplication, ghost 0-stack items, stuck cursor `heldItem`, ground drops when backpack is full, silent deletion on `InventorySlice` (>72-slot chests), false-positive `InventoryMenu.rightClick` native routing, paginated `cc.name` slot indexing, and `X1`/`1/2` mode persistence across `Chest.ShowMenu()`.
- **ARM64 JIT Harmony IL Sanitizer (`patch_harmony_v3`)**: Fixed `SpaceCore` `NPC.draw` `InvalidProgramException` on ARM64 JIT via forward stack-depth `ConsumerNeedsInt32` tracing, unary `conv.i4` guard in Pass 2 Case B, and branch/switch/EH target protection.
- **iOS 26/27 TXM Mirrored Pool (`main_jit.m`) & Bug Report (`BugReport.m`)**: Expanded TXM Mode 5 to a multi-slab pool (96–128 MB demand-paged before detach) + `__PAGEZERO` null-write guards eliminating `_mono_codegen -> _jbzer0` `SIGSEGV`; bundled `jit-status.log` & `harmony-status.log` in in-app bug reports.

---

## [3.0.12] — 2026-12-16

- Fixed shader lighting (MGFX9 LEB128 + VerticalToolbar SpriteBatch), black loading screens; full launch exception logs.
- Restored Bug Report tab: images only, up to 3 photos + ZIP logs → Discord Forum #bug-reports.
- Garden Menu: auto-pause, responsive sidebar; fixed trailing Toggle/Delete buttons for long Mod Library names.
- Edit Layout: higher-contrast buttons, 1-tap Auto-Arrange, uniform auto-added PC mod key sizes.

---

## [3.0.11] — 2026-12-16

- **ARM64 JIT & TXM Startup Fixes**:
  - Fixed iOS 26/27 TXM detection in `main_jit.m` (POSIX `stat()` + `ENOENT` guard for `/private/preboot`, `TXM`/`TXMCode`/`TXMData` IOKit check returning inconclusive `-1` instead of `0` on sandbox redaction), increased `CS_DEBUGGED`/`P_TRACED` waits, and allowed TXM step-5 fallback.
  - Made `scripts/jit/universal.js` stop-packet register parsing case-insensitive with `p20`/`p10`/`p0`/`p1` fallback reads and bounded retries instead of aborting on non-register stops.
- **Universal Harmony & IL Patcher Fixes**:
  - Injected `DMDCecilGenerator.AllowDmdAccesses` in `v3-MonoMod.Common.dll` for `0% JIT` (`AccessTools.FieldRefAccess`/`MethodDelegate`/`ReversePatch`), added `[IgnoresAccessChecksTo]` in `main_jit.m` (Pintail/StardewUI), raised `SDV_MAX_SUPERSEDED_REPLS` to `64`, expanded JIT trampoline pools to 8 pages, preserved core game `.pdb` files, and generalized `SanitizeMonoCompatIL`.
- **Zero-Conflict Controller, Convenient Inventory & Mod UI Fixes (`SDVMobileControls`)**:
  - Fixed controller inputs for **Convenient Inventory** & SMAPI mods (`SInputState.TrueUpdate` now receives fresh raw gamepad states on Frame N; stopped `LB`/`RB`/`LT`/`RT` hijacking on Harmony-patched `InventoryPage`/`CraftingPage`/`MenuWithInventory`/`InventoryMenu.rightClick` menus; synced `ExternalGamepadActive` on mode change & save load).
  - Added live **Show Controller Cursor** (`gpcursor`, default ON) toggle in Settings → Controls for controller menu & R-Stick cursor visibility.
  - Respected SMAPI `IInputHelper.Suppress(SButton)` on external peripherals, replaced hardcoded chest/shop/crafting/fishing mod lists with generic Harmony detection, propagated `ScrollWheelValue`, replaced mine-floor screenshot hack with `TranspilerMineFloorDraw`, and fixed hold-A crafting / QuickSave rollback / OGG stereo & LRU protection / large-modpack boot timeout.

---

## [3.0.10] — 2026-12-13

- **Fixed Load & Sleep Save Failure with SpaceCore (`0% JIT` + Harmony)**: Updated `sdv_harmony_allow_field` and `sdvWidenSingleMonoMethodFlags` in `ModGarden/HarmonyEngine.m` to widen `Family (4) → FamORAssem (5)` (`protected internal`) and `FamANDAssem (2) → Assembly (3)` (`internal`) instead of `Public (6)`. Keeps `IsPublic == false` so `XmlSerializer` never reflects non-`[XmlIgnore]` `protected` members (such as `StardewValley.NPC.extraDialogueMessageToAddThisMorning`), resolving `XmlConstructorInaccessible`, empty Load screen ("No Saved Games Found"), and infinite "Saving..." hangs while retaining full `[IgnoresAccessChecksTo]` access for `DMDASM` wrappers.
- **Cleaner Console Log Filtering**: Reworded the LAN/Co-op `ManagedLz4NetCompression` `INFO` log to remove the `DllNotFoundException` substring so the Console Err/Warn filter no longer flags it as a false-positive red error.

---

## [3.0.9] — 2026-12-13

- **Critical Gameplay, UI & Inventory Fixes**: Fixed first-launch `SDVLanguageWelcomeViewController` softlock, permanent furniture deletion on remote placement/pickup (`Stack == 0`), `Chest.clearNulls()` neighbor item overwrite in Better Chests / Expanded Storage, 6 arcade minigames per-frame touch reset, `VirtualGamepad` (`mode = 0`) touch deadlock, QuickLoad machine/Hopper catch-up, Hold-to-Walk tool guard, Edit Layout pinch tracking, Shift/Ctrl menu chord touches, Golden Coconut `GeodeMenu` stuck stack, and stuck external mouse buttons.
- **Audio, Harmony & IL Patcher Hardening**: Protected playing/paused BGM from `.ogg` LRU eviction, switched `_lazyPaths` to `ConditionalWeakTable`, fixed OpenAL Watchdog vs iOS audio interruptions (`sdv_is_audio_interrupted`), fixed `Respect Mute Switch` (`OSStatus -50`) & `AVAudioSessionMediaServicesWereResetNotification`, fixed Vorbis 3ch/5.1 downmix, fixed dead branch targets in `EnsureHarmonyPatched` & `ConfigureBufferedEngineLogger`, fixed chained-float `Conv_I4` truncation + branch/EH retargeting in `SanitizeMonoCompatIL`, and preserved stacked 0% JIT Harmony detours on unpatch/re-detour.
- **ARM64 JIT, StikDebug TXM & Launcher Hardening**: Eliminated all TLS accesses from `sdv_wx_sig_handler` (`0 TLVP_LOAD`), enforced `-march=armv8-a+nolse -mno-outline-atomics`, added per-slot seqlocks and overlapping cross-chunk `memmove` (`jmmov00`), fixed `universal.js` `vCont;S` stop-packet handling & exit guards, fixed IOKit/preboot TXM detection & `SIGTRAP` guards, hardened `libarchive`/SaveSlot atomic writes/Case-Healer/CoreHaptics, and refactored `MobileControlsEngine` into 5 `partial` files + extracted `scripts/jit/{main_jit.m,universal.js}`.

---

## [3.0.8] — 2026-12-12

- **Fixed 100% Audio Loss & `UI Info Suite 2` Crash**: Promoted `SoundEffect._duration` and `SoundEffect..ctor(Stream)` from `private` to `internal` in `MonoGame.Framework.dll` (0 token shifts), eliminating Mono `FieldAccessException` / `MethodAccessException`, OpenAL `32/32` source leaks, `InstancePlayLimitException` log storms, and thermal spikes across all 3 editions.
- **OpenAL & iOS Audio Session Hardening**: Moved `GardenOggDecoder.EnsureLoaded` to `IL_0000` (before `ReserveSource()`), added `SoundEffectInstancePool.StopPooledInstances` before 6-track LRU eviction, added `OggS`/`RIFF` header sniffing, and debounced duplicate `UISceneDidActivate` + `UIApplicationDidBecomeActive` `AVAudioSession` calls in `Embedded.m`.
- **Cleaner Logs, Faster Save Load & Build Gate**: Switched `SaveGame.*Serializer` Safe-Mode access to reflection (eliminates SMAPI's false-positive `Changed save serializer` warning), short-circuited `*.XmlSerializers.dll` `WARN` flushes in `GameHost`, and added a strict ECMA-335/Mono cross-type visibility verifier across all 5 patched assemblies in `patch_harmony_v3`.

---

## [3.0.7] — 2026-12-12

- **0% JIT Load Crash Fix**: Disabled Mono 8.0.33 `INTERP_OPT_TIERING` (`0x1005fb248`: `0x3f -> 0x2f`) before `mono_interp_init()`, eliminating `MINT_TIER_PATCHPOINT` NULL `SIGSEGV` and `tiering.c:102` `SIGABRT` during mod load while keeping all other interpreter opts active and saving 30–80 MB RAM.
- **Lazy `.ogg` Music LRU & `.ogg` SFX Stream Support**: Switched `OggStreamSoundEffect` to lazy loading with a 4-track LRU cache (0 MB / 0 ms at boot for SVE/RSV/East Scarp) and wired `SoundEffect.FromStream(Stream, bool isOgg)` + `"OggS"` sniffing to native `sdv_decode_ogg_memory`.
- **Mod Conflict & ARM64 JIT Hardening**: Neutralized unsafe `Texture2D` disposal on ReturnToTitle/QuickLoad (`PurgeNonCoreAssets`), neutralized raw `mprotect`/`MonoMethod*` writes (`SafeDetourNativePlatform` & `HarmonyLib.Memory.WriteJump`), fixed `const`-field `AllowFinalInstructions` abort + skipped JIT struct widening, extended mixed `int*float` IL sanitization, preserved custom mod `HUDMessage` subclasses + added `FinalizerMineFloorDraw`, and added Mode 1/2 JIT chunk bounds checks + APRR-safe 16-byte CMODX icache flush.

---

## [3.0.6] — 2026-12-12

- **Harmony, Mod Audio & ARM64 JIT (`#1, #3, #6, #9, #11, #33–#35, #37`)**:
  - Bundled native `stb_vorbis` `.ogg` decoder (`v3-monogame.dll` + `SDVModGarden`) for Stardew Valley Expanded & custom mod music, plus `[HarmonyReversePatch]` 0% JIT parity, SpaceCore custom monster QuickSave preservation, and consumer-aware IL sanitization.
  - Upgraded ARM64 JIT Harmony patching to 3-step CMODX `B #0` protocol with `±120 MB` trampoline scan & exact `(orig_method, orig_code)` matching, and upgraded the iOS 26/27 TXM pool to 4,096 slots with 3-way coalescing & cascading bump shrink.
- **Mod Compatibility & Zero-Conflict Gameplay (`#2, #4, #5, #7, #8, #10, #12–#18, #38, #40–#51`)**:
  - Routed chests, custom-currency shops, `GỌP`/`XẾP`, and Special Order DropBoxes through native `ItemGrabMenu`/`ShopMenu` callbacks for full **Better Chests**, **Expanded Storage**, **Convenient Inventory**, **UI Info Suite 2**, **Toolbar Icons**, **Fishing mods**, **Mail Framework Mod**, and **Content Patcher** map reload compatibility.
  - Replaced global `takingMapScreenshot` & `Game1.hudMessages.Clear()` hacks with targeted Harmony hooks, fixed `DayTimeMoneyBox` & `MobileMinigamePad` Safe Area sync, Level-Up profession clicks, Auto-Tool/Combat mod awareness, furniture pickup/drag, and Tap-to-Move adjacent walk fallthrough.
- **Launcher Utilities, Controls & Co-op LAN (`#19–#32, #36, #39`)**:
  - Added UTF-8 boundary-safe Vietnamese keyboard copying, complete Edit Layout Cancel rollback (`LayoutMagnet` + `CustomKeys`), recursive Save import/export with abort-on-backup-error, `.garden/locale_clones.json` hash tracking, multi-submod JSON5/UTF-16 Config Editor, JIT-aware update check, and 32 MB LZ4 Co-op OOM protection.

---

## [3.0.5] — 2026-12-11

- **ARM64 JIT Multi-Core & Memory Hardening (A10–A19 / M1–M4, iOS 16–27+)**:
  - Switched primary JIT Harmony detours to hardware-atomic 4-byte ARM64 `B #imm26` (plus proximity trampoline allocator & `code_size >= 16` guard), eliminating multi-core torn-read crashes and short-method overwrites.
  - Serialized JIT Harmony detours with semaphore locking + Coop GC-unsafe `mono_jit_info_table_find` lookup and doubled detour capacity to `4096`.
  - Added cross-thread TLS chunk generation invalidation (`g_jit_chunk_gen`/`g_mirror_chunk_gen`/`g_dirty_flush_gen`), cross-chunk Mode 4 mirror range writes, stricter ARMv8.1-LSE opcode guard (`bit15 == 0`), and `LSEnvironment` GC tuning parity.
- **0% JIT Harmony & Transpiler Parity (iOS 14–27+)**:
  - Added native `sdv_harmony_allow_field` (`MonoClassField` visibility widening, 0% RX writes) and pre-tiered `InterpMethod` redirection/restoration, plus `4096` detour slots.
  - Extended `FixTranspilerCompat` to `PatchProcessor.Patch()` so `[HarmonyTranspiler]` / `PatchAll()` mods receive the same PDB-stripped iOS fallback as manual `Harmony.Patch`.
- **Universal Anti-Crash Fixes (All 3 Editions · iPhone & iPad · iOS 14–27+)**:
  - Fixed Co-op LAN LZ4 initialization race (`dispatch_once`), ignored `SIGPIPE`, removed `SIGTRAP` interception (prevents LiveContainer/StikDebug traps), guarded `presentSafely:` on iPhone/iPad popovers, bounds-checked SHA prefixes, and added iOS 14–15 `delegate.window` fallback.

---

## [3.0.4] — 2026-12-11

- **Fixed `0% JIT` `SIGSEGV` on Virtual/Interface Harmony Calls (`MINT_CALLVIRT_FAST`)**: Marked detoured `orig_im`, `repl_im`, and stacked `prev_im` `InterpMethod` flags (`+0xc8` bit 2 = `optimized`) under Mono's `tiering_mutex` before publishing `optimized_imethod`, bypassing upstream `.NET 8.0.33` `tiering.c:145/152`'s inverted-tag bug (`pair->value = repl_im | 1` causing `+1` misaligned dereference faults) and preserving full virtual polymorphism & valuetype unboxing.
- **Fixed `SpaceCore.Patches.GameLocationPatcher` `TargetInvocationException` (`0% JIT` & `ARM64 JIT`)**: Added `GardenHarmonyBridge.FixTranspilerCompat` in `0Harmony.dll` to transparently redirect `GameLocationPatcher.Transpile_AnswerDialogueAction` to SpaceCore's built-in PDB-free `Transpile_AnswerDialogueActionMobile` whenever `SpaceCore.GetLocalIndexForMethod` returns `null` (when `Stardew Valley.dll`'s embedded PDB was stripped on iOS).

---

## [3.0.3] — 2026-12-11

- **Fixed `0% JIT` Launch Crash (Static Registrar Metadata Token Parity)**: Moved the Harmony GC pin store out of `SafeDetourRuntimePlatform` (`Type 0x02000003`) into an appended helper type (`SDViOS.GardenSafePinStore`) at the end of `SDViOS.dll`, preserving 100% bit-exact `TypeDef`, `FieldDef`, and `MethodDef` metadata tokens across all 47 original types (notably `SDViOS.AppDelegate..ctor` `0x06000040`) required by the `0% JIT` Static Objective-C Registrar.
- **Fixed `0% JIT` `SIGABRT` During Harmony Mod Loading (`Coop GC` State Transition)**: Wrapped `mono_interp_get_imethod` and `mono_interp_transform_method` inside `sdv_harmony_detour` with `mono_threads_enter_gc_unsafe_region` / `mono_threads_exit_gc_unsafe_region` (and decoupled `os_unfair_lock` from Mono runtime calls), fixing `Cannot transition thread from STATE_BLOCKING with DO_BLOCKING` when `mono_interp_transform_method` initializes classes or acquires `MonoCoopMutex` locks from P/Invoke.
- **Full `0% JIT` `protected` (`Family`) Method Call Parity (`0% RX Writes`)**: Added `GardenHarmonyBridge.AllowFinalInstructions` and inflated-generic / vtable-safe `MonoMethod` access widening (`Family` virtual → `FamORAssem`, non-virtual → `Public`), giving `0% JIT` full parity with `ARM64 JIT` even on `sealed`, `generic`, `struct`, and cross-hierarchy `protected` calls.

---

## [3.0.2] — 2026-12-10

- **Fixed `SpaceCore` `NPC.draw` `InvalidProgramException` (`0% JIT` & `ARM64 JIT`)**: Added `DMDCecilGenerator.SanitizeMonoCompatIL` in `MonoMod.Common` to normalize non-ECMA-335 mixed `int32`/`float` arithmetic emitted by PC transpilers (e.g. `SpaceCore 1.28.4` `AnimatedSpriteDrawExtrasPatch3`: `ldc.i4.4; mul; ldloc <Single>; mul` → `conv.r4` + `conv.i4`) with automatic short-branch widening.
- **Fixed `Json Assets` `HoeDirtPatcher` `InvalidProgramException` (`0% JIT` & `ARM64 JIT`)**: Added `GardenHarmonyBridge.SafeMethodReplacer` in `0Harmony` so replacing a `void` method (`HoeDirt.destroyCrop(bool)`) with an outdated mismatched-arity empty no-op (`DestroyCrop(Vector2, bool, GameLocation) {}`) emits exact stack-balanced `Pop` instructions (preserving branch labels & exception blocks) instead of underflowing the IL stack.

---

## [3.0.1] — 2026-12-10

- **Fixed Harmony `code=-4` on 19+ Stardew Methods (`0% JIT` & `ARM64 JIT`)**: Resolved the `.NET 8.0.33` Mono `class.c` `_can_access_member` `Family` (`protected`) visibility bug affecting `SpaceCore`, `Json Assets`, `Polyamory Sweet`, `Wandering Spouses`, `Mail Framework Mod`, `BETAS`, `Hugs and Kisses`, `MiscMapActionsProperties`, and `Garden Mobile Controls` (`InputState`), via `MonoMethod->skip_visibility`, `DMDCecilGenerator` ancestor inheritance, `sdv_harmony_allow_method` for `protected` mod patch handlers, and native `sdv_jit_can_access_field`/`method` hooks covering all 11 compiler/interpreter call sites.
- **Fixed `SIGABRT` Crash (`mono_class_from_mono_type_internal: implement me 0x00`)**: Stripped dangling `ParameterAttributes.HasDefault` flags lacking a `Constant` row in `MonoMod.Utils.Extensions.Clone(ParameterDefinition)`, eliminating crashes when mods call `MethodBase.GetParameters()` on patched methods with optional parameters.
- **Hardened `SafeDetourRuntimePlatform` & Diagnostics**: Patched `GetNativeStart` to return `MethodHandle.Value` (0% JIT safe), implemented thread-safe GC pinning in `Pin(MethodBase)`, removed extraneous `System.Private.CoreLib` reference from `v3-MonoMod.Common.dll`, and added `sdv_harmony_last_error` exact `MonoError` reporting.

---

## [3.0.0] — 2026-12-10

- **Real Harmony Engine for 0% JIT (`iOS 14–27+`)**: Built a native Mono 8.0.33 Interpreter Detour Engine (`MINT_TIER_ENTER_METHOD` + `InterpMethod->optimized_imethod` + selective `hot_reload` `no_inline` that keeps `.NET` BCL inlined at full speed while protecting game & mod methods). Runs full C# Harmony mods (Prefix, Postfix, Transpiler, Finalizer, Constructors, large structs, multi-mod stacking, `Unpatch`) with **0% executable memory writes** on stock iOS & LiveContainer — no JIT required.
- **5-Tier Native ARM64 JIT Harmony Engine (`iOS 16–27+`)**: Added a dedicated native ARM64 code-patching backend supporting all 5 JIT tiers (Mode 1 `MAP_JIT`+APRR, Mode 2 RWX, Mode 3 Strict W^X, Mode 4 iOS 26 Non-TXM RW Mirror, Mode 5 iOS 26/27 TXM Mirrored Pool) with 16-byte `LDR X16, #8; BR X16` and 4-byte `B #imm26` short-method trampolines.
- **Patched `0Harmony.dll` & `MonoMod.Common.dll` (`v3` Pipeline)**: Aligned `MonoMod.Common` (`22.3.5.1`), fixed `.NET 8` `DynamicMethod._mhandle` & `RuntimeMethodInfo` resolution, eliminated `MonoMod` `_HookSelftest` crashes, and wired native P/Invoke detour/undetour with automatic SHA-256 upgrade sync.
- **Safe Mode Toggle & Legacy Patch Cleanup**: Added a **Harmony Mod Engine** ON/OFF switch in **Mod Garden → Settings → Engine** (default ON) with live mode & active detour count in **About**; neutralized ~45 legacy dormant patches in `SDViOSTouchControls` and cleaned redundant host hooks.

---

## [2.0.6.1] — 2026-12-09

- **Magnetic Edit Layout & Button Shapes (`Rect` / `Square` / `Circle`)**: Complete Layout Editor overhaul with magnetic peer docking & alignment (hysteresis + glowing smart guides + gap badges + iOS Taptic Engine clicks), 2-finger pinch-to-resize, 25-step Undo, rapid multi-add PC Key Picker, selected-only outer corner resize handle, contextual micro-nudge/size/match-all/tidy-align Inspector bar, and per-key **Rectangle / 1:1 Square / 1:1 Circle** shapes with aspect-locked resizing.
- **UI-Mod Compatible Editor & HUD Edge Docking**: Light scrim (`26%`), UI-Mod-skinned Stardew panels/buttons (`Game1.menuTexture` / `Game1.mouseCursors` / `Game1.textColor`), WYSIWYG PC key preview, and automatic magnetic edge-snapping against live `Game1.onScreenMenus` UI-Mod widgets.
- **Character Creation / Dye Color Picker Fix**: Direct 60fps touch drag on Eye/Hair/Pants/Dye color sliders (bypassing `SnappyMenus` lock & 100ms throttle) with zero-dead-gap hit-testing and a floating UI-Mod-themed Color Swatch Loupe.
- **Tap-to-Move Hoe, Diagonal Accuracy & Auto-Tool**: Holding a **Hoe** and tapping diggable dirt now hoes like Stardew Mobile; fixed adjacent diagonal planting/watering targeting; **Auto-Tool** auto-enables in **Tap-to-Move** (defaults OFF in Joystick modes); removed legacy Auto-Repeat.
- **Settings Menu Redesign & Full Vietnamese Docs**: Reorganized all 4 Settings tabs with popular options first and added complete Vietnamese documentation (`README.vi.md`, `INSTALL.vi.md`, `docs/vi/*.md`).

---

## [2.0.6] — 2026-12-09

- **Tap-to-Move & Auto-Tool Upgrade**:
  - Added full detection for chairs/benches (`MapSeat`, `Furniture` seats/`ISittable`), missing vanilla 1.6 map actions, and generic modded objects/furniture/terrain features.
  - Disabled default Auto-Repeat, red tool hitbox square, and auto-hoe / auto-unhoe dirt in Tap-to-Move (tree chopping now uses Mobile press-and-hold).
  - Fixed **Auto-Tool** to also trigger on the **`USE`** button in Invisible, 2-Button, and Hybrid modes (while protecting Fishing Rod, Slingshot, Bombs, Seeds, and placeables).
- **Controls, Furniture & Cursor Fixes**:
  - Fixed **Hybrid** mode to properly combine **Visible Joystick + 2 Buttons + Tap-to-Move**.
  - Fixed Invisible & 2-Button movement drop when switching toolbar items while walking, and added Mobile-style green/red placement indicators for seeds/saplings/placeables.
  - Reworked Furniture interaction: direct drag-and-drop preview with green/red grid + `PUT`/`X` pills, room-wide placement, and empty-hand `USE` / long-press pickup (including rugs & wall decor).
  - Hidden the PC software mouse cursor during touch gameplay & menus (auto-restores only on Bluetooth mouse movement).
  - Made the **Edit Layout** toolbar freely draggable with a quick **Top ↔ Bottom** flip button.
- **Mod Stability & Diagnostics**:
  - Fixed endless Saving screen with SpaceCore / Polyamory Sweet (`LantanaLagoon` `XmlSerializer` crash) via a Zero-Harmony SpaceCore Serializer Bridge.
  - Upgraded Mod Diagnostics to detect Android `-nrt` forks, legacy Harmony 1.2 mods, GitHub source-code ZIPs (`.csproj` without `.dll`), and translation-only packs.

---

## [2.0.5] — 2026-12-05

- **iOS 26 & iOS 27 TXM JIT Detection & Activation Fix (5-Tier Universal ARM64 JIT Engine)**:
  - Added **Mode 5 (`iOS 26/27 TXM Mirrored Pool`)** implementing the StikDebug `universal.js` `brk #0xf00d` (`JIT26PrepareRegion` + `vm_remap` RW mirror + `JIT26Detach`) protocol with bundled `universal.js`, automatic `Documents/universal.js` export, and automatic LiveContainer `LCAppInfo.plist` configuration.
  - Added **Mode 4 (`iOS 26+ Non-TXM Mirrored RX/RW`)** for A12–A14/M1 iOS 26 devices (zero script needed), upgraded Mode 3 Strict W^X to 2-cycle verification, expanded Mono bulk-write mirror hooks to 28 sites (`memcpy`/`memmove`/`memset`/`bzero`/`memset_pattern16`), added universal ARM64 store + ARMv8.1-LSE atomic mirror redirection, and guarded `SIGTRAP` at `main()` entry.
- **UI Architecture Improvements ([#1](https://github.com/hanprm9-dot/Garden-Launcher-iOS/issues/1))**:
  - Simplified launcher UI by removing aurora backdrop, animated badges, radar/shimmer effects, Discord decorations, and bulky Donate/Bug Report tabs (converted into clean external links in **About**; removed unused `NSPhotoLibrary*` keys and portrait assets).
  - Made **Telemetry HUD (RAM & FPS)** optional (default OFF) and replaced the separate 60Hz `CADisplayLink` estimator with an atomic real game-rendered FPS sliding-window counter fed by `Display.Rendered`.
  - Made **Vertical Mobile Toolbar** and **Custom Top Utility Bar** cleanly optional (collapsible sub-controls, removed auto-enable slider side effects, gated horizontal `ROW` pill to prevent UI mod conflicts).
  - Implemented **instant Safe Area updates on rotation** via `SDVSafeAreaWatcherView` + lock-free atomic bridge (`sdv_get_safe_area_insets`), immediately updating touch layouts, `DayTimeMoneyBox` & sub-button hitboxes, and HUD clamping on the exact rotation frame.

---

## [2.0.4] — 2026-12-03

- **Co-op LAN 2-way Fix (PC ↔ iOS)**: Added pure-managed + native Apple `libcompression` LZ4 codec (`liblwjgl_lz4`) and fixed `QuickSaveManager` closing `FarmhandMenu` during `loadingMode (6)` (eliminates infinite Loading when iPhone joins PC).
- **Upgraded LAN Co-op UI**: Auto Lidgren UDP (`24642`) LAN room radar with 1-tap Join (zero PC mods needed), Wi-Fi IP (`en0`) badge + 1-tap Copy, recent IP quick-chips, Co-op QuickLoad guard, and orphaned `loadingMode (6)` watchdog.
- **ARM64 Mono JIT Speed & Stability Fixes**: Removed restrictive `soft-heap-limit=384m` that caused 2-minute GC thrashing while loading SVE maps, optimized Strict W^X `mono_codeman_disable_write` to O(1) dirty-page flush + thread-local chunk cache, added suffix-safe `_mprotect -> _jmpr` hook & signal guards, throttled redundant periodic Harmony load GCs, and fixed modded `.ogg` audio crashes (SVE).
- **Auto-Repeat Fix**: Cancels immediately on touch-down / joystick press (no movement hitch) with smoother Co-op swing pacing.

---

## [2.0.3] — 2026-12-02

### ✨ Added
- **Self-Made Custom HUD & PC Keys Renderer (`PixelUi.cs` v2 + Mod Garden HUD Studio)**:
  - Replaced `Game1.mouseCursors` dependency on the Top Utility Bar (`BAG`, `MAP`, `QST`, `SAVE`, `KEY`, `Emote`, `CTL`, `CHAT`, `HIDE`, `EDIT`, `< / >`), context buttons (`ROW`, `ROT`, `SPEC`, `SKIP`), and all 16 Custom PC Keys with a 100% custom self-rendered UI engine.
  - Added two realtime visual modes: **Pixel (16-bit self-drawn notched bevel)** and **Smooth / Normal (anti-aliased 9-slice rounded glass)**.
  - Added full realtime customization in **Mod Garden → Controls & Engine**: 8 color presets + custom `#HEX` picker, independent Opacity (`15%–100%`), Scale (`65%–150%`), X/Y position sliders + quick presets (*Top-Left / Top-Center / Bottom-Left*), per-button Top Bar visibility toggles, `+` resize handle for the Top Bar in **Edit Layout**, and an interactive **Live HUD & PC Key Preview**.
- **New Donate Tab (`ModGarden/DonateTab.m`)**:
  - **International (Ko-fi — Top Card)**: Direct `https://ko-fi.com/gardenlc/` shimmering `"Buy me a Coffee"` banner + **Open Ko-fi** & **Copy Link** with pixel-anime **Abigail 💜** portrait.
  - **Vietnam (VietQR — 100% Offline)**: Crisp `CIQRCodeGenerator` QR (`VietinBank · 14270686`, NAPAS 24/7) with Tap-to-Zoom fullscreen preview, 1-tap **Copy STK**, and **Save QR** to Photos Library with pixel-anime **Haley 🌻** portrait.
- **Upgraded Tab Icons, Animations & Micro-Effects**:
  - All 9 Sidebar tabs now feature animated rounded colored SF Symbol badges (`SDVAnimatedIconBadge`), spring-pop tap feedback, smooth crossfade topbar titles, staggered card entrance animations, Co-op radar pulse rings, blinking Console `LIVE` indicator, breathing active mod dots, and expanded iOS 14 SF Symbol fallbacks.
- **GitHub & Discord Donate Sync**: Added `.github/FUNDING.yml` (`ko_fi: gardenlc`), Support & Donate sections in `README.md`, `README.vi.md`, and `docs/index.html` (with crisp VietQR card), plus `/donate` support in `GardenBot`.

### 🔄 Changed
- **Redesigned Landscape 2-Column Bug Report Tab (`ModGarden/BugReport.m`)**: Compact 1-line top status strip, left column with 6 icon category chips + taller description + clean contact field, right column with a 3-slot visual thumbnail media grid (corner `×` remove buttons) + diagnostics/Export ZIP card, and a sticky frosted bottom **Send & Discord** bar (auto-collapses to 1 column on narrow screens).

### 🗑️ Removed
- Removed all 4 external Stardew Valley Facebook page/group links from the About tab and removed `Facebook / Zalo` from the Bug Report contact placeholder.

---

## [2.0.2] — 2026-12-01

### ✨ Added
- **Restored Dedicated Dual-IPA Builds (`iOS 14–15` & `iOS 16–27+`)**:
  - **`Garden-Launcher-2.0.2-iOS14-15.ipa`** (`MinimumOSVersion = 14.0`, `--no-scene` Classic `UIApplicationDelegate`, compiled cleanly with `-Wall -Wextra -Wunguarded-availability-new` at `0 warnings`) for rock-solid compatibility on **iOS & iPadOS 14.0 – 15.x**.
  - **`Garden-Launcher-2.0.2-iOS16-27.ipa`** (`MinimumOSVersion = 16.0`, modern `UIApplicationSceneManifest` + `SDVSceneDelegate` + `UIDesignRequiresCompatibility`) for **iOS & iPadOS 16.0 – 27+**.
  - Added an automatic **iOS 14 SF Symbols fallback map** inside `sfIcon(...)` (`ModGarden/AppleTheme.m`) covering all 16 modern iOS 15–17 symbols so every icon renders crisply on iOS 14 & iOS 15 with zero blank icons.

### 🔄 Changed
- Updated Mod Garden's built-in Update Checker (`ModGarden/Garden.m` & `ModGarden/main.m`) to automatically detect the device's iOS version (`< 16` vs `>= 16`) and recommend the exact matching IPA (`iOS 14–15` vs `iOS 16–27+`).
- Synchronized GitHub READMEs, Documentation Hub, GitHub Pages portal, `version.json`, and Discord community channels to clearly offer both official builds (`iOS 14–15` & `iOS 16–27+`).

---

## [2.0.1] — 2026-12-01

### ✨ Added
- **Smart Game & Mod UI Scale up to `200%` with Auto-Fit**:
  - Extended the `Game & Mod UI Scale` slider in **Mod Garden → Controls & HUD** from `75%–150%` up to **`75%–200%`**.
  - In-game HUD, clock, energy/health bars, toolbar, and dialogue boxes scale cleanly all the way up to `200%`.
  - Tall PC and Mod menus (`GameMenu`, `ShopMenu`, `ItemGrabMenu`, `CJB`, `GMCM`, etc.) automatically auto-fit to the device's physical BackBuffer height (`ComputeSafeMenuMaxUiScale()`) so close `(X)` buttons and bottom inventory rows never clip off-screen.

### 🐛 Fixed
- **100% English / Vietnamese Coverage During Boot Loading & In-Game C# UI**:
  - Fixed the initial 2% native constructor stage (`Embedded.m`) and all 18 `SDVMobileControls` loading milestones/asset details (`ModEntry.cs`) that still displayed Vietnamese when the launcher was set to English.
  - Added live `GardenLang` sync (`Documents/.garden/sdv_lang.cfg`, defaulting to English) across `MobileControlsEngine.cs`, `MobileInventoryShopHelper.cs`, `MobileSaveSlotManager.cs`, and `PadBridge.cs` so every QuickSave toast, Shop/Crafting popup, Layout Editor button, PC Key Picker, and control-mode banner matches the launcher language immediately without restarting.
- **3-Finger Double-Tap Gesture Hint**:
  - Updated the boot loading screen hint and Quick Start guide from *"anytime"* to **"after loading completes"** (*"sau khi tải xong"*).

---

## [2.0.0] — 2026-12-01 (Global Edition)

### ✨ Added
- **Bilingual Global Support (`English` default + `Tiếng Việt`)**:
  - Dedicated first-launch language picker sheet (`SDVLanguageWelcomeViewController`) presented cleanly on first open.
  - Instant 1-tap `EN | VI` live switcher in the Mod Garden topbar and Settings/About tabs (zero restart required).
  - 100% bilingual coverage across Mod Garden, Boot Loading screen milestones, RAM HUD & alerts, Save Manager, Mod Diagnostics, Bug Reporter, and Update Checker.
- **Animated Feature Icons & Inline `ⓘ` Info Popovers**:
  - Replaced walls of small helper footnotes with clean animated SF Symbol icon badges (`SDVAnimatedIconBadge`, supporting iOS 17+ native Symbol Effects and GPU CoreAnimation presets on iOS 16–27+, respecting Reduce Motion & Low Power Mode).
  - Added floating native Apple `ⓘ` feature info popovers (`SDVFeatureInfoPopoverController`) right beside complex controls and settings.
- **Redesigned Mod Garden Layout**:
  - Streamlined into 8 clean, grouped Apple Split-View tabs (`PLAY & MODS`: Install, Library, Saves · `EXPERIENCE`: Controls & HUD, Co-op IP · `SYSTEM`: Console Log, Bug Report, About).
  - Taller `30.5pt` touch targets, uncluttered topbar (`[Title] [🌐 EN/VI] [Discord] [v2.0.0]`), and unified single bottom `Return to Game` action.
- **SMAPI / Geode-Grade GitHub Redesign & Web Portal**:
  - Brand-new bilingual `README.md` / `README.vi.md`, structured `docs/` hub, YAML GitHub Issue Templates, `CONTRIBUTING.md`, `SECURITY.md`, and an interactive GitHub Pages website (`docs/index.html`) with live GitHub Release fetching.

### 🔄 Changed
- **Single Official Universal IPA (`iOS / iPadOS 16 – 27+`)**:
  - Unified all builds into one official package: `Garden-Launcher-2.0.0-iOS.ipa` (`MinimumOSVersion = 16.0`, modern `UIApplicationSceneManifest` + `SDVSceneDelegate`).
  - `version.json` keeps legacy `ios26_url` / `ios14_url` aliases pointing to the unified IPA for seamless upgrades from `v1.1.x`.

### 🗑️ Removed
- **Dropped legacy iOS 14 & iOS 15 support** (`iOS14-18` legacy `--no-scene` build path removed).
- **Removed all abrupt Restart buttons & `_exit(0)` calls** from the Sidebar, Pure Gamepad section, and Hot-Patch confirmation alerts for safer iOS session handling.

---

## [1.1.5] — 2026-11-30

### 🐛 Fixed
- Fixed red-screen `TypeLoadException` (`GameRunner:gamePtr`) when manually copying `Content/` + `Stardew Valley.dll` without the 3 companion PC core DLLs (`StardewValley.GameData.dll`, `xTile.dll`, `BmFont.dll`).
- Bundled 3 open-source MIT NuGet runtime helpers (`System.Data.HashFunction.Interfaces.dll`, `System.Data.HashFunction.xxHash.dll`, `TextCopy.dll` — 0% ConcernedApe files) inside the app bundle.
- Synchronized 4-DLL + `Content/` validation across both the C# `GameHost` and native Mod Garden Setup UI with automatic APFS case normalization and `StardewValley.dll` spacing correction.

---

## [1.1.4] — 2026-11-28

### ✨ Added
- Improved `SDVMobileControls` touch ergonomics, vertical toolbar scroll physics, and multi-slot QuickSave reliability.
- Enhanced `libarchive` Deflate64 fallback for Windows Explorer `.zip` archives and consolidated Cloudflare Bug Report bundles with photo/video attachments.

---

## [1.1.0] — 2026-11-20

### ✨ Added
- **In-App OTA Hot-Patch Engine** with SHA-256 verification and automatic 4-boot crash-loop rollback.
- **Cross-Platform Save Manager** (PC / Android / iOS import, auto-repair, and export) + 20 QuickSave slots.
- **Real-Time Console Log** (`SMAPI-latest.txt`, `engine-latest.log`, `launcher-boot.log`) & **Mod Config Editor**.
- **Online Bug Report** modal with privacy-masked `ErrorLogs.zip` and media attachments.

---

## [1.0.0] — 2026-11-01

### 🎉 Initial Release
- First clean 0%-proprietary **Garden Launcher iOS** build running **Stardew Valley PC 1.6.15** + **SMAPI 4.5.2** on stock iOS with **0% JIT**, native **Mod Garden**, and built-in **SDVMobileControls**.

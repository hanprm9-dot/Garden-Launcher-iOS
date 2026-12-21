using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Serialization;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Microsoft.Xna.Framework.Input.Touch;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewModdingAPI.Utilities;
using StardewValley;
using StardewValley.BellsAndWhistles;
using StardewValley.Extensions;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Mods;
using StardewValley.Quests;
using StardewValley.SaveMigrations;
using StardewValley.SaveSerialization;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;

namespace SDVMobileControls
{
    public sealed class ModEntry : Mod
    {
        internal static MobileControlsEngine Engine;
        internal static MapRamOptimizer RamOptimizer;
        internal static ExternalInputBridge ExternalInput;
        private static IMonitor _monitor;
        private static readonly HashSet<Type> BoundPadTypes = new HashSet<Type>();
        private static readonly List<FieldInfo> BoundExtGamepadFields = new List<FieldInfo>(2);
        private static bool _lastSyncedExtGamepadActive;
        private static readonly HashSet<Type> PatchedTouchHookTypes = new HashSet<Type>();
        private static PropertyInfo _delegatingParentProp;
        private static MethodInfo _modHooksUpdateControlInput;
        private static int _errCount;
        private static int _retryTicks;
        private static int _audioDiagTicks;
        private static bool _audioDiagRanLaunch;
        private static bool _audioDiagRanWorld;
        private static bool _audioDiagWroteThisSession;
        private static bool _harmonyPatchesInstalled;
        private static bool _extHarmonyPatchesInstalled;
        private static int _spaceCoreSyncTicks;
        private static int _spaceCoreSyncedTypeCount = -1;
        private static XmlSerializer _spaceCoreSyncedMainRef;
        private static long _fishingHoldStartMs;
        private static FishingRod _fishingHoldRod;
        private static int _fishingTraceCount;
        private static int _lastBobberPhysicsTick = -1;
        private static int _stuckReelingTicks;
        private static string _bootDocsDir;
        private static bool _bootGameLaunched;
        private static bool _bootReadySignaled;
        private static int _bootRenderedFrames;
        private static int _bootAssetLoadedCount;
        private static long _bootLastAssetReportMs;
        private static bool _bootNativeResolved;
        private static BootReportDelegate _bootNativeReport;
        private static bool _gardenNativeResolved;
        private static GardenRegisterDisplayLinkDelegate _fnRegDisplayLink;
        private static GardenSetIntDelegate _fnSetMpActive;
        private static GardenGetIntDelegate _fnIsGardenOpen;
        private static GardenGetIntDelegate _fnGardenResumeSeq;
        private static GardenVoidDelegate _fnReportRenderedFrame;
        private static GardenGetSafeAreaDelegate _fnGetSafeAreaInsets;
        private static GardenSetIntDelegate _fnTriggerHaptic;
        private static GardenVoidDelegate _fnHarmonyTickMaint;
        private static GardenGetIntDelegate _fnHarmonyGetMode;
        private static GardenGetIntDelegate _fnHarmonyGetCount;
        private static int _harmonyMaintTicks;
        private static IntPtr _registeredDisplayLinkPtr;
        private static int _displayLinkCheckTicks;
        private static int _lastSentMpFlag = -1;
        private static FieldInfo _hostDisplayLinkField;
        private static bool _hostDisplayLinkFieldResolved;
        internal static bool SynthesizingTapAction;
        private static readonly List<HUDMessage> _stashedHudMessages = new List<HUDMessage>(8);
        private static bool _hudMessagesStashed;
        private static bool _mineFloorPendingHudDraw;
        private static FieldInfo _game1HooksField;
        private static FieldInfo _inputCurrentMouseStateField;
        private static FieldInfo _inputCurrentGamepadStateField;
        private static FieldInfo _sInputMouseStateField;
        private static FieldInfo _sInputControllerStateField;
        private static FieldInfo _rodUsedGamePadToCastField;
        private static bool _sInputFieldsResolved;
        private static bool _monoGamePadHookBound;
        private static readonly HashSet<Type> BoundQuickSaveTypes = new HashSet<Type>();
        private static bool _gardenHooksInstalled;
        private static Dictionary<string, string> _vanillaBaseMailCache;
        private static LocalizedContentManager.LanguageCode _vanillaBaseMailLang = (LocalizedContentManager.LanguageCode)(-1);
        private static bool _harmonyGetPatchInfoResolved;
        private static MethodInfo _harmonyGetPatchInfoMethod;
        private static PropertyInfo _harmonyPatchesOwnersProp;
        private static readonly Dictionary<MethodBase, (long tickMs, bool patched)> _externalHarmonyPatchCache = new Dictionary<MethodBase, (long, bool)>();
        private static readonly MethodInfo BobberBarUpdateMethod =
            typeof(BobberBar).GetMethod("update", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(GameTime) }, null);
        private static readonly List<string> _lastMailboxSnapshot = new List<string>(8);
        private static int _lastMailboxDayKey = -1;
        private static bool _mfmResolved;
        private static MethodInfo _mfmShowLetterMethod;
        private static readonly HashSet<string> _pendingPortraitKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static bool _pendingReloadAllPortraits;
        private static int _portraitSyncDelayTicks = -1;
        private static string _portraitSyncReason;
        private static int _openAlWatchdogTicks;
        private static bool _openAlWatchdogResolved;
        private static int _lastAudioResumeSeq = -1;
        private static GardenGetIntDelegate _fnAudioResumeSeq;
        private static GardenGetIntDelegate _fnIsAudioInterrupted;
        private static int _lastExtControlInputTick = -1;
        private static PropertyInfo _oalInstProp;
        private static FieldInfo _oalCtxField;
        private static Delegate _alcGetCurDel;
        private static Delegate _alcMakeCurDel;
        private static Delegate _alcProcDel;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void BootReportDelegate(
            int pct,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string stage,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string detail,
            int stepIdx);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void GardenRegisterDisplayLinkDelegate(IntPtr dlPtr);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void GardenSetIntDelegate(int val);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GardenGetIntDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void GardenVoidDelegate();

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int GardenGetSafeAreaDelegate(out float left, out float right, out float top, out float bottom);

        private static void EnsureGardenNativeBridgeResolved()
        {
            if (_gardenNativeResolved) return;
            _gardenNativeResolved = true;
            try
            {
                IntPtr rtldDefault = new IntPtr(-2);
                IntPtr pReg = BootDarwinDlsym(rtldDefault, "sdv_register_game_display_link");
                if (pReg != IntPtr.Zero)
                    _fnRegDisplayLink = Marshal.GetDelegateForFunctionPointer<GardenRegisterDisplayLinkDelegate>(pReg);
                IntPtr pMp = BootDarwinDlsym(rtldDefault, "sdv_set_multiplayer_active");
                if (pMp != IntPtr.Zero)
                    _fnSetMpActive = Marshal.GetDelegateForFunctionPointer<GardenSetIntDelegate>(pMp);
                IntPtr pOpen = BootDarwinDlsym(rtldDefault, "sdv_is_garden_open");
                if (pOpen != IntPtr.Zero)
                    _fnIsGardenOpen = Marshal.GetDelegateForFunctionPointer<GardenGetIntDelegate>(pOpen);
                IntPtr pRes = BootDarwinDlsym(rtldDefault, "sdv_garden_resume_seq");
                if (pRes != IntPtr.Zero)
                    _fnGardenResumeSeq = Marshal.GetDelegateForFunctionPointer<GardenGetIntDelegate>(pRes);
                IntPtr pAud = BootDarwinDlsym(rtldDefault, "sdv_get_audio_resume_seq");
                if (pAud != IntPtr.Zero)
                    _fnAudioResumeSeq = Marshal.GetDelegateForFunctionPointer<GardenGetIntDelegate>(pAud);
                IntPtr pAudInt = BootDarwinDlsym(rtldDefault, "sdv_is_audio_interrupted");
                if (pAudInt != IntPtr.Zero)
                    _fnIsAudioInterrupted = Marshal.GetDelegateForFunctionPointer<GardenGetIntDelegate>(pAudInt);
                IntPtr pFrm = BootDarwinDlsym(rtldDefault, "sdv_report_game_rendered_frame");
                if (pFrm != IntPtr.Zero)
                    _fnReportRenderedFrame = Marshal.GetDelegateForFunctionPointer<GardenVoidDelegate>(pFrm);
                IntPtr pSa = BootDarwinDlsym(rtldDefault, "sdv_get_safe_area_insets");
                if (pSa != IntPtr.Zero)
                    _fnGetSafeAreaInsets = Marshal.GetDelegateForFunctionPointer<GardenGetSafeAreaDelegate>(pSa);
                IntPtr pHap = BootDarwinDlsym(rtldDefault, "sdv_trigger_haptic");
                if (pHap != IntPtr.Zero)
                    _fnTriggerHaptic = Marshal.GetDelegateForFunctionPointer<GardenSetIntDelegate>(pHap);
                IntPtr pHm = BootDarwinDlsym(rtldDefault, "sdv_harmony_tick_maintenance");
                if (pHm != IntPtr.Zero)
                    _fnHarmonyTickMaint = Marshal.GetDelegateForFunctionPointer<GardenVoidDelegate>(pHm);
                IntPtr pHmode = BootDarwinDlsym(rtldDefault, "sdv_harmony_get_mode");
                if (pHmode != IntPtr.Zero)
                    _fnHarmonyGetMode = Marshal.GetDelegateForFunctionPointer<GardenGetIntDelegate>(pHmode);
                IntPtr pHcnt = BootDarwinDlsym(rtldDefault, "sdv_harmony_get_detour_count");
                if (pHcnt != IntPtr.Zero)
                    _fnHarmonyGetCount = Marshal.GetDelegateForFunctionPointer<GardenGetIntDelegate>(pHcnt);
            }
            catch { }
        }

        internal static void ReportNativeRenderedFrame()
        {
            if (!_gardenNativeResolved) EnsureGardenNativeBridgeResolved();
            try { _fnReportRenderedFrame?.Invoke(); } catch { }
        }

        internal static void TriggerNativeHaptic(int style = 0)
        {
            if (!_gardenNativeResolved) EnsureGardenNativeBridgeResolved();
            try { _fnTriggerHaptic?.Invoke(style); } catch { }
        }

        internal static bool TryGetNativeSafeAreaInsets(out int seq, out float leftFrac, out float rightFrac, out float topFrac, out float bottomFrac)
        {
            seq = 0;
            leftFrac = 0f;
            rightFrac = 0f;
            topFrac = 0f;
            bottomFrac = 0f;
            if (!_gardenNativeResolved) EnsureGardenNativeBridgeResolved();
            if (_fnGetSafeAreaInsets == null) return false;
            try
            {
                seq = _fnGetSafeAreaInsets(out leftFrac, out rightFrac, out topFrac, out bottomFrac);
                return seq > 0;
            }
            catch
            {
                return false;
            }
        }

        internal static void TryRegisterGameDisplayLinkWithNative()
        {
            EnsureGardenNativeBridgeResolved();
            if (_fnRegDisplayLink == null) return;
            try
            {
                if (!_hostDisplayLinkFieldResolved)
                {
                    _hostDisplayLinkFieldResolved = true;
                    foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (string.Equals(a.GetName().Name, "SDViOS", StringComparison.OrdinalIgnoreCase))
                        {
                            Type gh = a.GetType("SDViOS.Loader.GameHost", throwOnError: false);
                            _hostDisplayLinkField = gh?.GetField("_engineDisplayLink", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                            break;
                        }
                    }
                }
                if (_hostDisplayLinkField == null) return;
                object dlObj = _hostDisplayLinkField.GetValue(null);
                if (dlObj == null) return;

                PropertyInfo pHandle = dlObj.GetType().GetProperty("Handle", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                object hVal = pHandle?.GetValue(dlObj);
                IntPtr ptr = IntPtr.Zero;
                if (hVal is IntPtr ip)
                {
                    ptr = ip;
                }
                else if (hVal != null)
                {
                    FieldInfo fh = hVal.GetType().GetField("handle", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (fh?.GetValue(hVal) is IntPtr ip2)
                        ptr = ip2;
                }
                if (ptr != IntPtr.Zero && ptr != _registeredDisplayLinkPtr)
                {
                    _registeredDisplayLinkPtr = ptr;
                    _fnRegDisplayLink(ptr);
                    _monitor?.Log("[GardenLauncher] Registered GameHost CADisplayLink with Mod Garden native host (60/120 FPS Mod Garden unlock).", LogLevel.Debug);
                }
            }
            catch { }
        }

        internal static bool IsNativeGardenOpen()
        {
            if (!_gardenNativeResolved) EnsureGardenNativeBridgeResolved();
            if (_fnIsGardenOpen == null) return false;
            try { return _fnIsGardenOpen() != 0; } catch { return false; }
        }

        internal static int GetNativeGardenResumeSeq()
        {
            if (!_gardenNativeResolved) EnsureGardenNativeBridgeResolved();
            if (_fnGardenResumeSeq == null) return 0;
            try { return _fnGardenResumeSeq(); } catch { return 0; }
        }

        internal static void SyncNativeMultiplayerFlag(bool isMp)
        {
            int v = isMp ? 1 : 0;
            if (v == _lastSentMpFlag) return;
            if (!_gardenNativeResolved) EnsureGardenNativeBridgeResolved();
            if (_fnSetMpActive == null) return;
            try
            {
                _fnSetMpActive(v);
                _lastSentMpFlag = v;
            }
            catch { }
        }

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "dlsym")]
        private static extern IntPtr BootDarwinDlsym(IntPtr handle, [MarshalAs(UnmanagedType.LPStr)] string symbol);

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "chmod")]
        private static extern int PosixChmod([MarshalAs(UnmanagedType.LPUTF8Str)] string path, ushort mode);

        private static void RepairDirectoryModesRecursive(string dirPath, int maxDepth)
        {
            if (string.IsNullOrEmpty(dirPath) || maxDepth < 0)
                return;
            try
            {
                PosixChmod(dirPath, 0x1ED); // 0755 (rwxr-xr-x)
                if (maxDepth == 0 || !Directory.Exists(dirPath))
                    return;
                foreach (string sub in Directory.EnumerateDirectories(dirPath))
                    RepairDirectoryModesRecursive(sub, maxDepth - 1);
            }
            catch { }
        }

        private static void HealStuckSandboxDirectories(string modDir)
        {
            // Native sdvRepairSandboxPermissions in Garden.m already heals Documents/{Mods,Saves,StardewValley,.garden}
            // at process launch via fast POSIX lstat. Here we only clean up an orphaned temp ModGardenBatch folder if present.
            try
            {
                string tmp = Path.GetTempPath();
                if (!string.IsNullOrEmpty(tmp))
                {
                    string batchDir = Path.Combine(tmp, "ModGardenBatch");
                    if (Directory.Exists(batchDir))
                    {
                        RepairDirectoryModesRecursive(batchDir, 4);
                        try { Directory.Delete(batchDir, true); } catch { }
                    }
                }
            }
            catch { }
        }

        private static void ReportNativeBoot(int pct, string stage, string detail, int stepIdx)
        {
            if (_bootReadySignaled)
                return;
            try
            {
                if (!_bootNativeResolved)
                {
                    _bootNativeResolved = true;
                    IntPtr fn = BootDarwinDlsym(new IntPtr(-2), "sdv_boot_report");
                    if (fn != IntPtr.Zero)
                        _bootNativeReport = Marshal.GetDelegateForFunctionPointer<BootReportDelegate>(fn);
                }
                _bootNativeReport?.Invoke(pct, stage ?? "", detail ?? "", stepIdx);
            }
            catch { }
        }

        private static string ClassifyBootAssetStage(string assetName)
        {
            if (string.IsNullOrEmpty(assetName))
                return GardenLang.L("Loading game assets…", "Đang nạp tài nguyên game…");
            if (assetName.StartsWith("Fonts/", StringComparison.OrdinalIgnoreCase))
                return GardenLang.L("Loading fonts & glyphs…", "Đang nạp phông chữ & bảng mã…");
            if (assetName.StartsWith("LooseSprites/", StringComparison.OrdinalIgnoreCase))
                return GardenLang.L("Loading UI sprites & icons…", "Đang nạp giao diện & biểu tượng…");
            if (assetName.StartsWith("TileSheets/", StringComparison.OrdinalIgnoreCase))
                return GardenLang.L("Loading TileSheets & items…", "Đang nạp TileSheets & vật phẩm…");
            if (assetName.StartsWith("Maps/", StringComparison.OrdinalIgnoreCase) ||
                assetName.StartsWith("Buildings/", StringComparison.OrdinalIgnoreCase) ||
                assetName.StartsWith("TerrainFeatures/", StringComparison.OrdinalIgnoreCase))
                return GardenLang.L("Loading maps & buildings…", "Đang nạp bản đồ & công trình…");
            if (assetName.StartsWith("Characters/", StringComparison.OrdinalIgnoreCase) ||
                assetName.StartsWith("Portraits/", StringComparison.OrdinalIgnoreCase) ||
                assetName.StartsWith("Animals/", StringComparison.OrdinalIgnoreCase))
                return GardenLang.L("Loading characters, portraits & animals…", "Đang nạp nhân vật, chân dung & vật nuôi…");
            if (assetName.StartsWith("Data/", StringComparison.OrdinalIgnoreCase))
                return GardenLang.L("Loading farm & item data…", "Đang nạp dữ liệu nông trại & vật phẩm…");
            if (assetName.StartsWith("Strings/", StringComparison.OrdinalIgnoreCase))
                return GardenLang.L("Loading localization & dialogue…", "Đang nạp ngôn ngữ & hội thoại…");
            return GardenLang.L("Loading Stardew Valley assets…", "Đang nạp tài nguyên Stardew Valley…");
        }

        private static void SyncBoundExtGamepadActive(bool extGpNow)
        {
            _lastSyncedExtGamepadActive = extGpNow;
            if (BoundExtGamepadFields.Count == 0)
                return;
            object boxedBool = extGpNow ? (object)true : (object)false;
            for (int i = 0; i < BoundExtGamepadFields.Count; i++)
            {
                try { BoundExtGamepadFields[i].SetValue(null, boxedBool); } catch { }
            }
        }

        public override void Entry(IModHelper helper)
        {
            _monitor = Monitor;
            _bootDocsDir = ResolveBootDocsDir(helper.DirectoryPath);
            GardenLang.Refresh(_bootDocsDir);
            HealStuckSandboxDirectories(helper.DirectoryPath);
            try
            {
                if (!string.IsNullOrEmpty(_bootDocsDir))
                {
                    string hpMeta = Path.Combine(_bootDocsDir, "hotpatch", "meta.json");
                    if (File.Exists(hpMeta))
                        Monitor.Log($"[OTA Hot-Patch] Active in-app live update verified ({hpMeta})", LogLevel.Info);
                }
            }
            catch { }
            string startStage = GardenLang.L("Starting SDV Mobile Controls…", "Đang khởi chạy SDV Mobile Controls…");
            WriteBootStage("58|" + startStage);
            ReportNativeBoot(58, startStage, GardenLang.L("Starting Mod: SDV Mobile Controls · Touch & External Input", "Khởi chạy Mod: SDV Mobile Controls · Cảm ứng & Thiết bị rời"), 2);

            var cfg = new MobileConfig();
            ExternalInput = new ExternalInputBridge(Monitor, cfg.PureGamepadMode);
            Engine = new MobileControlsEngine(cfg, Monitor, helper.DirectoryPath);
            RamOptimizer = new MapRamOptimizer(helper, Monitor);
            ExternalInput.ModeChanged += mode =>
            {
                SyncBoundExtGamepadActive(mode == ExternalInputMode.Gamepad || (Engine != null && Engine.IsPureGamepadMode));
                try { Engine?.OnExternalInputModeChanged(mode); } catch { }
            };

            BindAllLoadedTouchVirtualPads("Entry");
            ManagedLz4NetCompression.EnsureInstalled(Monitor);
            EnsureGardenModHooksInstalled("Entry");
            InstallMobileHarmonyPatches("Entry");
            if (cfg.PureGamepadMode)
                InstallExternalInputHarmonyPatches("Entry");

            helper.Events.Content.AssetRequested += OnAssetRequestedMailGuard;
            helper.Events.Content.AssetReady += OnAssetReadyBootProgress;
            helper.Events.Content.AssetsInvalidated += OnAssetsInvalidatedPortraits;
            helper.Events.GameLoop.GameLaunched += OnGameLaunched;
            helper.Events.GameLoop.UpdateTicking += OnUpdateTicking;
            helper.Events.GameLoop.UpdateTicked += OnUpdateTicked;
            helper.Events.Display.Rendered += OnRenderedFrameTelemetry;
            helper.Events.Display.Rendered += OnRenderedBootCheck;
            helper.Events.Display.RenderedWorld += OnRenderedWorldRestoreMineFloor;
            helper.Events.Display.RenderingStep += OnRenderingStepHudRelocate;
            helper.Events.Display.RenderedStep += OnRenderedStepHudRelocate;
            helper.Events.Display.MenuChanged += OnMenuChanged;
            helper.Events.GameLoop.Saving += OnSaving;
            helper.Events.GameLoop.Saved += OnSaved;
            helper.Events.GameLoop.SaveLoaded += OnSaveLoaded;
            helper.Events.GameLoop.DayStarted += OnDayStarted;
            helper.Events.GameLoop.ReturnedToTitle += OnReturnedToTitle;
            helper.Events.Player.Warped += OnWarped;
        }

        internal static bool IsRealHarmonyEngineActive()
        {
            EnsureGardenNativeBridgeResolved();
            if (_fnHarmonyGetMode == null)
                return false;
            try { return _fnHarmonyGetMode() > 0; }
            catch { return false; }
        }

        private static bool IsInternalHarmonyOwner(string owner)
        {
            if (string.IsNullOrEmpty(owner))
                return true;
            return string.Equals(owner, "GardenLauncher.MobileControls.Patches", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(owner, "GardenLauncher.ExternalInput.Patches", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(owner, "GardenLauncher.SDVMobileControls", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(owner, "GardenLauncher.ExternalInput", StringComparison.OrdinalIgnoreCase) ||
                   owner.StartsWith("SDViOSTouchControls", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(owner, "SMAPI", StringComparison.OrdinalIgnoreCase) ||
                   owner.StartsWith("SMAPI.", StringComparison.OrdinalIgnoreCase) ||
                   owner.StartsWith("Pathoschild.SMAPI", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool HasExternalHarmonyPatches(MethodBase method)
        {
            if (method == null)
                return false;
            long nowMs = Environment.TickCount64;
            if (_externalHarmonyPatchCache.TryGetValue(method, out var cached) && (nowMs - cached.tickMs) < 2000L)
                return cached.patched;

            bool patched = false;
            try
            {
                if (!_harmonyGetPatchInfoResolved)
                {
                    _harmonyGetPatchInfoResolved = true;
                    foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        try
                        {
                            Type ht = asm.GetType("HarmonyLib.Harmony", throwOnError: false);
                            if (ht != null)
                            {
                                _harmonyGetPatchInfoMethod = ht.GetMethod("GetPatchInfo", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(MethodBase) }, null);
                                Type pt = asm.GetType("HarmonyLib.Patches", throwOnError: false);
                                _harmonyPatchesOwnersProp = pt?.GetProperty("Owners", BindingFlags.Instance | BindingFlags.Public);
                                if (_harmonyGetPatchInfoMethod != null)
                                    break;
                            }
                        }
                        catch { }
                    }
                }
                if (_harmonyGetPatchInfoMethod != null && _harmonyPatchesOwnersProp != null)
                {
                    object patchInfo = _harmonyGetPatchInfoMethod.Invoke(null, new object[] { method });
                    if (patchInfo != null && _harmonyPatchesOwnersProp.GetValue(patchInfo) is IEnumerable<string> owners)
                    {
                        foreach (string owner in owners)
                        {
                            if (!IsInternalHarmonyOwner(owner))
                            {
                                patched = true;
                                break;
                            }
                        }
                    }
                }
            }
            catch { patched = false; }

            _externalHarmonyPatchCache[method] = (nowMs, patched);
            return patched;
        }

        private static string ResolveBootDocsDir(string modDir)
        {
            string docsRoot = null;
            try
            {
                if (!string.IsNullOrEmpty(modDir))
                {
                    var modsDir = Directory.GetParent(modDir);
                    var docsDir = modsDir?.Parent?.FullName;
                    if (!string.IsNullOrEmpty(docsDir) && Directory.Exists(docsDir))
                        docsRoot = docsDir;
                }
            }
            catch { }
            if (string.IsNullOrEmpty(docsRoot))
            {
                try
                {
                    string docs = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
                    if (!string.IsNullOrEmpty(docs) && Directory.Exists(docs))
                        docsRoot = docs;
                }
                catch { }
            }
            if (string.IsNullOrEmpty(docsRoot))
                return null;
            string gardenDir = Path.Combine(docsRoot, ".garden");
            try { Directory.CreateDirectory(gardenDir); } catch { }
            return gardenDir;
        }

        private static void WriteBootStage(string stage)
        {
            try
            {
                if (string.IsNullOrEmpty(_bootDocsDir) || string.IsNullOrEmpty(stage))
                    return;
                File.WriteAllText(Path.Combine(_bootDocsDir, "sdv_boot_stage.txt"), stage, Encoding.UTF8);
            }
            catch { }
        }

        private static void SignalBootReady()
        {
            if (_bootReadySignaled)
                return;
            _bootReadySignaled = true;
            try
            {
                if (!string.IsNullOrEmpty(_bootDocsDir))
                    File.WriteAllText(Path.Combine(_bootDocsDir, "sdv_boot_ready.flag"), "1");
            }
            catch { }
        }

        private void OnRenderedFrameTelemetry(object sender, RenderedEventArgs e)
        {
            ReportNativeRenderedFrame();
        }

        private void OnRenderedBootCheck(object sender, RenderedEventArgs e)
        {
            if (_bootReadySignaled)
            {
                try { Helper.Events.Display.Rendered -= OnRenderedBootCheck; } catch { }
                return;
            }
            if (!_bootGameLaunched || Game1.ticks < 2)
                return;
            int f = ++_bootRenderedFrames;
            if (f == 1)
            {
                ReportNativeBoot(96,
                    GardenLang.L("Rendering first frame…", "Đang dựng khung hình đầu tiên…"),
                    GardenLang.L("Finishing title screen render", "Hoàn tất kết xuất màn hình tiêu đề"), 4);
            }
            else if (f >= 2)
            {
                SignalBootReady();
                try { Helper.Events.Display.Rendered -= OnRenderedBootCheck; } catch { }
            }
        }

        private void OnGameLaunched(object sender, GameLaunchedEventArgs e)
        {
            _bootGameLaunched = true;
            _externalHarmonyPatchCache.Clear();
            string launchedStage = GardenLang.L("Running GameLaunched — almost ready…", "Kích hoạt GameLaunched — chuẩn bị vào game…");
            WriteBootStage("90|" + launchedStage);
            ReportNativeBoot(90, launchedStage,
                GardenLang.L("Finalizing Content Patcher & touch HUD", "Hoàn tất đồng bộ Content Patcher & cảm ứng"), 4);
            // Bug #18: Do not overwrite user's Game1.options.rumble preference on launch
            BindAllLoadedTouchVirtualPads("GameLaunched");
            EnsureGardenModHooksInstalled("GameLaunched");
            InstallMobileHarmonyPatches("GameLaunched");
            TryRegisterGameDisplayLinkWithNative();
            try
            {
                EnsureGardenNativeBridgeResolved();
                int hMode = _fnHarmonyGetMode != null ? _fnHarmonyGetMode() : 0;
                int hCnt = _fnHarmonyGetCount != null ? _fnHarmonyGetCount() : 0;
                string hDesc = hMode == 2 ? "ARM64 Native JIT Detour" : (hMode == 1 ? "0% JIT Mono Interpreter Detour" : "Safe Mode (Disabled)");
                _monitor?.Log($"[GardenHarmony v3.0.15] Active Engine: {hDesc} ({hCnt} active detours).", LogLevel.Info);
            }
            catch { }
            try { RamOptimizer?.OnGameLaunched(); } catch { }
        }

        private void OnMenuChanged(object sender, MenuChangedEventArgs e)
        {
            if (e?.NewMenu is LoadGameMenu || (e?.NewMenu is TitleMenu && TitleMenu.subMenu is LoadGameMenu))
            {
                TrySyncSpaceCoreSerializers("LoadGameMenu", allowBlockingWait: false);
            }
        }

        private void OnSaving(object sender, SavingEventArgs e)
        {
            // Ensure SpaceCore custom types (e.g., PolyamorySweetLove.LantanaLagoon) are bound to SaveGame.*Serializer
            // in Safe Mode when Harmony is disabled (when real Harmony is active, SpaceCore manages serializers directly).
            TrySyncSpaceCoreSerializers("Saving", allowBlockingWait: true);
        }

        private void OnSaved(object sender, SavedEventArgs e)
        {
            try { Engine?.OnGameSaved(); } catch { }
        }

        /// <summary>
        /// Zero-Harmony SpaceCore Serializer Bridge (Safe Mode fallback only — when Harmony Engine is disabled).
        /// Prevents endless Saving screen / XmlUnexpectedType crashes for custom mod locations/items/NPCs registered with SpaceCore.ModTypes.
        /// </summary>
        internal static bool TrySyncSpaceCoreSerializers(string reason, bool allowBlockingWait)
        {
            // Bug #4: When real Harmony Engine is active, SpaceCore's own Harmony patches on SaveSerializer.GetSerializer()
            // manage custom XML serializers with full XmlAttributeOverrides and late-registered types. Do NOT clobber them!
            if (IsRealHarmonyEngineActive())
                return false;

            try
            {
                Assembly scAsm = null;
                foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                {
                    string an = a.GetName()?.Name;
                    if (string.Equals(an, "SpaceCore", StringComparison.OrdinalIgnoreCase))
                    {
                        scAsm = a;
                        break;
                    }
                }
                if (scAsm == null)
                    return false;

                Type scMainType = scAsm.GetType("SpaceCore.SpaceCore");
                if (scMainType == null)
                    return false;

                const BindingFlags staticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                object rawModTypes = scMainType.GetField("ModTypes", staticFlags)?.GetValue(null)
                                  ?? scMainType.GetProperty("ModTypes", staticFlags)?.GetValue(null);
                if (rawModTypes is not IEnumerable enumTypes)
                    return false;

                var modTypes = new List<Type>();
                foreach (object item in enumTypes)
                {
                    if (item is Type t && !modTypes.Contains(t))
                        modTypes.Add(t);
                }
                if (modTypes.Count == 0)
                    return false;

                Type sgType = typeof(SaveGame);
                FieldInfo fSerMain = sgType.GetField("serializer", staticFlags);
                FieldInfo fSerFarmer = sgType.GetField("farmerSerializer", staticFlags);
                FieldInfo fSerLoc = sgType.GetField("locationSerializer", staticFlags);
                FieldInfo fSerDesc = sgType.GetField("descriptionElementSerializer", staticFlags);
                FieldInfo fSerLegacyDesc = sgType.GetField("legacyDescriptionElementSerializer", staticFlags);
                object currentMainSer = fSerMain?.GetValue(null);

                if (modTypes.Count == _spaceCoreSyncedTypeCount && ReferenceEquals(currentMainSer, _spaceCoreSyncedMainRef))
                    return true;

                XmlSerializer serSave = null;
                XmlSerializer serFarmer = null;
                XmlSerializer serLoc = null;

                // Reuse already-built serializers from SpaceCore-nrt's SerializerManager if available
                Type mgrType = scAsm.GetType("SpaceCore.SerializerManager")
                            ?? scAsm.GetTypes().FirstOrDefault(t => string.Equals(t.Name, "SerializerManager", StringComparison.Ordinal));
                if (mgrType != null)
                {
                    // Bug #4: Never block the iOS Main Thread with Task.Wait(15s) (risks iOS Watchdog 0x8badf00d freeze!).
                    // If SpaceCore-nrt is still initializing asynchronously, defer cleanly when not Saving/Loading,
                    // or skip reading serializersAlreadyDone and build our safe fallback immediately during Saving/Loading.
                    FieldInfo taskField = mgrType.GetField("m_taskInitializeSerializers", staticFlags)
                                       ?? mgrType.GetFields(staticFlags).FirstOrDefault(f => typeof(Task).IsAssignableFrom(f.FieldType));
                    bool initStillRunning = taskField?.GetValue(null) is Task initTask && !initTask.IsCompleted;
                    if (initStillRunning)
                    {
                        if (!allowBlockingWait)
                            return false;
                    }
                    else
                    {
                        object doneObj = mgrType.GetField("serializersAlreadyDone", staticFlags)?.GetValue(null);
                        if (doneObj is IDictionary doneDict)
                        {
                            if (doneDict.Contains(typeof(SaveGame)) && doneDict[typeof(SaveGame)] is XmlSerializer s0) serSave = s0;
                            if (doneDict.Contains(typeof(Farmer)) && doneDict[typeof(Farmer)] is XmlSerializer s1) serFarmer = s1;
                            if (doneDict.Contains(typeof(GameLocation)) && doneDict[typeof(GameLocation)] is XmlSerializer s2) serLoc = s2;
                        }
                    }
                }

                // Exact Stardew Valley 1.6.15 vanilla extra-type sets combined with SpaceCore.ModTypes
                // (Also constructs DescriptionElement & LegacyDescriptionElement cleanly to avoid SpaceCore-nrt's key collision!)
                serSave ??= new XmlSerializer(
                    typeof(SaveGame),
                    new[] { typeof(Character), typeof(GameLocation), typeof(Item), typeof(Quest), typeof(TerrainFeature) }
                        .Concat(modTypes).Distinct().ToArray());
                serFarmer ??= new XmlSerializer(
                    typeof(Farmer),
                    new[] { typeof(Item) }
                        .Concat(modTypes).Distinct().ToArray());
                serLoc ??= new XmlSerializer(
                    typeof(GameLocation),
                    new[] { typeof(Character), typeof(Item), typeof(TerrainFeature) }
                        .Concat(modTypes).Distinct().ToArray());
                var serDesc = new XmlSerializer(
                    typeof(DescriptionElement),
                    new[] { typeof(Character), typeof(Item) }
                        .Concat(modTypes).Distinct().ToArray());
                var serLegacyDesc = new XmlSerializer(
                    typeof(SaveMigrator_1_6.LegacyDescriptionElement),
                    new[] { typeof(DescriptionElement), typeof(Character), typeof(Item) }
                        .Concat(modTypes).Distinct().ToArray());

                fSerMain?.SetValue(null, serSave);
                fSerFarmer?.SetValue(null, serFarmer);
                fSerLoc?.SetValue(null, serLoc);
                fSerDesc?.SetValue(null, serDesc);
                fSerLegacyDesc?.SetValue(null, serLegacyDesc);

                try
                {
                    if (Game1.otherFarmers != null)
                        Game1.otherFarmers.Serializer = serFarmer;
                }
                catch { }

                // Clear any stale cached serializer entries in SaveSerializer._serializerLookup so GetSerializer(Type) uses our synced fields
                try
                {
                    FieldInfo lookupField = typeof(SaveSerializer).GetField("_serializerLookup", staticFlags);
                    if (lookupField?.GetValue(null) is Dictionary<Type, XmlSerializer> lookup)
                    {
                        lookup.Remove(typeof(SaveGame));
                        lookup.Remove(typeof(Farmer));
                        lookup.Remove(typeof(GameLocation));
                        lookup.Remove(typeof(DescriptionElement));
                        lookup.Remove(typeof(SaveMigrator_1_6.LegacyDescriptionElement));
                    }
                }
                catch { }

                _spaceCoreSyncedTypeCount = modTypes.Count;
                _spaceCoreSyncedMainRef = fSerMain?.GetValue(null) as XmlSerializer ?? serSave;
                _monitor?.Log($"[SDVMobileControls] Safe-Mode SpaceCore Serializer Bridge synced {modTypes.Count} custom type(s) ({reason}).", LogLevel.Info);
                return true;
            }
            catch (Exception ex)
            {
                _monitor?.Log($"[SDVMobileControls] SpaceCore Serializer Bridge error ({reason}): {ex.Message}", LogLevel.Warn);
                return false;
            }
        }

        private void OnSaveLoaded(object sender, SaveLoadedEventArgs e)
        {
            _externalHarmonyPatchCache.Clear();
            try { RamOptimizer?.OnSaveLoaded(); } catch { }
            // Stagger portrait sync past bed wake-up fade so the player can walk immediately without hitching!
            SchedulePortraitSync(reloadAll: true, delayTicks: 35, reason: "SaveLoaded");
            // Automatically recover any missed Level 5 / Level 10 profession choices (#GL-LTQ82M)
            try
            {
                if (Game1.player != null)
                    LevelUpMenu.AddMissedProfessionChoices(Game1.player);
            }
            catch { }
            ResetMailboxWatchdogSnapshot();
            // Lightweight in-memory master-volume guard (no blocking disk I/O or heavy OpenGL/Assembly scans on wake-up!)
            try { if (SoundEffect.MasterVolume < 0.01f) SoundEffect.MasterVolume = 1.0f; } catch { }
            // Show local Wi-Fi LAN IP when hosting a Co-op farm so PC/iOS friends can connect instantly
            try
            {
                if (Context.IsMultiplayer && Context.IsMainPlayer && Engine?.LanCoop != null)
                {
                    string lanIp = Engine.LanCoop.GetLocalLanIp(forceRefresh: true);
                    if (!string.IsNullOrEmpty(lanIp))
                    {
                        string toast = $"LAN HOST IP: {lanIp} (24642)";
                        Engine.ShowSaveToast(toast, Environment.TickCount64 / 1000.0 + 3.0);
                        try { Game1.chatBox?.addInfoMessage(toast); } catch { }
                        Monitor.Log($"[LanCoop] Hosting Co-op farm on LAN IP {lanIp}:24642", LogLevel.Info);
                    }
                }
            }
            catch { }
            if (!_audioDiagRanWorld) _audioDiagRanWorld = true;
            try { ExternalInput?.ApplyStardewGamepadMode(); } catch { }
        }

        private void OnDayStarted(object sender, DayStartedEventArgs e)
        {
            try { RamOptimizer?.OnDayStarted(); } catch { }
            // Only bulk-refresh seasonal portraits on season transitions (day 1); mid-season updates are handled via AssetsInvalidated/OnWarped!
            if (Game1.dayOfMonth == 1)
                SchedulePortraitSync(reloadAll: true, delayTicks: 35, reason: "SeasonStart");
            ResetMailboxWatchdogSnapshot();
            try { ExternalInput?.ApplyStardewGamepadMode(); } catch { }
        }

        private void OnReturnedToTitle(object sender, ReturnedToTitleEventArgs e)
        {
            try { Engine?.OnReturnedToTitle(); } catch { }
            try { ExternalInput?.OnReturnedToTitle(); } catch { }
            try { RamOptimizer?.OnReturnedToTitle(); } catch { }
            _portraitSyncDelayTicks = -1;
            _pendingReloadAllPortraits = false;
            _pendingPortraitKeys.Clear();
            _portraitSyncReason = null;
            _lastMailboxSnapshot.Clear();
            _lastMailboxDayKey = -1;
            _stuckReelingTicks = 0;
            _mineFloorPendingHudDraw = false;
            RestoreStashedHudMessagesIfNeeded();
            if (_registeredDisplayLinkPtr == IntPtr.Zero)
                TryRegisterGameDisplayLinkWithNative();
            _monitor?.Log("[GardenLauncher] Returned to Title — runtime states reset cleanly.", LogLevel.Debug);
        }

        private void LogMailDiagnostic(string phase)
        {
            try
            {
                int mbCount = Game1.mailbox?.Count ?? -1;
                int tomCount = Game1.player?.mailForTomorrow?.Count ?? -1;
                int recCount = Game1.player?.mailReceived?.Count ?? -1;
                int dictCount = -1;
                try
                {
                    var d = DataLoader.Mail(Game1.content);
                    dictCount = d?.Count ?? -1;
                }
                catch { }
                string preview = (mbCount > 0 && Game1.mailbox != null) ? string.Join(",", Game1.mailbox) : "none";
                _monitor?.Log($"[MailDiag:{phase}] {Game1.currentSeason} {Game1.dayOfMonth} Y{Game1.year} | mailbox={mbCount} ({preview}) | tomorrow={tomCount} | received={recCount} | Data/mail={dictCount}", LogLevel.Info);
            }
            catch { }
        }

        private static Dictionary<string, string> GetVanillaBaseMailDictionary()
        {
            LocalizedContentManager.LanguageCode curLang = LocalizedContentManager.CurrentLanguageCode;
            if (_vanillaBaseMailCache != null && _vanillaBaseMailLang == curLang)
                return _vanillaBaseMailCache;
            _vanillaBaseMailLang = curLang;
            _vanillaBaseMailCache = null;
            try
            {
                var sp = Game1.content?.ServiceProvider;
                string root = Game1.content?.RootDirectory;
                if (sp != null && !string.IsNullOrEmpty(root))
                {
                    // Plain MonoGame ContentManager reads unmodified localized Content/Data/mail.<lang>.xnb (or Data/mail.xnb) directly from disk,
                    // bypassing Content Patcher "Action": "Load" replacements from outdated 1.5 translation mods!
                    using var rawCm = new ContentManager(sp, root);
                    Dictionary<string, string> rawDict = null;
                    string langStr = LocalizedContentManager.CurrentLanguageString;
                    if (!string.IsNullOrEmpty(langStr) && !string.Equals(langStr, "en", StringComparison.OrdinalIgnoreCase))
                    {
                        try { rawDict = rawCm.Load<Dictionary<string, string>>("Data\\mail." + langStr); }
                        catch { rawDict = null; }
                    }
                    if (rawDict == null || rawDict.Count == 0)
                        rawDict = rawCm.Load<Dictionary<string, string>>("Data\\mail");
                    if (rawDict != null && rawDict.Count > 0)
                        _vanillaBaseMailCache = new Dictionary<string, string>(rawDict, StringComparer.OrdinalIgnoreCase);
                }
            }
            catch { }
            return _vanillaBaseMailCache;
        }

        private void OnAssetRequestedMailGuard(object sender, AssetRequestedEventArgs e)
        {
            if (e == null || !e.NameWithoutLocale.IsEquivalentTo("Data/mail"))
                return;

            e.Edit(asset =>
            {
                try
                {
                    var baseMail = GetVanillaBaseMailDictionary();
                    if (baseMail == null || baseMail.Count == 0)
                        return;
                    var dict = asset.AsDictionary<string, string>()?.Data;
                    if (dict == null)
                        return;

                    // Only restore missing keys when a legacy 1.5 full-file replacement wiped 15+ vanilla 1.6 mail entries;
                    // preserve intentional single-key removals by overhaul mods while always healing blank/null values!
                    bool restoreMissingKeys = dict.Count < baseMail.Count - 15;
                    int restored = 0;
                    foreach (var kv in baseMail)
                    {
                        if (string.IsNullOrEmpty(kv.Key) || string.IsNullOrEmpty(kv.Value))
                            continue;
                        if (dict.TryGetValue(kv.Key, out string existing))
                        {
                            if (string.IsNullOrWhiteSpace(existing))
                            {
                                dict[kv.Key] = kv.Value;
                                restored++;
                            }
                        }
                        else if (restoreMissingKeys)
                        {
                            dict[kv.Key] = kv.Value;
                            restored++;
                        }
                    }
                    if (restored > 0)
                    {
                        _monitor?.Log($"[MailGuard] Restored {restored} missing/empty Stardew 1.6 entries into '{e.Name}' (prevents broken mailbox from legacy 1.5 translation packs).", LogLevel.Info);
                    }
                }
                catch { }
            }, AssetEditPriority.Late);
        }

        private static void SchedulePortraitSync(bool reloadAll, int delayTicks, string reason)
        {
            if (reloadAll)
                _pendingReloadAllPortraits = true;
            if (_portraitSyncDelayTicks < 0 || delayTicks > _portraitSyncDelayTicks)
                _portraitSyncDelayTicks = delayTicks;
            if (string.IsNullOrEmpty(_portraitSyncReason) || reloadAll)
                _portraitSyncReason = reason;
        }

        private void OnAssetsInvalidatedPortraits(object sender, AssetsInvalidatedEventArgs e)
        {
            if (!Context.IsWorldReady || e?.NamesWithoutLocale == null)
                return;
            try
            {
                HashSet<string> invalidatedMaps = null;
                foreach (IAssetName asset in e.NamesWithoutLocale)
                {
                    if (asset == null || string.IsNullOrEmpty(asset.Name))
                        continue;
                    if (asset.IsEquivalentTo("Data/Characters"))
                    {
                        SchedulePortraitSync(reloadAll: true, delayTicks: 1, reason: "Data/Characters");
                        continue;
                    }
                    string raw = asset.Name;
                    if (raw.StartsWith("Portraits/", StringComparison.OrdinalIgnoreCase) ||
                        raw.StartsWith("Portraits\\", StringComparison.OrdinalIgnoreCase))
                    {
                        string norm = MapRamOptimizer.NormalizePortraitKey(raw);
                        if (!string.IsNullOrEmpty(norm))
                        {
                            _pendingPortraitKeys.Add(norm);
                            SchedulePortraitSync(reloadAll: false, delayTicks: 1, reason: "AssetsInvalidated");
                        }
                    }
                    else if (raw.StartsWith("Maps/", StringComparison.OrdinalIgnoreCase) ||
                             raw.StartsWith("Maps\\", StringComparison.OrdinalIgnoreCase))
                    {
                        // Bug #2 [CRITICAL]: Track invalidated Maps/* so off-screen locations reload cleanly on warp!
                        string normMap = MapRamOptimizer.NormalizePortraitKey(raw);
                        if (!string.IsNullOrEmpty(normMap))
                        {
                            invalidatedMaps ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            invalidatedMaps.Add(normMap);
                        }
                    }
                }
                if (invalidatedMaps != null && invalidatedMaps.Count > 0)
                    RamOptimizer?.MarkInvalidatedMaps(invalidatedMaps);
            }
            catch { }
        }

        private static void FlushPendingPortraitSync()
        {
            if (_portraitSyncDelayTicks < 0)
                return;
            if (!Context.IsWorldReady)
            {
                _portraitSyncDelayTicks = -1;
                _pendingReloadAllPortraits = false;
                _pendingPortraitKeys.Clear();
                _portraitSyncReason = null;
                return;
            }
            if (--_portraitSyncDelayTicks >= 0)
                return;

            bool reloadAll = _pendingReloadAllPortraits;
            string reason = _portraitSyncReason ?? "Sync";
            HashSet<string> keys = (!reloadAll && _pendingPortraitKeys.Count > 0)
                ? new HashSet<string>(_pendingPortraitKeys, StringComparer.OrdinalIgnoreCase)
                : null;
            _pendingReloadAllPortraits = false;
            _pendingPortraitKeys.Clear();
            _portraitSyncReason = null;

            try { RamOptimizer?.RefreshInvalidatedPortraits(keys, reloadAll, reason); } catch { }
        }

        private static void ResetMailboxWatchdogSnapshot()
        {
            try
            {
                _lastMailboxSnapshot.Clear();
                if (Game1.mailbox != null)
                {
                    for (int i = 0; i < Game1.mailbox.Count; i++)
                        _lastMailboxSnapshot.Add(Game1.mailbox[i] ?? string.Empty);
                }
                _lastMailboxDayKey = Game1.year * 1000 + (int)Game1.season * 100 + Game1.dayOfMonth;
            }
            catch { }
        }

        private static void PollMailboxWatchdog()
        {
            if (!Context.IsWorldReady || Game1.mailbox == null)
                return;
            try
            {
                int dayKey = Game1.year * 1000 + (int)Game1.season * 100 + Game1.dayOfMonth;
                if (dayKey != _lastMailboxDayKey)
                {
                    ResetMailboxWatchdogSnapshot();
                    return;
                }

                int curCount = Game1.mailbox.Count;
                int prevCount = _lastMailboxSnapshot.Count;
                if (curCount < prevCount)
                {
                    bool openedLetter = Game1.activeClickableMenu is LetterViewerMenu;
                    if (!openedLetter)
                    {
                        for (int i = 0; i < prevCount; i++)
                        {
                            string oldId = _lastMailboxSnapshot[i];
                            if (!string.IsNullOrEmpty(oldId) && !Game1.mailbox.Contains(oldId))
                            {
                                bool inReceived = Game1.player?.mailReceived != null && Game1.player.mailReceived.Contains(oldId);
                                _monitor?.Log($"[MailDiag:Watchdog] Mail '{oldId}' left Game1.mailbox without opening LetterViewerMenu (mailReceived={inReceived}, activeMenu={Game1.activeClickableMenu?.GetType().Name ?? "none"}).", LogLevel.Warn);
                            }
                        }
                    }
                }

                if (curCount != prevCount)
                {
                    _lastMailboxSnapshot.Clear();
                    for (int i = 0; i < curCount; i++)
                        _lastMailboxSnapshot.Add(Game1.mailbox[i] ?? string.Empty);
                }
            }
            catch { }
        }

        private void OnWarped(object sender, WarpedEventArgs e)
        {
            if (e != null && e.IsLocalPlayer)
            {
                try { RamOptimizer?.OnWarped(e.NewLocation); } catch { }
                try { RamOptimizer?.RefreshLocationPortraits(e.NewLocation); } catch { }
            }
        }

        private static void RestoreStashedHudMessagesIfNeeded()
        {
            if (!_hudMessagesStashed)
                return;
            _hudMessagesStashed = false;
            try
            {
                if (_stashedHudMessages.Count > 0 && Game1.hudMessages != null)
                {
                    if (Game1.hudMessages.Count == 0)
                    {
                        Game1.hudMessages.AddRange(_stashedHudMessages);
                    }
                    else
                    {
                        // Preserve any new HUDMessage pushed during drawHUD at the end
                        Game1.hudMessages.InsertRange(0, _stashedHudMessages);
                    }
                }
            }
            catch { }
            finally
            {
                _stashedHudMessages.Clear();
            }
        }

        private void OnRenderedWorldRestoreMineFloor(object sender, RenderedWorldEventArgs e)
        {
            try { Engine?.DrawWorldOverlays(e.SpriteBatch); } catch { }
        }

        private void OnRenderingStepHudRelocate(object sender, RenderingStepEventArgs e)
        {
            if (e == null || Engine == null)
                return;

            // Bug #7 + v3.0.11: Mine/Volcano floor relocation uses a non-destructive IL transpiler
            // (TranspilerMineFloorDraw -> ShouldSkipVanillaMineFloorText) and NEVER mutates takingMapScreenshot!
            if (e.Step == RenderSteps.HUD)
            {
                // Bug #38 Safe Mode fallback: ensure DayTimeMoneyBox safe-area shift is applied before HUD draw
                try { Engine.ApplySafeAreaToDayTimeMoneyBox(null, force: true); } catch { }
            }
        }

        private void OnRenderedStepHudRelocate(object sender, RenderedStepEventArgs e)
        {
            if (e == null || e.Step != RenderSteps.HUD)
                return;

            // Zero-Harmony cursor hide + Mobile placement box anchoring (runs every frame right BEFORE DrawOverlays -> Game1.drawMouseCursor()!)
            try
            {
                Engine?.ApplyMobileCursorAndPlacementState(
                    ExternalInput != null && ExternalInput.IsExternalMouseActive,
                    ExternalInput != null && ExternalInput.IsPhysicalGamepadActive,
                    ExternalInput != null && (ExternalInput.IsRightStickSteeringGameplayCursor || ExternalInput.IsRightStickMenuCursorActive));
            }
            catch { }

            if (_mineFloorPendingHudDraw)
            {
                _mineFloorPendingHudDraw = false;
                try
                {
                    if (e.SpriteBatch != null && Engine != null && Context.IsWorldReady && (Game1.game1 == null || !Game1.game1.takingMapScreenshot))
                    {
                        Rectangle tsarea = Game1.graphics.GraphicsDevice.Viewport.GetTitleSafeArea();
                        if (Engine.TryGetMineFloorSafePosition(tsarea, out int fx, out int fy))
                        {
                            if (Game1.currentLocation is MineShaft ms && !ms.isSideBranch())
                            {
                                int area = ms.getMineArea(-1);
                                Color color = (area == 0 || (ms.isDarkArea() && area != 121)) ? SpriteText.color_White
                                    : area == 10 ? SpriteText.color_Green
                                    : area == 40 ? SpriteText.color_Cyan
                                    : area == 80 ? SpriteText.color_Red
                                    : SpriteText.color_Purple;
                                string levelStr = (ms.mineLevel + (area == 121 ? -120 : 0)).ToString();
                                int height = SpriteText.getHeightOfString(levelStr);
                                SpriteText.drawString(e.SpriteBatch, levelStr, fx, fy, 999999, -1, height, 1f, 1f, false, 2, "", color);
                                if (ms.mustKillAllMonstersToAdvance() && Game1.mouseCursors != null && !Game1.mouseCursors.IsDisposed)
                                {
                                    int width = SpriteText.getWidthOfString(levelStr);
                                    e.SpriteBatch.Draw(
                                        Game1.mouseCursors,
                                        new Vector2(fx + width + 16, fy) + new Vector2(4f, 6f) * 4f,
                                        new Rectangle(192, 324, 7, 10),
                                        Color.White,
                                        0f,
                                        new Vector2(3f, 5f),
                                        4f + Game1.dialogueButtonScale / 25f,
                                        SpriteEffects.None,
                                        1f);
                                }

                                // Stardew 1.6 Desert Festival Skull Cavern Calico Egg Rating HUD
                                if (area == 121 && Utility.IsPassiveFestivalDay("DesertFestival") && Game1.player?.team != null)
                                {
                                    int eggRating = Game1.player.team.calicoEggSkullCavernRating.Value + 1;
                                    int eggY = fy + height + 12;
                                    if (Game1.mouseCursors_1_6 != null && !Game1.mouseCursors_1_6.IsDisposed)
                                    {
                                        e.SpriteBatch.Draw(
                                            Game1.mouseCursors_1_6,
                                            new Vector2(fx, eggY),
                                            new Rectangle(0, 19, 16, 15),
                                            Color.White,
                                            0f,
                                            Vector2.Zero,
                                            4f,
                                            SpriteEffects.None,
                                            1f);
                                    }
                                    SpriteText.drawString(e.SpriteBatch, eggRating.ToString(), fx + 72, eggY + 4, 999999, -1, height, 1f, 1f, false, 2, "", SpriteText.color_Red);
                                }
                            }
                            else if (Game1.currentLocation is VolcanoDungeon vd && vd.level.Value > 0)
                            {
                                string levelStr = vd.level.Value.ToString();
                                SpriteText.drawString(e.SpriteBatch, levelStr, fx, fy, 999999, -1, 999999, 1f, 1f, false, 2, "", SpriteText.color_Red);
                            }
                        }
                    }
                }
                catch { }
            }

            if (_registeredDisplayLinkPtr == IntPtr.Zero)
                TryRegisterGameDisplayLinkWithNative();
        }

        private void OnUpdateTicking(object sender, UpdateTickingEventArgs e)
        {
            try { Engine?.MaintainTargetedToolSwing(); } catch { }
            try
            {
                if (!_gardenHooksInstalled)
                    EnsureGardenModHooksInstalled("UpdateTicking");
                if (ExternalInput != null)
                {
                    if (Engine != null)
                        ExternalInput.SyncPureGamepadConfig(Engine.IsPureGamepadMode);
                    ExternalInput.SetManagedSuppressed(Engine != null && Engine.IsUiOverlayBlockingExternalInput(null));
                    // CRITICAL: Poll & push SInputState.<ControllerState>k__BackingField AFTER SInputState.TrueUpdate()
                    // and BEFORE Game1._update() -> Game1.updateActiveMenu() so Gamepad UI menus work 100% on 0% JIT!
                    ExternalInput.PollFrame();
                    // Bug #10: Lazily install the 15+ ExternalInput Harmony detours ONLY when an external device is actually detected
                    // (or PureGamepadMode is enabled), saving per-frame Harmony overhead for touch-only players!
                    if (!_extHarmonyPatchesInstalled && (ExternalInput.IsExternalDeviceActive || (Engine != null && Engine.IsPureGamepadMode)))
                    {
                        InstallExternalInputHarmonyPatches("ExternalDeviceDetected");
                    }
                    bool extGpNow = ExternalInput.IsPhysicalGamepadActive || (Engine != null && Engine.IsPureGamepadMode);
                    if (extGpNow != _lastSyncedExtGamepadActive)
                    {
                        SyncBoundExtGamepadActive(extGpNow);
                    }
                }
            }
            catch { }
        }

        private void OnUpdateTicked(object sender, UpdateTickedEventArgs e)
        {
            _mineFloorPendingHudDraw = false;
            RestoreStashedHudMessagesIfNeeded();
            if (_registeredDisplayLinkPtr == IntPtr.Zero || (++_displayLinkCheckTicks >= 180))
            {
                _displayLinkCheckTicks = 0;
                TryRegisterGameDisplayLinkWithNative();
            }
            try
            {
                if (ExternalInput != null)
                {
                    if (Engine != null)
                        ExternalInput.SyncPureGamepadConfig(Engine.IsPureGamepadMode);
                    ExternalInput.SetManagedSuppressed(Engine != null && Engine.IsUiOverlayBlockingExternalInput(null));
                    ExternalInput.UpdateControllerRumble();
                }
            }
            catch { }
            try
            {
                Engine?.ApplyMobileCursorAndPlacementState(
                    ExternalInput != null && ExternalInput.IsExternalMouseActive,
                    ExternalInput != null && ExternalInput.IsPhysicalGamepadActive,
                    ExternalInput != null && (ExternalInput.IsRightStickSteeringGameplayCursor || ExternalInput.IsRightStickMenuCursorActive));
            }
            catch { }
            try { Engine?.OnUpdateTickedGlobal(); } catch { }
            if (_bootGameLaunched && _spaceCoreSyncedTypeCount < 0 && (++_spaceCoreSyncTicks == 5 || _spaceCoreSyncTicks == 60 || _spaceCoreSyncTicks == 180))
            {
                TrySyncSpaceCoreSerializers("GameLaunched+" + _spaceCoreSyncTicks + "t", allowBlockingWait: false);
            }
            try
            {
                // Zero-Harmony 0% JIT BobberBar physics + orphaned isReeling post-BobberBar rescue
                if (Game1.activeClickableMenu is BobberBar activeBobber)
                {
                    _stuckReelingTicks = 0;
                    PostfixBobberBarUpdate(activeBobber);
                }
                else if (Context.IsWorldReady &&
                         Game1.activeClickableMenu == null &&
                         !Game1.eventUp &&
                         Game1.player?.CurrentTool is FishingRod curRod &&
                         curRod.isReeling &&
                         !curRod.isFishing &&
                         !curRod.isNibbling &&
                         !curRod.isCasting &&
                         !curRod.isTimingCast &&
                         !curRod.castedButBobberStillInAir &&
                         !curRod.pullingOutOfWater &&
                         !curRod.fishCaught &&
                         !curRod.showingTreasure)
                {
                    int stuckLimit = (Context.IsMultiplayer && !Context.IsMainPlayer) ? 120 : 60;
                    if (++_stuckReelingTicks >= stuckLimit)
                    {
                        _stuckReelingTicks = 0;
                        curRod.doneFishing(Game1.player, consumeBaitAndTackle: false);
                    }
                }
                else
                {
                    _stuckReelingTicks = 0;
                }
            }
            catch { }
            try { RamOptimizer?.PollManualPruneFlag(); } catch { }
            FlushPendingPortraitSync();
            PollMailboxWatchdog();
            PollOpenAlAudioResumeWatchdog();
            if (++_harmonyMaintTicks >= 1800)
            {
                _harmonyMaintTicks = 0;
                try { _fnHarmonyTickMaint?.Invoke(); } catch { }
            }
            if (!_audioDiagRanLaunch && ++_audioDiagTicks >= 120)
            {
                _audioDiagRanLaunch = true;
                RunAudioDiagnosticAndRepair("GameLaunched+2s");
            }
            if (BoundPadTypes.Count >= 2 && _monoGamePadHookBound && _gardenHooksInstalled)
                return;
            if (BoundPadTypes.Count > 0 && _retryTicks > 300)
                return;
            if (++_retryTicks % 30 == 0)
            {
                BindAllLoadedTouchVirtualPads("UpdateTicked");
                EnsureGardenModHooksInstalled("UpdateTicked");
                // Bug #10: If ExternalInput Harmony is active and SDViOSTouchControls loaded late (without GardenDelegatingModHooks), retry patching it!
                if (_extHarmonyPatchesInstalled && !_gardenHooksInstalled && PatchedTouchHookTypes.Count == 0)
                    InstallExternalInputHarmonyPatches("UpdateTicked-LateTouchHooks");
            }
        }

        private static void PollOpenAlAudioResumeWatchdog()
        {
            if (!_bootGameLaunched || ++_openAlWatchdogTicks < 15)
                return;
            _openAlWatchdogTicks = 0;
            try
            {
                if (!_gardenNativeResolved)
                    EnsureGardenNativeBridgeResolved();

                // C5 fix: NEVER fight an active iOS AVAudioSession interruption (Siri / call / alarm);
                // wait until iOS delivers InterruptionEnded and clears sdv_is_audio_interrupted()!
                if (_fnIsAudioInterrupted != null && _fnIsAudioInterrupted() != 0)
                    return;

                int curAudioSeq = _fnAudioResumeSeq != null ? _fnAudioResumeSeq() : -1;
                bool seqAdvanced = (curAudioSeq > 0 && curAudioSeq != _lastAudioResumeSeq);

                if (!_openAlWatchdogResolved)
                {
                    _openAlWatchdogResolved = true;
                    const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                    Assembly mgAsm = typeof(SoundEffect).Assembly;
                    Type oalType = mgAsm.GetType("Microsoft.Xna.Framework.Audio.OpenALSoundController");
                    Type alcType = mgAsm.GetType("MonoGame.OpenAL.Alc");
                    _oalInstProp = oalType?.GetProperty("Instance", any);
                    _oalCtxField = oalType?.GetField("_context", any);
                    _alcGetCurDel = alcType?.GetField("GetCurrentContext", any)?.GetValue(null) as Delegate;
                    _alcMakeCurDel = alcType?.GetField("MakeContextCurrent", any)?.GetValue(null) as Delegate;
                    _alcProcDel = alcType?.GetField("ProcessContext", any)?.GetValue(null) as Delegate;
                }
                if (_oalInstProp == null || _oalCtxField == null || _alcGetCurDel == null || _alcMakeCurDel == null)
                    return;

                object inst = _oalInstProp.GetValue(null);
                if (inst == null)
                    return;
                IntPtr ctx = (IntPtr)(_oalCtxField.GetValue(inst) ?? IntPtr.Zero);
                if (ctx == IntPtr.Zero)
                    return;

                IntPtr curCtx = (IntPtr)(_alcGetCurDel.DynamicInvoke() ?? IntPtr.Zero);
                if (curCtx == IntPtr.Zero || seqAdvanced)
                {
                    if (curAudioSeq > 0)
                        _lastAudioResumeSeq = curAudioSeq;
                    _alcMakeCurDel.DynamicInvoke(ctx);
                    _alcProcDel?.DynamicInvoke(ctx);
                    if (SoundEffect.MasterVolume < 0.01f)
                        SoundEffect.MasterVolume = 1.0f;
                    _monitor?.Log(
                        curCtx == IntPtr.Zero
                            ? "[AudioAutoHeal] Restored suspended OpenAL context after iOS interruption!"
                            : $"[AudioAutoHeal] Re-processed OpenAL context after iOS audio route/resume event (seq={curAudioSeq}).",
                        LogLevel.Info);
                }
                else if (_lastAudioResumeSeq < 0 && curAudioSeq >= 0)
                {
                    _lastAudioResumeSeq = curAudioSeq;
                }
            }
            catch { }
        }

        private void RunAudioDiagnosticAndRepair(string phase)
        {
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var sb = new StringBuilder();
            sb.Append($"[AudioDiag:{phase}] ");
            try
            {
                if (SoundEffect.MasterVolume < 0.01f)
                {
                    SoundEffect.MasterVolume = 1.0f;
                    sb.Append("FixedMasterVol=1.0 ");
                }

                sb.Append($"MasterVol={SoundEffect.MasterVolume:F2} ");
                if (Game1.options != null)
                {
                    sb.Append($"Opt(mus={Game1.options.musicVolumeLevel:F2},sfx={Game1.options.soundVolumeLevel:F2},amb={Game1.options.ambientVolumeLevel:F2}) ");
                }
                sb.Append($"AE={Game1.audioEngine?.GetType().Name ?? "null"}(disp={Game1.audioEngine?.IsDisposed}) ");
                sb.Append($"SB={Game1.soundBank?.GetType().Name ?? "null"} ");
                sb.Append($"WB={Game1.waveBank != null}(prep={Game1.waveBank?.IsPrepared}) ");
                sb.Append($"WB14={Game1.waveBank1_4 != null}(prep={Game1.waveBank1_4?.IsPrepared}) ");

                Assembly mgAsm = typeof(SoundEffect).Assembly;
                Type oalType = mgAsm.GetType("Microsoft.Xna.Framework.Audio.OpenALSoundController");
                Type alcType = mgAsm.GetType("MonoGame.OpenAL.Alc");
                Type alType = mgAsm.GetType("MonoGame.OpenAL.AL");

                if (oalType != null)
                {
                    object inst = oalType.GetProperty("Instance", any)?.GetValue(null);
                    if (inst != null)
                    {
                        IntPtr dev = (IntPtr)(oalType.GetField("_device", any)?.GetValue(inst) ?? IntPtr.Zero);
                        IntPtr ctx = (IntPtr)(oalType.GetField("_context", any)?.GetValue(inst) ?? IntPtr.Zero);
                        bool adpcm = (bool)(oalType.GetProperty("SupportsAdpcm", any)?.GetValue(inst) ?? false);
                        var avail = oalType.GetField("availableSourcesCollection", any)?.GetValue(inst) as System.Collections.ICollection;
                        var inUse = oalType.GetField("inUseSourcesCollection", any)?.GetValue(inst) as System.Collections.ICollection;
                        sb.Append($"OAL(dev=0x{dev.ToInt64():X},ctx=0x{ctx.ToInt64():X},adpcm={adpcm},avail={avail?.Count ?? -1},inUse={inUse?.Count ?? -1}) ");

                        if (alcType != null && ctx != IntPtr.Zero)
                        {
                            var delGetCur = alcType.GetField("GetCurrentContext", any)?.GetValue(null) as Delegate;
                            var delMakeCur = alcType.GetField("MakeContextCurrent", any)?.GetValue(null) as Delegate;
                            var delProc = alcType.GetField("ProcessContext", any)?.GetValue(null) as Delegate;
                            IntPtr curCtx = delGetCur != null ? (IntPtr)delGetCur.DynamicInvoke() : IntPtr.Zero;
                            sb.Append($"curCtx=0x{curCtx.ToInt64():X} ");
                            if (curCtx == IntPtr.Zero && delMakeCur != null)
                            {
                                delMakeCur.DynamicInvoke(ctx);
                                delProc?.DynamicInvoke(ctx);
                                sb.Append("REBOUND_CTX ");
                            }
                            else
                            {
                                delProc?.DynamicInvoke(ctx);
                            }
                            var delAlcErr = (alcType.GetField("GetErrorForDevice", any) ?? alcType.GetField("GetError", any))?.GetValue(null) as Delegate;
                            if (delAlcErr != null && dev != IntPtr.Zero)
                                sb.Append($"alcErr={delAlcErr.DynamicInvoke(dev)} ");
                        }
                    }
                    else
                    {
                        sb.Append("OAL=null ");
                    }
                }

                if (alType != null)
                {
                    var delAlErr = alType.GetField("GetError", any)?.GetValue(null) as Delegate;
                    if (delAlErr != null)
                        sb.Append($"alErr={delAlErr.DynamicInvoke()} ");
                }

                // Test loading track 0 from WaveBank directly to catch any hidden exception!
                if (Game1.waveBank != null)
                {
                    MethodInfo mLoad = typeof(WaveBank).GetMethod("LoadSoundEffect", any);
                    if (mLoad != null)
                    {
                        try
                        {
                            object se = mLoad.Invoke(Game1.waveBank, new object[] { 0 });
                            if (se != null)
                            {
                                object buf = se.GetType().GetField("SoundBuffer", any)?.GetValue(se);
                                int alBuf = buf != null ? (int)(buf.GetType().GetField("openALDataBuffer", any)?.GetValue(buf) ?? -1) : -1;
                                int sz = buf != null ? (int)(buf.GetType().GetField("dataSize", any)?.GetValue(buf) ?? -1) : -1;
                                double dur = buf != null ? (double)(buf.GetType().GetProperty("Duration", any)?.GetValue(buf) ?? -1.0) : -1.0;
                                sb.Append($"WB0=OK(alBuf={alBuf},sz={sz},dur={dur:F2}s) ");
                            }
                            else
                            {
                                sb.Append("WB0=null ");
                            }
                        }
                        catch (Exception ex)
                        {
                            Exception inner = ex.InnerException ?? ex;
                            sb.Append($"WB0=ERR({inner.GetType().Name}:{inner.Message}) ");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                sb.Append($"DiagErr={ex.GetType().Name}:{ex.Message}");
            }

            string line = sb.ToString();
            _monitor?.Log(line, LogLevel.Info);
            try
            {
                string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                string errDir = Path.Combine(docs, "ErrorLogs");
                Directory.CreateDirectory(errDir);
                string diagPath = Path.Combine(errDir, "audio-diag.log");
                string entryLine = $"[{DateTime.Now:HH:mm:ss}] {line}\n";
                if (!_audioDiagWroteThisSession)
                {
                    _audioDiagWroteThisSession = true;
                    File.WriteAllText(diagPath, entryLine);
                }
                else
                {
                    File.AppendAllText(diagPath, entryLine);
                }
            }
            catch { }
        }

        private void BindAllLoadedTouchVirtualPads(string phase)
        {
            const BindingFlags stat = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

            if (!_monoGamePadHookBound && ExternalInput != null && ExternalInput.IsNativeBridgeAvailable)
            {
                try
                {
                    FieldInfo fExtGp = typeof(GamePad).GetField("ExternalGetStateHook", stat);
                    if (fExtGp != null)
                    {
                        Func<int, GamePadState> gpDel = OnExternalGamePadGetStateHook;
                        fExtGp.SetValue(null, gpDel);
                        _monoGamePadHookBound = true;
                        _monitor?.Log($"[{phase}] BOUND Direct IL GamePad.ExternalGetStateHook on MonoGame.Framework (0% JIT SMAPI GamePad events active)!", LogLevel.Info);
                    }
                }
                catch { }
            }

            foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type qsm = null;
                try { qsm = asm.GetType("SDViOSTouchControls.QuickSaveManager", throwOnError: false); } catch { }
                if (qsm != null && !BoundQuickSaveTypes.Contains(qsm))
                {
                    try
                    {
                        FieldInfo fCanSave = qsm.GetField("MobileCanSaveBlockReasonHook", stat);
                        FieldInfo fOnLoaded = qsm.GetField("MobileOnSaveLoadedHook", stat);
                        if (fCanSave != null)
                        {
                            Func<object, string> csDel = OnMobileQuickSaveBlockReason;
                            fCanSave.SetValue(null, csDel);
                        }
                        if (fOnLoaded != null)
                        {
                            Func<object, bool> olDel = OnMobileQuickSaveLoaded;
                            fOnLoaded.SetValue(null, olDel);
                        }
                        if (fCanSave != null || fOnLoaded != null)
                        {
                            BoundQuickSaveTypes.Add(qsm);
                            _monitor?.Log($"[{phase}] BOUND Direct IL QuickSave safety hooks on {asm.GetName().Name}!", LogLevel.Info);
                        }
                    }
                    catch { }
                }

                Type tvp = null;
                try
                {
                    tvp = asm.GetType("SDViOSTouchControls.TouchVirtualPad", throwOnError: false);
                }
                catch { continue; }

                if (tvp == null || BoundPadTypes.Contains(tvp))
                    continue;

                try
                {
                    FieldInfo fUpd = tvp.GetField("MobileUpdateHook", stat);
                    FieldInfo fDrw = tvp.GetField("MobileDrawHook", stat);
                    FieldInfo fKeys = tvp.GetField("MobileExtraKeysHook", stat);
                    FieldInfo fKeysList = tvp.GetField("MobileExtraKeysListHook", stat);
                    FieldInfo fHasKeys = tvp.GetField("MobileHasExtraKeysHook", stat);
                    FieldInfo fExtGpAct = tvp.GetField("ExternalGamepadActive", stat);
                    if (fExtGpAct != null && !BoundExtGamepadFields.Contains(fExtGpAct))
                    {
                        BoundExtGamepadFields.Add(fExtGpAct);
                        SyncBoundExtGamepadActive((ExternalInput != null && ExternalInput.IsPhysicalGamepadActive) || (Engine != null && Engine.IsPureGamepadMode));
                    }
                    if (fUpd == null || fDrw == null)
                    {
                        _monitor.Log($"[{phase}] Found {tvp.FullName} in {asm.GetName().Name}, but MobileUpdateHook/MobileDrawHook fields missing!", LogLevel.Warn);
                        continue;
                    }

                    Func<object, GameTime, bool> updDel = OnMobileUpdate;
                    Func<object, SpriteBatch, bool> drwDel = OnMobileDraw;
                    fUpd.SetValue(null, updDel);
                    fDrw.SetValue(null, drwDel);
                    if (fKeys != null)
                    {
                        Action<HashSet<Keys>> keysDel = OnPopulateExtraKeys;
                        fKeys.SetValue(null, keysDel);
                    }
                    if (fKeysList != null)
                    {
                        Action<List<Keys>> keysListDel = OnPopulateExtraKeysList;
                        fKeysList.SetValue(null, keysListDel);
                    }
                    if (fHasKeys != null)
                    {
                        Func<bool> hasKeysDel = OnHasActiveExtraKeys;
                        fHasKeys.SetValue(null, hasKeysDel);
                    }

                    BoundPadTypes.Add(tvp);
                    _monitor.Log($"[{phase}] BOUND DIRECT IL HOOKS on {asm.GetName().Name} (ExtraKeys={fKeys != null}, ExtraKeysList={fKeysList != null}, HasKeys={fHasKeys != null})! Mode={Engine.CurrentMode}", LogLevel.Info);
                }
                catch (Exception ex)
                {
                    _monitor.Log($"[{phase}] Failed binding hooks on {asm.GetName().Name}: {ex}", LogLevel.Error);
                }
            }
        }

        private static GamePadState OnExternalGamePadGetStateHook(int index)
        {
            var ext = ExternalInput;
            return (index == 0 && ext != null) ? ext.PollAndGetRawStateForSmapi(0) : default;
        }

        private static bool OnHasActiveExtraKeys()
        {
            return (Engine != null && Engine.HasActiveExtraKeys()) ||
                   (ExternalInput != null && ExternalInput.HasPhysicalKeysPressed);
        }

        private static string OnMobileQuickSaveBlockReason(object qsm)
        {
            if (Game1.player == null)
                return null;
            if (Game1.player.isRidingHorse() || Game1.player.mount != null)
                return "Please dismount your horse before quick saving.";
            if (Game1.isWarping || Game1.fadeToBlack || Game1.currentMinigame != null || Game1.CurrentEvent != null)
                return "Cannot quick save during a warp, event, or minigame.";
            if (Game1.player.UsingTool || Game1.player.isEating)
                return "Please wait for current action to finish before quick saving.";
            return null;
        }

        private static bool IsTileSafeForQuickLoad(GameLocation loc, int tx, int ty)
        {
            if (loc == null || tx < 0 || ty < 0)
                return false;
            try
            {
                if (loc.Map?.Layers != null && loc.Map.Layers.Count > 0)
                {
                    var l0 = loc.Map.Layers[0];
                    if (tx >= l0.LayerWidth || ty >= l0.LayerHeight)
                        return false;
                }
                Vector2 tv = new Vector2(tx, ty);
                if (!loc.isTilePlaceable(tv, false) && !loc.isTilePassable(new xTile.Dimensions.Location(tx, ty), Game1.viewport))
                    return false;
                if (loc.isWaterTile(tx, ty) || loc.isOpenWater(tx, ty))
                    return false;
                Rectangle box = new Rectangle(tx * 64 + 8, ty * 64 + 8, 48, 48);
                if (loc.isCollidingPosition(box, Game1.viewport, true, 0, false, Game1.player))
                    return false;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool OnMobileQuickSaveLoaded(object qsm)
        {
            if (qsm == null)
                return false;
            const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            try
            {
                Type qsmType = qsm.GetType();
                object state = qsmType.GetMethod("LoadStateData", any)?.Invoke(qsm, null);
                IMonitor qMon = qsmType.GetField("_monitor", any)?.GetValue(qsm) as IMonitor ?? _monitor;
                if (state == null)
                {
                    qMon?.Log("[QuickSave] No midday save state found for this save (starting at regular morning).", LogLevel.Trace);
                    return true;
                }

                Type stType = state.GetType();
                string locName = stType.GetProperty("LocationName", any)?.GetValue(state) as string ?? "";
                int tileX = (int)(stType.GetProperty("TileX", any)?.GetValue(state) ?? 0);
                int tileY = (int)(stType.GetProperty("TileY", any)?.GetValue(state) ?? 0);
                float posX = (float)(stType.GetProperty("PositionX", any)?.GetValue(state) ?? 0f);
                float posY = (float)(stType.GetProperty("PositionY", any)?.GetValue(state) ?? 0f);
                int facing = (int)(stType.GetProperty("FacingDirection", any)?.GetValue(state) ?? 2);
                int health = (int)(stType.GetProperty("Health", any)?.GetValue(state) ?? 0);
                float stamina = (float)(stType.GetProperty("Stamina", any)?.GetValue(state) ?? 0f);
                bool swimming = (bool)(stType.GetProperty("IsSwimming", any)?.GetValue(state) ?? false);
                int timeOfDay = (int)(stType.GetProperty("TimeOfDay", any)?.GetValue(state) ?? 600);
                int mineLevel = (int)(stType.GetProperty("MineLevel", any)?.GetValue(state) ?? 0);
                string tsText = stType.GetProperty("TimestampText", any)?.GetValue(state) as string ?? "";

                qMon?.Log($"[QuickSave] Restoring midday state (v1.0.6 safe): {tsText} at {locName} ({posX:F0},{posY:F0})...", LogLevel.Info);
                qsmType.GetMethod("RestoreShippingBin", any)?.Invoke(qsm, null);

                FieldInfo fPendingPos = qsmType.GetField("_pendingPositionRestore", any);
                FieldInfo fPendingFace = qsmType.GetField("_pendingFacingDirection", any);
                fPendingPos?.SetValue(qsm, null);

                bool usedExactPos = false;
                GameLocation targetLoc = !string.IsNullOrEmpty(locName) ? Game1.getLocationFromName(locName) : null;
                if (targetLoc is MineShaft ms)
                {
                    // Procedural mine/Skull Cavern layout regenerates on load: spawn safely on the floor's entrance ladder!
                    Vector2 rawLadder = ms.tileBeneathLadder;
                    Point safeLadder = new Point((int)rawLadder.X, (int)rawLadder.Y);
                    if (safeLadder.X <= 0 && safeLadder.Y <= 0)
                        safeLadder = new Point(Math.Max(1, tileX), Math.Max(1, tileY));
                    Game1.warpFarmer(locName, safeLadder.X, safeLadder.Y, false);
                }
                else if (targetLoc is VolcanoDungeon vd)
                {
                    if (IsTileSafeForQuickLoad(vd, tileX, tileY))
                    {
                        Game1.warpFarmer(locName, tileX, tileY, false);
                        usedExactPos = true;
                    }
                    else
                    {
                        Game1.warpFarmer("IslandNorth", 40, 23, false);
                    }
                }
                else if (targetLoc != null)
                {
                    if (swimming || IsTileSafeForQuickLoad(targetLoc, tileX, tileY))
                    {
                        Game1.warpFarmer(locName, tileX, tileY, false);
                        usedExactPos = true;
                    }
                    else
                    {
                        int safeX = tileX, safeY = tileY;
                        bool found = false;
                        for (int r = 1; r <= 4 && !found; r++)
                        {
                            for (int dy = -r; dy <= r && !found; dy++)
                            {
                                for (int dx = -r; dx <= r && !found; dx++)
                                {
                                    if (IsTileSafeForQuickLoad(targetLoc, tileX + dx, tileY + dy))
                                    {
                                        safeX = tileX + dx;
                                        safeY = tileY + dy;
                                        found = true;
                                    }
                                }
                            }
                        }
                        Game1.warpFarmer(locName, safeX, safeY, false);
                    }
                }
                else if (locName.StartsWith("UndergroundMine", StringComparison.OrdinalIgnoreCase) && mineLevel > 0)
                {
                    Game1.warpFarmer("Mine", 18, 13, false);
                }
                else
                {
                    var home = Game1.player != null ? Utility.getHomeOfFarmer(Game1.player) : null;
                    Point entry = home != null ? home.getEntryLocation() : new Point(9, 9);
                    Game1.warpFarmer(home?.NameOrUniqueName ?? "FarmHouse", entry.X, entry.Y, false);
                }

                if (Game1.player != null)
                {
                    if (usedExactPos && posX > 0f && posY > 0f)
                    {
                        Vector2 exactVec = new Vector2(posX, posY);
                        Game1.player.Position = exactVec;
                        fPendingPos?.SetValue(qsm, (Vector2?)exactVec);
                    }
                    fPendingFace?.SetValue(qsm, facing);
                    Game1.player.faceDirection(facing);
                    if (health > 0)
                        Game1.player.health = Math.Min(health, Game1.player.maxHealth);
                    if (stamina > 0f)
                        Game1.player.Stamina = Math.Min(stamina, Game1.player.MaxStamina);
                    if (swimming && usedExactPos)
                    {
                        try
                        {
                            Game1.player.changeIntoSwimsuit();
                            Game1.player.swimming.Value = true;
                        }
                        catch { }
                    }
                }

                // H20 fix: Advance clock to saved TimeOfDay while freezing all active world machine timers (objects, IndoorPots, furniture)
                // to int.MaxValue/2 BEFORE SafelySetTime so performTenMinuteClockUpdate() NEVER finishes machines or triggers Hoppers!
                if (timeOfDay >= 600 && timeOfDay <= 2600)
                {
                    var machineSnap = new List<(StardewValley.Object obj, int mins, bool ready)>(256);
                    var seenObjs = new HashSet<StardewValley.Object>();
                    void SnapAndFreeze(StardewValley.Object o)
                    {
                        if (o == null || !seenObjs.Add(o)) return;
                        int mins = o.minutesUntilReady.Value;
                        bool ready = o.readyForHarvest.Value;
                        machineSnap.Add((o, mins, ready));
                        if (mins > 0)
                            o.minutesUntilReady.Value = int.MaxValue / 2;
                    }
                    try
                    {
                        Utility.ForEachLocation(loc =>
                        {
                            if (loc?.objects != null)
                            {
                                foreach (var kv in loc.objects.Pairs)
                                {
                                    var o = kv.Value;
                                    if (o == null) continue;
                                    SnapAndFreeze(o);
                                    if (o is StardewValley.Objects.IndoorPot pot && pot.heldObject.Value != null)
                                        SnapAndFreeze(pot.heldObject.Value);
                                }
                            }
                            if (loc?.furniture != null)
                            {
                                for (int fi = 0; fi < loc.furniture.Count; fi++)
                                {
                                    var fur = loc.furniture[fi];
                                    if (fur == null) continue;
                                    SnapAndFreeze(fur);
                                    if (fur.heldObject.Value != null)
                                        SnapAndFreeze(fur.heldObject.Value);
                                }
                            }
                            return true;
                        }, includeInteriors: true, includeGenerated: true);
                    }
                    catch { }

                    try
                    {
                        qsmType.GetMethod("SafelySetTime", any)?.Invoke(qsm, new object[] { timeOfDay });
                    }
                    finally
                    {
                        for (int i = 0; i < machineSnap.Count; i++)
                        {
                            var (o, mins, ready) = machineSnap[i];
                            if (o != null)
                            {
                                o.minutesUntilReady.Value = mins;
                                o.readyForHarvest.Value = ready;
                            }
                        }
                    }
                }

                Game1.addHUDMessage(new HUDMessage("Quick Load: " + tsText, 1));
                qMon?.Log("[QuickSave] Midday state restored safely (machine timers preserved).", LogLevel.Info);
                return true;
            }
            catch (Exception ex)
            {
                _monitor?.Log($"[QuickSave] Safe OnSaveLoaded fallback error: {ex}", LogLevel.Warn);
                return false;
            }
        }

        private static void OnPopulateExtraKeys(HashSet<Keys> keySet)
        {
            try
            {
                Engine?.PopulateExtraKeys(keySet);
                ExternalInput?.PopulateExtraKeys(keySet);
            }
            catch { }
        }

        private static void OnPopulateExtraKeysList(List<Keys> keyList)
        {
            try
            {
                Engine?.PopulateExtraKeysList(keyList);
                ExternalInput?.PopulateExtraKeysList(keyList);
            }
            catch { }
        }

        private static void InstallMobileHarmonyPatches(string phase)
        {
            if (_harmonyPatchesInstalled)
                return;

            try
            {
                Type harmonyType = null;
                Type harmonyMethodType = null;
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        if (harmonyType == null)
                            harmonyType = asm.GetType("HarmonyLib.Harmony", throwOnError: false);
                        if (harmonyMethodType == null)
                            harmonyMethodType = asm.GetType("HarmonyLib.HarmonyMethod", throwOnError: false);
                        if (harmonyType != null && harmonyMethodType != null)
                            break;
                    }
                    catch { }
                }

                if (harmonyType == null || harmonyMethodType == null)
                    return;

                MethodInfo patchMethod = null;
                foreach (MethodInfo mi in harmonyType.GetMethods(BindingFlags.Instance | BindingFlags.Public))
                {
                    if (mi.Name != "Patch") continue;
                    var ps = mi.GetParameters();
                    if (ps.Length >= 3 &&
                        ps[0].ParameterType == typeof(MethodBase) &&
                        ps[1].ParameterType == harmonyMethodType &&
                        ps[2].ParameterType == harmonyMethodType)
                    {
                        patchMethod = mi;
                        break;
                    }
                }
                if (patchMethod == null)
                    return;

                object harmony = Activator.CreateInstance(harmonyType, new object[] { "GardenLauncher.MobileControls.Patches" });
                int paramCount = patchMethod.GetParameters().Length;
                Type codeInstructionType = harmonyType.Assembly.GetType("HarmonyLib.CodeInstruction", throwOnError: false);
                const BindingFlags instAny = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                const BindingFlags statNonPub = BindingFlags.Static | BindingFlags.NonPublic;

                void ApplyPatch(MethodBase original, string prefixName, string postfixName, string finalizerName = null, MethodInfo transpilerMethod = null)
                {
                    if (original == null)
                        return;
                    object hmPref = null;
                    object hmPost = null;
                    object hmTrans = null;
                    object hmFin = null;
                    if (prefixName != null)
                    {
                        MethodInfo pm = typeof(ModEntry).GetMethod(prefixName, statNonPub);
                        if (pm != null) hmPref = Activator.CreateInstance(harmonyMethodType, new object[] { pm });
                    }
                    if (postfixName != null)
                    {
                        MethodInfo pm = typeof(ModEntry).GetMethod(postfixName, statNonPub);
                        if (pm != null) hmPost = Activator.CreateInstance(harmonyMethodType, new object[] { pm });
                    }
                    if (transpilerMethod != null && paramCount >= 4)
                    {
                        hmTrans = Activator.CreateInstance(harmonyMethodType, new object[] { transpilerMethod });
                    }
                    if (finalizerName != null && paramCount >= 5)
                    {
                        MethodInfo pm = typeof(ModEntry).GetMethod(finalizerName, statNonPub);
                        if (pm != null) hmFin = Activator.CreateInstance(harmonyMethodType, new object[] { pm });
                    }
                    if (hmPref == null && hmPost == null && hmTrans == null && hmFin == null)
                        return;
                    object[] invokeArgs = new object[paramCount];
                    invokeArgs[0] = original;
                    invokeArgs[1] = hmPref;
                    invokeArgs[2] = hmPost;
                    if (paramCount >= 4)
                        invokeArgs[3] = hmTrans;
                    if (paramCount >= 5)
                        invokeArgs[4] = hmFin;
                    patchMethod.Invoke(harmony, invokeArgs);
                }

                int applied = 0;
                void TryApply(string label, MethodBase original, string prefixName, string postfixName, string finalizerName = null, MethodInfo transpilerMethod = null)
                {
                    if (original == null)
                        return;
                    try
                    {
                        ApplyPatch(original, prefixName, postfixName, finalizerName, transpilerMethod);
                        applied++;
                    }
                    catch (Exception pex)
                    {
                        _monitor?.Log($"[{phase}] Mobile Harmony patch '{label}' failed: {pex.GetType().Name}: {pex.Message}", LogLevel.Warn);
                    }
                }

                // 1-3. FishingRod cast-charge guards (startCasting + non-inlineable NetEvent doStartCasting + DoFunction re-entry guard)
                MethodInfo mStartCast = typeof(FishingRod).GetMethod("startCasting", instAny);
                TryApply("FishingRod.startCasting", mStartCast, nameof(PrefixFishingRodStartCasting), null);

                MethodInfo mDoStartCast = typeof(FishingRod).GetMethod("doStartCasting", instAny);
                TryApply("FishingRod.doStartCasting", mDoStartCast, nameof(PrefixFishingRodDoStartCasting), null);

                MethodInfo mDoFunc = typeof(FishingRod).GetMethod(
                    "DoFunction",
                    instAny,
                    null,
                    new[] { typeof(GameLocation), typeof(int), typeof(int), typeof(int), typeof(Farmer) },
                    null);
                TryApply("FishingRod.DoFunction", mDoFunc, nameof(PrefixFishingRodDoFunction), null);

                // 4. BobberBar Mobile-feel physics (damping + crisp reversal braking + gentle edge bounce; tick-deduped)
                MethodInfo mBobberUpd = typeof(BobberBar).GetMethod("update", instAny, null, new[] { typeof(GameTime) }, null);
                TryApply("BobberBar.update", mBobberUpd, null, nameof(PostfixBobberBarUpdate));

                // 5. Tap-to-Move right-click synthesis for ShippingBin.doAction, FishPond.doAction, Furniture & modded buildings
                MethodInfo mRightClick = typeof(Game1).GetMethod(
                    "didPlayerJustRightClick",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                    null,
                    new[] { typeof(bool) },
                    null);
                TryApply("Game1.didPlayerJustRightClick", mRightClick, null, nameof(PostfixDidPlayerJustRightClick));

                // 6-8. Bug #7 + v3.0.11: Targeted Harmony HUDMessage relocation & non-destructive Mine/Volcano floor transpiler
                // (NEVER mutates Game1.game1.takingMapScreenshot — keeps Skull Cavern Elevator, Range Highlight, UIIS2 & SVE intact!)
                bool realHarmony = IsRealHarmonyEngineActive();
                if (realHarmony)
                {
                    MethodInfo mHudMsgDraw = typeof(HUDMessage).GetMethod(
                        "draw",
                        instAny,
                        null,
                        new[] { typeof(SpriteBatch), typeof(int), typeof(int).MakeByRefType() },
                        null);
                    TryApply("HUDMessage.draw", mHudMsgDraw, nameof(PrefixHudMessageDraw), null);

                    MethodInfo mineFloorTranspiler = null;
                    if (codeInstructionType != null)
                    {
                        try
                        {
                            mineFloorTranspiler = typeof(ModEntry)
                                .GetMethod(nameof(TranspilerMineFloorDraw), statNonPub)
                                ?.MakeGenericMethod(codeInstructionType);
                        }
                        catch { mineFloorTranspiler = null; }
                    }
                    if (mineFloorTranspiler != null)
                    {
                        MethodInfo mMineDraw = typeof(MineShaft).GetMethod(
                            "drawAboveAlwaysFrontLayer",
                            instAny,
                            null,
                            new[] { typeof(SpriteBatch) },
                            null);
                        TryApply("MineShaft.drawAboveAlwaysFrontLayer", mMineDraw, null, null, null, mineFloorTranspiler);

                        MethodInfo mVolcDraw = typeof(VolcanoDungeon).GetMethod(
                            "drawAboveAlwaysFrontLayer",
                            instAny,
                            null,
                            new[] { typeof(SpriteBatch) },
                            null);
                        TryApply("VolcanoDungeon.drawAboveAlwaysFrontLayer", mVolcDraw, null, null, null, mineFloorTranspiler);
                    }

                    // Preserve touch-synthesized MouseState.ScrollWheelValue through SDViOSTouchControls.TouchVirtualPad
                    // so Game1 & SMAPI MouseWheelScrolled scroll all 3rd-party mod UIs & dropdowns natively!
                    foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        try
                        {
                            Type tvpType = asm.GetType("SDViOSTouchControls.TouchVirtualPad", throwOnError: false);
                            MethodInfo mSimMs = tvpType?.GetProperty("CurrentSimulatedMouseState", instAny)?.GetGetMethod(true);
                            if (mSimMs != null)
                            {
                                TryApply("TouchVirtualPad.get_CurrentSimulatedMouseState", mSimMs, null, nameof(PostfixCurrentSimulatedMouseState));
                                break;
                            }
                        }
                        catch { }
                    }

                    // 9-11. Bug #8: Hide vanilla Toolbar in-place without removing it from Game1.onScreenMenus
                    // (Preserves Toolbar Icons, UI Info Suite 2, Bigger Backpack, Experience Bars!)
                    int tbBefore = applied;
                    MethodInfo mTbDraw = typeof(Toolbar).GetMethod("draw", instAny, null, new[] { typeof(SpriteBatch) }, null);
                    TryApply("Toolbar.draw", mTbDraw, nameof(PrefixToolbarHide), null);

                    MethodInfo mTbClick = typeof(Toolbar).GetMethod("receiveLeftClick", instAny, null, new[] { typeof(int), typeof(int), typeof(bool) }, null);
                    TryApply("Toolbar.receiveLeftClick", mTbClick, nameof(PrefixToolbarHide), null);

                    MethodInfo mTbHover = typeof(Toolbar).GetMethod("performHoverAction", instAny, null, new[] { typeof(int), typeof(int) }, null);
                    TryApply("Toolbar.performHoverAction", mTbHover, nameof(PrefixToolbarHide), null);
                    if (applied - tbBefore == 3)
                        VerticalToolbar.HarmonyToolbarHookActive = true;

                    // 12. Bug #38: Keep DayTimeMoneyBox visual position & button hitboxes synced inside updatePosition()
                    MethodInfo mDtUpd = typeof(DayTimeMoneyBox).GetMethod("updatePosition", instAny, null, Type.EmptyTypes, null);
                    TryApply("DayTimeMoneyBox.updatePosition", mDtUpd, null, nameof(PostfixDayTimeMoneyBoxUpdatePosition));
                }

                _harmonyPatchesInstalled = true;
                _monitor?.Log($"[{phase}] Installed {applied} Mobile Harmony patches (realHarmony={realHarmony}, toolbarHook={VerticalToolbar.HarmonyToolbarHookActive}).", LogLevel.Info);
            }
            catch (Exception ex)
            {
                _monitor?.Log($"[{phase}] Mobile Harmony patches skipped: {ex.Message}", LogLevel.Warn);
            }
        }

        private static void InstallExternalInputHarmonyPatches(string phase)
        {
            try
            {
                Type harmonyType = null;
                Type harmonyMethodType = null;
                foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                {
                    try
                    {
                        if (harmonyType == null)
                            harmonyType = asm.GetType("HarmonyLib.Harmony", throwOnError: false);
                        if (harmonyMethodType == null)
                            harmonyMethodType = asm.GetType("HarmonyLib.HarmonyMethod", throwOnError: false);
                        if (harmonyType != null && harmonyMethodType != null)
                            break;
                    }
                    catch { }
                }
                if (harmonyType == null || harmonyMethodType == null)
                    return;

                MethodInfo patchMethod = null;
                foreach (MethodInfo mi in harmonyType.GetMethods(BindingFlags.Instance | BindingFlags.Public))
                {
                    if (mi.Name != "Patch") continue;
                    var ps = mi.GetParameters();
                    if (ps.Length >= 3 &&
                        ps[0].ParameterType == typeof(MethodBase) &&
                        ps[1].ParameterType == harmonyMethodType &&
                        ps[2].ParameterType == harmonyMethodType)
                    {
                        patchMethod = mi;
                        break;
                    }
                }
                if (patchMethod == null)
                    return;

                object harmony = Activator.CreateInstance(harmonyType, new object[] { "GardenLauncher.ExternalInput.Patches" });
                int paramCount = patchMethod.GetParameters().Length;
                FieldInfo fPrio = harmonyMethodType.GetField("priority", BindingFlags.Instance | BindingFlags.Public);
                const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                const BindingFlags statNonPub = BindingFlags.Static | BindingFlags.NonPublic;

                int ApplyExtPatch(MethodBase original, string prefixName, int prefixPrio, string postfixName, int postfixPrio)
                {
                    if (original == null) return 0;
                    try
                    {
                        object hmPref = null;
                        object hmPost = null;
                        if (prefixName != null)
                        {
                            MethodInfo pm = typeof(ModEntry).GetMethod(prefixName, statNonPub);
                            if (pm != null)
                            {
                                hmPref = Activator.CreateInstance(harmonyMethodType, new object[] { pm });
                                fPrio?.SetValue(hmPref, prefixPrio);
                            }
                        }
                        if (postfixName != null)
                        {
                            MethodInfo pm = typeof(ModEntry).GetMethod(postfixName, statNonPub);
                            if (pm != null)
                            {
                                hmPost = Activator.CreateInstance(harmonyMethodType, new object[] { pm });
                                fPrio?.SetValue(hmPost, postfixPrio);
                            }
                        }
                        if (hmPref == null && hmPost == null) return 0;
                        object[] invokeArgs = new object[paramCount];
                        invokeArgs[0] = original;
                        invokeArgs[1] = hmPref;
                        invokeArgs[2] = hmPost;
                        patchMethod.Invoke(harmony, invokeArgs);
                        return 1;
                    }
                    catch (Exception ex)
                    {
                        _monitor?.Log($"[{phase}] ExternalInput patch failed on {original?.DeclaringType?.Name}.{original?.Name}: {ex.Message}", LogLevel.Warn);
                        return 0;
                    }
                }

                int patchedNow = 0;

                if (!_extHarmonyPatchesInstalled)
                {
                    // 1. Hardware/Base InputState GamePad (RAW unsuppressed so SInputState.TrueUpdate tracks physical holds accurately!)
                    patchedNow += ApplyExtPatch(typeof(GamePad).GetMethod("GetState", any, null, new[] { typeof(PlayerIndex) }, null), nameof(PrefixExtGamePadStateRaw), 800, null, 400);
                    patchedNow += ApplyExtPatch(typeof(InputState).GetMethod("GetGamePadState", any, null, Type.EmptyTypes, null), nameof(PrefixExtGamePadStateRaw), 800, null, 400);
                    patchedNow += ApplyExtPatch(typeof(GamePad).GetMethod("SetVibration", any, null, new[] { typeof(int), typeof(float), typeof(float), typeof(float), typeof(float) }, null), nameof(PrefixExtSetVibration), 800, null, 400);

                    // 2. Hardware/Base InputState Mouse (RAW unsuppressed for SInputState.TrueUpdate!)
                    patchedNow += ApplyExtPatch(typeof(Mouse).GetMethod("GetState", any, null, Type.EmptyTypes, null), nameof(PrefixExtMouseStateRaw), 800, null, 400);
                    patchedNow += ApplyExtPatch(typeof(Mouse).GetMethod("GetState", any, null, new[] { typeof(GameWindow) }, null), nameof(PrefixExtMouseStateRaw), 800, null, 400);
                    patchedNow += ApplyExtPatch(typeof(Mouse).GetMethod("PlatformGetState", any, null, new[] { typeof(GameWindow) }, null), nameof(PrefixExtMouseStateRaw), 800, null, 400);
                    patchedNow += ApplyExtPatch(typeof(InputState).GetMethod("GetMouseState", any, null, Type.EmptyTypes, null), nameof(PrefixExtMouseStateRaw), 800, null, 400);
                    patchedNow += ApplyExtPatch(typeof(Game1).GetMethod("setMousePositionRaw", any, null, new[] { typeof(int), typeof(int) }, null), nameof(PrefixExtSetMousePositionRaw), 800, null, 400);

                    // 3. Keyboard: Hardware/Base InputState RAW, Game1.GetKeyboardState SMAPI-suppressed!
                    patchedNow += ApplyExtPatch(typeof(Keyboard).GetMethod("GetState", any, null, Type.EmptyTypes, null), null, 400, nameof(PostfixExtKeyboardStateRaw), 200);
                    patchedNow += ApplyExtPatch(typeof(InputState).GetMethod("GetKeyboardState", any, null, Type.EmptyTypes, null), null, 400, nameof(PostfixExtKeyboardStateRaw), 200);
                    patchedNow += ApplyExtPatch(typeof(Game1).GetMethod("GetKeyboardState", any, null, Type.EmptyTypes, null), null, 400, nameof(PostfixExtKeyboardState), 200);

                    // 4. SMAPI SInputState (applies SMAPI IInputHelper.Suppress(SButton) so mod hotkeys never fire twice!)
                    Type sInputType = null;
                    foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        try
                        {
                            sInputType = asm.GetType("StardewModdingAPI.Framework.Input.SInputState", throwOnError: false);
                            if (sInputType != null) break;
                        }
                        catch { }
                    }
                    if (sInputType != null)
                    {
                        patchedNow += ApplyExtPatch(sInputType.GetMethod("GetGamePadState", any, null, Type.EmptyTypes, null), nameof(PrefixExtGamePadState), 800, null, 400);
                        patchedNow += ApplyExtPatch(sInputType.GetProperty("ControllerState", any)?.GetGetMethod(true), nameof(PrefixExtGamePadState), 800, null, 400);
                        patchedNow += ApplyExtPatch(sInputType.GetMethod("GetMouseState", any, null, Type.EmptyTypes, null), nameof(PrefixExtMouseState), 800, null, 400);
                        patchedNow += ApplyExtPatch(sInputType.GetProperty("MouseState", any)?.GetGetMethod(true), nameof(PrefixExtMouseState), 800, null, 400);
                        patchedNow += ApplyExtPatch(sInputType.GetMethod("GetKeyboardState", any, null, Type.EmptyTypes, null), null, 400, nameof(PostfixExtKeyboardState), 200);
                        patchedNow += ApplyExtPatch(sInputType.GetProperty("KeyboardState", any)?.GetGetMethod(true), null, 400, nameof(PostfixExtKeyboardState), 200);
                    }

                    _extHarmonyPatchesInstalled = true;
                }

                // 5. Patch SDViOSTouchControls.TouchDelegatingModHooks.OnGame1_UpdateControlInput ONLY if Zero-Harmony GardenDelegatingModHooks is not yet spliced in!
                if (!_gardenHooksInstalled)
                {
                    foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        Type thType = null;
                        try { thType = asm.GetType("SDViOSTouchControls.TouchDelegatingModHooks", throwOnError: false); }
                        catch { continue; }
                        if (thType == null || PatchedTouchHookTypes.Contains(thType)) continue;

                        MethodInfo mUpdCtrl = thType.GetMethod("OnGame1_UpdateControlInput", any);
                        if (mUpdCtrl != null)
                        {
                            if (_delegatingParentProp == null && thType.BaseType != null)
                            {
                                _delegatingParentProp = thType.BaseType.GetProperty("Parent", any);
                                _modHooksUpdateControlInput = _delegatingParentProp?.PropertyType.GetMethod("OnGame1_UpdateControlInput", any);
                            }
                            if (ApplyExtPatch(mUpdCtrl, nameof(PrefixExtUpdateControlInput), 800, null, 400) > 0)
                            {
                                PatchedTouchHookTypes.Add(thType);
                                patchedNow++;
                            }
                        }
                    }
                }

                if (patchedNow > 0)
                {
                    _monitor?.Log($"[{phase}] Installed {patchedNow} External Peripheral Harmony patches (Full Gamepad + GCKeyboard + GCMouse, TouchHooks={PatchedTouchHookTypes.Count}).", LogLevel.Info);
                }
            }
            catch (Exception ex)
            {
                _monitor?.Log($"[{phase}] External Peripheral Harmony patches error: {ex.Message}", LogLevel.Warn);
            }
        }

        private static bool PrefixExtGamePadStateRaw(ref GamePadState __result)
        {
            var ext = ExternalInput;
            if (ext != null)
            {
                GamePadState raw = ext.PollAndGetRawStateForSmapi(0);
                if (ext.IsPhysicalGamepadActive)
                {
                    __result = raw;
                    return false;
                }
            }
            return true;
        }

        private static bool PrefixExtGamePadState(ref GamePadState __result)
        {
            var ext = ExternalInput;
            if (ext != null && ext.IsPhysicalGamepadActive)
            {
                __result = ext.GetEffectiveGamePadStateForGame(applySmapiSuppress: true);
                return false;
            }
            return true;
        }

        private static bool PrefixExtSetVibration(int index, float leftMotor, float rightMotor, ref bool __result)
        {
            var ext = ExternalInput;
            if (ext != null && ext.IsPhysicalGamepadActive && index == 0)
            {
                ext.SetRumbleDirect(leftMotor, rightMotor);
                __result = true;
                return false;
            }
            return true;
        }

        private static bool PrefixExtMouseStateRaw(ref MouseState __result)
        {
            var ext = ExternalInput;
            if (ext != null && ext.ShouldPushMouseStateNow)
            {
                __result = ext.GetEffectiveMouseStateForGame(applySmapiSuppress: false);
                return false;
            }
            return true;
        }

        private static bool PrefixExtMouseState(ref MouseState __result)
        {
            var ext = ExternalInput;
            if (ext != null && ext.ShouldPushMouseStateNow)
            {
                __result = ext.GetEffectiveMouseStateForGame(applySmapiSuppress: true);
                return false;
            }
            return true;
        }

        private static bool PrefixExtSetMousePositionRaw(int x, int y)
        {
            var ext = ExternalInput;
            if (ext != null && ext.ShouldOverrideMouse)
            {
                ext.OnGameSetMousePositionRaw(x, y);
                if (!ext.ShouldPushMouseStateNow)
                {
                    // Allow Stardew native Game1.setMousePositionRaw to run unimpeded for SnappyMenus!
                    return true;
                }
                try
                {
                    Game1.input?.SetMousePosition(x, y);
                    Game1.InvalidateOldMouseMovement();
                    if (ext.IsPhysicalGamepadActive)
                        Game1.lastCursorMotionWasMouse = false;
                }
                catch { }
                return false;
            }
            return true;
        }

        private static void PostfixExtKeyboardStateRaw(ref KeyboardState __result)
        {
            var ext = ExternalInput;
            if (ext != null && ext.HasPhysicalKeysPressed)
            {
                __result = ext.MergeKeyboardState(__result, applySmapiSuppress: false);
            }
        }

        private static void PostfixExtKeyboardState(ref KeyboardState __result)
        {
            var ext = ExternalInput;
            if (ext != null && ext.HasPhysicalKeysPressed)
            {
                __result = ext.MergeKeyboardState(__result, applySmapiSuppress: true);
            }
        }

        private static bool PrefixExtUpdateControlInput(object __instance, ref KeyboardState keyboardState, ref MouseState mouseState, ref GamePadState gamePadState, Action action)
        {
            var ext = ExternalInput;
            if (ext == null || !ext.IsExternalDeviceActive)
                return true;

            if (_lastExtControlInputTick != Game1.ticks)
            {
                _lastExtControlInputTick = Game1.ticks;
                ext.ApplyStardewGamepadMode();
                ext.SyncDirectZeroHarmonyInputStates();
            }

            if (ext.ShouldPushMouseStateNow)
                mouseState = ext.GetEffectiveMouseStateForGame(applySmapiSuppress: true);

            if (ext.IsPhysicalGamepadActive)
            {
                ext.EnsureValidLocalMultiplayerWindow();
                // Never allow stale touch-simulated WASD keys from TouchVirtualPad to leak
                // into Game1.UpdateControlInput while a physical controller is driving movement!
                keyboardState = ext.BuildPhysicalKeyboardState(applySmapiSuppress: true);
                gamePadState = ext.GetEffectiveGamePadStateForGame(applySmapiSuppress: true);
                if (!ext.SuppressGamepadAButtonThisFrame)
                    Game1.lastCursorMotionWasMouse = false;
                // Keep cursor visible in menus AND throughout the 4-second fade window after releasing R-stick
                // so players can comfortably hover and read UI Info Suite 2 tooltips!
                if (Game1.activeClickableMenu != null || Game1.timerUntilMouseFade > 0 || ext.IsRightStickSteeringGameplayCursor || ext.IsRightStickMenuCursorActive)
                    Game1.wasMouseVisibleThisFrame = true;
                else
                    Game1.wasMouseVisibleThisFrame = false;
            }
            else if (ext.IsExternalMouseActive)
            {
                if (ext.HasPhysicalKeysPressed)
                    keyboardState = ext.MergeKeyboardState(keyboardState, applySmapiSuppress: true);
                gamePadState = default;
                Game1.lastCursorMotionWasMouse = true;
                Game1.wasMouseVisibleThisFrame = true;
            }
            else
            {
                if (ext.HasPhysicalKeysPressed)
                    keyboardState = ext.MergeKeyboardState(keyboardState, applySmapiSuppress: true);
                gamePadState = default;
            }

            try
            {
                object parent = (_delegatingParentProp != null && __instance != null) ? _delegatingParentProp.GetValue(__instance) : null;
                if (parent != null && _modHooksUpdateControlInput != null)
                {
                    object[] args = new object[] { keyboardState, mouseState, gamePadState, action };
                    _modHooksUpdateControlInput.Invoke(parent, args);
                    keyboardState = (KeyboardState)args[0];
                    mouseState = (MouseState)args[1];
                    gamePadState = (GamePadState)args[2];
                    return false;
                }
            }
            catch { }

            action?.Invoke();
            return false;
        }

        private static void EnsureGardenModHooksInstalled(string phase)
        {
            if (_gardenHooksInstalled)
                return;
            try
            {
                const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                if (_game1HooksField == null)
                    _game1HooksField = typeof(Game1).GetField("hooks", any);
                if (_game1HooksField == null)
                    return;

                ModHooks topHooks = _game1HooksField.GetValue(null) as ModHooks;
                if (topHooks == null)
                    return;

                // Walk DelegatingModHooks chain: ONLY splice inside TouchDelegatingModHooks.Parent once
                // SDViOSTouchControls has wrapped Game1.hooks (prevents EnsureModHooksWrapped from re-wrapping!).
                FieldInfo parentBackingField = typeof(DelegatingModHooks).GetField("<Parent>k__BackingField", any);
                if (parentBackingField == null)
                    return;

                ModHooks cur = topHooks;
                DelegatingModHooks touchWrapper = null;
                int guard = 0;
                while (cur is DelegatingModHooks dmh && guard++ < 16)
                {
                    if (cur is GardenDelegatingModHooks)
                    {
                        _gardenHooksInstalled = true;
                        return;
                    }
                    if (string.Equals(cur.GetType().FullName, "SDViOSTouchControls.TouchDelegatingModHooks", StringComparison.Ordinal))
                        touchWrapper = dmh;
                    cur = dmh.Parent;
                }

                if (touchWrapper != null && touchWrapper.Parent != null)
                {
                    var gardenHooks = new GardenDelegatingModHooks(touchWrapper.Parent);
                    parentBackingField.SetValue(touchWrapper, gardenHooks);
                    _gardenHooksInstalled = true;
                    _monitor?.Log($"[{phase}] Installed Zero-Harmony GardenDelegatingModHooks inside TouchDelegatingModHooks.Parent (ExternalInput + Mailbox Guard active on 0% JIT!).", LogLevel.Info);
                }
            }
            catch (Exception ex)
            {
                _monitor?.Log($"[{phase}] GardenDelegatingModHooks install skipped: {ex.Message}", LogLevel.Trace);
            }
        }

        internal static void ApplyExternalControlInputStates(ExternalInputBridge ext, ref KeyboardState keyboardState, ref MouseState mouseState, ref GamePadState gamePadState)
        {
            if (_lastExtControlInputTick != Game1.ticks)
            {
                _lastExtControlInputTick = Game1.ticks;
                ext.ApplyStardewGamepadMode();
                ext.SyncDirectZeroHarmonyInputStates();
            }

            if (ext.ShouldPushMouseStateNow)
                mouseState = ext.GetEffectiveMouseStateForGame(applySmapiSuppress: true);

            if (ext.IsPhysicalGamepadActive)
            {
                ext.EnsureValidLocalMultiplayerWindow();
                keyboardState = ext.BuildPhysicalKeyboardState(applySmapiSuppress: true);
                gamePadState = ext.GetEffectiveGamePadStateForGame(applySmapiSuppress: true);
                if (!ext.SuppressGamepadAButtonThisFrame)
                    Game1.lastCursorMotionWasMouse = false;
                if (Game1.activeClickableMenu != null || Game1.timerUntilMouseFade > 0 || ext.IsRightStickSteeringGameplayCursor || ext.IsRightStickMenuCursorActive)
                    Game1.wasMouseVisibleThisFrame = true;
                else
                    Game1.wasMouseVisibleThisFrame = false;
            }
            else if (ext.IsExternalMouseActive)
            {
                if (ext.HasPhysicalKeysPressed)
                    keyboardState = ext.MergeKeyboardState(keyboardState, applySmapiSuppress: true);
                gamePadState = default;
                Game1.lastCursorMotionWasMouse = true;
                Game1.wasMouseVisibleThisFrame = true;
            }
            else
            {
                if (ext.HasPhysicalKeysPressed)
                    keyboardState = ext.MergeKeyboardState(keyboardState, applySmapiSuppress: true);
                gamePadState = default;
            }
        }

        private static bool TryShowMailFrameworkModLetter(string topMailId)
        {
            // Bug #5: When real Harmony Engine is active, MailFrameworkMod's own Harmony patch on GameLocation.mailbox handles letters cleanly!
            if (IsRealHarmonyEngineActive() || string.IsNullOrEmpty(topMailId))
                return false;
            try
            {
                if (!_mfmResolved)
                {
                    _mfmResolved = true;
                    const BindingFlags statAny = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                    foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (!string.Equals(asm.GetName().Name, "MailFrameworkMod", StringComparison.OrdinalIgnoreCase))
                            continue;
                        Type ctrl = asm.GetType("MailFrameworkMod.MailController", throwOnError: false);
                        if (ctrl != null)
                        {
                            _mfmShowLetterMethod = ctrl.GetMethod("ShowLetter", statAny, null, Type.EmptyTypes, null)
                                                ?? ctrl.GetMethod("mailbox", statAny, null, Type.EmptyTypes, null);
                        }
                        break;
                    }
                }
                if (_mfmShowLetterMethod == null)
                    return false;

                // Only invoke MailFrameworkMod when vanilla Data/mail does NOT contain topMailId
                var mailDict = DataLoader.Mail(Game1.content);
                if (mailDict != null && mailDict.TryGetValue(topMailId, out string vText) && !string.IsNullOrEmpty(vText))
                    return false;
                if (topMailId.StartsWith("passedOut", StringComparison.Ordinal))
                    return false;

                object ret = _mfmShowLetterMethod.Invoke(null, null);
                if ((ret is bool b && b) || Game1.activeClickableMenu is LetterViewerMenu)
                {
                    _monitor?.Log($"[MailGuard] Opened MailFrameworkMod letter '{topMailId}' via Safe-Mode bridge.", LogLevel.Info);
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static bool IsPlayerMailboxTile(GameLocation loc, int tx, int ty)
        {
            if (loc == null) return false;
            try
            {
                if (loc is Farm farm)
                {
                    Point mainMb = farm.GetMainMailboxPosition();
                    if (mainMb.X == tx && (mainMb.Y == ty || mainMb.Y - 1 == ty))
                        return true;
                }
                if (loc.buildings != null)
                {
                    for (int i = 0; i < loc.buildings.Count; i++)
                    {
                        var b = loc.buildings[i];
                        if (b == null) continue;
                        Point bMb = b.getMailboxPosition();
                        if (bMb.X == tx && (bMb.Y == ty || bMb.Y - 1 == ty))
                            return true;
                    }
                }
                string prop = loc.doesTileHaveProperty(tx, ty, "Action", "Buildings");
                if (!string.IsNullOrEmpty(prop) && prop.StartsWith("Mailbox", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            catch { }
            return false;
        }

        private static GamePadState WithGamePadButtonX(GamePadState gs)
        {
            Buttons mask = Buttons.X;
            if (gs.Buttons.A == ButtonState.Pressed) mask |= Buttons.A;
            if (gs.Buttons.B == ButtonState.Pressed) mask |= Buttons.B;
            if (gs.Buttons.Y == ButtonState.Pressed) mask |= Buttons.Y;
            if (gs.Buttons.LeftShoulder == ButtonState.Pressed) mask |= Buttons.LeftShoulder;
            if (gs.Buttons.RightShoulder == ButtonState.Pressed) mask |= Buttons.RightShoulder;
            if (gs.Buttons.Start == ButtonState.Pressed) mask |= Buttons.Start;
            if (gs.Buttons.Back == ButtonState.Pressed) mask |= Buttons.Back;
            if (gs.Buttons.BigButton == ButtonState.Pressed) mask |= Buttons.BigButton;
            if (gs.Buttons.LeftStick == ButtonState.Pressed) mask |= Buttons.LeftStick;
            if (gs.Buttons.RightStick == ButtonState.Pressed) mask |= Buttons.RightStick;
            if (gs.DPad.Up == ButtonState.Pressed) mask |= Buttons.DPadUp;
            if (gs.DPad.Down == ButtonState.Pressed) mask |= Buttons.DPadDown;
            if (gs.DPad.Left == ButtonState.Pressed) mask |= Buttons.DPadLeft;
            if (gs.DPad.Right == ButtonState.Pressed) mask |= Buttons.DPadRight;
            if (gs.Triggers.Left > 0.35f) mask |= Buttons.LeftTrigger;
            if (gs.Triggers.Right > 0.35f) mask |= Buttons.RightTrigger;
            Vector2 ls = gs.ThumbSticks.Left;
            if (ls.Y > 0.5f) mask |= Buttons.LeftThumbstickUp;
            else if (ls.Y < -0.5f) mask |= Buttons.LeftThumbstickDown;
            if (ls.X < -0.5f) mask |= Buttons.LeftThumbstickLeft;
            else if (ls.X > 0.5f) mask |= Buttons.LeftThumbstickRight;
            Vector2 rs = gs.ThumbSticks.Right;
            if (rs.Y > 0.5f) mask |= Buttons.RightThumbstickUp;
            else if (rs.Y < -0.5f) mask |= Buttons.RightThumbstickDown;
            if (rs.X < -0.5f) mask |= Buttons.RightThumbstickLeft;
            else if (rs.X > 0.5f) mask |= Buttons.RightThumbstickRight;
            return new GamePadState(gs.ThumbSticks, gs.Triggers, new GamePadButtons(mask), gs.DPad);
        }

        private sealed class GardenDelegatingModHooks : DelegatingModHooks
        {
            public GardenDelegatingModHooks(ModHooks parent) : base(parent) { }

            public override void OnGame1_UpdateControlInput(ref KeyboardState keyboardState, ref MouseState mouseState, ref GamePadState gamePadState, Action action)
            {
                var ext = ExternalInput;
                if (ext != null && ext.IsExternalDeviceActive)
                {
                    ApplyExternalControlInputStates(ext, ref keyboardState, ref mouseState, ref gamePadState);
                }
                else
                {
                    int sw = PadBridge.TouchScrollWheelValue;
                    if (sw != 0 && mouseState.ScrollWheelValue == 0)
                    {
                        mouseState = new MouseState(
                            mouseState.X, mouseState.Y, sw,
                            mouseState.LeftButton, mouseState.MiddleButton, mouseState.RightButton,
                            mouseState.XButton1, mouseState.XButton2);
                    }
                }
                FishingRod activeTimingRod = Context.IsWorldReady ? (Game1.player?.CurrentTool as FishingRod) : null;
                bool holdFishingCast = activeTimingRod != null &&
                                       activeTimingRod.isTimingCast &&
                                       ShouldBlockPrematureFishingRelease(activeTimingRod, logRelease: true);
                bool usedGpForCast = false;
                if (holdFishingCast)
                {
                    try
                    {
                        _rodUsedGamePadToCastField ??= typeof(FishingRod).GetField("usedGamePadToCast", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (_rodUsedGamePadToCastField != null && _rodUsedGamePadToCastField.GetValue(activeTimingRod) is bool ugp)
                            usedGpForCast = ugp;
                    }
                    catch { }
                }
                if (holdFishingCast)
                {
                    if (mouseState.LeftButton != ButtonState.Pressed)
                    {
                        mouseState = new MouseState(
                            mouseState.X,
                            mouseState.Y,
                            mouseState.ScrollWheelValue,
                            ButtonState.Pressed,
                            mouseState.MiddleButton,
                            mouseState.RightButton,
                            mouseState.XButton1,
                            mouseState.XButton2);
                    }
                    if (usedGpForCast && gamePadState.Buttons.X != ButtonState.Pressed)
                    {
                        gamePadState = WithGamePadButtonX(gamePadState);
                    }
                }
                if (!holdFishingCast || action == null)
                {
                    base.OnGame1_UpdateControlInput(ref keyboardState, ref mouseState, ref gamePadState, action);
                    return;
                }
                base.OnGame1_UpdateControlInput(ref keyboardState, ref mouseState, ref gamePadState, () =>
                {
                    action();
                    try
                    {
                        if (Game1.input != null)
                        {
                            if (!_sInputFieldsResolved)
                            {
                                _sInputFieldsResolved = true;
                                const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                                _inputCurrentMouseStateField ??= typeof(InputState).GetField("_currentMouseState", bf);
                                _inputCurrentGamepadStateField ??= typeof(InputState).GetField("_currentGamepadState", bf);
                                Type sit = Game1.input.GetType();
                                _sInputMouseStateField = sit.GetField("<MouseState>k__BackingField", bf);
                                _sInputControllerStateField = sit.GetField("<ControllerState>k__BackingField", bf);
                            }
                            MouseState committed = Game1.input.GetMouseState();
                            if (committed.LeftButton != ButtonState.Pressed)
                            {
                                var heldMs = new MouseState(
                                    committed.X,
                                    committed.Y,
                                    committed.ScrollWheelValue,
                                    ButtonState.Pressed,
                                    committed.MiddleButton,
                                    committed.RightButton,
                                    committed.XButton1,
                                    committed.XButton2);
                                _inputCurrentMouseStateField?.SetValue(Game1.input, heldMs);
                                _sInputMouseStateField?.SetValue(Game1.input, heldMs);
                            }
                            if (usedGpForCast)
                            {
                                GamePadState committedGp = Game1.input.GetGamePadState();
                                if (committedGp.Buttons.X != ButtonState.Pressed)
                                {
                                    var heldGp = WithGamePadButtonX(committedGp);
                                    _inputCurrentGamepadStateField?.SetValue(Game1.input, heldGp);
                                    _sInputControllerStateField?.SetValue(Game1.input, heldGp);
                                }
                            }
                        }
                    }
                    catch { }
                });
            }

            public override bool OnGameLocation_CheckAction(GameLocation location, xTile.Dimensions.Location tileLocation, xTile.Dimensions.Rectangle viewport, Farmer who, Func<bool> action)
            {
                int mbBefore = Game1.mailbox?.Count ?? 0;
                string topMailBefore = (mbBefore > 0 && Game1.mailbox != null) ? Game1.mailbox[0] : null;
                bool isMbTile = mbBefore > 0 && IsPlayerMailboxTile(location, tileLocation.X, tileLocation.Y);

                // Bug #5: Safe-Mode fallback for MailFrameworkMod ONLY when real Harmony is disabled
                if (isMbTile && !IsRealHarmonyEngineActive() && !string.IsNullOrEmpty(topMailBefore) && TryShowMailFrameworkModLetter(topMailBefore))
                {
                    ResetMailboxWatchdogSnapshot();
                    return true;
                }

                bool result = base.OnGameLocation_CheckAction(location, tileLocation, viewport, who, action);

                int mbAfter = Game1.mailbox?.Count ?? 0;
                if (mbBefore > 0 && mbAfter < mbBefore)
                {
                    bool hasViewer = Game1.activeClickableMenu is LetterViewerMenu;
                    _monitor?.Log($"[MailDiag:Open] Popped '{topMailBefore}' -> viewer={hasViewer}, remaining={mbAfter}", LogLevel.Info);
                    // Bug #5: Do NOT auto-drain Game1.mailbox in a loop (silent flag/DialogueBox mod letters would swallow up to 8 unread letters!)
                    ResetMailboxWatchdogSnapshot();
                }

                return result;
            }
        }

        private static bool ShouldBlockPrematureFishingRelease(FishingRod rod, bool logRelease)
        {
            if (rod == null || !rod.isTimingCast)
            {
                _fishingHoldRod = null;
                _fishingHoldStartMs = 0;
                return false;
            }

            if (rod.lastUser == null || !rod.lastUser.IsLocalPlayer || Engine == null)
                return false;

            if (!Engine.IsFishingCastButtonHeld())
            {
                if (logRelease && _fishingTraceCount < 10)
                {
                    _fishingTraceCount++;
                    long heldMs = (_fishingHoldStartMs > 0 && ReferenceEquals(_fishingHoldRod, rod))
                        ? (Environment.TickCount64 - _fishingHoldStartMs)
                        : 0;
                    _monitor?.Log($"[FishingTrace] Cast released: power={rod.castingPower:F2}, heldMs={heldMs}", LogLevel.Info);
                }
                _fishingHoldRod = null;
                _fishingHoldStartMs = 0;
                return false;
            }

            long nowMs = Environment.TickCount64;
            if (!ReferenceEquals(_fishingHoldRod, rod) || _fishingHoldStartMs <= 0)
            {
                _fishingHoldRod = rod;
                _fishingHoldStartMs = nowMs;
            }
            else if (nowMs - _fishingHoldStartMs > 15000)
            {
                // Safety failsafe if touch state was somehow lost for >15 seconds
                _fishingHoldRod = null;
                _fishingHoldStartMs = 0;
                return false;
            }

            return true;
        }

        private static bool PrefixFishingRodStartCasting(FishingRod __instance)
        {
            return !ShouldBlockPrematureFishingRelease(__instance, logRelease: false);
        }

        private static bool PrefixFishingRodDoStartCasting(FishingRod __instance)
        {
            return !ShouldBlockPrematureFishingRelease(__instance, logRelease: true);
        }

        private static bool PrefixFishingRodDoFunction(FishingRod __instance, Farmer who)
        {
            if (__instance != null && __instance.isTimingCast && who != null && who.IsLocalPlayer)
                return false;
            return true;
        }

        private static void PostfixBobberBarUpdate(BobberBar __instance)
        {
            if (__instance == null || Game1.paused || Engine == null || !Engine.IsMobileModeForBobberPhysics)
                return;
            // Bug #10 + v3.0.11: Yield completely to external peripherals, custom BobberBar subclasses, and ANY external Harmony patch on BobberBar.update!
            if (__instance.GetType().Assembly != typeof(Game1).Assembly ||
                HasExternalHarmonyPatches(BobberBarUpdateMethod) ||
                (ExternalInput != null && ExternalInput.IsExternalDeviceActive))
                return;
            if (__instance.fadeIn || __instance.fadeOut)
                return;
            int curTick = Game1.ticks;
            if (_lastBobberPhysicsTick == curTick)
                return;
            _lastBobberPhysicsTick = curTick;

            // Mobile-feel bobber bar control: eliminate PC's icy inertia & overly bouncy edges
            float spd = __instance.bobberBarSpeed;
            bool reversing = (__instance.buttonPressed && spd > 0.35f) || (!__instance.buttonPressed && spd < -0.35f);
            spd *= reversing ? 0.84f : 0.94f;

            // Soften bottom & top edge rebound (preserve Lead Bobber "(O)692" near-zero bounce)
            bool hasLeadBobber = __instance.bobbers != null && __instance.bobbers.Contains("(O)692");
            float maxPos = 568f - __instance.bobberBarHeight;
            if (!hasLeadBobber && __instance.bobberBarPos >= maxPos - 0.5f && spd < -0.4f)
            {
                spd *= 0.50f;
            }
            else if (__instance.bobberBarPos <= 0.5f && spd > 0.4f)
            {
                spd *= 0.55f;
            }

            __instance.bobberBarSpeed = Math.Clamp(spd, -5.8f, 5.8f);
        }

        public static bool ShouldSkipVanillaMineFloorText(Game1 game)
        {
            if (game != null && game.takingMapScreenshot)
                return true;
            if (Engine == null || !Context.IsWorldReady)
                return false;
            GameLocation loc = Game1.currentLocation;
            bool relocateMine = (loc is MineShaft ms && !ms.isSideBranch()) || (loc is VolcanoDungeon vd && vd.level.Value > 0);
            if (!relocateMine)
                return false;
            _mineFloorPendingHudDraw = true;
            return true;
        }

        private static IEnumerable<T> TranspilerMineFloorDraw<T>(IEnumerable<T> instructions)
        {
            FieldInfo fTakingShot = typeof(Game1).GetField("takingMapScreenshot", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo mHelper = typeof(ModEntry).GetMethod(nameof(ShouldSkipVanillaMineFloorText), BindingFlags.Static | BindingFlags.Public);
            FieldInfo fOpcode = typeof(T).GetField("opcode", BindingFlags.Instance | BindingFlags.Public);
            FieldInfo fOperand = typeof(T).GetField("operand", BindingFlags.Instance | BindingFlags.Public);
            bool patched = false;
            foreach (T ins in instructions)
            {
                if (!patched && ins != null && fTakingShot != null && mHelper != null && fOpcode != null && fOperand != null)
                {
                    if (fOpcode.GetValue(ins) is System.Reflection.Emit.OpCode op &&
                        op == System.Reflection.Emit.OpCodes.Ldfld &&
                        Equals(fOperand.GetValue(ins), fTakingShot))
                    {
                        fOpcode.SetValue(ins, System.Reflection.Emit.OpCodes.Call);
                        fOperand.SetValue(ins, mHelper);
                        patched = true;
                    }
                }
                yield return ins;
            }
        }

        private static void PostfixCurrentSimulatedMouseState(ref MouseState __result)
        {
            int sw = PadBridge.TouchScrollWheelValue;
            if (sw != 0 && __result.ScrollWheelValue == 0)
            {
                __result = new MouseState(
                    __result.X, __result.Y, sw,
                    __result.LeftButton, __result.MiddleButton, __result.RightButton,
                    __result.XButton1, __result.XButton2);
            }
        }

        private static bool PrefixToolbarHide()
        {
            // Bug #8: Hide vanilla Toolbar without removing it from Game1.onScreenMenus
            return !VerticalToolbar.ShouldHideVanillaToolbar;
        }

        private static void PostfixDayTimeMoneyBoxUpdatePosition(DayTimeMoneyBox __instance)
        {
            // Bug #38: Apply Safe Area + right-side VerticalToolbar shift immediately after DayTimeMoneyBox.updatePosition()
            // so both rendered position and all 3 button hitboxes stay 100% aligned!
            try { Engine?.ApplySafeAreaToDayTimeMoneyBox(__instance, force: true); } catch { }
        }

        private static bool PrefixHudMessageDraw(HUDMessage __instance, SpriteBatch b, int i, ref int heightUsed)
        {
            if (__instance == null || b == null || Engine == null || (Game1.game1 != null && Game1.game1.takingMapScreenshot))
                return true;
            // Preserve custom mod HUDMessage subclasses with overridden draw() and guard unloaded fonts/sprites
            if (__instance.GetType() != typeof(HUDMessage) || Game1.dialogueFont == null || Game1.smallFont == null || Game1.mouseCursors == null)
                return true;

            try
            {
                Rectangle tsarea = Game1.graphics.GraphicsDevice.Viewport.GetTitleSafeArea();
                if (!Engine.TryGetHudMessageRelocation(tsarea, out float targetX, out float topStartY, out float maxRightX))
                    return true;

                string msg = __instance.message ?? string.Empty;
                float alpha = __instance.transparency;

                if (__instance.noIcon)
                {
                    Vector2 textSz = Game1.dialogueFont.MeasureString(msg);
                    int boxH = (int)textSz.Y + 64;
                    int boxW = (int)textSz.X + 48;
                    int drawX = (int)Math.Round(targetX);
                    if (drawX + boxW > maxRightX)
                        drawX = Math.Max(tsarea.Left + 16, (int)(maxRightX - boxW));
                    int drawY = (int)Math.Round(topStartY + heightUsed);
                    heightUsed += boxH;

                    if (drawY + boxH <= tsarea.Bottom - 16)
                    {
                        IClickableMenu.drawHoverText(
                            b,
                            msg,
                            Game1.dialogueFont,
                            0, 0, -1, null, -1, null, null, 0, null, -1,
                            drawX,
                            drawY,
                            alpha);
                    }
                    return false;
                }

                const int boxStepH = 104;
                float msgWidth = Game1.smallFont.MeasureString(msg).X;
                float totalW = 104f + msgWidth + 24f;
                float drawXf = targetX;
                if (drawXf + totalW > maxRightX)
                    drawXf = Math.Max(tsarea.Left + 16f, maxRightX - totalW);
                float drawYf = topStartY + heightUsed;
                heightUsed += boxStepH;

                if (drawYf + 96f > tsarea.Bottom - 16f)
                    return false;

                Vector2 pos = new Vector2((float)Math.Floor(drawXf), (float)Math.Floor(drawYf));

                // 1. Native Stardew wooden scroll box (100% skinned by Content Patcher UI mods like Cat Valley UI!)
                bool rareItem = __instance.messageSubject is StardewValley.Object obj && obj.sellToStorePrice() > 500;
                Rectangle leftCapSrc = rareItem
                    ? new Rectangle(163, 399, 26, 24)
                    : new Rectangle(293, 360, 26, 24);
                b.Draw(Game1.mouseCursors, pos, leftCapSrc, Color.White * alpha, 0f, Vector2.Zero, 4f, SpriteEffects.None, 1f);
                b.Draw(Game1.mouseCursors, new Vector2(pos.X + 104f, pos.Y), new Rectangle(319, 360, 1, 24), Color.White * alpha, 0f, Vector2.Zero, new Vector2(msgWidth, 4f), SpriteEffects.None, 1f);
                b.Draw(Game1.mouseCursors, new Vector2(pos.X + 104f + msgWidth, pos.Y), new Rectangle(323, 360, 6, 24), Color.White * alpha, 0f, Vector2.Zero, 4f, SpriteEffects.None, 1f);

                // 2. Item icon or HUD status icon with vanilla pop-in bounce
                Vector2 iconPos = new Vector2(pos.X + 16f, pos.Y + 16f);
                float bounce = Math.Max(0f, (__instance.timeLeft - 3000f) / 900f);
                if (__instance.messageSubject != null)
                {
                    __instance.messageSubject.drawInMenu(b, iconPos, 1f + bounce, alpha, 1f, StackDrawType.Hide);
                }
                else
                {
                    Vector2 iconCenter = iconPos + new Vector2(32f, 32f);
                    switch (__instance.whatType)
                    {
                        case 1: // newQuest_type
                            b.Draw(Game1.mouseCursors, iconCenter, new Rectangle(294, 392, 16, 16), Color.White * alpha, 0f, new Vector2(8f, 8f), 4f + bounce, SpriteEffects.None, 1f);
                            break;
                        case 2: // error_type
                            b.Draw(Game1.mouseCursors, iconCenter, new Rectangle(403, 496, 5, 14), Color.White * alpha, 0f, new Vector2(3f, 7f), 4f + bounce, SpriteEffects.None, 1f);
                            break;
                        case 3: // stamina_type
                            b.Draw(Game1.mouseCursors, iconCenter, new Rectangle(268, 470, 16, 16), Color.White * alpha, 0f, new Vector2(8f, 8f), 4f + bounce, SpriteEffects.None, 1f);
                            break;
                        case 4: // health_type
                            b.Draw(Game1.mouseCursors, iconCenter, new Rectangle(0, 411, 16, 16), Color.White * alpha, 0f, new Vector2(8f, 8f), 4f + bounce, SpriteEffects.None, 1f);
                            break;
                        case 5: // screenshot_type
                            b.Draw(Game1.mouseCursors, iconCenter, new Rectangle(16, 411, 16, 16), Color.White * alpha, 0f, new Vector2(8f, 8f), 4f + bounce, SpriteEffects.None, 1f);
                            break;
                        case 6: // speed_type
                            b.Draw(Game1.mouseCursors2, iconCenter, new Rectangle(96, 32, 16, 16), Color.White * alpha, 0f, new Vector2(8f, 8f), 4f + bounce, SpriteEffects.None, 1f);
                            break;
                    }
                }

                // 3. Stack count digits & item label
                Vector2 digitPos = new Vector2(iconPos.X + 51f, iconPos.Y + 51f);
                if (__instance.number > 1)
                {
                    Utility.drawTinyDigits(__instance.number, b, digitPos, 3f, 1f, Color.White * alpha);
                }

                Vector2 textPos = new Vector2(digitPos.X + 32f, digitPos.Y - 33f);
                Utility.drawTextWithShadow(b, msg, Game1.smallFont, textPos, Game1.textColor * alpha, 1f, 1f, -1, -1, alpha);
                return false;
            }
            catch
            {
                return true;
            }
        }

        private static void PostfixDidPlayerJustRightClick(ref bool __result)
        {
            if (SynthesizingTapAction)
                __result = true;
        }

        private void OnAssetReadyBootProgress(object sender, AssetReadyEventArgs e)
        {
            if (_bootReadySignaled)
            {
                try { Helper.Events.Content.AssetReady -= OnAssetReadyBootProgress; } catch { }
                return;
            }
            PostfixSmapiAssetLoaded(e?.Name);
        }

        private static void PostfixSmapiAssetLoaded(IAssetName assetName)
        {
            if (_bootReadySignaled || assetName == null)
                return;
            int cnt = ++_bootAssetLoadedCount;
            long nowMs = Environment.TickCount64;
            if (nowMs - _bootLastAssetReportMs < 75 && cnt > 1)
                return;
            _bootLastAssetReportMs = nowMs;
            string name = assetName.Name ?? "";
            string stage = ClassifyBootAssetStage(name);
            int pct = Math.Min(87, 63 + (int)(Math.Min(1.0, cnt / 260.0) * 24.0));
            string shortName = name.Length > 34 ? name.Substring(name.Length - 34) : name;
            ReportNativeBoot(pct, stage, GardenLang.L($"Asset #{cnt}: {shortName}", $"Tài nguyên #{cnt}: {shortName}"), 3);
        }

        private static bool OnMobileUpdate(object pad, GameTime gameTime)
        {
            if (Engine == null)
                return false;

            try
            {
                Engine.TrackPadReference(pad);
                if (Engine.IsPureGamepadMode)
                {
                    if (ExternalInput != null)
                    {
                        ExternalInput.SyncPureGamepadConfig(true);
                        ExternalInput.SetManagedSuppressed(false);
                        ExternalInput.PollFrame(allowMenuStep: false);
                    }
                    Engine.PollPureGamepadKeyboardOnly(pad, gameTime);
                    Engine.TryHandleSkipCutsceneTap(pad, TouchPanel.GetState());
                    Engine.ResetVirtualPadForExternal(pad);
                    ExternalInput?.ApplyStardewGamepadMode();
                    return true;
                }

                Engine.PollPendingEditLayoutFlag();
                bool blockExt = Engine.IsUiOverlayBlockingExternalInput(pad);
                if (ExternalInput != null)
                {
                    ExternalInput.SyncPureGamepadConfig(false);
                    ExternalInput.SetManagedSuppressed(blockExt);
                    ExternalInput.PollFrame(allowMenuStep: false);
                }

                if (Engine.ShouldInterceptGameplay(pad))
                {
                    Engine.UpdateGameplay(pad, gameTime);
                    ExternalInput?.ApplyStardewGamepadMode();
                    return true;
                }

                if (Engine.UpdateInMenu(pad, gameTime))
                {
                    ExternalInput?.ApplyStardewGamepadMode();
                    return true;
                }

                // Even when VirtualGamepad UI mode is selected (IsMobileModeActive == false) or
                // during dialogue/cutscenes, if an external controller/keyboard/mouse is active
                // with 0 direct screen touches, NEVER fall through to SDViOSTouchControls.TouchVirtualPad.Update()
                // -> ForwardInputToGame() (which calls Game1.player.Halt() every frame when LeftStick==Zero,
                // resetting the farmer's running animation back to frame 0 every tick!).
                if (ExternalInput != null && ExternalInput.IsExternalDeviceActive && !blockExt &&
                    !Engine.IsLegacyFullScreenModalOpen(pad) && !Engine.IsQuickSaveReloading(pad))
                {
                    TouchCollection fallbackTouches = TouchPanel.GetState();
                    int activeTouchCnt = MobileControlsEngine.CountActiveTouches(fallbackTouches);
                    if (activeTouchCnt == 0)
                    {
                        Engine.ResetVirtualPadForExternal(pad);
                        ExternalInput.ApplyStardewGamepadMode();
                        return true;
                    }
                    if (Engine.TryHandleSkipCutsceneTap(pad, fallbackTouches))
                    {
                        Engine.ResetVirtualPadForExternal(pad);
                        ExternalInput.ApplyStardewGamepadMode();
                        return true;
                    }
                    ExternalInput.NotifyDirectTouch(activeTouchCnt);
                }

                return false;
            }
            catch (Exception ex)
            {
                if (++_errCount <= 5)
                    _monitor?.Log($"MobileControls Update error: {ex}", LogLevel.Warn);
                return false;
            }
        }

        private static bool OnMobileDraw(object pad, SpriteBatch spriteBatch)
        {
            if (Engine == null)
                return false;

            try
            {
                if (Engine.IsPureGamepadMode)
                {
                    Engine.DrawSkipCutsceneButtonOnly(pad, spriteBatch);
                    return true;
                }
                if (Engine.ShouldInterceptGameplay(pad))
                {
                    Engine.DrawGameplayOverlay(spriteBatch);
                    return true;
                }
                if (Engine.ShouldSuppressOriginalDraw(pad))
                {
                    Engine.DrawMenuContextOverlay(pad, spriteBatch);
                    return true;
                }
                if (Engine.ShouldAutoHideLegacyVirtualGamepad(pad))
                {
                    Engine.DrawSkipCutsceneButtonOnly(pad, spriteBatch);
                    return true;
                }
                return false;
            }
            catch (Exception ex)
            {
                if (++_errCount <= 5)
                    _monitor?.Log($"MobileControls Draw error: {ex}", LogLevel.Warn);
                return false;
            }
        }
    }
}

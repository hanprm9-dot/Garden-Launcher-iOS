using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Microsoft.Xna.Framework.Input.Touch;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Locations;
using StardewValley.Menus;
using StardewValley.Objects;
using StardewValley.TerrainFeatures;
using StardewValley.Tools;

namespace SDVMobileControls
{
    internal sealed partial class MobileControlsEngine : IDisposable
    {
        private readonly MobileConfig _cfg;
        private readonly IMonitor _monitor;
        private readonly MobileSaveSlotManager _saveSlots;
        private readonly LanCoopHelper _lanCoop;
        private readonly MobileInventoryShopHelper _invShop = new MobileInventoryShopHelper();
        private readonly MobileMinigamePad _minigamePad = new MobileMinigamePad();
        private readonly List<Keys> _minigameKeysScratch = new List<Keys>(8);
        private int _lastMinigameDrawVpW, _lastMinigameDrawVpH;
        private int _lastMinigameSafeL, _lastMinigameSafeT, _lastMinigameSafeR;
        private readonly VerticalToolbar _verticalToolbar = new VerticalToolbar();
        private PadBridge _bridge;
        private bool _loggedFirstIntercept;

        // Cached delegate instances (eliminates 5+ heap allocations per frame in Menu/Gameplay!)
        private readonly Func<Vector2, Vector2> _fnRawToVp;
        private readonly Func<Vector2, Point> _fnVpToUi;
        private readonly Func<Point, Vector2> _fnUiToVp;

        // Menu pad neutralization guard (avoids 60Hz ForwardInputToGame reflection storm while dragging in Backpack!)
        private bool _menuPadNeutralized;

        // Dirty-checked ComputeLayout() cache (avoids running 290-line layout math 120x/sec!)
        private bool _layoutValid;
        private int _layoutVpW;
        private int _layoutVpH;
        private int _layoutCfgRev;
        private MobileControlMode _layoutEffMode;
        private bool _layoutCollapsed;
        private bool _layoutIsMp;
        private int _layoutMaxItems;
        private int _layoutUiW;
        private int _layoutUiH;
        private int _layoutTbTopY;
        private Toolbar _cachedHudToolbar;

        // Cached hold-to-tool intent per touch press (avoids per-frame world scan during 0.14-0.28s hold windup!)
        private bool _tapPressIntentComputed;
        private Vector2 _tapPressStartWorld;
        private Point _tapPressStartTile;
        private TileIntent _tapPressHoldIntent;

        // Movement stick smoother + 8-way Schmitt-trigger hysteresis around TouchVirtualPad's 0.25f cutoff
        private Vector2 _smoothedStick;
        private int _hystAxisX;
        private int _hystAxisY;

        // Textures (created lazily on GPU thread)
        private Texture2D _pixel;
        private Texture2D _circle;
        private Texture2D _ring;

        // Dynamic viewport dimensions (NEVER hardcoded to any device resolution!)
        private int _vpW;
        private int _vpH;
        private int _rawW;
        private int _rawH;

        // Gameplay Utility Bar
        private Rectangle _btnBagRect;
        private Rectangle _btnMapRect;
        private Rectangle _btnQuestRect;
        private Rectangle _btnSaveRect;
        private Rectangle _btnKeyRect;
        private Rectangle _btnEmoteRect;
        private Rectangle _btnCtlModeRect;
        private Rectangle _btnEditRect;
        private Rectangle _btnCollapseRect;
        private Rectangle _topBarGroupRect;
        private bool _topBarCollapsed;

        // Stardew-Pixel Multi-Slot Save Menu Modal (replaces legacy MODS drawer — zero old SDViOS controls!)
        private bool _saveMenuOpen;
        private bool _overlayPausedGame;
        private bool _priorPausedBeforeOverlay;
        private int _saveSelectedIdx;
        private int _saveScrollIdx;
        private int _saveSwipeTouchId = -1;
        private float _saveSwipeStartY;
        private float _saveSwipeLastY;
        private float _saveSwipeAccumY;
        private bool _saveSwipeMoved;
        private Rectangle _savePanelRect;
        private Rectangle _saveCloseRect;
        private Rectangle _saveListRect;
        private Rectangle _saveNewBtnRect;
        private Rectangle _saveLoadBtnRect;
        private Rectangle _saveDelBtnRect;
        private Rectangle _saveUpBtnRect;
        private Rectangle _saveDnBtnRect;
        private string _saveToastText;
        private double _saveToastUntil;
        private double _ramWarningUntil;
        private bool _ramCritical;

        // Context Menu Helper Bar (only in Inventory/Chest/Shop/TextInput, plus ESC-only on QuestLog!)
        private Rectangle _ctxX1Rect;
        private Rectangle _ctxHalfRect;
        private Rectangle _ctxXferRect;
        private Rectangle _ctxKeyRect;
        private Rectangle _ctxEscRect;
        private Rectangle _ctxQuestEscRect;
        private int _ctxTouchId = -1;

        // Invisible Mode rects (Left Joystick Zone + 2 Right Vertical Rectangular Bars)
        private Rectangle _invJoyRect;
        private Rectangle _invToolRect;
        private Rectangle _invActRect;

        // Visible 2-Button Mode geometry (Joystick circle + 2 circular buttons)
        private Vector2 _visJoyCenter;
        private float _visJoyRadius = 100f;
        private Rectangle _visToolRect;
        private Rectangle _visActRect;

        // Custom PC Key Buttons runtime tracking (up to 16 simultaneous custom PC buttons)
        private readonly Dictionary<int, int> _customBtnTouchIds = new Dictionary<int, int>(16); // btnId -> touchId
        private readonly Dictionary<int, int> _customBtnPulseFrames = new Dictionary<int, int>(16); // btnId -> remaining pulse frames
        private readonly Dictionary<int, double> _customBtnLastPressSec = new Dictionary<int, double>(16); // btnId -> last press timestamp
        private readonly HashSet<int> _customBtnsHeldNow = new HashSet<int>();

        // Active joystick runtime state (normalized 0..1 coordinates guarantee zero drift between Update & Draw viewports!)
        private int _joyTouchId = -1;
        private Vector2 _joyOrigin;
        private Vector2 _joyKnob;
        private Vector2 _joyOriginNorm;
        private Vector2 _joyKnobNorm;
        private Vector2 _joyTouchStart;
        private double _joyTouchStartTime;
        private bool _joyActivated;
        private float _activeJoyRadius = 100f;

        // Right-side 2 action buttons runtime state (UseTool = X, Interact = A)
        private int _toolTouchId = -1;
        private int _interactTouchId = -1;
        private bool _toolPressed;
        private bool _prevToolPressed;
        private bool _suppressToolUntilRelease;
        private bool _interactPressed;
        private bool _prevInteractPressed;
        private bool _suppressActUntilRelease;
        private float _toolRippleAlpha;
        private float _interactRippleAlpha;

        // Pinch-to-Zoom state (pending threshold prevents 2nd finger on Toolbar/HUD from dropping joystick!)
        private bool _pinching;
        private bool _pinchPending;
        private float _pinchStartDist;
        private float _pinchStartZoom;
        private int _pinchIdA = -1;
        private int _pinchIdB = -1;

        // Mobile Furniture Direct Touch Drag-and-Drop & Placement Preview state
        private int _furnDragTouchId = -1;
        private bool _furnPreviewActive;
        private Furniture _furnPreviewItem;
        private Point _furnPreviewTile;
        private bool _furnPreviewValid;
        private Vector2 _furnDragStartVp;
        private bool _furnDragMoved;
        private bool _furnPreviewWasActiveAtPress;
        private Point _furnPreviewTileAtPress;
        private Rectangle _btnFurnPlaceRect;
        private Rectangle _btnFurnCancelRect;
        private bool _tapFurnPickupDone;

        // Tap-to-Move / Hold-to-Walk state
        private int _tapTouchId = -1;
        private Vector2 _tapStartScreen;
        private Vector2 _tapCurScreen;
        private double _tapStartTime;
        private bool _holdWalking;
        private bool _tapChargingTool;
        private bool _tapHoldSwinging;
        private Point _tapHoldTile;
        private int _tapHoldCooldown;
        private List<Point> _path;
        private int _pathIdx;
        private Point _targetTile;
        private bool _hasTargetTile;
        private TileIntent _pendingIntent;
        private bool _hasPendingWarp;
        private Point _pendingWarpTile;
        private int _warpPushFrames;
        private Vector2 _lastPlayerPos;
        private int _stuckFrames;
        private int _actionPulseXFrames;
        private int _actionPulseAFrames;
        private int _warpPushStartHudCount;
        private object _lastPadObj;
        private string _lastLocationName;
        private MobileControlMode _lastModeSeen = MobileControlMode.VirtualGamepad;
        private bool _wasInMenu;
        private Vector2 _unstickLastPos;
        private int _unstickStillTicks;

        // Slingshot touch drag-to-aim state
        private int _slingshotTouchId = -1;
        private int _slingshotReleaseHoldFrames;
        private Vector2 _slingshotRawPos;
        private Vector2 _slingshotVpPos;
        private Vector2 _slingshotNorm;
        private int _pendingWeaponSpecTicks;
        private readonly HashSet<Keys> _scratchExtraCheckSet = new HashSet<Keys>();

        // Auto-attack state (default OFF)
        private int _autoAttackCooldown;

        // Menu 1-finger tap / drag / swipe scroll / camera pan state (single TouchPanel.GetState() per frame!)
        private int _menuTapTouchId = -1;
        private Vector2 _menuTapStartVp;
        private Vector2 _menuTapLastVp;
        private float _menuTapLastY;
        private float _menuTapAccumY;
        private bool _menuTapDragged;
        private bool _menuTapImmediateDrag;
        private bool _menuTapCameraPan;
        private double _menuTapStartSec;
        private bool _menuTapRightClicked;
        private int _holdSweepCooldown;
        private int _lastAppliedSafeRightPad = -999;
        private int _worldReadyTicks;
        private int _unstickHoldTicks;

        // Hide GUI mode (1-tap HIDE -> clean full-screen photo mode hiding HUD & buttons; double-tap -> restore!)
        private bool _guiHidden;
        private bool _preHideDisplayHud = true;
        private Rectangle _btnHideGuiRect;
        private Rectangle _btnChatRect;
        private Rectangle _btnSkipEventRect;
        private double _lastHideTapSec = -10.0;
        private Vector2 _lastHideTapVp;
        private int _hideTapTouchId = -1;
        private Vector2 _hideTapStartVp;

        // Smooth throttled Pinch-to-Zoom (avoids 50x Window_ClientSizeChanged spam!)
        private double _lastPinchApplySec;
        private float _pendingPinchZoom;
        private bool _pinchDirtySave;

        // Universal 3rd-Party Mod Menu Simulated Mouse State Machine (GMCM, SpaceCore, CJB, LookupAnything, StardewUI, etc.)
        private enum ModTouchState { None = 0, Pending = 1, MouseDrag = 2, SwipeScroll = 3, RightClicked = 4 }
        private ModTouchState _modTouchState = ModTouchState.None;
        private Point? _simMousePulsePos;
        private int _simMouseLeftPulseFrames;
        private int _simMouseRightPulseFrames;
        private Point? _lastMenuMouseRaw;

        // Safe 2-Tap Preview on Robin/Wizard CarpenterMenu (shows green/red grid before confirming!)
        private CarpenterMenu _carpenterPreviewMenu;
        private Vector2 _carpenterPreviewVp;
        private bool _hasCarpenterPreview;

        // Tap-to-Move Fishing Cast Sideways Bend (steer bobber left/right into fish bubbles!)
        private int _fishBendTouchId = -1;
        private Vector2 _fishBendStartVp;
        private float _fishBendX;

        // Community Center bundle & safe 2-tap Dialogue state
        private static readonly System.Reflection.FieldInfo RenovateFreezeField =
            typeof(RenovateMenu).GetField("freeze", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        private static readonly System.Reflection.FieldInfo ShopScrollRunnerField =
            typeof(ShopMenu).GetField("scrollBarRunner", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        private static readonly System.Reflection.FieldInfo LoadGameScrollRunnerField =
            typeof(LoadGameMenu).GetField("scrollBarRunner", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        private int _menuDragClampX = -1;
        private JunimoNoteMenu _junimoHoverMenu;
        private ClickableComponent _junimoHoveredSlot;
        private DialogueBox _dlgHoverMenu;
        private int _dlgHoveredIdx = -1;
        private int _weatherTickCounter;

        // Auto iOS keyboard on TextBox focus + Native iOS 14-27 UIWindowScene Keyboard Alert bridge
        private IKeyboardSubscriber _lastKbSubscriber;
        private double _lastAutoKbSec;
        private IKeyboardSubscriber _nativeKbTarget;
        private bool _nativeKbActive;
        private int _titleClickPulseFrames;
        private Point? _titleClickRawPos;
        private int _gameMenuModClickPulseFrames;
        private Point? _gameMenuModClickRawPos;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NativeKbShowDelegate(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string title,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string initial);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NativeKbPollDelegate(byte[] outUtf8, int outCap);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int NativeKbIsActiveDelegate();

        [DllImport("/usr/lib/libSystem.dylib", EntryPoint = "dlsym")]
        private static extern IntPtr MobileDarwinDlsym(IntPtr handle, [MarshalAs(UnmanagedType.LPStr)] string symbol);

        private static bool _nativeKbResolved;
        private static NativeKbShowDelegate _nativeKbShow;
        private static NativeKbPollDelegate _nativeKbPoll;
        private static NativeKbIsActiveDelegate _nativeKbIsActive;
        private static readonly byte[] _nativeKbBuf = new byte[1024];

        private static readonly FieldInfo CcNameBoxField =
            typeof(CharacterCustomization).GetField("nameBox", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo CcFarmBoxField =
            typeof(CharacterCustomization).GetField("farmnameBox", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo CcFavBoxField =
            typeof(CharacterCustomization).GetField("favThingBox", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo TextBoxOnEnterField =
            typeof(TextBox).GetField("OnEnterPressed", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo InputCurrentMouseStateField =
            typeof(InputState).GetField("_currentMouseState", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static FieldInfo _sInputMouseStateField;
        private static bool _sInputMouseStateResolved;
        private static readonly FieldInfo LevelUpProfessionsField =
            typeof(LevelUpMenu).GetField("professionsToChoose", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo SkillsHoverTextField =
            typeof(SkillsPage).GetField("hoverText", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static FieldInfo _hostVkmActiveField;
        private static bool _hostVkmResolved;

        // Toolbar tap/swipe + ROW quick-switch + Furniture ROT + Weapon SPEC button
        private int _toolbarTouchId = -1;
        private Vector2 _toolbarStartVp;
        private int _toolbarTappedSlot = -1;
        private bool _toolbarSwiped;
        private Rectangle _btnToolbarRowRect;
        private Rectangle _btnRotateRect;
        private Rectangle _btnSpecRect;

        // Targeted diagonal tool swing tracking + Optional restore previous slot after Auto-Tool
        private bool _targetedSwingActive;
        private Vector2 _targetedSwingWorld;
        private int _autoToolPrevSlot = -1;
        private int _autoToolRestoreTimer;
        private int _useAutoToolCooldown;

        // Auto-Combat Mode (Mines/Volcano) + Bluetooth GamePad auto-hide + Haptic + SafeArea + 30fps saver + UI Scale restore
        private bool _inCombatAutoSwitched;
        private string _combatManualOverrideLoc;
        private bool _gamepadHideHud;
        private int _gamepadPollCounter;
        private GamePadState _lastPhysicalGamePadState;
        private bool _hasPhysicalGamePadState;
        private static readonly System.Reflection.MethodInfo GamePadPlatformGetStateMethod =
            typeof(GamePad).GetMethod("PlatformGetState",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public,
                null,
                new[] { typeof(int), typeof(GamePadDeadZone), typeof(GamePadDeadZone) },
                null);
        private static readonly object[] GamePadPlatformArgs =
            new object[] { 0, GamePadDeadZone.IndependentAxes, GamePadDeadZone.IndependentAxes };
        private bool _appliedUiScaleOverride;
        private float _origDesiredUiScale = 1.0f;
        private bool _wasFishNibbling;
        private int _safeLeftPx;
        private int _safeRightPx;
        private int _safeTopPx;
        private int _safeBottomPx;
        private int _saverFrameCounter;
        private bool _wasNativeGardenOpen;
        private int _lastNativeGardenResumeSeq;

        // Safe periodic AutoSave state (default OFF, skips combat/mines/moving)
        private double _lastAutoSaveSec = -1;
        private double _idleSinceSec = -1;
        private int _lastAutoSaveTimeOfDay = -1;
        private string _lastAutoSaveLoc;

        // ---- Dedicated Mobile Edit Layout Mode (Magnetic Snap + Shape Lock + Undo + Contextual Inspector) ----
        internal enum EditTarget { None = 0, Joy = 1, Tool = 2, Act = 3, TopBar = 4, CustomKey = 5, Toolbar = 6, EditMenuBar = 7 }
        internal enum SnapGuideKind { PeerAlign = 0, PeerDock = 1, ScreenCenter = 2, SafeMargin = 3, UiModEdge = 4 }
        internal readonly struct SnapGuide
        {
            public readonly bool Vertical;
            public readonly float Pos;
            public readonly float SpanStart;
            public readonly float SpanEnd;
            public readonly SnapGuideKind Kind;
            public SnapGuide(bool vertical, float pos, float spanStart, float spanEnd, SnapGuideKind kind)
            {
                Vertical = vertical; Pos = pos; SpanStart = spanStart; SpanEnd = spanEnd; Kind = kind;
            }
        }
        internal readonly struct SnapGapBadge
        {
            public readonly Rectangle GapRect;
            public readonly bool Horizontal;
            public readonly string Text;
            public SnapGapBadge(Rectangle gapRect, bool horizontal, string text)
            {
                GapRect = gapRect; Horizontal = horizontal; Text = text;
            }
        }
        internal readonly struct PeerSnapRect
        {
            public readonly Rectangle Rect;
            public readonly EditTarget Target;
            public readonly int CustomId;
            public readonly bool IsUiMod;
            public PeerSnapRect(Rectangle rect, EditTarget target, int customId, bool isUiMod = false)
            {
                Rect = rect; Target = target; CustomId = customId; IsUiMod = isUiMod;
            }
        }

        private bool _editMode;
        private EditTarget _editSelected = EditTarget.None;
        private int _editSelectedCustomId = -1;
        private EditTarget _editDragTarget = EditTarget.None;
        private int _editDragCustomId = -1;
        private bool _editResizing;
        private int _editTouchId = -1;
        private Vector2 _editDragLastVp;
        private Vector2 _editDragPressStartVp;
        private bool _editDragStarted;
        private bool _editDragSnapshotPushed;
        private Vector2 _editRawPosVp;
        private Vector2 _editRawSizeVp;
        private Vector2 _editResizeAnchorVp;

        // Magnetic snap hysteresis + visual smart guides
        private readonly List<SnapGuide> _activeSnapGuides = new List<SnapGuide>(8);
        private readonly List<SnapGapBadge> _activeSnapGaps = new List<SnapGapBadge>(4);
        private readonly HashSet<int> _snappedPeerCustomIds = new HashSet<int>();
        private EditTarget _snappedPeerTarget = EditTarget.None;
        private readonly List<Rectangle> _editUiModRects = new List<Rectangle>(8);
        private bool _snapLockXValid;
        private float _snapLockXVal;
        private int _snapLockXKey;
        private bool _snapLockYValid;
        private float _snapLockYVal;
        private int _snapLockYKey;
        private int _snapLastResizeKey;
        private string _editLiveBadgeText;
        private Rectangle _editLiveBadgeAnchor;

        // Two-finger pinch-to-resize inside Edit Layout
        private bool _editPinchActive;
        private int _editPinchIdA = -1;
        private int _editPinchIdB = -1;
        private float _editPinchStartDist;
        private float _editPinchBaseW;
        private float _editPinchBaseH;
        private float _editPinchBaseScale;
        private Vector2 _editPinchCenterVp;

        // Hold-to-repeat micro-nudge arrows inside Contextual Inspector
        private int _editNudgeTouchId = -1;
        private int _editNudgeDx;
        private int _editNudgeDy;
        private int _editNudgeHoldFrames;

        // 25-step Undo history & entry snapshot inside Edit Layout (Bug #39: Cancel restores entry snapshot!)
        private readonly List<MobileConfig.LayoutSnapshot> _editUndoStack = new List<MobileConfig.LayoutSnapshot>(28);
        private MobileConfig.LayoutSnapshot _editEntrySnapshot;

        // Movable / Top<->Bottom flippable Edit Layout action bar so it never blocks top buttons!
        private float _editBarNormX = 0.50f;
        private float _editBarNormY = 0.03f;
        private Vector2 _editBarPressStartVp;
        private bool _editBarDragged;

        private Rectangle _editToolbarRect;
        private Rectangle _editBarMoveBtnRect;
        private Rectangle _editAddKeyBtnRect;
        private Rectangle _editAutoBtnRect;
        private Rectangle _editMagnetBtnRect;
        private Rectangle _editUndoBtnRect;
        private Rectangle _editResetBtnRect;
        private Rectangle _editCancelBtnRect;
        private Rectangle _editSaveBtnRect;

        // Contextual Selected-Element Inspector Bar (UI-Mod native Stardew theme)
        private Rectangle _editInspectorRect;
        private Rectangle _inspLabelRect;
        private Rectangle _inspLeftRect;
        private Rectangle _inspUpRect;
        private Rectangle _inspDownRect;
        private Rectangle _inspRightRect;
        private Rectangle _inspMinusRect;
        private Rectangle _inspPlusRect;
        private Rectangle _inspShapeRect;
        private Rectangle _inspMatchRect;
        private Rectangle _inspTidyRect;
        private Rectangle _inspFlipSideRect;
        private Rectangle _inspDelRect;

        // Built-in PC Key Picker Modal inside Edit Layout (rapid multi-add)
        private bool _keyPickerOpen;
        private Rectangle _pickerPanelRect;
        private Rectangle _pickerCloseRect;
        private Rectangle _pickerDoneRect;
        private string _pickerStatusText;

        // ---- 60 FPS Touch Color Picker Assist for CharacterCustomization (New Game / Dye / Shrine) ----
        private CharacterCustomization _ccColorMenu;
        private ColorPicker _ccColorPicker;
        private SliderBar _ccColorBar;
        private int _ccColorKind;      // 0=Eye, 1=Hair/Shirt, 2=Pants/Dye
        private int _ccColorBarKind;   // 0=Hue, 1=Sat, 2=Val
        private Vector2 _ccColorTouchVp;
        private Color _ccColorLiveColor;
        private int _ccColorLiveValue;
        private static readonly FieldInfo CcDisplayFarmerField = typeof(CharacterCustomization).GetField("_displayFarmer", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo CcLastHeldColorPickerField = typeof(CharacterCustomization).GetField("lastHeldColorPicker", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo ColorPickerBoundsField = typeof(ColorPicker).GetField("bounds", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly MethodInfo CcDyeItemMethod = typeof(CharacterCustomization).GetMethod("DyeItem", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        private readonly struct KeyChoice
        {
            public readonly string Label;
            public readonly Keys Key;
            public KeyChoice(string label, Keys key) { Label = label; Key = key; }
        }

        private static readonly KeyChoice[] PcKeyCatalog = new[]
        {
            // Popular mod & gameplay keys first
            new KeyChoice("P", Keys.P),
            new KeyChoice("I", Keys.I),
            new KeyChoice("F1", Keys.F1),
            new KeyChoice("TAB", Keys.Tab),
            new KeyChoice("SHFT", Keys.LeftShift),
            new KeyChoice("CTRL", Keys.LeftControl),
            new KeyChoice("ALT", Keys.LeftAlt),
            new KeyChoice("SPC", Keys.Space),
            new KeyChoice("ENT", Keys.Enter),
            new KeyChoice("ESC", Keys.Escape),
            new KeyChoice("T", Keys.T),
            new KeyChoice("Y", Keys.Y),
            // Function row
            new KeyChoice("F2", Keys.F2), new KeyChoice("F3", Keys.F3), new KeyChoice("F4", Keys.F4),
            new KeyChoice("F5", Keys.F5), new KeyChoice("F6", Keys.F6), new KeyChoice("F7", Keys.F7),
            new KeyChoice("F8", Keys.F8), new KeyChoice("F9", Keys.F9), new KeyChoice("F10", Keys.F10),
            new KeyChoice("F11", Keys.F11), new KeyChoice("F12", Keys.F12), new KeyChoice("BCK", Keys.Back),
            // Letters (remaining A-Z)
            new KeyChoice("A", Keys.A), new KeyChoice("B", Keys.B), new KeyChoice("C", Keys.C),
            new KeyChoice("D", Keys.D), new KeyChoice("E", Keys.E), new KeyChoice("F", Keys.F),
            new KeyChoice("G", Keys.G), new KeyChoice("H", Keys.H), new KeyChoice("J", Keys.J),
            new KeyChoice("K", Keys.K), new KeyChoice("L", Keys.L), new KeyChoice("M", Keys.M),
            new KeyChoice("N", Keys.N), new KeyChoice("O", Keys.O), new KeyChoice("Q", Keys.Q),
            new KeyChoice("R", Keys.R), new KeyChoice("S", Keys.S), new KeyChoice("U", Keys.U),
            new KeyChoice("V", Keys.V), new KeyChoice("W", Keys.W), new KeyChoice("X", Keys.X),
            new KeyChoice("Z", Keys.Z),
            // Numbers & symbols
            new KeyChoice("1", Keys.D1), new KeyChoice("2", Keys.D2), new KeyChoice("3", Keys.D3),
            new KeyChoice("4", Keys.D4), new KeyChoice("5", Keys.D5), new KeyChoice("6", Keys.D6),
            new KeyChoice("7", Keys.D7), new KeyChoice("8", Keys.D8), new KeyChoice("9", Keys.D9),
            new KeyChoice("0", Keys.D0), new KeyChoice("-", Keys.OemMinus), new KeyChoice("+", Keys.OemPlus),
            new KeyChoice("[", Keys.OemOpenBrackets), new KeyChoice("]", Keys.OemCloseBrackets),
            new KeyChoice("~", Keys.OemTilde), new KeyChoice("UP", Keys.Up),
            new KeyChoice("DN", Keys.Down), new KeyChoice("LT", Keys.Left), new KeyChoice("RT", Keys.Right),
        };

        public MobileControlsEngine(MobileConfig cfg, IMonitor monitor, string modDir)
        {
            _cfg = cfg;
            _monitor = monitor;
            _saveSlots = new MobileSaveSlotManager(modDir, monitor);
            _lanCoop = new LanCoopHelper(modDir, monitor);
            _fnRawToVp = MapRawToViewport;
            _fnVpToUi = ViewportToUi;
            _fnUiToVp = UiToViewport;
        }

        internal LanCoopHelper LanCoop => _lanCoop;

        public void Dispose()
        {
            if (_editMode) ExitEditLayoutMode();
            if (_saveMenuOpen) CloseSaveMenu();
            RestoreOverlayPause();
            ResetGameplayState();
            _lanCoop.StopScan();
        }

        public void OnReturnedToTitle()
        {
            _lanCoop.StopScan();
            if (_editMode) ExitEditLayoutMode();
            if (_saveMenuOpen) CloseSaveMenu(flushExternal: false);
            RestoreOverlayPause();
            SetGuiHidden(false);
            ResetGameplayState();
            ResetMenuTapState();
            ClearCustomButtonTouches();
            _invShop.Reset();
            _minigamePad.Reset();
            _verticalToolbar.ClearCachedToolbar();
            _cachedHudToolbar = null;
            _layoutValid = false;
            _menuPadNeutralized = false;
            _inCombatAutoSwitched = false;
            _combatManualOverrideLoc = null;
            _gamepadHideHud = false;
            _hasPhysicalGamePadState = false;
            _lastLocationName = null;
            _lastAutoSaveSec = -1;
            _idleSinceSec = -1;
            _lastAutoSaveTimeOfDay = -1;
            _lastAutoSaveLoc = null;
            _worldReadyTicks = 0;
            _lastMenuMouseRaw = null;
            _carpenterPreviewMenu = null;
            _hasCarpenterPreview = false;
            _junimoHoverMenu = null;
            _junimoHoveredSlot = null;
            _dlgHoverMenu = null;
            _dlgHoveredIdx = -1;
            _autoToolPrevSlot = -1;
            _autoToolRestoreTimer = 0;
            _pendingWeaponSpecTicks = 0;
            _wasFishNibbling = false;
            _titleClickPulseFrames = 0;
            _gameMenuModClickPulseFrames = 0;
            _saveToastText = null;
            _saveToastUntil = 0;
        }

        public void OnGameSaved()
        {
            if (_saveSlots.FinalizePendingSnapshot(out string summary))
            {
                ShowSaveToast(GardenLang.L("SAVED: ", "DA LUU: ") + summary, Environment.TickCount64 / 1000.0);
            }
        }

        public void ShowSaveToast(string text, double nowSec)
        {
            _saveToastText = text;
            _saveToastUntil = nowSec + 3.0;
        }

        private bool _wasInArcadeMinigame;
        public MobileControlMode CurrentMode => EffectiveMode;
        public bool IsPureGamepadMode => _cfg.PureGamepadMode && !_editMode && !_saveMenuOpen;
        public bool IsMobileModeActive => _editMode || _saveMenuOpen || (!_cfg.PureGamepadMode && _cfg.Mode != MobileControlMode.VirtualGamepad);

        public static bool IsPlayableEventActive()
        {
            if (!Game1.eventUp)
                return false;
            try
            {
                var ev = Game1.CurrentEvent;
                return ev != null && ev.playerControlSequence;
            }
            catch
            {
                return false;
            }
        }

        public static bool IsBlockingCutsceneActive() => Game1.eventUp && !IsPlayableEventActive();

        public static bool CanUseToolInCurrentState()
        {
            if (!Game1.eventUp)
                return true;
            try
            {
                var ev = Game1.CurrentEvent;
                return ev != null && ev.canPlayerUseTool();
            }
            catch
            {
                return false;
            }
        }

        private MobileControlMode EffectiveMode =>
            (_inCombatAutoSwitched && _cfg.AutoCombatMode && _cfg.Mode == MobileControlMode.TapToMove)
                ? MobileControlMode.InvisibleJoystick2Btn
                : _cfg.Mode;

        private bool IsInvisibleBarMode =>
            EffectiveMode == MobileControlMode.InvisibleJoystick2Btn;

        private bool IsVisibleJoystickMode =>
            EffectiveMode == MobileControlMode.VisibleJoystick2Btn ||
            EffectiveMode == MobileControlMode.TapAndJoystick;

        private void SetGuiHidden(bool hide)
        {
            if (_guiHidden == hide)
                return;
            if (hide)
            {
                _preHideDisplayHud = Game1.displayHUD;
                _guiHidden = true;
                Game1.displayHUD = false;
            }
            else
            {
                _guiHidden = false;
                Game1.displayHUD = _preHideDisplayHud;
            }
        }

        private PadBridge EnsureBridge(object pad)
        {
            if (_bridge == null && pad != null)
                _bridge = new PadBridge(pad.GetType());
            return _bridge;
        }

        private static bool IsContinuousHoldKey(int keyCode)
        {
            // Modifiers (Left/Right Shift, Ctrl, Alt), Arrow keys (Left/Up/Right/Down), Space
            return (keyCode >= 160 && keyCode <= 165) ||
                   (keyCode >= 37 && keyCode <= 40) ||
                   keyCode == 32;
        }

        public void PopulateExtraKeys(HashSet<Keys> targetSet)
        {
            if (targetSet == null || !IsMobileModeActive || _editMode)
                return;

            if (Game1.currentMinigame != null)
            {
                _minigamePad.PopulateKeys(targetSet);
                return;
            }

            for (int i = 0; i < _cfg.CustomKeys.Count; i++)
            {
                var btn = _cfg.CustomKeys[i];
                if (btn.KeyCode <= 0) continue;
                bool held = _customBtnsHeldNow.Contains(btn.Id);
                bool pulsing = _customBtnPulseFrames.TryGetValue(btn.Id, out int rem) && rem > 0;
                bool active = IsContinuousHoldKey(btn.KeyCode) ? (held || pulsing) : pulsing;
                if (active)
                {
                    targetSet.Add((Keys)btn.KeyCode);
                }
            }
        }

        public void PopulateExtraKeysList(List<Keys> targetList)
        {
            if (targetList == null || !IsMobileModeActive || _editMode)
                return;

            if (Game1.currentMinigame != null)
            {
                _minigamePad.PopulateKeysList(targetList);
                return;
            }

            for (int i = 0; i < _cfg.CustomKeys.Count; i++)
            {
                var btn = _cfg.CustomKeys[i];
                if (btn.KeyCode <= 0) continue;
                bool held = _customBtnsHeldNow.Contains(btn.Id);
                bool pulsing = _customBtnPulseFrames.TryGetValue(btn.Id, out int rem) && rem > 0;
                bool active = IsContinuousHoldKey(btn.KeyCode) ? (held || pulsing) : pulsing;
                if (active)
                {
                    Keys k = (Keys)btn.KeyCode;
                    if (!targetList.Contains(k))
                        targetList.Add(k);
                }
            }
        }

        public bool HasActiveExtraKeys()
        {
            if (!IsMobileModeActive || _editMode)
                return false;

            if (Game1.currentMinigame != null)
            {
                _scratchExtraCheckSet.Clear();
                _minigamePad.PopulateKeys(_scratchExtraCheckSet);
                return _scratchExtraCheckSet.Count > 0;
            }

            for (int i = 0; i < _cfg.CustomKeys.Count; i++)
            {
                var btn = _cfg.CustomKeys[i];
                if (btn.KeyCode <= 0) continue;
                bool held = _customBtnsHeldNow.Contains(btn.Id);
                bool pulsing = _customBtnPulseFrames.TryGetValue(btn.Id, out int rem) && rem > 0;
                if (IsContinuousHoldKey(btn.KeyCode) ? (held || pulsing) : pulsing)
                    return true;
            }
            return false;
        }

        public bool ShouldSuppressOriginalDraw(object pad)
        {
            if (!IsMobileModeActive || pad == null)
                return false;
            var br = EnsureBridge(pad);
            if (br == null)
                return false;
            // Never let legacy HotkeyDrawer resurface the old SDViOS gamepad!
            br.CloseHotkeyDrawer(pad);
            if (br.IsFullScreenModalOpen(pad) || br.IsQuickSaveReloading())
                return false;
            return true;
        }

        public bool ShouldInterceptGameplay(object pad)
        {
            if (pad == null)
                return false;

            if (Context.IsWorldReady && _cfg.TryConsumeRamAlertFlag(out string ramAlert))
            {
                double nowSec = Environment.TickCount64 / 1000.0;
                bool isCrit = ramAlert.StartsWith("CRIT|", StringComparison.Ordinal);
                if (isCrit || ramAlert.StartsWith("WARN|", StringComparison.Ordinal))
                    ramAlert = ramAlert.Substring(5);
                _ramCritical = isCrit;
                _ramWarningUntil = nowSec + (isCrit ? 11.0 : 7.5);
                _saveToastText = ramAlert;
                _saveToastUntil = nowSec + (isCrit ? 9.5 : 6.5);
                _topBarCollapsed = false;
                try { ModEntry.RamOptimizer?.RunAggressivePrune(isCrit ? "RamAlert90" : "RamAlert85"); } catch { }
                try { Game1.addHUDMessage(new HUDMessage(ramAlert, HUDMessage.error_type)); } catch { }
                try { Game1.playSound(isCrit ? "cancel" : "warn"); } catch { try { Game1.playSound("crafting"); } catch { } }
            }

            PollPendingEditLayoutFlag();

            if (!IsMobileModeActive)
                return false;
            if (!Context.IsWorldReady || Game1.player == null || Game1.currentLocation == null)
                return false;
            // Overlay input and drawing must keep running while the overlay owns the pause.
            if (_editMode || _saveMenuOpen)
                return true;
            if (Game1.activeClickableMenu != null || Game1.paused)
                return false;
            var curArcade = MobileMinigamePad.DetectCurrentArcadeMinigame();
            if (curArcade != MobileMinigamePad.ArcadeKind.None)
            {
                var mgBr = EnsureBridge(pad);
                if (mgBr == null) return false;
                mgBr.CloseHotkeyDrawer(pad);
                if (mgBr.IsFullScreenModalOpen(pad) || mgBr.IsQuickSaveReloading()) return false;
                return true;
            }
            if (IsBlockingCutsceneActive() || Game1.dialogueUp)
                return false;
            if (Game1.currentMinigame != null)
                return false;
            var br = EnsureBridge(pad);
            if (br == null)
                return false;
            br.CloseHotkeyDrawer(pad);
            if (br.IsFullScreenModalOpen(pad) || br.IsQuickSaveReloading())
                return false;
            return true;
        }

        public static int CountActiveTouches(TouchCollection touches)
        {
            int cnt = 0;
            for (int i = 0; i < touches.Count; i++)
            {
                var st = touches[i].State;
                if (st == TouchLocationState.Pressed || st == TouchLocationState.Moved)
                    cnt++;
            }
            return cnt;
        }

        public void PollPendingEditLayoutFlag()
        {
            if (Context.IsWorldReady && Game1.activeClickableMenu == null && _cfg.ConsumeEditLayoutFlag())
            {
                if (_cfg.Mode == MobileControlMode.VirtualGamepad)
                {
                    _cfg.Mode = MobileControlMode.InvisibleJoystick2Btn;
                    _cfg.Save();
                }
                if (_saveMenuOpen)
                    CloseSaveMenu(flushExternal: false);
                EnterEditLayoutMode();
            }
        }

        public bool IsLegacyFullScreenModalOpen(object pad)
        {
            object target = pad ?? _lastPadObj;
            return target != null && (EnsureBridge(target)?.IsFullScreenModalOpen(target) ?? false);
        }

        public bool IsQuickSaveReloading(object pad)
        {
            object target = pad ?? _lastPadObj;
            return target != null && (EnsureBridge(target)?.IsQuickSaveReloading() ?? false);
        }

        public bool IsUiOverlayBlockingExternalInput(object pad)
        {
            return _editMode || _saveMenuOpen || IsLegacyFullScreenModalOpen(pad);
        }

        public void ResetVirtualPadForExternal(object pad)
        {
            if (pad != null)
                EnsureBridge(pad)?.ResetVirtualPad(pad);
        }

        public bool ShouldAutoHideLegacyVirtualGamepad(object pad)
        {
            return _cfg.AutoHideOnGamepad &&
                   ModEntry.ExternalInput != null &&
                   ModEntry.ExternalInput.IsExternalDeviceActive &&
                   !ModEntry.ExternalInput.IsSuppressed &&
                   !IsLegacyFullScreenModalOpen(pad);
        }

        public void TrackPadReference(object pad)
        {
            if (pad != null)
            {
                _lastPadObj = pad;
                EnsureBridge(pad);
            }
        }

        public bool IsMobileModeForBobberPhysics => IsMobileModeActive;

        /// <summary>
        /// When the Mobile Vertical Toolbar is enabled, computes pixel-exact coordinates inside the active
        /// HUDMessage draw viewport (tsarea) using normalized 0..1 screen fractions so item-pickup popups
        /// ALWAYS clear the Vertical Toolbar (left or right, 1-3 cols), Top Utility Bar, and Joystick
        /// regardless of ZoomLevel, UIScale, or BackBuffer vs uiScreen!
        /// </summary>
        public bool TryGetHudMessageRelocation(Rectangle tsarea, out float targetX, out float topStartY, out float maxRightX)
        {
            targetX = 0f;
            topStartY = 0f;
            maxRightX = tsarea.Right - 16f;
            if (!IsMobileModeActive || !_cfg.VerticalToolbar || _guiHidden || _gamepadHideHud)
                return false;
            if (!Context.IsWorldReady || Game1.activeClickableMenu != null)
                return false;

            try
            {
                if (tsarea.Width < 320 || tsarea.Height < 200 || _vpW < 100 || _vpH < 100)
                    return false;

                // Top clearance in normalized screen fraction: sit cleanly below Top Utility Bar when Top Bar is near the top
                bool topBarAtTop = _cfg.ShowTopUtility && !_topBarGroupRect.IsEmpty && _topBarGroupRect.Top < _vpH * 0.28f;
                float topFrac = topBarAtTop
                    ? Math.Max((_topBarGroupRect.Bottom + 8f) / _vpH, 0.105f)
                    : Math.Max(14f / _vpH, 0.032f);
                topFrac = Math.Clamp(topFrac, 0.025f, 0.24f);
                topStartY = tsarea.Top + topFrac * tsarea.Height;

                // Horizontal clearance in normalized screen fraction: clear Vertical Toolbar (left or right) & Notch SafeArea
                Rectangle vtBounds = _verticalToolbar.Bounds;
                float leftFrac;
                float rightLimitFrac = 0.985f;
                if (_cfg.ToolbarSide == 0 && !vtBounds.IsEmpty)
                {
                    leftFrac = (vtBounds.Right + 14f) / _vpW;
                }
                else
                {
                    leftFrac = Math.Max(_safeLeftPx + 14f, 16f) / _vpW;
                    if (_cfg.ToolbarSide == 1 && !vtBounds.IsEmpty)
                        rightLimitFrac = Math.Clamp((vtBounds.Left - 14f) / _vpW, 0.45f, 0.985f);
                }

                leftFrac = Math.Clamp(leftFrac, 0.015f, 0.45f);
                targetX = tsarea.Left + leftFrac * tsarea.Width;
                maxRightX = tsarea.Left + rightLimitFrac * tsarea.Width;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Computes safe top-left coordinates for MineShaft / Skull Cavern / VolcanoDungeon floor numbers
        /// shifted cleanly downward &amp; inward out of iPhone rounded corners (and clear of top utility bar / left vertical toolbar).
        /// </summary>
        public bool TryGetMineFloorSafePosition(Rectangle tsarea, out int targetX, out int targetY)
        {
            targetX = tsarea.Left + 24;
            targetY = tsarea.Top + 64;
            try
            {
                if (tsarea.Width < 320 || tsarea.Height < 200)
                    return false;
                RefreshViewport();
                int vw = Math.Max(320, _vpW);
                int vh = Math.Max(200, _vpH);

                // Safe top margin: push cleanly below iPhone top-left rounded corner (~9.5% of height, min 58px)
                float topFrac = Math.Max(0.095f, 58f / vh);
                bool touchHudVisible = IsMobileModeActive && !_guiHidden && !_gamepadHideHud;
                if (touchHudVisible && _cfg.ShowTopUtility && !_topBarGroupRect.IsEmpty && _topBarGroupRect.Top < vh * 0.28f)
                {
                    float belowTopBar = (_topBarGroupRect.Bottom + 8f) / vh;
                    if (belowTopBar > topFrac)
                        topFrac = belowTopBar;
                }
                topFrac = Math.Clamp(topFrac, 0.085f, 0.24f);

                // Safe left margin: clear iPhone notch/Dynamic Island + rounded corner + left Vertical Toolbar if active
                float leftFrac = Math.Max((_safeLeftPx + 22f) / vw, 0.032f);
                if (touchHudVisible && _cfg.VerticalToolbar && _cfg.ToolbarSide == 0 && !_verticalToolbar.Bounds.IsEmpty)
                {
                    float rightOfTb = (_verticalToolbar.Bounds.Right + 14f) / vw;
                    if (rightOfTb > leftFrac)
                        leftFrac = rightOfTb;
                }
                leftFrac = Math.Clamp(leftFrac, 0.025f, 0.35f);

                targetX = tsarea.Left + (int)Math.Round(leftFrac * tsarea.Width);
                targetY = tsarea.Top + (int)Math.Round(topFrac * tsarea.Height);
                return true;
            }
            catch
            {
                return false;
            }
        }

        public bool IsFishingCastButtonHeld()
        {
            if (!Context.IsWorldReady || Game1.player == null ||
                Game1.activeClickableMenu != null || !CanUseToolInCurrentState() || Game1.dialogueUp || Game1.paused ||
                Game1.currentMinigame != null || _editMode || _saveMenuOpen || _guiHidden)
                return false;

            var ext = ModEntry.ExternalInput;
            if (ext != null && ext.IsExternalDeviceActive)
            {
                if (ext.IsPhysicalGamepadActive && ext.CurrentGamePadState.Buttons.X == ButtonState.Pressed)
                    return true;
                if (ext.IsExternalMouseActive && ext.CurrentMouseState.LeftButton == ButtonState.Pressed)
                    return true;
                if (ext.HasPhysicalKeysPressed)
                {
                    var pk = ext.PhysicalKeys;
                    for (int i = 0; i < pk.Count; i++)
                    {
                        if (pk[i] == Keys.C || pk[i] == Keys.Space)
                            return true;
                    }
                }
            }

            if (IsMobileModeActive)
            {
                if (_toolPressed || _tapChargingTool)
                    return true;
                if (_gamepadHideHud && _hasPhysicalGamePadState && _lastPhysicalGamePadState.Buttons.X == ButtonState.Pressed)
                    return true;
                return false;
            }

            // VirtualGamepad mode (handled directly by SDViOSTouchControls.TouchVirtualPad)
            if (_lastPadObj != null)
            {
                var br = EnsureBridge(_lastPadObj);
                if (br != null && br.GetButtonX(_lastPadObj))
                    return true;
            }
            return false;
        }

        public void ResetGameplayState()
        {
            _joyTouchId = -1;
            _joyActivated = false;
            _toolTouchId = -1;
            _interactTouchId = -1;
            _toolPressed = false;
            _prevToolPressed = false;
            _suppressToolUntilRelease = false;
            _interactPressed = false;
            _prevInteractPressed = false;
            _suppressActUntilRelease = false;
            _actionPulseXFrames = 0;
            _actionPulseAFrames = 0;
            _holdSweepCooldown = 0;
            _warpPushStartHudCount = 0;
            _pinching = false;
            _pinchPending = false;
            _pinchIdA = -1;
            _pinchIdB = -1;
            _furnDragTouchId = -1;
            _furnPreviewActive = false;
            _furnPreviewItem = null;
            _furnDragMoved = false;
            _tapFurnPickupDone = false;
            _tapTouchId = -1;
            _holdWalking = false;
            _tapChargingTool = false;
            _tapHoldSwinging = false;
            _tapHoldCooldown = 0;
            _tapPressIntentComputed = false;
            _smoothedStick = Vector2.Zero;
            _hystAxisX = 0;
            _hystAxisY = 0;
            _slingshotTouchId = -1;
            _toolbarTouchId = -1;
            _toolbarTappedSlot = -1;
            _toolbarSwiped = false;
            _verticalToolbar.ResetTouch();
            _targetedSwingActive = false;
            _unstickHoldTicks = 0;
            _unstickStillTicks = 0;
            _fishBendTouchId = -1;
            _fishBendX = 0f;
            _hideTapTouchId = -1;
            _minigamePad.Reset();
            ClearPath();
        }

        private static IClickableMenu GetTopmostMenu(IClickableMenu root)
        {
            IClickableMenu cur = root;
            if (cur is TitleMenu && TitleMenu.subMenu != null)
                cur = TitleMenu.subMenu;
            int guard = 0;
            while (cur != null && guard++ < 8)
            {
                IClickableMenu child = null;
                try { child = cur.GetChildMenu(); } catch { }
                if (child == null) break;
                cur = child;
            }
            return cur;
        }

        private static bool IsThirdPartyModMenu(IClickableMenu menu)
        {
            if (menu == null) return false;
            try { return menu.GetType().Assembly != typeof(Game1).Assembly; } catch { return false; }
        }

        public static bool IsSkippableCutsceneActive()
        {
            if (!Game1.eventUp) return false;
            if (Game1.activeClickableMenu != null && !(Game1.activeClickableMenu is DialogueBox))
                return false;
            try
            {
                var ev = Game1.CurrentEvent;
                return ev != null && ev.skippable && !ev.skipped && !ev.isFestival;
            }
            catch { return false; }
        }

        private static void ExecuteCutsceneSkip()
        {
            try
            {
                var ev = Game1.CurrentEvent;
                if (ev != null && ev.skippable && !ev.skipped)
                {
                    ev.skipped = true;
                    ev.skipEvent();
                    Game1.freezeControls = false;
                }
            }
            catch { }
            try { Game1.playSound("bigDeSelect"); } catch { }
        }

        public bool TryHandleSkipCutsceneTap(object pad, TouchCollection touches)
        {
            if (!IsSkippableCutsceneActive() || touches.Count == 0 || !RefreshViewport())
                return false;
            ComputeLayout();
            for (int i = 0; i < touches.Count; i++)
            {
                TouchLocation tl = touches[i];
                if (tl.State == TouchLocationState.Pressed)
                {
                    Vector2 vp = MapRawToViewport(tl.Position);
                    if (_btnSkipEventRect.Contains((int)vp.X, (int)vp.Y))
                    {
                        ExecuteCutsceneSkip();
                        _ctxTouchId = tl.Id;
                        ResetMenuTapState();
                        ApplyToPad(pad, Vector2.Zero, false, false, false);
                        return true;
                    }
                }
            }
            return false;
        }

        private void SyncCustomUiTheme()
        {
            PixelUi.GlobalOpacity = _cfg.PixelOpacity;
            PixelUi.HudStyle = _cfg.HudStyle;
            PixelUi.HudColor = _cfg.HudColorParsed;
            PixelUi.HudOpacity = _cfg.HudOpacity;
            PixelUi.PcKeyStyle = _cfg.EffectivePcKeyStyle;
            PixelUi.PcKeyColor = _cfg.EffectivePcKeyColorParsed;
            PixelUi.PcKeyOpacity = _cfg.EffectivePcKeyOpacity;
        }

        public void DrawSkipCutsceneButtonOnly(object pad, SpriteBatch sb)
        {
            if (sb == null || sb.GraphicsDevice == null || !IsSkippableCutsceneActive())
                return;
            EnsureTextures(sb.GraphicsDevice);
            if (!RefreshViewport()) return;
            ComputeLayout();
            SyncCustomUiTheme();
            PixelUi.DrawPixelPill(sb, _pixel, EnsureBridge(pad), _btnSkipEventRect, "SKIP", PixelRole.Special, false, _vpH, -1, 0.96f);
        }

        public void PollPureGamepadKeyboardOnly(object pad, GameTime gameTime)
        {
            var br = EnsureBridge(pad);
            br?.CloseHotkeyDrawer(pad);
            IClickableMenu rawMenu = Game1.activeClickableMenu;
            if (rawMenu == null)
            {
                if (_nativeKbActive)
                    PollNativeKeyboardResult(pad, br);
                _lastKbSubscriber = null;
                return;
            }
            if (PollNativeKeyboardResult(pad, br))
                return;

            IClickableMenu topMenu = GetTopmostMenu(rawMenu);
            if ((topMenu is CharacterCustomization || topMenu is NumberSelectionMenu) && RefreshViewport())
            {
                TouchCollection touches = TouchPanel.GetState();
                for (int i = 0; i < touches.Count; i++)
                {
                    if (touches[i].State == TouchLocationState.Pressed)
                    {
                        Point ui = ViewportToUi(MapRawToViewport(touches[i].Position));
                        if ((topMenu is CharacterCustomization cc && TryTapCharacterCustomizationTextBox(pad, br, cc, ui)) ||
                            (topMenu is NumberSelectionMenu nsm && TryTapNumberSelectionTextBox(pad, br, nsm, ui)))
                            return;
                    }
                }
            }
            PollAutoKeyboard(pad, br, topMenu);
        }

        private void ClearCustomButtonTouches()
        {
            _customBtnTouchIds.Clear();
            _customBtnsHeldNow.Clear();
        }

        private void TickCustomButtonPulses()
        {
            if (_customBtnPulseFrames.Count == 0)
                return;
            // Decrement remaining pulse frames cleanly without allocating per frame
            for (int i = 0; i < _cfg.CustomKeys.Count; i++)
            {
                int id = _cfg.CustomKeys[i].Id;
                if (_customBtnPulseFrames.TryGetValue(id, out int rem) && rem > 0)
                    _customBtnPulseFrames[id] = rem - 1;
            }
        }

        private void ClearPath()
        {
            _path = null;
            _pathIdx = 0;
            _hasTargetTile = false;
            _pendingIntent = default;
            _hasPendingWarp = false;
            _warpPushFrames = 0;
            _stuckFrames = 0;
        }

        private bool IsInventoryContextMenu(IClickableMenu topMenu)
        {
            if (topMenu == null || IsThirdPartyModMenu(topMenu))
                return false;
            return topMenu is GameMenu || topMenu is ItemGrabMenu || topMenu is ShopMenu || topMenu is JunimoNoteMenu;
        }

        private bool IsTextInputMenu(IClickableMenu topMenu)
        {
            if (topMenu is NamingMenu || topMenu is TitleTextInputMenu || topMenu is CharacterCustomization || topMenu is NumberSelectionMenu)
                return true;
            if (Game1.keyboardDispatcher != null && Game1.keyboardDispatcher.Subscriber != null)
                return true;
            return false;
        }

        private static Furniture GetHeldRotatableFurniture()
        {
            if (Game1.player?.ActiveObject is Furniture f && f.rotations != null && f.rotations.Value > 1)
                return f;
            return null;
        }

        private static bool LocationHasAnyMonster(GameLocation loc)
        {
            if (loc?.characters == null) return false;
            for (int i = 0; i < loc.characters.Count; i++)
            {
                if (loc.characters[i] is StardewValley.Monsters.Monster)
                    return true;
            }
            return false;
        }

        private MeleeWeapon GetHeldSpecialWeapon()
        {
            if (!_cfg.ShowSpecButton || Game1.player?.CurrentTool is not MeleeWeapon mw || mw.isScythe())
                return null;

            var loc = Game1.currentLocation;
            bool combatCtx = (EffectiveMode == MobileControlMode.TapToMove || EffectiveMode == MobileControlMode.TapAndJoystick) ||
                             loc is MineShaft ||
                             loc is VolcanoDungeon ||
                             loc is SlimeHutch ||
                             loc is Woods ||
                             loc is BugLand ||
                             LocationHasAnyMonster(loc);
            return combatCtx ? mw : null;
        }

        private static bool IsWeaponSpecialOnCooldown(MeleeWeapon mw)
        {
            if (mw == null) return true;
            if (mw.isOnSpecial) return true;
            if (mw.type.Value == MeleeWeapon.dagger) return MeleeWeapon.daggerCooldown > 0;
            if (mw.type.Value == MeleeWeapon.club) return MeleeWeapon.clubCooldown > 0;
            return MeleeWeapon.defenseCooldown > 0;
        }

        private void RestoreOverlayPause()
        {
            if (!_overlayPausedGame) return;
            _overlayPausedGame = false;
            if (!Context.IsWorldReady) return;
            Game1.paused = _priorPausedBeforeOverlay;
            try { GameRunner.instance?.ResetElapsedTime(); } catch { }
        }

        private void UpdateOverlayPauseState(bool nativeGardenOpen)
        {
            if (!Context.IsWorldReady)
            {
                _overlayPausedGame = false;
                return;
            }
            bool wantOverlayPause = !Context.IsMultiplayer && (nativeGardenOpen || _editMode || _saveMenuOpen);
            if (wantOverlayPause)
            {
                if (!_overlayPausedGame)
                {
                    _priorPausedBeforeOverlay = Game1.paused;
                    _overlayPausedGame = true;
                }
                Game1.paused = true;
            }
            else
                RestoreOverlayPause();
        }

        public void OnUpdateTickedGlobal()
        {
            _cfg.PollReload();
            if (RefreshViewport() && (_cfg.Revision != _layoutCfgRev || _vpW != _layoutVpW || _vpH != _layoutVpH))
            {
                ComputeLayout(force: true);
            }
            PollPendingEditLayoutFlag();
            ApplyLiveUiScaleAndWeather();
            try { _lanCoop.TickGlobal(); } catch { }

            if (Context.IsWorldReady)
            {
                if (_worldReadyTicks < 300) _worldReadyTicks++;
            }
            else
            {
                _worldReadyTicks = 0;
            }

            // 1. Auto-Pause when user pulls Notification/Control Center or switches app (singleplayer only, skips first 3s after world load!)
            // ALWAYS consume the flag even when disabled so turning AutoPause back ON later never triggers a stale pause!
            bool hasPauseFlag = _cfg.ConsumePauseFlag();
            if (_cfg.AutoPauseOnBackground && hasPauseFlag)
            {
                if (_worldReadyTicks >= 180 && Context.IsWorldReady && !Context.IsMultiplayer &&
                    Game1.activeClickableMenu == null && !Game1.paused && !Game1.eventUp &&
                    Game1.currentMinigame == null && !_editMode && !_saveMenuOpen)
                {
                    try { Game1.activeClickableMenu = new GameMenu(false); } catch { }
                }
            }

            // 2. Optional light iOS Haptic tap on fish bite edge (FishingRod.isNibbling false -> true)
            bool nibblingNow = Context.IsWorldReady && Game1.player?.CurrentTool is FishingRod fr && fr.isNibbling;
            if (nibblingNow && !_wasFishNibbling && _cfg.FishingHaptic)
                _cfg.TriggerFishBiteHaptic();
            _wasFishNibbling = nibblingNow;

            // 3. Vertical Scrollable Toolbar visibility sync & HIDE GUI cleanup on Menu / Cutscene / Return to Title!
            if (Context.IsWorldReady)
            {
                if (_guiHidden && (Game1.activeClickableMenu != null || IsBlockingCutsceneActive() || Game1.currentMinigame != null))
                    SetGuiHidden(false);
                _verticalToolbar.SyncHorizontalToolbarVisibility(IsMobileModeActive && ((_cfg.VerticalToolbar && (!_gamepadHideHud || _editMode)) || _guiHidden));
            }
            else
            {
                SetGuiHidden(false);
                _inCombatAutoSwitched = false;
                _combatManualOverrideLoc = null;
                _gamepadHideHud = false;
                _hasPhysicalGamePadState = false;
                _verticalToolbar.ClearCachedToolbar();
            }

            // 4. Safe Area Notch/Dynamic Island padding for DayTimeMoneyBox (live bidirectional!)
            ApplySafeAreaToDayTimeMoneyBox();

            // 4b. Sync In-Game Menu FPS preference (60 FPS default vs 30 FPS battery saver) + Native Mod Garden 60/120 FPS pause bridge
            _bridge?.SyncMenuFrameThrottling(_cfg.MenuFps30);
            ModEntry.SyncNativeMultiplayerFlag(Context.IsMultiplayer);
            bool nativeGardenOpen = ModEntry.IsNativeGardenOpen();
            UpdateOverlayPauseState(nativeGardenOpen);
            if (nativeGardenOpen)
            {
                // In Multiplayer Co-op the CADisplayLink keeps ticking for network sync; suppress hidden OpenGL draw behind Mod Garden!
                try { GameRunner.instance?.SuppressDraw(); } catch { }
                _wasNativeGardenOpen = true;
                return;
            }
            int curResumeSeq = ModEntry.GetNativeGardenResumeSeq();
            if (_wasNativeGardenOpen || curResumeSeq != _lastNativeGardenResumeSeq)
            {
                _wasNativeGardenOpen = false;
                _lastNativeGardenResumeSeq = curResumeSeq;
                try { GameRunner.instance?.ResetElapsedTime(); } catch { }
            }

            // 5. Optional Battery Saver FPS render cap (1 = 30 FPS [draw 1/2], 2 = 45 FPS [draw 3/4]; preserves 100% 60Hz logic speed; auto-suspends for Fishing/minigames/fades!)
            bool fishingCastAnim = Context.IsWorldReady && Game1.player?.CurrentTool is FishingRod frCast && (frCast.isTimingCast || frCast.isCasting);
            bool menuAlreadyAt30 = _cfg.MenuFps30 && Game1.activeClickableMenu != null && !(Game1.activeClickableMenu is BobberBar);
            int ecoMode = _cfg.BatterySaverFpsMode;
            if (ecoMode > 0 &&
                !menuAlreadyAt30 &&
                !_editMode && !_saveMenuOpen &&
                !fishingCastAnim &&
                Game1.currentMinigame == null &&
                !(Game1.activeClickableMenu is BobberBar) &&
                !Game1.fadeToBlack)
            {
                _saverFrameCounter++;
                bool skipDraw = (ecoMode == 1)
                    ? ((_saverFrameCounter & 1) == 1)
                    : ((_saverFrameCounter & 3) == 0); // 45 FPS: skip 1 of every 4 render frames (draws 3/4 = 45 FPS)
                if (skipDraw)
                {
                    try { GameRunner.instance?.SuppressDraw(); } catch { }
                }
            }
            else
            {
                _saverFrameCounter = 0;
            }
        }

        internal void ApplySafeAreaToDayTimeMoneyBox(DayTimeMoneyBox targetDt = null, bool force = false)
        {
            var dt = targetDt ?? Game1.dayTimeMoneyBox;
            if (!Context.IsWorldReady || dt == null || _vpW <= 0)
                return;
            int rightPadVp = ComputeSafeRightPx();
            if (IsMobileModeActive && _cfg.VerticalToolbar && _cfg.ToolbarSide == 1 && !_guiHidden && _verticalToolbar.Bounds.Width > 0)
            {
                int tbRightNeed = (_vpW - _verticalToolbar.Bounds.Left) + 10;
                if (tbRightNeed > rightPadVp) rightPadVp = tbRightNeed;
            }
            if (rightPadVp == 0 && _lastAppliedSafeRightPad == 0 && !force)
                return;
            try
            {
                int uiW = Game1.uiViewport.Width;
                if (uiW <= 0) return;
                float padUi = rightPadVp * (uiW / (float)_vpW);
                float targetX = Math.Max(0f, uiW - 300f - padUi);
                if (force || rightPadVp != _lastAppliedSafeRightPad || Math.Abs(dt.position.X - targetX) > 0.5f)
                {
                    int dx = (int)Math.Round(targetX - dt.position.X);
                    dt.position.X = targetX;
                    dt.xPositionOnScreen = (int)Math.Round(targetX);
                    if (dx != 0)
                    {
                        if (dt.questButton != null)
                            dt.questButton.bounds = new Rectangle(dt.questButton.bounds.X + dx, dt.questButton.bounds.Y, dt.questButton.bounds.Width, dt.questButton.bounds.Height);
                        if (dt.zoomInButton != null)
                            dt.zoomInButton.bounds = new Rectangle(dt.zoomInButton.bounds.X + dx, dt.zoomInButton.bounds.Y, dt.zoomInButton.bounds.Width, dt.zoomInButton.bounds.Height);
                        if (dt.zoomOutButton != null)
                            dt.zoomOutButton.bounds = new Rectangle(dt.zoomOutButton.bounds.X + dx, dt.zoomOutButton.bounds.Y, dt.zoomOutButton.bounds.Width, dt.zoomOutButton.bounds.Height);
                    }
                    _lastAppliedSafeRightPad = rightPadVp;
                }
            }
            catch { }
        }

        private int ComputeSafeLeftPx()
        {
            if (_cfg.SafePaddingPx >= 0) return _cfg.SafePaddingPx;
            return (int)Math.Round(_cfg.NativeSafeLeftFrac * _vpW);
        }

        private int ComputeSafeRightPx()
        {
            if (_cfg.SafePaddingPx >= 0) return _cfg.SafePaddingPx;
            return (int)Math.Round(_cfg.NativeSafeRightFrac * _vpW);
        }

        private int ComputeSafeTopPx()
        {
            return (int)Math.Round(_cfg.NativeSafeTopFrac * _vpH);
        }

        private int ComputeSafeBottomPx()
        {
            return (int)Math.Round(_cfg.NativeSafeBottomFrac * _vpH);
        }

        private void CycleControlMode(double nowSec)
        {
            MobileControlMode cur = EffectiveMode;
            MobileControlMode next = cur switch
            {
                MobileControlMode.InvisibleJoystick2Btn => MobileControlMode.VisibleJoystick2Btn,
                MobileControlMode.VisibleJoystick2Btn => MobileControlMode.TapToMove,
                MobileControlMode.TapToMove => MobileControlMode.TapAndJoystick,
                _ => MobileControlMode.InvisibleJoystick2Btn
            };
            _cfg.Mode = next;
            if (next == MobileControlMode.TapToMove)
                _cfg.AutoTool = true;
            else if ((cur == MobileControlMode.TapToMove || cur == MobileControlMode.TapAndJoystick) &&
                     (next == MobileControlMode.InvisibleJoystick2Btn || next == MobileControlMode.VisibleJoystick2Btn))
                _cfg.AutoTool = false;
            _inCombatAutoSwitched = false;
            _combatManualOverrideLoc = Game1.currentLocation?.NameOrUniqueName;
            _cfg.Save();
            string name = next switch
            {
                MobileControlMode.InvisibleJoystick2Btn => GardenLang.L("INVISIBLE", "VO HINH"),
                MobileControlMode.VisibleJoystick2Btn => GardenLang.L("2 BUTTONS", "2 NUT"),
                MobileControlMode.TapToMove => GardenLang.L("TAP TO MOVE", "CHAM DI"),
                _ => GardenLang.L("HYBRID", "KET HOP")
            };
            ShowSaveToast(GardenLang.L("CONTROLS: ", "DIEU KHIEN: ") + name, nowSec);
            try { Game1.playSound("smallSelect"); } catch { }
        }

        private void UpdateAutoCombatMode(double nowSec)
        {
            if (!_cfg.AutoCombatMode)
            {
                if (_inCombatAutoSwitched)
                {
                    _inCombatAutoSwitched = false;
                    ShowSaveToast(GardenLang.L("PREVIOUS MODE", "CHE DO CU"), nowSec);
                }
                _combatManualOverrideLoc = null;
                return;
            }
            string curLoc = Game1.currentLocation?.NameOrUniqueName;
            bool isDungeon = Game1.currentLocation is MineShaft || Game1.currentLocation is VolcanoDungeon;
            if (!isDungeon)
            {
                _combatManualOverrideLoc = null;
                if (_inCombatAutoSwitched)
                {
                    _inCombatAutoSwitched = false;
                    ShowSaveToast(GardenLang.L("OUTSIDE: PREVIOUS MODE", "RA NGOAI: CHE DO CU"), nowSec);
                }
                return;
            }

            // Inside MineShaft / VolcanoDungeon: keep runtime Joystick override active (immune to _cfg.Reload()!)
            if (!_inCombatAutoSwitched && _cfg.Mode == MobileControlMode.TapToMove &&
                !string.Equals(_combatManualOverrideLoc, curLoc, StringComparison.Ordinal))
            {
                _inCombatAutoSwitched = true;
                ShowSaveToast(GardenLang.L("MINES: AUTO JOYSTICK", "VAO MO: TU DONG JOYSTICK"), nowSec);
            }
        }

        private bool TryReadPhysicalGamePad(out GamePadState gs)
        {
            gs = default;
            if (GamePadPlatformGetStateMethod == null)
                return false;
            try
            {
                object res = GamePadPlatformGetStateMethod.Invoke(null, GamePadPlatformArgs);
                if (res is GamePadState state && state.IsConnected)
                {
                    gs = state;
                    return true;
                }
            }
            catch { }
            return false;
        }

        public void OnExternalInputModeChanged(ExternalInputMode mode)
        {
            double nowSec = Environment.TickCount64 / 1000.0;
            if (mode == ExternalInputMode.Gamepad)
            {
                ResetGameplayState();
                _gamepadHideHud = _cfg.AutoHideOnGamepad && !_editMode && !_saveMenuOpen;
                ShowSaveToast(GardenLang.L("EXTERNAL GAMEPAD (FULL)", "TAY CAM NGOAI (FULL)"), nowSec);
            }
            else if (mode == ExternalInputMode.KeyboardMouse)
            {
                ResetGameplayState();
                _gamepadHideHud = _cfg.AutoHideOnGamepad && !_editMode && !_saveMenuOpen;
                ShowSaveToast(GardenLang.L("EXTERNAL KEYBOARD / MOUSE", "BAN PHIM / CHUOT NGOAI"), nowSec);
            }
            else
            {
                _gamepadHideHud = false;
            }
        }

        private void PollGamepadAutoHide(int touchCount)
        {
            var ext = ModEntry.ExternalInput;
            if (ext != null)
            {
                ext.PollFrame(touchCount, allowMenuStep: false);
                _hasPhysicalGamePadState = ext.IsPhysicalGamepadActive;
                if (_hasPhysicalGamePadState)
                    _lastPhysicalGamePadState = ext.CurrentGamePadState;
                _gamepadHideHud = _cfg.AutoHideOnGamepad && ext.IsExternalDeviceActive && touchCount == 0 && !_editMode && !_saveMenuOpen;
                return;
            }

            if (!_cfg.AutoHideOnGamepad)
            {
                _gamepadHideHud = false;
                _hasPhysicalGamePadState = false;
                return;
            }
            if (touchCount > 0)
            {
                _gamepadHideHud = false;
                _hasPhysicalGamePadState = false;
                return;
            }
            // Poll every frame while physical controller is actively driving gameplay; every 10 frames while idle
            if (!_gamepadHideHud && ++_gamepadPollCounter < 10)
                return;
            _gamepadPollCounter = 0;

            if (!TryReadPhysicalGamePad(out GamePadState gs))
            {
                _gamepadHideHud = false;
                _hasPhysicalGamePadState = false;
                return;
            }

            _lastPhysicalGamePadState = gs;
            _hasPhysicalGamePadState = true;
            bool used =
                gs.ThumbSticks.Left.LengthSquared() > 0.08f ||
                gs.ThumbSticks.Right.LengthSquared() > 0.08f ||
                gs.Triggers.Left > 0.2f || gs.Triggers.Right > 0.2f ||
                gs.Buttons.A == ButtonState.Pressed || gs.Buttons.B == ButtonState.Pressed ||
                gs.Buttons.X == ButtonState.Pressed || gs.Buttons.Y == ButtonState.Pressed ||
                gs.Buttons.LeftShoulder == ButtonState.Pressed || gs.Buttons.RightShoulder == ButtonState.Pressed ||
                gs.Buttons.Start == ButtonState.Pressed ||
                gs.DPad.Up == ButtonState.Pressed || gs.DPad.Down == ButtonState.Pressed ||
                gs.DPad.Left == ButtonState.Pressed || gs.DPad.Right == ButtonState.Pressed;
            if (used)
                _gamepadHideHud = true;
        }

        private static bool IsEscOnlyMenu(IClickableMenu menu)
        {
            if (menu == null) return false;
            if (menu is DialogueBox || menu is LetterViewerMenu || menu is BobberBar || menu is TitleMenu || menu is EmoteMenu)
                return false;
            // Never show ESC during end-of-day saving/shipping, multiplayer ready checks, or compulsory naming dialogs
            if (menu is SaveGameMenu || menu is ShippingMenu || menu is ReadyCheckDialog || menu is NamingMenu)
                return false;
            // Never show ESC over a Level 5/10 profession chooser (prevents accidentally skipping professions!)
            if (menu is LevelUpMenu lum && lum.isProfessionChooser)
                return false;
            // Show top-left ESC pill on ALL PC/Mod menus (GMCM, CJB, Lookup Anything, Forge, Tailoring, Museum, Carpenter, QuestLog, etc.)!
            return true;
        }

        private static bool ShouldAutoFitTallMenu(IClickableMenu menu)
        {
            if (menu == null) return false;
            if (menu is DialogueBox || menu is BobberBar || menu is EmoteMenu ||
                menu is ConfirmationDialog || menu is NamingMenu)
                return false;
            return true;
        }

        private float ComputeSafeMenuMaxUiScale()
        {
            try
            {
                var pp = Game1.graphics?.GraphicsDevice?.PresentationParameters;
                int bbW = pp != null ? pp.BackBufferWidth : _vpW;
                int bbH = pp != null ? pp.BackBufferHeight : _vpH;
                if (bbW < 320 || bbH < 240)
                    return 1.35f;
                // Tall PC menus (GameMenu, ShopMenu, ItemGrabMenu, CJB, GMCM) need ~610px height & ~940px width in UI space
                // so the top tabs, bottom inventory row, and close 'X' button never clip off-screen!
                float maxByH = bbH / 610f;
                float maxByW = bbW / 940f;
                float raw = Math.Min(maxByH, maxByW);
                float stepped = (float)Math.Floor(raw * 20f) / 20f;
                return Math.Clamp(stepped, 1.00f, 2.00f);
            }
            catch
            {
                return 1.35f;
            }
        }

        private void ApplyLiveUiScaleAndWeather()
        {
            if (Game1.options != null)
            {
                if (_cfg.UiScaleOverride >= 0.75f)
                {
                    if (!_appliedUiScaleOverride)
                    {
                        _origDesiredUiScale = Game1.options.desiredUIScale > 0.1f ? Game1.options.desiredUIScale : 1.0f;
                        _appliedUiScaleOverride = true;
                    }
                    // Smart Auto-Fit Mode:
                    // Keep HUD, clock, energy/health bars, toolbar & DialogueBox at full user scale (up to 200%),
                    // and smoothly fit tall PC/Mod menus (Inventory, Shops, Chests, CJB, GMCM) to screen height!
                    bool canAdjustNow = Game1.gameMode == 3 && !Game1.eventUp && !Game1.isWarping && Game1.currentMinigame == null;
                    if (canAdjustNow)
                    {
                        float targetScale = _cfg.UiScaleOverride;
                        if (targetScale > 1.0f && ShouldAutoFitTallMenu(Game1.activeClickableMenu))
                        {
                            float safeMenuMax = ComputeSafeMenuMaxUiScale();
                            if (targetScale > safeMenuMax)
                                targetScale = safeMenuMax;
                        }
                        if (Math.Abs(Game1.options.desiredUIScale - targetScale) > 0.01f)
                            Game1.options.desiredUIScale = targetScale;
                    }
                }
                else if (_appliedUiScaleOverride)
                {
                    _appliedUiScaleOverride = false;
                    if (Math.Abs(Game1.options.desiredUIScale - _origDesiredUiScale) > 0.01f)
                        Game1.options.desiredUIScale = _origDesiredUiScale;
                }
                if (IsMobileModeActive && Game1.options.alwaysShowToolHitLocation != _cfg.ShowToolHitLocation)
                    Game1.options.alwaysShowToolHitLocation = _cfg.ShowToolHitLocation;
            }

            if (_cfg.ReduceWeather && ++_weatherTickCounter >= 30)
            {
                _weatherTickCounter = 0;
                try
                {
                    var dw = Game1.debrisWeather;
                    if (dw != null && dw.Count > 24)
                        dw.RemoveRange(24, dw.Count - 24);
                }
                catch { }
            }
        }

        /// <summary>
        /// Zero-Harmony iOS cursor hiding + Mobile green/red placement tile synchronization.
        /// Called right before Game1.drawMouseCursor() (RenderSteps.HUD) and during ticks.
        /// - Hides PC software cursor in gameplay & all menus unless an external Bluetooth mouse is moving.
        /// - Anchors native green/red placement tiles (seeds, saplings, fertilizers, craftables, furniture)
        ///   to Game1.player.GetGrabTile() instead of stale PC mouse coordinates!
        /// </summary>
        public void ApplyMobileCursorAndPlacementState(bool externalMouseActive, bool externalGamepadActive = false, bool rightStickCursorActive = false)
        {
            if (Game1.options == null)
                return;

            if (externalMouseActive)
            {
                if (Game1.options.hardwareCursor)
                    Game1.options.hardwareCursor = false;
                return;
            }

            // Keep native Stardew green/red placement tile bounds active for seeds/saplings/fertilizers/placeables!
            // Suppress vanilla grab-tile furniture ghost while our direct drag-and-drop room preview is active (no double ghost!).
            bool showNativePlacement = !_furnPreviewActive;
            if (Game1.options.showPlacementTileForGamepad != showNativePlacement)
                Game1.options.showPlacementTileForGamepad = showNativePlacement;

            if (externalGamepadActive && _cfg.ShowGamepadCursor)
            {
                if (Game1.activeClickableMenu != null)
                {
                    if (Game1.options.hardwareCursor)
                        Game1.options.hardwareCursor = false;
                    Game1.mouseCursorTransparency = 1f;
                    Game1.wasMouseVisibleThisFrame = true;
                    return;
                }
                if (rightStickCursorActive || Game1.timerUntilMouseFade > 0)
                {
                    if (Game1.options.hardwareCursor)
                        Game1.options.hardwareCursor = false;
                    return;
                }
            }

            // Hide software cursor sprite across gameplay (Game1.drawMouseCursor) AND all menus (IClickableMenu.drawMouse)
            if (!Game1.options.hardwareCursor)
                Game1.options.hardwareCursor = true;

            // Zero cursor transparency before Game1.drawMouseCursor() so wasMouseVisibleThisFrame == false ->
            // Game1.IsPerformingMousePlacement() == false -> GetPlacementGrabTile() uses Farmer.GetGrabTile()!
            if (Game1.activeClickableMenu == null && Game1.currentMinigame == null)
                Game1.mouseCursorTransparency = 0f;
        }

        private bool IsTouchOnHudControl(Vector2 vp, Point vpPt)
        {
            if (_cfg.ShowTopUtility && !_topBarGroupRect.IsEmpty && _topBarGroupRect.Contains(vpPt))
                return true;
            if (_cfg.VerticalToolbar && _verticalToolbar.Bounds.Width > 0 && _verticalToolbar.Bounds.Contains(vpPt))
                return true;
            if (!_btnToolbarRowRect.IsEmpty && _btnToolbarRowRect.Contains(vpPt))
                return true;
            if (GetHeldRotatableFurniture() != null && !_btnRotateRect.IsEmpty && _btnRotateRect.Contains(vpPt))
                return true;
            if (_furnPreviewActive &&
                ((!_btnFurnPlaceRect.IsEmpty && _btnFurnPlaceRect.Contains(vpPt)) ||
                 (!_btnFurnCancelRect.IsEmpty && _btnFurnCancelRect.Contains(vpPt))))
                return true;
            if (GetHeldSpecialWeapon() != null && !_btnSpecRect.IsEmpty && _btnSpecRect.Contains(vpPt))
                return true;

            for (int k = 0; k < _cfg.CustomKeys.Count; k++)
            {
                if (GetCustomKeyRect(_cfg.CustomKeys[k]).Contains(vpPt))
                    return true;
            }

            // Horizontal PC Toolbar (generous +10px padding so thumb taps near slot edges never trigger pinch-zoom!)
            if (!_cfg.VerticalToolbar && TryGetToolbarViewportBounds(out Rectangle tbVp))
            {
                Rectangle paddedTb = new Rectangle(tbVp.X - 10, tbVp.Y - 10, tbVp.Width + 20, tbVp.Height + 20);
                if (paddedTb.Contains(vpPt))
                    return true;
            }

            // DayTimeMoneyBox (clock / quest journal button)
            if (Game1.onScreenMenus != null)
            {
                Point uiPt = ViewportToUi(vp);
                for (int i = 0; i < Game1.onScreenMenus.Count; i++)
                {
                    if (Game1.onScreenMenus[i] is DayTimeMoneyBox dt && dt.isWithinBounds(uiPt.X, uiPt.Y))
                        return true;
                }
            }

            return false;
        }

        public void UpdateGameplay(object pad, GameTime gameTime)
        {
            _menuPadNeutralized = false;
            _invShop.Reset();
            if (_wasInMenu || EffectiveMode != _lastModeSeen)
            {
                _wasInMenu = false;
                _lastModeSeen = EffectiveMode;
                ResetGameplayState();
            }
            MaintainTargetedToolSwing();
            var br = EnsureBridge(pad);
            if (!_loggedFirstIntercept)
            {
                _loggedFirstIntercept = true;
                _monitor?.Log($"[MobileControls] LIVE INTERCEPT ACTIVE on {pad.GetType().Assembly.GetName().Name} (Mode={_cfg.Mode}, CustomKeys={_cfg.CustomKeys.Count})", LogLevel.Info);
            }

            br?.SyncMenuBarConfig(pad);

            if (!RefreshViewport())
                return;
            ComputeLayout();

            // ---- Dedicated Interactive Edit Layout Mode ----
            if (_editMode)
            {
                ClearCustomButtonTouches();
                UpdateEditLayoutTouches(TouchPanel.GetState());
                ApplyToPad(pad, Vector2.Zero, false, false, false);
                return;
            }

            // ---- Dedicated Stardew-Pixel Multi-Slot Save Menu Modal ----
            if (_saveMenuOpen)
            {
                ClearCustomButtonTouches();
                ResetGameplayState();
                double smNow = gameTime != null ? gameTime.TotalGameTime.TotalSeconds : Environment.TickCount64 / 1000.0;
                UpdateSaveMenuTouches(pad, br, TouchPanel.GetState(), smNow);
                ApplyToPad(pad, Vector2.Zero, false, false, false);
                return;
            }

            // ---- Dedicated Auto Arcade Pad for PC Minigames (Prairie King, Junimo Kart, Crane Game, Fair Slingshot/Fishing, Pirate Darts) ----
            var arcadeKind = MobileMinigamePad.DetectCurrentArcadeMinigame();
            if (arcadeKind != MobileMinigamePad.ArcadeKind.None)
            {
                // C4 fix: Only clear gameplay/minigame state ONCE on entry — NEVER call ResetGameplayState() every frame
                // (calling it every frame wiped _minigamePad's active joystick/aim/shoot touch IDs 60 times/sec!).
                if (!_wasInArcadeMinigame)
                {
                    _wasInArcadeMinigame = true;
                    ClearCustomButtonTouches();
                    ResetGameplayState();
                }
                TouchCollection mgTouches = TouchPanel.GetState();
                int activeMgTouches = CountActiveTouches(mgTouches);
                PollGamepadAutoHide(activeMgTouches);
                if (ModEntry.ExternalInput != null && ModEntry.ExternalInput.IsExternalDeviceActive && activeMgTouches == 0)
                {
                    _minigamePad.Reset();
                    br?.ResetVirtualPad(pad);
                    return;
                }
                // Bug #23 + #GL-8EGRNH: Align Update hit-testing viewport with Display.Rendered (uiScreen) when UIScale != 1.0!
                int mgVpW = _lastMinigameDrawVpW > 0 ? _lastMinigameDrawVpW : _vpW;
                int mgVpH = _lastMinigameDrawVpH > 0 ? _lastMinigameDrawVpH : _vpH;
                Func<Vector2, Vector2> mgRawToVp = (_rawW > 0 && _rawH > 0 && mgVpW > 0 && mgVpH > 0)
                    ? (raw => new Vector2(raw.X / _rawW * mgVpW, raw.Y / _rawH * mgVpH))
                    : _fnRawToVp;
                int mgSafeL = _lastMinigameDrawVpW > 0 ? _lastMinigameSafeL : ComputeSafeLeftPx();
                int mgSafeT = _lastMinigameDrawVpW > 0 ? _lastMinigameSafeT : ComputeSafeTopPx();
                int mgSafeR = _lastMinigameDrawVpW > 0 ? _lastMinigameSafeR : ComputeSafeRightPx();

                Vector2 mgStick = _minigamePad.Update(arcadeKind, mgTouches, mgRawToVp, mgVpW, mgVpH, mgSafeL, mgSafeT, mgSafeR);
                Point? mgMouseRaw = _minigamePad.RawMousePos;
                if (!mgMouseRaw.HasValue && _minigamePad.MousePos.HasValue)
                {
                    if (_rawW > 0 && _rawH > 0 && mgVpW > 0 && mgVpH > 0)
                    {
                        mgMouseRaw = new Point(
                            Math.Clamp((int)Math.Round(_minigamePad.MousePos.Value.X * (float)_rawW / mgVpW), 0, _rawW - 1),
                            Math.Clamp((int)Math.Round(_minigamePad.MousePos.Value.Y * (float)_rawH / mgVpH), 0, _rawH - 1));
                    }
                    else
                    {
                        mgMouseRaw = ViewportToRaw(new Vector2(_minigamePad.MousePos.Value.X, _minigamePad.MousePos.Value.Y));
                    }
                }
                else if (!mgMouseRaw.HasValue && _minigamePad.MouseLeftDown)
                {
                    mgMouseRaw = new Point(_rawW / 2, _rawH / 2);
                }

                // Direct ESC dispatch + SInputState.<KeyboardState> sync because Game1._update skips UpdateControlInput during minigames!
                bool escTapped = _minigamePad.ConsumeEscPressed();
                var mgBridge = EnsureBridge(pad);
                mgBridge?.ApplyInputWithMouse(pad, mgStick, false, false, false, mgMouseRaw, _minigamePad.MouseLeftDown, false, _rawW, _rawH);
                _minigamePad.GetActiveKeys(_minigameKeysScratch);
                mgBridge?.SyncSInputKeyboardKeys(_minigameKeysScratch);
                if (escTapped && arcadeKind == MobileMinigamePad.ArcadeKind.Darts && Game1.currentMinigame != null)
                {
                    try { Game1.currentMinigame.receiveKeyPress(Keys.Escape); } catch { }
                }
                return;
            }
            _wasInArcadeMinigame = false;
            _lastMinigameDrawVpW = 0;
            _lastMinigameDrawVpH = 0;
            _minigamePad.Reset();

            TickCustomButtonPulses();
            if (_cfg.VerticalToolbar)
                _verticalToolbar.UpdateInertia();

            string curLocName = Game1.currentLocation?.NameOrUniqueName;
            double nowSec = gameTime != null ? gameTime.TotalGameTime.TotalSeconds : Environment.TickCount64 / 1000.0;
            if (curLocName != _lastLocationName)
            {
                _lastLocationName = curLocName;
                ClearPath();
            }
            UpdateAutoCombatMode(nowSec);

            if (_toolRippleAlpha > 0f) _toolRippleAlpha = Math.Max(0f, _toolRippleAlpha - 0.12f);
            if (_interactRippleAlpha > 0f) _interactRippleAlpha = Math.Max(0f, _interactRippleAlpha - 0.12f);

            if (PollNativeKeyboardResult(pad, br))
            {
                ApplyToPad(pad, Vector2.Zero, false, false, false);
                return;
            }
            PollAutoKeyboard(pad, br);
            TouchCollection touches = TouchPanel.GetState();
            int activeTouches = CountActiveTouches(touches);
            PollGamepadAutoHide(activeTouches);

            // Physical External Peripheral active (Full Gamepad / Keyboard / Mouse) with no direct screen touch:
            // yield completely to Harmony ExternalInputBridge so Stardew & SMAPI receive 100% real controller/keyboard/mouse state!
            if (ModEntry.ExternalInput != null && ModEntry.ExternalInput.IsExternalDeviceActive && activeTouches == 0 && !_guiHidden)
            {
                br?.ResetVirtualPad(pad);
                return;
            }

            // Legacy fallback when native ExternalInputBridge is unavailable
            if (_gamepadHideHud && _hasPhysicalGamePadState && touches.Count == 0 && !_guiHidden)
            {
                var gs = _lastPhysicalGamePadState;
                // Convert MonoGame cartesian Y (+up/-down) into TouchVirtualPad screen Y (-up/+down)
                Vector2 gpStick = new Vector2(gs.ThumbSticks.Left.X, -gs.ThumbSticks.Left.Y);
                if (gs.DPad.Left == ButtonState.Pressed) gpStick.X = -1f;
                else if (gs.DPad.Right == ButtonState.Pressed) gpStick.X = 1f;
                if (gs.DPad.Up == ButtonState.Pressed) gpStick.Y = -1f;
                else if (gs.DPad.Down == ButtonState.Pressed) gpStick.Y = 1f;
                if (gpStick.LengthSquared() > 1f) gpStick.Normalize();

                br?.ApplyPhysicalGamePad(
                    pad,
                    gpStick,
                    btnX: gs.Buttons.X == ButtonState.Pressed,
                    btnA: gs.Buttons.A == ButtonState.Pressed,
                    btnB: gs.Buttons.B == ButtonState.Pressed,
                    btnY: gs.Buttons.Y == ButtonState.Pressed,
                    btnLT: gs.Buttons.LeftShoulder == ButtonState.Pressed || gs.Triggers.Left > 0.35f,
                    btnRT: gs.Buttons.RightShoulder == ButtonState.Pressed || gs.Triggers.Right > 0.35f,
                    btnMenu: gs.Buttons.Start == ButtonState.Pressed);
                return;
            }

            // ---- Clean Hide GUI Mode: ALL touch buttons & HUD hidden; Double-Tap anywhere restores GUI! ----
            if (_guiHidden)
            {
                ClearCustomButtonTouches();
                if (_cfg.PinchZoom && HandlePinchZoom(touches, nowSec))
                {
                    _hideTapTouchId = -1;
                    ApplyToPad(pad, Vector2.Zero, false, false, false);
                    return;
                }
                if (touches.Count == 1)
                {
                    TouchLocation htl = touches[0];
                    Vector2 hvp = MapRawToViewport(htl.Position);
                    if (htl.State == TouchLocationState.Pressed)
                    {
                        _hideTapTouchId = htl.Id;
                        _hideTapStartVp = hvp;
                    }
                    else if ((htl.State == TouchLocationState.Released || htl.State == TouchLocationState.Invalid) && htl.Id == _hideTapTouchId)
                    {
                        _hideTapTouchId = -1;
                        if (Vector2.Distance(hvp, _hideTapStartVp) < 36f)
                        {
                            if ((nowSec - _lastHideTapSec) <= 0.38 && Vector2.Distance(hvp, _lastHideTapVp) <= 130f)
                            {
                                SetGuiHidden(false);
                                _lastHideTapSec = -10.0;
                                try { Game1.playSound("smallSelect"); } catch { }
                                ShowSaveToast(GardenLang.L("GUI RESTORED", "DA HIEN LAI GUI"), nowSec);
                            }
                            else
                            {
                                _lastHideTapSec = nowSec;
                                _lastHideTapVp = hvp;
                            }
                        }
                    }
                }
                else if (touches.Count > 1)
                {
                    // Multi-touch (e.g. 3-finger double tap for Mod Garden) cancels single-tap restore timer
                    _hideTapTouchId = -1;
                    _lastHideTapSec = -10.0;
                }
                if (ModEntry.ExternalInput != null && ModEntry.ExternalInput.IsExternalDeviceActive && activeTouches == 0)
                {
                    // Do NOT call ApplyToPad/ForwardInputToGame while external gamepad is driving in HIDE GUI mode,
                    // otherwise TouchVirtualPad calls Game1.player.Halt() every frame and breaks running animation!
                    br?.ResetVirtualPad(pad);
                    return;
                }
                ApplyToPad(pad, Vector2.Zero, false, false, false);
                return;
            }

            // --- 0. Process User Custom PC Key Buttons FIRST (never steal gameplay buttons!) ---
            if (_cfg.CustomKeys.Count > 0)
                ProcessCustomKeyTouches(pad, br, touches, nowSec);
            else
                ClearCustomButtonTouches();

            MobileControlMode effMode = EffectiveMode;
            bool useJoy = effMode == MobileControlMode.InvisibleJoystick2Btn ||
                          effMode == MobileControlMode.VisibleJoystick2Btn ||
                          effMode == MobileControlMode.TapAndJoystick;
            bool use2Btn = useJoy;
            bool useTap = effMode == MobileControlMode.TapToMove ||
                          effMode == MobileControlMode.TapAndJoystick;
            bool isHybrid = effMode == MobileControlMode.TapAndJoystick;

            // --- 1. Handle 2-Finger Pinch-to-Zoom ---
            if (_cfg.PinchZoom && HandlePinchZoom(touches, nowSec))
            {
                _joyTouchId = -1;
                _joyActivated = false;
                _tapTouchId = -1;
                _holdWalking = false;
                _tapChargingTool = false;
                _tapHoldSwinging = false;
                _tapHoldCooldown = 0;
                _tapFurnPickupDone = false;
                _furnDragTouchId = -1;
                _toolTouchId = -1;
                _interactTouchId = -1;
                _toolPressed = false;
                _interactPressed = false;
                _slingshotTouchId = -1;
                _toolbarTouchId = -1;
                _fishBendTouchId = -1;
                _fishBendX = 0f;
                _verticalToolbar.ResetTouch();
                ApplyToPad(pad, Vector2.Zero, false, false, false);
                return;
            }

            bool sawJoy = false;
            bool sawTool = false;
            bool sawInteract = false;
            bool sawTap = false;
            bool sawToolbar = false;
            bool sawSlingshot = false;
            bool sawFurnDrag = false;
            Vector2 stickVec = Vector2.Zero;
            Furniture activeHeldFurn = Game1.player?.ActiveObject as Furniture;
            if (_furnPreviewActive && (activeHeldFurn == null || !ReferenceEquals(activeHeldFurn, _furnPreviewItem)))
                ClearFurniturePreview();
            Furniture heldFurn = GetHeldRotatableFurniture();
            MeleeWeapon heldSpecWeapon = GetHeldSpecialWeapon();
            bool holdingSlingshot = Game1.player?.CurrentTool is Slingshot;
            if (!holdingSlingshot) _slingshotTouchId = -1;
            bool sawVertTb = false;

            // Bug #21: Prevent opening BAG/MAP/QST or swapping hotbar slots mid-swing, while eating, fishing, warping, or during events!
            bool playerBusyFishing = Game1.player?.CurrentTool is FishingRod busyFr &&
                (busyFr.isTimingCast || busyFr.isCasting || busyFr.castedButBobberStillInAir || busyFr.isFishing || busyFr.isNibbling || busyFr.isReeling || busyFr.pullingOutOfWater);
            bool safeToSwitchHotbar = Game1.player != null && !Game1.player.UsingTool && !Game1.player.isEating && !playerBusyFishing;
            bool safeToOpenTopMenu = safeToSwitchHotbar && !Game1.isWarping && !Game1.eventUp && !Game1.fadeToBlack;

            for (int i = 0; i < touches.Count; i++)
            {
                TouchLocation tl = touches[i];
                if (IsTouchOwnedByCustomButton(tl.Id))
                    continue;

                Vector2 vp = MapRawToViewport(tl.Position);
                Point vpPt = new Point((int)vp.X, (int)vp.Y);
                bool active = tl.State == TouchLocationState.Pressed || tl.State == TouchLocationState.Moved;

                // Top utility bar (BAG / MAP / QST / SAVE / KEY / EDIT / collapse)
                if (_cfg.ShowTopUtility && tl.State == TouchLocationState.Pressed)
                {
                    if (_btnBagRect.Contains(vpPt))
                    {
                        if (!safeToOpenTopMenu)
                            continue;
                        br?.SetPlayerRequestedMenuOpen(pad, true);
                        _ctxTouchId = tl.Id;
                        if (Game1.activeClickableMenu == null)
                        {
                            try { Game1.activeClickableMenu = new GameMenu(false); } catch { }
                        }
                        ClearPath();
                        ApplyToPad(pad, Vector2.Zero, false, false, false);
                        return;
                    }
                    if (_btnCollapseRect.Contains(vpPt))
                    {
                        _topBarCollapsed = !_topBarCollapsed;
                        ComputeLayout();
                        try { Game1.playSound("smallSelect"); } catch { }
                        continue;
                    }
                    if (!_topBarCollapsed)
                    {
                        if (_btnMapRect.Contains(vpPt))
                        {
                            if (!safeToOpenTopMenu)
                                continue;
                            br?.SetPlayerRequestedMenuOpen(pad, true);
                            _ctxTouchId = tl.Id;
                            if (Game1.activeClickableMenu == null)
                            {
                                try { Game1.activeClickableMenu = new GameMenu(GameMenu.mapTab, -1, false); } catch { }
                            }
                            ClearPath();
                            ApplyToPad(pad, Vector2.Zero, false, false, false);
                            return;
                        }
                        if (_btnQuestRect.Contains(vpPt))
                        {
                            if (!safeToOpenTopMenu)
                                continue;
                            br?.SetPlayerRequestedMenuOpen(pad, true);
                            _ctxTouchId = tl.Id;
                            if (Game1.activeClickableMenu == null)
                            {
                                try { Game1.activeClickableMenu = new QuestLog(); } catch { }
                            }
                            ClearPath();
                            ApplyToPad(pad, Vector2.Zero, false, false, false);
                            return;
                        }
                        if (_btnSaveRect.Contains(vpPt))
                        {
                            if (Game1.eventUp)
                            {
                                ShowSaveToast(GardenLang.L("CANNOT SAVE DURING EVENT / FESTIVAL", "KHONG THE LUU TRONG SU KIEN / LE HOI"), nowSec);
                                try { Game1.playSound("cancel"); } catch { }
                            }
                            else
                            {
                                OpenSaveMenu();
                            }
                            ClearPath();
                            ApplyToPad(pad, Vector2.Zero, false, false, false);
                            return;
                        }
                        if (_btnKeyRect.Contains(vpPt))
                        {
                            TriggerKeyboardSmart(pad, br, null, null);
                            continue;
                        }
                        if (!_btnEmoteRect.IsEmpty && _btnEmoteRect.Contains(vpPt))
                        {
                            if (!safeToOpenTopMenu)
                                continue;
                            br?.SetPlayerRequestedMenuOpen(pad, true);
                            _ctxTouchId = tl.Id;
                            if (Game1.activeClickableMenu == null && Game1.player != null && Game1.player.CanEmote())
                            {
                                try
                                {
                                    var em = new EmoteMenu();
                                    em.gamepadMode = false;
                                    Game1.activeClickableMenu = em;
                                }
                                catch { }
                            }
                            ClearPath();
                            ApplyToPad(pad, Vector2.Zero, false, false, false);
                            return;
                        }
                        if (!_btnCtlModeRect.IsEmpty && _btnCtlModeRect.Contains(vpPt))
                        {
                            CycleControlMode(nowSec);
                            continue;
                        }
                        if (!_btnChatRect.IsEmpty && _btnChatRect.Contains(vpPt))
                        {
                            try
                            {
                                Game1.chatBox?.activate();
                                TriggerKeyboardSmart(pad, br, Game1.keyboardDispatcher?.Subscriber, null);
                            }
                            catch { }
                            ClearPath();
                            ApplyToPad(pad, Vector2.Zero, false, false, false);
                            return;
                        }
                        if (!_btnHideGuiRect.IsEmpty && _btnHideGuiRect.Contains(vpPt))
                        {
                            SetGuiHidden(true);
                            _lastHideTapSec = -10.0;
                            _hideTapTouchId = -1;
                            ResetGameplayState();
                            try { Game1.playSound("bigDeSelect"); } catch { }
                            ShowSaveToast(GardenLang.L("GUI HIDDEN - DOUBLE TAP TO RESTORE", "DA AN GUI - CHAM 2 LAN DE HIEN LAI"), nowSec);
                            ApplyToPad(pad, Vector2.Zero, false, false, false);
                            return;
                        }
                        if (_btnEditRect.Contains(vpPt))
                        {
                            EnterEditLayoutMode();
                            try { Game1.playSound("smallSelect"); } catch { }
                            ApplyToPad(pad, Vector2.Zero, false, false, false);
                            return;
                        }
                    }
                }

                // Optional Mobile Vertical Scrollable 36-Slot Toolbar (left/right edge)
                if (_cfg.VerticalToolbar && _verticalToolbar.HandleTouch(tl, vp, out bool vSel))
                {
                    sawVertTb = true;
                    if (vSel)
                    {
                        _autoToolPrevSlot = -1;
                        _autoToolRestoreTimer = 0;
                    }
                    continue;
                }

                // Auto-context Weapon Special Move Button (SPEC: Parry / Slam / Flurry)
                if (heldSpecWeapon != null && tl.State == TouchLocationState.Pressed && _btnSpecRect.Contains(vpPt))
                {
                    if (!IsWeaponSpecialOnCooldown(heldSpecWeapon) && Game1.player != null)
                    {
                        if (!Game1.player.UsingTool)
                        {
                            _pendingWeaponSpecTicks = 0;
                            try { heldSpecWeapon.animateSpecialMove(Game1.player); } catch { }
                            ClearPath();
                        }
                        else
                        {
                            _pendingWeaponSpecTicks = 22;
                            ClearPath();
                        }
                    }
                    _toolbarTouchId = tl.Id;
                    _toolbarTappedSlot = -1;
                    _toolbarSwiped = true;
                    sawToolbar = true;
                    continue;
                }

                // Auto-context Furniture Rotate Button (ROT)
                if (heldFurn != null && tl.State == TouchLocationState.Pressed && _btnRotateRect.Contains(vpPt))
                {
                    try { heldFurn.rotate(); } catch { }
                    try { Game1.playSound("smallSelect"); } catch { }
                    if (_furnPreviewActive && ReferenceEquals(_furnPreviewItem, heldFurn) && Game1.currentLocation != null && Game1.player != null)
                        _furnPreviewValid = IsFurniturePlacementValid(Game1.currentLocation, Game1.player, heldFurn, _furnPreviewTile);
                    _toolbarTouchId = tl.Id;
                    _toolbarTappedSlot = -1;
                    _toolbarSwiped = true;
                    sawToolbar = true;
                    continue;
                }

                // Auto-context Furniture Preview Confirm (OK) & Cancel (X) buttons
                if (_furnPreviewActive && _furnPreviewItem != null && tl.State == TouchLocationState.Pressed)
                {
                    if (!_btnFurnPlaceRect.IsEmpty && _btnFurnPlaceRect.Contains(vpPt))
                    {
                        TryPlaceFurnitureAt(Game1.currentLocation, Game1.player, _furnPreviewItem, _furnPreviewTile);
                        _toolbarTouchId = tl.Id;
                        _toolbarTappedSlot = -1;
                        _toolbarSwiped = true;
                        sawToolbar = true;
                        continue;
                    }
                    if (!_btnFurnCancelRect.IsEmpty && _btnFurnCancelRect.Contains(vpPt))
                    {
                        ClearFurniturePreview();
                        try { Game1.playSound("cancel"); } catch { }
                        _toolbarTouchId = tl.Id;
                        _toolbarTappedSlot = -1;
                        _toolbarSwiped = true;
                        sawToolbar = true;
                        continue;
                    }
                }

                // Compact ROW quick-switch pill beside Toolbar (when MaxItems > 12)
                if (!_btnToolbarRowRect.IsEmpty && tl.State == TouchLocationState.Pressed && _btnToolbarRowRect.Contains(vpPt))
                {
                    if (safeToSwitchHotbar)
                    {
                        try { Game1.player?.shiftToolbar(true); } catch { }
                        try { Game1.playSound("shwip"); } catch { }
                    }
                    _toolbarTouchId = tl.Id;
                    _toolbarTappedSlot = -1;
                    _toolbarSwiped = true;
                    sawToolbar = true;
                    continue;
                }

                // Direct Toolbar tap & horizontal swipe (swipe left/right across Toolbar shifts rows!) + Quest Journal tap
                if (tl.Id == _toolbarTouchId)
                {
                    if (active)
                    {
                        sawToolbar = true;
                        if (!_toolbarSwiped && _toolbarTappedSlot >= 0 && safeToSwitchHotbar && Game1.player.MaxItems > 12)
                        {
                            float dx = vp.X - _toolbarStartVp.X;
                            if (Math.Abs(dx) >= 36f)
                            {
                                _toolbarSwiped = true;
                                try { Game1.player.shiftToolbar(dx < 0f); } catch { }
                                try { Game1.playSound("shwip"); } catch { }
                            }
                        }
                    }
                    else
                    {
                        if (!_toolbarSwiped && _toolbarTappedSlot >= 0 && safeToSwitchHotbar)
                        {
                            Game1.player.CurrentToolIndex = _toolbarTappedSlot;
                            _autoToolPrevSlot = -1;
                            _autoToolRestoreTimer = 0;
                            try { Game1.playSound("stoneStep"); } catch { }
                        }
                        _toolbarTouchId = -1;
                        _toolbarTappedSlot = -1;
                        _toolbarSwiped = false;
                    }
                    continue;
                }
                if (tl.State == TouchLocationState.Pressed && TryHandleHudTap(vp, out bool openedMenu, out int tappedSlot))
                {
                    if (openedMenu)
                    {
                        _ctxTouchId = tl.Id;
                        ClearPath();
                        ApplyToPad(pad, Vector2.Zero, false, false, false);
                        return;
                    }
                    _toolbarTouchId = tl.Id;
                    _toolbarStartVp = vp;
                    _toolbarTappedSlot = tappedSlot;
                    _toolbarSwiped = false;
                    sawToolbar = true;
                    continue;
                }

                // Existing active Furniture Direct Drag-and-Drop finger
                if (activeHeldFurn != null && tl.Id == _furnDragTouchId)
                {
                    if (active)
                    {
                        sawFurnDrag = true;
                        if (Vector2.Distance(vp, _furnDragStartVp) >= 18f)
                            _furnDragMoved = true;
                        UpdateFurniturePreviewFromWorld(Game1.currentLocation, Game1.player, activeHeldFurn, ViewportToWorld(vp));
                    }
                    else
                    {
                        // Tapping again on the already-pinned green ghost footprint confirms placement immediately!
                        if (!_furnDragMoved && _furnPreviewWasActiveAtPress && _furnPreviewValid && Game1.currentLocation != null && Game1.player != null)
                        {
                            Vector2 relWorld = ViewportToWorld(vp);
                            int tw = Math.Max(1, activeHeldFurn.getTilesWide());
                            int th = Math.Max(1, activeHeldFurn.getTilesHigh());
                            Rectangle footWorld = new Rectangle(_furnPreviewTileAtPress.X * 64 - 24, _furnPreviewTileAtPress.Y * 64 - 24, tw * 64 + 48, th * 64 + 48);
                            if (footWorld.Contains((int)relWorld.X, (int)relWorld.Y))
                                TryPlaceFurnitureAt(Game1.currentLocation, Game1.player, activeHeldFurn, _furnPreviewTileAtPress);
                        }
                        _furnDragTouchId = -1;
                    }
                    continue;
                }

                // Existing active Slingshot touch drag-to-aim finger
                if (holdingSlingshot && tl.Id == _slingshotTouchId)
                {
                    if (active)
                    {
                        sawSlingshot = true;
                        _slingshotRawPos = tl.Position;
                        _slingshotVpPos = vp;
                        _slingshotNorm = new Vector2(vp.X / Math.Max(1f, _vpW), vp.Y / Math.Max(1f, _vpH));
                    }
                    else
                    {
                        _slingshotTouchId = -1;
                        _slingshotReleaseHoldFrames = 2;
                    }
                    continue;
                }

                // Existing active right buttons
                if (use2Btn && tl.Id == _toolTouchId)
                {
                    if (active)
                    {
                        sawTool = true;
                        if (_cfg.ShowTouchHint) _toolRippleAlpha = 1f;
                    }
                    continue;
                }
                if (use2Btn && tl.Id == _interactTouchId)
                {
                    if (active)
                    {
                        sawInteract = true;
                        if (_cfg.ShowTouchHint) _interactRippleAlpha = 1f;
                    }
                    continue;
                }

                // Existing active joystick finger
                if (useJoy && tl.Id == _joyTouchId)
                {
                    if (active)
                    {
                        sawJoy = true;
                        if (!_joyActivated)
                        {
                            _joyActivated = true;
                            ClearPath();
                        }
                        stickVec = ComputeStick(vp);
                        if (_furnPreviewActive && stickVec.LengthSquared() > 0.04f)
                            ClearFurniturePreview();
                    }
                    continue;
                }

                // Existing active tap-to-move / hold-to-walk / mobile hold-to-mine-chop / long-press furniture pickup & charge-tool finger
                if (useTap && tl.Id == _tapTouchId)
                {
                    if (active)
                    {
                        sawTap = true;
                        _tapCurScreen = vp;
                        float moved = Vector2.Distance(vp, _tapStartScreen);
                        float chargeWobble = Math.Max(56f, _vpH * 0.060f);
                        float tapWobble = Math.Max(38f, _vpH * 0.042f);
                        if (!_tapChargingTool && !_holdWalking && !_tapHoldSwinging && !_tapFurnPickupDone)
                        {
                            double heldSec = nowSec - _tapStartTime;
                            bool canChargeNow = CanChargeCurrentTool();
                            bool isFishingRod = Game1.player?.CurrentTool is FishingRod;

                            if (isFishingRod)
                            {
                                if (canChargeNow && moved < chargeWobble && heldSec >= 0.16)
                                {
                                    _tapChargingTool = true;
                                    ClearPath();
                                    if (Game1.player != null)
                                        Game1.player.faceGeneralDirection(ViewportToWorld(_tapStartScreen));
                                }
                                else if (moved >= chargeWobble)
                                {
                                    _holdWalking = true;
                                    ClearPath();
                                }
                            }
                            else
                            {
                                // Check if finger is holding on a mineable/choppable target (cached once per touch press!)
                                if (!_tapPressIntentComputed)
                                {
                                    _tapPressStartWorld = ViewportToWorld(_tapStartScreen);
                                    _tapPressStartTile = new Point((int)Math.Floor(_tapPressStartWorld.X / 64f), (int)Math.Floor(_tapPressStartWorld.Y / 64f));
                                    _tapPressHoldIntent = AutoToolAndCombat.InspectHoldToolTarget(Game1.currentLocation, _tapPressStartTile, Game1.player, _cfg.AutoTool);
                                    _tapPressIntentComputed = true;
                                }
                                Vector2 startWorld = _tapPressStartWorld;
                                Point startTile = _tapPressStartTile;
                                TileIntent holdIntent = _tapPressHoldIntent;
                                bool isHoldToolTarget = holdIntent.Kind == TileActionKind.UseTool;

                                // Check if finger is long-pressing placed Furniture (including rugs & wall decor!) to pick it up cleanly
                                Furniture heldPlacedFurn = (!isHoldToolTarget && Game1.currentLocation != null && Game1.player != null && activeHeldFurn == null)
                                    ? AutoToolAndCombat.FindFurnitureAtWorld(Game1.currentLocation, startWorld, includeRugs: true)
                                    : null;

                                // Keep 3x1 / 5x1 / 3x3 / 6x3 / 5x5 charge hold for upgraded Hoe or upgraded WateringCan
                                int curIdx = Game1.player != null ? Game1.player.CurrentToolIndex : -1;
                                bool usesHeldTool = holdIntent.PreferredToolSlot < 0 || holdIntent.PreferredToolSlot == curIdx;
                                bool preferChargeUpgraded = canChargeNow && usesHeldTool &&
                                    ((Game1.player?.CurrentTool is Hoe && !holdIntent.Repeatable) ||
                                     (Game1.player?.CurrentTool is WateringCan));

                                if (heldPlacedFurn != null && !preferChargeUpgraded && moved < tapWobble)
                                {
                                    if (heldSec >= 0.35)
                                    {
                                        int fCheb = Math.Max(Math.Abs(Game1.player.TilePoint.X - startTile.X), Math.Abs(Game1.player.TilePoint.Y - startTile.Y));
                                        if (Game1.currentLocation is DecoratableLocation || fCheb <= 3)
                                        {
                                            if (TryPickupFurniture(Game1.currentLocation, Game1.player, heldPlacedFurn))
                                            {
                                                _tapFurnPickupDone = true;
                                                ClearPath();
                                            }
                                        }
                                    }
                                }
                                else if (preferChargeUpgraded && moved < chargeWobble && heldSec >= 0.18)
                                {
                                    _tapChargingTool = true;
                                    ClearPath();
                                    if (Game1.player != null)
                                        Game1.player.faceGeneralDirection(startWorld);
                                }
                                else if (isHoldToolTarget && !preferChargeUpgraded && moved < chargeWobble && heldSec >= 0.14)
                                {
                                    _tapHoldSwinging = true;
                                    _tapHoldTile = holdIntent.HasResolvedTile ? holdIntent.ResolvedTile : startTile;
                                    _tapHoldCooldown = 0;
                                    ClearPath();
                                }
                                else if (canChargeNow && !isHoldToolTarget && moved < chargeWobble && heldSec >= 0.20)
                                {
                                    _tapChargingTool = true;
                                    ClearPath();
                                    if (Game1.player != null)
                                        Game1.player.faceGeneralDirection(startWorld);
                                }
                                else if (moved >= ((isHoldToolTarget || preferChargeUpgraded) ? chargeWobble : tapWobble) || (!isHoldToolTarget && !canChargeNow && heldSec >= 0.28))
                                {
                                    _holdWalking = true;
                                    ClearPath();
                                }
                            }
                        }
                    }
                    else
                    {
                        if (!_holdWalking && !_tapChargingTool && !_tapHoldSwinging && !_tapFurnPickupDone)
                            HandleWorldTap(vp);
                        if (_tapHoldSwinging)
                            ClearPath();
                        _holdWalking = false;
                        _tapChargingTool = false;
                        _tapHoldSwinging = false;
                        _tapHoldCooldown = 0;
                        _tapFurnPickupDone = false;
                        _tapTouchId = -1;
                    }
                    continue;
                }

                // Tap-to-Move Fishing Cast Sideways Bend (drag left/right while bobber is flying to steer into bubbles!)
                if (useTap && tl.Id == _fishBendTouchId)
                {
                    if (active && Game1.player?.CurrentTool is FishingRod bendRod && (bendRod.isCasting || bendRod.castedButBobberStillInAir))
                    {
                        float dx = vp.X - _fishBendStartVp.X;
                        _fishBendX = Math.Abs(dx) >= 18f ? Math.Sign(dx) : 0f;
                    }
                    else
                    {
                        _fishBendTouchId = -1;
                        _fishBendX = 0f;
                    }
                    continue;
                }

                // New touch pressed
                if (tl.State == TouchLocationState.Pressed)
                {
                    // Tap-to-Move: steer flying fishing bobber sideways into fish bubbles!
                    if (useTap && Game1.player?.CurrentTool is FishingRod castRod && (castRod.isCasting || castRod.castedButBobberStillInAir))
                    {
                        _fishBendTouchId = tl.Id;
                        _fishBendStartVp = vp;
                        _fishBendX = 0f;
                        continue;
                    }

                    // 0ms instant Fishing Hook/Reel when bobber is in water in Tap-to-Move / Hybrid mode!
                    if (useTap && Game1.player?.CurrentTool is FishingRod curRod && (curRod.isFishing || curRod.isNibbling))
                    {
                        ClearPath();
                        _actionPulseXFrames = 3;
                        _toolbarTouchId = tl.Id;
                        _toolbarTappedSlot = -1;
                        _toolbarSwiped = true;
                        sawToolbar = true;
                        continue;
                    }

                    // Joystick zone hit-test:
                    // - Invisible mode: full _invJoyRect
                    // - Visible 2-Button mode: generous circle + left half
                    // - Hybrid mode (Visible Joystick + 2 Buttons + Tap-to-Move): ONLY inside/near the visible joystick circle
                    //   so tapping outside the circle on the left half still triggers Tap-to-Move!
                    bool joyHalf = _cfg.LeftHandedMobile ? (vp.X > _vpW * 0.56f) : (vp.X < _vpW * 0.44f);
                    bool inJoyZoneCheck = useJoy && (IsInvisibleBarMode
                        ? _invJoyRect.Contains(vpPt)
                        : (isHybrid
                            ? (Vector2.Distance(vp, _visJoyCenter) <= _visJoyRadius * 1.35f)
                            : (Vector2.Distance(vp, _visJoyCenter) <= _visJoyRadius * 2.0f || (joyHalf && vp.Y >= _vpH * 0.35f))));
                    bool allowSlingPress = useJoy ||
                        (Game1.player != null && Vector2.Distance(vp, WorldToViewport(Game1.player.getStandingPosition() - new Vector2(0f, 32f))) <= Math.Max(104f, _vpH * 0.17f));

                    if (holdingSlingshot && _slingshotTouchId < 0 && !inJoyZoneCheck && allowSlingPress)
                    {
                        _slingshotTouchId = tl.Id;
                        _slingshotReleaseHoldFrames = 0;
                        _slingshotRawPos = tl.Position;
                        _slingshotVpPos = vp;
                        _slingshotNorm = new Vector2(vp.X / Math.Max(1f, _vpW), vp.Y / Math.Max(1f, _vpH));
                        sawSlingshot = true;
                        ClearPath();
                        continue;
                    }

                    if (use2Btn)
                    {
                        bool inTool = HitTestToolZone(vp, vpPt);
                        bool inInteract = HitTestActZone(vp, vpPt);

                        if (inTool && inInteract)
                        {
                            Rectangle tr = IsInvisibleBarMode ? _invToolRect : _visToolRect;
                            Rectangle ar = IsInvisibleBarMode ? _invActRect : _visActRect;
                            float dTool = Vector2.DistanceSquared(vp, tr.Center.ToVector2());
                            float dInt = Vector2.DistanceSquared(vp, ar.Center.ToVector2());
                            inTool = dTool <= dInt;
                            inInteract = !inTool;
                        }

                        if (inTool && _toolTouchId < 0)
                        {
                            _toolTouchId = tl.Id;
                            sawTool = true;
                            if (_cfg.ShowTouchHint) _toolRippleAlpha = 1f;
                            ClearPath();
                            continue;
                        }
                        if (inInteract && _interactTouchId < 0)
                        {
                            _interactTouchId = tl.Id;
                            sawInteract = true;
                            if (_cfg.ShowTouchHint) _interactRippleAlpha = 1f;
                            ClearPath();
                            continue;
                        }
                    }

                    if (useJoy && _joyTouchId < 0 && inJoyZoneCheck)
                    {
                        _joyTouchId = tl.Id;
                        _joyTouchStart = vp;
                        _joyTouchStartTime = nowSec;
                        if (!IsInvisibleBarMode)
                        {
                            // Visible 2-Button & Hybrid mode: stay firmly anchored at _visJoyCenter
                            _joyOrigin = _visJoyCenter;
                        }
                        else
                        {
                            // Floating invisible joystick: clamp cleanly inside screen edges
                            float jr = _activeJoyRadius;
                            float cx = Math.Clamp(vp.X, jr + 10f, Math.Max(jr + 10f, _vpW - jr - 10f));
                            float cy = Math.Clamp(vp.Y, jr + 10f, Math.Max(jr + 10f, _vpH - jr - 10f));
                            _joyOrigin = new Vector2(cx, cy);
                        }
                        _joyOriginNorm = new Vector2(_joyOrigin.X / Math.Max(1f, _vpW), _joyOrigin.Y / Math.Max(1f, _vpH));
                        _joyKnob = _joyOrigin;
                        _joyKnobNorm = _joyOriginNorm;
                        // Both Invisible, Visible 2-Button, and Hybrid (visible circle) activate immediately on press!
                        _joyActivated = true;
                        ClearPath();
                        stickVec = ComputeStick(vp);
                        sawJoy = true;
                        continue;
                    }

                    // Direct Touch Furniture Drag-and-Drop & Ghost Positioning
                    // Bug #45: In Tap-to-Move / Hybrid (useTap == true), NEVER hijack 100% of world taps!
                    // Only capture into _furnDragTouchId if tapping on the active ghost footprint OR tapping a nearby
                    // non-interactive valid placement tile; let doors/warps/NPCs/chests/distant walks flow to Tap-to-Move!
                    if (activeHeldFurn != null && _furnDragTouchId < 0 && Game1.currentLocation != null && Game1.player != null)
                    {
                        bool allowFurnCapture = !useTap;
                        if (useTap)
                        {
                            Vector2 tapWorld = ViewportToWorld(vp);
                            Point tapTile = new Point((int)Math.Floor(tapWorld.X / 64f), (int)Math.Floor(tapWorld.Y / 64f));
                            if (_furnPreviewActive)
                            {
                                int tw = Math.Max(1, activeHeldFurn.getTilesWide());
                                int th = Math.Max(1, activeHeldFurn.getTilesHigh());
                                Rectangle footWorld = new Rectangle(_furnPreviewTile.X * 64 - 48, _furnPreviewTile.Y * 64 - 48, tw * 64 + 96, th * 64 + 96);
                                if (footWorld.Contains((int)tapWorld.X, (int)tapWorld.Y))
                                    allowFurnCapture = true;
                                else
                                    ClearFurniturePreview();
                            }
                            if (!allowFurnCapture)
                            {
                                Point previewTile = ComputeFurniturePreviewTile(Game1.currentLocation, activeHeldFurn, tapWorld);
                                int fCheb = Math.Max(Math.Abs(Game1.player.TilePoint.X - tapTile.X), Math.Abs(Game1.player.TilePoint.Y - tapTile.Y));
                                bool inReach = (Game1.currentLocation is DecoratableLocation) ? (fCheb <= 4) : (fCheb <= 2);
                                if (inReach &&
                                    !TryFindNearbyWarp(Game1.currentLocation, tapTile, out _) &&
                                    AutoToolAndCombat.InspectTile(Game1.currentLocation, tapTile, Game1.player, false).Kind == TileActionKind.None &&
                                    IsFurniturePlacementValid(Game1.currentLocation, Game1.player, activeHeldFurn, previewTile))
                                {
                                    allowFurnCapture = true;
                                }
                            }
                        }

                        if (allowFurnCapture)
                        {
                            _furnDragTouchId = tl.Id;
                            _furnDragStartVp = vp;
                            _furnDragMoved = false;
                            _furnPreviewWasActiveAtPress = _furnPreviewActive;
                            _furnPreviewTileAtPress = _furnPreviewTile;
                            UpdateFurniturePreviewFromWorld(Game1.currentLocation, Game1.player, activeHeldFurn, ViewportToWorld(vp));
                            sawFurnDrag = true;
                            ClearPath();
                            continue;
                        }
                    }

                    if (useTap && _tapTouchId < 0)
                    {
                        _tapTouchId = tl.Id;
                        _tapStartScreen = vp;
                        _tapCurScreen = vp;
                        _tapStartTime = nowSec;
                        _holdWalking = false;
                        _tapChargingTool = false;
                        _tapHoldSwinging = false;
                        _tapHoldCooldown = 0;
                        _tapFurnPickupDone = false;
                        _tapPressIntentComputed = false;
                        sawTap = true;

                        // Tap-to-Move Instant Fishing Rod Charge:
                        if (CanChargeCurrentTool() && Game1.player?.CurrentTool is FishingRod pressRod &&
                            !pressRod.isCasting && !pressRod.castedButBobberStillInAir &&
                            Game1.currentLocation != null && !Game1.player.UsingTool)
                        {
                            Vector2 wPos = ViewportToWorld(vp);
                            Point tapT = new Point((int)Math.Floor(wPos.X / 64f), (int)Math.Floor(wPos.Y / 64f));
                            if (IsWaterInFishingCastReach(Game1.currentLocation, Game1.player.TilePoint, tapT))
                            {
                                _tapChargingTool = true;
                                ClearPath();
                                Game1.player.faceGeneralDirection(wPos);
                            }
                        }
                        continue;
                    }

                    // In Invisible / 2-Button mode: tapping an adjacent/diagonal tile right next to the player
                    // outside Joystick & USE/ACT zones lets you interact with diagonal chests/machines/wall decor!
                    if (!useTap && TryDirectAdjacentTileTap(vp))
                    {
                        continue;
                    }
                }
            }

            if (!sawToolbar) { _toolbarTouchId = -1; _toolbarTappedSlot = -1; _toolbarSwiped = false; }
            if (!sawVertTb) _verticalToolbar.ResetTouch();
            if (!sawJoy) { _joyTouchId = -1; _joyActivated = false; }
            if (!sawTool) _toolTouchId = -1;
            if (!sawInteract) _interactTouchId = -1;
            if (!sawTap) { _tapTouchId = -1; _holdWalking = false; _tapChargingTool = false; _tapHoldSwinging = false; _tapHoldCooldown = 0; _tapFurnPickupDone = false; _tapPressIntentComputed = false; }
            if (!sawSlingshot) _slingshotTouchId = -1;
            if (!sawFurnDrag) _furnDragTouchId = -1;

            _toolPressed = sawTool || _tapChargingTool;
            _interactPressed = sawInteract;

            // Lock movement strictly to zero while charging a tool (prevents wobble cancelling FishingRod cast!)
            if (_tapChargingTool)
                stickVec = Vector2.Zero;

            // --- 1b. Stardew Mobile-style Hold-to-Mine / Hold-to-Chop / Hold-to-Dig ---
            // While holding finger on any rock/ore/boulder/stump/tree/twig/weed/barrel/monster/artifact/diggable tile:
            // smoothly walk up (if >1 tile away) and continuously swing until broken or finger is lifted!
            if (_tapHoldSwinging && !_tapChargingTool && Game1.player != null && Game1.currentLocation != null)
            {
                Farmer hw = Game1.player;
                GameLocation hloc = Game1.currentLocation;

                // Allow dragging finger from one rock/tree/dirt tile to the next while holding (just like Stardew Mobile!)
                Vector2 curWorld = ViewportToWorld(_tapCurScreen);
                Point curTile = new Point((int)Math.Floor(curWorld.X / 64f), (int)Math.Floor(curWorld.Y / 64f));
                if (curTile != _tapHoldTile)
                {
                    TileIntent dragIntent = AutoToolAndCombat.InspectHoldToolTarget(hloc, curTile, hw, _cfg.AutoTool);
                    if (dragIntent.Kind == TileActionKind.UseTool)
                    {
                        _tapHoldTile = dragIntent.HasResolvedTile ? dragIntent.ResolvedTile : curTile;
                        ClearPath();
                    }
                }

                TileIntent curHoldIntent = AutoToolAndCombat.InspectHoldToolTarget(hloc, _tapHoldTile, hw, _cfg.AutoTool);
                if (curHoldIntent.Kind == TileActionKind.UseTool)
                {
                    Point holdTarget = curHoldIntent.HasResolvedTile ? curHoldIntent.ResolvedTile : _tapHoldTile;
                    int hdx = Math.Abs(hw.TilePoint.X - holdTarget.X);
                    int hdy = Math.Abs(hw.TilePoint.Y - holdTarget.Y);
                    int hCheb = Math.Max(hdx, hdy);
                    Tool effectiveHoldTool = (curHoldIntent.PreferredToolSlot >= 0 && curHoldIntent.PreferredToolSlot < hw.Items.Count)
                        ? hw.Items[curHoldIntent.PreferredToolSlot] as Tool
                        : hw.CurrentTool;
                    bool inHoldReach = (hCheb == 1) || (hCheb == 0 && (effectiveHoldTool is WateringCan || effectiveHoldTool is MeleeWeapon));

                    if (inHoldReach)
                    {
                        ClearPath();
                        stickVec = Vector2.Zero;
                        if (curHoldIntent.PreferredToolSlot >= 0 && curHoldIntent.PreferredToolSlot < hw.Items.Count)
                        {
                            if (_cfg.RestoreToolAfterAuto && hw.CurrentToolIndex != curHoldIntent.PreferredToolSlot && _autoToolPrevSlot < 0)
                            {
                                _autoToolPrevSlot = hw.CurrentToolIndex;
                                _autoToolRestoreTimer = 36;
                            }
                            hw.CurrentToolIndex = curHoldIntent.PreferredToolSlot;
                        }
                        if (!hw.UsingTool)
                        {
                            if (_tapHoldCooldown > 0)
                                _tapHoldCooldown--;
                            else if (hw.Stamina > 2f || hw.CurrentTool is MeleeWeapon)
                            {
                                if (FireTargetedToolSwing(hw, holdTarget))
                                    _tapHoldCooldown = 3;
                            }
                        }
                    }
                    else
                    {
                        // Walk smoothly up to the held rock/tree/dirt tile, then automatically start swinging on arrival!
                        if (_path == null || !_hasTargetTile || _targetTile != holdTarget)
                        {
                            List<Point> approach = PathFinder.FindPath(hloc, hw.TilePoint, holdTarget, hw, stopAdjacent: true, preferCardinal: curHoldIntent.PreferCardinal);
                            if (approach != null && approach.Count > 0)
                            {
                                ClearPath();
                                _path = approach;
                                _pathIdx = 0;
                                _targetTile = holdTarget;
                                _hasTargetTile = true;
                                _pendingIntent = new TileIntent { Kind = TileActionKind.None, PreferredToolSlot = -1 };
                                _lastPlayerPos = hw.Position;
                                _stuckFrames = 0;
                            }
                        }
                    }
                }
            }

            // --- 2. Hold-to-Walk (+ Smooth Auto-Harvest/Machine Sweep in Tap-to-Move!) ---
            if (_holdWalking && !_tapChargingTool && stickVec == Vector2.Zero && Game1.player != null)
            {
                Vector2 playerScreen = WorldToViewport(Game1.player.GetBoundingBox().Center.ToVector2());
                Vector2 diff = _tapCurScreen - playerScreen;
                if (diff.Length() > 26f)
                {
                    diff.Normalize();
                    stickVec = diff;
                    TryHoldWalkAutoHarvest(Game1.player, Game1.currentLocation);
                }
            }

            // --- 2b. Apply Tap-to-Move Fishing Cast Sideways Bend while bobber is in flight ---
            if (_fishBendTouchId >= 0)
            {
                if (Game1.player?.CurrentTool is FishingRod frFly && (frFly.isCasting || frFly.castedButBobberStillInAir))
                {
                    if (Math.Abs(_fishBendX) > 0.1f)
                        stickVec = new Vector2(_fishBendX, 0f);
                }
                else
                {
                    _fishBendTouchId = -1;
                    _fishBendX = 0f;
                }
            }

            // --- 3. A* Tap-to-Move Path Follower + Door/Warp Exit Push ---
            if (Game1.fadeToBlack || Game1.dialogueUp || Game1.activeClickableMenu != null || IsBlockingCutsceneActive())
            {
                _warpPushFrames = 0;
                _actionPulseAFrames = 0;
                _actionPulseXFrames = 0;
            }
            if (_warpPushFrames > 0 && Game1.hudMessages != null && Game1.hudMessages.Count > _warpPushStartHudCount)
                _warpPushFrames = 0;

            if (stickVec == Vector2.Zero && !_toolPressed && !_interactPressed && !sawSlingshot)
            {
                if (_path != null)
                {
                    stickVec = StepPathFollower();
                }
                else if (_warpPushFrames > 0 && Game1.player != null && !Game1.fadeToBlack)
                {
                    _warpPushFrames--;
                    Vector2 warpCenter = new Vector2(_pendingWarpTile.X * 64f + 32f, _pendingWarpTile.Y * 64f + 32f);
                    Vector2 playerCenter = Game1.player.GetBoundingBox().Center.ToVector2();
                    Vector2 diff = warpCenter - playerCenter;
                    if (diff.LengthSquared() > 4f)
                    {
                        diff.Normalize();
                        stickVec = diff;
                    }
                    else
                    {
                        // Nudge straight toward map edge if player is already centered on the warp tile
                        int mapH = Game1.currentLocation?.Map?.Layers?[0]?.LayerHeight ?? 0;
                        int mapW = Game1.currentLocation?.Map?.Layers?[0]?.LayerWidth ?? 0;
                        if (mapH > 0 && _pendingWarpTile.Y >= mapH - 2) stickVec = new Vector2(0f, 1f);
                        else if (_pendingWarpTile.Y <= 1) stickVec = new Vector2(0f, -1f);
                        else if (mapW > 0 && _pendingWarpTile.X >= mapW - 2) stickVec = new Vector2(1f, 0f);
                        else if (_pendingWarpTile.X <= 1) stickVec = new Vector2(-1f, 0f);
                    }
                }
            }

            // --- 4. Action Pulses + Furniture Confirm/Pickup + Direct Animal/Pet Petting Assist + Auto-Repeat ---
            bool freshToolPress = _toolPressed && !_prevToolPressed;
            _prevToolPressed = _toolPressed;
            if (!_toolPressed)
            {
                _suppressToolUntilRelease = false;
                _useAutoToolCooldown = 0;
            }
            else if (_useAutoToolCooldown > 0)
            {
                _useAutoToolCooldown--;
            }

            bool freshActPress = _interactPressed && !_prevInteractPressed;
            _prevInteractPressed = _interactPressed;
            if (!_interactPressed)
                _suppressActUntilRelease = false;

            // Confirm direct furniture drag preview cleanly when player taps USE or ACT
            if (_furnPreviewActive && _furnPreviewItem != null && (freshToolPress || freshActPress) &&
                Game1.currentLocation != null && Game1.player != null)
            {
                TryPlaceFurnitureAt(Game1.currentLocation, Game1.player, _furnPreviewItem, _furnPreviewTile);
                if (freshToolPress) _suppressToolUntilRelease = true;
                if (freshActPress) _suppressActUntilRelease = true;
            }

            // Auto-Tool for the USE button runs BEFORE empty-hand furniture pickup (Bug #46)!
            bool autoToolSwitchedThisFrame = false;
            if (_cfg.AutoTool && _toolPressed && !_suppressToolUntilRelease && !_tapChargingTool &&
                !sawSlingshot && !_furnPreviewActive && (freshToolPress || _useAutoToolCooldown == 0) &&
                Game1.currentLocation != null && Game1.player != null &&
                !Game1.player.UsingTool && !Game1.player.isRidingHorse() && Game1.player.CanMove &&
                Game1.activeClickableMenu == null && !Game1.dialogueUp && !Game1.fadeToBlack && !IsBlockingCutsceneActive())
            {
                if (TryApplyUseButtonAutoTool(Game1.currentLocation, Game1.player))
                {
                    _useAutoToolCooldown = 6;
                    autoToolSwitchedThisFrame = true;
                }
            }

            // Bug #46: Empty-hand USE picks up tabletop item / non-rug furniture in front of player (NEVER rips up rugs underfoot!)
            if (!autoToolSwitchedThisFrame && !_furnPreviewActive &&
                freshToolPress && !_suppressToolUntilRelease &&
                Game1.currentLocation != null && Game1.player != null &&
                Game1.player.CurrentTool == null && Game1.player.ActiveObject == null &&
                !Game1.player.UsingTool && !Game1.player.isRidingHorse())
            {
                Farmer pw = Game1.player;
                GameLocation ploc = Game1.currentLocation;
                Vector2 grabTileVec = pw.GetGrabTile();
                Vector2 grabCenter = grabTileVec * 64f + new Vector2(32f, 32f);
                // Check non-rug furniture first in front of player, then underfoot (never rugs underfoot!)
                Furniture grabF = AutoToolAndCombat.FindFurnitureAtWorld(ploc, grabCenter, includeRugs: false);
                if (grabF == null)
                {
                    Vector2 feetCenter = new Vector2(pw.TilePoint.X * 64f + 32f, pw.TilePoint.Y * 64f + 32f);
                    grabF = AutoToolAndCombat.FindFurnitureAtWorld(ploc, feetCenter, includeRugs: false);
                }
                if (grabF == null)
                {
                    // Allow picking up a rug directly IN FRONT of the farmer only when that tile has no object/world interaction
                    Point grabPt = new Point((int)grabTileVec.X, (int)grabTileVec.Y);
                    if ((ploc.objects == null || !ploc.objects.ContainsKey(grabTileVec)) &&
                        AutoToolAndCombat.InspectTile(ploc, grabPt, pw, false).Kind == TileActionKind.None)
                    {
                        grabF = AutoToolAndCombat.FindFurnitureAtWorld(ploc, grabCenter, includeRugs: true);
                    }
                }
                if (grabF != null && TryPickupFurniture(ploc, pw, grabF))
                {
                    _suppressToolUntilRelease = true;
                }
            }

            if (freshActPress && !_suppressActUntilRelease && Game1.currentLocation != null && Game1.player != null &&
                TryDirectPetAnimalOrPet(Game1.currentLocation, Game1.player, null, onlyIfNoBlockingObject: true))
            {
                // Suppress raw ButtonA until release so petting an animal NEVER double-opens AnimalQueryMenu on the same tap!
                _suppressActUntilRelease = true;
            }

            bool fireX = (_toolPressed && !_suppressToolUntilRelease) || sawSlingshot;
            bool fireA = _interactPressed && !_suppressActUntilRelease;
            if (_actionPulseXFrames > 0) { _actionPulseXFrames--; fireX = true; }
            if (_actionPulseAFrames > 0) { _actionPulseAFrames--; fireA = true; }

            // --- 4b. Optional restore previous item slot after Auto-Tool finishes ---
            if (_autoToolPrevSlot >= 0)
            {
                Farmer fw = Game1.player;
                if (!_cfg.RestoreToolAfterAuto || fw == null)
                {
                    _autoToolPrevSlot = -1;
                    _autoToolRestoreTimer = 0;
                }
                else if (fw.UsingTool || fireX || fireA)
                {
                    _autoToolRestoreTimer = 30;
                }
                else if (_autoToolRestoreTimer > 0)
                {
                    if (--_autoToolRestoreTimer == 0)
                    {
                        if (_autoToolPrevSlot >= 0 && _autoToolPrevSlot < fw.Items.Count)
                            fw.CurrentToolIndex = _autoToolPrevSlot;
                        _autoToolPrevSlot = -1;
                    }
                }
            }

            // --- 5. Queued Weapon Special Move & Optional Auto-Attack (DEFAULT OFF) ---
            if (_pendingWeaponSpecTicks > 0)
            {
                _pendingWeaponSpecTicks--;
                MeleeWeapon qSpec = GetHeldSpecialWeapon();
                if (qSpec == null || IsWeaponSpecialOnCooldown(qSpec) || Game1.player == null)
                {
                    _pendingWeaponSpecTicks = 0;
                }
                else if (!Game1.player.UsingTool)
                {
                    _pendingWeaponSpecTicks = 0;
                    try { qSpec.animateSpecialMove(Game1.player); } catch { }
                    ClearPath();
                }
            }
            else if (_cfg.AutoAttack && !fireX && !fireA && !sawSlingshot)
            {
                bool movingAway = stickVec.LengthSquared() > 0.25f;
                if (AutoToolAndCombat.TryAutoAttack(Game1.currentLocation, Game1.player, movingAway, ref _autoAttackCooldown))
                {
                    _actionPulseXFrames = 2;
                    fireX = true;
                    ClearPath();
                }
            }

            // --- 6. Optional Safe Periodic Auto-Save (DEFAULT OFF, skips Mines/Volcano/Combat/Moving) ---
            TryPeriodicAutoSave(br, stickVec, fireX || fireA || sawSlingshot, nowSec);

            // --- 7. Tiered Auto-Unstick Watchdog (Bug #41: exempt Spa/swimming, allow 150 ticks for scripted controller/kiss/warp animations, never wipe active mod KeyboardSubscriber!) ---
            if (stickVec.LengthSquared() > 0.08f &&
                !_toolPressed && !_interactPressed && !sawSlingshot &&
                Game1.player != null &&
                Game1.activeClickableMenu == null &&
                !IsBlockingCutsceneActive() && !Game1.dialogueUp && !Game1.fadeToBlack &&
                Game1.currentMinigame == null)
            {
                Farmer uWho = Game1.player;
                FishingRod uFr = uWho.CurrentTool as FishingRod;
                bool activeFishingState = uFr != null &&
                    (uFr.isCasting || uFr.castedButBobberStillInAir || uFr.isFishing || uFr.isNibbling ||
                     uFr.isReeling || uFr.pullingOutOfWater || uFr.fishCaught || uFr.showingTreasure);
                bool stuckTimingCast = uFr != null && uFr.isTimingCast;
                bool inSpaOrSwimming = uWho.swimming.Value || uWho.bathingClothes.Value || Game1.currentLocation is BathHousePool;

                int unstickThreshold = 0;
                if (activeFishingState || inSpaOrSwimming)
                {
                    // Never interrupt active fishing, swimming, or Spa bathing/entry!
                    unstickThreshold = 0;
                }
                else if (stuckTimingCast)
                {
                    // Safety net ONLY if isTimingCast stays stuck with !_toolPressed for > 2.5s
                    unstickThreshold = 150;
                }
                else if (uWho.isEating)
                {
                    // Allow full ~1.5s eating animation to finish healing HP/energy before rescuing
                    unstickThreshold = 135;
                }
                else if (uWho.UsingTool)
                {
                    // Allow full ~0.55s Axe/Pickaxe/Hoe/Weapon swing to land before treating as stuck
                    unstickThreshold = 55;
                }
                else if (uWho.mount != null && (uWho.mount.dismounting.Value || uWho.mount.mounting.Value))
                {
                    // Never interrupt active Horse mount/dismount hop animation
                    unstickThreshold = 0;
                }
                else if (uWho.freezePause > 0 ||
                         uWho.controller != null ||
                         (uWho.FarmerSprite != null && uWho.FarmerSprite.PauseForSingleAnimation))
                {
                    // Bug #41: Allow 150 ticks (~2.5s) for Warp Totem / Return Scepter / Horse Flute / Spouse Kiss / SVE/RSV scripted walk controllers!
                    unstickThreshold = 150;
                }
                else if (!uWho.CanMove ||
                         Game1.freezeControls ||
                         uWho.usingSlingshot)
                {
                    // Pure freeze lock (not swinging/eating/fishing/swimming/scripted animation): rescue cleanly at 45 ticks (~0.75s)
                    unstickThreshold = 45;
                }

                if (unstickThreshold > 0)
                {
                    if (++_unstickHoldTicks >= unstickThreshold)
                    {
                        _unstickHoldTicks = 0;
                        _unstickStillTicks = 0;
                        try
                        {
                            if (uWho.IsSitting()) uWho.StopSitting(animate: false);
                            uWho.completelyStopAnimatingOrDoingAction();
                            uWho.forceCanMove();
                            uWho.controller = null;
                            if (uFr != null && !activeFishingState)
                            {
                                uFr.isTimingCast = false;
                                uFr.isCasting = false;
                                uFr.pullingOutOfWater = false;
                            }
                            // Bug #41: Only clear an UNSELECTED stale subscriber — NEVER wipe an active mod IKeyboardSubscriber!
                            var kd = Game1.keyboardDispatcher;
                            if (kd?.Subscriber != null && !kd.Subscriber.Selected &&
                                (Game1.chatBox == null || !Game1.chatBox.isActive()))
                            {
                                kd.Subscriber = null;
                            }
                        }
                        catch { }
                    }
                }
                else
                {
                    _unstickHoldTicks = 0;
                    // Secondary watchdog: if farmer is pushing joystick/path for 36 ticks without moving even 1px
                    // while sitting/emoting, release sitting/emote cleanly!
                    if (Vector2.DistanceSquared(uWho.Position, _unstickLastPos) < 1.5f)
                    {
                        if (++_unstickStillTicks >= 36 && !activeFishingState && !inSpaOrSwimming && !uWho.isEating && !uWho.UsingTool)
                        {
                            _unstickStillTicks = 0;
                            if (uWho.IsSitting() || uWho.IsEmoting)
                            {
                                try
                                {
                                    if (uWho.IsSitting()) uWho.StopSitting(animate: false);
                                    uWho.IsEmoting = false;
                                    uWho.forceCanMove();
                                }
                                catch { }
                            }
                        }
                    }
                    else
                    {
                        _unstickLastPos = uWho.Position;
                        _unstickStillTicks = 0;
                    }
                }
            }
            else
            {
                _unstickHoldTicks = 0;
                _unstickStillTicks = 0;
                if (Game1.player != null)
                    _unstickLastPos = Game1.player.Position;
            }

            // Direct Mobile FishingRod Cast-Charge Initiation (exact same clean path as FishingRod.tickUpdate recast!):
            // Calling Farmer.BeginUsingTool() directly when holding USE with an idle FishingRod avoids
            // Game1.pressUseToolButton() / TouchDelegatingModHooks double-fire & stale cursor facing, so
            // isTimingCast starts on Frame 1 with continuous power charging until finger is lifted!
            if ((_toolPressed || _tapChargingTool) &&
                !sawSlingshot &&
                Game1.player != null &&
                Game1.player.CurrentTool is FishingRod idleRod &&
                !Game1.player.UsingTool &&
                Game1.player.CanMove &&
                !Game1.player.isEating &&
                !Game1.player.isRidingHorse() &&
                !Game1.player.IsSitting() &&
                !idleRod.isTimingCast &&
                !idleRod.isCasting &&
                !idleRod.castedButBobberStillInAir &&
                !idleRod.isFishing &&
                !idleRod.isNibbling &&
                !idleRod.isReeling &&
                !idleRod.pullingOutOfWater &&
                !idleRod.fishCaught &&
                !idleRod.showingTreasure &&
                Game1.activeClickableMenu == null &&
                !Game1.dialogueUp &&
                CanUseToolInCurrentState() &&
                !Game1.fadeToBlack)
            {
                try
                {
                    Game1.player.Halt();
                    Game1.player.BeginUsingTool();
                }
                catch { }
            }

            if (sawSlingshot)
            {
                Point aimRaw = new Point((int)_slingshotRawPos.X, (int)_slingshotRawPos.Y);
                try { Game1.lastCursorMotionWasMouse = true; } catch { }
                EnsureBridge(pad)?.ApplyInputWithMouse(pad, StabilizeMoveStick(stickVec), true, false, false, aimRaw, true, false, _rawW, _rawH);
            }
            else if (_slingshotReleaseHoldFrames > 0)
            {
                // Preserve exact release aim coordinates with LeftButton=Released for 2 frames so Slingshot.PerformFire() -> updateAimPos() never aims at (0, 0)!
                _slingshotReleaseHoldFrames--;
                Point aimRaw = new Point((int)_slingshotRawPos.X, (int)_slingshotRawPos.Y);
                try { Game1.lastCursorMotionWasMouse = true; } catch { }
                EnsureBridge(pad)?.ApplyInputWithMouse(pad, StabilizeMoveStick(stickVec), false, false, false, aimRaw, false, false, _rawW, _rawH);
            }
            else if ((_toolPressed || _tapChargingTool) && Game1.player?.CurrentTool is FishingRod timingRod && timingRod.isTimingCast)
            {
                // Keep BOTH ButtonX (Keys.C / useToolButton) AND MouseState.LeftButton == Pressed continuously
                // from Frame 1 while charging cast power so FishingRod.tickUpdate never prematurely casts!
                _smoothedStick = Vector2.Zero;
                _hystAxisX = 0;
                _hystAxisY = 0;
                Point holdPos = new Point(Math.Max(1, _rawW / 2), Math.Max(1, _rawH / 2));
                EnsureBridge(pad)?.ApplyInputWithMouse(pad, Vector2.Zero, true, false, false, holdPos, true, false, _rawW, _rawH);
                Game1.lastCursorMotionWasMouse = false;
            }
            else
            {
                // During a targeted tap tool swing (e.g. diagonal watering/hoeing on [0]/[2]), keep GamePadState neutral
                // so Game1.isAnyGamePadButtonBeingHeld() stays false and Character.GetToolLocation(false) honors lastClick!
                if (_targetedSwingActive && Game1.player?.UsingTool == true)
                {
                    stickVec = Vector2.Zero;
                    fireX = false;
                    fireA = false;
                    MaintainTargetedToolSwing();
                }
                if (fireX)
                    Game1.lastCursorMotionWasMouse = false;
                ApplyToPad(pad, StabilizeMoveStick(stickVec), fireX, fireA, false);
            }
        }

        private static bool CanChargeCurrentTool()
        {
            var tool = Game1.player?.CurrentTool;
            if (tool is FishingRod fr)
                return !fr.isFishing && !fr.isReeling && !fr.isNibbling;
            return (tool is Hoe || tool is WateringCan) && tool.UpgradeLevel >= 1;
        }

        private void TryHoldWalkAutoHarvest(Farmer who, GameLocation loc)
        {
            if (!_cfg.AutoTool || who == null || loc == null || who.UsingTool || who.isRidingHorse())
                return;
            if (_holdSweepCooldown > 0)
            {
                _holdSweepCooldown--;
                return;
            }
            Point pt = who.TilePoint;
            int fx = who.FacingDirection == 1 ? 1 : (who.FacingDirection == 3 ? -1 : 0);
            int fy = who.FacingDirection == 2 ? 1 : (who.FacingDirection == 0 ? -1 : 0);
            Point front = new Point(pt.X + fx, pt.Y + fy);
            Vector2 tv = new Vector2(front.X, front.Y);

            bool ready = false;
            if (loc.objects != null && loc.objects.TryGetValue(tv, out StardewValley.Object obj) && obj != null)
            {
                if (obj.readyForHarvest.Value || obj.IsSpawnedObject)
                    ready = true;
            }
            else if (loc.terrainFeatures != null && loc.terrainFeatures.TryGetValue(tv, out StardewValley.TerrainFeatures.TerrainFeature tf) && tf is StardewValley.TerrainFeatures.HoeDirt hd)
            {
                if (hd.crop != null && hd.readyForHarvest() && hd.crop.GetHarvestMethod() != StardewValley.GameData.Crops.HarvestMethod.Scythe)
                    ready = true;
            }

            if (ready)
            {
                _actionPulseAFrames = 1;
                _holdSweepCooldown = 8;
            }
        }

        private static bool IsManualUsePriorityObject(StardewValley.Object obj)
        {
            if (obj == null)
                return false;
            // Bug #51: Any placeable object (torches, gates, flooring, modded placeables) takes manual USE priority over Auto-Tool!
            try { if (obj.isPlaceable()) return true; } catch { }
            if (obj is Furniture || obj is CrabPot || obj is Wallpaper)
                return true;
            if (obj.bigCraftable.Value)
                return true;
            int cat = obj.Category;
            if (cat == StardewValley.Object.SeedsCategory ||
                cat == StardewValley.Object.fertilizerCategory ||
                cat == StardewValley.Object.CraftingCategory)
                return true;
            string qid = obj.QualifiedItemId;
            if (qid == "(O)286" || qid == "(O)287" || qid == "(O)288" || // Bombs
                qid == "(O)805" ||                                       // Tree Fertilizer
                qid == "(O)297" || qid == "(O)BlueGrassStarter" ||       // Grass Starters
                qid == "(O)681" || qid == "(O)688" || qid == "(O)689" || // Rain / Warp Totems
                qid == "(O)690" || qid == "(O)886" || qid == "(O)TreasureTotem" ||
                qid == "(O)872" || qid == "(O)TentKit" ||                // Fairy Dust / Tent Kit
                qid == "(O)879" || qid == "(O)772")                      // Monster Musk / Oil of Garlic
                return true;
            return false;
        }

        internal bool TryApplyUseButtonAutoTool(GameLocation loc, Farmer who)
        {
            if (!_cfg.AutoTool || loc == null || who == null || who.Items == null)
                return false;
            if (who.CurrentTool is FishingRod || who.CurrentTool is Slingshot)
                return false;
            if (who.ActiveObject != null && IsManualUsePriorityObject(who.ActiveObject))
                return false;

            Point toolTile;
            try
            {
                Vector2 toolWorld = who.GetToolLocation(ignoreClick: true);
                toolTile = new Point((int)Math.Floor(toolWorld.X / 64f), (int)Math.Floor(toolWorld.Y / 64f));
            }
            catch
            {
                Vector2 gv = who.GetGrabTile();
                toolTile = new Point((int)gv.X, (int)gv.Y);
            }

            int chosenSlot = -1;
            TileIntent intent = AutoToolAndCombat.InspectTile(loc, toolTile, who, autoTool: true);
            if (intent.Kind == TileActionKind.UseTool && intent.PreferredToolSlot >= 0 &&
                (!intent.HasResolvedTile || intent.ResolvedTile == toolTile))
            {
                chosenSlot = intent.PreferredToolSlot;
            }

            Point underTile = who.TilePoint;
            if (chosenSlot < 0)
            {
                Vector2 grabVec = who.GetGrabTile();
                Point grabTile = new Point((int)grabVec.X, (int)grabVec.Y);
                if (grabTile != toolTile && grabTile != underTile)
                {
                    TileIntent grabIntent = AutoToolAndCombat.InspectTile(loc, grabTile, who, autoTool: true);
                    if (grabIntent.Kind == TileActionKind.UseTool && grabIntent.PreferredToolSlot >= 0 &&
                        (!grabIntent.HasResolvedTile || grabIntent.ResolvedTile == grabTile))
                    {
                        chosenSlot = grabIntent.PreferredToolSlot;
                    }
                }
            }

            // Underfoot fallback: only for sweeping Scythe/MeleeWeapon targets (weeds, dead crops, scythe crops, overlapping monsters)
            // so we never steal WateringCan aim away from the tile the player is facing.
            if (chosenSlot < 0)
            {
                if (underTile != toolTile)
                {
                    TileIntent underIntent = AutoToolAndCombat.InspectTile(loc, underTile, who, autoTool: true);
                    if (underIntent.Kind == TileActionKind.UseTool &&
                        underIntent.AllowSameTile &&
                        underIntent.PreferredToolSlot >= 0 &&
                        underIntent.PreferredToolSlot < who.Items.Count &&
                        (!underIntent.HasResolvedTile || underIntent.ResolvedTile == underTile) &&
                        who.Items[underIntent.PreferredToolSlot] is MeleeWeapon)
                    {
                        chosenSlot = underIntent.PreferredToolSlot;
                    }
                }
            }

            if (chosenSlot < 0 || chosenSlot >= who.Items.Count)
                return false;

            if (who.CurrentToolIndex != chosenSlot)
            {
                if (_cfg.RestoreToolAfterAuto && _autoToolPrevSlot < 0)
                {
                    _autoToolPrevSlot = who.CurrentToolIndex;
                    _autoToolRestoreTimer = 36;
                }
                who.CurrentToolIndex = chosenSlot;
            }
            return true;
        }

        private void TryPeriodicAutoSave(PadBridge br, Vector2 stickVec, bool anyAction, double nowSec)
        {
            // Bug #51: Guard against minigames, warping, fade-to-black, eating, swimming, and sitting!
            if (_cfg.AutoSaveMinutes <= 0 || br == null || Game1.player == null || Game1.currentLocation == null ||
                Game1.eventUp || Game1.dialogueUp || Game1.currentMinigame != null || Game1.isWarping || Game1.fadeToBlack ||
                (Game1.IsMultiplayer && !Game1.IsMasterGame))
                return;

            // Initialize timer on first gameplay tick so it doesn't save immediately on load
            if (_lastAutoSaveSec < 0)
            {
                _lastAutoSaveSec = nowSec;
                _lastAutoSaveTimeOfDay = Game1.timeOfDay;
                _lastAutoSaveLoc = Game1.currentLocation.NameOrUniqueName;
                return;
            }

            // Never interrupt combat, mines, volcano, tool swing, eating, swimming, sitting, fishing, or movement!
            bool busy = stickVec.LengthSquared() > 0.01f || anyAction ||
                        Game1.player.UsingTool || Game1.player.isMoving() ||
                        Game1.player.isEating || Game1.player.swimming.Value || Game1.player.IsSitting() ||
                        (Game1.player.CurrentTool is FishingRod fr && (fr.isFishing || fr.isCasting || fr.isReeling || fr.isTimingCast)) ||
                        Game1.currentLocation is MineShaft || Game1.currentLocation is VolcanoDungeon ||
                        br.IsMiddaySaving() || br.IsQuickSaveReloading();

            if (busy)
            {
                _idleSinceSec = -1;
                return;
            }

            if (_idleSinceSec < 0)
                _idleSinceSec = nowSec;

            // Wait until player stands still >= 1.0s in a safe area AND interval elapsed AND game progressed
            double intervalSec = _cfg.AutoSaveMinutes * 60.0;
            if ((nowSec - _lastAutoSaveSec) < intervalSec || (nowSec - _idleSinceSec) < 1.0)
                return;

            string curLoc = Game1.currentLocation.NameOrUniqueName;
            if (Game1.timeOfDay == _lastAutoSaveTimeOfDay && string.Equals(curLoc, _lastAutoSaveLoc, StringComparison.Ordinal))
                return;

            _idleSinceSec = -1;

            _saveSlots.BeginPendingSnapshot(br, isAutoSave: true);
            if (br.TryQuickSave(out _))
            {
                // Bug #51: Only advance auto-save timestamps AFTER TryQuickSave succeeds (so blocked combat/map retries once safe!)
                _lastAutoSaveSec = nowSec;
                _lastAutoSaveTimeOfDay = Game1.timeOfDay;
                _lastAutoSaveLoc = curLoc;
                ShowSaveToast("AUTO-SAVE...", nowSec);
            }
            else
            {
                _saveSlots.CancelPendingSnapshot();
                // Back off 5s before retrying so we don't probe CanSaveNow every frame while monsters are present
                _idleSinceSec = nowSec + 4.0;
            }
        }

        private void ApplyToPad(object pad, Vector2 stick, bool btnX, bool btnA, bool btnMenu)
        {
            EnsureBridge(pad)?.ApplyInput(pad, stick, btnX, btnA, btnMenu);
        }

        private void NeutralizeMenuPad(object pad)
        {
            if (_menuPadNeutralized && !HasActiveExtraKeys())
                return;
            ApplyToPad(pad, Vector2.Zero, false, false, false);
            _menuPadNeutralized = !HasActiveExtraKeys();
        }

        /// <summary>
        /// Eliminates 8-way digital axis chatter around TouchVirtualPad's hard ±0.25f WASD/DPad cutoff
        /// while preserving 0ms stop latency and 0ms sharp-reversal response.
        /// </summary>
        private Vector2 StabilizeMoveStick(Vector2 rawStick)
        {
            if (rawStick.LengthSquared() < 0.001f)
            {
                _smoothedStick = Vector2.Zero;
                _hystAxisX = 0;
                _hystAxisY = 0;
                return Vector2.Zero;
            }

            // Instant snap on start or sharp >90-degree direction reversal (0ms turn latency)
            if (_smoothedStick.LengthSquared() < 0.001f || Vector2.Dot(rawStick, _smoothedStick) < 0f)
                _smoothedStick = rawStick;
            else
                _smoothedStick = _smoothedStick * 0.28f + rawStick * 0.72f;

            float x = _smoothedStick.X;
            float y = _smoothedStick.Y;
            float ax = Math.Abs(x);
            float ay = Math.Abs(y);

            // Schmitt-trigger hysteresis around 0.25f: enter at >=0.28f, hold until <=0.18f
            if (_hystAxisX == 0)
            {
                if (ax >= 0.28f) _hystAxisX = x > 0f ? 1 : -1;
            }
            else
            {
                if (ax <= 0.18f || Math.Sign(x) != _hystAxisX)
                    _hystAxisX = ax >= 0.28f ? (x > 0f ? 1 : -1) : 0;
            }

            if (_hystAxisY == 0)
            {
                if (ay >= 0.28f) _hystAxisY = y > 0f ? 1 : -1;
            }
            else
            {
                if (ay <= 0.18f || Math.Sign(y) != _hystAxisY)
                    _hystAxisY = ay >= 0.28f ? (y > 0f ? 1 : -1) : 0;
            }

            // Never stall when player is actively pushing slightly below 0.28 on both axes
            if (_hystAxisX == 0 && _hystAxisY == 0)
            {
                if (ax >= ay) _hystAxisX = x >= 0f ? 1 : -1;
                else _hystAxisY = y >= 0f ? 1 : -1;
            }

            float outX = _hystAxisX != 0
                ? _hystAxisX * Math.Max(ax, 0.32f)
                : Math.Clamp(x, -0.18f, 0.18f);
            float outY = _hystAxisY != 0
                ? _hystAxisY * Math.Max(ay, 0.32f)
                : Math.Clamp(y, -0.18f, 0.18f);

            return new Vector2(outX, outY);
        }

        private bool HitTestToolZone(Vector2 vp, Point vpPt)
        {
            if (IsInvisibleBarMode)
                return _invToolRect.Contains(vpPt);
            float rad = _visToolRect.Width * 0.56f;
            return Vector2.DistanceSquared(vp, _visToolRect.Center.ToVector2()) <= rad * rad;
        }

        private bool HitTestActZone(Vector2 vp, Point vpPt)
        {
            if (IsInvisibleBarMode)
                return _invActRect.Contains(vpPt);
            float rad = _visActRect.Width * 0.56f;
            return Vector2.DistanceSquared(vp, _visActRect.Center.ToVector2()) <= rad * rad;
        }

        private Vector2 ComputeStick(Vector2 curVp)
        {
            if (!IsInvisibleBarMode)
            {
                _joyOrigin = _visJoyCenter;
                _joyOriginNorm = new Vector2(_joyOrigin.X / Math.Max(1f, _vpW), _joyOrigin.Y / Math.Max(1f, _vpH));
            }
            else
            {
                _joyOrigin = new Vector2(_joyOriginNorm.X * _vpW, _joyOriginNorm.Y * _vpH);
            }
            Vector2 delta = curVp - _joyOrigin;
            float dist = delta.Length();
            float dz = Math.Clamp(_cfg.JoyDeadzone, 0.05f, 0.25f);
            if (dist < _activeJoyRadius * dz)
            {
                _joyKnob = curVp;
                _joyKnobNorm = new Vector2(_joyKnob.X / Math.Max(1f, _vpW), _joyKnob.Y / Math.Max(1f, _vpH));
                return Vector2.Zero;
            }
            Vector2 dir = delta / Math.Max(0.0001f, dist);
            if (dist > _activeJoyRadius)
            {
                _joyKnob = _joyOrigin + dir * _activeJoyRadius;
                _joyKnobNorm = new Vector2(_joyKnob.X / Math.Max(1f, _vpW), _joyKnob.Y / Math.Max(1f, _vpH));
                return dir;
            }
            _joyKnob = curVp;
            _joyKnobNorm = new Vector2(_joyKnob.X / Math.Max(1f, _vpW), _joyKnob.Y / Math.Max(1f, _vpH));
            // Remap [dz .. 1.0] -> [0.42 .. 1.0] so even a gentle 45-degree diagonal pull (0.42 * 0.707 = 0.297 > 0.25)
            // ALWAYS clears SDViOSTouchControls' 0.25 DPad threshold on both axes without standing still!
            float t = Math.Clamp((dist / _activeJoyRadius - dz) / Math.Max(0.01f, 1.0f - dz), 0f, 1f);
            float mag = 0.42f + t * 0.58f;
            return dir * mag;
        }

        private bool HandlePinchZoom(TouchCollection touches, double nowSec)
        {
            int idA = -1, idB = -1;
            Vector2 posA = Vector2.Zero, posB = Vector2.Zero;
            int activeCount = 0;

            for (int i = 0; i < touches.Count; i++)
            {
                var tl = touches[i];
                if (tl.State != TouchLocationState.Pressed && tl.State != TouchLocationState.Moved)
                    continue;
                // Never hijack pinch when any active finger belongs to action buttons, toolbar, vertical toolbar, furniture drag, slingshot, or custom PC keys!
                if (tl.Id == _toolTouchId || tl.Id == _interactTouchId ||
                    tl.Id == _toolbarTouchId || tl.Id == _slingshotTouchId ||
                    tl.Id == _furnDragTouchId || tl.Id == _ctxTouchId ||
                    IsTouchOwnedByCustomButton(tl.Id))
                {
                    _pinchPending = false;
                    _pinching = false;
                    return false;
                }

                Vector2 vp = MapRawToViewport(tl.Position);
                if (activeCount == 0) { idA = tl.Id; posA = vp; activeCount = 1; }
                else if (activeCount == 1) { idB = tl.Id; posB = vp; activeCount = 2; }
                else { activeCount++; }
            }

            if (_verticalToolbar.IsTouchActive || activeCount != 2)
            {
                if (_pinchDirtySave && _pendingPinchZoom >= 0.70f)
                {
                    _pinchDirtySave = false;
                    if (Game1.options != null)
                        Game1.options.desiredBaseZoomLevel = _pendingPinchZoom;
                    _bridge?.SetTargetZoomLevel(_pendingPinchZoom);
                }
                _pinching = false;
                _pinchPending = false;
                _pinchIdA = -1;
                _pinchIdB = -1;
                return false;
            }

            Point ptA = new Point((int)posA.X, (int)posA.Y);
            Point ptB = new Point((int)posB.X, (int)posB.Y);

            // If EITHER finger is on ANY HUD element (horizontal Toolbar, Vertical Toolbar, ROW, TopBar, ROT, SPEC, Clock, CustomKeys),
            // NEVER enter pinch-to-zoom — this keeps Joystick walking 100% uninterrupted while switching hotbar items!
            if (IsTouchOnHudControl(posA, ptA) || IsTouchOnHudControl(posB, ptB))
            {
                _pinchPending = false;
                _pinching = false;
                return false;
            }

            // While dragging joystick, also ignore any 2nd finger on USE/ACT zones
            if (_joyTouchId >= 0 && EffectiveMode != MobileControlMode.TapToMove)
            {
                Vector2 other = (idA == _joyTouchId) ? posB : posA;
                Point opt = new Point((int)other.X, (int)other.Y);
                if (HitTestToolZone(other, opt) || HitTestActZone(other, opt))
                {
                    _pinchPending = false;
                    _pinching = false;
                    return false;
                }
            }

            float dist = Vector2.Distance(posA, posB);
            if ((!_pinching && !_pinchPending) || _pinchIdA != idA || _pinchIdB != idB)
            {
                if (dist < 40f)
                    return false;
                // Record candidate pinch pair WITHOUT stealing joystick/touch yet — require real spread/pinch delta!
                _pinchPending = true;
                _pinching = false;
                _pinchIdA = idA;
                _pinchIdB = idB;
                _pinchStartDist = dist;
                _pinchStartZoom = Game1.options != null ? Game1.options.desiredBaseZoomLevel : 1.0f;
                _pendingPinchZoom = _pinchStartZoom;
                _pinchDirtySave = false;
                _lastPinchApplySec = nowSec;
                return false;
            }

            if (!_pinching)
            {
                // Confirm intentional pinch-to-zoom only once fingers actually spread/pinch by >= 26px!
                if (Math.Abs(dist - _pinchStartDist) < 26f)
                    return false;
                _pinching = true;
                _pinchPending = false;
                _pinchStartDist = dist;
                _pinchStartZoom = Game1.options != null ? Game1.options.desiredBaseZoomLevel : 1.0f;
                _pendingPinchZoom = _pinchStartZoom;
                _lastPinchApplySec = nowSec;
                return true;
            }

            if (_pinchStartDist > 20f && Game1.options != null)
            {
                float ratio = dist / _pinchStartDist;
                // Quantize to smooth 0.05 steps & throttle updates to ~16Hz to avoid 50x Window_ClientSizeChanged spam!
                float newZoom = Math.Clamp(_pinchStartZoom * ratio, 0.75f, 2.0f);
                newZoom = (float)Math.Round(newZoom * 20f) / 20f;
                _pendingPinchZoom = newZoom;
                if (Math.Abs(newZoom - Game1.options.desiredBaseZoomLevel) >= 0.045f && (nowSec - _lastPinchApplySec) >= 0.06)
                {
                    _lastPinchApplySec = nowSec;
                    Game1.options.desiredBaseZoomLevel = newZoom;
                    _pinchDirtySave = true;
                }
            }
            return true;
        }

        // =========================================================================
        // RENDERING (Gameplay Overlay + Custom PC Keys + Save Menu + Edit Layout)
        // =========================================================================
        public void DrawGameplayOverlay(SpriteBatch sb)
        {
            if (sb == null || sb.GraphicsDevice == null)
                return;

            EnsureTextures(sb.GraphicsDevice);
            if (!RefreshViewport()) return;
            ComputeLayout();
            SyncCustomUiTheme();

            if (_editMode)
            {
                DrawEditLayoutOverlay(sb);
                return;
            }

            if (!_saveMenuOpen && MobileMinigamePad.DetectCurrentArcadeMinigame() != MobileMinigamePad.ArcadeKind.None)
            {
                _lastMinigameDrawVpW = _vpW;
                _lastMinigameDrawVpH = _vpH;
                _lastMinigameSafeL = ComputeSafeLeftPx();
                _lastMinigameSafeT = ComputeSafeTopPx();
                _lastMinigameSafeR = ComputeSafeRightPx();
                if (!_gamepadHideHud)
                    _minigamePad.Draw(sb, _pixel, _circle, _ring, _bridge, _vpW, _vpH,
                        _lastMinigameSafeL, _lastMinigameSafeT, _lastMinigameSafeR);
                return;
            }

            // 1. Tap-to-Move Crisp 16-Bit Pixel Target Tile Brackets (subtle, non-distracting!)
            if (_hasTargetTile && _path != null && Game1.currentLocation != null)
            {
                Vector2 tl = WorldToViewport(new Vector2(_targetTile.X * 64f, _targetTile.Y * 64f));
                Vector2 br = WorldToViewport(new Vector2((_targetTile.X + 1) * 64f, (_targetTile.Y + 1) * 64f));
                int w = Math.Max(12, (int)(br.X - tl.X));
                int h = Math.Max(12, (int)(br.Y - tl.Y));
                var tileRect = new Rectangle((int)tl.X, (int)tl.Y, w, h);
                PixelUi.DrawPixelTileTarget(sb, _pixel, tileRect, new Color(118, 226, 128), 0.14f);
            }

            // Hide GUI mode (1-tap HIDE -> clean full-screen view; double-tap anywhere restores GUI!)
            // Also Auto-Hide all touch buttons while physical Bluetooth GamePad is active!
            if ((_guiHidden || _gamepadHideHud) && !_saveMenuOpen)
            {
                double gNow = Environment.TickCount64 / 1000.0;
                if (!string.IsNullOrEmpty(_saveToastText) && gNow < _saveToastUntil)
                    DrawToastBanner(sb, gNow < _ramWarningUntil);
                return;
            }

            // 1b. Optional Full-Height Stardew Mobile Vertical Scrollable 36-Slot Toolbar
            if (_cfg.VerticalToolbar && !_saveMenuOpen)
            {
                _verticalToolbar.Draw(sb, _pixel, _vpH, _cfg.ToolbarOpacity);
            }

            // 2. Collapsible Top Utility Bar (BAG | MAP | QST | SAVE | KEY | [Emote] | [CTL] | [CHAT] | HIDE | EDIT | <)
            double nowSec = Environment.TickCount64 / 1000.0;
            bool isRamWarn = nowSec < _ramWarningUntil;
            if (_cfg.ShowTopUtility)
            {
                if (!_btnBagRect.IsEmpty)
                    DrawMinimalPill(sb, _btnBagRect, "BAG", false);
                if (!_topBarCollapsed)
                {
                    if (!_btnMapRect.IsEmpty)
                        DrawMinimalPill(sb, _btnMapRect, "MAP", false);
                    if (!_btnQuestRect.IsEmpty)
                        DrawMinimalPill(sb, _btnQuestRect, "QST", false);
                    if (!_btnSaveRect.IsEmpty)
                    {
                        if (isRamWarn && !_saveMenuOpen)
                        {
                            double rate = _ramCritical ? 6.0 : 3.0;
                            bool pulse = ((int)(nowSec * rate) % 2) == 0;
                            PixelUi.DrawPixelPill(sb, _pixel, _bridge, _btnSaveRect, "SAVE!",
                                _ramCritical ? PixelRole.Special : PixelRole.Warn, pulse, _vpH, -1, 0.96f);
                        }
                        else
                        {
                            DrawMinimalPill(sb, _btnSaveRect, "SAVE", _saveMenuOpen);
                        }
                    }
                    if (!_btnKeyRect.IsEmpty)
                        DrawMinimalPill(sb, _btnKeyRect, "KEY", false);
                    if (!_btnEmoteRect.IsEmpty)
                        PixelUi.DrawPixelSmileyButton(sb, _pixel, _btnEmoteRect, false, _vpH);
                    if (!_btnCtlModeRect.IsEmpty)
                        DrawMinimalPill(sb, _btnCtlModeRect, "CTL", _inCombatAutoSwitched);
                    if (!_btnChatRect.IsEmpty)
                        DrawMinimalPill(sb, _btnChatRect, "CHAT", false);
                    if (!_btnHideGuiRect.IsEmpty)
                        DrawMinimalPill(sb, _btnHideGuiRect, "HIDE", false);
                    if (!_btnEditRect.IsEmpty)
                        DrawMinimalPill(sb, _btnEditRect, "EDIT", false);
                }
                if (!_btnCollapseRect.IsEmpty)
                    DrawMinimalPill(sb, _btnCollapseRect, _topBarCollapsed ? ">" : "<", false);
            }

            // 3. Mode-specific Pixel-Art Overlay (subtle & low-opacity idle -> zero distraction!)
            // Reconstruct active joystick strictly from normalized 0..1 coordinates so Update vs Draw Viewport scaling
            // (e.g., UIScale=1.35 or Zoom=0.90) can NEVER shift the joystick to the bottom edge!
            if (IsVisibleJoystickMode)
            {
                bool joyAct = (_joyTouchId >= 0 && _joyActivated);
                Vector2 jCenter = _visJoyCenter;
                Vector2 jKnob = jCenter;
                if (joyAct)
                {
                    Vector2 off = new Vector2((_joyKnobNorm.X - _joyOriginNorm.X) * _vpW, (_joyKnobNorm.Y - _joyOriginNorm.Y) * _vpH);
                    float len = off.Length();
                    if (len > _visJoyRadius && len > 0.001f)
                        off *= (_visJoyRadius / len);
                    jKnob = jCenter + off;
                }
                PixelUi.DrawPixelJoystick(sb, jCenter, _visJoyRadius, jKnob, joyAct, _vpH, 0.92f);
                DrawActionCircle(sb, _visToolRect, "USE", _toolPressed, isTool: true);
                DrawActionCircle(sb, _visActRect, "ACT", _interactPressed, isTool: false);
            }
            else if (IsInvisibleBarMode && _cfg.ShowTouchHint)
            {
                if (_joyTouchId >= 0 && _joyActivated)
                {
                    float jr = _activeJoyRadius;
                    Vector2 jCenter = new Vector2(
                        Math.Clamp(_joyOriginNorm.X * _vpW, jr + 8f, Math.Max(jr + 8f, _vpW - jr - 8f)),
                        Math.Clamp(_joyOriginNorm.Y * _vpH, jr + 8f, Math.Max(jr + 8f, _vpH - jr - 8f)));
                    Vector2 off = new Vector2((_joyKnobNorm.X - _joyOriginNorm.X) * _vpW, (_joyKnobNorm.Y - _joyOriginNorm.Y) * _vpH);
                    float len = off.Length();
                    if (len > jr && len > 0.001f)
                        off *= (jr / len);
                    PixelUi.DrawPixelJoystick(sb, jCenter, jr, jCenter + off, true, _vpH, 0.45f);
                }
                if (_toolRippleAlpha > 0.02f)
                {
                    PixelUi.DrawPixelTileTarget(sb, _pixel, _invToolRect, new Color(235, 186, 98) * (_toolRippleAlpha * 0.55f), 0.10f * _toolRippleAlpha);
                }
                if (_interactRippleAlpha > 0.02f)
                {
                    PixelUi.DrawPixelTileTarget(sb, _pixel, _invActRect, new Color(118, 212, 134) * (_interactRippleAlpha * 0.55f), 0.10f * _interactRippleAlpha);
                }
            }

            // 4. User Custom PC Key Buttons (Stardew Pixel style)
            if (_cfg.CustomKeys.Count > 0)
                DrawCustomKeyButtons(sb);

            // 4b. Compact ROW button beside Horizontal PC Toolbar (only when custom Top Utility Bar is ON & Vertical Toolbar is OFF)
            if (!_cfg.VerticalToolbar && _cfg.ShowTopUtility && !_btnToolbarRowRect.IsEmpty && !_saveMenuOpen)
            {
                DrawMinimalPill(sb, _btnToolbarRowRect, "ROW", false);
            }

            // 4c. Auto-Context Furniture Rotate (ROT) & Direct Drag Preview Confirm (OK) / Cancel (X) buttons
            if (GetHeldRotatableFurniture() != null && !_saveMenuOpen)
            {
                PixelUi.DrawPixelPill(sb, _pixel, _bridge, _btnRotateRect, "ROT", PixelRole.Tool, false, _vpH, Math.Max(1, _vpH / 290), 0.92f);
            }
            if (_furnPreviewActive && _furnPreviewItem != null && !_saveMenuOpen)
            {
                PixelUi.DrawPixelPill(sb, _pixel, _bridge, _btnFurnPlaceRect, GardenLang.L("PUT", "DAT"), PixelRole.Action, false, _vpH, Math.Max(1, _vpH / 290), _furnPreviewValid ? 0.96f : 0.42f);
                PixelUi.DrawPixelPill(sb, _pixel, _bridge, _btnFurnCancelRect, "X", PixelRole.Neutral, false, _vpH, Math.Max(1, _vpH / 290), 0.90f);
            }

            // 4d. Auto-Context Weapon Special Move Button (SPEC: Parry / Slam / Flurry)
            MeleeWeapon specW = GetHeldSpecialWeapon();
            if (specW != null && !_saveMenuOpen)
            {
                bool onCd = IsWeaponSpecialOnCooldown(specW);
                PixelUi.DrawPixelPill(sb, _pixel, _bridge, _btnSpecRect, "SPEC", PixelRole.Special, false, _vpH, Math.Max(1, _vpH / 290), onCd ? 0.40f : 0.88f);
            }

            // 4e. Slingshot Pixel Aiming Reticle while dragging (normalized so UIScale never shifts reticle,
            //     and mirrored across farmer in default pull-back mode so crosshair shows true shot trajectory!)
            if (_slingshotTouchId >= 0 && Game1.player?.CurrentTool is Slingshot)
            {
                float cr = Math.Max(24f, Math.Min(_vpW, _vpH) * 0.036f);
                Vector2 slingDrawPos = new Vector2(_slingshotNorm.X * _vpW, _slingshotNorm.Y * _vpH);
                if (Game1.options == null || !Game1.options.useLegacySlingshotFiring)
                {
                    Vector2 farmerVp = WorldToViewport(Game1.player.getStandingPosition() - new Vector2(0f, 32f));
                    slingDrawPos = farmerVp + (farmerVp - slingDrawPos);
                    slingDrawPos.X = Math.Clamp(slingDrawPos.X, cr, Math.Max(cr, _vpW - cr));
                    slingDrawPos.Y = Math.Clamp(slingDrawPos.Y, cr, Math.Max(cr, _vpH - cr));
                }
                PixelUi.DrawPixelCrosshair(sb, _pixel, slingDrawPos, cr, _vpH);
            }

            // 5. Stardew-Pixel Multi-Slot Save Menu Modal
            if (_saveMenuOpen)
                DrawSaveMenuModal(sb);

            // 6. Save Feedback & High-RAM Warning Toast Banner
            if (!string.IsNullOrEmpty(_saveToastText) && nowSec < _saveToastUntil)
                DrawToastBanner(sb, isRamWarn);
        }

        private void DrawToastBanner(SpriteBatch sb, bool isRamWarn)
        {
            int tw = isRamWarn
                ? GardenLang.ClampInt((int)(_vpW * 0.68f), 340, _vpW - 32)
                : GardenLang.ClampInt((int)(_vpW * 0.44f), 260, _vpW - 40);
            int th = Math.Max(40, (int)(_vpH * 0.072f));
            var toastR = new Rectangle((_vpW - tw) / 2, _vpH - th - Math.Max(18, _vpH / 26), tw, th);
            Color tint = isRamWarn ? new Color(255, 206, 198) : Color.White;
            PixelUi.DrawNativeDialogBox(sb, _pixel, toastR, 0.96f, drawShadow: true, tintOverride: tint);
            float fScale = Math.Clamp(_vpH / 900f, 0.72f, 1.30f);
            int fs = Math.Max(1, _vpH / 300);
            Color txtCol = isRamWarn ? new Color(156, 22, 18) : Game1.textColor;
            DrawCenteredGameText(sb, _pixel, _bridge, _saveToastText, toastR, txtCol, fScale, fs);
        }

        private void DrawCustomKeyButtons(SpriteBatch sb)
        {
            for (int i = 0; i < _cfg.CustomKeys.Count; i++)
            {
                var btn = _cfg.CustomKeys[i];
                Rectangle r = GetCustomKeyRect(btn);
                bool held = _customBtnsHeldNow.Contains(btn.Id);
                int fontSize = Math.Max(1, Math.Min(r.Height / 18, r.Width / Math.Max(1, btn.Label.Length * 9)));
                fontSize = Math.Clamp(fontSize, 1, Math.Max(2, _vpH / 180));
                PixelUi.DrawCustomKeyButton(sb, _pixel, _bridge, r, btn.Label, btn.Shape, held, _vpH, fontSize, 0.96f);
            }
        }

        private void DrawMinimalPill(SpriteBatch sb, Rectangle r, string label, bool active)
        {
            PixelUi.DrawPixelPill(sb, _pixel, _bridge, r, label, active ? PixelRole.Active : PixelRole.Neutral, active, _vpH);
        }

        private void DrawActionCircle(SpriteBatch sb, Rectangle r, string label, bool pressed, bool isTool)
        {
            PixelUi.DrawPixelMedallion(sb, _pixel, _bridge, r, label, isTool ? PixelRole.Tool : PixelRole.Action, pressed, _vpH);
        }

        private void DrawCircle(SpriteBatch sb, Vector2 center, float radius, Color color)
        {
            int d = Math.Max(4, (int)(radius * 2f));
            sb.Draw(_circle, new Rectangle((int)(center.X - radius), (int)(center.Y - radius), d, d), color);
        }

        private void DrawRing(SpriteBatch sb, Vector2 center, float radius, Color color)
        {
            int d = Math.Max(4, (int)(radius * 2f));
            sb.Draw(_ring, new Rectangle((int)(center.X - radius), (int)(center.Y - radius), d, d), color);
        }

        private void DrawRectOutline(SpriteBatch sb, Rectangle r, int t, Color c)
        {
            sb.Draw(_pixel, new Rectangle(r.X, r.Y, r.Width, t), c);
            sb.Draw(_pixel, new Rectangle(r.X, r.Bottom - t, r.Width, t), c);
            sb.Draw(_pixel, new Rectangle(r.X, r.Y, t, r.Height), c);
            sb.Draw(_pixel, new Rectangle(r.Right - t, r.Y, t, r.Height), c);
        }

        private bool RefreshViewport()
        {
            try
            {
                var gd = Game1.graphics?.GraphicsDevice;
                if (gd != null)
                {
                    if (gd.Viewport.Width > 0 && gd.Viewport.Height > 0)
                    {
                        _vpW = gd.Viewport.Width;
                        _vpH = gd.Viewport.Height;
                    }
                    if (gd.PresentationParameters.BackBufferWidth > 0 && gd.PresentationParameters.BackBufferHeight > 0)
                    {
                        _rawW = gd.PresentationParameters.BackBufferWidth;
                        _rawH = gd.PresentationParameters.BackBufferHeight;
                    }
                }
                if ((_vpW <= 0 || _vpH <= 0) && Game1.viewport.Width > 0 && Game1.viewport.Height > 0)
                {
                    _vpW = Game1.viewport.Width;
                    _vpH = Game1.viewport.Height;
                }
                if (_rawW <= 0 || _rawH <= 0)
                {
                    _rawW = _vpW;
                    _rawH = _vpH;
                }
            }
            catch { }
            return _vpW > 0 && _vpH > 0;
        }

        private int PeekToolbarTopUiY()
        {
            if (_cachedHudToolbar != null && _cachedHudToolbar.buttons != null && _cachedHudToolbar.buttons.Count >= 12)
            {
                if (Game1.onScreenMenus != null && Game1.onScreenMenus.Contains(_cachedHudToolbar))
                    return _cachedHudToolbar.buttons[0].bounds.Y;
                _cachedHudToolbar = null;
            }
            if (Game1.onScreenMenus != null)
            {
                for (int i = 0; i < Game1.onScreenMenus.Count; i++)
                {
                    if (Game1.onScreenMenus[i] is Toolbar tb && tb.buttons != null && tb.buttons.Count >= 12)
                    {
                        _cachedHudToolbar = tb;
                        return tb.buttons[0].bounds.Y;
                    }
                }
            }
            return -1;
        }

        private void ComputeLayout(bool force = false)
        {
            MobileControlMode effMode = EffectiveMode;
            bool isMp = false;
            try { isMp = Context.IsMultiplayer; } catch { }
            int maxItems = Game1.player != null ? Game1.player.MaxItems : 0;
            int uiW = Game1.uiViewport.Width;
            int uiH = Game1.uiViewport.Height;
            int tbTopY = (!_cfg.VerticalToolbar && maxItems > 12) ? PeekToolbarTopUiY() : -1;

            if (!force && !_editMode && _layoutValid &&
                _layoutVpW == _vpW && _layoutVpH == _vpH &&
                _layoutCfgRev == _cfg.Revision &&
                _layoutEffMode == effMode &&
                _layoutCollapsed == _topBarCollapsed &&
                _layoutIsMp == isMp &&
                _layoutMaxItems == maxItems &&
                _layoutUiW == uiW && _layoutUiH == uiH &&
                _layoutTbTopY == tbTopY)
            {
                return;
            }

            _layoutValid = !_editMode;
            _layoutVpW = _vpW;
            _layoutVpH = _vpH;
            _layoutCfgRev = _cfg.Revision;
            _layoutEffMode = effMode;
            _layoutCollapsed = _topBarCollapsed;
            _layoutIsMp = isMp;
            _layoutMaxItems = maxItems;
            _layoutUiW = uiW;
            _layoutUiH = uiH;
            _layoutTbTopY = tbTopY;

            float s = _cfg.ButtonScale;
            // On 16:9 / 19.5:9 iPhones _vpW * 0.56f >= _vpH (unchanged!); on 4:3 iPads it keeps touch buttons nicely proportioned instead of oversized!
            float unit = Math.Min(Math.Min(_vpW, _vpH), _vpW * 0.56f);

            // 1. Invisible Mode: Left Joystick Rect + 2 Tall Vertical Rectangular Bars on Right
            _invJoyRect = NormToRect(_cfg.InvJoyX, _cfg.InvJoyY, _cfg.InvJoyW, _cfg.InvJoyH);
            Rectangle rawToolBar = NormToRect(_cfg.InvToolX, _cfg.InvToolY, _cfg.InvToolW, _cfg.InvToolH);
            Rectangle rawActBar = NormToRect(_cfg.InvActX, _cfg.InvActY, _cfg.InvActW, _cfg.InvActH);
            if (_cfg.SwapRightButtons) { _invToolRect = rawActBar; _invActRect = rawToolBar; }
            else { _invToolRect = rawToolBar; _invActRect = rawActBar; }

            // 2. Visible 2-Button Mode: Circle Joystick + 2 Circular Buttons (clamped safely inside viewport bounds!)
            _visJoyRadius = GardenLang.ClampFloat(unit * _cfg.VisJoyR * s, 48f, unit * 0.25f);
            _activeJoyRadius = IsInvisibleBarMode ? GardenLang.ClampFloat(unit * 0.115f * s, 48f, unit * 0.20f) : _visJoyRadius;
            float jPad = _visJoyRadius + 10f;
            _visJoyCenter = new Vector2(
                Math.Clamp(_cfg.VisJoyX * _vpW, jPad, Math.Max(jPad, _vpW - jPad)),
                Math.Clamp(_cfg.VisJoyY * _vpH, jPad, Math.Max(jPad, _vpH - jPad)));

            int toolD = (int)GardenLang.ClampFloat(unit * _cfg.VisToolR * 2f * s, 56f, unit * 0.34f);
            int actD = (int)GardenLang.ClampFloat(unit * _cfg.VisActR * 2f * s, 56f, unit * 0.34f);
            Rectangle visTool = new Rectangle((int)(_cfg.VisToolX * _vpW - toolD * 0.5f), (int)(_cfg.VisToolY * _vpH - toolD * 0.5f), toolD, toolD);
            Rectangle visAct = new Rectangle((int)(_cfg.VisActX * _vpW - actD * 0.5f), (int)(_cfg.VisActY * _vpH - actD * 0.5f), actD, actD);
            if (_cfg.SwapRightButtons) { _visToolRect = visAct; _visActRect = visTool; }
            else { _visToolRect = visTool; _visActRect = visAct; }

            // 3. Safe Area + Multi-Column Vertical Toolbar FIRST (so Top Bar, Clock, Joystick & Action Buttons adapt dynamically to Left/Right edge & thickness!)
            _safeLeftPx = ComputeSafeLeftPx();
            _safeRightPx = ComputeSafeRightPx();
            _safeTopPx = ComputeSafeTopPx();
            _safeBottomPx = ComputeSafeBottomPx();
            if (_cfg.VerticalToolbar)
            {
                _verticalToolbar.ComputeLayout(
                    _vpW, _vpH,
                    _safeLeftPx, _safeRightPx,
                    _cfg.ToolbarSize,
                    _cfg.ToolbarColumns,
                    _cfg.ToolbarVisibleRows,
                    _cfg.ToolbarSide,
                    _cfg.ToolbarY);
            }

            // Collapsible Top Utility Bar — scales with HudScale, respects per-button HudMask, dynamically clears Vertical Toolbar & Clock!
            int minLeftClear = (_cfg.VerticalToolbar && _cfg.ToolbarSide == 0) ? (_verticalToolbar.Bounds.Right + 10) : (_safeLeftPx + 8);
            int leftX = Math.Max(minLeftClear, (int)(_cfg.TopBarX * _vpW));
            int topY = (int)(_cfg.TopBarY * _vpH);
            float hudScale = Math.Clamp(_cfg.HudScale, 0.65f, 1.50f);
            int pillH = (int)GardenLang.ClampFloat(unit * 0.056f * hudScale, 22f, unit * 0.115f);
            bool showChatBtn = isMp;
            bool showBag = _cfg.IsHudButtonVisible(0);
            bool showMap = _cfg.IsHudButtonVisible(1);
            bool showQst = _cfg.IsHudButtonVisible(2);
            bool showSave = _cfg.IsHudButtonVisible(3);
            bool showKey = _cfg.IsHudButtonVisible(4);
            bool showHide = _cfg.IsHudButtonVisible(5);
            bool showEdit = _cfg.IsHudButtonVisible(6);

            // Auto-fit Top Bar width so it NEVER collides with DayTimeMoneyBox (or Right-docked Vertical Toolbar!)
            int rightClockAndTb = _safeRightPx + Math.Max(215, (int)(_vpW * 0.21f));
            if (_cfg.VerticalToolbar && _cfg.ToolbarSide == 1 && _verticalToolbar.Bounds.Width > 0)
                rightClockAndTb += _verticalToolbar.Bounds.Width + 12;
            int maxTopBarRight = _vpW - rightClockAndTb;
            if (!_topBarCollapsed && maxTopBarRight > leftX + 140)
            {
                float estUnits = 1.10f // collapse <
                    + (showBag ? 1.85f : 0f)
                    + (showMap ? 1.85f : 0f)
                    + (showQst ? 1.85f : 0f)
                    + (showSave ? 2.15f : 0f)
                    + (showKey ? 1.85f : 0f)
                    + (_cfg.ShowEmoteButton ? 1.25f : 0f)
                    + (_cfg.AutoCombatMode ? 1.85f : 0f)
                    + (showChatBtn ? 2.15f : 0f)
                    + (showHide ? 2.15f : 0f)
                    + (showEdit ? 2.15f : 0f);
                int estSlots = 1
                    + (showBag ? 1 : 0) + (showMap ? 1 : 0) + (showQst ? 1 : 0)
                    + (showSave ? 1 : 0) + (showKey ? 1 : 0)
                    + (_cfg.ShowEmoteButton ? 1 : 0) + (_cfg.AutoCombatMode ? 1 : 0)
                    + (showChatBtn ? 1 : 0) + (showHide ? 1 : 0) + (showEdit ? 1 : 0);
                float estW = estUnits * pillH + Math.Max(0, estSlots - 1) * Math.Max(4, pillH / 5);
                float availW = maxTopBarRight - leftX;
                if (estW > availW)
                {
                    float ratio = availW / Math.Max(1f, estW);
                    pillH = Math.Max(20, (int)(pillH * ratio));
                }
            }

            int pillW = (int)(pillH * 1.85f);
            int modsW = (int)(pillH * 2.15f);
            int colW = (int)(pillH * 1.10f);
            int emoteW = (int)(pillH * 1.25f);
            int pillGap = Math.Max(4, pillH / 5);

            // Keep topY clamped cleanly inside viewport
            topY = Math.Clamp(topY, 4, Math.Max(4, _vpH - pillH - 6));

            int cx = leftX;
            _btnBagRect = Rectangle.Empty;
            _btnMapRect = Rectangle.Empty;
            _btnQuestRect = Rectangle.Empty;
            _btnSaveRect = Rectangle.Empty;
            _btnKeyRect = Rectangle.Empty;
            _btnEmoteRect = Rectangle.Empty;
            _btnCtlModeRect = Rectangle.Empty;
            _btnChatRect = Rectangle.Empty;
            _btnHideGuiRect = Rectangle.Empty;
            _btnEditRect = Rectangle.Empty;

            if (showBag)
            {
                _btnBagRect = new Rectangle(cx, topY, pillW, pillH);
                cx += pillW + pillGap;
            }

            if (!_topBarCollapsed)
            {
                if (showMap) { _btnMapRect = new Rectangle(cx, topY, pillW, pillH); cx += pillW + pillGap; }
                if (showQst) { _btnQuestRect = new Rectangle(cx, topY, pillW, pillH); cx += pillW + pillGap; }
                if (showSave) { _btnSaveRect = new Rectangle(cx, topY, modsW, pillH); cx += modsW + pillGap; }
                if (showKey) { _btnKeyRect = new Rectangle(cx, topY, pillW, pillH); cx += pillW + pillGap; }
                if (_cfg.ShowEmoteButton)
                {
                    _btnEmoteRect = new Rectangle(cx, topY, emoteW, pillH);
                    cx += emoteW + pillGap;
                }
                if (_cfg.AutoCombatMode)
                {
                    _btnCtlModeRect = new Rectangle(cx, topY, pillW, pillH);
                    cx += pillW + pillGap;
                }
                if (showChatBtn)
                {
                    _btnChatRect = new Rectangle(cx, topY, modsW, pillH);
                    cx += modsW + pillGap;
                }
                if (showHide) { _btnHideGuiRect = new Rectangle(cx, topY, modsW, pillH); cx += modsW + pillGap; }
                if (showEdit) { _btnEditRect = new Rectangle(cx, topY, modsW, pillH); cx += modsW + pillGap; }
            }

            _btnCollapseRect = new Rectangle(cx, topY, colW, pillH);
            _topBarGroupRect = new Rectangle(leftX - 4, topY - 4, (_btnCollapseRect.Right - leftX) + 8, pillH + 8);

            // Auto-Context Furniture Rotate (ROT), Preview Confirm (PUT/DAT) & Cancel (X), Weapon Special Move (SPEC) & Cutscene SKIP
            int rotW = (int)(pillH * 2.15f);
            int rotH = (int)(pillH * 1.18f);
            int rightEdgePad = Math.Max(_safeRightPx + 12, Math.Max(16, (int)(_vpW * 0.025f)));
            int rotY = (int)(_vpH * 0.34f);
            int furnGap = Math.Max(8, pillH / 4);
            _btnRotateRect = new Rectangle(_vpW - rotW - rightEdgePad, rotY, rotW, rotH);
            _btnFurnPlaceRect = new Rectangle(_vpW - rotW - rightEdgePad, rotY + rotH + furnGap, rotW, rotH);
            _btnFurnCancelRect = new Rectangle(_vpW - rotW - rightEdgePad, rotY + (rotH + furnGap) * 2, rotW, rotH);
            _btnSpecRect = new Rectangle(_vpW - rotW - rightEdgePad, rotY, rotW, rotH);
            // Exact 22:15 pixel-perfect integer scale matching vanilla/Cat Valley UI Skip sprite (Game1.mouseCursors 205,406,22,15)
            int skipScale = Math.Clamp((int)Math.Round(unit * 0.0068f), 3, 6);
            int skipW = 22 * skipScale;
            int skipH = 15 * skipScale;
            int skipRightPad = Math.Max(_safeRightPx + 24, Math.Max(36, (int)(_vpW * 0.055f)));
            int skipTopPad = Math.Max(38, (int)(_vpH * 0.085f));
            _btnSkipEventRect = new Rectangle(_vpW - skipW - skipRightPad, skipTopPad, skipW, skipH);

            // 1-Tap Left-Handed Mirror Layout (WYSIWYG in both Gameplay AND Edit Layout!)
            if (_cfg.LeftHandedMobile)
            {
                Rectangle MirrorX(Rectangle r) => new Rectangle(_vpW - r.Right, r.Y, r.Width, r.Height);
                _invJoyRect = MirrorX(_invJoyRect);
                _invToolRect = MirrorX(_invToolRect);
                _invActRect = MirrorX(_invActRect);
                _visJoyCenter = new Vector2(_vpW - _visJoyCenter.X, _visJoyCenter.Y);
                _visToolRect = MirrorX(_visToolRect);
                _visActRect = MirrorX(_visActRect);
                _btnRotateRect = MirrorX(_btnRotateRect);
                _btnFurnPlaceRect = MirrorX(_btnFurnPlaceRect);
                _btnFurnCancelRect = MirrorX(_btnFurnCancelRect);
                _btnSpecRect = MirrorX(_btnSpecRect);
            }

            // Auto-clear VerticalToolbar (BOTH Left and Right docking!) so NEITHER Joystick NOR Action Buttons overlap it!
            if (_cfg.VerticalToolbar && !_editMode && _verticalToolbar.Bounds.Width > 0)
            {
                if (_cfg.ToolbarSide == 0)
                {
                    int minX = _verticalToolbar.Bounds.Right + 8;
                    if (!_cfg.LeftHandedMobile)
                    {
                        if (_invJoyRect.X < minX && _invJoyRect.Right > minX + 60)
                        {
                            int delta = minX - _invJoyRect.X;
                            _invJoyRect = new Rectangle(minX, _invJoyRect.Y, Math.Max(60, _invJoyRect.Width - delta), _invJoyRect.Height);
                        }
                        if (_visJoyCenter.X - _visJoyRadius < minX)
                            _visJoyCenter = new Vector2(minX + _visJoyRadius + 4, _visJoyCenter.Y);
                    }
                    else
                    {
                        int leftMostInv = Math.Min(_invToolRect.X, _invActRect.X);
                        if (leftMostInv < minX)
                        {
                            int shift = minX - leftMostInv;
                            _invToolRect = new Rectangle(_invToolRect.X + shift, _invToolRect.Y, _invToolRect.Width, _invToolRect.Height);
                            _invActRect = new Rectangle(_invActRect.X + shift, _invActRect.Y, _invActRect.Width, _invActRect.Height);
                        }
                        int leftMostVis = Math.Min(_visToolRect.X, _visActRect.X);
                        if (leftMostVis < minX)
                        {
                            int shift = minX - leftMostVis;
                            _visToolRect = new Rectangle(_visToolRect.X + shift, _visToolRect.Y, _visToolRect.Width, _visToolRect.Height);
                            _visActRect = new Rectangle(_visActRect.X + shift, _visActRect.Y, _visActRect.Width, _visActRect.Height);
                        }
                        if (_btnRotateRect.X < minX) _btnRotateRect = new Rectangle(minX, _btnRotateRect.Y, _btnRotateRect.Width, _btnRotateRect.Height);
                        if (_btnFurnPlaceRect.X < minX) _btnFurnPlaceRect = new Rectangle(minX, _btnFurnPlaceRect.Y, _btnFurnPlaceRect.Width, _btnFurnPlaceRect.Height);
                        if (_btnFurnCancelRect.X < minX) _btnFurnCancelRect = new Rectangle(minX, _btnFurnCancelRect.Y, _btnFurnCancelRect.Width, _btnFurnCancelRect.Height);
                        if (_btnSpecRect.X < minX) _btnSpecRect = new Rectangle(minX, _btnSpecRect.Y, _btnSpecRect.Width, _btnSpecRect.Height);
                    }
                }
                else
                {
                    int maxX = _verticalToolbar.Bounds.Left - 8;
                    if (!_cfg.LeftHandedMobile)
                    {
                        int rightMostInv = Math.Max(_invToolRect.Right, _invActRect.Right);
                        if (rightMostInv > maxX)
                        {
                            int shift = rightMostInv - maxX;
                            _invToolRect = new Rectangle(Math.Max(8, _invToolRect.X - shift), _invToolRect.Y, _invToolRect.Width, _invToolRect.Height);
                            _invActRect = new Rectangle(Math.Max(8, _invActRect.X - shift), _invActRect.Y, _invActRect.Width, _invActRect.Height);
                        }
                        int rightMostVis = Math.Max(_visToolRect.Right, _visActRect.Right);
                        if (rightMostVis > maxX)
                        {
                            int shift = rightMostVis - maxX;
                            _visToolRect = new Rectangle(Math.Max(8, _visToolRect.X - shift), _visToolRect.Y, _visToolRect.Width, _visToolRect.Height);
                            _visActRect = new Rectangle(Math.Max(8, _visActRect.X - shift), _visActRect.Y, _visActRect.Width, _visActRect.Height);
                        }
                        if (_btnRotateRect.Right > maxX) _btnRotateRect = new Rectangle(Math.Max(8, maxX - _btnRotateRect.Width), _btnRotateRect.Y, _btnRotateRect.Width, _btnRotateRect.Height);
                        if (_btnFurnPlaceRect.Right > maxX) _btnFurnPlaceRect = new Rectangle(Math.Max(8, maxX - _btnFurnPlaceRect.Width), _btnFurnPlaceRect.Y, _btnFurnPlaceRect.Width, _btnFurnPlaceRect.Height);
                        if (_btnFurnCancelRect.Right > maxX) _btnFurnCancelRect = new Rectangle(Math.Max(8, maxX - _btnFurnCancelRect.Width), _btnFurnCancelRect.Y, _btnFurnCancelRect.Width, _btnFurnCancelRect.Height);
                        if (_btnSpecRect.Right > maxX) _btnSpecRect = new Rectangle(Math.Max(8, maxX - _btnSpecRect.Width), _btnSpecRect.Y, _btnSpecRect.Width, _btnSpecRect.Height);
                    }
                    else
                    {
                        if (_invJoyRect.Right > maxX && maxX - _invJoyRect.X > 60)
                            _invJoyRect = new Rectangle(_invJoyRect.X, _invJoyRect.Y, Math.Max(60, maxX - _invJoyRect.X), _invJoyRect.Height);
                        if (_visJoyCenter.X + _visJoyRadius > maxX)
                            _visJoyCenter = new Vector2(Math.Max(_visJoyRadius + 8, maxX - _visJoyRadius - 4), _visJoyCenter.Y);
                    }
                }
            }

            // Compact ROW quick-switch pill right beside Toolbar (only when custom Top Utility Bar is ON, Vertical Toolbar is OFF, and MaxItems > 12)
            _btnToolbarRowRect = Rectangle.Empty;
            if (!_cfg.VerticalToolbar && _cfg.ShowTopUtility && Game1.player != null && Game1.player.MaxItems > 12 && TryGetToolbarViewportBounds(out Rectangle tbR))
            {
                int rowW = Math.Max(42, (int)(tbR.Height * 0.92f));
                int rowH = Math.Max(30, (int)(tbR.Height * 0.78f));
                int rx = tbR.Right + Math.Max(6, rowW / 7);
                if (rx + rowW > _vpW - _safeRightPx - 8)
                    rx = Math.Max(_safeLeftPx + 8, tbR.X - rowW - Math.Max(6, rowW / 7));
                int ry = tbR.Y + (tbR.Height - rowH) / 2;
                _btnToolbarRowRect = new Rectangle(rx, ry, rowW, rowH);
            }

            // Context Menu Helper Bar (clear of left Dynamic Island / Notch!)
            int mx0 = Math.Max(_safeLeftPx + 10, (int)Math.Max(_vpW * 0.048f, unit * 0.06f));
            int mx = mx0;
            int my = (int)Math.Max(unit * 0.022f, 12f);
            _ctxQuestEscRect = new Rectangle(mx0, my, pillW, pillH);
            _ctxX1Rect   = new Rectangle(mx, my, pillW, pillH); mx += pillW + pillGap;
            _ctxHalfRect = new Rectangle(mx, my, pillW, pillH); mx += pillW + pillGap;
            _ctxXferRect = new Rectangle(mx, my, modsW, pillH); mx += modsW + pillGap;
            _ctxKeyRect  = new Rectangle(mx, my, pillW, pillH); mx += pillW + pillGap;
            _ctxEscRect  = new Rectangle(mx, my, pillW, pillH);

            // Multi-Slot Stardew-Pixel Save Menu Modal Layout (100% dynamic, never hardcoded!)
            int spw = GardenLang.ClampInt((int)(_vpW * 0.68f), 420, _vpW - 40);
            int sph = GardenLang.ClampInt((int)(_vpH * 0.76f), 280, _vpH - 32);
            _savePanelRect = new Rectangle((_vpW - spw) / 2, (_vpH - sph) / 2, spw, sph);
            int sPad = Math.Max(14, (int)(unit * 0.022f));
            int sClose = Math.Max(34, (int)(sph * 0.105f));
            _saveCloseRect = new Rectangle(_savePanelRect.Right - sClose - sPad, _savePanelRect.Y + sPad, sClose, sClose);

            int sBtnH = Math.Max(38, (int)(sph * 0.135f));
            int sBtnY = _savePanelRect.Bottom - sPad - sBtnH;
            int sBtnGap = Math.Max(10, sPad / 2);
            int sAvailW = spw - sPad * 2 - sBtnGap * 2;
            int sNewW = (int)(sAvailW * 0.36f);
            int sLoadW = (int)(sAvailW * 0.40f);
            int sDelW = sAvailW - sNewW - sLoadW;
            _saveNewBtnRect = new Rectangle(_savePanelRect.X + sPad, sBtnY, sNewW, sBtnH);
            _saveLoadBtnRect = new Rectangle(_saveNewBtnRect.Right + sBtnGap, sBtnY, sLoadW, sBtnH);
            _saveDelBtnRect = new Rectangle(_saveLoadBtnRect.Right + sBtnGap, sBtnY, sDelW, sBtnH);

            int sScrollW = Math.Max(36, (int)(spw * 0.068f));
            int sListTop = _saveCloseRect.Bottom + Math.Max(8, sPad / 2);
            int sListH = Math.Max(120, sBtnY - sListTop - Math.Max(10, sPad / 2));
            _saveListRect = new Rectangle(_savePanelRect.X + sPad, sListTop, spw - sPad * 2 - sScrollW - sBtnGap, sListH);
            int sHalfScrollH = (sListH - sBtnGap) / 2;
            _saveUpBtnRect = new Rectangle(_saveListRect.Right + sBtnGap, sListTop, sScrollW, sHalfScrollH);
            _saveDnBtnRect = new Rectangle(_saveListRect.Right + sBtnGap, sListTop + sHalfScrollH + sBtnGap, sScrollW, sListH - sHalfScrollH - sBtnGap);

            // 4. Movable / Top<->Bottom flippable Edit Layout toolbar (Move/Flip / +Key / Auto / MAG / Undo / Reset / Cancel / Save)
            int ebH = (int)GardenLang.ClampFloat(unit * 0.062f, 34f, unit * 0.084f);
            int ebW = (int)(ebH * 1.82f);
            int ebShortW = (int)(ebH * 1.62f);
            int ebMoveW = (int)(ebH * 1.52f);
            int ebGap = Math.Max(5, ebH / 7);
            int pad = Math.Max(7, ebH / 5);
            int totalW = ebMoveW + ebShortW * 3 + ebW * 4 + ebGap * 7 + pad * 2;
            int maxAvailW = Math.Max(280, _vpW - _safeLeftPx - _safeRightPx - 16);
            if (totalW > maxAvailW)
            {
                float sc = maxAvailW / (float)totalW;
                ebW = Math.Max(42, (int)(ebW * sc));
                ebShortW = Math.Max(38, (int)(ebShortW * sc));
                ebMoveW = Math.Max(38, (int)(ebMoveW * sc));
                ebGap = Math.Max(3, (int)(ebGap * sc));
                pad = Math.Max(4, (int)(pad * sc));
                totalW = ebMoveW + ebShortW * 3 + ebW * 4 + ebGap * 7 + pad * 2;
            }
            int totalH = ebH + pad * 2;
            int minTbX = Math.Max(6, _safeLeftPx + 4);
            int maxTbX = Math.Max(minTbX, _vpW - totalW - Math.Max(6, _safeRightPx + 4));
            int tbX = GardenLang.ClampInt((int)Math.Round(_editBarNormX * _vpW - totalW * 0.5f), minTbX, maxTbX);
            int tbY = GardenLang.ClampInt((int)Math.Round(_editBarNormY * _vpH), Math.Max(6, _safeTopPx + 4), Math.Max(6, _vpH - _safeBottomPx - totalH - 6));

            _editToolbarRect = new Rectangle(tbX, tbY, totalW, totalH);
            int bx = tbX + pad;
            _editBarMoveBtnRect = new Rectangle(bx, tbY + pad, ebMoveW, ebH); bx += ebMoveW + ebGap;
            _editAddKeyBtnRect  = new Rectangle(bx, tbY + pad, ebW, ebH); bx += ebW + ebGap;
            _editAutoBtnRect    = new Rectangle(bx, tbY + pad, ebShortW, ebH); bx += ebShortW + ebGap;
            _editMagnetBtnRect  = new Rectangle(bx, tbY + pad, ebShortW, ebH); bx += ebShortW + ebGap;
            _editUndoBtnRect    = new Rectangle(bx, tbY + pad, ebShortW, ebH); bx += ebShortW + ebGap;
            _editResetBtnRect   = new Rectangle(bx, tbY + pad, ebW, ebH); bx += ebW + ebGap;
            _editCancelBtnRect  = new Rectangle(bx, tbY + pad, ebW, ebH); bx += ebW + ebGap;
            _editSaveBtnRect    = new Rectangle(bx, tbY + pad, ebW, ebH);

            // 4b. Contextual Selected-Element Inspector Bar (Micro-Nudge, Size Step, Shape Lock, Match All, Tidy Align, Delete)
            _editInspectorRect = Rectangle.Empty;
            _inspLabelRect = Rectangle.Empty;
            _inspLeftRect = Rectangle.Empty;
            _inspUpRect = Rectangle.Empty;
            _inspDownRect = Rectangle.Empty;
            _inspRightRect = Rectangle.Empty;
            _inspMinusRect = Rectangle.Empty;
            _inspPlusRect = Rectangle.Empty;
            _inspShapeRect = Rectangle.Empty;
            _inspMatchRect = Rectangle.Empty;
            _inspTidyRect = Rectangle.Empty;
            _inspFlipSideRect = Rectangle.Empty;
            _inspDelRect = Rectangle.Empty;

            if (_editMode && _editSelected != EditTarget.None && _editSelected != EditTarget.EditMenuBar)
            {
                bool isCk = (_editSelected == EditTarget.CustomKey);
                bool hasTidy = isCk && _cfg.CustomKeys.Count >= 2;
                bool isTb = (_editSelected == EditTarget.Toolbar);

                int ih = (int)GardenLang.ClampFloat(unit * 0.056f, 32f, unit * 0.076f);
                int iPad = Math.Max(6, ih / 5);
                int iGap = Math.Max(4, ih / 8);
                int iLblW = (int)(ih * 2.55f);
                int iSqW = (int)(ih * 1.04f);
                int iActW = (int)(ih * 1.58f);

                int countSq = 6; // < ^ v > - +
                int countAct = isCk ? (hasTidy ? 4 : 3) : (isTb ? 1 : 0);
                int totalItems = 1 + countSq + countAct;
                int iTotalW = iPad * 2 + iLblW + iSqW * countSq + iActW * countAct + iGap * (totalItems - 1);

                if (iTotalW > maxAvailW)
                {
                    float isc = maxAvailW / (float)iTotalW;
                    iLblW = Math.Max(54, (int)(iLblW * isc));
                    iSqW = Math.Max(26, (int)(iSqW * isc));
                    iActW = Math.Max(40, (int)(iActW * isc));
                    iGap = Math.Max(2, (int)(iGap * isc));
                    iPad = Math.Max(4, (int)(iPad * isc));
                    iTotalW = iPad * 2 + iLblW + iSqW * countSq + iActW * countAct + iGap * (totalItems - 1);
                }
                int iTotalH = ih + iPad * 2;
                int ix = Math.Clamp((_vpW - iTotalW) / 2, minTbX, Math.Max(minTbX, _vpW - iTotalW - Math.Max(6, _safeRightPx + 4)));
                int bottomY = Math.Max(Math.Max(6, _safeTopPx + 4), _vpH - _safeBottomPx - iTotalH - 8);
                int topSlotY = Math.Max(6, _safeTopPx + 6);
                int iy = (_editBarNormY < 0.45f) ? bottomY : topSlotY;

                // Auto-avoid overlapping the currently selected control if possible!
                Rectangle selR = (_editSelected == EditTarget.CustomKey)
                    ? GetCustomKeyRect(FindCustomKeyById(_editSelectedCustomId))
                    : GetEditRect(_editSelected);
                var candInsp = new Rectangle(ix, iy, iTotalW, iTotalH);
                if (!selR.IsEmpty && candInsp.Intersects(selR))
                {
                    int altY = (iy == bottomY) ? topSlotY : bottomY;
                    var altCand = new Rectangle(ix, altY, iTotalW, iTotalH);
                    if (!altCand.Intersects(_editToolbarRect) && !altCand.Intersects(selR))
                        iy = altY;
                }

                _editInspectorRect = new Rectangle(ix, iy, iTotalW, iTotalH);
                int icx = ix + iPad;
                int icy = iy + iPad;
                _inspLabelRect = new Rectangle(icx, icy, iLblW, ih); icx += iLblW + iGap;
                _inspLeftRect  = new Rectangle(icx, icy, iSqW, ih); icx += iSqW + iGap;
                _inspUpRect    = new Rectangle(icx, icy, iSqW, ih); icx += iSqW + iGap;
                _inspDownRect  = new Rectangle(icx, icy, iSqW, ih); icx += iSqW + iGap;
                _inspRightRect = new Rectangle(icx, icy, iSqW, ih); icx += iSqW + iGap;
                _inspMinusRect = new Rectangle(icx, icy, iSqW, ih); icx += iSqW + iGap;
                _inspPlusRect  = new Rectangle(icx, icy, iSqW, ih); icx += iSqW + iGap;

                if (isCk)
                {
                    _inspShapeRect = new Rectangle(icx, icy, iActW, ih); icx += iActW + iGap;
                    _inspMatchRect = new Rectangle(icx, icy, iActW, ih); icx += iActW + iGap;
                    if (hasTidy)
                    {
                        _inspTidyRect = new Rectangle(icx, icy, iActW, ih); icx += iActW + iGap;
                    }
                    _inspDelRect = new Rectangle(icx, icy, iActW, ih);
                }
                else if (isTb)
                {
                    _inspFlipSideRect = new Rectangle(icx, icy, iActW, ih);
                }
            }

            // 5. In-Game PC Key Picker modal rect (with Done button for rapid multi-add!)
            int pw = (int)(_vpW * 0.84f);
            int ph = (int)(_vpH * 0.78f);
            _pickerPanelRect = new Rectangle((_vpW - pw) / 2, (_vpH - ph) / 2, pw, ph);
            int closeS = Math.Max(34, ph / 11);
            _pickerCloseRect = new Rectangle(_pickerPanelRect.Right - closeS - 12, _pickerPanelRect.Y + 10, closeS, closeS);
            int doneW = Math.Max(78, (int)(closeS * 2.15f));
            _pickerDoneRect = new Rectangle(_pickerCloseRect.Left - doneW - 10, _pickerCloseRect.Y, doneW, closeS);
        }

        private Rectangle NormToRect(float nx, float ny, float nw, float nh)
        {
            int x = (int)Math.Round(nx * _vpW);
            int y = (int)Math.Round(ny * _vpH);
            int w = Math.Max(44, (int)Math.Round(nw * _vpW));
            int h = Math.Max(56, (int)Math.Round(nh * _vpH));
            return new Rectangle(x, y, w, h);
        }

        private Vector2 MapRawToViewport(Vector2 raw)
        {
            if (_rawW <= 0 || _rawH <= 0 || _vpW <= 0 || _vpH <= 0)
                return raw;
            return new Vector2(raw.X / _rawW * _vpW, raw.Y / _rawH * _vpH);
        }

        private Point ViewportToRaw(Vector2 vp)
        {
            if (_rawW <= 0 || _rawH <= 0 || _vpW <= 0 || _vpH <= 0)
                return new Point((int)Math.Round(vp.X), (int)Math.Round(vp.Y));
            return new Point(
                Math.Clamp((int)Math.Round(vp.X / _vpW * _rawW), 0, _rawW - 1),
                Math.Clamp((int)Math.Round(vp.Y / _vpH * _rawH), 0, _rawH - 1));
        }

        private Point ViewportToUi(Vector2 vp)
        {
            int uiW = Game1.uiViewport.Width;
            int uiH = Game1.uiViewport.Height;
            if (uiW <= 0 || uiH <= 0 || _vpW <= 0 || _vpH <= 0)
                return new Point((int)vp.X, (int)vp.Y);
            return new Point((int)(vp.X * uiW / _vpW), (int)(vp.Y * uiH / _vpH));
        }

        private Vector2 UiToViewport(Point uiPt)
        {
            int uiW = Game1.uiViewport.Width;
            int uiH = Game1.uiViewport.Height;
            if (uiW <= 0 || uiH <= 0 || _vpW <= 0 || _vpH <= 0)
                return new Vector2(uiPt.X, uiPt.Y);
            return new Vector2(uiPt.X * (float)_vpW / uiW, uiPt.Y * (float)_vpH / uiH);
        }

        private Vector2 ViewportToWorld(Vector2 vp)
        {
            float wx = Game1.viewport.X + vp.X * (Game1.viewport.Width / (float)Math.Max(1, _vpW));
            float wy = Game1.viewport.Y + vp.Y * (Game1.viewport.Height / (float)Math.Max(1, _vpH));
            return new Vector2(wx, wy);
        }

        private Vector2 WorldToViewport(Vector2 world)
        {
            float sx = (world.X - Game1.viewport.X) * (_vpW / (float)Math.Max(1, Game1.viewport.Width));
            float sy = (world.Y - Game1.viewport.Y) * (_vpH / (float)Math.Max(1, Game1.viewport.Height));
            return new Vector2(sx, sy);
        }

        private void GetMenuPillNormalizedSize(out float normW, out float normH)
        {
            float sc = _cfg.EffectivePcKeyScale;
            Rectangle pill = !_btnBagRect.IsEmpty ? _btnBagRect
                : !_btnMapRect.IsEmpty ? _btnMapRect
                : !_btnQuestRect.IsEmpty ? _btnQuestRect
                : !_btnKeyRect.IsEmpty ? _btnKeyRect : Rectangle.Empty;
            float unit = Math.Min(Math.Min(_vpW, _vpH), _vpW * 0.56f);
            int h = !pill.IsEmpty ? pill.Height
                : !_btnCollapseRect.IsEmpty ? _btnCollapseRect.Height
                : (int)GardenLang.ClampFloat(unit * 0.056f * Math.Clamp(_cfg.HudScale, 0.65f, 1.50f), 22f, unit * 0.115f);
            int w = !pill.IsEmpty ? pill.Width : (int)(h * 1.85f);
            normW = w / (Math.Max(1, _vpW) * sc);
            normH = h / (Math.Max(1, _vpH) * sc);
        }

        private void EnsureTextures(GraphicsDevice gd)
        {
            if (_pixel != null && !_pixel.IsDisposed)
                return;

            _pixel = new Texture2D(gd, 1, 1);
            _pixel.SetData(new[] { Color.White });

            const int sz = 128;
            float r = sz * 0.5f;
            var fillData = new Color[sz * sz];
            var ringData = new Color[sz * sz];

            for (int y = 0; y < sz; y++)
            {
                for (int x = 0; x < sz; x++)
                {
                    float dx = (x + 0.5f) - r;
                    float dy = (y + 0.5f) - r;
                    float d = (float)Math.Sqrt(dx * dx + dy * dy);
                    int idx = y * sz + x;

                    float fillAlpha = Math.Clamp(r - 1.5f - d, 0f, 1f);
                    fillData[idx] = Color.White * fillAlpha;

                    float ringDist = Math.Abs(d - (r - 4.0f));
                    float ringAlpha = Math.Clamp(2.8f - ringDist, 0f, 1f);
                    ringData[idx] = Color.White * ringAlpha;
                }
            }

            _circle = new Texture2D(gd, sz, sz);
            _circle.SetData(fillData);

            _ring = new Texture2D(gd, sz, sz);
            _ring.SetData(ringData);
        }
    }
}

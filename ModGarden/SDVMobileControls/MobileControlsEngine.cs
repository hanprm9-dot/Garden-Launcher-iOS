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
    internal sealed class MobileControlsEngine
    {
        private readonly MobileConfig _cfg;
        private readonly IMonitor _monitor;
        private readonly MobileSaveSlotManager _saveSlots;
        private readonly LanCoopHelper _lanCoop;
        private readonly MobileInventoryShopHelper _invShop = new MobileInventoryShopHelper();
        private readonly MobileMinigamePad _minigamePad = new MobileMinigamePad();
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

        public void OnReturnedToTitle()
        {
            _lanCoop.StopScan();
            if (_editMode) ExitEditLayoutMode();
            if (_saveMenuOpen) CloseSaveMenu(flushExternal: false);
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

        public MobileControlMode CurrentMode => EffectiveMode;
        public bool IsPureGamepadMode => _cfg.PureGamepadMode;
        public bool IsMobileModeActive => !_cfg.PureGamepadMode;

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
            if (Game1.activeClickableMenu != null || IsBlockingCutsceneActive() || Game1.dialogueUp || Game1.paused)
                return false;
            if (Game1.currentMinigame != null && MobileMinigamePad.DetectCurrentArcadeMinigame() == MobileMinigamePad.ArcadeKind.None)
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

        private void ClearEditDragAndSnapState()
        {
            _editTouchId = -1;
            _editDragTarget = EditTarget.None;
            _editDragCustomId = -1;
            _editResizing = false;
            _editDragStarted = false;
            _editDragSnapshotPushed = false;
            _editBarDragged = false;
            _activeSnapGuides.Clear();
            _activeSnapGaps.Clear();
            _snappedPeerCustomIds.Clear();
            _snappedPeerTarget = EditTarget.None;
            _snapLockXValid = false;
            _snapLockYValid = false;
            _snapLockXKey = 0;
            _snapLockYKey = 0;
            _snapLastResizeKey = 0;
            _editLiveBadgeText = null;
            _editPinchActive = false;
            _editPinchIdA = -1;
            _editPinchIdB = -1;
            _editNudgeTouchId = -1;
            _editNudgeDx = 0;
            _editNudgeDy = 0;
            _editNudgeHoldFrames = 0;
        }

        private void PushEditUndoSnapshot()
        {
            if (_editUndoStack.Count >= 25)
                _editUndoStack.RemoveAt(0);
            _editUndoStack.Add(_cfg.CaptureLayoutSnapshot());
        }

        private void EnterEditLayoutMode()
        {
            _gamepadHideHud = false;
            ResetGameplayState();
            _editMode = true;
            _keyPickerOpen = false;
            _pickerStatusText = null;
            _editUndoStack.Clear();
            _editEntrySnapshot = _cfg.CaptureLayoutSnapshot();
            ClearEditDragAndSnapState();

            if (_cfg.CustomKeys.Count > 0 && _cfg.Mode == MobileControlMode.TapToMove)
            {
                _editSelected = EditTarget.CustomKey;
                _editSelectedCustomId = _cfg.CustomKeys[0].Id;
            }
            else if (_cfg.Mode != MobileControlMode.TapToMove)
            {
                _editSelected = EditTarget.Tool;
                _editSelectedCustomId = -1;
            }
            else if (_cfg.ShowTopUtility)
            {
                _editSelected = EditTarget.TopBar;
                _editSelectedCustomId = -1;
            }
            else
            {
                _editSelected = EditTarget.None;
                _editSelectedCustomId = -1;
            }

            ModEntry.ExternalInput?.SetManagedSuppressed(true);
            ModEntry.ExternalInput?.FlushFarmerMovementAndState(restoreAutoRun: false);
            ComputeLayout(force: true);
        }

        private void ExitEditLayoutMode()
        {
            bool wasEdit = _editMode;
            _editMode = false;
            _keyPickerOpen = false;
            _pickerStatusText = null;
            _editUndoStack.Clear();
            _editEntrySnapshot = null;
            ClearEditDragAndSnapState();
            ResetGameplayState();
            if (wasEdit)
            {
                ModEntry.ExternalInput?.SetManagedSuppressed(IsUiOverlayBlockingExternalInput(_lastPadObj));
                ModEntry.ExternalInput?.FlushFarmerMovementAndState(restoreAutoRun: true);
            }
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

            double nowSec = gameTime != null ? gameTime.TotalGameTime.TotalSeconds : Environment.TickCount64 / 1000.0;
            IClickableMenu topMenu = GetTopmostMenu(rawMenu);
            if (topMenu is CharacterCustomization cc && RefreshViewport())
            {
                TouchCollection touches = TouchPanel.GetState();
                for (int i = 0; i < touches.Count; i++)
                {
                    if (touches[i].State == TouchLocationState.Pressed)
                    {
                        Point ui = ViewportToUi(MapRawToViewport(touches[i].Position));
                        if (TryTapCharacterCustomizationTextBox(pad, br, cc, ui))
                            return;
                    }
                }
            }
            PollAutoKeyboard(pad, br, nowSec, topMenu);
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
            if (topMenu is NamingMenu || topMenu is TitleTextInputMenu || topMenu is CharacterCustomization)
                return true;
            if (Game1.keyboardDispatcher != null && Game1.keyboardDispatcher.Subscriber != null)
                return true;
            return false;
        }

        private static bool EnsureNativeKbResolved()
        {
            if (!_nativeKbResolved)
            {
                _nativeKbResolved = true;
                try
                {
                    IntPtr pShow = MobileDarwinDlsym(new IntPtr(-2), "sdv_kb_show");
                    IntPtr pPoll = MobileDarwinDlsym(new IntPtr(-2), "sdv_kb_poll");
                    IntPtr pAct = MobileDarwinDlsym(new IntPtr(-2), "sdv_kb_is_active");
                    if (pShow != IntPtr.Zero && pPoll != IntPtr.Zero)
                    {
                        _nativeKbShow = Marshal.GetDelegateForFunctionPointer<NativeKbShowDelegate>(pShow);
                        _nativeKbPoll = Marshal.GetDelegateForFunctionPointer<NativeKbPollDelegate>(pPoll);
                        if (pAct != IntPtr.Zero)
                            _nativeKbIsActive = Marshal.GetDelegateForFunctionPointer<NativeKbIsActiveDelegate>(pAct);
                    }
                }
                catch { }
            }
            bool ok = _nativeKbShow != null && _nativeKbPoll != null;
            // Bug #35: Permanently suppress legacy SDViOS.Input.VirtualKeyboardManager once native SDVKeyboardInputVC is resolved
            // so VirtualKeyboardManager.Update() never races 1 tick earlier to pop the old UIAlertController!
            if (ok)
                SetHostVkmActiveFlag(true);
            return ok;
        }

        private static void SetHostVkmActiveFlag(bool paused)
        {
            try
            {
                if (!_hostVkmResolved)
                {
                    _hostVkmResolved = true;
                    foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
                    {
                        if (asm.GetName().Name == "SDViOS")
                        {
                            Type t = asm.GetType("SDViOS.Input.VirtualKeyboardManager", false);
                            _hostVkmActiveField = t?.GetField("_isKeyboardActive", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
                            break;
                        }
                    }
                }
                _hostVkmActiveField?.SetValue(null, paused);
            }
            catch { }
        }

        private static string GuessKeyboardPromptTitle(IKeyboardSubscriber sub, IClickableMenu topMenu)
        {
            if (sub is TextBox tb)
            {
                if (topMenu is CharacterCustomization cc)
                {
                    try
                    {
                        if (ReferenceEquals(tb, CcNameBoxField?.GetValue(cc))) return GardenLang.L("Farmer Name", "Tên nhân vật");
                        if (ReferenceEquals(tb, CcFarmBoxField?.GetValue(cc))) return GardenLang.L("Farm Name", "Tên nông trại");
                        if (ReferenceEquals(tb, CcFavBoxField?.GetValue(cc))) return GardenLang.L("Favorite Thing", "Điều bạn yêu thích");
                    }
                    catch { }
                }
                if (!string.IsNullOrWhiteSpace(tb.TitleText))
                    return tb.TitleText;
            }
            if (topMenu is NamingMenu) return GardenLang.L("Enter Name", "Nhập tên");
            return GardenLang.L("Enter Text", "Nhập chữ");
        }

        private void TriggerKeyboardSmart(object pad, PadBridge br, IKeyboardSubscriber explicitSub = null, IClickableMenu topMenu = null)
        {
            IKeyboardSubscriber target = explicitSub ?? Game1.keyboardDispatcher?.Subscriber;

            // On CharacterCustomization, if user tapped the manual KEY pill before tapping a field, pick first empty box (or nameBox)!
            if (target == null && topMenu is CharacterCustomization cc)
            {
                try
                {
                    var nb = CcNameBoxField?.GetValue(cc) as TextBox;
                    var fb = CcFarmBoxField?.GetValue(cc) as TextBox;
                    var vb = CcFavBoxField?.GetValue(cc) as TextBox;
                    if (nb != null && string.IsNullOrWhiteSpace(nb.Text)) target = nb;
                    else if (fb != null && string.IsNullOrWhiteSpace(fb.Text)) target = fb;
                    else if (vb != null && string.IsNullOrWhiteSpace(vb.Text)) target = vb;
                    else target = nb ?? fb ?? vb;
                    if (target is TextBox chosen)
                    {
                        if (nb != null) nb.Selected = ReferenceEquals(nb, chosen);
                        if (fb != null) fb.Selected = ReferenceEquals(fb, chosen);
                        if (vb != null) vb.Selected = ReferenceEquals(vb, chosen);
                        if (Game1.keyboardDispatcher != null) Game1.keyboardDispatcher.Subscriber = chosen;
                    }
                }
                catch { }
            }

            if (EnsureNativeKbResolved())
            {
                string title = GuessKeyboardPromptTitle(target, topMenu);
                string initial = "";
                if (target is TextBox tb)
                {
                    initial = tb.Text ?? "";
                }
                else if (target != null)
                {
                    try
                    {
                        var tp = target.GetType().GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        initial = (tp?.GetValue(target) as string) ?? "";
                    }
                    catch { }
                }

                // Prevent legacy VirtualKeyboardManager from racing or wedging _isKeyboardActive on iOS 26/27!
                SetHostVkmActiveFlag(true);
                int ok = 0;
                try { ok = _nativeKbShow(title, initial); } catch { ok = 0; }
                if (ok != 0)
                {
                    _nativeKbTarget = target;
                    _nativeKbActive = true;
                    _lastKbSubscriber = target;
                    return;
                }
            }

            br?.TriggerVirtualKeyboard(pad);
        }

        private bool PollNativeKeyboardResult(object pad, PadBridge br)
        {
            if (!_nativeKbActive && !(_nativeKbIsActive != null && _nativeKbIsActive() != 0))
                return false;
            if (!EnsureNativeKbResolved())
            {
                _nativeKbActive = false;
                return false;
            }

            int st = 0;
            try { st = _nativeKbPoll(_nativeKbBuf, _nativeKbBuf.Length); } catch { st = 0; }

            if (st == 1)
            {
                _nativeKbActive = true;
                SetHostVkmActiveFlag(true);
                return true; // Native iOS keyboard alert is currently open
            }

            _nativeKbActive = false;
            // Bug #35: Keep _hostVkmActiveField == true permanently while native KB is resolved!
            SetHostVkmActiveFlag(true);
            IKeyboardSubscriber target = _nativeKbTarget ?? Game1.keyboardDispatcher?.Subscriber;
            _nativeKbTarget = null;

            if (st == 2)
            {
                int len = 0;
                while (len < _nativeKbBuf.Length && _nativeKbBuf[len] != 0) len++;
                string text = len > 0 ? Encoding.UTF8.GetString(_nativeKbBuf, 0, len) : string.Empty;
                ApplyNativeKeyboardText(target, text);
            }
            else if (st == 3)
            {
                try
                {
                    if (target != null) target.Selected = false;
                    if (Game1.keyboardDispatcher != null && ReferenceEquals(Game1.keyboardDispatcher.Subscriber, target))
                        Game1.keyboardDispatcher.Subscriber = null;
                }
                catch { }
            }
            _lastAutoKbSec = Environment.TickCount64 / 1000.0;
            br?.ResetVirtualPad(pad);
            return false;
        }

        private static void ApplyNativeKeyboardText(IKeyboardSubscriber target, string text)
        {
            try
            {
                if (target is TextBox tb)
                {
                    string sanitized = text ?? string.Empty;
                    // Bug #20: Enforce TextBox.numbersOnly and TextBox.textLimit so numeric/bounded fields (CJB, GMCM, NamingMenu) stay valid!
                    if (tb.numbersOnly && sanitized.Length > 0)
                    {
                        var sb = new StringBuilder(sanitized.Length);
                        for (int i = 0; i < sanitized.Length; i++)
                        {
                            if (char.IsDigit(sanitized[i]))
                                sb.Append(sanitized[i]);
                        }
                        sanitized = sb.ToString();
                    }
                    if (tb.textLimit > 0 && sanitized.Length > tb.textLimit)
                    {
                        sanitized = sanitized.Substring(0, tb.textLimit);
                    }
                    tb.Text = sanitized;
                    tb.Selected = false;
                    if (Game1.keyboardDispatcher != null && ReferenceEquals(Game1.keyboardDispatcher.Subscriber, tb))
                        Game1.keyboardDispatcher.Subscriber = null;
                    try
                    {
                        if (TextBoxOnEnterField?.GetValue(tb) is Delegate del)
                            del.DynamicInvoke(tb);
                    }
                    catch { }
                    return;
                }
                if (target != null)
                {
                    var tp = target.GetType().GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (tp != null && tp.CanWrite)
                    {
                        tp.SetValue(target, text ?? string.Empty);
                    }
                    else if (!string.IsNullOrEmpty(text))
                    {
                        target.RecieveTextInput(text);
                    }
                    target.Selected = false;
                    if (Game1.keyboardDispatcher != null && ReferenceEquals(Game1.keyboardDispatcher.Subscriber, target))
                        Game1.keyboardDispatcher.Subscriber = null;
                    try
                    {
                        var ef = target.GetType().GetField("OnEnterPressed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (ef?.GetValue(target) is Delegate del)
                            del.DynamicInvoke(target);
                    }
                    catch { }
                }
            }
            catch { }
        }

        private bool TryTapCharacterCustomizationTextBox(object pad, PadBridge br, CharacterCustomization cc, Point uiPt)
        {
            if (cc == null) return false;
            try
            {
                var nb = CcNameBoxField?.GetValue(cc) as TextBox;
                var fb = CcFarmBoxField?.GetValue(cc) as TextBox;
                var vb = CcFavBoxField?.GetValue(cc) as TextBox;
                TextBox[] boxes = new[] { nb, fb, vb };
                ClickableComponent[] ccs = new[] { cc.nameBoxCC, cc.farmnameBoxCC, cc.favThingBoxCC };

                for (int i = 0; i < boxes.Length; i++)
                {
                    TextBox box = boxes[i];
                    if (box == null) continue;
                    Rectangle r = new Rectangle(box.X - 10, box.Y - 10, box.Width + 20, box.Height + 20);
                    bool hit = r.Contains(uiPt);
                    if (!hit && ccs[i] != null)
                    {
                        Rectangle cr = ccs[i].bounds;
                        hit = new Rectangle(cr.X - 10, cr.Y - 10, cr.Width + 20, cr.Height + 20).Contains(uiPt);
                    }
                    if (!hit) continue;

                    for (int j = 0; j < boxes.Length; j++)
                        if (boxes[j] != null) boxes[j].Selected = (j == i);
                    if (Game1.keyboardDispatcher != null)
                        Game1.keyboardDispatcher.Subscriber = box;
                    try { Game1.playSound("smallSelect"); } catch { }
                    TriggerKeyboardSmart(pad, br, box, cc);
                    return true;
                }
            }
            catch { }
            return false;
        }

        private bool AllowCustomKeysInCurrentMenu()
        {
            var m = Game1.activeClickableMenu;
            if (m == null) return false;
            if (m is BobberBar || m is TitleMenu)
                return false;
            return Context.IsWorldReady;
        }

        private void ResetMenuTapState()
        {
            _menuTapTouchId = -1;
            _menuTapAccumY = 0f;
            _menuTapDragged = false;
            _menuTapImmediateDrag = false;
            _menuTapCameraPan = false;
            _menuTapRightClicked = false;
            _menuDragClampX = -1;
            _modTouchState = ModTouchState.None;
            _ccColorMenu = null;
            _ccColorPicker = null;
            _ccColorBar = null;
        }

        private void PollAutoKeyboard(object pad, PadBridge br, double nowSec, IClickableMenu topMenu = null)
        {
            if (PollNativeKeyboardResult(pad, br))
                return;
            // Ensure legacy VirtualKeyboardManager stays suppressed from frame 1 once native KB resolves (Bug #35)
            EnsureNativeKbResolved();
            if (!_cfg.AutoKeyboard)
                return;
            IKeyboardSubscriber cur = Game1.keyboardDispatcher?.Subscriber;
            if (cur == null)
            {
                _lastKbSubscriber = null;
                return;
            }
            if (!ReferenceEquals(cur, _lastKbSubscriber))
            {
                _lastKbSubscriber = cur;
                // On CharacterCustomization or AnimalQueryMenu in touch mode, wait for explicit tap on the TextBox (or KEY/Rename button);
                // Vanilla AnimalQueryMenu constructor sets Subscriber = textBox (with Selected = false), which otherwise pops up rename KB on every cow/chicken inspect!
                if (topMenu is CharacterCustomization ccMenu)
                {
                    bool gpSnappedBox = ModEntry.ExternalInput != null && ModEntry.ExternalInput.IsPhysicalGamepadActive &&
                        ccMenu.currentlySnappedComponent != null &&
                        (ccMenu.currentlySnappedComponent == ccMenu.nameBoxCC ||
                         ccMenu.currentlySnappedComponent == ccMenu.farmnameBoxCC ||
                         ccMenu.currentlySnappedComponent == ccMenu.favThingBoxCC);
                    if (!gpSnappedBox)
                        return;
                }
                else if (topMenu is AnimalQueryMenu)
                {
                    bool gpActive = ModEntry.ExternalInput != null && ModEntry.ExternalInput.IsPhysicalGamepadActive;
                    if (!gpActive && !(cur is TextBox aqmTb && aqmTb.Selected))
                        return;
                }
                if ((nowSec - _lastAutoKbSec) >= 0.45)
                {
                    _lastAutoKbSec = nowSec;
                    TriggerKeyboardSmart(pad, br, cur, topMenu);
                }
            }
        }

        private static bool IsCameraPanMenu(IClickableMenu menu, Point uiPt)
        {
            if (menu is CarpenterMenu cm && cm.onFarm && !cm.freeze)
            {
                if (cm.cancelButton != null && cm.cancelButton.containsPoint(uiPt.X, uiPt.Y)) return false;
                if (cm.okButton != null && cm.okButton.containsPoint(uiPt.X, uiPt.Y)) return false;
                return true;
            }
            if (menu is PurchaseAnimalsMenu pam && pam.onFarm && !pam.freeze && !pam.namingAnimal)
            {
                if (pam.okButton != null && pam.okButton.containsPoint(uiPt.X, uiPt.Y)) return false;
                return true;
            }
            if (menu is AnimalQueryMenu aqm && aqm.movingAnimal)
            {
                if (aqm.okButton != null && aqm.okButton.containsPoint(uiPt.X, uiPt.Y)) return false;
                return true;
            }
            if (menu is RenovateMenu rm)
            {
                bool rmFrozen = false;
                try { if (RenovateFreezeField != null && RenovateFreezeField.GetValue(rm) is bool b) rmFrozen = b; } catch { }
                if (!rmFrozen)
                {
                    if (rm.okButton != null && rm.okButton.containsPoint(uiPt.X, uiPt.Y)) return false;
                    return true;
                }
            }
            if (menu is MuseumMenu mm && !mm.fadeIntoBlack)
            {
                if (mm.okButton != null && mm.okButton.containsPoint(uiPt.X, uiPt.Y)) return false;
                if (mm.inventory != null && mm.inventory.isWithinBounds(uiPt.X, uiPt.Y)) return false;
                return true;
            }
            return false;
        }

        private static CraftingPage GetActiveCraftingPage(IClickableMenu menu)
        {
            if (menu is CraftingPage cp)
                return cp;
            if (menu is GameMenu gm)
            {
                try { return gm.GetCurrentPage() as CraftingPage; } catch { }
            }
            return null;
        }

        private static ClickableTextureComponent FindCraftingRecipeAt(CraftingPage cp, Point uiPt, out CraftingRecipe recipe)
        {
            recipe = null;
            if (cp == null || cp.pagesOfCraftingRecipes == null)
                return null;
            int idx = cp.currentCraftingPage;
            if (idx < 0 || idx >= cp.pagesOfCraftingRecipes.Count)
                return null;
            var page = cp.pagesOfCraftingRecipes[idx];
            if (page == null) return null;
            foreach (var kv in page)
            {
                if (kv.Key != null && kv.Key.containsPoint(uiPt.X, uiPt.Y))
                {
                    recipe = kv.Value;
                    return kv.Key;
                }
            }
            return null;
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

        public void OnUpdateTickedGlobal()
        {
            _cfg.PollReload();
            if (RefreshViewport() && (_cfg.Revision != _layoutCfgRev || _vpW != _layoutVpW || _vpH != _layoutVpH))
            {
                ComputeLayout(force: true);
            }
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
            else if (cur == MobileControlMode.TapToMove &&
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
                ext.PollFrame(touchCount);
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
        public void ApplyMobileCursorAndPlacementState(bool externalMouseActive)
        {
            if (Game1.options == null)
                return;

            if (externalMouseActive)
            {
                if (Game1.options.hardwareCursor)
                    Game1.options.hardwareCursor = false;
                return;
            }

            // Hide software cursor sprite across gameplay (Game1.drawMouseCursor) AND all menus (IClickableMenu.drawMouse)
            if (!Game1.options.hardwareCursor)
                Game1.options.hardwareCursor = true;

            // Keep native Stardew green/red placement tile bounds active for seeds/saplings/fertilizers/placeables!
            // Suppress vanilla grab-tile furniture ghost while our direct drag-and-drop room preview is active (no double ghost!).
            bool showNativePlacement = !_furnPreviewActive;
            if (Game1.options.showPlacementTileForGamepad != showNativePlacement)
                Game1.options.showPlacementTileForGamepad = showNativePlacement;

            // Zero cursor transparency before Game1.drawMouseCursor() so wasMouseVisibleThisFrame == false ->
            // Game1.IsPerformingMousePlacement() == false -> GetPlacementGrabTile() uses Farmer.GetGrabTile()!
            if (Game1.activeClickableMenu == null && Game1.currentMinigame == null)
                Game1.mouseCursorTransparency = 0f;
        }

        /// <summary>
        /// World-space overlays rendered during Display.RenderedWorld:
        /// 1. Direct touch Furniture drag-and-drop ghost + green/red tile grid.
        /// 2. Fallback Mobile green/red placement tile for plantable items where Object.isPlaceable() is false
        ///    (e.g., Coffee Bean (O)433 and edible mod seeds/fertilizers).
        /// </summary>
        public void DrawWorldOverlays(SpriteBatch sb)
        {
            if (sb == null || !IsMobileModeActive || _editMode || _saveMenuOpen || _guiHidden)
                return;
            if (Game1.activeClickableMenu != null || Game1.currentMinigame != null || IsBlockingCutsceneActive() || Game1.fadeToBlack)
                return;

            Farmer who = Game1.player;
            GameLocation loc = Game1.currentLocation;
            if (who == null || loc == null || Game1.mouseCursors == null)
                return;

            // 1. Live Furniture Drag-and-Drop Ghost Preview + Green/Red footprint tiles
            if (_furnPreviewActive && _furnPreviewItem != null)
            {
                if (!ReferenceEquals(who.ActiveObject, _furnPreviewItem))
                {
                    ClearFurniturePreview();
                }
                else
                {
                    try
                    {
                        _furnPreviewValid = IsFurniturePlacementValid(loc, who, _furnPreviewItem, _furnPreviewTile);
                        int tw = Math.Max(1, _furnPreviewItem.getTilesWide());
                        int th = Math.Max(1, _furnPreviewItem.getTilesHigh());
                        Rectangle srcTile = _furnPreviewValid
                            ? new Rectangle(194, 388, 16, 16)
                            : new Rectangle(210, 388, 16, 16);

                        for (int dx = 0; dx < tw; dx++)
                        {
                            for (int dy = 0; dy < th; dy++)
                            {
                                Vector2 pos = Game1.GlobalToLocal(Game1.viewport, new Vector2((_furnPreviewTile.X + dx) * 64f, (_furnPreviewTile.Y + dy) * 64f));
                                sb.Draw(Game1.mouseCursors, pos, srcTile, Color.White, 0f, Vector2.Zero, 4f, SpriteEffects.None, 0.01f);
                            }
                        }

                        _furnPreviewItem.draw(sb, _furnPreviewTile.X, _furnPreviewTile.Y, 0.65f);
                    }
                    catch { }
                    return;
                }
            }

            // 2. Fallback green/red placement indicator for plantable seeds/fertilizers/saplings whose Object.isPlaceable() == false
            //    (vanilla drawMouseCursor() already renders green/red bounds for all items where isPlaceable() == true!)
            if (who.ActiveObject is StardewValley.Object heldObj && heldObj is not Furniture && !heldObj.isPlaceable())
            {
                bool isPlantable = heldObj.Category == StardewValley.Object.SeedsCategory ||
                                   heldObj.Category == StardewValley.Object.fertilizerCategory ||
                                   heldObj.isSapling();
                if (isPlantable)
                {
                    try
                    {
                        Vector2 grabTile = who.GetGrabTile();
                        bool canPlace = CanPlantOrFertilizeAtTile(loc, who, heldObj, grabTile);
                        Rectangle srcTile = canPlace
                            ? new Rectangle(194, 388, 16, 16)
                            : new Rectangle(210, 388, 16, 16);
                        Vector2 pos = Game1.GlobalToLocal(Game1.viewport, grabTile * 64f);
                        sb.Draw(Game1.mouseCursors, pos, srcTile, Color.White, 0f, Vector2.Zero, 4f, SpriteEffects.None, 0.01f);
                    }
                    catch { }
                }
            }
        }

        private static bool CanPlantOrFertilizeAtTile(GameLocation loc, Farmer who, StardewValley.Object item, Vector2 tile)
        {
            if (loc == null || who == null || item == null) return false;
            try
            {
                if (Utility.playerCanPlaceItemHere(loc, item, (int)tile.X * 64 + 32, (int)tile.Y * 64 + 32, who))
                    return true;
                if (loc.terrainFeatures != null && loc.terrainFeatures.TryGetValue(tile, out TerrainFeature tf) && tf is HoeDirt hd)
                {
                    if (item.Category == StardewValley.Object.fertilizerCategory)
                        return hd.CanApplyFertilizer(item.QualifiedItemId);
                    if (item.Category == StardewValley.Object.SeedsCategory)
                        return hd.canPlantThisSeedHere(item.ItemId);
                }
                if (loc.objects != null && loc.objects.TryGetValue(tile, out StardewValley.Object obj) && obj is IndoorPot pot && pot.hoeDirt.Value != null)
                {
                    HoeDirt phd = pot.hoeDirt.Value;
                    if (item.Category == StardewValley.Object.fertilizerCategory)
                        return phd.CanApplyFertilizer(item.QualifiedItemId);
                    if (item.Category == StardewValley.Object.SeedsCategory)
                        return phd.canPlantThisSeedHere(item.ItemId);
                }
            }
            catch { }
            return false;
        }

        private void ClearFurniturePreview()
        {
            _furnPreviewActive = false;
            _furnPreviewItem = null;
            _furnDragTouchId = -1;
            _furnDragMoved = false;
        }

        private void UpdateFurniturePreviewFromWorld(GameLocation loc, Farmer who, Furniture f, Vector2 worldPos)
        {
            if (loc == null || who == null || f == null) return;
            try
            {
                int tw = Math.Max(1, f.getTilesWide());
                int th = Math.Max(1, f.getTilesHigh());
                int tx = (int)Math.Floor(worldPos.X / 64f - (tw - 1) * 0.5f);
                int ty = (int)Math.Floor(worldPos.Y / 64f - (th - 1) * 0.5f);
                if (!f.isGroundFurniture())
                {
                    int wallY = f.GetModifiedWallTilePosition(loc, tx, ty);
                    if (wallY >= 0)
                        ty = wallY;
                }
                _furnPreviewItem = f;
                _furnPreviewTile = new Point(tx, ty);
                _furnPreviewValid = IsFurniturePlacementValid(loc, who, f, _furnPreviewTile);
                _furnPreviewActive = true;
            }
            catch { }
        }

        private static bool IsFurniturePlacementValid(GameLocation loc, Farmer who, Furniture f, Point tile)
        {
            if (loc == null || who == null || f == null) return false;
            Vector2 prevTileLoc = f.TileLocation;
            try
            {
                if (Utility.isPlacementForbiddenHere(loc))
                    return false;
                int px = tile.X * 64;
                int py = tile.Y * 64;
                bool canHere = f.canBePlacedHere(loc, new Vector2(tile.X, tile.Y));
                if (!canHere)
                    return false;
                int status = f.GetAdditionalFurniturePlacementStatus(loc, px, py, who);
                return status == 0;
            }
            catch { return false; }
            finally
            {
                try
                {
                    if (f.TileLocation != prevTileLoc)
                    {
                        f.TileLocation = prevTileLoc;
                        f.RecalculateBoundingBox();
                    }
                }
                catch { }
            }
        }

        private bool TryPlaceFurnitureAt(GameLocation loc, Farmer who, Furniture f, Point tile)
        {
            if (loc == null || who == null || f == null) return false;
            if (!ReferenceEquals(who.ActiveObject, f)) return false;
            try
            {
                int px = tile.X * 64;
                int py = tile.Y * 64;
                if (!IsFurniturePlacementValid(loc, who, f, tile))
                {
                    try { Game1.playSound("cancel"); } catch { }
                    return false;
                }

                // Prefer vanilla Utility.tryToPlaceItem when within normal reach (handles full vanilla messages & multiplayer sync)
                if (Utility.tryToPlaceItem(loc, f, px + 32, py + 32))
                {
                    ClearFurniturePreview();
                    return true;
                }

                // Room-wide placement inside DecoratableLocation (FarmHouse/Cabin/Shed/IslandFarmHouse) or within generous 4-tile reach
                int cheb = Math.Max(Math.Abs(who.TilePoint.X - tile.X), Math.Abs(who.TilePoint.Y - tile.Y));
                if (loc is DecoratableLocation || cheb <= 4)
                {
                    Furniture toPlace = f.Stack > 1 ? (Furniture)f.getOne() : f;
                    if (toPlace != f)
                    {
                        try
                        {
                            toPlace.currentRotation.Value = f.currentRotation.Value;
                            toPlace.updateRotation();
                        }
                        catch { }
                    }
                    try { toPlace.onDetachedFromParent(); } catch { }
                    if (toPlace.placementAction(loc, px, py, who))
                    {
                        who.reduceActiveItemByOne();
                        ClearFurniturePreview();
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private bool TryPickupFurniture(GameLocation loc, Farmer who, Furniture f)
        {
            if (loc == null || who == null || f == null) return false;
            try
            {
                // 1. If a table/furniture holds an object on top, pick up that tabletop item FIRST (matches vanilla PC click!)
                if (f.heldObject.Value != null)
                {
                    if (f.clicked(who) || f.heldObject.Value == null)
                        return true;
                }

                // 2. Otherwise pick up the furniture itself (safe: skips occupied beds & non-empty dressers via canBeRemoved!)
                if (f.canBeRemoved(who) && who.couldInventoryAcceptThisItem(f))
                {
                    bool wasOn = f.isOn.Value;
                    f.performRemoveAction();
                    loc.furniture.Remove(f);
                    f.isOn.Value = false;
                    try { f.onDetachedFromParent(); } catch { }
                    if (who.addItemToInventoryBool(f))
                    {
                        // Auto-select the picked-up furniture if player's hand was empty so they can drag/re-place immediately!
                        // Bug #16: Scan full 0..MaxItems-1 (includes slots 12..35 on Vertical Toolbar!)
                        if (who.ActiveObject == null && who.CurrentTool == null)
                        {
                            int maxSlots = Math.Min(Math.Max(12, who.MaxItems), who.Items.Count);
                            for (int s = 0; s < maxSlots; s++)
                            {
                                if (ReferenceEquals(who.Items[s], f))
                                {
                                    who.CurrentToolIndex = s;
                                    break;
                                }
                            }
                        }
                        try { Game1.playSound("coin"); } catch { }
                        return true;
                    }
                    else
                    {
                        // Bug #16: CRITICAL rollback — NEVER permanently delete furniture if backpack rejected it!
                        f.isOn.Value = wasOn;
                        if (!loc.furniture.Contains(f))
                            loc.furniture.Add(f);
                        try { Game1.playSound("cancel"); } catch { }
                    }
                }
            }
            catch { }
            return false;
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

        private static FieldInfo _syncInputCurMouseField;
        private static FieldInfo _syncSInputMouseField;
        private static bool _syncMouseFieldsResolved;

        private void SyncVanillaMouse(Vector2 vp, bool leftDown = false)
        {
            Point rawPt = ViewportToRaw(vp);
            int mx = rawPt.X;
            int my = rawPt.Y;
            try { Game1.setMousePositionRaw(mx, my); } catch { }
            try
            {
                var prev = Game1.oldMouseState;
                var nextMs = new MouseState(
                    mx, my, prev.ScrollWheelValue,
                    leftDown ? ButtonState.Pressed : ButtonState.Released,
                    prev.MiddleButton, prev.RightButton, prev.XButton1, prev.XButton2);
                Game1.oldMouseState = nextMs;
                Game1.lastCursorMotionWasMouse = true;
                if (Game1.input != null)
                {
                    if (!_syncMouseFieldsResolved)
                    {
                        _syncMouseFieldsResolved = true;
                        const BindingFlags bf = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                        _syncInputCurMouseField = typeof(InputState).GetField("_currentMouseState", bf);
                        _syncSInputMouseField = Game1.input.GetType().GetField("<MouseState>k__BackingField", bf);
                    }
                    _syncInputCurMouseField?.SetValue(Game1.input, nextMs);
                    _syncSInputMouseField?.SetValue(Game1.input, nextMs);
                }
            }
            catch { }
        }

        private static bool TryReturnHeldItemToInventoryMenu(MenuWithInventory mwi, Point fallbackUi)
        {
            if (mwi == null || mwi.heldItem == null)
                return true;
            try
            {
                // Try returning to the original tapped slot first before falling back to first empty slot!
                if (fallbackUi.X > 0 || fallbackUi.Y > 0)
                    mwi.receiveLeftClick(fallbackUi.X, fallbackUi.Y, false);
                if (mwi.heldItem != null && Game1.player != null && Game1.player.addItemToInventoryBool(mwi.heldItem))
                {
                    mwi.heldItem = null;
                    return true;
                }
                if (mwi.heldItem != null && Game1.player != null)
                {
                    Game1.createItemDebris(mwi.heldItem, Game1.player.getStandingPosition(), Game1.player.FacingDirection, Game1.currentLocation);
                    mwi.heldItem = null;
                }
            }
            catch { }
            return mwi.heldItem == null;
        }

        private static bool TryAutoPlaceCraftStation(IClickableMenu activeMenu, Point ui)
        {
            if (activeMenu is ForgeMenu fm)
            {
                if (fm.IsBusy())
                    return true;
                if (fm.heldItem == null &&
                    ((fm.leftIngredientSpot != null && fm.leftIngredientSpot.item != null && fm.leftIngredientSpot.containsPoint(ui.X, ui.Y)) ||
                     (fm.rightIngredientSpot != null && fm.rightIngredientSpot.item != null && fm.rightIngredientSpot.containsPoint(ui.X, ui.Y)) ||
                     (fm.craftResultDisplay != null && fm.craftResultDisplay.item != null && fm.craftResultDisplay.containsPoint(ui.X, ui.Y))))
                {
                    try
                    {
                        fm.receiveLeftClick(ui.X, ui.Y, true);
                        TryReturnHeldItemToInventoryMenu(fm, Point.Zero);
                        return true;
                    }
                    catch { }
                }
                if (fm.inventory != null && fm.inventory.isWithinBounds(ui.X, ui.Y) && fm.heldItem == null)
                {
                    try
                    {
                        fm.receiveLeftClick(ui.X, ui.Y, true);
                        if (fm.heldItem != null)
                        {
                            if (fm.leftIngredientSpot != null && fm.leftIngredientSpot.item == null)
                                fm.receiveLeftClick(fm.leftIngredientSpot.bounds.Center.X, fm.leftIngredientSpot.bounds.Center.Y, true);
                            if (fm.heldItem != null && fm.rightIngredientSpot != null && fm.rightIngredientSpot.item == null)
                                fm.receiveLeftClick(fm.rightIngredientSpot.bounds.Center.X, fm.rightIngredientSpot.bounds.Center.Y, true);
                            if (fm.heldItem != null)
                                TryReturnHeldItemToInventoryMenu(fm, ui);
                        }
                        return true;
                    }
                    catch { }
                }
            }
            if (activeMenu is TailoringMenu tm)
            {
                if (tm.IsBusy())
                    return true;
                if (tm.heldItem == null &&
                    ((tm.leftIngredientSpot != null && tm.leftIngredientSpot.item != null && tm.leftIngredientSpot.containsPoint(ui.X, ui.Y)) ||
                     (tm.rightIngredientSpot != null && tm.rightIngredientSpot.item != null && tm.rightIngredientSpot.containsPoint(ui.X, ui.Y)) ||
                     (tm.craftResultDisplay != null && tm.craftResultDisplay.item != null && tm.craftResultDisplay.containsPoint(ui.X, ui.Y))))
                {
                    try
                    {
                        tm.receiveLeftClick(ui.X, ui.Y, true);
                        TryReturnHeldItemToInventoryMenu(tm, Point.Zero);
                        return true;
                    }
                    catch { }
                }
                if (tm.inventory != null && tm.inventory.isWithinBounds(ui.X, ui.Y) && tm.heldItem == null)
                {
                    try
                    {
                        tm.receiveLeftClick(ui.X, ui.Y, true);
                        if (tm.heldItem != null)
                        {
                            if (tm.leftIngredientSpot != null && tm.leftIngredientSpot.item == null)
                                tm.receiveLeftClick(tm.leftIngredientSpot.bounds.Center.X, tm.leftIngredientSpot.bounds.Center.Y, true);
                            if (tm.heldItem != null && tm.rightIngredientSpot != null && tm.rightIngredientSpot.item == null)
                                tm.receiveLeftClick(tm.rightIngredientSpot.bounds.Center.X, tm.rightIngredientSpot.bounds.Center.Y, true);
                            if (tm.heldItem != null)
                                TryReturnHeldItemToInventoryMenu(tm, ui);
                        }
                        return true;
                    }
                    catch { }
                }
            }
            if (activeMenu is GeodeMenu gm && gm.inventory != null && gm.inventory.isWithinBounds(ui.X, ui.Y) && gm.heldItem == null && !gm.waitingForServerResponse && gm.geodeAnimationTimer <= 0)
            {
                try
                {
                    gm.receiveLeftClick(ui.X, ui.Y, true);
                    if (gm.heldItem != null && gm.geodeSpot != null)
                    {
                        gm.receiveLeftClick(gm.geodeSpot.bounds.Center.X, gm.geodeSpot.bounds.Center.Y, true);
                        if (gm.heldItem != null)
                            gm.receiveLeftClick(ui.X, ui.Y, true); // Return cleanly if bag full / <25g
                    }
                    return true;
                }
                catch { }
            }
            if (activeMenu is DyeMenu dm && dm.inventory != null && dm.inventory.isWithinBounds(ui.X, ui.Y) && dm.heldItem == null && !dm.IsBusy())
            {
                try
                {
                    dm.receiveLeftClick(ui.X, ui.Y, true);
                    if (dm.heldItem != null)
                    {
                        int potIdx = dm.GetPotIndex(dm.heldItem);
                        if (potIdx >= 0 && dm.dyePots != null && potIdx < dm.dyePots.Count)
                        {
                            var pot = dm.dyePots[potIdx];
                            dm.receiveLeftClick(pot.bounds.Center.X, pot.bounds.Center.Y, true);
                        }
                        if (dm.heldItem != null)
                            dm.receiveLeftClick(ui.X, ui.Y, true);
                    }
                    return true;
                }
                catch { }
            }
            if (activeMenu is StorageContainer sc && sc.heldItem == null)
            {
                bool inInv = sc.inventory != null && sc.inventory.isWithinBounds(ui.X, ui.Y);
                bool inGrab = sc.ItemsToGrabMenu != null && sc.ItemsToGrabMenu.isWithinBounds(ui.X, ui.Y);
                if (inInv || inGrab)
                {
                    try
                    {
                        InventoryMenu destMenu = inInv ? sc.ItemsToGrabMenu : sc.inventory;
                        // In Fair Grange Display (9 slots), pick up 1 item from backpack so stacks aren't dumped into 1 slot
                        if (inInv && destMenu != null && destMenu.capacity == 9)
                        {
                            sc.receiveRightClick(ui.X, ui.Y, true);
                            if (sc.heldItem == null)
                                sc.receiveLeftClick(ui.X, ui.Y, true);
                        }
                        else
                        {
                            sc.receiveLeftClick(ui.X, ui.Y, true);
                        }

                        if (sc.heldItem != null && destMenu?.inventory != null && destMenu.actualInventory != null)
                        {
                            int lim = Math.Min(destMenu.inventory.Count, destMenu.capacity);
                            // 1. Stack onto matching partial slot first (when transferring back to backpack or non-Grange container)
                            if (!(inInv && destMenu.capacity == 9))
                            {
                                for (int s = 0; s < lim && sc.heldItem != null; s++)
                                {
                                    Item ex = s < destMenu.actualInventory.Count ? destMenu.actualInventory[s] : null;
                                    if (ex != null && ex.canStackWith(sc.heldItem) && ex.Stack < ex.maximumStackSize())
                                    {
                                        Point c = destMenu.inventory[s].bounds.Center;
                                        sc.receiveLeftClick(c.X, c.Y, true);
                                    }
                                }
                            }
                            // 2. Place into first open slot in opposite InventoryMenu (fires StorageContainer.itemChangeBehavior!)
                            for (int s = 0; s < lim && sc.heldItem != null; s++)
                            {
                                Item ex = s < destMenu.actualInventory.Count ? destMenu.actualInventory[s] : null;
                                if (ex == null)
                                {
                                    Point c = destMenu.inventory[s].bounds.Center;
                                    sc.receiveLeftClick(c.X, c.Y, true);
                                    break;
                                }
                            }
                        }

                        // Return safely to source slot if target container is full or rejected item
                        if (sc.heldItem != null)
                            sc.receiveLeftClick(ui.X, ui.Y, false);
                    }
                    catch { }
                    return true;
                }
            }
            if (activeMenu is FieldOfficeMenu fom && fom.inventory != null && fom.inventory.isWithinBounds(ui.X, ui.Y) && fom.heldItem == null)
            {
                try
                {
                    fom.receiveLeftClick(ui.X, ui.Y, true);
                    if (fom.heldItem != null)
                        fom.receiveLeftClick(ui.X, ui.Y, true); // Never stick non-fossil items on cursor
                    return true;
                }
                catch { }
            }
            return false;
        }

        private static void TryAutoDepositJunimoItem(JunimoNoteMenu jnm, Point ui)
        {
            if (jnm == null || jnm.fromGameMenu) return;
            var prevKb = Game1.oldKBState;
            try
            {
                jnm.performHoverAction(ui.X, ui.Y);
                // Native Shift+Click deposits directly into ONE matching bundle slot in 1.6!
                Game1.oldKBState = new KeyboardState(Keys.LeftShift);
                jnm.receiveLeftClick(ui.X, ui.Y, true);
                Game1.oldKBState = prevKb;

                // Fallback: if still held on cursor, explicitly click AT MOST ONE empty ingredientSlot
                if (jnm.heldItem != null && jnm.ingredientSlots != null)
                {
                    for (int i = 0; i < jnm.ingredientSlots.Count && jnm.heldItem != null; i++)
                    {
                        var slot = jnm.ingredientSlots[i];
                        if (slot != null && slot.item == null)
                        {
                            jnm.receiveLeftClick(slot.bounds.Center.X, slot.bounds.Center.Y, true);
                            if (slot.item != null)
                                break; // Stop after filling 1 slot so duplicate bundle slots (e.g. 2x 99 Wood) aren't consumed in 1 tap!
                        }
                    }
                }
                // Return any remaining heldItem cleanly to player inventory (zero stuck cursor!)
                if (jnm.heldItem != null)
                {
                    if (Game1.player != null && Game1.player.addItemToInventoryBool(jnm.heldItem))
                        jnm.heldItem = null;
                    else
                        jnm.receiveLeftClick(ui.X, ui.Y, false);
                    if (jnm.heldItem != null && Game1.player != null)
                    {
                        Game1.createItemDebris(jnm.heldItem, Game1.player.getStandingPosition(), Game1.player.FacingDirection, Game1.currentLocation);
                        jnm.heldItem = null;
                    }
                }
                jnm.releaseLeftClick(ui.X, ui.Y);
            }
            catch { }
            finally { Game1.oldKBState = prevKb; }
        }

        private static ClickableComponent FindJunimoBundleSlotAt(JunimoNoteMenu jnm, Point ui)
        {
            if (jnm == null || jnm.fromGameMenu || !jnm.specificBundlePage || jnm.inventory?.inventory == null)
                return null;
            for (int i = 0; i < jnm.inventory.inventory.Count; i++)
            {
                var cc = jnm.inventory.inventory[i];
                if (cc != null && cc.containsPoint(ui.X, ui.Y))
                {
                    Item it = (i < jnm.inventory.actualInventory.Count) ? jnm.inventory.actualInventory[i] : null;
                    if (it != null && jnm.HighlightObjects(it))
                        return cc;
                }
            }
            return null;
        }

        private bool TryDirectPetAnimalOrPet(GameLocation loc, Farmer who, Vector2? tapWorldPos, bool onlyIfNoBlockingObject)
        {
            if (loc == null || who == null || !who.CanMove || who.isRidingHorse() ||
                Game1.activeClickableMenu != null || Game1.dialogueUp || Game1.eventUp || Game1.fadeToBlack)
                return false;

            // Never steal Hay placement on a Barn/Coop trough or Hat/ButterflyPowder on Pets
            string activeQid = who.ActiveObject?.QualifiedItemId;
            if (onlyIfNoBlockingObject)
            {
                try
                {
                    Vector2 grabTile = who.GetGrabTile();
                    if (loc.objects != null && loc.objects.TryGetValue(grabTile, out StardewValley.Object gObj) && gObj != null &&
                        (gObj is Chest || gObj.bigCraftable.Value || gObj.readyForHarvest.Value))
                        return false;
                    if (activeQid == "(O)178" && loc is AnimalHouse &&
                        loc.doesTileHaveProperty((int)grabTile.X, (int)grabTile.Y, "Trough", "Back") != null)
                        return false;
                    if (loc.doesTileHaveProperty((int)grabTile.X, (int)grabTile.Y, "Action", "Buildings") != null)
                        return false;
                    Point gp = new Point((int)grabTile.X, (int)grabTile.Y);
                    if (loc.doors != null && loc.doors.ContainsKey(gp))
                        return false;
                    if (loc.characters != null)
                    {
                        Rectangle grabRect = new Rectangle(gp.X * 64, gp.Y * 64, 64, 64);
                        foreach (NPC n in loc.characters)
                        {
                            if (n != null && !(n is StardewValley.Characters.Pet) && n.IsVillager && n.GetBoundingBox().Intersects(grabRect))
                                return false;
                        }
                    }
                }
                catch { }
            }

            Vector2 playerCenter = who.GetBoundingBox().Center.ToVector2();

            // 1. Check unpetted FarmAnimals (supports large 2x2 barn animals, diagonal reach, animals standing on eggs/truffles/hay,
            //    and clears stale non-heart emotes like Zzz so the heart emote ALWAYS renders cleanly!)
            try
            {
                if (loc.Animals != null && loc.Animals.Length > 0)
                {
                    FarmAnimal bestAnimal = null;
                    float bestScore = float.MaxValue;
                    Vector2 grabCenter = who.GetGrabTile() * 64f + new Vector2(32f, 32f);

                    foreach (FarmAnimal animal in loc.Animals.Values)
                    {
                        if (animal == null || animal.wasPet.Value)
                            continue;
                        if (Game1.timeOfDay >= 1900 && !animal.isMoving())
                            continue;

                        Rectangle bb = animal.GetBoundingBox();
                        Vector2 ac = bb.Center.ToVector2();
                        float distToPlayer = Vector2.Distance(playerCenter, ac);
                        if (distToPlayer > (tapWorldPos.HasValue ? 132f : 112f))
                            continue;

                        if (tapWorldPos.HasValue)
                        {
                            Rectangle petBox = animal.GetCursorPetBoundingBox();
                            petBox.Inflate(20, 20);
                            bool hitBox = bb.Contains((int)tapWorldPos.Value.X, (int)tapWorldPos.Value.Y) ||
                                          petBox.Contains((int)tapWorldPos.Value.X, (int)tapWorldPos.Value.Y);
                            float tapDist = Vector2.Distance(ac, tapWorldPos.Value);
                            if (!hitBox && tapDist > 88f)
                                continue;
                            float score = hitBox ? tapDist * 0.25f : tapDist;
                            if (score < bestScore) { bestScore = score; bestAnimal = animal; }
                        }
                        else
                        {
                            float grabDist = Vector2.Distance(ac, grabCenter);
                            if (grabDist > 88f && distToPlayer > 84f)
                                continue;
                            if (grabDist < bestScore) { bestScore = grabDist; bestAnimal = animal; }
                        }
                    }

                    if (bestAnimal != null)
                    {
                        // Clear any non-heart ambient emote (e.g. Zzz) that would silently block Character.doEmote(20)
                        if (bestAnimal.IsEmoting && bestAnimal.CurrentEmote != 20)
                            bestAnimal.IsEmoting = false;
                        bestAnimal.pet(who, false);
                        return true;
                    }
                }
            }
            catch { }

            // 2. Check unpetted Dog / Cat Pet (StardewValley.Characters.Pet)
            try
            {
                if (loc.characters != null && !(who.CurrentItem is Hat) && activeQid != "(O)ButterflyPowder")
                {
                    int today = Game1.Date != null ? Game1.Date.TotalDays : -1;
                    long uid = who.UniqueMultiplayerID;
                    Vector2 grabCenter = who.GetGrabTile() * 64f + new Vector2(32f, 32f);
                    StardewValley.Characters.Pet bestPet = null;
                    float bestScore = float.MaxValue;

                    foreach (NPC npc in loc.characters)
                    {
                        if (!(npc is StardewValley.Characters.Pet pet))
                            continue;
                        if (today >= 0 && pet.lastPetDay != null && pet.lastPetDay.TryGetValue(uid, out int lastDay) && lastDay == today)
                            continue;

                        Rectangle bb = pet.GetBoundingBox();
                        Vector2 pc = bb.Center.ToVector2();
                        float distToPlayer = Vector2.Distance(playerCenter, pc);
                        if (distToPlayer > (tapWorldPos.HasValue ? 128f : 104f))
                            continue;

                        if (tapWorldPos.HasValue)
                        {
                            Rectangle pSprite = new Rectangle(bb.X - 18, bb.Y - 48, bb.Width + 36, bb.Height + 60);
                            bool hitBox = pSprite.Contains((int)tapWorldPos.Value.X, (int)tapWorldPos.Value.Y);
                            float tapDist = Vector2.Distance(pc, tapWorldPos.Value);
                            if (!hitBox && tapDist > 80f)
                                continue;
                            float score = hitBox ? tapDist * 0.25f : tapDist;
                            if (score < bestScore) { bestScore = score; bestPet = pet; }
                        }
                        else
                        {
                            float grabDist = Vector2.Distance(pc, grabCenter);
                            if (grabDist > 84f && distToPlayer > 78f)
                                continue;
                            if (grabDist < bestScore) { bestScore = grabDist; bestPet = pet; }
                        }
                    }

                    if (bestPet != null)
                    {
                        if (bestPet.IsEmoting && bestPet.CurrentEmote != 20)
                            bestPet.IsEmoting = false;
                        who.faceGeneralDirection(bestPet.Position);
                        if (bestPet.checkAction(who, loc))
                            return true;
                    }
                }
            }
            catch { }

            return false;
        }

        private bool TryDirectAdjacentTileTap(Vector2 vp)
        {
            Farmer who = Game1.player;
            GameLocation loc = Game1.currentLocation;
            if (who == null || loc == null) return false;

            Vector2 worldPos = ViewportToWorld(vp);
            // Allow tapping directly on any nearby unpetted FarmAnimal / Pet (even upper body of 2x2 Cows/Pigs!)
            if (TryDirectPetAnimalOrPet(loc, who, worldPos, onlyIfNoBlockingObject: false))
                return true;

            Point tappedTile = new Point((int)Math.Floor(worldPos.X / 64f), (int)Math.Floor(worldPos.Y / 64f));
            Point playerTile = who.TilePoint;
            int cheb = Math.Max(Math.Abs(playerTile.X - tappedTile.X), Math.Abs(playerTile.Y - tappedTile.Y));
            if (cheb > 1) return false;

            TileIntent intent = AutoToolAndCombat.InspectTile(loc, tappedTile, who, _cfg.AutoTool);
            if (intent.Kind != TileActionKind.None)
            {
                Point actionTile = intent.HasResolvedTile ? intent.ResolvedTile : tappedTile;
                TriggerTileIntent(who, actionTile, intent);
                return true;
            }

            // Empty adjacent/diagonal tile: face exact tile and trigger exact-tile Place/Interact or Targeted Tool Swing!
            // Never fire blind ButtonA/ButtonX pulses here — those target Farmer.GetGrabTile() ([1]) instead of tapped diagonal [0]/[2]!
            FaceTargetTile(who, tappedTile);
            if (who.ActiveObject != null)
            {
                if (IsTargetedPlaceableObject(who.ActiveObject))
                {
                    TryPlantSeedOnTile(loc, who, tappedTile);
                    return true;
                }
                try { Game1.tryToCheckAt(new Vector2(tappedTile.X, tappedTile.Y), who); } catch { }
                return true;
            }
            if (who.CurrentTool != null && !(who.CurrentTool is FishingRod) && !(who.CurrentTool is Slingshot))
            {
                FireTargetedToolSwing(who, tappedTile);
                return true;
            }
            if (who.CurrentTool == null)
            {
                try { Game1.tryToCheckAt(new Vector2(tappedTile.X, tappedTile.Y), who); } catch { }
                return true;
            }
            _actionPulseXFrames = 2;
            return true;
        }

        private static bool IsPointNearScrollTrack(Rectangle track, ClickableComponent thumb, Point uiPt, out int centerX)
        {
            centerX = -1;
            Rectangle r = track;
            if (thumb != null && thumb.bounds.Width > 0 && thumb.bounds.Height > 0)
                r = r.IsEmpty ? thumb.bounds : Rectangle.Union(r, thumb.bounds);
            if (r.IsEmpty || r.Height <= 4)
                return false;
            Rectangle hit = new Rectangle(r.X - 28, r.Y - 12, r.Width + 56, r.Height + 24);
            if (hit.Contains(uiPt))
            {
                centerX = r.Center.X;
                return true;
            }
            return false;
        }

        private static bool IsTouchOnOptionsSliderOrBar(List<ClickableComponent> slots, List<OptionsElement> opts, int curIdx, int menuTopY, int menuRightX, Point uiPt)
        {
            // Right-edge scrollbar drag strip (skip top close-X area!)
            if (uiPt.X >= menuRightX - 76 && uiPt.Y >= menuTopY + 64)
                return true;
            if (slots == null || opts == null) return false;
            for (int i = 0; i < slots.Count; i++)
            {
                if (slots[i] != null && slots[i].containsPoint(uiPt.X, uiPt.Y))
                {
                    int oi = curIdx + i;
                    if (oi >= 0 && oi < opts.Count && opts[oi] is OptionsSlider)
                        return true;
                    break;
                }
            }
            return false;
        }

        private static bool IsImmediateDragMenu(IClickableMenu menu, Point uiPt, out int clampDragX)
        {
            clampDragX = -1;
            if (menu is StrengthGame)
                return true;
            if (menu is GameMenu gm)
            {
                try
                {
                    IClickableMenu page = gm.GetCurrentPage();
                    if (page is OptionsPage op)
                        return IsTouchOnOptionsSliderOrBar(op.optionSlots, op.options, op.currentItemIndex, op.yPositionOnScreen, op.xPositionOnScreen + op.width, uiPt);
                    if (page is SocialPage sp)
                        return IsPointNearScrollTrack(sp.scrollBarRunner, sp.scrollBar, uiPt, out clampDragX);
                    if (page is AnimalPage ap)
                        return IsPointNearScrollTrack(ap.scrollBarRunner, ap.scrollBar, uiPt, out clampDragX);
                }
                catch { }
            }
            if (menu is AdvancedGameOptions ago)
            {
                try
                {
                    return IsTouchOnOptionsSliderOrBar(ago.optionSlots, ago.options, ago.currentItemIndex, ago.yPositionOnScreen, ago.xPositionOnScreen + ago.width, uiPt);
                }
                catch { }
            }
            if (menu is CharacterCustomization cc)
            {
                try
                {
                    if (FindClosestCharacterColorPicker(cc, uiPt, out _, out _, out _, out _))
                        return true;
                }
                catch { }
            }
            if (menu is BuildingPaintMenu bpm)
            {
                try
                {
                    if (bpm.activeSlider != null) return true;
                    if (bpm.colorSliderPanel != null && bpm.colorSliderPanel.rectangle.Contains(uiPt))
                        return true;
                }
                catch { }
            }
            if (menu is ShopMenu sm)
            {
                try
                {
                    Rectangle runner = (ShopScrollRunnerField?.GetValue(sm) is Rectangle r) ? r : Rectangle.Empty;
                    return IsPointNearScrollTrack(runner, sm.scrollBar, uiPt, out clampDragX);
                }
                catch { }
            }
            if (menu is LoadGameMenu lgm)
            {
                try
                {
                    Rectangle runner = (LoadGameScrollRunnerField?.GetValue(lgm) is Rectangle r) ? r : Rectangle.Empty;
                    return IsPointNearScrollTrack(runner, lgm.scrollBar, uiPt, out clampDragX);
                }
                catch { }
            }
            if (menu is QuestLog ql)
            {
                try
                {
                    return IsPointNearScrollTrack(ql.scrollBarBounds, ql.scrollBar, uiPt, out clampDragX);
                }
                catch { }
            }
            return false;
        }

        internal static Rectangle GetColorPickerBounds(ColorPicker cp)
        {
            if (cp == null || ColorPickerBoundsField == null) return Rectangle.Empty;
            try
            {
                object v = ColorPickerBoundsField.GetValue(cp);
                if (v is Rectangle r) return r;
            }
            catch { }
            return Rectangle.Empty;
        }

        internal static bool FindClosestCharacterColorPicker(
            CharacterCustomization cc,
            Point uiPt,
            out ColorPicker picker,
            out SliderBar bar,
            out int pickerKind,
            out int barKind)
        {
            picker = null;
            bar = null;
            pickerKind = -1;
            barKind = -1;
            if (cc == null) return false;

            const int padX = 26;
            const int padY = 8;
            ColorPicker[] pickers = { cc.eyeColorPicker, cc.hairColorPicker, cc.pantsColorPicker };
            int bestDistY = int.MaxValue;

            for (int pi = 0; pi < pickers.Length; pi++)
            {
                var cp = pickers[pi];
                Rectangle cpBounds = GetColorPickerBounds(cp);
                if (cp == null || cpBounds.Width <= 4 || cpBounds.Height <= 4)
                    continue;
                Rectangle hit = new Rectangle(cpBounds.X - padX, cpBounds.Y - padY, cpBounds.Width + padX * 2, cpBounds.Height + padY * 2);
                if (!hit.Contains(uiPt))
                    continue;

                int localY = uiPt.Y - cpBounds.Y;
                SliderBar[] bars = { cp.hueBar, cp.saturationBar, cp.valueBar };
                int bestBarIdx = -1;
                int bestBarDy = int.MaxValue;
                for (int bi = 0; bi < bars.Length; bi++)
                {
                    if (bars[bi] == null) continue;
                    int dy = Math.Abs(localY - bars[bi].bounds.Center.Y);
                    if (dy < bestBarDy)
                    {
                        bestBarDy = dy;
                        bestBarIdx = bi;
                    }
                }
                if (bestBarIdx >= 0 && bestBarDy < bestDistY)
                {
                    bestDistY = bestBarDy;
                    picker = cp;
                    bar = bars[bestBarIdx];
                    pickerKind = pi;
                    barKind = bestBarIdx;
                }
            }

            return picker != null && bar != null;
        }

        private bool TryStartCharacterColorPickerDrag(CharacterCustomization cc, Point uiPt, Vector2 vp)
        {
            if (cc == null) return false;
            if (!FindClosestCharacterColorPicker(cc, uiPt, out ColorPicker picker, out SliderBar bar, out int pKind, out int bKind))
                return false;

            _ccColorMenu = cc;
            _ccColorPicker = picker;
            _ccColorBar = bar;
            _ccColorKind = pKind;
            _ccColorBarKind = bKind;
            _ccColorTouchVp = vp;
            try { CcLastHeldColorPickerField?.SetValue(cc, picker); } catch { }
            ApplyCharacterColorPickerValue(uiPt.X, playHaptic: true);
            return true;
        }

        private void UpdateCharacterColorPickerDrag(Point uiPt, Vector2 vp)
        {
            if (_ccColorMenu == null || _ccColorPicker == null || _ccColorBar == null)
                return;
            _ccColorTouchVp = vp;
            ApplyCharacterColorPickerValue(uiPt.X, playHaptic: false);
        }

        private void ApplyCharacterColorPickerValue(int uiX, bool playHaptic)
        {
            if (_ccColorMenu == null || _ccColorPicker == null || _ccColorBar == null)
                return;

            try
            {
                Rectangle cpBounds = GetColorPickerBounds(_ccColorPicker);
                if (cpBounds.Width <= 4) return;
                int prevVal = _ccColorBar.value;
                int clampedX = Math.Clamp(uiX, cpBounds.X, cpBounds.Right - 1);
                int localX = clampedX - cpBounds.X;
                _ccColorPicker.recentSliderBar = _ccColorBar;
                int newVal = _ccColorBar.click(localX, _ccColorBar.bounds.Center.Y);
                Color col = _ccColorPicker.getSelectedColor();
                _ccColorPicker.LastColor = col;
                _ccColorPicker.Dirty = false;
                _ccColorLiveColor = col;
                _ccColorLiveValue = newVal;

                Farmer who = Game1.player;
                Farmer disp = CcDisplayFarmerField?.GetValue(_ccColorMenu) as Farmer;

                if (_ccColorKind == 0)
                {
                    who?.changeEyeColor(col);
                    disp?.changeEyeColor(col);
                }
                else if (_ccColorKind == 1)
                {
                    if (_ccColorMenu.source == CharacterCustomization.Source.DyePots || (int)_ccColorMenu.source == 6)
                    {
                        if (who != null && who.CanDyeShirt() && who.shirtItem.Value != null)
                        {
                            who.shirtItem.Value.clothesColor.Value = col;
                            who.FarmerRenderer?.MarkSpriteDirty();
                            disp?.FarmerRenderer?.MarkSpriteDirty();
                        }
                    }
                    else
                    {
                        who?.changeHairColor(col);
                        disp?.changeHairColor(col);
                    }
                }
                else if (_ccColorKind == 2)
                {
                    int src = (int)_ccColorMenu.source;
                    if (src == 5)
                    {
                        CcDyeItemMethod?.Invoke(_ccColorMenu, new object[] { col });
                    }
                    else if (src == 6)
                    {
                        if (who != null && who.CanDyePants() && who.pantsItem.Value != null)
                        {
                            who.pantsItem.Value.clothesColor.Value = col;
                            who.FarmerRenderer?.MarkSpriteDirty();
                            disp?.FarmerRenderer?.MarkSpriteDirty();
                        }
                    }
                    else
                    {
                        who?.changePantsColor(col);
                        disp?.changePantsColor(col);
                    }
                }

                if (playHaptic || ((newVal == 0 || newVal == 99) && prevVal != newVal))
                    ModEntry.TriggerNativeHaptic(0);
            }
            catch { }
        }

        private void DrawCharacterColorLoupe(SpriteBatch sb, PadBridge br)
        {
            if (_ccColorMenu == null || _ccColorPicker == null || _ccColorBar == null || _pixel == null)
                return;

            Rectangle cpBounds = GetColorPickerBounds(_ccColorPicker);
            if (cpBounds.Width <= 4) return;

            // Highlight active slider bar crisply in viewport space
            Rectangle barUi = new Rectangle(
                cpBounds.X + _ccColorBar.bounds.X,
                cpBounds.Y + _ccColorBar.bounds.Y,
                Math.Max(16, _ccColorBar.bounds.Width),
                Math.Max(10, _ccColorBar.bounds.Height));
            Vector2 bTl = UiToViewport(new Point(barUi.X, barUi.Y));
            Vector2 bBr = UiToViewport(new Point(barUi.Right, barUi.Bottom));
            Rectangle barVp = new Rectangle((int)bTl.X - 3, (int)bTl.Y - 3, Math.Max(16, (int)(bBr.X - bTl.X) + 6), Math.Max(12, (int)(bBr.Y - bTl.Y) + 6));
            DrawRectOutline(sb, barVp, 2, new Color(255, 232, 118));

            // Floating UI-Mod-themed Color Swatch Loupe cleanly above the user's thumb so finger never blocks color!
            int loupeW = Math.Clamp((int)(_vpW * 0.19f), 160, 260);
            int loupeH = Math.Clamp((int)(_vpH * 0.095f), 48, 72);
            int lx = Math.Clamp((int)_ccColorTouchVp.X - loupeW / 2, Math.Max(10, _safeLeftPx + 8), Math.Max(10, _vpW - _safeRightPx - loupeW - 8));
            int ly = (int)bTl.Y - loupeH - Math.Max(18, _vpH / 32);
            if (ly < Math.Max(10, _safeTopPx + 8))
                ly = (int)bBr.Y + Math.Max(18, _vpH / 32);
            ly = Math.Clamp(ly, 8, Math.Max(8, _vpH - loupeH - 8));

            Rectangle box = new Rectangle(lx, ly, loupeW, loupeH);
            PixelUi.DrawNativeDialogBox(sb, _pixel, box, 0.98f, drawShadow: true);

            int pad = Math.Max(10, loupeH / 6);
            int swSz = Math.Max(22, loupeH - pad * 2);
            Rectangle swR = new Rectangle(box.X + pad, box.Y + (box.Height - swSz) / 2, swSz, swSz);
            sb.Draw(_pixel, new Rectangle(swR.X - 2, swR.Y - 2, swR.Width + 4, swR.Height + 4), Color.Black * 0.65f);
            sb.Draw(_pixel, swR, _ccColorLiveColor);

            string barName = _ccColorBarKind == 0
                ? GardenLang.L("HUE", "MÀU")
                : (_ccColorBarKind == 1 ? GardenLang.L("SAT", "ĐẬM") : GardenLang.L("BRI", "SÁNG"));
            string txt = $"{barName}: {_ccColorLiveValue}%";
            Rectangle txtR = new Rectangle(swR.Right + 8, box.Y, Math.Max(40, box.Right - swR.Right - pad - 6), box.Height);
            float fScale = Math.Clamp(_vpH / 920f, 0.72f, 1.25f);
            DrawCenteredGameText(sb, _pixel, br, txt, txtR, Game1.textColor, fScale, Math.Max(1, _vpH / 320));
        }

        public bool UpdateInMenu(object pad, GameTime gameTime)
        {
            if (_editMode)
                ExitEditLayoutMode();
            _keyPickerOpen = false;
            if (_saveMenuOpen)
                CloseSaveMenu(flushExternal: true);
            _wasInMenu = true;
            ResetGameplayState();
            TickCustomButtonPulses();

            if (!IsMobileModeActive)
            {
                ResetMenuTapState();
                ClearCustomButtonTouches();
                _invShop.Reset();
                _lastMenuMouseRaw = null;
                _simMouseLeftPulseFrames = 0;
                _simMouseRightPulseFrames = 0;
                _gameMenuModClickPulseFrames = 0;
                _gameMenuModClickRawPos = null;
                return false;
            }

            var br = EnsureBridge(pad);
            br?.CloseHotkeyDrawer(pad);
            if (br != null && (br.IsFullScreenModalOpen(pad) || br.IsQuickSaveReloading()))
            {
                ResetMenuTapState();
                return false;
            }

            IClickableMenu rawMenu = Game1.activeClickableMenu;

            // Optional crisp SKIP pixel button during skippable PC cutscenes (Game1.eventUp && activeClickableMenu == null)
            if (rawMenu == null)
            {
                ResetMenuTapState();
                _ctxTouchId = -1;
                _invShop.Reset();
                _lastMenuMouseRaw = null;
                _hasCarpenterPreview = false;
                _gameMenuModClickPulseFrames = 0;
                _gameMenuModClickRawPos = null;

                if (IsSkippableCutsceneActive() && RefreshViewport())
                {
                    ComputeLayout();
                    TouchCollection evTouches = TouchPanel.GetState();
                    int activeEvTouches = CountActiveTouches(evTouches);
                    PollGamepadAutoHide(activeEvTouches);
                    if (ModEntry.ExternalInput != null && ModEntry.ExternalInput.IsExternalDeviceActive && activeEvTouches == 0)
                    {
                        br?.ResetVirtualPad(pad);
                        return true;
                    }
                    Point? evMouse = null;
                    bool evLeft = false;
                    for (int i = 0; i < evTouches.Count; i++)
                    {
                        TouchLocation tl = evTouches[i];
                        Vector2 vp = MapRawToViewport(tl.Position);
                        Point pt = new Point((int)vp.X, (int)vp.Y);
                        if (tl.State == TouchLocationState.Pressed && _btnSkipEventRect.Contains(pt))
                        {
                            ExecuteCutsceneSkip();
                            _ctxTouchId = tl.Id;
                            ApplyToPad(pad, Vector2.Zero, false, false, false);
                            return true;
                        }
                        if (tl.State == TouchLocationState.Pressed || tl.State == TouchLocationState.Moved)
                        {
                            evMouse = ViewportToRaw(vp);
                            evLeft = true;
                        }
                    }
                    EnsureBridge(pad)?.ApplyInputWithMouse(pad, Vector2.Zero, false, false, false, evMouse, evLeft, false, _rawW, _rawH);
                    return true;
                }
                return false;
            }

            // Handle BobberBar (Fishing Minigame) directly with 0ms instant press & 0ms instant release!
            // Bypassing SDViOSTouchControls.HandleBackgroundTouch eliminates its 2-frame sticky
            // `_pointClickHoldFrames` release delay that made the fishing bar feel slippery and overshoot!
            if (rawMenu is BobberBar)
            {
                ResetMenuTapState();
                _invShop.Reset();
                _lastMenuMouseRaw = null;
                _hasCarpenterPreview = false;

                if (!RefreshViewport())
                    return false;

                TouchCollection fishTouches = TouchPanel.GetState();
                int activeFishTouches = CountActiveTouches(fishTouches);
                PollGamepadAutoHide(activeFishTouches);
                if (ModEntry.ExternalInput != null && ModEntry.ExternalInput.IsExternalDeviceActive && activeFishTouches == 0)
                {
                    br?.ResetVirtualPad(pad);
                    return true;
                }
                bool fingerDown = false;
                Point touchPos = new Point(Math.Max(1, _rawW / 2), Math.Max(1, _rawH / 2));
                for (int i = 0; i < fishTouches.Count; i++)
                {
                    TouchLocation ftl = fishTouches[i];
                    if (ftl.State == TouchLocationState.Pressed || ftl.State == TouchLocationState.Moved)
                    {
                        fingerDown = true;
                        touchPos = new Point((int)ftl.Position.X, (int)ftl.Position.Y);
                        break;
                    }
                }
                // Also support physical Bluetooth controller X/A button during BobberBar
                if (!fingerDown && _hasPhysicalGamePadState &&
                    (_lastPhysicalGamePadState.Buttons.X == ButtonState.Pressed || _lastPhysicalGamePadState.Buttons.A == ButtonState.Pressed))
                {
                    fingerDown = true;
                }

                // Drive BOTH MouseState.LeftButton AND ButtonX with zero trailing hold frames!
                EnsureBridge(pad)?.ApplyInputWithMouse(
                    pad,
                    Vector2.Zero,
                    btnX: fingerDown,
                    btnA: false,
                    btnMenu: false,
                    mousePos: touchPos,
                    mouseLeftDown: fingerDown,
                    mouseRightDown: false,
                    rawW: _rawW,
                    rawH: _rawH);
                Game1.lastCursorMotionWasMouse = false;
                return true;
            }

            // Handle TitleMenu cleanly WITHOUT falling back to legacy TouchVirtualPad (whose invisible bottom-left
            // joystick deadzone swallowed the GMCM gear button on iPad & iPhone, and hid CharacterCustomization keyboard!).
            IClickableMenu topMenu = GetTopmostMenu(rawMenu);
            bool isThirdParty = IsThirdPartyModMenu(topMenu);
            bool isRootTitleScreen = (rawMenu is TitleMenu && TitleMenu.subMenu == null);

            if (!RefreshViewport())
                return false;
            ComputeLayout();

            bool showInvCtx = IsInventoryContextMenu(topMenu);
            bool showKeyOnly = !isRootTitleScreen && !showInvCtx && IsTextInputMenu(topMenu);
            bool showEscOnly = !isRootTitleScreen && !showInvCtx && !showKeyOnly && IsEscOnlyMenu(topMenu);
            // Bug #40: Allow user Custom PC Keys on 3rd-party mod menus too (GMCM, CJB, Better Crafting, Better Chests, StardewUI, Lookup Anything!)
            bool allowCustomKeys = AllowCustomKeysInCurrentMenu() && _cfg.CustomKeys.Count > 0;

            // Single TouchPanel.GetState() read per frame — from here on, ALWAYS return true!
            TouchCollection touches = TouchPanel.GetState();
            int activeMenuTouches = CountActiveTouches(touches);
            // Allow 1-tap SKIP cutscene even while a DialogueBox is on screen (and even while using a gamepad!)
            if (activeMenuTouches > 0 && IsSkippableCutsceneActive())
            {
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
                            _invShop.Reset();
                            ApplyToPad(pad, Vector2.Zero, false, false, false);
                            return true;
                        }
                    }
                }
            }
            PollGamepadAutoHide(activeMenuTouches);
            double nowSec = gameTime != null ? gameTime.TotalGameTime.TotalSeconds : Environment.TickCount64 / 1000.0;
            if (PollNativeKeyboardResult(pad, br))
            {
                // Keep game mouse neutral while native iOS 14-27 keyboard alert is presented
                ApplyToPad(pad, Vector2.Zero, false, false, false);
                return true;
            }
            PollAutoKeyboard(pad, br, nowSec, topMenu);
            if (ModEntry.ExternalInput != null && ModEntry.ExternalInput.IsExternalDeviceActive && activeMenuTouches == 0)
            {
                ResetMenuTapState();
                _invShop.Reset();
                _lastMenuMouseRaw = null;
                _hasCarpenterPreview = false;
                br?.ResetVirtualPad(pad);
                return true;
            }

            // Root Title Screen (NEW / LOAD / CO-OP / EXIT / Bottom-Left GMCM Gear Button / Sound / Language):
            // 100% zero-deadzone touch-to-mouse so GMCM's SMAPI ButtonPressed(MouseLeft) fires on the very first tap!
            if (isRootTitleScreen)
            {
                _invShop.Reset();
                UpdateTitleScreenTouches(pad, touches, nowSec);
                return true;
            }

            // Dedicated LevelUpMenu handler (#GL-LTQ82M):
            // Vanilla LevelUpMenu.receiveLeftClick(x, y, playSound) is completely empty (`ret`)!
            // Both OK button dismissal and Level 5/10 profession cards are handled inside LevelUpMenu.update(GameTime)
            // via live mouse state — route via real mouse hover + click so all profession mods work natively!
            if (topMenu is LevelUpMenu lumTop && (!showEscOnly || !IsTapInsideEscPill(touches)))
            {
                _invShop.Reset();
                UpdateLevelUpMenuTouches(pad, lumTop, touches, nowSec);
                return true;
            }

            if (!ReferenceEquals(_junimoHoverMenu, topMenu as JunimoNoteMenu))
            {
                _junimoHoverMenu = null;
                _junimoHoveredSlot = null;
            }
            if (!ReferenceEquals(_dlgHoverMenu, topMenu as DialogueBox))
            {
                _dlgHoverMenu = null;
                _dlgHoveredIdx = -1;
            }
            if (!ReferenceEquals(_carpenterPreviewMenu, topMenu as CarpenterMenu) || (topMenu is CarpenterMenu cmChk && (!cmChk.onFarm || cmChk.freeze)))
            {
                _carpenterPreviewMenu = null;
                _hasCarpenterPreview = false;
            }

            // Always consume lingering tap release from BAG/MAP/QST/Emote or HUD Quest button FIRST!
            if (_ctxTouchId >= 0)
            {
                bool sawLingeringTap = false;
                for (int i = 0; i < touches.Count; i++)
                {
                    if (touches[i].Id == _ctxTouchId)
                    {
                        if (touches[i].State == TouchLocationState.Pressed || touches[i].State == TouchLocationState.Moved)
                            sawLingeringTap = true;
                        break;
                    }
                }
                if (sawLingeringTap)
                {
                    ApplyToPad(pad, Vector2.Zero, false, false, false);
                    return true;
                }
                _ctxTouchId = -1;
            }

            // Native EmoteMenu radial wheel: AFTER lingering tap filter, and uses UI coordinates (ViewportToUi -> ModifyCoordinateFromUIScale)!
            if (topMenu is EmoteMenu em)
            {
                em.gamepadMode = false;
                for (int i = 0; i < touches.Count; i++)
                {
                    TouchLocation tl = touches[i];
                    Vector2 vp = MapRawToViewport(tl.Position);
                    Point ui = ViewportToUi(vp);
                    SyncVanillaMouse(vp);
                    if (tl.State == TouchLocationState.Pressed || tl.State == TouchLocationState.Moved)
                    {
                        try { em.performHoverAction(ui.X, ui.Y); } catch { }
                    }
                    else if (tl.State == TouchLocationState.Released)
                    {
                        try { em.performHoverAction(ui.X, ui.Y); } catch { }
                        try { em.receiveLeftClick(ui.X, ui.Y, true); } catch { }
                    }
                }
                ApplyToPad(pad, Vector2.Zero, false, false, false);
                return true;
            }

            // If Mobile Buy/Sell/Split/Crafting Popup is open OR dragging an item, give it top priority!
            if (_invShop.IsPopupOpen || (_cfg.MobileShopAndDrag && _invShop.IsDraggingItem))
            {
                if (_invShop.Update(topMenu, touches, _fnRawToVp, _fnVpToUi, _fnUiToVp, _vpW, _vpH, nowSec))
                {
                    ResetMenuTapState();
                    NeutralizeMenuPad(pad);
                    return true;
                }
            }

            // Upgraded LAN Co-op Radar & Local IP Copy Pill on CoopMenu (Join & Host tabs)
            if (topMenu is CoopMenu)
            {
                if (_lanCoop.HandleTouches(topMenu, touches, _fnRawToVp, _fnUiToVp, _vpW, _vpH, _safeLeftPx, _safeRightPx, nowSec))
                {
                    ResetMenuTapState();
                    NeutralizeMenuPad(pad);
                    return true;
                }
            }

            // Handle Custom PC Key Buttons in Inventory / Vanilla / Mod Menus
            if (allowCustomKeys)
            {
                bool customConsumed = ProcessCustomKeyTouches(pad, br, touches, nowSec);
                if (customConsumed)
                {
                    ResetMenuTapState();
                    ApplyToPad(pad, Vector2.Zero, false, false, false);
                    return true;
                }
            }
            else
            {
                ClearCustomButtonTouches();
            }

            // 1. Handle taps on Context Helper Bar (Inventory X1/1/2/XFER/KEY/ESC, TextInput KEY, Mod/Other ESC-only)
            if ((showInvCtx || showKeyOnly || showEscOnly) && touches.Count > 0)
            {
                bool sawCtx = false;
                for (int i = 0; i < touches.Count; i++)
                {
                    TouchLocation tl = touches[i];
                    Vector2 vp = MapRawToViewport(tl.Position);
                    Point pt = new Point((int)vp.X, (int)vp.Y);
                    bool active = tl.State == TouchLocationState.Pressed || tl.State == TouchLocationState.Moved;

                    if (tl.Id == _ctxTouchId)
                    {
                        if (active) sawCtx = true;
                        continue;
                    }

                    if (tl.State == TouchLocationState.Pressed)
                    {
                        if (showInvCtx)
                        {
                            if (_cfg.MobileShopAndDrag)
                            {
                                GetMobileInvCtxRects(topMenu, out Rectangle rX1, out Rectangle rHalf, out Rectangle rGop, out Rectangle rXep, out Rectangle rKey, out Rectangle rEsc);
                                if (!rX1.IsEmpty && rX1.Contains(pt)) { _invShop.ToggleTapMode(MobileInventoryShopHelper.ChestTapMode.SingleOne); _ctxTouchId = tl.Id; sawCtx = true; try { Game1.playSound("smallSelect"); } catch { } continue; }
                                if (!rHalf.IsEmpty && rHalf.Contains(pt)) { _invShop.ToggleTapMode(MobileInventoryShopHelper.ChestTapMode.HalfStack); _ctxTouchId = tl.Id; sawCtx = true; try { Game1.playSound("smallSelect"); } catch { } continue; }
                                if (!rGop.IsEmpty && rGop.Contains(pt) && topMenu is ItemGrabMenu grabGop)
                                {
                                    // Bug #50: Route through native fillStacksButton via receiveLeftClick so Better Chests / Convenient Inventory hooks run!
                                    try
                                    {
                                        if (grabGop.fillStacksButton != null)
                                        {
                                            Point bc = grabGop.fillStacksButton.bounds.Center;
                                            grabGop.receiveLeftClick(bc.X, bc.Y, true);
                                        }
                                        else
                                        {
                                            grabGop.FillOutStacks();
                                            Game1.playSound("Ship");
                                        }
                                    }
                                    catch { }
                                    _ctxTouchId = tl.Id; sawCtx = true; continue;
                                }
                                if (!rXep.IsEmpty && rXep.Contains(pt) && topMenu is ItemGrabMenu grabXep && grabXep.ItemsToGrabMenu?.actualInventory != null)
                                {
                                    // Bug #50: Route through native organizeButton via receiveLeftClick so Better Chests / Convenient Inventory hooks run!
                                    try
                                    {
                                        if (grabXep.organizeButton != null)
                                        {
                                            Point bc = grabXep.organizeButton.bounds.Center;
                                            grabXep.receiveLeftClick(bc.X, bc.Y, true);
                                        }
                                        else
                                        {
                                            ItemGrabMenu.organizeItemsInList(grabXep.ItemsToGrabMenu.actualInventory);
                                            Game1.playSound("Ship");
                                        }
                                    }
                                    catch { }
                                    _ctxTouchId = tl.Id; sawCtx = true; continue;
                                }
                                if (!rKey.IsEmpty && rKey.Contains(pt)) { TriggerKeyboardSmart(pad, br, null, topMenu); _ctxTouchId = tl.Id; sawCtx = true; continue; }
                                if (!rEsc.IsEmpty && rEsc.Contains(pt)) { _invShop.Reset(); CloseTopmostMenu(rawMenu, topMenu); _ctxTouchId = tl.Id; sawCtx = true; continue; }
                            }
                            else
                            {
                                if (_ctxX1Rect.Contains(pt)) { br?.ToggleSingleItemMode(pad); _ctxTouchId = tl.Id; sawCtx = true; try { Game1.playSound("smallSelect"); } catch { } continue; }
                                if (_ctxHalfRect.Contains(pt)) { br?.ToggleHalfStackMode(pad); _ctxTouchId = tl.Id; sawCtx = true; try { Game1.playSound("smallSelect"); } catch { } continue; }
                                if (_ctxXferRect.Contains(pt)) { br?.ToggleQuickTransferMode(pad); _ctxTouchId = tl.Id; sawCtx = true; try { Game1.playSound("smallSelect"); } catch { } continue; }
                                if (_ctxKeyRect.Contains(pt)) { TriggerKeyboardSmart(pad, br, null, topMenu); _ctxTouchId = tl.Id; sawCtx = true; continue; }
                                if (_ctxEscRect.Contains(pt)) { _invShop.Reset(); CloseTopmostMenu(rawMenu, topMenu); _ctxTouchId = tl.Id; sawCtx = true; continue; }
                            }
                        }
                        else if (showKeyOnly)
                        {
                            if (_ctxX1Rect.Contains(pt))
                            {
                                TriggerKeyboardSmart(pad, br, null, topMenu);
                                _ctxTouchId = tl.Id;
                                sawCtx = true;
                                continue;
                            }
                            if (_ctxHalfRect.Contains(pt) && topMenu.readyToClose())
                            {
                                CloseTopmostMenu(rawMenu, topMenu);
                                _ctxTouchId = tl.Id;
                                sawCtx = true;
                                continue;
                            }
                        }
                        else if (showEscOnly && _ctxQuestEscRect.Contains(pt))
                        {
                            CloseTopmostMenu(rawMenu, topMenu);
                            _ctxTouchId = tl.Id;
                            sawCtx = true;
                            continue;
                        }
                    }
                }
                if (!sawCtx) _ctxTouchId = -1;
                if (sawCtx)
                {
                    ResetMenuTapState();
                    _simMouseLeftPulseFrames = 0;
                    _simMouseRightPulseFrames = 0;
                    ApplyToPad(pad, Vector2.Zero, false, false, false);
                    return true;
                }
            }

            // 1b. UNIVERSAL 3RD-PARTY MOD MENU ENGINE (GenericModConfigMenu, SpaceCore, CJB, Lookup Anything, Chests Anywhere, BetterGameMenu, StardewUI, etc.)
            // Drives ALL mod menus via TRUE Simulated Mouse (Mouse.GetState / InputState / SMAPI ButtonPressed) + Horizontal Slider Drag + Vertical Swipe Scroll + Long-Press Right-Click!
            if (isThirdParty)
            {
                _menuPadNeutralized = false;
                _invShop.Reset();
                UpdateThirdPartyModMenu(pad, topMenu, touches, nowSec);
                return true;
            }
            if (topMenu is GameMenu gmSub && IsThirdPartyGameMenuPageTap(gmSub, touches))
            {
                _menuPadNeutralized = false;
                _invShop.Reset();
                UpdateThirdPartyModMenu(pad, topMenu, touches, nowSec);
                return true;
            }

            // 2. Mobile-style Shop (Buy/Sell/Dresser) & Inventory/Chest Drag-and-Drop / Tap-to-Transfer / Long-Press Split
            // NEVER let legacy PC split flags kill MobileShopAndDrag when Mobile mode is enabled!
            if (_cfg.MobileShopAndDrag)
            {
                if (_invShop.Update(topMenu, touches, _fnRawToVp, _fnVpToUi, _fnUiToVp, _vpW, _vpH, nowSec))
                {
                    ResetMenuTapState();
                    NeutralizeMenuPad(pad);
                    return true;
                }
            }
            else if (!_invShop.IsPopupOpen)
            {
                _invShop.Reset();
            }

            _menuPadNeutralized = false;
            // 3. Universal Direct Vanilla Menu Touch Handler with Global Mouse Sync!
            if (touches.Count == 0)
            {
                ResetMenuTapState();
                if (_gameMenuModClickPulseFrames > 0)
                {
                    _gameMenuModClickPulseFrames--;
                    Point? pulsePos = _gameMenuModClickRawPos ?? _lastMenuMouseRaw;
                    if (pulsePos.HasValue)
                    {
                        try { Game1.lastCursorMotionWasMouse = true; } catch { }
                    }
                    EnsureBridge(pad)?.ApplyInputWithMouse(pad, Vector2.Zero, false, false, false, pulsePos, true, false, _rawW, _rawH);
                    return true;
                }
                // Keep simulated mouse position at last tapped point in RAW BackBuffer pixels (LeftDown=false) so Carpenter/Museum/Tooltips stay aligned!
                // Clamp away from screen borders when idle in CarpenterMenu/MuseumMenu so vanilla edge-scroll (<64px / >=-128px) never pans uncontrollably!
                Point? idlePos = _lastMenuMouseRaw;
                if ((topMenu is CarpenterMenu cmIdle && cmIdle.onFarm) || topMenu is MuseumMenu)
                {
                    int safeMarginX = Math.Min(192, Math.Max(64, _rawW / 5));
                    int safeMarginY = Math.Min(160, Math.Max(64, _rawH / 5));
                    int baseX = idlePos?.X ?? (_rawW / 2);
                    int baseY = idlePos?.Y ?? (_rawH / 2);
                    Point safePt = new Point(
                        Math.Clamp(baseX, safeMarginX, Math.Max(safeMarginX, _rawW - safeMarginX)),
                        Math.Clamp(baseY, safeMarginY, Math.Max(safeMarginY, _rawH - safeMarginY)));
                    idlePos = safePt;
                    _lastMenuMouseRaw = safePt;
                    try
                    {
                        var prev = Game1.oldMouseState;
                        Game1.oldMouseState = new MouseState(safePt.X, safePt.Y, prev.ScrollWheelValue, ButtonState.Released, prev.MiddleButton, prev.RightButton, prev.XButton1, prev.XButton2);
                    }
                    catch { }
                }
                EnsureBridge(pad)?.ApplyInputWithMouse(pad, Vector2.Zero, false, false, false, idlePos, false, false, _rawW, _rawH);
                return true;
            }

            for (int i = 0; i < touches.Count; i++)
            {
                TouchLocation tl = touches[i];
                Vector2 vp = MapRawToViewport(tl.Position);
                Point ui = ViewportToUi(vp);
                _lastMenuMouseRaw = ViewportToRaw(vp);

                if (tl.State == TouchLocationState.Pressed && _menuTapTouchId < 0)
                {
                    _menuTapTouchId = tl.Id;
                    _menuTapStartVp = vp;
                    _menuTapLastVp = vp;
                    _menuTapLastY = vp.Y;
                    _menuTapAccumY = 0f;
                    _menuTapDragged = false;
                    _menuTapRightClicked = false;
                    _menuTapStartSec = nowSec;
                    _menuTapImmediateDrag = IsImmediateDragMenu(topMenu, ui, out _menuDragClampX);
                    _menuTapCameraPan = !_menuTapImmediateDrag && IsCameraPanMenu(topMenu, ui);

                    int dragUiX = (_menuTapImmediateDrag && _menuDragClampX >= 0) ? _menuDragClampX : ui.X;
                    SyncVanillaMouse(vp, _menuTapImmediateDrag);
                    try { topMenu.performHoverAction(dragUiX, ui.Y); } catch { }
                    if (!_menuTapImmediateDrag)
                        ApplySkillsPageHoverAssist(topMenu, ui);
                    if (_menuTapImmediateDrag)
                    {
                        if (topMenu is CharacterCustomization ccStart && TryStartCharacterColorPickerDrag(ccStart, ui, vp))
                        {
                            // Direct 60fps touch drag on Hue/Sat/Val slider (immune to SnappyMenus & 100ms throttle!)
                        }
                        else
                        {
                            try { topMenu.receiveLeftClick(dragUiX, ui.Y, true); } catch { }
                        }
                    }
                }
                else if (tl.State == TouchLocationState.Moved && tl.Id == _menuTapTouchId)
                {
                    if (_menuTapRightClicked)
                        continue;

                    if (_menuTapImmediateDrag)
                    {
                        if (_ccColorPicker != null && ReferenceEquals(_ccColorMenu, topMenu as CharacterCustomization))
                        {
                            SyncVanillaMouse(vp, true);
                            UpdateCharacterColorPickerDrag(ui, vp);
                        }
                        else
                        {
                            int dragUiX = _menuDragClampX >= 0 ? _menuDragClampX : ui.X;
                            SyncVanillaMouse(vp, true);
                            try { topMenu.leftClickHeld(dragUiX, ui.Y); } catch { }
                        }
                    }
                    else if (_menuTapCameraPan)
                    {
                        Vector2 delta = vp - _menuTapLastVp;
                        _menuTapLastVp = vp;
                        if (!_menuTapDragged && Vector2.Distance(vp, _menuTapStartVp) >= 16f)
                        {
                            _menuTapDragged = true;
                            _hasCarpenterPreview = false;
                        }
                        if (_menuTapDragged)
                        {
                            int panX = (int)Math.Round(-delta.X * Game1.viewport.Width / Math.Max(1f, _vpW));
                            int panY = (int)Math.Round(-delta.Y * Game1.viewport.Height / Math.Max(1f, _vpH));
                            if (panX != 0 || panY != 0)
                            {
                                try { Game1.panScreen(panX, panY); } catch { }
                            }
                            SyncVanillaMouse(vp, false);
                            try { topMenu.performHoverAction(ui.X, ui.Y); } catch { }
                        }
                    }
                    else
                    {
                        float dy = vp.Y - _menuTapLastY;
                        _menuTapLastY = vp.Y;
                        float totalDist = Vector2.Distance(vp, _menuTapStartVp);
                        float totalDy = Math.Abs(vp.Y - _menuTapStartVp.Y);
                        float dragThresh = Math.Max(22f, _vpH * 0.026f);
                        if (!_menuTapDragged && totalDy >= dragThresh)
                        {
                            _menuTapDragged = true;
                            _menuTapAccumY = vp.Y - _menuTapStartVp.Y;
                        }
                        else if (_menuTapDragged)
                        {
                            _menuTapAccumY += dy;
                        }
                        if (_menuTapDragged)
                        {
                            float step = Math.Max(28f, _vpH * 0.052f);
                            while (Math.Abs(_menuTapAccumY) >= step)
                            {
                                int wheel = _menuTapAccumY > 0 ? 120 : -120;
                                _menuTapAccumY -= Math.Sign(_menuTapAccumY) * step;
                                try { topMenu.receiveScrollWheelAction(wheel); } catch { }
                            }
                        }
                        else if (totalDist < 16f && (nowSec - _menuTapStartSec) >= 0.45 && CanLongPressRightClick(topMenu))
                        {
                            _menuTapRightClicked = true;
                            SyncVanillaMouse(vp, false);
                            try { topMenu.performHoverAction(ui.X, ui.Y); } catch { }
                            try { topMenu.receiveRightClick(ui.X, ui.Y, true); } catch { }
                            try { Game1.playSound("smallSelect"); } catch { }
                        }
                        else
                        {
                            SyncVanillaMouse(vp, false);
                            try { topMenu.performHoverAction(ui.X, ui.Y); } catch { }
                            ApplySkillsPageHoverAssist(topMenu, ui);
                        }
                    }
                }
                else if ((tl.State == TouchLocationState.Released || tl.State == TouchLocationState.Invalid) && tl.Id == _menuTapTouchId)
                {
                    SyncVanillaMouse(vp, false);
                    if (_menuTapRightClicked)
                    {
                        ResetMenuTapState();
                        continue;
                    }
                    if (_menuTapImmediateDrag)
                    {
                        if (_ccColorPicker != null && ReferenceEquals(_ccColorMenu, topMenu as CharacterCustomization))
                        {
                            UpdateCharacterColorPickerDrag(ui, vp);
                            try { _ccColorMenu.releaseLeftClick(ui.X, ui.Y); } catch { }
                        }
                        else
                        {
                            int dragUiX = _menuDragClampX >= 0 ? _menuDragClampX : ui.X;
                            try { topMenu.releaseLeftClick(dragUiX, ui.Y); } catch { }
                        }
                    }
                    else if (!_menuTapDragged)
                    {
                        CraftingPage cp = _cfg.SafeCrafting ? GetActiveCraftingPage(topMenu) : null;
                        CraftingRecipe hitCraftRecipe = null;
                        ClickableTextureComponent hitRecipe = cp != null ? FindCraftingRecipeAt(cp, ui, out hitCraftRecipe) : null;
                        JunimoNoteMenu jnm = topMenu as JunimoNoteMenu;
                        ClickableComponent hitJunimo = jnm != null ? FindJunimoBundleSlotAt(jnm, ui) : null;

                        if (cp != null && hitRecipe != null && hitCraftRecipe != null)
                        {
                            // FIXED: 1st tap NEVER crafts immediately — opens Authentic Stardew Mobile Crafting Sheet with ingredients & quantity slider!
                            _invShop.OpenCraftingPopup(topMenu, cp, hitRecipe, hitCraftRecipe, tl.Id);
                        }
                        else if (jnm != null && hitJunimo != null)
                        {
                            if (_cfg.SafeCrafting && (!ReferenceEquals(hitJunimo, _junimoHoveredSlot) || !ReferenceEquals(jnm, _junimoHoverMenu)))
                            {
                                // 1st tap on Community Center bundle item: preview before depositing!
                                _junimoHoverMenu = jnm;
                                _junimoHoveredSlot = hitJunimo;
                                try { jnm.performHoverAction(ui.X, ui.Y); } catch { }
                                try { Game1.playSound("smallSelect"); } catch { }
                            }
                            else
                            {
                                // FIXED: REAL 1-tap auto-deposit straight into matching Community Center bundle slot (zero stuck heldItem!)
                                _junimoHoverMenu = null;
                                _junimoHoveredSlot = null;
                                TryAutoDepositJunimoItem(jnm, ui);
                            }
                        }
                        else if (topMenu is CarpenterMenu cmFarm && cmFarm.onFarm && !cmFarm.freeze && _menuTapCameraPan &&
                                 (cmFarm.Action == CarpenterMenu.CarpentryAction.None ||
                                  cmFarm.Action == CarpenterMenu.CarpentryAction.Demolish ||
                                  (cmFarm.Action == CarpenterMenu.CarpentryAction.Move && cmFarm.buildingToMove != null)))
                        {
                            // Safe 2-Tap Preview on Robin/Wizard building placement, move-destination & demolish:
                            // (Picking up a building to Move, Upgrade, or Paint executes immediately on 1st tap!)
                            // 1st tap shows exact Green/Red blueprint at finger; 2nd tap nearby confirms!
                            if (!_hasCarpenterPreview || !ReferenceEquals(_carpenterPreviewMenu, cmFarm) || Vector2.Distance(vp, _carpenterPreviewVp) > 108f)
                            {
                                _carpenterPreviewMenu = cmFarm;
                                _carpenterPreviewVp = vp;
                                _hasCarpenterPreview = true;
                                try { cmFarm.performHoverAction(ui.X, ui.Y); } catch { }
                                try { Game1.playSound("smallSelect"); } catch { }
                            }
                            else
                            {
                                _hasCarpenterPreview = false;
                                try { cmFarm.performHoverAction(ui.X, ui.Y); } catch { }
                                try { cmFarm.receiveLeftClick(ui.X, ui.Y, true); } catch { }
                                try { cmFarm.releaseLeftClick(ui.X, ui.Y); } catch { }
                            }
                        }
                        else if (TryAutoPlaceCraftStation(topMenu, ui))
                        {
                            _junimoHoverMenu = null;
                            _junimoHoveredSlot = null;
                        }
                        else if (topMenu is ItemGrabMenu grabBtn && TryClickExpandedChestSideButton(grabBtn, ui))
                        {
                            // Expanded touch target for Chest side buttons (Fill Stacks, Organize, Color Picker, Junimo, Last Shipped)!
                        }
                        else if (topMenu is MineElevatorMenu mem && mem.elevators != null && TryClickExpandedElevator(mem, ui))
                        {
                            // Expanded touch target for Mine Elevator floor buttons!
                        }
                        else if (topMenu is CharacterCustomization ccTap && TryTapCharacterCustomizationTextBox(pad, br, ccTap, ui))
                        {
                            // Direct tap on Name / Farm Name / Favorite Thing box -> select & open native iOS 14-27 keyboard immediately!
                        }
                        else if (_cfg.SafeDialogueAndTooltip && topMenu is DialogueBox db && db.isQuestion && !db.transitioning && db.safetyTimer <= 0 && db.responseCC != null && db.responseCC.Count > 0 && TrySafeDialogueResponseTap(db, ui))
                        {
                            // 1st tap highlights choice, 2nd tap confirms cleanly (prevents Heart Event mis-taps!)
                        }
                        else if (TryRescueUnchosenSkillProfessionTap(topMenu, ui))
                        {
                            // 1-tap recovery on SkillsPage when a Level 5/10 profession bar has name == "-1" (#GL-LTQ82M)!
                        }
                        else if (topMenu is GameMenu gmModTap && ShouldRouteGameMenuTapToSmapiMouse(gmModTap, ui))
                        {
                            // Route non-vanilla GameMenu taps (e.g. UI Info Suite 2 Calendar & Help Wanted Quest icons
                            // inside InventoryPage or beside GameMenu!) through a true 2-frame Simulated MouseLeft click
                            // so SMAPI Events.Input.ButtonPressed(SButton.MouseLeft) fires cleanly just like PC!
                            _junimoHoverMenu = null;
                            _junimoHoveredSlot = null;
                            _dlgHoverMenu = null;
                            _dlgHoveredIdx = -1;
                            _hasCarpenterPreview = false;
                            Point clickRaw = ViewportToRaw(vp);
                            _lastMenuMouseRaw = clickRaw;
                            _gameMenuModClickRawPos = clickRaw;
                            _gameMenuModClickPulseFrames = 1;
                            try { Game1.lastCursorMotionWasMouse = true; } catch { }
                            try { topMenu.performHoverAction(ui.X, ui.Y); } catch { }
                            ResetMenuTapState();
                            EnsureBridge(pad)?.ApplyInputWithMouse(pad, Vector2.Zero, false, false, false, clickRaw, true, false, _rawW, _rawH);
                            return true;
                        }
                        else
                        {
                            _junimoHoverMenu = null;
                            _junimoHoveredSlot = null;
                            _dlgHoverMenu = null;
                            _dlgHoveredIdx = -1;
                            _hasCarpenterPreview = false;
                            try { topMenu.performHoverAction(ui.X, ui.Y); } catch { }
                            try { topMenu.receiveLeftClick(ui.X, ui.Y, true); } catch { }
                            try { topMenu.releaseLeftClick(ui.X, ui.Y); } catch { }
                            ApplySkillsPageHoverAssist(topMenu, ui);
                        }
                    }
                    ResetMenuTapState();
                }
            }

            // Keep SimulatedMousePosition synced in RAW BackBuffer pixels (LeftDown=false so Game1.updateActiveMenu doesn't double-click vanilla menus!)
            EnsureBridge(pad)?.ApplyInputWithMouse(pad, Vector2.Zero, false, false, false, _lastMenuMouseRaw, false, false, _rawW, _rawH);
            return true;
        }

        /// <summary>
        /// Zero-deadzone touch-to-mouse dispatcher for Stardew Valley's root TitleMenu screen.
        /// Fires a crisp 2-frame TRUE Simulated Mouse Left-Click at exact raw BackBuffer coordinates
        /// so BOTH vanilla TitleMenu buttons (NEW / LOAD / CO-OP / EXIT / Sound / Language) AND
        /// SMAPI mods using ButtonPressed(SButton.MouseLeft) (like Generic Mod Config Menu's bottom-left gear!) work 100%.
        /// </summary>
        private void UpdateTitleScreenTouches(object pad, TouchCollection touches, double nowSec)
        {
            Point? outPos = _titleClickRawPos ?? _lastMenuMouseRaw;
            bool outLeft = false;

            if (_titleClickPulseFrames > 0)
            {
                _titleClickPulseFrames--;
                outLeft = true;
            }

            bool sawTracked = false;
            for (int i = 0; i < touches.Count; i++)
            {
                TouchLocation tl = touches[i];
                Vector2 vp = MapRawToViewport(tl.Position);
                Point rawPt = ViewportToRaw(vp);

                if (tl.State == TouchLocationState.Pressed && _menuTapTouchId < 0)
                {
                    _menuTapTouchId = tl.Id;
                    _menuTapStartVp = vp;
                    _menuTapStartSec = nowSec;
                    _lastMenuMouseRaw = rawPt;
                    _titleClickRawPos = rawPt;
                    outPos = rawPt;
                    sawTracked = true;
                }
                else if (tl.State == TouchLocationState.Moved && tl.Id == _menuTapTouchId)
                {
                    _lastMenuMouseRaw = rawPt;
                    outPos = rawPt;
                    sawTracked = true;
                }
                else if ((tl.State == TouchLocationState.Released || tl.State == TouchLocationState.Invalid) && tl.Id == _menuTapTouchId)
                {
                    sawTracked = true;
                    Point clickRaw = ViewportToRaw(_menuTapStartVp);
                    _lastMenuMouseRaw = clickRaw;
                    _titleClickRawPos = clickRaw;
                    _titleClickPulseFrames = 1; // Frame 0 (this frame) + Frame 1 -> guarantees Released->Pressed edge for SMAPI & TitleMenu!
                    outPos = clickRaw;
                    outLeft = true;
                    ResetMenuTapState();
                }
            }

            if (!sawTracked && _menuTapTouchId >= 0)
            {
                // Fast tap where iOS dropped Released between frames
                if ((nowSec - _menuTapStartSec) < 0.40)
                {
                    Point clickRaw = ViewportToRaw(_menuTapStartVp);
                    _lastMenuMouseRaw = clickRaw;
                    _titleClickRawPos = clickRaw;
                    _titleClickPulseFrames = 1;
                    outPos = clickRaw;
                    outLeft = true;
                }
                ResetMenuTapState();
            }

            if (outPos.HasValue)
            {
                try { Game1.lastCursorMotionWasMouse = true; } catch { }
            }
            EnsureBridge(pad)?.ApplyInputWithMouse(pad, Vector2.Zero, false, false, false, outPos, outLeft, false, _rawW, _rawH);
        }

        private bool IsTapInsideEscPill(TouchCollection touches)
        {
            for (int i = 0; i < touches.Count; i++)
            {
                Vector2 vp = MapRawToViewport(touches[i].Position);
                if (_ctxQuestEscRect.Contains((int)vp.X, (int)vp.Y))
                    return true;
            }
            return false;
        }

        private static bool ShouldRouteGameMenuTapToSmapiMouse(GameMenu gm, Point ui)
        {
            if (gm == null)
                return false;
            try
            {
                if (gm.upperRightCloseButton != null && gm.upperRightCloseButton.containsPoint(ui.X, ui.Y))
                    return false;
                if (gm.tabs != null)
                {
                    for (int i = 0; i < gm.tabs.Count; i++)
                    {
                        var t = gm.tabs[i];
                        if (t != null && t.containsPoint(ui.X, ui.Y))
                            return false;
                    }
                }
                IClickableMenu curPage = gm.GetCurrentPage();
                if (curPage is InventoryPage)
                {
                    // Any tap inside InventoryPage that is NOT a vanilla slot/equipment/organize/trash/junimo button
                    // (e.g. UI Info Suite 2 Calendar & Help Wanted Quest buttons!) fires real SMAPI MouseLeft!
                    return !ExternalInputBridge.IsPointOnVanillaInventoryControl(gm, ui);
                }
                // On other GameMenu tabs, route taps OUTSIDE the main menu frame (sidebars/overlays added by mods)
                if (ui.X < gm.xPositionOnScreen || ui.X > gm.xPositionOnScreen + gm.width ||
                    ui.Y < gm.yPositionOnScreen || ui.Y > gm.yPositionOnScreen + gm.height)
                {
                    return true;
                }
            }
            catch { }
            return false;
        }

        private bool IsThirdPartyGameMenuPageTap(GameMenu gm, TouchCollection touches)
        {
            IClickableMenu curPage = null;
            try { curPage = gm?.GetCurrentPage(); } catch { }
            if (!IsThirdPartyModMenu(curPage))
                return false;
            if (_modTouchState != ModTouchState.None || _simMouseLeftPulseFrames > 0 || _simMouseRightPulseFrames > 0)
                return true;
            for (int i = 0; i < touches.Count; i++)
            {
                Point ui = ViewportToUi(MapRawToViewport(touches[i].Position));
                // Keep top tab strip & upper-right close button on vanilla GameMenu; route page interior to 3rd-party mouse bridge!
                if (ui.Y >= gm.yPositionOnScreen + 64 &&
                    (gm.upperRightCloseButton == null || !gm.upperRightCloseButton.containsPoint(ui.X, ui.Y)))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Dedicated touch handler for Stardew Valley's LevelUpMenu (#GL-LTQ82M, Bug #47):
        /// Routes ALL taps (vanilla AND modded Walk of Life / MARGO / Prestige / Vanilla Plus Professions >2 cards!)
        /// through real mouse hover + 2-frame simulated MouseLeft press so LevelUpMenu.update(GameTime) and
        /// every Harmony profession patch execute natively without direct Game1.player.professions.Add mutation.
        /// </summary>
        private void UpdateLevelUpMenuTouches(object pad, LevelUpMenu lum, TouchCollection touches, double nowSec)
        {
            if (lum == null)
                return;

            // Modded LevelUpMenu subclasses (e.g. SpaceCore): drive via real 2-frame simulated mouse click!
            if (lum.GetType() != typeof(LevelUpMenu))
            {
                UpdateTitleScreenTouches(pad, touches, nowSec);
                return;
            }

            Point? outPos = _lastMenuMouseRaw;
            bool outLeft = false;

            if (_titleClickPulseFrames > 0)
            {
                _titleClickPulseFrames--;
                outPos = _titleClickRawPos ?? _lastMenuMouseRaw;
                outLeft = true;
            }

            void EmitLevelUpClick(Vector2 tapVp, Point tapUi)
            {
                if (!lum.isActive || !lum.CanReceiveInput() || !lum.readyToClose())
                    return;

                Vector2 targetVp = tapVp;
                Point targetUi = tapUi;

                // Generous mobile hit-snap onto OK button when viewing skill summary (non-profession chooser)
                if (!lum.isProfessionChooser && lum.informationUp && lum.okButton != null)
                {
                    Rectangle b = lum.okButton.bounds;
                    Rectangle hitRect = new Rectangle(b.X - 32, b.Y - 32, b.Width + 64, b.Height + 64);
                    if (hitRect.Contains(tapUi))
                    {
                        targetUi = b.Center;
                        targetVp = UiToViewport(targetUi);
                    }
                }

                Point clickRaw = ViewportToRaw(targetVp);
                _lastMenuMouseRaw = clickRaw;
                _titleClickRawPos = clickRaw;
                _titleClickPulseFrames = 1; // 2-frame MouseLeft pulse guarantees LevelUpMenu.update() & Harmony patches see the click!
                outPos = clickRaw;
                outLeft = true;
                SyncVanillaMouse(targetVp, false);
                try { lum.performHoverAction(targetUi.X, targetUi.Y); } catch { }
                try { lum.receiveLeftClick(targetUi.X, targetUi.Y, true); } catch { }
            }

            bool sawTracked = false;
            for (int i = 0; i < touches.Count; i++)
            {
                TouchLocation tl = touches[i];
                Vector2 vp = MapRawToViewport(tl.Position);
                Point ui = ViewportToUi(vp);
                Point rawPt = ViewportToRaw(vp);

                if (tl.State == TouchLocationState.Pressed && _menuTapTouchId < 0)
                {
                    _menuTapTouchId = tl.Id;
                    _menuTapStartVp = vp;
                    _menuTapStartSec = nowSec;
                    _menuTapDragged = false;
                    _lastMenuMouseRaw = rawPt;
                    outPos = rawPt;
                    SyncVanillaMouse(vp, false);
                    try { lum.performHoverAction(ui.X, ui.Y); } catch { }
                    sawTracked = true;
                }
                else if (tl.State == TouchLocationState.Moved && tl.Id == _menuTapTouchId)
                {
                    _lastMenuMouseRaw = rawPt;
                    outPos = rawPt;
                    if (Vector2.Distance(vp, _menuTapStartVp) >= Math.Max(28f, _vpH * 0.04f))
                        _menuTapDragged = true;
                    SyncVanillaMouse(vp, false);
                    try { lum.performHoverAction(ui.X, ui.Y); } catch { }
                    sawTracked = true;
                }
                else if ((tl.State == TouchLocationState.Released || tl.State == TouchLocationState.Invalid) && tl.Id == _menuTapTouchId)
                {
                    sawTracked = true;
                    if (!_menuTapDragged)
                        EmitLevelUpClick(vp, ui);
                    ResetMenuTapState();
                }
            }

            if (!sawTracked && _menuTapTouchId >= 0)
            {
                if (!_menuTapDragged && (nowSec - _menuTapStartSec) < 0.40)
                {
                    Point tapUi = ViewportToUi(_menuTapStartVp);
                    EmitLevelUpClick(_menuTapStartVp, tapUi);
                }
                ResetMenuTapState();
            }

            if (outPos.HasValue)
            {
                try { Game1.lastCursorMotionWasMouse = true; } catch { }
            }
            EnsureBridge(pad)?.ApplyInputWithMouse(pad, Vector2.Zero, false, false, false, outPos, outLeft, false, _rawW, _rawH);
        }

        /// <summary>
        /// Expands SkillsPage hover detection across the entire horizontal skill row (icon, name, yellow pips,
        /// and level number) and anchors _lastMenuMouseRaw onto the row's skillArea so the skill tooltip stays
        /// visible after lifting the finger on mobile!
        /// </summary>
        private void ApplySkillsPageHoverAssist(IClickableMenu topMenu, Point ui)
        {
            if (!(topMenu is GameMenu gm))
                return;
            SkillsPage sp = null;
            try { sp = gm.GetCurrentPage() as SkillsPage; } catch { }
            if (sp == null || sp.skillAreas == null)
                return;

            try
            {
                string curHover = SkillsHoverTextField?.GetValue(sp) as string;
                if (!string.IsNullOrEmpty(curHover))
                    return;

                if (ui.X < sp.xPositionOnScreen + 24 || ui.X > sp.xPositionOnScreen + sp.width - 24)
                    return;

                for (int i = 0; i < sp.skillAreas.Count; i++)
                {
                    ClickableTextureComponent area = sp.skillAreas[i];
                    if (area == null) continue;
                    if (ui.Y >= area.bounds.Y - 8 && ui.Y <= area.bounds.Bottom + 8)
                    {
                        Point c = area.bounds.Center;
                        sp.performHoverAction(c.X, c.Y);
                        Vector2 snapVp = UiToViewport(c);
                        _lastMenuMouseRaw = ViewportToRaw(snapVp);
                        SyncVanillaMouse(snapVp, false);
                        return;
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// 1-tap rescue on SkillsPage (#GL-LTQ82M): if a player previously missed choosing a Level 5 or 10
        /// profession (shown as an unchosen skillBar with name == "-1"), tapping that bar opens LevelUpMenu
        /// immediately so they can pick their profession right away without waiting for bedtime!
        /// </summary>
        private static bool TryRescueUnchosenSkillProfessionTap(IClickableMenu topMenu, Point ui)
        {
            if (!(topMenu is GameMenu gm))
                return false;
            SkillsPage sp = null;
            try { sp = gm.GetCurrentPage() as SkillsPage; } catch { }
            if (sp?.skillBars == null)
                return false;

            for (int i = 0; i < sp.skillBars.Count; i++)
            {
                ClickableTextureComponent bar = sp.skillBars[i];
                if (bar == null || bar.name != "-1")
                    continue;
                Rectangle padded = new Rectangle(bar.bounds.X - 8, bar.bounds.Y - 8, bar.bounds.Width + 16, bar.bounds.Height + 16);
                if (!padded.Contains(ui))
                    continue;

                int row = bar.myID % 100;
                // Bug #17: Restrict strictly to the 5 vanilla skills (rows 0..4); NEVER map SpaceCore custom skills (row >= 5) to Luck (5)!
                if (row < 0 || row > 4)
                    continue;
                int targetLevel = bar.myID >= 200 ? 10 : 5;
                // SkillsPage row layout -> Farmer skill index: 0=Farming(0), 1=Mining(3), 2=Foraging(2), 3=Fishing(1), 4=Combat(4)
                int skillIdx = row == 0 ? 0 : (row == 1 ? 3 : (row == 2 ? 2 : (row == 3 ? 1 : 4)));
                if (targetLevel == 10 && Game1.player != null && LevelUpMenu.getProfessionTitleFromNumber(0) != null)
                {
                    // Ensure prerequisite Level 5 profession exists before opening Level 10 chooser
                    int lv5 = sp.skillBars.Exists(b => b != null && b.myID == 100 + row && b.name == "-1") ? 5 : 10;
                    targetLevel = lv5;
                }
                try
                {
                    Game1.playSound("bigSelect");
                    Game1.activeClickableMenu = new LevelUpMenu(skillIdx, targetLevel);
                    return true;
                }
                catch { }
            }
            return false;
        }

        private static void CloseTopmostMenu(IClickableMenu rawMenu, IClickableMenu topMenu)
        {
            if (topMenu == null || topMenu is SaveGameMenu || topMenu is ShippingMenu || topMenu is ReadyCheckDialog)
                return;

            if (topMenu is LevelUpMenu lumEsc)
            {
                if (lumEsc.isProfessionChooser)
                {
                    try { Game1.playSound("cancel"); } catch { }
                    return;
                }
                if (lumEsc.readyToClose() && lumEsc.CanReceiveInput())
                {
                    try { lumEsc.okButtonClicked(); } catch { }
                    return;
                }
            }
            if ((topMenu is ForgeMenu fmBusy && fmBusy.IsBusy()) ||
                (topMenu is TailoringMenu tmBusy && tmBusy.IsBusy()) ||
                (topMenu is DyeMenu dmBusy && dmBusy.IsBusy()) ||
                (topMenu is GeodeMenu gmBusy && (gmBusy.waitingForServerResponse || gmBusy.geodeAnimationTimer > 0)))
            {
                try { Game1.playSound("cancel"); } catch { }
                return;
            }

            try
            {
                // Rescue any item held on cursor before closing MenuWithInventory (Forge, Tailoring, Chest, Shop, etc.)
                if (topMenu is MenuWithInventory mwi && mwi.heldItem != null)
                    TryReturnHeldItemToInventoryMenu(mwi, Point.Zero);

                if (topMenu != null && !ReferenceEquals(topMenu, rawMenu))
                {
                    topMenu.receiveKeyPress(Keys.Escape);
                    if (ReferenceEquals(GetTopmostMenu(Game1.activeClickableMenu), topMenu) && topMenu.readyToClose())
                        topMenu.exitThisMenu(true);
                    return;
                }

                // Route ALL top-level vanilla & mod menus through receiveKeyPress(Keys.Escape) + exitThisMenu()
                // so cleanupBeforeExit() ALWAYS runs (returns ForgeMenu/TailoringMenu/MuseumMenu items, restores
                // CarpenterMenu/PurchaseAnimalsMenu/AnimalQueryMenu farm camera & HUD, triggers JunimoNoteMenu
                // bundle completion cutscene, and clears FishingRod.showingTreasure)!
                topMenu.receiveKeyPress(Keys.Escape);
                if (ReferenceEquals(Game1.activeClickableMenu, topMenu))
                {
                    if (topMenu.readyToClose())
                    {
                        topMenu.exitThisMenu(true);
                        if (ReferenceEquals(Game1.activeClickableMenu, topMenu))
                        {
                            try { topMenu.emergencyShutDown(); } catch { }
                            Game1.exitActiveMenu();
                        }
                    }
                    else
                    {
                        try { Game1.playSound("cancel"); } catch { }
                    }
                }
            }
            catch
            {
                try
                {
                    if (topMenu != null && topMenu.readyToClose())
                    {
                        try { topMenu.emergencyShutDown(); } catch { }
                        Game1.exitActiveMenu();
                    }
                }
                catch { }
            }
        }

        /// <summary>
        /// Universal touch-to-mouse bridge for ALL 3rd-party SMAPI Mod UIs (GenericModConfigMenu / SpaceShared.UI,
        /// SpaceCore, CJB Cheats/ItemSpawner, Lookup Anything, Chests Anywhere, Better Game Menu, StardewUI, etc.).
        /// Drives TouchVirtualPad.SimulatedMousePosition in EXACT RAW BackBuffer pixels (matching Game1.getMouseX = X / uiScale)
        /// and distinguishes Tap (1-frame MouseLeft pulse), Horizontal Slider/Scrollbar Drag (held MouseLeft),
        /// Vertical Swipe Scroll (receiveScrollWheelAction + SpaceShared.UI.Dropdown scroll), and Long-Press Right-Click!
        /// </summary>
        private void UpdateThirdPartyModMenu(object pad, IClickableMenu modMenu, TouchCollection touches, double nowSec)
        {
            Point? outPos = _lastMenuMouseRaw;
            bool outLeft = false;
            bool outRight = false;

            // 1. Drain any queued 1-frame tap click pulse cleanly
            if (_simMouseLeftPulseFrames > 0)
            {
                _simMouseLeftPulseFrames--;
                outPos = _simMousePulsePos ?? _lastMenuMouseRaw;
                outLeft = true;
            }
            else if (_simMouseRightPulseFrames > 0)
            {
                _simMouseRightPulseFrames--;
                outPos = _simMousePulsePos ?? _lastMenuMouseRaw;
                outRight = true;
            }

            bool sawTracked = false;
            for (int i = 0; i < touches.Count; i++)
            {
                TouchLocation tl = touches[i];
                Vector2 vp = MapRawToViewport(tl.Position);
                Point rawPt = ViewportToRaw(vp);

                if (tl.State == TouchLocationState.Pressed && _menuTapTouchId < 0)
                {
                    _menuTapTouchId = tl.Id;
                    _menuTapStartVp = vp;
                    _menuTapLastVp = vp;
                    _menuTapLastY = vp.Y;
                    _menuTapAccumY = 0f;
                    _menuTapStartSec = nowSec;
                    _modTouchState = ModTouchState.Pending;
                    _lastMenuMouseRaw = rawPt;
                    outPos = rawPt;
                    sawTracked = true;
                }
                else if (tl.State == TouchLocationState.Moved && tl.Id == _menuTapTouchId)
                {
                    sawTracked = true;
                    _lastMenuMouseRaw = rawPt;
                    float dxTotal = Math.Abs(vp.X - _menuTapStartVp.X);
                    float dyTotal = Math.Abs(vp.Y - _menuTapStartVp.Y);
                    float distTotal = Vector2.Distance(vp, _menuTapStartVp);
                    float dy = vp.Y - _menuTapLastY;
                    _menuTapLastY = vp.Y;

                    if (_modTouchState == ModTouchState.Pending)
                    {
                        // Bug #17: Narrow scrollbar drag strip (only outer ~6% screen edge or tight ~28px around menu's right border)
                        // so right-thumb vertical scrolling across the menu interior is NEVER hijacked as MouseDrag!
                        bool onScreenRightStrip = _menuTapStartVp.X >= Math.Max(_vpW * 0.94f, _vpW - 56f);
                        bool onMenuRightBorder = false;
                        if (!onScreenRightStrip && modMenu != null && modMenu.width > 120)
                        {
                            Vector2 menuEdgeVp = UiToViewport(new Point(modMenu.xPositionOnScreen + modMenu.width, modMenu.yPositionOnScreen));
                            onMenuRightBorder = Math.Abs(_menuTapStartVp.X - menuEdgeVp.X) <= 28f;
                        }
                        bool onRightScrollbar = (onScreenRightStrip || onMenuRightBorder) && dyTotal >= 10f;
                        bool isHorizSlider = dxTotal >= 12f && dxTotal > dyTotal * 1.15f;
                        if (isHorizSlider || onRightScrollbar)
                        {
                            // Grab slider/scrollbar at exact start point first!
                            _modTouchState = ModTouchState.MouseDrag;
                            Point startRaw = ViewportToRaw(_menuTapStartVp);
                            outPos = startRaw;
                            outLeft = true;
                        }
                        else if (dyTotal >= 22f && dyTotal >= dxTotal)
                        {
                            _modTouchState = ModTouchState.SwipeScroll;
                            _menuTapAccumY = vp.Y - _menuTapStartVp.Y;
                            outPos = rawPt;
                            outLeft = false;
                        }
                        else if (distTotal < 16f && (nowSec - _menuTapStartSec) >= 0.45)
                        {
                            _modTouchState = ModTouchState.RightClicked;
                            outPos = rawPt;
                            outRight = true;
                            try { Game1.playSound("smallSelect"); } catch { }
                        }
                        else
                        {
                            outPos = rawPt;
                            outLeft = false;
                        }
                    }
                    else if (_modTouchState == ModTouchState.MouseDrag)
                    {
                        outPos = rawPt;
                        outLeft = true;
                    }
                    else if (_modTouchState == ModTouchState.SwipeScroll)
                    {
                        _menuTapAccumY += dy;
                        float step = Math.Max(22f, _vpH * 0.036f);
                        if (Math.Abs(_menuTapAccumY) >= step)
                        {
                            // Bug #17: Sync vanilla mouse position BEFORE calling receiveScrollWheelAction so multi-pane
                            // mod UIs (StardewUI, GMCM, Lookup Anything) hit-test the exact finger coordinates on tick 1!
                            SyncVanillaMouse(vp, false);
                            try { Game1.lastCursorMotionWasMouse = true; } catch { }
                        }
                        while (Math.Abs(_menuTapAccumY) >= step)
                        {
                            int wheel = _menuTapAccumY > 0 ? 120 : -120;
                            _menuTapAccumY -= Math.Sign(_menuTapAccumY) * step;
                            if (!TryScrollActiveModDropdown(modMenu, wheel))
                            {
                                try { modMenu.receiveScrollWheelAction(wheel); } catch { }
                            }
                        }
                        outPos = rawPt;
                        outLeft = false;
                    }
                }
                else if ((tl.State == TouchLocationState.Released || tl.State == TouchLocationState.Invalid) && tl.Id == _menuTapTouchId)
                {
                    sawTracked = true;
                    if (_modTouchState == ModTouchState.Pending)
                    {
                        // Clean Tap -> 1-frame TRUE MouseLeft press at start point in RAW BackBuffer pixels!
                        // Triggers SpaceShared.UI.Element.Clicked (GMCM/SpaceCore), Game1.updateActiveMenu -> receiveLeftClick, AND SMAPI ButtonPressed!
                        Point clickRaw = ViewportToRaw(_menuTapStartVp);
                        _lastMenuMouseRaw = clickRaw;
                        _simMousePulsePos = clickRaw;
                        _simMouseLeftPulseFrames = 0; // Apply THIS frame directly!
                        outPos = clickRaw;
                        outLeft = true;
                    }
                    else
                    {
                        outPos = rawPt;
                        outLeft = false;
                    }
                    ResetMenuTapState();
                }
            }

            if (!sawTracked && _menuTapTouchId >= 0)
            {
                // Handle ultra-fast tap on 30 FPS mode where iOS drops the Released state between frames
                if (_modTouchState == ModTouchState.Pending && (nowSec - _menuTapStartSec) < 0.35)
                {
                    Point clickRaw = ViewportToRaw(_menuTapStartVp);
                    _lastMenuMouseRaw = clickRaw;
                    outPos = clickRaw;
                    outLeft = true;
                }
                ResetMenuTapState();
            }

            if (outPos.HasValue)
            {
                // Inform Stardew & SMAPI mods that cursor is mouse-driven (so GMCM/SpaceCore/LookupAnything never snap back to gamepad!)
                try { Game1.lastCursorMotionWasMouse = true; } catch { }
            }
            EnsureBridge(pad)?.ApplyInputWithMouse(pad, Vector2.Zero, false, false, false, outPos, outLeft, outRight, _rawW, _rawH);
        }

        private static bool TryScrollActiveModDropdown(IClickableMenu modMenu, int wheel)
        {
            if (modMenu == null) return false;
            try
            {
                var ddType = modMenu.GetType().Assembly.GetType("SpaceShared.UI.Dropdown", false);
                if (ddType == null) return false;
                const System.Reflection.BindingFlags stat = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                object active = ddType.GetField("ActiveDropdown", stat)?.GetValue(null)
                             ?? ddType.GetProperty("ActiveDropdown", stat)?.GetValue(null);
                if (active == null) return false;
                var m = ddType.GetMethod("ReceiveScrollWheelAction", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                if (m != null)
                {
                    m.Invoke(active, new object[] { wheel });
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static bool CanLongPressRightClick(IClickableMenu menu)
        {
            if (menu == null) return false;
            if (menu is DialogueBox || menu is LetterViewerMenu || menu is BobberBar || menu is TitleMenu || menu is EmoteMenu || menu is MineElevatorMenu)
                return false;
            if (menu is GameMenu gm)
            {
                try { if (gm.GetCurrentPage() is OptionsPage) return false; } catch { }
            }
            return true;
        }

        private void GetMobileInvCtxRects(
            IClickableMenu topMenu,
            out Rectangle rX1,
            out Rectangle rHalf,
            out Rectangle rGop,
            out Rectangle rXep,
            out Rectangle rKey,
            out Rectangle rEsc)
        {
            rX1 = rHalf = rGop = rXep = rKey = rEsc = Rectangle.Empty;
            int x = _ctxX1Rect.X;
            int y = _ctxX1Rect.Y;
            int w = _ctxX1Rect.Width;
            int h = _ctxX1Rect.Height;
            int wWide = _ctxXferRect.Width;
            int gap = Math.Max(4, _ctxHalfRect.X - _ctxX1Rect.Right);

            if (topMenu is ItemGrabMenu grab)
            {
                bool hasQuickStack = grab.fillStacksButton != null && grab.reverseGrab && !grab.shippingBin;
                bool hasOrganize = grab.organizeButton != null && grab.ItemsToGrabMenu?.actualInventory != null;
                rX1 = new Rectangle(x, y, w, h); x += w + gap;
                rHalf = new Rectangle(x, y, w, h); x += w + gap;
                if (hasQuickStack) { rGop = new Rectangle(x, y, wWide, h); x += wWide + gap; }
                if (hasOrganize) { rXep = new Rectangle(x, y, w, h); x += w + gap; }
                rEsc = new Rectangle(x, y, w, h);
                return;
            }
            if (topMenu is GameMenu gm && gm.GetCurrentPage() is InventoryPage)
            {
                rX1 = new Rectangle(x, y, w, h); x += w + gap;
                rHalf = new Rectangle(x, y, w, h); x += w + gap;
                rKey = new Rectangle(x, y, w, h); x += w + gap;
                rEsc = new Rectangle(x, y, w, h);
                return;
            }
            rEsc = new Rectangle(x, y, w, h);
        }

        private static bool TryClickExpandedChestSideButton(ItemGrabMenu grab, Point ui)
        {
            if (grab == null) return false;
            // Never steal taps meant for open Chest Color Picker swatches!
            if (grab.chestColorPicker != null && grab.chestColorPicker.visible && grab.chestColorPicker.isWithinBounds(ui.X, ui.Y))
                return false;

            const int pad = 14;
            ClickableComponent[] btns =
            {
                grab.fillStacksButton,
                grab.organizeButton,
                grab.colorPickerToggleButton,
                grab.specialButton,
                grab.junimoNoteIcon,
                grab.shippingBin ? grab.lastShippedHolder : null
            };
            ClickableComponent best = null;
            float bestDistSq = float.MaxValue;
            for (int i = 0; i < btns.Length; i++)
            {
                var cc = btns[i];
                if (cc == null || !cc.visible || cc.bounds.Width <= 0 || cc.bounds.Height <= 0) continue;
                var expanded = new Rectangle(cc.bounds.X - pad, cc.bounds.Y - pad, cc.bounds.Width + pad * 2, cc.bounds.Height + pad * 2);
                if (expanded.Contains(ui))
                {
                    float dx = cc.bounds.Center.X - ui.X;
                    float dy = cc.bounds.Center.Y - ui.Y;
                    float dSq = dx * dx + dy * dy;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        best = cc;
                    }
                }
            }
            if (best == null) return false;
            try { grab.performHoverAction(best.bounds.Center.X, best.bounds.Center.Y); } catch { }
            try { grab.receiveLeftClick(best.bounds.Center.X, best.bounds.Center.Y, true); } catch { }
            try { grab.releaseLeftClick(best.bounds.Center.X, best.bounds.Center.Y); } catch { }
            return true;
        }

        private static bool TryClickExpandedElevator(MineElevatorMenu mem, Point ui)
        {
            ClickableComponent best = null;
            float bestDistSq = float.MaxValue;
            const int pad = 16;
            for (int i = 0; i < mem.elevators.Count; i++)
            {
                var cc = mem.elevators[i];
                if (cc == null) continue;
                var expanded = new Rectangle(cc.bounds.X - pad, cc.bounds.Y - pad, cc.bounds.Width + pad * 2, cc.bounds.Height + pad * 2);
                if (expanded.Contains(ui))
                {
                    float dx = cc.bounds.Center.X - ui.X;
                    float dy = cc.bounds.Center.Y - ui.Y;
                    float dSq = dx * dx + dy * dy;
                    if (dSq < bestDistSq)
                    {
                        bestDistSq = dSq;
                        best = cc;
                    }
                }
            }
            if (best == null) return false;
            try { mem.performHoverAction(best.bounds.Center.X, best.bounds.Center.Y); } catch { }
            try { mem.receiveLeftClick(best.bounds.Center.X, best.bounds.Center.Y, true); } catch { }
            return true;
        }

        private bool TrySafeDialogueResponseTap(DialogueBox db, Point ui)
        {
            try
            {
                string curStr = db.getCurrentString();
                if (!string.IsNullOrEmpty(curStr) && db.characterIndexInDialogue < curStr.Length - 1)
                {
                    // Question text is still typing out: let 1st tap fast-forward text without selecting any response!
                    db.receiveLeftClick(ui.X, ui.Y, true);
                    return true;
                }
            }
            catch { }

            int hitIdx = -1;
            for (int i = 0; i < db.responseCC.Count; i++)
            {
                var cc = db.responseCC[i];
                if (cc != null && cc.bounds.Contains(ui))
                {
                    hitIdx = i;
                    break;
                }
            }
            if (hitIdx < 0)
            {
                // Swallow stray taps outside response rows so DialogueBox.receiveLeftClick NEVER auto-confirms choice #0!
                _dlgHoverMenu = null;
                _dlgHoveredIdx = -1;
                db.selectedResponse = -1;
                return true;
            }

            if (!ReferenceEquals(_dlgHoverMenu, db) || _dlgHoveredIdx != hitIdx)
            {
                _dlgHoverMenu = db;
                _dlgHoveredIdx = hitIdx;
                db.selectedResponse = hitIdx;
                try { db.performHoverAction(ui.X, ui.Y); } catch { }
                try { Game1.playSound("smallSelect"); } catch { }
                return true;
            }

            // 2nd tap on the same highlighted response -> confirm!
            _dlgHoverMenu = null;
            _dlgHoveredIdx = -1;
            db.selectedResponse = hitIdx;
            try { db.performHoverAction(ui.X, ui.Y); } catch { }
            try { db.receiveLeftClick(ui.X, ui.Y, true); } catch { }
            try { db.releaseLeftClick(ui.X, ui.Y); } catch { }
            return true;
        }

        private bool ProcessCustomKeyTouches(object pad, PadBridge br, TouchCollection touches, double nowSec)
        {
            _customBtnsHeldNow.Clear();
            bool anyCustomTouched = false;

            // Keep existing active custom-button touches
            for (int i = 0; i < touches.Count; i++)
            {
                TouchLocation tl = touches[i];
                bool active = tl.State == TouchLocationState.Pressed || tl.State == TouchLocationState.Moved;
                Vector2 vp = MapRawToViewport(tl.Position);
                Point pt = new Point((int)vp.X, (int)vp.Y);

                // Check if this touch already owns a custom button
                int ownedBtnId = -1;
                foreach (var kv in _customBtnTouchIds)
                {
                    if (kv.Value == tl.Id) { ownedBtnId = kv.Key; break; }
                }

                if (ownedBtnId >= 0)
                {
                    if (active)
                    {
                        _customBtnsHeldNow.Add(ownedBtnId);
                        anyCustomTouched = true;
                    }
                    else
                    {
                        _customBtnTouchIds.Remove(ownedBtnId);
                    }
                    continue;
                }

                if (tl.State == TouchLocationState.Pressed)
                {
                    for (int k = _cfg.CustomKeys.Count - 1; k >= 0; k--)
                    {
                        var btn = _cfg.CustomKeys[k];
                        Rectangle r = GetCustomKeyRect(btn);
                        if (r.Contains(pt))
                        {
                            _customBtnTouchIds[btn.Id] = tl.Id;
                            _customBtnsHeldNow.Add(btn.Id);
                            if (!_customBtnLastPressSec.TryGetValue(btn.Id, out double lastSec) || (nowSec - lastSec) >= 0.16)
                            {
                                _customBtnLastPressSec[btn.Id] = nowSec;
                                _customBtnPulseFrames[btn.Id] = 2; // Clean 2-tick rising-edge pulse for SMAPI + Game1 without menu double-toggling!
                                OnCustomKeyActivated(pad, br, btn);
                            }
                            anyCustomTouched = true;
                            break;
                        }
                    }
                }
            }

            // Prune stale IDs if fingers vanished
            if (_customBtnTouchIds.Count > 0 && touches.Count == 0)
                _customBtnTouchIds.Clear();

            return anyCustomTouched;
        }

        private void OnCustomKeyActivated(object pad, PadBridge br, CustomKeyButton btn)
        {
            if (btn == null || btn.KeyCode <= 0)
                return;

            if (Game1.activeClickableMenu == null)
            {
                // Tell SDViOSTouchControls that any menu opened by this key press (e.g. ESC, E, M, P, I, F6, F7) was requested by the player!
                br?.SetPlayerRequestedMenuOpen(pad, true);
            }
            else if (btn.KeyCode == (int)Keys.Escape)
            {
                br?.SetPlayerRequestedMenuOpen(pad, false);
            }
        }

        private bool IsTouchOwnedByCustomButton(int touchId)
        {
            foreach (var kv in _customBtnTouchIds)
                if (kv.Value == touchId) return true;
            return false;
        }

        public void DrawMenuContextOverlay(object pad, SpriteBatch sb)
        {
            if (sb == null || sb.GraphicsDevice == null)
                return;

            // ALWAYS draw the crisp safe-area SKIP pill during skippable cutscenes — BOTH with Touch AND with
            // an external Gamepad (where vanilla Stardew hides its Skip button due to SnappyMenus!) AND even
            // while a DialogueBox is open!
            if (IsSkippableCutsceneActive())
            {
                DrawSkipCutsceneButtonOnly(pad, sb);
            }

            if (_gamepadHideHud)
                return;

            IClickableMenu rawMenu = Game1.activeClickableMenu;
            if (rawMenu == null)
                return;

            IClickableMenu topMenu = GetTopmostMenu(rawMenu);
            bool isThirdParty = IsThirdPartyModMenu(topMenu);
            if (rawMenu is BobberBar || (rawMenu is TitleMenu && TitleMenu.subMenu == null))
                return;

            bool showInvCtx = IsInventoryContextMenu(topMenu);
            bool showKeyOnly = !showInvCtx && IsTextInputMenu(topMenu);
            bool showEscOnly = !showInvCtx && !showKeyOnly && IsEscOnlyMenu(topMenu);
            // Bug #40: Draw user Custom PC Keys on 3rd-party mod menus too!
            bool allowCustomKeys = AllowCustomKeysInCurrentMenu() && _cfg.CustomKeys.Count > 0;
            bool showInvShop = _invShop.IsPopupOpen || (_cfg.MobileShopAndDrag && (_invShop.IsDraggingItem || _invShop.HasSelectedSlot));
            bool showJunimoHint = _cfg.SafeCrafting && _junimoHoveredSlot != null && ReferenceEquals(_junimoHoverMenu, topMenu as JunimoNoteMenu);
            bool showDlgHint = _cfg.SafeDialogueAndTooltip && _dlgHoveredIdx >= 0 && ReferenceEquals(_dlgHoverMenu, topMenu as DialogueBox) && _dlgHoverMenu.responseCC != null && _dlgHoveredIdx < _dlgHoverMenu.responseCC.Count;
            bool showCarpHint = _hasCarpenterPreview && ReferenceEquals(_carpenterPreviewMenu, topMenu as CarpenterMenu);
            bool showLanCoop = topMenu is CoopMenu || topMenu is FarmhandMenu;
            bool showCcLoupe = _ccColorPicker != null && ReferenceEquals(_ccColorMenu, topMenu as CharacterCustomization);
            if (!showInvCtx && !showKeyOnly && !showEscOnly && !allowCustomKeys && !showInvShop && !showJunimoHint && !showDlgHint && !showCarpHint && !showLanCoop && !showCcLoupe)
                return;

            EnsureTextures(sb.GraphicsDevice);
            if (!RefreshViewport()) return;
            ComputeLayout();
            SyncCustomUiTheme();
            var br = EnsureBridge(pad);

            if (showInvCtx)
            {
                if (_cfg.MobileShopAndDrag)
                {
                    GetMobileInvCtxRects(topMenu, out Rectangle rX1, out Rectangle rHalf, out Rectangle rGop, out Rectangle rXep, out Rectangle rKey, out Rectangle rEsc);
                    if (!rX1.IsEmpty)
                        DrawMinimalPill(sb, rX1, "X1", _invShop.TapMode == MobileInventoryShopHelper.ChestTapMode.SingleOne);
                    if (!rHalf.IsEmpty)
                        DrawMinimalPill(sb, rHalf, "1/2", _invShop.TapMode == MobileInventoryShopHelper.ChestTapMode.HalfStack);
                    if (!rGop.IsEmpty)
                        PixelUi.DrawPixelPill(sb, _pixel, br, rGop, "GOP", PixelRole.Action, false, _vpH);
                    if (!rXep.IsEmpty)
                        PixelUi.DrawPixelPill(sb, _pixel, br, rXep, "XEP", PixelRole.Tool, false, _vpH);
                    if (!rKey.IsEmpty)
                        DrawMinimalPill(sb, rKey, "KEY", false);
                    if (!rEsc.IsEmpty)
                        PixelUi.DrawPixelPill(sb, _pixel, br, rEsc, "ESC", PixelRole.Special, false, _vpH);
                }
                else
                {
                    DrawMinimalPill(sb, _ctxX1Rect, "X1", br != null && br.GetSingleItemMode(pad));
                    DrawMinimalPill(sb, _ctxHalfRect, "1/2", br != null && br.GetHalfStackMode(pad));
                    DrawMinimalPill(sb, _ctxXferRect, "XFER", br != null && br.GetQuickTransferMode(pad));
                    DrawMinimalPill(sb, _ctxKeyRect, "KEY", false);
                    PixelUi.DrawPixelPill(sb, _pixel, br, _ctxEscRect, "ESC", PixelRole.Special, false, _vpH);
                }
            }
            else if (showKeyOnly)
            {
                DrawMinimalPill(sb, _ctxX1Rect, "KEY", false);
                if (topMenu.readyToClose())
                    PixelUi.DrawPixelPill(sb, _pixel, br, _ctxHalfRect, "ESC", PixelRole.Special, false, _vpH);
            }
            else if (showEscOnly)
            {
                PixelUi.DrawPixelPill(sb, _pixel, br, _ctxQuestEscRect, "ESC", PixelRole.Special, false, _vpH);
            }

            if (showJunimoHint || showDlgHint || showCarpHint)
            {
                if (showJunimoHint || showDlgHint)
                {
                    Rectangle rb = showJunimoHint ? _junimoHoveredSlot.bounds : _dlgHoverMenu.responseCC[_dlgHoveredIdx].bounds;
                    Vector2 tl = UiToViewport(new Point(rb.X, rb.Y));
                    Vector2 brPt = UiToViewport(new Point(rb.Right, rb.Bottom));
                    var vr = new Rectangle((int)tl.X, (int)tl.Y, Math.Max(16, (int)(brPt.X - tl.X)), Math.Max(16, (int)(brPt.Y - tl.Y)));
                    PixelUi.DrawPixelTileTarget(sb, _pixel, vr, new Color(248, 206, 86), 0.12f);
                }

                string hTxt = showJunimoHint
                    ? GardenLang.L("TAP AGAIN TO PLACE IN BUNDLE", "CHAM LAN NUA DE BO VAO GOI")
                    : (showDlgHint ? GardenLang.L("TAP AGAIN TO CONFIRM CHOICE", "CHAM LAN NUA DE CHON CAU TRA LOI") : GardenLang.L("TAP AGAIN TO CONFIRM SPOT", "CHAM LAN NUA DE XAC NHAN VI TRI"));
                int px = PixelUi.Step(_vpH);
                int bw = Math.Clamp((int)(_vpW * 0.42f), 260, _vpW - 40);
                int bh = Math.Max(32, (int)(_vpH * 0.058f));
                var hintR = new Rectangle((_vpW - bw) / 2, _vpH - bh - Math.Max(14, _vpH / 34), bw, bh);
                PixelUi.DrawParchmentBox(sb, _pixel, hintR, px, 0.94f);
                br?.DrawCenteredString(sb, _pixel, hTxt, hintR, new Color(74, 37, 17), Math.Max(1, _vpH / 320));
            }

            if (allowCustomKeys)
                DrawCustomKeyButtons(sb);

            if (showInvShop)
                _invShop.Draw(sb, _pixel, _circle, br, topMenu, _fnUiToVp, _fnVpToUi, _vpW, _vpH, _cfg.SafeDialogueAndTooltip);

            if (showLanCoop)
                _lanCoop.Draw(sb, _pixel, br, topMenu, _fnUiToVp, _vpW, _vpH, _safeLeftPx, _safeRightPx, Environment.TickCount64 / 1000.0);

            if (showCcLoupe)
                DrawCharacterColorLoupe(sb, br);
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

            // ---- Dedicated Auto Arcade Pad for PC Minigames (Prairie King, Junimo Kart, Crane Game, Fair Slingshot/Fishing, Pirate Darts) ----
            var arcadeKind = MobileMinigamePad.DetectCurrentArcadeMinigame();
            if (arcadeKind != MobileMinigamePad.ArcadeKind.None)
            {
                ClearCustomButtonTouches();
                ResetGameplayState();
                TouchCollection mgTouches = TouchPanel.GetState();
                int activeMgTouches = CountActiveTouches(mgTouches);
                PollGamepadAutoHide(activeMgTouches);
                if (ModEntry.ExternalInput != null && ModEntry.ExternalInput.IsExternalDeviceActive && activeMgTouches == 0)
                {
                    _minigamePad.Reset();
                    br?.ResetVirtualPad(pad);
                    return;
                }
                // Bug #23: Pass live Safe Area Insets so ESC/PAUSE/joystick never overlap notch or Dynamic Island!
                Vector2 mgStick = _minigamePad.Update(arcadeKind, mgTouches, _fnRawToVp, _vpW, _vpH,
                    ComputeSafeLeftPx(), ComputeSafeTopPx(), ComputeSafeRightPx());
                Point? mgMouseRaw = null;
                if (_minigamePad.MousePos.HasValue)
                    mgMouseRaw = ViewportToRaw(new Vector2(_minigamePad.MousePos.Value.X, _minigamePad.MousePos.Value.Y));
                else if (_minigamePad.MouseLeftDown)
                    mgMouseRaw = new Point(_rawW / 2, _rawH / 2);
                EnsureBridge(pad)?.ApplyInputWithMouse(pad, mgStick, false, false, false, mgMouseRaw, _minigamePad.MouseLeftDown, false, _rawW, _rawH);
                return;
            }
            _minigamePad.Reset();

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
            PollAutoKeyboard(pad, br, nowSec, null);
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
                                int fCheb = Math.Max(Math.Abs(Game1.player.TilePoint.X - tapTile.X), Math.Abs(Game1.player.TilePoint.Y - tapTile.Y));
                                bool inReach = (Game1.currentLocation is DecoratableLocation) ? (fCheb <= 4) : (fCheb <= 2);
                                if (inReach &&
                                    !TryFindNearbyWarp(Game1.currentLocation, tapTile, out _) &&
                                    AutoToolAndCombat.InspectTile(Game1.currentLocation, tapTile, Game1.player, false).Kind == TileActionKind.None &&
                                    IsFurniturePlacementValid(Game1.currentLocation, Game1.player, activeHeldFurn, tapTile))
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

        // =========================================================================
        // DEDICATED EDIT LAYOUT MODE + MAGNETIC SNAP + SHAPE LOCK + PC KEY PICKER
        // =========================================================================
        private CustomKeyButton FindCustomKeyById(int id)
        {
            if (id <= 0) return null;
            for (int i = 0; i < _cfg.CustomKeys.Count; i++)
                if (_cfg.CustomKeys[i].Id == id) return _cfg.CustomKeys[i];
            return null;
        }

        private void RefreshEditUiModRects()
        {
            _editUiModRects.Clear();
            try
            {
                if (Game1.onScreenMenus == null) return;
                for (int i = 0; i < Game1.onScreenMenus.Count; i++)
                {
                    var m = Game1.onScreenMenus[i];
                    if (m == null || m.width < 20 || m.height < 20) continue;
                    // Skip hidden vanilla Toolbar when Vertical Mobile Toolbar is active
                    if (m is Toolbar && _cfg.VerticalToolbar) continue;
                    Vector2 tl = UiToViewport(new Point(m.xPositionOnScreen, m.yPositionOnScreen));
                    Vector2 br = UiToViewport(new Point(m.xPositionOnScreen + m.width, m.yPositionOnScreen + m.height));
                    int w = (int)Math.Round(br.X - tl.X);
                    int h = (int)Math.Round(br.Y - tl.Y);
                    if (w < 24 || h < 24 || w > (int)(_vpW * 0.72f) || h > (int)(_vpH * 0.72f))
                        continue;
                    int x = Math.Clamp((int)Math.Round(tl.X), 0, Math.Max(0, _vpW - w));
                    int y = Math.Clamp((int)Math.Round(tl.Y), 0, Math.Max(0, _vpH - h));
                    _editUiModRects.Add(new Rectangle(x, y, w, h));
                }
            }
            catch { }
        }

        private List<PeerSnapRect> BuildMagneticPeerRects(EditTarget excludeTarget, int excludeCustomId)
        {
            var peers = new List<PeerSnapRect>(24);
            for (int i = 0; i < _cfg.CustomKeys.Count; i++)
            {
                var cb = _cfg.CustomKeys[i];
                if (excludeTarget == EditTarget.CustomKey && cb.Id == excludeCustomId) continue;
                Rectangle r = GetCustomKeyRect(cb);
                if (r.Width > 0 && r.Height > 0)
                    peers.Add(new PeerSnapRect(r, EditTarget.CustomKey, cb.Id, isUiMod: false));
            }
            if (_cfg.Mode != MobileControlMode.TapToMove)
            {
                EditTarget[] std = { EditTarget.Joy, EditTarget.Tool, EditTarget.Act };
                for (int i = 0; i < std.Length; i++)
                {
                    if (std[i] == excludeTarget) continue;
                    Rectangle r = GetEditRect(std[i]);
                    if (r.Width > 0 && r.Height > 0)
                        peers.Add(new PeerSnapRect(r, std[i], -1, isUiMod: false));
                }
            }
            if (_cfg.ShowTopUtility && excludeTarget != EditTarget.TopBar && !_topBarGroupRect.IsEmpty)
                peers.Add(new PeerSnapRect(_topBarGroupRect, EditTarget.TopBar, -1, isUiMod: false));
            if (_cfg.VerticalToolbar && excludeTarget != EditTarget.Toolbar && _verticalToolbar.Bounds.Width > 0)
                peers.Add(new PeerSnapRect(_verticalToolbar.Bounds, EditTarget.Toolbar, -1, isUiMod: false));

            RefreshEditUiModRects();
            for (int i = 0; i < _editUiModRects.Count; i++)
                peers.Add(new PeerSnapRect(_editUiModRects[i], EditTarget.None, -1, isUiMod: true));

            return peers;
        }

        internal int GetMagneticDockGapPx()
        {
            return Math.Clamp((int)Math.Round(Math.Max(1, _vpH) * 0.013f), 8, 14);
        }

        internal Vector2 ApplyMagneticSnapToRect(
            float rawX,
            float rawY,
            float w,
            float h,
            List<PeerSnapRect> peers,
            out bool snappedAny)
        {
            _activeSnapGuides.Clear();
            _activeSnapGaps.Clear();
            _snappedPeerCustomIds.Clear();
            _snappedPeerTarget = EditTarget.None;
            snappedAny = false;

            if (!_cfg.LayoutMagnet)
            {
                _snapLockXValid = false;
                _snapLockYValid = false;
                return new Vector2(rawX, rawY);
            }

            float pullPx = Math.Clamp(_vpH * 0.022f, 13f, 22f);
            float breakPx = pullPx * 1.48f;
            int dockGap = GetMagneticDockGapPx();

            float bestX = rawX;
            float bestDistX = float.MaxValue;
            int bestPrioX = 99;
            int bestKeyX = 0;
            SnapGuide bestGuideX = default;
            bool hasGuideX = false;
            SnapGapBadge bestGapX = default;
            bool hasGapX = false;
            PeerSnapRect bestPeerX = default;
            bool hasPeerX = false;

            void TryCandX(float candX, int prio, int key, SnapGuide guide, bool hasGap, SnapGapBadge gap, bool hasPeer, PeerSnapRect peer)
            {
                float d = Math.Abs(rawX - candX);
                float limit = (_snapLockXValid && _snapLockXKey == key) ? breakPx : pullPx;
                if (prio == 3) limit = Math.Min(limit, 6.5f); // Soft grid only when very close
                if (d > limit) return;
                // Slightly favor continuing an active hysteresis lock unless a much closer higher-priority peer appears
                float score = d + prio * 2.2f;
                if (_snapLockXValid && _snapLockXKey == key) score -= 4.5f;
                float bestScore = bestDistX + bestPrioX * 2.2f;
                if (_snapLockXValid && _snapLockXKey == bestKeyX) bestScore -= 4.5f;
                if (score < bestScore)
                {
                    bestX = candX;
                    bestDistX = d;
                    bestPrioX = prio;
                    bestKeyX = key;
                    bestGuideX = guide;
                    hasGuideX = true;
                    bestGapX = gap;
                    hasGapX = hasGap;
                    bestPeerX = peer;
                    hasPeerX = hasPeer;
                }
            }

            float bestY = rawY;
            float bestDistY = float.MaxValue;
            int bestPrioY = 99;
            int bestKeyY = 0;
            SnapGuide bestGuideY = default;
            bool hasGuideY = false;
            SnapGapBadge bestGapY = default;
            bool hasGapY = false;
            PeerSnapRect bestPeerY = default;
            bool hasPeerY = false;

            void TryCandY(float candY, int prio, int key, SnapGuide guide, bool hasGap, SnapGapBadge gap, bool hasPeer, PeerSnapRect peer)
            {
                float d = Math.Abs(rawY - candY);
                float limit = (_snapLockYValid && _snapLockYKey == key) ? breakPx : pullPx;
                if (prio == 3) limit = Math.Min(limit, 6.5f);
                if (d > limit) return;
                float score = d + prio * 2.2f;
                if (_snapLockYValid && _snapLockYKey == key) score -= 4.5f;
                float bestScore = bestDistY + bestPrioY * 2.2f;
                if (_snapLockYValid && _snapLockYKey == bestKeyY) bestScore -= 4.5f;
                if (score < bestScore)
                {
                    bestY = candY;
                    bestDistY = d;
                    bestPrioY = prio;
                    bestKeyY = key;
                    bestGuideY = guide;
                    hasGuideY = true;
                    bestGapY = gap;
                    hasGapY = hasGap;
                    bestPeerY = peer;
                    hasPeerY = hasPeer;
                }
            }

            // Priority 1: Peer buttons + UI-Mod HUD edges (dock + center + edges)
            if (peers != null)
            {
                for (int i = 0; i < peers.Count; i++)
                {
                    var peer = peers[i];
                    Rectangle pr = peer.Rect;
                    int pTag = (i + 1) * 16;
                    SnapGuideKind alignKind = peer.IsUiMod ? SnapGuideKind.UiModEdge : SnapGuideKind.PeerAlign;
                    SnapGuideKind dockKind = peer.IsUiMod ? SnapGuideKind.UiModEdge : SnapGuideKind.PeerDock;
                    int prio = peer.IsUiMod ? 1 : 0;

                    float spanY0 = Math.Min(rawY, pr.Top);
                    float spanY1 = Math.Max(rawY + h, pr.Bottom);
                    float spanX0 = Math.Min(rawX, pr.Left);
                    float spanX1 = Math.Max(rawX + w, pr.Right);

                    // Horizontal magnetic docking (when vertically near peer)
                    float dyOverlap = Math.Abs((rawY + h * 0.5f) - pr.Center.Y);
                    if (dyOverlap <= Math.Max(h, pr.Height) * 2.4f)
                    {
                        int gapYMid = (int)((Math.Max(rawY, pr.Top) + Math.Min(rawY + h, pr.Bottom)) * 0.5f);
                        if (gapYMid <= 0 || gapYMid >= _vpH) gapYMid = pr.Center.Y;

                        float rightDockX = pr.Right + dockGap;
                        TryCandX(rightDockX, prio, pTag + 1,
                            new SnapGuide(true, rightDockX, spanY0, spanY1, dockKind),
                            true, new SnapGapBadge(new Rectangle(pr.Right, gapYMid - 10, dockGap, 20), true, $"{dockGap}"),
                            true, peer);

                        float leftDockX = pr.Left - dockGap - w;
                        TryCandX(leftDockX, prio, pTag + 2,
                            new SnapGuide(true, pr.Left - dockGap, spanY0, spanY1, dockKind),
                            true, new SnapGapBadge(new Rectangle(pr.Left - dockGap, gapYMid - 10, dockGap, 20), true, $"{dockGap}"),
                            true, peer);
                    }

                    // Horizontal alignment (Center-X, Left, Right)
                    TryCandX(pr.Center.X - w * 0.5f, prio, pTag + 3,
                        new SnapGuide(true, pr.Center.X, spanY0, spanY1, alignKind), false, default, true, peer);
                    TryCandX(pr.Left, prio, pTag + 4,
                        new SnapGuide(true, pr.Left, spanY0, spanY1, alignKind), false, default, true, peer);
                    TryCandX(pr.Right - w, prio, pTag + 5,
                        new SnapGuide(true, pr.Right, spanY0, spanY1, alignKind), false, default, true, peer);

                    // Vertical magnetic docking (when horizontally near peer)
                    float dxOverlap = Math.Abs((rawX + w * 0.5f) - pr.Center.X);
                    if (dxOverlap <= Math.Max(w, pr.Width) * 2.4f)
                    {
                        int gapXMid = (int)((Math.Max(rawX, pr.Left) + Math.Min(rawX + w, pr.Right)) * 0.5f);
                        if (gapXMid <= 0 || gapXMid >= _vpW) gapXMid = pr.Center.X;

                        float belowDockY = pr.Bottom + dockGap;
                        TryCandY(belowDockY, prio, pTag + 6,
                            new SnapGuide(false, belowDockY, spanX0, spanX1, dockKind),
                            true, new SnapGapBadge(new Rectangle(gapXMid - 14, pr.Bottom, 28, dockGap), false, $"{dockGap}"),
                            true, peer);

                        float aboveDockY = pr.Top - dockGap - h;
                        TryCandY(aboveDockY, prio, pTag + 7,
                            new SnapGuide(false, pr.Top - dockGap, spanX0, spanX1, dockKind),
                            true, new SnapGapBadge(new Rectangle(gapXMid - 14, pr.Top - dockGap, 28, dockGap), false, $"{dockGap}"),
                            true, peer);
                    }

                    // Vertical alignment (Center-Y, Top, Bottom)
                    TryCandY(pr.Center.Y - h * 0.5f, prio, pTag + 8,
                        new SnapGuide(false, pr.Center.Y, spanX0, spanX1, alignKind), false, default, true, peer);
                    TryCandY(pr.Top, prio, pTag + 9,
                        new SnapGuide(false, pr.Top, spanX0, spanX1, alignKind), false, default, true, peer);
                    TryCandY(pr.Bottom - h, prio, pTag + 10,
                        new SnapGuide(false, pr.Bottom, spanX0, spanX1, alignKind), false, default, true, peer);
                }
            }

            // Priority 2: Screen Center & Safe-Area Margins
            float safeL = Math.Max(10, _safeLeftPx + 8);
            float safeR = Math.Max(safeL + 40, _vpW - Math.Max(10, _safeRightPx + 8));
            float safeT = Math.Max(8, _safeTopPx + 8);
            float safeB = Math.Max(safeT + 40, _vpH - Math.Max(10, _safeBottomPx + 8));

            TryCandX(_vpW * 0.5f - w * 0.5f, 1, 9001, new SnapGuide(true, _vpW * 0.5f, 0, _vpH, SnapGuideKind.ScreenCenter), false, default, false, default);
            TryCandX(safeL, 2, 9002, new SnapGuide(true, safeL, safeT, safeB, SnapGuideKind.SafeMargin), false, default, false, default);
            TryCandX(safeR - w, 2, 9003, new SnapGuide(true, safeR, safeT, safeB, SnapGuideKind.SafeMargin), false, default, false, default);

            TryCandY(_vpH * 0.5f - h * 0.5f, 1, 9011, new SnapGuide(false, _vpH * 0.5f, 0, _vpW, SnapGuideKind.ScreenCenter), false, default, false, default);
            TryCandY(safeT, 2, 9012, new SnapGuide(false, safeT, safeL, safeR, SnapGuideKind.SafeMargin), false, default, false, default);
            TryCandY(safeB - h, 2, 9013, new SnapGuide(false, safeB, safeL, safeR, SnapGuideKind.SafeMargin), false, default, false, default);

            // Priority 3: Gentle soft-grid fallback in open space (4.5px pull so free dragging stays silky smooth)
            float gridStep = Math.Max(16f, (float)Math.Round(_vpH / 34f));
            if (!hasGuideX)
            {
                float gx = (float)Math.Round(rawX / gridStep) * gridStep;
                if (Math.Abs(rawX - gx) <= 4.5f)
                {
                    TryCandX(gx, 3, 9500 + (int)Math.Round(gx), default, false, default, false, default);
                    hasGuideX = false; // Don't clutter screen with lines for soft grid
                }
            }
            if (!hasGuideY)
            {
                float gy = (float)Math.Round(rawY / gridStep) * gridStep;
                if (Math.Abs(rawY - gy) <= 4.5f)
                {
                    TryCandY(gy, 3, 9600 + (int)Math.Round(gy), default, false, default, false, default);
                    hasGuideY = false;
                }
            }

            // Hysteresis state + crisp native haptic click on new magnetic lock!
            bool lockXChanged = false;
            if (bestKeyX != 0 && bestPrioX <= 2)
            {
                if (!_snapLockXValid || _snapLockXKey != bestKeyX)
                    lockXChanged = true;
                _snapLockXValid = true;
                _snapLockXKey = bestKeyX;
                _snapLockXVal = bestX;
                snappedAny = true;
                if (hasGuideX) _activeSnapGuides.Add(bestGuideX);
                if (hasGapX) _activeSnapGaps.Add(bestGapX);
                if (hasPeerX)
                {
                    if (bestPeerX.CustomId > 0) _snappedPeerCustomIds.Add(bestPeerX.CustomId);
                    else if (bestPeerX.Target != EditTarget.None) _snappedPeerTarget = bestPeerX.Target;
                }
            }
            else
            {
                _snapLockXValid = false;
                _snapLockXKey = 0;
            }

            bool lockYChanged = false;
            if (bestKeyY != 0 && bestPrioY <= 2)
            {
                if (!_snapLockYValid || _snapLockYKey != bestKeyY)
                    lockYChanged = true;
                _snapLockYValid = true;
                _snapLockYKey = bestKeyY;
                _snapLockYVal = bestY;
                snappedAny = true;
                if (hasGuideY) _activeSnapGuides.Add(bestGuideY);
                if (hasGapY) _activeSnapGaps.Add(bestGapY);
                if (hasPeerY)
                {
                    if (bestPeerY.CustomId > 0) _snappedPeerCustomIds.Add(bestPeerY.CustomId);
                    else if (bestPeerY.Target != EditTarget.None) _snappedPeerTarget = bestPeerY.Target;
                }
            }
            else
            {
                _snapLockYValid = false;
                _snapLockYKey = 0;
            }

            if (lockXChanged || lockYChanged)
                ModEntry.TriggerNativeHaptic(0);

            return new Vector2(bestX, bestY);
        }

        private void ApplyMagneticResizeSnap(CustomKeyButton activeKey, ref float visW, ref float visH, out string tag)
        {
            tag = null;
            if (!_cfg.LayoutMagnet || activeKey == null)
                return;

            const float tol = 10f;
            int snapKey = 0;

            if (activeKey.Shape == 1 || activeKey.Shape == 2)
            {
                float side = (visW + visH) * 0.5f;
                float bestSide = side;
                float bestD = tol + 1f;
                for (int i = 0; i < _cfg.CustomKeys.Count; i++)
                {
                    var o = _cfg.CustomKeys[i];
                    if (o.Id == activeKey.Id) continue;
                    Rectangle r = GetCustomKeyRect(o);
                    float refSide = (o.Shape == 1 || o.Shape == 2) ? r.Height : Math.Min(r.Width, r.Height);
                    float d = Math.Abs(side - refSide);
                    if (d <= tol && d < bestD)
                    {
                        bestD = d;
                        bestSide = refSide;
                        snapKey = 1000 + o.Id;
                        tag = "=" + o.Label;
                        _snappedPeerCustomIds.Add(o.Id);
                    }
                }
                visW = bestSide;
                visH = bestSide;
            }
            else
            {
                float bestW = visW, bestDW = tol + 1f;
                float bestH = visH, bestDH = tol + 1f;
                for (int i = 0; i < _cfg.CustomKeys.Count; i++)
                {
                    var o = _cfg.CustomKeys[i];
                    if (o.Id == activeKey.Id) continue;
                    Rectangle r = GetCustomKeyRect(o);
                    float dw = Math.Abs(visW - r.Width);
                    if (dw <= tol && dw < bestDW) { bestDW = dw; bestW = r.Width; snapKey |= (1 << 1) | (o.Id << 4); _snappedPeerCustomIds.Add(o.Id); }
                    float dh = Math.Abs(visH - r.Height);
                    if (dh <= tol && dh < bestDH) { bestDH = dh; bestH = r.Height; snapKey |= (1 << 2) | (o.Id << 10); _snappedPeerCustomIds.Add(o.Id); }
                }
                visW = bestW;
                visH = bestH;
                if (Math.Abs(visW - visH) <= 8f)
                {
                    float sq = (visW + visH) * 0.5f;
                    visW = sq;
                    visH = sq;
                    snapKey = 777;
                    tag = "1:1";
                }
                else if (snapKey != 0)
                {
                    tag = GardenLang.L("MATCH", "KHOP");
                }
            }

            if (snapKey != 0 && snapKey != _snapLastResizeKey)
                ModEntry.TriggerNativeHaptic(0);
            _snapLastResizeKey = snapKey;
        }

        private void SetCustomKeyFromVpRect(CustomKeyButton b, float visX, float visY, float visW, float visH)
        {
            if (b == null || _vpW <= 0 || _vpH <= 0) return;
            float sc = Math.Max(0.65f, _cfg.EffectivePcKeyScale);
            float maxVisW = _vpW * 0.35f;
            float maxVisH = _vpH * 0.45f;

            if (b.Shape == 1 || b.Shape == 2)
            {
                float maxSide = Math.Min(maxVisW, maxVisH);
                float side = Math.Clamp((visW + visH) * 0.5f, 34f, maxSide);
                visW = side;
                visH = side;
                visX = Math.Clamp(visX, 2f, Math.Max(2f, _vpW - side - 2f));
                visY = Math.Clamp(visY, 2f, Math.Max(2f, _vpH - side - 2f));

                float baseSide = Math.Clamp(side / sc, 36f, Math.Min(_vpW * 0.35f, _vpH * 0.45f));
                float cx = visX + side * 0.5f;
                float cy = visY + side * 0.5f;
                b.H = Math.Clamp(baseSide / _vpH, 0.045f, 0.45f);
                b.W = Math.Clamp(baseSide / _vpW, 0.025f, 0.35f);
                b.X = Math.Clamp((cx - baseSide * 0.5f) / _vpW, 0.0f, Math.Max(0.001f, 1.0f - b.W));
                b.Y = Math.Clamp((cy - baseSide * 0.5f) / _vpH, 0.0f, Math.Max(0.001f, 1.0f - b.H));
                return;
            }

            visW = Math.Clamp(visW, 34f, maxVisW);
            visH = Math.Clamp(visH, 34f, maxVisH);
            visX = Math.Clamp(visX, 2f, Math.Max(2f, _vpW - visW - 2f));
            visY = Math.Clamp(visY, 2f, Math.Max(2f, _vpH - visH - 2f));

            float baseW = Math.Clamp(visW / sc, 36f, _vpW * 0.35f);
            float baseH = Math.Clamp(visH / sc, 36f, _vpH * 0.45f);
            float rcx = visX + visW * 0.5f;
            float rcy = visY + visH * 0.5f;
            b.W = Math.Clamp(baseW / _vpW, 0.035f, 0.35f);
            b.H = Math.Clamp(baseH / _vpH, 0.050f, 0.45f);
            b.X = Math.Clamp((rcx - baseW * 0.5f) / _vpW, 0.0f, Math.Max(0.001f, 1.0f - b.W));
            b.Y = Math.Clamp((rcy - baseH * 0.5f) / _vpH, 0.0f, Math.Max(0.001f, 1.0f - b.H));
        }

        internal void CycleCustomKeyShape(int customId)
        {
            var b = FindCustomKeyById(customId);
            if (b == null) return;
            PushEditUndoSnapshot();
            Rectangle cur = GetCustomKeyRect(b);
            int nextShape = (b.Shape + 1) % 3; // 0=Rect -> 1=Square -> 2=Circle -> 0=Rect
            b.Shape = nextShape;
            if (nextShape == 1 || nextShape == 2)
            {
                float side = Math.Clamp((cur.Width + cur.Height) * 0.5f, 36f, Math.Min(_vpW * 0.35f, _vpH * 0.45f));
                SetCustomKeyFromVpRect(b, cur.Center.X - side * 0.5f, cur.Center.Y - side * 0.5f, side, side);
            }
            else
            {
                // Switching back to Rectangle keeps clean slightly-wider pill proportion if it was a tiny square
                float rw = Math.Max(cur.Width, Math.Min(_vpW * 0.35f, cur.Height * 1.18f));
                float rh = cur.Height;
                SetCustomKeyFromVpRect(b, cur.Center.X - rw * 0.5f, cur.Center.Y - rh * 0.5f, rw, rh);
            }
            ComputeLayout(force: true);
            ModEntry.TriggerNativeHaptic(1);
            try { Game1.playSound("smallSelect"); } catch { }
        }

        internal void MatchAllCustomKeySizes(int sourceCustomId)
        {
            var src = FindCustomKeyById(sourceCustomId);
            if (src == null) return;
            PushEditUndoSnapshot();
            Rectangle srcR = GetCustomKeyRect(src);

            if (_cfg.CustomKeys.Count <= 1)
            {
                // Single key -> quick 1:1 balanced sizing
                float side = Math.Clamp((srcR.Width + srcR.Height) * 0.5f, 40f, Math.Min(_vpW * 0.35f, _vpH * 0.45f));
                SetCustomKeyFromVpRect(src, srcR.Center.X - side * 0.5f, srcR.Center.Y - side * 0.5f, side, side);
            }
            else
            {
                for (int i = 0; i < _cfg.CustomKeys.Count; i++)
                {
                    var o = _cfg.CustomKeys[i];
                    if (o.Id == src.Id) continue;
                    Rectangle or = GetCustomKeyRect(o);
                    o.Shape = src.Shape;
                    SetCustomKeyFromVpRect(o, or.Center.X - srcR.Width * 0.5f, or.Center.Y - srcR.Height * 0.5f, srcR.Width, srcR.Height);
                }
            }
            ComputeLayout(force: true);
            ModEntry.TriggerNativeHaptic(2);
            try { Game1.playSound("coin"); } catch { }
        }

        internal void TidyAlignCustomKeys()
        {
            if (_cfg.CustomKeys.Count < 2) return;
            PushEditUndoSnapshot();
            int gap = GetMagneticDockGapPx();
            float safeL = Math.Max(10, _safeLeftPx + 8);
            float safeR = Math.Max(safeL + 80, _vpW - Math.Max(10, _safeRightPx + 8));
            float safeT = Math.Max(8, _safeTopPx + 8);
            float safeB = Math.Max(safeT + 80, _vpH - Math.Max(10, _safeBottomPx + 8));

            var entries = new List<(CustomKeyButton Btn, Rectangle Rect)>(_cfg.CustomKeys.Count);
            float sumW = 0f, sumH = 0f;
            for (int i = 0; i < _cfg.CustomKeys.Count; i++)
            {
                var b = _cfg.CustomKeys[i];
                var r = GetCustomKeyRect(b);
                entries.Add((b, r));
                sumW += r.Width;
                sumH += r.Height;
            }
            float avgW = sumW / entries.Count;
            float avgH = sumH / entries.Count;

            // Detect if user arranged them mostly as a single vertical column vs horizontal rows
            float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
            for (int i = 0; i < entries.Count; i++)
            {
                var c = entries[i].Rect.Center;
                if (c.X < minX) minX = c.X;
                if (c.X > maxX) maxX = c.X;
                if (c.Y < minY) minY = c.Y;
                if (c.Y > maxY) maxY = c.Y;
            }

            if ((maxX - minX) <= avgW * 0.85f && (maxY - minY) > avgH * 0.8f)
            {
                // Vertical column tidy!
                entries.Sort((a, b) => a.Rect.Center.Y.CompareTo(b.Rect.Center.Y));
                float avgCx = 0f;
                for (int i = 0; i < entries.Count; i++) avgCx += entries[i].Rect.Center.X;
                avgCx /= entries.Count;

                float totalH = 0f;
                for (int i = 0; i < entries.Count; i++) totalH += entries[i].Rect.Height + (i > 0 ? gap : 0);
                float startY = Math.Clamp(entries[0].Rect.Top, safeT, Math.Max(safeT, safeB - totalH));
                float curY = startY;
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    float nx = Math.Clamp(avgCx - e.Rect.Width * 0.5f, safeL, Math.Max(safeL, safeR - e.Rect.Width));
                    SetCustomKeyFromVpRect(e.Btn, nx, curY, e.Rect.Width, e.Rect.Height);
                    curY += e.Rect.Height + gap;
                }
            }
            else
            {
                // Cluster into horizontal rows (within 0.72 * avgH) and neatly pack each row with exact magnetic gap!
                entries.Sort((a, b) => a.Rect.Center.Y.CompareTo(b.Rect.Center.Y));
                var rows = new List<List<(CustomKeyButton Btn, Rectangle Rect)>>();
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (rows.Count == 0 || Math.Abs(e.Rect.Center.Y - rows[rows.Count - 1][0].Rect.Center.Y) > avgH * 0.72f)
                        rows.Add(new List<(CustomKeyButton, Rectangle)> { e });
                    else
                        rows[rows.Count - 1].Add(e);
                }

                float prevRowBottom = -1f;
                for (int ri = 0; ri < rows.Count; ri++)
                {
                    var row = rows[ri];
                    row.Sort((a, b) => a.Rect.Center.X.CompareTo(b.Rect.Center.X));
                    float avgCy = 0f;
                    float rowTotalW = 0f;
                    float rowMaxH = 0f;
                    for (int j = 0; j < row.Count; j++)
                    {
                        avgCy += row[j].Rect.Center.Y;
                        rowTotalW += row[j].Rect.Width + (j > 0 ? gap : 0);
                        if (row[j].Rect.Height > rowMaxH) rowMaxH = row[j].Rect.Height;
                    }
                    avgCy /= row.Count;
                    if (prevRowBottom > 0f && (avgCy - rowMaxH * 0.5f) < prevRowBottom + gap)
                        avgCy = prevRowBottom + gap + rowMaxH * 0.5f;
                    avgCy = Math.Clamp(avgCy, safeT + rowMaxH * 0.5f, Math.Max(safeT + rowMaxH * 0.5f, safeB - rowMaxH * 0.5f));

                    float startX = Math.Clamp(row[0].Rect.Left, safeL, Math.Max(safeL, safeR - rowTotalW));
                    float curX = startX;
                    for (int j = 0; j < row.Count; j++)
                    {
                        var e = row[j];
                        float ny = avgCy - e.Rect.Height * 0.5f;
                        SetCustomKeyFromVpRect(e.Btn, curX, ny, e.Rect.Width, e.Rect.Height);
                        curX += e.Rect.Width + gap;
                    }
                    prevRowBottom = avgCy + rowMaxH * 0.5f;
                }
            }

            ComputeLayout(force: true);
            ModEntry.TriggerNativeHaptic(2);
            try { Game1.playSound("coin"); } catch { }
        }

        private void ApplySelectedNudge(int dxPx, int dyPx, bool pushUndo)
        {
            if (_editSelected == EditTarget.None || (dxPx == 0 && dyPx == 0)) return;
            if (pushUndo) PushEditUndoSnapshot();
            float dx = dxPx / Math.Max(1f, _vpW);
            float dy = dyPx / Math.Max(1f, _vpH);

            if (_editSelected == EditTarget.CustomKey)
            {
                var b = FindCustomKeyById(_editSelectedCustomId);
                if (b != null)
                {
                    Rectangle r = GetCustomKeyRect(b);
                    SetCustomKeyFromVpRect(b, r.X + dxPx, r.Y + dyPx, r.Width, r.Height);
                }
            }
            else if (_editSelected == EditTarget.Toolbar)
            {
                if (dxPx != 0) _cfg.ToolbarSide = dxPx > 0 ? 1 : 0;
                if (dyPx != 0) _cfg.ToolbarY = Math.Clamp(_cfg.ToolbarY + dy * 1.4f, 0.0f, 1.0f);
            }
            else if (_editSelected == EditTarget.TopBar)
            {
                _cfg.TopBarX = Math.Clamp(_cfg.TopBarX + dx, 0.01f, 0.85f);
                _cfg.TopBarY = Math.Clamp(_cfg.TopBarY + dy, 0.005f, 0.90f);
            }
            else
            {
                ApplyStandardControlDelta(_editSelected, resize: false, new Vector2(dxPx, dyPx));
            }
            ComputeLayout(force: true);
            ModEntry.TriggerNativeHaptic(0);
        }

        private void ApplySelectedSizeStep(int sign)
        {
            if (_editSelected == EditTarget.None || sign == 0) return;
            PushEditUndoSnapshot();
            float factor = sign > 0 ? 1.07f : (1f / 1.07f);

            if (_editSelected == EditTarget.CustomKey)
            {
                var b = FindCustomKeyById(_editSelectedCustomId);
                if (b != null)
                {
                    Rectangle r = GetCustomKeyRect(b);
                    float nw = r.Width * factor;
                    float nh = r.Height * factor;
                    if (b.Shape == 1 || b.Shape == 2) { float s = (nw + nh) * 0.5f; nw = s; nh = s; }
                    SetCustomKeyFromVpRect(b, r.Center.X - nw * 0.5f, r.Center.Y - nh * 0.5f, nw, nh);
                }
            }
            else if (_editSelected == EditTarget.Toolbar)
            {
                _cfg.ToolbarSize = Math.Clamp(_cfg.ToolbarSize + sign * 0.06f, 0.55f, 1.50f);
            }
            else if (_editSelected == EditTarget.TopBar)
            {
                _cfg.HudScale = Math.Clamp(_cfg.HudScale + sign * 0.06f, 0.65f, 1.50f);
            }
            else
            {
                float stepPx = sign * Math.Max(8f, Math.Min(_vpW, _vpH) * 0.025f);
                ApplyStandardControlDelta(_editSelected, resize: true, new Vector2(stepPx, stepPx));
            }
            ComputeLayout(force: true);
            ModEntry.TriggerNativeHaptic(1);
            try { Game1.playSound("smallSelect"); } catch { }
        }

        private void UpdateEditLayoutTouches(TouchCollection touches)
        {
            if (touches.Count == 0)
            {
                // Bug #39: Do NOT auto-save to disk during Edit Layout (only Save button persists; Cancel restores _editEntrySnapshot!)
                ClearEditDragAndSnapState();
                return;
            }

            // 1. Rapid Multi-Add PC Key Picker Modal
            if (_keyPickerOpen)
            {
                for (int i = 0; i < touches.Count; i++)
                {
                    TouchLocation tl = touches[i];
                    if (tl.State != TouchLocationState.Pressed) continue;
                    Vector2 vp = MapRawToViewport(tl.Position);
                    Point pt = new Point((int)vp.X, (int)vp.Y);

                    if (_pickerCloseRect.Contains(pt) || _pickerDoneRect.Contains(pt) || !_pickerPanelRect.Contains(pt))
                    {
                        _keyPickerOpen = false;
                        _pickerStatusText = null;
                        _editTouchId = tl.Id;
                        _editDragTarget = EditTarget.None;
                        try { Game1.playSound("smallSelect"); } catch { }
                        return;
                    }

                    for (int k = 0; k < PcKeyCatalog.Length; k++)
                    {
                        Rectangle cell = GetKeyPickerCellRect(k);
                        if (cell.Contains(pt))
                        {
                            var kc = PcKeyCatalog[k];
                            if (_cfg.CustomKeys.Count >= 16)
                            {
                                _pickerStatusText = GardenLang.L("Max 16 keys reached!", "Đã đạt tối đa 16 phím!");
                                try { Game1.playSound("cancel"); } catch { }
                                return;
                            }
                            PushEditUndoSnapshot();
                            int anchorId = (_editSelected == EditTarget.CustomKey) ? _editSelectedCustomId : -1;
                            var added = _cfg.AddCustomKey(kc.Label, (int)kc.Key, anchorId, save: false);
                            if (added != null)
                            {
                                _editSelected = EditTarget.CustomKey;
                                _editSelectedCustomId = added.Id;
                                _pickerStatusText = GardenLang.L(
                                    $"Added {added.Label} ({_cfg.CustomKeys.Count}/16) — tap more or Done",
                                    $"Đã thêm {added.Label} ({_cfg.CustomKeys.Count}/16) — chạm thêm hoặc Xong");
                                ComputeLayout(force: true);
                                ModEntry.TriggerNativeHaptic(1);
                                try { Game1.playSound("coin"); } catch { }
                            }
                            return;
                        }
                    }
                }
                return;
            }

            // 2. Two-Finger Pinch-to-Resize on currently selected element (outside toolbar & inspector!)
            if (_editSelected != EditTarget.None && _editSelected != EditTarget.EditMenuBar && touches.Count >= 2)
            {
                TouchLocation t0 = default, t1 = default;
                int activeCount = 0;
                for (int i = 0; i < touches.Count; i++)
                {
                    if (touches[i].State == TouchLocationState.Pressed || touches[i].State == TouchLocationState.Moved)
                    {
                        if (activeCount == 0) t0 = touches[i];
                        else if (activeCount == 1) t1 = touches[i];
                        activeCount++;
                    }
                }
                if (activeCount >= 2)
                {
                    Vector2 p0 = MapRawToViewport(t0.Position);
                    Vector2 p1 = MapRawToViewport(t1.Position);
                    float dist = Vector2.Distance(p0, p1);
                    if (!_editPinchActive && dist >= 36f &&
                        !_editToolbarRect.Contains(new Point((int)p0.X, (int)p0.Y)) &&
                        !_editInspectorRect.Contains(new Point((int)p0.X, (int)p0.Y)))
                    {
                        ClearEditDragAndSnapState();
                        PushEditUndoSnapshot();
                        _editPinchActive = true;
                        _editPinchIdA = t0.Id;
                        _editPinchIdB = t1.Id;
                        _editPinchStartDist = dist;
                        if (_editSelected == EditTarget.CustomKey)
                        {
                            var cb = FindCustomKeyById(_editSelectedCustomId);
                            if (cb != null)
                            {
                                Rectangle cr = GetCustomKeyRect(cb);
                                _editPinchBaseW = cr.Width;
                                _editPinchBaseH = cr.Height;
                                _editPinchCenterVp = new Vector2(cr.Center.X, cr.Center.Y);
                            }
                        }
                        else if (_editSelected == EditTarget.TopBar) _editPinchBaseScale = _cfg.HudScale;
                        else if (_editSelected == EditTarget.Toolbar) _editPinchBaseScale = _cfg.ToolbarSize;
                        else
                        {
                            Rectangle er = GetEditRect(_editSelected);
                            _editPinchBaseW = er.Width;
                            _editPinchBaseH = er.Height;
                            _editPinchCenterVp = new Vector2(er.Center.X, er.Center.Y);
                            _editPinchBaseScale = GetStandardRadiusOrScale(_editSelected);
                        }
                        return;
                    }
                    else if (_editPinchActive && _editPinchStartDist > 10f)
                    {
                        float ratio = Math.Clamp(dist / _editPinchStartDist, 0.40f, 2.60f);
                        _snappedPeerCustomIds.Clear();
                        if (_editSelected == EditTarget.CustomKey)
                        {
                            var cb = FindCustomKeyById(_editSelectedCustomId);
                            if (cb != null)
                            {
                                float nw = _editPinchBaseW * ratio;
                                float nh = _editPinchBaseH * ratio;
                                ApplyMagneticResizeSnap(cb, ref nw, ref nh, out string tag);
                                SetCustomKeyFromVpRect(cb, _editPinchCenterVp.X - nw * 0.5f, _editPinchCenterVp.Y - nh * 0.5f, nw, nh);
                                Rectangle nr = GetCustomKeyRect(cb);
                                _editLiveBadgeAnchor = nr;
                                _editLiveBadgeText = string.IsNullOrEmpty(tag) ? $"{nr.Width}x{nr.Height}" : $"{nr.Width}x{nr.Height} {tag}";
                            }
                        }
                        else if (_editSelected == EditTarget.TopBar)
                        {
                            _cfg.HudScale = Math.Clamp(_editPinchBaseScale * ratio, 0.65f, 1.50f);
                            _editLiveBadgeAnchor = _topBarGroupRect;
                            _editLiveBadgeText = $"{(int)Math.Round(_cfg.HudScale * 100)}%";
                        }
                        else if (_editSelected == EditTarget.Toolbar)
                        {
                            _cfg.ToolbarSize = Math.Clamp(_editPinchBaseScale * ratio, 0.55f, 1.50f);
                            _editLiveBadgeAnchor = _verticalToolbar.Bounds;
                            _editLiveBadgeText = $"{(int)Math.Round(_cfg.ToolbarSize * 100)}%";
                        }
                        else
                        {
                            ApplyStandardPinchResize(_editSelected, ratio);
                            Rectangle nr = GetEditRect(_editSelected);
                            _editLiveBadgeAnchor = nr;
                            _editLiveBadgeText = $"{nr.Width}x{nr.Height}";
                        }
                        ComputeLayout(force: true);
                        return;
                    }
                }
            }
            else if (_editPinchActive)
            {
                ClearEditDragAndSnapState();
                return;
            }

            // 3. Hold-to-Repeat Micro-Nudge Processing
            if (_editNudgeTouchId >= 0)
            {
                bool stillHeld = false;
                for (int i = 0; i < touches.Count; i++)
                {
                    if (touches[i].Id == _editNudgeTouchId && (touches[i].State == TouchLocationState.Pressed || touches[i].State == TouchLocationState.Moved))
                    {
                        stillHeld = true;
                        break;
                    }
                }
                if (stillHeld)
                {
                    _editNudgeHoldFrames++;
                    if (_editNudgeHoldFrames >= 18 && (_editNudgeHoldFrames % 4) == 0)
                        ApplySelectedNudge(_editNudgeDx, _editNudgeDy, pushUndo: false);
                    return;
                }
                else
                {
                    _editNudgeTouchId = -1;
                    _editNudgeDx = 0;
                    _editNudgeDy = 0;
                    _editNudgeHoldFrames = 0;
                }
            }

            // 4. Primary Touch Loop (Toolbar, Contextual Inspector, Drag, Resize)
            for (int i = 0; i < touches.Count; i++)
            {
                TouchLocation tl = touches[i];
                Vector2 vp = MapRawToViewport(tl.Position);
                Point pt = new Point((int)vp.X, (int)vp.Y);

                if (tl.State == TouchLocationState.Pressed && _editTouchId < 0)
                {
                    // --- Primary Movable Toolbar Buttons ---
                    if (_editAddKeyBtnRect.Contains(pt))
                    {
                        _keyPickerOpen = true;
                        _pickerStatusText = null;
                        _editTouchId = tl.Id;
                        _editDragTarget = EditTarget.None;
                        ModEntry.TriggerNativeHaptic(1);
                        try { Game1.playSound("smallSelect"); } catch { }
                        return;
                    }
                    if (_editMagnetBtnRect.Contains(pt))
                    {
                        _cfg.LayoutMagnet = !_cfg.LayoutMagnet;
                        ModEntry.TriggerNativeHaptic(1);
                        try { Game1.playSound("smallSelect"); } catch { }
                        return;
                    }
                    if (_editUndoBtnRect.Contains(pt))
                    {
                        if (_editUndoStack.Count > 0)
                        {
                            var snap = _editUndoStack[_editUndoStack.Count - 1];
                            _editUndoStack.RemoveAt(_editUndoStack.Count - 1);
                            _cfg.RestoreLayoutSnapshot(snap);
                            if (_editSelected == EditTarget.CustomKey && FindCustomKeyById(_editSelectedCustomId) == null)
                            {
                                _editSelected = EditTarget.None;
                                _editSelectedCustomId = -1;
                            }
                            ComputeLayout(force: true);
                            ModEntry.TriggerNativeHaptic(2);
                            try { Game1.playSound("smallSelect"); } catch { }
                        }
                        return;
                    }
                    if (_editResetBtnRect.Contains(pt))
                    {
                        PushEditUndoSnapshot();
                        _cfg.ResetLayoutDefaults();
                        _editBarNormX = 0.50f;
                        _editBarNormY = 0.03f;
                        ComputeLayout(force: true);
                        ModEntry.TriggerNativeHaptic(2);
                        try { Game1.playSound("smallSelect"); } catch { }
                        return;
                    }
                    if (_editCancelBtnRect.Contains(pt))
                    {
                        // Bug #39: Restore exact entry snapshot so Cancel ALWAYS undoes every edit cleanly!
                        if (_editEntrySnapshot != null)
                            _cfg.RestoreLayoutSnapshot(_editEntrySnapshot);
                        else
                            _cfg.Reload(force: true);
                        ComputeLayout(force: true);
                        ExitEditLayoutMode();
                        try { Game1.playSound("cancel"); } catch { }
                        return;
                    }
                    if (_editSaveBtnRect.Contains(pt))
                    {
                        _cfg.Save();
                        ExitEditLayoutMode();
                        ModEntry.TriggerNativeHaptic(2);
                        try { Game1.playSound("coin"); } catch { }
                        return;
                    }
                    if (_editBarMoveBtnRect.Contains(pt) || _editToolbarRect.Contains(pt))
                    {
                        _editTouchId = tl.Id;
                        _editDragTarget = EditTarget.EditMenuBar;
                        _editDragCustomId = -1;
                        _editResizing = false;
                        _editDragLastVp = vp;
                        _editDragPressStartVp = vp;
                        _editBarPressStartVp = vp;
                        _editBarDragged = false;
                        continue;
                    }

                    // --- Contextual Selected-Element Inspector Bar ---
                    if (_editSelected != EditTarget.None && !_editInspectorRect.IsEmpty && _editInspectorRect.Contains(pt))
                    {
                        int step = Math.Max(2, _vpH / 320);
                        if (_inspLeftRect.Contains(pt))
                        {
                            _editNudgeTouchId = tl.Id; _editNudgeDx = -step; _editNudgeDy = 0; _editNudgeHoldFrames = 0;
                            ApplySelectedNudge(-step, 0, pushUndo: true);
                            return;
                        }
                        if (_inspRightRect.Contains(pt))
                        {
                            _editNudgeTouchId = tl.Id; _editNudgeDx = step; _editNudgeDy = 0; _editNudgeHoldFrames = 0;
                            ApplySelectedNudge(step, 0, pushUndo: true);
                            return;
                        }
                        if (_inspUpRect.Contains(pt))
                        {
                            _editNudgeTouchId = tl.Id; _editNudgeDx = 0; _editNudgeDy = -step; _editNudgeHoldFrames = 0;
                            ApplySelectedNudge(0, -step, pushUndo: true);
                            return;
                        }
                        if (_inspDownRect.Contains(pt))
                        {
                            _editNudgeTouchId = tl.Id; _editNudgeDx = 0; _editNudgeDy = step; _editNudgeHoldFrames = 0;
                            ApplySelectedNudge(0, step, pushUndo: true);
                            return;
                        }
                        if (_inspMinusRect.Contains(pt)) { ApplySelectedSizeStep(-1); return; }
                        if (_inspPlusRect.Contains(pt)) { ApplySelectedSizeStep(+1); return; }

                        if (_editSelected == EditTarget.CustomKey && _editSelectedCustomId > 0)
                        {
                            if (!_inspShapeRect.IsEmpty && _inspShapeRect.Contains(pt))
                            {
                                CycleCustomKeyShape(_editSelectedCustomId);
                                return;
                            }
                            if (!_inspMatchRect.IsEmpty && _inspMatchRect.Contains(pt))
                            {
                                MatchAllCustomKeySizes(_editSelectedCustomId);
                                return;
                            }
                            if (!_inspTidyRect.IsEmpty && _inspTidyRect.Contains(pt))
                            {
                                TidyAlignCustomKeys();
                                return;
                            }
                            if (!_inspDelRect.IsEmpty && _inspDelRect.Contains(pt))
                            {
                                PushEditUndoSnapshot();
                                _cfg.RemoveCustomKey(_editSelectedCustomId, save: false);
                                _editSelected = _cfg.CustomKeys.Count > 0 ? EditTarget.CustomKey : EditTarget.None;
                                _editSelectedCustomId = _cfg.CustomKeys.Count > 0 ? _cfg.CustomKeys[_cfg.CustomKeys.Count - 1].Id : -1;
                                ComputeLayout(force: true);
                                ModEntry.TriggerNativeHaptic(2);
                                try { Game1.playSound("trashcan"); } catch { }
                                return;
                            }
                        }
                        else if (_editSelected == EditTarget.Toolbar && !_inspFlipSideRect.IsEmpty && _inspFlipSideRect.Contains(pt))
                        {
                            PushEditUndoSnapshot();
                            _cfg.ToolbarSide = _cfg.ToolbarSide == 1 ? 0 : 1;
                            ComputeLayout(force: true);
                            ModEntry.TriggerNativeHaptic(1);
                            try { Game1.playSound("smallSelect"); } catch { }
                            return;
                        }
                        // Swallow taps on inspector background
                        return;
                    }

                    // --- Hit-Test Controls ---
                    // CRITICAL UX FIX: ONLY the ALREADY SELECTED element checks its corner resize handle!
                    // Unselected PC keys ALWAYS select & drag cleanly — never accidentally resizing small keys!
                    EditTarget hit = EditTarget.None;
                    int hitCustomId = -1;
                    bool resize = false;

                    if (_editSelected == EditTarget.CustomKey && _editSelectedCustomId > 0)
                    {
                        var selBtn = FindCustomKeyById(_editSelectedCustomId);
                        if (selBtn != null && HitSelectedResizeHandle(GetCustomKeyRect(selBtn), vp))
                        {
                            hit = EditTarget.CustomKey;
                            hitCustomId = selBtn.Id;
                            resize = true;
                        }
                    }
                    else if (_editSelected == EditTarget.Toolbar && _cfg.VerticalToolbar && _verticalToolbar.Bounds.Width > 0)
                    {
                        if (HitToolbarResizeHandle(_verticalToolbar.Bounds, _cfg.ToolbarSide, vp))
                        {
                            hit = EditTarget.Toolbar;
                            resize = true;
                        }
                    }
                    else if (_editSelected == EditTarget.TopBar && _cfg.ShowTopUtility)
                    {
                        if (HitSelectedResizeHandle(_topBarGroupRect, vp))
                        {
                            hit = EditTarget.TopBar;
                            resize = true;
                        }
                    }
                    else if ((_editSelected == EditTarget.Joy || _editSelected == EditTarget.Tool || _editSelected == EditTarget.Act) &&
                             _cfg.Mode != MobileControlMode.TapToMove)
                    {
                        if (HitSelectedResizeHandle(GetEditRect(_editSelected), vp))
                        {
                            hit = _editSelected;
                            resize = true;
                        }
                    }

                    // 1. Hit-test Custom PC Key bodies (expanded +10px touch halo, picking closest center!)
                    if (hit == EditTarget.None)
                    {
                        float bestDistSq = float.MaxValue;
                        for (int k = _cfg.CustomKeys.Count - 1; k >= 0; k--)
                        {
                            var cb = _cfg.CustomKeys[k];
                            Rectangle cr = GetCustomKeyRect(cb);
                            Rectangle expanded = new Rectangle(cr.X - 10, cr.Y - 10, cr.Width + 20, cr.Height + 20);
                            if (expanded.Contains(pt))
                            {
                                float dxC = vp.X - cr.Center.X;
                                float dyC = vp.Y - cr.Center.Y;
                                float dSq = dxC * dxC + dyC * dyC;
                                // Prioritize direct inside hit over halo
                                if (cr.Contains(pt)) dSq *= 0.25f;
                                if (dSq < bestDistSq)
                                {
                                    bestDistSq = dSq;
                                    hit = EditTarget.CustomKey;
                                    hitCustomId = cb.Id;
                                }
                            }
                        }
                    }

                    // 2. Hit-test Vertical Toolbar body
                    if (hit == EditTarget.None && _cfg.VerticalToolbar && _verticalToolbar.Bounds.Width > 0 && _verticalToolbar.Bounds.Contains(pt))
                        hit = EditTarget.Toolbar;

                    // 3. Hit-test standard Mobile controls
                    if (hit == EditTarget.None && _cfg.Mode != MobileControlMode.TapToMove)
                    {
                        Rectangle rTool = GetEditRect(EditTarget.Tool);
                        Rectangle rAct = GetEditRect(EditTarget.Act);
                        Rectangle rJoy = GetEditRect(EditTarget.Joy);
                        if (rTool.Contains(pt)) hit = EditTarget.Tool;
                        else if (rAct.Contains(pt)) hit = EditTarget.Act;
                        else if (rJoy.Contains(pt)) hit = EditTarget.Joy;
                    }

                    // 4. Hit-test Top Utility Bar
                    if (hit == EditTarget.None && _cfg.ShowTopUtility && _topBarGroupRect.Contains(pt))
                        hit = EditTarget.TopBar;

                    if (hit != EditTarget.None)
                    {
                        bool selectionChanged = (hit != _editSelected || hitCustomId != _editSelectedCustomId);
                        _editTouchId = tl.Id;
                        _editDragTarget = hit;
                        _editDragCustomId = hitCustomId;
                        _editSelected = hit;
                        _editSelectedCustomId = hitCustomId;
                        _editResizing = resize;
                        _editDragLastVp = vp;
                        _editDragPressStartVp = vp;
                        _editDragStarted = resize; // Resize starts right away; move uses 5px tap-select deadzone!
                        _editDragSnapshotPushed = false;
                        _snapLockXValid = false;
                        _snapLockYValid = false;
                        _snapLastResizeKey = 0;

                        // Seed raw unsnapped drag/resize state from exact visual rect
                        Rectangle startR = (hit == EditTarget.CustomKey)
                            ? GetCustomKeyRect(FindCustomKeyById(hitCustomId))
                            : GetEditRect(hit);
                        _editRawPosVp = new Vector2(startR.X, startR.Y);
                        _editRawSizeVp = new Vector2(startR.Width, startR.Height);
                        _editResizeAnchorVp = new Vector2(startR.X, startR.Y);

                        if (selectionChanged)
                        {
                            ComputeLayout(force: true);
                            ModEntry.TriggerNativeHaptic(0);
                        }
                    }
                    else
                    {
                        // Tapping empty space clears selection cleanly
                        _editSelected = EditTarget.None;
                        _editSelectedCustomId = -1;
                        ComputeLayout(force: true);
                    }
                }
                else if (tl.State == TouchLocationState.Moved && tl.Id == _editTouchId && _editDragTarget != EditTarget.None)
                {
                    if (!_editDragStarted && Vector2.Distance(vp, _editDragPressStartVp) < 5f)
                        continue;

                    if (!_editDragStarted)
                    {
                        _editDragStarted = true;
                        _editDragLastVp = _editDragPressStartVp;
                    }

                    Vector2 d = vp - _editDragLastVp;
                    _editDragLastVp = vp;

                    if (_editDragTarget == EditTarget.EditMenuBar && Vector2.Distance(vp, _editBarPressStartVp) >= 12f)
                        _editBarDragged = true;

                    if (!_editDragSnapshotPushed && _editDragTarget != EditTarget.EditMenuBar)
                    {
                        PushEditUndoSnapshot();
                        _editDragSnapshotPushed = true;
                    }

                    ApplyEditDelta(_editDragTarget, _editDragCustomId, _editResizing, d, vp);
                    ComputeLayout(force: true);
                }
                else if ((tl.State == TouchLocationState.Released || tl.State == TouchLocationState.Invalid) && tl.Id == _editTouchId)
                {
                    if (_editDragTarget == EditTarget.EditMenuBar)
                    {
                        if (!_editBarDragged)
                        {
                            _editBarNormY = (_editBarNormY < 0.45f) ? 0.86f : 0.03f;
                            ComputeLayout(force: true);
                            ModEntry.TriggerNativeHaptic(1);
                            try { Game1.playSound("smallSelect"); } catch { }
                        }
                    }
                    ClearEditDragAndSnapState();
                }
            }
        }

        private Rectangle GetEditRect(EditTarget t)
        {
            switch (t)
            {
                case EditTarget.Joy:
                    if (IsInvisibleBarMode) return _invJoyRect;
                    int jd = (int)(_visJoyRadius * 2f);
                    return new Rectangle((int)(_visJoyCenter.X - _visJoyRadius), (int)(_visJoyCenter.Y - _visJoyRadius), jd, jd);
                case EditTarget.Tool:
                    return IsInvisibleBarMode ? _invToolRect : _visToolRect;
                case EditTarget.Act:
                    return IsInvisibleBarMode ? _invActRect : _visActRect;
                case EditTarget.TopBar:
                    return _topBarGroupRect;
                case EditTarget.Toolbar:
                    return _verticalToolbar.Bounds;
                case EditTarget.EditMenuBar:
                    return _editToolbarRect;
                default:
                    return Rectangle.Empty;
            }
        }

        internal Rectangle GetCustomKeyRect(CustomKeyButton b)
        {
            if (b == null) return Rectangle.Empty;
            float sc = _cfg.EffectivePcKeyScale;
            if (b.Shape == 1 || b.Shape == 2)
            {
                // Locked 1:1 pixel Square / Circle regardless of iPhone/iPad aspect ratio!
                float baseSide = Math.Max(36f, b.H * _vpH);
                int side = Math.Max(32, (int)Math.Round(baseSide * sc));
                int scx = (int)Math.Round(b.X * _vpW + baseSide * 0.5f);
                int scy = (int)Math.Round(b.Y * _vpH + baseSide * 0.5f);
                int sx = Math.Clamp(scx - side / 2, 2, Math.Max(2, _vpW - side - 2));
                int sy = Math.Clamp(scy - side / 2, 2, Math.Max(2, _vpH - side - 2));
                return new Rectangle(sx, sy, side, side);
            }
            int baseW = Math.Max(36, (int)Math.Round(b.W * _vpW));
            int baseH = Math.Max(36, (int)Math.Round(b.H * _vpH));
            int w = Math.Max(30, (int)Math.Round(baseW * sc));
            int h = Math.Max(30, (int)Math.Round(baseH * sc));
            int cx = (int)Math.Round(b.X * _vpW + baseW * 0.5f);
            int cy = (int)Math.Round(b.Y * _vpH + baseH * 0.5f);
            int x = Math.Clamp(cx - w / 2, 2, Math.Max(2, _vpW - w - 2));
            int y = Math.Clamp(cy - h / 2, 2, Math.Max(2, _vpH - h - 2));
            return new Rectangle(x, y, w, h);
        }

        private bool HitSelectedResizeHandle(Rectangle r, Vector2 vp)
        {
            if (r.IsEmpty) return false;
            // Bug #51: Clamp handle center identically to DrawOuterResizeHandle so buttons near right/bottom screen edges match 1:1!
            int g = Math.Clamp(Math.Max(24, _vpH / 30), 22, 34);
            int hxLeft = Math.Clamp(r.Right + 4 - g / 2, 2, Math.Max(2, _vpW - g - 2));
            int hyTop = Math.Clamp(r.Bottom + 4 - g / 2, 2, Math.Max(2, _vpH - g - 2));
            float hx = hxLeft + g * 0.5f;
            float hy = hyTop + g * 0.5f;
            float rad = Math.Clamp(Math.Min(r.Width, r.Height) * 0.36f, 18f, 30f);
            float dx = vp.X - hx;
            float dy = vp.Y - hy;
            return (dx * dx + dy * dy) <= (rad * rad);
        }

        private bool HitToolbarResizeHandle(Rectangle r, int side, Vector2 vp)
        {
            if (r.IsEmpty) return false;
            float grip = Math.Max(34f, Math.Min(_vpW, _vpH) * 0.048f);
            float hx = side == 1 ? r.Left : r.Right;
            float hy = r.Bottom;
            return Math.Abs(vp.X - hx) <= grip && Math.Abs(vp.Y - hy) <= grip;
        }

        private float GetStandardRadiusOrScale(EditTarget target)
        {
            if (IsInvisibleBarMode) return 1f;
            bool swap = _cfg.SwapRightButtons;
            EditTarget logical = target;
            if (swap && target == EditTarget.Tool) logical = EditTarget.Act;
            else if (swap && target == EditTarget.Act) logical = EditTarget.Tool;
            if (logical == EditTarget.Joy) return _cfg.VisJoyR;
            if (logical == EditTarget.Tool) return _cfg.VisToolR;
            return _cfg.VisActR;
        }

        private void ApplyStandardPinchResize(EditTarget target, float ratio)
        {
            bool mirrorX = _cfg.LeftHandedMobile;
            bool swap = _cfg.SwapRightButtons;
            EditTarget logical = target;
            if (swap && target == EditTarget.Tool) logical = EditTarget.Act;
            else if (swap && target == EditTarget.Act) logical = EditTarget.Tool;

            if (IsInvisibleBarMode)
            {
                float nw = Math.Clamp(_editPinchBaseW * ratio / Math.Max(1f, _vpW), 0.06f, logical == EditTarget.Joy ? 0.75f : 0.45f);
                float nh = Math.Clamp(_editPinchBaseH * ratio / Math.Max(1f, _vpH), 0.14f, 0.95f);
                float cxN = _editPinchCenterVp.X / Math.Max(1f, _vpW);
                float cyN = _editPinchCenterVp.Y / Math.Max(1f, _vpH);
                float nx = mirrorX ? Math.Clamp(1f - cxN - nw * 0.5f, 0.01f, 0.99f - nw) : Math.Clamp(cxN - nw * 0.5f, 0.01f, 0.99f - nw);
                float ny = Math.Clamp(cyN - nh * 0.5f, 0.01f, 0.99f - nh);
                if (logical == EditTarget.Joy) { _cfg.InvJoyW = nw; _cfg.InvJoyH = nh; _cfg.InvJoyX = nx; _cfg.InvJoyY = ny; }
                else if (logical == EditTarget.Tool) { _cfg.InvToolW = nw; _cfg.InvToolH = nh; _cfg.InvToolX = nx; _cfg.InvToolY = ny; }
                else if (logical == EditTarget.Act) { _cfg.InvActW = nw; _cfg.InvActH = nh; _cfg.InvActX = nx; _cfg.InvActY = ny; }
            }
            else
            {
                if (logical == EditTarget.Joy) _cfg.VisJoyR = Math.Clamp(_editPinchBaseScale * ratio, 0.07f, 0.22f);
                else if (logical == EditTarget.Tool) _cfg.VisToolR = Math.Clamp(_editPinchBaseScale * ratio, 0.045f, 0.16f);
                else if (logical == EditTarget.Act) _cfg.VisActR = Math.Clamp(_editPinchBaseScale * ratio, 0.045f, 0.16f);
            }
        }

        private void ApplyStandardControlDelta(EditTarget target, bool resize, Vector2 deltaPx)
        {
            float dx = deltaPx.X / Math.Max(1f, _vpW);
            float dy = deltaPx.Y / Math.Max(1f, _vpH);
            float unit = Math.Max(1f, Math.Min(_vpW, _vpH));
            bool mirrorX = _cfg.LeftHandedMobile;
            float moveDx = mirrorX ? -dx : dx;
            bool swap = _cfg.SwapRightButtons;
            EditTarget logical = target;
            if (swap && target == EditTarget.Tool) logical = EditTarget.Act;
            else if (swap && target == EditTarget.Act) logical = EditTarget.Tool;

            if (IsInvisibleBarMode)
            {
                if (logical == EditTarget.Joy)
                {
                    if (resize)
                    {
                        float oldW = _cfg.InvJoyW;
                        float maxW = mirrorX ? Math.Min(0.75f, _cfg.InvJoyX + _cfg.InvJoyW) : Math.Min(0.75f, 0.99f - _cfg.InvJoyX);
                        _cfg.InvJoyW = Math.Clamp(oldW + dx, 0.14f, maxW);
                        if (mirrorX) _cfg.InvJoyX = Math.Clamp(_cfg.InvJoyX - (_cfg.InvJoyW - oldW), 0.0f, 0.99f - _cfg.InvJoyW);
                        _cfg.InvJoyH = Math.Clamp(_cfg.InvJoyH + dy, 0.20f, Math.Min(0.95f, 0.99f - _cfg.InvJoyY));
                    }
                    else
                    {
                        _cfg.InvJoyX = Math.Clamp(_cfg.InvJoyX + moveDx, 0.0f, 0.99f - _cfg.InvJoyW);
                        _cfg.InvJoyY = Math.Clamp(_cfg.InvJoyY + dy, 0.0f, 0.99f - _cfg.InvJoyH);
                    }
                }
                else if (logical == EditTarget.Tool)
                {
                    if (resize)
                    {
                        float oldW = _cfg.InvToolW;
                        float maxW = mirrorX ? Math.Min(0.45f, _cfg.InvToolX + _cfg.InvToolW) : Math.Min(0.45f, 0.99f - _cfg.InvToolX);
                        _cfg.InvToolW = Math.Clamp(oldW + dx, 0.06f, maxW);
                        if (mirrorX) _cfg.InvToolX = Math.Clamp(_cfg.InvToolX - (_cfg.InvToolW - oldW), 0.01f, 0.99f - _cfg.InvToolW);
                        _cfg.InvToolH = Math.Clamp(_cfg.InvToolH + dy, 0.14f, Math.Min(0.95f, 0.99f - _cfg.InvToolY));
                    }
                    else
                    {
                        _cfg.InvToolX = Math.Clamp(_cfg.InvToolX + moveDx, 0.01f, 0.99f - _cfg.InvToolW);
                        _cfg.InvToolY = Math.Clamp(_cfg.InvToolY + dy, 0.01f, 0.99f - _cfg.InvToolH);
                    }
                }
                else if (logical == EditTarget.Act)
                {
                    if (resize)
                    {
                        float oldW = _cfg.InvActW;
                        float maxW = mirrorX ? Math.Min(0.45f, _cfg.InvActX + _cfg.InvActW) : Math.Min(0.45f, 0.99f - _cfg.InvActX);
                        _cfg.InvActW = Math.Clamp(oldW + dx, 0.06f, maxW);
                        if (mirrorX) _cfg.InvActX = Math.Clamp(_cfg.InvActX - (_cfg.InvActW - oldW), 0.01f, 0.99f - _cfg.InvActW);
                        _cfg.InvActH = Math.Clamp(_cfg.InvActH + dy, 0.14f, Math.Min(0.95f, 0.99f - _cfg.InvActY));
                    }
                    else
                    {
                        _cfg.InvActX = Math.Clamp(_cfg.InvActX + moveDx, 0.01f, 0.99f - _cfg.InvActW);
                        _cfg.InvActY = Math.Clamp(_cfg.InvActY + dy, 0.01f, 0.99f - _cfg.InvActH);
                    }
                }
            }
            else
            {
                float dr = (deltaPx.X + deltaPx.Y) * 0.35f / unit;
                if (logical == EditTarget.Joy)
                {
                    if (resize) _cfg.VisJoyR = Math.Clamp(_cfg.VisJoyR + dr, 0.07f, 0.22f);
                    else { _cfg.VisJoyX = Math.Clamp(_cfg.VisJoyX + moveDx, 0.06f, 0.94f); _cfg.VisJoyY = Math.Clamp(_cfg.VisJoyY + dy, 0.10f, 0.92f); }
                }
                else if (logical == EditTarget.Tool)
                {
                    if (resize) _cfg.VisToolR = Math.Clamp(_cfg.VisToolR + dr, 0.045f, 0.16f);
                    else { _cfg.VisToolX = Math.Clamp(_cfg.VisToolX + moveDx, 0.06f, 0.94f); _cfg.VisToolY = Math.Clamp(_cfg.VisToolY + dy, 0.10f, 0.92f); }
                }
                else if (logical == EditTarget.Act)
                {
                    if (resize) _cfg.VisActR = Math.Clamp(_cfg.VisActR + dr, 0.045f, 0.16f);
                    else { _cfg.VisActX = Math.Clamp(_cfg.VisActX + moveDx, 0.06f, 0.94f); _cfg.VisActY = Math.Clamp(_cfg.VisActY + dy, 0.10f, 0.92f); }
                }
            }
        }

        private void ApplyEditDelta(EditTarget target, int customId, bool resize, Vector2 deltaPx, Vector2 curVp)
        {
            float dx = deltaPx.X / Math.Max(1f, _vpW);
            float dy = deltaPx.Y / Math.Max(1f, _vpH);
            float unit = Math.Max(1f, Math.Min(_vpW, _vpH));

            if (target == EditTarget.EditMenuBar)
            {
                _editBarNormX = Math.Clamp(_editBarNormX + dx, 0.05f, 0.95f);
                _editBarNormY = Math.Clamp(_editBarNormY + dy, 0.01f, 0.92f);
                return;
            }

            if (target == EditTarget.Toolbar)
            {
                if (resize)
                {
                    float signedDx = (_cfg.ToolbarSide == 1 ? -deltaPx.X : deltaPx.X);
                    float dScale = (signedDx + deltaPx.Y * 0.35f) / Math.Max(120f, unit * 0.28f);
                    _cfg.ToolbarSize = Math.Clamp(_cfg.ToolbarSize + dScale, 0.55f, 1.50f);
                    _editLiveBadgeAnchor = _verticalToolbar.Bounds;
                    _editLiveBadgeText = $"{(int)Math.Round(_cfg.ToolbarSize * 100)}%";
                }
                else
                {
                    int oldSide = _cfg.ToolbarSide;
                    if (curVp.X > _vpW * 0.62f) _cfg.ToolbarSide = 1;
                    else if (curVp.X < _vpW * 0.38f) _cfg.ToolbarSide = 0;
                    if (_cfg.ToolbarSide != oldSide) ModEntry.TriggerNativeHaptic(1);
                    _cfg.ToolbarY = Math.Clamp(_cfg.ToolbarY + dy * 1.35f, 0.0f, 1.0f);
                    _editLiveBadgeAnchor = _verticalToolbar.Bounds;
                    _editLiveBadgeText = _cfg.ToolbarSide == 1 ? GardenLang.L("RIGHT", "PHẢI") : GardenLang.L("LEFT", "TRÁI");
                }
                return;
            }

            if (target == EditTarget.CustomKey)
            {
                var b = FindCustomKeyById(customId);
                if (b == null) return;
                _activeSnapGuides.Clear();
                _activeSnapGaps.Clear();
                _snappedPeerCustomIds.Clear();

                if (resize)
                {
                    if (b.Shape == 1 || b.Shape == 2)
                    {
                        // Strictly locked 1:1 aspect ratio for Square & Circle!
                        float dSide = (deltaPx.X + deltaPx.Y) * 0.5f;
                        _editRawSizeVp = new Vector2(
                            Math.Clamp(_editRawSizeVp.X + dSide, 34f, Math.Min(_vpW * 0.35f, _vpH * 0.45f)),
                            Math.Clamp(_editRawSizeVp.Y + dSide, 34f, Math.Min(_vpW * 0.35f, _vpH * 0.45f)));
                    }
                    else
                    {
                        _editRawSizeVp = new Vector2(
                            Math.Clamp(_editRawSizeVp.X + deltaPx.X, 34f, _vpW * 0.35f),
                            Math.Clamp(_editRawSizeVp.Y + deltaPx.Y, 34f, _vpH * 0.45f));
                    }

                    float rw = _editRawSizeVp.X;
                    float rh = _editRawSizeVp.Y;
                    ApplyMagneticResizeSnap(b, ref rw, ref rh, out string rTag);
                    SetCustomKeyFromVpRect(b, _editResizeAnchorVp.X, _editResizeAnchorVp.Y, rw, rh);
                    Rectangle nr = GetCustomKeyRect(b);
                    _editLiveBadgeAnchor = nr;
                    _editLiveBadgeText = string.IsNullOrEmpty(rTag) ? $"{nr.Width}x{nr.Height}" : $"{nr.Width}x{nr.Height} [{rTag}]";
                }
                else
                {
                    Rectangle curR = GetCustomKeyRect(b);
                    _editRawPosVp = new Vector2(
                        Math.Clamp(_editRawPosVp.X + deltaPx.X, 2f, Math.Max(2f, _vpW - curR.Width - 2f)),
                        Math.Clamp(_editRawPosVp.Y + deltaPx.Y, 2f, Math.Max(2f, _vpH - curR.Height - 2f)));

                    var peers = BuildMagneticPeerRects(EditTarget.CustomKey, b.Id);
                    Vector2 snapped = ApplyMagneticSnapToRect(_editRawPosVp.X, _editRawPosVp.Y, curR.Width, curR.Height, peers, out bool snappedAny);
                    SetCustomKeyFromVpRect(b, snapped.X, snapped.Y, curR.Width, curR.Height);
                    Rectangle nr = GetCustomKeyRect(b);
                    _editLiveBadgeAnchor = nr;
                    _editLiveBadgeText = snappedAny ? $"MAG {nr.X},{nr.Y}" : $"{nr.X},{nr.Y}";
                }
                return;
            }

            if (target == EditTarget.TopBar)
            {
                if (resize)
                {
                    float dScale = (deltaPx.X * 0.35f + deltaPx.Y * 0.95f) / Math.Max(80f, unit * 0.22f);
                    _cfg.HudScale = Math.Clamp(_cfg.HudScale + dScale, 0.65f, 1.50f);
                    _editLiveBadgeAnchor = _topBarGroupRect;
                    _editLiveBadgeText = $"{(int)Math.Round(_cfg.HudScale * 100)}%";
                }
                else
                {
                    _editRawPosVp = new Vector2(
                        Math.Clamp(_editRawPosVp.X + deltaPx.X, 4f, Math.Max(4f, _vpW - _topBarGroupRect.Width - 4f)),
                        Math.Clamp(_editRawPosVp.Y + deltaPx.Y, 4f, Math.Max(4f, _vpH - _topBarGroupRect.Height - 4f)));
                    var peers = BuildMagneticPeerRects(EditTarget.TopBar, -1);
                    Vector2 snapped = ApplyMagneticSnapToRect(_editRawPosVp.X, _editRawPosVp.Y, _topBarGroupRect.Width, _topBarGroupRect.Height, peers, out _);
                    _cfg.TopBarX = Math.Clamp(snapped.X / Math.Max(1f, _vpW), 0.01f, 0.85f);
                    _cfg.TopBarY = Math.Clamp(snapped.Y / Math.Max(1f, _vpH), 0.005f, 0.90f);
                    _editLiveBadgeAnchor = new Rectangle((int)snapped.X, (int)snapped.Y, _topBarGroupRect.Width, _topBarGroupRect.Height);
                    _editLiveBadgeText = $"{(int)snapped.X},{(int)snapped.Y}";
                }
                return;
            }

            // Standard controls (Joy, Tool, Act) — also enjoy magnetic snapping when moving!
            if (resize)
            {
                ApplyStandardControlDelta(target, resize: true, deltaPx);
                Rectangle nr = GetEditRect(target);
                _editLiveBadgeAnchor = nr;
                _editLiveBadgeText = $"{nr.Width}x{nr.Height}";
                return;
            }

            Rectangle curStd = GetEditRect(target);
            _editRawPosVp = new Vector2(
                Math.Clamp(_editRawPosVp.X + deltaPx.X, 2f, Math.Max(2f, _vpW - curStd.Width - 2f)),
                Math.Clamp(_editRawPosVp.Y + deltaPx.Y, 2f, Math.Max(2f, _vpH - curStd.Height - 2f)));
            var stdPeers = BuildMagneticPeerRects(target, -1);
            Vector2 stdSnapped = ApplyMagneticSnapToRect(_editRawPosVp.X, _editRawPosVp.Y, curStd.Width, curStd.Height, stdPeers, out _);

            bool mirrorX = _cfg.LeftHandedMobile;
            bool swap = _cfg.SwapRightButtons;
            EditTarget logical = target;
            if (swap && target == EditTarget.Tool) logical = EditTarget.Act;
            else if (swap && target == EditTarget.Act) logical = EditTarget.Tool;

            if (IsInvisibleBarMode)
            {
                float nx = stdSnapped.X / Math.Max(1f, _vpW);
                float ny = stdSnapped.Y / Math.Max(1f, _vpH);
                if (logical == EditTarget.Joy)
                {
                    _cfg.InvJoyX = Math.Clamp(mirrorX ? (1f - nx - _cfg.InvJoyW) : nx, 0.0f, 0.99f - _cfg.InvJoyW);
                    _cfg.InvJoyY = Math.Clamp(ny, 0.0f, 0.99f - _cfg.InvJoyH);
                }
                else if (logical == EditTarget.Tool)
                {
                    _cfg.InvToolX = Math.Clamp(mirrorX ? (1f - nx - _cfg.InvToolW) : nx, 0.01f, 0.99f - _cfg.InvToolW);
                    _cfg.InvToolY = Math.Clamp(ny, 0.01f, 0.99f - _cfg.InvToolH);
                }
                else if (logical == EditTarget.Act)
                {
                    _cfg.InvActX = Math.Clamp(mirrorX ? (1f - nx - _cfg.InvActW) : nx, 0.01f, 0.99f - _cfg.InvActW);
                    _cfg.InvActY = Math.Clamp(ny, 0.01f, 0.99f - _cfg.InvActH);
                }
            }
            else
            {
                float cxN = (stdSnapped.X + curStd.Width * 0.5f) / Math.Max(1f, _vpW);
                float cyN = (stdSnapped.Y + curStd.Height * 0.5f) / Math.Max(1f, _vpH);
                float storeX = Math.Clamp(mirrorX ? (1f - cxN) : cxN, 0.06f, 0.94f);
                float storeY = Math.Clamp(cyN, 0.10f, 0.92f);
                if (logical == EditTarget.Joy) { _cfg.VisJoyX = storeX; _cfg.VisJoyY = storeY; }
                else if (logical == EditTarget.Tool) { _cfg.VisToolX = storeX; _cfg.VisToolY = storeY; }
                else if (logical == EditTarget.Act) { _cfg.VisActX = storeX; _cfg.VisActY = storeY; }
            }
            _editLiveBadgeAnchor = new Rectangle((int)stdSnapped.X, (int)stdSnapped.Y, curStd.Width, curStd.Height);
            _editLiveBadgeText = $"{(int)stdSnapped.X},{(int)stdSnapped.Y}";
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

        private bool TryHandleHudTap(Vector2 vp, out bool openedMenu, out int tappedToolbarSlot)
        {
            openedMenu = false;
            tappedToolbarSlot = -1;
            if (Game1.onScreenMenus == null || Game1.player == null)
                return false;

            Point uiPt = ViewportToUi(vp);

            foreach (IClickableMenu menu in Game1.onScreenMenus)
            {
                if (menu is Toolbar tb && tb.buttons != null)
                {
                    for (int i = 0; i < tb.buttons.Count && i < 12; i++)
                    {
                        ClickableComponent btn = tb.buttons[i];
                        if (btn != null && btn.bounds.Contains(uiPt))
                        {
                            tappedToolbarSlot = i;
                            return true;
                        }
                    }
                }
                else if (menu is DayTimeMoneyBox dt)
                {
                    if (dt.questButton != null && dt.questButton.bounds.Contains(uiPt))
                    {
                        try { dt.receiveLeftClick(uiPt.X, uiPt.Y, true); } catch { }
                        openedMenu = (Game1.activeClickableMenu != null);
                        return true;
                    }
                }
            }

            return false;
        }

        private bool TryGetToolbarViewportBounds(out Rectangle tbVpRect)
        {
            tbVpRect = Rectangle.Empty;
            if (Game1.onScreenMenus == null) return false;
            foreach (IClickableMenu menu in Game1.onScreenMenus)
            {
                if (menu is Toolbar tb && tb.buttons != null && tb.buttons.Count >= 12)
                {
                    Rectangle first = tb.buttons[0].bounds;
                    Rectangle last = tb.buttons[11].bounds;
                    if (first.Width <= 0 || last.Width <= 0) return false;
                    Vector2 tl = UiToViewport(new Point(first.X, first.Y));
                    Vector2 br = UiToViewport(new Point(last.Right, last.Bottom));
                    tbVpRect = new Rectangle((int)tl.X, (int)tl.Y, Math.Max(1, (int)(br.X - tl.X)), Math.Max(1, (int)(br.Y - tl.Y)));
                    return true;
                }
            }
            return false;
        }

        private void HandleWorldTap(Vector2 vp)
        {
            Farmer who = Game1.player;
            GameLocation loc = Game1.currentLocation;
            if (who == null || loc == null)
                return;

            // Instant Hook / Reel when fishing in Tap-to-Move or Hybrid mode (tap anywhere on screen!)
            if (who.CurrentTool is FishingRod fr && (fr.isFishing || fr.isNibbling))
            {
                ClearPath();
                _actionPulseXFrames = 3;
                return;
            }

            Vector2 worldPos = ViewportToWorld(vp);
            Point tappedTile = new Point((int)Math.Floor(worldPos.X / 64f), (int)Math.Floor(worldPos.Y / 64f));
            Point playerTile = who.TilePoint;
            int cheb = Math.Max(Math.Abs(playerTile.X - tappedTile.X), Math.Abs(playerTile.Y - tappedTile.Y));

            // If currently sitting on a chair/bench/sofa, tapping anywhere smoothly stands up first!
            if (who.IsSitting())
            {
                try { who.StopSitting(animate: true); } catch { }
                ClearPath();
                if (cheb == 0)
                    return;
            }

            TileIntent intent = AutoToolAndCombat.InspectTile(loc, tappedTile, who, _cfg.AutoTool);

            // Tap directly on farmer (cheb == 0):
            // - If currently A* walking -> cleanly stop (never accidentally eat food!)
            // - If riding horse -> dismount cleanly
            // - If an actionable target sits right under our feet (crop/soil/forage/monster/ladder/bed) -> handle that first!
            // - Otherwise if holding usable item (Food, Coffee, Bomb, Staircase, Totem) -> eat/use!
            if (cheb == 0)
            {
                if (_path != null && _path.Count > 0)
                {
                    ClearPath();
                    return;
                }
                if (who.isRidingHorse())
                {
                    ClearPath();
                    _actionPulseAFrames = 1;
                    return;
                }
                if ((intent.Kind == TileActionKind.None || !intent.AllowSameTile) && IsSelfUsableObject(who.ActiveObject))
                {
                    ClearPath();
                    _actionPulseAFrames = 1;
                    return;
                }
            }

            // Check interior/exterior loc.doors (e.g. villager bedroom doors) if not already an Action tile
            if (intent.Kind == TileActionKind.None)
            {
                try
                {
                    if (loc.doors != null && loc.doors.ContainsKey(tappedTile))
                    {
                        intent.Kind = TileActionKind.Interact;
                        intent.StopAdjacent = true;
                        intent.PreferCardinal = true;
                    }
                }
                catch { }
            }

            Point actionTile = intent.HasResolvedTile ? intent.ResolvedTile : tappedTile;
            int actionCheb = Math.Max(Math.Abs(playerTile.X - actionTile.X), Math.Abs(playerTile.Y - actionTile.Y));
            int actionManh = Math.Abs(playerTile.X - actionTile.X) + Math.Abs(playerTile.Y - actionTile.Y);

            // Detect Exit / Map-Edge Warps (FarmHouse exit rug, Shops exit, Coops/Barns exit, Mines, Map Exits!)
            // Building entry doors (Farmhouse, Coop, Barn, Shed, Town houses) are handled via Action/Building.doAction above!
            bool tappedWarp = false;
            Point warpGoal = tappedTile;
            if (intent.Kind == TileActionKind.None && TryFindNearbyWarp(loc, tappedTile, out Point foundWarp))
            {
                tappedWarp = true;
                warpGoal = foundWarp;
                intent.StopAdjacent = false;
            }

            bool requireCardNow = intent.PreferCardinal && HasWalkableCardinalNeighbor(loc, actionTile, playerTile, who);
            bool closeEnoughNow = (intent.Kind == TileActionKind.UseTool)
                ? (intent.AllowSameTile ? (actionCheb <= 1) : (actionCheb == 1))
                : (requireCardNow ? (actionManh == 1 || (intent.AllowSameTile && actionCheb == 0)) : (actionCheb <= 1));
            if (!tappedWarp && intent.Kind != TileActionKind.None && closeEnoughNow)
            {
                ClearPath();
                TriggerTileIntent(who, actionTile, intent);
                return;
            }

            // Tap empty adjacent tile while holding a placeable object (Chest, Keg, Fence, Path, Sprinkler, Furniture, Bomb, Seeds, etc.)!
            // Never fall back to blind _actionPulseAFrames (which targets Farmer.GetGrabTile() instead of tappedTile!).
            if (!tappedWarp && intent.Kind == TileActionKind.None && cheb == 1 && IsTargetedPlaceableObject(who.ActiveObject))
            {
                int prevFacing = who.FacingDirection;
                FaceTargetTile(who, tappedTile);
                if (TryPlantSeedOnTile(loc, who, tappedTile))
                {
                    ClearPath();
                    return;
                }
                who.FacingDirection = prevFacing;
            }

            Point pathGoal = tappedWarp ? FindWarpApproachTile(loc, warpGoal, playerTile, who) : actionTile;
            List<Point> path = PathFinder.FindPath(loc, playerTile, pathGoal, who, intent.StopAdjacent, intent.PreferCardinal);
            if (path == null)
            {
                // Even if A* couldn't path directly to an out-of-bounds door edge, if player is right beside the warp, push through!
                if (tappedWarp && Math.Max(Math.Abs(playerTile.X - warpGoal.X), Math.Abs(playerTile.Y - warpGoal.Y)) <= 2)
                {
                    ClearPath();
                    _pendingWarpTile = warpGoal;
                    _warpPushFrames = 28;
                    _warpPushStartHudCount = Game1.hudMessages?.Count ?? 0;
                }
                return;
            }

            if (path.Count == 0)
            {
                if (tappedWarp)
                {
                    ClearPath();
                    _pendingWarpTile = warpGoal;
                    _warpPushFrames = 28;
                    _warpPushStartHudCount = Game1.hudMessages?.Count ?? 0;
                    return;
                }
                if (intent.Kind != TileActionKind.None)
                {
                    ClearPath();
                    TriggerTileIntent(who, actionTile, intent);
                    return;
                }
            }

            ClearPath();
            _path = path;
            _pathIdx = 0;
            _targetTile = tappedWarp ? warpGoal : actionTile;
            _hasTargetTile = true;
            _pendingIntent = intent;
            _hasPendingWarp = tappedWarp;
            _pendingWarpTile = warpGoal;
            _warpPushFrames = 0;
            _lastPlayerPos = who.Position;
            _stuckFrames = 0;
        }

        private static bool IsWaterInFishingCastReach(GameLocation loc, Point playerTile, Point tappedTile)
        {
            if (loc == null) return false;
            try
            {
                // Must tap directly on water — OR on an impassable shoreline/cliff edge 1 tile beside water.
                // NEVER hijack taps on walkable piers, wooden docks, bridges, or beach floor!
                bool tapIsWater = loc.isWaterTile(tappedTile.X, tappedTile.Y);
                if (!tapIsWater)
                {
                    if (PathFinder.IsTileWalkable(loc, tappedTile.X, tappedTile.Y, Game1.player))
                        return false;

                    tapIsWater = loc.isWaterTile(tappedTile.X + 1, tappedTile.Y) ||
                                 loc.isWaterTile(tappedTile.X - 1, tappedTile.Y) ||
                                 loc.isWaterTile(tappedTile.X, tappedTile.Y + 1) ||
                                 loc.isWaterTile(tappedTile.X, tappedTile.Y - 1);
                    if (!tapIsWater) return false;
                }

                int cheb = Math.Max(Math.Abs(playerTile.X - tappedTile.X), Math.Abs(playerTile.Y - tappedTile.Y));
                if (cheb <= 2)
                    return true;
                if (cheb > 8)
                    return false;

                // Player tapped water 3..8 tiles away: start immediate charging ONLY if player is already standing
                // at the shore/dock/bridge (i.e. water exists within 1..3 tiles in the tapped direction).
                int dx = Math.Sign(tappedTile.X - playerTile.X);
                int dy = Math.Sign(tappedTile.Y - playerTile.Y);
                for (int step = 1; step <= 3; step++)
                {
                    if (loc.isWaterTile(playerTile.X + dx * step, playerTile.Y + dy * step))
                        return true;
                    if (dx != 0 && dy != 0)
                    {
                        if (loc.isWaterTile(playerTile.X + dx * step, playerTile.Y) ||
                            loc.isWaterTile(playerTile.X, playerTile.Y + dy * step))
                            return true;
                    }
                }
            }
            catch { }
            return false;
        }

        // For unwalkable/out-of-bounds door warps (e.g. FarmHouse exit (3,12) or Building humanDoor),
        // pick the walkable CARDINAL tile directly in front of the door (e.g. rug (3,11)) so A* walks
        // squarely onto the rug instead of stopping diagonally against the wall!
        private static bool HasWalkableCardinalNeighbor(GameLocation loc, Point goal, Point playerTile, Farmer who)
        {
            if (loc == null) return false;
            int[] cdx = { 0, 1, 0, -1 };
            int[] cdy = { -1, 0, 1, 0 };
            for (int i = 0; i < 4; i++)
            {
                int cx = goal.X + cdx[i];
                int cy = goal.Y + cdy[i];
                if ((cx == playerTile.X && cy == playerTile.Y) || PathFinder.IsTileWalkable(loc, cx, cy, who))
                    return true;
            }
            return false;
        }

        private static Point FindWarpApproachTile(GameLocation loc, Point warpGoal, Point playerTile, Farmer who)
        {
            if (loc == null || PathFinder.IsTileWalkable(loc, warpGoal.X, warpGoal.Y, who))
                return warpGoal;

            Point[] cardinals =
            {
                new Point(warpGoal.X, warpGoal.Y - 1),
                new Point(warpGoal.X, warpGoal.Y + 1),
                new Point(warpGoal.X - 1, warpGoal.Y),
                new Point(warpGoal.X + 1, warpGoal.Y)
            };

            Point best = warpGoal;
            int bestDistSq = int.MaxValue;
            for (int i = 0; i < cardinals.Length; i++)
            {
                Point c = cardinals[i];
                if (!PathFinder.IsTileWalkable(loc, c.X, c.Y, who))
                    continue;
                int dx = c.X - playerTile.X;
                int dy = c.Y - playerTile.Y;
                int dSq = dx * dx + dy * dy;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = c;
                }
            }
            return best;
        }

        private static bool TryFindNearbyWarp(GameLocation loc, Point tappedTile, out Point warpTile)
        {
            warpTile = tappedTile;
            if (loc == null)
                return false;

            try
            {
                int mapW = loc.Map?.Layers?[0]?.LayerWidth ?? 0;
                int mapH = loc.Map?.Layers?[0]?.LayerHeight ?? 0;
                bool tapOutOrBlocked = tappedTile.X < 0 || tappedTile.Y < 0 || tappedTile.X >= mapW || tappedTile.Y >= mapH ||
                                       !PathFinder.IsTileWalkable(loc, tappedTile.X, tappedTile.Y, Game1.player);

                int bestDistSq = int.MaxValue;
                bool found = false;

                if (loc.warps != null)
                {
                    for (int i = 0; i < loc.warps.Count; i++)
                    {
                        Warp w = loc.warps[i];
                        if (w == null || w.npcOnly.Value)
                            continue;
                        int dx = Math.Abs(w.X - tappedTile.X);
                        int dy = Math.Abs(w.Y - tappedTile.Y);
                        int cheb = Math.Max(dx, dy);

                        bool match;
                        if (cheb == 0)
                        {
                            match = true;
                        }
                        else if (tapOutOrBlocked)
                        {
                            match = (cheb <= 2);
                        }
                        else
                        {
                            // Walkable tap (e.g. FarmHouse exit rug (3,11)): ONLY match a cardinally adjacent
                            // unwalkable/out-of-bounds warp (like (3,12)) — never accidentally trigger open road edges!
                            match = (dx + dy == 1) && !PathFinder.IsTileWalkable(loc, w.X, w.Y, Game1.player);
                        }

                        if (!match) continue;
                        int dSq = dx * dx + dy * dy;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            warpTile = new Point(w.X, w.Y);
                            found = true;
                        }
                    }
                }

                return found;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsSelfUsableObject(StardewValley.Object obj)
        {
            if (obj == null) return false;
            if (obj.Edibility > -300) return true; // Any edible food or drink (Coffee, Salad, Cheese, Elixir, etc.)
            string name = obj.Name ?? "";
            if (name.IndexOf("Totem", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Bomb", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Staircase", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Tent", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Book", StringComparison.OrdinalIgnoreCase) >= 0 ||
                name.IndexOf("Ticket", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return obj.isPlaceable();
        }

        private Vector2 StepPathFollower()
        {
            Farmer who = Game1.player;
            if (who == null || _path == null || _pathIdx >= _path.Count)
            {
                CompletePathArrival();
                return Vector2.Zero;
            }

            if (Vector2.DistanceSquared(who.Position, _lastPlayerPos) < 4f)
            {
                // 36 ticks (> Auto-Unstick's 18 ticks!) so Auto-Unstick rescues a frozen farmer BEFORE A* cancels!
                if (++_stuckFrames > 36)
                {
                    bool hadWarp = _hasPendingWarp;
                    Point warpT = _pendingWarpTile;
                    ClearPath();
                    if (hadWarp && Math.Max(Math.Abs(who.TilePoint.X - warpT.X), Math.Abs(who.TilePoint.Y - warpT.Y)) <= 2)
                    {
                        _pendingWarpTile = warpT;
                        _warpPushFrames = 26;
                        _warpPushStartHudCount = Game1.hudMessages?.Count ?? 0;
                    }
                    return Vector2.Zero;
                }
            }
            else
            {
                _lastPlayerPos = who.Position;
                _stuckFrames = 0;
            }

            Point wp = _path[_pathIdx];
            Vector2 wpCenter = new Vector2(wp.X * 64f + 32f, wp.Y * 64f + 32f);
            Vector2 playerCenter = who.GetBoundingBox().Center.ToVector2();
            Vector2 diff = wpCenter - playerCenter;

            bool isFinal = (_pathIdx == _path.Count - 1);
            bool isFinalCardinalStop = isFinal && _pendingIntent.PreferCardinal && _pendingIntent.Kind != TileActionKind.None;
            float arrivalRadius = isFinal ? (isFinalCardinalStop ? 11f : 14f) : 24f;

            // Advance waypoint cleanly when within arrival radius OR already passed intermediate waypoint toward next tile
            while (_pathIdx < _path.Count)
            {
                bool curFinal = (_pathIdx == _path.Count - 1);
                bool curFinalCard = curFinal && _pendingIntent.PreferCardinal && _pendingIntent.Kind != TileActionKind.None;
                float curRad = curFinal ? (curFinalCard ? 11f : 14f) : 24f;
                bool passedIntermediate = false;
                if (!curFinal && diff.LengthSquared() <= 42f * 42f)
                {
                    Point nextWp = _path[_pathIdx + 1];
                    Vector2 seg = new Vector2((nextWp.X - wp.X) * 64f, (nextWp.Y - wp.Y) * 64f);
                    if (Vector2.Dot(diff, seg) <= 0f)
                        passedIntermediate = true;
                }

                if (diff.Length() <= curRad || passedIntermediate ||
                    (curFinalCard && _stuckFrames >= 12 &&
                     Math.Abs(who.TilePoint.X - _targetTile.X) + Math.Abs(who.TilePoint.Y - _targetTile.Y) == 1))
                {
                    _pathIdx++;
                    if (_pathIdx >= _path.Count)
                    {
                        CompletePathArrival();
                        return Vector2.Zero;
                    }
                    wp = _path[_pathIdx];
                    wpCenter = new Vector2(wp.X * 64f + 32f, wp.Y * 64f + 32f);
                    diff = wpCenter - playerCenter;
                }
                else
                {
                    break;
                }
            }

            // Lookahead Path Smoothing:
            // 1) Straight-run lookahead ONLY when farmer is ALREADY aligned with (sdx, sdy) & within 16px perpendicular (never skips L-corners!).
            // 2) Mild open-corner rounding ONLY when unmounted and BOTH orthogonal bridge tiles are walkable!
            Vector2 aimTarget = wpCenter;
            if (_pathIdx + 1 < _path.Count)
            {
                Point next1 = _path[_pathIdx + 1];
                int sdx = next1.X - wp.X;
                int sdy = next1.Y - wp.Y;
                Point pt = who.TilePoint;
                int pdx = Math.Sign(wp.X - pt.X);
                int pdy = Math.Sign(wp.Y - pt.Y);
                bool alignedWithRun = (sdx != 0 || sdy != 0) && ((pdx == sdx && pdy == sdy) || pt == wp);
                if (alignedWithRun)
                {
                    float perpDist = (sdx == 0) ? Math.Abs(playerCenter.X - wpCenter.X)
                                   : (sdy == 0) ? Math.Abs(playerCenter.Y - wpCenter.Y)
                                   : Math.Abs((playerCenter.X - wpCenter.X) * sdy - (playerCenter.Y - wpCenter.Y) * sdx) * 0.7071f;
                    if (perpDist > 16f)
                        alignedWithRun = false;
                }

                if (alignedWithRun)
                {
                    int lookIdx = _pathIdx;
                    int maxLook = Math.Min(_path.Count - 1, _pathIdx + 3);
                    while (lookIdx < maxLook)
                    {
                        Point a = _path[lookIdx];
                        Point b = _path[lookIdx + 1];
                        if (b.X - a.X == sdx && b.Y - a.Y == sdy)
                            lookIdx++;
                        else
                            break;
                    }
                    if (lookIdx > _pathIdx)
                    {
                        Point farWp = _path[lookIdx];
                        aimTarget = new Vector2(farWp.X * 64f + 32f, farWp.Y * 64f + 32f);
                    }
                }
                else if (!who.isRidingHorse() && diff.LengthSquared() <= 36f * 36f && Game1.currentLocation != null)
                {
                    if (Math.Abs(next1.X - pt.X) <= 1 && Math.Abs(next1.Y - pt.Y) <= 1 &&
                        PathFinder.IsTileWalkable(Game1.currentLocation, next1.X, pt.Y, who) &&
                        PathFinder.IsTileWalkable(Game1.currentLocation, pt.X, next1.Y, who))
                    {
                        Vector2 nextCenter = new Vector2(next1.X * 64f + 32f, next1.Y * 64f + 32f);
                        aimTarget = Vector2.Lerp(wpCenter, nextCenter, 0.35f);
                    }
                }
            }

            Vector2 steer = aimTarget - playerCenter;
            if (steer.LengthSquared() < 1f)
                return Vector2.Zero;

            steer.Normalize();
            return steer;
        }

        private void CompletePathArrival()
        {
            Farmer who = Game1.player;
            Point target = _targetTile;
            TileIntent intent = _pendingIntent;
            bool hadWarp = _hasPendingWarp;
            Point warpTile = _pendingWarpTile;
            ClearPath();

            if (who == null)
                return;

            if (hadWarp)
            {
                // Walk straight into the Warp tile so GameLocation.isCollidingWithWarp exits doors reliably!
                _pendingWarpTile = warpTile;
                _warpPushFrames = 28;
                _warpPushStartHudCount = Game1.hudMessages?.Count ?? 0;
                return;
            }

            if (intent.Kind != TileActionKind.None)
            {
                int dx = Math.Abs(who.TilePoint.X - target.X);
                int dy = Math.Abs(who.TilePoint.Y - target.Y);
                int cheb = Math.Max(dx, dy);
                int manh = dx + dy;
                bool requireCard = intent.PreferCardinal && HasWalkableCardinalNeighbor(Game1.currentLocation, target, who.TilePoint, who);
                bool reachedAction = (intent.Kind == TileActionKind.UseTool)
                    ? (intent.AllowSameTile ? (cheb <= 1) : (cheb == 1))
                    : (requireCard ? (manh == 1 || (intent.AllowSameTile && cheb == 0)) : (cheb <= 1));
                if (reachedAction)
                    TriggerTileIntent(who, target, intent);
            }
            else if (intent.StopAdjacent)
            {
                // e.g., walked to water shoreline while holding FishingRod -> face the water ready to hold-charge!
                FaceTargetTile(who, target);
            }
        }

        internal void MaintainTargetedToolSwing()
        {
            if (!_targetedSwingActive)
                return;
            Farmer who = Game1.player;
            if (who == null || !who.UsingTool)
            {
                _targetedSwingActive = false;
                return;
            }
            who.lastClick = _targetedSwingWorld;
            Game1.wasMouseVisibleThisFrame = true;
        }

        private static bool IsTargetedPlaceableObject(StardewValley.Object obj)
        {
            if (obj == null)
                return false;
            return obj.Category == StardewValley.Object.SeedsCategory ||
                   obj.Category == StardewValley.Object.fertilizerCategory ||
                   obj.isPlaceable() ||
                   obj.bigCraftable.Value;
        }

        private static bool TryPlantSeedOnTile(GameLocation loc, Farmer who, Point tile)
        {
            if (loc == null || who == null || who.ActiveObject == null)
                return false;
            try
            {
                if (Utility.tryToPlaceItem(loc, who.ActiveObject, tile.X * 64 + 32, tile.Y * 64 + 32))
                    return true;
                // Fallback for edible seeds (e.g. Coffee Bean / modded edible seeds) where Object.isPlaceable() can be false
                if (who.ActiveObject.Category == StardewValley.Object.SeedsCategory &&
                    loc.terrainFeatures != null &&
                    loc.terrainFeatures.TryGetValue(new Vector2(tile.X, tile.Y), out TerrainFeature tf) &&
                    tf is HoeDirt hd && hd.crop == null &&
                    Utility.tileWithinRadiusOfPlayer(tile.X, tile.Y, 1, who) &&
                    hd.canPlantThisSeedHere(who.ActiveObject.ItemId))
                {
                    if (hd.plant(who.ActiveObject.ItemId, who, false))
                    {
                        who.reduceActiveItemByOne();
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        internal bool FireTargetedToolSwing(Farmer who, Point tile)
        {
            if (who == null || who.CurrentTool == null ||
                who.CurrentTool is FishingRod || who.CurrentTool is Slingshot ||
                who.UsingTool || !who.CanMove || who.isEating || who.isRidingHorse() || who.IsSitting() ||
                Game1.activeClickableMenu != null || Game1.dialogueUp || !CanUseToolInCurrentState() || Game1.fadeToBlack)
                return false;

            try
            {
                who.Halt();
                FaceTargetTile(who, tile);
                who.toolPower.Value = 0;
                who.toolHold.Value = 0;
                Vector2 targetWorld = new Vector2(tile.X * 64f + 32f, tile.Y * 64f + 32f);
                _targetedSwingActive = true;
                _targetedSwingWorld = targetWorld;
                who.lastClick = targetWorld;
                // Character.GetToolLocation(false) discards lastClick whenever !Game1.wasMouseVisibleThisFrame.
                // Keeping wasMouseVisibleThisFrame=true during the swing preserves exact diagonal tile targeting
                // while hardwareCursor=true + mouseCursorTransparency=0f in RenderSteps.HUD keeps the PC cursor invisible!
                Game1.wasMouseVisibleThisFrame = true;
                who.BeginUsingTool();
                // Upgraded Hoe / WateringCan pause in windup until EndUsingTool(); finish single-tile swing cleanly!
                if (who.UsingTool && (who.CurrentTool is Hoe || who.CurrentTool is WateringCan) && who.CurrentTool.UpgradeLevel > 0)
                    who.EndUsingTool();
                if (!who.UsingTool)
                    _targetedSwingActive = false;
                return true;
            }
            catch
            {
                _targetedSwingActive = false;
                return false;
            }
        }

        private static void FaceTargetTile(Farmer who, Point tile)
        {
            if (who == null) return;
            int dtx = tile.X - who.TilePoint.X;
            int dty = tile.Y - who.TilePoint.Y;
            if (dtx == 0 && dty == 0)
                return;
            // Exact cardinal direction when standing orthogonally adjacent so pixel edge offsets never aim wrong!
            if (Math.Abs(dtx) + Math.Abs(dty) == 1)
            {
                if (dty < 0) who.FacingDirection = 0;
                else if (dtx > 0) who.FacingDirection = 1;
                else if (dty > 0) who.FacingDirection = 2;
                else if (dtx < 0) who.FacingDirection = 3;
                return;
            }
            who.faceGeneralDirection(new Vector2(tile.X * 64f + 32f, tile.Y * 64f + 32f));
        }

        private void TriggerTileIntent(Farmer who, Point tile, TileIntent intent)
        {
            if (intent.Kind == TileActionKind.UseTool)
            {
                if (who.isRidingHorse() || !who.CanMove)
                    return;
                int cheb = Math.Max(Math.Abs(who.TilePoint.X - tile.X), Math.Abs(who.TilePoint.Y - tile.Y));
                if (cheb > 1)
                    return;
            }

            if (intent.PreferredToolSlot >= 0 && intent.PreferredToolSlot < who.Items.Count)
            {
                if (_cfg.RestoreToolAfterAuto && who.CurrentToolIndex != intent.PreferredToolSlot && _autoToolPrevSlot < 0)
                {
                    _autoToolPrevSlot = who.CurrentToolIndex;
                    _autoToolRestoreTimer = 36;
                }
                who.CurrentToolIndex = intent.PreferredToolSlot;
            }

            FaceTargetTile(who, tile);

            if (intent.Kind == TileActionKind.UseTool)
            {
                if (!FireTargetedToolSwing(who, tile))
                    _actionPulseXFrames = 2;
            }
            else if (intent.Kind == TileActionKind.Interact)
            {
                // Directly invoke loc.checkAction ONCE with SynthesizingTapAction=true (so Game1.didPlayerJustRightClick
                // returns true identically to PC right-click!). This fixes ShippingBin, FishPond, Furniture (TV/Bed/Dresser),
                // JunimoHut, MineShaft ladders/shafts, Mailboxes, Building doors, Shops, and modded buildings cleanly in 1 tap!
                bool handled = false;
                GameLocation loc = Game1.currentLocation;
                if (IsPlayableEventActive() &&
                    Game1.activeClickableMenu == null &&
                    !Game1.dialogueUp && !Game1.fadeToBlack)
                {
                    try
                    {
                        Game1.CurrentEvent?.receiveActionPress(tile.X, tile.Y);
                        handled = Game1.dialogueUp || Game1.activeClickableMenu != null;
                    }
                    catch { }
                }
                if (!handled && loc != null &&
                    Game1.activeClickableMenu == null &&
                    !Game1.dialogueUp && !Game1.eventUp && !Game1.fadeToBlack)
                {
                    // Prioritize direct petting of unpetted FarmAnimal / Pet at target tile (works even on eggs/truffles/hay!)
                    handled = TryDirectPetAnimalOrPet(loc, who, new Vector2(tile.X * 64f + 32f, tile.Y * 64f + 32f), onlyIfNoBlockingObject: false);
                }
                if (!handled && loc != null &&
                    Game1.activeClickableMenu == null &&
                    !Game1.dialogueUp && !IsBlockingCutsceneActive() && !Game1.fadeToBlack)
                {
                    ModEntry.SynthesizingTapAction = true;
                    MouseState savedOldMouse = Game1.oldMouseState;
                    MouseState savedCurMouse = default;
                    bool patchedMouseState = false;
                    try
                    {
                        // Zero-Harmony native right-click synthesis: ensures Game1.didPlayerJustRightClick() returns true
                        // even on 0% JIT where 0Harmony.dll is a no-op AND Game1.input is SMAPI's SInputState!
                        // Fixes diagonal/direct ShippingBin, FishPond, Furniture (without ripping table decor!), Chests, Well, etc.
                        if (Game1.input != null)
                        {
                            if (!_sInputMouseStateResolved)
                            {
                                _sInputMouseStateResolved = true;
                                _sInputMouseStateField = Game1.input.GetType().GetField("<MouseState>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                            }
                            if (InputCurrentMouseStateField != null || _sInputMouseStateField != null)
                            {
                                savedCurMouse = Game1.input.GetMouseState();
                                Game1.oldMouseState = new MouseState(
                                    savedOldMouse.X, savedOldMouse.Y, savedOldMouse.ScrollWheelValue,
                                    savedOldMouse.LeftButton, savedOldMouse.MiddleButton, ButtonState.Released,
                                    savedOldMouse.XButton1, savedOldMouse.XButton2);
                                var synthRight = new MouseState(
                                    savedCurMouse.X, savedCurMouse.Y, savedCurMouse.ScrollWheelValue,
                                    savedCurMouse.LeftButton, savedCurMouse.MiddleButton, ButtonState.Pressed,
                                    savedCurMouse.XButton1, savedCurMouse.XButton2);
                                InputCurrentMouseStateField?.SetValue(Game1.input, synthRight);
                                _sInputMouseStateField?.SetValue(Game1.input, synthRight);
                                patchedMouseState = true;
                            }
                        }
                        handled = Game1.tryToCheckAt(new Vector2(tile.X, tile.Y), who);
                    }
                    catch { }
                    finally
                    {
                        if (patchedMouseState && Game1.input != null)
                        {
                            try
                            {
                                Game1.oldMouseState = savedOldMouse;
                                InputCurrentMouseStateField?.SetValue(Game1.input, savedCurMouse);
                                _sInputMouseStateField?.SetValue(Game1.input, savedCurMouse);
                            }
                            catch { }
                        }
                        ModEntry.SynthesizingTapAction = false;
                    }

                    // Seeds / Fertilizer on HoeDirt, Crab Pots on water, and placeable objects use exact-tile placement!
                    if (!handled && who.ActiveObject != null &&
                        Game1.activeClickableMenu == null && !Game1.dialogueUp && !Game1.eventUp && !Game1.fadeToBlack)
                    {
                        handled = TryPlantSeedOnTile(loc, who, tile);
                    }
                }

                // Never pulse blind ButtonA for seeds/fertilizer/placeables (ButtonA targets Farmer.GetGrabTile(),
                // causing diagonal taps on [0]/[2] to accidentally plant on facing tile [1]!) or while riding a Horse!
                if (!handled && !IsTargetedPlaceableObject(who.ActiveObject) && !who.isRidingHorse() &&
                    Game1.activeClickableMenu == null && !Game1.dialogueUp && !IsBlockingCutsceneActive() && !Game1.fadeToBlack)
                    _actionPulseAFrames = 2;
            }
        }

        // =========================================================================
        // STARDEW-PIXEL MULTI-SLOT SAVE MENU (Replaces legacy MODS drawer!)
        // =========================================================================
        private const int SaveVisibleRows = 4;

        private void OpenSaveMenu()
        {
            _gamepadHideHud = false;
            ResetGameplayState();
            _saveMenuOpen = true;
            _saveSwipeTouchId = -1;
            _saveSwipeMoved = false;
            var slots = _saveSlots.GetSlotsForCurrentSave(forceRefresh: true);
            _saveSelectedIdx = slots.Count > 0 ? 0 : -1;
            _saveScrollIdx = 0;
            ModEntry.ExternalInput?.SetManagedSuppressed(true);
            ModEntry.ExternalInput?.FlushFarmerMovementAndState(restoreAutoRun: false);
            try { Game1.playSound("bigSelect"); } catch { }
        }

        private void CloseSaveMenu(bool flushExternal = true)
        {
            bool wasOpen = _saveMenuOpen;
            _saveMenuOpen = false;
            _saveSwipeTouchId = -1;
            _saveSwipeMoved = false;
            if (wasOpen && flushExternal)
            {
                ModEntry.ExternalInput?.SetManagedSuppressed(IsUiOverlayBlockingExternalInput(_lastPadObj));
                ModEntry.ExternalInput?.FlushFarmerMovementAndState(restoreAutoRun: true);
            }
        }

        private Rectangle GetSaveSlotRowRect(int visibleRowIdx)
        {
            int gap = Math.Max(6, _saveListRect.Height / 40);
            int rowH = Math.Max(36, (_saveListRect.Height - gap * (SaveVisibleRows + 1)) / SaveVisibleRows);
            int y = _saveListRect.Y + gap + visibleRowIdx * (rowH + gap);
            return new Rectangle(_saveListRect.X + gap, y, _saveListRect.Width - gap * 2, rowH);
        }

        private void UpdateSaveMenuTouches(object pad, PadBridge br, TouchCollection touches, double nowSec)
        {
            var slots = _saveSlots.GetSlotsForCurrentSave();
            int maxScroll = Math.Max(0, slots.Count - SaveVisibleRows);
            _saveScrollIdx = Math.Clamp(_saveScrollIdx, 0, maxScroll);
            if (_saveSelectedIdx >= slots.Count) _saveSelectedIdx = slots.Count - 1;

            if (touches.Count == 0)
            {
                _saveSwipeTouchId = -1;
                _saveSwipeMoved = false;
                return;
            }

            for (int i = 0; i < touches.Count; i++)
            {
                TouchLocation tl = touches[i];
                Vector2 vp = MapRawToViewport(tl.Position);
                Point pt = new Point((int)vp.X, (int)vp.Y);

                if (tl.State == TouchLocationState.Pressed)
                {
                    if (_saveCloseRect.Contains(pt) || !_savePanelRect.Contains(pt))
                    {
                        CloseSaveMenu(flushExternal: true);
                        try { Game1.playSound("bigDeSelect"); } catch { }
                        return;
                    }
                    if (_saveNewBtnRect.Contains(pt))
                    {
                        _saveSlots.BeginPendingSnapshot(br);
                        bool ok = br != null && br.TryQuickSave(out string msg);
                        if (!ok)
                        {
                            _saveSlots.CancelPendingSnapshot();
                            ShowSaveToast(br != null ? GardenLang.L("CANNOT SAVE RIGHT NOW", "KHONG THE LUU LUC NAY") : GardenLang.L("QUICKSAVE ERROR", "QUICKSAVE LOI"), nowSec);
                            try { Game1.playSound("cancel"); } catch { }
                        }
                        else
                        {
                            ShowSaveToast(GardenLang.L("SAVING NEW SLOT...", "DANG LUU BAN MOI..."), nowSec);
                            CloseSaveMenu(flushExternal: true);
                            try { Game1.playSound("coin"); } catch { }
                        }
                        return;
                    }
                    if (_saveLoadBtnRect.Contains(pt))
                    {
                        if (Context.IsMultiplayer)
                        {
                            ShowSaveToast(GardenLang.L("EXIT TO TITLE BEFORE QUICKLOAD IN CO-OP", "THOAT RA MAN HINH CHINH TRUOC KHI TAI NHANH CO-OP"), nowSec);
                            try { Game1.playSound("cancel"); } catch { }
                            return;
                        }
                        if (_saveSelectedIdx >= 0 && _saveSelectedIdx < slots.Count)
                        {
                            bool ok = _saveSlots.RestoreAndLoadSlot(slots[_saveSelectedIdx], br, out string msg);
                            ShowSaveToast(msg, nowSec);
                            if (ok)
                            {
                                CloseSaveMenu(flushExternal: true);
                                try { Game1.playSound("bigSelect"); } catch { }
                            }
                            else
                            {
                                try { Game1.playSound("cancel"); } catch { }
                            }
                        }
                        else if (br != null && br.HasQuickSave())
                        {
                            bool ok = br.TryQuickLoad(out string msg);
                            ShowSaveToast(msg, nowSec);
                            if (ok) CloseSaveMenu(flushExternal: true);
                        }
                        else
                        {
                            ShowSaveToast(GardenLang.L("SELECT A SAVE SLOT TO LOAD", "CHON 1 BAN LUU DE TAI"), nowSec);
                            try { Game1.playSound("cancel"); } catch { }
                        }
                        return;
                    }
                    if (_saveDelBtnRect.Contains(pt))
                    {
                        if (_saveSelectedIdx >= 0 && _saveSelectedIdx < slots.Count)
                        {
                            if (_saveSlots.DeleteSlot(slots[_saveSelectedIdx]))
                            {
                                var updated = _saveSlots.GetSlotsForCurrentSave();
                                _saveSelectedIdx = updated.Count > 0 ? Math.Min(_saveSelectedIdx, updated.Count - 1) : -1;
                                _saveScrollIdx = Math.Clamp(_saveScrollIdx, 0, Math.Max(0, updated.Count - SaveVisibleRows));
                                ShowSaveToast(GardenLang.L("SAVE SLOT DELETED", "DA XOA BAN LUU"), nowSec);
                                try { Game1.playSound("trashcan"); } catch { }
                            }
                        }
                        return;
                    }
                    if (_saveUpBtnRect.Contains(pt))
                    {
                        if (_saveScrollIdx > 0) { _saveScrollIdx--; try { Game1.playSound("shwip"); } catch { } }
                        return;
                    }
                    if (_saveDnBtnRect.Contains(pt))
                    {
                        if (_saveScrollIdx < maxScroll) { _saveScrollIdx++; try { Game1.playSound("shwip"); } catch { } }
                        return;
                    }
                    if (_saveListRect.Contains(pt) && _saveSwipeTouchId < 0)
                    {
                        _saveSwipeTouchId = tl.Id;
                        _saveSwipeStartY = vp.Y;
                        _saveSwipeLastY = vp.Y;
                        _saveSwipeAccumY = 0f;
                        _saveSwipeMoved = false;
                    }
                }
                else if (tl.State == TouchLocationState.Moved && tl.Id == _saveSwipeTouchId)
                {
                    float dy = vp.Y - _saveSwipeLastY;
                    _saveSwipeLastY = vp.Y;
                    if (Math.Abs(vp.Y - _saveSwipeStartY) > 18f)
                        _saveSwipeMoved = true;
                    if (_saveSwipeMoved)
                    {
                        _saveSwipeAccumY += dy;
                        float step = Math.Max(34f, _saveListRect.Height / 5f);
                        while (Math.Abs(_saveSwipeAccumY) >= step)
                        {
                            int dir = _saveSwipeAccumY > 0 ? -1 : 1;
                            _saveSwipeAccumY -= Math.Sign(_saveSwipeAccumY) * step;
                            _saveScrollIdx = Math.Clamp(_saveScrollIdx + dir, 0, maxScroll);
                        }
                    }
                }
                else if ((tl.State == TouchLocationState.Released || tl.State == TouchLocationState.Invalid) && tl.Id == _saveSwipeTouchId)
                {
                    if (!_saveSwipeMoved && _saveListRect.Contains(pt))
                    {
                        for (int r = 0; r < SaveVisibleRows; r++)
                        {
                            int idx = _saveScrollIdx + r;
                            if (idx >= slots.Count) break;
                            if (GetSaveSlotRowRect(r).Contains(pt))
                            {
                                _saveSelectedIdx = idx;
                                try { Game1.playSound("smallSelect"); } catch { }
                                break;
                            }
                        }
                    }
                    _saveSwipeTouchId = -1;
                    _saveSwipeMoved = false;
                }
            }
        }

        private void DrawStardewPixelBox(SpriteBatch sb, Rectangle r, Color fill, Color outerBorder, Color innerBorder, int px)
        {
            sb.Draw(_pixel, r, fill);
            DrawRectOutline(sb, r, px, outerBorder);
            if (r.Width > px * 4 && r.Height > px * 4)
                DrawRectOutline(sb, new Rectangle(r.X + px, r.Y + px, r.Width - px * 2, r.Height - px * 2), px, innerBorder);
        }

        private void DrawStardewPixelButton(SpriteBatch sb, Rectangle r, string text, Color fill, Color hi, Color lo, Color ink, int fontSize, int px)
        {
            sb.Draw(_pixel, r, fill);
            sb.Draw(_pixel, new Rectangle(r.X + px, r.Y + px, r.Width - px * 2, px), hi);
            sb.Draw(_pixel, new Rectangle(r.X + px, r.Bottom - px * 2, r.Width - px * 2, px), lo);
            DrawRectOutline(sb, r, px, new Color(74, 37, 17));
            _bridge?.DrawCenteredString(sb, _pixel, text, r, ink, fontSize);
        }

        private static void DrawCenteredGameText(SpriteBatch sb, Texture2D pixel, PadBridge bridge, string text, Rectangle r, Color color, float scale, int fallbackFs)
        {
            if (string.IsNullOrEmpty(text)) return;
            try
            {
                if (Game1.smallFont != null)
                {
                    Vector2 sz = Game1.smallFont.MeasureString(text) * scale;
                    if (sz.X > r.Width - 10 && sz.X > 1f)
                    {
                        float fit = (r.Width - 10f) / sz.X;
                        scale *= fit;
                        sz *= fit;
                    }
                    Vector2 pos = new Vector2(r.X + (r.Width - sz.X) * 0.5f, r.Y + (r.Height - sz.Y) * 0.5f + 1f);
                    Utility.drawTextWithShadow(sb, text, Game1.smallFont, pos, color, scale);
                    return;
                }
            }
            catch { }
            bridge?.DrawCenteredString(sb, pixel, text, r, color, fallbackFs);
        }

        private void DrawSaveMenuModal(SpriteBatch sb)
        {
            int px = Math.Max(2, (int)Math.Round(_vpH / 320f));
            sb.Draw(_pixel, new Rectangle(0, 0, _vpW, _vpH), Color.Black * 0.54f);

            // Native Stardew 9-slice dialog panel (Game1.menuTexture — automatically skinned by Cat Valley UI & UI mods!)
            PixelUi.DrawNativeDialogBox(sb, _pixel, _savePanelRect, 1f, drawShadow: true);

            float fBase = Math.Clamp(_vpH / 820f, 0.72f, 1.45f);
            int titleFs = Math.Max(2, _vpH / 230);
            int btnFs = Math.Max(1, _vpH / 290);
            int rowFs = Math.Max(1, _vpH / 320);
            Color ink = Game1.textColor;

            var slots = _saveSlots.GetSlotsForCurrentSave();
            string title = GardenLang.L($"QUICKSAVE MANAGER ({slots.Count})", $"QUẢN LÝ LƯU NHANH ({slots.Count})");
            var hdrRect = new Rectangle(_savePanelRect.X + px * 8, _savePanelRect.Y + px * 4, _savePanelRect.Width - _saveCloseRect.Width - px * 18, _saveCloseRect.Height);
            DrawCenteredGameText(sb, _pixel, _bridge, title, hdrRect, ink, fBase * 1.02f, titleFs);

            PixelUi.DrawNativeCloseX(sb, _saveCloseRect, 1f);

            // Native Stardew recessed list container (Game1.mouseCursors)
            PixelUi.DrawNativeSubBox(sb, _pixel, _saveListRect, Color.White, 0.92f);

            if (slots.Count == 0)
            {
                var empty1 = new Rectangle(_saveListRect.X + px * 4, _saveListRect.Y + _saveListRect.Height / 3, _saveListRect.Width - px * 8, _saveListRect.Height / 5);
                var empty2 = new Rectangle(_saveListRect.X + px * 4, empty1.Bottom + px * 2, _saveListRect.Width - px * 8, _saveListRect.Height / 5);
                DrawCenteredGameText(sb, _pixel, _bridge, GardenLang.L("No quick-saves yet", "Chưa có bản lưu nhanh nào"), empty1, ink, fBase * 0.90f, btnFs);
                DrawCenteredGameText(sb, _pixel, _bridge, GardenLang.L("Tap '+ New Save' to create a snapshot", "Bấm '+ Lưu mới' để tạo mốc thời gian"), empty2, ink * 0.82f, fBase * 0.78f, rowFs);
            }
            else
            {
                for (int r = 0; r < SaveVisibleRows; r++)
                {
                    int idx = _saveScrollIdx + r;
                    if (idx >= slots.Count) break;
                    SaveSlotInfo slot = slots[idx];
                    Rectangle rowRect = GetSaveSlotRowRect(r);
                    bool sel = (idx == _saveSelectedIdx);

                    PixelUi.DrawNativeSubBox(sb, _pixel, rowRect, sel ? new Color(255, 240, 188) : Color.White, sel ? 1f : 0.90f);

                    int pad = px * 4;
                    int halfH = Math.Max(14, (rowRect.Height - pad * 2) / 2);
                    var topLine = new Rectangle(rowRect.X + pad, rowRect.Y + pad, rowRect.Width - pad * 2, halfH);
                    var subLine = new Rectangle(rowRect.X + pad, topLine.Bottom, rowRect.Width - pad * 2, rowRect.Height - pad * 2 - halfH);

                    string prefix = slot.IsAutoSave ? "" : $"#{slots.Count - idx} ";
                    DrawCenteredGameText(sb, _pixel, _bridge, prefix + slot.FormatHeaderLine(), topLine, ink, fBase * 0.80f, rowFs);
                    DrawCenteredGameText(sb, _pixel, _bridge, slot.FormatDetailLine(), subLine, ink * 0.84f, fBase * 0.72f, Math.Max(1, rowFs));
                }
            }

            // Native Stardew Up/Down scroll buttons (Game1.mouseCursors arrows!)
            bool canUp = _saveScrollIdx > 0;
            bool canDn = _saveScrollIdx + SaveVisibleRows < slots.Count;
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _saveUpBtnRect, null, Color.White * (canUp ? 1f : 0.50f), fBase * 0.86f, _vpH, drawShadow: false);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _saveDnBtnRect, null, Color.White * (canDn ? 1f : 0.50f), fBase * 0.86f, _vpH, drawShadow: false);
            try
            {
                if (Game1.mouseCursors != null)
                {
                    int arrSz = Math.Max(18, Math.Min(_saveUpBtnRect.Width, _saveUpBtnRect.Height) / 2);
                    var upR = new Rectangle(_saveUpBtnRect.Center.X - arrSz / 2, _saveUpBtnRect.Center.Y - arrSz / 2, arrSz, arrSz);
                    var dnR = new Rectangle(_saveDnBtnRect.Center.X - arrSz / 2, _saveDnBtnRect.Center.Y - arrSz / 2, arrSz, arrSz);
                    sb.Draw(Game1.mouseCursors, upR, new Rectangle(421, 459, 11, 12), Color.White * (canUp ? 1f : 0.45f));
                    sb.Draw(Game1.mouseCursors, dnR, new Rectangle(421, 472, 11, 12), Color.White * (canDn ? 1f : 0.45f));
                }
            }
            catch { }

            // Native Stardew bottom action buttons (+ Lưu mới | Tải bản này | Xóa)
            bool hasSel = (_saveSelectedIdx >= 0 && _saveSelectedIdx < slots.Count);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _saveNewBtnRect, GardenLang.L("+ New Save", "+ Lưu mới"), new Color(234, 255, 232), fBase * 0.90f, _vpH);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _saveLoadBtnRect, GardenLang.L("Load Slot", "Tải bản này"), hasSel ? new Color(255, 246, 218) : (Color.White * 0.55f), fBase * 0.90f, _vpH);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _saveDelBtnRect, GardenLang.L("Delete", "Xóa"), hasSel ? new Color(255, 232, 228) : (Color.White * 0.55f), fBase * 0.90f, _vpH);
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

            if (MobileMinigamePad.DetectCurrentArcadeMinigame() != MobileMinigamePad.ArcadeKind.None)
            {
                if (!_gamepadHideHud)
                    _minigamePad.Draw(sb, _pixel, _circle, _ring, _bridge, _vpW, _vpH,
                        ComputeSafeLeftPx(), ComputeSafeTopPx(), ComputeSafeRightPx());
                return;
            }

            if (_editMode)
            {
                DrawEditLayoutOverlay(sb);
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
                ? Math.Clamp((int)(_vpW * 0.68f), 340, _vpW - 32)
                : Math.Clamp((int)(_vpW * 0.44f), 260, _vpW - 40);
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

        private void DrawEditLayoutOverlay(SpriteBatch sb)
        {
            // Light scrim (26%) so live UI-Mod widgets (UI Info Suite 2, NPC Map Locations, custom clocks) stay crystal clear!
            sb.Draw(_pixel, new Rectangle(0, 0, _vpW, _vpH), Color.Black * 0.26f);

            // Subtle alignment grid when Magnetic Snap is active
            if (_cfg.LayoutMagnet)
            {
                Color gridCol = Color.White * 0.055f;
                int step = Math.Max(48, _vpH / 12);
                for (int x = step; x < _vpW; x += step)
                    sb.Draw(_pixel, new Rectangle(x, 0, 1, _vpH), gridCol);
                for (int y = step; y < _vpH; y += step)
                    sb.Draw(_pixel, new Rectangle(0, y, _vpW, 1), gridCol);
            }

            // Subtle Safe-Area inset boundary (notch / Dynamic Island / home indicator)
            int sfL = Math.Max(8, _safeLeftPx + 4);
            int sfR = Math.Max(8, _safeRightPx + 4);
            int sfT = Math.Max(6, _safeTopPx + 4);
            int sfB = Math.Max(8, _safeBottomPx + 4);
            if (_vpW - sfL - sfR > 80 && _vpH - sfT - sfB > 80)
            {
                var safeRect = new Rectangle(sfL, sfT, _vpW - sfL - sfR, _vpH - sfT - sfB);
                DrawDashedRectOutline(sb, safeRect, 1, new Color(255, 214, 98) * 0.34f, 10, 8);
            }

            // Faint dashed outlines around live UI-Mod HUD regions (Game1.onScreenMenus) so users can snap beside them!
            for (int i = 0; i < _editUiModRects.Count; i++)
            {
                Rectangle ur = _editUiModRects[i];
                if (ur.Width < 16 || ur.Height < 16) continue;
                DrawDashedRectOutline(sb, ur, 2, new Color(200, 140, 255) * 0.42f, 8, 6);
            }

            // Editable Vertical Toolbar preview
            if (_cfg.VerticalToolbar && _verticalToolbar.Bounds.Width > 0)
            {
                _verticalToolbar.Draw(sb, _pixel, _vpH, _cfg.ToolbarOpacity);
                Rectangle tbR = _verticalToolbar.Bounds;
                bool sel = (_editSelected == EditTarget.Toolbar);
                bool peer = (_snappedPeerTarget == EditTarget.Toolbar);
                Color tbAccent = sel ? new Color(255, 224, 96) : (peer ? new Color(69, 230, 255) : new Color(72, 210, 235) * 0.78f);
                DrawRectOutline(sb, tbR, sel || peer ? 4 : 2, tbAccent);
                string tbTag = $"{_cfg.ToolbarColumns}C {(int)Math.Round(_cfg.ToolbarSize * 100)}%";
                var tagR = new Rectangle(tbR.X, tbR.Y + 4, tbR.Width, Math.Max(22, _vpH / 30));
                sb.Draw(_pixel, tagR, Color.Black * 0.62f);
                _bridge?.DrawCenteredString(sb, _pixel, tbTag, tagR, Color.White, Math.Max(1, _vpH / 320));
                if (sel)
                {
                    int hs = Math.Max(26, _vpH / 32);
                    int hx = _cfg.ToolbarSide == 1 ? tbR.Left : tbR.Right - hs;
                    var hRect = new Rectangle(hx, tbR.Bottom - hs, hs, hs);
                    DrawStardewPixelButton(sb, hRect, "+", new Color(224, 174, 62), new Color(255, 234, 150), new Color(96, 56, 20), Color.White, 1, 2);
                }
            }

            // Standard Mobile controls
            if (_cfg.Mode != MobileControlMode.TapToMove)
            {
                if (IsInvisibleBarMode)
                {
                    DrawEditableRectBox(sb, _invJoyRect, "JOYSTICK", new Color(10, 132, 255), _editSelected == EditTarget.Joy, _snappedPeerTarget == EditTarget.Joy);
                    DrawEditableRectBox(sb, _invToolRect, "USE", new Color(255, 159, 10), _editSelected == EditTarget.Tool, _snappedPeerTarget == EditTarget.Tool);
                    DrawEditableRectBox(sb, _invActRect, "ACT", new Color(48, 209, 88), _editSelected == EditTarget.Act, _snappedPeerTarget == EditTarget.Act);
                }
                else
                {
                    DrawEditableCircleBox(sb, _visJoyCenter, _visJoyRadius, "JOY", new Color(10, 132, 255), _editSelected == EditTarget.Joy, _snappedPeerTarget == EditTarget.Joy);
                    DrawEditableCircleBox(sb, _visToolRect.Center.ToVector2(), _visToolRect.Width * 0.5f, "USE", new Color(255, 159, 10), _editSelected == EditTarget.Tool, _snappedPeerTarget == EditTarget.Tool);
                    DrawEditableCircleBox(sb, _visActRect.Center.ToVector2(), _visActRect.Width * 0.5f, "ACT", new Color(48, 209, 88), _editSelected == EditTarget.Act, _snappedPeerTarget == EditTarget.Act);
                }
            }

            // User Custom PC Key Buttons (WYSIWYG Rect / Square / Circle + Magnetic Peer Glow + Selected-Only Outer Resize Handle!)
            for (int i = 0; i < _cfg.CustomKeys.Count; i++)
            {
                var btn = _cfg.CustomKeys[i];
                bool sel = (_editSelected == EditTarget.CustomKey && _editSelectedCustomId == btn.Id);
                bool peer = _snappedPeerCustomIds.Contains(btn.Id);
                DrawEditableCustomKey(sb, btn, sel, peer);
            }

            // Draggable & resizable top utility bar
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
                        DrawMinimalPill(sb, _btnSaveRect, "SAVE", false);
                    if (!_btnKeyRect.IsEmpty)
                        DrawMinimalPill(sb, _btnKeyRect, "KEY", false);
                    if (!_btnEmoteRect.IsEmpty)
                        PixelUi.DrawPixelSmileyButton(sb, _pixel, _btnEmoteRect, false, _vpH);
                    if (!_btnCtlModeRect.IsEmpty)
                        DrawMinimalPill(sb, _btnCtlModeRect, "CTL", false);
                    if (!_btnChatRect.IsEmpty)
                        DrawMinimalPill(sb, _btnChatRect, "CHAT", false);
                    if (!_btnHideGuiRect.IsEmpty)
                        DrawMinimalPill(sb, _btnHideGuiRect, "HIDE", false);
                    if (!_btnEditRect.IsEmpty)
                        DrawMinimalPill(sb, _btnEditRect, "EDIT", false);
                }
                if (!_btnCollapseRect.IsEmpty)
                    DrawMinimalPill(sb, _btnCollapseRect, _topBarCollapsed ? ">" : "<", false);
                bool tbSel = (_editSelected == EditTarget.TopBar);
                bool tbPeer = (_snappedPeerTarget == EditTarget.TopBar);
                Color tbBorder = tbSel ? new Color(255, 224, 110) : (tbPeer ? new Color(69, 230, 255) : new Color(228, 198, 150) * 0.72f);
                PixelUi.DrawPixelTileTarget(sb, _pixel, _topBarGroupRect, tbBorder, 0.05f);
                if (tbSel)
                    DrawOuterResizeHandle(sb, _topBarGroupRect);
            }

            // Glowing Magnetic Snap Guides, Dock Gap Badges & Live Dimensions Pill
            DrawSnapGuides(sb);

            // Movable / Top<->Bottom flippable UI-Mod-compatible Native Stardew Primary Toolbar
            PixelUi.DrawNativeDialogBox(sb, _pixel, _editToolbarRect, 0.96f, drawShadow: true);
            float tbScale = Math.Clamp(_vpH / 960f, 0.64f, 1.18f);
            string moveLbl = (_editBarNormY < 0.45f) ? GardenLang.L("Down", "Xuống") : GardenLang.L("Up", "Lên");
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _editBarMoveBtnRect, moveLbl, new Color(226, 240, 255), tbScale, _vpH, drawShadow: false);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _editAddKeyBtnRect, GardenLang.L("+Key", "+Phím"), new Color(244, 232, 255), tbScale, _vpH, drawShadow: false);
            Color magTint = _cfg.LayoutMagnet ? new Color(196, 248, 255) : (Color.White * 0.65f);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _editMagnetBtnRect, GardenLang.L("MAG", "Hút"), magTint, tbScale, _vpH, drawShadow: false);
            bool canUndo = _editUndoStack.Count > 0;
            Color undoTint = canUndo ? new Color(255, 246, 214) : (Color.White * 0.48f);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _editUndoBtnRect, GardenLang.L("Undo", "Hoàn"), undoTint, tbScale, _vpH, drawShadow: false);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _editResetBtnRect, "Reset", Color.White, tbScale, _vpH, drawShadow: false);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _editCancelBtnRect, GardenLang.L("Cancel", "Hủy"), new Color(255, 236, 224), tbScale, _vpH, drawShadow: false);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _editSaveBtnRect, GardenLang.L("Save", "Lưu"), new Color(224, 255, 222), tbScale, _vpH, drawShadow: false);

            // Contextual Selected-Element Inspector Bar (Micro-Nudge, Size Step, Shape Lock, Match All, Tidy Align, Delete)
            if (_editSelected != EditTarget.None && !_editInspectorRect.IsEmpty)
                DrawEditInspectorBar(sb);

            // Rapid Multi-Add PC Key Picker Modal
            if (_keyPickerOpen)
                DrawKeyPickerModal(sb);
        }

        private void DrawEditableCustomKey(SpriteBatch sb, CustomKeyButton btn, bool selected, bool snappedPeer)
        {
            Rectangle r = GetCustomKeyRect(btn);
            int fontSize = Math.Max(1, Math.Min(r.Height / 18, r.Width / Math.Max(1, btn.Label.Length * 9)));
            fontSize = Math.Clamp(fontSize, 1, Math.Max(2, _vpH / 180));
            PixelUi.DrawCustomKeyButton(sb, _pixel, _bridge, r, btn.Label, btn.Shape, selected, _vpH, fontSize, 1.0f);

            if (snappedPeer && !selected)
            {
                Color glow = new Color(69, 230, 255);
                if (btn.Shape == 2)
                {
                    DrawRing(sb, new Vector2(r.Center.X, r.Center.Y), r.Width * 0.5f + 3f, glow * 0.90f);
                }
                else
                {
                    DrawRectOutline(sb, new Rectangle(r.X - 2, r.Y - 2, r.Width + 4, r.Height + 4), 3, glow * 0.90f);
                }
            }

            if (selected)
            {
                Color selGold = new Color(255, 226, 98);
                if (btn.Shape == 2)
                {
                    DrawRing(sb, new Vector2(r.Center.X, r.Center.Y), r.Width * 0.5f + 4f, selGold);
                }
                else
                {
                    var hl = new Rectangle(r.X - 3, r.Y - 3, r.Width + 6, r.Height + 6);
                    DrawRectOutline(sb, hl, 3, selGold);
                    PixelUi.DrawPixelTileTarget(sb, _pixel, hl, selGold, 0.04f);
                }
                DrawOuterResizeHandle(sb, r);
            }
            else if (!snappedPeer)
            {
                // Subtle frame for unselected keys so every button is clearly identifiable without clutter
                if (btn.Shape == 2)
                    DrawRing(sb, new Vector2(r.Center.X, r.Center.Y), r.Width * 0.5f + 1f, Color.White * 0.28f);
                else
                    DrawRectOutline(sb, r, 1, Color.White * 0.26f);
            }
        }

        private void DrawOuterResizeHandle(SpriteBatch sb, Rectangle r)
        {
            int px = Math.Max(1, PixelUi.Step(_vpH) / 2);
            int g = Math.Clamp(Math.Max(24, _vpH / 30), 22, 34);
            // Centered exactly at (r.Right + 4, r.Bottom + 4) to match HitSelectedResizeHandle!
            int hx = Math.Clamp(r.Right + 4 - g / 2, 2, Math.Max(2, _vpW - g - 2));
            int hy = Math.Clamp(r.Bottom + 4 - g / 2, 2, Math.Max(2, _vpH - g - 2));
            var gripRect = new Rectangle(hx, hy, g, g);
            DrawStardewPixelButton(sb, gripRect, "+", new Color(230, 178, 56), new Color(255, 236, 158), new Color(96, 56, 20), Color.White, Math.Max(1, _vpH / 320), px);
        }

        private void DrawSnapGuides(SpriteBatch sb)
        {
            // 1. Glowing alignment & docking laser guides
            for (int i = 0; i < _activeSnapGuides.Count; i++)
            {
                SnapGuide g = _activeSnapGuides[i];
                Color col = g.Kind switch
                {
                    SnapGuideKind.PeerAlign => new Color(69, 230, 255),
                    SnapGuideKind.PeerDock => new Color(92, 232, 144),
                    SnapGuideKind.UiModEdge => new Color(200, 140, 255),
                    _ => new Color(255, 216, 77)
                };
                if (g.Vertical)
                {
                    int x = (int)Math.Round(g.Pos);
                    int y0 = Math.Clamp((int)Math.Floor(g.SpanStart), 0, _vpH);
                    int y1 = Math.Clamp((int)Math.Ceiling(g.SpanEnd), 0, _vpH);
                    int h = Math.Max(2, y1 - y0);
                    sb.Draw(_pixel, new Rectangle(x - 2, y0, 5, h), col * 0.28f);
                    sb.Draw(_pixel, new Rectangle(x, y0, 2, h), col * 0.96f);
                }
                else
                {
                    int y = (int)Math.Round(g.Pos);
                    int x0 = Math.Clamp((int)Math.Floor(g.SpanStart), 0, _vpW);
                    int x1 = Math.Clamp((int)Math.Ceiling(g.SpanEnd), 0, _vpW);
                    int w = Math.Max(2, x1 - x0);
                    sb.Draw(_pixel, new Rectangle(x0, y - 2, w, 5), col * 0.28f);
                    sb.Draw(_pixel, new Rectangle(x0, y, w, 2), col * 0.96f);
                }
            }

            // 2. Peer-dock distance badges (e.g. "10px")
            Color mint = new Color(92, 232, 144);
            for (int i = 0; i < _activeSnapGaps.Count; i++)
            {
                SnapGapBadge gb = _activeSnapGaps[i];
                Rectangle gr = gb.GapRect;
                if (gb.Horizontal)
                {
                    int cy = gr.Center.Y;
                    sb.Draw(_pixel, new Rectangle(gr.X, cy - 1, Math.Max(2, gr.Width), 2), mint * 0.92f);
                    sb.Draw(_pixel, new Rectangle(gr.X, cy - 6, 2, 12), mint * 0.92f);
                    sb.Draw(_pixel, new Rectangle(gr.Right - 2, cy - 6, 2, 12), mint * 0.92f);
                }
                else
                {
                    int cx = gr.Center.X;
                    sb.Draw(_pixel, new Rectangle(cx - 1, gr.Y, 2, Math.Max(2, gr.Height)), mint * 0.92f);
                    sb.Draw(_pixel, new Rectangle(cx - 6, gr.Y, 12, 2), mint * 0.92f);
                    sb.Draw(_pixel, new Rectangle(cx - 6, gr.Bottom - 2, 12, 2), mint * 0.92f);
                }
                if (!string.IsNullOrEmpty(gb.Text))
                {
                    int bw = Math.Max(34, gb.Text.Length * 9 + 10);
                    int bh = Math.Max(18, _vpH / 44);
                    int bx = Math.Clamp(gr.Center.X - bw / 2, 4, Math.Max(4, _vpW - bw - 4));
                    int by = Math.Clamp(gr.Center.Y - bh / 2, 4, Math.Max(4, _vpH - bh - 4));
                    var pill = new Rectangle(bx, by, bw, bh);
                    sb.Draw(_pixel, pill, new Color(16, 24, 20) * 0.86f);
                    DrawRectOutline(sb, pill, 1, mint * 0.90f);
                    _bridge?.DrawCenteredString(sb, _pixel, gb.Text, pill, mint, 1);
                }
            }

            // 3. Floating live position / size pill above active control while dragging/resizing
            if (!string.IsNullOrEmpty(_editLiveBadgeText) && !_editLiveBadgeAnchor.IsEmpty)
            {
                int bh = Math.Max(24, _vpH / 34);
                int bw = Math.Max(68, _editLiveBadgeText.Length * 10 + 18);
                int bx = Math.Clamp(_editLiveBadgeAnchor.Center.X - bw / 2, Math.Max(6, _safeLeftPx + 4), Math.Max(6, _vpW - _safeRightPx - bw - 6));
                int by = _editLiveBadgeAnchor.Y - bh - 10;
                if (by < Math.Max(8, _safeTopPx + 6))
                    by = Math.Min(_vpH - bh - 8, _editLiveBadgeAnchor.Bottom + 12);
                var badgeR = new Rectangle(bx, by, bw, bh);
                sb.Draw(_pixel, badgeR, new Color(18, 22, 30) * 0.88f);
                DrawRectOutline(sb, badgeR, 2, new Color(255, 224, 102) * 0.92f);
                _bridge?.DrawCenteredString(sb, _pixel, _editLiveBadgeText, badgeR, new Color(255, 246, 210), Math.Max(1, _vpH / 340));
            }
        }

        private void DrawEditInspectorBar(SpriteBatch sb)
        {
            PixelUi.DrawNativeDialogBox(sb, _pixel, _editInspectorRect, 0.96f, drawShadow: true);

            float fScale = Math.Clamp(_vpH / 980f, 0.60f, 1.12f);
            int smallFs = Math.Max(1, _vpH / 340);

            // Selected item summary badge
            string selTitle = _editSelected switch
            {
                EditTarget.Joy => "JOY",
                EditTarget.Tool => "USE",
                EditTarget.Act => "ACT",
                EditTarget.TopBar => "HUD",
                EditTarget.Toolbar => "BAR",
                EditTarget.CustomKey => FindCustomKeyById(_editSelectedCustomId)?.Label ?? "KEY",
                _ => ""
            };
            string selDim = "";
            if (_editSelected == EditTarget.CustomKey)
            {
                var cb = FindCustomKeyById(_editSelectedCustomId);
                if (cb != null)
                {
                    Rectangle cr = GetCustomKeyRect(cb);
                    selDim = $"{cr.Width}x{cr.Height}";
                }
            }
            else if (_editSelected == EditTarget.TopBar) selDim = $"{(int)Math.Round(_cfg.HudScale * 100)}%";
            else if (_editSelected == EditTarget.Toolbar) selDim = $"{(int)Math.Round(_cfg.ToolbarSize * 100)}%";
            else
            {
                Rectangle er = GetEditRect(_editSelected);
                if (!er.IsEmpty) selDim = $"{er.Width}x{er.Height}";
            }

            PixelUi.DrawNativeSubBox(sb, _pixel, _inspLabelRect, new Color(246, 232, 204), 0.94f);
            string fullInfo = string.IsNullOrEmpty(selDim) ? selTitle : $"{selTitle} {selDim}";
            DrawCenteredGameText(sb, _pixel, _bridge, fullInfo, _inspLabelRect, Game1.textColor, fScale * 0.92f, smallFs);

            // Micro-nudge D-pad buttons (< ^ v >) + Size step (- / +)
            Color nudgeTint = new Color(240, 244, 255);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _inspLeftRect, "<", nudgeTint, fScale, _vpH, drawShadow: false);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _inspUpRect, "^", nudgeTint, fScale, _vpH, drawShadow: false);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _inspDownRect, "v", nudgeTint, fScale, _vpH, drawShadow: false);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _inspRightRect, ">", nudgeTint, fScale, _vpH, drawShadow: false);

            Color sizeTint = new Color(255, 244, 218);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _inspMinusRect, "-", sizeTint, fScale, _vpH, drawShadow: false);
            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _inspPlusRect, "+", sizeTint, fScale, _vpH, drawShadow: false);

            if (_editSelected == EditTarget.CustomKey)
            {
                var cb = FindCustomKeyById(_editSelectedCustomId);
                int sh = cb != null ? cb.Shape : 0;
                string shapeLbl = sh switch
                {
                    1 => GardenLang.L("Sq", "Vuông"),
                    2 => GardenLang.L("Circ", "Tròn"),
                    _ => GardenLang.L("Rect", "CN")
                };
                Color shapeTint = sh == 2 ? new Color(224, 248, 255) : (sh == 1 ? new Color(236, 255, 230) : new Color(248, 238, 255));
                if (!_inspShapeRect.IsEmpty)
                    PixelUi.DrawNativeButton(sb, _pixel, _bridge, _inspShapeRect, shapeLbl, shapeTint, fScale, _vpH, drawShadow: false);

                if (!_inspMatchRect.IsEmpty)
                {
                    string mLbl = _cfg.CustomKeys.Count >= 2 ? GardenLang.L("=ALL", "Đều") : "1:1";
                    PixelUi.DrawNativeButton(sb, _pixel, _bridge, _inspMatchRect, mLbl, new Color(230, 244, 255), fScale, _vpH, drawShadow: false);
                }

                if (!_inspTidyRect.IsEmpty)
                {
                    PixelUi.DrawNativeButton(sb, _pixel, _bridge, _inspTidyRect, GardenLang.L("Align", "Xếp"), new Color(226, 255, 242), fScale, _vpH, drawShadow: false);
                }

                if (!_inspDelRect.IsEmpty)
                {
                    PixelUi.DrawNativeButton(sb, _pixel, _bridge, _inspDelRect, GardenLang.L("Del", "Xóa"), new Color(255, 224, 220), fScale, _vpH, drawShadow: false);
                }
            }
            else if (_editSelected == EditTarget.Toolbar && !_inspFlipSideRect.IsEmpty)
            {
                string sideLbl = _cfg.ToolbarSide == 1 ? GardenLang.L("Left", "Trái") : GardenLang.L("Right", "Phải");
                PixelUi.DrawNativeButton(sb, _pixel, _bridge, _inspFlipSideRect, sideLbl, new Color(228, 244, 255), fScale, _vpH, drawShadow: false);
            }
        }

        private void DrawKeyPickerModal(SpriteBatch sb)
        {
            sb.Draw(_pixel, new Rectangle(0, 0, _vpW, _vpH), Color.Black * 0.46f);
            PixelUi.DrawNativeDialogBox(sb, _pixel, _pickerPanelRect, 1f, drawShadow: true);

            float fBase = Math.Clamp(_vpH / 840f, 0.70f, 1.30f);
            int titleFs = Math.Max(2, _vpH / 260);
            int rightReserve = Math.Max(140, (_pickerPanelRect.Right - _pickerDoneRect.Left) + 18);
            var hdrRect = new Rectangle(_pickerPanelRect.X + 18, _pickerPanelRect.Y + 8, Math.Max(120, _pickerPanelRect.Width - rightReserve - 24), Math.Max(34, _vpH / 16));
            string hdrText = !string.IsNullOrEmpty(_pickerStatusText)
                ? _pickerStatusText
                : GardenLang.L($"Tap PC Keys to Add ({_cfg.CustomKeys.Count}/16)", $"Chạm phím PC để thêm ({_cfg.CustomKeys.Count}/16)");
            DrawCenteredGameText(sb, _pixel, _bridge, hdrText, hdrRect, Game1.textColor, fBase * 0.92f, titleFs);

            PixelUi.DrawNativeButton(sb, _pixel, _bridge, _pickerDoneRect, GardenLang.L("Done", "Xong"), new Color(224, 255, 222), fBase * 0.88f, _vpH, drawShadow: false);
            PixelUi.DrawNativeCloseX(sb, _pickerCloseRect, 1f);

            int cellFs = Math.Max(1, _vpH / 300);
            for (int k = 0; k < PcKeyCatalog.Length; k++)
            {
                Rectangle cell = GetKeyPickerCellRect(k);
                int kc = (int)PcKeyCatalog[k].Key;
                bool alreadyAdded = false;
                for (int j = 0; j < _cfg.CustomKeys.Count; j++)
                {
                    if (_cfg.CustomKeys[j].KeyCode == kc) { alreadyAdded = true; break; }
                }
                PixelUi.DrawPixelPill(sb, _pixel, _bridge, cell, PcKeyCatalog[k].Label,
                    alreadyAdded ? PixelRole.Action : ((k < 12) ? PixelRole.Tool : PixelRole.CustomKey),
                    alreadyAdded, _vpH, cellFs, 0.98f);
                if (alreadyAdded)
                {
                    DrawRectOutline(sb, cell, 2, new Color(92, 232, 144));
                }
            }
        }

        private Rectangle GetKeyPickerCellRect(int index)
        {
            const int cols = 12;
            int rows = (PcKeyCatalog.Length + cols - 1) / cols;
            int padX = Math.Max(14, _pickerPanelRect.Width / 50);
            int topOffset = Math.Max(56, _pickerPanelRect.Height / 8);
            int padB = Math.Max(14, _pickerPanelRect.Height / 28);
            int gap = Math.Max(6, _pickerPanelRect.Width / 120);

            int availW = _pickerPanelRect.Width - padX * 2 - gap * (cols - 1);
            int availH = _pickerPanelRect.Height - topOffset - padB - gap * (rows - 1);
            int cw = Math.Max(24, availW / cols);
            int ch = Math.Max(24, availH / rows);

            int r = index / cols;
            int c = index % cols;
            return new Rectangle(_pickerPanelRect.X + padX + c * (cw + gap), _pickerPanelRect.Y + topOffset + r * (ch + gap), cw, ch);
        }

        private void DrawDashedRectOutline(SpriteBatch sb, Rectangle r, int t, Color c, int dashLen, int gapLen)
        {
            int step = Math.Max(2, dashLen + gapLen);
            for (int x = r.X; x < r.Right; x += step)
            {
                int w = Math.Min(dashLen, r.Right - x);
                sb.Draw(_pixel, new Rectangle(x, r.Y, w, t), c);
                sb.Draw(_pixel, new Rectangle(x, r.Bottom - t, w, t), c);
            }
            for (int y = r.Y; y < r.Bottom; y += step)
            {
                int h = Math.Min(dashLen, r.Bottom - y);
                sb.Draw(_pixel, new Rectangle(r.X, y, t, h), c);
                sb.Draw(_pixel, new Rectangle(r.Right - t, y, t, h), c);
            }
        }

        private void DrawEditableRectBox(SpriteBatch sb, Rectangle r, string label, Color accent, bool selected, bool snappedPeer = false)
        {
            int px = PixelUi.Step(_vpH);
            Color border = selected ? new Color(255, 232, 128) : (snappedPeer ? new Color(69, 230, 255) : accent * 0.88f);
            sb.Draw(_pixel, r, accent * (selected ? 0.26f : 0.14f));
            PixelUi.DrawPixelTileTarget(sb, _pixel, r, border, 0.04f);
            DrawRectOutline(sb, r, selected || snappedPeer ? Math.Max(2, px) : px, border * (selected || snappedPeer ? 0.92f : 0.55f));

            int fs = Math.Max(1, Math.Min(r.Height / 18, Math.Max(2, _vpH / 240)));
            _bridge?.DrawCenteredString(sb, _pixel, label, r, Color.White, fs);

            if (selected)
                DrawOuterResizeHandle(sb, r);
        }

        private void DrawEditableCircleBox(SpriteBatch sb, Vector2 center, float radius, string label, Color accent, bool selected, bool snappedPeer = false)
        {
            int d = (int)(radius * 2f);
            var box = new Rectangle((int)(center.X - radius), (int)(center.Y - radius), d, d);
            PixelUi.DrawPixelMedallion(sb, _pixel, _bridge, box, label, selected ? PixelRole.Active : PixelRole.Neutral, selected, _vpH);
            Color ringCol = selected ? new Color(255, 232, 128) : (snappedPeer ? new Color(69, 230, 255) : accent * 0.85f);
            if (selected || snappedPeer)
                DrawRing(sb, center, radius + 3f, ringCol);
            else
                PixelUi.DrawPixelTileTarget(sb, _pixel, box, ringCol, 0.03f);

            if (selected)
                DrawOuterResizeHandle(sb, box);
        }

        private void DrawToolbarActionButton(SpriteBatch sb, Rectangle r, string text, Color tint, int fontSize)
        {
            int px = PixelUi.Step(_vpH);
            Color hi = new Color(Math.Min(255, tint.R + 42), Math.Min(255, tint.G + 42), Math.Min(255, tint.B + 42));
            Color lo = new Color(Math.Max(0, tint.R - 46), Math.Max(0, tint.G - 46), Math.Max(0, tint.B - 46));
            DrawStardewPixelButton(sb, r, text, tint * 0.92f, hi * 0.90f, lo * 0.90f, Color.White, fontSize, px);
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
            _visJoyRadius = Math.Clamp(unit * _cfg.VisJoyR * s, 48f, unit * 0.25f);
            _activeJoyRadius = IsInvisibleBarMode ? Math.Clamp(unit * 0.115f * s, 48f, unit * 0.20f) : _visJoyRadius;
            float jPad = _visJoyRadius + 10f;
            _visJoyCenter = new Vector2(
                Math.Clamp(_cfg.VisJoyX * _vpW, jPad, Math.Max(jPad, _vpW - jPad)),
                Math.Clamp(_cfg.VisJoyY * _vpH, jPad, Math.Max(jPad, _vpH - jPad)));

            int toolD = (int)Math.Clamp(unit * _cfg.VisToolR * 2f * s, 56f, unit * 0.34f);
            int actD = (int)Math.Clamp(unit * _cfg.VisActR * 2f * s, 56f, unit * 0.34f);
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
            int pillH = (int)Math.Clamp(unit * 0.056f * hudScale, 22f, unit * 0.115f);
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
            int spw = Math.Clamp((int)(_vpW * 0.68f), 420, _vpW - 40);
            int sph = Math.Clamp((int)(_vpH * 0.76f), 280, _vpH - 32);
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

            // 4. Movable / Top<->Bottom flippable Edit Layout toolbar (Move/Flip + +Key / MAG / Undo / Reset / Cancel / Save)
            int ebH = (int)Math.Clamp(unit * 0.062f, 34f, unit * 0.084f);
            int ebW = (int)(ebH * 1.82f);
            int ebShortW = (int)(ebH * 1.62f);
            int ebMoveW = (int)(ebH * 1.52f);
            int ebGap = Math.Max(5, ebH / 7);
            int pad = Math.Max(7, ebH / 5);
            int totalW = ebMoveW + ebShortW * 2 + ebW * 4 + ebGap * 6 + pad * 2;
            int maxAvailW = Math.Max(280, _vpW - _safeLeftPx - _safeRightPx - 16);
            if (totalW > maxAvailW)
            {
                float sc = maxAvailW / (float)totalW;
                ebW = Math.Max(42, (int)(ebW * sc));
                ebShortW = Math.Max(38, (int)(ebShortW * sc));
                ebMoveW = Math.Max(38, (int)(ebMoveW * sc));
                ebGap = Math.Max(3, (int)(ebGap * sc));
                pad = Math.Max(4, (int)(pad * sc));
                totalW = ebMoveW + ebShortW * 2 + ebW * 4 + ebGap * 6 + pad * 2;
            }
            int totalH = ebH + pad * 2;
            int minTbX = Math.Max(6, _safeLeftPx + 4);
            int maxTbX = Math.Max(minTbX, _vpW - totalW - Math.Max(6, _safeRightPx + 4));
            int tbX = Math.Clamp((int)Math.Round(_editBarNormX * _vpW - totalW * 0.5f), minTbX, maxTbX);
            int tbY = Math.Clamp((int)Math.Round(_editBarNormY * _vpH), Math.Max(6, _safeTopPx + 4), Math.Max(6, _vpH - _safeBottomPx - totalH - 6));

            _editToolbarRect = new Rectangle(tbX, tbY, totalW, totalH);
            int bx = tbX + pad;
            _editBarMoveBtnRect = new Rectangle(bx, tbY + pad, ebMoveW, ebH); bx += ebMoveW + ebGap;
            _editAddKeyBtnRect  = new Rectangle(bx, tbY + pad, ebW, ebH); bx += ebW + ebGap;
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

                int ih = (int)Math.Clamp(unit * 0.056f, 32f, unit * 0.076f);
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

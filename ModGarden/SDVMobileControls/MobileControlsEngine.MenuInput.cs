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
    internal sealed partial class MobileControlsEngine
    {
        private static bool _geodePendingReturnHeld;
        private static Point _geodePendingReturnUi;
        private static readonly FieldInfo NumberSelectionBoxField =
            typeof(NumberSelectionMenu).GetField("numberSelectedBox", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo NumberSelectionCurrentValueField =
            typeof(NumberSelectionMenu).GetField("currentValue", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo NumberSelectionMinValueField =
            typeof(NumberSelectionMenu).GetField("minValue", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo NumberSelectionMaxValueField =
            typeof(NumberSelectionMenu).GetField("maxValue", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo NumberSelectionMessageField =
            typeof(NumberSelectionMenu).GetField("message", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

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
            if (topMenu is NumberSelectionMenu nsm)
            {
                try
                {
                    if (NumberSelectionMessageField?.GetValue(nsm) is string message && !string.IsNullOrWhiteSpace(message))
                        return message;
                }
                catch { }
                return GardenLang.L("Enter Number", "Nhập số");
            }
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

            if (target == null && topMenu is NumberSelectionMenu nsm)
            {
                try
                {
                    if (NumberSelectionBoxField?.GetValue(nsm) is TextBox box)
                    {
                        box.SelectMe();
                        if (Game1.keyboardDispatcher != null) Game1.keyboardDispatcher.Subscriber = box;
                        target = box;
                    }
                }
                catch { }
            }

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
                    try
                    {
                        if (GetTopmostMenu(Game1.activeClickableMenu) is NumberSelectionMenu nsm &&
                            ReferenceEquals(tb, NumberSelectionBoxField?.GetValue(nsm)) &&
                            NumberSelectionMinValueField?.GetValue(nsm) is int minValue &&
                            NumberSelectionMaxValueField?.GetValue(nsm) is int maxValue)
                        {
                            // Vanilla update() parses Text, but OK reads the cached value and only clamps on its first click.
                            // Sync both now so the next OK tap confirms the native result, even before another update().
                            int.TryParse(tb.Text, out int value);
                            value = Math.Max(minValue, Math.Min(maxValue, value));
                            NumberSelectionCurrentValueField?.SetValue(nsm, value);
                            tb.Text = value.ToString();
                        }
                    }
                    catch { }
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

        private bool TryTapNumberSelectionTextBox(object pad, PadBridge br, NumberSelectionMenu nsm, Point uiPt)
        {
            if (nsm == null) return false;
            try
            {
                if (NumberSelectionBoxField?.GetValue(nsm) is not TextBox box)
                    return false;
                // Keep the expanded target clear of the adjacent decrement/increment buttons.
                if (nsm.leftButton?.containsPoint(uiPt.X, uiPt.Y) == true ||
                    nsm.rightButton?.containsPoint(uiPt.X, uiPt.Y) == true)
                    return false;
                Rectangle bounds = new Rectangle(box.X - 16, box.Y - 16, box.Width + 32, box.Height + 32);
                if (!bounds.Contains(uiPt)) return false;

                box.SelectMe();
                if (Game1.keyboardDispatcher != null) Game1.keyboardDispatcher.Subscriber = box;
                try { Game1.playSound("smallSelect"); } catch { }
                TriggerKeyboardSmart(pad, br, box, nsm);
                return true;
            }
            catch { }
            return false;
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

        private void PollAutoKeyboard(object pad, PadBridge br, IClickableMenu topMenu = null)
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
                // Match PollNativeKeyboardResult's monotonic clock; game time can pause while the keyboard is open.
                double nowSec = Environment.TickCount64 / 1000.0;
                // Retry rapid field switches after the keyboard cooldown.
                if (nowSec - _lastAutoKbSec < 0.45)
                    return;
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
                    var d = Game1.createItemDebris(mwi.heldItem, Game1.player.getStandingPosition(), Game1.player.FacingDirection, Game1.currentLocation);
                    if (d != null && Game1.player != null)
                        d.DroppedByPlayerID.Value = Game1.player.UniqueMultiplayerID;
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
                        {
                            if (gm.waitingForServerResponse)
                            {
                                // M14b fix: Golden Coconut (O)791 sets waitingForServerResponse=true; defer returning heldItem until server/animation clears!
                                _geodePendingReturnHeld = true;
                                _geodePendingReturnUi = ui;
                            }
                            else
                            {
                                TryReturnHeldItemToInventoryMenu(gm, ui);
                            }
                        }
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
                    if (fom.heldItem != null && fom.pieceHolders != null)
                    {
                        string qid = fom.heldItem.QualifiedItemId;
                        int pieceIdx = FieldOfficeMenu.getPieceIndexForDonationItem(qid);
                        if (pieceIdx >= 0)
                        {
                            int[] candidates = qid == "(O)823"
                                ? new[] { 0, 2 }
                                : (qid == "(O)826" ? new[] { 7, 6 } : new[] { pieceIdx });
                            for (int i = 0; i < candidates.Length && fom.heldItem != null; i++)
                            {
                                int c = candidates[i];
                                if (c < 0 || c >= fom.pieceHolders.Count) continue;
                                var holder = fom.pieceHolders[c];
                                if (holder != null && holder.item == null)
                                {
                                    fom.receiveLeftClick(holder.bounds.Center.X, holder.bounds.Center.Y, true);
                                    if (holder.item != null)
                                        break;
                                }
                            }
                        }
                    }
                    // Never leave non-fossil, already-donated, or leftover stacked items stuck on cursor
                    if (fom.heldItem != null)
                    {
                        fom.receiveLeftClick(ui.X, ui.Y, false);
                        if (fom.heldItem != null && Game1.player != null && Game1.player.addItemToInventoryBool(fom.heldItem))
                            fom.heldItem = null;
                    }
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
                        var d = Game1.createItemDebris(jnm.heldItem, Game1.player.getStandingPosition(), Game1.player.FacingDirection, Game1.currentLocation);
                        if (d != null && Game1.player != null)
                            d.DroppedByPlayerID.Value = Game1.player.UniqueMultiplayerID;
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

        private ItemGrabMenu _grabOwner;
        private Delegate _bagFilter, _grabFilter;
        private bool _grabProbe, _grabFollowup, _grabGesture, _grabModal;

        private bool TrackGrabOverlay(ItemGrabMenu menu)
        {
            if (!ReferenceEquals(menu, _grabOwner))
            {
                _grabOwner = menu;
                _bagFilter = _grabFilter = null;
                _grabProbe = _grabFollowup = _grabGesture = _grabModal = false;
            }
            if (menu == null)
                return false;

            // Modal overlays can temporarily disable both grids. Compare callbacks
            // without running arbitrary filters or testing individual items.
            _grabModal = (_grabProbe || _grabModal) && !Equals(_bagFilter, menu.inventory?.highlightMethod)
                && !Equals(_grabFilter, menu.ItemsToGrabMenu?.highlightMethod);
            if (_grabProbe)
            {
                // TrueUpdate and ButtonPressed precede the pad hook. Only the next
                // sample can report suppression of our synthetic down edge.
                _grabProbe = false;
                try
                {
                    var input = Game1.input;
                    var suppressed = input?.GetType().GetMethod("IsSuppressed", new[] { typeof(SButton) });
                    // Suppression alone only warrants one follow-up, not a permanent mode.
                    _grabFollowup = !_grabModal && suppressed?.Invoke(input, new object[] { SButton.MouseLeft }) is true;
                }
                catch { _grabFollowup = false; }
            }
            return _grabModal || _grabFollowup || Game1.keyboardDispatcher?.Subscriber != null;
        }

        private static bool HitsGrabControl(ItemGrabMenu menu, Point point)
        {
            bool Hit(ClickableComponent c) => c != null && c.visible && c.bounds.Contains(point);
            return Hit(menu.okButton) || Hit(menu.upperRightCloseButton) || Hit(menu.trashCan)
                || Hit(menu.fillStacksButton) || Hit(menu.organizeButton) || Hit(menu.colorPickerToggleButton)
                || Hit(menu.specialButton) || Hit(menu.junimoNoteIcon) || (menu.shippingBin && Hit(menu.lastShippedHolder))
                || (menu.chestColorPicker?.visible == true && menu.chestColorPicker.isWithinBounds(point.X, point.Y))
                || menu.ItemsToGrabMenu?.inventory?.Exists(Hit) == true
                || menu.inventory?.inventory?.Exists(Hit) == true
                || menu.allClickableComponents?.Exists(Hit) == true;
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
                TrackGrabOverlay(null);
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
            bool grabOverlay = TrackGrabOverlay(topMenu as ItemGrabMenu);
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
            PollAutoKeyboard(pad, br, topMenu);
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

            // M14b fix: Finish deferred GeodeMenu held-item return once Golden Coconut server response completes!
            if (_geodePendingReturnHeld)
            {
                if (topMenu is GeodeMenu gmPend)
                {
                    if (!gmPend.waitingForServerResponse)
                    {
                        _geodePendingReturnHeld = false;
                        if (gmPend.heldItem != null)
                        {
                            try { TryReturnHeldItemToInventoryMenu(gmPend, _geodePendingReturnUi); } catch { }
                        }
                    }
                }
                else
                {
                    _geodePendingReturnHeld = false;
                }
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
            // H22c fix: Holding Shift/Ctrl on finger 1 MUST still let finger 2 tap items/buttons in the menu!
            if (allowCustomKeys)
            {
                bool customConsumed = ProcessCustomKeyTouches(pad, br, touches, nowSec);
                if (customConsumed)
                {
                    int otherCount = 0;
                    for (int i = 0; i < touches.Count; i++)
                    {
                        if (!IsTouchOwnedByCustomButton(touches[i].Id))
                            otherCount++;
                    }
                    if (otherCount == 0)
                    {
                        ResetMenuTapState();
                        ApplyToPad(pad, Vector2.Zero, false, false, false);
                        return true;
                    }
                    var filtered = new TouchLocation[otherCount];
                    int fi = 0;
                    for (int i = 0; i < touches.Count; i++)
                    {
                        if (!IsTouchOwnedByCustomButton(touches[i].Id))
                            filtered[fi++] = touches[i];
                    }
                    touches = new TouchCollection(filtered);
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
            if (_menuTapTouchId < 0)
                _grabGesture = grabOverlay;
            if (_cfg.MobileShopAndDrag && !_grabGesture)
            {
                if (_invShop.Update(topMenu, touches, _fnRawToVp, _fnVpToUi, _fnUiToVp, _vpW, _vpH, nowSec))
                {
                    ResetMenuTapState();
                    NeutralizeMenuPad(pad);
                    return true;
                }
            }
            else if (!_cfg.MobileShopAndDrag && !_invShop.IsPopupOpen)
            {
                _invShop.Reset();
            }

            _menuPadNeutralized = false;
            int grabWheel = 0;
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
                                if (_grabGesture)
                                    grabWheel += wheel;
                                else
                                    try { topMenu.receiveScrollWheelAction(wheel); } catch { }
                            }
                        }
                        else if (totalDist < 16f && (nowSec - _menuTapStartSec) >= 0.45 && !_grabGesture && CanLongPressRightClick(topMenu))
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
                        else if (!_grabGesture && topMenu is ItemGrabMenu grabBtn && TryClickExpandedChestSideButton(grabBtn, ui))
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
                        else if (topMenu is NumberSelectionMenu nsmTap && TryTapNumberSelectionTextBox(pad, br, nsmTap, ui))
                        {
                            // Reopen the number keyboard on every textbox tap, including after Cancel or Done.
                        }
                        else if (_cfg.SafeDialogueAndTooltip && topMenu is DialogueBox db && db.isQuestion && !db.transitioning && db.safetyTimer <= 0 && db.responseCC != null && db.responseCC.Count > 0 && TrySafeDialogueResponseTap(db, ui))
                        {
                            // 1st tap highlights choice, 2nd tap confirms cleanly (prevents Heart Event mis-taps!)
                        }
                        else if (TryRescueUnchosenSkillProfessionTap(topMenu, ui))
                        {
                            // 1-tap recovery on SkillsPage when a Level 5/10 profession bar has name == "-1" (#GL-LTQ82M)!
                        }
                        else if ((topMenu is GameMenu gmModTap && ShouldRouteGameMenuTapToSmapiMouse(gmModTap, ui))
                            || (topMenu is ItemGrabMenu grabTap && (_grabGesture || !HitsGrabControl(grabTap, ui))))
                        {
                            // Send a real mouse edge only. SMAPI suppression decides whether
                            // vanilla also sees the click during its normal input processing.
                            _junimoHoverMenu = null;
                            _junimoHoveredSlot = null;
                            _dlgHoverMenu = null;
                            _dlgHoveredIdx = -1;
                            _hasCarpenterPreview = false;
                            Point clickRaw = ViewportToRaw(vp);
                            _lastMenuMouseRaw = clickRaw;
                            _gameMenuModClickRawPos = clickRaw;
                            if (topMenu is ItemGrabMenu chest)
                            {
                                // Snapshot immediately before dispatch so pagination or a previous
                                // inventory refresh cannot be mistaken for opening an overlay.
                                _grabProbe = !_grabGesture;
                                if (_grabProbe)
                                {
                                    _bagFilter = chest.inventory?.highlightMethod;
                                    _grabFilter = chest.ItemsToGrabMenu?.highlightMethod;
                                }
                                _grabFollowup = false;
                                _gameMenuModClickPulseFrames = 0;
                            }
                            else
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
            EnsureBridge(pad)?.ApplyInputWithMouse(pad, Vector2.Zero, false, false, false, _lastMenuMouseRaw, false, false, _rawW, _rawH, grabWheel);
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

            int tabStripBottom = gm.yPositionOnScreen + 64;
            if (gm.tabs != null && gm.tabs.Count > 0)
            {
                int maxTabBottom = int.MinValue;
                for (int t = 0; t < gm.tabs.Count; t++)
                {
                    var tab = gm.tabs[t];
                    if (tab != null && tab.bounds.Height > 0 && tab.bounds.Bottom > maxTabBottom)
                        maxTabBottom = tab.bounds.Bottom;
                }
                if (maxTabBottom > int.MinValue)
                    tabStripBottom = maxTabBottom;
            }

            for (int i = 0; i < touches.Count; i++)
            {
                Point ui = ViewportToUi(MapRawToViewport(touches[i].Position));
                // Keep top tab strip & upper-right close button on vanilla GameMenu; route page interior to 3rd-party mouse bridge!
                if (gm.upperRightCloseButton != null && gm.upperRightCloseButton.containsPoint(ui.X, ui.Y))
                    continue;
                bool onTab = false;
                if (gm.tabs != null)
                {
                    for (int t = 0; t < gm.tabs.Count; t++)
                    {
                        var tab = gm.tabs[t];
                        if (tab != null && tab.containsPoint(ui.X, ui.Y))
                        {
                            onTab = true;
                            break;
                        }
                    }
                }
                if (onTab)
                    continue;
                if (ui.Y >= tabStripBottom)
                    return true;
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
        /// Vertical Swipe Scroll (real MouseState.ScrollWheelValue delta for Game1 &amp; SMAPI MouseWheelScrolled), and Long-Press Right-Click!
        /// </summary>
        private void UpdateThirdPartyModMenu(object pad, IClickableMenu modMenu, TouchCollection touches, double nowSec)
        {
            Point? outPos = _lastMenuMouseRaw;
            bool outLeft = false;
            bool outRight = false;
            int outScrollWheelDelta = 0;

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
                        while (Math.Abs(_menuTapAccumY) >= step)
                        {
                            int wheel = _menuTapAccumY > 0 ? 120 : -120;
                            _menuTapAccumY -= Math.Sign(_menuTapAccumY) * step;
                            outScrollWheelDelta += wheel;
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
            EnsureBridge(pad)?.ApplyInputWithMouse(pad, Vector2.Zero, false, false, false, outPos, outLeft, outRight, _rawW, _rawH, outScrollWheelDelta);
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
            // Never expand vanilla side-button hitboxes on modded/Harmony-patched chests (e.g. Better Chests, Chests Anywhere, Expanded Storage)
            // so mod buttons placed adjacent to Fill Stacks / Organize / Color Picker are never stolen!
            if (MobileInventoryShopHelper.IsChestMenuModdedOrPatched(grab))
                return false;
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
            // Never hijack a tap that lands directly inside any other visible clickable component!
            if (grab.allClickableComponents != null)
            {
                for (int i = 0; i < grab.allClickableComponents.Count; i++)
                {
                    var cc = grab.allClickableComponents[i];
                    if (cc == null || !cc.visible || cc.bounds.Width <= 0 || cc.bounds.Height <= 0) continue;
                    if (!cc.bounds.Contains(ui)) continue;
                    bool isTargetBtn = false;
                    for (int b = 0; b < btns.Length; b++)
                    {
                        if (ReferenceEquals(btns[b], cc))
                        {
                            isTargetBtn = true;
                            break;
                        }
                    }
                    if (!isTargetBtn)
                        return false;
                }
            }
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
                int bw = GardenLang.ClampInt((int)(_vpW * 0.42f), 260, _vpW - 40);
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

    }
}

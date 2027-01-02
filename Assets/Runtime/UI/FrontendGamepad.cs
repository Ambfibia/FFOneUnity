using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.DualShock;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class FrontendController
    {
        FFOne.Creation.CharacterCreationController padCreator;
        VisualElement padScope, padControl, padFocusFrame;
        readonly List<VisualElement> padChoices = new();
        Vector2 padDirection;
        float padNextMove, padNextSubmit;
        Button padMissionTracker;
        double padMissionSubmitTime;
        bool padOwnsFocus, sendingPadEvent;
        string padControlName;
        GameplayUiController.PadCursor menuCursor;
        bool menuCursorActive;
        Vector2 menuCursorPosition;
        PadQuantity heldQuantity;
        PlayStationLightBar lightBar;

        internal static Color ControllerColor(int guide, int? nanoStyle) => nanoStyle switch
        {
            0 => Color.blue,
            1 => Color.red,
            2 => Color.yellow,
            _ => guide switch
            {
                1 => new Color(1, .32f, 0),
                2 => new Color(0, .65f, 1),
                3 => new Color(.6f, 0, 1),
                4 => Color.green,
                _ => Color.white
            }
        };

        void ClearLightBar()
        {
            lightBar?.Clear();
            lightBar = null;
        }

        void UpdateLightBar()
        {
            var pad = DualShockGamepad.current;
            if (lightBar?.Pad != pad) ClearLightBar();
            if (pad == null || !pad.added || !pad.enabled || !Application.isFocused) return;
            int guide = SelectedCharacter?.Guide ?? 5;
            int? style = null;
            if (gameplayState?.Snapshot is { IsActive: true } state)
            {
                guide = state.Guide;
                if (SelectedCharacter?.Uid == state.CharacterUid) SelectedCharacter.Guide = guide;
                if ((uint)state.ActiveNanoSlot < state.NanoSlots.Count)
                    style = state.NanoStyle(state.NanoSlots[state.ActiveNanoSlot]);
            }
            var options = settings?.Visible == true ? preferences.Draft : preferences?.Committed;
            float brightness = ((int?)options?["input"]?["light_bar"] ?? 100) * .01f;
            lightBar ??= new PlayStationLightBar(pad, Time.unscaledTime);
            lightBar.Apply(ControllerColor(guide, style) * brightness, Time.unscaledTime);
        }

        void HideMenuCursor()
        {
            menuCursorActive = false;
            if (menuCursor != null) menuCursor.RemoveFromHierarchy();
        }

        bool NavigateMenuCursor(Gamepad pad, VisualElement scope, float scrollAxis, bool submit, bool quickUse, bool moveItem)
        {
            // The stick click switches between the established button navigation and a freely positioned cursor.
            if (pad.leftStickButton.wasPressedThisFrame)
            {
                if (menuCursorActive) { HideMenuCursor(); return true; }
                menuCursorActive = true;
                menuCursor ??= new GameplayUiController.PadCursor();
                Root.Add(menuCursor);
                menuCursorPosition = Root.WorldToLocal(padControl != null && scope.Contains(padControl) && VisiblePadElement(padControl)
                    ? padControl.worldBound.center : scope.worldBound.center);
            }
            if (!menuCursorActive) return false;
            if (pad.dpad.ReadValue().sqrMagnitude > .3f) { HideMenuCursor(); return false; }
            gameplayUi?.HidePadMapCursor();
            var stick = pad.leftStick.ReadValue();
            menuCursorPosition += new Vector2(stick.x, -stick.y) * (Mathf.Max(240, Root.contentRect.height) * Time.unscaledDeltaTime);
            menuCursorPosition.x = Mathf.Clamp(menuCursorPosition.x, 0, Root.contentRect.width - 1);
            menuCursorPosition.y = Mathf.Clamp(menuCursorPosition.y, 0, Root.contentRect.height - 1);
            menuCursor.SetCenter(menuCursorPosition);
            var point = Root.LocalToWorld(menuCursorPosition);
            var hit = Root.panel.Pick(point);
            if (scope == gameplayUi?.Windows.View && gameplayUi.Windows.Current == GameplayWindow.Map)
                gameplayUi.HoverPadMapMarker(hit, point);
            VisualElement button = hit as Button ?? hit?.GetFirstAncestorOfType<Button>();
            button ??= hit as Slider ?? hit?.GetFirstAncestorOfType<Slider>();
            button ??= hit as DropdownField ?? hit?.GetFirstAncestorOfType<DropdownField>();
            var field = hit as TextField ?? hit?.GetFirstAncestorOfType<TextField>();
            if (field?.userData is PadQuantity) button = field;
            if (!AdjustPadQuantity(scope, button, scrollAxis) && hit != null && scope.Contains(hit))
                ScrollWithGamepad(hit as ScrollView ?? hit.GetFirstAncestorOfType<ScrollView>(), scrollAxis);
            if (button != null && scope.Contains(button) && VisiblePadElement(button))
            {
                if (button != padControl || padFocusFrame?.parent == null) SelectPadControl(button);
            }
            else { HidePadFocus(); padControl = null; }
            if (pad.buttonWest.wasPressedThisFrame)
            {
                if (hit != null && scope.Contains(hit)) RightClickPadControl(hit, point);
            }
            else if (quickUse) QuickUsePadControl(padControl);
            else if (moveItem) gameplayUi.MovePadItem(padControl);
            else if (submit) SubmitPadControl(padControl);
            padOwnsFocus = true; padScope = scope;
            return true;
        }

        bool AdjustPadQuantity(VisualElement scope, VisualElement control, float axis)
        {
            // A quantity dialog has one value, even while the keypad or OK has focus.
            var quantity = gameplayUi?.PromptQuantity ?? (control as TextField)?.userData as PadQuantity;
            if (quantity != null && (!scope.Contains(quantity.Field) || !VisiblePadElement(quantity.Field))) quantity = null;
            if (heldQuantity != quantity) ResetPadQuantity();
            heldQuantity = quantity;
            quantity?.Tick(axis, Time.unscaledTime);
            return quantity != null;
        }

        void ResetPadQuantity()
        {
            heldQuantity?.Tick(0, Time.unscaledTime);
            heldQuantity = null;
        }

        void ScrollWithGamepad(ScrollView scroll, float amount)
        {
            if (scroll == null || Mathf.Abs(amount) <= .32f) return;
            scroll.scrollOffset += Vector2.down * (amount * Mathf.Max(240, scroll.contentViewport.worldBound.height) * Time.unscaledDeltaTime);
        }

        VisualElement GamepadScope()
        {
            if (settings?.ActiveDialog is VisualElement dialog) return dialog;
            var layers = UiLayers.For(Root);
            foreach (var layer in new[] { UiLayer.Settings, UiLayer.Dialog, UiLayer.Guide })
            {
                var host = layers.Host(layer);
                for (int i = host.childCount - 1; i >= 0; i--)
                    if (VisiblePadElement(host[i]) && host[i].Query<Button>().ToList().Any(VisiblePadElement)) return host[i];
            }
            if (networkWorld && networkWorld.AimingLauncher) return null;
            if (padCreator && padCreator.IsOpen) return padCreator.GamepadView;
            if (VisiblePadElement(gameplayUi?.NanoRewardActions)) return gameplayUi.NanoRewardActions;
            if (gameplayUi?.Windows.Current == GameplayWindow.NanoCom)
                return gameplayUi.QuickChatMenu ?? gameplayUi.Windows.View.parent;
            if (gameplayUi?.Windows.View != null) return gameplayUi.ActiveBarberPalette ?? gameplayUi.ActiveInventoryDetail ?? gameplayUi.Windows.View;
            if (tutorial) return tutorial.GamepadWindow;
            if (networkWorld) return null;
            if (modal != null && VisiblePadElement(modal)) return modal;
            if (showingSelection && VisiblePadElement(selectionRoot)) return selectionRoot;
            return Root;
        }

        static bool VisiblePadElement(VisualElement element)
        {
            if (element?.panel == null || !element.enabledInHierarchy || !(element.worldBound.width > 0 && element.worldBound.height > 0)) return false;
            for (var node = element; node != null; node = node.parent)
                if (node.resolvedStyle.display == DisplayStyle.None || node.resolvedStyle.visibility == Visibility.Hidden) return false;
            return true;
        }

        static bool PadClose(VisualElement element) => element.GetClasses().Any(c => c.EndsWith("-close", StringComparison.Ordinal) || c.Contains("-close-"));
        void HidePadFocus()
        {
            padMissionTracker = null;
            if (padFocusFrame?.parent == null) return;
            if (padFocusFrame.parent != padControl)
                padFocusFrame.parent.UnregisterCallback<GeometryChangedEvent>(PadRowResized);
            padFocusFrame.RemoveFromHierarchy();
        }

        void ReleasePadFocus()
        {
            ResetPadQuantity();
            gameplayUi?.CancelPadItemMove();
            gameplayUi?.HidePadMapCursor();
            HideMenuCursor();
            if (padOwnsFocus && padControl is Button or DropdownField && padControl.focusController?.focusedElement == padControl)
                padControl.parent?.Focus();
            padOwnsFocus = false;
            padDirection = Vector2.zero;
            HidePadFocus();
        }

        void SelectPadControl(VisualElement element)
        {
            if (element == null) return;
            HidePadFocus();
            padControl = element; padControlName = element.name;
            padFocusFrame ??= new VisualElement { name = "gamepad-focus-frame", pickingMode = PickingMode.Ignore };
            padFocusFrame.AddToClassList("ff-pad-focus");
            // The journal paints the mission artwork above its select button.
            var frameHost = element.ClassListContains("ff-select-mission") ? MissionRow(element) : element;
            frameHost.hierarchy.Add(padFocusFrame);
            if (frameHost != element) frameHost.RegisterCallback<GeometryChangedEvent>(PadRowResized);
            element.Focus();
            RevealPadControl(element);
        }

        void PadRowResized(GeometryChangedEvent evt)
        {
            // A mission expands on submit. Wait for the ScrollView to update its range too.
            padFocusFrame.schedule.Execute(RevealSelectedRow);
        }

        void RevealSelectedRow()
        {
            if (padOwnsFocus && padControl?.panel != null) RevealPadControl(padControl);
        }

        static VisualElement MissionRow(VisualElement control)
        {
            for (var node = control.parent; node != null; node = node.parent)
                if (node.ClassListContains("ff-mission-row")) return node;
            return control;
        }

        static void RevealPadControl(VisualElement element)
        {
            var row = element.ClassListContains("ff-select-mission") || element.ClassListContains("ff-track-mission")
                ? MissionRow(element) : element;
            for (var scroll = row.GetFirstAncestorOfType<ScrollView>(); scroll != null; scroll = scroll.GetFirstAncestorOfType<ScrollView>())
            {
                // ScrollTo would keep a deferred target and undo manual right-stick scrolling.
                var viewport = scroll.contentViewport;
                var first = viewport.WorldToLocal(row.worldBound.min);
                var last = viewport.WorldToLocal(row.worldBound.max);
                var area = viewport.contentRect;
                if (!(area.width > 0 && area.height > 0)) continue;
                float x = scroll.mode == ScrollViewMode.Vertical ? 0 : RevealOffset(first.x, last.x, area.xMin, area.xMax);
                float y = scroll.mode == ScrollViewMode.Horizontal ? 0 : RevealOffset(first.y, last.y, area.yMin, area.yMax);
                if (x != 0 || y != 0) scroll.scrollOffset += new Vector2(x, y);
            }
        }

        static float RevealOffset(float first, float last, float min, float max)
        {
            // Round outward: the content transform is snapped to pixels at fractional UI scales.
            if (first < min || last - first > max - min) return Mathf.Floor(first - min);
            return last > max ? Mathf.Ceil(last - max) : 0;
        }

        VisualElement PadSubmitTarget(VisualElement element)
        {
            var previous = padMissionTracker;
            padMissionTracker = null;
            if (!element.ClassListContains("ff-select-mission") ||
                element.userData is not Button tracker || !tracker.enabledInHierarchy) return element;

            // The first press expands the row. Send a second press to its normal
            // tracking button so the journal still waits for server confirmation.
            double now = Time.unscaledTimeAsDouble;
            if (previous == tracker && now - padMissionSubmitTime <= InputSystem.settings.multiTapDelayTime &&
                MissionRow(element).ClassListContains("ff-mission-row--selected")) return tracker;
            padMissionTracker = tracker;
            padMissionSubmitTime = now;
            return element;
        }

        void QuickUsePadControl(VisualElement element)
        {
            if (gameplayUi.Windows.Current == GameplayWindow.Service && element?.ClassListContains("vendor-row") == true)
                SubmitPadControl(element);
            else gameplayUi.QuickUsePadItem(element);
        }

        void RightClickPadControl(VisualElement target, Vector2 point)
        {
            if (target?.panel == null || !target.enabledInHierarchy ||
                target.panel.GetCapturingElement(PointerId.mousePointerId) != null) return;
            if (networkWorld) networkWorld.ConsumeHudInput();
            if (tutorial) tutorial.ConsumeHudInput();
            // Some controls act on press, others (chests and quick sales) on captured release.
            var input = new Event { type = EventType.MouseDown, button = 1, mousePosition = point, clickCount = 1 };
            sendingPadEvent = true;
            try
            {
                using var down = PointerDownEvent.GetPooled(input);
                down.target = target;
                target.SendEvent(down);
                input.type = EventType.MouseUp;
                using var up = PointerUpEvent.GetPooled(input);
                up.target = target;
                target.SendEvent(up);
            }
            finally { sendingPadEvent = false; }
        }

        void SubmitPadControl(VisualElement element)
        {
            if (element == null || !element.enabledInHierarchy) return;
            element = PadSubmitTarget(element);
            // A submit handler can close the window and release the input gate
            // before the motor reads the same South press as Jump.
            if (networkWorld) networkWorld.ConsumeHudInput();
            if (tutorial) tutorial.ConsumeHudInput();
            if (element is Slider slider)
            {
                slider.ToggleInClassList(SettingsWindow.EditingSlider);
                slider.Focus();
                return;
            }
            if (element is DropdownField dropdown && dropdown.choices.Count > 0)
            {
                // Native popup navigation is disabled while our gamepad owns menu focus.
                dropdown.index = (dropdown.index + 1) % dropdown.choices.Count;
                return;
            }
            using var evt = NavigationSubmitEvent.GetPooled();
            evt.target = element;
            element.SendEvent(evt);
        }

        void MovePadControl(Vector2 dir)
        {
            Vector2 center = padControl.worldBound.center;
            VisualElement best = null; float bestScore = float.PositiveInfinity;
            foreach (var candidate in padChoices)
            {
                if (candidate == padControl) continue;
                Vector2 offset = candidate.worldBound.center - center;
                float forward = Vector2.Dot(offset, dir);
                if (forward <= 1) continue;
                float lateral = Mathf.Abs(offset.x * dir.y - offset.y * dir.x);
                float score = forward + lateral * 3 + lateral * lateral / forward;
                if (score < bestScore) { best = candidate; bestScore = score; }
            }
            if (best != null) SelectPadControl(best);
        }

        bool ControlPadPreview(VisualElement scope, Vector2 stick)
        {
            bool barber = gameplayUi?.Windows.Current == GameplayWindow.Barber && scope == gameplayUi.Windows.View;
            bool creating = padCreator && padCreator.EditingAppearance && padCreator.GamepadView == scope;
            bool selecting = showingSelection && scope == selectionRoot;
            if (!barber && !creating && !selecting) return false;

            if (stick.x != 0 && (!selecting || SelectedCharacter != null))
                RotatePreview?.Invoke(-stick.x * 100 * Time.unscaledDeltaTime);
            if (!selecting && rosterPreview && stick.y != 0)
                rosterPreview.Zoom(-stick.y * .4f * Time.unscaledDeltaTime);
            return true;
        }

        VisualElement InitialPadControl(VisualElement scope, bool newScope)
        {
            // Switching mail folders rebuilds the entire window, including the tab we just submitted.
            if (newScope && padControl?.ClassListContains("mail-folder-tab") == true)
            {
                var folder = padChoices.FirstOrDefault(b => b.ClassListContains("mail-tab-selected"));
                if (folder != null) return folder;
            }
            if (gameplayUi?.Windows.Current == GameplayWindow.NanoCom && scope == gameplayUi.Windows.View.parent)
            {
                var action = NanoComPadAction(padChoices, false);
                if (action != null) return action;
            }
            if (!newScope && !string.IsNullOrEmpty(padControlName))
            {
                var previous = padChoices.FirstOrDefault(b => b.name == padControlName);
                if (previous != null) return previous;
            }
            if (showingSelection && scope == selectionRoot)
            {
                var slot = slotButtons.FirstOrDefault(b => padChoices.Contains(b));
                if (slot != null) return slot;
            }

            // Never make the trash button the default action on an item card.
            return padChoices.FirstOrDefault(b => b.ClassListContains("ff-pad-default"))
                ?? padChoices.FirstOrDefault(b => b.ClassListContains("ff-pad-quantity"))
                ?? padChoices.FirstOrDefault(b => b.ClassListContains("inventory-detail-action"))
                ?? padChoices.FirstOrDefault(b => b.ClassListContains("inventory-detail-close"))
                ?? padChoices.FirstOrDefault(b => b.ClassListContains("transport-route-row") || b.ClassListContains("vendor-row") ||
                    b.ClassListContains("ff-select-mission") || b.ClassListContains("mission-primary"))
                ?? padChoices.FirstOrDefault(b => b.ClassListContains("npc-service-action") || b.ClassListContains("tutorial-npc-mission-button") ||
                    b.ClassListContains("mentor-card-toggle") || b.ClassListContains("inventory-item-button") || b.ClassListContains("inventory-nano-card"))
                ?? padChoices.FirstOrDefault(b => !PadClose(b)) ?? padChoices[0];
        }

        internal static VisualElement NanoComPadAction(IEnumerable<VisualElement> choices, bool left, VisualElement current = null)
        {
            var buttons = choices.Where(element => element.parent?.ClassListContains("nanocom-actions") == true &&
                element.parent.ClassListContains("nanocom-shortcuts") == left);
            if (current != null && buttons.Contains(current)) return current;
            // The nearest button to the left shortcuts is often Quit.
            // Re-enter the main column at its normal default instead.
            if (left && current != null) return buttons.OrderBy(button =>
                Mathf.Abs(button.worldBound.center.y - current.worldBound.center.y)).FirstOrDefault();
            return buttons.FirstOrDefault(button => button.ClassListContains("nanocom-action-map")) ?? buttons.FirstOrDefault();
        }

        static readonly string[] TabRoles =
        {
            "option-tab", "database-tab", "ff-admin-tab", "vendor-tab", "mail-folder-tab",
            "inventory-tab", "journal-tab", "creation-name-tab-button"
        };

        bool SwitchPadTab(VisualElement scope, int step)
        {
            if (settings?.BlocksTabNavigation == true) return false;
            foreach (string role in TabRoles)
            {
                var tabs = scope.Query<Button>(className: role).ToList().Where(VisiblePadElement)
                    .OrderBy(tab => tab.worldBound.center.x).ToList();
                if (tabs.Count < 2) continue;
                int current = tabs.FindIndex(tab => tab.ClassListContains("selected") || tab.ClassListContains("retro-on") ||
                    tab.ClassListContains("ff-admin-current") || tab.ClassListContains("mail-tab-selected") ||
                    tab.ClassListContains("inventory-tab-selected") || tab.ClassListContains("vendor-tab-selected"));
                if (current < 0) current = Mathf.Max(0, tabs.FindIndex(tab => tab == padControl));
                padScope = scope;
                padOwnsFocus = true;
                int next = (current + step + tabs.Count) % tabs.Count;
                var bag = GameplayUiController.EmbeddedBagTarget(scope, out var cabinet);
                if (cabinet != null && padControl != null && cabinet.Contains(padControl))
                    next = step > 0 ? 0 : tabs.Count - 1;
                else if (step > 0 && next == 0 && VisiblePadElement(bag))
                {
                    // Enter the bag without activating the item under the new focus.
                    SelectPadControl(bag);
                    return true;
                }
                var target = tabs[next];
                SelectPadControl(target);
                SubmitPadControl(target);
                if (role == "vendor-tab" && scope.Q<Button>(className: "vendor-row") is { enabledInHierarchy: true } row)
                    SelectPadControl(row);
                return true;
            }
            return false;
        }

        void TickGamepadNavigation()
        {
            if (settings?.CapturingBinding == true) return;
            var gamepad = Gamepad.current;
            if (gamepad == null || busy)
            {
                if (padOwnsFocus) ReleasePadFocus();
                return;
            }
            if (Root.focusController?.focusedElement is Slider editing && editing.ClassListContains(SettingsWindow.EditingSlider) &&
                VisiblePadElement(editing) && gamepad.dpad.x.ReadValue() != 0) return;
            var look = gamepad.rightStick.ReadValue();
            Vector2 raw = gamepad.dpad.ReadValue();
            if (raw.sqrMagnitude == 0) raw = gamepad.leftStick.ReadValue();
            Vector2 dir = Mathf.Max(Mathf.Abs(raw.x), Mathf.Abs(raw.y)) < .55f ? Vector2.zero :
                Mathf.Abs(raw.x) > Mathf.Abs(raw.y) ? new Vector2(Mathf.Sign(raw.x), 0) : new Vector2(0, -Mathf.Sign(raw.y));
            bool south = gamepad.buttonSouth.wasPressedThisFrame && (!networkWorld || !networkWorld.HudConsumedInput);
            bool rightClick = gamepad.buttonWest.wasPressedThisFrame;
            bool quickUse = gamepad.leftTrigger.wasPressedThisFrame &&
                gameplayUi?.Windows.Current is GameplayWindow.Inventory or GameplayWindow.Nanos or GameplayWindow.Service;
            bool moveItem = gamepad.buttonNorth.wasPressedThisFrame && gameplayUi?.PadInventoryOpen == true;
            bool back = gamepad.buttonEast.wasPressedThisFrame;
            bool shoulders = gamepad.leftShoulder.wasPressedThisFrame || gamepad.rightShoulder.wasPressedThisFrame;
            bool openedMenu = gameplayUi?.Windows.Current == GameplayWindow.NanoCom && gamepad.startButton.wasPressedThisFrame;
            if (openedMenu) { padScope = null; padOwnsFocus = true; }
            if (gameplayUi?.WindowChangedThisFrame == true) return;
            bool input = openedMenu || raw != Vector2.zero || look != Vector2.zero || south || rightClick || quickUse || moveItem || back || shoulders || gamepad.leftStickButton.wasPressedThisFrame;
            if (Mouse.current?.delta.ReadValue().sqrMagnitude > 4 && !input)
                ReleasePadFocus();
            if (!padOwnsFocus && !input) { padDirection = Vector2.zero; return; }
            var scope = GamepadScope();
            bool newScope = padScope != scope;
            if (newScope || south || rightClick || quickUse) gameplayUi?.CancelPadItemMove();
            if (moveItem && (scope != gameplayUi.Windows.View || south)) moveItem = false;
            if (newScope)
            {
                ResetPadQuantity();
                HideMenuCursor();
                HidePadFocus();
                gameplayUi?.HidePadMapCursor();
                padDirection = Vector2.zero;
            }
            if (scope == null) { padControl = padScope = null; return; }
            if (back)
            {
                if (networkWorld) networkWorld.ConsumeHudInput();
                if (tutorial) tutorial.ConsumeHudInput();
                if (settings?.Visible == true) settings.GoBack();
                else if (worldMenu != null) CloseWorldMenu();
                else if (modal != null) CloseModal();
                else if (padCreator && padCreator.IsOpen) padCreator.GoBack();
                else gameplayUi?.CloseWindow();
                return;
            }
            bool nanoMenu = gameplayUi?.Windows.Current == GameplayWindow.NanoCom && scope == gameplayUi.Windows.View.parent;
            // The drawer disables its buttons during the opening slide. Do not select a chat control meanwhile.
            if (nanoMenu && !gameplayUi.NanoComDrawerReady) return;
            bool vendorMenu = gameplayUi?.Windows.Current == GameplayWindow.Service && scope == gameplayUi.Windows.View &&
                scope.ClassListContains("vendor-screen");
            bool bankMenu = gameplayUi?.BankInventoryOpen == true && scope == gameplayUi.Windows.View;
            bool switchPanel = shoulders && (nanoMenu || vendorMenu || bankMenu);
            if (shoulders)
            {
                HideMenuCursor();
                if (!nanoMenu && !bankMenu && SwitchPadTab(scope, gamepad.rightShoulder.wasPressedThisFrame ? 1 : -1)) return;
            }
            if (ControlPadPreview(scope, look)) look = Vector2.zero;
            var returning = gameplayUi?.TakeDetailFocus(scope);
            if (returning != null) HideMenuCursor();
            if (NavigateMenuCursor(gamepad, scope, look.y, south, quickUse, moveItem)) return;
            if (scope == gameplayUi?.Windows.View && gameplayUi.NavigateMap(gamepad, Time.unscaledDeltaTime, SubmitPadControl))
            {
                HidePadFocus();
                padOwnsFocus = true; padScope = scope; padControl = null; return;
            }
            bool needsFocus = returning != null || !padOwnsFocus || newScope || padControl == null || !scope.Contains(padControl) || !VisiblePadElement(padControl);
            // Trade keeps the D-pad bound to the offer while the keypad or OK has focus.
            float cashAxis = gameplayUi?.PromptQuantity is { DecimalSteps: true } cash && scope.Contains(cash.Field)
                ? gamepad.dpad.x.ReadValue() : 0;
            if (cashAxis != 0) dir = Vector2.zero;
            bool move = dir != Vector2.zero && (dir != padDirection || Time.unscaledTime >= padNextMove);
            if (needsFocus || move || shoulders)
            {
                padChoices.Clear();
                scope.Query<Button>().ForEach(b => { if (VisiblePadElement(b) && b.focusable) padChoices.Add(b); });
                scope.Query<Slider>(className: "option-slider").ForEach(slider => { if (VisiblePadElement(slider)) padChoices.Add(slider); });
                scope.Query<DropdownField>().ForEach(field => { if (VisiblePadElement(field) && field.focusable) padChoices.Add(field); });
                scope.Query<TextField>(className: "ff-pad-quantity").ForEach(field => { if (VisiblePadElement(field)) padChoices.Add(field); });
                if (padChoices.Count == 0) return;
            }
            padOwnsFocus = true; padScope = scope;
            if (needsFocus)
            {
                SelectPadControl(returning ?? InitialPadControl(scope, newScope));
            }
            if (switchPanel)
            {
                bool left = gamepad.leftShoulder.wasPressedThisFrame;
                if (bankMenu)
                {
                    string role = left ? "ff-bank-slot" : "inventory-bag-slot";
                    if (!padControl.ClassListContains(role)) SelectPadControl(padChoices.Find(b => b.ClassListContains(role)));
                    return;
                }
                var action = vendorMenu ? gameplayUi.VendorPadAction(padChoices, left, padControl)
                    : NanoComPadAction(padChoices, left, padControl);
                if (action != null) SelectPadControl(action);
                return;
            }
            if (move)
            {
                // In a grid the left stick also needs to reach neighbouring columns.
                if (!needsFocus && padControl is TextField { userData: PadQuantity amount } && dir.x != 0 &&
                    (!padControl.ClassListContains("ff-pad-grid-value") || gamepad.dpad.x.ReadValue() != 0))
                    amount.Adjust(dir.x > 0 ? 1 : -1);
                else if (!needsFocus) MovePadControl(dir);
                else padControl?.Focus();
                padNextMove = Time.unscaledTime + (dir == padDirection ? .11f : .32f);
            }
            if (padControl?.panel != null && !ReferenceEquals(padControl, Root.panel.focusController.focusedElement) && padOwnsFocus)
                padControl.Focus();
            padDirection = dir;
            float scrollY = cashAxis != 0 ? cashAxis : look.y;
            if (!AdjustPadQuantity(scope, padControl, scrollY) && Mathf.Abs(scrollY) > .32f)
            {
                var scroll = padControl as ScrollView ?? padControl?.GetFirstAncestorOfType<ScrollView>();
                if (scroll == null || scroll.verticalScroller.highValue <= scroll.verticalScroller.lowValue)
                    scroll = scope.Query<ScrollView>().ToList().FirstOrDefault(s => VisiblePadElement(s) &&
                        s.verticalScroller.highValue > s.verticalScroller.lowValue);
                ScrollWithGamepad(scroll, scrollY);
            }
            bool repeat = padControl != null && padControl.ClassListContains("ff-pad-repeat");
            if (rightClick) RightClickPadControl(padControl, padControl.worldBound.center);
            else if (quickUse) QuickUsePadControl(padControl);
            else if (moveItem) gameplayUi.MovePadItem(padControl);
            else if (south || repeat && gamepad.buttonSouth.isPressed && Time.unscaledTime >= padNextSubmit)
            {
                padNextSubmit = Time.unscaledTime + (south ? .35f : .12f);
                SubmitPadControl(padControl);
            }
        }
    }
}

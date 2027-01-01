using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.DualShock;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Utilities;

namespace FFOne.UI
{
    internal enum GameplayAction
    {
        Up, Down, RightTurn, LeftTurn, Right, Left, Jump,
        NanoBook, Inventory, Journal, Email, WorldMap, Menu, Escape, Option,
        FreeCamera, Fire1, Fire2, NanoCharge, Nano1, Nano2, Nano3, VehicleToggle, WeaponChange, AutoRun,
        CameraUp, CameraDown, CameraLeft, CameraRight, ZoomIn, ZoomOut, CameraFocus, CycleMission, ToggleClock, PhotoMode
    }

    // B doubles as Back. Only suppress that physical button, including when rebound.
    internal struct NanoSummonGuard
    {
        bool inUi;
        double resumeAt;

        internal void Observe(bool uiOpen, double now)
        {
            if (inUi && !uiOpen) resumeAt = now + 1;
            inUi = uiOpen;
        }

        internal bool Blocks(InputControl control, double now) =>
            (inUi || now < resumeAt) && control?.device is Gamepad pad && control == pad.buttonEast;
    }

    internal static class GameplayInput
    {
        static InputActionAsset cachedAsset;
        static InputAction[] actions;
        static readonly HashSet<Gamepad> waitingForNeutral = new();
        static readonly HashSet<Gamepad> reportedState = new();

        static int trackingOwners;

        internal static void TrackGamepads()
        {
            if (++trackingOwners != 1) return;
            waitingForNeutral.Clear();
            reportedState.Clear();
            InputSystem.onDeviceChange -= GamepadChanged;
            InputSystem.onDeviceChange += GamepadChanged;
            InputSystem.onEvent -= GamepadStateReported;
            InputSystem.onEvent += GamepadStateReported;
            InputSystem.onAfterUpdate -= ArmNeutralGamepads;
            InputSystem.onAfterUpdate += ArmNeutralGamepads;
        }

        internal static void StopTrackingGamepads()
        {
            if (trackingOwners == 0 || --trackingOwners != 0) return;
            InputSystem.onDeviceChange -= GamepadChanged;
            InputSystem.onEvent -= GamepadStateReported;
            InputSystem.onAfterUpdate -= ArmNeutralGamepads;
            waitingForNeutral.Clear();
            reportedState.Clear();
        }

        static void GamepadChanged(InputDevice device, InputDeviceChange change)
        {
            if (device is not Gamepad pad) return;
            switch (change)
            {
                case InputDeviceChange.Added:
                case InputDeviceChange.Reconnected:
                case InputDeviceChange.Enabled:
                    reportedState.Remove(pad);
                    waitingForNeutral.Add(pad);
                    break;
                case InputDeviceChange.Removed:
                case InputDeviceChange.Disconnected:
                case InputDeviceChange.Disabled:
                    reportedState.Remove(pad);
                    waitingForNeutral.Remove(pad);
                    break;
            }
        }

        static void GamepadStateReported(InputEventPtr input, InputDevice device)
        {
            if (device is Gamepad pad && waitingForNeutral.Contains(pad) && (input.IsA<StateEvent>() || input.IsA<DeltaStateEvent>()))
                reportedState.Add(pad);
        }

        static void ArmNeutralGamepads()
        {
            if (InputSystem.actions == null) return;
            // The default state immediately after AddDevice is not a hardware report.
            reportedState.RemoveWhere(pad =>
            {
                if (VehiclePedal(pad.rightTrigger) > 0 || VehiclePedal(pad.leftTrigger) > 0) return false;
                for (var id = GameplayAction.Up; id <= GameplayAction.Left; id++)
                    foreach (var control in Action(id).controls)
                        if (control.device == pad && control is ButtonControl button && MovementValue(button) > 0) return false;
                foreach (var control in Action(GameplayAction.AutoRun).controls)
                    if (control.device == pad && control is ButtonControl button && button.isPressed) return false;
                waitingForNeutral.Remove(pad);
                return true;
            });
        }

        internal static InputActionMap Map => InputSystem.actions.FindActionMap("FFOneGameplay", true);

        static InputAction Action(GameplayAction action)
        {
            var asset = InputSystem.actions;
            if (actions == null || asset != cachedAsset)
            {
                var map = Map;
                actions = Enum.GetValues(typeof(GameplayAction)).Cast<GameplayAction>()
                    .Select(id => map.FindAction(id.ToString(), true)).ToArray();
                cachedAsset = asset;
            }
            return actions[(int)action];
        }

        // Relative pointer motion is measured in pixels. A key, button or stick
        // supplies a turn rate, which is integrated once per frame.
        internal static (Vector2 pixels, Vector2 held) CameraAxes(bool readMouse, bool isometric = false)
        {
            Vector2 pixels = default, held = default;
            Read(GameplayAction.CameraRight, Vector2.right);
            Read(GameplayAction.CameraLeft, Vector2.left);
            Read(GameplayAction.CameraUp, Vector2.up);
            Read(GameplayAction.CameraDown, Vector2.down);
            return (pixels, held);

            void Read(GameplayAction action, Vector2 direction)
            {
                var input = Action(action);
                if (!input.enabled) return;
                float rate = 0, motion = 0;
                foreach (var control in input.controls)
                {
                    if (control is not AxisControl axis || !IsAvailable(action, control)) continue;
                    if (control.device is Mouse mouse && control.parent == mouse.delta)
                    {
                        if (readMouse) motion = Mathf.Max(motion, axis.ReadValue());
                        continue;
                    }
                    float value = isometric && control is ButtonControl button && control.parent is StickControl
                        ? MovementValue(button, true) : Mathf.Clamp01(axis.ReadValue());
                    rate = Mathf.Max(rate, value);
                }
                pixels += direction * motion;
                held += direction * rate;
            }
        }

        internal static (Vector2 mouse, Vector2 rate) Look(bool readMouse, float delta, float sensitivity,
            bool invertMouse, float padSensitivity, bool invertPad, out float horizontal)
        {
            var (pixels, held) = CameraAxes(readMouse);
            horizontal = held.x;
            float scale = Mathf.Clamp(padSensitivity, 1, 10) * .2f * delta;
            return (World.LegacyGameplayCameraInput.Look(pixels, sensitivity, invertMouse),
                new Vector2(held.x * 90, held.y * (invertPad ? 60 : -60)) * scale);
        }

        internal static int FocusWheelStep() => Math.Sign(ZoomInput(true).steps);

        internal static float CameraDistance(float distance, float delta, bool allowMouse = true, bool focusLocked = false)
        {
            var (steps, held) = ZoomInput(allowMouse);
            return World.LegacyGameplayCameraInput.Zoom(distance, focusLocked ? 0 : steps, held, delta);
        }

        static (float steps, int held) ZoomInput(bool allowMouse)
        {
            float steps = 0;
            int held = 0;
            Read(GameplayAction.ZoomIn, -1);
            Read(GameplayAction.ZoomOut, 1);
            return (steps, held);

            void Read(GameplayAction action, int direction)
            {
                var input = Action(action);
                if (!input.enabled) return;
                bool pressed = false;
                foreach (var control in input.controls)
                {
                    if (!allowMouse && control.device is Mouse) continue;
                    if (!IsAvailable(action, control)) continue;
                    // Scroll directions are synthetic axes. Buttons and triggers stay held across frames.
                    if (control is AxisControl axis && control.device is Mouse mouse && control.parent == mouse.scroll)
                    {
                        float value = axis.ReadValue();
                        if (value > 0) steps += direction * WheelSteps(value);
                    }
                    else if (control is ButtonControl button && button.isPressed) pressed = true;
                }
                if (pressed) held += direction;
            }
        }

        static float WheelSteps(float value)
        {
            // Mouse.scroll normally reports detents. Windows can also deliver raw
            // WHEEL_DELTA units, including partial detents (15, 30, 60).
#if UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
            if (InputSystem.settings.scrollDeltaBehavior == InputSettings.ScrollDeltaBehavior.KeepPlatformSpecificInputRange)
                return value / 120f;
#endif
            return value >= 15 ? value / 120f : value;
        }

        // The four directions are rebindable independently. Preserve the stick's
        // magnitude below the button press point, including after a reconnect.
        static float MovementValue(ButtonControl button, bool vehicle = false)
        {
            if (button.parent is not StickControl stick) return button.isPressed ? 1f : 0f;
            // Apply one radial dead zone. Independent axis dead zones bend
            // diagonal input towards the nearest cardinal direction.
            var value = stick.ReadValue();
            // Keep the stick's neutral zone, but measure gait against physical
            // travel. The default processor turns an 80% deflection into 84%.
            if (!vehicle && value.sqrMagnitude > 0) value = UnityEngine.Vector2.ClampMagnitude(stick.ReadUnprocessedValue(), 1);
            float axis = button == stick.right ? value.x : button == stick.left ? -value.x :
                button == stick.up ? value.y : -value.y;
            return UnityEngine.Mathf.Max(0, axis);
        }

        // Even a small brake signal overrides keyboard gas. Use the same neutral
        // range when arming a reconnected pad and when reading either pedal.
        static float VehiclePedal(ButtonControl trigger) =>
            UnityEngine.Mathf.InverseLerp(InputSystem.settings.defaultDeadzoneMin, 1, trigger.ReadValue());

        internal static (float side, float forward, bool stick) Movement(bool up = true, bool down = true, bool strafe = true,
            bool vehicle = false, bool isometric = false)
        {
            bool stick = false;
            float side = strafe ? Axis(GameplayAction.Right) - Axis(GameplayAction.Left) : 0;
            float gas = up ? Axis(GameplayAction.Up) : 0;
            float brake = down ? Axis(GameplayAction.Down) : 0;
            if (vehicle && Map.enabled)
            {
                foreach (var pad in Gamepad.all)
                {
                    if (waitingForNeutral.Contains(pad)) continue;
                    gas = UnityEngine.Mathf.Max(gas, VehiclePedal(pad.rightTrigger));
                    brake = UnityEngine.Mathf.Max(brake, VehiclePedal(pad.leftTrigger));
                }
            }
            return (side, vehicle && brake > 0 ? -brake : gas - brake, stick);

            float Axis(GameplayAction action)
            {
                var input = Action(action);
                if (!input.enabled) return 0;
                float value = 0;
                foreach (var control in input.controls)
                {
                    if (!IsAvailable(action, control)) continue;
                    if (control is not ButtonControl button)
                    {
                        if (control is AxisControl axisControl && axisControl.ReadValue() > 0) value = 1;
                        continue;
                    }
                    // Reserve the modified stick for the camera before merging
                    // axes, so a diagonal flick cannot move the player or mask WASD.
                    if (isometric && control.device is Gamepad pad && pad.leftShoulder.isPressed &&
                        button.parent is StickControl) continue;
                    if (vehicle && button.parent is StickControl && (action == GameplayAction.Up || action == GameplayAction.Down))
                        continue;
                    float axis = MovementValue(button, vehicle);
                    if (axis > 0 && button.parent is StickControl) stick = true;
                    value = UnityEngine.Mathf.Max(value, axis);
                }
                return value;
            }
        }

        internal static bool Held(GameplayAction action)
        {
            var input = Action(action);
            if (!input.enabled || !input.IsPressed()) return false;
            if (input.activeControl is { } active && IsAvailable(action, active)) return true;
            foreach (var control in input.controls)
                if (control is ButtonControl { isPressed: true } && IsAvailable(action, control)) return true;
            return false;
        }

        internal static bool ShiftedAction(string name) => name is "ZoomIn" or "ZoomOut" or "AutoRun";
        internal static bool IsFallback(string name) => name is "CycleMission" or "ToggleClock" or "PhotoMode";

        // The shifted defaults share three physical controls. An unrelated custom
        // binding (for example changing autorun to a face button) stays a single press.
        internal static bool PadShortcutAllowed(GameplayAction action, Gamepad pad, InputControl control)
        {
            if (control != pad.leftStickButton && control != pad.dpad.up && control != pad.dpad.down) return true;
            return ShiftedAction(Action(action).name) == pad.leftShoulder.isPressed;
        }

        static bool IsAvailable(GameplayAction action, InputControl control) =>
            control.device is not Gamepad pad ||
            !waitingForNeutral.Contains(pad) && PadShortcutAllowed(action, pad, control);

        // Optional HUD shortcuts yield to an explicit binding on the same
        // physical control, including overrides applied outside the options UI.
        static bool HasBinding(InputControl control)
        {
            foreach (var other in Map.actions)
            {
                if (!other.enabled || IsFallback(other.name) || !other.controls.ContainsReference(control)) continue;
                if (control.device is not Gamepad || !ShiftedAction(other.name)) return true;
            }
            return false;
        }

        enum PressContext { Gameplay, Gamepad, Window, Vehicle }

        internal static bool VehicleActionPressed(GameplayAction action) => ReadPress(action, PressContext.Vehicle);
        internal static bool Pressed(GameplayAction action) => ReadPress(action, PressContext.Gameplay);
        internal static bool PressedOnGamepad(GameplayAction action) => ReadPress(action, PressContext.Gamepad);
        internal static bool WindowShortcut(GameplayAction action) => ReadPress(action, PressContext.Window);
        internal static bool NanoPressed(GameplayAction action, NanoSummonGuard guard, bool withdrawing) =>
            ReadPress(action, PressContext.Gameplay, withdrawing ? default : guard);

        static bool ReadPress(GameplayAction action, PressContext context, NanoSummonGuard guard = default)
        {
            var input = Action(action);
            if (!input.enabled) return false;
            bool pressed = input.WasPressedThisFrame();
            if (!pressed && action != GameplayAction.Inventory) return false;
            // A tap can finish within one update. In that case activeControl is
            // null. A second device may also have pressed the same action.
            foreach (var control in input.controls)
            {
                if (control.device is Gamepad pad)
                {
                    if (!IsAvailable(action, control) || guard.Blocks(control, Time.unscaledTimeAsDouble)) continue;
                    // Select isn't used by window navigation. It still toggles the inventory.
                    if (context == PressContext.Window && control != pad.selectButton) continue;
                    if (context == PressContext.Vehicle && (control == pad.rightTrigger || control == pad.leftTrigger)) continue;
                    if (action == GameplayAction.Inventory && pad is DualSenseGamepadHID dualSense && control == pad.selectButton)
                    {
                        if (dualSense.touchpadButton.wasPressedThisFrame) return true;
                        continue;
                    }
                }
                else if (context == PressContext.Gamepad || context == PressContext.Window && control.device is Mouse) continue;
                if (!pressed || control != input.activeControl && control is not ButtonControl { wasPressedThisFrame: true }) continue;
                if (!IsFallback(input.name) || !HasBinding(control)) return true;
            }
            return false;
        }

        internal static Gamepad ActivePad => Gamepad.current is Gamepad pad && !waitingForNeutral.Contains(pad) ? pad : null;
        internal static bool Released(GameplayAction action)
        {
            var input = Action(action);
            return input.enabled && input.WasReleasedThisFrame();
        }

        internal static void Apply(JObject committed)
        {
            var rows = committed["input"]["bindings"];
            foreach (var action in Map.actions)
            {
                var row = rows[action.name];
                for (int index = 0; index < action.bindings.Count; index++)
                {
                    var binding = action.bindings[index];
                    var saved = (string)row?[binding.name];
                    string path = saved == null ? binding.path : SettingsInputDefaults.ControlPath(saved, binding.name);
                    if (path == binding.effectivePath) continue;
                    if (path == binding.path) action.RemoveBindingOverride(index);
                    else action.ApplyBindingOverride(index, path);
                }
            }
        }
    }
}

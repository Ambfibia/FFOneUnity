using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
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
        FreeCamera, Fire1, Fire2, NanoCharge, Nano1, Nano2, Nano3, VehicleToggle, WeaponChange, AutoRun, CameraUp, CameraDown, CameraLeft, CameraRight, ZoomIn, ZoomOut, CameraFocus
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

        internal static UnityEngine.Vector2 PadLook(float delta, float sensitivity, bool invert, out float horizontal)
        {
            float Axis(GameplayAction action)
            {
                float value = 0;
                foreach (var control in Action(action).controls)
                    if (control is ButtonControl button && control.device is Gamepad && IsAvailable(control))
                        value = UnityEngine.Mathf.Max(value, button.ReadValue());
                return value;
            }
            float scale = UnityEngine.Mathf.Clamp(sensitivity, 1, 10) * .2f * delta;
            horizontal = Axis(GameplayAction.CameraRight) - Axis(GameplayAction.CameraLeft);
            return new UnityEngine.Vector2(horizontal * 90 * scale,
                (Axis(GameplayAction.CameraUp) - Axis(GameplayAction.CameraDown)) * (invert ? 60 : -60) * scale);
        }

        internal static int FocusWheelStep()
        {
            if (Mouse.current == null || !Map.enabled) return 0;
            float scroll = Mouse.current.scroll.y.ReadValue();
            return scroll > 0 ? -1 : scroll < 0 ? 1 : 0;
        }

        internal static float CameraDistance(float distance, float delta, bool allowMouse = true, bool focusLocked = false)
        {
            float steps = 0;
            int held = 0;
            Read(GameplayAction.ZoomIn, -1);
            Read(GameplayAction.ZoomOut, 1);
            return World.LegacyGameplayCameraInput.Zoom(distance, steps, held, delta);

            void Read(GameplayAction action, int direction)
            {
                var input = Action(action);
                if (!input.enabled) return;
                foreach (var control in input.controls)
                {
                    if (!allowMouse && control.device is Mouse) continue;
                    if (!IsAvailable(control) || control.device is Gamepad pad && !PadShortcutAllowed(action, pad, control)) continue;
                    // Scroll directions are synthetic axes. Buttons and triggers stay held across frames.
                    if (control is AxisControl axis && control.device is Mouse mouse && control.parent == mouse.scroll)
                    {
                        if (focusLocked) continue;
                        float value = axis.ReadValue();
                        if (value > 0) steps += direction * WheelSteps(value);
                    }
                    else if (control is ButtonControl button && button.isPressed) held += direction;
                }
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
                    if (control is not ButtonControl button || !IsAvailable(control)) continue;
                    // Reserve the modified stick for the camera before merging
                    // axes, so a diagonal flick cannot move the player or mask WASD.
                    if (isometric && control.device is Gamepad pad && pad.leftShoulder.isPressed &&
                        button.parent is StickControl) continue;
                    if (vehicle && control.device is Gamepad && (action == GameplayAction.Up || action == GameplayAction.Down))
                        continue;
                    float axis = MovementValue(button, vehicle);
                    if (axis > 0 && button.parent is StickControl) stick = true;
                    value = UnityEngine.Mathf.Max(value, axis);
                }
                return value;
            }
        }

        internal static bool VehicleActionPressed(GameplayAction action)
        {
            var input = Action(action);
            if (!input.enabled) return false;
            foreach (var control in input.controls)
            {
                if (control is not ButtonControl button || !button.wasPressedThisFrame || !IsAvailable(control)) continue;
                if (button.device is Gamepad pad && (button == pad.rightTrigger || button == pad.leftTrigger ||
                    !PadShortcutAllowed(action, pad, button))) continue;
                return true;
            }
            return false;
        }

        internal static bool Held(GameplayAction action)
        {
            var input = Action(action);
            if (action > GameplayAction.Left || waitingForNeutral.Count == 0) return input.IsPressed();
            return input.controls.Any(control => IsAvailable(control) && control is ButtonControl button && button.isPressed);
        }

        // The shifted defaults share three physical controls. An unrelated custom
        // binding (for example changing autorun to a face button) stays a single press.
        internal static bool PadShortcutAllowed(GameplayAction action, Gamepad pad, InputControl control)
        {
            if (control != pad.leftStickButton && control != pad.dpad.up && control != pad.dpad.down) return true;
            return action switch
            {
                GameplayAction.ZoomIn or GameplayAction.ZoomOut or GameplayAction.AutoRun => pad.leftShoulder.isPressed,
                GameplayAction.VehicleToggle or GameplayAction.WorldMap or GameplayAction.Email => !pad.leftShoulder.isPressed,
                _ => true
            };
        }

        internal static bool Pressed(GameplayAction action)
        {
            var input = Action(action);
            if (action is not (GameplayAction.AutoRun or GameplayAction.VehicleToggle or GameplayAction.WorldMap
                or GameplayAction.Email or GameplayAction.Inventory)) return input.WasPressedThisFrame();
            if (!input.enabled) return false;
            if (input.activeControl?.device is Mouse && input.WasPressedThisFrame()) return true;
            foreach (var control in input.controls)
            {
                if (!IsAvailable(control) || control is not ButtonControl button) continue;
                if (control.device is Gamepad pad)
                {
                    // Evaluate the modifier on the device that owns the press. Keyboard and
                    // mouse shortcuts remain independent even if a controller is connected.
                    if (!PadShortcutAllowed(action, pad, control)) continue;
                    if (pad is DualSenseGamepadHID dualSense && button == pad.selectButton)
                        button = dualSense.touchpadButton;
                }
                if (button.wasPressedThisFrame) return true;
            }
            return false;
        }

        internal static bool NanoPressed(GameplayAction action, NanoSummonGuard guard, bool withdrawing)
        {
            var input = Action(action);
            if (!input.WasPressedThisFrame()) return false;
            double now = UnityEngine.Time.unscaledTimeAsDouble;
            if (withdrawing || input.activeControl is { } active && IsAvailable(active) && !guard.Blocks(active, now))
                return true;
            // A tap can finish within one frame. Also check for a keyboard press
            // in the same frame as the blocked gamepad control.
            foreach (var control in input.controls)
                if (control is ButtonControl button && button.wasPressedThisFrame && IsAvailable(button) &&
                    !guard.Blocks(button, now)) return true;
            return false;
        }

        internal static bool PressedOnGamepad(GameplayAction action)
        {
            var input = Action(action);
            return input.WasPressedThisFrame() && input.activeControl?.device is Gamepad;
        }

        internal static bool CycleMissionPressed()
        {
            if (ActivePad is { } pad && pad.leftShoulder.isPressed && pad.dpad.left.wasPressedThisFrame)
                return Map.enabled;

            var key = Keyboard.current?.tKey;
            if (key?.wasPressedThisFrame != true || !Map.enabled) return false;
            // A player may already use T as a primary or alternate gameplay binding.
            foreach (var action in Map.actions)
                if (action.controls.ContainsReference(key)) return false;
            return true;
        }

        internal static Gamepad ActivePad => Gamepad.current is Gamepad pad && !waitingForNeutral.Contains(pad) ? pad : null;
        static bool IsAvailable(InputControl control) => control.device is not Gamepad pad || !waitingForNeutral.Contains(pad);
        internal static bool Released(GameplayAction action) => Action(action).WasReleasedThisFrame();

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

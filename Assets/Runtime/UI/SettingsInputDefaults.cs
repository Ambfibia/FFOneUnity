using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using UnityEngine.InputSystem;

namespace FFOne.UI
{
    public static class SettingsInputDefaults
    {
        // Aliases from the original options file. Only profile loading and applying
        // options need them; live input uses the resolved InputAction bindings.
        static readonly Dictionary<string, string> LegacyControls = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Return"] = "<Keyboard>/enter",
            ["LeftControl"] = "<Keyboard>/leftCtrl", ["RightControl"] = "<Keyboard>/rightCtrl",
            ["LeftCommand"] = "<Keyboard>/leftMeta", ["RightCommand"] = "<Keyboard>/rightMeta",
            ["LeftWindows"] = "<Keyboard>/leftMeta", ["RightWindows"] = "<Keyboard>/rightMeta",
            ["LeftApple"] = "<Keyboard>/leftMeta", ["RightApple"] = "<Keyboard>/rightMeta",
            ["Print"] = "<Keyboard>/printScreen",
            ["Mouse0"] = "<Mouse>/leftButton", ["Mouse1"] = "<Mouse>/rightButton",
            ["Mouse2"] = "<Mouse>/middleButton", ["Mouse3"] = "<Mouse>/backButton",
            ["Mouse4"] = "<Mouse>/forwardButton",
            ["Wheel+"] = "<Mouse>/scroll/up", ["Wheel-"] = "<Mouse>/scroll/down",
            ["MouseX+"] = "<Mouse>/delta/right", ["MouseX-"] = "<Mouse>/delta/left",
            ["MouseY+"] = "<Mouse>/delta/up", ["MouseY-"] = "<Mouse>/delta/down"
        };

        public static JObject Create()
        {
            var rows = new JObject();
            foreach (var action in GameplayInput.Map.actions)
            {
                var row = new JObject();
                foreach (var binding in action.bindings)
                    row[binding.name] = binding.path ?? "";
                rows[action.name] = row;
            }
            return rows;
        }

        internal static bool RequiresShoulder(string action, string path) =>
            GameplayInput.ShiftedAction(action) &&
            (path.Equals("<Gamepad>/dpad/up", StringComparison.OrdinalIgnoreCase) ||
             path.Equals("<Gamepad>/dpad/down", StringComparison.OrdinalIgnoreCase) ||
             path.Equals("<Gamepad>/leftStickPress", StringComparison.OrdinalIgnoreCase));

        // Only live actions reserve a control. Older profiles also contain unused skill slots.
        internal static string Conflict(JToken rows, string action, string slot, string path, string except = null)
        {
            if (string.IsNullOrEmpty(path)) return null;
            bool pad = slot == "pad";
            foreach (var other in GameplayInput.Map.actions)
            {
                if (other.name == action || other.name == except || GameplayInput.IsFallback(other.name)) continue;
                foreach (var binding in other.bindings)
                {
                    if ((binding.name == "pad") != pad) continue;
                    var assigned = ControlPath((string)rows[other.name]?[binding.name], binding.name);
                    if (!path.Equals(assigned, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!pad || RequiresShoulder(action, path) == RequiresShoulder(other.name, path))
                        return other.name;
                }
            }
            return null;
        }

        internal static void MigratePadShortcuts(JToken bindings)
        {
            // Profile v1 serializes every binding, including empty defaults. Only move
            // old shortcuts that still match their shipped paths. Respect custom slots.
            bool Occupied(string path, params string[] except)
            {
                foreach (var action in GameplayInput.Map.actions)
                    if (Array.IndexOf(except, action.name) < 0 &&
                        string.Equals((string)bindings[action.name]["pad"], path, StringComparison.OrdinalIgnoreCase)) return true;
                return false;
            }

            const string shoulder = "<Gamepad>/leftShoulder";
            string map = (string)bindings["WorldMap"]["pad"];
            string camera = (string)bindings["FreeCamera"]["pad"];
            if ((map == shoulder || map == "" && camera == shoulder) &&
                !Occupied(shoulder, "WorldMap", "FreeCamera") && !Occupied("<Gamepad>/dpad/up", "ZoomIn", "WorldMap"))
            {
                bindings["WorldMap"]["pad"] = "<Gamepad>/dpad/up";
                if (camera == "") bindings["FreeCamera"]["pad"] = shoulder;
            }
            if ((string)bindings["AutoRun"]["pad"] == "<Gamepad>/rightStickPress" &&
                !Occupied("<Gamepad>/leftStickPress", "VehicleToggle"))
                bindings["AutoRun"]["pad"] = "<Gamepad>/leftStickPress";
            if (Occupied("<Gamepad>/rightStickPress", "CameraFocus")) bindings["CameraFocus"]["pad"] = "";
            foreach (var action in GameplayInput.Map.actions)
            {
                if (action.name == "CameraFocus") continue;
                var row = bindings[action.name];
                if ((string)row["primary"] == "<Mouse>/middleButton" || (string)row["alternate"] == "<Mouse>/middleButton")
                    bindings["CameraFocus"]["primary"] = "";
            }
        }

        internal static string ControlPath(string value, string slot)
        {
            if (string.IsNullOrEmpty(value)) return "";
            if (value[0] == '<') return value;
            if (slot == "pad") return "<Gamepad>/" + value;
            if (LegacyControls.TryGetValue(value, out var path)) return path;

            string keyName = value;
            if (value.StartsWith("Alpha", StringComparison.OrdinalIgnoreCase)) keyName = "Digit" + value.Substring(5);
            else if (value.StartsWith("Keypad", StringComparison.OrdinalIgnoreCase)) keyName = "Numpad" + value.Substring(6);
            if (!Enum.TryParse(keyName, true, out Key key) || key == Key.None || !Enum.IsDefined(typeof(Key), key)) return "";

            keyName = key switch
            {
                Key.LeftMeta => "LeftMeta",
                Key.RightMeta => "RightMeta",
                _ => key.ToString()
            };
            return keyName.StartsWith("Digit", StringComparison.Ordinal)
                ? "<Keyboard>/" + keyName.Substring(5)
                : "<Keyboard>/" + char.ToLowerInvariant(keyName[0]) + keyName.Substring(1);
        }
    }
}

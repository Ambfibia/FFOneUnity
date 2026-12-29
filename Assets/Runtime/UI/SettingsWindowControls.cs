using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class SettingsWindow
    {
        string captureAction, captureSlot;
        Button captureTrigger;
        double captureDeadline;
        IVisualElementScheduledItem captureTimer;
        InputActionRebindingExtensions.RebindingOperation rebind;
        static readonly (string Action, string Key, string Fallback)[][] ActionGroups =
        {
            new[]
            {
                ("Up", "ui.option.controls.action.forward", "FORWARD"),
                ("Down", "ui.option.controls.action.backward", "BACKWARD"),
                ("RightTurn", "ui.option.controls.action.turn_right", "TURN RIGHT"),
                ("LeftTurn", "ui.option.controls.action.turn_left", "TURN LEFT"),
                ("Right", "ui.option.controls.action.sidestep_right", "SIDESTEP RIGHT"),
                ("Left", "ui.option.controls.action.sidestep_left", "SIDESTEP LEFT"),
                ("Jump", "ui.option.controls.action.jump", "JUMP"),
                ("AutoRun", "ui.option.controls.action.autorun", "AUTORUN")
            },
            new[]
            {
                ("NanoBook", "ui.option.controls.action.nanocom", "NANO COM"),
                ("Inventory", "ui.option.controls.action.inventory", "MY STUFF"),
                ("Journal", "ui.option.controls.action.journal", "JOURNAL"),
                ("Email", "ui.option.controls.action.email", "E-MAIL"),
                ("WorldMap", "ui.option.controls.action.map", "MAP")
            },
            new[]
            {
                ("CameraUp", "ui.option.controls.action.camera_up", "CAMERA UP"),
                ("CameraDown", "ui.option.controls.action.camera_down", "CAMERA DOWN"),
                ("CameraLeft", "ui.option.controls.action.camera_left", "CAMERA LEFT"),
                ("CameraRight", "ui.option.controls.action.camera_right", "CAMERA RIGHT"),
                ("ZoomIn", "ui.option.controls.action.zoom_in", "ZOOM IN"),
                ("ZoomOut", "ui.option.controls.action.zoom_out", "ZOOM OUT"),
                ("CameraFocus", "ui.option.controls.action.camera_focus", "LOCK TARGET"),
                ("FreeCamera", "ui.option.controls.action.free_camera", "FREE LOOK")
            },
            new[]
            {
                ("Fire1", "ui.option.controls.action.attack", "ATTACK/USE TARGET"),
                ("WeaponChange", "ui.option.controls.action.switch_weapon", "SWITCH WEAPON"),
                ("Fire2", "ui.option.controls.action.nano_power", "NANO POWER"),
                ("NanoCharge", "ui.option.controls.action.nano_boost", "NANO BOOST"),
                ("Nano1", "ui.option.controls.action.nano_1", "SUMMON NANO #1"),
                ("Nano2", "ui.option.controls.action.nano_2", "SUMMON NANO #2"),
                ("Nano3", "ui.option.controls.action.nano_3", "SUMMON NANO #3"),
                ("VehicleToggle", "ui.option.controls.action.vehicle", "VEHICLE")
            }
        };
        void BindMappings()
        {
            var list = FFView.RequireClass<ScrollView>(window, "option-role-key-mappings");
            list.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            var groups = list.Query<VisualElement>(className: "option-mapping-group").ToList();
            var slots = new[] { "primary", "alternate", "pad" };
            for (int group = 0; group < ActionGroups.Length; group++)
            {
                var rows = groups[group].Query<TemplateContainer>(className: "option-mapping-row-instance").ToList();
                for (int row = 0; row < ActionGroups[group].Length; row++)
                {
                    var (action, key, fallback) = ActionGroups[group][row];
                    var label = FFView.RequireClass<Label>(rows[row], "option-mapping-caption");
                    captions.Add((label, key, fallback));
                    foreach (string slot in slots)
                    {
                        var binding = FFView.RequireClass<Button>(rows[row], "option-mapping-" + slot);
                        binding.name = "binding-" + action + "-" + slot;
                        binding.clicked += () => BeginCapture(action, slot, binding);
                        refreshers.Add(() =>
                        {
                            string path = SettingsInputDefaults.ControlPath(Preferences.Get<string>("input.bindings." + action + "." + slot), slot);
                            string text = InputControlPath.ToHumanReadableString(path, InputControlPath.HumanReadableStringOptions.OmitDevice);
                            if (slot == "pad" && path.Length > 0)
                            {
                                if ((action is "AutoRun" or "ZoomIn" or "ZoomOut") &&
                                    (path is "<Gamepad>/dpad/up" or "<Gamepad>/dpad/down" or "<Gamepad>/leftStickPress"))
                                    text = "LB + " + text;
                                if (path == "<Gamepad>/select" && Gamepad.current is UnityEngine.InputSystem.DualShock.DualSenseGamepadHID)
                                    text = "Touchpad";
                            }
                            binding.text = text;
                        });
                    }
                }
            }
            B("default-bindings").clicked += () => { Preferences.ResetBindings(false); Refresh(); };
            B("default-gamepad").clicked += () => { Preferences.ResetBindings(true); Refresh(); };
            var toggleCamera = B("camera-settings");
            toggleCamera.clicked += () =>
            {
                EndCapture();
                window.ToggleInClassList("option-camera-open");
                Refresh();
            };
            refreshers.Add(() =>
            {
                if (window.ClassListContains("option-camera-open"))
                    toggleCamera.text = T("ui.option.controls.key_mapping", "KEY MAPPING");
            });
            var camera = FFView.RequireClass<VisualElement>(window, "option-camera");
            var values = camera.Query<Label>(className: "option-camera-value").ToList();
            int valueIndex = 0;
            camera.Query<Slider>().ForEach(slider =>
            {
                var value = values[valueIndex++];
                refreshers.Add(() => value.text = Preferences.Get<int>(slider.name).ToString());
            });
            overlay.RegisterCallback<WheelEvent>(e =>
            {
                if (captureAction == null || captureSlot == "pad") return;
                if (e.delta.y == 0) return;
                SubmitBinding(e.delta.y < 0 ? "<Mouse>/scroll/up" : "<Mouse>/scroll/down");
                e.StopImmediatePropagation();
            },TrickleDown.TrickleDown);
        }
        void BeginCapture(string action, string slot, Button trigger)
        {
            if (modalOpen || captureAction != null) return;
            captureAction = action;
            captureSlot = slot;
            captureTrigger = trigger;
            captureDeadline = Time.realtimeSinceStartupAsDouble + 8;
            UpdateCapturePrompt();
            captureTimer = overlay.schedule.Execute(UpdateCapturePrompt).Every(100);
            overlay.Focus();

            // Capture a path for the options draft. The live action is overridden
            // only when the player applies that draft.
            string capturedPath = null;
            rebind = new InputActionRebindingExtensions.RebindingOperation()
                .WithExpectedControlType<ButtonControl>()
                .WithMatchingEventsBeingSuppressed()
                .WithTimeout(8)
                .OnApplyBinding((operation, path) =>
                {
                    var key = operation.selectedControl as KeyControl;
                    capturedPath = key?.keyCode is Key.Delete or Key.Backspace ? "" : path;
                })
                .OnComplete(_ => SubmitBinding(capturedPath))
                .OnCancel(_ => EndCapture());
            if (slot == "pad")
                rebind.WithControlsHavingToMatchPath("<Gamepad>");
            else
            {
                rebind.WithControlsHavingToMatchPath("<Keyboard>").WithControlsHavingToMatchPath("<Mouse>");
                rebind.WithControlsExcluding("<Keyboard>/anyKey");
            }
            rebind.Start();
        }
        void UpdateCapturePrompt()
        {
            string label = captureAction;
            foreach (var group in ActionGroups)
            {
                int index = Array.FindIndex(group, action => action.Action == captureAction);
                if (index < 0) continue;
                label = T(group[index].Key, group[index].Fallback);
                break;
            }
            FFView.RequireClass<Label>(window, "option-role-capture-prompt").text = T("ui.option.controls.capture_prompt", "Select the key or button to map to {action} ({seconds})")
                .Replace("{action}",label).Replace("{seconds}",Mathf.Max(0, Mathf.CeilToInt((float)(captureDeadline-Time.realtimeSinceStartupAsDouble))).ToString());
        }
        void EndCapture()
        {
            captureAction = captureSlot = null; captureTimer?.Pause(); captureTimer = null;
            captureTrigger = null;
            rebind?.Dispose();
            rebind = null;
            var prompt = window?.Q<Label>(className: "option-role-capture-prompt"); if (prompt != null) prompt.text = "";
        }
        void SubmitBinding(string binding)
        {
            string action = captureAction, slot = captureSlot;
            if (action == null || binding == null) { EndCapture(); return; }
            var rows = (JObject)Preferences.Draft["input"]["bindings"];
            bool duplicate = binding.Length > 0 && slot != "pad" && rows.Properties().Any(p => p.Name != action &&
                (string.Equals(SettingsInputDefaults.ControlPath((string)p.Value["primary"], "primary"), binding, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(SettingsInputDefaults.ControlPath((string)p.Value["alternate"], "alternate"), binding, StringComparison.OrdinalIgnoreCase)));
            var trigger = captureTrigger;
            EndCapture();
            if (duplicate)
            {
                Message(T("ui.option.popup.duplicate_binding", "This input is already assigned to another action."), trigger);
                return;
            }
            Preferences.Set("input.bindings."+action+"."+slot,binding); Refresh();
        }
        void OnKey(KeyDownEvent e)
        {
            if (captureAction != null)
            {
                if (e.keyCode == KeyCode.Backspace || e.keyCode == KeyCode.Delete) SubmitBinding("");
                e.StopImmediatePropagation(); return;
            }
            if (e.keyCode != KeyCode.Escape) return;
            GoBack();
            e.StopImmediatePropagation();
        }
        ColorPalette colorPalette;
        internal VisualElement ActivePalette => colorPalette?.ActiveView;
        internal void GoBack()
        {
            if (modalOpen) DismissPopup(); else Close();
        }
        void BindPalettes()
        {
            colorPalette = new ColorPalette(window, chat: true) { Dismissed = () => modalOpen = false };
            foreach (string channel in new[] { "general", "buddy", "group" })
            {
                var button = B("palette-" + channel);
                string key = "colors." + channel;
                button.clicked += () =>
                {
                    if (modalOpen) return;
                    modalOpen = true;
                    colorPalette.Open(button, T("ui.option.game_ui." + channel + "_chat", channel),
                        Preferences.Get<int>(key), code => Execute(() =>
                        {
                            Preferences.Set(key, code);
                            Refresh();
                        }));
                };
                refreshers.Add(() => ColorPalette.Preview(button, T("ui.common.palette", "PALETTE"),
                    GameplayChatPresentation.PaletteColor(Preferences.Get<int>(key))));
            }
        }
    }
}

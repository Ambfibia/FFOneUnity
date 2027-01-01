using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    public sealed partial class SettingsWindow
    {
        // The 170 px artwork includes its five ticks. Stretch only the gaps between them.
        static readonly float[] TrackCuts = { 0, 12, 44, 49, 81, 86, 118, 123, 157, 170 };

        static void DrawWideTrack(MeshGenerationContext context, Texture2D texture)
        {
            Rect rect = context.visualElement.contentRect;
            var mesh = context.Allocate(TrackCuts.Length * 2, (TrackCuts.Length - 1) * 6, texture);
            float extra = (rect.width - TrackCuts[^1]) / 4;
            for (int i = 0; i < TrackCuts.Length; i++)
            {
                float x = rect.x + TrackCuts[i] + Mathf.Round(i / 2 * extra);
                float u = TrackCuts[i] / TrackCuts[^1];
                mesh.SetNextVertex(new Vertex { position = new Vector3(x, rect.yMin, Vertex.nearZ), uv = new Vector2(u, 1), tint = Color.white });
                mesh.SetNextVertex(new Vertex { position = new Vector3(x, rect.yMax, Vertex.nearZ), uv = new Vector2(u, 0), tint = Color.white });
                if (i == 0) continue;
                ushort top = (ushort)(i * 2);
                mesh.SetNextIndex((ushort)(top - 2));
                mesh.SetNextIndex(top);
                mesh.SetNextIndex((ushort)(top - 1));
                mesh.SetNextIndex((ushort)(top - 1));
                mesh.SetNextIndex(top);
                mesh.SetNextIndex((ushort)(top + 1));
            }
        }

        const int CaptureSeconds = 8;
        const float MouseGesturePixels = 12f;
        string captureAction, captureSlot;
        Button captureTrigger;
        Label capturePrompt;
        readonly Button cameraSettings, cameraBack;
        double captureDeadline;
        int lastCaptureFrame = -1;
        IVisualElementScheduledItem captureTimer;
        InputActionRebindingExtensions.RebindingOperation rebind;
        // A handled event still updates device state. Keep the same press out of UI navigation.
        internal bool CapturingBinding => Visible && (captureAction != null || lastCaptureFrame == Time.frameCount);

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
            capturePrompt = FFView.RequireClass<Label>(window, "option-role-capture-prompt");
            overlay.RegisterCallback<DetachFromPanelEvent>(_ => EndCapture());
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
                        FFWidgets.AutoFit(binding);
                        binding.name = "binding-" + action + "-" + slot;
                        binding.clicked += () => BeginCapture(action, slot, binding);
                        refreshers.Add(() =>
                        {
                            string path = SettingsInputDefaults.ControlPath(Preferences.Get<string>("input.bindings." + action + "." + slot), slot);
                            string text = InputControlPath.ToHumanReadableString(path, InputControlPath.HumanReadableStringOptions.OmitDevice);
                            if (slot == "pad" && path.Length > 0)
                            {
                                if (SettingsInputDefaults.RequiresShoulder(action, path))
                                    text = "LB + " + text;
                                if (action == "Inventory" && path == "<Gamepad>/select" &&
                                    Gamepad.current is UnityEngine.InputSystem.DualShock.DualSenseGamepadHID)
                                    text = "Touchpad";
                            }
                            binding.text = text;
                        });
                    }
                }
            }
            B("default-bindings").clicked += () => { Preferences.ResetBindings(false); Refresh(); };
            B("default-gamepad").clicked += () => { Preferences.ResetBindings(true); Refresh(); };
            BindSpeed("option-walk", "movement.walk_speed", NativePlayerMotor.MinWalkSpeed, NativePlayerMotor.MaxWalkSpeed);
            BindSpeed("option-uphill", "movement.uphill_penalty", NativePlayerMotor.MinUphillPenalty, NativePlayerMotor.MaxUphillPenalty);
            BindSpeed("option-rollback", "movement.rollback_acceleration", NativePlayerMotor.MinRollbackAcceleration, NativePlayerMotor.MaxRollbackAcceleration);
            B("default-walk").clicked += () =>
            {
                Preferences.Set("movement.walk_speed", NativePlayerMotor.DefaultWalkSpeed);
                Refresh();
            };
            B("default-board").clicked += () =>
            {
                Preferences.Set("movement.uphill_penalty", NativePlayerMotor.DefaultUphillPenalty);
                Preferences.Set("movement.rollback_acceleration", NativePlayerMotor.DefaultRollbackAcceleration);
                Refresh();
            };
            var camera = FFView.RequireClass<VisualElement>(window, "option-camera");
            BindChoice("dialogue", new[]
            {
                ("ui.option.controls.dialogue.normal", "Normal"),
                ("ui.option.controls.dialogue.shoulder", "Over the shoulder"),
                ("ui.option.controls.dialogue.static", "No movement")
            }, () => Preferences.Get<int>("camera.dialogue"), index => Preferences.Set("camera.dialogue", index));
            var shoulder = FFView.RequireClass<VisualElement>(window, "option-shoulder-row");
            refreshers.Add(() =>
            {
                bool secret = window.ClassListContains("option-has-admin") && Preferences.Get<bool>("camera.secret");
                camera.SetEnabled(!secret);
                shoulder.SetEnabled(!secret && Preferences.Get<int>("camera.dialogue") == 1);
            });
            foreach (var panel in new[] { camera, shoulder })
            {
                var values = panel.Query<Label>(className: "option-camera-value").ToList();
                int valueIndex = 0;
                panel.Query<Slider>().ForEach(slider =>
                {
                    var value = values[valueIndex++];
                    refreshers.Add(() => value.text = Preferences.Get<int>(slider.name).ToString());
                });
            }
        }
        void ShowCamera(bool visible)
        {
            if (modalOpen) return;
            window.EnableInClassList("option-camera-open", visible);
            var target = visible ? cameraBack : cameraSettings;
            target.schedule.Execute(() =>
            {
                if (Visible && !modalOpen && window.ClassListContains("option-camera-open") == visible)
                    target.Focus();
            });
        }

        internal const string EditingSlider = "option-slider-editing";

        internal static int SliderSteps(float held, float maximum)
        {
            // Integrate a one-second linear ramp after the initial key repeat delay.
            float t = Mathf.Max(0, held - .3f);
            float rate = Mathf.Max(1, maximum * .1f);
            float ramp = Mathf.Min(1, t);
            return 1 + Mathf.FloorToInt(ramp + .5f * (rate - 1) * ramp * ramp + rate * (t - ramp));
        }

        static void BindSliderInput(Slider slider)
        {
            bool percent = slider.ClassListContains("option-scale-factor");
            float scale = percent ? 100 : 1;
            int direction = 0, applied = 0;
            float started = 0;

            void Adjust(int steps)
            {
                slider.value = (Mathf.Round(slider.value * scale) + steps) / scale;
            }

            int Direction()
            {
                var keyboard = Keyboard.current;
                var pad = slider.ClassListContains(EditingSlider) ? Gamepad.current : null;
                bool left = keyboard?.leftArrowKey.isPressed == true || pad?.dpad.left.isPressed == true;
                bool right = keyboard?.rightArrowKey.isPressed == true || pad?.dpad.right.isPressed == true;
                return left == right ? 0 : left ? -1 : 1;
            }

            void Tick()
            {
                int next = slider.enabledInHierarchy && slider.resolvedStyle.display != DisplayStyle.None ? Direction() : 0;
                if (next != direction)
                {
                    started = Time.unscaledTime;
                    applied = 0;
                    direction = next;
                }
                if (direction == 0) return;
                int count = SliderSteps(Time.unscaledTime - started, slider.highValue * scale);
                if (count > applied) Adjust(direction * (count - applied));
                applied = count;
            }

            slider.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button != 0) return;
                slider.Focus();
                slider.AddToClassList(EditingSlider);
            }, TrickleDown.TrickleDown);
            // A scheduled UI timer can miss a single-frame tap at high frame rates.
            void ReadInput()
            {
                if (InputState.currentUpdateType == InputUpdateType.Dynamic) Tick();
            }

            void StopEditing()
            {
                InputSystem.onAfterUpdate -= ReadInput;
                direction = applied = 0;
                slider.RemoveFromClassList(EditingSlider);
            }

            slider.RegisterCallback<FocusEvent>(_ =>
            {
                InputSystem.onAfterUpdate -= ReadInput;
                InputSystem.onAfterUpdate += ReadInput;
            });
            slider.RegisterCallback<BlurEvent>(_ => StopEditing());
            slider.RegisterCallback<DetachFromPanelEvent>(_ => StopEditing());
            slider.RegisterCallback<NavigationMoveEvent>(evt =>
            {
                if (evt.direction is not (NavigationMoveEvent.Direction.Left or NavigationMoveEvent.Direction.Right)) return;
                evt.StopImmediatePropagation();
                if (Direction() != 0) Tick();
                else Adjust(evt.direction == NavigationMoveEvent.Direction.Left ? -1 : 1);
            }, TrickleDown.TrickleDown);
        }

        void BindSpeed(string role, string key, int minimum, int maximum)
        {
            var slider = FFView.RequireClass<Slider>(window, role);
            var label = FFView.RequireClass<Label>(slider.parent, "option-camera-value");
            slider.lowValue = minimum;
            slider.highValue = maximum;
            slider.RegisterValueChangedCallback(e => Execute(() =>
            {
                Preferences.Set(key, Mathf.RoundToInt(e.newValue));
                Refresh();
            }));
            refreshers.Add(() =>
            {
                int speed = Preferences.Get<int>(key);
                slider.SetValueWithoutNotify(speed);
                label.text = speed.ToString();
            });
        }

        void BeginCapture(string action, string slot, Button trigger)
        {
            if (modalOpen || CapturingBinding) return;
            captureAction = action;
            captureSlot = slot;
            captureTrigger = trigger;
            captureDeadline = Time.realtimeSinceStartupAsDouble + CaptureSeconds;
            UpdateCapturePrompt();
            captureTimer = overlay.schedule.Execute(UpdateCapturePrompt).Every(100);
            overlay.Focus();

            // Capture a path for the options draft. The live action is overridden
            // only when the player applies that draft.
            string capturedPath = null;
            rebind = new InputActionRebindingExtensions.RebindingOperation()
                .WithMatchingEventsBeingSuppressed()
                .WithCancelingThrough("<Keyboard>/escape")
                .WithTimeout(CaptureSeconds)
                .OnApplyBinding((operation, path) =>
                {
                    var key = operation.selectedControl as KeyControl;
                    capturedPath = key?.keyCode is Key.Delete or Key.Backspace ? "" : path;
                })
                .OnComplete(_ => SubmitBinding(capturedPath))
                .OnCancel(_ => EndCapture());
            if (slot == "pad")
            {
                // Stick directions and the D-pad are individual ButtonControls.
                rebind.WithExpectedControlType<ButtonControl>()
                    .WithMagnitudeHavingToBeGreaterThan(InputSystem.settings.defaultButtonPressPoint)
                    .WithControlsHavingToMatchPath("<Gamepad>")
                    .WithControlsHavingToMatchPath("<Keyboard>/delete")
                    .WithControlsHavingToMatchPath("<Keyboard>/backspace");
            }
            else
            {
                // Wheel directions are AxisControls. Keep position, raw X/Y and aggregate keys out.
                rebind.WithControlsHavingToMatchPath("<Keyboard>/<Key>")
                    .WithControlsHavingToMatchPath("<Mouse>/<Button>")
                    .WithControlsExcluding("<Mouse>/press")
                    .WithControlsHavingToMatchPath("<Mouse>/scroll/up")
                    .WithControlsHavingToMatchPath("<Mouse>/scroll/down");
                if (action is "CameraUp" or "CameraDown" or "CameraLeft" or "CameraRight")
                {
                    rebind.WithControlsHavingToMatchPath("<Mouse>/delta/up")
                        .WithControlsHavingToMatchPath("<Mouse>/delta/down")
                        .WithControlsHavingToMatchPath("<Mouse>/delta/left")
                        .WithControlsHavingToMatchPath("<Mouse>/delta/right")
                        .OnPotentialMatch(MatchCameraControl)
                        .OnGeneratePath(control => control.device is Mouse mouse && control.parent == mouse.delta
                            ? "<Mouse>/delta/" + control.name : null);
                }
            }
            rebind.Start();
        }

        static void MatchCameraControl(InputActionRebindingExtensions.RebindingOperation operation)
        {
            // A small motion while clicking a button must not replace the camera axis.
            while (operation.selectedControl is { device: Mouse mouse } control &&
                control.parent == mouse.delta && operation.scores[0] < MouseGesturePixels)
                operation.RemoveCandidate(control);
            if (operation.selectedControl != null) operation.Complete();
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
            capturePrompt.text = T("ui.option.controls.capture_prompt", "Select the key or button to map to {action} ({seconds})")
                .Replace("{action}",label).Replace("{seconds}",Mathf.Max(0, Mathf.CeilToInt((float)(captureDeadline-Time.realtimeSinceStartupAsDouble))).ToString());
        }
        void EndCapture()
        {
            if (captureAction == null) return;
            lastCaptureFrame = Time.frameCount;
            captureAction = captureSlot = null;
            captureTimer?.Pause();
            captureTimer = null;
            captureTrigger = null;
            rebind?.Dispose();
            rebind = null;
            capturePrompt.text = "";
        }

        void SubmitBinding(string binding)
        {
            string action = captureAction, slot = captureSlot;
            if (action == null || binding == null) { EndCapture(); return; }
            var trigger = captureTrigger;
            EndCapture();
            bool assigned = Preferences.TryBind(action, slot, binding);
            if (!assigned)
            {
                Message(T("ui.option.popup.duplicate_binding", "This input is already assigned to another action."), trigger);
                return;
            }
            Refresh();
        }
        void OnKey(KeyDownEvent e)
        {
            if (CapturingBinding)
            {
                e.StopImmediatePropagation();
                return;
            }
            if (e.keyCode != KeyCode.Escape) return;
            GoBack();
            e.StopImmediatePropagation();
        }
        ColorPalette colorPalette;
        internal VisualElement ActivePalette => colorPalette?.ActiveView;
        internal void GoBack()
        {
            if (modalOpen) DismissPopup();
            else if (window.ClassListContains("option-camera-open")) ShowCamera(false);
            else Close();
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

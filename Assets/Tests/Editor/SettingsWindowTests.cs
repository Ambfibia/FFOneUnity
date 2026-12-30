using ContentPaths = FFOne.Content.ContentPaths;
using System.Collections;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.UI;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using InputKey = UnityEngine.InputSystem.Key;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace FFOne.Tests
{
    public sealed class SettingsWindowTests
    {
        GameObject owner;
        PanelSettings panelSettings;
        RenderTexture target;
        SettingsWindow settings;
        Keyboard keyboard;
        Gamepad gamepad;
        int worldClicks;

        [UnityTest]
        public IEnumerator NativeWindowDropdownsLocalesCaptureAndModalPicking()
        {
            // A runtime PanelRenderer is required: an unattached VisualElement does not exercise picking,
            // resolved USS, popup positions, text/font layout or the actual UI rendering backend.
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This acceptance test requires a graphics device; run without -nographics.");

            target = new RenderTexture(1264, 681, 0, RenderTextureFormat.ARGB32);
            target.Create();
            var productionPanel = AssetDatabase.LoadAssetAtPath<PanelSettings>(ContentPaths.Resolve("Assets/UI/MainPanel.asset"));
            Assert.That(productionPanel, Is.Not.Null, "Use the production panel's runtime theme and font settings for visual acceptance.");
            panelSettings = Object.Instantiate(productionPanel);
            panelSettings.targetTexture = target;
            panelSettings.scaleMode = PanelScaleMode.ConstantPixelSize;
            panelSettings.scale = 1;
            owner = new GameObject("Settings native panel acceptance");
            owner.SetActive(false);
            var panel = new PanelTestRig(owner, panelSettings);
            yield return panel.WaitForRoot();
            var root = panel.Root;
            root.style.width = 1264; root.style.height = 681;
            worldClicks = 0;
            var worldButton = new Button(() => worldClicks++) { name = "world-underlay" };
            worldButton.style.position = Position.Absolute;
            worldButton.style.left = worldButton.style.top = worldButton.style.right = worldButton.style.bottom = 0;
            root.Add(worldButton);
            var preferences = new SettingsPreferences(); // Intentionally no path: never touch user preferences.
            settings = new SettingsWindow(root, preferences);
            preferences.Changed += ApplyBindings;
            yield return null; yield return null;
            Assert.That(root.panel, Is.Not.Null);
            Assert.That(settings.Visible, Is.False);

            settings.Open(); yield return null; yield return null;
            var overlay = root.Q("settings-overlay");
            Assert.That(settings.Visible, Is.True);
            Assert.That(root.Q<Button>("tab-graphics").text, Is.EqualTo("GRAPHICS & SOUND"));
            Assert.That(root.Q("settings-window").resolvedStyle.width, Is.EqualTo(1020).Within(.1f));
            Assert.That(root.Q("page-graphics").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(root.panel.Pick(new Vector2(4,4)), Is.SameAs(overlay), "The visible modal must absorb world clicks outside its window.");
            Assert.That(root.Q<Button>("settings-close").resolvedStyle.unitySliceLeft, Is.Zero,
                "A circular close icon must render as a single image.");
            var frameImage = root.Q("settings-frame").resolvedStyle.backgroundImage;
            var frameTexture = FFOne.Content.ContentAssets.Load<Texture2D>("ui/en/option/outer-frame");
            Assert.That(frameTexture, Is.Not.Null, "Option textures must import as Texture2D, never auto-detected cubemaps.");
            Assert.That(frameImage.texture == frameTexture || frameImage.sprite != null && frameImage.sprite.texture == frameTexture, Is.True, "The frame must render its actual native artwork, not the missing-image warning texture.");
            WritePreview("settings-en-graphics.png");

            Submit(root.Q<Button>("detail")); yield return null;
            var choices = root.Query<Button>(className:"option-choice").ToList();
            Assert.That(choices.Count, Is.EqualTo(5));
            Assert.That(root.panel.Pick(choices[4].worldBound.center), Is.SameAs(choices[4]),
                "The dropdown must receive clicks above the settings page.");
            Submit(choices[4]); yield return null;
            Assert.That(preferences.Get<int>("graphics.detail"), Is.EqualTo(4));
            Assert.That(preferences.Get<bool>("graphics.glow"), Is.False);
            Assert.That((int)preferences.Committed["graphics"]["detail"], Is.EqualTo(2), "Graphics remain draft until Apply or Save.");
            Submit(root.Q<Button>("settings-apply"));
            Assert.That((int)preferences.Committed["graphics"]["detail"], Is.EqualTo(4));

            Submit(root.Q<Button>("tab-game-ui")); yield return null; yield return null;
            AssertGameUiGeometry(root.Q("page-game-ui"));
            WritePreview("settings-en-game-ui.png");
            Assert.That(preferences.Get<bool>("display.face_movement"), Is.True);
            Assert.That(preferences.Get<bool>("display.hide_idle_weapon"), Is.False);
            Submit(root.Q<Button>("display.face_movement-off"));
            Submit(root.Q<Button>("display.hide_idle_weapon-on"));
            yield return null;
            Assert.That(preferences.Get<bool>("display.face_movement"), Is.False);
            Assert.That(preferences.Get<bool>("display.hide_idle_weapon"), Is.True);
            Submit(root.Q<Button>("display.face_movement-on"));
            Submit(root.Q<Button>("tab-controls")); yield return null; yield return null;
            var englishControls = root.Q("page-controls");
            WritePreview("settings-en-controls.png");
            AssertControlsGeometry(englishControls);
            var englishMovement = englishControls.Q<Button>(className: "option-role-speed-settings");
            Submit(englishMovement); yield return null; yield return null;
            yield return CheckMovementLayouts(root, englishControls, "en");
            var englishCamera = englishControls.Q<Button>(className: "option-role-camera-settings");
            Submit(englishCamera); yield return null; yield return null;
            WritePreview("settings-en-camera.png");
            AssertControlsGeometry(englishControls);
            Submit(englishCamera); yield return null;
            Submit(root.Q<Button>("tab-social")); yield return null;
            Assert.That(root.Q("page-social").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            AssertBlockedHelpBeforeList(root.Q("page-social"));
            Assert.That(root.Q<Button>("text-locale").resolvedStyle.unitySliceRight, Is.EqualTo(27),
                "Narrow dropdowns must preserve the native arrow cap.");
            WritePreview("settings-en-social.png");
            Submit(root.Q<Button>("text-locale")); yield return null;
            choices = root.Query<Button>(className:"option-choice").ToList();
            Assert.That(choices.Select(c => c.text), Is.EqualTo(new[] { "ENGLISH", "RUSSIAN" }));
            WritePreview("settings-en-language-dropdown.png");
            Submit(choices[1]); yield return null; yield return null;
            Assert.That(preferences.Get<string>("text_locale"), Is.EqualTo("ru"));
            Assert.That(preferences.Get<string>("voice_locale"), Is.EqualTo("en"));
            Assert.That(root.Q<Button>("settings-save").text, Is.EqualTo(LocalizationCatalog.Lookup("ui.option.save_exit", "ru")));
            Assert.That(root.Q<Button>("voice-locale").text, Is.EqualTo(LocalizationCatalog.Lookup("ui.option.language.english", "ru")));
            AssertBlockedHelpBeforeList(root.Q("page-social"));
            var save = root.Q<Button>("settings-save");
            var saveSize = save.MeasureTextSize(save.text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined);
            Assert.That(saveSize.x, Is.LessThanOrEqualTo(save.resolvedStyle.width - save.resolvedStyle.paddingLeft - save.resolvedStyle.paddingRight + 1), "Russian Save and Exit must fit its original button rectangle.");
            WritePreview("settings-ru-social.png");
            Submit(root.Q<Button>("voice-locale")); yield return null;
            Assert.That(root.Query<Button>(className:"option-choice").ToList().Count, Is.EqualTo(2));
            WritePreview("settings-ru-voice-dropdown.png");
            Key(overlay, KeyCode.Escape); yield return null;
            Assert.That(settings.Visible, Is.True, "Escape first dismisses the dropdown, not the entire modal.");
            Assert.That(root.Query<Button>(className:"option-choice").ToList(), Is.Empty);

            Submit(root.Q<Button>("tab-game-ui")); yield return null; yield return null;
            AssertGameUiGeometry(root.Q("page-game-ui"));
            WritePreview("settings-ru-game-ui.png");
            foreach (var channel in new[] { "general", "buddy", "group" })
            {
                var trigger = FFView.RequireClass<Button>(root, "option-role-palette-" + channel);
                Assert.That(root.panel.Pick(trigger.worldBound.center), Is.SameAs(trigger));
                Submit(trigger);
                yield return null; yield return null;
                var palette = FFView.RequireClass<VisualElement>(root, "ff-palette-host");
                var colors = palette.Query<Button>(className: "option-swatch").ToList();
                Assert.That(colors.Count, Is.EqualTo(90));
                var swatch = colors[57];
                Assert.That(root.panel.Pick(swatch.worldBound.center), Is.SameAs(swatch));
                if (channel == "general") WritePreview("settings-ru-palette.png");
                Submit(swatch);
                yield return null; yield return null;
                Assert.That(preferences.Get<int>("colors." + channel), Is.EqualTo(57));
                Assert.That(palette.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            }
            foreach (var key in new[] { "player_status", "minimap", "nano_hud", "compass" })
            {
                bool desired = key == "compass";
                var choice = root.Q<Button>("display." + key + (desired ? "-on" : "-off"));
                Assert.That(root.panel.Pick(choice.worldBound.center), Is.SameAs(choice));
                Submit(choice);
                Assert.That(preferences.Get<bool>("display." + key), Is.EqualTo(desired));
            }
            yield return null; yield return null;
            WritePreview("settings-ru-hud-switched.png");
            foreach (var key in new[] { "player_status", "nano_hud", "objective" })
            {
                var auto = root.Q<Button>("display." + key + "-auto");
                Assert.That(root.panel.Pick(auto.worldBound.center), Is.SameAs(auto));
                Submit(auto);
                Assert.That(preferences.Get<bool>("display." + key + "_auto"), Is.True);
                Assert.That(preferences.Get<bool>("display." + key), Is.True);
                Assert.That(auto.parent.Query<Button>(className: "selected").ToList(), Is.EquivalentTo(new[] { auto }));
                Assert.That(auto.tooltip, Does.Contain("10"));
            }
            yield return null; yield return null;
            WritePreview("settings-ru-auto.png");
            Submit(root.Q<Button>("display.objective-off"));
            Assert.That(preferences.Get<bool>("display.objective"), Is.False);
            Assert.That(preferences.Get<bool>("display.objective_auto"), Is.False);
            Submit(root.Q<Button>("default-display"));
            Assert.That(preferences.Get<bool>("display.objective"), Is.True);
            Assert.That(preferences.Get<bool>("display.nano_hud_auto"), Is.False);
            Submit(root.Q<Button>("default-colors"));
            Submit(root.Q<Button>("tab-controls")); yield return null;
            var controls = root.Q("page-controls");
            var sensitivityLabels = controls.Query<Label>(className:"option-slider-range-start").ToList();
            var sensitivitySliders = controls.Query<Slider>(className:"option-slider").ToList();
            Assert.That(sensitivityLabels.Count, Is.EqualTo(2));
            Assert.That(sensitivityLabels.Zip(sensitivitySliders, (label, slider) => slider.worldBound.xMin - label.worldBound.xMax),
                Is.All.GreaterThanOrEqualTo(6f), "Sensitivity captions must clear their tracks.");
            WritePreview("settings-ru-controls.png");
            AssertControlsGeometry(controls);
            Assert.That(controls.Q<Button>("pad-profile"), Is.Null);
            var movement = controls.Q<Button>(className: "option-role-speed-settings");
            Submit(movement); yield return null; yield return null;
            var speeds = controls.Q(className: "option-speed");
            Assert.That(speeds.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(controls.Q("key-mappings").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            yield return CheckMovementLayouts(root, controls, "ru");
            foreach (var slider in speeds.Query<Slider>().ToList())
                Assert.That(root.panel.Pick(slider.worldBound.center).GetFirstAncestorOfType<Slider>(), Is.SameAs(slider));
            speeds.Q<Slider>(className: "option-walk").value = 173;
            speeds.Q<Slider>(className: "option-uphill").value = 1010;
            speeds.Q<Slider>(className: "option-rollback").value = 780;
            Assert.That(preferences.Get<int>("movement.walk_speed"), Is.EqualTo(170));
            var walk = speeds.Q<Slider>(className: "option-walk");
            using (var move = NavigationMoveEvent.GetPooled(Vector2.right))
            {
                move.target = walk;
                walk.SendEvent(move);
            }
            Assert.That(preferences.Get<int>("movement.walk_speed"), Is.EqualTo(180));
            Submit(speeds.Q<Button>(className: "option-role-default-walk"));
            Assert.That(preferences.Get<int>("movement.walk_speed"), Is.EqualTo(200));
            Assert.That(preferences.Get<int>("movement.uphill_penalty"), Is.EqualTo(1010));
            Assert.That(preferences.Get<int>("movement.rollback_acceleration"), Is.EqualTo(780));
            Submit(speeds.Q<Button>(className: "option-role-default-board"));
            Assert.That(preferences.Get<int>("movement.uphill_penalty"), Is.EqualTo(720));
            Assert.That(preferences.Get<int>("movement.rollback_acceleration"), Is.EqualTo(500));
            var cameraOptions = controls.Q<Button>(className: "option-role-camera-settings");
            Submit(cameraOptions); yield return null;
            var cameraPanel = controls.Q(className: "option-camera");
            Assert.That(cameraPanel.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(controls.Q(className: "option-role-key-mappings").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Submit(cameraPanel.Q<Button>("camera.follow-on"));
            Submit(cameraPanel.Q<Button>("camera.combat_focus-on"));
            cameraPanel.Q<Slider>("camera.fov").value = 60;
            cameraPanel.Q<Slider>("camera.vehicle.near_x").value = 40;
            yield return null;
            Assert.That(preferences.Get<bool>("camera.follow"), Is.True);
            Assert.That(preferences.Get<bool>("camera.combat_focus"), Is.True);
            Assert.That(preferences.Get<int>("camera.fov"), Is.EqualTo(60));
            Assert.That(preferences.Get<int>("camera.vehicle.near_x"), Is.EqualTo(40));
            Assert.That(preferences.Get<int>("camera.foot.near_x"), Is.Zero);
            WritePreview("settings-ru-camera.png");
            AssertControlsGeometry(controls);
            Submit(cameraPanel.Q<Button>(className: "option-role-default-camera")); yield return null;
            Assert.That(preferences.Get<int>("camera.fov"), Is.EqualTo(45));
            Submit(cameraOptions); yield return null;
            Assert.That(cameraPanel.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            var forwardPrimary = root.Q<Button>("binding-Up-primary");
            keyboard = InputSystem.AddDevice<Keyboard>();
            gamepad = InputSystem.AddDevice<Gamepad>();
            Assert.That(forwardPrimary, Is.Not.Null);
            Submit(forwardPrimary); yield return null;
            var prompt = root.Q<Label>("capture-prompt");
            Assert.That(prompt.text, Does.Not.Contain("{action}"));
            Assert.That(prompt.text, Does.Not.Contain("{seconds}"));
            yield return Press(InputKey.Delete);
            Assert.That(preferences.Get<string>("input.bindings.Up.primary"), Is.Empty);
            Assert.That(prompt.text, Is.Empty);
            Submit(forwardPrimary); yield return Press(InputKey.T);
            Assert.That(preferences.Get<string>("input.bindings.Up.primary"), Is.EqualTo("<Keyboard>/t"));
            var forward = GameplayInput.Map.FindAction("Up", true);
            Assert.That(forward.bindings[0].effectivePath, Is.EqualTo("<Keyboard>/w"), "A draft must not change the live action.");
            Submit(root.Q<Button>("binding-Down-primary")); yield return Press(InputKey.T);
            Assert.That(preferences.Get<string>("input.bindings.Down.primary"), Is.EqualTo("<Keyboard>/s"));
            var message = root.Q<VisualElement>(className: "option-popup-message");
            Assert.That(message.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "Duplicate input must open a blocking message.");
            Assert.That(message.Q<Label>(className: "option-message-text").resolvedStyle.color, Is.EqualTo(Color.white));
            Assert.That(root.panel.Pick(new Vector2(4,4)), Is.SameAs(message), "The modal backdrop must also cover the area outside settings.");
            Assert.That(forwardPrimary.enabledInHierarchy, Is.False, "Bindings beneath the modal must be inert.");
            Assert.That(root.panel.focusController.focusedElement, Is.SameAs(root.Q<Button>(className: "option-message-ok")));
            WritePreview("settings-ru-duplicate-binding.png");
            Key(overlay, KeyCode.Escape); yield return null;
            Assert.That(forwardPrimary.enabledInHierarchy, Is.True);
            Assert.That(root.panel.focusController.focusedElement, Is.SameAs(root.Q<Button>("binding-Down-primary")));
            Key(overlay, KeyCode.Escape); yield return null;
            Assert.That(settings.Visible, Is.False);
            Assert.That((string)preferences.Committed["input"]["bindings"]["Up"]["primary"], Is.EqualTo("<Keyboard>/w"), "Closing discards uncommitted mapping edits.");
            Assert.That(root.panel.Pick(new Vector2(4,4)), Is.SameAs(worldButton), "Closing restores the world hit-test surface.");
            Submit(worldButton); Assert.That(worldClicks, Is.EqualTo(1));
            settings.Open(); yield return null;
            Assert.That(root.Q("page-graphics").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            var rangeLabels = root.Q("page-graphics").Query<Label>(className:"option-slider-range-start").ToList();
            Assert.That(rangeLabels.Count, Is.EqualTo(7));
            var sliders = root.Q("page-graphics").Query<Slider>(className:"option-slider").ToList();
            Assert.That(rangeLabels.Zip(sliders, (label, slider) => slider.worldBound.xMin - label.worldBound.xMax),
                Is.All.GreaterThanOrEqualTo(6f), "The Russian range captions must clear the slider track.");
            WritePreview("settings-ru-graphics.png");
            var mode = root.Q<Button>(className: "option-role-screen-mode");
            Assert.That(mode.worldBound.yMin, Is.GreaterThan(root.Q("resolution").worldBound.yMax));
            Assert.That(mode.worldBound.yMax, Is.LessThan(root.Q("detail").worldBound.yMin));
            Submit(mode); yield return null; yield return null;
            choices = root.Query<Button>(className: "option-choice").ToList();
            CollectionAssert.AreEqual(new[] { "Оконный режим", "Оконный без рамки", "Полный экран" }, choices.Select(c => c.text));
            WritePreview("settings-ru-modes.png");
            Submit(choices[2]); yield return null;
            Assert.That(SettingsPreferences.ScreenMode(preferences.Draft["graphics"]), Is.EqualTo(FullScreenMode.ExclusiveFullScreen));
            Submit(root.Q<Button>("shadow")); yield return null; yield return null;
            choices = root.Query<Button>(className: "option-choice").ToList();
            Assert.That(choices.Count, Is.EqualTo(4));
            Assert.That(choices[0].text, Is.EqualTo("Без дин. теней"));
            WritePreview("settings-ru-shadows.png");
            Submit(choices[3]); yield return null;
            Assert.That(preferences.Get<int>("graphics.shadow"), Is.EqualTo(3));
            Assert.That(preferences.Get<int>("graphics.detail"), Is.EqualTo(5));

            Submit(root.Q<Button>("tab-controls"));
            Submit(forwardPrimary); yield return Press(InputKey.T);
            Submit(root.Q<Button>("binding-Up-pad"));
            InputSystem.QueueStateEvent(gamepad, new GamepadState().WithButton(GamepadButton.LeftShoulder));
            yield return null;
            InputSystem.QueueStateEvent(gamepad, new GamepadState());
            yield return null;
            Assert.That(preferences.Get<string>("input.bindings.Up.pad"), Is.EqualTo("<Gamepad>/leftShoulder"));
            Submit(root.Q<Button>("settings-apply"));
            Assert.That(forward.bindings[0].effectivePath, Is.EqualTo("<Keyboard>/t"));
            Assert.That(forward.bindings[2].effectivePath, Is.EqualTo("<Gamepad>/leftShoulder"));
        }

        IEnumerator CheckMovementLayouts(VisualElement root, VisualElement controls, string locale)
        {
            WritePreview($"settings-{locale}-movement.png");
            AssertControlsGeometry(controls, movement: true);
            root.style.width = 960; root.style.height = 600;
            yield return null; yield return null;
            WritePreview($"settings-{locale}-movement-small.png", root.worldBound);
            AssertControlsGeometry(controls, movement: true);
            root.style.width = 1264; root.style.height = 681;
            yield return null; yield return null;
        }

        static void AssertControlsGeometry(VisualElement page, bool movement = false)
        {
            static void Centered(VisualElement row, VisualElement control)
            {
                Assert.That(control, Is.Not.Null);
                Assert.That(control.worldBound.height, Is.GreaterThan(0));
                Assert.That(control.worldBound.center.y, Is.EqualTo(row.worldBound.center.y).Within(1f),
                    $"Vertical alignment of {control.name} {string.Join(" ", control.GetClasses())}");
            }

            var headers = page.Query(className: "option-controls-header").ToList()
                .Where(header => header.worldBound.height > 0).ToList();
            Assert.That(headers.Count, Is.EqualTo(movement ? 3 : 2));
            var firstReset = page.Q<Button>(className: "option-role-default-input");
            foreach (var header in headers)
            {
                Assert.That(header.ClassListContains("option-sky"), Is.True);
                Assert.That(header.layout.height, Is.EqualTo(36).Within(1f));
                Centered(header, header.Q<Label>(className: "option-title"));
                var buttons = header.Query<Button>(className: "option-button").ToList();
                Assert.That(buttons, Is.Not.Empty);
                foreach (var button in buttons)
                {
                    Centered(header, button);
                    var size = button.MeasureTextSize(button.text, 0, VisualElement.MeasureMode.Undefined,
                        0, VisualElement.MeasureMode.Undefined);
                    Assert.That(size.x, Is.LessThanOrEqualTo(button.contentRect.width + 1), button.text);
                    Assert.That(page.panel.Pick(button.worldBound.center), Is.SameAs(button), button.text);
                }
                Assert.That(buttons.Last().worldBound.xMax, Is.EqualTo(firstReset.worldBound.xMax).Within(1f));
                Assert.That(buttons.Last().worldBound.xMax, Is.LessThan(header.worldBound.xMax));
            }
            var panel = page.Q(className: "option-input-panel");
            Assert.That(panel, Is.Not.Null);
            Assert.That(panel.ClassListContains("option-flat"), Is.True);
            var flat = panel.worldBound;
            var inputs = panel.Query(className: "option-input-row").ToList();
            Assert.That(inputs.Count, Is.EqualTo(2));
            Assert.That(inputs[0].worldBound.yMax, Is.LessThanOrEqualTo(inputs[1].worldBound.yMin + 1));
            foreach (var row in inputs)
            {
                Assert.That(row.worldBound.yMin, Is.GreaterThanOrEqualTo(flat.yMin - 1));
                Assert.That(row.worldBound.yMax, Is.LessThanOrEqualTo(flat.yMax + 1));
                Assert.That(row.worldBound.xMin, Is.GreaterThanOrEqualTo(flat.xMin - 1));
                Assert.That(row.worldBound.xMax, Is.LessThanOrEqualTo(flat.xMax + 1));
                foreach (var (role, count) in new[] { ("option-label", 2), ("option-radio", 2), ("option-small", 4) })
                {
                    var parts = row.Query(className: role).ToList();
                    Assert.That(parts.Count, Is.EqualTo(count), role);
                    foreach (var part in parts) Centered(row, part);
                }
                Centered(row, row.Q<Slider>(className: "option-slider"));
            }
            if (!movement) return;
            var speeds = page.Q(className: "option-speed");
            Assert.That(speeds.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            var rows = speeds.Query(className: "option-camera-row").ToList()
                .Where(row => row.Q<Slider>(className: "option-speed-slider") != null).ToArray();
            Assert.That(rows.Length, Is.EqualTo(3));
            foreach (var row in rows)
            {
                var label = row.Q<Label>(className: "option-speed-label");
                var slider = row.Q<Slider>(className: "option-speed-slider");
                var value = row.Q<Label>(className: "option-camera-value");
                Centered(row, label);
                Centered(row, slider);
                Centered(row, value);
                Assert.That(slider.worldBound.xMin - label.worldBound.xMax, Is.GreaterThanOrEqualTo(6f), label.text);
                Assert.That(slider.worldBound.xMax, Is.LessThanOrEqualTo(value.worldBound.xMin + 1), value.text);
            }
        }

        static void AssertGameUiGeometry(VisualElement page)
        {
            foreach (var row in page.Query(className: "option-hud-setting").ToList())
                foreach (var label in row.Query<Label>().ToList())
                {
                    Assert.That(label.MeasureTextSize(label.text, 0, VisualElement.MeasureMode.Undefined,
                        0, VisualElement.MeasureMode.Undefined).x, Is.LessThanOrEqualTo(label.layout.width + 1), label.text);
                    Assert.That(label.worldBound.xMax, Is.LessThan(page.Q(className: "option-scaling").worldBound.xMin));
                }
            foreach (var row in page.Query(className: "option-movement").ToList())
            {
                var caption = row.Q<Label>(className: "option-label");
                Assert.That(caption.MeasureTextSize(caption.text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined).x, Is.LessThanOrEqualTo(caption.layout.width + 1));
                foreach (var choice in row.Query<Button>().ToList())
                    Assert.That(page.panel.Pick(choice.worldBound.center), Is.SameAs(choice), choice.name);
            }
            var title = page.Q<Label>(className: "option-floating-title");
            var tab = page.Q(className: "option-floating-tab");
            var measured = title.MeasureTextSize(title.text, 0, VisualElement.MeasureMode.Undefined,
                0, VisualElement.MeasureMode.Undefined);
            Assert.That(measured.x, Is.LessThanOrEqualTo(title.layout.width + 1));
            Assert.That(title.layout.xMax, Is.LessThanOrEqualTo(tab.layout.xMax - tab.resolvedStyle.unitySliceRight),
                "The display header must end before the angled part of the tab.");
            var slider = page.Q<Slider>(className: "option-scale-factor");
            var track = slider.Q(className: "unity-base-slider__tracker");
            var thumb = slider.Q(className: "unity-base-slider__dragger");
            Assert.That(thumb.worldBound.center.y, Is.EqualTo(track.worldBound.center.y).Within(1f),
                "Both arrows on the scale thumb must be equally far from the track.");
        }

        static void AssertBlockedHelpBeforeList(VisualElement page)
        {
            var help = page.Q<Label>(className: "option-blocked-help");
            var list = page.Q<ScrollView>(className: "option-role-blocked-players");
            var measured = help.MeasureTextSize(help.text, help.resolvedStyle.width,
                VisualElement.MeasureMode.Exactly, 0, VisualElement.MeasureMode.Undefined);
            Assert.That(measured.y, Is.LessThanOrEqualTo(help.resolvedStyle.height + 1), "All lines of the blocked-player help must fit.");
            Assert.That(list.worldBound.yMin - help.worldBound.yMax, Is.GreaterThanOrEqualTo(4f),
                "The blocked-player list must start below the help with visible spacing.");
        }

        [UnityTearDown]
        public IEnumerator Cleanup()
        {
            settings?.Dispose(); settings = null;
            if (keyboard != null && keyboard.added) InputSystem.RemoveDevice(keyboard);
            if (gamepad != null && gamepad.added) InputSystem.RemoveDevice(gamepad);
            if (Application.isPlaying) GameplayInput.Apply(SettingsPreferences.Defaults());
            if (owner) Object.DestroyImmediate(owner);
            if (panelSettings) Object.DestroyImmediate(panelSettings);
            if (target) { target.Release(); Object.DestroyImmediate(target); }
            if (Application.isPlaying) yield return new ExitPlayMode();
        }
        static void Submit(Button button)
        {
            Assert.That(button, Is.Not.Null);
            button.Focus();
            using (var evt = NavigationSubmitEvent.GetPooled()) { evt.target = button; button.SendEvent(evt); }
        }
        static void Key(VisualElement element, KeyCode key)
        {
            using (var evt = KeyDownEvent.GetPooled(new Event { type = EventType.KeyDown, keyCode = key })) { evt.target = element; element.SendEvent(evt); }
        }
        IEnumerator Press(InputKey key)
        {
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(key));
            yield return null;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            yield return null;
        }
        void ApplyBindings() => GameplayInput.Apply(settings.Preferences.Committed);
        void WritePreview(string name, Rect? viewport = null)
        {
            var previous = RenderTexture.active;
            var bounds = viewport ?? new Rect(0, 0, target.width, target.height);
            var image = new Texture2D(Mathf.RoundToInt(bounds.width), Mathf.RoundToInt(bounds.height), TextureFormat.RGBA32, false);
            try
            {
                RenderTexture.active = target;
                image.ReadPixels(new Rect(bounds.xMin, target.height - bounds.yMax, image.width, image.height), 0, 0);
                image.Apply();
                var pixels = image.GetPixels32();
                Assert.That(pixels.Where((_,i) => i % 64 == 0).Select(c => (c.r,c.g,c.b,c.a)).Distinct().Count(), Is.GreaterThan(20), "Panel capture must contain rendered artwork/text, not a cleared render target.");
                string directory = Path.GetFullPath(Path.Combine(Application.dataPath,"../Logs/MigrationPreview"));
                Directory.CreateDirectory(ContentPaths.FilePath(directory)); File.WriteAllBytes(ContentPaths.FilePath(Path.Combine(directory,name)),image.EncodeToPNG());
            }
            finally { RenderTexture.active = previous; Object.DestroyImmediate(image); }
        }
    }
}

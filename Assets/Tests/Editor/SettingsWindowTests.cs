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
        VisualElement root;
        SettingsWindow settings;
        Keyboard keyboard;
        Gamepad gamepad;
        int worldClicks;
        int unblocked;

        [UnityTest]
        public IEnumerator NativeWindowDropdownsLocalesCaptureAndModalPicking()
        {
            // A runtime PanelRenderer is required: an unattached VisualElement does not exercise picking,
            // resolved USS, popup positions, text/font layout or the actual UI rendering backend.
            UnityEditor.SceneManagement.EditorSceneManager.NewScene(UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single);
            yield return new EnterPlayMode();
            if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                Assert.Ignore("This acceptance test requires a graphics device; run without -nographics.");

            target = new RenderTexture(1920, 1080, 0, RenderTextureFormat.ARGB32);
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
            root = panel.Root;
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

            settings.Open(ChatCommandCatalog.Developer); yield return null; yield return null;
            var overlay = root.Q("settings-overlay");
            Assert.That(settings.Visible, Is.True);
            Assert.That(root.Q<Button>("tab-graphics").text, Is.EqualTo("GRAPHICS"));
            Assert.That(root.Q("settings-window").resolvedStyle.width, Is.EqualTo(1020).Within(.1f));
            Assert.That(root.Q("page-graphics").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            var effect = root.Q("page-graphics").Q(className: "option-motion-effect");
            Assert.That(effect.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(root.panel.Pick(new Vector2(4,4)), Is.SameAs(overlay), "The visible modal must absorb world clicks outside its window.");
            Assert.That(root.Q<Button>("settings-close").resolvedStyle.unitySliceLeft, Is.Zero,
                "A circular close icon must render as a single image.");
            AssertArtwork(root.Q("settings-frame"), "ui/en/option/outer-frame");
            WritePreview("settings-en-graphics.png");
            yield return CheckRenderer("en");
            yield return CheckShadowRefresh("en");
            yield return CheckUpscaling("en");
            yield return CheckTabs(root, "en", true);
            yield return CheckToonControls(root, "en");
            Assert.True(preferences.Get<bool>("graphics.ambient_occlusion"));
            var occlusionOff = root.Q<Button>("graphics.ambient_occlusion-off");
            Assert.That(root.panel.Pick(occlusionOff.worldBound.center), Is.SameAs(occlusionOff));
            Submit(occlusionOff);
            Assert.False(preferences.Get<bool>("graphics.ambient_occlusion"));
            Submit(root.Q<Button>("graphics.ambient_occlusion-on"));
            Assert.True(preferences.Get<bool>("graphics.ambient_occlusion"));

            Submit(root.Q<Button>("detail")); yield return null;
            var choices = root.Query<Button>(className:"option-choice").ToList();
            Assert.That(choices.Count, Is.EqualTo(5));
            Assert.That(root.panel.Pick(choices[4].worldBound.center), Is.SameAs(choices[4]),
                "The dropdown must receive clicks above the settings page.");
            Submit(choices[4]); yield return null;
            Assert.That(preferences.Get<int>("graphics.detail"), Is.EqualTo(4));
            Assert.That(preferences.Get<bool>("graphics.glow"), Is.False);
            Assert.False(preferences.Get<bool>("graphics.ambient_occlusion"));
            Assert.That((int)preferences.Committed["graphics"]["detail"], Is.EqualTo(2), "Graphics remain draft until Apply or Save.");
            Submit(root.Q<Button>("settings-apply"));
            Assert.That((int)preferences.Committed["graphics"]["detail"], Is.EqualTo(4));

            Submit(root.Q<Button>("tab-game-ui")); yield return null; yield return null;
            AssertGameUiGeometry(root.Q("page-game-ui"));
            WritePreview("settings-en-game-ui.png");
            Submit(root.Q<Button>("tab-gameplay")); yield return null; yield return null;
            var nanoScale = root.Q<Slider>(className: "option-nano-scale");
            Assert.That(root.panel.Pick(nanoScale.worldBound.center).GetFirstAncestorOfType<Slider>(), Is.SameAs(nanoScale));
            Assert.AreEqual(50, nanoScale.lowValue);
            Assert.AreEqual(100, nanoScale.highValue);
            Assert.AreEqual(100, nanoScale.value);
            nanoScale.value = 75;
            Assert.AreEqual("75%", root.Q<Label>(className: "option-nano-percent").text);
            Assert.AreEqual(75, preferences.Get<int>("display.nano_scale"));
            Assert.AreEqual(100, (int)preferences.Committed["display"]["nano_scale"]);
            yield return null; yield return null;
            WritePreview("settings-en-gameplay.png");
            Assert.That(preferences.Get<bool>("display.face_movement"), Is.True);
            Assert.That(preferences.Get<bool>("display.hide_idle_weapon"), Is.False);
            Assert.That(preferences.Get<bool>("display.head_tracking"), Is.False);
            Assert.False(preferences.Get<bool>("display.npc_head_tracking"));
            Submit(root.Q<Button>("display.npc_head_tracking-on"));
            Assert.True(preferences.Get<bool>("display.npc_head_tracking"));
            Assert.False(preferences.Get<bool>("display.head_tracking"));
            yield return null; yield return null;
            WritePreview("settings-en-npc-look.png");
            Submit(root.Q<Button>("display.head_tracking-on"));
            Assert.That(preferences.Get<bool>("display.head_tracking"), Is.True);
            Submit(root.Q<Button>("display.face_movement-off"));
            Submit(root.Q<Button>("display.hide_idle_weapon-on"));
            yield return null;
            Assert.That(preferences.Get<bool>("display.face_movement"), Is.False);
            Assert.That(preferences.Get<bool>("display.hide_idle_weapon"), Is.True);
            Submit(root.Q<Button>("display.face_movement-on"));
            Submit(root.Q<Button>("tab-controls")); yield return null; yield return null;
            WritePreview("settings-en-controls.png");
            AssertHeaders(root.Q("page-controls"), 1);
            keyboard = InputSystem.AddDevice<Keyboard>();
            yield return CheckDuplicateBinding(InputKey.W, "en");
            root.style.width = 800; root.style.height = 681;
            yield return null; yield return null;
            var warning = root.Q(className: "option-popup-message");
            var panelBounds = warning.Q(className: "ff-prompt-panel").worldBound;
            Assert.That(panelBounds.center.x, Is.EqualTo(root.worldBound.center.x).Within(1));
            Assert.That(panelBounds.width, Is.EqualTo(600).Within(1));
            WritePreview("settings-en-duplicate-binding-narrow.png");
            Submit(warning.Q<Button>(className: "option-message-ok"));
            yield return null;
            Assert.That(warning.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(root.panel.focusController.focusedElement, Is.SameAs(root.Q<Button>("binding-Down-primary")));
            WritePreview("settings-en-after-ok.png");
            root.style.width = 1264;
            yield return null; yield return null;
            Submit(root.Q<Button>("tab-game-ui")); yield return null; yield return null;
            var gameUi = root.Q("page-game-ui");
            var cameraOptions = gameUi.Q<Button>(className: "option-role-camera-settings");
            Submit(cameraOptions); yield return null; yield return null;
            WritePreview("settings-en-camera.png");
            AssertCameraGeometry(gameUi);
            Submit(gameUi.Q<Button>(className: "option-role-camera-back")); yield return null; yield return null;
            Assert.That(root.panel.focusController.focusedElement, Is.SameAs(cameraOptions));
            var adminTab = root.Q<Button>("tab-admin");
            var admin = root.Q("page-admin");
            Assert.That(root.panel.Pick(adminTab.worldBound.center), Is.SameAs(adminTab));
            Submit(adminTab); yield return null; yield return null;
            Assert.That(admin.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(admin.Q<Slider>(className: "option-walk").worldBound.width, Is.GreaterThan(0));
            foreach (string key in new[] { "graphics.wind", "graphics.toon_objects",
                "graphics.toon_ground", "display.technical_mission_sounds", "display.foot_ik", "display.moving_foot_ik",
                "display.npc_foot_ik", "display.skirt_fix" })
            {
                var on = admin.Q<Button>(key + "-on");
                Assert.That(root.panel.Pick(on.worldBound.center), Is.SameAs(on), key);
                Submit(on);
                Assert.True(preferences.Get<bool>(key));
            }
            Submit(admin.Q<Button>(className: "option-role-default-trials"));
            Assert.False(preferences.Get<bool>("graphics.toon_objects"));
            Assert.False(preferences.Get<bool>("graphics.toon_ground"));
            Assert.False(preferences.Get<bool>("display.npc_foot_ik"));
            Assert.False(preferences.Get<bool>("display.moving_foot_ik"));
            yield return null; yield return null;
            WritePreview("settings-en-admin.png");
            yield return CheckMovementLayouts(root, admin, "en");
            Submit(root.Q<Button>("tab-social")); yield return null;
            Assert.That(root.Q("page-social").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            AssertBlockedHelpBeforeList(root.Q("page-social"));
            WritePreview("settings-en-social.png");
            Submit(root.Q<Button>("tab-game-ui")); yield return null; yield return null;
            Assert.That(root.Q<Button>("text-locale").resolvedStyle.unitySliceRight, Is.EqualTo(27),
                "Narrow dropdowns must preserve the native arrow cap.");
            Submit(root.Q<Button>("text-locale")); yield return null;
            choices = root.Query<Button>(className:"option-choice").ToList();
            Assert.That(choices.Select(c => c.text), Is.EqualTo(new[] { "ENGLISH", "RUSSIAN" }));
            WritePreview("settings-en-language-dropdown.png");
            Submit(choices[1]); yield return null; yield return null;
            Assert.That(preferences.Get<string>("text_locale"), Is.EqualTo("ru"));
            Assert.That(preferences.Get<string>("voice_locale"), Is.EqualTo("en"));
            Assert.That(root.Q<Button>("settings-save").text, Is.EqualTo(LocalizationCatalog.Lookup("ui.option.save_exit", "ru")));
            Assert.That(root.Q<Button>("voice-locale").text, Is.EqualTo(LocalizationCatalog.Lookup("ui.option.language.english", "ru")));
            AssertGameUiGeometry(gameUi);
            var save = root.Q<Button>("settings-save");
            var saveSize = save.MeasureTextSize(save.text, 0, VisualElement.MeasureMode.Undefined, 0, VisualElement.MeasureMode.Undefined);
            Assert.That(saveSize.x, Is.LessThanOrEqualTo(save.resolvedStyle.width - save.resolvedStyle.paddingLeft - save.resolvedStyle.paddingRight + 1), "Russian Save and Exit must fit its original button rectangle.");
            yield return CheckTabs(root, "ru", true);
            Submit(root.Q<Button>("tab-audio")); yield return null; yield return null;
            var audio = root.Q("page-audio");
            AssertRanges(audio, 5);
            WritePreview("settings-ru-audio.png");
            foreach (var channel in new[] { "master", "effects", "voice", "ambient", "music" })
            {
                string key = "sound." + channel;
                Submit(audio.Q<Button>(key + "_enabled-off"));
                Assert.False(preferences.Get<bool>(key + "_enabled"));
                Submit(audio.Q<Button>(key + "_enabled-on"));
                var slider = audio.Q<Slider>(key);
                Assert.That(slider.Contains(root.panel.Pick(slider.worldBound.center)), Is.True);
                slider.value = 8;
                Assert.That(preferences.Get<int>(key), Is.EqualTo(8));
            }
            yield return null; yield return null;
            WritePreview("settings-ru-volume.png");
            Submit(root.Q<Button>("voice-locale")); yield return null;
            Assert.That(root.Query<Button>(className:"option-choice").ToList().Count, Is.EqualTo(2));
            WritePreview("settings-ru-voice-dropdown.png");
            Key(overlay, KeyCode.Escape); yield return null;
            Assert.That(settings.Visible, Is.True, "Escape first dismisses the dropdown, not the entire modal.");
            Assert.That(root.Query<Button>(className:"option-choice").ToList(), Is.Empty);

            Submit(audio.Q<Button>("voice-locale")); yield return null;
            Submit(root.Query<Button>(className: "option-choice").ToList()[1]);
            Submit(audio.Q<Button>("default-sound")); yield return null; yield return null;
            Assert.That(preferences.Get<string>("voice_locale"), Is.EqualTo("ru"));
            Assert.That(preferences.Get<int>("sound.voice"), Is.EqualTo(5));
            WritePreview("settings-ru-voice.png");

            Submit(root.Q<Button>("tab-social")); yield return null; yield return null;
            var social = root.Q("page-social");
            AssertBlockedHelpBeforeList(social);
            WritePreview("settings-ru-social.png");
            Assert.False(social.Q<Button>("unignore").enabledSelf);
            unblocked = -1;
            settings.UnignoreRequested += slot => unblocked = slot;
            settings.SetBlockedPlayers(new[] { (3, "Александр"), (7, "Sky Runner") });
            yield return null; yield return null;
            Submit(social.Q<Button>(className: "option-blocked-player"));
            yield return null; yield return null;
            WritePreview("settings-ru-blocked.png");
            Submit(social.Q<Button>("unignore"));
            Assert.That(unblocked, Is.EqualTo(3));
            settings.SetBlockedPlayers(System.Array.Empty<(int, string)>());
            Assert.False(social.Q<Button>("unignore").enabledSelf);
            foreach (var request in new[] { "group", "buddy", "trade" })
            {
                Submit(social.Q<Button>("social." + request + "-off"));
                Assert.False(preferences.Get<bool>("social." + request));
            }
            Submit(social.Q<Button>("default-social"));
            Assert.True(preferences.Get<bool>("social.group"));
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
            Submit(social.Q<Button>("default-colors"));
            Assert.That(preferences.Get<int>("colors.general"), Is.EqualTo(1));
            Submit(root.Q<Button>("tab-game-ui")); yield return null; yield return null;
            AssertGameUiGeometry(gameUi);
            WritePreview("settings-ru-game-ui.png");
            foreach (var key in new[] { "player_status", "minimap", "nano_hud", "compass", "journal_new_text_only" })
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
            Assert.True(preferences.Get<bool>("display.journal_new_text_only"));
            Assert.That(preferences.Get<bool>("display.nano_hud_auto"), Is.False);
            Assert.True(preferences.Get<bool>("display.head_tracking"));
            Submit(root.Q<Button>("tab-gameplay")); yield return null; yield return null;
            Submit(root.Q<Button>("default-gameplay")); yield return null; yield return null;
            Assert.False(preferences.Get<bool>("display.head_tracking"));
            Assert.AreEqual(100, nanoScale.value);
            Assert.AreEqual("100%", root.Q<Label>(className: "option-nano-percent").text);
            WritePreview("settings-ru-gameplay.png");
            Submit(root.Q<Button>("tab-controls")); yield return null; yield return null;
            var controls = root.Q("page-controls");
            WritePreview("settings-ru-controls.png");
            AssertHeaders(controls, 1);
            Assert.That(controls.Q<Button>("pad-profile"), Is.Null);
            var mappings = controls.Q<ScrollView>("key-mappings");
            foreach (var group in mappings.Query(className: "option-mapping-group").ToList())
            {
                foreach (var column in new[] { "primary", "alternate", "pad" })
                {
                    var caption = group.Q<Label>(className: "option-mapping-" + column);
                    var binding = group.Q<Button>(className: "option-mapping-" + column);
                    Assert.That(caption.worldBound.center.x, Is.EqualTo(binding.worldBound.center.x).Within(1));
                }
            }
            mappings.ScrollTo(controls.Q<Button>("binding-VehicleToggle-pad"));
            yield return null; yield return null;
            WritePreview("settings-ru-controls-bottom.png");
            mappings.scrollOffset = Vector2.zero;
            Submit(adminTab); yield return null; yield return null;
            var speeds = admin.Q(className: "option-speed");
            Assert.That(speeds.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(controls.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            yield return CheckMovementLayouts(root, admin, "ru");
            WritePreview("settings-ru-admin.png");
            var sensation = admin.Q<Button>(className: "option-role-sensation");
            Assert.That(root.panel.Pick(sensation.worldBound.center), Is.SameAs(sensation));
            Submit(sensation);
            yield return null; yield return null;
            var curveRows = root.Q<ScrollView>(className: "option-curve-rows");
            Assert.That(curveRows.childCount, Is.EqualTo(1));
            curveRows.Q<TextField>(className: "option-curve-fov").value = "-5";
            Submit(root.Q<Button>(className: "option-role-add-point"));
            yield return null; yield return null;
            Assert.That(curveRows.childCount, Is.EqualTo(2));
            curveRows[1].Q<TextField>(className: "option-curve-blur").value = "35,5";
            curveRows[1].Q<TextField>(className: "option-curve-fov").value = "9";
            yield return null; yield return null;
            WritePreview("settings-ru-speed-curve.png");
            Submit(root.Q<Button>(className: "option-role-keep-curve"));
            yield return null; yield return null;
            Assert.That(preferences.Get<float>("movement.speed_curve[1].blur"), Is.EqualTo(35.5f));
            Submit(root.Q<Button>("tab-graphics"));
            yield return null; yield return null;
            Assert.That(effect.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(preferences.Get<bool>("graphics.speed_effect"), Is.True);
            AssertPage(root.Q("page-graphics"));
            var preset = preferences.Get<int>("graphics.detail");
            Submit(effect.Q<Button>("graphics.speed_effect-off"));
            Assert.That(preferences.Get<bool>("graphics.speed_effect"), Is.False);
            Assert.That(preferences.Get<int>("graphics.detail"), Is.EqualTo(preset));
            yield return null; yield return null;
            WritePreview("settings-ru-speed-effect.png");
            Submit(adminTab);
            yield return null; yield return null;
            foreach (var slider in speeds.Query<Slider>().ToList())
                Assert.That(root.panel.Pick(slider.worldBound.center).GetFirstAncestorOfType<Slider>(), Is.SameAs(slider));
            var walk = admin.Q<Slider>(className: "option-walk");
            Assert.That(root.panel.Pick(walk.worldBound.center).GetFirstAncestorOfType<Slider>(), Is.SameAs(walk));
            walk.value = 173;
            speeds.Q<Slider>(className: "option-uphill").value = 1010;
            speeds.Q<Slider>(className: "option-rollback").value = 780;
            Assert.That(preferences.Get<int>("movement.walk_speed"), Is.EqualTo(173));
            using (var move = NavigationMoveEvent.GetPooled(Vector2.right))
            {
                move.target = walk;
                walk.SendEvent(move);
            }
            Assert.That(preferences.Get<int>("movement.walk_speed"), Is.EqualTo(174));
            Submit(admin.Q<Button>(className: "option-role-default-walk"));
            Assert.That(preferences.Get<int>("movement.walk_speed"), Is.EqualTo(170));
            Assert.That(preferences.Get<int>("movement.uphill_penalty"), Is.EqualTo(1010));
            Assert.That(preferences.Get<int>("movement.rollback_acceleration"), Is.EqualTo(780));
            Submit(speeds.Q<Button>(className: "option-role-default-board"));
            Assert.That(preferences.Get<int>("movement.uphill_penalty"), Is.EqualTo(720));
            Assert.That(preferences.Get<int>("movement.rollback_acceleration"), Is.EqualTo(500));
            Submit(root.Q<Button>("tab-game-ui")); yield return null; yield return null;
            Submit(cameraOptions); yield return null; yield return null;
            var cameraPanel = gameUi.Q(className: "option-camera");
            var adminCamera = gameUi.Q(className: "option-admin-camera");
            Assert.That(cameraPanel.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            Assert.That(controls.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            AssertCameraGeometry(gameUi);
            AssertRanges(gameUi.Q(className: "option-input-panel"), 2);
            Submit(gameUi.Q<Button>("input.invert_y-on"));
            gameUi.Q<Slider>("input.pad_sensitivity").value = 8;
            Assert.True(preferences.Get<bool>("input.invert_y"));
            Submit(gameUi.Q<Button>("default-input"));
            Assert.False(preferences.Get<bool>("input.invert_y"));
            Assert.That(preferences.Get<int>("input.pad_sensitivity"), Is.EqualTo(5));
            Submit(cameraPanel.Q<Button>("camera.follow-on"));
            var disableVehicleFollow = cameraPanel.Q<Button>("camera.vehicle_follow-off");
            Assert.AreSame(disableVehicleFollow, root.panel.Pick(disableVehicleFollow.worldBound.center));
            Assert.True(preferences.Get<bool>("camera.vehicle_follow"));
            Submit(disableVehicleFollow);
            Submit(cameraPanel.Q<Button>("camera.combat_focus-on"));
            cameraPanel.Q<Slider>("camera.fov").value = 60;
            cameraPanel.Q<Slider>("camera.vehicle.near_x").value = 40;
            yield return null;
            Assert.That(preferences.Get<bool>("camera.follow"), Is.True);
            Assert.False(preferences.Get<bool>("camera.vehicle_follow"));
            Assert.That(preferences.Get<bool>("camera.combat_focus"), Is.True);
            Assert.That(preferences.Get<int>("camera.fov"), Is.EqualTo(60));
            Assert.That(preferences.Get<int>("camera.vehicle.near_x"), Is.EqualTo(40));
            Assert.That(preferences.Get<int>("camera.foot.near_x"), Is.Zero);
            var dialogue = cameraPanel.Q<Button>(className: "option-role-dialogue");
            var distance = adminCamera.Q<Slider>("camera.shoulder_distance");
            Assert.False(distance.enabledInHierarchy);
            Submit(dialogue); yield return null;
            var dialogueChoices = root.Query<Button>(className: "option-choice").ToList();
            Assert.That(dialogueChoices.Select(button => button.text), Is.EqualTo(new[] { "Обычный", "Восьмёрка", "Без движения" }));
            WritePreview("settings-ru-dialogue-camera.png");
            Submit(dialogueChoices[1]); yield return null;
            Assert.True(distance.enabledInHierarchy);
            Assert.That(root.panel.Pick(distance.worldBound.center).GetFirstAncestorOfType<Slider>(), Is.SameAs(distance));
            distance.value = 140;
            Assert.IsNull(adminCamera.Q<Button>("camera.npc_dialogue_look-on"));
            yield return null; yield return null;
            WritePreview("settings-ru-shoulder-camera.png");
            Submit(adminCamera.Q<Button>("camera.secret-on"));
            Assert.That(preferences.Get<int>("camera.dialogue"), Is.EqualTo(1));
            Assert.That(preferences.Get<int>("camera.shoulder_distance"), Is.EqualTo(140));
            Assert.That(preferences.Get<bool>("camera.secret"), Is.True);
            Assert.False(cameraPanel.enabledInHierarchy);
            Assert.False(distance.enabledInHierarchy);
            Assert.True(adminCamera.Q<Button>("camera.secret-off").enabledInHierarchy);
            yield return null; yield return null;
            WritePreview("settings-ru-admin-camera.png");
            WritePreview("settings-ru-camera.png");
            AssertCameraGeometry(gameUi);
            Submit(adminCamera.Q<Button>("camera.secret-off"));
            Assert.True(cameraPanel.enabledInHierarchy);
            Assert.True(distance.enabledInHierarchy);
            Assert.AreEqual(60, preferences.Get<int>("camera.fov"));
            Submit(adminCamera.Q<Button>("camera.secret-on"));
            Submit(gameUi.Q<Button>(className: "option-role-default-camera")); yield return null;
            Assert.True(preferences.Get<bool>("camera.vehicle_follow"));
            Assert.That(preferences.Get<int>("camera.fov"), Is.EqualTo(45));
            Assert.That(preferences.Get<int>("camera.dialogue"), Is.Zero);
            Assert.True(preferences.Get<bool>("camera.secret"));
            Assert.AreEqual(140, preferences.Get<int>("camera.shoulder_distance"));
            Submit(adminCamera.Q<Button>(className: "option-role-default-admin-camera"));
            Assert.AreEqual(120, preferences.Get<int>("camera.shoulder_distance"));
            Assert.That(preferences.Get<bool>("camera.secret"), Is.False);
            Assert.True(cameraPanel.enabledInHierarchy);
            Key(overlay, KeyCode.Escape); yield return null; yield return null;
            Assert.That(gameUi.Q(className: "option-camera-view").resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(root.panel.focusController.focusedElement, Is.SameAs(cameraOptions));
            Submit(root.Q<Button>("tab-controls")); yield return null; yield return null;
            var forwardPrimary = root.Q<Button>("binding-Up-primary");
            gamepad = InputSystem.AddDevice<Gamepad>();
            yield return CheckLightBar(preferences);
            yield return CheckBindingCapture(preferences);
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
            yield return CheckDuplicateBinding(InputKey.T, "ru");
            Assert.That(preferences.Get<string>("input.bindings.Down.primary"), Is.EqualTo("<Keyboard>/s"));
            Assert.That(forwardPrimary.enabledInHierarchy, Is.False, "Bindings beneath the modal must be inert.");
            root.style.width = 1920; root.style.height = 1080;
            yield return null; yield return null;
            WritePreview("settings-ru-duplicate-binding-1920x1080.png");
            Key(overlay, KeyCode.Escape); yield return null;
            Assert.That(forwardPrimary.enabledInHierarchy, Is.True);
            Assert.That(root.panel.focusController.focusedElement, Is.SameAs(root.Q<Button>("binding-Down-primary")));
            WritePreview("settings-ru-after-escape.png");
            root.style.width = 1264; root.style.height = 681;
            Key(overlay, KeyCode.Escape); yield return null;
            Assert.That(settings.Visible, Is.False);
            Assert.That((string)preferences.Committed["input"]["bindings"]["Up"]["primary"], Is.EqualTo("<Keyboard>/w"), "Closing discards uncommitted mapping edits.");
            Assert.That(root.panel.Pick(new Vector2(4,4)), Is.SameAs(worldButton), "Closing restores the world hit-test surface.");
            Submit(worldButton); Assert.That(worldClicks, Is.EqualTo(1));
            settings.Open(); yield return null;
            Assert.That(root.Q("page-graphics").resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            yield return CheckTabs(root, "ru", false);
            AssertRanges(root.Q("page-graphics"), 2);
            WritePreview("settings-ru-graphics.png");
            yield return CheckRenderer("ru");
            yield return CheckShadowRefresh("ru");
            yield return CheckUpscaling("ru");
            yield return CheckToonControls(root, "ru");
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
            Assert.That(adminTab.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.False(adminTab.enabledSelf);
            Assert.That(admin.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.IsNull(controls.Q(className: "option-walk-row"));
            Assert.IsNull(controls.Q(className: "option-speed"));
            Assert.IsNull(controls.Q("camera.secret-on"));
            Submit(root.Q<Button>("tab-game-ui")); yield return null; yield return null;
            Submit(cameraOptions); yield return null; yield return null;
            Assert.That(adminCamera.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
            Assert.That(adminCamera.Q<Button>("camera.secret-on").worldBound.width, Is.Zero);
            Assert.IsNull(adminCamera.Q<Button>("camera.npc_dialogue_look-on"));
            WritePreview("settings-ru-camera-player.png");

            Submit(root.Q<Button>("tab-graphics")); yield return null;
            Assert.That(root.Q<Button>("graphics.toon_ground-on").worldBound.width, Is.Zero);
            Submit(root.Q<Button>("graphics.cel_shading-on"));
            Submit(root.Q<Button>("settings-save"));
            Assert.False(settings.Visible);
            settings.Open();
            yield return null; yield return null;
            Assert.True(root.Q<Button>("graphics.toon_ground-off").ClassListContains("selected"));
            Assert.True(root.Q<Button>("graphics.cel_shading-on").ClassListContains("selected"));
            Assert.True(root.Q<Button>("graphics.toon_objects-off").ClassListContains("selected"));
            WritePreview("settings-ru-toon-reopened.png");
            Submit(root.Q<Button>("default-graphics"));
            Assert.False(preferences.Get<bool>("graphics.toon_ground"));
            Assert.False(preferences.Get<bool>("graphics.cel_shading"));
            Assert.False((bool)preferences.Committed["graphics"]["toon_ground"]);
            Assert.True((bool)preferences.Committed["graphics"]["cel_shading"]);
            Submit(root.Q<Button>("settings-apply"));
            Assert.False((bool)preferences.Committed["graphics"]["toon_ground"]);
            Assert.False((bool)preferences.Committed["graphics"]["cel_shading"]);
            yield return null; yield return null;
            WritePreview("settings-ru-toon-reset.png");
            settings.Close();
            settings.Open(ChatCommandCatalog.Developer);
            yield return CheckTabs(root, "ru", true, 1920, 1080);
            preferences.Set("movement.speed_curve[0].blur", 30f);
            preferences.Apply();
            settings.Close();
            settings.Open();
            yield return null; yield return null;
            Assert.That(effect.ClassListContains("option-effect-available"), Is.True);
            Assert.That(effect.resolvedStyle.display, Is.EqualTo(DisplayStyle.None));
        }

        IEnumerator CheckTabs(VisualElement root, string locale, bool admin, int width = 960, int height = 600)
        {
            root.style.width = width;
            root.style.height = height;
            yield return null; yield return null;
            var tabs = root.Query<Button>(className: "option-tab").ToList().Where(b => b.enabledSelf).ToList();
            Assert.That(tabs.Count, Is.EqualTo(admin ? 7 : 6));
            foreach (var tab in tabs)
            {
                Assert.That(root.panel.Pick(tab.worldBound.center), Is.SameAs(tab), tab.name);
                Submit(tab);
                yield return null; yield return null;
                string name = tab.name.Substring(4);
                var page = root.Q("page-" + name);
                Assert.That(page.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(root.Query(className: "option-page--selected").ToList(), Is.EquivalentTo(new[] { page }));
                var role = admin ? "admin" : "player";
                WritePreview($"settings-{locale}-{role}-{name}-{width}x{height}.png");
                foreach (var button in tabs)
                {
                    Assert.That(root.panel.Pick(button.worldBound.center), Is.SameAs(button), button.name);
                    AssertCaption(button);
                }
                AssertPage(page);
                if (name == "graphics") AssertGraphicsColumns(page);
                if (name == "game-ui")
                {
                    Submit(page.Q<Button>(className: "option-role-camera-settings"));
                    yield return null; yield return null;
                    WritePreview($"settings-{locale}-{role}-camera-{width}x{height}.png");
                    AssertPage(page);
                    Assert.That(page.Q(className: "option-admin-camera").resolvedStyle.display,
                        Is.EqualTo(admin ? DisplayStyle.Flex : DisplayStyle.None));
                }
            }
            root.style.width = 1264;
            root.style.height = 681;
            Submit(root.Q<Button>("tab-graphics"));
            yield return null; yield return null;
        }

        static void AssertCaption(TextElement text)
        {
            if (string.IsNullOrEmpty(text.text) || text.worldBound.width <= 0) return;
            bool wrap = text.resolvedStyle.whiteSpace == WhiteSpace.Normal;
            var size = text.MeasureTextSize(text.text, text.contentRect.width,
                wrap ? VisualElement.MeasureMode.Exactly : VisualElement.MeasureMode.Undefined,
                0, VisualElement.MeasureMode.Undefined);
            Assert.That(size.x, Is.LessThanOrEqualTo(text.contentRect.width + 1), text.text);
            Assert.That(size.y, Is.LessThanOrEqualTo(text.contentRect.height + 1), text.text);
        }

        static void AssertPage(VisualElement page)
        {
            foreach (var caption in page.Query<TextElement>().ToList()) AssertCaption(caption);
            foreach (var button in page.Query<Button>().ToList())
            {
                if (button.worldBound.width <= 0 || !button.enabledInHierarchy ||
                    button.GetFirstAncestorOfType<ScrollView>() != null) continue;
                Assert.That(page.panel.Pick(button.worldBound.center), Is.SameAs(button), button.name + button.text);
            }
        }

        static void AssertGraphicsColumns(VisualElement page)
        {
            var left = page.Q(className: "option-video-panel");
            var right = page.Q(className: "option-effects-panel");
            Assert.That(left.worldBound.xMax, Is.LessThan(right.worldBound.xMin));
            var quality = left.Q(className: "option-video-section--lower");
            var stylization = right.Q(className: "option-video-section--lower");
            Assert.That(quality.worldBound.yMin, Is.EqualTo(stylization.worldBound.yMin).Within(1));
            Assert.That(left.Q<Button>("resolution"), Is.Not.Null);
            foreach (string key in new[] { "anisotropic", "vegetation", "fade" })
                Assert.That(quality.Q<Button>("graphics." + key + "-on"), Is.Not.Null, key);
            foreach (string key in new[] { "glow", "ambient_occlusion", "speed_effect" })
                Assert.That(right.Q<Button>("graphics." + key + "-on"), Is.Not.Null, key);
            foreach (string key in new[] { "toon", "outline_objects", "outline_ground", "grass_npcs", "cel_shading" })
                Assert.That(stylization.Q<Button>("graphics." + key + "-on"), Is.Not.Null, key);
        }

        static void AssertRanges(VisualElement page, int count)
        {
            var labels = page.Query<Label>(className: "option-slider-range-start").ToList();
            var sliders = page.Query<Slider>(className: "option-slider").ToList();
            Assert.That(labels.Count, Is.EqualTo(count));
            Assert.That(sliders.Count, Is.EqualTo(count));
            Assert.That(labels.Zip(sliders, (label, slider) => slider.worldBound.xMin - label.worldBound.xMax),
                Is.All.GreaterThanOrEqualTo(6f), "Range captions must clear their tracks.");
        }

        IEnumerator CheckToonControls(VisualElement root, string locale)
        {
            foreach (string key in new[] { "outline_objects", "outline_ground", "grass_npcs", "cel_shading" })
            {
                var on = root.Q<Button>("graphics." + key + "-on");
                var off = root.Q<Button>("graphics." + key + "-off");
                Assert.That(root.panel.Pick(on.worldBound.center), Is.SameAs(on));
                Assert.That(root.panel.Pick(off.worldBound.center), Is.SameAs(off));
                Assert.That(off.ClassListContains("selected"), Is.True);
                Submit(on);
                Assert.True(settings.Preferences.Get<bool>("graphics." + key));
                Assert.False((bool)settings.Preferences.Committed["graphics"][key]);
                Assert.That(on.ClassListContains("selected"), Is.True);
                yield return null; yield return null;
                WritePreview($"settings-{locale}-{key}.png");
            }
            root.style.width = 960; root.style.height = 600;
            yield return null; yield return null;
            WritePreview($"settings-{locale}-toon-small.png");
            foreach (var row in root.Query(className: "option-graphics-switch").ToList())
            {
                foreach (var button in row.Query<Button>().ToList())
                    Assert.That(root.panel.Pick(button.worldBound.center), Is.SameAs(button), button.name);
                foreach (var label in row.Query<Label>().ToList())
                    Assert.That(label.MeasureTextSize(label.text, 0, VisualElement.MeasureMode.Undefined,
                        0, VisualElement.MeasureMode.Undefined).x, Is.LessThanOrEqualTo(label.layout.width + 1), label.text);
            }
            Submit(root.Q<Button>("graphics.outline_objects-off"));
            Assert.True(settings.Preferences.Get<bool>("graphics.outline_ground"));
            Assert.False(settings.Preferences.Get<bool>("graphics.outline_objects"));
            Submit(root.Q<Button>("graphics.outline_ground-off"));
            Submit(root.Q<Button>("graphics.grass_npcs-off"));
            Assert.False(settings.Preferences.Get<bool>("graphics.grass_npcs"));
            Assert.IsNull(root.Q("page-graphics").Q<Button>("graphics.toon_objects-on"));
            Assert.IsNull(root.Q("page-graphics").Q<Button>("graphics.toon_ground-on"));
            Assert.True(settings.Preferences.Get<bool>("graphics.cel_shading"));
            Submit(root.Q<Button>("graphics.cel_shading-off"));
            Assert.False(settings.Preferences.Get<bool>("graphics.cel_shading"));
            root.style.width = 1264; root.style.height = 681;
            yield return null; yield return null;
        }

        IEnumerator CheckMovementLayouts(VisualElement root, VisualElement admin, string locale)
        {
            WritePreview($"settings-{locale}-movement.png");
            AssertMovementGeometry(admin);
            var on = admin.Q<Button>("display.moving_foot_ik-on");
            var off = admin.Q<Button>("display.moving_foot_ik-off");
            Assert.True(off.ClassListContains("selected"));
            Assert.That(root.panel.Pick(on.worldBound.center), Is.SameAs(on));
            Submit(on);
            yield return null; yield return null;
            Assert.True(on.ClassListContains("selected"));
            Assert.True(settings.Preferences.Get<bool>("display.moving_foot_ik"));
            Assert.False(settings.Preferences.Get<bool>("display.foot_ik"));
            Assert.False(settings.Preferences.Get<bool>("display.npc_foot_ik"));
            WritePreview($"settings-{locale}-moving-feet-on.png");
            root.style.width = 960; root.style.height = 600;
            yield return null; yield return null;
            AssertMovementGeometry(admin);
            Assert.That(root.panel.Pick(off.worldBound.center), Is.SameAs(off));
            Submit(off);
            yield return null; yield return null;
            Assert.True(off.ClassListContains("selected"));
            Assert.False(settings.Preferences.Get<bool>("display.moving_foot_ik"));
            WritePreview($"settings-{locale}-movement-small.png");
            var trigger = admin.Q<Button>(className: "option-role-compass-priorities");
            Assert.That(root.panel.Pick(trigger.worldBound.center), Is.SameAs(trigger));
            Submit(trigger);
            yield return null; yield return null;
            var dialog = settings.ActiveDialog;
            Assert.That(dialog, Is.Not.Null);
            Assert.True(settings.BlocksTabNavigation);
            Assert.True(dialog.Contains(root.panel.Pick(trigger.worldBound.center)) || root.panel.Pick(trigger.worldBound.center) == dialog);
            var cells = dialog.Query(className: "option-compass-cell").ToList();
            Assert.AreEqual(GameplayCompass.IconOrder.Length, cells.Count);
            foreach (var cell in cells)
            {
                Assert.That(cell.Q<Image>().image, Is.Not.Null);
                var input = cell.Q<TextField>();
                Assert.That(input.Contains(root.panel.Pick(input.worldBound.center)), Is.True);
            }
            WritePreview($"settings-{locale}-compass-priorities.png");
            var tracked = cells[0].Q<TextField>();
            var confirm = dialog.Q<Button>(className: "option-role-keep-compass");
            tracked.value = "-1";
            Submit(confirm);
            Assert.That(settings.ActiveDialog, Is.SameAs(dialog));
            Assert.True(tracked.ClassListContains("option-compass-invalid"));
            tracked.value = "5";
            string original = settings.CompassFile;
            string file = settings.CompassFile = Path.GetTempFileName();
            try
            {
                Submit(dialog.Q<Button>(className: "option-role-export-compass"));
                tracked.value = "4";
                Submit(dialog.Q<Button>(className: "option-role-import-compass"));
                Assert.AreEqual("5", tracked.value);
                File.WriteAllText(file, "{}");
                Submit(dialog.Q<Button>(className: "option-role-import-compass"));
                Assert.AreEqual("5", tracked.value);
                Assert.That(dialog.Q<Label>(className: "option-compass-feedback").text, Does.Contain(file));
            }
            finally
            {
                settings.CompassFile = original;
                File.Delete(file);
            }
            Submit(confirm);
            yield return null;
            Assert.IsNull(settings.ActiveDialog);
            Assert.That(root.panel.focusController.focusedElement, Is.SameAs(trigger));
            Assert.AreEqual(5, settings.Preferences.Get<int>("compass_priorities.2"));
            Assert.AreEqual(0, (int)settings.Preferences.Committed["compass_priorities"]["2"]);
            Submit(trigger);
            yield return null;
            Submit(dialog.Q<Button>(className: "option-role-reset-compass"));
            Assert.AreEqual("0", tracked.value);
            settings.GoBack();
            Assert.AreEqual(5, settings.Preferences.Get<int>("compass_priorities.2"));
            Submit(trigger);
            yield return null;
            Submit(dialog.Q<Button>(className: "option-role-reset-compass"));
            Submit(confirm);
            root.style.width = 1264; root.style.height = 681;
            yield return null; yield return null;
        }

        static void Centered(VisualElement row, VisualElement control)
        {
            Assert.That(control, Is.Not.Null);
            Assert.That(control.worldBound.height, Is.GreaterThan(0));
            Assert.That(control.worldBound.center.y, Is.EqualTo(row.worldBound.center.y).Within(1f),
                $"Vertical alignment of {control.name} {string.Join(" ", control.GetClasses())}");
        }

        static void AssertHeaders(VisualElement page, int count)
        {
            var headers = page.Query(className: "option-controls-header").ToList()
                .Where(header => header.worldBound.height > 0).ToList();
            Assert.That(headers.Count, Is.EqualTo(count));
            var firstReset = headers[0].Query<Button>(className: "option-button").ToList().Last();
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
        }

        static void AssertCameraGeometry(VisualElement page)
        {
            AssertHeaders(page.Q(className: "option-camera-view"), 2);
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
        }

        static void AssertMovementGeometry(VisualElement page)
        {
            AssertHeaders(page, 3);
            foreach (var key in new[] { "foot_ik", "moving_foot_ik" })
            {
                var row = page.Q<Button>($"display.{key}-on").parent;
                var caption = row.Q<Label>(className: "option-label");
                var size = caption.MeasureTextSize(caption.text, 0, VisualElement.MeasureMode.Undefined,
                    0, VisualElement.MeasureMode.Undefined);
                Assert.That(size.x, Is.LessThanOrEqualTo(caption.contentRect.width + 1), caption.text);
            }
            Assert.That(page.Q(className: "option-trials").worldBound.yMax, Is.LessThanOrEqualTo(page.worldBound.yMax));
            var speeds = page.Q(className: "option-speed");
            Assert.That(speeds.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex));
            var rows = speeds.Query(className: "option-camera-row").ToList()
                .Where(row => row.Q<Slider>(className: "option-speed-slider") != null).ToArray();
            Assert.That(rows.Length, Is.EqualTo(2));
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
            var display = page.Q(className: "option-display-background");
            foreach (var row in page.Query(className: "option-display-row").ToList())
            {
                Assert.That(row.worldBound.yMax, Is.LessThanOrEqualTo(display.worldBound.yMax));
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
            Assert.That(title.worldBound.xMax, Is.LessThanOrEqualTo(tab.worldBound.xMax - tab.resolvedStyle.unitySliceRight),
                "The display header must end before the angled part of the tab.");
            var slider = page.Q<Slider>(className: "option-scale-factor");
            var value = page.Q<Label>(className: "option-scale-value");
            Assert.AreEqual(Mathf.RoundToInt(slider.value * 100) + "%", value.text);
            Assert.That(value.worldBound.xMin, Is.GreaterThanOrEqualTo(slider.worldBound.xMax - 1));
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
        IEnumerator CheckLightBar(SettingsPreferences preferences)
        {
            var brightness = root.Q<Slider>("input.light_bar");
            Assert.That(brightness.value, Is.EqualTo(100));
            // The Editor can route queued keys to its own buffer. Inject each tap
            // into one player input update, before the focused slider reads it.
            int step = 0;
            void TapSlider()
            {
                if (InputState.currentUpdateType != InputUpdateType.Dynamic) return;
                switch (step++)
                {
                    case 0: InputState.Change(keyboard, new KeyboardState(InputKey.LeftArrow)); break;
                    case 1: InputState.Change(keyboard, new KeyboardState()); break;
                    case 2:
                        brightness.AddToClassList(SettingsWindow.EditingSlider);
                        InputState.Change(gamepad, new GamepadState(GamepadButton.DpadLeft));
                        break;
                    case 3: InputState.Change(gamepad, new GamepadState()); break;
                }
            }
            InputSystem.onAfterUpdate += TapSlider;
            try
            {
                brightness.Focus();
                Assert.AreSame(brightness, root.panel.focusController.focusedElement);
                for (int i = 0; i < 30 && step < 4; i++)
                {
                    yield return null;
                    if (step == 2) Assert.AreEqual(99, preferences.Get<int>("input.light_bar"));
                }
                Assert.GreaterOrEqual(step, 4);
                Assert.AreSame(brightness, root.panel.focusController.focusedElement);
            }
            finally { InputSystem.onAfterUpdate -= TapSlider; }
            Assert.AreEqual(98, preferences.Get<int>("input.light_bar"));
            Assert.AreEqual("98%", brightness.parent.Q<Label>(className: "option-nano-percent").text);
            WritePreview("settings-ru-light-bar.png");
            Submit(root.Q<Button>(className: "option-role-default-light"));
            Assert.AreEqual(100, preferences.Get<int>("input.light_bar"));
        }

        IEnumerator CheckBindingCapture(SettingsPreferences preferences)
        {
            Submit(root.Q<Button>("binding-Jump-pad"));
            yield return Press(InputKey.Escape);
            Assert.True(settings.Visible);
            Assert.False(settings.CapturingBinding);
            Assert.AreEqual("<Gamepad>/buttonSouth", preferences.Get<string>("input.bindings.Jump.pad"));
            Submit(root.Q<Button>("binding-Jump-pad"));
            yield return Press(InputKey.Backspace);
            Assert.AreEqual("", preferences.Get<string>("input.bindings.Jump.pad"));
            Submit(root.Q<Button>("binding-Jump-pad"));
            InputSystem.QueueStateEvent(gamepad, new GamepadState(GamepadButton.DpadDown));
            yield return null;
            InputSystem.QueueStateEvent(gamepad, new GamepadState());
            yield return null;
            Assert.AreEqual("<Gamepad>/dpad/down", preferences.Get<string>("input.bindings.Jump.pad"));
            var mouse = InputSystem.AddDevice<Mouse>();
            try
            {
                Submit(root.Q<Button>("binding-ZoomIn-primary"));
                InputSystem.QueueStateEvent(mouse, new MouseState { scroll = Vector2.up * 120 });
                yield return null;
                Assert.False(settings.CapturingBinding && root.Q<Label>("capture-prompt").text.Length > 0);
                Assert.AreEqual("<Mouse>/scroll/up", preferences.Get<string>("input.bindings.ZoomIn.primary"));
                yield return null;
                Submit(root.Q<Button>("binding-CameraRight-alternate"));
                InputSystem.QueueStateEvent(mouse, new MouseState { delta = Vector2.right });
                yield return null;
                Assert.True(settings.CapturingBinding);
                InputSystem.QueueStateEvent(mouse, new MouseState().WithButton(UnityEngine.InputSystem.LowLevel.MouseButton.Back));
                yield return null;
                Assert.AreEqual("<Mouse>/backButton", preferences.Get<string>("input.bindings.CameraRight.alternate"));
                InputSystem.QueueStateEvent(mouse, new MouseState());
                yield return null;
                Submit(root.Q<Button>("binding-CameraRight-primary"));
                yield return Press(InputKey.F);
                Assert.AreEqual("<Keyboard>/f", preferences.Get<string>("input.bindings.CameraRight.primary"));
                Submit(root.Q<Button>("binding-CameraRight-primary"));
                InputSystem.QueueStateEvent(mouse, new MouseState { delta = Vector2.right * 30 });
                yield return null;
                Assert.AreEqual("<Mouse>/delta/right", preferences.Get<string>("input.bindings.CameraRight.primary"));
                yield return null;
                WritePreview("settings-ru-rebound.png");
            }
            finally { InputSystem.RemoveDevice(mouse); }
        }

        static void AssertArtwork(VisualElement element, string address)
        {
            var image = element.resolvedStyle.backgroundImage;
            var texture = ContentAssets.Load<Texture2D>(address);
            Assert.That(texture, Is.Not.Null, address);
            Assert.That(image.texture == texture || image.sprite != null && image.sprite.texture == texture, Is.True, address);
        }

        IEnumerator CheckDuplicateBinding(InputKey key, string locale)
        {
            Submit(root.Q<Button>("binding-Down-primary"));
            yield return Press(key);
            var message = root.Q(className: "option-popup-message");
            Assert.That(message.resolvedStyle.display, Is.EqualTo(DisplayStyle.Flex), "Duplicate input must open a blocking message.");
            var title = message.Q<Label>(className: "ff-prompt-title");
            var body = message.Q<Label>(className: "option-message-text");
            var icon = message.Q(className: "ff-prompt-icon");
            var ok = message.Query<Button>().ToList().Single();
            Assert.That(title.text, Is.EqualTo(locale == "ru" ? "Внимание!" : "Warning!"));
            Assert.That(body.text, Is.EqualTo(LocalizationCatalog.Lookup("ui.option.popup.duplicate_binding", locale)));
            Assert.That(body.resolvedStyle.color, Is.EqualTo(Color.white));
            AssertArtwork(icon, "ui/en/gameplay/journal/messicon_warning");
            AssertArtwork(ok, "ui/en/character/selection/controls/blue_button_normal");
            Assert.That(ok.text, Is.EqualTo(locale == "ru" ? "ОК" : "OK"));
            Assert.That(icon.worldBound.xMax, Is.LessThan(title.worldBound.xMin));
            Assert.That(title.worldBound.yMax, Is.LessThanOrEqualTo(body.worldBound.yMin));
            Assert.That(body.worldBound.yMax, Is.LessThanOrEqualTo(ok.worldBound.yMin));
            AssertCaption(title);
            AssertCaption(body);
            AssertCaption(ok);
            Assert.That(root.panel.Pick(new Vector2(4,4)), Is.SameAs(message), "The modal backdrop must also cover the area outside settings.");
            Assert.That(root.panel.Pick(ok.worldBound.center), Is.SameAs(ok));
            Assert.That(root.panel.focusController.focusedElement, Is.SameAs(ok));
            WritePreview($"settings-{locale}-duplicate-binding.png");
        }

        IEnumerator Press(InputKey key)
        {
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(key));
            yield return null;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            yield return null;
        }
        void ApplyBindings() => GameplayInput.Apply(settings.Preferences.Committed);
        IEnumerator CheckRenderer(string locale)
        {
            var button = root.Q<Button>(className: "option-role-renderer");
            var preferences = settings.Preferences;
            string automatic = locale == "ru" ? "Автоматически" : "Automatic";
            Assert.AreEqual(automatic, button.text);
            Assert.AreSame(button, root.panel.Pick(button.worldBound.center));
            Submit(button);
            yield return null; yield return null;
            var choices = root.Query<Button>(className: "option-choice").ToList();
            CollectionAssert.AreEqual(new[] { automatic, "Direct3D 12", "Direct3D 11", "Vulkan" },
                choices.Select(choice => choice.text));
            foreach (var option in choices) Assert.AreSame(option, root.panel.Pick(option.worldBound.center));
            WritePreview($"settings-{locale}-renderer.png");
            Submit(choices[3]);
            yield return null; yield return null;
            Assert.AreEqual(3, preferences.Get<int>("graphics.renderer"));
            Assert.AreEqual(0, (int)preferences.Committed["graphics"]["renderer"]);
            Assert.AreEqual("Vulkan", button.text);
            WritePreview($"settings-{locale}-renderer-vulkan.png");
            Submit(button);
            yield return null;
            Submit(root.Query<Button>(className: "option-choice").ToList()[0]);
            yield return null;
        }

        IEnumerator CheckShadowRefresh(string locale)
        {
            var graphics = root.Q("page-graphics");
            var refresh = graphics.Q<Button>(className: "option-role-shadow-refresh");
            Assert.That(root.Q("page-admin").Q(className: "option-role-shadow-refresh"), Is.Null);
            Assert.That(root.panel.Pick(refresh.worldBound.center), Is.SameAs(refresh));
            Assert.That(refresh.worldBound.yMin, Is.GreaterThanOrEqualTo(graphics.Q("shadow").worldBound.yMax));
            Assert.That(refresh.worldBound.yMax, Is.LessThanOrEqualTo(graphics.Q("texture").worldBound.yMin));
            var prefs = settings.Preferences;
            int original = prefs.Get<int>("graphics.shadow_refresh");
            Submit(refresh);
            yield return null; yield return null;
            var options = root.Query<Button>(className: "option-choice").ToList();
            Assert.AreEqual(8, options.Count);
            Assert.AreEqual(locale == "ru" ? "Никогда" : "Never", options[0].text);
            Assert.AreEqual(locale == "ru" ? "В реальном времени" : "Real time", options[7].text);
            foreach (var option in options)
                Assert.That(root.panel.Pick(option.worldBound.center), Is.SameAs(option));
            WritePreview($"settings-{locale}-shadow-refresh.png");
            Submit(options[5]);
            yield return null; yield return null;
            Assert.AreEqual(5, prefs.Get<int>("graphics.shadow_refresh"));
            Assert.AreEqual(original, (int)prefs.Committed["graphics"]["shadow_refresh"]);
            Assert.AreEqual(locale == "ru" ? "30 минут" : "30 minutes", refresh.text);
            WritePreview($"settings-{locale}-shadow-30.png");
            Submit(refresh);
            yield return null;
            Key(root.Q("settings-overlay"), KeyCode.Escape);
            yield return null;
            Assert.True(settings.Visible);
            Assert.AreSame(refresh, root.panel.focusController.focusedElement);
            Assert.AreEqual(5, prefs.Get<int>("graphics.shadow_refresh"));
            if (locale == "ru")
            {
                Submit(root.Q<Button>("settings-apply"));
                settings.Close();
                settings.Open();
                yield return null; yield return null;
                Assert.AreEqual("30 минут", refresh.text);
                WritePreview("settings-ru-shadow-reopened.png");
            }
            Submit(refresh);
            yield return null;
            Submit(root.Query<Button>(className: "option-choice").ToList()[original]);
            if (locale == "ru") Submit(root.Q<Button>("settings-apply"));
            yield return null;
        }

        IEnumerator CheckUpscaling(string locale)
        {
            var upscaler = root.Q<Button>(className: "option-role-upscaler");
            var preset = root.Q<Button>(className: "option-role-upscale-preset");
            var generation = root.Q<Button>(className: "option-role-frame-generation");
            Assert.False(preset.enabledSelf);
            Assert.False(generation.enabledSelf, "The editor does not own a standalone swap chain.");
            Assert.That(preset.worldBound.yMin, Is.GreaterThan(upscaler.worldBound.yMax));
            Assert.That(generation.worldBound.yMin, Is.GreaterThan(preset.worldBound.yMax));
            bool dlss = World.WorldUpscaling.Available(3);
            if (dlss) Assert.True(upscaler.enabledSelf);
            if (!upscaler.enabledSelf) yield break;
            Submit(upscaler);
            yield return null;
            yield return null;
            var options = root.Query<Button>(className: "option-choice").ToList();
            if (dlss) Assert.AreEqual("NVIDIA DLSS", options.Last().text);
            WritePreview("settings-" + locale + "-upscalers.png");
            Submit(options.Last());
            yield return null;
            if (dlss) Assert.AreEqual(3, settings.Preferences.Get<int>("graphics.upscaler"));
            Assert.True(preset.enabledSelf);
            Submit(preset);
            yield return null;
            yield return null;
            options = root.Query<Button>(className: "option-choice").ToList();
            Assert.AreEqual(5, options.Count);
            Assert.AreEqual(locale == "ru" ? "Ультрапроизводительность" : "Ultra Performance", options.Last().text);
            Assert.That(root.panel.Pick(options.Last().worldBound.center), Is.SameAs(options.Last()));
            WritePreview("settings-" + locale + "-presets.png");
            Submit(options.Last());
            yield return null;
            Assert.AreEqual(4, settings.Preferences.Get<int>("graphics.upscale_preset"));
            Assert.AreEqual(1, (int)settings.Preferences.Committed["graphics"]["upscale_preset"]);
            Submit(preset);
            yield return null;
            Submit(root.Query<Button>(className: "option-choice").ToList()[1]);
            Submit(upscaler);
            yield return null;
            Submit(root.Q<Button>(className: "option-choice"));
            yield return null;
            Assert.False(preset.enabledSelf);
        }

        void WritePreview(string name)
        {
            var previous = RenderTexture.active;
            var bounds = root.worldBound;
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

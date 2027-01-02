using ContentPaths = FFOne.Content.ContentPaths;
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using FFOne.UI;
using UnityEngine.Rendering;

namespace FFOne.Tests
{
    public sealed class SettingsPreferencesTests
    {
        [Test]
        public void RendererSelectionSurvivesPresetsAndReopeningButHonoursExplicitLaunchFlags()
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var old = SettingsPreferences.Defaults();
                ((JObject)old["graphics"]).Remove("renderer");
                File.WriteAllText(path, old.ToString());
                var preferences = new SettingsPreferences(path);
                Assert.IsNull(preferences.LoadError);
                Assert.AreEqual(0, preferences.Get<int>("graphics.renderer"));
                preferences.Set("graphics.renderer", 3);
                preferences.Preset(4);
                preferences.Apply();
                preferences = new SettingsPreferences(path);
                Assert.AreEqual(3, preferences.Get<int>("graphics.renderer"));
                preferences.Open();
                preferences.Set("graphics.renderer", 1);
                preferences.Cancel();
                Assert.AreEqual(3, preferences.Get<int>("graphics.renderer"));
                preferences.Reset("graphics");
                Assert.AreEqual(0, preferences.Get<int>("graphics.renderer"));
                preferences.Set("graphics.renderer", 4);
                Assert.Throws<InvalidDataException>(() => preferences.Apply());
                Assert.AreEqual(3, new SettingsPreferences(path).Get<int>("graphics.renderer"));
            }
            finally { File.Delete(path); }

            var none = Array.Empty<string>();
            Assert.IsNull(FrontendController.RendererSwitch(0, GraphicsDeviceType.Direct3D12, none));
            Assert.IsNull(FrontendController.RendererSwitch(3, GraphicsDeviceType.Vulkan, none));
            Assert.AreEqual("-force-d3d12", FrontendController.RendererSwitch(1, GraphicsDeviceType.Vulkan, none));
            Assert.AreEqual("-force-d3d11", FrontendController.RendererSwitch(2, GraphicsDeviceType.Direct3D12, none));
            Assert.AreEqual("-force-vulkan", FrontendController.RendererSwitch(3, GraphicsDeviceType.Direct3D11, none));
            foreach (var flag in new[] { "-force-d3d11", "-force-d3d12", "-FORCE-VULKAN", "-force-glcore" })
                Assert.IsNull(FrontendController.RendererSwitch(3, GraphicsDeviceType.Direct3D11, new[] { flag }));
            Assert.AreEqual("\"D:\\Game Data\\\\\"", FrontendController.QuoteArgument("D:\\Game Data\\"));
            Assert.AreEqual("\"a\\\"b\"", FrontendController.QuoteArgument("a\"b"));
        }

        [Test]
        public void ProfileTransfersPreserveGraphicsAndRejectBadCompassValuesBeforeSaving()
        {
            string file = Path.GetTempFileName();
            try
            {
                var source = new SettingsPreferences();
                source.Set("graphics.outline_objects", true);
                source.Set("compass_priorities.2", 18);
                source.Set("sound.master", 3);
                source.Set("display.compass", true);
                source.Set("display.journal_new_text_only", false);
                source.Set("display.moving_foot_ik", true);
                source.Apply();
                source.ExportProfile(file);
                var exported = JObject.Parse(File.ReadAllText(file));
                Assert.IsNull(exported["graphics"]);
                var target = new SettingsPreferences();
                var graphics = target.Committed["graphics"].DeepClone();
                exported["graphics"] = source.Committed["graphics"];
                File.WriteAllText(file, exported.ToString());
                target.ImportProfile(file);
                Assert.True(JToken.DeepEquals(graphics, target.Committed["graphics"]));
                Assert.AreEqual(18, target.Get<int>("compass_priorities.2"));
                Assert.True(target.Get<bool>("display.compass"));
                Assert.False(target.Get<bool>("display.journal_new_text_only"));
                Assert.True(target.Get<bool>("display.moving_foot_ik"));
                Assert.AreEqual(3, target.Get<int>("sound.master"));
                ((JObject)exported["display"]).Remove("journal_new_text_only");
                ((JObject)exported["display"]).Remove("moving_foot_ik");
                File.WriteAllText(file, exported.ToString());
                target.ImportProfile(file);
                Assert.True(target.Get<bool>("display.journal_new_text_only"));
                Assert.False(target.Get<bool>("display.moving_foot_ik"));
                var before = target.Committed.DeepClone();
                exported["compass_priorities"]["2"] = -1;
                File.WriteAllText(file, exported.ToString());
                Assert.Throws<InvalidDataException>(() => target.ImportProfile(file));
                Assert.True(JToken.DeepEquals(before, target.Committed));
                File.WriteAllText(file, exported["compass_priorities"].ToString());
                Assert.Throws<InvalidDataException>(() => target.ReadCompass(file));
                File.WriteAllText(file, source.Committed["compass_priorities"].ToString());
                Assert.AreEqual(18, (int)target.ReadCompass(file)["2"]);
            }
            finally { File.Delete(file); }
        }

        [Test]
        public void OnlyLiveBindingsReserveKeysAndPadAssignmentsSwapWithinTheDraft()
        {
            var prefs = new SettingsPreferences();
            var rows = prefs.Draft["input"]["bindings"];
            rows["Skill2"] = new JObject { ["primary"] = "<Keyboard>/f" };
            Assert.True(prefs.TryBind("CameraUp", "alternate", "<Keyboard>/f"));
            Assert.False(prefs.TryBind("CameraDown", "primary", "<Keyboard>/f"));
            Assert.True(prefs.TryBind("CameraDown", "alternate", "<Keyboard>/t"));
            Assert.False(prefs.TryBind("Jump", "pad", "<Gamepad>/start"));
            Assert.True(prefs.TryBind("Jump", "pad", "<Gamepad>/dpad/up"));
            Assert.That((string)rows["WorldMap"]["pad"], Is.EqualTo("<Gamepad>/buttonSouth"));
            Assert.That((string)rows["ZoomIn"]["pad"], Is.EqualTo("<Gamepad>/dpad/up"));
            Assert.That((string)prefs.Committed["input"]["bindings"]["Jump"]["pad"], Is.EqualTo("<Gamepad>/buttonSouth"));
            prefs.Cancel();
            Assert.That(prefs.Get<string>("input.bindings.WorldMap.pad"), Is.EqualTo("<Gamepad>/dpad/up"));
        }

        [Test]
        public void OldShortcutDefaultsMigrateOnceAndAnExplicitMailBindingSurvivesReload()
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var legacy = SettingsPreferences.Defaults();
                var rows = (JObject)legacy["input"]["bindings"];
                rows.Remove("CycleMission");
                rows["Email"]["pad"] = "<Gamepad>/dpad/down";
                rows["Escape"]["alternate"] = rows["Option"]["alternate"] = "";
                File.WriteAllText(file, legacy.ToString());
                var prefs = new SettingsPreferences(file);
                Assert.IsNull(prefs.LoadError);
                Assert.That(prefs.Get<string>("input.bindings.Email.pad"), Is.Empty);
                Assert.That(prefs.Get<string>("input.bindings.Escape.alternate"), Is.EqualTo("<Keyboard>/escape"));
                Assert.That(prefs.Get<string>("input.bindings.Option.alternate"), Is.EqualTo("<Keyboard>/f10"));
                Assert.True(prefs.TryBind("Email", "pad", "<Gamepad>/dpad/down"));
                prefs.Apply();
                var reopened = new SettingsPreferences(file);
                Assert.IsNull(reopened.LoadError);
                Assert.That(reopened.Get<string>("input.bindings.Email.pad"), Is.EqualTo("<Gamepad>/dpad/down"));
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }

        [Test]
        public void SliderSinglePressAndFullRateUseDisplayedUnits()
        {
            Assert.AreEqual(1, SettingsWindow.SliderSteps(0, 1000));
            Assert.AreEqual(100, SettingsWindow.SliderSteps(3, 1000) - SettingsWindow.SliderSteps(2, 1000));
            Assert.AreEqual(10, SettingsWindow.SliderSteps(3, 100) - SettingsWindow.SliderSteps(2, 100));
        }

        [Test]
        public void ControllerUsesGuideUntilAnActiveNanoTakesPriority()
        {
            Assert.AreEqual(UnityEngine.Color.white, FrontendController.ControllerColor(5, null));
            Assert.AreEqual(new UnityEngine.Color(1, .32f, 0), FrontendController.ControllerColor(1, null));
            Assert.AreEqual(new UnityEngine.Color(0, .65f, 1), FrontendController.ControllerColor(2, null));
            Assert.AreEqual(new UnityEngine.Color(.6f, 0, 1), FrontendController.ControllerColor(3, null));
            Assert.AreEqual(UnityEngine.Color.green, FrontendController.ControllerColor(4, null));
            Assert.AreEqual(UnityEngine.Color.blue, FrontendController.ControllerColor(4, 0));
            Assert.AreEqual(UnityEngine.Color.red, FrontendController.ControllerColor(4, 1));
            Assert.AreEqual(UnityEngine.Color.yellow, FrontendController.ControllerColor(4, 2));
        }

        [TestCase(true, false, 48, 45, "020004", "")]
        [TestCase(false, false, 32, 6, "0502", "")]
        [TestCase(true, true, 78, 47, "3120100004", "219B3612")]
        [TestCase(false, true, 78, 8, "11C40002", "684AEA1E")]
        [TestCase(true, true, 547, 47, "3120100004", "219B3612")]
        public void LightBarReportsOnlySetRGB(bool dualSense, bool bluetooth, int length, int rgb, string header, string checksum)
        {
            var bytes = new byte[length];
            string Hex(int offset, int count) => BitConverter.ToString(bytes, offset, count).Replace("-", "");
            PlayStationLightBar.WriteReport(bytes, dualSense, bluetooth, 18, new UnityEngine.Color32(17, 34, 51, 255));
            Assert.AreEqual(header, Hex(0, header.Length / 2));
            Assert.AreEqual("112233", Hex(rgb, 3));
            if (bluetooth) Assert.AreEqual(checksum, Hex(74, 4));
            PlayStationLightBar.WriteReport(bytes, dualSense, bluetooth, 19, UnityEngine.Color.black);
            Assert.AreEqual("000000", Hex(rgb, 3));
            if (!dualSense || !bluetooth) return;
            PlayStationLightBar.WriteReport(bytes, true, true, 2, UnityEngine.Color.white, reset: true);
            Assert.AreEqual("3120100008", Hex(0, 5));
            Assert.AreEqual("7C21CE7D", Hex(74, 4));
        }

        [TestCase("upscale_preset", 1, 4)]
        [TestCase("frame_generation", 0, 2)]
        public void GraphicsChoicesMigrateAndRespectApplyAndReset(string name, int initial, int maximum)
        {
            string key = "graphics." + name;
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var old = SettingsPreferences.Defaults();
                ((JObject)old["graphics"]).Remove(name);
                File.WriteAllText(file, old.ToString());
                var prefs = new SettingsPreferences(file);
                Assert.IsNull(prefs.LoadError);
                Assert.AreEqual(initial, prefs.Get<int>(key));
                prefs.Set(key, maximum);
                prefs.Cancel();
                Assert.AreEqual(initial, prefs.Get<int>(key));
                prefs.Set(key, maximum);
                prefs.Apply();
                prefs = new SettingsPreferences(file);
                Assert.AreEqual(maximum, prefs.Get<int>(key));
                prefs.Reset("graphics");
                Assert.AreEqual(initial, prefs.Get<int>(key));
                prefs.Set(key, maximum + 1);
                Assert.Throws<InvalidDataException>(() => prefs.Apply());
            }
            finally { File.Delete(file); }
        }

        [Test]
        public void NvidiaLatencyRequiresExplicitOptInAndSurvivesDetailPresets()
        {
            const string key = "graphics.nvidia_latency";
            var prefs = new SettingsPreferences();
            Assert.That(prefs.Get<int>(key), Is.Zero);
            prefs.Set(key, 2);
            Assert.That((int)prefs.Committed.SelectToken(key), Is.Zero);
            prefs.Cancel();
            Assert.That(prefs.Get<int>(key), Is.Zero);
            prefs.Set(key, 1);
            prefs.Apply();
            Assert.That((int)prefs.Committed.SelectToken(key), Is.EqualTo(1));
            prefs.Set(key, 2);
            prefs.Preset(0);
            prefs.Apply();
            Assert.That((int)prefs.Committed.SelectToken(key), Is.EqualTo(2));
            prefs.Reset("graphics");
            Assert.That(prefs.Get<int>(key), Is.Zero);
            prefs.Set(key, 3);
            Assert.Throws<InvalidDataException>(() => prefs.Apply());
        }

        [Test]
        public void ShadowRefreshBelongsToGraphicsWhenOpeningAnExperimentalProfile()
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var old = SettingsPreferences.Defaults();
                old["graphics"]["day_cycle"] = false;
                old["graphics"]["night_darkness"] = 65;
                old["graphics"]["shadow_refresh"] = 4;
                File.WriteAllText(file, old.ToString());
                var prefs = new SettingsPreferences(file);
                Assert.IsNull(prefs.LoadError);
                Assert.IsNull(prefs.Draft["graphics"]["day_cycle"]);
                Assert.IsNull(prefs.Draft["graphics"]["night_darkness"]);
                prefs.Reset("trials");
                Assert.AreEqual(4, prefs.Get<int>("graphics.shadow_refresh"));
                prefs.Reset("graphics");
                Assert.AreEqual(7, prefs.Get<int>("graphics.shadow_refresh"));
                prefs.Cancel();
                Assert.AreEqual(4, prefs.Get<int>("graphics.shadow_refresh"));
                prefs.Set("graphics.shadow_refresh", 0);
                prefs.Apply();
                Assert.AreEqual(0, new SettingsPreferences(file).Get<int>("graphics.shadow_refresh"));
            }
            finally { File.Delete(file); }
        }

        [Test]
        public void SavedWalkSpeedOnlyAppliesDuringAnAdminSession()
        {
            var prefs = new SettingsPreferences();
            prefs.Set("movement.walk_speed", 330);
            Assert.That(prefs.WalkSpeed(ChatCommandCatalog.Developer), Is.EqualTo(NativePlayerMotor.WalkSpeed));
            prefs.Apply();
            Assert.That(prefs.WalkSpeed(null), Is.EqualTo(NativePlayerMotor.WalkSpeed));
            Assert.That(prefs.WalkSpeed(-1), Is.EqualTo(NativePlayerMotor.WalkSpeed));
            Assert.That(prefs.WalkSpeed(ChatCommandCatalog.Developer + 1), Is.EqualTo(NativePlayerMotor.WalkSpeed));
            Assert.That(prefs.WalkSpeed(ChatCommandCatalog.Developer), Is.EqualTo(3.3f).Within(.0001f));
            Assert.That(prefs.WalkSpeed(0), Is.EqualTo(3.3f).Within(.0001f));
        }

        [Test]
        public void MovingFootPlacementRequiresOptInEvenWithStandingPlacementEnabled()
        {
            string file = Path.GetTempFileName();
            try
            {
                var old = SettingsPreferences.Defaults();
                var display = (JObject)old["display"];
                display["foot_ik"] = true;
                display.Remove("moving_foot_ik");
                File.WriteAllText(file, old.ToString());
                var prefs = new SettingsPreferences(file);
                Assert.IsNull(prefs.LoadError);
                Assert.True(prefs.Get<bool>("display.foot_ik"));
                Assert.False(prefs.Get<bool>("display.moving_foot_ik"));

                prefs.Set("display.foot_ik", false);
                prefs.Set("display.moving_foot_ik", true);
                prefs.Apply();
                prefs = new SettingsPreferences(file);
                prefs.Reset("display");
                prefs.Reset("gameplay");
                Assert.True(prefs.Get<bool>("display.moving_foot_ik"));
                Assert.False(prefs.Get<bool>("display.foot_ik"));
                Assert.False(prefs.Get<bool>("display.npc_foot_ik"));
                prefs.Reset("trials");
                Assert.False(prefs.Get<bool>("display.moving_foot_ik"));
                prefs.Cancel();
                Assert.True(prefs.Get<bool>("display.moving_foot_ik"));
            }
            finally { File.Delete(file); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ExperimentalToonOptionsAreIndependentAndOptInForExistingProfiles(bool terrain)
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var previous = SettingsPreferences.Defaults();
                var graphics = (JObject)previous["graphics"];
                graphics.Remove("outline_objects");
                graphics.Remove("outline_ground");
                ((JObject)previous["display"]).Remove("npc_head_tracking");
                graphics.Remove("toon_objects");
                graphics.Remove("toon_ground");
                graphics.Remove("cel_shading");
                File.WriteAllText(file, previous.ToString());
                var prefs = new SettingsPreferences(file);
                Assert.That(prefs.LoadError, Is.Null);
                Assert.False(prefs.Get<bool>("graphics.toon_objects"));
                Assert.False(prefs.Get<bool>("graphics.toon_ground"));
                Assert.False(prefs.Get<bool>("graphics.cel_shading"));
                Assert.False(prefs.Get<bool>("graphics.outline_objects"));
                Assert.False(prefs.Get<bool>("graphics.outline_ground"));
                Assert.False(prefs.Get<bool>("display.npc_head_tracking"));
                prefs.Set("display.npc_head_tracking", true);
                prefs.Set("graphics.outline_objects", terrain);
                prefs.Set("graphics.outline_ground", !terrain);
                prefs.Set("graphics.toon_ground", terrain);
                prefs.Set("graphics.cel_shading", !terrain);
                prefs.Preset(4);
                prefs.Apply();
                prefs = new SettingsPreferences(file);
                Assert.False(prefs.Get<bool>("graphics.toon"));
                Assert.False(prefs.Get<bool>("graphics.toon_objects"));
                Assert.That(prefs.Get<bool>("graphics.toon_ground"), Is.EqualTo(terrain));
                Assert.That(prefs.Get<bool>("graphics.outline_objects"), Is.EqualTo(terrain));
                Assert.That(prefs.Get<bool>("graphics.outline_ground"), Is.EqualTo(!terrain));
                Assert.True(prefs.Get<bool>("display.npc_head_tracking"));
                Assert.False(prefs.Get<bool>("display.head_tracking"));
                Assert.That(prefs.Get<bool>("graphics.cel_shading"), Is.EqualTo(!terrain));
                prefs.Set("graphics.cel_shading", true);
                prefs.Set("graphics.toon_ground", true);
                prefs.Set("graphics.toon_objects", true);
                prefs.Apply();
                prefs = new SettingsPreferences(file);
                Assert.True(prefs.Get<bool>("graphics.toon_objects"));
                Assert.True(prefs.Get<bool>("graphics.toon_ground"));
                Assert.True(prefs.Get<bool>("graphics.cel_shading"));
                prefs.Reset("graphics");
                Assert.True(prefs.Get<bool>("graphics.toon_objects"));
                Assert.True(prefs.Get<bool>("graphics.toon_ground"));
                prefs.Reset("trials");
                Assert.False(prefs.Get<bool>("graphics.toon_objects"));
                Assert.False(prefs.Get<bool>("graphics.toon_ground"));
                Assert.False(prefs.Get<bool>("graphics.cel_shading"));
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }

        [Test]
        public void GraphicsPresetsChooseDynamicShadowQualityAndKeepCustomChoice()
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var prefs = new SettingsPreferences(file);
                Assert.That(prefs.Get<int>("graphics.shadow"), Is.EqualTo(2));
                int[] levels = { 3, 2, 2, 1, 0 };
                for (int i = 0; i < levels.Length; i++)
                {
                    prefs.Preset(i);
                    Assert.That(prefs.Get<int>("graphics.shadow"), Is.EqualTo(levels[i]));
                }
                prefs.Set("graphics.detail", 5);
                foreach (int level in new[] { 0, 1, 2, 3 })
                {
                    prefs.Set("graphics.shadow", level);
                    prefs.Apply();
                    Assert.That(new SettingsPreferences(file).Get<int>("graphics.shadow"), Is.EqualTo(level));
                }
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }

        [Test]
        public void OldProfilesKeepWindowedAndBindingsAndGainMovementDefaults()
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var data = SettingsPreferences.Defaults();
                data.Remove("movement");
                ((JObject)data["graphics"]).Remove("exclusive");
                data["graphics"]["windowed"] = true;
                data["graphics"]["shadow"] = 0;
                data["input"]["pad_profile"] = 2;
                data["input"]["bindings"]["Up"]["primary"] = "<Keyboard>/p";
                File.WriteAllText(file, data.ToString());
                var prefs = new SettingsPreferences(file);
                Assert.That(prefs.LoadError, Is.Null);
                Assert.That(prefs.Get<int>("graphics.shadow"), Is.EqualTo(2));
                Assert.That(prefs.Committed["input"]["pad_profile"], Is.Null);
                Assert.That(prefs.Get<string>("input.bindings.Up.primary"), Is.EqualTo("<Keyboard>/p"));
                Assert.That(SettingsPreferences.ScreenMode(prefs.Draft["graphics"]), Is.EqualTo(UnityEngine.FullScreenMode.Windowed));
                Assert.That(prefs.Get<int>("movement.walk_speed"), Is.EqualTo(170));
                prefs.Set("graphics.exclusive", true);
                prefs.Set("graphics.windowed", false);
                prefs.Set("movement.walk_speed", 210);
                prefs.Set("movement.uphill_penalty", 1210);
                prefs.Set("movement.rollback_acceleration", 320);
                prefs.Apply();
                prefs = new SettingsPreferences(file);
                Assert.That(SettingsPreferences.ScreenMode(prefs.Draft["graphics"]), Is.EqualTo(UnityEngine.FullScreenMode.ExclusiveFullScreen));
                Assert.That(prefs.Get<int>("movement.walk_speed"), Is.EqualTo(210));
                Assert.That(prefs.Get<int>("movement.uphill_penalty"), Is.EqualTo(1210));
                Assert.That(prefs.Get<int>("movement.rollback_acceleration"), Is.EqualTo(320));
                prefs.Reset("graphics");
                Assert.That(SettingsPreferences.ScreenMode(prefs.Draft["graphics"]), Is.EqualTo(UnityEngine.FullScreenMode.FullScreenWindow));
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }

        [TestCase(1366, 768, 1366, 768)]
        [TestCase(1920, 1080, 1920, 1080)]
        [TestCase(2560, 1440, 2560, 1440)]
        [TestCase(1920, 1200, 1920, 1200)]
        [TestCase(2560, 1600, 2560, 1600)]
        [TestCase(3440, 1440, 3440, 1440)]
        [TestCase(0, 0, 1920, 1080)]
        public void GraphicsDefaultsAndResetUseBorderlessDesktopResolution(int width, int height, int expectedWidth, int expectedHeight)
        {
            var prefs = new SettingsPreferences(null, width, height);
            Assert.That(prefs.Get<bool>("graphics.windowed"), Is.False);
            Assert.That(prefs.Get<int>("graphics.width"), Is.EqualTo(expectedWidth));
            Assert.That(prefs.Get<int>("graphics.height"), Is.EqualTo(expectedHeight));
            prefs.Set("graphics.windowed", true);
            prefs.Set("graphics.width", 1280); prefs.Set("graphics.height", 720);
            prefs.Reset("graphics");
            Assert.That(prefs.Get<bool>("graphics.windowed"), Is.False);
            Assert.That(prefs.Get<int>("graphics.width"), Is.EqualTo(expectedWidth));
            Assert.That(prefs.Get<int>("graphics.height"), Is.EqualTo(expectedHeight));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ExistingSavedDisplayModeAndResolutionArePreserved(bool windowed)
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var prefs = new SettingsPreferences(file);
                prefs.Set("graphics.windowed", windowed);
                prefs.Set("graphics.width", 1600); prefs.Set("graphics.height", 900); prefs.Apply();
                var restored = new SettingsPreferences(file, 1920, 1200);
                Assert.That(restored.Get<bool>("graphics.windowed"), Is.EqualTo(windowed));
                Assert.That(restored.Get<int>("graphics.width"), Is.EqualTo(1600));
                Assert.That(restored.Get<int>("graphics.height"), Is.EqualTo(900));
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }

        [Test] public void DirtyCancelAfterApplyRestoresOpeningOptionsButRetainsAppliedInput()
        {
            var prefs = new SettingsPreferences();
            prefs.Set("graphics.glow", false); prefs.Set("input.sensitivity", 9); prefs.Apply();
            prefs.Set("graphics.toon", false); prefs.Set("input.sensitivity", 2); prefs.Cancel();
            Assert.That((bool)prefs.Committed["graphics"]["glow"], Is.True);
            Assert.That((bool)prefs.Committed["graphics"]["toon"], Is.True);
            Assert.That((int)prefs.Committed["input"]["sensitivity"], Is.EqualTo(9));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void LegacyScaleMigratesToAnEndpointAndKeepsFractionalChanges(bool automatic)
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var saved = SettingsPreferences.Defaults();
                var display = (JObject)saved["display"];
                display.Remove("ui_scale_factor");
                display["scale_ui"] = automatic;
                File.WriteAllText(file, saved.ToString());
                var preferences = new SettingsPreferences(file);
                Assert.That(preferences.LoadError, Is.Null);
                Assert.That(preferences.Get<float>("display.ui_scale_factor"), Is.EqualTo(automatic ? 1f : 0f));
                preferences.Set("display.ui_scale_factor", .375f);
                preferences.Apply();
                var reopened = new SettingsPreferences(file);
                Assert.That(reopened.Get<float>("display.ui_scale_factor"), Is.EqualTo(.375f));
                Assert.That(reopened.Committed.SelectToken("display.scale_ui"), Is.Null);
                reopened.Reset("display");
                Assert.That(reopened.Get<float>("display.ui_scale_factor"), Is.EqualTo(1));
                reopened.Cancel();
                Assert.That(reopened.Get<float>("display.ui_scale_factor"), Is.EqualTo(.375f));
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }

        [Test]
        public void LegacyChatOptionIsRemovedWhenAnExistingProfileIsSaved()
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var saved = SettingsPreferences.Defaults();
                saved["display"]["new_chat"] = false;
                saved.Remove("chat");
                saved["display"]["balloon"] = false;
                File.WriteAllText(file, saved.ToString());

                var preferences = new SettingsPreferences(file);
                Assert.That(preferences.LoadError, Is.Null);
                Assert.That(preferences.Get<bool>("display.balloon"), Is.False);
                Assert.That(preferences.Get<float>("chat.width"), Is.EqualTo(325));
                Assert.That(preferences.Get<float>("chat.height"), Is.EqualTo(135));
                Assert.That(preferences.Get<bool>("chat.show_in_game"), Is.True);
                preferences.SaveChatSize(new UnityEngine.Vector2(471.5f, 215.25f));
                preferences.SaveChatVisibility(false);
                preferences.Set("display.chat_timestamp", true);
                preferences.Cancel();
                var reopened = new SettingsPreferences(file);
                Assert.That(reopened.Get<float>("chat.width"), Is.EqualTo(471.5f));
                Assert.That(reopened.Get<float>("chat.height"), Is.EqualTo(215.25f));
                Assert.That(reopened.Get<bool>("chat.show_in_game"), Is.False);
                Assert.That(reopened.Get<bool>("display.chat_timestamp"), Is.False);
                Assert.That(JObject.Parse(File.ReadAllText(file)).SelectToken("display.new_chat"), Is.Null);
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }
        [Test] public void SoundIsEagerAndDirtyCancelRestoresOpeningSound()
        {
            var prefs = new SettingsPreferences(); prefs.Set("sound.master", 2);
            Assert.That((int)prefs.Committed["sound"]["master"], Is.EqualTo(2));
            prefs.Cancel(); Assert.That((int)prefs.Committed["sound"]["master"], Is.EqualTo(5));
        }
        [Test] public void IndependentLanguagesSurviveCancelAndDoNotCommitOtherDraftChanges()
        {
            var prefs = new SettingsPreferences(); prefs.Set("graphics.glow", false);
            prefs.SetLocale("text_locale", "ru"); prefs.SetLocale("voice_locale", "en"); prefs.Cancel();
            Assert.That(prefs.Get<string>("text_locale"), Is.EqualTo("ru"));
            Assert.That(prefs.Get<string>("voice_locale"), Is.EqualTo("en"));
            Assert.That(prefs.Get<bool>("graphics.glow"), Is.True);
        }
        [TestCase("graphics", "broken")]
        [TestCase("sound.master", "very loud")]
        [TestCase("text_locale", "unknown")]
        [TestCase("graphics.detail", "8")]
        public void MalformedFileFallsBackWithoutOverwriting(string key, string invalid)
        {
            string directory = Path.Combine(Path.GetTempPath(), "ffone-settings-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(ContentPaths.FilePath(directory)); string path = Path.Combine(directory, "settings.json");
            try
            {
                var json = SettingsPreferences.Defaults();
                json.SelectToken(key).Replace(key == "graphics.detail" ? new JValue(8) : new JValue(invalid));
                File.WriteAllText(ContentPaths.FilePath(path),json.ToString()); string original = File.ReadAllText(ContentPaths.FilePath(path));
                var prefs = new SettingsPreferences(path);
                Assert.That(prefs.LoadError, Is.Not.Null); Assert.That(prefs.Get<int>("graphics.detail"), Is.EqualTo(2));
                Assert.Throws<IOException>(() => prefs.Apply()); Assert.That(File.ReadAllText(ContentPaths.FilePath(path)), Is.EqualTo(original));
            }
            finally { File.Delete(ContentPaths.FilePath(path)); Directory.Delete(ContentPaths.FilePath(directory)); }
        }
        [Test] public void BalancedPresetDiffersFromConstructorAndInputDefaultsRetainMappings()
        {
            var prefs = new SettingsPreferences(); Assert.That(prefs.Get<bool>("graphics.vegetation"), Is.True);
            prefs.Preset(2); Assert.That(prefs.Get<bool>("graphics.vegetation"), Is.False);
            prefs.Set("input.bindings.Up.primary", "T"); prefs.Reset("input");
            Assert.That(prefs.Get<string>("input.bindings.Up.primary"), Is.EqualTo("T"));
        }

        [TestCase("", "leftShoulder", "leftStick/up", "<Gamepad>/dpad/up", "<Gamepad>/leftShoulder")]
        [TestCase("leftShoulder", "", "leftStick/up", "<Gamepad>/dpad/up", "<Gamepad>/leftShoulder")]
        [TestCase("leftShoulder", "leftShoulder", "leftStick/up", "<Gamepad>/dpad/up", "<Gamepad>/leftShoulder")]
        [TestCase("buttonNorth", "leftShoulder", "leftStick/up", "<Gamepad>/buttonNorth", "<Gamepad>/leftShoulder")]
        [TestCase("", "leftShoulder", "leftShoulder", "", "<Gamepad>/leftShoulder")]
        [TestCase("", "", "leftStick/up", "", "")]
        public void OldMapDefaultsMoveToDpadWithoutOverwritingCustomBindings(string map, string camera,
            string forward, string expectedMap, string expectedCamera)
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var saved = SettingsPreferences.Defaults();
                var bindings = saved["input"]["bindings"];
                Assert.That((string)bindings["WorldMap"]["pad"], Is.EqualTo("<Gamepad>/dpad/up"));
                Assert.That((string)bindings["FreeCamera"]["pad"], Is.EqualTo("<Gamepad>/leftShoulder"));
                ((JObject)bindings).Remove("CameraFocus");
                bindings["AutoRun"]["pad"] = "rightStickPress";
                bindings["Email"]["pad"] = "";
                bindings["WorldMap"]["pad"] = map;
                bindings["FreeCamera"]["pad"] = camera;
                bindings["Up"]["pad"] = forward;
                File.WriteAllText(file, saved.ToString());
                var preferences = new SettingsPreferences(file);
                Assert.That(preferences.LoadError, Is.Null);
                Assert.That(preferences.Get<string>("input.bindings.WorldMap.pad"), Is.EqualTo(expectedMap));
                Assert.That(preferences.Get<string>("input.bindings.FreeCamera.pad"), Is.EqualTo(expectedCamera));
                Assert.That(preferences.Get<string>("input.bindings.Email.pad"), Is.Empty);
                Assert.That(preferences.Get<string>("input.bindings.AutoRun.pad"), Is.EqualTo("<Gamepad>/leftStickPress"));
                Assert.That(preferences.Get<string>("input.bindings.CameraFocus.pad"), Is.EqualTo("<Gamepad>/rightStickPress"));
                Assert.That(preferences.Get<string>("input.bindings.CameraFocus.primary"), Is.EqualTo("<Mouse>/middleButton"));
                Assert.That(preferences.Get<string>("input.bindings.Up.pad"), Is.EqualTo("<Gamepad>/" + forward));
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }

        [Test]
        public void SummonedNanoScaleUsesWholePercentagesAndDefaultsToFullSizeInOldProfiles()
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var previous = SettingsPreferences.Defaults();
                ((JObject)previous["display"]).Remove("nano_scale");
                File.WriteAllText(path, previous.ToString());
                var prefs = new SettingsPreferences(path);
                Assert.IsNull(prefs.LoadError);
                Assert.AreEqual(1, SettingsPreferences.NanoScale(prefs.Committed));
                prefs.Set("display.nano_scale", 50);
                prefs.Reset("display");
                prefs.Apply();
                var loaded = new SettingsPreferences(path);
                Assert.AreEqual(.5f, SettingsPreferences.NanoScale(loaded.Committed));
                loaded.Reset("gameplay");
                Assert.AreEqual(100, loaded.Get<int>("display.nano_scale"));
                foreach (float invalid in new[] { 49, 50.5f, 101 })
                {
                    loaded.Set("display.nano_scale", invalid);
                    Assert.Throws<InvalidDataException>(() => loaded.Apply());
                }
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Test]
        public void GameplayAndInterfaceResetsLeaveTheOtherPageIntact()
        {
            var prefs = new SettingsPreferences();
            prefs.Set("display.face_movement", false);
            prefs.Set("display.head_tracking", true);
            prefs.Set("display.npc_head_tracking", true);
            prefs.Set("display.hide_idle_weapon", true);
            prefs.Set("display.minimap", false);
            prefs.Set("graphics.speed_effect", false);
            prefs.Reset("graphics");
            prefs.Reset("display");
            Assert.False(prefs.Get<bool>("graphics.speed_effect"));
            Assert.True(prefs.Get<bool>("display.minimap"));
            Assert.False(prefs.Get<bool>("display.face_movement"));
            Assert.True(prefs.Get<bool>("display.head_tracking"));
            Assert.True(prefs.Get<bool>("display.npc_head_tracking"));
            Assert.True(prefs.Get<bool>("display.hide_idle_weapon"));

            prefs.Set("display.minimap", false);
            prefs.Reset("gameplay");
            Assert.False(prefs.Get<bool>("display.minimap"));
            Assert.True(prefs.Get<bool>("display.face_movement"));
            Assert.False(prefs.Get<bool>("display.head_tracking"));
            Assert.False(prefs.Get<bool>("display.npc_head_tracking"));
            Assert.False(prefs.Get<bool>("display.hide_idle_weapon"));
        }

        [Test]
        public void DeviceResetsKeepOtherBindingsAndCameraOptions()
        {
            var prefs = new SettingsPreferences();
            prefs.Set("camera.fov", 60);
            prefs.Set("input.invert_y", true);
            prefs.Set("input.pad_sensitivity", 8);
            prefs.Set("input.bindings.WorldMap.primary", "<Keyboard>/t");
            prefs.Set("input.bindings.WorldMap.pad", "<Gamepad>/buttonNorth");
            prefs.ResetBindings(false);
            Assert.That(prefs.Get<string>("input.bindings.WorldMap.primary"), Is.EqualTo("<Keyboard>/m"));
            Assert.That(prefs.Get<string>("input.bindings.WorldMap.pad"), Is.EqualTo("<Gamepad>/buttonNorth"));
            prefs.Set("input.bindings.WorldMap.primary", "<Keyboard>/t");
            prefs.ResetBindings(true);
            Assert.That(prefs.Get<string>("input.bindings.WorldMap.pad"), Is.EqualTo("<Gamepad>/dpad/up"));
            Assert.That(prefs.Get<string>("input.bindings.WorldMap.primary"), Is.EqualTo("<Keyboard>/t"));
            Assert.That(prefs.Get<int>("camera.fov"), Is.EqualTo(60));
            Assert.True(prefs.Get<bool>("input.invert_y"));
            Assert.That(prefs.Get<int>("input.pad_sensitivity"), Is.EqualTo(8));
            prefs.Reset("input");
            Assert.False(prefs.Get<bool>("input.invert_y"));
            Assert.That(prefs.Get<int>("input.pad_sensitivity"), Is.EqualTo(5));
            Assert.That(prefs.Get<string>("input.bindings.WorldMap.primary"), Is.EqualTo("<Keyboard>/t"));
        }

        [Test]
        public void IndependentZoomSurvivesCancelAndReopeningWithoutCommittingTheDraft()
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var prefs = new SettingsPreferences(file);
                prefs.Set("camera.fov", 60);
                prefs.RememberCameraDistance(false, 2.5f);
                prefs.RememberCameraDistance(true, 10.25f);
                prefs.FlushCameraDistance();
                prefs.Cancel();
                var reopened = new SettingsPreferences(file);
                Assert.That(reopened.LoadError, Is.Null);
                Assert.That(reopened.Get<float>("camera.foot.distance"), Is.EqualTo(2.5f));
                Assert.That(reopened.Get<float>("camera.vehicle.distance"), Is.EqualTo(10.25f));
                Assert.That(reopened.Get<int>("camera.fov"), Is.EqualTo(45));
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }

        [Test] public void ExistingBindingsAndEmptySlotsMigrateToNativePaths()
        {
            string file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
            try
            {
                var saved = SettingsPreferences.Defaults();
                var bindings = saved["input"]["bindings"];
                bindings["Up"]["primary"] = "T";
                bindings["Up"]["alternate"] = "";
                bindings["Up"]["pad"] = "dpad/up";
                bindings["Menu"]["primary"] = "Return";
                bindings["Menu"]["alternate"] = "KeypadEnter";
                bindings["Fire1"]["primary"] = "Wheel+";
                File.WriteAllText(file, saved.ToString());

                var preferences = new SettingsPreferences(file);
                Assert.That(preferences.LoadError, Is.Null);
                Assert.That(preferences.Get<string>("input.bindings.Up.primary"), Is.EqualTo("<Keyboard>/t"));
                Assert.That(preferences.Get<string>("input.bindings.Up.alternate"), Is.Empty);
                Assert.That(preferences.Get<string>("input.bindings.Up.pad"), Is.EqualTo("<Gamepad>/dpad/up"));
                Assert.That(preferences.Get<string>("input.bindings.Menu.primary"), Is.EqualTo("<Keyboard>/enter"));
                Assert.That(preferences.Get<string>("input.bindings.Menu.alternate"), Is.EqualTo("<Keyboard>/numpadEnter"));
                Assert.That(preferences.Get<string>("input.bindings.Fire1.primary"), Is.EqualTo("<Mouse>/scroll/up"));
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }
    }
}

using ContentPaths = FFOne.Content.ContentPaths;
using System;
using System.IO;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using FFOne.UI;

namespace FFOne.Tests
{
    public sealed class SettingsPreferencesTests
    {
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
                Assert.That(prefs.Get<int>("movement.walk_speed"), Is.EqualTo(200));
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
                Assert.That(preferences.Get<string>("input.bindings.Email.pad"), Is.EqualTo("<Gamepad>/dpad/down"));
                Assert.That(preferences.Get<string>("input.bindings.AutoRun.pad"), Is.EqualTo("<Gamepad>/leftStickPress"));
                Assert.That(preferences.Get<string>("input.bindings.CameraFocus.pad"), Is.EqualTo("<Gamepad>/rightStickPress"));
                Assert.That(preferences.Get<string>("input.bindings.CameraFocus.primary"), Is.EqualTo("<Mouse>/middleButton"));
                Assert.That(preferences.Get<string>("input.bindings.Up.pad"), Is.EqualTo("<Gamepad>/" + forward));
            }
            finally { if (File.Exists(file)) File.Delete(file); }
        }

        [Test]
        public void DeviceResetsKeepOtherBindingsAndCameraOptions()
        {
            var prefs = new SettingsPreferences();
            prefs.Set("camera.fov", 60);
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

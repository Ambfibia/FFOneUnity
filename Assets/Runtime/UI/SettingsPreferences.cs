using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace FFOne.UI
{
    // Local preferences only. Server-owned account, roster and blocked-list state never belong here.
    public sealed class SettingsPreferences
    {
        public const string Schema = "ffone.unity-options.v1";
        readonly string path;
        readonly int displayWidth, displayHeight;
        public JObject Committed { get; private set; }
        public JObject Draft { get; private set; }
        JObject opening;
        public bool Clean { get; private set; } = true;
        public string LoadError { get; private set; }
        public event Action Changed;

        public SettingsPreferences(string path = null, int displayWidth = 1920, int displayHeight = 1080)
        {
            this.path = path;
            this.displayWidth = displayWidth; this.displayHeight = displayHeight;
            Committed = Defaults(displayWidth, displayHeight);
            if (path != null && File.Exists(path))
            {
                try
                {
                    var saved = JObject.Parse(File.ReadAllText(path));
                    if ((string)saved["schema"] != Schema) throw new InvalidDataException("Unsupported options schema.");
                    var merged = Defaults(displayWidth, displayHeight);
                    merged.Merge(saved, new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace, MergeNullValueHandling = MergeNullValueHandling.Merge });
                    if (merged["display"] is JObject display)
                    {
                        if (display["new_chat"]?.Type == JTokenType.Boolean && !(bool)display["new_chat"] && saved["chat"] == null)
                        {
                            merged["chat"]["width"] = GameplayChatPresentation.MinimumWidth;
                            merged["chat"]["height"] = GameplayChatPresentation.MinimumHeight;
                        }
                        display.Remove("new_chat");
                        // Older v1 profiles only stored the two endpoints of the slider.
                        if (display["scale_ui"] is JToken legacy && saved["display"]?["ui_scale_factor"] == null)
                        {
                            if (legacy.Type != JTokenType.Boolean) throw new InvalidDataException("Invalid display.scale_ui");
                            display["ui_scale_factor"] = (bool)legacy ? 1f : 0f;
                        }
                        display.Remove("scale_ui");
                    }
                    if (merged["graphics"] is JObject graphics)
                    {
                        // The live cycle replaces the experimental per-profile overrides.
                        graphics.Remove("day_cycle");
                        graphics.Remove("night_darkness");
                    }
                    (merged["input"] as JObject)?.Remove("pad_profile");
                    Validate(merged);
                    if (saved["graphics"]?["ambient_occlusion"] == null && (int)merged["graphics"]["detail"] is 3 or 4)
                        merged["graphics"]["ambient_occlusion"] = false;
                    // Old profiles used 0 for player-only circles and 1 for all shadows.
                    if (saved["graphics"]?["exclusive"] == null)
                    {
                        int detail = (int)merged["graphics"]["detail"];
                        merged["graphics"]["shadow"] = detail < 5 ? PresetShadows(detail) :
                            (int)merged["graphics"]["shadow"] == 0 ? 0 : 2;
                    }
                    var bindings = merged["input"]["bindings"];
                    foreach (var action in GameplayInput.Map.actions)
                    {
                        var row = bindings[action.name];
                        foreach (var slot in action.bindings)
                            row[slot.name] = SettingsInputDefaults.ControlPath((string)row[slot.name], slot.name);
                    }
                    if (saved.SelectToken("input.bindings.CameraFocus") == null) SettingsInputDefaults.MigratePadShortcuts(bindings);
                    if (saved.SelectToken("input.bindings.CycleMission") == null)
                    {
                        // v1 wrote empty slots even for keys that were handled outside the action map.
                        var defaults = SettingsInputDefaults.Create();
                        foreach (string action in new[] { "Escape", "Option" })
                            if ((string)bindings[action]["alternate"] == "")
                                bindings[action]["alternate"] = defaults[action]["alternate"];
                        if ((string)bindings["Email"]["pad"] == (string)defaults["CycleMission"]["pad"])
                            bindings["Email"]["pad"] = "";
                    }
                    Committed = merged;
                }
                catch (Exception e) { LoadError = e.Message; }
            }
            Open();
        }
        public static JObject Defaults(int displayWidth = 1920, int displayHeight = 1080)
        {
            var defaults = JObject.Parse(@"{
          'schema':'ffone.unity-options.v1', 'text_locale':'en', 'voice_locale':'en',
          'graphics':{'width':1920,'height':1080,'windowed':false,'exclusive':false,'detail':2,'visibility':5,'particles':2,
            'toon':true,'toon_objects':false,'toon_ground':false,'outline_objects':false,'outline_ground':false,'cel_shading':false,'glow':true,'anisotropic':true,'fade':true,
            'vegetation':true,'ambient_occlusion':true,'shadow':2,'texture':0,'renderer':0,'upscaler':0,'upscale_preset':1,
            'shadow_refresh':7,'wind':false,'grass_npcs':false,
            'frame_generation':0,'nvidia_latency':0,'speed_effect':true},
          'sound':{'master':5,'effects':5,'voice':5,'ambient':5,'music':5,
            'master_enabled':true,'effects_enabled':true,'voice_enabled':true,'ambient_enabled':true,'music_enabled':true},
          'display':{'my_name':false,'other_name':false,'group_name':false,'npc_name':false,'monster_name':false,
            'floating_numbers':false,'balloon':true,'ui_scale_factor':1.0,'game_hint':true,
            'minimap':true,'player_status':true,'nano_hud':true,'compass':false,'objective':true,
            'player_status_auto':false,'nano_hud_auto':false,'objective_auto':false,
            'nanocom_clock':true,'chat_timestamp':false,'journal_new_text_only':true,
            'npc_messages_in_chat':true,'combat_in_chat':false,'animated_nanos':true,
            'face_movement':true,'hide_idle_weapon':false,'head_tracking':false,'npc_head_tracking':false,'nano_scale':100,
            'technical_mission_sounds':false,'skirt_fix':false,'foot_ik':false,'moving_foot_ik':false,'npc_foot_ik':false},
          'colors':{'general':1,'buddy':2,'group':3},
          'chat':{'width':440,'height':150,'show_in_game':true},
          'social':{'group':true,'buddy':true,'trade':true},
          'camera':{'follow':false,'vehicle_follow':true,'combat_focus':false,'fov':45,
            'dialogue':0,'shoulder_distance':120,'shoulder_x':45,'shoulder_y':15,'secret':false,
            'foot':{'distance':5,'near_x':0,'near_y':0,'mid_x':0,'mid_y':0,'far_x':0,'far_y':0},
            'vehicle':{'distance':5,'near_x':0,'near_y':0,'mid_x':0,'mid_y':0,'far_x':0,'far_y':0}},
          'input':{'invert_y':false,'sensitivity':5,'pad_invert_y':false,'pad_sensitivity':5,'light_bar':100}
        }");
            defaults["compass_priorities"] = GameplayCompass.DefaultPriorities();
            defaults["movement"] = new JObject
            {
                ["speed_curve"] = new JArray(new JObject { ["speed"] = 500, ["fov"] = 0, ["blur"] = 0 }),
                ["walk_speed"] = NativePlayerMotor.DefaultWalkSpeed,
                ["uphill_penalty"] = NativePlayerMotor.DefaultUphillPenalty,
                ["rollback_acceleration"] = NativePlayerMotor.DefaultRollbackAcceleration
            };
            defaults["input"]["bindings"] = SettingsInputDefaults.Create();
            var resolution = FrontendLayout.DefaultResolution(displayWidth, displayHeight);
            defaults["graphics"]["width"] = resolution.x;
            defaults["graphics"]["height"] = resolution.y;
            return defaults;
        }
        // A local profile can be shared by characters with different server permissions.
        internal float WalkSpeed(int? userLevel) => ChatCommandCatalog.HasAdminAccess(userLevel)
            ? NativePlayerMotor.ConfiguredWalkSpeed(Committed) : NativePlayerMotor.WalkSpeed;

        internal static float NanoScale(JToken options) => ((float?)options?["display"]?["nano_scale"] ?? 100) / 100;

        public void Open() { opening = Copy(Committed); Draft = Copy(Committed); Clean = true; }
        public T Get<T>(string key) => Draft.SelectToken(key).Value<T>();
        public void Set(string key, object value)
        {
            var token = JToken.FromObject(value);
            if (JToken.DeepEquals(Draft.SelectToken(key), token)) return;
            Put(Draft, key, token); Clean = false;
            // Sound is applied eagerly, but dirty cancellation restores the opening options snapshot.
            if (key.StartsWith("sound.", StringComparison.Ordinal))
            { Committed["sound"] = Draft["sound"].DeepClone(); Persist(); }
        }
        public void SetLocale(string key, string locale)
        {
            if (key != "text_locale" && key != "voice_locale") throw new ArgumentException(nameof(key));
            if (locale != "en" && locale != "ru") throw new ArgumentException(nameof(locale));
            Draft[key] = Committed[key] = opening[key] = locale;
            Persist();
        }
        public void Reset(string group)
        {
            if (group == "trials")
            {
                var defaults = Defaults(displayWidth, displayHeight);
                foreach (string key in AdminGraphics) Set("graphics." + key, defaults["graphics"][key]);
                foreach (string key in AdminDisplay) Set("display." + key, defaults["display"][key]);
                return;
            }
            // Existing profiles keep character behavior and HUD options together under display.
            if (group is "display" or "gameplay")
            {
                var defaults = (JObject)Defaults(displayWidth, displayHeight)["display"];
                foreach (var property in defaults.Properties())
                {
                    if (Array.IndexOf(AdminDisplay, property.Name) >= 0) continue;
                    bool gameplay = property.Name is "face_movement" or "hide_idle_weapon" or "head_tracking" or "npc_head_tracking" or "nano_scale";
                    if (gameplay == (group == "gameplay")) Set("display." + property.Name, property.Value);
                }
                return;
            }
            if (group is "camera" or "admin-camera")
            {
                var defaults = (JObject)Defaults(displayWidth, displayHeight)["camera"];
                foreach (var property in defaults.Properties())
                {
                    bool admin = property.Name is "secret" or "shoulder_distance" or "shoulder_x" or "shoulder_y";
                    if (admin == (group == "admin-camera")) Set("camera." + property.Name, property.Value);
                }
                return;
            }
            var values = (JObject)Defaults(displayWidth, displayHeight)[group];
            if (group == "input") values["bindings"] = Draft["input"]["bindings"];
            if (group == "graphics")
            {
                values["speed_effect"] = Draft["graphics"]["speed_effect"];
                foreach (string key in AdminGraphics) values[key] = Draft["graphics"][key];
            }
            Draft[group] = values;
            Clean = false;
            if (group == "sound") { Committed[group] = Draft[group].DeepClone(); Persist(); }
        }
        static readonly string[] AdminGraphics = { "wind", "toon_objects", "toon_ground" };
        static readonly string[] AdminDisplay = { "foot_ik", "moving_foot_ik", "npc_foot_ik", "skirt_fix", "technical_mission_sounds" };

        internal bool TryBind(string action, string slot, string path)
        {
            var rows = Draft["input"]["bindings"];
            string conflict = SettingsInputDefaults.Conflict(rows, action, slot, path);
            if (conflict != null)
            {
                // There is only one pad slot per action. Exchange the two editable
                // slots together, keeping system keys and LB combinations intact.
                if (slot != "pad" || conflict is "Menu" or "Escape" or "Option") return false;
                string previous = (string)rows[action][slot];
                if (SettingsInputDefaults.Conflict(rows, conflict, slot, previous, action) != null ||
                    SettingsInputDefaults.Conflict(rows, action, slot, path, conflict) != null) return false;
                Set("input.bindings." + conflict + ".pad", previous);
            }
            Set("input.bindings." + action + "." + slot, path);
            return true;
        }

        internal void ResetBindings(bool gamepad)
        {
            var defaults = SettingsInputDefaults.Create();
            foreach (var action in defaults.Properties())
                foreach (var slot in ((JObject)action.Value).Properties())
                    if ((slot.Name == "pad") == gamepad)
                        Set("input.bindings." + action.Name + "." + slot.Name, (string)slot.Value);
        }

        // Remember the preferred fullscreen mode while windowed for the fullscreen shortcut.
        internal static UnityEngine.FullScreenMode ScreenMode(JToken graphics) =>
            (bool)graphics["windowed"] ? UnityEngine.FullScreenMode.Windowed :
            (bool)graphics["exclusive"] ? UnityEngine.FullScreenMode.ExclusiveFullScreen : UnityEngine.FullScreenMode.FullScreenWindow;

        static int PresetShadows(int detail) => detail switch { 0 => 3, 1 or 2 => 2, 3 => 1, _ => 0 };

        public void Preset(int index)
        {
            if (index < 0 || index > 4) return;
            Set("graphics.detail", index);
            Set("graphics.visibility", new[] { 10, 7.5f, 5, 2.5f, 0 }[index]);
            Set("graphics.particles", new[] { 3, 3, 2, 1, 0 }[index]);
            foreach (var key in new[] { "toon", "glow" }) Set("graphics." + key, index < 4);
            foreach (var key in new[] { "anisotropic", "fade", "ambient_occlusion" }) Set("graphics." + key, index < 3);
            Set("graphics.vegetation", index < 2); Set("graphics.shadow", PresetShadows(index));
            Set("graphics.texture", index < 3 ? 0 : index - 2);
        }
        public void Apply() { Committed = Copy(Draft); Persist(); Clean = true; }
        internal void ExportProfile(string file)
        {
            var profile = Copy(Committed);
            profile.Remove("graphics");
            File.WriteAllText(file, profile.ToString(Formatting.Indented));
        }

        internal void ImportProfile(string file)
        {
            var profile = ReadTransfer(file);
            if ((string)profile["schema"] != Schema) throw new InvalidDataException("Unsupported options schema.");
            profile["graphics"] = Committed["graphics"].DeepClone();
            if (profile["display"] is JObject display)
            {
                display["journal_new_text_only"] ??= true;
                display["moving_foot_ik"] ??= false;
            }
            Validate(profile);
            var previous = Committed;
            Committed = profile;
            try { Persist(false); }
            catch { Committed = previous; throw; }
            Open();
            Changed?.Invoke();
        }

        internal JObject ReadCompass(string file)
        {
            var priorities = ReadTransfer(file);
            var test = Copy(Draft);
            test["compass_priorities"] = priorities;
            Validate(test);
            return priorities;
        }

        static JObject ReadTransfer(string file)
        {
            if (new FileInfo(file).Length > 1024 * 1024) throw new InvalidDataException("Options file too large.");
            return JObject.Parse(File.ReadAllText(file), new JsonLoadSettings
            {
                DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
            });
        }

        public void Cancel()
        {
            if (Clean) { Apply(); return; }
            var input = Committed["input"].DeepClone();
            Committed = Copy(opening); Committed["input"] = input;
            Draft = Copy(Committed); Persist(); Clean = true;
        }
        // A wheel tick must not serialize the complete profile on the main thread.
        // Keep all three views current and flush once after a burst of zoom input.
        bool zoomDirty;
        internal void RememberCameraDistance(bool mounted, float distance)
        {
            if (LoadError != null) return;
            string mode = mounted ? "vehicle" : "foot";
            foreach (var snapshot in new[] { Committed, Draft, opening })
                snapshot["camera"][mode]["distance"] = distance;
            zoomDirty = true;
        }

        internal void FlushCameraDistance()
        {
            if (!zoomDirty) return;
            try { Persist(false); }
            catch (Exception error) { UnityEngine.Debug.LogWarning("Camera distance not saved: " + error.Message); }
            finally { zoomDirty = false; }
        }

        internal void SaveChatSize(UnityEngine.Vector2 size)
        {
            if (LoadError != null || ((float)Committed["chat"]["width"] == size.x &&
                (float)Committed["chat"]["height"] == size.y)) return;
            // A drag commits independently of the options dialog's open/cancel cycle.
            foreach (var snapshot in new[] { Committed, Draft, opening })
            {
                snapshot["chat"]["width"] = size.x;
                snapshot["chat"]["height"] = size.y;
            }
            Persist(false);
        }
        internal void SaveChatVisibility(bool visible)
        {
            if (LoadError != null || (bool)Committed["chat"]["show_in_game"] == visible) return;
            foreach (var snapshot in new[] { Committed, Draft, opening })
                snapshot["chat"]["show_in_game"] = visible;
            Persist(false);
        }
        void Persist(bool notify = true)
        {
            if (LoadError != null) throw new IOException("Options file was not overwritten: " + LoadError);
            Validate(Committed);
            if (path != null)
            {
                var directory = Path.GetDirectoryName(Path.GetFullPath(path));
                Directory.CreateDirectory(directory);
                var temporary = path + ".tmp";
                File.WriteAllText(temporary, Committed.ToString(Formatting.Indented));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            zoomDirty = false;
            if (notify) Changed?.Invoke();
        }
        static JObject Copy(JObject value) => (JObject)value.DeepClone();
        static void Validate(JObject value)
        {
            void Shape(JToken actual, JToken expected, string key)
            {
                if (expected is JObject obj)
                {
                    if (!(actual is JObject)) throw new InvalidDataException("Invalid options object: " + key);
                    foreach (var property in obj.Properties()) Shape(actual[property.Name], property.Value, key + "." + property.Name);
                    return;
                }
                bool numeric = expected.Type == JTokenType.Integer || expected.Type == JTokenType.Float;
                if (actual == null || (numeric ? actual.Type != JTokenType.Integer && actual.Type != JTokenType.Float : actual.Type != expected.Type))
                    throw new InvalidDataException("Invalid options value: " + key);
                if (numeric && (double.IsNaN((double)actual) || double.IsInfinity((double)actual))) throw new InvalidDataException("Non-finite options value: " + key);
            }
            void Range(string key, double min, double max, bool integral = true)
            {
                double number = value.SelectToken(key).Value<double>();
                if (number < min || number > max || integral && number != Math.Truncate(number)) throw new InvalidDataException("Out-of-range options value: " + key);
            }
            var defaults = Defaults();
            Shape(value, defaults, "options");
            if ((string)value["text_locale"] != "en" && (string)value["text_locale"] != "ru" ||
                (string)value["voice_locale"] != "en" && (string)value["voice_locale"] != "ru") throw new InvalidDataException("Unsupported options locale.");
            Range("graphics.renderer", 0, 3);
            Range("graphics.upscaler", 0, 3);
            Range("graphics.upscale_preset", 0, 4);
            Range("graphics.frame_generation", 0, 2);
            Range("graphics.nvidia_latency", 0, 2);
            Range("graphics.shadow_refresh", 0, 7);
            foreach (int icon in GameplayCompass.IconOrder) Range("compass_priorities." + icon, 0, int.MaxValue);
            if (value["movement"]["speed_curve"] is not JArray rows || rows.Count == 0)
                throw new InvalidDataException("Invalid speed curve.");
            int previous = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                string row = $"movement.speed_curve[{i}]";
                Shape(rows[i], defaults["movement"]["speed_curve"][0], row);
                Range(row + ".speed", previous + 1, int.MaxValue - 1);
                Range(row + ".fov", -150, 150, false);
                Range(row + ".blur", 0, 100, false);
                previous = (int)rows[i]["speed"];
            }
            Range("graphics.width", 320, 16384); Range("graphics.height", 200, 16384); Range("graphics.detail", 0, 5);
            Range("graphics.visibility", 0, 10, false); Range("graphics.particles", 0, 3); Range("graphics.shadow", 0, 3); Range("graphics.texture", 0, 2);
            Range("display.ui_scale_factor", 0, 1, false);
            Range("display.nano_scale", 50, 100);
            Range("chat.width", GameplayChatPresentation.MinimumWidth, GameplayChatPresentation.MaximumWidth, false);
            Range("chat.height", GameplayChatPresentation.MinimumHeight, GameplayChatPresentation.MaximumHeight, false);
            foreach (string key in new[] { "master", "effects", "voice", "ambient", "music" }) Range("sound." + key, 0, 10);
            foreach (string key in new[] { "general", "buddy", "group" }) Range("colors." + key, 0, ColorPalette.ChatDefaults + ColorPalette.Count - 1);
            Range("camera.fov", 30, 90);
            Range("camera.dialogue", 0, 2);
            Range("camera.shoulder_distance", 30, 500);
            Range("camera.shoulder_x", -150, 150);
            Range("camera.shoulder_y", -150, 150);
            foreach (string mode in new[] { "foot", "vehicle" })
            {
                Range("camera." + mode + ".distance", 1, 15, false);
                foreach (string axis in new[] { "near_x", "near_y", "mid_x", "mid_y", "far_x", "far_y" })
                    Range("camera." + mode + "." + axis, -150, 150);
            }
            Range("input.light_bar", 0, 100);
            Range("input.sensitivity", 1, 10); Range("input.pad_sensitivity", 1, 10);
            Range("movement.walk_speed", NativePlayerMotor.MinWalkSpeed, NativePlayerMotor.MaxWalkSpeed);
            Range("movement.uphill_penalty", NativePlayerMotor.MinUphillPenalty, NativePlayerMotor.MaxUphillPenalty);
            Range("movement.rollback_acceleration", NativePlayerMotor.MinRollbackAcceleration, NativePlayerMotor.MaxRollbackAcceleration);
        }
        static void Put(JObject root, string key, JToken value)
        {
            int split = key.LastIndexOf('.');
            var owner = split < 0 ? root : (JObject)root.SelectToken(key.Substring(0, split));
            owner[key.Substring(split + 1)] = value;
        }
    }
}

using System;
using System.IO;
using System.Linq;
using FFOne.Content;
using FFOne.World;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UIElements;
using UnityEngine.Rendering;

namespace FFOne.UI
{
    public sealed partial class FrontendController
    {
        SettingsPreferences preferences;
        SettingsWindow settings;
        VisualElement worldMenu;
        int menuDismissedFrame = -1;
        JObject appliedGraphics;
        bool applySavedResolution;
        readonly NvidiaLatency latency = new();

        void OnApplicationFocus(bool focused)
        {
            ApplyLatency(focused);
            if (!focused) ClearLightBar();
        }

        void ApplyLatency(bool focused)
        {
            if (isActiveAndEnabled && settings != null)
            {
                var graphics = preferences.Committed["graphics"];
                // Streamline owns Reflex while DLSS Frame Generation is selected.
                bool reflex = (int)graphics["frame_generation"] == 2 && WorldFrameGeneration.Available(2)
                    && SettingsPreferences.ScreenMode(graphics) != FullScreenMode.ExclusiveFullScreen;
                latency.Apply(focused && !reflex ? (int)graphics["nvidia_latency"] : 0);
            }
        }

        void InitializeOptions()
        {
            PrepareAudioPreferences();
            // Explicit player launch dimensions also belong to validation tools and launchers.
            var args = Environment.GetCommandLineArgs();
            applySavedResolution = !Application.isEditor && !args.Any(arg =>
                arg.Equals("-screen-width", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("-screen-height", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("-screen-fullscreen", StringComparison.OrdinalIgnoreCase));
            settings = new SettingsWindow(UiLayers.For(Root).Host(UiLayer.Settings), preferences, PlayUiSound);
            settings.Closed += OnSettingsClosed;
            settings.UnignoreRequested += slot => gameplayUi?.UnignorePlayer(slot);
        }

        internal static string RendererSwitch(int renderer, GraphicsDeviceType active, string[] arguments)
        {
            // A launcher override also prevents relaunch loops if the requested driver falls back.
            if (arguments.Any(arg => arg.Equals("-force-d3d11", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("-force-d3d12", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("-force-vulkan", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("-force-glcore", StringComparison.OrdinalIgnoreCase))) return null;
            return renderer switch
            {
                1 when active != GraphicsDeviceType.Direct3D12 => "-force-d3d12",
                2 when active != GraphicsDeviceType.Direct3D11 => "-force-d3d11",
                3 when active != GraphicsDeviceType.Vulkan => "-force-vulkan",
                _ => null
            };
        }

        bool LaunchSelectedRenderer()
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR
            if (Application.isBatchMode) return false;
            LoadPreferences();
            string pending = Integration.DevelopmentConnection.OptionsPath(Application.persistentDataPath) + ".renderer-pending";
            try
            {
                // A failed device initialization never reaches managed code. Leave the next
                // normal launch on Unity's default API so the player can change the setting.
                if (File.Exists(pending))
                {
                    File.Delete(pending);
                    return false;
                }
                var args = Environment.GetCommandLineArgs();
                var flag = RendererSwitch(preferences.Get<int>("graphics.renderer"), SystemInfo.graphicsDeviceType, args);
                if (flag == null) return false;

                // Unity creates its graphics device before the first scene. Start the same
                // executable before loading content or signing in, preserving launcher options.
                using var process = System.Diagnostics.Process.GetCurrentProcess();
                var info = new System.Diagnostics.ProcessStartInfo(process.MainModule.FileName,
                    string.Join(" ", args.Skip(1).Select(QuoteArgument).Append(flag))) { UseShellExecute = false };
                File.WriteAllText(pending, flag);
                using var next = System.Diagnostics.Process.Start(info);
                if (next == null) return false;
                Application.Quit();
                return true;
            }
            catch (Exception error)
            {
                Debug.LogWarning("Could not switch renderer: " + error.Message);
            }
#endif
            return false;
        }

        internal static string QuoteArgument(string value)
        {
            // Windows doubles backslashes before an embedded quote or the closing quote.
            return "\"" + System.Text.RegularExpressions.Regex.Replace(value, @"(\\*)(""|$)",
                match => match.Groups[1].Value + (match.Groups[2].Length == 0 ? "" : "\\") + match.Value) + "\"";
        }

        void LoadPreferences()
        {
            if (preferences == null)
            {
                string path = Integration.DevelopmentConnection.OptionsPath(Application.persistentDataPath);
                var desktop = Screen.currentResolution;
                preferences = new SettingsPreferences(path, desktop.width, desktop.height);
                if (!File.Exists(path))
                {
                    preferences.Committed["text_locale"] = language;
                    preferences.Committed["voice_locale"] = language;
                    preferences.Open();
                }
            }
        }

        void PrepareAudioPreferences()
        {
            LoadPreferences();
            var value = preferences.Committed;
            GameAudio.SetMasterGain(AudioGain(value, "master"));
            if (audio)
            {
                audio.SetEffectsGain(AudioGain(value, "effects"));
                audio.SetGain(AudioGain(value, "music"), AudioGain(value, "ambient"), playMusic);
            }
        }

        public void OpenSettings()
        {
            if (busy || settings == null || settings.Visible || gameplayUi?.TranslationConsumesInput == true) return;
            CloseWorldMenu();
            RefreshBlockedPlayers();
            settings.Open(Session?.World?.UserLevel);
            if (networkWorld && gameplayUi != null) PlayUiSound("open_screen");
            UpdateWorldInputGate();
        }

        void HandleMenuShortcuts()
        {
            if (busy || !Application.isFocused || settings?.Visible == true || menuDismissedFrame == Time.frameCount) return;
            if (!networkWorld)
            {
                if (UnityEngine.InputSystem.Keyboard.current?.f10Key.wasPressedThisFrame == true) OpenSettings();
                return;
            }
            if (!networkWorld.MovementEnabled || networkWorld.DetachedCameraActive || networkWorld.UsingLauncher ||
                networkWorld.Riding || networkWorld.HudConsumedInput || gameplayUi?.TranslationConsumesInput == true) return;
            // Text fields own punctuation, including the menu and options shortcuts.
            if (gameplayUi?.EditingText == true)
            {
                if (UnityEngine.InputSystem.Keyboard.current?.escapeKey.wasPressedThisFrame == true) ToggleWorldMenu();
                return;
            }
            if (GameplayInput.Pressed(GameplayAction.Escape)) ToggleWorldMenu();
            else if (GameplayInput.Pressed(GameplayAction.Option)) OpenSettings();
        }

        void OnSettingsClosed()
        {
            if (networkWorld && gameplayUi != null) PlayUiSound("close_screen");
            UpdateWorldInputGate();
        }

        void RefreshBlockedPlayers()
        {
            if (settings == null) return;
            settings.SetBlockedPlayers(gameplayUi?.Social.Friends
                .Where(player => player?.Blocked == true)
                .Select(player => (player.Slot, player.Name)) ?? Enumerable.Empty<(int, string)>());
        }

        void ApplyOptions()
        {
            var value = preferences.Committed;
            GameplayInput.Apply(value);
            float scaleFactor = (float)value["display"]["ui_scale_factor"];
            bool scaleChanged = RetrobutionLayout.ScaleFactor != scaleFactor;
            RetrobutionLayout.ScaleFactor = scaleFactor;
            string nextLanguage = (string)value["text_locale"];
            if (nextLanguage != language) SetLanguage(nextLanguage);
            PrepareAudioPreferences();
            if (tutorial) tutorial.ConfigureCamera(preferences, Session?.World?.UserLevel);
            float walkSpeed = preferences.WalkSpeed(Session?.World?.UserLevel);
            if (tutorial) tutorial.ApplyPreferences(value, playMusic, walkSpeed);
            if (networkWorld)
            {
                networkWorld.Preferences = value;
                networkWorld.WalkSpeed = walkSpeed;
                networkWorld.ConfigureCamera(preferences, Session?.World?.UserLevel);
                networkWorld.ApplyGraphics();
                networkWorld.ApplyAvatarEffectsGain();
                networkWorld.MouseSensitivity = (float)value["input"]["sensitivity"] / 5;
                networkWorld.InvertMouseY = (bool)value["input"]["invert_y"];
            }
            gameplayUi?.ApplyDisplayPreferences(value);
            var graphics = (JObject)value["graphics"];
            // Shared profiles keep the admin's choices when a different character signs in.
            if (!ChatCommandCatalog.HasAdminAccess(Session?.World?.UserLevel) &&
                ((bool)graphics["toon_objects"] || (bool)graphics["toon_ground"]))
            {
                graphics = (JObject)graphics.DeepClone();
                graphics["toon_objects"] = false;
                graphics["toon_ground"] = false;
            }
            ApplyLatency(Application.isFocused);
            if (appliedGraphics == null || !JToken.DeepEquals(graphics, appliedGraphics))
            {
                if (appliedGraphics == null ? applySavedResolution : ((int)graphics["width"] != (int)appliedGraphics["width"] ||
                    (int)graphics["height"] != (int)appliedGraphics["height"] ||
                    SettingsPreferences.ScreenMode(graphics) != SettingsPreferences.ScreenMode(appliedGraphics)))
                {
                    int width = (int)graphics["width"], height = (int)graphics["height"];
                    var mode = SettingsPreferences.ScreenMode(graphics);
                    // Reapplying the active mode can recreate the swap chain on Windows.
                    if (Screen.width != width || Screen.height != height || Screen.fullScreenMode != mode)
                    {
                        bool restoringWindow = appliedGraphics == null && mode == FullScreenMode.Windowed && Screen.fullScreen;
                        Screen.SetResolution(width, height, mode);
                        if (restoringWindow) StartCoroutine(RestoreWindowSize(width, height));
                    }
                }
                QualitySettings.anisotropicFiltering = (bool)graphics["anisotropic"] ? AnisotropicFiltering.ForceEnable : AnisotropicFiltering.Disable;
                Shader.SetGlobalFloat("_FFOneDisableTerrainAnisotropy", (bool)graphics["anisotropic"] ? 0 : 1);
                Shader.SetGlobalFloat("_FFOneDisableToon", (bool)graphics["toon"] ? 0 : 1);
                Shader.SetGlobalFloat("_FFOneToonObjects", (bool)graphics["toon_objects"] ? 1 : 0);
                Shader.SetGlobalFloat("_FFOneToonGround", (bool)graphics["toon_ground"] ? 1 : 0);
                Shader.SetGlobalFloat("_FFOneCelShading", (bool)graphics["cel_shading"] ? 1 : 0);
                QualitySettings.globalTextureMipmapLimit = (int)graphics["texture"];
            }
            appliedGraphics = (JObject)graphics.DeepClone();
            if (scaleChanged)
            {
                Layout();
                LayoutLoadingScreen();
                settings?.Layout();
                gameplayUi?.RefreshViewport();
            }
        }

        static System.Collections.IEnumerator RestoreWindowSize(int width, int height)
        {
            // Unity reports the requested size on the first frame. On Windows the subsequent
            // resize event can restore the borderless desktop dimensions one frame later.
            yield return null;
            yield return null;
            if (!Screen.fullScreen && (Screen.width != width || Screen.height != height))
                Screen.SetResolution(width, height, FullScreenMode.Windowed);
        }

        public static float AudioGain(JObject options, string channel) =>
            (bool)options["sound"][channel + "_enabled"] ? (float)options["sound"][channel] / 10 : 0;

        void UpdateWorldInputGate()
        {
            menuDismissedFrame = Time.frameCount;
            if (networkWorld) networkWorld.ConsumeHudInput();
            if (tutorial) tutorial.ConsumeHudInput();
            ApplyWorldInputGate();
        }

        void ApplyWorldInputGate()
        {
            if (gameplayUi != null) ObserveNanoUi();
            bool modal = worldMenu != null || settings?.Visible == true || busy;
            gameplayUi?.SetInteractionSuspended(modal || revivePrompt != null || gameplayState?.Snapshot.Hp == 0);
            bool blocked = modal || gameplayUi?.InputBlocked == true || revivePrompt != null || gameplayState?.Snapshot.Hp == 0;
            if (networkWorld)
            {
                networkWorld.ConversationNpcId = gameplayUi?.ConversationNpcId;
                networkWorld.InputBlocked = blocked;
                networkWorld.NanoComOpen = !modal && gameplayUi?.Windows.Current == GameplayWindow.NanoCom;
                networkWorld.MenuAutoRun = !modal && revivePrompt == null && gameplayState?.Snapshot.Hp > 0 && gameplayUi?.AllowsMenuAutoRun == true;
                // Opening the admin camera page must not replace a dance or autorun with the computer pose.
                bool preserveMotion = gameplayUi?.Windows.Current == GameplayWindow.Admin && networkWorld.PreserveAdminMotion;
                networkWorld.FullUiRequested = gameplayUi != null && (gameplayUi.UsesComputer && !preserveMotion || settings?.Visible == true);
                networkWorld.InventoryLoopRequested = gameplayUi?.UsesInventoryLoop == true && settings?.Visible != true;
            }
            if (tutorial) tutorial.ExternalInputBlocked = blocked;
        }

        void ToggleWorldMenu() => ToggleWorldMenuCore(false);

        void ToggleWorldMenuCore(bool fromGameplayNavigation)
        {
            if (busy || gameplayUi?.TranslationConsumesInput == true || !fromGameplayNavigation && Time.frameCount == menuDismissedFrame) return;
            if (settings?.Visible == true) return;
            if (worldMenu != null) { CloseWorldMenu(); return; }
            if (!fromGameplayNavigation && gameplayUi?.CloseWindow() == true) { UpdateWorldInputGate(); return; }
            worldMenu = FFView.Instantiate("ui/views/Retrobution/QuitMenu", "quit-root");
            UiLayers.For(Root).Add(worldMenu, UiLayer.Dialog);
            var dialog = FFView.Require<VisualElement>(worldMenu, "quit-dialog");
            var backdrop = FFView.Require<VisualElement>(worldMenu, "quit-backdrop");
            void Place()
            {
                int width = Mathf.RoundToInt(Root.resolvedStyle.width), height = Mathf.RoundToInt(Root.resolvedStyle.height);
                if (width <= 0 || height <= 0) return;
                float scale = RetrobutionLayout.Scale(height);
                FFWidgets.Rect(dialog, RetrobutionLayout.QuitDialog(width, height));
                FFWidgets.Rect(backdrop, RetrobutionLayout.QuitBackdrop(width, height));
                foreach (var element in new[] { dialog, backdrop })
                {
                    element.style.transformOrigin = new TransformOrigin(0, 0);
                    element.style.scale = new Scale(new Vector3(scale, scale, 1));
                }
            }
            worldMenu.RegisterCallback<GeometryChangedEvent>(_ => Place()); Place();
            BindWorldMenu("change-character", "ui.quit_menu.change_character", "CHANGE CHARACTER", () => CancelTutorial());
            BindWorldMenu("quit-game", "ui.quit_menu.quit_game", "QUIT GAME", QuitWorld);
            BindWorldMenu("cancel", "ui.common.cancel", "CANCEL", CloseWorldMenu);
            UpdateWorldInputGate();
        }

        void BindWorldMenu(string name, string key, string fallback, Action action)
        {
            var button = FFView.Require<Button>(worldMenu, name);
            var label = FFView.Require<Label>(button, name + "-label");
            label.SetCopy(FFStyle.Caption(T(key, fallback)));
            FFWidgets.Font(label, false, 12);
            button.clicked += action;
        }

        async void QuitWorld()
        {
            if (worldTransition || worldLifetime == null) return;
            worldTransition = true; SetBusy(true);
            var operation = worldLifetime;
            try
            {
                await movementTask;
                await Session.LeaveWorldAsync(operation.Token);
                if (!CurrentWorldOperation(operation)) return;
                DisposeWorldFlow(); Application.Quit();
#if UNITY_EDITOR
                UnityEditor.EditorApplication.isPlaying = false;
#endif
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (CurrentWorldOperation(operation))
                {
                    DisposeWorldFlow(); SetWorldPresentation(false);
                    if (Session.IsLoggedIn) ShowSelection(); else ShowLogin();
                    ShowError(error.Message);
                }
            }
            finally { if (this) SetBusy(false); }
        }

        void CloseWorldMenu()
        {
            worldMenu?.RemoveFromHierarchy(); worldMenu = null; UpdateWorldInputGate();
        }
    }
}

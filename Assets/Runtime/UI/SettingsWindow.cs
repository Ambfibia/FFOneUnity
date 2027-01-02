using System;
using System.Collections.Generic;
using System.Linq;
using FFOne.Content;
using UnityEngine;
using UnityEngine.UIElements;

namespace FFOne.UI
{
    /// <summary>Editable OptionMode window. Gameplay adapters consume Preferences.Committed.</summary>
    public sealed partial class SettingsWindow : IDisposable
    {
        readonly VisualElement host, overlay, window, popup, message, messageBox;
        readonly Label messageText;
        readonly Button messageOk;
        static readonly string[] tabs = { "graphics", "audio", "game-ui", "gameplay", "social", "admin", "controls" };
        readonly Button[] tabButtons = new Button[tabs.Length];
        readonly VisualElement[] pages = new VisualElement[tabs.Length];
        VisualElement dropdown, popupFocus;
        readonly List<(TextElement Element, string Key, string Fallback)> captions = new();
        readonly List<Action> refreshers = new();
        public SettingsPreferences Preferences { get; }
        public bool Visible => overlay.ClassListContains("option-overlay--open");
        public event Action<string, string> LocaleChanged;
        public event Action Closed;
        public event Action<int> UnignoreRequested;
        int blockedSelection = -1;
        bool modalOpen;
        internal bool BlocksTabNavigation => Visible && (modalOpen || CapturingBinding);

        public SettingsWindow(VisualElement host, SettingsPreferences preferences, Action<string> playSound = null)
        {
            this.host = host; Preferences = preferences;
            overlay = FFView.InstantiateClass("ui/views/Settings", "option-overlay");
            window = FFView.RequireClass<VisualElement>(overlay, "option-window");
            popup = FFView.RequireClass<VisualElement>(window, "option-popup-layer");
            message = FFView.RequireClass<VisualElement>(overlay, "option-popup-message");
            messageBox = FFView.RequireClass<VisualElement>(message, "option-message-box");
            messageText = FFView.RequireClass<Label>(message, "option-message-text");
            messageOk = FFView.RequireClass<Button>(message, "option-message-ok");
            messageOk.clicked += DismissPopup;
            host.Add(overlay);
            overlay.Query<SettingsLocalizedLabel>().ForEach(label => captions.Add((label, label.LocalizationKey, label.text)));
            overlay.Query<SettingsLocalizedButton>().ForEach(button =>
            {
                captions.Add((button, button.LocalizationKey, button.text));
                FFWidgets.AutoFit(button);
            });
            for (int i = 0; i < tabs.Length; ++i)
            {
                int tab = i;
                tabButtons[i] = FFView.RequireClass<Button>(window, "tab-" + tabs[i]);
                pages[i] = FFView.RequireClass<VisualElement>(window, "option-page-" + tabs[i]);
                tabButtons[i].clicked += () => SelectTab(tab);
            }
            B("settings-close").clicked += Close;
            cameraSettings = B("camera-settings");
            cameraBack = B("camera-back");
            cameraSettings.clicked += () => ShowCamera(true);
            cameraBack.clicked += () => ShowCamera(false);
            B("settings-apply").clicked += () => Execute(() => { Preferences.Apply(); Refresh(); });
            B("settings-save").clicked += () => Execute(() => { Preferences.Apply(); Hide(); });
            foreach (string group in new[] { "graphics", "sound", "display", "gameplay", "colors", "social", "input", "camera", "admin-camera", "trials" })
            { string captured = group; B("default-" + group).clicked += () => Execute(() => { Preferences.Reset(captured); Refresh(); }); }
            window.Query<Button>(className: "option-radio").ForEach(BindRadio);
            window.Query<Slider>(className: "option-slider").ForEach(BindSlider);
            BindChoice("detail", new[]
            {
                ("ui.option.graphics.detail.best_quality_value", "BestQuality"),
                ("ui.option.graphics.detail.good_quality_value", "GoodQuality"),
                ("ui.option.graphics.detail.balanced_value", "Balanced"),
                ("ui.option.graphics.detail.good_performance_value", "GoodPerformance"),
                ("ui.option.graphics.detail.best_performance_value", "BestPerformance")
            }, () => Preferences.Get<int>("graphics.detail"), i => Preferences.Preset(i),
                ("ui.option.graphics.detail.custom_value", "Custom"));
            BindChoice("shadow", new[]
            {
                ("ui.option.graphics.shadow.none", "No dynamic shadows"),
                ("ui.option.common.low", "Low"), ("ui.option.common.medium", "Medium"), ("ui.option.common.high", "High")
            }, () => Preferences.Get<int>("graphics.shadow"), i => SetGraphics("graphics.shadow", i));
            BindChoice("texture", new[]
            {
                ("ui.option.common.high", "High"), ("ui.option.common.medium", "Medium"), ("ui.option.common.low", "Low")
            }, () => Preferences.Get<int>("graphics.texture"), i => SetGraphics("graphics.texture", i));
            BindChoice("renderer", new[]
            {
                ("ui.option.graphics.renderer_auto", "Automatic"),
                (null, "Direct3D 12"), (null, "Direct3D 11"), (null, "Vulkan")
            }, () => Preferences.Get<int>("graphics.renderer"), i => Preferences.Set("graphics.renderer", i));
            var rendererInfo = FFView.RequireClass<Label>(window, "option-renderer-info");
            refreshers.Add(() =>
            {
                string active = SystemInfo.graphicsDeviceType switch
                {
                    UnityEngine.Rendering.GraphicsDeviceType.Direct3D12 => "Direct3D 12",
                    UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 => "Direct3D 11",
                    _ => SystemInfo.graphicsDeviceType.ToString()
                };
                rendererInfo.SetCopy(T("ui.option.graphics.renderer_info", "Using {api} · Changes after restart")
                    .Substitute("{api}", active));
            });
            BindChoice("screen-mode", new[]
            {
                ("ui.option.graphics.windowed", "Windowed"),
                ("ui.option.graphics.borderless", "Borderless window"),
                ("ui.option.graphics.fullscreen", "Fullscreen")
            }, () => Preferences.Get<bool>("graphics.windowed") ? 0 : Preferences.Get<bool>("graphics.exclusive") ? 2 : 1,
            i =>
            {
                Preferences.Set("graphics.windowed", i == 0);
                if (i != 0) Preferences.Set("graphics.exclusive", i == 2);
            });
            var languages = new[] { ("ui.option.language.english", "ENGLISH"), ("ui.option.language.russian", "RUSSIAN") };
            foreach (var (role, key) in new[] { ("text-locale", "text_locale"), ("voice-locale", "voice_locale") })
            {
                BindChoice(role, languages, () => Preferences.Get<string>(key) == "ru" ? 1 : 0,
                    i =>
                    {
                        var locale = i == 1 ? "ru" : "en";
                        Preferences.SetLocale(key, locale);
                        LocaleChanged?.Invoke(key, locale);
                    });
            }
            BindResolution(); BindPalettes(); BindMappings(); BindSpeedEffects(); BindCompassPriorities(); BindUpscaler();
            B("default-light").clicked += () => { Preferences.Set("input.light_bar", 100); Refresh(); };
            BindChoice("shadow-refresh", new[]
            {
                ("ui.option.shadow.never", "Never"), ("ui.option.shadow.h12", "12 hours"),
                ("ui.option.shadow.h6", "6 hours"), ("ui.option.shadow.h3", "3 hours"),
                ("ui.option.shadow.h1", "1 hour"), ("ui.option.shadow.m30", "30 minutes"),
                ("ui.option.shadow.m10", "10 minutes"), ("ui.option.shadow.live", "Real time")
            }, () => Preferences.Get<int>("graphics.shadow_refresh"), i => Preferences.Set("graphics.shadow_refresh", i));
            BindChoice("nvidia-latency", new[]
            {
                ("ui.option.common.off", "Off"), ("ui.option.common.on", "On"),
                ("ui.option.graphics.nvidia_boost", "On + Boost")
            }, () => Preferences.Get<int>("graphics.nvidia_latency"), i => Preferences.Set("graphics.nvidia_latency", i));
            B("unignore").SetEnabled(false);
            B("unignore").clicked += () => { if (blockedSelection >= 0) UnignoreRequested?.Invoke(blockedSelection); };
            host.RegisterCallback<GeometryChangedEvent>(OnGeometry);
            overlay.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
            // The overlay also owns the choice lists and key bindings created after Open.
            void PlayControl(IEventHandler target)
            {
                var element = target as VisualElement;
                var button = element as Button ?? element?.GetFirstAncestorOfType<Button>();
                if (button != null && button.enabledInHierarchy) playSound?.Invoke("button");
            }
            overlay.RegisterCallback<PointerDownEvent>(evt =>
            {
                if (evt.button == 0) PlayControl(evt.target);
            }, TrickleDown.TrickleDown);
            overlay.RegisterCallback<NavigationSubmitEvent>(evt => PlayControl(evt.target), TrickleDown.TrickleDown);
            SelectTab(0); Refresh();
        }
        public void Open(int? userLevel = null)
        {
            bool admin = ChatCommandCatalog.HasAdminAccess(userLevel);
            window.EnableInClassList("option-has-admin", admin);
            tabButtons[Array.IndexOf(tabs, "admin")].SetEnabled(admin);
            refreshUpscalers();
            window.EnableInClassList("option-has-nvidia", NvidiaLatency.Available);
            Preferences.Open(); overlay.AddToClassList("option-overlay--open"); overlay.BringToFront();
            SelectTab(0); Refresh(); Layout(); overlay.Focus();
        }
        public void Close() { if (!Visible) return; Execute(() => { Preferences.Cancel(); Hide(); }); }
        void Hide() { DismissPopup(); EndCapture(); overlay.RemoveFromClassList("option-overlay--open"); Closed?.Invoke(); }
        public void Dispose()
        {
            EndCapture();
            host.UnregisterCallback<GeometryChangedEvent>(OnGeometry);
            overlay.RemoveFromHierarchy();
        }
        void OnGeometry(GeometryChangedEvent _) => Layout();
        internal void Layout()
        {
            float width = host.resolvedStyle.width, height = host.resolvedStyle.height;
            if (!(width > 0 && height > 0)) return;
            // cnOptionMode.OnGUI uses the shared center pivot. Keep the entire dialog reachable on narrow screens.
            float scale = Mathf.Min(RetrobutionLayout.Scale(height), width / 1020, height / 638);
            window.style.scale = new Scale(new Vector3(scale, scale, 1));
            FFWidgets.LayoutPrompt(messageBox, width, height);
            window.style.left = (width - 1020 * scale) / 2; window.style.top = (height - 638 * scale) / 2;
        }
        void SelectTab(int selectedTab)
        {
            if (modalOpen || !tabButtons[selectedTab].enabledSelf) return;
            EndCapture();
            window.RemoveFromClassList("option-camera-open");
            for (int i = 0; i < tabs.Length; i++)
            {
                bool active = i == selectedTab;
                tabButtons[i].EnableInClassList("selected", active);
                pages[i].EnableInClassList("option-page--selected", active);
            }
        }
        void BindRadio(Button button)
        {
            string key = button.name.Substring(0, button.name.LastIndexOf('-'));
            bool automatic = button.ClassListContains("option-hud-auto");
            bool changesDetail = button.parent.ClassListContains("option-graphics-switch");
            bool enabled = automatic || button.name.EndsWith("-on", StringComparison.Ordinal);
            string autoKey = button.parent.ClassListContains("option-hud-modes") ? key + "_auto" : null;
            button.clicked += () => Execute(() =>
            {
                if (changesDetail) SetGraphics(key, enabled);
                else Preferences.Set(key, enabled);
                if (autoKey != null) Preferences.Set(autoKey, automatic);
                Refresh();
            });
            refreshers.Add(() =>
            {
                bool selected = Preferences.Get<bool>(key) == enabled;
                if (enabled && autoKey != null) selected &= Preferences.Get<bool>(autoKey) == automatic;
                button.EnableInClassList("selected", selected);
                if (automatic) button.tooltip = T("ui.option." + key + "_auto", "Auto");
            });
        }
        void BindSlider(Slider slider)
        {
            BindSliderInput(slider);
            bool nanoScale = slider.ClassListContains("option-nano-scale");
            if (slider.ClassListContains("option-speed-slider") || slider.ClassListContains("option-camera-fov") ||
                slider.ClassListContains("option-volume-slider") || nanoScale)
            {
                var track = FFView.RequireClass<VisualElement>(slider, Slider.trackerUssClassName);
                var texture = FFWidgets.Texture("ui/en/option/slider-track");
                if (texture)
                {
                    track.AddToClassList("option-wide-track");
                    track.generateVisualContent += context => DrawWideTrack(context, texture);
                }
            }
            if (slider.ClassListContains("option-speed-slider")) return;
            if (slider.ClassListContains("option-scale-factor"))
            {
                const string scaleKey = "display.ui_scale_factor";
                var label = FFView.RequireClass<Label>(slider.parent, "option-scale-value");
                slider.RegisterValueChangedCallback(e => Execute(() =>
                {
                    Preferences.Set(scaleKey, e.newValue);
                    label.text = Mathf.RoundToInt(e.newValue * 100) + "%";
                    B("settings-apply").SetEnabled(!Preferences.Clean);
                }));
                refreshers.Add(() =>
                {
                    slider.SetValueWithoutNotify(Preferences.Get<float>(scaleKey));
                    label.text = Mathf.RoundToInt(slider.value * 100) + "%";
                });
                return;
            }
            string key = nanoScale ? "display.nano_scale" : slider.name;
            if (nanoScale || slider.ClassListContains("option-percent"))
            {
                var percent = FFView.RequireClass<Label>(slider.parent, "option-nano-percent");
                refreshers.Add(() => percent.text = Preferences.Get<int>(key) + "%");
            }
            slider.RegisterValueChangedCallback(e => Execute(() =>
            {
                int step = Mathf.RoundToInt(e.newValue);
                if (key is "graphics.visibility" or "graphics.particles") SetGraphics(key, step); else Preferences.Set(key, step);
                Refresh();
            }));
            refreshers.Add(() => slider.SetValueWithoutNotify(Preferences.Get<float>(key)));
        }
        void SetGraphics(string key, object value) { Preferences.Set(key, value); Preferences.Set("graphics.detail", 5); }
        void BindChoice(string role, (string Key, string Fallback)[] choices, Func<int> selection, Action<int> changed,
            (string Key, string Fallback) fallback = default)
        {
            var button = B(role);
            refreshers.Add(() =>
            {
                int index = selection();
                var caption = index >= 0 && index < choices.Length ? choices[index] : fallback;
                button.SetCopy(T(caption.Key, caption.Fallback));
            });
            button.clicked += () => Choose(button, choices.Select(caption => T(caption.Key, caption.Fallback)).ToArray(),
                i => Execute(() => { changed(i); Refresh(); }));
        }
        void BindUpscaler()
        {
            var button = B("upscaler");
            var preset = B("upscale-preset");
            const string presetKey = "graphics.upscale_preset";
            BindChoice("upscale-preset", new[]
            {
                ("ui.option.graphics.upscale_native", "Native"),
                ("ui.option.graphics.upscale_quality", "Quality"),
                ("ui.option.graphics.upscale_balanced", "Balanced"),
                ("ui.option.graphics.upscale_performance", "Performance"),
                ("ui.option.graphics.upscale_ultra_performance", "Ultra Performance")
            }, () => Preferences.Get<int>(presetKey), i => SetGraphics(presetKey, i));
            string Label(int index) => index switch
            {
                1 => "AMD FSR", 2 => "AMD FSR 3", 3 => "NVIDIA DLSS", _ => T("ui.option.common.off", "Off")
            };
            var modes = new List<int>();
            refreshers.Add(() =>
            {
                int selected = Preferences.Get<int>("graphics.upscaler");
                button.SetCopy(Label(modes.Contains(selected) ? selected : 0));
                preset.SetEnabled(selected != 0 && modes.Contains(selected));
            });
            button.clicked += () => Choose(button, modes.Select(Label).ToArray(),
                i => Execute(() => { SetGraphics("graphics.upscaler", modes[i]); Refresh(); }));
            var generator = B("frame-generation");
            var latency = B("nvidia-latency");
            const string generationKey = "graphics.frame_generation";
            string GeneratorLabel(int index) => index switch
            {
                1 => "AMD FSR 3", 2 => "NVIDIA DLSS", _ => T("ui.option.common.off", "Off")
            };
            var generators = new List<int>();
            refreshers.Add(() =>
            {
                int selected = Preferences.Get<int>(generationKey);
                bool windowed = SettingsPreferences.ScreenMode(Preferences.Draft["graphics"]) != FullScreenMode.ExclusiveFullScreen;
                int active = windowed && generators.Contains(selected) ? selected : 0;
                generator.SetEnabled(generators.Count > 1 && windowed);
                generator.SetCopy(GeneratorLabel(active));
                generator.parent.tooltip = Application.isEditor
                    ? T("ui.option.graphics.frame_generation_editor", "Frame generation requires the Windows player.")
                    : T("ui.option.graphics.frame_generation_hint", "Requires DirectX 12 and a windowed or borderless display.");
                latency.SetEnabled(active != 2);
            });
            generator.clicked += () => Choose(generator, generators.Select(GeneratorLabel).ToArray(),
                i => Execute(() => { SetGraphics(generationKey, generators[i]); Refresh(); }));
            refreshUpscalers = () =>
            {
                modes.Clear();
                for (int i = 0; i <= 3; i++)
                    if (World.WorldUpscaling.Available(i)) modes.Add(i);
                button.SetEnabled(modes.Count > 1);
                generators.Clear();
                for (int i = 0; i <= 2; i++)
                    if (World.WorldFrameGeneration.Available(i)) generators.Add(i);
            };
        }

        Action refreshUpscalers;

        void BindResolution()
        {
            var modes = Screen.resolutions.Select(r => (r.width, r.height))
                .Concat(new[] { (1920, 1080), (1920, 1200),
                    (Preferences.Get<int>("graphics.width"), Preferences.Get<int>("graphics.height")) })
                .Distinct().OrderBy(m => m.Item1).ThenBy(m => m.Item2).ToArray();
            var button = B("resolution");
            refreshers.Add(() => button.text = $"{Preferences.Get<int>("graphics.width")} x {Preferences.Get<int>("graphics.height")}");
            button.clicked += () => Choose(button, modes.Select(m => $"{m.Item1} x {m.Item2}").ToArray(), i =>
            {
                Preferences.Set("graphics.width", modes[i].Item1);
                Preferences.Set("graphics.height", modes[i].Item2);
                Refresh();
            });
        }
        void Choose(Button button, string[] choices, Action<int> choose)
        {
            if (modalOpen) return; EndCapture(); modalOpen = true;
            popupFocus = button.focusController?.focusedElement as VisualElement ?? overlay;
            var shield = dropdown = new VisualElement();
            shield.AddToClassList("option-modal-shield");
            shield.RegisterCallback<PointerDownEvent>(e => { if (e.target == shield) DismissPopup(); });
            popup.Add(shield);
            var panel = new VisualElement(); panel.AddToClassList("option-choices");
            var position = window.WorldToLocal(button.worldBound.position);
            float listHeight = Mathf.Min(322, choices.Length * 23);
            panel.style.left = position.x; panel.style.top = Mathf.Max(0, Mathf.Min(position.y + button.resolvedStyle.height, 638 - listHeight - 8));
            panel.style.width = button.resolvedStyle.width; shield.Add(panel);
            var list = new ScrollView(ScrollViewMode.Vertical);
            list.AddToClassList("option-choices-list");
            list.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            panel.Add(list);
            for (int i = 0; i < choices.Length; i++)
            {
                int index = i; var option = new Button(() => { DismissPopup(); choose(index); }) { text = choices[i] };
                option.AddToClassList("ff-button"); option.AddToClassList("option-choice");
                list.Add(option);
            }
        }
        void DismissPopup()
        {
            curveShield?.RemoveFromClassList("option-curve-open");
            compassShield?.RemoveFromClassList("option-compass-open");
            colorPalette?.Close();
            dropdown?.RemoveFromHierarchy();
            dropdown = null;
            if (message.ClassListContains("option-popup-message--open"))
            {
                message.RemoveFromClassList("option-popup-message--open");
                overlay.RemoveFromClassList("option-overlay--message");
                window.SetEnabled(true);
                overlay.focusable = true;
            }
            modalOpen = false;
            popupFocus?.Focus();
            popupFocus = null;
        }
        void Message(string text, VisualElement focusOnDismiss = null)
        {
            DismissPopup();
            popupFocus = focusOnDismiss ?? window.panel?.focusController.focusedElement as VisualElement;
            modalOpen = true;
            overlay.Blur();
            overlay.focusable = false;
            window.SetEnabled(false);
            messageText.text = text;
            message.AddToClassList("option-popup-message--open");
            overlay.AddToClassList("option-overlay--message");
            messageOk.Focus();
            // The input callback can run before UI Toolkit resolves the dialog as visible.
            messageOk.schedule.Execute(() =>
            {
                if (message.ClassListContains("option-popup-message--open") &&
                    messageOk.panel?.focusController.focusedElement != messageOk)
                    messageOk.Focus();
            }).StartingIn(1);
        }
        void Execute(Action action) { try { action(); } catch (Exception e) { Message(e.Message); Debug.LogException(e); } }
        void Refresh()
        {
            bool russian = Preferences.Get<string>("text_locale") == "ru";
            bool languageChanged = overlay.ClassListContains("option-ru") != russian;
            overlay.EnableInClassList("option-ru", russian);
            foreach (var (element, key, fallback) in captions) element.SetCopy(T(key, fallback));
            if (languageChanged) FFWidgets.FitTree(overlay);
            foreach (var refresh in refreshers) refresh();
            B("settings-apply").SetEnabled(!Preferences.Clean);
        }
        string T(string key, string fallback)
        {
            if (string.IsNullOrEmpty(key)) return fallback ?? "";
            var value = LocalizationCatalog.Lookup(key, Preferences.Get<string>("text_locale"));
            return value == key ? fallback : value;
        }
        Button B(string role) => FFView.RequireClass<Button>(window, "option-role-" + role);
        public void SetBlockedPlayers(IEnumerable<(int Slot, string Name)> players)
        {
            var list = FFView.RequireClass<ScrollView>(window, "option-role-blocked-players");
            list.Clear();
            blockedSelection = -1;
            B("unignore").SetEnabled(false);
            foreach (var player in players.Where(p => p.Slot >= 0 && p.Slot < 50).Take(50))
            {
                int slot = player.Slot;
                var row = new Button { text = player.Name, enableRichText = false };
                row.AddToClassList("ff-button");
                row.AddToClassList("option-binding");
                row.AddToClassList("option-blocked-player");
                row.clicked += () => {
                    blockedSelection = slot;
                    B("unignore").SetEnabled(true);
                    list.Query<Button>(className: "option-blocked-player")
                        .ForEach(button => button.EnableInClassList("option-blocked-player--selected", button == row));
                };
                list.Add(row);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using FFOne.Content;
using FFOne.Network;
using UnityEngine;
using UnityEngine.UIElements;
using CharacterInfo = FFOne.Network.CharacterInfo;

namespace FFOne.UI
{
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-1000)]
    [RequireComponent(typeof(PanelRenderer))]
    public sealed partial class FrontendController : MonoBehaviour
    {
        [SerializeField] PanelRenderer document;

        [Header("Frontend preferences")]
        [SerializeField] string language = "ru";
        [SerializeField] bool playMusic = true;

        public FusionClient Session { get; private set; }
        public string Language => language;
        public string VoiceLanguage => (string)preferences?.Committed["voice_locale"] ?? language;
        internal float VoiceVolume => preferences == null ? 0 : AudioGain(preferences.Committed, "voice");
        public CharacterInfo SelectedCharacter { get; private set; }
        public VisualElement Root { get; private set; }
        public Image PreviewImage { get; private set; }
        public Image[] SlotPreviewImages { get; } = new Image[4];
        public event Action<CharacterInfo> CharacterSelected;
        public event Action<IReadOnlyList<CharacterInfo>> RosterChanged;
        public event Action<float> RotatePreview;
        public event Action<WorldEntry> WorldEntered;
        public event Action<NetworkEvent> NetworkEventReceived;
        public event Action<int, bool> CreateCharacterRequested;

        CancellationTokenSource lifetime;
        RetrobutionAudioController audio;
        PanelSettings ownedPanel;
        VisualElement panelContainer;
        VisualElement loginRoot, selectionRoot, selectionGroup, avatarGroup, loginPanel, modal;
        VisualElement loginBackground;
        VisualElement chrome, panorama;
        readonly Image[] backgrounds = new Image[FrontendLayout.BackgroundCount];
        readonly Button[] slotButtons = new Button[4];
        readonly VisualElement[] slotRows = new VisualElement[4];
        readonly Label[] slotNames = new Label[4], slotLevels = new Label[4], slotLocations = new Label[4], emptyLabels = new Label[4];
        TextField username, password;
        Button submit, create, delete, enter, musicButton, fullscreen, quit;
        Label avatarName, avatarStatus, status;
        bool busy, showingSelection;
        double selectionTime;
        int firstBackground = -1;
        float characterScale = 1;
        string statusText = "";
        string connectionErrorServerKey;
        const string DefaultBackground = "future/CSFutureBG_";
        string currentBackground = DefaultBackground;

        static string SelectionBackground(CharacterInfo character) => character == null
            ? DefaultBackground : CharacterLocations.RosterLocation(character)?.Background ?? DefaultBackground;

        static string SelectionFrame(string background, int frame) => "ui/en/character/selection/backgrounds/" + background + frame;

        void Awake()
        {
            World.WorldUpscaling.ConfigurePlayerUpscalers();
            lifetime = new CancellationTokenSource();
            Session = new FusionClient();
            InitializeProfiles();
            if (!document) TryGetComponent(out document);
            if (document.panelSettings == null)
            {
                ownedPanel = ScriptableObject.CreateInstance<PanelSettings>();
                ownedPanel.name = "FFOne Runtime Panel";
                ownedPanel.scaleMode = PanelScaleMode.ConstantPixelSize;
                document.panelSettings = ownedPanel;
            }
            document.panelSettings.scaleMode = PanelScaleMode.ConstantPixelSize;
            document.panelSettings.scale = 1;
            Root = new VisualElement { name = "ffone-frontend", focusable = true, tabIndex = -1 };
            Root.AddToClassList("frontend-root");
            // Other components use this tree even when frontend input is disabled.
            document.RegisterUIReloadCallback(AttachRoot);
        }

        void OnEnable()
        {
            GameplayInput.TrackGamepads();
            Root.RegisterCallback<PointerDownEvent>(OnPointerDown, TrickleDown.TrickleDown);
            Root.RegisterCallback<NavigationMoveEvent>(OnNavigationMove, TrickleDown.TrickleDown);
            Root.RegisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
            Root.RegisterCallback<GeometryChangedEvent>(OnRootGeometryChanged);
            if (!frontendInitialized) return;
            SetFrontendControlsEnabled(true);
            Layout();
        }

        void OnDisable()
        {
            GameplayInput.StopTrackingGamepads();
            Root.UnregisterCallback<PointerDownEvent>(OnPointerDown, TrickleDown.TrickleDown);
            Root.UnregisterCallback<NavigationMoveEvent>(OnNavigationMove, TrickleDown.TrickleDown);
            Root.UnregisterCallback<KeyDownEvent>(OnKey, TrickleDown.TrickleDown);
            Root.UnregisterCallback<GeometryChangedEvent>(OnRootGeometryChanged);
            ReleasePadFocus();
            SetFrontendControlsEnabled(false);
            ClearLightBar();
            latency.Apply(0);
        }

        void SetFrontendControlsEnabled(bool active)
        {
            loginRoot?.SetEnabled(active);
            selectionRoot?.SetEnabled(active);
            modal?.SetEnabled(active);
            if (preferences == null) return;
            if (active)
            {
                preferences.Changed += ApplyOptions;
                ApplyOptions();
            }
            else preferences.Changed -= ApplyOptions;
        }

        void OnRootGeometryChanged(GeometryChangedEvent evt) => Layout();

        static void OnNavigationMove(NavigationMoveEvent evt)
        {
            // InputForUI generates Tab and Shift+Tab separately from UI/Navigate.
            if (evt.direction is NavigationMoveEvent.Direction.Next or NavigationMoveEvent.Direction.Previous)
                evt.StopImmediatePropagation();
        }

        void OnPointerDown(PointerDownEvent evt)
        {
            if (sendingPadEvent)
            {
                Root.focusController.IgnoreEvent(evt);
                return;
            }
            if (padOwnsFocus) ReleasePadFocus();
            var target = evt.target as VisualElement;
            var button = target as Button ?? target?.GetFirstAncestorOfType<Button>();
            if (button == null || !button.enabledInHierarchy) return;

            // Toolkit normally keeps :focus after a pointer click. Focus the nearest
            // window instead so its shortcuts still work. Hover and press remain
            // transient, and selected tabs keep their own state.
            button.focusController.IgnoreEvent(evt);
            button.parent.Focus();
        }

        // Other controllers bind to Root in Start. Keep their tree and callbacks
        // when the renderer recreates its container or switches capture panels.
        void AttachRoot(PanelRenderer renderer, VisualElement container, int version)
        {
            if (panelContainer != container)
            {
                UnbindPanelContainer();
                panelContainer = container;
                panelContainer.RegisterCallback<DetachFromPanelEvent>(DetachRoot);
                panelContainer.RegisterCallback<AttachToPanelEvent>(ReattachRoot);
            }
            if (Root.parent != container) container.Add(Root);
        }

        // Live reload releases the old container's children before calling AttachRoot.
        // Keep the controller-owned tree alive across that replacement.
        void DetachRoot(DetachFromPanelEvent evt)
        {
            if (evt.target == panelContainer && Root.parent == panelContainer)
                Root.RemoveFromHierarchy();
        }

        void ReattachRoot(AttachToPanelEvent evt)
        {
            if (evt.target == panelContainer && Root.parent == null)
                panelContainer.Add(Root);
        }

        void UnbindPanelContainer()
        {
            if (panelContainer is { resourcesReleased: false })
            {
                panelContainer.UnregisterCallback<DetachFromPanelEvent>(DetachRoot);
                panelContainer.UnregisterCallback<AttachToPanelEvent>(ReattachRoot);
            }
            panelContainer = null;
        }

#if UNITY_EDITOR || DEBUG
        PanelSettings originalCaptureSettings;
        internal PanelSettings CreateCapturePanel(RenderTexture target, bool transparent = true)
        {
            if (!document || !document.panelSettings) throw new InvalidOperationException("Frontend has no runtime UI panel.");
            if (!originalCaptureSettings) originalCaptureSettings = document.panelSettings;
            var panel = Instantiate(document.panelSettings);
            try
            {
                panel.targetTexture = target;
                if (transparent)
                {
                    panel.clearColor = true;
                    panel.colorClearValue = Color.clear;
                }
                // PanelRenderer releases all remaining children when it replaces its container.
                Root.RemoveFromHierarchy();
                document.panelSettings = panel;
                return panel;
            }
            catch
            {
                ReleaseCapturePanel(this, panel);
                throw;
            }
        }

        internal static void ReleaseCapturePanel(FrontendController frontend, PanelSettings panel)
        {
            if (!panel) return;
            try
            {
                if (frontend && frontend.document && frontend.document.panelSettings == panel)
                {
                    if (frontend.Root is { resourcesReleased: false }) frontend.Root.RemoveFromHierarchy();
                    frontend.document.panelSettings = frontend.originalCaptureSettings;
                    frontend.originalCaptureSettings = null;
                }
            }
            finally
            {
                panel.targetTexture = null;
                UnityEngine.Rendering.CoreUtils.Destroy(panel);
            }
        }
#endif

        // Addressables may need the scene's asynchronous activation to finish.
        // Start runs after every Awake; dependent frontend components start later.
        async void Start()
        {
            TryGetComponent(out padCreator);
            language = PlayerPrefs.GetString("ffone.text-language", language);
#if UNITY_EDITOR || DEBUG
            if (Debug.isDebugBuild) language = UiSmokeLaunch.Locale ?? language;
#endif
            playMusic = PlayerPrefs.GetInt("ffone.music", playMusic ? 1 : 0) == 1;
            try { await InitializeFrontendAsync(lifetime.Token); }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                frontendInitialized = false;
                Debug.LogException(error, this);
                if (this) ShowError(error.Message);
            }
        }

        void Update()
        {
            if (!frontendInitialized) return;
            TickServerHealth();
            DispatchNetworkEvents();
            HandleMenuShortcuts();
            TickGameplayUi();
            UpdateLightBar();
            if (gameplayUi?.TranslationConsumesInput != true && (!networkWorld || !networkWorld.DetachedCameraActive)) TickGamepadNavigation();
            if (!showingSelection || selectionRoot.style.display == DisplayStyle.None) return;
            RefreshSelectionPreviewStatus();
            selectionTime = (selectionTime + Time.unscaledDeltaTime) % FrontendLayout.BackgroundPeriod;
            PositionPanorama();
        }

        void LateUpdate()
        {
            if (!frontendInitialized) return;
            TickWorldFlow();
            PresentGameplayFrame();
        }

        void OnDestroy()
        {
            selectionLoading?.Cancel(); selectionLoading?.Dispose(); selectionLoading = null;
            settings?.Dispose();
            DisposeWorldFlow();
            lifetime?.Cancel();
            lifetime?.Dispose();
            Session?.Dispose();
            if (audio) Destroy(audio);
            if (document) document.UnregisterUIReloadCallback(AttachRoot);
            UnbindPanelContainer();
            Root?.RemoveFromHierarchy();
            if (ownedPanel != null) Destroy(ownedPanel);
            ContentAssets.ReleaseCached();
        }

        public void ShowLogin()
        {
            ResumeSelectionMusic();
            selectionPresentationVersion++; selectionPreparing = false;
            selectionLoading?.Cancel(); selectionLoading?.Dispose(); selectionLoading = null;
            HideLoading();
            showingSelection = false;
            loginRoot.style.display = DisplayStyle.Flex;
            selectionRoot.style.display = DisplayStyle.None;
            SelectedCharacter = null;
            CharacterSelected?.Invoke(null);
            RosterChanged?.Invoke(Array.Empty<CharacterInfo>());
            CloseModal();
            SetStatus("");
            Layout();
            BuildAccountControls();
            if (savedAccount == null) username.Focus();
            else loginRoot.Focus();
        }

        public async void ShowSelection()
        {
            try { await ShowSelectionAsync(); }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (this) ShowError(error.Message); }
        }

        public void SetSelectionVisible(bool visible) => selectionRoot.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
        public string Text(string key, string fallback) => T(key, fallback);
        public void RefreshLayout() => Layout();

        public void RefreshRoster() => PresentRoster(Session.Characters);

        string VoiceKey(long uid) => $"ffone.voice.{profiles.Current.Key}.{uid}";

        internal void SaveCharacterVoice(long uid, AvatarVoice voice)
        {
            if (uid <= 0) return;
            if (voice == AvatarVoice.Auto) PlayerPrefs.DeleteKey(VoiceKey(uid));
            else PlayerPrefs.SetInt(VoiceKey(uid), (int)voice);
            PlayerPrefs.Save();
        }

        void PresentRoster(IReadOnlyList<CharacterInfo> characters)
        {
            long selectedUid = SelectedCharacter?.Uid ?? 0;
            SelectedCharacter = characters.FirstOrDefault(c => selectedUid != 0 && c.Uid == selectedUid)
                ?? characters.FirstOrDefault(c => c.Slot == Session.SelectedSlot)
                ?? characters.FirstOrDefault();
            for (int slot = 0; slot < 4; slot++)
            {
                var character = characters.FirstOrDefault(c => c.Slot == slot + 1);
                bool occupied = character != null;
                if (occupied)
                    character.Voice = CharacterChoices.CompatibleVoice(character.Style.Gender,
                        (AvatarVoice)PlayerPrefs.GetInt(VoiceKey(character.Uid)));
                slotButtons[slot].userData = character;
                slotRows[slot].EnableInClassList("selection-slot-occupied", occupied);
                slotButtons[slot].pickingMode = occupied ? PickingMode.Position : PickingMode.Ignore;
                slotButtons[slot].focusable = occupied;
                slotNames[slot].text = occupied ? character.DisplayName : "";
                slotLevels[slot].text = occupied ? T("ui.character_select.level", "LEVEL {level}").Substitute("{level}", character.Level.ToString()) : "";
                slotLocations[slot].text = occupied ? CharacterLocations.Describe(character, language) : "";
                RefreshSlotHighlight(slot);
            }
            avatarName.text = SelectedCharacter?.DisplayName ?? "";
            avatarGroup.EnableInClassList("roster-avatar-empty", SelectedCharacter == null);
            string background = SelectionBackground(SelectedCharacter);
            if (background != currentBackground)
            {
                currentBackground = background;
                for (int i = 0; i < backgrounds.Length; i++) backgrounds[i].image = FFWidgets.Texture(SelectionFrame(background, i + 1));
            }
            SetBusy(busy);
            RosterChanged?.Invoke(characters);
            CharacterSelected?.Invoke(SelectedCharacter);
        }

        void RefreshSlotHighlight(int slot)
        {
            var character = slotButtons[slot].userData as CharacterInfo;
            if (character == null) slotHovered[slot] = slotFocused[slot] = false;
            bool highlighted = character != null && (character == SelectedCharacter || slotHovered[slot] || slotFocused[slot]);
            slotRows[slot].EnableInClassList("selection-slot-highlight", highlighted);
        }

        void SelectSlot(int slot)
        {
            if (busy) return;
            var character = Session.Characters.FirstOrDefault(c => c.Slot == slot);
            if (character == null || character == SelectedCharacter) return;
            PlayUiSound("button");
            SelectedCharacter = character;
            RefreshRoster();
            SetStatus("");
        }

        void RequestCreate(int slot = 0)
        {
            if (busy || modal != null) return;
            if (slot == 0) slot = Enumerable.Range(1, 4).FirstOrDefault(i => !Session.Characters.Any(c => c.Slot == i));
            if (slot == 0) return;
            if (Session.CanChooseCharacterPrivileges) CharacterPrivilegesDialog(slot);
            else BeginCharacterCreation(slot, false);
        }

        void BeginCharacterCreation(int slot, bool playerOnly)
        {
            if (CreateCharacterRequested != null) CreateCharacterRequested(slot, playerOnly);
            else ShowError(T("ui.character_create.not_connected", "Character creator is not connected yet."));
        }

        async void Login()
        {
            if (busy) return;
            SetPasswordVisible(false);
            string user = savedAccount ?? username.value?.Trim();
            if (string.IsNullOrWhiteSpace(user) || (savedAccount == null && string.IsNullOrEmpty(password.value)))
            { ShowError(T("ui.login.missing_credentials", "Enter your username and password.")); return; }
            string secret = password.value;
            var server = profiles.Current;
            bool saved = savedAccount != null, remember = rememberAccount;
            await RunOperation(async () => {
                if (saved) secret = profiles.ReadSecret(user);
                try
                {
                    if (server.Api != null)
                    {
                        var accepted = await Session.LoginWithLauncherCredentialAsync(server.Api, user, secret, saved, lifetime.Token);
                        user = accepted.Username; secret = accepted.RefreshToken;
                    }
                    else await Session.LoginAsync(server.Endpoint.Host, server.Endpoint.Port, user, secret, lifetime.Token);
                }
                catch (Exception error) when (IsLoginTransportFailure(error))
                {
                    if (this)
                    {
                        MarkServerOffline(server);
                        SetStatus(error.Message, server.Key);
                    }
                    return;
                }
                if (this == null || lifetime.IsCancellationRequested) return;
                if (remember)
                {
                    try { profiles.RememberAccepted(server, user, secret); savedAccount = user; browserMessage = ""; }
                    catch (Exception error) { browserMessage = error.Message; }
                }
                password.value = "";
                BuildAccountControls();
                UpdateServerBrowserMessage();
                await ShowSelectionAsync();
            });
        }

        async void EnterWorld()
        {
            if (busy || SelectedCharacter == null) return;
            if (!SelectedCharacter.Style.AppearanceComplete)
            {
                // A reserved name already has its privileges stored with the UID.
                BeginCharacterCreation(SelectedCharacter.Slot, false);
                return;
            }
            await RunOperation(EnterSelectedWorldAsync);
        }

        async Task RunOperation(Func<Task> operation)
        {
            var session = Session;
            bool needsAuthenticatedSession = session.IsLoggedIn || showingSelection;
            Exception failure = null;
            SetBusy(true);
            SetStatus("");
            try { await operation(); }
            catch (OperationCanceledException) { }
            catch (Exception error) { failure = error; }
            finally
            {
                if (this != null && Session == session)
                {
                    // A failed transaction can close the socket before the reader reports it.
                    if (needsAuthenticatedSession && !session.IsLoggedIn && !session.IsInWorld)
                    {
                        var server = profiles.Current;
                        bool connectionLost = failure == null || IsLoginTransportFailure(failure);
                        if (connectionLost) MarkServerOffline(server);
                        ReturnToLoginAfterDisconnect(failure?.Message ?? T("ui.login.server_closed", "Server closed the connection."),
                            connectionLost ? server.Key : null);
                    }
                    else
                    {
                        if (failure != null) ShowError(failure.Message);
                        SetBusy(false);
                    }
                }
            }
        }

        static bool IsLoginTransportFailure(Exception error) => error is SocketException or EndOfStreamException or TimeoutException
            or IOException { InnerException: SocketException };

        void ReturnToLoginAfterDisconnect(string message, string serverKey)
        {
            Session.Dispose();
            Session = new FusionClient();
            ShowLogin();
            SetBusy(false);
            SetStatus(message, serverKey);
        }

        void SetBusy(bool value)
        {
            value |= selectionPreparing;
            busy = value;
            submit?.SetEnabled(!value);
            username?.SetEnabled(!value);
            password?.SetEnabled(!value);
            browserPanel?.SetEnabled(!value);
            accountControls?.SetEnabled(!value);
            loginLanguage?.SetEnabled(!value);
            for (int i = 0; i < 4; i++) slotButtons[i]?.SetEnabled(!value);
            create?.SetEnabled(!value && Session.Characters.Count < 4 && !Session.IsInWorld);
            delete?.SetEnabled(!value && SelectedCharacter != null && !Session.IsInWorld);
            enter?.SetEnabled(!value && SelectedCharacter != null && !Session.IsInWorld);
            if (create != null) create.style.display = Session.Characters.Count < 4 ? DisplayStyle.Flex : DisplayStyle.None;
            if (delete != null) delete.style.display = SelectedCharacter != null ? DisplayStyle.Flex : DisplayStyle.None;
            if (enter != null) enter.style.display = SelectedCharacter != null ? DisplayStyle.Flex : DisplayStyle.None;
            ApplyWorldInputGate();
        }

        public void ShowError(string message) => SetStatus(message);
        void SetStatus(string message, string serverKey = null)
        {
            statusText = message ?? "";
            connectionErrorServerKey = serverKey;
            if (status == null) return;
            status.text = statusText;
            status.style.display = statusText.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
        }

        internal string T(string key, string fallback)
        {
            string value = LocalizationCatalog.Lookup(key, language);
            return string.IsNullOrEmpty(value) || value == key ? fallback : value;
        }

        void SwitchLanguage()
        {
            if (busy) return;
            var next = language == "ru" ? "en" : "ru";
            if (preferences != null) preferences.SetLocale("text_locale", next);
            else SetLanguage(next);
        }

        void SetLanguage(string next)
        {
            language = next;
            PlayerPrefs.SetString("ffone.text-language", language);
            PlayerPrefs.Save();
            string user = username.value, secret = password.value;
            loginRoot.RemoveFromHierarchy();
            BuildLogin();
            loginRoot.style.display = showingSelection || worldLifetime != null ? DisplayStyle.None : DisplayStyle.Flex;
            username.value = user;
            password.value = secret;
            selectionTitle.text = FFStyle.Caption(T("ui.character_select.title", "SELECT A CHARACTER"));
            for (int i = 0; i < 4; i++) emptyLabels[i].text = FFStyle.Caption(T("ui.character_select.empty", "EMPTY"));
            create.text = FFStyle.Caption(T("ui.character_select.create", "CREATE CHARACTER"));
            delete.text = FFStyle.Caption(T("ui.character_select.delete", "DELETE CHARACTER"));
            enter.text = FFStyle.Caption(T("ui.character_select.enter", "ENTER THE GAME"));
            quit.text = FFStyle.Caption(T("ui.common.quit", "QUIT"));
            RefreshSelectionControls();
            if (showingSelection) RefreshRoster();
            Layout();
        }

        void OnKey(KeyDownEvent evt)
        {
            if (!frontendInitialized || settings?.Visible == true || worldMenu != null) return;
            if (modal != null)
            {
                if (evt.keyCode == KeyCode.Escape) { CloseModal(); evt.StopPropagation(); }
                return;
            }
            if (busy) return;
            bool submitKey = evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter;
            var target = evt.target as VisualElement;
            if (target is DropdownField || target?.GetFirstAncestorOfType<DropdownField>() != null) return;
            var targetButton = target as Button ?? target?.GetFirstAncestorOfType<Button>();
            if (loginRoot.style.display != DisplayStyle.None)
            {
                if (!submitKey || addingServer || targetButton != null) return;
                PlayUiSound("button");
                Login();
                evt.StopPropagation();
            }
            else if (selectionRoot.style.display != DisplayStyle.None && !Session.IsInWorld)
            {
                int slot = (int)evt.keyCode - (int)KeyCode.Alpha1 + 1;
                if (slot >= 1 && slot <= slotButtons.Length) SelectSlot(slot);
                else if (evt.keyCode == KeyCode.UpArrow || evt.keyCode == KeyCode.DownArrow)
                {
                    var roster = Session.Characters;
                    int count = roster.Count;
                    if (count == 0) return;
                    int current = SelectedCharacter?.Slot ?? 0;
                    var next = evt.keyCode == KeyCode.UpArrow
                        ? roster.LastOrDefault(character => character.Slot < current) ?? roster[count - 1]
                        : roster.FirstOrDefault(character => character.Slot > current) ?? roster[0];
                    SelectSlot(next.Slot);
                }
                else if (submitKey && (targetButton == null || slotButtons.Contains(targetButton)))
                {
                    if (SelectedCharacter != null) PlayUiSound("button");
                    EnterWorld();
                }
                else return;
                evt.StopPropagation();
            }
        }

        internal void LayoutSelection(float width, float height)
        {
            characterScale = FrontendLayout.CharacterScale(width, height);
            var center = new Vector2(width / 2, height / 2);
            FFWidgets.ScaledRect(selectionGroup, FrontendLayout.Selection(width, height), characterScale, center);
            FFWidgets.ScaledRect(avatarGroup, FrontendLayout.Avatar(width, height), characterScale, center);
            FFWidgets.ScaledRect(chrome, FrontendLayout.Chrome(width, height), characterScale, center);
            // Wrap at the actual left edge, including windows smaller than the logical canvas.
            FFWidgets.ScaledRect(panorama, new Rect(0, (height - 1440) / 2 + 418,
                FrontendLayout.BackgroundWidth * backgrounds.Length, 477), characterScale, new Vector2(0, center.y));
            PositionPanorama();
            FFWidgets.ScaledRect(quit, new Rect(20, height - 38, 90, 23), characterScale, new Vector2(0, height));
            FFWidgets.ScaledRect(fullscreen, new Rect(width - 45, height - 35, 35, 31), characterScale, new Vector2(width, height));
        }

        void Layout()
        {
            if (!frontendInitialized || Root == null) return;
            float width = Root.resolvedStyle.width, height = Root.resolvedStyle.height;
            if (float.IsNaN(width) || width <= 0) width = Screen.width;
            if (float.IsNaN(height) || height <= 0) height = Screen.height;
            float uiScale = FrontendLayout.UiScale(height);
            var center = new Vector2(width / 2, height / 2);
            FFWidgets.ScaledRect(loginPanel, FrontendLayout.Login(width, height), uiScale, center);
            if (browserPanel != null)
            {
                float left = width / 2 + 185 * uiScale + 16, panelHeight = BrowserHeight();
                float fit = Mathf.Max(.1f, Mathf.Min(uiScale, (width - left - 16) / 280, (height - 24) / panelHeight));
                FFWidgets.Rect(browserPanel, left, (height - 299 * uiScale) / 2, 280, panelHeight);
                browserPanel.style.scale = new Scale(new Vector3(fit, fit, 1));
            }
            float backgroundScale = Mathf.Max(width / 1920, height / 1080);
            FFWidgets.Rect(loginBackground, (width - 1920 * backgroundScale) / 2,
                (height - 1080 * backgroundScale) / 2, 1920 * backgroundScale, 1080 * backgroundScale);
            if (selectionGroup == null) return;
            LayoutSelection(width, height);
            if (status != null) FFWidgets.Rect(status, (width - 580) / 2, height - 68, 580, 58);
            LayoutFrontendDialog(width, height);
            FFWidgets.FitTree(Root);
        }
    }
}
